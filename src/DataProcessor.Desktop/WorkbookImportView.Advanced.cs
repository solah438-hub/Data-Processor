using DataProcessor.Cleaning;
using DataProcessor.Jobs;
using DataProcessor.Workbooks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace DataProcessor.Desktop;

public sealed partial class WorkbookImportView
{
    private BatchResult? batchResult;

    private JobRecipe ReadRecipe() => new(TargetsBox.Text, ExcludeHeader.IsChecked == true, IncludeHiddenOption.IsChecked == true,
        new CleaningOptions((LetterCase)CasingPicker.SelectedIndex,
            NormalizeWhitespace: WhitespaceOption.IsChecked == true, PreserveLineBreaks: KeepLinesOption.IsChecked == true,
            NormalizePunctuation: PunctuationOption.IsChecked == true, DetectRepeatedLetters: RepeatedOption.IsChecked == true,
            ApplyAutomatically: AutomaticOption.IsChecked == true, Spelling: (SpellingLanguage)SpellingPicker.SelectedIndex,
            Thresholds: new MatchThresholds(ReviewThreshold.Value / 100, AutoThreshold.Value / 100, AmbiguityThreshold.Value / 100)),
        (CollectionPicker.SelectedItem as CollectionChoice)?.Collection);

    private async Task RefreshProfilesAsync(string? name)
    {
        var profiles = await ViewModel.ProfilesAsync();
        ProfilePicker.ItemsSource = profiles;
        ProfilePicker.SelectedItem = profiles.FirstOrDefault(item => item.Name == name) ?? profiles[0];
    }

    private void ProfileChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ProfilePicker.SelectedItem is not ProcessingProfile profile || DeleteProfile is null)
            return;
        var options = profile.Options;
        DeleteProfile.IsEnabled = !profile.BuiltIn;
        if (profile.Targets.Length > 0)
            TargetsBox.Text = profile.Targets;
        ExcludeHeader.IsChecked = profile.ExcludeHeader;
        IncludeHiddenOption.IsChecked = profile.IncludeHidden;
        CasingPicker.SelectedIndex = (int)options.LetterCase;
        SpellingPicker.SelectedIndex = (int)options.Spelling;
        WhitespaceOption.IsChecked = options.NormalizeWhitespace;
        KeepLinesOption.IsChecked = options.PreserveLineBreaks;
        PunctuationOption.IsChecked = options.NormalizePunctuation;
        RepeatedOption.IsChecked = options.DetectRepeatedLetters;
        AutomaticOption.IsChecked = options.ApplyAutomatically;
        var thresholds = options.Thresholds ?? new MatchThresholds();
        ReviewThreshold.Value = thresholds.Review * 100;
        AutoThreshold.Value = thresholds.Automatic * 100;
        AmbiguityThreshold.Value = thresholds.AmbiguityMargin * 100;
        if (CollectionPicker.ItemsSource is IEnumerable<CollectionChoice> collections)
            CollectionPicker.SelectedItem = collections.FirstOrDefault(item => item.Collection?.Name == profile.DictionaryName) ?? collections.FirstOrDefault();
    }

    private async void SaveProfileClicked(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.CanInteract)
            return;
        try
        {
            var name = new TextBox { Header = "Profile name", MaxLength = 100,
                Text = ProfilePicker.SelectedItem is ProcessingProfile { BuiltIn: false } existing ? existing.Name : "" };
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Save processing profile", Content = name,
                PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
            var recipe = ReadRecipe();
            await ViewModel.SaveProfileAsync(new ProcessingProfile(name.Text.Trim(), recipe.Targets, recipe.ExcludeHeader,
                recipe.IncludeHidden, recipe.Options, recipe.Collection?.Name));
            await RefreshProfilesAsync(name.Text.Trim());
            AnalysisStatus.Text = "Processing profile saved.";
        }
        catch (Exception exception) { ShowAdvancedError(exception); }
    }

    private async void DeleteProfileClicked(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.CanInteract || ProfilePicker.SelectedItem is not ProcessingProfile { BuiltIn: false } profile)
            return;
        try
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Delete this profile?", Content = profile.Name,
                PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
            await ViewModel.DeleteProfileAsync(profile.Name);
            await RefreshProfilesAsync(null);
            AnalysisStatus.Text = "Processing profile deleted.";
        }
        catch (Exception exception) { ShowAdvancedError(exception); }
    }

    private async void DuplicatesClicked(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.CanInteract || SheetPicker.SelectedItem is not Worksheet sheet)
            return;
        ClearAnalysis();
        try
        {
            var result = await ViewModel.DuplicatesAsync(sheet, ReadRecipe());
            AnalysisStatus.Text = $"{result.Count:N0} duplicate findings. No rows were changed." +
                (result.Count > result.Findings.Count ? $" First {result.Findings.Count} shown." : "") +
                (result.NearLimitReached ? " Near-duplicate search was skipped above 25,000 distinct values." : "");
            DuplicateResults.ItemsSource = result.Findings;
            DuplicateResults.Visibility = Visibility.Visible;
        }
        catch (Exception exception) { ShowAdvancedError(exception); }
    }

    private async void BatchClicked(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.CanInteract || SheetPicker.SelectedItem is not Worksheet sheet || QueuePicker.ItemsSource is not QueuedFile[] queue)
            return;
        ClearAnalysis();
        try
        {
            var result = await ViewModel.BatchAsync(queue.Select(file => file.Path).ToArray(), sheet, ReadRecipe(), settings.Current.ParallelJobs);
            batchResult = result;
            BatchResults.ItemsSource = result.Items;
            BatchResults.Visibility = BatchReport.Visibility = Visibility.Visible;
            AnalysisStatus.Text = $"Saved {result.Saved:N0} of {result.Items.Count:N0} workbook jobs. Open Job history to review each job." +
                (result.Cancelled ? " The remaining jobs were cancelled." : "");
        }
        catch (Exception exception) { ShowAdvancedError(exception); }
    }

    private async void BatchReportClicked(object sender, RoutedEventArgs args)
    {
        if (batchResult is not { } result)
            return;
        try
        {
            var folders = await explorer.PickAsync(owner, new ExplorerRequest("Export batch report to folder", [], Folder: true));
            if (folders.Count == 0)
                return;
            var path = Path.Combine(folders[0], $"Data-Processor-batch-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            await Task.Run(() => BatchProcessor.WriteReport(path, result));
            AnalysisStatus.Text = $"Batch report saved to {path}";
        }
        catch (Exception exception) { ShowAdvancedError(exception); }
    }

    private void ShowAdvancedError(Exception error)
    {
        if (error is OperationCanceledException)
            AnalysisStatus.Text = "Operation cancelled.";
        else if (error is ArgumentException or FormatException or InvalidOperationException)
            AnalysisStatus.Text = error.Message;
        else
        {
            ViewModel.ShowFileError(error);
            AnalysisStatus.Text = ViewModel.Message;
        }
    }

    private void AddProcessingShortcuts()
    {
        var start = new KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control };
        start.Invoked += async (_, args) =>
        {
            if (Visibility != Visibility.Visible || !ViewModel.CanInteract || SheetPicker.SelectedItem is not Worksheet)
                return;
            args.Handled = true;
            await RunAnalysisAsync(true);
        };
        KeyboardAccelerators.Add(start);
    }
}

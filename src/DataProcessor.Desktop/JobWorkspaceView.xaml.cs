using DataProcessor.Cleaning;
using DataProcessor.Jobs;
using DataProcessor.Storage;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace DataProcessor.Desktop;

public enum JobPage { Review, History, Reports }

public sealed partial class JobWorkspaceView : UserControl
{
    private readonly JobWorkspaceViewModel viewModel;
    private readonly WorkbookExplorerService explorer;
    private readonly ShellViewModel shell;
    private readonly WindowId owner;
    private readonly StudioSettings settings;
    private CancellationTokenSource? exportOperation;
    private JobSummary? current;
    private JobPage mode;
    private bool working;
    private bool initialized;
    private int page;

    public JobWorkspaceView(JobWorkspaceViewModel viewModel, WorkbookExplorerService explorer, ShellViewModel shell, WindowId owner, StudioSettings settings)
    {
        this.viewModel = viewModel;
        this.explorer = explorer;
        this.shell = shell;
        this.owner = owner;
        this.settings = settings;
        InitializeComponent();
        initialized = true;
        AddShortcut(VirtualKey.F, VirtualKeyModifiers.Control, () => { if (mode == JobPage.Review) Search.Focus(FocusState.Keyboard); });
        AddShortcut(VirtualKey.Down, VirtualKeyModifiers.Menu, () => { if (mode == JobPage.Review && Changes.SelectedIndex + 1 < Changes.Items.Count) Changes.SelectedIndex++; });
        AddShortcut(VirtualKey.Up, VirtualKeyModifiers.Menu, () => { if (mode == JobPage.Review && Changes.SelectedIndex > 0) Changes.SelectedIndex--; });
        AddShortcut(VirtualKey.A, VirtualKeyModifiers.Menu, () => { if (mode == JobPage.Review && Accept.IsEnabled) DecisionClicked(Accept, new RoutedEventArgs()); });
        AddShortcut(VirtualKey.R, VirtualKeyModifiers.Menu, () => { if (mode == JobPage.Review && Reject.IsEnabled) DecisionClicked(Reject, new RoutedEventArgs()); });
        AddShortcut(VirtualKey.E, VirtualKeyModifiers.Control, () => { if (mode == JobPage.History) ExportWorkbookClicked(ExportWorkbook, new RoutedEventArgs()); });
    }

    public Task OpenAsync(JobPage requested, Guid? jobId = null)
    {
        mode = requested;
        PageTitle.Text = requested switch { JobPage.Review => "Review Centre", JobPage.History => "Job history", _ => "Reports" };
        ReviewPanel.Visibility = requested == JobPage.Review ? Visibility.Visible : Visibility.Collapsed;
        HistoryPanel.Visibility = requested == JobPage.History ? Visibility.Visible : Visibility.Collapsed;
        ReportPanel.Visibility = requested == JobPage.Reports ? Visibility.Visible : Visibility.Collapsed;
        JobArt.Visibility = settings.Current.Illustrations ? Visibility.Visible : Visibility.Collapsed;
        JobArt.Source = new BitmapImage(new Uri(requested == JobPage.Review ? "ms-appx:///Assets/review.png" : "ms-appx:///Assets/status.png"));
        return RunAsync(async () =>
        {
            var target = jobId ?? (Jobs.SelectedItem as ProcessingJob)?.Id;
            var jobs = await viewModel.ListAsync();
            Jobs.ItemsSource = jobs;
            Jobs.SelectedItem = jobs.FirstOrDefault(item => item.Id == target) ?? jobs.FirstOrDefault();
            page = 0;
            if (jobId is not null)
            {
                StatusFilter.SelectedIndex = 0;
                Search.Text = "";
            }
            await LoadJobAsync();
            Status.Text = jobId is null ? (jobs.Count == 0 ? "Create a review job from a workbook to see it here." : "") : "Review job saved.";
        });
    }

    private async Task LoadJobAsync(string? preserveAddress = null)
    {
        if (Jobs.SelectedItem is not ProcessingJob selected)
        {
            current = null;
            JobDetails.Visibility = Visibility.Collapsed;
            return;
        }

        current = await viewModel.SummaryAsync(selected.Id);
        var summary = current;
        var job = summary.Job;
        JobTitle.Text = job.FileName;
        JobSubtitle.Text = $"{job.Worksheet} · {job.Targets} · {job.Created.LocalDateTime:g}" + (job.RolledBack ? " · Rolled back" : "");
        JobNumbers.Text = $"{job.Inspected:N0} inspected · {summary.Automatic:N0} automatic · {summary.Accepted:N0} accepted · {summary.Pending:N0} pending · {summary.Rejected:N0} rejected · {summary.Ignored:N0} ignored/restored · {summary.Unchanged:N0} unchanged";
        Undo.IsEnabled = !job.RolledBack;
        AcceptHigh.IsEnabled = !job.RolledBack && summary.Pending > 0;
        RollBack.Content = job.RolledBack ? "Resume corrections" : "Roll back job";
        ExportWorkbook.Content = job.RolledBack ? "Export original values" : "Export workbook";
        ReportOptions.Text = $"Dictionary: {job.Dictionary ?? "None"}\n{job.Options}";
        JobDetails.Visibility = Visibility.Visible;
        if (mode == JobPage.Review)
            await LoadCorrectionsAsync(preserveAddress);
        else if (mode == JobPage.History)
        {
            var exportSelection = (ExportRecords.SelectedItem as ExportJournal)?.Id;
            var entries = await viewModel.ExportsAsync(job.Id);
            ExportRecords.ItemsSource = entries;
            ExportRecords.SelectedItem = entries.FirstOrDefault(item => item.Id == exportSelection) ?? entries.FirstOrDefault();
            Audit.ItemsSource = await viewModel.AuditAsync(job.Id);
        }
    }

    private async Task LoadCorrectionsAsync(string? preserveAddress = null)
    {
        if (current is not { } summary)
            return;

        ReviewStatus? selectedStatus = StatusFilter.SelectedIndex switch
        {
            0 => ReviewStatus.Pending, 2 => ReviewStatus.Automatic, 3 => ReviewStatus.Accepted,
            4 => ReviewStatus.Rejected, 5 => ReviewStatus.Ignored, _ => null
        };
        var items = await viewModel.CorrectionsAsync(summary.Job.Id, selectedStatus, Search.Text, page, ConfidenceFilter.SelectedIndex);
        if (items.Count == 0 && page > 0)
        {
            page--;
            items = await viewModel.CorrectionsAsync(summary.Job.Id, selectedStatus, Search.Text, page, ConfidenceFilter.SelectedIndex);
        }
        Changes.ItemsSource = items;
        Changes.SelectedItem = items.FirstOrDefault(item => item.Address == preserveAddress) ?? items.FirstOrDefault();
        PageStatus.Text = items.Count == 0 ? "No matching corrections." : $"Page {page + 1} · {items.Count:N0} items";
        PreviousPage.IsEnabled = page > 0;
        NextPage.IsEnabled = items.Count == 100;
        FillCorrection();
    }

    private void FillCorrection()
    {
        if (Changes.SelectedItem is not JobCorrection change || current is not { } summary)
        {
            CorrectionDetail.Visibility = Visibility.Collapsed;
            return;
        }

        CorrectionDetail.Visibility = Visibility.Visible;
        CorrectionTitle.Text = $"{summary.Job.Worksheet} · {change.Address} · {change.Status}";
        CorrectionReason.Text = $"{change.ConfidenceLabel} confidence · {change.Reason}" +
            (change.DictionaryWord is { } word ? $" · Dictionary word {word}" : "");
        Original.Text = change.Original;
        Proposed.Text = change.FinalText ?? change.Suggested;
        var pending = !summary.Job.RolledBack && change.Status == ReviewStatus.Pending;
        Proposed.IsReadOnly = !pending;
        Accept.IsEnabled = Reject.IsEnabled = Ignore.IsEnabled = Identical.IsEnabled = pending;
        Restore.IsEnabled = !summary.Job.RolledBack && change.Applies;
        AddTerm.IsEnabled = change.Applies && !string.IsNullOrWhiteSpace(change.FinalText);
        Identical.IsChecked = false;
    }

    private async void JobChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!initialized || working)
            return;
        page = 0;
        await RunAsync(LoadSelection);
    }

    private Task LoadSelection() => LoadJobAsync();
    private void CorrectionChanged(object sender, SelectionChangedEventArgs args) { if (initialized) FillCorrection(); }
    private async void FindClicked(object sender, RoutedEventArgs args) => await ResetFilterAsync();
    private async void FilterChanged(object sender, RoutedEventArgs args) { if (initialized) await ResetFilterAsync(); }
    private async void SearchKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Enter)
        {
            args.Handled = true;
            await ResetFilterAsync();
        }
    }
    private Task ResetFilterAsync() => RunAsync(async () => { page = 0; await LoadCorrectionsAsync(); });
    private async void PreviousPageClicked(object sender, RoutedEventArgs args) => await RunAsync(async () => { page = Math.Max(0, page - 1); await LoadCorrectionsAsync(); });
    private async void NextPageClicked(object sender, RoutedEventArgs args) => await RunAsync(async () => { page++; await LoadCorrectionsAsync(); });

    private async void DecisionClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (current is not { } summary || Changes.SelectedItem is not JobCorrection correction ||
            !Enum.TryParse<ReviewAction>((sender as Button)?.Tag as string, out var action))
            return;

        var count = await viewModel.ReviewAsync(summary.Job.Id, correction.Address, action,
            action == ReviewAction.Accept ? Proposed.Text : null, Identical.IsChecked == true);
        await LoadJobAsync();
        Status.Text = count == 1 ? $"Decision saved for {correction.Address}." : $"Decision saved for {count:N0} identical entries.";
    });

    private async void AcceptHighClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (current is not { } summary)
            return;
        var count = await viewModel.AcceptHighAsync(summary.Job.Id);
        await LoadJobAsync();
        Status.Text = $"Accepted {count:N0} eligible high-confidence suggestions.";
    });

    private async void UndoClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (current is not { } summary)
            return;
        var undone = await viewModel.UndoAsync(summary.Job.Id);
        await LoadJobAsync();
        Status.Text = undone ? "The last review decision was undone." : "There is no review decision to undo.";
    });

    private async void AddTermClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (Changes.SelectedItem is not JobCorrection { Applies: true, FinalText: { Length: > 0 } value })
            return;
        var items = await viewModel.CollectionsAsync();
        if (items.Count == 0)
        {
            Status.Text = "Create a collection in Correction Dictionary before adding this value.";
            return;
        }
        var picker = new ComboBox { Header = "Dictionary collection", ItemsSource = items, DisplayMemberPath = "Name", SelectedIndex = 0 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "Add accepted text to a dictionary", Content = picker,
            PrimaryButtonText = "Add word", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && picker.SelectedItem is CorrectionCollection selected)
        {
            await viewModel.AddTermAsync(selected.Name, value);
            Status.Text = $"Added the accepted value to {selected.Name}.";
        }
    });

    private async void RollBackClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (current is not { } summary)
            return;
        if (!summary.Job.RolledBack)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "Roll back this job?",
                Content = "Future exports will contain the source's original values. Existing output files are kept.",
                PrimaryButtonText = "Roll back", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
        }
        await viewModel.RollBackAsync(summary.Job.Id, !summary.Job.RolledBack);
        await LoadJobAsync();
        Status.Text = summary.Job.RolledBack ? "Saved corrections are active again." : "Job rolled back to the original workbook values.";
    });

    private async void ExportWorkbookClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (current is not { } summary)
            return;
        if (!summary.Job.RolledBack && summary.Pending > 0 && settings.Current.ConfirmExport)
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Export with pending suggestions?",
                Content = $"{summary.Pending:N0} pending cells will retain their original values.", PrimaryButtonText = "Continue",
                CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return;
        }
        if (await ChooseFolderAsync("Export workbook to folder") is not { } folder)
            return;
        var path = Path.Combine(folder, JobExportService.SuggestedName(summary.Job));
        await OutputAsync(token => viewModel.ExportAsync(summary.Job.Id, path, token));
    });

    private async void RecoverClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (current is { } summary && ExportRecords.SelectedItem is ExportJournal journal)
            await OutputAsync(token => viewModel.RecoverAsync(summary.Job.Id, journal.Id, token));
    });

    private async void DiscardClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (current is not { } summary || ExportRecords.SelectedItem is not ExportJournal journal)
            return;
        await viewModel.AbandonAsync(summary.Job.Id, journal.Id);
        await LoadJobAsync();
        Status.Text = "The interrupted export record was resolved.";
    });

    private async Task OutputAsync(Func<CancellationToken, Task<ExportJournal>> work)
    {
        using var operation = new CancellationTokenSource();
        exportOperation = operation;
        CancelOutput.Visibility = Visibility.Visible;
        Status.Text = "Writing and verifying the output workbook…";
        try
        {
            var history = await work(operation.Token);
            Status.Text = $"Verified workbook saved to {history.Destination}";
        }
        finally
        {
            exportOperation = null;
            CancelOutput.Visibility = Visibility.Collapsed;
            await LoadJobAsync();
        }
    }

    private void CancelClicked(object sender, RoutedEventArgs args) => exportOperation?.Cancel();

    private void ExportChanged(object sender, SelectionChangedEventArgs args)
    {
        var available = ExportRecords.SelectedItem is ExportJournal { State: ExportState.Writing or ExportState.Verified };
        Recover.IsEnabled = Discard.IsEnabled = available;
    }

    private async void ReportClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (current is not { } summary || (sender as Button)?.Tag is not string extension ||
            await ChooseFolderAsync("Export report to folder") is not { } folder)
            return;
        var target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(summary.Job.FileName)}-report-{DateTime.Now:yyyyMMdd-HHmmss}{extension}");
        await viewModel.ReportAsync(summary.Job.Id, target);
        Status.Text = $"Report saved to {target}";
    });

    private async Task<string?> ChooseFolderAsync(string title)
    {
        var folders = await explorer.PickAsync(owner, new ExplorerRequest(title, [], Folder: true, InitialDirectory: shell.ExportDirectory));
        return folders.FirstOrDefault();
    }

    private async Task RunAsync(Func<Task> operation)
    {
        if (working)
            return;
        working = true;
        Jobs.IsEnabled = false;
        JobDetails.IsHitTestVisible = false;
        try { await operation(); }
        catch (Exception error) { Status.Text = viewModel.ShowError("Manage workbook job", error); }
        finally
        {
            working = false;
            Jobs.IsEnabled = true;
            JobDetails.IsHitTestVisible = true;
        }
    }

    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        shortcut.Invoked += (_, args) => { if (!working) { args.Handled = true; action(); } };
        KeyboardAccelerators.Add(shortcut);
    }
}

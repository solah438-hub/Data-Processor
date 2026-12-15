using DataProcessor.Workbooks;
using DataProcessor.Cleaning;
using DataProcessor.Jobs;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace DataProcessor.Desktop;

public sealed partial class WorkbookImportView : UserControl
{
    private static readonly string[] WorkbookExtensions = [".xlsx", ".xlsm", ".csv"];
    private readonly WindowId owner;
    private readonly WorkbookExplorerService explorer;
    private readonly StudioSettings settings;
    private readonly Dictionary<CellAddress, Button> cellButtons = [];
    private bool updatingSheets;
    private bool updatingQueue;

    public WorkbookImportView(WorkbookImportViewModel viewModel, WindowId owner, WorkbookExplorerService explorer, StudioSettings settings)
    {
        ViewModel = viewModel;
        this.owner = owner;
        this.explorer = explorer;
        this.settings = settings;
        InitializeComponent();
        AddProcessingShortcuts();
        settings.Changed += ApplyIllustrations;
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(WorkbookImportViewModel.IsAnalyzing))
                ApplyIllustrations(settings.Current);
        };
    }

    public WorkbookImportViewModel ViewModel { get; }
    public event Action<Guid>? JobCreated;

    private void ApplyIllustrations(StudioPreferences preferences)
    {
        ImportArt.Visibility = preferences.Illustrations ? Visibility.Visible : Visibility.Collapsed;
        var showProgress = ViewModel.IsAnalyzing && preferences.Illustrations;
        ProcessingArt.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
        StudioMotion.Busy(ProcessingArt, showProgress, settings);
    }

    public async Task RefreshCollectionsAsync()
    {
        try
        {
            var selected = (CollectionPicker.SelectedItem as CollectionChoice)?.Label;
            CollectionChoice[] items = [new("None", null), .. (await ViewModel.LoadCollectionsAsync()).Select(collection => new CollectionChoice(collection.Name, collection))];
            CollectionPicker.ItemsSource = items;
            CollectionPicker.SelectedItem = items.FirstOrDefault(item => item.Label == selected) ?? items[0];
            await RefreshProfilesAsync((ProfilePicker.SelectedItem as ProcessingProfile)?.Name ?? settings.Current.DefaultProfile);
        }
        catch (Exception exception)
        {
            ViewModel.ShowFileError(exception);
        }
    }

    private async void BrowseFiles(object sender, RoutedEventArgs args) => await BrowseAsync();

    public async Task BrowseAsync()
    {
        try
        {
            var files = await explorer.PickAsync(owner, new ExplorerRequest("Select workbooks", WorkbookExtensions, Multiple: true));
            if (files.Count > 0)
                await OpenSelectionAsync(files);
        }
        catch (Exception exception)
        {
            ViewModel.ShowFileError(exception);
        }
    }

    private void FileDragOver(object sender, DragEventArgs args)
    {
        if (ViewModel.CanInteract && args.DataView.Contains(StandardDataFormats.StorageItems))
            args.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void FileDropped(object sender, DragEventArgs args)
    {
        if (!ViewModel.CanInteract || !args.DataView.Contains(StandardDataFormats.StorageItems))
            return;

        var deferral = args.GetDeferral();
        try
        {
            var files = await args.DataView.GetStorageItemsAsync();
            if (files.Count > 0 && files.All(item => item is StorageFile file && file.Path.Length > 0 &&
                WorkbookExtensions.Contains(file.FileType, StringComparer.OrdinalIgnoreCase)))
                await OpenSelectionAsync(files.OfType<StorageFile>().Select(file => file.Path).ToArray());
            else
                ViewModel.ShowFileError(new NotSupportedException());
        }
        catch (Exception exception)
        {
            ViewModel.ShowFileError(exception);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task OpenSelectionAsync(IReadOnlyList<string> files)
    {
        var queue = files.Distinct(StringComparer.OrdinalIgnoreCase).Select(path => new QueuedFile(Path.GetFileName(path), path)).ToArray();
        updatingQueue = true;
        QueuePicker.ItemsSource = queue;
        QueuePicker.SelectedIndex = 0;
        QueuePicker.Visibility = queue.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        BatchButton.Visibility = QueuePicker.Visibility;
        batchResult = null;
        BatchReport.Visibility = Visibility.Collapsed;
        updatingQueue = false;
        await OpenWorkbookAsync(queue[0].Path);
    }

    private async void QueuedFileChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!updatingQueue && QueuePicker.SelectedItem is QueuedFile file)
            await OpenWorkbookAsync(file.Path);
    }

    private async Task OpenWorkbookAsync(string path)
    {
        if (!ViewModel.CanInteract)
            return;

        ClearAnalysis();
        if (await ViewModel.ImportAsync(path) is not { } preview || ViewModel.Workbook is not { } workbook)
        {
            WorkbookContent.Visibility = Visibility.Collapsed;
            PreviewPanel.Visibility = QueuePicker.Visibility;
            return;
        }

        WorkbookLabel.Text = workbook.FileName;
        WorkbookDetails.Text = $"{workbook.Size:N0} bytes" + (workbook.HasMacros ? " · Macro-enabled Excel workbook" : "");
        updatingSheets = true;
        SheetPicker.ItemsSource = workbook.Worksheets;
        SheetPicker.SelectedItem = WorkbookImportViewModel.DefaultWorksheet(workbook);
        updatingSheets = false;
        TargetsBox.Text = (ProfilePicker.SelectedItem as ProcessingProfile)?.Targets ?? "";
        WorkbookContent.Visibility = Visibility.Visible;
        PreviewPanel.Visibility = Visibility.Visible;
        RenderPreview(preview);
    }

    private async void SheetChanged(object sender, SelectionChangedEventArgs args)
    {
        if (updatingSheets || SheetPicker.SelectedItem is not Worksheet sheet)
            return;

        TargetsBox.Text = (ProfilePicker.SelectedItem as ProcessingProfile)?.Targets ?? "";
        ClearAnalysis();
        PreviewGrid.Visibility = Visibility.Collapsed;
        if (await ViewModel.ReadSheetAsync(sheet) is { } preview)
            RenderPreview(preview);
    }

    private void RenderPreview(IReadOnlyList<PreviewCell> preview)
    {
        var values = new Dictionary<CellAddress, PreviewCell>();
        foreach (var cell in preview)
            values.TryAdd(cell.Address, cell);

        cellButtons.Clear();
        PreviewGrid.Children.Clear();
        PreviewGrid.ColumnDefinitions.Clear();
        PreviewGrid.RowDefinitions.Clear();
        for (var column = 0; column <= WorkbookReader.PreviewColumns; column++)
            PreviewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(column == 0 ? 34 : 110) });
        for (var row = 0; row <= WorkbookReader.PreviewRows; row++)
            PreviewGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var column = 1; column <= WorkbookReader.PreviewColumns; column++)
            AddPreviewElement(Header(CellAddress.ColumnName(column)), 0, column);
        for (var row = 1; row <= WorkbookReader.PreviewRows; row++)
        {
            AddPreviewElement(Header(row.ToString()), row, 0);
            for (var column = 1; column <= WorkbookReader.PreviewColumns; column++)
            {
                var address = new CellAddress(row, column);
                var value = values.GetValueOrDefault(address)?.Text ?? "";
                if (value.Length > 96)
                    value = string.Concat(value.AsSpan(0, 96), "…");

                var button = new Button
                {
                    Tag = address,
                    Content = new TextBlock { Text = value, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    MinHeight = 36
                };
                AutomationProperties.SetName(button, $"{address}, {(value.Length == 0 ? "empty" : value)}");
                ToolTipService.SetToolTip(button, $"{address}  {value}");
                button.Click += ToggleCell;
                cellButtons.Add(address, button);
                AddPreviewElement(button, row, column);
            }
        }

        RefreshTargets();
        PreviewGrid.Visibility = Visibility.Visible;
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private void AddPreviewElement(FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        PreviewGrid.Children.Add(element);
    }

    private void ToggleCell(object sender, RoutedEventArgs args)
    {
        if (!ViewModel.CanInteract)
            return;

        var address = ((CellAddress)((Button)sender).Tag).ToString();
        var entries = TargetsBox.Text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (entries.RemoveAll(entry => entry.Equals(address, StringComparison.OrdinalIgnoreCase)) == 0)
            entries.Add(address);
        TargetsBox.Text = string.Join(", ", entries);
    }

    private void TargetsChanged(object sender, RoutedEventArgs args)
    {
        RefreshTargets();
        if (AnalysisStatus is not null && AnalysisResults is not null)
            ClearAnalysis();
    }

    private async void AnalyzeClicked(object sender, RoutedEventArgs args) => await RunAnalysisAsync(false);
    private async void CreateJobClicked(object sender, RoutedEventArgs args) => await RunAnalysisAsync(true);

    private async Task RunAnalysisAsync(bool save)
    {
        if (SheetPicker.SelectedItem is not Worksheet sheet || WorkbookContent.Visibility != Visibility.Visible)
            return;

        ClearAnalysis();
        try
        {
            AnalysisStatus.Text = "Analyzing selected text cells…";
            var recipe = ReadRecipe();
            if (await ViewModel.AnalyzeAsync(sheet, recipe, save) is not { } result)
                return;

            AnalysisStatus.Text = $"{result.Inspected:N0} text cells inspected · {result.Automatic:N0} automatic · {result.Review:N0} for review · " +
                $"{(result.Inspected - result.Automatic - result.Review):N0} unchanged" +
                (result.Automatic + result.Review > result.Examples.Count ? $" · First {result.Examples.Count} changes shown" : "");
            AnalysisResults.ItemsSource = result.Examples;
            if (result.Job is { } job)
                JobCreated?.Invoke(job.Id);
        }
        catch (OperationCanceledException)
        {
            AnalysisStatus.Text = "Analysis cancelled.";
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException)
        {
            AnalysisStatus.Text = exception.Message;
        }
        catch (Exception exception)
        {
            ViewModel.ShowFileError(exception);
            AnalysisStatus.Text = ViewModel.Message;
        }
    }

    private void CancelAnalysisClicked(object sender, RoutedEventArgs args) => ViewModel.CancelAnalysis();

    private void ClearAnalysis()
    {
        AnalysisStatus.Text = "";
        AnalysisResults.ItemsSource = null;
        if (DuplicateResults is not null)
        {
            DuplicateResults.ItemsSource = null;
            DuplicateResults.Visibility = Visibility.Collapsed;
        }
        if (BatchResults is not null)
        {
            BatchResults.ItemsSource = null;
            BatchResults.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshTargets()
    {
        if (TargetSummary is null || TargetsBox is null || ExcludeHeader is null)
            return;

        WorkbookTargets? targets = null;
        var summary = "";
        try
        {
            if (TargetsBox.Text.Trim().Length != 0)
                targets = WorkbookTargets.Parse(TargetsBox.Text, ExcludeHeader.IsChecked == true);
        }
        catch (FormatException error)
        {
            summary = error.Message;
        }

        var selectedCount = 0;
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        foreach (var (address, button) in cellButtons)
        {
            bool selected = targets?.Contains(address) == true;
            if (selected)
                selectedCount++;
            button.BorderBrush = selected ? accent : (Brush)Application.Current.Resources["BorderBrush"];
            AutomationProperties.SetItemStatus(button, selected ? "In scope" : "Outside scope");
        }

        TargetSummary.Text = targets is null ? summary : $"{selectedCount} cells in the visible preview are in scope.";
    }

    public sealed record CollectionChoice(string Label, CorrectionCollection? Collection);
    public sealed record QueuedFile(string Name, string Path);
}

using DataProcessor.Workbooks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace DataProcessor.Desktop;

public sealed partial class WorkbookImportView : UserControl
{
    private readonly WindowId owner;
    private readonly Dictionary<CellAddress, Button> cellButtons = [];
    private bool updatingSheets;

    public WorkbookImportView(WorkbookImportViewModel viewModel, WindowId owner)
    {
        ViewModel = viewModel;
        this.owner = owner;
        InitializeComponent();
    }

    public WorkbookImportViewModel ViewModel { get; }

    private async void BrowseFiles(object sender, RoutedEventArgs args)
    {
        try
        {
            var picker = new FileOpenPicker(owner);
            picker.FileTypeFilter.Add(".xlsx");
            picker.FileTypeFilter.Add(".xlsm");
            picker.FileTypeFilter.Add(".csv");
            if (await picker.PickSingleFileAsync() is { } file)
                await OpenWorkbookAsync(file.Path);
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
            if (files.Count == 1 && files[0] is StorageFile file)
                await OpenWorkbookAsync(file.Path);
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

    private async Task OpenWorkbookAsync(string path)
    {
        if (await ViewModel.ImportAsync(path) is not { } preview || ViewModel.Workbook is not { } workbook)
            return;

        WorkbookLabel.Text = workbook.FileName;
        WorkbookDetails.Text = $"{workbook.Size:N0} bytes" + (workbook.HasMacros ? " · Macro-enabled Excel workbook" : "");
        updatingSheets = true;
        SheetPicker.ItemsSource = workbook.Worksheets;
        SheetPicker.SelectedItem = WorkbookImportViewModel.DefaultWorksheet(workbook);
        updatingSheets = false;
        TargetsBox.Text = "";
        PreviewPanel.Visibility = Visibility.Visible;
        RenderPreview(preview);
    }

    private async void SheetChanged(object sender, SelectionChangedEventArgs args)
    {
        if (updatingSheets || SheetPicker.SelectedItem is not Worksheet sheet)
            return;

        TargetsBox.Text = "";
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
        var address = ((CellAddress)((Button)sender).Tag).ToString();
        var entries = TargetsBox.Text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        if (entries.RemoveAll(entry => entry.Equals(address, StringComparison.OrdinalIgnoreCase)) == 0)
            entries.Add(address);
        TargetsBox.Text = string.Join(", ", entries);
    }

    private void TargetsChanged(object sender, RoutedEventArgs args) => RefreshTargets();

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
}

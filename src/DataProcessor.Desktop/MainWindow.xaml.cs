using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DataProcessor.Storage;
using DataProcessor.Workbooks;
using Windows.Graphics;

namespace DataProcessor.Desktop;

public sealed partial class MainWindow : Window
{
    private readonly Diagnostics diagnostics;
    private readonly WorkbookExplorerService explorer;
    private bool loaded;

    public MainWindow(ShellViewModel viewModel, WorkbookImportViewModel importViewModel, Diagnostics diagnostics,
        WorkbookExplorerService explorer, LocalStore store, WorkbookReader reader)
    {
        ViewModel = viewModel;
        this.diagnostics = diagnostics;
        this.explorer = explorer;
        InitializeComponent();
        ImportPanel.Content = new WorkbookImportView(importViewModel, AppWindow.Id, explorer);
        DictionaryPanel.Content = new DictionaryView(AppWindow.Id, store, reader, explorer, diagnostics);
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(StudioTitleBar);
        }
        else
        {
            StudioTitleBar.Visibility = Visibility.Collapsed;
        }

        AppWindow.Resize(new SizeInt32(1120, 740));
    }

    public ShellViewModel ViewModel { get; }

    public string VersionText => $"Version {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";

    private async void RootLoaded(object sender, RoutedEventArgs args)
    {
        if (loaded)
            return;

        loaded = true;
        Navigation.SelectedItem = DashboardItem;
        await ViewModel.LoadAsync();
    }

    private async void NavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var target = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        DashboardPanel.Visibility = target == "dashboard" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = target == "settings" ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = target == "about" ? Visibility.Visible : Visibility.Collapsed;
        ImportPanel.Visibility = target == "import" ? Visibility.Visible : Visibility.Collapsed;
        DictionaryPanel.Visibility = target == "dictionary" ? Visibility.Visible : Visibility.Collapsed;
        if (target == "import" && ImportPanel.Content is WorkbookImportView import)
            await import.RefreshCollectionsAsync();
        if (target == "dictionary" && DictionaryPanel.Content is DictionaryView dictionary)
            await dictionary.LoadAsync();
    }

    private void OpenImport(object sender, RoutedEventArgs args) => Navigation.SelectedItem = ImportItem;

    private async void ChooseExportFolder(object sender, RoutedEventArgs args)
    {
        var button = (Button)sender;
        try
        {
            button.IsEnabled = false;
            var folders = await explorer.PickAsync(AppWindow.Id, new ExplorerRequest("Choose default export folder", [],
                Folder: true, InitialDirectory: ViewModel.ExportDirectory));
            if (folders.Count > 0)
                await ViewModel.SaveExportDirectoryAsync(folders[0]);
        }
        catch (Exception exception)
        {
            diagnostics.Error("Choose export folder", exception);
            var dialog = new ContentDialog
            {
                XamlRoot = button.XamlRoot,
                Title = "Folder picker unavailable",
                Content = "Data Processor could not open the Windows folder picker.",
                CloseButtonText = "Close"
            };
            await dialog.ShowAsync();
        }
        finally
        {
            button.IsEnabled = ViewModel.IsReady;
        }
    }
}

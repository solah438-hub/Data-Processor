using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.Graphics;

namespace DataProcessor.Desktop;

public sealed partial class MainWindow : Window
{
    private readonly Diagnostics diagnostics;
    private bool loaded;

    public MainWindow(ShellViewModel viewModel, WorkbookImportViewModel importViewModel, Diagnostics diagnostics)
    {
        ViewModel = viewModel;
        this.diagnostics = diagnostics;
        InitializeComponent();
        ImportPanel.Content = new WorkbookImportView(importViewModel, AppWindow.Id);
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

    private void NavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var target = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        DashboardPanel.Visibility = target == "dashboard" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = target == "settings" ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = target == "about" ? Visibility.Visible : Visibility.Collapsed;
        ImportPanel.Visibility = target == "import" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OpenImport(object sender, RoutedEventArgs args) => Navigation.SelectedItem = ImportItem;

    private async void ChooseExportFolder(object sender, RoutedEventArgs args)
    {
        var button = (Button)sender;
        try
        {
            button.IsEnabled = false;
            var picker = new FolderPicker(AppWindow.Id);
            if (await picker.PickSingleFolderAsync() is { } result)
                await ViewModel.SaveExportDirectoryAsync(result.Path);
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

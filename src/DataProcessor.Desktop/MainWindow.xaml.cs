using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DataProcessor.Storage;
using DataProcessor.Workbooks;
using DataProcessor.Jobs;
using DataProcessor.Updates;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace DataProcessor.Desktop;

public sealed partial class MainWindow : Window
{
    private readonly Diagnostics diagnostics;
    private readonly WorkbookExplorerService explorer;
    private readonly JobWorkspaceViewModel jobsViewModel;
    private readonly StudioSettings settings;
    private readonly GitHubReleaseUpdater updater;
    private ProcessingJob? latestJob;
    private Guid? selectedJob;
    private bool loaded;

    public MainWindow(ShellViewModel viewModel, WorkbookImportViewModel importViewModel, Diagnostics diagnostics,
        WorkbookExplorerService explorer, LocalStore store, WorkbookReader reader, JobWorkspaceViewModel jobs,
        StudioSettings settings, ProcessingProfiles profiles, GitHubReleaseUpdater updater)
    {
        ViewModel = viewModel;
        this.diagnostics = diagnostics;
        this.explorer = explorer;
        jobsViewModel = jobs;
        this.settings = settings;
        this.updater = updater;
        InitializeComponent();
        WorkbookImportView import = StartView("workbook import", () => new WorkbookImportView(importViewModel, AppWindow.Id, explorer, settings));
        import.JobCreated += OpenReview;
        ImportPanel.Content = import;
        DictionaryPanel.Content = StartView("dictionary", () => new DictionaryView(AppWindow.Id, store, reader, explorer, diagnostics));
        JobPanel.Content = StartView("review centre", () => new JobWorkspaceView(jobs, explorer, viewModel, AppWindow.Id, settings));
        AdvancedSettings.Content = StartView("settings", () => new StudioSettingsView(settings, store, profiles, explorer, AppWindow.Id));
        settings.Changed += ApplyPreferences;
        var browse = new KeyboardAccelerator { Key = VirtualKey.O, Modifiers = VirtualKeyModifiers.Control };
        browse.Invoked += async (_, args) =>
        {
            args.Handled = true;
            Navigation.SelectedItem = ImportItem;
            await import.BrowseAsync();
        };
        MainRoot.KeyboardAccelerators.Add(browse);
        try
        {
            StudioMotion.AnimateNavigation(Navigation, settings);
            AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "DataProcessor.ico"));
        }
        catch (Exception error)
        {
            diagnostics.Error("Initialize navigation effects or window icon", error);
        }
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

        T StartView<T>(string name, Func<T> create)
        {
            try { return create(); }
            catch (Exception error)
            {
                diagnostics.Error($"Initialize {name} view", error);
                throw;
            }
        }
    }

    public ShellViewModel ViewModel { get; }

    public string VersionText => $"Version {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";

    private async void RootLoaded(object sender, RoutedEventArgs args)
    {
        if (loaded)
            return;

        loaded = true;
        await ViewModel.LoadAsync();
        try { await settings.LoadAsync(applyRetention: true); }
        catch (Exception error) { settings.Log("Load preferences", error); }
        Navigation.SelectedItem = settings.Current.StartupPage == 1 ? ImportItem : DashboardItem;
    }

    private async void NavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var target = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        DashboardPanel.Visibility = target == "dashboard" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = target == "settings" ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = target == "about" ? Visibility.Visible : Visibility.Collapsed;
        ImportPanel.Visibility = target == "import" ? Visibility.Visible : Visibility.Collapsed;
        DictionaryPanel.Visibility = target == "dictionary" ? Visibility.Visible : Visibility.Collapsed;
        JobPanel.Visibility = target is "review" or "history" or "reports" ? Visibility.Visible : Visibility.Collapsed;
        StudioMotion.Reveal(target switch
        {
            "dashboard" => DashboardPanel, "settings" => SettingsPanel, "about" => AboutPanel,
            "import" => ImportPanel, "dictionary" => DictionaryPanel, _ => JobPanel
        }, settings);
        if (target == "import" && ImportPanel.Content is WorkbookImportView import)
            await import.RefreshCollectionsAsync();
        if (target == "dictionary" && DictionaryPanel.Content is DictionaryView dictionary)
            await dictionary.LoadAsync();
        if (target == "dashboard")
            await RefreshDashboardAsync();
        if (target == "settings" && AdvancedSettings.Content is StudioSettingsView preferences)
            await preferences.RefreshAsync();
        if (JobPanel.Visibility == Visibility.Visible && JobPanel.Content is JobWorkspaceView jobs)
        {
            var page = target switch { "history" => JobPage.History, "reports" => JobPage.Reports, _ => JobPage.Review };
            var job = selectedJob;
            selectedJob = null;
            await jobs.OpenAsync(page, job);
        }
    }

    private void OpenReview(Guid id)
    {
        selectedJob = id;
        Navigation.SelectedItem = ReviewItem;
    }

    private async Task RefreshDashboardAsync()
    {
        try
        {
            var (metrics, latest) = await jobsViewModel.DashboardAsync();
            latestJob = latest;
            DashboardActivity.Text = metrics.Jobs == 0 ? "No processing jobs yet." :
                $"{metrics.Jobs:N0} saved jobs · {metrics.Inspected:N0} text cells inspected · {metrics.Automatic:N0} automatic decisions · {metrics.Pending:N0} pending review";
            LatestJobButton.Visibility = latest is null ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception exception)
        {
            DashboardActivity.Text = jobsViewModel.ShowError("Read dashboard activity", exception);
        }
    }

    private void ReviewLatest(object sender, RoutedEventArgs args)
    {
        if (latestJob is { } job)
            OpenReview(job.Id);
    }

    private void ApplyPreferences(StudioPreferences preferences)
    {
        PageSurface.Margin = preferences.Compact ? new Thickness(22, 18, 22, 24) : new Thickness(36, 32, 36, 40);
        DashboardArt.Visibility = preferences.Illustrations ? Visibility.Visible : Visibility.Collapsed;
        if (Application.Current.Resources["AccentBrush"] is SolidColorBrush brush)
            brush.Color = preferences.Accent switch
            {
                1 => Color.FromArgb(255, 118, 213, 254), 2 => Color.FromArgb(255, 255, 195, 112), _ => Color.FromArgb(255, 200, 243, 124)
            };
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

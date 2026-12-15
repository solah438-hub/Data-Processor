using DataProcessor.Jobs;
using DataProcessor.Storage;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DataProcessor.Desktop;

public sealed partial class StudioSettingsView : UserControl
{
    private readonly StudioSettings settings;
    private readonly LocalStore store;
    private readonly ProcessingProfiles profiles;
    private readonly WorkbookExplorerService explorer;
    private readonly WindowId owner;
    private bool working;

    public StudioSettingsView(StudioSettings settings, LocalStore store, ProcessingProfiles profiles, WorkbookExplorerService explorer, WindowId owner)
    {
        this.settings = settings;
        this.store = store;
        this.profiles = profiles;
        this.explorer = explorer;
        this.owner = owner;
        InitializeComponent();
    }

    public Task RefreshAsync() => RunAsync(FillAsync);

    private async Task FillAsync()
    {
        var current = settings.Current;
        var names = (await Task.Run(profiles.Read)).Select(profile => profile.Name).ToArray();
        DefaultProfile.ItemsSource = names;
        DefaultProfile.SelectedItem = names.FirstOrDefault(name => name == current.DefaultProfile) ?? names[0];
        StartupPage.SelectedIndex = current.StartupPage;
        ParallelJobs.Value = current.ParallelJobs;
        Accent.SelectedIndex = current.Accent;
        ConfirmExport.IsChecked = current.ConfirmExport;
        UseMotion.IsChecked = current.Motion;
        UseIllustrations.IsChecked = current.Illustrations;
        Compact.IsChecked = current.Compact;
        HistoryDays.Value = current.HistoryDays;
    }

    private async void SaveClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        await settings.SaveAsync(new StudioPreferences(StartupPage.SelectedIndex, DefaultProfile.SelectedItem as string ?? "Conservative",
            (int)ParallelJobs.Value, ConfirmExport.IsChecked == true, Accent.SelectedIndex, UseMotion.IsChecked == true,
            UseIllustrations.IsChecked == true, Compact.IsChecked == true, (int)HistoryDays.Value));
        SettingsStatus.Text = "Preferences saved.";
    });

    private async void CheckClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
        SettingsStatus.Text = await Task.Run(store.CheckIntegrity) ? "SQLite integrity and foreign-key checks passed." : "The database did not pass integrity checks.");

    private async void BackupClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var folders = await explorer.PickAsync(owner, new ExplorerRequest("Choose backup folder", [], Folder: true));
        if (folders.Count == 0)
            return;
        var path = Path.Combine(folders[0], $"Data-Processor-backup-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        await Task.Run(() => store.Backup(path));
        SettingsStatus.Text = $"Verified backup saved to {path}";
    });

    private async void RestoreClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var files = await explorer.PickAsync(owner, new ExplorerRequest("Select a Data Processor backup", [".db"]));
        if (files.Count == 0 || !await ConfirmAsync("Replace local application data?",
                "The app will save an emergency copy of the current database before restoring the selected backup.", "Restore"))
            return;
        var previous = await Task.Run(() => store.RestoreBackup(files[0]));
        await settings.LoadAsync();
        await FillAsync();
        SettingsStatus.Text = $"Database restored. The previous copy is saved at {previous}. Restart to refresh the export-folder preference.";
    });

    private async void ClearClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (!await ConfirmAsync("Clear saved job history?", "This removes saved jobs and their correction audits. Interrupted exports remain available for recovery. Workbooks and published outputs are kept.", "Clear history"))
            return;
        var count = await Task.Run(() => store.ClearHistory());
        SettingsStatus.Text = $"Removed {count:N0} completed job records.";
    });

    private async Task<bool> ConfirmAsync(string title, string detail, string button)
    {
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = detail,
            PrimaryButtonText = button, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (working)
            return;
        working = true;
        try { await action(); }
        catch (Exception error)
        {
            settings.Log("Manage workspace settings", error);
            SettingsStatus.Text = error is ArgumentException or InvalidDataException ? error.Message :
                "The settings operation did not complete. Check the file and folder permissions.";
        }
        finally { working = false; }
    }
}

using System.Diagnostics;
using DataProcessor.Updates;
using Microsoft.UI.Xaml;

namespace DataProcessor.Desktop;

public sealed partial class MainWindow
{
    private ReleaseUpdate? availableUpdate;
    private string? downloadedUpdate;
    private CancellationTokenSource? updateOperation;

    private async void CheckUpdatesClicked(object sender, RoutedEventArgs args) => await RunUpdateAsync(async token =>
    {
        availableUpdate = null;
        downloadedUpdate = null;
        UpdateStatus.Text = "Checking GitHub Releases…";
        var installed = typeof(MainWindow).Assembly.GetName().Version ?? new Version(1, 0, 0);
        availableUpdate = await updater.CheckAsync(installed, token);
        UpdateStatus.Text = availableUpdate is { } release ? $"Version {release.Version} is available." : "You have the latest published version.";
    });

    private async void DownloadUpdateClicked(object sender, RoutedEventArgs args) => await RunUpdateAsync(async token =>
    {
        if (availableUpdate is not { } release)
            return;
        downloadedUpdate = null;
        UpdateStatus.Text = "Downloading setup from GitHub…";
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Data Processor", "Updates");
        var progress = new Progress<int>(percentage =>
        {
            if (updateOperation is not null && !token.IsCancellationRequested)
                UpdateStatus.Text = $"Downloading setup from GitHub · {percentage}%";
        });
        downloadedUpdate = await updater.DownloadAsync(release, folder, progress, token);
        UpdateStatus.Text = "The download matches the SHA-256 checksum published by GitHub.";
    });

    private async void InstallUpdateClicked(object sender, RoutedEventArgs args) => await RunUpdateAsync(async token =>
    {
        if (availableUpdate is not { } release || downloadedUpdate is not { } path)
            return;
        if (!await GitHubReleaseUpdater.VerifyBeforeLaunchAsync(path, release, token))
            throw new InvalidDataException("The downloaded setup no longer matches the published checksum. Download it again.");
        var start = Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        start?.Dispose();
        UpdateStatus.Text = "Setup opened. Save any work you want to keep before continuing.";
    });

    private void CancelUpdateClicked(object sender, RoutedEventArgs args) => updateOperation?.Cancel();

    private async Task RunUpdateAsync(Func<CancellationToken, Task> action)
    {
        if (updateOperation is not null)
            return;
        using var operation = new CancellationTokenSource();
        updateOperation = operation;
        CheckUpdate.IsEnabled = DownloadUpdate.IsEnabled = InstallUpdate.IsEnabled = false;
        CancelUpdate.Visibility = Visibility.Visible;
        try { await action(operation.Token); }
        catch (OperationCanceledException) { UpdateStatus.Text = "The update request was cancelled or timed out."; }
        catch (Exception error)
        {
            diagnostics.Error("Check or install app update", error);
            UpdateStatus.Text = error is InvalidDataException ? error.Message : "The update could not be retrieved from GitHub.";
        }
        finally
        {
            updateOperation = null;
            CheckUpdate.IsEnabled = DownloadUpdate.IsEnabled = InstallUpdate.IsEnabled = true;
            DownloadUpdate.Visibility = availableUpdate is null ? Visibility.Collapsed : Visibility.Visible;
            InstallUpdate.Visibility = downloadedUpdate is null ? Visibility.Collapsed : Visibility.Visible;
            CancelUpdate.Visibility = Visibility.Collapsed;
        }
    }
}

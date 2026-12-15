using CommunityToolkit.Mvvm.ComponentModel;
using DataProcessor.Storage;

namespace DataProcessor.Desktop;

public sealed class ShellViewModel(LocalStore store, Diagnostics diagnostics) : ObservableObject
{
    private const string ExportDirectoryKey = "export_directory";
    private string exportDirectory = string.Empty;
    private string status = string.Empty;
    private bool isReady;

    public string ExportDirectory
    {
        get => exportDirectory;
        private set => SetProperty(ref exportDirectory, value);
    }

    public string Status
    {
        get => status;
        private set => SetProperty(ref status, value);
    }

    public bool IsReady
    {
        get => isReady;
        private set => SetProperty(ref isReady, value);
    }

    public async Task LoadAsync()
    {
        try
        {
            ExportDirectory = await Task.Run(() =>
            {
                store.Initialize();
                return store.GetSetting(ExportDirectoryKey) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            });
            IsReady = true;
        }
        catch (Exception exception)
        {
            diagnostics.Error("Open settings", exception);
            Status = "Local settings could not be loaded. Restart Data Processor to retry.";
        }
    }

    public async Task SaveExportDirectoryAsync(string path)
    {
        IsReady = false;
        try
        {
            await Task.Run(() => store.SaveSetting(ExportDirectoryKey, path));
            ExportDirectory = path;
            Status = "Export folder saved.";
        }
        catch (Exception exception)
        {
            diagnostics.Error("Save export folder", exception);
            Status = "The export folder could not be saved.";
        }
        finally
        {
            IsReady = true;
        }
    }
}

using System.Text.Json;
using DataProcessor.Storage;

namespace DataProcessor.Desktop;

public sealed record StudioPreferences(int StartupPage = 0, string DefaultProfile = "Conservative", int ParallelJobs = 1,
    bool ConfirmExport = true, int Accent = 0, bool Motion = true, bool Illustrations = true, bool Compact = false, int HistoryDays = 0);

public sealed class StudioSettings(LocalStore store, Diagnostics diagnostics)
{
    public StudioPreferences Current { get; private set; } = new();
    public event Action<StudioPreferences>? Changed;

    public async Task LoadAsync(bool applyRetention = false)
    {
        var settings = await Task.Run(() =>
        {
            store.Initialize();
            var raw = store.GetSetting("studio_preferences");
            var loaded = raw is null ? new StudioPreferences() : JsonSerializer.Deserialize<StudioPreferences>(raw) ?? new StudioPreferences();
            if (applyRetention && loaded.HistoryDays is > 0 and <= 3650)
                store.ClearHistory(DateTimeOffset.UtcNow.AddDays(-loaded.HistoryDays));
            return loaded;
        });
        Current = settings;
        Changed?.Invoke(settings);
    }

    public async Task SaveAsync(StudioPreferences settings)
    {
        if (settings.ParallelJobs is < 1 or > 4 || settings.HistoryDays is < 0 or > 3650 ||
            settings.StartupPage is < 0 or > 1 || settings.Accent is < 0 or > 2)
            throw new ArgumentException("Use 1–4 parallel jobs and a history retention period from 0 to 3,650 days.");
        await Task.Run(() => store.SaveSetting("studio_preferences", JsonSerializer.Serialize(settings)));
        Current = settings;
        Changed?.Invoke(settings);
    }

    public void Log(string operation, Exception error) => diagnostics.Error(operation, error);
}

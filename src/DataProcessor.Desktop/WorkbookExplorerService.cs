using System.Text.Json;
using DataProcessor.Storage;
using Microsoft.UI;

namespace DataProcessor.Desktop;

public sealed record ExplorerRequest(string Title, IReadOnlyList<string> Extensions, bool Multiple = false, bool Folder = false,
    string? InitialDirectory = null);

public sealed class WorkbookExplorerService(LocalStore store, Diagnostics diagnostics, StudioSettings settings)
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<IReadOnlyList<string>> PickAsync(WindowId owner, ExplorerRequest request)
    {
        if (!await gate.WaitAsync(0))
            return [];

        try
        {
            var preferences = await Task.Run(LoadPreferences);
            var window = new WorkbookExplorerWindow(owner, request, preferences, diagnostics, settings.Current.Illustrations);
            var result = await window.PickAsync();
            await Task.Run(() => SavePreferences(preferences));
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    private ExplorerPreferences LoadPreferences()
    {
        try
        {
            store.Initialize();
            var json = store.GetSetting("workbook_explorer");
            return json is null ? new ExplorerPreferences() : JsonSerializer.Deserialize<ExplorerPreferences>(json) ?? new ExplorerPreferences();
        }
        catch (Exception exception)
        {
            diagnostics.Error("Read explorer preferences", exception);
            return new ExplorerPreferences();
        }
    }

    private void SavePreferences(ExplorerPreferences preferences)
    {
        try
        {
            store.SaveSetting("workbook_explorer", JsonSerializer.Serialize(preferences));
        }
        catch (Exception exception)
        {
            diagnostics.Error("Save explorer preferences", exception);
        }
    }
}

public sealed class ExplorerPreferences
{
    public List<string> Favorites { get; init; } = [];
    public List<string> Recent { get; init; } = [];
    public bool UseGrid { get; set; }
}

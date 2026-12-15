using System.Text;
using DataProcessor.Cleaning;
using DataProcessor.Storage;
using DataProcessor.Workbooks;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DataProcessor.Desktop;

public sealed partial class DictionaryView : UserControl
{
    private readonly WindowId owner;
    private readonly LocalStore store;
    private readonly WorkbookReader reader;
    private readonly WorkbookExplorerService explorer;
    private readonly Diagnostics diagnostics;
    private string? previousName;
    private bool loaded;
    private bool working;

    public DictionaryView(WindowId owner, LocalStore store, WorkbookReader reader, WorkbookExplorerService explorer, Diagnostics diagnostics)
    {
        this.owner = owner;
        this.store = store;
        this.reader = reader;
        this.explorer = explorer;
        this.diagnostics = diagnostics;
        InitializeComponent();
    }

    public Task LoadAsync() => loaded ? Task.CompletedTask : RunAsync(async () =>
    {
        await Task.Run(store.Initialize);
        await RefreshAsync(null);
        loaded = true;
    });

    private async Task RefreshAsync(string? name)
    {
        var items = await Task.Run(store.LoadCollections);
        Collections.ItemsSource = items;
        Collections.SelectedItem = items.FirstOrDefault(item => item.Name == name);
    }

    private void CollectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (Collections.SelectedItem is CorrectionCollection collection)
            Fill(collection);
    }

    private void Fill(CorrectionCollection? collection)
    {
        previousName = collection?.Name;
        CollectionName.Text = collection?.Name ?? "";
        WordsBox.Text = collection is null ? "" : string.Join(Environment.NewLine, collection.Words);
        RulesBox.Text = collection is null ? "" : string.Join(Environment.NewLine, collection.Replacements.Select(rule => $"{rule.Original} => {rule.Replacement}"));
        DeleteButton.IsEnabled = collection is not null;
        EditorStatus.Text = "";
    }

    private void NewClicked(object sender, RoutedEventArgs args)
    {
        Collections.SelectedItem = null;
        Fill(null);
        CollectionName.Focus(FocusState.Programmatic);
    }

    private CorrectionCollection ReadEditor()
    {
        var rules = Lines(RulesBox.Text).Select(line =>
        {
            var separator = line.IndexOf("=>", StringComparison.Ordinal);
            if (separator < 0)
                throw new ArgumentException("Use incorrect => correct for each replacement rule.");
            return new ReplacementRule(line[..separator].Trim(), line[(separator + 2)..].Trim());
        }).ToArray();
        var collection = new CorrectionCollection(CollectionName.Text.Trim(), Lines(WordsBox.Text).Distinct(StringComparer.Ordinal).ToArray(), rules);
        CleaningEngine.ValidateCollection(collection);
        return collection;
    }

    private async void SaveClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var collection = ReadEditor();
        var previous = previousName;
        await Task.Run(() => store.SaveCollection(collection, previous));
        await RefreshAsync(collection.Name);
        EditorStatus.Text = "Collection saved.";
    });

    private async void DeleteClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        if (previousName is not { } name)
            return;

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete this collection?",
            Content = name,
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        await Task.Run(() => store.DeleteCollection(name));
        await RefreshAsync(null);
        Fill(null);
        EditorStatus.Text = "Collection deleted.";
    });

    private async void ImportClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var files = await explorer.PickAsync(owner, new ExplorerRequest("Import dictionary entries", [".txt", ".csv", ".xlsx", ".xlsm"]));
        if (files.Count == 0)
            return;

        var imported = await Task.Run(() => ReadImport(files[0]));
        var words = Lines(WordsBox.Text).Concat(imported.Words).Distinct(StringComparer.Ordinal).ToArray();
        var rules = Lines(RulesBox.Text).Concat(imported.Replacements.Select(rule => $"{rule.Original} => {rule.Replacement}")).Distinct(StringComparer.Ordinal).ToArray();
        if (words.Length > 20_000 || rules.Length > 20_000)
            throw new ArgumentException("This import exceeds 20,000 words or rules. Import a smaller collection.");

        WordsBox.Text = string.Join(Environment.NewLine, words);
        RulesBox.Text = string.Join(Environment.NewLine, rules);
        if (CollectionName.Text.Trim().Length == 0)
            CollectionName.Text = Path.GetFileNameWithoutExtension(files[0]);
        EditorStatus.Text = $"Imported {imported.Words.Count:N0} words and {imported.Replacements.Count:N0} rules. Save to keep these changes.";
    });

    private CorrectionCollection ReadImport(string path)
    {
        IReadOnlyList<string> words;
        var rules = new List<ReplacementRule>();
        if (Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            if (new FileInfo(path).Length > 8 * 1024 * 1024)
                throw new ArgumentException("The text dictionary is too large. Import a file up to 8 MB.");
            words = Lines(File.ReadAllText(path, new UTF8Encoding(false, true))).Take(20_001).ToArray();
        }
        else
        {
            var workbook = reader.Inspect(path);
            var sheet = WorkbookImportViewModel.DefaultWorksheet(workbook);
            var targets = WorkbookTargets.Parse("A:C", excludeHeader: false);
            var rows = reader.ReadSelectedText(workbook, sheet, targets, includeHidden: false, CancellationToken.None)
                .GroupAdjacentRows().Take(40_002).ToArray();
            if (rows.Length > 40_001)
                throw new ArgumentException("The imported table exceeds 40,001 rows. Import a smaller collection.");
            var ownFormat = rows.Length > 0 && rows[0].GetValueOrDefault(1) == "kind" &&
                rows[0].GetValueOrDefault(2) == "value" && rows[0].GetValueOrDefault(3) == "replacement";
            if (ownFormat)
            {
                words = rows.Skip(1).Where(row => row.GetValueOrDefault(1) == "word")
                    .Select(row => row.GetValueOrDefault(2, "")).ToArray();
                rules.AddRange(rows.Skip(1).Where(row => row.GetValueOrDefault(1) == "rule")
                    .Select(row => new ReplacementRule(row.GetValueOrDefault(2, ""), row.GetValueOrDefault(3, ""))));
            }
            else
                words = rows.Select(row => row.GetValueOrDefault(1, "").Trim()).Where(value => value.Length > 0).ToArray();
        }

        var result = new CorrectionCollection("Import", words, rules);
        CleaningEngine.ValidateCollection(result);
        return result;
    }

    private async void ExportClicked(object sender, RoutedEventArgs args) => await RunAsync(async () =>
    {
        var collection = ReadEditor();
        var folders = await explorer.PickAsync(owner, new ExplorerRequest("Export dictionary to folder", [], Folder: true));
        if (folders.Count == 0)
            return;

        var invalid = Path.GetInvalidFileNameChars();
        var safeName = string.Concat(collection.Name.Select(character => invalid.Contains(character) ? '_' : character)).Trim(' ', '.');
        var name = $"Dictionary-{safeName}.csv";
        await Task.Run(() => WriteExport(Path.Combine(folders[0], name), collection));
        EditorStatus.Text = $"Exported {name}.";
    });

    private static void WriteExport(string path, CorrectionCollection collection)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new StreamWriter(temporary, append: false, new UTF8Encoding(true)))
            {
                file.WriteLine("kind,value,replacement");
                foreach (var word in collection.Words)
                    file.WriteLine($"word,{Quote(word)},");
                foreach (var rule in collection.Replacements)
                    file.WriteLine($"rule,{Quote(rule.Original)},{Quote(rule.Replacement)}");
            }

            File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (working)
            return;
        working = true;
        Editor.IsHitTestVisible = false;
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            EditorStatus.Text = exception.Message;
        }
        catch (Exception exception)
        {
            diagnostics.Error("Manage correction collection", exception);
            EditorStatus.Text = exception is IOException
                ? "The file is unavailable, locked, or already exists at the selected destination."
                : "The correction dictionary operation could not be completed.";
        }
        finally
        {
            Editor.IsHitTestVisible = true;
            working = false;
        }
    }

    private static string[] Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}

internal static class DictionaryImportRows
{
    internal static IEnumerable<IReadOnlyDictionary<int, string>> GroupAdjacentRows(this IEnumerable<WorkbookTextCell> cells)
    {
        var current = new Dictionary<int, string>();
        var row = -1;
        foreach (var cell in cells)
        {
            if (current.Count != 0 && row != cell.Address.Row)
            {
                yield return current;
                current = [];
            }

            row = cell.Address.Row;
            current.TryAdd(cell.Address.Column, cell.Text);
        }

        if (current.Count > 0)
            yield return current;
    }
}

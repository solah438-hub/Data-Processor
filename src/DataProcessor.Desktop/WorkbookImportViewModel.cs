using CommunityToolkit.Mvvm.ComponentModel;
using DataProcessor.Workbooks;
using DataProcessor.Cleaning;
using DataProcessor.Storage;

namespace DataProcessor.Desktop;

public sealed record CellChange(string Address, string Original, string Proposed, string Decision, string Confidence, string Reason);
public sealed record CleaningPreview(int Inspected, int Automatic, int Review, IReadOnlyList<CellChange> Examples);

public sealed class WorkbookImportViewModel(WorkbookReader reader, Diagnostics diagnostics, LocalStore store) : ObservableObject
{
    private bool busy;
    private string message = "";
    private WorkbookInfo? workbook;
    private CancellationTokenSource? analysis;

    public bool CanInteract => !busy;
    public bool CanCancel => analysis is { IsCancellationRequested: false };
    public bool IsAnalyzing => analysis is not null;
    public WorkbookInfo? Workbook => workbook;
    public string Message
    {
        get => message;
        private set => SetProperty(ref message, value);
    }

    public async Task<IReadOnlyList<PreviewCell>?> ImportAsync(string path)
    {
        if (busy)
            return null;

        SetBusy(true);
        try
        {
            var (imported, preview) = await Task.Run(() =>
            {
                var info = reader.Inspect(path);
                return (info, reader.ReadPreview(info, DefaultWorksheet(info), CancellationToken.None));
            });
            workbook = imported;
            return preview;
        }
        catch (Exception exception)
        {
            ShowFileError(exception);
            return null;
        }
        finally
        {
            SetBusy(false);
        }
    }

    public async Task<IReadOnlyList<PreviewCell>?> ReadSheetAsync(Worksheet worksheet)
    {
        if (busy || workbook is not { } imported)
            return null;

        SetBusy(true);
        try
        {
            return await Task.Run(() => reader.ReadPreview(imported, worksheet, CancellationToken.None));
        }
        catch (Exception exception)
        {
            ShowFileError(exception);
            return null;
        }
        finally
        {
            SetBusy(false);
        }
    }

    public static Worksheet DefaultWorksheet(WorkbookInfo imported) =>
        imported.Worksheets.FirstOrDefault(sheet => !sheet.Hidden) ?? imported.Worksheets[0];

    public Task<IReadOnlyList<CorrectionCollection>> LoadCollectionsAsync() => Task.Run(() =>
    {
        store.Initialize();
        return store.LoadCollections();
    });

    public async Task<CleaningPreview?> AnalyzeAsync(Worksheet worksheet, WorkbookTargets targets, bool includeHidden,
        CleaningOptions options, CorrectionCollection? collection)
    {
        if (busy || workbook is not { } imported)
            return null;

        using var operation = new CancellationTokenSource();
        analysis = operation;
        SetBusy(true);
        try
        {
            return await Task.Run(() =>
            {
                var engine = new CleaningEngine(options, collection);
                var inspected = 0;
                var automatic = 0;
                var review = 0;
                var examples = new List<CellChange>();
                var cache = new Dictionary<string, CleaningResult>(StringComparer.Ordinal);
                foreach (var cell in reader.ReadSelectedText(imported, worksheet, targets, includeHidden, operation.Token))
                {
                    operation.Token.ThrowIfCancellationRequested();
                    inspected++;
                    if (!cache.TryGetValue(cell.Text, out var result))
                    {
                        result = engine.Analyze(cell.Text);
                        if (cache.Count < 4096 && cell.Text.Length <= 160)
                            cache.Add(cell.Text, result);
                    }

                    if (result.Decision == CleaningDecision.Unchanged)
                        continue;
                    if (result.Decision == CleaningDecision.Automatic)
                        automatic++;
                    else
                        review++;

                    if (examples.Count < 100)
                        examples.Add(new CellChange(cell.Address.ToString(), result.Original, result.Suggestion ?? result.Cleaned,
                            result.Decision == CleaningDecision.Automatic ? "Automatic" : "Review", result.Confidence?.ToString("P0") ?? "",
                            result.Reason));
                }

                return new CleaningPreview(inspected, automatic, review, examples);
            }, operation.Token);
        }
        finally
        {
            analysis = null;
            SetBusy(false);
        }
    }

    public void CancelAnalysis()
    {
        analysis?.Cancel();
        OnPropertyChanged(nameof(CanCancel));
    }

    public void ShowFileError(Exception exception)
    {
        diagnostics.Error("Open workbook preview", exception);
        Message = exception switch
        {
            UnauthorizedAccessException => "Windows denied access to the file.",
            FileNotFoundException or DirectoryNotFoundException => "The workbook is no longer available at that location.",
            InvalidDataException => "The workbook is damaged, encrypted, or uses a format this preview cannot read.",
            IOException => "The workbook could not be read. Close it in other apps if it is locked and try again.",
            NotSupportedException => "Choose an XLSX, XLSM or CSV file.",
            _ => "Data Processor could not read the workbook. Check the file format or try a different file."
        };
    }

    private void SetBusy(bool value)
    {
        busy = value;
        if (value)
            Message = "";
        OnPropertyChanged(nameof(CanInteract));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(IsAnalyzing));
    }
}

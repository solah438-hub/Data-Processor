using CommunityToolkit.Mvvm.ComponentModel;
using DataProcessor.Workbooks;
using DataProcessor.Cleaning;
using DataProcessor.Storage;
using DataProcessor.Jobs;

namespace DataProcessor.Desktop;

public sealed class WorkbookImportViewModel(WorkbookReader reader, Diagnostics diagnostics, LocalStore store, JobProcessor processor,
    ProcessingProfiles profiles, BatchProcessor batch, DuplicateAnalyzer duplicates) : ObservableObject
{
    private bool busy;
    private string message = "";
    private WorkbookInfo? workbook;
    private CancellationTokenSource? analysis;
    private string progressText = "";

    public bool CanInteract => !busy;
    public bool CanCancel => analysis is { IsCancellationRequested: false };
    public bool IsAnalyzing => analysis is not null;
    public WorkbookInfo? Workbook => workbook;
    public string ProgressText
    {
        get => progressText;
        private set => SetProperty(ref progressText, value);
    }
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

    public Task<IReadOnlyList<ProcessingProfile>> ProfilesAsync() => Task.Run(profiles.Read);
    public Task SaveProfileAsync(ProcessingProfile profile) => Task.Run(() => profiles.Save(profile));
    public Task DeleteProfileAsync(string name) => Task.Run(() => profiles.Delete(name));

    public Task<BatchResult> BatchAsync(IReadOnlyList<string> files, Worksheet sheet, JobRecipe recipe, int workers) =>
        DoWorkAsync("Preparing batch…", (token, report) => batch.Process(files, sheet.Name, recipe, workers, token,
            new Progress<BatchItem>(item => report.Report($"{item.FileName} · {item.Status}"))));

    public Task<DuplicateScan> DuplicatesAsync(Worksheet sheet, JobRecipe recipe) =>
        DoWorkAsync("Finding duplicates…", (token, _) =>
            duplicates.Read(workbook ?? throw new InvalidOperationException("Import a workbook first."), sheet, recipe, token));

    private async Task<T> DoWorkAsync<T>(string message, Func<CancellationToken, IProgress<string>, T> run)
    {
        if (busy)
            throw new InvalidOperationException("Another workbook operation is running.");
        using var operation = new CancellationTokenSource();
        analysis = operation;
        SetBusy(true);
        ProgressText = message;
        try
        {
            var progress = new Progress<string>(text => { if (analysis == operation) ProgressText = text; });
            return await Task.Run(() => run(operation.Token, progress));
        }
        finally
        {
            analysis = null;
            ProgressText = "";
            SetBusy(false);
        }
    }

    public async Task<JobAnalysis?> AnalyzeAsync(Worksheet worksheet, JobRecipe recipe, bool save)
    {
        if (busy || workbook is not { } imported)
            return null;

        using var operation = new CancellationTokenSource();
        analysis = operation;
        SetBusy(true);
        ProgressText = save ? "Preparing job…" : "Preparing preview…";
        try
        {
            var progress = new Progress<JobProgress>(item =>
            {
                if (analysis == operation)
                    ProgressText = $"{item.Worksheet} · {item.Address} · {item.Inspected:N0} inspected · {item.Automatic:N0} automatic · {item.Review:N0} to review";
            });
            return await Task.Run(() => processor.Analyze(imported, worksheet, recipe, save, operation.Token, progress), operation.Token);
        }
        finally
        {
            analysis = null;
            ProgressText = "";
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

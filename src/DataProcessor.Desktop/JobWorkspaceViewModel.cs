using DataProcessor.Jobs;
using DataProcessor.Storage;

namespace DataProcessor.Desktop;

public sealed class JobWorkspaceViewModel(LocalStore store, JobExportService exports, JobReportWriter reports, Diagnostics diagnostics)
{
    public Task<IReadOnlyList<ProcessingJob>> ListAsync() => Task.Run(() =>
    {
        store.Initialize();
        return store.ListJobs();
    });

    public Task<(DashboardMetrics Metrics, ProcessingJob? Latest)> DashboardAsync() => Task.Run(() =>
    {
        store.Initialize();
        return (store.GetDashboardMetrics(), store.ListJobs().FirstOrDefault());
    });

    public Task<JobSummary> SummaryAsync(Guid jobId) => Task.Run(() => store.GetSummary(jobId));

    public Task<IReadOnlyList<JobCorrection>> CorrectionsAsync(Guid jobId, ReviewStatus? status, string search, int page, int confidence) =>
        Task.Run(() => store.ReadCorrections(jobId, status, search, page * 100, 100, confidence));

    public Task<IReadOnlyList<CorrectionEvent>> AuditAsync(Guid jobId) => Task.Run(() => store.ReadAudit(jobId));
    public Task<IReadOnlyList<ExportJournal>> ExportsAsync(Guid jobId) => Task.Run(() => store.ReadExports(jobId));
    public Task<int> ReviewAsync(Guid id, string address, ReviewAction action, string? text, bool identical) =>
        Task.Run(() => store.Review(id, address, action, text, identical));
    public Task<int> AcceptHighAsync(Guid id) => Task.Run(() => store.AcceptHighConfidence(id));
    public Task<bool> UndoAsync(Guid id) => Task.Run(() => store.UndoReview(id));
    public Task RollBackAsync(Guid id, bool rollBack) => Task.Run(() => store.SetRolledBack(id, rollBack));
    public Task<ExportJournal> ExportAsync(Guid id, string output, CancellationToken token) => Task.Run(() => exports.Export(id, output, token), token);
    public Task<ExportJournal> RecoverAsync(Guid id, Guid export, CancellationToken token) => Task.Run(() => exports.Recover(id, export, token), token);
    public Task AbandonAsync(Guid id, Guid export) => Task.Run(() => exports.Abandon(id, export));
    public Task ReportAsync(Guid id, string path) => Task.Run(() => reports.Write(id, path));

    public Task<IReadOnlyList<DataProcessor.Cleaning.CorrectionCollection>> CollectionsAsync() => Task.Run(store.LoadCollections);

    public Task AddTermAsync(string name, string value) => Task.Run(() =>
    {
        var collection = store.LoadCollections().SingleOrDefault(item => item.Name == name)
            ?? throw new InvalidOperationException("That dictionary collection no longer exists.");
        store.SaveCollection(collection with { Words = collection.Words.Append(value).Distinct(StringComparer.Ordinal).ToArray() }, name);
    });

    public string ShowError(string operation, Exception error)
    {
        diagnostics.Error(operation, error);
        return error switch
        {
            UnauthorizedAccessException => "Windows denied access to that file or folder.",
            FileNotFoundException => "The original workbook or a recovery file is missing from its saved location.",
            OperationCanceledException => "Operation cancelled. Open Job history to check for a recoverable export.",
            ArgumentException or InvalidOperationException or IOException or NotSupportedException when
                error.Source?.StartsWith("DataProcessor.", StringComparison.Ordinal) == true => error.Message,
            IOException => "The file is locked, unavailable, or already exists. No existing workbook was overwritten.",
            _ => "The operation could not be completed. Check the saved job and try again."
        };
    }
}

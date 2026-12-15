using DataProcessor.Storage;
using DataProcessor.Workbooks;

namespace DataProcessor.Jobs;

public sealed class JobExportService(LocalStore store, WorkbookExporter exporter)
{
    public ExportJournal Export(Guid jobId, string destination, CancellationToken token = default)
    {
        var snapshot = store.LoadReport(jobId);
        var output = Path.GetFullPath(destination);
        if (File.Exists(output) || Directory.Exists(output))
            throw new IOException("An item already exists at the output location. Choose a different filename.");
        var edits = Edits(snapshot);
        var journal = store.BeginExport(jobId, snapshot.Summary.Job.Revision, output, edits.Length);
        return InExportLock(journal.Id, () => StageAndPublish(journal, snapshot.Summary.Job, edits, token));
    }

    public ExportJournal Recover(Guid jobId, Guid exportId, CancellationToken token = default) => InExportLock(exportId, () =>
    {
        var journal = FindExport(jobId, exportId);
        if (journal.State == ExportState.Published)
            return journal;
        if (journal.State == ExportState.Abandoned)
            throw new InvalidOperationException("This export was abandoned. Start a new export.");

        if (journal.State == ExportState.Verified)
        {
            if (File.Exists(journal.Destination))
                return ReconcilePublished(journal, token);
            return Publish(journal, token);
        }

        if (File.Exists(journal.Destination))
            throw new IOException("An item already exists at the destination. It will not be replaced.");
        var snapshot = store.LoadReport(jobId);
        if (snapshot.Summary.Job.Revision != journal.Revision)
            throw new InvalidOperationException("Review decisions changed after this export started. Discard its staging file and start a new export.");
        File.Delete(journal.StagePath);
        return StageAndPublish(journal, snapshot.Summary.Job, Edits(snapshot), token);
    });

    public void Abandon(Guid jobId, Guid exportId) => InExportLock(exportId, () =>
    {
        var journal = FindExport(jobId, exportId);
        if (journal.State is not (ExportState.Writing or ExportState.Verified))
            throw new InvalidOperationException("This export has already finished.");
        if (journal.State == ExportState.Verified && File.Exists(journal.Destination) &&
            WorkbookExporter.HashFile(journal.Destination) == journal.Sha256)
        {
            ReconcilePublished(journal, CancellationToken.None);
            return true;
        }

        File.Delete(journal.StagePath);
        store.UpdateExport(exportId, journal.State, ExportState.Abandoned);
        return true;
    });

    public static string SuggestedName(ProcessingJob job) => Path.GetFileNameWithoutExtension(job.SourcePath) +
        (job.RolledBack ? "-original-values-" : "-corrected-") + DateTime.Now.ToString("yyyyMMdd-HHmmss") + Path.GetExtension(job.SourcePath);

    private ExportJournal StageAndPublish(ExportJournal journal, ProcessingJob job, WorkbookEdit[] edits, CancellationToken token)
    {
        if (!Path.GetExtension(job.SourcePath).Equals(Path.GetExtension(journal.Destination), StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("The output extension must match the source workbook.");
        string hash;
        try
        {
            hash = exporter.Stage(job.SourcePath, job.SourceHash, job.WorksheetId, journal.StagePath, edits, token);
        }
        catch (OperationCanceledException)
        {
            store.UpdateExport(journal.Id, ExportState.Writing, ExportState.Abandoned);
            throw;
        }

        store.UpdateExport(journal.Id, ExportState.Writing, ExportState.Verified, hash);
        return Publish(journal with { State = ExportState.Verified, Sha256 = hash }, token);
    }

    private ExportJournal Publish(ExportJournal journal, CancellationToken token)
    {
        if (store.GetSummary(journal.JobId).Job.Revision != journal.Revision)
            throw new InvalidOperationException("Review decisions changed after this export began. Start a new export from the updated job.");
        if (!File.Exists(journal.StagePath) || WorkbookExporter.HashFile(journal.StagePath, token) != journal.Sha256)
            throw new InvalidDataException("The verified staging file is missing or no longer matches its recovery checksum.");
        token.ThrowIfCancellationRequested();
        File.Move(journal.StagePath, journal.Destination);
        return ReconcilePublished(journal, CancellationToken.None);
    }

    private ExportJournal ReconcilePublished(ExportJournal journal, CancellationToken token)
    {
        if (WorkbookExporter.HashFile(journal.Destination, token) != journal.Sha256)
            throw new InvalidDataException("The destination does not match the verified export. The existing file was preserved.");
        store.UpdateExport(journal.Id, ExportState.Verified, ExportState.Published);
        File.Delete(journal.StagePath);
        return journal with { State = ExportState.Published };
    }

    private ExportJournal FindExport(Guid jobId, Guid exportId) => store.ReadExports(jobId).SingleOrDefault(item => item.Id == exportId)
        ?? throw new InvalidOperationException("The export record is no longer available.");

    private static WorkbookEdit[] Edits((JobSummary Summary, IReadOnlyList<JobCorrection> Changes) snapshot)
    {
        if (snapshot.Summary.Job.RolledBack)
            return [];
        return snapshot.Changes.Where(change => change.Applies).Select(change =>
        {
            if (!CellAddress.TryParse(change.Address, out var address) || change.FinalText is null)
                throw new InvalidDataException("A saved correction is missing its address or approved value.");
            return new WorkbookEdit(address, change.Original, change.FinalText);
        }).ToArray();
    }

    private static T InExportLock<T>(Guid id, Func<T> operation)
    {
        using var gate = new Mutex(false, $"DataProcessor.Export.{id:N}");
        var owns = false;
        try
        {
            try { owns = gate.WaitOne(0); }
            catch (AbandonedMutexException) { owns = true; }
            if (!owns)
                throw new InvalidOperationException("This export is already being processed.");
            return operation();
        }
        finally
        {
            if (owns)
                gate.ReleaseMutex();
        }
    }
}

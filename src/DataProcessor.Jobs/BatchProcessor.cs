using System.Text;
using DataProcessor.Storage;
using DataProcessor.Workbooks;

namespace DataProcessor.Jobs;

public sealed record BatchItem(string FileName, Guid? JobId, string Status, int Inspected, int Automatic, int Pending)
{
    public string Display => $"{FileName} · {Status} · {Inspected:N0} inspected · {Pending:N0} for review";
}
public sealed record BatchResult(IReadOnlyList<BatchItem> Items, bool Cancelled)
{
    public int Saved => Items.Count(item => item.JobId.HasValue);
}

public sealed class BatchProcessor(WorkbookReader reader, JobProcessor processor)
{
    public BatchResult Process(IReadOnlyList<string> files, string sheetName, JobRecipe recipe, int workers,
        CancellationToken token = default, IProgress<BatchItem>? progress = null)
    {
        _ = WorkbookTargets.Parse(recipe.Targets, recipe.ExcludeHeader);
        var paths = files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var results = new BatchItem?[paths.Length];
        try
        {
            Parallel.For(0, paths.Length, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Clamp(workers, 1, 4) }, index =>
            {
                var path = paths[index];
                var fileName = Path.GetFileName(path);
                BatchItem item;
                try
                {
                    var workbook = reader.Inspect(path);
                    var sheet = workbook.Worksheets.FirstOrDefault(candidate => candidate.Name.Equals(sheetName, StringComparison.OrdinalIgnoreCase))
                        ?? (workbook.Worksheets.Count == 1 ? workbook.Worksheets[0] : null);
                    if (sheet is null)
                        item = new BatchItem(fileName, null, "Skipped · matching worksheet missing", 0, 0, 0);
                    else
                    {
                        var analysis = processor.Analyze(workbook, sheet, recipe, save: true, token);
                        item = new BatchItem(fileName, analysis.Job?.Id, "Saved", analysis.Inspected, analysis.Automatic, analysis.Review);
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    item = new BatchItem(fileName, null, error is UnauthorizedAccessException ? "Access denied" : "Unable to process workbook", 0, 0, 0);
                }

                results[index] = item;
                progress?.Report(item);
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }

        return new BatchResult(results.Select((item, index) => item ?? new BatchItem(Path.GetFileName(paths[index]), null,
            "Cancelled before completion", 0, 0, 0)).ToArray(), token.IsCancellationRequested);
    }

    public static void WriteReport(string output, BatchResult batch)
    {
        using var stream = File.Open(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new UTF8Encoding(true)) { NewLine = "\r\n" };
        JobReportWriter.WriteCsvRow(writer, ["Workbook", "Job ID", "Status", "Inspected", "Automatic", "Pending"]);
        foreach (var item in batch.Items)
            JobReportWriter.WriteCsvRow(writer, [item.FileName, item.JobId?.ToString("D") ?? "", item.Status,
                item.Inspected.ToString(), item.Automatic.ToString(), item.Pending.ToString()]);
    }
}

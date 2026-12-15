using System.Diagnostics;
using DataProcessor.Cleaning;
using DataProcessor.Storage;
using DataProcessor.Workbooks;

namespace DataProcessor.Jobs;

public sealed record JobRecipe(string Targets, bool ExcludeHeader, bool IncludeHidden, CleaningOptions Options,
    CorrectionCollection? Collection);

public sealed record JobProgress(string Worksheet, string Address, int Inspected, int Automatic, int Review);
public sealed record JobAnalysis(ProcessingJob? Job, int Inspected, int Automatic, int Review, IReadOnlyList<JobCorrection> Examples);

public sealed class JobProcessor(WorkbookReader reader, LocalStore store)
{
    public JobAnalysis Analyze(WorkbookInfo workbook, Worksheet worksheet, JobRecipe recipe, bool save,
        CancellationToken token = default, IProgress<JobProgress>? progress = null)
    {
        var stopwatch = Stopwatch.StartNew();
        var targets = WorkbookTargets.Parse(recipe.Targets, recipe.ExcludeHeader);
        using var source = File.Open(workbook.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var sourceHash = save ? WorkbookExporter.HashStream(source, token) : null;
        var current = reader.Inspect(workbook.Path);
        if (!current.Worksheets.Contains(worksheet))
            throw new InvalidOperationException("The worksheet changed after import. Reopen the workbook before processing it.");
        var engine = new CleaningEngine(recipe.Options, recipe.Collection);
        var cache = new Dictionary<string, CleaningResult>(StringComparer.Ordinal);
        var examples = new List<JobCorrection>();
        var changes = save ? new List<JobCorrection>() : null;
        var inspected = 0;
        var automatic = 0;
        var review = 0;
        foreach (var cell in reader.ReadSelectedText(current, worksheet, targets, recipe.IncludeHidden, token))
        {
            token.ThrowIfCancellationRequested();
            inspected++;
            if (!cache.TryGetValue(cell.Text, out var result))
            {
                result = engine.Analyze(cell.Text);
                if (cache.Count < 4096 && cell.Text.Length <= 160)
                    cache.Add(cell.Text, result);
            }

            if (result.Decision != CleaningDecision.Unchanged)
            {
                var applied = result.Decision == CleaningDecision.Automatic;
                if (applied)
                    automatic++;
                else
                    review++;

                if (changes is not null || examples.Count < 100)
                {
                    var change = new JobCorrection(cell.Address.ToString(), result.Original, result.Suggestion ?? result.Cleaned,
                        applied ? result.Cleaned : null, applied ? ReviewStatus.Automatic : ReviewStatus.Pending, result.Confidence,
                        result.Reason, result.DictionaryWord, result.EligibleForAutomatic);
                    changes?.Add(change);
                    if (examples.Count < 100)
                        examples.Add(change);
                }
            }

            if (inspected == 1 || inspected % 256 == 0)
                progress?.Report(new JobProgress(worksheet.Name, cell.Address.ToString(), inspected, automatic, review));
        }

        token.ThrowIfCancellationRequested();
        ProcessingJob? job = null;
        if (changes is not null)
        {
            store.Initialize();
            job = new ProcessingJob(Guid.NewGuid(), Path.GetFullPath(workbook.Path), sourceHash!, worksheet.RelationshipId,
                worksheet.Name, recipe.Targets, Describe(recipe), recipe.Collection?.Name, DateTimeOffset.UtcNow,
                stopwatch.ElapsedMilliseconds, inspected);
            store.SaveJob(job, changes, token);
        }

        return new JobAnalysis(job, inspected, automatic, review, examples);
    }

    private static string Describe(JobRecipe recipe)
    {
        var rules = recipe.Options;
        var thresholds = rules.Thresholds ?? new MatchThresholds();
        return string.Join(Environment.NewLine,
            $"Whitespace normalization: {Yes(rules.NormalizeWhitespace)}",
            $"Preserve line breaks: {Yes(rules.PreserveLineBreaks)}",
            $"Unicode normalization: {Yes(rules.NormalizeUnicode)}",
            $"Capitalization: {rules.LetterCase}",
            $"Repeated punctuation: {Yes(rules.NormalizePunctuation)}",
            $"Repeated-letter detection: {Yes(rules.DetectRepeatedLetters)}",
            $"Spelling language: {rules.Spelling}",
            $"Automatic decisions: {Yes(rules.ApplyAutomatically)}",
            $"Confidence: {thresholds.Review:P0} review, {thresholds.Automatic:P0} automatic, {thresholds.AmbiguityMargin:P0} ambiguity margin",
            $"Exclude header: {Yes(recipe.ExcludeHeader)}",
            $"Include hidden rows and columns: {Yes(recipe.IncludeHidden)}");
    }

    private static string Yes(bool value) => value ? "Yes" : "No";
}

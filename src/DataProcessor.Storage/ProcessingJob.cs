namespace DataProcessor.Storage;

public enum ReviewStatus { Pending, Automatic, Accepted, Rejected, Ignored }
public enum ReviewAction { Accept, Reject, Ignore, Restore }

public sealed record ProcessingJob(Guid Id, string SourcePath, string SourceHash, string WorksheetId, string Worksheet,
    string Targets, string Options, string? Dictionary, DateTimeOffset Created, long DurationMilliseconds, int Inspected,
    bool RolledBack = false, int Revision = 0)
{
    public string FileName => Path.GetFileName(SourcePath);
    public string DisplayName => $"{FileName} · {Worksheet} · {Created.LocalDateTime:g}";
}

public sealed record JobCorrection(string Address, string Original, string Suggested, string? FinalText, ReviewStatus Status,
    double? Confidence, string Reason, string? DictionaryWord, bool HighConfidence)
{
    public string ConfidenceLabel => Confidence?.ToString("P0") ?? "—";
    public string DisplayName => $"{Address} · {Status}";
    public bool Applies => Status is ReviewStatus.Automatic or ReviewStatus.Accepted;
}

public sealed record JobSummary(ProcessingJob Job, int Automatic, int Accepted, int Pending, int Rejected, int Ignored)
{
    public int Changes => Automatic + Accepted + Pending + Rejected + Ignored;
    public int Unchanged => Job.Inspected - Changes;
}

public sealed record DashboardMetrics(int Jobs, long Inspected, long Automatic, long Pending);

public sealed record CorrectionEvent(DateTimeOffset Time, string Action, string Address, ReviewStatus Previous,
    ReviewStatus Current, string? PreviousText, string? CurrentText)
{
    public string TimeLabel => Time.LocalDateTime.ToString("g");
}

public enum ExportState { Writing, Verified, Published, Abandoned }

public sealed record ExportJournal(Guid Id, Guid JobId, int Revision, string Destination, ExportState State, string? Sha256,
    DateTimeOffset Created, int Applied)
{
    public string StagePath => Path.Combine(Path.GetDirectoryName(Destination)!,
        $".{Id:N}.data-processor-stage{Path.GetExtension(Destination)}");
    public string DisplayName => $"{Path.GetFileName(Destination)} · {State}";
}

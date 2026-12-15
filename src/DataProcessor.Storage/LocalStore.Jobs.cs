using System.Globalization;
using Microsoft.Data.Sqlite;

namespace DataProcessor.Storage;

public sealed partial class LocalStore
{
    private static void MigrateJobs(SqliteCommand command)
    {
        command.CommandText = """
            CREATE TABLE jobs (
                id TEXT PRIMARY KEY, source TEXT NOT NULL, hash TEXT NOT NULL,
                sheet_id TEXT NOT NULL, sheet TEXT NOT NULL, targets TEXT NOT NULL, options TEXT NOT NULL,
                dictionary TEXT, created TEXT NOT NULL, duration INTEGER NOT NULL, inspected INTEGER NOT NULL,
                rolled_back INTEGER NOT NULL DEFAULT 0, revision INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE corrections (
                job TEXT NOT NULL REFERENCES jobs(id) ON DELETE CASCADE, address TEXT NOT NULL,
                ordinal INTEGER NOT NULL, original TEXT NOT NULL, suggested TEXT NOT NULL,
                final TEXT, status INTEGER NOT NULL, confidence REAL, reason TEXT NOT NULL,
                dictionary_word TEXT, high_confidence INTEGER NOT NULL,
                PRIMARY KEY (job, address)
            );
            CREATE INDEX corrections_job_status ON corrections(job, status, ordinal);
            CREATE TABLE review_actions (
                sequence INTEGER PRIMARY KEY, job TEXT NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
                action TEXT NOT NULL, time TEXT NOT NULL, undone INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE review_audit (
                action_id INTEGER NOT NULL REFERENCES review_actions(sequence) ON DELETE CASCADE,
                address TEXT NOT NULL, old_status INTEGER NOT NULL, new_status INTEGER NOT NULL,
                old_text TEXT, new_text TEXT, PRIMARY KEY (action_id, address)
            );
            CREATE TABLE export_journal (
                id TEXT PRIMARY KEY, job TEXT NOT NULL REFERENCES jobs(id) ON DELETE CASCADE,
                revision INTEGER NOT NULL, destination TEXT NOT NULL, state INTEGER NOT NULL,
                sha256 TEXT, created TEXT NOT NULL, applied INTEGER NOT NULL
            );
            CREATE INDEX export_journal_job ON export_journal(job, created);
            PRAGMA user_version = 3;
            """;
        command.ExecuteNonQuery();
    }

    public void SaveJob(ProcessingJob job, IReadOnlyList<JobCorrection> changes, CancellationToken cancellationToken = default)
    {
        if (changes.Count > job.Inspected || job.Inspected < 0)
            throw new ArgumentException("The job has more proposed corrections than inspected cells.");

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using (var insert = Command(connection, transaction, """
            INSERT INTO jobs (id, source, hash, sheet_id, sheet, targets, options, dictionary, created, duration, inspected)
            VALUES ($id, $source, $hash, $sheet_id, $sheet, $targets, $options, $dictionary, $created, $duration, $inspected)
            """, ("$id", Key(job.Id)), ("$source", job.SourcePath), ("$hash", job.SourceHash), ("$sheet_id", job.WorksheetId),
            ("$sheet", job.Worksheet), ("$targets", job.Targets), ("$options", job.Options), ("$dictionary", job.Dictionary),
            ("$created", Timestamp(job.Created)), ("$duration", job.DurationMilliseconds), ("$inspected", job.Inspected)))
            insert.ExecuteNonQuery();

        using var correction = Command(connection, transaction, """
            INSERT INTO corrections (job, address, ordinal, original, suggested, final, status, confidence, reason, dictionary_word, high_confidence)
            VALUES ($job, $address, $ordinal, $original, $suggested, $final, $status, $confidence, $reason, $word, $high)
            """, ("$job", Key(job.Id)), ("$address", ""), ("$ordinal", 0), ("$original", ""), ("$suggested", ""),
            ("$final", null), ("$status", 0), ("$confidence", null), ("$reason", ""), ("$word", null), ("$high", false));
        correction.Prepare();
        for (var ordinal = 0; ordinal < changes.Count; ordinal++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var change = changes[ordinal];
            correction.Parameters["$address"].Value = change.Address;
            correction.Parameters["$ordinal"].Value = ordinal;
            correction.Parameters["$original"].Value = change.Original;
            correction.Parameters["$suggested"].Value = change.Suggested;
            correction.Parameters["$final"].Value = Db(change.FinalText);
            correction.Parameters["$status"].Value = (int)change.Status;
            correction.Parameters["$confidence"].Value = Db(change.Confidence);
            correction.Parameters["$reason"].Value = change.Reason;
            correction.Parameters["$word"].Value = Db(change.DictionaryWord);
            correction.Parameters["$high"].Value = change.HighConfidence;
            correction.ExecuteNonQuery();
        }

        cancellationToken.ThrowIfCancellationRequested();
        transaction.Commit();
    }

    public IReadOnlyList<ProcessingJob> ListJobs()
    {
        using var connection = Open();
        using var command = Command(connection, null, JobSelect + " ORDER BY created DESC, id");
        using var rows = command.ExecuteReader();
        var jobs = new List<ProcessingJob>();
        while (rows.Read())
            jobs.Add(ReadJob(rows));
        return jobs;
    }

    public DashboardMetrics GetDashboardMetrics()
    {
        using var connection = Open();
        using var command = Command(connection, null, """
            SELECT (SELECT count(*) FROM jobs), (SELECT coalesce(sum(inspected),0) FROM jobs),
                (SELECT count(*) FROM corrections WHERE status=$automatic),
                (SELECT count(*) FROM corrections c JOIN jobs j ON j.id=c.job WHERE j.rolled_back=0 AND c.status=$pending)
            """, ("$automatic", (int)ReviewStatus.Automatic), ("$pending", (int)ReviewStatus.Pending));
        using var result = command.ExecuteReader();
        result.Read();
        return new DashboardMetrics(result.GetInt32(0), result.GetInt64(1), result.GetInt64(2), result.GetInt64(3));
    }

    public JobSummary GetSummary(Guid id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var summary = GetSummary(connection, transaction, id);
        transaction.Commit();
        return summary;
    }

    private static JobSummary GetSummary(SqliteConnection connection, SqliteTransaction transaction, Guid id)
    {
        var job = GetJob(connection, transaction, id);
        using var command = Command(connection, transaction,
            "SELECT status, count(*) FROM corrections WHERE job=$job GROUP BY status", ("$job", Key(id)));
        using var rows = command.ExecuteReader();
        var counts = new int[5];
        while (rows.Read())
            counts[rows.GetInt32(0)] = rows.GetInt32(1);
        return new JobSummary(job, counts[(int)ReviewStatus.Automatic], counts[(int)ReviewStatus.Accepted], counts[(int)ReviewStatus.Pending],
            counts[(int)ReviewStatus.Rejected], counts[(int)ReviewStatus.Ignored]);
    }

    public IReadOnlyList<JobCorrection> ReadCorrections(Guid id, ReviewStatus? status = null, string? search = null,
        int offset = 0, int limit = 200, int confidenceFilter = 0)
    {
        using var connection = Open();
        using var command = Command(connection, null, CorrectionSelect + """
             WHERE job=$job AND ($status IS NULL OR status=$status)
                AND ($search='' OR instr(lower(address), lower($search))>0 OR instr(lower(original), lower($search))>0
                    OR instr(lower(suggested), lower($search))>0 OR instr(lower(coalesce(final,'')), lower($search))>0
                    OR instr(lower(reason), lower($search))>0 OR instr(lower(coalesce(dictionary_word,'')), lower($search))>0
                    OR instr(lower((SELECT sheet FROM jobs WHERE id=$job)), lower($search))>0)
                AND ($conf=0 OR ($conf=1 AND confidence>=0.90) OR ($conf=2 AND confidence<0.90) OR ($conf=3 AND confidence IS NULL))
             ORDER BY ordinal LIMIT $limit OFFSET $offset
            """, ("$job", Key(id)), ("$status", (int?)status), ("$search", search?.Trim() ?? ""),
            ("$limit", Math.Clamp(limit, 1, 1000)), ("$offset", Math.Max(offset, 0)), ("$conf", Math.Clamp(confidenceFilter, 0, 3)));
        return ReadChanges(command);
    }

    public (JobSummary Summary, IReadOnlyList<JobCorrection> Changes) LoadReport(Guid id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var summary = GetSummary(connection, transaction, id);
        using var command = Command(connection, transaction, CorrectionSelect + " WHERE job=$job ORDER BY ordinal", ("$job", Key(id)));
        var changes = ReadChanges(command);
        transaction.Commit();
        return (summary, changes);
    }

    public int Review(Guid id, string address, ReviewAction action, string? edited = null, bool identical = false)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var job = GetJob(connection, transaction, id);
        if (job.RolledBack)
            throw new InvalidOperationException("Resume this rolled-back job before reviewing changes.");

        using var selected = Command(connection, transaction, CorrectionSelect + " WHERE job=$job AND address=$address",
            ("$job", Key(id)), ("$address", address));
        var item = ReadChanges(selected).SingleOrDefault() ?? throw new InvalidOperationException("This correction is no longer available.");
        if (action != ReviewAction.Restore && item.Status != ReviewStatus.Pending)
            throw new InvalidOperationException("This correction has already been decided. Restore it before changing its decision.");
        if (action == ReviewAction.Restore && item.Status == ReviewStatus.Pending)
            return 0;

        var status = action switch
        {
            ReviewAction.Accept => ReviewStatus.Accepted, ReviewAction.Reject => ReviewStatus.Rejected,
            ReviewAction.Ignore => ReviewStatus.Ignored, ReviewAction.Restore => ReviewStatus.Ignored,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        var finalText = action == ReviewAction.Accept ? edited ?? item.Suggested : null;
        if (finalText is not null)
            ValidateReviewedText(finalText);

        using var matches = Command(connection, transaction, CorrectionSelect + " WHERE job=$job AND status=$status AND original=$original ORDER BY ordinal",
            ("$job", Key(id)), ("$status", (int)ReviewStatus.Pending), ("$original", item.Original));
        IReadOnlyList<JobCorrection> changes = identical && action != ReviewAction.Restore ? ReadChanges(matches) : [item];
        ApplyDecisions(connection, transaction, id, action.ToString(), changes, _ => (status, finalText));
        transaction.Commit();
        return changes.Count;
    }

    public int AcceptHighConfidence(Guid id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (GetJob(connection, transaction, id).RolledBack)
            throw new InvalidOperationException("Resume this rolled-back job before reviewing changes.");

        using var select = Command(connection, transaction, CorrectionSelect + " WHERE job=$job AND status=$pending AND high_confidence=1 ORDER BY ordinal",
            ("$job", Key(id)), ("$pending", (int)ReviewStatus.Pending));
        var items = ReadChanges(select);
        foreach (var item in items)
            ValidateReviewedText(item.Suggested);
        ApplyDecisions(connection, transaction, id, "Accept high confidence", items, item => (ReviewStatus.Accepted, item.Suggested));
        transaction.Commit();
        return items.Count;
    }

    private static void ApplyDecisions(SqliteConnection connection, SqliteTransaction transaction, Guid id, string action,
        IReadOnlyList<JobCorrection> items, Func<JobCorrection, (ReviewStatus Status, string? Text)> decide)
    {
        if (items.Count == 0)
            return;
        var sequence = RecordAction(connection, transaction, id, action);
        using var audit = Command(connection, transaction, """
            INSERT INTO review_audit VALUES ($action, $address, $old_status, $new_status, $old_text, $new_text)
            """, ("$action", sequence), ("$address", ""), ("$old_status", 0), ("$new_status", 0),
            ("$old_text", null), ("$new_text", null));
        using var update = Command(connection, transaction,
            "UPDATE corrections SET status=$status, final=$final WHERE job=$job AND address=$address",
            ("$job", Key(id)), ("$address", ""), ("$status", 0), ("$final", null));
        foreach (var item in items)
        {
            var (status, text) = decide(item);
            audit.Parameters["$address"].Value = item.Address;
            audit.Parameters["$old_status"].Value = (int)item.Status;
            audit.Parameters["$new_status"].Value = (int)status;
            audit.Parameters["$old_text"].Value = Db(item.FinalText);
            audit.Parameters["$new_text"].Value = Db(text);
            audit.ExecuteNonQuery();
            update.Parameters["$address"].Value = item.Address;
            update.Parameters["$status"].Value = (int)status;
            update.Parameters["$final"].Value = Db(text);
            update.ExecuteNonQuery();
        }

        AdvanceRevision(connection, transaction, id);
    }

    public bool UndoReview(Guid id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (GetJob(connection, transaction, id).RolledBack)
            throw new InvalidOperationException("Resume this rolled-back job before undoing decisions.");
        using var select = Command(connection, transaction, """
            SELECT MAX(r.sequence) FROM review_actions r
            WHERE r.job=$job AND r.undone=0 AND EXISTS(SELECT 1 FROM review_audit a WHERE a.action_id=r.sequence)
            """, ("$job", Key(id)));
        if (select.ExecuteScalar() is not long sequence)
            return false;

        using var undo = Command(connection, transaction, """
            UPDATE corrections AS c SET status=a.old_status, final=a.old_text FROM review_audit AS a
            WHERE a.action_id=$action AND c.job=$job AND c.address=a.address;
            UPDATE review_actions SET undone=1 WHERE sequence=$action;
            """, ("$job", Key(id)), ("$action", sequence));
        undo.ExecuteNonQuery();
        RecordAction(connection, transaction, id, "Undo review decision");
        AdvanceRevision(connection, transaction, id);
        transaction.Commit();
        return true;
    }

    public void SetRolledBack(Guid id, bool value)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var job = GetJob(connection, transaction, id);
        if (job.RolledBack == value)
            return;
        using var update = Command(connection, transaction,
            "UPDATE jobs SET rolled_back=$value, revision=revision+1 WHERE id=$job", ("$value", value), ("$job", Key(id)));
        update.ExecuteNonQuery();
        RecordAction(connection, transaction, id, value ? "Roll back job" : "Resume job");
        transaction.Commit();
    }

    public IReadOnlyList<CorrectionEvent> ReadAudit(Guid id, int limit = 200)
    {
        using var connection = Open();
        using var command = Command(connection, null, """
            SELECT r.time, r.action, a.address, a.old_status, a.new_status, a.old_text, a.new_text, r.undone
            FROM review_actions r LEFT JOIN review_audit a ON a.action_id=r.sequence
            WHERE r.job=$job ORDER BY r.sequence DESC, a.address LIMIT $limit
            """, ("$job", Key(id)), ("$limit", Math.Clamp(limit, 1, 1000)));
        using var rows = command.ExecuteReader();
        var result = new List<CorrectionEvent>();
        while (rows.Read())
        {
            var action = rows.GetString(1) + (rows.GetBoolean(7) ? " (undone)" : "");
            result.Add(new CorrectionEvent(ParseTime(rows.GetString(0)), action, ReadOptional(rows, 2) ?? "—",
                rows.IsDBNull(3) ? ReviewStatus.Pending : (ReviewStatus)rows.GetInt32(3),
                rows.IsDBNull(4) ? ReviewStatus.Pending : (ReviewStatus)rows.GetInt32(4), ReadOptional(rows, 5), ReadOptional(rows, 6)));
        }
        return result;
    }

    public ExportJournal BeginExport(Guid jobId, int expectedRevision, string destination, int applied)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (GetJob(connection, transaction, jobId).Revision != expectedRevision)
            throw new InvalidOperationException("Review decisions changed. Reopen this job before exporting.");
        var journal = new ExportJournal(Guid.NewGuid(), jobId, expectedRevision, destination, ExportState.Writing, null, DateTimeOffset.UtcNow, applied);
        using var insert = Command(connection, transaction,
            "INSERT INTO export_journal VALUES ($id,$job,$revision,$destination,$state,NULL,$created,$applied)",
            ("$id", Key(journal.Id)), ("$job", Key(jobId)), ("$revision", journal.Revision), ("$destination", destination),
            ("$state", (int)journal.State), ("$created", Timestamp(journal.Created)), ("$applied", applied));
        insert.ExecuteNonQuery();
        transaction.Commit();
        return journal;
    }

    public IReadOnlyList<ExportJournal> ReadExports(Guid jobId)
    {
        using var connection = Open();
        using var command = Command(connection, null, """
            SELECT id, job, revision, destination, state, sha256, created, applied FROM export_journal WHERE job=$job ORDER BY created DESC
            """, ("$job", Key(jobId)));
        using var rows = command.ExecuteReader();
        var entries = new List<ExportJournal>();
        while (rows.Read())
            entries.Add(new ExportJournal(Guid.ParseExact(rows.GetString(0), "N"), Guid.ParseExact(rows.GetString(1), "N"), rows.GetInt32(2),
                rows.GetString(3), (ExportState)rows.GetInt32(4), ReadOptional(rows, 5), ParseTime(rows.GetString(6)), rows.GetInt32(7)));
        return entries;
    }

    public void UpdateExport(Guid id, ExportState before, ExportState after, string? hash = null)
    {
        if ((before, after) is not ((ExportState.Writing, ExportState.Verified) or (ExportState.Verified, ExportState.Published)
            or (ExportState.Writing, ExportState.Abandoned) or (ExportState.Verified, ExportState.Abandoned)) ||
            (after == ExportState.Verified && string.IsNullOrWhiteSpace(hash)))
            throw new ArgumentException("Invalid export transition.");
        using var connection = Open();
        using var update = Command(connection, null, """
            UPDATE export_journal SET state=$after, sha256=coalesce($hash, sha256) WHERE id=$id AND state=$before
            """, ("$id", Key(id)), ("$before", (int)before), ("$after", (int)after), ("$hash", hash));
        if (update.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("The export status changed. Refresh job history before continuing.");
    }

    private static long RecordAction(SqliteConnection connection, SqliteTransaction transaction, Guid id, string action)
    {
        using var command = Command(connection, transaction,
            "INSERT INTO review_actions (job, action, time) VALUES ($job,$action,$time) RETURNING sequence",
            ("$job", Key(id)), ("$action", action), ("$time", Timestamp(DateTimeOffset.UtcNow)));
        return (long)command.ExecuteScalar()!;
    }

    private static void AdvanceRevision(SqliteConnection connection, SqliteTransaction transaction, Guid id)
    {
        using var command = Command(connection, transaction, "UPDATE jobs SET revision=revision+1 WHERE id=$job", ("$job", Key(id)));
        command.ExecuteNonQuery();
    }

    private static ProcessingJob GetJob(SqliteConnection connection, SqliteTransaction transaction, Guid id)
    {
        using var command = Command(connection, transaction, JobSelect + " WHERE id=$id", ("$id", Key(id)));
        using var rows = command.ExecuteReader();
        return rows.Read() ? ReadJob(rows) : throw new InvalidOperationException("This job is no longer available.");
    }

    private const string JobSelect = "SELECT id,source,hash,sheet_id,sheet,targets,options,dictionary,created,duration,inspected,rolled_back,revision FROM jobs";
    private const string CorrectionSelect = "SELECT address,original,suggested,final,status,confidence,reason,dictionary_word,high_confidence FROM corrections";

    private static ProcessingJob ReadJob(SqliteDataReader row) => new(Guid.ParseExact(row.GetString(0), "N"), row.GetString(1), row.GetString(2),
        row.GetString(3), row.GetString(4), row.GetString(5), row.GetString(6), ReadOptional(row, 7), ParseTime(row.GetString(8)),
        row.GetInt64(9), row.GetInt32(10), row.GetBoolean(11), row.GetInt32(12));

    private static List<JobCorrection> ReadChanges(SqliteCommand command)
    {
        using var rows = command.ExecuteReader();
        var result = new List<JobCorrection>();
        while (rows.Read())
            result.Add(new JobCorrection(rows.GetString(0), rows.GetString(1), rows.GetString(2), ReadOptional(rows, 3),
                (ReviewStatus)rows.GetInt32(4), rows.IsDBNull(5) ? null : rows.GetDouble(5), rows.GetString(6), ReadOptional(rows, 7), rows.GetBoolean(8)));
        return result;
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string Name, object? Value)[] values)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, Db(value));
        return command;
    }

    private static string? ReadOptional(SqliteDataReader row, int col) => row.IsDBNull(col) ? null : row.GetString(col);
    private static object Db(object? value) => value ?? DBNull.Value;
    private static string Key(Guid id) => id.ToString("N");
    private static string Timestamp(DateTimeOffset time) => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseTime(string time) => DateTimeOffset.ParseExact(time, "O", CultureInfo.InvariantCulture);

    private static void ValidateReviewedText(string text)
    {
        if (text.Length > 32767 || text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            throw new ArgumentException("Enter an Excel text value of up to 32,767 characters with no control characters other than tabs and line breaks.");
    }
}

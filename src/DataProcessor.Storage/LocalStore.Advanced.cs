using Microsoft.Data.Sqlite;

namespace DataProcessor.Storage;

public sealed record StoredProfile(string Name, string Payload);

public sealed partial class LocalStore
{
    public IReadOnlyList<StoredProfile> ReadProfiles()
    {
        using var connection = Open();
        using var command = Command(connection, null, "SELECT name,payload FROM processing_profiles ORDER BY name_key");
        using var rows = command.ExecuteReader();
        var profiles = new List<StoredProfile>();
        while (rows.Read())
            profiles.Add(new StoredProfile(rows.GetString(0), rows.GetString(1)));
        return profiles;
    }

    public void SaveProfile(string name, string payload)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100 || payload.Length > 40_000)
            throw new ArgumentException("Use a profile name of up to 100 characters and a shorter target list.");

        using var connection = Open();
        using var command = Command(connection, null, """
            INSERT INTO processing_profiles VALUES ($key,$name,$payload)
            ON CONFLICT(name_key) DO UPDATE SET name=excluded.name,payload=excluded.payload
            """, ("$key", CollectionKey(name)), ("$name", name), ("$payload", payload));
        command.ExecuteNonQuery();
    }

    public void DeleteProfile(string name)
    {
        using var connection = Open();
        using var command = Command(connection, null, "DELETE FROM processing_profiles WHERE name_key=$key", ("$key", CollectionKey(name)));
        command.ExecuteNonQuery();
    }

    public bool CheckIntegrity()
    {
        using var connection = Open();
        return IsDatabaseHealthy(connection);
    }

    public void Backup(string path)
    {
        var destination = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using (File.Open(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            using var source = Open();
            using var backup = OpenBackup(destination, SqliteOpenMode.ReadWrite);
            source.BackupDatabase(backup);
            if (!IsDatabaseHealthy(backup))
                throw new InvalidDataException("SQLite could not verify the newly created backup.");
        }
        catch
        {
            File.Delete(destination);
            throw;
        }
    }

    public string RestoreBackup(string path)
    {
        if (Path.GetFullPath(path).Equals(Path.GetFullPath(databasePath), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a separate backup file.");

        using var backup = OpenBackup(path, SqliteOpenMode.ReadOnly);
        using var schema = Command(backup, null, "PRAGMA user_version");
        if ((long)schema.ExecuteScalar()! != 4 || !IsDatabaseHealthy(backup))
            throw new InvalidDataException("The file is not a healthy backup for this version of Data Processor.");
        using var current = Open();
        if (!Schema(current).SequenceEqual(Schema(backup), StringComparer.Ordinal))
            throw new InvalidDataException("The backup has an unexpected database schema.");

        var emergency = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(databasePath))!, "Recovery",
            $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
        Backup(emergency);
        backup.BackupDatabase(current);
        return emergency;
    }

    public int ClearHistory(DateTimeOffset? before = null)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = Command(connection, transaction, """
            DELETE FROM jobs WHERE ($before IS NULL OR created<$before)
              AND NOT EXISTS (SELECT 1 FROM export_journal e WHERE e.job=jobs.id AND e.state IN ($writing,$verified))
            """, ("$before", before is { } date ? Timestamp(date) : null),
            ("$writing", (int)ExportState.Writing), ("$verified", (int)ExportState.Verified));
        var count = command.ExecuteNonQuery();
        transaction.Commit();
        return count;
    }

    private static bool IsDatabaseHealthy(SqliteConnection database)
    {
        using var check = Command(database, null, "PRAGMA integrity_check");
        using var rows = check.ExecuteReader();
        if (!rows.Read() || rows.GetString(0) != "ok" || rows.Read())
            return false;
        rows.Close();
        using var foreignKeys = Command(database, null, "PRAGMA foreign_key_check");
        using var violations = foreignKeys.ExecuteReader();
        return !violations.Read();
    }

    private static string[] Schema(SqliteConnection database)
    {
        using var statement = Command(database, null, "SELECT type || ':' || name || ':' || coalesce(sql,'') FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%' ORDER BY type,name");
        using var rows = statement.ExecuteReader();
        var signatures = new List<string>();
        while (rows.Read())
            signatures.Add(rows.GetString(0));
        return signatures.ToArray();
    }

    private static SqliteConnection OpenBackup(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(path),
            Mode = mode, ForeignKeys = true, Pooling = false, DefaultTimeout = 5 }.ToString());
        try
        {
            connection.Open();
            using var pragma = Command(connection, null, "PRAGMA trusted_schema=OFF");
            pragma.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

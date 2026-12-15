using Microsoft.Data.Sqlite;
using DataProcessor.Cleaning;
using System.Text;
using System.Text.Json;

namespace DataProcessor.Storage;

public sealed partial class LocalStore(string databasePath)
{
    public void Initialize()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version";
        var version = (long)command.ExecuteScalar()!;
        switch (version)
        {
            case 0:
                command.CommandText = """
                    CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                    """;
                command.ExecuteNonQuery();
                goto case 1;
            case 1:
                command.CommandText = """
                    CREATE TABLE correction_collections (name_key TEXT PRIMARY KEY, document TEXT NOT NULL);
                    PRAGMA user_version = 2;
                    """;
                command.ExecuteNonQuery();
                goto case 2;
            case 2:
                MigrateJobs(command);
                goto case 3;
            case 3:
                command.CommandText = """
                    CREATE TABLE processing_profiles (name_key TEXT PRIMARY KEY, name TEXT NOT NULL, payload TEXT NOT NULL);
                    PRAGMA user_version = 4;
                    """;
                command.ExecuteNonQuery();
                break;
            case 4:
                break;
            default:
                throw new InvalidOperationException("This local database was created by a newer version of Data Processor.");
        }

        transaction.Commit();
    }

    public IReadOnlyList<CorrectionCollection> LoadCollections()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT document FROM correction_collections ORDER BY name_key";
        using var rows = command.ExecuteReader();
        var collections = new List<CorrectionCollection>();
        while (rows.Read())
        {
            var collection = JsonSerializer.Deserialize<CorrectionCollection>(rows.GetString(0))
                ?? throw new InvalidDataException("A correction collection is empty or unreadable.");
            collections.Add(collection);
        }

        return collections;
    }

    public void SaveCollection(CorrectionCollection collection, string? previousName)
    {
        var name = collection.Name.Trim();
        collection = collection with { Name = name };
        CleaningEngine.ValidateCollection(collection);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (previousName is null)
        {
            command.CommandText = "INSERT INTO correction_collections (name_key, document) VALUES ($name, $json) ON CONFLICT DO NOTHING";
        }
        else
        {
            command.CommandText = """
                UPDATE correction_collections SET name_key = $name, document = $json
                WHERE name_key = $previous AND ($previous = $name OR NOT EXISTS (
                    SELECT 1 FROM correction_collections WHERE name_key = $name));
                """;
            command.Parameters.AddWithValue("$previous", CollectionKey(previousName));
        }

        command.Parameters.AddWithValue("$name", CollectionKey(name));
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(collection));
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("That name is already in use or the original collection was removed.");
        transaction.Commit();
    }

    public void DeleteCollection(string name)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM correction_collections WHERE name_key = $name";
        command.Parameters.AddWithValue("$name", CollectionKey(name));
        command.ExecuteNonQuery();
    }

    private static string CollectionKey(string name) => name.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();

    public string? GetSetting(string key)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM settings WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        return command.ExecuteScalar() as string;
    }

    public void SaveSetting(string key, string value)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO settings (key, value) VALUES ($key, $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var options = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            ForeignKeys = true,
            DefaultTimeout = 5
        };
        var connection = new SqliteConnection(options.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}

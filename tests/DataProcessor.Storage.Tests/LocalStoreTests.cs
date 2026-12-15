using DataProcessor.Storage;
using DataProcessor.Cleaning;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataProcessor.Storage.Tests;

[TestClass]
public sealed class LocalStoreTests
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"DataProcessor.Tests-{Guid.NewGuid():N}");

    [TestCleanup]
    public void CleanUp()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    [TestMethod]
    public void SettingsSurviveReopeningAndCanBeUpdated()
    {
        var file = Path.Combine(directory, "settings.db");
        var store = new LocalStore(file);
        store.Initialize();

        Assert.IsNull(store.GetSetting("export_directory"));
        store.SaveSetting("export_directory", "C:\\Exports\\Ahmed's files");

        var reopened = new LocalStore(file);
        reopened.Initialize();
        Assert.AreEqual("C:\\Exports\\Ahmed's files", reopened.GetSetting("export_directory"));

        reopened.SaveSetting("export_directory", "D:\\Exports");
        Assert.AreEqual("D:\\Exports", store.GetSetting("export_directory"));
    }

    [TestMethod]
    public void InitializationRejectsFutureSchema()
    {
        var file = Path.Combine(directory, "settings.db");
        var store = new LocalStore(file);
        store.Initialize();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version = 99";
        command.ExecuteNonQuery();

        Assert.ThrowsExactly<InvalidOperationException>(store.Initialize);
    }

    [TestMethod]
    public void MigratesSettingsAndSavesNamedCollections()
    {
        var file = Path.Combine(directory, "settings.db");
        Directory.CreateDirectory(directory);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT NOT NULL); INSERT INTO settings VALUES ('test', 'existing'); PRAGMA user_version = 1;";
            command.ExecuteNonQuery();
        }

        var store = new LocalStore(file);
        store.Initialize();
        Assert.AreEqual("existing", store.GetSetting("test"));
        var original = new CorrectionCollection("Coffee", ["Espresso"], [new("expresso", "Espresso")]);
        store.SaveCollection(original, null);
        Assert.ThrowsExactly<InvalidOperationException>(() => store.SaveCollection(original with { Name = "coffee" }, null));
        store.SaveCollection(original with { Name = "Drinks" }, "Coffee");
        var restored = store.LoadCollections().Single();
        Assert.AreEqual("Drinks", restored.Name);
        Assert.AreEqual("Espresso", restored.Words.Single());
        Assert.AreEqual("Espresso", restored.Replacements.Single().Replacement);
        store.DeleteCollection("drinks");
        Assert.IsEmpty(store.LoadCollections());
    }
}

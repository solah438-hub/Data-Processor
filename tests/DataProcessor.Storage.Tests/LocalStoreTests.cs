using DataProcessor.Storage;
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
        command.CommandText = "PRAGMA user_version = 2";
        command.ExecuteNonQuery();

        Assert.ThrowsExactly<InvalidOperationException>(store.Initialize);
    }
}

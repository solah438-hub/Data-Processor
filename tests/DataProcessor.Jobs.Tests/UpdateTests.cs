using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using DataProcessor.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataProcessor.Jobs.Tests;

[TestClass]
public sealed class UpdateTests
{
    private static readonly byte[] Setup = [12, 4, 102, 16, 0, 17];
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Setup));
    private const string Asset = "https://github.com/solah438-hub/Data-Processor/releases/download/v1.1.0/Data-Processor-Setup-x64.exe";

    [TestMethod]
    public async Task NewGitHubReleaseIsCheckedAndVerifiedBeforeInstall()
    {
        using var http = CreateClient(Asset, Setup);
        var updater = new GitHubReleaseUpdater(http);
        Assert.IsNull(await updater.CheckAsync(new Version(1, 1, 0, 0)));
        var update = await updater.CheckAsync(new Version(1, 0, 0, 0));
        Assert.IsNotNull(update);
        Assert.AreEqual(new Version(1, 1, 0), update.Version);
        var directory = Path.Combine(Path.GetTempPath(), $"DataProcessor-UpdateTests-{Guid.NewGuid():N}");
        try
        {
            var file = await updater.DownloadAsync(update, directory);
            Assert.IsTrue(await GitHubReleaseUpdater.VerifyBeforeLaunchAsync(file, update));
            File.WriteAllBytes(file, [12, 4, 102, 16, 0, 18]);
            Assert.IsFalse(await GitHubReleaseUpdater.VerifyBeforeLaunchAsync(file, update));
        }
        finally { Directory.Delete(directory, true); }
    }

    [TestMethod]
    public async Task ForeignAssetUrlsAndCorruptedDownloadsAreRejected()
    {
        using var wrong = CreateClient("https://example.com/Data-Processor-Setup-x64.exe", Setup);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await new GitHubReleaseUpdater(wrong).CheckAsync(new Version(1, 0, 0)));

        using var http = CreateClient(Asset, [12, 4, 102, 16, 0, 18]);
        var updater = new GitHubReleaseUpdater(http);
        var update = await updater.CheckAsync(new Version(1, 0, 0));
        Assert.IsNotNull(update);
        var directory = Path.Combine(Path.GetTempPath(), $"DataProcessor-UpdateTests-{Guid.NewGuid():N}");
        try
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await updater.DownloadAsync(update, directory));
            Assert.IsEmpty(Directory.GetFiles(directory, "*", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(directory, true); }
    }

    private static HttpClient CreateClient(string url, byte[] bytes) => new(new CallbackHandler(request => request.RequestUri?.Host == "api.github.com"
        ? new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                draft = false, prerelease = false, tag_name = "v1.1.0",
                assets = new[] { new { name = GitHubReleaseUpdater.InstallerName, size = Setup.Length, digest = $"sha256:{Hash}", browser_download_url = url } }
            }))
        }
        : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes), RequestMessage = request }));

    private sealed class CallbackHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response(request));
    }
}

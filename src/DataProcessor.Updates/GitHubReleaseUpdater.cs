using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace DataProcessor.Updates;

public sealed record ReleaseUpdate(Version Version, Uri Download, string Hash, long Size);

public sealed class GitHubReleaseUpdater(HttpClient http)
{
    public const string Repository = "solah438-hub/Data-Processor";
    public const string InstallerName = "Data-Processor-Setup-x64.exe";
    public static Uri ReleasesPage { get; } = new($"https://github.com/{Repository}/releases");
    private static readonly Uri Feed = new($"https://api.github.com/repos/{Repository}/releases/latest");

    public async Task<ReleaseUpdate?> CheckAsync(Version current, CancellationToken token = default)
    {
        using var request = Request(Feed);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(token);
        using var json = await JsonDocument.ParseAsync(body, cancellationToken: token);
        var release = json.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
            release.GetProperty("tag_name").GetString() is not { } tag || !TryReadVersion(tag, out var version) ||
            version <= new Version(current.Major, current.Minor, Math.Max(0, current.Build)))
            return null;

        var installs = release.GetProperty("assets").EnumerateArray()
            .Where(asset => asset.GetProperty("name").GetString() == InstallerName).ToArray();
        if (installs.Length != 1)
            throw new InvalidDataException("The release does not contain one matching Windows setup file.");
        var install = installs[0];
        var size = install.GetProperty("size").GetInt64();
        var digest = install.TryGetProperty("digest", out var value) ? value.GetString() : null;
        var location = install.GetProperty("browser_download_url").GetString();
        if (size is <= 0 or > 1_073_741_824 || !TryReadDigest(digest, out var hash) ||
            !Uri.TryCreate(location, UriKind.Absolute, out var url) || !MatchesAsset(url, version))
            throw new InvalidDataException("GitHub did not provide a valid setup file and published SHA-256 checksum.");
        return new ReleaseUpdate(version, url, hash, size);
    }

    public async Task<string> DownloadAsync(ReleaseUpdate release, string updatesDirectory, IProgress<int>? progress = null,
        CancellationToken token = default)
    {
        if (!MatchesAsset(release.Download, release.Version) || !TryReadDigest($"sha256:{release.Hash}", out var hash) ||
            release.Size is <= 0 or > 1_073_741_824)
            throw new ArgumentException("The setup asset did not pass validation.", nameof(release));

        using var request = Request(release.Download);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is not { Scheme: "https" } && response.RequestMessage is not null)
            throw new InvalidDataException("The setup download did not use HTTPS.");
        if (response.Content.Headers.ContentLength is { } length && length != release.Size)
            throw new InvalidDataException("The setup download size differs from the published release metadata.");

        var directory = Path.Combine(Path.GetFullPath(updatesDirectory), $"v{release.Version}", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var partial = Path.Combine(directory, InstallerName + ".part");
        var path = Path.Combine(directory, InstallerName);
        var verified = false;
        try
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var input = await response.Content.ReadAsStreamAsync(token);
            await using (var destination = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous))
            {
                var buffer = new byte[131072];
                var count = 0L;
                var lastProgress = -1;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(), token)) != 0)
                {
                    count += read;
                    if (count > release.Size)
                        throw new InvalidDataException("The setup download exceeded its published size.");
                    digest.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), token);
                    var percentage = (int)(count * 100L / release.Size);
                    if (percentage != lastProgress)
                    {
                        lastProgress = percentage;
                        progress?.Report(percentage);
                    }
                }
                if (count != release.Size || Convert.ToHexString(digest.GetHashAndReset()) != hash)
                    throw new InvalidDataException("The setup download did not match the published SHA-256 checksum.");
                await destination.FlushAsync(token);
                destination.Flush(flushToDisk: true);
            }
            File.Move(partial, path);
            if (OperatingSystem.IsWindows())
                MarkAsInternetDownload(path, release.Download);
            verified = true;
            return path;
        }
        finally
        {
            if (!verified)
            {
                File.Delete(partial);
                File.Delete(path);
                Directory.Delete(directory);
            }
        }
    }

    public static async Task<bool> VerifyBeforeLaunchAsync(string path, ReleaseUpdate update, CancellationToken token = default)
    {
        if (!Path.GetFileName(path).Equals(InstallerName, StringComparison.Ordinal) || !MatchesAsset(update.Download, update.Version))
            return false;
        await using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return file.Length == update.Size && Convert.ToHexString(await SHA256.HashDataAsync(file, token))
            .Equals(update.Hash, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpRequestMessage Request(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("DataProcessor-Desktop/1.0");
        return request;
    }

    private static bool MatchesAsset(Uri uri, Version version) => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo == "" && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.Equals($"/{Repository}/releases/download/v{version}/{InstallerName}", StringComparison.Ordinal) &&
        uri.Query == "" && uri.Fragment == "";

    private static bool TryReadVersion(string tag, out Version version)
    {
        if (tag.Length > 1 && tag[0] == 'v' && Version.TryParse(tag[1..], out var parsed) && parsed.Build >= 0 &&
            parsed.Revision == -1 && tag == $"v{parsed}")
        {
            version = parsed;
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }

    private static bool TryReadDigest(string? digest, out string hash)
    {
        hash = "";
        if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ||
            !digest.AsSpan(7).ToArray().All(char.IsAsciiHexDigit))
            return false;
        hash = digest[7..].ToUpperInvariant();
        return true;
    }

    private static void MarkAsInternetDownload(string path, Uri source)
    {
        try { File.WriteAllText(path + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={source}\r\n"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

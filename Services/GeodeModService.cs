using DashDeck.Models;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DashDeck.Services;

internal sealed class GeodeModService(HttpClient httpClient)
{
    private const long MaxDownloadBytes = 100L * 1024 * 1024;
    private static readonly Regex ModIdPattern = new("^[A-Za-z0-9_-]+(?:\\.[A-Za-z0-9_-]+)+$");
    private static readonly Regex Sha256Pattern = new("^[0-9a-f]{64}$", RegexOptions.IgnoreCase);

    public async Task<(IReadOnlyList<GeodeMod> Results, int TotalCount)> SearchAsync(
        string query, int page, CancellationToken cancellationToken)
    {
        if (page < 1)
            throw new ArgumentOutOfRangeException(nameof(page));

        const int pageSize = 30;
        var uri = new Uri($"https://api.geode-sdk.org/v1/mods?per_page={pageSize}&page={page}"
            + (string.IsNullOrWhiteSpace(query) ? "" : $"&query={Uri.EscapeDataString(query.Trim())}"));
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (root.TryGetProperty("error", out var errorElement)
            && !string.IsNullOrWhiteSpace(errorElement.GetString()))
            throw new InvalidDataException($"Geode's mod catalog returned an error: {errorElement.GetString()}");
        if (!root.TryGetProperty("payload", out var payload)
            || !payload.TryGetProperty("data", out var mods)
            || mods.ValueKind != JsonValueKind.Array
            || !payload.TryGetProperty("count", out var countElement)
            || !countElement.TryGetInt32(out var totalCount)
            || totalCount < 0)
            throw new InvalidDataException("Geode returned an invalid mod catalog.");

        var results = new List<GeodeMod>();
        foreach (var mod in mods.EnumerateArray())
        {
            if (!TryGetString(mod, "id", out var id) || !ModIdPattern.IsMatch(id)
                || !mod.TryGetProperty("versions", out var versions)
                || versions.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var version in versions.EnumerateArray())
            {
                if (!TryGetString(version, "status", out var status)
                    || !status.Equals("accepted", StringComparison.OrdinalIgnoreCase)
                    || !version.TryGetProperty("gd", out var gd)
                    || !TryGetString(gd, "win", out var gameVersion)
                    || !TryGetString(version, "name", out var name)
                    || !TryGetString(version, "version", out var versionNumber)
                    || !TryGetString(version, "geode", out var geodeVersion)
                    || !TryGetString(version, "download_link", out var downloadText)
                    || !TryGetString(version, "hash", out var sha256)
                    || !Sha256Pattern.IsMatch(sha256)
                    || !Uri.TryCreate(downloadText, UriKind.Absolute, out var downloadUrl)
                    || !IsOfficialDownloadUrl(downloadUrl, id, versionNumber))
                    continue;

                var description = TryGetString(version, "description", out var text)
                    ? text
                    : "No description provided.";
                var downloadCount = version.TryGetProperty("download_count", out var count)
                    && count.TryGetInt64(out var parsedCount)
                    ? parsedCount
                    : 0;
                results.Add(new GeodeMod
                {
                    Id = id,
                    Name = name,
                    Description = description,
                    Version = versionNumber,
                    GeodeVersion = geodeVersion,
                    GameVersion = gameVersion,
                    DownloadCount = downloadCount,
                    DownloadUrl = downloadUrl,
                    Sha256 = sha256
                });
                break;
            }
        }

        return (results, totalCount);
    }

    public async Task<string> DownloadAndInstallAsync(GeodeMod mod, string modsDirectory,
        IProgress<long>? progress, CancellationToken cancellationToken)
    {
        if (!ModIdPattern.IsMatch(mod.Id) || !Sha256Pattern.IsMatch(mod.Sha256)
            || !IsOfficialDownloadUrl(mod.DownloadUrl, mod.Id, mod.Version))
            throw new InvalidDataException("The selected mod has invalid Geode download metadata.");

        Directory.CreateDirectory(modsDirectory);
        var destination = Path.Combine(modsDirectory, $"{mod.Id}.geode");
        var tempPath = Path.Combine(modsDirectory, $".{mod.Id}.{Guid.NewGuid():N}.tmp");
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, mod.DownloadUrl);
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();
            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null || finalUri.Scheme != Uri.UriSchemeHttps
                || !(finalUri.Host.Equals("api.geode-sdk.org", StringComparison.OrdinalIgnoreCase)
                    || finalUri.Host.Equals("cdn.geode-sdk.org", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The Geode download redirected to an unexpected host.");
            if (response.Content.Headers.ContentLength is > MaxDownloadBytes)
                throw new InvalidDataException("This mod exceeds the 100 MB download limit.");

            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken);
                    if (read == 0)
                        break;

                    total += read;
                    if (total > MaxDownloadBytes)
                        throw new InvalidDataException("This mod exceeds the 100 MB download limit.");
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    progress?.Report(total);
                }
            }

            await using (var downloaded = File.OpenRead(tempPath))
            {
                var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(downloaded, cancellationToken));
                if (!actualHash.Equals(mod.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The downloaded mod failed Geode's SHA-256 checksum.");
            }

            File.Move(tempPath, destination, true);
            return destination;
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static bool IsOfficialDownloadUrl(Uri url, string id, string version)
    {
        var expectedPath = $"/v1/mods/{id}/versions/{Uri.EscapeDataString(version)}/download";
        return url.Scheme == Uri.UriSchemeHttps
            && url.Host.Equals("api.geode-sdk.org", StringComparison.OrdinalIgnoreCase)
            && url.AbsolutePath.Equals(expectedPath, StringComparison.Ordinal);
    }

    private static bool TryGetString(JsonElement element, string property, out string value)
    {
        value = "";
        if (!element.TryGetProperty(property, out var propertyElement)
            || propertyElement.ValueKind != JsonValueKind.String)
            return false;
        value = propertyElement.GetString() ?? "";
        return !string.IsNullOrWhiteSpace(value);
    }
}

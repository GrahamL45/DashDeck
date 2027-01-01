using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DashDeck.Services;

internal sealed record TexturePackCategory(int Id, string Name);

internal sealed record TexturePackCatalogItem(
    string Name,
    Uri PageUrl,
    string DownloadFileName,
    string Categories,
    DateTime ModifiedUtc,
    bool UpdateAvailable = false,
    string? UpdateFileName = null)
{
    public string InstallButtonText => UpdateAvailable ? "Update" : "Install";
}

internal sealed record TexturePackCatalogSearchResult(
    IReadOnlyList<TexturePackCatalogItem> Results,
    IReadOnlyList<TexturePackCategory> Categories,
    int TotalPages);

internal sealed class TexturePackInstallerService(HttpClient httpClient)
{
    private const long MaxDownloadBytes = 2L * 1024 * 1024 * 1024;
    private const long MaxExpandedBytes = 4L * 1024 * 1024 * 1024;
    private const int MaxEntries = 20_000;
    private static readonly Uri LinkService = new(
        "https://broken-paper-3555.irving-developer-builds.workers.dev/");
    private static readonly Regex ButtonPattern = new(
        @"<button\b(?<attributes>[^>]*)>(?<content>.*?)</button>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex GeodeButtonPattern = new(
        @"\bclass\s*=\s*['""][^'""]*\bgd-dl-btn-geode\b[^'""]*['""]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DownloadFilePattern = new(
        @"descargarTexturePack\s*\(\s*'(?<file>[^']+)'\s*,\s*this\s*\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<TexturePackCatalogSearchResult> SearchAsync(
        string query,
        int categoryId,
        int page,
        CancellationToken cancellationToken)
    {
        if (page < 1)
            throw new ArgumentOutOfRangeException(nameof(page));

        var categories = await GetCategoriesAsync(cancellationToken);
        var categoryFilter = categoryId > 0 ? $"&categories={categoryId}" : "";

        var uri = new Uri(
            "https://solubletexturepacks.com/wp-json/wp/v2/posts"
            + $"?search={Uri.EscapeDataString(query.Trim())}&per_page=20&page={page}{categoryFilter}"
            + "&_fields=link,title,content,categories,modified_gmt");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Soluble Texture Packs returned an invalid search response.");

        var results = new List<TexturePackCatalogItem>();
        foreach (var post in document.RootElement.EnumerateArray())
        {
            if (!TryGetString(post, "link", out var link)
                || !Uri.TryCreate(link, UriKind.Absolute, out var pageUrl)
                || pageUrl.Scheme != Uri.UriSchemeHttps
                || !pageUrl.Host.Equals("solubletexturepacks.com", StringComparison.OrdinalIgnoreCase)
                || !pageUrl.AbsolutePath.StartsWith("/texture-packs/", StringComparison.OrdinalIgnoreCase)
                || !TryGetRenderedString(post, "title", out var title)
                || !TryGetRenderedString(post, "content", out var content))
                continue;

            var fileName = FindGeodeDownloadFile(content);
            if (fileName is not null)
            {
                var categoriesText = ReadPostCategories(post, categories);
                var modifiedUtc = TryGetString(post, "modified_gmt", out var modifiedText)
                    && DateTime.TryParse(
                        modifiedText, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal
                            | System.Globalization.DateTimeStyles.AdjustToUniversal,
                        out var modified)
                    ? modified
                    : DateTime.MinValue;
                results.Add(new TexturePackCatalogItem(
                    title, pageUrl, fileName, categoriesText, modifiedUtc));
            }
        }

        var totalPages = response.Headers.TryGetValues("X-WP-TotalPages", out var totalPageValues)
            && int.TryParse(totalPageValues.FirstOrDefault(), out var parsedTotalPages)
            ? Math.Max(1, parsedTotalPages)
            : page;
        return new TexturePackCatalogSearchResult(results, categories, totalPages);
    }

    private async Task<IReadOnlyList<TexturePackCategory>> GetCategoriesAsync(
        CancellationToken cancellationToken)
    {
        var uri = new Uri(
            "https://solubletexturepacks.com/wp-json/wp/v2/categories?per_page=100&hide_empty=true&_fields=id,name");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Soluble Texture Packs returned an invalid category list.");

        return document.RootElement.EnumerateArray()
            .Where(item => item.TryGetProperty("id", out var id)
                && id.TryGetInt32(out _)
                && TryGetString(item, "name", out _))
            .Select(item => new TexturePackCategory(
                item.GetProperty("id").GetInt32(),
                WebUtility.HtmlDecode(item.GetProperty("name").GetString() ?? "")))
            .OrderBy(category => category.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string ReadPostCategories(
        JsonElement post,
        IReadOnlyList<TexturePackCategory> categories)
    {
        if (!post.TryGetProperty("categories", out var ids) || ids.ValueKind != JsonValueKind.Array)
            return "";
        var categoryIds = ids.EnumerateArray()
            .Where(id => id.TryGetInt32(out _))
            .Select(id => id.GetInt32())
            .ToHashSet();
        return string.Join(", ", categories
            .Where(category => categoryIds.Contains(category.Id))
            .Select(category => category.Name));
    }

    public async Task<string> InstallCatalogPackAsync(
        TexturePackCatalogItem pack,
        string destinationDirectory,
        IProgress<long>? progress,
        CancellationToken cancellationToken,
        string? replaceExistingFileName = null)
    {
        if (pack.PageUrl.Scheme != Uri.UriSchemeHttps
            || !pack.PageUrl.Host.Equals("solubletexturepacks.com", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(pack.DownloadFileName))
            throw new InvalidDataException("The selected catalog entry has invalid download information.");

        var link = new Uri(
            LinkService,
            $"get-link?file={Uri.EscapeDataString(pack.DownloadFileName)}");
        using var request = new HttpRequestMessage(HttpMethod.Get, link);
        using var response = await httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("Soluble Texture Packs is rate-limiting downloads. Try again in a couple of minutes.");
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !TryGetString(document.RootElement, "downloadUrl", out var downloadText)
            || !Uri.TryCreate(downloadText, UriKind.Absolute, out var downloadUrl)
            || downloadUrl.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("Soluble Texture Packs did not return a valid secure download link.");

        return await DownloadAndInstallAsync(
            downloadUrl, pack.Name, destinationDirectory, progress, cancellationToken,
            replaceExistingFileName);
    }

    public async Task<string> InstallDirectPackAsync(
        string downloadLink,
        string destinationDirectory,
        IProgress<long>? progress,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(downloadLink.Trim(), UriKind.Absolute, out var downloadUrl)
            || downloadUrl is null
            || downloadUrl.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(downloadUrl.UserInfo)
            || downloadUrl.IsLoopback)
            throw new ArgumentException("Enter a direct HTTPS link to a ZIP texture pack.", nameof(downloadLink));

        return await DownloadAndInstallAsync(
            downloadUrl, null, destinationDirectory, progress, cancellationToken);
    }

    private async Task<string> DownloadAndInstallAsync(
        Uri downloadUrl,
        string? preferredName,
        string destinationDirectory,
        IProgress<long>? progress,
        CancellationToken cancellationToken,
        string? replaceExistingFileName = null)
    {
        Directory.CreateDirectory(destinationDirectory);
        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        using var response = await httpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var finalUrl = response.RequestMessage?.RequestUri;
        if (finalUrl is null || finalUrl.Scheme != Uri.UriSchemeHttps)
            throw new InvalidDataException("The download redirected to a non-HTTPS address.");
        if (response.Content.Headers.ContentLength is > MaxDownloadBytes)
            throw new InvalidDataException("Texture pack ZIP downloads must be 2 GB or smaller.");

        var destinationName = string.IsNullOrWhiteSpace(replaceExistingFileName)
            ? GetDestinationName(response, finalUrl, preferredName)
            : Path.GetFileName(replaceExistingFileName);
        var destinationPath = Path.Combine(destinationDirectory, destinationName);
        var replacingFile = !string.IsNullOrWhiteSpace(replaceExistingFileName);
        if (replacingFile && !Path.GetExtension(destinationName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The tracked texture pack is not a ZIP archive.");
        if ((!replacingFile && (File.Exists(destinationPath) || Directory.Exists(destinationPath)))
            || (replacingFile && !File.Exists(destinationPath)))
            throw new IOException($"A texture pack named \"{destinationName}\" is already installed.");

        var temporaryPath = Path.Combine(destinationDirectory, $".dashdeck-download-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var target = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[81920];
                long totalBytes = 0;
                while (true)
                {
                    var read = await source.ReadAsync(buffer, cancellationToken);
                    if (read == 0)
                        break;

                    totalBytes += read;
                    if (totalBytes > MaxDownloadBytes)
                        throw new InvalidDataException("Texture pack ZIP downloads must be 2 GB or smaller.");
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    progress?.Report(totalBytes);
                }
            }

            ValidatePackArchive(temporaryPath);
            File.Move(temporaryPath, destinationPath, overwrite: replacingFile);
            return destinationPath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static string? FindGeodeDownloadFile(string html)
    {
        foreach (Match button in ButtonPattern.Matches(html))
        {
            if (!GeodeButtonPattern.IsMatch(button.Groups["attributes"].Value))
                continue;
            var match = DownloadFilePattern.Match(button.Groups["attributes"].Value);
            if (!match.Success)
                continue;

            var fileName = WebUtility.HtmlDecode(match.Groups["file"].Value).Trim();
            if (Path.GetExtension(fileName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                return fileName;
        }

        return null;
    }

    private static void ValidatePackArchive(string filePath)
    {
        using var archive = ZipFile.OpenRead(filePath);
        if (archive.Entries.Count is 0 or > MaxEntries)
            throw new InvalidDataException("The downloaded ZIP has an invalid number of entries.");

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            var normalizedPath = entry.FullName.Replace('\\', '/');
            var isDirectory = normalizedPath.EndsWith("/", StringComparison.Ordinal);
            if (isDirectory)
                normalizedPath = normalizedPath.TrimEnd('/');
            var segments = normalizedPath.Split('/');
            if (Path.IsPathRooted(normalizedPath)
                || normalizedPath.Length == 0
                || segments.Any(segment => segment is "" or "." or ".." || segment.Contains(':'))
                || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"The downloaded ZIP contains an unsafe path: {entry.FullName}");

            if (isDirectory)
                continue;
            if (!seenPaths.Add(normalizedPath))
                throw new InvalidDataException($"The downloaded ZIP contains a duplicate path: {entry.FullName}");
            if (entry.Length > 1024L * 1024 * 1024)
                throw new InvalidDataException("A file in the texture pack exceeds 1 GB.");

            expandedBytes += entry.Length;
            if (expandedBytes > MaxExpandedBytes)
                throw new InvalidDataException("The expanded texture pack exceeds 4 GB.");
        }
    }

    private static string GetDestinationName(
        HttpResponseMessage response,
        Uri finalUrl,
        string? preferredName)
    {
        var headerName = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName;
        var fileName = !string.IsNullOrWhiteSpace(preferredName)
            ? preferredName
            : !string.IsNullOrWhiteSpace(headerName)
                ? headerName.Trim('"')
                : Uri.UnescapeDataString(finalUrl.Segments.LastOrDefault() ?? "");
        fileName = fileName.Replace('/', ' ').Replace('\\', ' ');
        var invalidCharacters = Path.GetInvalidFileNameChars().ToHashSet();
        fileName = string.Concat(fileName.Select(character =>
            invalidCharacters.Contains(character) ? '_' : character)).Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = "TexturePack";
        if (!Path.GetExtension(fileName).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            fileName += ".zip";
        if (fileName.Length > 180)
            fileName = $"{fileName[..176]}.zip";

        var baseName = Path.GetFileNameWithoutExtension(fileName);
        if (baseName is "CON" or "PRN" or "AUX" or "NUL"
            || Regex.IsMatch(baseName, @"^(COM|LPT)[1-9]$", RegexOptions.IgnoreCase))
            fileName = $"_{fileName}";
        return fileName;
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

    private static bool TryGetRenderedString(JsonElement element, string property, out string value)
    {
        value = "";
        if (!element.TryGetProperty(property, out var propertyElement)
            || propertyElement.ValueKind != JsonValueKind.Object
            || !TryGetString(propertyElement, "rendered", out var rendered))
            return false;
        value = WebUtility.HtmlDecode(rendered).Trim();
        return !string.IsNullOrWhiteSpace(value);
    }
}

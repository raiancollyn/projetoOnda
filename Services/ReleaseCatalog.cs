using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace Onda.Services;

/// <summary>Uma versão publicada de um dos aplicativos do Onda.</summary>
public sealed record DownloadRelease(
    string Platform,
    string Version,
    string FileName,
    long Size,
    string DownloadUrl,
    string ReleaseUrl,
    DateTimeOffset? PublishedAt,
    string? Sha256,
    string? Sha512);

/// <summary>Asset auxiliar publicado junto da versão (checksums, latest.yml).</summary>
public sealed record ReleaseAssetInfo(string Name, string Url, long Size);

/// <summary>
/// Consulta a última release do GitHub e devolve os dados usados pela página
/// de download e pelos redirecionamentos. O resultado fica em cache por dez
/// minutos para não consumir o limite anônimo da API do GitHub.
/// </summary>
public sealed class ReleaseCatalog
{
    private const string DesktopRepository = "raiancollyn/ondaDesktop";
    private const string AndroidRepository = "raiancollyn/ondaMobile";
    private const string DesktopReleasesPage = "https://github.com/raiancollyn/ondaDesktop/releases/latest";
    private const string AndroidReleasesPage = "https://github.com/raiancollyn/ondaMobile/releases/latest";

    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailureCacheDuration = TimeSpan.FromMinutes(1);
    private const long MaxChecksumFileSize = 64 * 1024;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ReleaseCatalog> _logger;

    public ReleaseCatalog(
        IHttpClientFactory httpClientFactory,
        IMemoryCache cache,
        ILogger<ReleaseCatalog> logger)
    {
        _httpClientFactory = httpClientFactory;
        _cache = cache;
        _logger = logger;
    }

    public string DesktopFallbackUrl => DesktopReleasesPage;

    public string AndroidFallbackUrl => AndroidReleasesPage;

    public Task<DownloadRelease?> GetDesktopAsync(CancellationToken cancellationToken) =>
        GetLatestAsync("desktop", DesktopRepository, cancellationToken);

    public Task<DownloadRelease?> GetAndroidAsync(CancellationToken cancellationToken) =>
        GetLatestAsync("android", AndroidRepository, cancellationToken);

    private async Task<DownloadRelease?> GetLatestAsync(
        string platform,
        string repository,
        CancellationToken cancellationToken)
    {
        var cacheKey = $"onda-download-release:{platform}";
        if (_cache.TryGetValue(cacheKey, out CacheEntry? entry) && entry is not null)
        {
            return entry.Release;
        }

        DownloadRelease? release = null;
        try
        {
            var client = _httpClientFactory.CreateClient("github");
            using var response = await client.GetAsync(
                $"https://api.github.com/repos/{repository}/releases/latest",
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "GitHub release lookup returned {StatusCode} for {Platform}.",
                    response.StatusCode,
                    platform);
            }
            else
            {
                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                release = ParseRelease(platform, json, out var checksums, out var latestYml);

                if (release is not null && release.Sha256 is null && checksums is not null)
                {
                    var sha256 = await TryReadChecksumAsync(client, checksums, release.FileName, cancellationToken);
                    release = release with { Sha256 = sha256 };
                }

                if (release is not null && release.Sha256 is null && release.Sha512 is null && latestYml is not null)
                {
                    var sha512 = await TryReadLatestYmlAsync(client, latestYml, cancellationToken);
                    release = release with { Sha512 = sha512 };
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException
            or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Could not resolve the latest {Platform} release.", platform);
        }

        _cache.Set(
            cacheKey,
            new CacheEntry(release),
            release is null ? FailureCacheDuration : CacheDuration);
        return release;
    }

    private static async Task<string?> TryReadChecksumAsync(
        HttpClient client,
        ReleaseAssetInfo checksums,
        string fileName,
        CancellationToken cancellationToken)
    {
        if (checksums.Size <= 0 ||
            checksums.Size > MaxChecksumFileSize ||
            string.IsNullOrWhiteSpace(checksums.Url))
        {
            return null;
        }

        try
        {
            var content = await client.GetStringAsync(checksums.Url, cancellationToken);
            return ParseSha256(content, fileName);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    private static async Task<string?> TryReadLatestYmlAsync(
        HttpClient client,
        ReleaseAssetInfo latestYml,
        CancellationToken cancellationToken)
    {
        if (latestYml.Size <= 0 ||
            latestYml.Size > MaxChecksumFileSize ||
            string.IsNullOrWhiteSpace(latestYml.Url))
        {
            return null;
        }

        try
        {
            var content = await client.GetStringAsync(latestYml.Url, cancellationToken);
            return ParseSha512(content);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Lê o JSON de <c>/releases/latest</c>. Exposto para teste sem rede.
    /// Devolve também os assets de checksum quando existirem.
    /// </summary>
    public static DownloadRelease? ParseRelease(
        string platform,
        string json,
        out ReleaseAssetInfo? checksums,
        out ReleaseAssetInfo? latestYml)
    {
        checksums = null;
        latestYml = null;

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("assets", out var assets) ||
            assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var version = ReadString(root, "tag_name");
        var releaseUrl = ReadString(root, "html_url");
        var publishedAt = DateTimeOffset.TryParse(
            ReadString(root, "published_at"),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal,
            out var parsedPublishedAt)
            ? parsedPublishedAt
            : (DateTimeOffset?)null;

        string? fileName = null;
        long size = 0;
        string? downloadUrl = null;

        foreach (var asset in assets.EnumerateArray())
        {
            var name = ReadString(asset, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (IsDownloadAsset(platform, name))
            {
                fileName = name;
                size = asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var value)
                    ? value
                    : 0;
                downloadUrl = ReadString(asset, "browser_download_url");
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(fileName) ||
            string.IsNullOrWhiteSpace(downloadUrl) ||
            string.IsNullOrWhiteSpace(releaseUrl))
        {
            return null;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = ReadString(asset, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var info = new ReleaseAssetInfo(
                name,
                ReadString(asset, "browser_download_url") ?? string.Empty,
                asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var value)
                    ? value
                    : 0);

            if (IsChecksumAsset(name))
            {
                checksums = info;
            }
            else if (string.Equals(name, "latest.yml", StringComparison.OrdinalIgnoreCase))
            {
                latestYml = info;
            }
        }

        return new DownloadRelease(
            platform,
            version ?? "—",
            fileName,
            size,
            downloadUrl,
            releaseUrl,
            publishedAt,
            null,
            null);
    }

    private static bool IsDownloadAsset(string platform, string name) =>
        string.Equals(platform, "android", StringComparison.OrdinalIgnoreCase)
            ? name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)
            : name.StartsWith("Onda-Setup-", StringComparison.OrdinalIgnoreCase) &&
              name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsChecksumAsset(string name) =>
        name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("SHA256SUMS", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase);

    /// <summary>Encontra o hash do arquivo em um arquivo no formato do sha256sum.</summary>
    public static string? ParseSha256(string content, string fileName)
    {
        foreach (var line in content.Split('\n'))
        {
            var match = Regex.Match(
                line.Trim(),
                @"^([0-9a-fA-F]{64})\s+\*?(.+)$",
                RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                continue;
            }

            var name = match.Groups[2].Value.Trim().TrimStart('.', '/', '\\');
            if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
            {
                return match.Groups[1].Value.ToLowerInvariant();
            }
        }

        return null;
    }

    /// <summary>Converte o sha512 (Base64) do latest.yml para hexadecimal.</summary>
    public static string? ParseSha512(string content)
    {
        foreach (var line in content.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                trimmed = trimmed[2..].TrimStart();
            }

            if (!trimmed.StartsWith("sha512:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = trimmed["sha512:".Length..].Trim().Trim('\'', '"');
            try
            {
                return Convert.ToHexString(Convert.FromBase64String(value)).ToLowerInvariant();
            }
            catch (FormatException)
            {
                return null;
            }
        }

        return null;
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed record CacheEntry(DownloadRelease? Release);
}

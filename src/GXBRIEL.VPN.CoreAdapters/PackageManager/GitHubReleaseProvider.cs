using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Net;
using GXBRIEL.VPN.Application.Contracts;
using GXBRIEL.VPN.Domain.Enums;
using GXBRIEL.VPN.Domain.Models;
using Microsoft.Extensions.Logging;

namespace GXBRIEL.VPN.CoreAdapters.PackageManager;

public sealed class GitHubReleaseProvider : ICoreReleaseProvider
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<GitHubReleaseProvider>? _logger;

    private readonly ConcurrentDictionary<string, (string? ETag, IReadOnlyList<CoreReleaseInfo> Releases)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ReleaseProviderType ProviderType => ReleaseProviderType.GitHub;

    public GitHubReleaseProvider(HttpClient httpClient, ILogger<GitHubReleaseProvider>? logger = null)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<CoreReleaseInfo?> GetLatestReleaseAsync(CoreDefinition definition, bool includePrereleases = false, CancellationToken ct = default)
    {
        var releases = await GetReleasesAsync(definition, maxCount: 30, ct);
        if (releases.Count == 0)
            return null;

        if (!includePrereleases && !definition.AllowPrerelease)
        {
            return releases.FirstOrDefault(r => !r.IsPrerelease && !r.IsDraft);
        }

        return releases.FirstOrDefault(r => !r.IsDraft);
    }

    public async Task<IReadOnlyList<CoreReleaseInfo>> GetReleasesAsync(CoreDefinition definition, int maxCount = 10, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(definition.RepositoryOwner) || string.IsNullOrEmpty(definition.RepositoryName))
            return [];

        var url = string.IsNullOrEmpty(definition.ReleaseApiUrl)
            ? $"https://api.github.com/repos/{definition.RepositoryOwner}/{definition.RepositoryName}/releases?per_page={maxCount}"
            : definition.ReleaseApiUrl;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("GXBRIEL_VPN", "1.0"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github.v3+json"));

            if (_cache.TryGetValue(url, out var cached) && !string.IsNullOrEmpty(cached.ETag))
            {
                request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(cached.ETag));
            }

            using var response = await _httpClient.SendAsync(request, ct);

            if (response.StatusCode == System.Net.HttpStatusCode.NotModified && _cache.TryGetValue(url, out var cachedResult))
            {
                _logger?.LogDebug("GitHub release 304 Not Modified for {CoreId}, using cached metadata.", definition.Id);
                return cachedResult.Releases;
            }

            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
            {
                _logger?.LogWarning("GitHub API rate limit encountered ({Status}) for {CoreId}. Returning cached releases.", response.StatusCode, definition.Id);
                if (_cache.TryGetValue(url, out var rateLimitedCache)) return rateLimitedCache.Releases;
                var publicRelease = await GetLatestPublicReleaseAsync(definition, ct);
                if (publicRelease == null) return [];
                IReadOnlyList<CoreReleaseInfo> fallback = new[] { publicRelease };
                _cache[url] = (null, fallback);
                return fallback;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger?.LogWarning("GitHub release query returned {Status} for {CoreId} ({Url})", response.StatusCode, definition.Id, url);
                return await GetCachedOrPublicReleaseAsync(definition, url, ct);
            }

            var etag = response.Headers.ETag?.Tag;
            var json = await response.Content.ReadAsStringAsync(ct);
            var node = JsonNode.Parse(json);

            var list = new List<CoreReleaseInfo>();

            if (node is JsonArray array)
            {
                foreach (var item in array)
                {
                    if (item is JsonObject obj)
                    {
                        var release = ParseRelease(obj);
                        if (release != null)
                            list.Add(release);
                    }
                }
            }
            else if (node is JsonObject singleObj)
            {
                var release = ParseRelease(singleObj);
                if (release != null)
                    list.Add(release);
            }

            // Some GitHub release API responses omit the asset digest. Recover it from
            // GitHub's official per-asset release page, but only for the exact same tag
            // and filename; the package manager still rejects assets without SHA-256.
            var releaseNeedingDigests = list.FirstOrDefault(r => !r.IsDraft && !r.IsPrerelease &&
                r.Assets.Any(a => !a.IsChecksumAsset && string.IsNullOrWhiteSpace(a.Sha256)));
            if (releaseNeedingDigests != null)
            {
                try
                {
                    var publicRelease = await GetLatestPublicReleaseAsync(definition, ct);
                    if (publicRelease != null && publicRelease.TagName.Equals(releaseNeedingDigests.TagName, StringComparison.Ordinal))
                    {
                        foreach (var asset in releaseNeedingDigests.Assets.Where(a => string.IsNullOrWhiteSpace(a.Sha256)))
                        {
                            var publicAsset = publicRelease.Assets.FirstOrDefault(a => a.Name.Equals(asset.Name, StringComparison.Ordinal));
                            if (publicAsset?.Sha256 is { } sha256 && Regex.IsMatch(sha256, @"\A[0-9a-fA-F]{64}\z"))
                                asset.Sha256 = sha256;
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.LogWarning(ex, "Could not retrieve official asset digests for {CoreId} {Tag}.", definition.Id, releaseNeedingDigests.TagName);
                }
            }

            _cache[url] = (etag, list);
            return list;
        }
        catch (JsonException ex)
        {
            _logger?.LogWarning(ex, "Invalid release JSON for {CoreId}; trying official release page.", definition.Id);
            if (_cache.TryGetValue(url, out var cached)) return cached.Releases;
            try
            {
                var release = await GetLatestPublicReleaseAsync(definition, ct);
                return release == null ? [] : new[] { release };
            }
            catch (Exception fallbackError) when (fallbackError is not OperationCanceledException)
            {
                _logger?.LogWarning(fallbackError, "Official release fallback failed for {CoreId}.", definition.Id);
                return [];
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger?.LogError(ex, "Failed to query GitHub releases for {CoreId}", definition.Id);
            return await GetCachedOrPublicReleaseAsync(definition, url, ct);
        }
    }

    private async Task<IReadOnlyList<CoreReleaseInfo>> GetCachedOrPublicReleaseAsync(
        CoreDefinition definition, string url, CancellationToken ct)
    {
        if (_cache.TryGetValue(url, out var cached) && cached.Releases.Count > 0)
            return cached.Releases;
        try
        {
            var release = await GetLatestPublicReleaseAsync(definition, ct);
            if (release == null) return [];
            IReadOnlyList<CoreReleaseInfo> releases = new[] { release };
            _cache[url] = (null, releases);
            return releases;
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            _logger?.LogWarning(error, "Official release fallback failed for {CoreId}.", definition.Id);
            return [];
        }
    }

    private async Task<CoreReleaseInfo?> GetLatestPublicReleaseAsync(CoreDefinition definition, CancellationToken ct)
    {
        // The public official release page remains available when the unauthenticated API quota is exhausted.
        // No mirrors are involved; CorePackageManager still requires the publisher's SHA-256 manifest.
        var repository = $"/{definition.RepositoryOwner}/{definition.RepositoryName}";
        using var latest = await _httpClient.GetAsync("https://github.com" + repository + "/releases/latest", ct);
        var final = latest.RequestMessage?.RequestUri;
        var tagPrefix = repository + "/releases/tag/";
        if (!latest.IsSuccessStatusCode || final == null || final.Scheme != "https"
            || final.Host != "github.com" || !final.AbsolutePath.StartsWith(tagPrefix, StringComparison.Ordinal)) return null;
        var tag = Uri.UnescapeDataString(final.AbsolutePath[tagPrefix.Length..]);
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var assetsUri = "https://github.com" + repository + "/releases/expanded_assets/" + Uri.EscapeDataString(tag);
        using var assetsResponse = await _httpClient.GetAsync(assetsUri, ct);
        if (!assetsResponse.IsSuccessStatusCode) return null;
        var html = await assetsResponse.Content.ReadAsStringAsync(ct);
        var downloadPrefix = repository + "/releases/download/" + Uri.EscapeDataString(tag) + "/";
        var assets = new List<CoreReleaseAsset>();
        foreach (Match match in Regex.Matches(html, "href=\"(?<path>/[^\"<>]+)\""))
        {
            var path = WebUtility.HtmlDecode(match.Groups["path"].Value);
            if (!path.StartsWith(downloadPrefix, StringComparison.Ordinal)) continue;
            var name = Uri.UnescapeDataString(path[downloadPrefix.Length..]);
            if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\') || assets.Any(a => a.Name == name)) continue;
            // GitHub now renders one asset per <li> but exposes its digest in a sibling
            // metadata block after </li>. Search up to the next asset link so the digest
            // remains associated with this asset rather than requiring it inside the <li>.
            var startOfItem = html.LastIndexOf("<li", match.Index, StringComparison.OrdinalIgnoreCase);
            var endOfItem = html.IndexOf("</li>", match.Index + match.Length, StringComparison.OrdinalIgnoreCase);
            var nextAssetLink = html.IndexOf("href=\"" + downloadPrefix, match.Index + match.Length, StringComparison.OrdinalIgnoreCase);
            var itemEnd = nextAssetLink >= 0 && (endOfItem < 0 || nextAssetLink < endOfItem) ? nextAssetLink : endOfItem;
            var itemSlice = startOfItem >= 0 && itemEnd > match.Index
                ? html.Substring(startOfItem, itemEnd - startOfItem)
                : string.Empty;
            var shaMatch = Regex.Match(itemSlice, @"sha256:([0-9a-fA-F]{64})", RegexOptions.IgnoreCase);
            var sha256 = shaMatch.Success ? shaMatch.Groups[1].Value : null;
            assets.Add(new CoreReleaseAsset { Name = name, DownloadUrl = "https://github.com" + path, Sha256 = sha256, IsChecksumAsset = IsChecksumAsset(name) });
        }
        return assets.Count == 0 ? null : new CoreReleaseInfo
        {
            TagName = tag, Version = tag.TrimStart('v', 'V'), Name = tag,
            ReleaseUrl = final.AbsoluteUri, Assets = assets
        };
    }

    private static CoreReleaseInfo? ParseRelease(JsonObject obj)
    {
        var tagName = obj["tag_name"]?.GetValue<string>() ?? string.Empty;
        var name = obj["name"]?.GetValue<string>() ?? tagName;
        var body = obj["body"]?.GetValue<string>() ?? string.Empty;
        var isPrerelease = obj["prerelease"]?.GetValue<bool>() ?? false;
        var isDraft = obj["draft"]?.GetValue<bool>() ?? false;
        var releaseUrl = obj["html_url"]?.GetValue<string>() ?? string.Empty;
        var publishedAtStr = obj["published_at"]?.GetValue<string>();
        var publishedAt = DateTime.TryParse(publishedAtStr, out var dt) ? dt : DateTime.UtcNow;

        var version = tagName.TrimStart('v', 'V');

        var assets = new List<CoreReleaseAsset>();
        if (obj["assets"] is JsonArray assetsArray)
        {
            foreach (var a in assetsArray)
            {
                if (a is JsonObject assetObj)
                {
                    var assetName = assetObj["name"]?.GetValue<string>() ?? string.Empty;
                    var downloadUrl = assetObj["browser_download_url"]?.GetValue<string>() ?? string.Empty;
                    var size = assetObj["size"]?.GetValue<long>() ?? 0;
                    var contentType = assetObj["content_type"]?.GetValue<string>();
                    var isChecksumAsset = IsChecksumAsset(assetName);

                    if (!string.IsNullOrEmpty(assetName) && !string.IsNullOrEmpty(downloadUrl))
                    {
                        assets.Add(new CoreReleaseAsset
                        {
                            Name = assetName,
                            DownloadUrl = downloadUrl,
                            Size = size,
                            ContentType = contentType,
                            Sha256 = ReadSha256Digest(assetObj["digest"]?.GetValue<string>()),
                            IsChecksumAsset = isChecksumAsset
                        });
                    }
                }
            }
        }

        return new CoreReleaseInfo
        {
            TagName = tagName,
            Version = version,
            Name = name,
            Body = body,
            IsPrerelease = isPrerelease,
            IsDraft = isDraft,
            PublishedAt = publishedAt,
            ReleaseUrl = releaseUrl,
            Assets = assets
        };
    }

    private static bool IsChecksumAsset(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("sha256") || lower.Contains("sha512") || lower.Contains("checksum") || lower.EndsWith(".dgst");
    }

    private static string? ReadSha256Digest(string? digest) =>
        digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
            ? digest[7..] : null;
}

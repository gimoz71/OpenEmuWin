using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

public record BoxArtFetchResult(string? LocalPath, string? SourceName, string? ResolvedTitle = null);

public record CoverCandidate(
    string Url,
    string SourceLabel,
    string Caption,
    string? FallbackUrl = null,
    string? PreviewUrl = null,
    double RelevanceScore = 0.0);

/// <summary>
/// Redundant multi-layer box art & artwork fetcher:
///   1. Libretro Thumbnails CDN (thumbnails.libretro.com, zero rate-limit) (Named_Boxarts)
///   2. OpenVGDB releaseCoverFront (skipping dead Cloudflare-blocked GameFAQs links)
///   3. Console-specific sources: Arcade Italia API, GameTDB (NDS/GC), PSP ICON0, optional SteamGridDB
///   4. Dedicated Retro Databases: TheGamesDB & LaunchBox GamesDB (platform-filtered)
///   5. Wikipedia PageImage API (pilicense=any)
///   6. Verified Web Image Search (Bing Images JSON + CDN fallback proxy)
///   7. Libretro Thumbnails fallback folders (Named_Titles -> Named_Snaps) & Internet Archive
/// </summary>
public class BoxArtService
{
    private static readonly HttpClient _http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly HttpClient _webHttp = CreateWebHttpClient();

    private static HttpClient CreateWebHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9,it;q=0.8");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept",
            "text/html,application/xhtml+xml,image/avif,image/webp,image/png,image/jpeg,*/*;q=0.8");
        return client;
    }

    private readonly string _boxArtDir;
    private readonly string _cacheDir;
    private readonly string _treesDir;
    private readonly ConcurrentDictionary<string, (string SystemId, string Title, string? CurrentPath)> _gameTargets = new(StringComparer.OrdinalIgnoreCase);

    private void RegisterGameTarget(GameEntry game)
    {
        _gameTargets[game.Id] = (game.SystemId, game.Title, game.CoverArtPath);
    }

    public OpenVgdbService OpenVgdb { get; }
    public RomIdentifierService RomIdentifier { get; }
    internal HttpClient SharedHttp => _http;
    internal HttpClient WebHttp => _webHttp;
    internal SemaphoreSlim ArcadeItaliaGate => _arcadeItaliaLock;
    public string RegionPriority { get; set; } = "eu_us_jp";
    public string SteamGridDbApiKey { get; set; } = "";

    public List<string> BuildTitleSearchCandidates(params string?[] raw) => BuildSearchCandidates(raw);
    public static string CleanSearchQuery(string raw)
    {
        string clean = NormalizeTitleArtifacts(StripTags(raw));
        var sceneMatch = Regex.Match(clean, @"^(\d{3,5})\s*(?:[-_.]\s*|\s+)(.+)$");
        if (sceneMatch.Success && int.TryParse(sceneMatch.Groups[1].Value, out int num) && (num < 1970 || num > 2030))
            clean = sceneMatch.Groups[2].Value.Trim();

        clean = Regex.Replace(clean, @"(?:\s*[_\-\s](?:side|disk|disc|part|tape)\s*[0-9a-zA-Z]+)+$", "", RegexOptions.IgnoreCase).Trim();
        clean = Regex.Replace(clean, @"\s+\bv\d+(?:\.\d+)+(?:\s+rev\s+[\d.]+)?$", "", RegexOptions.IgnoreCase).Trim();
        clean = Regex.Replace(clean, @"\s+by\s+[A-Z][\w\s.']+$", "", RegexOptions.IgnoreCase).Trim();
        return clean;
    }
    internal static string StripTitleTags(string s) => StripTags(s);
    internal static string NormalizeTitleKey(string s) => NormalizeForMatching(s);
    internal static double TitleSimilarity(string a, string b) => ComputeSimilarity(a, b);
    internal static string? DetectValidImageExtension(byte[] b) => DetectImageExtension(b);

    private sealed class RepoIndex
    {
        public List<(string Folder, string FileName, string NormTitle, string RawBase)> Entries { get; } = new();
    }

    private sealed record PlatformSearchMeta(
        string WebName,
        int[] TheGamesDbIds,
        string[] LaunchBoxNames,
        string[] ArchiveCollections);

    private readonly ConcurrentDictionary<string, RepoIndex> _repoIndices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _repoLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string? ShortTitle, string? FullTitle, string? ImageUrl)> _arcadeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<(string Title, string Platform, string ThumbUrl, string RegionHint)>> _tgdbCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, List<(string Title, string Platform, string ImageUrl)>> _launchBoxCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _arcadeItaliaLock = new(1, 1);
    private bool _githubApiRateLimited;

    public BoxArtService(string baseDataDir)
    {
        _boxArtDir = Path.Combine(baseDataDir, "BoxArt");
        _cacheDir = Path.Combine(baseDataDir, "Cache");
        _treesDir = Path.Combine(_cacheDir, "trees");
        Directory.CreateDirectory(_boxArtDir);
        Directory.CreateDirectory(_cacheDir);
        Directory.CreateDirectory(_treesDir);

        if (!_http.DefaultRequestHeaders.UserAgent.ToString().Contains("OpenEmuWin"))
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenEmuWin/1.0 (+https://github.com/OpenEmu)");

        OpenVgdb = new OpenVgdbService(_cacheDir, _http);
        RomIdentifier = new RomIdentifierService(_cacheDir, _http);
    }

    /// <summary>Pre-warms OpenVGDB, No-Intro DATs, and GitHub tree caches once per console.</summary>
    public async Task WarmUpCachesForSystemsAsync(IEnumerable<ConsoleSystem> systems, CancellationToken ct = default)
    {
        var list = systems.DistinctBy(s => s.Id).ToList();
        var tasks = new List<Task>
        {
            OpenVgdb.EnsureInitializedAsync(ct)
        };
        foreach (var sys in list)
        {
            tasks.Add(RomIdentifier.EnsureDatLoadedAsync(sys, ct));
            foreach (var repo in sys.ThumbnailRepos)
                tasks.Add(GetOrLoadRepoIndexAsync(repo, ct));
        }
        await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Resolves a clean human-readable display title for a ROM using OpenVGDB, No-Intro DATs,
    /// PSP PARAM.SFO, Arcade Italia, and smart filename normalization.
    /// </summary>
    public async Task<string?> ResolveCanonicalTitleAsync(GameEntry game, CancellationToken ct = default)
    {
        var system = ConsoleSystem.GetById(game.SystemId);
        if (system == null) return null;

        var identity = await RomIdentifier.IdentifyAsync(game, system, ct);
        string rawFileBase = Path.GetFileNameWithoutExtension(game.RomPath);

        if (system.Id == "arcade")
        {
            var arcInfo = await QueryArcadeItaliaInfoAsync(rawFileBase, ct);
            string? arcTitle = !string.IsNullOrWhiteSpace(arcInfo.ShortTitle)
                ? arcInfo.ShortTitle
                : (!string.IsNullOrWhiteSpace(arcInfo.FullTitle) ? StripTags(arcInfo.FullTitle) : null);
            if (!string.IsNullOrWhiteSpace(arcTitle))
                return FormatDisplayTitle(arcTitle);
        }

        if (system.Id == "psp" && !string.IsNullOrWhiteSpace(identity.EmbeddedTitle))
            return FormatDisplayTitle(identity.EmbeddedTitle);

        var initialCandidates = BuildSearchCandidates(game.Title, rawFileBase, identity.NoIntroName, identity.EmbeddedTitle);
        var vgdb = await OpenVgdb.LookupAsync(system, identity.Crc32Candidates, identity.Serial, initialCandidates, ct);

        if (!string.IsNullOrWhiteSpace(vgdb?.CanonicalTitle))
            return FormatDisplayTitle(vgdb.CanonicalTitle);

        if (!string.IsNullOrWhiteSpace(identity.NoIntroName))
            return FormatDisplayTitle(identity.NoIntroName);

        return FormatDisplayTitle(rawFileBase);
    }

    public async Task<BoxArtFetchResult> FetchBoxArtAsync(GameEntry game, bool forceRefresh = false, CancellationToken ct = default)
    {
        var system = ConsoleSystem.GetById(game.SystemId);
        if (system == null)
            return new BoxArtFetchResult(null, null);

        RegisterGameTarget(game);
        if (!forceRefresh && !string.IsNullOrEmpty(game.CoverArtPath) && File.Exists(game.CoverArtPath))
            return new BoxArtFetchResult(game.CoverArtPath, game.CoverSource);

        if (forceRefresh)
            DeleteExistingCovers(game.Id, game.CoverArtPath);

        // Step 0: Identify ROM via CRC32 / No-Intro DAT / Header / OpenVGDB
        var identity = await RomIdentifier.IdentifyAsync(game, system, ct);
        string rawFileBase = Path.GetFileNameWithoutExtension(game.RomPath);

        var initialCandidates = BuildSearchCandidates(
            game.Title,
            rawFileBase,
            identity.NoIntroName,
            identity.EmbeddedTitle);

        var vgdb = await OpenVgdb.LookupAsync(system, identity.Crc32Candidates, identity.Serial, initialCandidates, ct);

        string? resolvedTitle =
            !string.IsNullOrWhiteSpace(identity.EmbeddedTitle) ? FormatDisplayTitle(identity.EmbeddedTitle) :
            !string.IsNullOrWhiteSpace(vgdb?.CanonicalTitle) ? FormatDisplayTitle(vgdb.CanonicalTitle) :
            !string.IsNullOrWhiteSpace(identity.NoIntroName) ? FormatDisplayTitle(identity.NoIntroName) :
            null;

        var allTitles = BuildSearchCandidates(
            identity.NoIntroName,
            vgdb?.CanonicalTitle,
            identity.EmbeddedTitle,
            game.Title,
            rawFileBase);

        // Arcade uses Arcade Italia first (MAME shortname -> flyer/cabinet/title), then curated boxart DBs before snaps
        if (system.Id == "arcade")
        {
            var arcadeRes = await TryFetchArcadeItaliaAsync(game, rawFileBase, allTitles, ct);
            if (arcadeRes.LocalPath != null)
                return arcadeRes;

            resolvedTitle ??= arcadeRes.ResolvedTitle;

            var ghArcadeBox = await TryFetchFromGitHubReposAsync(game, system, allTitles, new[] { "Named_Boxarts" }, ct);
            if (ghArcadeBox.LocalPath != null)
                return ghArcadeBox with { ResolvedTitle = resolvedTitle ?? ghArcadeBox.ResolvedTitle };

            var tgdbArc = await TryFetchTheGamesDbAsync(game.Id, system, allTitles, ct);
            if (tgdbArc != null)
                return new BoxArtFetchResult(tgdbArc, "TheGamesDB", resolvedTitle);

            var lbArc = await TryFetchLaunchBoxAsync(game.Id, system, allTitles, ct);
            if (lbArc != null)
                return new BoxArtFetchResult(lbArc, "LaunchBox", resolvedTitle);

            var ghArcadeFallback = await TryFetchFromGitHubReposAsync(game, system, allTitles, new[] { "Named_Titles", "Named_Snaps" }, ct);
            if (ghArcadeFallback.LocalPath != null)
                return ghArcadeFallback with { ResolvedTitle = resolvedTitle ?? ghArcadeFallback.ResolvedTitle };
        }

        // Source 1: Libretro Thumbnails (Named_Boxarts)
        var ghBox = await TryFetchFromGitHubReposAsync(game, system, allTitles, new[] { "Named_Boxarts" }, ct);
        if (ghBox.LocalPath != null)
            return ghBox with { ResolvedTitle = resolvedTitle ?? ghBox.ResolvedTitle };

        // Source 2: OpenVGDB releaseCoverFront (skip known Cloudflare-403 GameFAQs legacy links)
        if (!string.IsNullOrWhiteSpace(vgdb?.CoverUrl) && !IsKnownBlockedCoverHost(vgdb.CoverUrl))
        {
            var saved = await DownloadAndValidateImageAsync(game.Id, vgdb.CoverUrl, ct);
            if (saved != null)
                return new BoxArtFetchResult(saved, "OpenVGDB", resolvedTitle);
        }

        // Source 3: Console-specific direct sources (GameTDB for NDS & GameCube, Embedded ICON0.PNG for PSP, optional SteamGridDB)
        if (system.Id == "nds" && !string.IsNullOrWhiteSpace(identity.Serial))
        {
            var tdb = await TryFetchGameTdbDsAsync(game.Id, identity.Serial, ct);
            if (tdb != null)
                return new BoxArtFetchResult(tdb, "GameTDB", resolvedTitle);
        }
        if (system.Id == "gc" && !string.IsNullOrWhiteSpace(identity.Serial))
        {
            var tdbGc = await TryFetchGameTdbGcAsync(game.Id, identity.Serial, ct);
            if (tdbGc != null)
                return new BoxArtFetchResult(tdbGc, "GameTDB-GC", resolvedTitle);
        }
        if (system.Id == "psp" && identity.EmbeddedPngIcon is { Length: >= 800 })
        {
            var savedIcon = await SaveValidatedBytesAsync(game.Id, identity.EmbeddedPngIcon);
            if (savedIcon != null)
                return new BoxArtFetchResult(savedIcon, "PSP-ISO", resolvedTitle);
        }
        if (!string.IsNullOrWhiteSpace(SteamGridDbApiKey))
        {
            var sgdbUrls = await QuerySteamGridDbUrlsAsync(allTitles.FirstOrDefault() ?? game.Title, ct);
            foreach (var u in sgdbUrls.Take(2))
            {
                var saved = await DownloadAndValidateImageAsync(game.Id, u, ct);
                if (saved != null)
                    return new BoxArtFetchResult(saved, "SteamGridDB", resolvedTitle);
            }
        }

        // Source 4: TheGamesDB (platform-filtered curated cover art)
        var tgdbSaved = await TryFetchTheGamesDbAsync(game.Id, system, allTitles, ct);
        if (tgdbSaved != null)
            return new BoxArtFetchResult(tgdbSaved, "TheGamesDB", resolvedTitle);

        // Source 5: LaunchBox GamesDB (platform-filtered curated cover art)
        var lbSaved = await TryFetchLaunchBoxAsync(game.Id, system, allTitles, ct);
        if (lbSaved != null)
            return new BoxArtFetchResult(lbSaved, "LaunchBox", resolvedTitle);

        // Source 6: Wikipedia PageImage API (including fair-use cover art via pilicense=any)
        var wiki = await TryFetchWikipediaAsync(game.Id, system, allTitles, ct);
        if (wiki != null)
            return new BoxArtFetchResult(wiki, "Wikipedia", resolvedTitle);

        // Source 7: Verified Web Cover Search (Bing Images w/ strict game-title verification & CDN fallback)
        var webCover = await TryFetchStrictWebCoverAsync(game.Id, system, allTitles, ct);
        if (webCover != null)
            return new BoxArtFetchResult(webCover, "Web", resolvedTitle);

        // Source 8: Libretro Thumbnails fallback artwork (Named_Titles -> Named_Snaps)
        var ghFallback = await TryFetchFromGitHubReposAsync(game, system, allTitles, new[] { "Named_Titles", "Named_Snaps" }, ct);
        if (ghFallback.LocalPath != null)
            return ghFallback with { ResolvedTitle = resolvedTitle ?? ghFallback.ResolvedTitle };

        // Source 9: Internet Archive (home computers & pre-1990 cartridges)
        var iaSaved = await TryFetchInternetArchiveAsync(game.Id, system, allTitles, ct);
        if (iaSaved != null)
            return new BoxArtFetchResult(iaSaved, "Archive.org", resolvedTitle);

        return new BoxArtFetchResult(null, null, resolvedTitle);
    }

    public void ClearBoxArt(GameEntry game)
    {
        RegisterGameTarget(game);
        DeleteExistingCovers(game.Id, game.CoverArtPath);
        game.CoverArtPath = null;
        game.CoverSource = null;
        game.CoverFetchAttempted = true;
    }

    public string SetCustomBoxArt(GameEntry game, string sourceImagePath)
    {
        RegisterGameTarget(game);
        DeleteExistingCovers(game.Id, game.CoverArtPath);
        string ext = Path.GetExtension(sourceImagePath);
        if (string.IsNullOrEmpty(ext)) ext = ".png";
        string sysDir = Path.Combine(_boxArtDir, DataTaxonomyService.SanitizePortableName(game.SystemId.ToLowerInvariant(), "unknown", 48));
        string target = DataTaxonomyService.AllocateUniqueFilePath(sysDir, game.Title, ext, suffix: "_custom", currentOwnedPath: game.CoverArtPath);
        File.Copy(sourceImagePath, target, overwrite: true);
        game.CoverArtPath = target;
        game.CoverSource = "Custom";
        game.CoverFetchAttempted = true;
        return target;
    }

    private void DeleteExistingCovers(string gameId, string? currentCoverPath = null)
    {
        if (!string.IsNullOrWhiteSpace(currentCoverPath))
        {
            try
            {
                string full = Path.GetFullPath(currentCoverPath);
                string boxRoot = Path.GetFullPath(_boxArtDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (full.StartsWith(boxRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                    File.Delete(full);
            }
            catch { }
        }

        foreach (var f in Directory.EnumerateFiles(_boxArtDir, $"{gameId}*"))
        {
            try { File.Delete(f); } catch { }
        }
    }

    // -------------------------------------------------------------------------
    // Source 1 & 4: GitHub libretro-thumbnails (Cached Trees + Raw Fallback)
    // -------------------------------------------------------------------------

    private async Task<BoxArtFetchResult> TryFetchFromGitHubReposAsync(
        GameEntry game,
        ConsoleSystem system,
        List<string> titleCandidates,
        string[] folders,
        CancellationToken ct)
    {
        foreach (var repo in system.ThumbnailRepos)
        {
            var index = await GetOrLoadRepoIndexAsync(repo, ct);
            if (index != null && index.Entries.Count > 0)
            {
                foreach (var folder in folders)
                {
                    var match = FindBestIndexMatch(index, folder, titleCandidates);
                    if (match != null)
                    {
                        string url = BuildRawGitHubUrl(repo, match.Value.Folder, match.Value.FileName);
                        var saved = await DownloadAndValidateImageAsync(game.Id, url, ct);
                        if (saved != null)
                        {
                            string matchedTitle = FormatDisplayTitle(Path.GetFileNameWithoutExtension(match.Value.FileName));
                            return new BoxArtFetchResult(saved, folder == "Named_Boxarts" ? "Libretro" : $"Libretro-{folder}", matchedTitle);
                        }
                    }
                }
            }
            else if (folders.Contains("Named_Boxarts"))
            {
                // Rate-limit / offline fallback: probe direct raw.githubusercontent.com URLs
                foreach (var title in BuildDirectProbeNames(titleCandidates))
                {
                    string sanitized = Regex.Replace(title, @"[&\*/:`<>\?\\|]", "_").Trim();
                    string url = BuildRawGitHubUrl(repo, "Named_Boxarts", $"{sanitized}.png");
                    var saved = await DownloadAndValidateImageAsync(game.Id, url, ct);
                    if (saved != null)
                        return new BoxArtFetchResult(saved, "Libretro-Direct");
                }
            }
        }
        return new BoxArtFetchResult(null, null);
    }

    private volatile bool _libretroCdnUnavailable;

    private async Task<RepoIndex?> GetOrLoadRepoIndexAsync(string repo, CancellationToken ct)
    {
        if (_repoIndices.TryGetValue(repo, out var cached))
            return cached;

        var gate = _repoLocks.GetOrAdd(repo, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (_repoIndices.TryGetValue(repo, out cached))
                return cached;

            string cacheFile = Path.Combine(_treesDir, $"{repo}.txt");
            bool hasExistingCache = File.Exists(cacheFile) && new FileInfo(cacheFile).Length > 100;
            bool cacheValid = hasExistingCache &&
                (DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile)) < TimeSpan.FromDays(90);

            if (!cacheValid)
            {
                // Primary: official Libretro CDN directory index (thumbnails.libretro.com) — ZERO GitHub API rate-limit!
                List<string>? paths = _libretroCdnUnavailable ? null : await FetchLibretroCdnPathsAsync(repo, ct);
                if ((paths == null || paths.Count == 0) && !_githubApiRateLimited)
                    paths = await FetchGitHubRepoPathsAsync(repo, ct);

                if (paths is { Count: > 0 })
                {
                    await File.WriteAllLinesAsync(cacheFile, paths, ct);
                    cacheValid = true;
                }
                else if (hasExistingCache)
                {
                    // Preserve existing cached index if both online directory endpoints are temporarily unreachable
                    cacheValid = true;
                }
            }

            if (cacheValid)
            {
                var index = ParseRepoIndex(File.ReadLines(cacheFile));
                _repoIndices[repo] = index;
                return index;
            }
        }
        catch { }
        finally
        {
            gate.Release();
        }
        return null;
    }

    private async Task<List<string>?> FetchLibretroCdnPathsAsync(string repo, CancellationToken ct)
    {
        try
        {
            string cdnSys = RepoToCdnSystemName(repo);
            string[] folders = { "Named_Boxarts", "Named_Titles", "Named_Snaps" };
            var results = new List<string>(2048);
            var hrefRx = new Regex(@"href=""([^""]+\.(?:png|jpg))""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

            foreach (var folder in folders)
            {
                string url = $"https://thumbnails.libretro.com/{Uri.EscapeDataString(cdnSys)}/{folder}/";
                using var resp = await _http.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) continue;
                string html = await resp.Content.ReadAsStringAsync(ct);
                foreach (Match m in hrefRx.Matches(html))
                {
                    string rawHref = m.Groups[1].Value;
                    if (rawHref.StartsWith("http", StringComparison.OrdinalIgnoreCase) || rawHref.Contains('/'))
                        continue;
                    string decoded = Uri.UnescapeDataString(rawHref);
                    if (!string.IsNullOrWhiteSpace(decoded))
                        results.Add($"{folder}/{decoded}");
                }
            }

            if (results.Count == 0)
            {
                // Verify whether the CDN root itself is currently empty/offline to avoid spamming 404s per console
                try
                {
                    using var rootResp = await _http.GetAsync("https://thumbnails.libretro.com/Atari%20-%202600/", ct);
                    if (!rootResp.IsSuccessStatusCode)
                        _libretroCdnUnavailable = true;
                }
                catch { }
                return null;
            }

            return results.Distinct().ToList();
        }
        catch
        {
            return null;
        }
    }

    private static string RepoToCdnSystemName(string repo) => repo.Replace('_', ' ');

    private async Task<List<string>?> FetchGitHubRepoPathsAsync(string repo, CancellationToken ct)
    {
        try
        {
            string url = $"https://api.github.com/repos/libretro-thumbnails/{repo}/git/trees/master?recursive=1";
            using var resp = await _http.GetAsync(url, ct);
            if (resp.StatusCode == HttpStatusCode.Forbidden || (int)resp.StatusCode == 429)
            {
                _githubApiRateLimited = true;
                return null;
            }
            if (!resp.IsSuccessStatusCode) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            var results = new List<string>();
            bool truncated = root.TryGetProperty("truncated", out var tr) && tr.GetBoolean();
            string? boxartTreeUrl = null;
            string? titlesTreeUrl = null;

            if (root.TryGetProperty("tree", out var treeArr) && treeArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in treeArr.EnumerateArray())
                {
                    if (!item.TryGetProperty("path", out var pEl)) continue;
                    string? path = pEl.GetString();
                    if (string.IsNullOrEmpty(path)) continue;

                    string? type = item.TryGetProperty("type", out var tEl) ? tEl.GetString() : null;
                    if (type == "tree")
                    {
                        if (path == "Named_Boxarts" && item.TryGetProperty("url", out var u1)) boxartTreeUrl = u1.GetString();
                        if (path == "Named_Titles" && item.TryGetProperty("url", out var u2)) titlesTreeUrl = u2.GetString();
                        continue;
                    }

                    if (IsArtworkPath(path))
                        results.Add(path);
                }
            }

            // If massive repo (like MAME) truncated the recursive tree, fetch Named_Boxarts & Named_Titles subtrees directly
            if (truncated && boxartTreeUrl != null)
            {
                var extra = await FetchSubtreeFilesAsync(boxartTreeUrl, "Named_Boxarts", ct);
                results.AddRange(extra);
                if (titlesTreeUrl != null)
                    results.AddRange(await FetchSubtreeFilesAsync(titlesTreeUrl, "Named_Titles", ct));
            }

            return results.Distinct().ToList();
        }
        catch
        {
            return null;
        }
    }

    private async Task<List<string>> FetchSubtreeFilesAsync(string treeUrl, string folderPrefix, CancellationToken ct)
    {
        var list = new List<string>();
        try
        {
            using var resp = await _http.GetAsync(treeUrl, ct);
            if (!resp.IsSuccessStatusCode) return list;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.TryGetProperty("tree", out var arr))
            {
                foreach (var item in arr.EnumerateArray())
                {
                    string? p = item.TryGetProperty("path", out var pe) ? pe.GetString() : null;
                    if (!string.IsNullOrEmpty(p) && p.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                        list.Add($"{folderPrefix}/{p}");
                }
            }
        }
        catch { }
        return list;
    }

    private static bool IsArtworkPath(string path) =>
        (path.StartsWith("Named_Boxarts/", StringComparison.Ordinal) ||
         path.StartsWith("Named_Titles/", StringComparison.Ordinal) ||
         path.StartsWith("Named_Snaps/", StringComparison.Ordinal)) &&
        (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
         path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase));

    private static RepoIndex ParseRepoIndex(IEnumerable<string> lines)
    {
        var idx = new RepoIndex();
        foreach (var line in lines)
        {
            int slash = line.IndexOf('/');
            if (slash <= 0 || slash >= line.Length - 1) continue;
            string folder = line.Substring(0, slash);
            string fileName = line.Substring(slash + 1);
            string rawBase = Path.GetFileNameWithoutExtension(fileName);
            string norm = NormalizeForMatching(StripTags(rawBase));
            if (norm.Length > 0)
                idx.Entries.Add((folder, fileName, norm, rawBase));
        }
        return idx;
    }

    private static string BuildRawGitHubUrl(string repo, string folder, string fileName) =>
        $"https://raw.githubusercontent.com/libretro-thumbnails/{Uri.EscapeDataString(repo)}/master/{folder}/{Uri.EscapeDataString(fileName)}";

    /// <summary>
    /// Resolves Libretro Named_Titles ("Titolo") and Named_Snaps ("In-Game") sample screenshot URLs
    /// for the given console system and title candidates without downloading them yet.
    /// </summary>
    public async Task<List<(string Label, string Url, string Source)>> FindLibretroSampleScreenshotsAsync(
        ConsoleSystem system,
        IEnumerable<string> titleCandidates,
        CancellationToken ct = default)
    {
        var candidates = titleCandidates.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
        var results = new List<(string Label, string Url, string Source)>();
        if (candidates.Count == 0 || system.ThumbnailRepos.Length == 0)
            return results;

        var foundLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new[] { ("Named_Titles", "Titolo"), ("Named_Snaps", "In-Game") };

        foreach (var repo in system.ThumbnailRepos)
        {
            if (foundLabels.Count == folders.Length) break;

            RepoIndex? index = null;
            try
            {
                index = await GetOrLoadRepoIndexAsync(repo, ct);
            }
            catch { }

            if (index != null && index.Entries.Count > 0)
            {
                foreach (var (folder, label) in folders)
                {
                    if (foundLabels.Contains(label)) continue;
                    var match = FindBestIndexMatch(index, folder, candidates);
                    if (match != null)
                    {
                        string url = BuildRawGitHubUrl(repo, match.Value.Folder, match.Value.FileName);
                        results.Add((label, url, "Libretro"));
                        foundLabels.Add(label);
                    }
                }
            }
        }

        if (foundLabels.Count < folders.Length)
        {
            string primaryRepo = system.ThumbnailRepos[0];
            foreach (var (folder, label) in folders)
            {
                if (foundLabels.Contains(label)) continue;
                foreach (var title in BuildDirectProbeNames(candidates).Take(2))
                {
                    string sanitized = Regex.Replace(title, @"[&\*/:`<>\?\\|]", "_").Trim();
                    string url = BuildRawGitHubUrl(primaryRepo, folder, $"{sanitized}.png");
                    if (!results.Any(r => r.Url.Equals(url, StringComparison.OrdinalIgnoreCase)))
                        results.Add((label, url, "Libretro"));
                }
            }
        }

        return results;
    }

    // -------------------------------------------------------------------------
    // Source 3A: Arcade Italia (MAME / FBNeo shortnames)
    // -------------------------------------------------------------------------

    private async Task<(string? ShortTitle, string? FullTitle, string? ImageUrl)> QueryArcadeItaliaInfoAsync(
        string romShortName,
        CancellationToken ct)
    {
        if (_arcadeCache.TryGetValue(romShortName, out var cached))
            return cached;

        await _arcadeItaliaLock.WaitAsync(ct);
        try
        {
            if (_arcadeCache.TryGetValue(romShortName, out cached))
                return cached;

            // Respect Arcade Italia single-connection guideline
            await Task.Delay(160, ct);
            string apiUrl = $"https://adb.arcadeitalia.net/service_scraper.php?ajax=query_mame&game_name={Uri.EscapeDataString(romShortName)}";
            using var resp = await _http.GetAsync(apiUrl, ct);
            if (resp.IsSuccessStatusCode)
            {
                string json = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("result", out var resArr) &&
                    resArr.ValueKind == JsonValueKind.Array &&
                    resArr.GetArrayLength() > 0)
                {
                    var item = resArr[0];
                    string? shortTitle = item.TryGetProperty("short_title", out var st) ? st.GetString() : null;
                    string? fullTitle = item.TryGetProperty("title", out var tt) ? tt.GetString() : null;
                    string? imgUrl = null;
                    string[] imgFields = { "url_image_flyer", "url_image_cabinet", "url_image_title", "url_image_ingame" };
                    foreach (var field in imgFields)
                    {
                        if (item.TryGetProperty(field, out var imgEl) && !string.IsNullOrWhiteSpace(imgEl.GetString()))
                        {
                            imgUrl = imgEl.GetString();
                            break;
                        }
                    }

                    var res = (shortTitle, fullTitle, imgUrl);
                    _arcadeCache[romShortName] = res;
                    return res;
                }
            }
        }
        catch { }
        finally
        {
            _arcadeItaliaLock.Release();
        }

        _arcadeCache[romShortName] = (null, null, null);
        return (null, null, null);
    }

    private async Task<BoxArtFetchResult> TryFetchArcadeItaliaAsync(
        GameEntry game,
        string romShortName,
        List<string> canonicalTitles,
        CancellationToken ct)
    {
        var info = await QueryArcadeItaliaInfoAsync(romShortName, ct);
        if (!string.IsNullOrWhiteSpace(info.ShortTitle)) AddUnique(canonicalTitles, info.ShortTitle);
        if (!string.IsNullOrWhiteSpace(info.FullTitle)) AddUnique(canonicalTitles, info.FullTitle);

        string? resolvedTitle = !string.IsNullOrWhiteSpace(info.ShortTitle)
            ? FormatDisplayTitle(info.ShortTitle)
            : (!string.IsNullOrWhiteSpace(info.FullTitle) ? FormatDisplayTitle(info.FullTitle) : null);

        if (!string.IsNullOrWhiteSpace(info.ImageUrl))
        {
            var saved = await DownloadAndValidateImageAsync(game.Id, info.ImageUrl, ct);
            if (saved != null)
                return new BoxArtFetchResult(saved, "ArcadeItalia", resolvedTitle);
        }

        // Direct fallback URL pattern
        string[] directUrls =
        {
            $"https://adb.arcadeitalia.net/media/mame/machines/{Uri.EscapeDataString(romShortName)}/flyer",
            $"https://adb.arcadeitalia.net/media/mame/machines/{Uri.EscapeDataString(romShortName)}/title",
            $"https://adb.arcadeitalia.net/media/mame/machines/{Uri.EscapeDataString(romShortName)}/ingame"
        };
        foreach (var u in directUrls)
        {
            var saved = await DownloadAndValidateImageAsync(game.Id, u, ct);
            if (saved != null)
                return new BoxArtFetchResult(saved, "ArcadeItalia", resolvedTitle);
        }

        return new BoxArtFetchResult(null, null, resolvedTitle);
    }

    // -------------------------------------------------------------------------
    // Source 3B: GameTDB (Nintendo DS serial covers)
    // -------------------------------------------------------------------------

    private async Task<string?> TryFetchGameTdbDsAsync(string gameId, string serial, CancellationToken ct)
    {
        char regionChar = serial.Length >= 4 ? serial[3] : 'E';
        var regions = new List<string>();
        if (regionChar == 'E') regions.Add("US");
        else if (regionChar == 'P' || regionChar == 'X' || regionChar == 'Y') { regions.Add("EN"); regions.Add("EU"); }
        else if (regionChar == 'J') regions.Add("JA");
        foreach (var r in new[] { "US", "EN", "EU", "JA" })
        {
            if (!regions.Contains(r)) regions.Add(r);
        }

        foreach (var reg in regions)
        {
            string[] urls =
            {
                $"https://art.gametdb.com/ds/coverHQ/{reg}/{serial}.jpg",
                $"https://art.gametdb.com/ds/coverM/{reg}/{serial}.jpg",
                $"https://art.gametdb.com/ds/cover/{reg}/{serial}.png"
            };
            foreach (var u in urls)
            {
                var saved = await DownloadAndValidateImageAsync(gameId, u, ct);
                if (saved != null) return saved;
            }
        }
        return null;
    }

    // -------------------------------------------------------------------------
    // Source 5: Wikipedia PageImage API (with fair-use cover art via pilicense=any)
    // -------------------------------------------------------------------------

    private async Task<List<(string Url, string Title)>> QueryWikipediaUrlsAsync(
        ConsoleSystem? system,
        IEnumerable<string> queries,
        int limit,
        CancellationToken ct)
    {
        var results = new List<(string Url, string Title)>();
        var primary = queries
            .Select(q => NormalizeTitleArtifacts(StripTags(q)))
            .FirstOrDefault(t => t.Length >= 2);
        if (string.IsNullOrWhiteSpace(primary)) return results;

        try
        {
            string plat = system != null ? GetPlatformSearchMeta(system).WebName : "video game";
            string q = Uri.EscapeDataString($"{primary} {plat} video game");
            string apiUrl = $"https://en.wikipedia.org/w/api.php?action=query&generator=search&gsrsearch={q}&gsrlimit={Math.Clamp(limit, 1, 6)}&prop=pageimages&pilicense=any&pithumbsize=640&format=json";
            using var resp = await _http.GetAsync(apiUrl, ct);
            if (!resp.IsSuccessStatusCode) return results;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("query", out var queryEl) ||
                !queryEl.TryGetProperty("pages", out var pagesEl))
                return results;

            string normQuery = NormalizeForMatching(primary);
            var scored = new List<(double Score, string Url, string Title)>();
            foreach (var prop in pagesEl.EnumerateObject())
            {
                var page = prop.Value;
                string? pageTitle = page.TryGetProperty("title", out var pt) ? pt.GetString() : null;
                if (string.IsNullOrWhiteSpace(pageTitle)) continue;
                if (pageTitle.StartsWith("List of ", StringComparison.OrdinalIgnoreCase)) continue;

                if (!page.TryGetProperty("thumbnail", out var thumb) ||
                    !thumb.TryGetProperty("source", out var srcEl))
                    continue;

                string? imgUrl = srcEl.GetString();
                if (string.IsNullOrWhiteSpace(imgUrl) || imgUrl.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Filter out generic console hardware/company logo images unless game itself is named after them
                if ((imgUrl.Contains("Logo.", StringComparison.OrdinalIgnoreCase) ||
                     imgUrl.Contains("-Console-", StringComparison.OrdinalIgnoreCase) ||
                     imgUrl.Contains("-Set.png", StringComparison.OrdinalIgnoreCase)) &&
                    !primary.Contains("Logo", StringComparison.OrdinalIgnoreCase))
                    continue;

                string cleanPage = NormalizeTitleArtifacts(StripTags(pageTitle));
                double sc = ScoreCandidate(normQuery, NormalizeForMatching(cleanPage), pageTitle);
                if (sc >= 0.78)
                    scored.Add((sc, imgUrl, cleanPage));
            }

            foreach (var item in scored.OrderByDescending(x => x.Score))
            {
                if (!results.Any(r => r.Url.Equals(item.Url, StringComparison.OrdinalIgnoreCase)))
                    results.Add((item.Url, item.Title));
            }
        }
        catch { }

        return results;
    }

    private async Task<string?> TryFetchWikipediaAsync(
        string gameId,
        ConsoleSystem system,
        List<string> candidates,
        CancellationToken ct)
    {
        var hits = await QueryWikipediaUrlsAsync(system, candidates, limit: 4, ct);
        foreach (var (imgUrl, _) in hits.Take(2))
        {
            var saved = await DownloadAndValidateImageAsync(gameId, imgUrl, ct);
            if (saved != null) return saved;
        }
        return null;
    }

    // -------------------------------------------------------------------------
    // Fuzzy Index Matching & Title Normalization
    // -------------------------------------------------------------------------

    private (string Folder, string FileName)? FindBestIndexMatch(
        RepoIndex index,
        string targetFolder,
        List<string> titleCandidates)
    {
        // 1. Exact No-Intro / canonical base name match (highest precision)
        foreach (var cand in titleCandidates)
        {
            string sanitized = Regex.Replace(cand, @"[&\*/:`<>\?\\|]", "_").Trim();
            foreach (var e in index.Entries)
            {
                if (e.Folder != targetFolder) continue;
                if (e.RawBase.Equals(sanitized, StringComparison.OrdinalIgnoreCase) ||
                    e.RawBase.Equals(cand, StringComparison.OrdinalIgnoreCase))
                {
                    return (e.Folder, e.FileName);
                }
            }
        }

        // 2. Fuzzy normalized title scoring with sequel & region safeguards
        var normQueries = titleCandidates
            .SelectMany(ExpandTitleVariants)
            .Select(NormalizeForMatching)
            .Where(s => s.Length >= 2)
            .Distinct()
            .ToList();

        if (normQueries.Count == 0) return null;

        double bestScore = 0.0;
        (string Folder, string FileName)? best = null;

        foreach (var e in index.Entries)
        {
            if (e.Folder != targetFolder) continue;

            double entryBest = 0.0;
            foreach (var nq in normQueries)
            {
                double score = ScoreCandidate(nq, e.NormTitle, e.RawBase);
                if (score > entryBest) entryBest = score;
                if (entryBest >= 1.06) break;
            }

            if (entryBest > bestScore)
            {
                bestScore = entryBest;
                best = (e.Folder, e.FileName);
            }
        }

        return bestScore >= 0.80 ? best : null;
    }

    private double ScoreCandidate(string normQuery, string normEntry, string rawBase)
    {
        if (normQuery == normEntry)
            return 1.00 + RegionBonus(rawBase);

        // Sequel number safety: if either has trailing/standalone numbers, require them to match
        string qNums = ExtractNumbersSignature(normQuery);
        string eNums = ExtractNumbersSignature(normEntry);
        if (qNums != eNums)
            return 0.0;

        double sim = ScoreNormalizedPair(normQuery, normEntry, qNums == eNums);

        // Also match against base title before " - " / ": " subtitle (e.g. "Cycles, The - International Grand Prix Racing")
        string stripped = NormalizeTitleArtifacts(StripTags(rawBase));
        int sepIdx = stripped.IndexOf(" - ", StringComparison.Ordinal);
        if (sepIdx < 0) sepIdx = stripped.IndexOf(": ", StringComparison.Ordinal);
        if (sepIdx >= 3)
        {
            string mainPart = stripped.Substring(0, sepIdx).Trim();
            foreach (var variant in ExpandTitleVariants(mainPart))
            {
                string normMain = NormalizeForMatching(variant);
                if (normMain.Length < 2) continue;
                string mNums = ExtractNumbersSignature(normMain);
                if (mNums != qNums) continue;
                double mainSim = ScoreNormalizedPair(normQuery, normMain, sameNums: true) - 0.03;
                if (mainSim > sim) sim = mainSim;
            }
        }

        if (sim < 0.78) return sim;
        return sim + RegionBonus(rawBase);
    }

    private static double ScoreNormalizedPair(string normQuery, string normEntry, bool sameNums)
    {
        double sim = ComputeSimilarity(normQuery, normEntry);
        if (!sameNums || sim >= 0.90) return sim;

        // Safe token containment (e.g. "F-14 Tomcat" -> "Tomcat - The F-14 Fighter Simulator")
        var qToks = normQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var eToks = normEntry.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (qToks.Length >= 2 && eToks.Length <= qToks.Length * 2 + 1)
        {
            if (qToks.All(t => eToks.Contains(t)))
                sim = Math.Max(sim, 0.85);
            else if (eToks.Length >= 2 && eToks.All(t => qToks.Contains(t)) && qToks.Length <= eToks.Length * 2 + 1)
                sim = Math.Max(sim, 0.83);
        }
        return sim;
    }

    private double RegionBonus(string rawBase)
    {
        double bonus = 0.0;
        string prio = RegionPriority ?? "eu_us_jp";
        bool isEu = rawBase.Contains("(Europe", StringComparison.OrdinalIgnoreCase) ||
                    rawBase.Contains("(Italy", StringComparison.OrdinalIgnoreCase);
        bool isUs = rawBase.Contains("(USA)", StringComparison.OrdinalIgnoreCase);
        bool isUsEu = rawBase.Contains("(USA, Europe)", StringComparison.OrdinalIgnoreCase) ||
                      rawBase.Contains("(Europe, USA)", StringComparison.OrdinalIgnoreCase);
        bool isWorld = rawBase.Contains("(World)", StringComparison.OrdinalIgnoreCase);
        bool isJp = rawBase.Contains("(Japan", StringComparison.OrdinalIgnoreCase);

        if (prio == "jp_us_eu")
        {
            if (isJp) bonus += 0.065;
            else if (isWorld) bonus += 0.055;
            else if (isUs || isUsEu) bonus += 0.045;
            else if (isEu) bonus += 0.035;
        }
        else if (prio == "us_eu_jp")
        {
            if (isUs) bonus += 0.065;
            else if (isUsEu) bonus += 0.060;
            else if (isWorld) bonus += 0.055;
            else if (isEu) bonus += 0.045;
            else if (isJp) bonus += 0.020;
        }
        else // default: eu_us_jp
        {
            if (isEu) bonus += 0.065;
            else if (isUsEu) bonus += 0.060;
            else if (isWorld) bonus += 0.055;
            else if (isUs) bonus += 0.045;
            else if (isJp) bonus += 0.020;
        }

        if (rawBase.Contains("(Beta", StringComparison.OrdinalIgnoreCase) ||
            rawBase.Contains("(Proto", StringComparison.OrdinalIgnoreCase) ||
            rawBase.Contains("(Demo", StringComparison.OrdinalIgnoreCase) ||
            rawBase.Contains("(Sample", StringComparison.OrdinalIgnoreCase) ||
            rawBase.Contains("(Unl)", StringComparison.OrdinalIgnoreCase))
            bonus -= 0.08;

        return bonus;
    }

    private static List<string> BuildSearchCandidates(params string?[] inputs)
    {
        var primaryList = new List<string>();
        var secondaryList = new List<string>();

        foreach (var raw in inputs)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim();
            AddUnique(primaryList, trimmed);

            string clean = NormalizeTitleArtifacts(StripTags(trimmed));
            if (!clean.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                AddUnique(primaryList, clean);

            // Scene / catalog numeric prefix (with or without hyphen, e.g. "5585 - Pokemon" or "1476 FORBIDDEN FOREST")
            var sceneMatch = Regex.Match(clean, @"^(\d{3,5})\s*(?:[-_.]\s*|\s+)(.+)$");
            if (sceneMatch.Success && int.TryParse(sceneMatch.Groups[1].Value, out int num) && (num < 1970 || num > 2030))
            {
                string noNum = sceneMatch.Groups[2].Value.Trim();
                AddUnique(primaryList, noNum);
                clean = noNum;
            }

            // Disk side / revision / author suffix cleanup for fallback search
            string noSide = Regex.Replace(clean, @"(?:\s*[_\-\s](?:side|disk|disc|part|tape)\s*[0-9a-zA-Z]+)+$", "", RegexOptions.IgnoreCase).Trim();
            noSide = Regex.Replace(noSide, @"\s+\bv\d+(?:\.\d+)+(?:\s+rev\s+[\d.]+)?$", "", RegexOptions.IgnoreCase).Trim();
            if (noSide.Length >= 2 && !noSide.Equals(clean, StringComparison.OrdinalIgnoreCase))
                AddUnique(primaryList, noSide);

            string noAuthor = Regex.Replace(noSide, @"\s+by\s+[A-Z][\w\s.']+$", "", RegexOptions.IgnoreCase).Trim();
            if (noAuthor.Length >= 3 && !noAuthor.Equals(noSide, StringComparison.OrdinalIgnoreCase))
                AddUnique(secondaryList, noAuthor);

            // Subtitle split (kept secondary so full title matches always win first)
            int colon = noAuthor.IndexOf(": ", StringComparison.Ordinal);
            if (colon >= 4) AddUnique(secondaryList, noAuthor.Substring(0, colon).Trim());
            int dash = noAuthor.IndexOf(" - ", StringComparison.Ordinal);
            if (dash >= 4) AddUnique(secondaryList, noAuthor.Substring(0, dash).Trim());
        }

        foreach (var s in secondaryList)
            AddUnique(primaryList, s);
        return primaryList;
    }

    private static string NormalizeTitleArtifacts(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return s;
        // Collapse double-dots ("Armor..Attack" -> "Armor Attack"), underscores, and trailing No-Intro tildes ("2.6 ~")
        string cleaned = Regex.Replace(s, @"\.{2,}", " ");
        cleaned = cleaned.Replace('_', ' ');
        cleaned = Regex.Replace(cleaned, @"\s*[~]+\s*$", "");
        return Regex.Replace(cleaned, @"\s+", " ").Trim();
    }

    private static IEnumerable<string> ExpandTitleVariants(string title)
    {
        string clean = NormalizeTitleArtifacts(StripTags(title));
        yield return clean;

        // Swap "Title, The" <-> "The Title"
        if (clean.EndsWith(", The", StringComparison.OrdinalIgnoreCase))
            yield return "The " + clean.Substring(0, clean.Length - 5).Trim();
        else if (clean.StartsWith("The ", StringComparison.OrdinalIgnoreCase))
            yield return clean.Substring(4).Trim() + ", The";

        if (clean.EndsWith(", A", StringComparison.OrdinalIgnoreCase))
            yield return "A " + clean.Substring(0, clean.Length - 3).Trim();
    }

    private static List<string> BuildDirectProbeNames(List<string> candidates)
    {
        var probes = new List<string>();
        foreach (var c in candidates)
        {
            AddUnique(probes, c);
            string clean = StripTags(c);
            AddUnique(probes, $"{clean} (USA)");
            AddUnique(probes, $"{clean} (USA, Europe)");
            AddUnique(probes, $"{clean} (World)");
            AddUnique(probes, $"{clean} (Europe)");
            AddUnique(probes, $"{clean} (Japan)");
            AddUnique(probes, clean);
        }
        return probes;
    }

    private static string StripTags(string s)
    {
        string clean = Regex.Replace(s, @"\s*[\(\[].*?[\)\]]", " ");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        return string.IsNullOrWhiteSpace(clean) ? s.Trim() : clean;
    }

    private static readonly HashSet<string> PreservedUpperTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "ABPA", "II", "III", "IV", "V", "VI", "VII", "VIII", "3-D", "3D",
        "NBA", "NFL", "NHL", "MLB", "BMX", "TV", "USA", "BIOS", "UFO", "Q*BERT"
    };

    private static readonly HashSet<string> LowerStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "at", "by", "for", "from", "in", "of", "on", "or", "the", "to", "vs", "with"
    };

    /// <summary>
    /// Cleans a raw ROM/database title into an OpenEmu-style display title:
    /// strips region/dump tags, removes scene numbering prefixes, flips ", The", and fixes ALL-CAPS.
    /// </summary>
    public static string FormatDisplayTitle(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return raw;

        string clean = StripTags(raw);

        // Strip leading 4-digit scene numbers (e.g. "5585 - Pokemon - Black Version") while preserving years like "2010 - ..."
        var sceneMatch = Regex.Match(clean, @"^(\d{3,5})\s*-\s*(.+)$");
        if (sceneMatch.Success && int.TryParse(sceneMatch.Groups[1].Value, out int num) && (num < 1970 || num > 2030))
            clean = sceneMatch.Groups[2].Value.Trim();

        // Flip trailing ", The" / ", A" / ", An"
        if (clean.EndsWith(", The", StringComparison.OrdinalIgnoreCase))
            clean = "The " + clean.Substring(0, clean.Length - 5).Trim();
        else if (clean.EndsWith(", A", StringComparison.OrdinalIgnoreCase))
            clean = "A " + clean.Substring(0, clean.Length - 3).Trim();
        else if (clean.EndsWith(", An", StringComparison.OrdinalIgnoreCase))
            clean = "An " + clean.Substring(0, clean.Length - 4).Trim();

        // Convert ALL-CAPS strings (like "ALIEN", "OKIEDOKE") into clean Title Case
        var letters = clean.Where(char.IsLetter).ToArray();
        if (letters.Length >= 3 && letters.All(char.IsUpper))
        {
            var words = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (PreservedUpperTokens.Contains(w)) continue;
                if (i > 0 && LowerStopWords.Contains(w))
                    words[i] = w.ToLowerInvariant();
                else if (w.Length > 1)
                    words[i] = char.ToUpperInvariant(w[0]) + w.Substring(1).ToLowerInvariant();
            }
            clean = string.Join(" ", words);
        }

        return clean;
    }

    private static string NormalizeForMatching(string s)
    {
        s = s.ToLowerInvariant()
             .Replace("&", " and ")
             .Replace("_", " ")
             .Replace("+", " plus ");
        // Normalize common Roman numeral sequels at word boundaries
        s = Regex.Replace(s, @"\biii\b", "3");
        s = Regex.Replace(s, @"\bii\b", "2");
        s = Regex.Replace(s, @"\biv\b", "4");
        s = Regex.Replace(s, @"[^a-z0-9\s]", " ");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }

    private static string ExtractNumbersSignature(string norm)
    {
        var nums = Regex.Matches(norm, @"\b\d+\b").Select(m => m.Value);
        return string.Join(",", nums);
    }

    private static double ComputeSimilarity(string a, string b)
    {
        if (a == b) return 1.0;
        if (a.Length == 0 || b.Length == 0) return 0.0;

        var tokensA = a.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var tokensB = b.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int inter = tokensA.Intersect(tokensB).Count();
        int union = tokensA.Union(tokensB).Count();
        double jaccard = union > 0 ? (double)inter / union : 0.0;

        // Character-level Levenshtein without spaces
        string ca = a.Replace(" ", "");
        string cb = b.Replace(" ", "");
        int dist = Levenshtein(ca, cb);
        int maxLen = Math.Max(ca.Length, cb.Length);
        double lev = maxLen > 0 ? 1.0 - (double)dist / maxLen : 0.0;

        return Math.Max(jaccard, lev);
    }

    private static int Levenshtein(string s, string t)
    {
        int n = s.Length, m = t.Length;
        var d = new int[m + 1];
        for (int j = 0; j <= m; j++) d[j] = j;

        for (int i = 1; i <= n; i++)
        {
            int prev = d[0];
            d[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int temp = d[j];
                int cost = s[i - 1] == t[j - 1] ? 0 : 1;
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + cost);
                prev = temp;
            }
        }
        return d[m];
    }

    private static void AddUnique(List<string> list, string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !list.Contains(value, StringComparer.OrdinalIgnoreCase))
            list.Add(value);
    }

    // -------------------------------------------------------------------------
    // Image Download, Fallback Chain & Magic-Byte Validation
    // -------------------------------------------------------------------------

    private static bool IsKnownBlockedCoverHost(string url) =>
        url.Contains("gamefaqs.gamespot.com", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("www.gamefaqs.com", StringComparison.OrdinalIgnoreCase);

    private static bool ShouldUseCuratedHttpClient(string url) =>
        url.Contains("libretro.com", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("github", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("wikipedia.org", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("wikimedia.org", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("arcadeitalia.net", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("gametdb.com", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("steamgriddb.com", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("archive.org", StringComparison.OrdinalIgnoreCase);

    private async Task<byte[]?> TryFetchValidatedImageSingleAsync(string url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(7));

            var client = ShouldUseCuratedHttpClient(url) ? _http : _webHttp;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!ShouldUseCuratedHttpClient(url) && Uri.TryCreate(url, UriKind.Absolute, out var parsedUri))
            {
                req.Headers.Referrer = new Uri($"{parsedUri.Scheme}://{parsedUri.Authority}/");
            }

            using var resp = await client.SendAsync(req, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            var bytes = await resp.Content.ReadAsByteArrayAsync(timeoutCts.Token);
            if (bytes.Length < 800 || DetectImageExtension(bytes) == null)
                return null;
            return bytes;
        }
        catch
        {
            return null;
        }
    }

    public async Task<byte[]?> DownloadImageBytesWithFallbackAsync(
        string url,
        string? fallbackUrl = null,
        CancellationToken ct = default)
    {
        var candidates = new List<string>(4);
        if (!string.IsNullOrWhiteSpace(url)) candidates.Add(url);

        // Automatic TheGamesDB resolution downgrade fallback: /original/ -> /large/ -> /thumb/
        if (url.Contains("cdn.thegamesdb.net/images/original/", StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(url.Replace("/images/original/", "/images/large/", StringComparison.OrdinalIgnoreCase));
            candidates.Add(url.Replace("/images/original/", "/images/thumb/", StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(fallbackUrl) && !candidates.Contains(fallbackUrl, StringComparer.OrdinalIgnoreCase))
            candidates.Add(fallbackUrl);

        foreach (var cand in candidates)
        {
            if (ct.IsCancellationRequested) break;
            var bytes = await TryFetchValidatedImageSingleAsync(cand, ct);
            if (bytes != null) return bytes;
        }
        return null;
    }

    private async Task<string?> DownloadAndValidateImageAsync(string gameId, string url, CancellationToken ct, string? fallbackUrl = null)
    {
        var bytes = await DownloadImageBytesWithFallbackAsync(url, fallbackUrl, ct);
        return bytes != null ? await SaveValidatedBytesAsync(gameId, bytes) : null;
    }

    private Task<byte[]?> DownloadImageBytesAsync(string url, CancellationToken ct, string? fallbackUrl = null) =>
        DownloadImageBytesWithFallbackAsync(url, fallbackUrl, ct);

    private async Task<string?> SaveValidatedBytesAsync(string gameId, byte[] bytes)
    {
        if (bytes.Length < 800) return null;
        string? ext = DetectImageExtension(bytes);
        if (ext == null) return null;

        // Transcode WebP to PNG so WPF BitmapImage decodes reliably on all Windows machines
        if (string.Equals(ext, ".webp", StringComparison.OrdinalIgnoreCase))
        {
            byte[]? pngBytes = TryTranscodeToPng(bytes);
            if (pngBytes != null)
            {
                bytes = pngBytes;
                ext = ".png";
            }
        }

        string targetFile;
        if (_gameTargets.TryGetValue(gameId, out var info))
        {
            string sysDir = Path.Combine(_boxArtDir, DataTaxonomyService.SanitizePortableName(info.SystemId.ToLowerInvariant(), "unknown", 48));
            targetFile = DataTaxonomyService.AllocateUniqueFilePath(sysDir, info.Title, ext, suffix: "", currentOwnedPath: info.CurrentPath);
        }
        else
        {
            targetFile = Path.Combine(_boxArtDir, $"{gameId}{ext}");
        }

        await File.WriteAllBytesAsync(targetFile, bytes);
        return targetFile;
    }

    private static byte[]? TryTranscodeToPng(byte[] rawBytes)
    {
        try
        {
            using var ms = new MemoryStream(rawBytes);
            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(
                ms,
                System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,
                System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(decoder.Frames[0]));
            using var outMs = new MemoryStream();
            encoder.Save(outMs);
            return outMs.ToArray();
        }
        catch
        {
            return null;
        }
    }

    // -------------------------------------------------------------------------
    // Source 3C: GameTDB (GameCube 6-char GameID covers)
    // -------------------------------------------------------------------------

    private List<string> BuildGameTdbRegionOrder(string serial)
    {
        var regions = new List<string>();
        char regionChar = serial.Length >= 4 ? serial[3] : 'E';
        if (regionChar == 'P' || regionChar == 'X' || regionChar == 'Y' || regionChar == 'D' || regionChar == 'F' || regionChar == 'I')
        {
            regions.Add("EN");
            regions.Add("EU");
            regions.Add("IT");
        }
        else if (regionChar == 'E') regions.Add("US");
        else if (regionChar == 'J') regions.Add("JA");

        string[] prioOrder = (RegionPriority ?? "eu_us_jp") switch
        {
            "us_eu_jp" => new[] { "US", "EN", "EU", "JA" },
            "jp_us_eu" => new[] { "JA", "US", "EN", "EU" },
            _ => new[] { "EN", "EU", "US", "JA" }
        };
        foreach (var r in prioOrder)
        {
            if (!regions.Contains(r)) regions.Add(r);
        }
        return regions;
    }

    private async Task<string?> TryFetchGameTdbGcAsync(string gameId, string serial, CancellationToken ct)
    {
        foreach (var reg in BuildGameTdbRegionOrder(serial))
        {
            string[] urls =
            {
                $"https://art.gametdb.com/wii/coverHQ/{reg}/{serial}.jpg",
                $"https://art.gametdb.com/wii/cover/{reg}/{serial}.png",
                $"https://art.gametdb.com/wii/cover3D/{reg}/{serial}.png"
            };
            foreach (var u in urls)
            {
                var saved = await DownloadAndValidateImageAsync(gameId, u, ct);
                if (saved != null) return saved;
            }
        }
        return null;
    }

    // -------------------------------------------------------------------------
    // Source 3D: Optional SteamGridDB (user API key in Preferences)
    // -------------------------------------------------------------------------

    private async Task<List<string>> QuerySteamGridDbUrlsAsync(string rawTitle, CancellationToken ct)
    {
        var urls = new List<string>();
        string key = SteamGridDbApiKey?.Trim() ?? "";
        if (string.IsNullOrEmpty(key)) return urls;

        string clean = StripTags(rawTitle).Trim();
        if (clean.Length < 2) return urls;

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://www.steamgriddb.com/api/v2/search/autocomplete/{Uri.EscapeDataString(clean)}");
            req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return urls;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() == 0)
                return urls;

            int sgdbId = data[0].GetProperty("id").GetInt32();
            using var req2 = new HttpRequestMessage(HttpMethod.Get,
                $"https://www.steamgriddb.com/api/v2/grids/game/{sgdbId}?dimensions=600x900,342x482,660x930,512x512&types=static");
            req2.Headers.TryAddWithoutValidation("Authorization", $"Bearer {key}");
            using var resp2 = await _http.SendAsync(req2, ct);
            if (!resp2.IsSuccessStatusCode) return urls;

            using var doc2 = JsonDocument.Parse(await resp2.Content.ReadAsStringAsync(ct));
            if (doc2.RootElement.TryGetProperty("data", out var grids) && grids.ValueKind == JsonValueKind.Array)
            {
                foreach (var g in grids.EnumerateArray().Take(6))
                {
                    if (g.TryGetProperty("url", out var uEl))
                    {
                        string? u = uEl.GetString();
                        if (!string.IsNullOrWhiteSpace(u)) urls.Add(u);
                    }
                }
            }
        }
        catch { }
        return urls;
    }

    // -------------------------------------------------------------------------
    // Platform Search Metadata Mapping
    // -------------------------------------------------------------------------

    private static readonly Dictionary<string, PlatformSearchMeta> PlatformMetaMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nes"] = new("Nintendo NES", new[] { 7 }, new[] { "Nintendo Entertainment System" }, new[] { "softwarelibrary_nes" }),
        ["snes"] = new("Super Nintendo SNES", new[] { 6 }, new[] { "Super Nintendo Entertainment System" }, new[] { "softwarelibrary_snes" }),
        ["n64"] = new("Nintendo 64", new[] { 3 }, new[] { "Nintendo 64" }, Array.Empty<string>()),
        ["gb"] = new("Game Boy Color", new[] { 41, 4 }, new[] { "Nintendo Game Boy Color", "Nintendo Game Boy" }, Array.Empty<string>()),
        ["gba"] = new("Game Boy Advance", new[] { 5 }, new[] { "Nintendo Game Boy Advance" }, Array.Empty<string>()),
        ["nds"] = new("Nintendo DS", new[] { 8 }, new[] { "Nintendo DS" }, Array.Empty<string>()),
        ["gc"] = new("GameCube", new[] { 2 }, new[] { "Nintendo GameCube" }, Array.Empty<string>()),
        ["virtualboy"] = new("Virtual Boy", new[] { 4918 }, new[] { "Nintendo Virtual Boy" }, Array.Empty<string>()),
        ["fds"] = new("Famicom Disk System", new[] { 4936 }, new[] { "Nintendo Famicom Disk System" }, Array.Empty<string>()),
        ["genesis"] = new("Sega Genesis Mega Drive", new[] { 18, 36 }, new[] { "Sega Genesis" }, Array.Empty<string>()),
        ["sms"] = new("Sega Master System", new[] { 35 }, new[] { "Sega Master System" }, Array.Empty<string>()),
        ["gg"] = new("Sega Game Gear", new[] { 20 }, new[] { "Sega Game Gear" }, Array.Empty<string>()),
        ["sg1000"] = new("Sega SG-1000", new[] { 4949 }, new[] { "Sega SG-1000" }, Array.Empty<string>()),
        ["segacd"] = new("Sega CD Mega CD", new[] { 21 }, new[] { "Sega CD" }, Array.Empty<string>()),
        ["sega32x"] = new("Sega 32X", new[] { 33 }, new[] { "Sega 32X" }, Array.Empty<string>()),
        ["saturn"] = new("Sega Saturn", new[] { 17 }, new[] { "Sega Saturn" }, Array.Empty<string>()),
        ["psx"] = new("PlayStation PS1", new[] { 10 }, new[] { "Sony Playstation" }, Array.Empty<string>()),
        ["psp"] = new("PSP PlayStation Portable", new[] { 13 }, new[] { "Sony PSP", "Sony PSP Minis" }, Array.Empty<string>()),
        ["atari2600"] = new("Atari 2600", new[] { 22 }, new[] { "Atari 2600" }, new[] { "atari_2600_library" }),
        ["atari5200"] = new("Atari 5200", new[] { 26 }, new[] { "Atari 5200" }, Array.Empty<string>()),
        ["atari7800"] = new("Atari 7800", new[] { 27 }, new[] { "Atari 7800" }, Array.Empty<string>()),
        ["lynx"] = new("Atari Lynx", new[] { 4924 }, new[] { "Atari Lynx" }, Array.Empty<string>()),
        ["intellivision"] = new("Intellivision", new[] { 32 }, new[] { "Mattel Intellivision" }, Array.Empty<string>()),
        ["colecovision"] = new("ColecoVision", new[] { 31 }, new[] { "ColecoVision" }, Array.Empty<string>()),
        ["vectrex"] = new("Vectrex", new[] { 4939 }, new[] { "GCE Vectrex" }, Array.Empty<string>()),
        ["arcade"] = new("Arcade MAME", new[] { 23, 24 }, new[] { "Arcade", "SNK Neo Geo MVS", "SNK Neo Geo AES" }, new[] { "internetarcade" }),
        ["pce"] = new("TurboGrafx 16 PC Engine", new[] { 34 }, new[] { "NEC TurboGrafx-16" }, Array.Empty<string>()),
        ["pcecd"] = new("TurboGrafx CD PC Engine CD", new[] { 4955 }, new[] { "NEC TurboGrafx-CD" }, Array.Empty<string>()),
        ["pcfx"] = new("NEC PC-FX", new[] { 4930 }, new[] { "NEC PC-FX" }, Array.Empty<string>()),
        ["ngp"] = new("Neo Geo Pocket Color", new[] { 4923, 4922 }, new[] { "SNK Neo Geo Pocket Color", "SNK Neo Geo Pocket" }, Array.Empty<string>()),
        ["wonderswan"] = new("WonderSwan Color", new[] { 4926, 4925 }, new[] { "WonderSwan Color", "WonderSwan" }, Array.Empty<string>()),
        ["odyssey2"] = new("Odyssey 2 Videopac", new[] { 4927 }, new[] { "Magnavox Odyssey 2", "Philips Videopac+" }, Array.Empty<string>()),
        ["dos"] = new("MS-DOS PC game", new[] { 1 }, new[] { "MS-DOS" }, new[] { "softwarelibrary_msdos_games", "softwarelibrary_msdos" }),
        ["amiga"] = new("Commodore Amiga", new[] { 4911 }, new[] { "Commodore Amiga", "Commodore Amiga CD32" }, new[] { "softwarelibrary_amiga" }),
        ["c64"] = new("Commodore 64 C64", new[] { 40 }, new[] { "Commodore 64" }, new[] { "softwarelibrary_c64" }),
        ["scummvm"] = new("ScummVM", new[] { 1, 4911 }, new[] { "ScummVM", "MS-DOS", "Commodore Amiga" }, Array.Empty<string>()),
        ["msx"] = new("MSX", new[] { 4929 }, new[] { "Microsoft MSX", "Microsoft MSX2" }, Array.Empty<string>()),
        ["zxspectrum"] = new("ZX Spectrum", new[] { 4913 }, new[] { "Sinclair ZX Spectrum" }, new[] { "softwarelibrary_zx_spectrum" }),
        ["atarist"] = new("Atari ST", new[] { 4937 }, new[] { "Atari ST" }, Array.Empty<string>()),
        ["amstradcpc"] = new("Amstrad CPC", new[] { 4914 }, new[] { "Amstrad CPC" }, Array.Empty<string>()),
        ["apple2"] = new("Apple II", new[] { 4942 }, new[] { "Apple II", "Apple IIe" }, new[] { "softwarelibrary_apple" }),
        ["apple2gs"] = new("Apple IIGS", new[] { 4942 }, new[] { "Apple IIGS", "Apple II" }, new[] { "softwarelibrary_apple_iigs", "softwarelibrary_apple" }),
        ["vic20"] = new("Commodore VIC-20", new[] { 4945 }, new[] { "Commodore VIC-20" }, Array.Empty<string>()),
        ["plus4"] = new("Commodore Plus/4", new[] { 4946 }, new[] { "Commodore Plus/4", "Commodore 16" }, Array.Empty<string>()),
        ["atari800"] = new("Atari 8-bit", new[] { 4943 }, new[] { "Atari 8-bit", "Atari 800" }, new[] { "softwarelibrary_atari_8bit" }),
        ["x68000"] = new("Sharp X68000", new[] { 4931 }, new[] { "Sharp X68000" }, Array.Empty<string>())
    };

    private static PlatformSearchMeta GetPlatformSearchMeta(ConsoleSystem system) =>
        PlatformMetaMap.TryGetValue(system.Id, out var meta)
            ? meta
            : new PlatformSearchMeta(system.Name, Array.Empty<int>(), new[] { system.Name }, Array.Empty<string>());

    // -------------------------------------------------------------------------
    // Source 4 & 5: Dedicated Curated Retro Databases (TheGamesDB & LaunchBox)
    // -------------------------------------------------------------------------

    private async Task<List<(string Title, string Platform, string ThumbUrl, string RegionHint)>> FetchTheGamesDbPageAsync(
        string cleanQuery,
        int[] platformIds,
        CancellationToken ct)
    {
        string key = $"{cleanQuery}|{string.Join(",", platformIds)}";
        if (_tgdbCache.TryGetValue(key, out var cached))
            return cached;

        var hits = new List<(string Title, string Platform, string ThumbUrl, string RegionHint)>();
        try
        {
            string platParams = platformIds.Length > 0
                ? string.Concat(platformIds.Select(id => $"&platform_id%5B%5D={id}"))
                : "";
            string url = $"https://thegamesdb.net/search.php?name={Uri.EscapeDataString(cleanQuery)}{platParams}";

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await _webHttp.GetAsync(url, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return hits;

            string html = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            var cardRx = new Regex(
                @"<img[^>]+class=""card-img-top""[^>]+src=""(https://cdn\.thegamesdb\.net/images/[^""]+)""[\s\S]{1,500}?<div[^>]+class=""card-footer[^>]*>\s*<p>([\s\S]*?)</p>([\s\S]{1,400}?)<p\s+class=""text-muted"">([^<]+)</p>",
                RegexOptions.IgnoreCase | RegexOptions.Compiled);

            foreach (Match m in cardRx.Matches(html))
            {
                string thumb = m.Groups[1].Value.Trim();
                if (thumb.Contains("placeholder", StringComparison.OrdinalIgnoreCase) ||
                    thumb.Contains("missing", StringComparison.OrdinalIgnoreCase))
                    continue;

                string title = WebUtility.HtmlDecode(Regex.Replace(m.Groups[2].Value, "<[^>]+>", "")).Trim();
                string midHtml = WebUtility.HtmlDecode(Regex.Replace(m.Groups[3].Value, "<[^>]+>", " "));
                midHtml = Regex.Replace(midHtml, @"\s+", " ").Trim();
                string plat = WebUtility.HtmlDecode(m.Groups[4].Value).Trim();

                if (!string.IsNullOrWhiteSpace(title))
                    hits.Add((title, plat, thumb, midHtml));
            }

            if (_tgdbCache.Count > 400) _tgdbCache.Clear();
            _tgdbCache[key] = hits;
        }
        catch { }
        return hits;
    }

    private async Task<List<(double Score, CoverCandidate Candidate)>> QueryTheGamesDbCandidatesAsync(
        ConsoleSystem system,
        List<string> titleCandidates,
        bool filterByPlatform,
        CancellationToken ct)
    {
        var meta = GetPlatformSearchMeta(system);
        int[] platIds = filterByPlatform ? meta.TheGamesDbIds : Array.Empty<int>();
        var normQueries = titleCandidates
            .SelectMany(ExpandTitleVariants)
            .Select(NormalizeForMatching)
            .Where(s => s.Length >= 2)
            .Distinct()
            .ToList();

        var scored = new List<(double Score, CoverCandidate Candidate)>();
        var seenThumbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in titleCandidates.Select(CleanSearchQuery).Where(s => s.Length >= 2).Distinct().Take(2))
        {
            var rows = await FetchTheGamesDbPageAsync(q, platIds, ct);
            foreach (var row in rows)
            {
                if (!seenThumbs.Add(row.ThumbUrl)) continue;

                string normRow = NormalizeForMatching(StripTags(row.Title));
                double best = 0.0;
                foreach (var nq in normQueries)
                {
                    double sc = ScoreCandidate(nq, normRow, row.Title);
                    if (sc > best) best = sc;
                }

                if (row.ThumbUrl.Contains("/boxart/front/", StringComparison.OrdinalIgnoreCase))
                    best += 0.12;
                else if (row.ThumbUrl.Contains("/boxart/", StringComparison.OrdinalIgnoreCase))
                    best += 0.04;
                else if (row.ThumbUrl.Contains("/clearlogo/", StringComparison.OrdinalIgnoreCase))
                    best -= 0.08;

                // Region hint preference from TGDB card footer (e.g. Europe / United States / Japan)
                if (row.RegionHint.Contains("Europe", StringComparison.OrdinalIgnoreCase))
                    best += (RegionPriority == "eu_us_jp" ? 0.04 : 0.01);
                else if (row.RegionHint.Contains("United States", StringComparison.OrdinalIgnoreCase) ||
                         row.RegionHint.Contains("NTSC", StringComparison.OrdinalIgnoreCase))
                    best += (RegionPriority == "us_eu_jp" ? 0.04 : 0.02);

                double minAccept = filterByPlatform ? 0.58 : 0.68;
                if (best < minAccept) continue;

                string origUrl = row.ThumbUrl.Replace("/images/thumb/", "/images/original/", StringComparison.OrdinalIgnoreCase);
                string largeUrl = row.ThumbUrl.Replace("/images/thumb/", "/images/large/", StringComparison.OrdinalIgnoreCase);
                string label = string.IsNullOrWhiteSpace(row.Platform) ? "TheGamesDB" : $"TGDB ({row.Platform})";
                string caption = string.IsNullOrWhiteSpace(row.Platform) ? row.Title : $"{row.Title} • {row.Platform}";

                scored.Add((best, new CoverCandidate(
                    Url: origUrl,
                    SourceLabel: label,
                    Caption: caption,
                    FallbackUrl: largeUrl,
                    PreviewUrl: row.ThumbUrl,
                    RelevanceScore: best + 1.2)));
            }

            if (scored.Any(s => s.Score >= 0.98)) break;
        }

        return scored.OrderByDescending(s => s.Score).ToList();
    }

    private async Task<string?> TryFetchTheGamesDbAsync(
        string gameId,
        ConsoleSystem system,
        List<string> titleCandidates,
        CancellationToken ct)
    {
        var hits = await QueryTheGamesDbCandidatesAsync(system, titleCandidates, filterByPlatform: true, ct);
        foreach (var (score, cand) in hits.Where(h => h.Score >= 0.80).Take(3))
        {
            var saved = await DownloadAndValidateImageAsync(gameId, cand.Url, ct, cand.PreviewUrl);
            if (saved != null) return saved;
        }
        return null;
    }

    private async Task<List<(string Title, string Platform, string ImageUrl)>> FetchLaunchBoxPageAsync(
        string cleanQuery,
        CancellationToken ct)
    {
        if (_launchBoxCache.TryGetValue(cleanQuery, out var cached))
            return cached;

        var hits = new List<(string Title, string Platform, string ImageUrl)>();
        try
        {
            string url = $"https://gamesdb.launchbox-app.com/games/results/{Uri.EscapeDataString(cleanQuery)}";
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
            using var resp = await _webHttp.GetAsync(url, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return hits;

            string html = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            var cardRx = new Regex(
                @"<div[^>]*class=""cardImgPart""[^>]*>\s*<img[^>]+src=""(https://images\.launchbox-app\.com/[^""]+)""[\s\S]{1,1000}?<div[^>]*class=""cardTitle""[^>]*>\s*<h3[^>]*>([\s\S]*?)</h3>\s*<p[^>]*>([\s\S]*?)</p>",
                RegexOptions.IgnoreCase | RegexOptions.Compiled);

            foreach (Match m in cardRx.Matches(html))
            {
                string img = m.Groups[1].Value.Trim();
                if (img.Contains("placeholder", StringComparison.OrdinalIgnoreCase) ||
                    img.Contains("no-image", StringComparison.OrdinalIgnoreCase))
                    continue;

                string title = WebUtility.HtmlDecode(Regex.Replace(m.Groups[2].Value, "<[^>]+>", "")).Trim();
                string plat = WebUtility.HtmlDecode(Regex.Replace(m.Groups[3].Value, "<[^>]+>", "")).Trim();
                if (!string.IsNullOrWhiteSpace(title) && !string.IsNullOrWhiteSpace(img))
                    hits.Add((title, plat, img));
            }

            if (_launchBoxCache.Count > 400) _launchBoxCache.Clear();
            _launchBoxCache[cleanQuery] = hits;
        }
        catch { }
        return hits;
    }

    private async Task<List<(double Score, CoverCandidate Candidate)>> QueryLaunchBoxCandidatesAsync(
        ConsoleSystem system,
        List<string> titleCandidates,
        bool filterByPlatform,
        CancellationToken ct)
    {
        var meta = GetPlatformSearchMeta(system);
        var normQueries = titleCandidates
            .SelectMany(ExpandTitleVariants)
            .Select(NormalizeForMatching)
            .Where(s => s.Length >= 2)
            .Distinct()
            .ToList();

        var scored = new List<(double Score, CoverCandidate Candidate)>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var q in titleCandidates.Select(CleanSearchQuery).Where(s => s.Length >= 2).Distinct().Take(2))
        {
            var rows = await FetchLaunchBoxPageAsync(q, ct);
            foreach (var row in rows)
            {
                if (!seenUrls.Add(row.ImageUrl)) continue;

                bool platMatches = meta.LaunchBoxNames.Length == 0 ||
                    meta.LaunchBoxNames.Any(p => row.Platform.Equals(p, StringComparison.OrdinalIgnoreCase));
                if (filterByPlatform && !platMatches) continue;

                // LaunchBox also packs combination titles separated by " / " (e.g. "Vaboom! / Vectrace")
                var subTitles = row.Title.Split(new[] { " / ", " | " }, StringSplitOptions.RemoveEmptyEntries);
                double best = 0.0;
                foreach (var candidateTitle in subTitles.Prepend(row.Title))
                {
                    string normRow = NormalizeForMatching(StripTags(candidateTitle));
                    foreach (var nq in normQueries)
                    {
                        double sc = ScoreCandidate(nq, normRow, candidateTitle);
                        if (sc > best) best = sc;
                    }
                }

                if (best < 0.62) continue;
                double platBoost = platMatches ? 0.10 : -0.12;
                scored.Add((best, new CoverCandidate(
                    Url: row.ImageUrl,
                    SourceLabel: platMatches ? "LaunchBox" : $"LaunchBox ({row.Platform})",
                    Caption: $"{row.Title} • {row.Platform}",
                    RelevanceScore: best + platBoost + 1.1)));
            }

            if (scored.Any(s => s.Score >= 0.96)) break;
        }

        return scored.OrderByDescending(s => s.Score).ToList();
    }

    private async Task<string?> TryFetchLaunchBoxAsync(
        string gameId,
        ConsoleSystem system,
        List<string> titleCandidates,
        CancellationToken ct)
    {
        var hits = await QueryLaunchBoxCandidatesAsync(system, titleCandidates, filterByPlatform: true, ct);
        foreach (var (score, cand) in hits.Where(h => h.Score >= 0.80).Take(3))
        {
            var bytes = await DownloadImageBytesWithFallbackAsync(cand.Url, null, ct);
            if (bytes == null) continue;
            // LaunchBox falls back to tiny 320x200 <=4 KB indexed screenshots when box art is absent;
            // let higher-res covers (Wikipedia / Web) win if available, otherwise accept clean art > 4 KB.
            if (bytes.Length <= 4000) continue;
            var saved = await SaveValidatedBytesAsync(gameId, bytes);
            if (saved != null) return saved;
        }
        return null;
    }

    // -------------------------------------------------------------------------
    // Source 6: Web Image Search (Bing Images JSON + CDN Proxy Fallback)
    // -------------------------------------------------------------------------

    private static readonly string[] TrustedCoverDomains =
    {
        "mobygames.com", "thegamesdb.net", "launchbox-app.com", "lemon64.com",
        "lemonamiga.com", "atarimania.com", "atariage.com", "pricecharting.com",
        "vgmuseum.com", "arcade-museum.com", "segaretro.org", "hol.abime.net",
        "worldofspectrum.org", "zxinfo.dk", "cpc-power.com", "archive.org",
        "coverproject.net", "vgcollect.com", "retroplace.com", "packratvg.com",
        "nintendolife.com", "wikipedia.org", "wikimedia.org", "superretro.com"
    };

    private static readonly string[] BlockedWebImageDomains =
    {
        "lookaside.fbsbx.com", "shutterstock.com", "alamy.com", "istockphoto.com",
        "dreamstime.com", "depositphotos.com", "123rf.com", "gettyimages.com",
        "pinterest.", "tenor.com", "giphy.com"
    };

    private async Task<List<CoverCandidate>> SearchBingWebCandidatesAsync(
        string rawQuery,
        ConsoleSystem system,
        bool includePlatformContext,
        bool strictTitleRequired,
        CancellationToken ct)
    {
        string clean = NormalizeTitleArtifacts(StripTags(rawQuery)).Trim();
        if (clean.Length < 2) return new List<CoverCandidate>();

        string platName = GetPlatformSearchMeta(system).WebName;
        var searchQueries = new List<string>();
        if (includePlatformContext)
        {
            if (system.Id == "arcade")
                searchQueries.Add($"{clean} arcade flyer cover");
            else
                searchQueries.Add($"{clean} {platName} cover");

            searchQueries.Add($"{clean} {platName}");
        }
        else
        {
            searchQueries.Add($"{clean} cover");
            searchQueries.Add(clean);
        }

        var rawItems = new ConcurrentBag<(string Url, string? Turl, string Title, string Purl, int QueryRank)>();

        await Task.WhenAll(searchQueries.Select((qText, rankIdx) => Task.Run(async () =>
        {
            try
            {
                string reqUrl = $"https://www.bing.com/images/search?q={Uri.EscapeDataString(qText)}&form=HDRSC2&first=1&mkt=en-US&adlt=moderate";
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(8));
                using var resp = await _webHttp.GetAsync(reqUrl, timeoutCts.Token);
                if (!resp.IsSuccessStatusCode) return;

                string html = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
                var mAttrRx = new Regex(@"\bm=""([^""]+)""", RegexOptions.Compiled);
                foreach (Match m in mAttrRx.Matches(html))
                {
                    string jsonText = WebUtility.HtmlDecode(m.Groups[1].Value);
                    if (!jsonText.Contains("murl", StringComparison.Ordinal)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(jsonText);
                        var root = doc.RootElement;
                        string? murl = root.TryGetProperty("murl", out var mEl) ? mEl.GetString() : null;
                        string? turl = root.TryGetProperty("turl", out var tEl) ? tEl.GetString() : null;
                        string? purl = root.TryGetProperty("purl", out var pEl) ? pEl.GetString() : null;
                        string? title = root.TryGetProperty("t", out var tiEl) ? tiEl.GetString() : null;

                        if (!string.IsNullOrWhiteSpace(murl))
                        {
                            rawItems.Add((
                                murl.Trim(),
                                string.IsNullOrWhiteSpace(turl) ? null : turl.Trim(),
                                title?.Trim() ?? "",
                                purl?.Trim() ?? "",
                                rankIdx));
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }, ct)));

        // Deduplicate by primary URL while scoring relevance against clean query tokens
        var scored = new List<CoverCandidate>();
        var seenUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in rawItems.OrderBy(x => x.QueryRank))
        {
            if (!seenUrls.Add(item.Url)) continue;
            if (!Uri.TryCreate(item.Url, UriKind.Absolute, out _)) continue;
            if (item.Url.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
                item.Url.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                continue;
            if (BlockedWebImageDomains.Any(b => item.Url.Contains(b, StringComparison.OrdinalIgnoreCase)))
                continue;

            var (score, tokenRatio) = ScoreWebCoverResult(clean, platName, item.Title, item.Purl, item.Url, item.QueryRank);
            if (strictTitleRequired)
            {
                // In automatic mode, strictly refuse results whose title/URL lacks the actual game title tokens
                if (tokenRatio < 0.85 || score < 0.90) continue;
            }
            else if (tokenRatio < 0.35 && score < 0.20)
            {
                // Drop blatantly off-topic results unless search engine returned almost nothing
                continue;
            }

            string caption = !string.IsNullOrWhiteSpace(item.Title) ? item.Title : clean;
            string sourceTag = GetFriendlyWebSourceLabel(item.Url, item.Purl);

            scored.Add(new CoverCandidate(
                Url: item.Url,
                SourceLabel: sourceTag,
                Caption: caption,
                FallbackUrl: item.Turl,
                PreviewUrl: item.Turl ?? item.Url,
                RelevanceScore: score));
        }

        // If non-strict picker filtered everything out on a tough custom query, fall back gracefully to top raw items
        if (!strictTitleRequired && scored.Count == 0)
        {
            var fallbackSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in rawItems.Where(i =>
                         Uri.TryCreate(i.Url, UriKind.Absolute, out _) &&
                         !i.Url.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) &&
                         !i.Url.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) &&
                         !BlockedWebImageDomains.Any(b => i.Url.Contains(b, StringComparison.OrdinalIgnoreCase))))
            {
                if (!fallbackSeen.Add(item.Url)) continue;
                scored.Add(new CoverCandidate(
                    Url: item.Url,
                    SourceLabel: GetFriendlyWebSourceLabel(item.Url, item.Purl),
                    Caption: !string.IsNullOrWhiteSpace(item.Title) ? item.Title : clean,
                    FallbackUrl: item.Turl,
                    PreviewUrl: item.Turl ?? item.Url,
                    RelevanceScore: 0.1));
                if (scored.Count >= 16) break;
            }
        }

        return scored
            .OrderByDescending(c => c.RelevanceScore)
            .Take(26)
            .ToList();
    }

    private static (double Score, double TokenRatio) ScoreWebCoverResult(
        string cleanQuery,
        string platformName,
        string title,
        string pageUrl,
        string imgUrl,
        int queryRank)
    {
        string haystack = NormalizeForMatching($"{title} {pageUrl} {imgUrl}");
        string haystackCompact = haystack.Replace(" ", "");

        var stopWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "the", "and", "of", "for", "a", "an", "in", "on", "to", "cover", "box", "art", "game", "edition", "version", "demo"
        };
        var qTokens = NormalizeForMatching(cleanQuery)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !stopWords.Contains(t) && (t.Length >= 2 || char.IsDigit(t[0])))
            .ToList();

        if (qTokens.Count == 0)
            qTokens = NormalizeForMatching(cleanQuery).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

        double tokenRatio = 0.0;
        if (qTokens.Count > 0)
        {
            int matched = qTokens.Count(t =>
                Regex.IsMatch(haystack, $@"\b{Regex.Escape(t)}\b") ||
                (t.Length >= 4 && haystack.Contains(t, StringComparison.Ordinal)));
            tokenRatio = (double)matched / qTokens.Count;

            string qCompact = NormalizeForMatching(cleanQuery).Replace(" ", "");
            if (qCompact.Length >= 4 && haystackCompact.Contains(qCompact, StringComparison.Ordinal))
                tokenRatio = Math.Max(tokenRatio, 1.0);
        }

        double score = tokenRatio * 0.90 + (queryRank == 0 ? 0.08 : 0.0);

        // Platform presence boost
        var pTokens = NormalizeForMatching(platformName).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2).ToList();
        if (pTokens.Any(pt => haystack.Contains(pt, StringComparison.Ordinal)))
            score += 0.15;

        // Trusted retro boxart domains
        string combinedUrls = $"{imgUrl} {pageUrl}";
        if (TrustedCoverDomains.Any(d => combinedUrls.Contains(d, StringComparison.OrdinalIgnoreCase)))
            score += 0.35;

        // Front box/cover keywords
        if (haystack.Contains("front", StringComparison.Ordinal) ||
            haystack.Contains("box", StringComparison.Ordinal) ||
            haystack.Contains("cover", StringComparison.Ordinal) ||
            haystack.Contains("flyer", StringComparison.Ordinal) ||
            haystack.Contains("inlay", StringComparison.Ordinal))
            score += 0.22;

        // Penalize back covers, manuals, screenshots, YouTube video thumbs, auction listings, sprites
        if (haystack.Contains("back cover", StringComparison.Ordinal) ||
            imgUrl.Contains("_back", StringComparison.OrdinalIgnoreCase) ||
            imgUrl.Contains("-back", StringComparison.OrdinalIgnoreCase))
            score -= 0.45;
        if (haystack.Contains("manual", StringComparison.Ordinal) ||
            haystack.Contains("instruction", StringComparison.Ordinal))
            score -= 0.25;
        if (imgUrl.Contains("ytimg.com", StringComparison.OrdinalIgnoreCase) ||
            pageUrl.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) ||
            haystack.Contains("gameplay", StringComparison.Ordinal) ||
            haystack.Contains("sprite", StringComparison.Ordinal) ||
            haystack.Contains("wallpaper", StringComparison.Ordinal))
            score -= 0.45;
        if (haystack.Contains("logo", StringComparison.Ordinal) ||
            haystack.Contains("icon", StringComparison.Ordinal) ||
            haystack.Contains("ebay", StringComparison.Ordinal))
            score -= 0.35;

        return (score, tokenRatio);
    }

    private static string GetFriendlyWebSourceLabel(string url, string pageUrl)
    {
        string check = $"{url} {pageUrl}".ToLowerInvariant();
        if (check.Contains("mobygames.com")) return "MobyGames";
        if (check.Contains("atarimania.com")) return "AtariMania";
        if (check.Contains("atariage.com")) return "AtariAge";
        if (check.Contains("lemon64.com")) return "Lemon64";
        if (check.Contains("lemonamiga.com")) return "LemonAmiga";
        if (check.Contains("pricecharting.com")) return "PriceCharting";
        if (check.Contains("vgmuseum.com")) return "VG Museum";
        if (check.Contains("arcade-museum.com")) return "KLOV";
        if (check.Contains("archive.org")) return "Archive.org";
        if (check.Contains("wikipedia.org") || check.Contains("wikimedia.org")) return "Wiki";
        if (check.Contains("thegamesdb.net")) return "TheGamesDB";
        if (check.Contains("launchbox-app.com")) return "LaunchBox";
        return "Web";
    }

    private static readonly HashSet<string> GenericSingleWordTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "demo", "disk", "bios", "game", "rom", "pack", "intro", "tps", "temp", "untitled"
    };

    private async Task<string?> TryFetchStrictWebCoverAsync(
        string gameId,
        ConsoleSystem system,
        List<string> titleCandidates,
        CancellationToken ct)
    {
        string? primary = titleCandidates
            .Select(CleanSearchQuery)
            .FirstOrDefault(s => s.Length >= 2);
        if (string.IsNullOrWhiteSpace(primary)) return null;

        // Avoid auto-scraping ambiguous single short/generic words (e.g. "Test", "Demo") from broad Web search
        string normPrimary = NormalizeForMatching(primary);
        if (!normPrimary.Contains(' ') && (normPrimary.Length <= 4 || GenericSingleWordTitles.Contains(normPrimary)))
            return null;

        var cands = await SearchBingWebCandidatesAsync(primary, system, includePlatformContext: true, strictTitleRequired: true, ct);
        foreach (var cand in cands.Take(3))
        {
            var saved = await DownloadAndValidateImageAsync(gameId, cand.Url, ct, cand.FallbackUrl);
            if (saved != null) return saved;
        }
        return null;
    }

    // -------------------------------------------------------------------------
    // Source 9: Internet Archive Software Metadata Art Fallback
    // -------------------------------------------------------------------------

    private async Task<List<(string Url, string Title)>> QueryInternetArchiveUrlsAsync(
        ConsoleSystem system,
        string rawQuery,
        bool filterByCollection,
        CancellationToken ct)
    {
        var results = new List<(string Url, string Title)>();
        string clean = NormalizeTitleArtifacts(StripTags(rawQuery)).Trim();
        if (clean.Length < 3) return results;

        try
        {
            var meta = GetPlatformSearchMeta(system);
            string colFilter = "";
            if (filterByCollection && meta.ArchiveCollections.Length > 0)
                colFilter = $" AND ({string.Join(" OR ", meta.ArchiveCollections.Select(c => $"collection:{c}*"))})";

            string iaQ = $"title:(\"{clean.Replace("\"", "")}\") AND mediatype:(software){colFilter}";
            string apiUrl = $"https://archive.org/advancedsearch.php?q={Uri.EscapeDataString(iaQ)}&fl[]=identifier,title&rows=6&output=json";

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(7));
            using var resp = await _http.GetAsync(apiUrl, timeoutCts.Token);
            if (!resp.IsSuccessStatusCode) return results;

            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(timeoutCts.Token));
            if (!doc.RootElement.TryGetProperty("response", out var rEl) ||
                !rEl.TryGetProperty("docs", out var docs) ||
                docs.ValueKind != JsonValueKind.Array)
                return results;

            string normQuery = NormalizeForMatching(clean);
            foreach (var d in docs.EnumerateArray())
            {
                string? id = d.TryGetProperty("identifier", out var idEl) ? idEl.GetString() : null;
                string? title = d.TryGetProperty("title", out var tiEl) ? tiEl.GetString() : id;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

                double sc = ScoreCandidate(normQuery, NormalizeForMatching(StripTags(title)), title);
                if (sc >= 0.78)
                    results.Add(($"https://archive.org/services/img/{Uri.EscapeDataString(id)}", title));
            }
        }
        catch { }
        return results;
    }

    private async Task<string?> TryFetchInternetArchiveAsync(
        string gameId,
        ConsoleSystem system,
        List<string> titleCandidates,
        CancellationToken ct)
    {
        var meta = GetPlatformSearchMeta(system);
        if (meta.ArchiveCollections.Length == 0 && !system.IsHomeComputer)
            return null;

        string? primary = titleCandidates.Select(c => NormalizeTitleArtifacts(StripTags(c))).FirstOrDefault(s => s.Length >= 3);
        if (string.IsNullOrWhiteSpace(primary)) return null;

        var hits = await QueryInternetArchiveUrlsAsync(system, primary, filterByCollection: true, ct);
        foreach (var (u, _) in hits.Take(2))
        {
            var saved = await DownloadAndValidateImageAsync(gameId, u, ct);
            if (saved != null) return saved;
        }
        return null;
    }

    // -------------------------------------------------------------------------
    // Visual Cover Picker: Parallel Multi-Source Candidates + Apply Selected URL
    // -------------------------------------------------------------------------

    public async Task<List<CoverCandidate>> SearchCoverCandidatesAsync(
        GameEntry game,
        string? customQuery = null,
        CancellationToken ct = default,
        bool filterBySystem = true)
    {
        var collected = new List<CoverCandidate>();
        var system = ConsoleSystem.GetById(game.SystemId);
        if (system == null) return collected;

        string rawFileBase = Path.GetFileNameWithoutExtension(game.RomPath);
        RomIdentity? identity = null;
        if (string.IsNullOrWhiteSpace(customQuery))
        {
            try { identity = await RomIdentifier.IdentifyAsync(game, system, ct); } catch { }
        }

        var searchTitles = string.IsNullOrWhiteSpace(customQuery)
            ? BuildSearchCandidates(identity?.NoIntroName, identity?.EmbeddedTitle, game.Title, rawFileBase)
            : BuildSearchCandidates(customQuery);
        string primaryQuery = !string.IsNullOrWhiteSpace(customQuery)
            ? NormalizeTitleArtifacts(customQuery.Trim())
            : (searchTitles.Select(CleanSearchQuery).FirstOrDefault(s => s.Length >= 2) ?? CleanSearchQuery(game.Title));

        var bag = new ConcurrentBag<CoverCandidate>();

        // 1. Arcade Italia (Arcade MAME shortname)
        if (system.Id == "arcade" && string.IsNullOrWhiteSpace(customQuery))
        {
            string rom = Uri.EscapeDataString(rawFileBase);
            bag.Add(new CoverCandidate($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/flyer", "Arcade Italia", "Flyer", RelevanceScore: 2.30));
            bag.Add(new CoverCandidate($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/cabinet", "Arcade Italia", "Cabinato", RelevanceScore: 2.15));
            bag.Add(new CoverCandidate($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/marquee", "Arcade Italia", "Marquee", RelevanceScore: 2.05));
            bag.Add(new CoverCandidate($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/title", "Arcade Italia", "Titolo", RelevanceScore: 1.60));
            bag.Add(new CoverCandidate($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/ingame", "Arcade Italia", "In-Game", RelevanceScore: 1.50));
        }

        // 2. GameTDB (NDS / GC serial)
        if (!string.IsNullOrWhiteSpace(identity?.Serial))
        {
            if (system.Id == "nds")
            {
                int rIdx = 0;
                foreach (var reg in BuildGameTdbRegionOrder(identity.Serial).Take(3))
                    bag.Add(new CoverCandidate(
                        $"https://art.gametdb.com/ds/coverHQ/{reg}/{identity.Serial}.jpg",
                        $"GameTDB ({reg})",
                        identity.Serial,
                        FallbackUrl: $"https://art.gametdb.com/ds/coverM/{reg}/{identity.Serial}.jpg",
                        RelevanceScore: 2.25 - 0.03 * rIdx++));
            }
            else if (system.Id == "gc")
            {
                int rIdx = 0;
                foreach (var reg in BuildGameTdbRegionOrder(identity.Serial).Take(3))
                {
                    bag.Add(new CoverCandidate($"https://art.gametdb.com/wii/coverHQ/{reg}/{identity.Serial}.jpg", $"GameTDB 2D ({reg})", identity.Serial, RelevanceScore: 2.25 - 0.03 * rIdx));
                    bag.Add(new CoverCandidate($"https://art.gametdb.com/wii/cover3D/{reg}/{identity.Serial}.png", $"GameTDB 3D ({reg})", identity.Serial, RelevanceScore: 2.10 - 0.03 * rIdx));
                    rIdx++;
                }
            }
        }

        // 3. Fan out Libretro, OpenVGDB, TheGamesDB, LaunchBox, SteamGridDB, Wikipedia, Bing Web & Archive.org in parallel
        var normQueries = searchTitles
            .SelectMany(ExpandTitleVariants)
            .Select(NormalizeForMatching)
            .Where(s => s.Length >= 2)
            .Distinct()
            .ToList();

        var tLibretro = Task.Run(async () =>
        {
            foreach (var repo in system.ThumbnailRepos)
            {
                var index = await GetOrLoadRepoIndexAsync(repo, ct);
                if (index == null || index.Entries.Count == 0) continue;

                var scored = new List<(double Score, string Folder, string FileName, string RawBase)>();
                foreach (var e in index.Entries)
                {
                    if (e.Folder != "Named_Boxarts" && e.Folder != "Named_Titles") continue;
                    double best = 0;
                    foreach (var nq in normQueries)
                    {
                        double sc = ScoreCandidate(nq, e.NormTitle, e.RawBase);
                        if (sc > best) best = sc;
                    }
                    if (best >= 0.78)
                        scored.Add((best + (e.Folder == "Named_Boxarts" ? 0.25 : 0.0), e.Folder, e.FileName, e.RawBase));
                }

                foreach (var item in scored.OrderByDescending(x => x.Score).Take(8))
                {
                    string url = BuildRawGitHubUrl(repo, item.Folder, item.FileName);
                    string tag = item.Folder == "Named_Boxarts" ? "Libretro Box" : "Libretro Title";
                    double rank = item.Folder == "Named_Boxarts" ? 2.15 + (item.Score - 0.8) : 1.45 + (item.Score - 0.8);
                    bag.Add(new CoverCandidate(url, tag, item.RawBase, RelevanceScore: rank));
                }
            }
        }, ct);

        var tOpenVgdb = Task.Run(async () =>
        {
            if (!string.IsNullOrWhiteSpace(customQuery)) return;
            try
            {
                var vgdb = await OpenVgdb.LookupAsync(system, identity?.Crc32Candidates ?? new List<string>(), identity?.Serial, searchTitles, ct);
                if (!string.IsNullOrWhiteSpace(vgdb?.CoverUrl) && !IsKnownBlockedCoverHost(vgdb.CoverUrl))
                    bag.Add(new CoverCandidate(vgdb.CoverUrl, "OpenVGDB", vgdb.CanonicalTitle ?? game.Title, RelevanceScore: 2.05));
            }
            catch { }
        }, ct);

        var tTgdb = Task.Run(async () =>
        {
            var hits = await QueryTheGamesDbCandidatesAsync(system, searchTitles, filterByPlatform: filterBySystem, ct);
            if (hits.Count == 0 && filterBySystem)
                hits = await QueryTheGamesDbCandidatesAsync(system, searchTitles, filterByPlatform: false, ct);
            foreach (var (_, cand) in hits.Take(8))
                bag.Add(cand);
        }, ct);

        var tLaunchBox = Task.Run(async () =>
        {
            var hits = await QueryLaunchBoxCandidatesAsync(system, searchTitles, filterByPlatform: filterBySystem, ct);
            if (hits.Count == 0 && filterBySystem)
                hits = await QueryLaunchBoxCandidatesAsync(system, searchTitles, filterByPlatform: false, ct);
            foreach (var (_, cand) in hits.Take(8))
                bag.Add(cand);
        }, ct);

        var tSteamGrid = Task.Run(async () =>
        {
            if (string.IsNullOrWhiteSpace(SteamGridDbApiKey)) return;
            var sgdb = await QuerySteamGridDbUrlsAsync(primaryQuery, ct);
            int idx = 1;
            foreach (var u in sgdb)
                bag.Add(new CoverCandidate(u, "SteamGridDB", $"{primaryQuery} #{idx++}", RelevanceScore: 1.95));
        }, ct);

        var tWiki = Task.Run(async () =>
        {
            var hits = await QueryWikipediaUrlsAsync(filterBySystem ? system : null, searchTitles, limit: 4, ct);
            foreach (var (u, title) in hits.Take(3))
                bag.Add(new CoverCandidate(u, "Wikipedia", title, RelevanceScore: 1.90));
        }, ct);

        var tBing = Task.Run(async () =>
        {
            var webHits = await SearchBingWebCandidatesAsync(primaryQuery, system, includePlatformContext: filterBySystem, strictTitleRequired: false, ct);
            foreach (var cand in webHits)
                bag.Add(cand);
        }, ct);

        var tArchive = Task.Run(async () =>
        {
            var iaHits = await QueryInternetArchiveUrlsAsync(system, primaryQuery, filterByCollection: filterBySystem, ct);
            foreach (var (u, title) in iaHits.Take(3))
                bag.Add(new CoverCandidate(u, "Archive.org", title, RelevanceScore: 1.35));
        }, ct);

        await Task.WhenAll(tLibretro, tOpenVgdb, tTgdb, tLaunchBox, tSteamGrid, tWiki, tBing, tArchive);

        // Merge, deduplicate by primary URL, and sort strictly by quality + relevance
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cand in bag.OrderByDescending(c => c.RelevanceScore))
        {
            if (!seen.Add(cand.Url)) continue;
            collected.Add(cand);
            if (collected.Count >= 48) break;
        }

        return collected;
    }

    public async Task<string?> ApplyCoverFromUrlAsync(
        GameEntry game,
        string url,
        string sourceLabel,
        byte[]? fallbackBytes = null,
        CancellationToken ct = default,
        string? fallbackUrl = null)
    {
        byte[]? bytes = await DownloadImageBytesWithFallbackAsync(url, fallbackUrl, ct);
        if (bytes == null && fallbackBytes != null && fallbackBytes.Length >= 800 && DetectImageExtension(fallbackBytes) != null)
            bytes = fallbackBytes;

        if (bytes == null)
            return null;

        RegisterGameTarget(game);
        DeleteExistingCovers(game.Id, game.CoverArtPath);
        // Clear CurrentPath in target registration after deletion so AllocateUniqueFilePath picks the clean target
        _gameTargets[game.Id] = (game.SystemId, game.Title, null);

        var saved = await SaveValidatedBytesAsync(game.Id, bytes);
        if (saved == null) return null;

        game.CoverArtPath = saved;
        game.CoverSource = sourceLabel;
        game.CoverFetchAttempted = true;
        return saved;
    }

    private static string? DetectImageExtension(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
            return ".png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
            return ".jpg";
        if (b.Length >= 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' &&
            b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
            return ".webp";
        return null;
    }
}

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

public record CoverCandidate(string Url, string SourceLabel, string Caption);

/// <summary>
/// 6-layer redundant box art & artwork fetcher:
///   1. Libretro Thumbnails CDN (thumbnails.libretro.com, zero rate-limit) + GitHub fallback (Named_Boxarts)
///   2. OpenVGDB releaseCoverFront (with legacy TGDB CDN URL rewrite)
///   3. Console-specific sources: Arcade Italia API (Arcade), GameTDB (NDS & GameCube), Embedded ICON0.PNG (PSP), optional SteamGridDB
///   4. Libretro Thumbnails fallback folders (Named_Titles -> Named_Snaps)
///   5. Wikipedia REST PageImage API
///   6. Web Image Search fallback (Wikimedia Commons + Bing Image search)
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
    internal SemaphoreSlim ArcadeItaliaGate => _arcadeItaliaLock;
    public string RegionPriority { get; set; } = "eu_us_jp";
    public string SteamGridDbApiKey { get; set; } = "";

    public List<string> BuildTitleSearchCandidates(params string?[] raw) => BuildSearchCandidates(raw);
    internal static string StripTitleTags(string s) => StripTags(s);
    internal static string NormalizeTitleKey(string s) => NormalizeForMatching(s);
    internal static double TitleSimilarity(string a, string b) => ComputeSimilarity(a, b);
    internal static string? DetectValidImageExtension(byte[] b) => DetectImageExtension(b);

    private sealed class RepoIndex
    {
        public List<(string Folder, string FileName, string NormTitle, string RawBase)> Entries { get; } = new();
    }

    private readonly ConcurrentDictionary<string, RepoIndex> _repoIndices = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _repoLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string? ShortTitle, string? FullTitle, string? ImageUrl)> _arcadeCache = new(StringComparer.OrdinalIgnoreCase);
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

        // Arcade uses Arcade Italia first (MAME shortname -> flyer/cabinet/title + canonical title)
        if (system.Id == "arcade")
        {
            var arcadeRes = await TryFetchArcadeItaliaAsync(game, rawFileBase, allTitles, ct);
            if (arcadeRes.LocalPath != null)
                return arcadeRes;

            var ghArcade = await TryFetchFromGitHubReposAsync(game, system, allTitles, new[] { "Named_Boxarts", "Named_Titles", "Named_Snaps" }, ct);
            if (ghArcade.LocalPath != null)
                return ghArcade with { ResolvedTitle = ghArcade.ResolvedTitle ?? resolvedTitle };
        }

        // Source 1: GitHub libretro-thumbnails (Named_Boxarts)
        var ghBox = await TryFetchFromGitHubReposAsync(game, system, allTitles, new[] { "Named_Boxarts" }, ct);
        if (ghBox.LocalPath != null)
            return ghBox with { ResolvedTitle = resolvedTitle ?? ghBox.ResolvedTitle };

        // Source 2: OpenVGDB releaseCoverFront
        if (!string.IsNullOrWhiteSpace(vgdb?.CoverUrl))
        {
            var saved = await DownloadAndValidateImageAsync(game.Id, vgdb.CoverUrl, ct);
            if (saved != null)
                return new BoxArtFetchResult(saved, "OpenVGDB", resolvedTitle);
        }

        // Source 3: Console-specific sources (GameTDB for NDS & GameCube, Embedded ICON0.PNG for PSP, optional SteamGridDB)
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

        // Source 4: Libretro Thumbnails fallback artwork (Named_Titles -> Named_Snaps)
        var ghFallback = await TryFetchFromGitHubReposAsync(game, system, allTitles, new[] { "Named_Titles", "Named_Snaps" }, ct);
        if (ghFallback.LocalPath != null)
            return ghFallback with { ResolvedTitle = resolvedTitle ?? ghFallback.ResolvedTitle };

        // Source 5: Wikipedia REST PageImage API
        var wiki = await TryFetchWikipediaAsync(game.Id, system, allTitles, ct);
        if (wiki != null)
            return new BoxArtFetchResult(wiki, "Wikipedia", resolvedTitle);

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
            bool cacheValid = File.Exists(cacheFile) &&
                (DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile)) < TimeSpan.FromDays(30) &&
                new FileInfo(cacheFile).Length > 100;

            if (!cacheValid)
            {
                // Primary: official Libretro CDN directory index (thumbnails.libretro.com) — ZERO GitHub API rate-limit!
                var paths = await FetchLibretroCdnPathsAsync(repo, ct);
                if ((paths == null || paths.Count == 0) && !_githubApiRateLimited)
                    paths = await FetchGitHubRepoPathsAsync(repo, ct);

                if (paths is { Count: > 0 })
                {
                    await File.WriteAllLinesAsync(cacheFile, paths, ct);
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

            return results.Count > 0 ? results.Distinct().ToList() : null;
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
        $"https://thumbnails.libretro.com/{Uri.EscapeDataString(RepoToCdnSystemName(repo))}/{folder}/{Uri.EscapeDataString(fileName)}";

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
    // Source 5: Wikipedia REST PageImages API
    // -------------------------------------------------------------------------

    private async Task<string?> TryFetchWikipediaAsync(
        string gameId,
        ConsoleSystem system,
        List<string> candidates,
        CancellationToken ct)
    {
        string? primary = candidates
            .Select(StripTags)
            .FirstOrDefault(t => t.Length >= 3);
        if (string.IsNullOrWhiteSpace(primary)) return null;

        try
        {
            string q = Uri.EscapeDataString($"{primary} {system.ShortName} video game");
            string apiUrl = $"https://en.wikipedia.org/w/api.php?action=query&generator=search&gsrsearch={q}&gsrlimit=3&prop=pageimages&pithumbsize=500&format=json";
            using var resp = await _http.GetAsync(apiUrl, ct);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("query", out var queryEl) ||
                !queryEl.TryGetProperty("pages", out var pagesEl))
                return null;

            string normQuery = NormalizeForMatching(primary);
            foreach (var prop in pagesEl.EnumerateObject())
            {
                var page = prop.Value;
                string? pageTitle = page.TryGetProperty("title", out var pt) ? pt.GetString() : null;
                if (string.IsNullOrWhiteSpace(pageTitle)) continue;

                string normPage = NormalizeForMatching(StripTags(pageTitle));
                double sim = ComputeSimilarity(normQuery, normPage);
                if (sim < 0.72 && !normPage.Contains(normQuery) && !normQuery.Contains(normPage))
                    continue;

                if (page.TryGetProperty("thumbnail", out var thumb) &&
                    thumb.TryGetProperty("source", out var srcEl))
                {
                    string? imgUrl = srcEl.GetString();
                    if (!string.IsNullOrWhiteSpace(imgUrl))
                    {
                        var saved = await DownloadAndValidateImageAsync(gameId, imgUrl, ct);
                        if (saved != null) return saved;
                    }
                }
            }
        }
        catch { }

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

        double sim = ComputeSimilarity(normQuery, normEntry);
        if (sim < 0.78) return sim;
        return sim + RegionBonus(rawBase);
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
        var list = new List<string>();
        foreach (var raw in inputs)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            AddUnique(list, raw.Trim());

            // Also add variant without leading 4-digit scene release prefix (e.g. "5585 - Pokemon - Black Version")
            var sceneMatch = Regex.Match(raw.Trim(), @"^\d{3,5}\s*-\s*(.+)$");
            if (sceneMatch.Success)
                AddUnique(list, sceneMatch.Groups[1].Value.Trim());
        }
        return list;
    }

    private static IEnumerable<string> ExpandTitleVariants(string title)
    {
        string clean = StripTags(title);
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
    // Image Download & Magic-Byte Validation
    // -------------------------------------------------------------------------

    private async Task<string?> DownloadAndValidateImageAsync(string gameId, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            return await SaveValidatedBytesAsync(gameId, bytes);
        }
        catch
        {
            return null;
        }
    }

    private async Task<byte[]?> DownloadImageBytesAsync(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length < 800 || DetectImageExtension(bytes) == null)
                return null;
            return bytes;
        }
        catch
        {
            return null;
        }
    }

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
    // Source 6: Web Image Search Fallback (Wikimedia Commons + Bing Images)
    // -------------------------------------------------------------------------

    private async Task<List<(string Url, string Source)>> SearchWebCoverUrlsAsync(
        string rawTitle,
        string systemShortName,
        CancellationToken ct)
    {
        var results = new List<(string Url, string Source)>();
        string clean = StripTags(rawTitle).Trim();
        if (clean.Length < 2) return results;

        // 6A. Wikimedia Commons file search
        try
        {
            string q = Uri.EscapeDataString($"{clean} {systemShortName} cover OR boxart");
            string apiUrl = $"https://commons.wikimedia.org/w/api.php?action=query&generator=search&gsrnamespace=6&gsrsearch={q}&gsrlimit=4&prop=imageinfo&iiprop=url|size&iiurlwidth=600&format=json";
            using var resp = await _http.GetAsync(apiUrl, ct);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.TryGetProperty("query", out var qEl) &&
                    qEl.TryGetProperty("pages", out var pages))
                {
                    foreach (var p in pages.EnumerateObject())
                    {
                        if (!p.Value.TryGetProperty("imageinfo", out var ii) || ii.GetArrayLength() == 0) continue;
                        var info = ii[0];
                        int w = info.TryGetProperty("width", out var wEl) ? wEl.GetInt32() : 0;
                        int h = info.TryGetProperty("height", out var hEl) ? hEl.GetInt32() : 0;
                        if (w < 180 || h < 180) continue;
                        string? u = info.TryGetProperty("thumburl", out var tEl) ? tEl.GetString()
                                  : (info.TryGetProperty("url", out var uEl) ? uEl.GetString() : null);
                        if (!string.IsNullOrWhiteSpace(u) && !u.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                            results.Add((u, "Wikimedia"));
                    }
                }
            }
        }
        catch { }

        // 6B. Bing Images lightweight search (no API key)
        try
        {
            string q = Uri.EscapeDataString($"{clean} {systemShortName} box art cover");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.bing.com/images/search?q={q}&form=HDRSC2&first=1");
            req.Headers.TryAddWithoutValidation("Accept-Language", "it-IT,it;q=0.9,en-US;q=0.8,en;q=0.7");
            using var resp = await _http.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                string html = await resp.Content.ReadAsStringAsync(ct);
                var murlRx = new Regex(@"murl&quot;:&quot;(https?://[^&]+?)&quot;", RegexOptions.IgnoreCase);
                int added = 0;
                foreach (Match m in murlRx.Matches(html))
                {
                    string u = WebUtility.HtmlDecode(m.Groups[1].Value);
                    if (u.Contains("logo", StringComparison.OrdinalIgnoreCase) ||
                        u.Contains("icon", StringComparison.OrdinalIgnoreCase) ||
                        u.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
                        u.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!results.Any(r => r.Url.Equals(u, StringComparison.OrdinalIgnoreCase)))
                    {
                        results.Add((u, "Web"));
                        if (++added >= 8) break;
                    }
                }
            }
        }
        catch { }

        return results;
    }

    // -------------------------------------------------------------------------
    // Visual Cover Picker: Aggregate Multi-Source Candidates + Apply Selected URL
    // -------------------------------------------------------------------------

    public async Task<List<CoverCandidate>> SearchCoverCandidatesAsync(
        GameEntry game,
        string? customQuery = null,
        CancellationToken ct = default)
    {
        var results = new List<CoverCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddCand(string? url, string source, string caption)
        {
            if (string.IsNullOrWhiteSpace(url) || !seen.Add(url)) return;
            results.Add(new CoverCandidate(url, source, caption));
        }

        var system = ConsoleSystem.GetById(game.SystemId);
        if (system == null) return results;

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
            ? customQuery.Trim()
            : (searchTitles.FirstOrDefault() ?? game.Title);

        // 1. Arcade Italia (Flyer, Cabinet, Marquee, Title, In-Game)
        if (system.Id == "arcade" && string.IsNullOrWhiteSpace(customQuery))
        {
            string rom = Uri.EscapeDataString(rawFileBase);
            AddCand($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/flyer", "Arcade Italia", "Flyer");
            AddCand($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/cabinet", "Arcade Italia", "Cabinato");
            AddCand($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/marquee", "Arcade Italia", "Marquee");
            AddCand($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/title", "Arcade Italia", "Titolo");
            AddCand($"https://adb.arcadeitalia.net/media/mame/machines/{rom}/ingame", "Arcade Italia", "In-Game");
        }

        // 2. Libretro Thumbnails top matches (multiple regions + Titles/Snaps)
        var normQueries = searchTitles
            .SelectMany(ExpandTitleVariants)
            .Select(NormalizeForMatching)
            .Where(s => s.Length >= 2)
            .Distinct()
            .ToList();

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
                    scored.Add((best + (e.Folder == "Named_Boxarts" ? 0.15 : 0.0), e.Folder, e.FileName, e.RawBase));
            }

            foreach (var item in scored.OrderByDescending(x => x.Score).Take(8))
            {
                string url = BuildRawGitHubUrl(repo, item.Folder, item.FileName);
                string tag = item.Folder == "Named_Boxarts" ? "Libretro Box" : "Libretro Title";
                AddCand(url, tag, item.RawBase);
            }
        }

        // 3. OpenVGDB
        if (string.IsNullOrWhiteSpace(customQuery))
        {
            try
            {
                var vgdb = await OpenVgdb.LookupAsync(system, identity?.Crc32Candidates ?? new List<string>(), identity?.Serial, searchTitles, ct);
                if (!string.IsNullOrWhiteSpace(vgdb?.CoverUrl))
                    AddCand(vgdb.CoverUrl, "OpenVGDB", vgdb.CanonicalTitle ?? game.Title);
            }
            catch { }
        }

        // 4. GameTDB (NDS / GC)
        if (!string.IsNullOrWhiteSpace(identity?.Serial))
        {
            if (system.Id == "nds")
            {
                foreach (var reg in BuildGameTdbRegionOrder(identity.Serial).Take(3))
                    AddCand($"https://art.gametdb.com/ds/coverHQ/{reg}/{identity.Serial}.jpg", $"GameTDB ({reg})", identity.Serial);
            }
            else if (system.Id == "gc")
            {
                foreach (var reg in BuildGameTdbRegionOrder(identity.Serial).Take(3))
                {
                    AddCand($"https://art.gametdb.com/wii/coverHQ/{reg}/{identity.Serial}.jpg", $"GameTDB 2D ({reg})", identity.Serial);
                    AddCand($"https://art.gametdb.com/wii/cover3D/{reg}/{identity.Serial}.png", $"GameTDB 3D ({reg})", identity.Serial);
                }
            }
        }

        // 5. SteamGridDB (if API key configured)
        if (!string.IsNullOrWhiteSpace(SteamGridDbApiKey))
        {
            var sgdb = await QuerySteamGridDbUrlsAsync(primaryQuery, ct);
            int idx = 1;
            foreach (var u in sgdb)
                AddCand(u, "SteamGridDB", $"Grid HD #{idx++}");
        }

        // 6. Web Search (Wikimedia Commons + Bing Images)
        var web = await SearchWebCoverUrlsAsync(primaryQuery, system.ShortName, ct);
        int wIdx = 1;
        foreach (var (u, src) in web)
            AddCand(u, src, $"{primaryQuery} #{wIdx++}");

        return results;
    }

    public async Task<string?> ApplyCoverFromUrlAsync(
        GameEntry game,
        string url,
        string sourceLabel,
        byte[]? fallbackBytes = null,
        CancellationToken ct = default)
    {
        byte[]? bytes = await DownloadImageBytesAsync(url, ct);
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

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

/// <summary>
/// Multi-database on-demand game metadata, history, and sample screenshot aggregator.
/// Queries OpenVGDB (local SQLite), Arcade Italia (MAME/Neo Geo), Libretro Thumbnails
/// (Named_Titles + Named_Snaps), and Wikipedia (IT with EN fallback) without requiring API keys,
/// persisting results and media locally under Cache\GameInfo\.
/// </summary>
public class GameInfoService
{
    private const int CurrentCacheVersion = 2;
    private static readonly TimeSpan CacheMaxAge = TimeSpan.FromDays(30);

    private readonly string _cacheDir;
    private readonly string _mediaDir;
    private readonly BoxArtService _boxArt;
    private readonly Func<IReadOnlyList<ScreenshotEntry>> _getUserScreenshots;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private sealed record ArcadeInfoResult(
        string? ShortTitle,
        string? FullTitle,
        string? Year,
        string? Manufacturer,
        string? Genre,
        string? Players,
        string? History,
        List<(string Label, string Url)> Images);

    private sealed record WikipediaArticleResult(
        string PageTitle,
        string Url,
        string? Overview,
        string? History,
        string SourceTag);

    private readonly ConcurrentDictionary<string, ArcadeInfoResult?> _arcadeMemoryCache = new(StringComparer.OrdinalIgnoreCase);

    public GameInfoService(
        string baseDataDir,
        BoxArtService boxArt,
        Func<IReadOnlyList<ScreenshotEntry>> getUserScreenshots)
    {
        _boxArt = boxArt;
        _getUserScreenshots = getUserScreenshots;
        _cacheDir = Path.Combine(baseDataDir, "Cache", "GameInfo");
        _mediaDir = Path.Combine(_cacheDir, "media");
        Directory.CreateDirectory(_cacheDir);
        Directory.CreateDirectory(_mediaDir);
    }

    private string GetCacheFilePath(string gameId) => Path.Combine(_cacheDir, $"{gameId}.json");

    public GameInfoData? GetCached(GameEntry game)
    {
        try
        {
            string file = GetCacheFilePath(game.Id);
            if (!File.Exists(file))
                return null;

            string json = File.ReadAllText(file);
            var data = JsonSerializer.Deserialize<GameInfoData>(json, _jsonOptions);
            if (data == null || data.CacheVersion != CurrentCacheVersion)
                return null;

            foreach (var shot in data.Screenshots)
            {
                if (!string.IsNullOrWhiteSpace(shot.LocalPath))
                    shot.LocalPath = ResolveMediaPath(shot.LocalPath);
            }

            return CloneWithLiveUserScreenshots(data, game);
        }
        catch
        {
            return null;
        }
    }

    private string ToStoredMediaPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return "";
        try
        {
            string normFull = Path.GetFullPath(fullPath);
            string normMedia = Path.GetFullPath(_mediaDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (normFull.StartsWith(normMedia, StringComparison.OrdinalIgnoreCase))
                return normFull.Substring(normMedia.Length);
        }
        catch { }
        return fullPath;
    }

    private string ResolveMediaPath(string storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath)) return "";
        if (!Path.IsPathRooted(storedPath))
        {
            string relCandidate = Path.Combine(_mediaDir, storedPath);
            if (File.Exists(relCandidate))
                return relCandidate;
            return Path.Combine(_mediaDir, Path.GetFileName(storedPath));
        }
        if (File.Exists(storedPath))
            return storedPath;
        string candidate = Path.Combine(_mediaDir, Path.GetFileName(storedPath));
        return File.Exists(candidate) ? candidate : storedPath;
    }

    public async Task<GameInfoData> FetchGameInfoAsync(
        GameEntry game,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        var system = ConsoleSystem.GetById(game.SystemId);
        if (!forceRefresh)
        {
            var cached = GetCached(game);
            if (cached != null && (DateTime.UtcNow - cached.FetchedAtUtc) < CacheMaxAge)
            {
                bool hasRichContent = !string.IsNullOrWhiteSpace(cached.Overview) ||
                                      !string.IsNullOrWhiteSpace(cached.History) ||
                                      cached.Screenshots.Count > 0;
                if (hasRichContent)
                    return cached;
            }
        }

        if (forceRefresh)
            DeleteCachedMedia(game.Id);

        RomIdentity identity = new(new List<string>(), null, null, null, null);
        if (system != null)
        {
            try
            {
                identity = await _boxArt.RomIdentifier.IdentifyAsync(game, system, ct);
            }
            catch { }
        }

        string rawFileBase = Path.GetFileNameWithoutExtension(game.RomPath);
        var initialTitles = _boxArt.BuildTitleSearchCandidates(
            identity.NoIntroName,
            identity.EmbeddedTitle,
            game.Title,
            rawFileBase);

        // Phase A: Fast local OpenVGDB + Arcade Italia (gives canonical clean titles before Wikipedia/Libretro search)
        Task<OpenVgdbMetadata?> vgdbTask = system != null
            ? _boxArt.OpenVgdb.LookupMetadataAsync(system, identity.Crc32Candidates, identity.Serial, initialTitles, ct)
            : Task.FromResult<OpenVgdbMetadata?>(null);

        Task<ArcadeInfoResult?> arcadeTask = (system?.Id == "arcade")
            ? QueryArcadeItaliaFullAsync(rawFileBase, ct)
            : Task.FromResult<ArcadeInfoResult?>(null);

        await Task.WhenAll(vgdbTask, arcadeTask);
        var vgdb = await vgdbTask;
        var arcade = await arcadeTask;

        string? arcadeCleanTitle = !string.IsNullOrWhiteSpace(arcade?.ShortTitle)
            ? BoxArtService.FormatDisplayTitle(arcade!.ShortTitle!)
            : (!string.IsNullOrWhiteSpace(arcade?.FullTitle) ? BoxArtService.FormatDisplayTitle(arcade!.FullTitle!) : null);

        string resolvedTitle =
            arcadeCleanTitle ??
            (!string.IsNullOrWhiteSpace(identity.EmbeddedTitle) ? BoxArtService.FormatDisplayTitle(identity.EmbeddedTitle) : null) ??
            (!string.IsNullOrWhiteSpace(vgdb?.CanonicalTitle) ? BoxArtService.FormatDisplayTitle(vgdb!.CanonicalTitle!) : null) ??
            (!string.IsNullOrWhiteSpace(identity.NoIntroName) ? BoxArtService.FormatDisplayTitle(identity.NoIntroName) : null) ??
            game.Title;

        var allTitles = _boxArt.BuildTitleSearchCandidates(
            arcadeCleanTitle,
            vgdb?.CanonicalTitle,
            identity.NoIntroName,
            identity.EmbeddedTitle,
            resolvedTitle,
            game.Title,
            rawFileBase);

        // Phase B: Parallel remote lookups (Libretro screenshots + Wikipedia IT -> EN fallback)
        Task<List<(string Label, string Url, string Source)>> libretroTask = system != null
            ? _boxArt.FindLibretroSampleScreenshotsAsync(system, allTitles, ct)
            : Task.FromResult(new List<(string Label, string Url, string Source)>());

        Task<WikipediaArticleResult?> wikiTask = FetchWikipediaBestMatchAsync(allTitles, system, ct);

        await Task.WhenAll(libretroTask, wikiTask);
        var libretroCandidates = await libretroTask;
        var wiki = await wikiTask;

        // Gather screenshot download candidates (prioritize Arcade Italia for Arcade, else Libretro Titolo + In-Game)
        var imageCandidates = new List<(string Label, string Url, string Source)>();
        if (arcade?.Images is { Count: > 0 })
        {
            foreach (var (label, url) in arcade.Images)
                AddUniqueImageCandidate(imageCandidates, label, url, "Arcade Italia");
        }
        foreach (var item in libretroCandidates)
            AddUniqueImageCandidate(imageCandidates, item.Label, item.Url, item.Source);

        var downloadedScreenshots = await DownloadSampleScreenshotsAsync(game, imageCandidates, ct);

        // Merge metadata cleanly across sources
        var sources = new List<string>();
        void AddSource(string s)
        {
            if (!sources.Contains(s, StringComparer.OrdinalIgnoreCase))
                sources.Add(s);
        }

        string? releaseDate = CleanMeta(vgdb?.ReleaseDate);
        string? arcadeDev = CleanNonGenericMeta(arcade?.Manufacturer);
        string? vgdbDev = CleanNonGenericMeta(vgdb?.Developer);
        string? vgdbPub = CleanNonGenericMeta(vgdb?.Publisher);

        string? year = ExtractYear(arcade?.Year) ?? ExtractYear(releaseDate) ?? ExtractYear(wiki?.Overview);
        string? developer = (system?.Id == "arcade")
            ? (arcadeDev ?? vgdbDev)
            : (vgdbDev ?? arcadeDev);
        string? publisher = (system?.Id == "arcade")
            ? (arcadeDev ?? vgdbPub)
            : (vgdbPub ?? arcadeDev);
        string? genre = CleanMeta(vgdb?.Genre) ?? CleanMeta(arcade?.Genre);
        string? players = CleanPlayers(arcade?.Players);

        if (vgdb != null) AddSource("OpenVGDB");
        if (arcade != null) AddSource("Arcade Italia");
        if (downloadedScreenshots.Any(s => s.Source.Equals("Libretro", StringComparison.OrdinalIgnoreCase)))
            AddSource("Libretro");
        if (wiki != null) AddSource(wiki.SourceTag);

        string? overview = PickFirstNonEmpty(
            wiki?.Overview,
            CleanDescription(vgdb?.Description),
            null);

        string? history = BuildCombinedHistory(wiki?.History, CleanDescription(vgdb?.Description), overview, arcade?.History);

        string? crcDisplay = !string.IsNullOrWhiteSpace(game.Crc32)
            ? game.Crc32
            : identity.Crc32Candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c) && c != "00000000");

        var result = new GameInfoData
        {
            CacheVersion = CurrentCacheVersion,
            GameId = game.Id,
            ResolvedTitle = resolvedTitle,
            SystemId = game.SystemId,
            SystemName = system?.Name ?? game.SystemName,
            Year = year,
            ReleaseDate = FormatReleaseDate(releaseDate, year),
            Developer = developer,
            Publisher = publisher,
            Genre = genre,
            Players = players,
            Crc32 = crcDisplay,
            Overview = overview,
            History = history,
            WikipediaUrl = wiki?.Url,
            ReferenceUrl = CleanMeta(vgdb?.ReferenceUrl),
            Sources = sources,
            Screenshots = downloadedScreenshots,
            FetchedAtUtc = DateTime.UtcNow
        };

        SaveCacheAtomic(result);
        return CloneWithLiveUserScreenshots(result, game);
    }

    private GameInfoData CloneWithLiveUserScreenshots(GameInfoData cached, GameEntry game)
    {
        var copy = new GameInfoData
        {
            CacheVersion = cached.CacheVersion,
            GameId = cached.GameId,
            ResolvedTitle = string.IsNullOrWhiteSpace(cached.ResolvedTitle) ? game.Title : cached.ResolvedTitle,
            SystemId = cached.SystemId,
            SystemName = cached.SystemName,
            Year = cached.Year,
            ReleaseDate = cached.ReleaseDate,
            Developer = cached.Developer,
            Publisher = cached.Publisher,
            Genre = cached.Genre,
            Players = cached.Players,
            Crc32 = string.IsNullOrWhiteSpace(cached.Crc32) ? game.Crc32 : cached.Crc32,
            Overview = cached.Overview,
            History = cached.History,
            WikipediaUrl = cached.WikipediaUrl,
            ReferenceUrl = cached.ReferenceUrl,
            Sources = new List<string>(cached.Sources),
            Screenshots = cached.Screenshots.Where(s => s.Exists).ToList(),
            FetchedAtUtc = cached.FetchedAtUtc
        };

        try
        {
            var userShots = _getUserScreenshots()
                .Where(s => s.GameId == game.Id && !string.IsNullOrWhiteSpace(s.ImagePath) && File.Exists(s.ImagePath))
                .OrderByDescending(s => s.CreatedAt)
                .Take(4);

            foreach (var shot in userShots)
            {
                if (!copy.Screenshots.Any(x => x.LocalPath.Equals(shot.ImagePath, StringComparison.OrdinalIgnoreCase)))
                {
                    copy.Screenshots.Add(new GameInfoScreenshot
                    {
                        Label = "Tuo Screenshot",
                        LocalPath = shot.ImagePath,
                        Source = "OpenEmuWin"
                    });
                }
            }
        }
        catch { }

        return copy;
    }

    private void SaveCacheAtomic(GameInfoData data)
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
            var stored = new GameInfoData
            {
                CacheVersion = data.CacheVersion,
                GameId = data.GameId,
                ResolvedTitle = data.ResolvedTitle,
                SystemId = data.SystemId,
                SystemName = data.SystemName,
                Year = data.Year,
                ReleaseDate = data.ReleaseDate,
                Developer = data.Developer,
                Publisher = data.Publisher,
                Genre = data.Genre,
                Players = data.Players,
                Crc32 = data.Crc32,
                Overview = data.Overview,
                History = data.History,
                WikipediaUrl = data.WikipediaUrl,
                ReferenceUrl = data.ReferenceUrl,
                Sources = data.Sources,
                Screenshots = data.Screenshots.Select(s => new GameInfoScreenshot
                {
                    Label = s.Label,
                    LocalPath = ToStoredMediaPath(s.LocalPath),
                    Source = s.Source,
                    RemoteUrl = s.RemoteUrl
                }).ToList(),
                FetchedAtUtc = data.FetchedAtUtc
            };
            string target = GetCacheFilePath(data.GameId);
            string tmp = target + ".tmp";
            string json = JsonSerializer.Serialize(stored, _jsonOptions);
            File.WriteAllText(tmp, json, Encoding.UTF8);
            File.Move(tmp, target, overwrite: true);
        }
        catch { }
    }

    private void DeleteCachedMedia(string gameId)
    {
        try
        {
            if (Directory.Exists(_mediaDir))
            {
                foreach (var file in Directory.EnumerateFiles(_mediaDir, $"{gameId}_*"))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }

    // -------------------------------------------------------------------------
    // Arcade Italia Rich Scraper
    // -------------------------------------------------------------------------

    private async Task<ArcadeInfoResult?> QueryArcadeItaliaFullAsync(string romShortName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(romShortName))
            return null;

        if (_arcadeMemoryCache.TryGetValue(romShortName, out var memCached))
            return memCached;

        await _boxArt.ArcadeItaliaGate.WaitAsync(ct);
        try
        {
            if (_arcadeMemoryCache.TryGetValue(romShortName, out memCached))
                return memCached;

            await Task.Delay(160, ct);
            string apiUrl = $"https://adb.arcadeitalia.net/service_scraper.php?ajax=query_mame&game_name={Uri.EscapeDataString(romShortName)}";
            using var resp = await _boxArt.SharedHttp.GetAsync(apiUrl, ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("result", out var resArr) ||
                resArr.ValueKind != JsonValueKind.Array ||
                resArr.GetArrayLength() == 0)
            {
                _arcadeMemoryCache[romShortName] = null;
                return null;
            }

            var item = resArr[0];
            string? shortTitle = GetJsonString(item, "short_title");
            string? fullTitle = GetJsonString(item, "title");
            string? year = GetJsonString(item, "year");
            string? manufacturer = GetJsonString(item, "manufacturer");
            string? genre = GetJsonString(item, "genre");
            string? players = GetJsonString(item, "players");
            string? rawHistory = GetJsonString(item, "history");

            var images = new List<(string Label, string Url)>();
            void AddImg(string field, string label)
            {
                string? url = GetJsonString(item, field);
                if (!string.IsNullOrWhiteSpace(url))
                    images.Add((label, url));
            }
            AddImg("url_image_title", "Titolo");
            AddImg("url_image_ingame", "In-Game");
            AddImg("url_image_flyer", "Flyer");
            AddImg("url_image_cabinet", "Cabinato");
            AddImg("url_image_marquee", "Marquee");

            var res = new ArcadeInfoResult(
                shortTitle,
                fullTitle,
                year,
                manufacturer,
                genre,
                players,
                CleanArcadeHistory(rawHistory),
                images);

            _arcadeMemoryCache[romShortName] = res;
            return res;
        }
        catch
        {
            return null;
        }
        finally
        {
            _boxArt.ArcadeItaliaGate.Release();
        }
    }

    private static string? CleanArcadeHistory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string text = raw.Replace("\r\n", "\n").Trim();

        // Remove common technical header banner / copyright notice noise at the very bottom
        int contribIdx = text.IndexOf("\n- CONTRIBUTE", StringComparison.OrdinalIgnoreCase);
        if (contribIdx > 120)
            text = text.Substring(0, contribIdx).Trim();

        int arcadeHistoryFooter = text.IndexOf("\n\nArcade-History.com", StringComparison.OrdinalIgnoreCase);
        if (arcadeHistoryFooter > 120)
            text = text.Substring(0, arcadeHistoryFooter).Trim();

        text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
        if (text.Length > 3200)
            text = text.Substring(0, 3200).TrimEnd() + "…";

        return text.Length >= 30 ? text : null;
    }

    // -------------------------------------------------------------------------
    // Wikipedia IT -> EN Article Lookup & Section Parser
    // -------------------------------------------------------------------------

    private async Task<WikipediaArticleResult?> FetchWikipediaBestMatchAsync(
        List<string> titleCandidates,
        ConsoleSystem? system,
        CancellationToken ct)
    {
        var primaryTitles = titleCandidates
            .Select(BoxArtService.StripTitleTags)
            .Select(t => Regex.Replace(t, @"\s+", " ").Trim())
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .ToList();

        if (primaryTitles.Count == 0)
            return null;

        // 1. Try Italian Wikipedia first
        foreach (var title in primaryTitles)
        {
            var itRes = await QueryWikipediaLangAsync("it", title, system, ct);
            if (itRes != null && (!string.IsNullOrWhiteSpace(itRes.Overview) || !string.IsNullOrWhiteSpace(itRes.History)))
                return itRes;
        }

        // 2. Fallback to English Wikipedia
        foreach (var title in primaryTitles)
        {
            var enRes = await QueryWikipediaLangAsync("en", title, system, ct);
            if (enRes != null && (!string.IsNullOrWhiteSpace(enRes.Overview) || !string.IsNullOrWhiteSpace(enRes.History)))
                return enRes;
        }

        return null;
    }

    private async Task<WikipediaArticleResult?> QueryWikipediaLangAsync(
        string lang,
        string cleanTitle,
        ConsoleSystem? system,
        CancellationToken ct)
    {
        string gameWord = lang == "it" ? "videogioco" : "video game";
        var queries = new List<string>();
        if (system != null && !string.IsNullOrWhiteSpace(system.ShortName))
            queries.Add($"{cleanTitle} {system.ShortName} {gameWord}");
        queries.Add($"{cleanTitle} {gameWord}");

        string normTarget = BoxArtService.NormalizeTitleKey(cleanTitle);
        string targetNums = ExtractDigitsSignature(normTarget);

        long? bestPageId = null;
        double bestScore = 0.0;

        foreach (var q in queries.Distinct())
        {
            try
            {
                string url = $"https://{lang}.wikipedia.org/w/api.php?action=query&list=search&srsearch={Uri.EscapeDataString(q)}&srlimit=6&srnamespace=0&format=json";
                using var resp = await _boxArt.SharedHttp.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) continue;

                string json = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("query", out var queryEl) ||
                    !queryEl.TryGetProperty("search", out var searchArr) ||
                    searchArr.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var hit in searchArr.EnumerateArray())
                {
                    if (!hit.TryGetProperty("pageid", out var pidEl)) continue;
                    long pageId = pidEl.GetInt64();
                    string pageTitle = hit.TryGetProperty("title", out var pt) ? (pt.GetString() ?? "") : "";
                    string rawSnippet = hit.TryGetProperty("snippet", out var sn) ? (sn.GetString() ?? "") : "";
                    string snippet = Regex.Replace(WebUtility.HtmlDecode(rawSnippet), "<.*?>", " ");

                    if (pageTitle.Contains("disambigua", StringComparison.OrdinalIgnoreCase) ||
                        snippet.Contains("may refer to", StringComparison.OrdinalIgnoreCase) ||
                        snippet.Contains("può riferirsi a", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string cleanPageTitle = BoxArtService.StripTitleTags(pageTitle);
                    string normPage = BoxArtService.NormalizeTitleKey(cleanPageTitle);
                    if (normPage.Length < 2) continue;

                    // Prevent matching wrong sequels (e.g. querying Metal Slug and getting Metal Slug 3)
                    if (ExtractDigitsSignature(normPage) != targetNums)
                        continue;

                    double sim = BoxArtService.TitleSimilarity(normTarget, normPage);
                    bool titleStartsMatch = normPage.StartsWith(normTarget, StringComparison.Ordinal) ||
                                            normTarget.StartsWith(normPage, StringComparison.Ordinal);

                    if (sim < 0.82 && !titleStartsMatch)
                        continue;

                    bool hasGameKeyword = IsVideoGameArticle(pageTitle, snippet, system);
                    if (!hasGameKeyword)
                        continue;

                    double score = sim + (pageTitle.Contains(gameWord, StringComparison.OrdinalIgnoreCase) ? 0.25 : 0.0);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestPageId = pageId;
                    }
                }

                if (bestPageId != null && bestScore >= 0.95)
                    break;
            }
            catch { }
        }

        if (bestPageId == null)
            return null;

        try
        {
            string detailUrl =
                $"https://{lang}.wikipedia.org/w/api.php?action=query&pageids={bestPageId.Value}&prop=extracts|info&inprop=url&explaintext=1&exsectionformat=wiki&redirects=1&format=json";
            using var resp = await _boxArt.SharedHttp.GetAsync(detailUrl, ct);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("query", out var queryEl) ||
                !queryEl.TryGetProperty("pages", out var pagesEl))
                return null;

            string pidKey = bestPageId.Value.ToString();
            if (!pagesEl.TryGetProperty(pidKey, out var pageEl))
                return null;

            string title = GetJsonString(pageEl, "title") ?? cleanTitle;
            string fullUrl = GetJsonString(pageEl, "fullurl") ?? $"https://{lang}.wikipedia.org/?curid={bestPageId.Value}";
            string extract = GetJsonString(pageEl, "extract") ?? "";

            if (extract.Trim().Length < 80)
                return null;

            string lead = extract.Length > 450 ? extract[..450] : extract;
            if (!IsVideoGameArticle(title, lead, system))
                return null;

            var (overview, history) = ParseWikipediaExtract(extract, lang);
            return new WikipediaArticleResult(
                title,
                fullUrl,
                overview,
                history,
                lang == "it" ? "Wikipedia IT" : "Wikipedia EN");
        }
        catch
        {
            return null;
        }
    }

    private static readonly Regex VideoGameKeywordRegex = new(
        @"\b(videogioco|videogiochi|video\s+game|arcade|console|gameplay|demoscene|home\s+computer|commodore|amiga|ms-dos|nintendo|playstation|sega|atari|snk|neo\s+geo|intellivision|colecovision|vectrex|sparattutto|shooter|platform|rpg|gioco\s+di\s+ruolo|survival\s+horror|picchiaduro|fighting\s+game|avventura\s+grafica)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool IsVideoGameArticle(string pageTitle, string snippet, ConsoleSystem? system)
    {
        string combined = $"{pageTitle} {snippet}";
        if (VideoGameKeywordRegex.IsMatch(combined))
            return true;

        if (system != null && !string.IsNullOrWhiteSpace(system.ShortName) &&
            system.ShortName.Length >= 3 &&
            Regex.IsMatch(combined, $@"\b{Regex.Escape(system.ShortName)}\b", RegexOptions.IgnoreCase))
            return true;

        return false;
    }

    private static (string? Overview, string? History) ParseWikipediaExtract(string extract, string lang)
    {
        string normalized = extract.Replace("\r\n", "\n").Trim();
        var lines = normalized.Split('\n');

        var overviewLines = new List<string>();
        var sections = new List<(string Heading, List<string> Body)>();
        string? currentHeading = null;
        List<string>? currentBody = null;

        var stopSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Note", "Bibliografia", "Voci correlate", "Collegamenti esterni", "Altri progetti",
            "References", "Notes", "Bibliography", "See also", "External links", "Further reading"
        };

        foreach (var rawLine in lines)
        {
            string line = rawLine.TrimEnd();
            var hMatch = Regex.Match(line, @"^(={2,3})\s*(.+?)\s*\1$");
            if (hMatch.Success)
            {
                string heading = hMatch.Groups[2].Value.Trim();
                if (stopSections.Contains(heading))
                    break;

                bool isSub = hMatch.Groups[1].Value.Length == 3;
                if (isSub && currentBody != null)
                {
                    currentBody.Add("");
                    currentBody.Add(heading);
                }
                else
                {
                    if (currentHeading != null && currentBody != null && currentBody.Any(l => !string.IsNullOrWhiteSpace(l)))
                        sections.Add((currentHeading, currentBody));
                    currentHeading = heading;
                    currentBody = new List<string>();
                }
                continue;
            }

            if (currentHeading == null)
                overviewLines.Add(line);
            else
                currentBody!.Add(line);
        }

        if (currentHeading != null && currentBody != null && currentBody.Any(l => !string.IsNullOrWhiteSpace(l)))
            sections.Add((currentHeading, currentBody));

        string overview = Regex.Replace(string.Join("\n", overviewLines).Trim(), @"\n{3,}", "\n\n");

        var historySb = new StringBuilder();
        foreach (var (heading, body) in sections)
        {
            string bodyText = Regex.Replace(string.Join("\n", body).Trim(), @"\n{3,}", "\n\n");
            if (bodyText.Length < 40) continue;

            if (historySb.Length > 0) historySb.AppendLine().AppendLine();
            historySb.AppendLine(heading.ToUpperInvariant());
            historySb.Append(bodyText);

            if (historySb.Length > 3400) break;
        }

        string? historyText = historySb.Length > 40 ? historySb.ToString().Trim() : null;
        if (historyText != null && historyText.Length > 3500)
            historyText = historyText.Substring(0, 3500).TrimEnd() + "…";

        return (
            string.IsNullOrWhiteSpace(overview) ? null : overview,
            historyText);
    }

    // -------------------------------------------------------------------------
    // Screenshot Downloader & Validator
    // -------------------------------------------------------------------------

    private async Task<List<GameInfoScreenshot>> DownloadSampleScreenshotsAsync(
        GameEntry game,
        List<(string Label, string Url, string Source)> candidates,
        CancellationToken ct)
    {
        var chosen = new List<GameInfoScreenshot>();
        if (candidates.Count == 0)
            return chosen;

        string sysSubDir = Path.Combine(_mediaDir, DataTaxonomyService.SanitizePortableName(game.SystemId.ToLowerInvariant(), "unknown", 48));
        Directory.CreateDirectory(sysSubDir);
        var labelCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var (label, url, source) in candidates)
        {
            if (chosen.Count >= 4) break;

            // Avoid multiple probes of the same label once one succeeds
            if (labelCounts.TryGetValue(label, out int existing) && existing >= 1)
                continue;

            try
            {
                using var resp = await _boxArt.SharedHttp.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) continue;

                byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length < 1000) continue;

                string? ext = BoxArtService.DetectValidImageExtension(bytes);
                if (ext == null) continue;

                string safeLabel = Regex.Replace(label.ToLowerInvariant(), @"[^a-z0-9]", "");
                string path = DataTaxonomyService.AllocateUniqueFilePath(
                    sysSubDir,
                    game.Title,
                    ext,
                    suffix: $"_{chosen.Count + 1}_{safeLabel}");
                await File.WriteAllBytesAsync(path, bytes, ct);

                labelCounts[label] = existing + 1;
                chosen.Add(new GameInfoScreenshot
                {
                    Label = label,
                    LocalPath = path,
                    Source = source,
                    RemoteUrl = url
                });
            }
            catch { }
        }

        return chosen;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static void AddUniqueImageCandidate(
        List<(string Label, string Url, string Source)> list,
        string label,
        string url,
        string source)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!list.Any(x => x.Url.Equals(url, StringComparison.OrdinalIgnoreCase)))
            list.Add((label, url, source));
    }

    private static string? GetJsonString(JsonElement el, string propName)
    {
        if (!el.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.String)
            return null;
        string? s = prop.GetString();
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    private static string? PickFirstNonEmpty(params string?[] vals) =>
        vals.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    private static string? CleanMeta(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string clean = WebUtility.HtmlDecode(raw).Trim();
        clean = Regex.Replace(clean, @"\s+", " ");
        return string.IsNullOrWhiteSpace(clean) ? null : clean;
    }

    private static string? CleanNonGenericMeta(string? raw)
    {
        string? clean = CleanMeta(raw);
        if (clean == null) return null;
        if (clean.Equals("bootleg", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("<unknown>", StringComparison.OrdinalIgnoreCase) ||
            clean.Equals("hack", StringComparison.OrdinalIgnoreCase))
            return null;
        return clean;
    }

    private static string? CleanDescription(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string text = WebUtility.HtmlDecode(raw).Replace("\r\n", "\n").Trim();
        text = Regex.Replace(text, @"\n{3,}", "\n\n");
        return text.Length >= 12 ? text : null;
    }

    private static string? BuildCombinedHistory(
        string? wikiHistory,
        string? vgdbDescription,
        string? chosenOverview,
        string? arcadeHistory)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(wikiHistory))
            sb.Append(wikiHistory.Trim());

        if (!string.IsNullOrWhiteSpace(vgdbDescription) &&
            chosenOverview != null &&
            !vgdbDescription.Equals(chosenOverview, StringComparison.OrdinalIgnoreCase) &&
            sb.Length < 400)
        {
            if (sb.Length > 0) sb.AppendLine().AppendLine();
            sb.AppendLine("SINOSSI OPENVGDB");
            sb.Append(vgdbDescription.Trim());
        }

        if (!string.IsNullOrWhiteSpace(arcadeHistory))
        {
            if (sb.Length > 0) sb.AppendLine().AppendLine();
            sb.AppendLine("SCHEDA STORICA ARCADE");
            sb.Append(arcadeHistory.Trim());
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static string? ExtractYear(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = Regex.Match(raw, @"\b(19\d{2}|20\d{2})\b");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? FormatReleaseDate(string? releaseDate, string? year)
    {
        if (string.IsNullOrWhiteSpace(releaseDate)) return year;
        if (DateTime.TryParse(releaseDate, out var dt))
            return dt.ToString("yyyy-MM-dd");
        return releaseDate;
    }

    private static string? CleanPlayers(string? players)
    {
        if (string.IsNullOrWhiteSpace(players)) return null;
        string p = players.Trim();
        if (int.TryParse(p, out int count))
            return count <= 1 ? "1 giocatore" : $"1–{count} giocatori";
        return p;
    }

    private static string ExtractDigitsSignature(string norm)
    {
        var nums = Regex.Matches(norm, @"\b\d+\b").Select(m => m.Value);
        return string.Join(",", nums);
    }
}

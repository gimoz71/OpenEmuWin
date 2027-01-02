using System;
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
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

/// <summary>
/// Provides curated hardware specs for all 32 OpenEmuWin systems and enriches them on demand
/// from Wikipedia (IT + EN fallback) and Wikimedia Commons transparent cutouts, caching under Cache\ConsoleInfo\.
/// </summary>
public class ConsoleInfoService
{
    private const int CurrentCacheVersion = 2;
    private static readonly TimeSpan CacheMaxAge = TimeSpan.FromDays(45);

    private readonly string _cacheDir;
    private readonly string _mediaDir;
    private readonly BoxArtService _boxArt;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private sealed record WikiConsoleResult(
        string PageTitle,
        string Url,
        string? Overview,
        string? History,
        string? ThumbnailUrl,
        string SourceTag);

    public ConsoleInfoService(string baseDataDir, BoxArtService boxArt)
    {
        _boxArt = boxArt;
        _cacheDir = Path.Combine(baseDataDir, "Cache", "ConsoleInfo");
        _mediaDir = Path.Combine(_cacheDir, "media");
        Directory.CreateDirectory(_cacheDir);
        Directory.CreateDirectory(_mediaDir);
    }

    private string GetCacheFilePath(string systemId) => Path.Combine(_cacheDir, $"{systemId}.json");

    public ConsoleHardwareSpec GetSpec(ConsoleSystem sys)
    {
        if (Catalog.TryGetValue(sys.Id, out var spec))
            return spec;

        return new ConsoleHardwareSpec
        {
            SystemId = sys.Id,
            FullName = sys.Name,
            Manufacturer = sys.Manufacturer,
            Generation = "Sistema classico",
            ReleaseYear = "N/D",
            DiscontinuedYear = "N/D",
            UnitsSold = "N/D",
            FormFactor = sys.DefaultVideoFilter == VideoFilterMode.LcdGrid ? "Console portatile" : "Console da casa",
            Cpu = "Specifiche non disponibili",
            Gpu = "Specifiche non disponibili",
            Memory = "Specifiche non disponibili",
            Audio = "Specifiche non disponibili",
            Media = string.Join(", ", sys.Extensions.Take(5)),
            Summary = $"{sys.Name} è un sistema supportato in OpenEmuWin tramite core {sys.CoreName}.",
            NotableGames = "",
            WikiTitleIt = sys.Name,
            WikiTitleEn = sys.Name
        };
    }

    public ConsoleInfoData? GetCached(string systemId)
    {
        try
        {
            string file = GetCacheFilePath(systemId);
            if (!File.Exists(file))
                return null;

            string json = File.ReadAllText(file);
            var data = JsonSerializer.Deserialize<ConsoleInfoData>(json, _jsonOptions);
            if (data == null || data.CacheVersion != CurrentCacheVersion)
                return null;

            if (!string.IsNullOrWhiteSpace(data.PhotoLocalPath))
            {
                string resolved = ResolveMediaPath(data.PhotoLocalPath);
                data.PhotoLocalPath = File.Exists(resolved) ? resolved : null;
            }

            // Self-heal: if JSON lost PhotoLocalPath (e.g. previous rate-limited refresh) but media file exists on disk, re-link it
            if (string.IsNullOrWhiteSpace(data.PhotoLocalPath))
            {
                data.PhotoLocalPath = FindExistingCachedPhoto(systemId);
            }

            return data;
        }
        catch
        {
            return null;
        }
    }

    private string? FindExistingCachedPhoto(string systemId)
    {
        try
        {
            if (!Directory.Exists(_mediaDir)) return null;
            string png = Path.Combine(_mediaDir, $"{systemId}_photo.png");
            if (File.Exists(png) && new FileInfo(png).Length >= 1200)
                return png;
            foreach (var f in Directory.EnumerateFiles(_mediaDir, $"{systemId}_photo.*"))
            {
                if (new FileInfo(f).Length >= 1200)
                    return f;
            }
        }
        catch { }
        return null;
    }

    private string ToStoredMediaPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return "";
        try
        {
            string normFull = Path.GetFullPath(fullPath);
            string normMedia = Path.GetFullPath(_mediaDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (normFull.StartsWith(normMedia, StringComparison.OrdinalIgnoreCase))
                return Path.GetFileName(normFull);
        }
        catch { }
        return fullPath;
    }

    private string ResolveMediaPath(string storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath)) return "";
        if (!Path.IsPathRooted(storedPath))
            return Path.Combine(_mediaDir, Path.GetFileName(storedPath));
        if (File.Exists(storedPath))
            return storedPath;
        // Transparent migration for legacy absolute paths when moved to another folder/PC
        string candidate = Path.Combine(_mediaDir, Path.GetFileName(storedPath));
        return File.Exists(candidate) ? candidate : storedPath;
    }

    public async Task<ConsoleInfoData> FetchConsoleInfoAsync(
        ConsoleSystem sys,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        var existingCached = GetCached(sys.Id);
        if (!forceRefresh && existingCached != null && (DateTime.UtcNow - existingCached.FetchedAtUtc) < CacheMaxAge)
        {
            bool hasComplete = !string.IsNullOrWhiteSpace(existingCached.History) && existingCached.HasPhoto;
            if (hasComplete)
                return existingCached;
        }

        string? preservedPhoto = existingCached?.HasPhoto == true
            ? existingCached.PhotoLocalPath
            : FindExistingCachedPhoto(sys.Id);

        var spec = GetSpec(sys);
        WikiConsoleResult? itWiki = null;
        WikiConsoleResult? enWiki = null;

        bool needWikiText = forceRefresh || existingCached == null || string.IsNullOrWhiteSpace(existingCached.History);
        if (needWikiText)
        {
            if (!string.IsNullOrWhiteSpace(spec.WikiTitleIt))
                itWiki = await FetchWikipediaConsoleAsync("it", spec.WikiTitleIt, ct);

            if (itWiki == null || string.IsNullOrWhiteSpace(itWiki.History) ||
                (string.IsNullOrWhiteSpace(spec.CommonsPhotoFile) && string.IsNullOrWhiteSpace(itWiki.ThumbnailUrl)))
            {
                if (!string.IsNullOrWhiteSpace(spec.WikiTitleEn))
                    enWiki = await FetchWikipediaConsoleAsync("en", spec.WikiTitleEn, ct);
            }
        }

        string? photoLocal = (!forceRefresh && !string.IsNullOrWhiteSpace(preservedPhoto) && File.Exists(preservedPhoto))
            ? preservedPhoto
            : null;

        if (photoLocal == null)
        {
            var candidateUrls = new List<string>();
            if (!string.IsNullOrWhiteSpace(spec.CommonsPhotoFile))
            {
                var (thumbUrl, directUrl) = await FetchCommonsImageUrlsAsync(spec.CommonsPhotoFile, ct);
                if (!string.IsNullOrWhiteSpace(thumbUrl)) candidateUrls.Add(thumbUrl!);
                if (!string.IsNullOrWhiteSpace(directUrl) && !string.Equals(directUrl, thumbUrl, StringComparison.OrdinalIgnoreCase))
                    candidateUrls.Add(directUrl!);
            }
            if (!string.IsNullOrWhiteSpace(itWiki?.ThumbnailUrl)) candidateUrls.Add(itWiki!.ThumbnailUrl!);
            if (!string.IsNullOrWhiteSpace(enWiki?.ThumbnailUrl)) candidateUrls.Add(enWiki!.ThumbnailUrl!);

            foreach (string url in candidateUrls.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                photoLocal = await DownloadPhotoAsync(sys.Id, url, ct);
                if (photoLocal != null)
                    break;
            }

            // Never lose a valid previously cached photo if Wikimedia rate-limited this refresh
            if (photoLocal == null && !string.IsNullOrWhiteSpace(preservedPhoto) && File.Exists(preservedPhoto))
                photoLocal = preservedPhoto;
        }

        string? overview = !string.IsNullOrWhiteSpace(itWiki?.Overview)
            ? itWiki!.Overview
            : (!string.IsNullOrWhiteSpace(existingCached?.Overview) && !forceRefresh
                ? existingCached!.Overview
                : (!string.IsNullOrWhiteSpace(spec.Summary) ? spec.Summary : enWiki?.Overview));

        string? history = !string.IsNullOrWhiteSpace(itWiki?.History)
            ? itWiki!.History
            : (!string.IsNullOrWhiteSpace(enWiki?.History)
                ? enWiki!.History
                : existingCached?.History);

        var sources = new List<string> { "Scheda tecnica OpenEmuWin" };
        if (itWiki != null) sources.Add(itWiki.SourceTag);
        else if (existingCached != null)
        {
            foreach (var s in existingCached.Sources)
                if (!string.IsNullOrWhiteSpace(s)) sources.Add(s);
        }
        if (enWiki != null && (itWiki == null || (photoLocal != null && itWiki.ThumbnailUrl == null) || string.IsNullOrWhiteSpace(itWiki.History)))
            sources.Add(enWiki.SourceTag);
        if (photoLocal != null)
            sources.Add("Wikimedia Commons");

        var data = new ConsoleInfoData
        {
            CacheVersion = CurrentCacheVersion,
            SystemId = sys.Id,
            FetchedAtUtc = DateTime.UtcNow,
            Overview = overview,
            History = history,
            WikipediaUrl = itWiki?.Url ?? enWiki?.Url ?? existingCached?.WikipediaUrl ?? GetFallbackWikipediaUrl(spec),
            PhotoLocalPath = photoLocal,
            Sources = sources.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };

        try
        {
            Directory.CreateDirectory(_cacheDir);
            var stored = new ConsoleInfoData
            {
                CacheVersion = data.CacheVersion,
                SystemId = data.SystemId,
                FetchedAtUtc = data.FetchedAtUtc,
                Overview = data.Overview,
                History = data.History,
                WikipediaUrl = data.WikipediaUrl,
                PhotoLocalPath = string.IsNullOrWhiteSpace(data.PhotoLocalPath) ? null : ToStoredMediaPath(data.PhotoLocalPath),
                Sources = data.Sources
            };
            File.WriteAllText(GetCacheFilePath(sys.Id), JsonSerializer.Serialize(stored, _jsonOptions));
        }
        catch { }

        return data;
    }

    public static string GetFallbackWikipediaUrl(ConsoleHardwareSpec spec)
    {
        if (!string.IsNullOrWhiteSpace(spec.WikiTitleIt))
            return $"https://it.wikipedia.org/wiki/{Uri.EscapeDataString(spec.WikiTitleIt.Replace(' ', '_'))}";
        return $"https://en.wikipedia.org/wiki/{Uri.EscapeDataString(spec.WikiTitleEn.Replace(' ', '_'))}";
    }

    private void DeleteCachedMedia(string systemId)
    {
        try
        {
            if (!Directory.Exists(_mediaDir)) return;
            foreach (var f in Directory.EnumerateFiles(_mediaDir, $"{systemId}_*"))
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    private async Task<WikiConsoleResult?> FetchWikipediaConsoleAsync(string lang, string title, CancellationToken ct)
    {
        try
        {
            string url = $"https://{lang}.wikipedia.org/w/api.php?action=query&redirects=1&format=json" +
                         $"&prop=extracts|info|pageimages&explaintext=1&inprop=url&piprop=thumbnail&pithumbsize=640" +
                         $"&titles={Uri.EscapeDataString(title)}";

            using var resp = await GetWithRetryAsync(url, ct);
            if (resp == null) return null;

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("query", out var queryEl) ||
                !queryEl.TryGetProperty("pages", out var pagesEl))
                return null;

            foreach (var prop in pagesEl.EnumerateObject())
            {
                if (prop.Name == "-1" || prop.Value.TryGetProperty("missing", out _))
                    continue;

                var pageEl = prop.Value;
                string pageTitle = GetJsonString(pageEl, "title") ?? title;
                string fullUrl = GetJsonString(pageEl, "fullurl") ??
                                 $"https://{lang}.wikipedia.org/wiki/{Uri.EscapeDataString(pageTitle.Replace(' ', '_'))}";
                string extract = GetJsonString(pageEl, "extract") ?? "";

                string? thumbUrl = null;
                if (pageEl.TryGetProperty("thumbnail", out var thumbEl))
                    thumbUrl = GetJsonString(thumbEl, "source");

                var (overview, history) = ParseWikipediaExtract(extract);
                return new WikiConsoleResult(
                    pageTitle,
                    fullUrl,
                    overview,
                    history,
                    thumbUrl,
                    lang == "it" ? "Wikipedia IT" : "Wikipedia EN");
            }
        }
        catch { }
        return null;
    }

    private async Task<HttpResponseMessage?> GetWithRetryAsync(string url, CancellationToken ct, int maxRetries = 2)
    {
        for (int attempt = 0; attempt <= maxRetries; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("OpenEmuWin/1.2 (+https://github.com/gimoz71/OpenEmuWin)");

            var resp = await _boxArt.SharedHttp.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
                return resp;

            bool retryable = resp.StatusCode == (HttpStatusCode)429 ||
                             resp.StatusCode == HttpStatusCode.ServiceUnavailable ||
                             resp.StatusCode == HttpStatusCode.BadGateway;

            TimeSpan delay = TimeSpan.FromMilliseconds(attempt == 0 ? 900 : 2000);
            if (retryable && resp.Headers.RetryAfter?.Delta is TimeSpan retryDelta)
                delay = TimeSpan.FromMilliseconds(Math.Clamp(retryDelta.TotalMilliseconds, 800, 4000));

            resp.Dispose();
            if (!retryable || attempt == maxRetries)
                return null;

            await Task.Delay(delay, ct);
        }
        return null;
    }

    private async Task<(string? thumbUrl, string? directUrl)> FetchCommonsImageUrlsAsync(string fileTitle, CancellationToken ct)
    {
        try
        {
            string url = $"https://commons.wikimedia.org/w/api.php?action=query&format=json" +
                         $"&prop=imageinfo&iiprop=url&iiurlwidth=640&titles={Uri.EscapeDataString(fileTitle)}";
            using var resp = await GetWithRetryAsync(url, ct);
            if (resp == null) return (null, null);

            string json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("query", out var queryEl) ||
                !queryEl.TryGetProperty("pages", out var pagesEl))
                return (null, null);

            foreach (var prop in pagesEl.EnumerateObject())
            {
                if (prop.Name == "-1" || prop.Value.TryGetProperty("missing", out _))
                    continue;
                if (!prop.Value.TryGetProperty("imageinfo", out var infoArr) ||
                    infoArr.ValueKind != JsonValueKind.Array || infoArr.GetArrayLength() == 0)
                    continue;

                var info = infoArr[0];
                return (GetJsonString(info, "thumburl"), GetJsonString(info, "url"));
            }
        }
        catch { }
        return (null, null);
    }

    private async Task<string?> DownloadPhotoAsync(string systemId, string url, CancellationToken ct)
    {
        try
        {
            using var resp = await GetWithRetryAsync(url, ct);
            if (resp == null) return null;

            byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length < 1200) return null;

            string? ext = BoxArtService.DetectValidImageExtension(bytes);
            if (ext == null) return null;

            Directory.CreateDirectory(_mediaDir);
            DeleteCachedMedia(systemId);

            if (TryMakeCleanCutoutPng(bytes, out byte[] pngBytes))
            {
                string pngPath = Path.Combine(_mediaDir, $"{systemId}_photo.png");
                await File.WriteAllBytesAsync(pngPath, pngBytes, ct);
                return pngPath;
            }

            string filePath = Path.Combine(_mediaDir, $"{systemId}_photo{ext}");
            await File.WriteAllBytesAsync(filePath, bytes, ct);
            return filePath;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Converts downloaded console photos into transparent, neatly cropped PNG cutouts:
    /// - Preserves existing alpha transparency (trimming excessive blank padding).
    /// - Automatically strips uniform white/light-gray studio backgrounds via edge flood-fill + soft edge feathering.
    /// </summary>
    private static bool TryMakeCleanCutoutPng(byte[] rawBytes, out byte[] pngBytes)
    {
        pngBytes = Array.Empty<byte>();
        try
        {
            using var ms = new MemoryStream(rawBytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return false;

            BitmapSource src = decoder.Frames[0];
            if (src.Format != PixelFormats.Bgra32)
                src = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);

            int w = src.PixelWidth;
            int h = src.PixelHeight;
            if (w < 16 || h < 16 || w > 2400 || h > 2400) return false;

            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            src.CopyPixels(pixels, stride, 0);

            // Sample perimeter pixels to determine if already transparent or light studio background
            int edgeCount = 0;
            int transparentEdgeCount = 0;
            var edgeBright = new List<(byte r, byte g, byte b)>(2 * (w + h));

            for (int x = 0; x < w; x++)
            {
                SampleEdgePixel(pixels, x, 0, stride, ref edgeCount, ref transparentEdgeCount, edgeBright);
                if (h > 1) SampleEdgePixel(pixels, x, h - 1, stride, ref edgeCount, ref transparentEdgeCount, edgeBright);
            }
            for (int y = 1; y < h - 1; y++)
            {
                SampleEdgePixel(pixels, 0, y, stride, ref edgeCount, ref transparentEdgeCount, edgeBright);
                if (w > 1) SampleEdgePixel(pixels, w - 1, y, stride, ref edgeCount, ref transparentEdgeCount, edgeBright);
            }

            bool hasAlphaBackdrop = edgeCount > 0 && (double)transparentEdgeCount / edgeCount > 0.05;
            if (!hasAlphaBackdrop)
            {
                if (edgeBright.Count == 0) return false;

                byte medR = (byte)edgeBright.OrderBy(p => p.r).ElementAt(edgeBright.Count / 2).r;
                byte medG = (byte)edgeBright.OrderBy(p => p.g).ElementAt(edgeBright.Count / 2).g;
                byte medB = (byte)edgeBright.OrderBy(p => p.b).ElementAt(edgeBright.Count / 2).b;

                int minMed = Math.Min(medR, Math.Min(medG, medB));
                int maxMed = Math.Max(medR, Math.Max(medG, medB));
                int chroma = maxMed - minMed;
                int lum = (medR + medG + medB) / 3;

                // Must be a uniform light/neutral studio background (e.g., white or off-white/light gray)
                if (lum < 175 || chroma > 34)
                    return false;

                int matching = edgeBright.Count(p => ColorDist(p.r, p.g, p.b, medR, medG, medB) <= 40);
                if ((double)matching / edgeBright.Count < 0.60)
                    return false;

                StripLightBackdropBfs(pixels, w, h, stride, medR, medG, medB);
            }

            // Auto-crop transparent padding with ~2.5% breathing margin
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
            {
                int rowOff = y * stride;
                for (int x = 0; x < w; x++)
                {
                    if (pixels[rowOff + x * 4 + 3] > 16)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (maxX < minX || maxY < minY)
                return false;

            int pad = Math.Clamp(Math.Max(maxX - minX, maxY - minY) / 40, 2, 12);
            minX = Math.Max(0, minX - pad);
            minY = Math.Max(0, minY - pad);
            maxX = Math.Min(w - 1, maxX + pad);
            maxY = Math.Min(h - 1, maxY + pad);

            int cropW = maxX - minX + 1;
            int cropH = maxY - minY + 1;
            int cropStride = cropW * 4;
            byte[] cropped = new byte[cropStride * cropH];
            for (int y = 0; y < cropH; y++)
                Buffer.BlockCopy(pixels, (minY + y) * stride + minX * 4, cropped, y * cropStride, cropStride);

            var outBmp = BitmapSource.Create(cropW, cropH, 96, 96, PixelFormats.Bgra32, null, cropped, cropStride);
            outBmp.Freeze();

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(outBmp));
            using var outMs = new MemoryStream();
            encoder.Save(outMs);
            pngBytes = outMs.ToArray();
            return pngBytes.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static void SampleEdgePixel(
        byte[] pixels, int x, int y, int stride,
        ref int edgeCount, ref int transparentEdgeCount, List<(byte r, byte g, byte b)> edgeBright)
    {
        int i = y * stride + x * 4;
        byte b = pixels[i];
        byte g = pixels[i + 1];
        byte r = pixels[i + 2];
        byte a = pixels[i + 3];
        edgeCount++;
        if (a < 128) transparentEdgeCount++;
        else edgeBright.Add((r, g, b));
    }

    private static int ColorDist(byte r1, byte g1, byte b1, byte r2, byte g2, byte b2)
        => Math.Abs(r1 - r2) + Math.Abs(g1 - g2) + Math.Abs(b1 - b2);

    private static void StripLightBackdropBfs(byte[] pixels, int w, int h, int stride, byte bgR, byte bgG, byte bgB)
    {
        int total = w * h;
        var visited = new bool[total];
        var isBg = new bool[total];
        var queue = new Queue<int>(2 * (w + h));

        void EnqueueIfBg(int x, int y)
        {
            int idx = y * w + x;
            if (visited[idx]) return;
            int off = idx * 4;
            byte b = pixels[off];
            byte g = pixels[off + 1];
            byte r = pixels[off + 2];
            byte a = pixels[off + 3];
            if (a < 128)
            {
                visited[idx] = true;
                isBg[idx] = true;
                queue.Enqueue(idx);
                return;
            }
            int chroma = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            int lum = (r + g + b) / 3;
            if (lum >= 170 && chroma <= 36 && ColorDist(r, g, b, bgR, bgG, bgB) <= 56)
            {
                visited[idx] = true;
                isBg[idx] = true;
                queue.Enqueue(idx);
            }
        }

        for (int x = 0; x < w; x++)
        {
            EnqueueIfBg(x, 0);
            if (h > 1) EnqueueIfBg(x, h - 1);
        }
        for (int y = 1; y < h - 1; y++)
        {
            EnqueueIfBg(0, y);
            if (w > 1) EnqueueIfBg(w - 1, y);
        }

        while (queue.Count > 0)
        {
            int idx = queue.Dequeue();
            pixels[idx * 4 + 3] = 0;

            int x = idx % w;
            int y = idx / w;
            if (x > 0) EnqueueIfBg(x - 1, y);
            if (x < w - 1) EnqueueIfBg(x + 1, y);
            if (y > 0) EnqueueIfBg(x, y - 1);
            if (y < h - 1) EnqueueIfBg(x, y + 1);
        }

        // 1-pass soft fringe reduction on pixels directly adjacent to stripped background
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                int idx = y * w + x;
                if (isBg[idx]) continue;

                bool touchesBg = isBg[idx - 1] || isBg[idx + 1] || isBg[idx - w] || isBg[idx + w];
                if (!touchesBg) continue;

                int off = idx * 4;
                byte b = pixels[off];
                byte g = pixels[off + 1];
                byte r = pixels[off + 2];
                int lum = (r + g + b) / 3;
                int dist = ColorDist(r, g, b, bgR, bgG, bgB);
                if (lum >= 160 && dist <= 96)
                {
                    double alphaScale = Math.Clamp((dist - 24) / 72.0, 0.15, 1.0);
                    pixels[off + 3] = (byte)(pixels[off + 3] * alphaScale);
                }
            }
        }
    }

    private static (string? Overview, string? History) ParseWikipediaExtract(string extract)
    {
        if (string.IsNullOrWhiteSpace(extract))
            return (null, null);

        string normalized = extract.Replace("\r\n", "\n").Trim();
        var lines = normalized.Split('\n');

        var overviewLines = new List<string>();
        var sections = new List<(string Heading, List<string> Body)>();
        string? currentHeading = null;
        List<string>? currentBody = null;

        var stopSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Note", "Bibliografia", "Voci correlate", "Collegamenti esterni", "Altri progetti",
            "References", "Notes", "Bibliography", "See also", "External links", "Further reading", "Sources"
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

            if (historySb.Length > 4200) break;
        }

        string? historyText = historySb.Length > 40 ? historySb.ToString().Trim() : null;
        if (historyText != null && historyText.Length > 4300)
            historyText = historyText.Substring(0, 4300).TrimEnd() + "…";

        return (
            string.IsNullOrWhiteSpace(overview) ? null : overview,
            historyText);
    }

    private static string? GetJsonString(JsonElement el, string propName)
    {
        if (!el.TryGetProperty(propName, out var prop) || prop.ValueKind != JsonValueKind.String)
            return null;
        string? s = prop.GetString();
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }

    // =========================================================================
    // Curated Hardware & Historical Catalog for all 32 OpenEmuWin Systems
    // =========================================================================

    private static readonly Dictionary<string, ConsoleHardwareSpec> Catalog = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nes"] = new()
        {
            SystemId = "nes",
            FullName = "Nintendo Entertainment System (NES / Famicom)",
            Manufacturer = "Nintendo",
            Generation = "3ª Generazione (8-bit)",
            ReleaseYear = "1983 (JP) / 1985 (US) / 1986 (EU)",
            DiscontinuedYear = "1995 (US/EU) / 2003 (JP)",
            UnitsSold = "~61,91 milioni",
            FormFactor = "Console da casa",
            Cpu = "Ricoh 2A03 (MOS 6502 custom) @ 1,79 MHz (NTSC) / 1,66 MHz (PAL)",
            Gpu = "Ricoh 2C02 PPU • 256×240 px • 54 colori (25 simultanei) • 64 sprite",
            Memory = "2 KB RAM lavoro + 2 KB VRAM + RAM/ROM su cartuccia (con chip Mapper)",
            Audio = "2A03 APU (2 onde quadre, 1 triangolare, 1 rumore, 1 canale DPCM)",
            Media = "Cartucce ROM (60 pin Famicom / 72 pin NES)",
            Summary = "Uscita in Giappone nel 1983 come Family Computer (Famicom) e rilanciata in Occidente come NES dopo la crisi dei videogiochi del 1983, rilanciò l'intero settore domestico definendo standard moderni come il D-pad a croce e il modello di licenze third-party.",
            NotableGames = "Super Mario Bros. 1–3, The Legend of Zelda, Metroid, Mega Man 2, Castlevania, Contra, Final Fantasy.",
            WikiTitleIt = "Nintendo Entertainment System",
            WikiTitleEn = "Nintendo Entertainment System",
            CommonsPhotoFile = "File:NES-Console-Set.png"
        },
        ["snes"] = new()
        {
            SystemId = "snes",
            FullName = "Super Nintendo Entertainment System (SNES / Super Famicom)",
            Manufacturer = "Nintendo",
            Generation = "4ª Generazione (16-bit)",
            ReleaseYear = "1990 (JP) / 1991 (US) / 1992 (EU)",
            DiscontinuedYear = "1999 (US) / 2003 (JP)",
            UnitsSold = "~49,10 milioni",
            FormFactor = "Console da casa",
            Cpu = "Ricoh 5A22 (WDC 65C816 custom) @ 3,58 MHz (+ coprocessori su cartuccia)",
            Gpu = "S-PPU1 / S-PPU2 • fino a 512×448 px • 32.768 colori • Mode 7 (rotazione/scaling)",
            Memory = "128 KB WRAM + 64 KB VRAM + 64 KB Audio RAM",
            Audio = "Sony SPC700 + S-DSP a 8 canali ADPCM 16-bit campionati @ 32 kHz",
            Media = "Cartucce ROM (spesso dotate di chip ausiliari come Super FX, SA-1, Cx4)",
            Summary = "Console 16-bit di punta Nintendo degli anni '90, celebre per la tavolozza cromatica ricchissima, gli effetti pseudo-3D Mode 7, il comparto sonoro campionato progettato da Ken Kutaragi e un catalogo leggendario.",
            NotableGames = "Super Mario World, The Legend of Zelda: A Link to the Past, Super Metroid, Chrono Trigger, Final Fantasy VI, Donkey Kong Country.",
            WikiTitleIt = "Super Nintendo Entertainment System",
            WikiTitleEn = "Super Nintendo Entertainment System",
            CommonsPhotoFile = "File:Nintendo-Super-Famicom-Set-FL.png"
        },
        ["n64"] = new()
        {
            SystemId = "n64",
            FullName = "Nintendo 64",
            Manufacturer = "Nintendo",
            Generation = "5ª Generazione (64-bit)",
            ReleaseYear = "1996 (JP/US) / 1997 (EU)",
            DiscontinuedYear = "2002",
            UnitsSold = "~32,93 milioni",
            FormFactor = "Console da casa",
            Cpu = "NEC VR4300 (MIPS R4300i 64-bit) @ 93,75 MHz",
            Gpu = "SGI Reality Coprocessor (RCP) @ 62,5 MHz • 256×224 – 640×480 px • filtro trilineare e Z-buffer",
            Memory = "4 MB Rambus RDRAM unificati (espandibili a 8 MB con Expansion Pak)",
            Audio = "16-bit ADPCM stereo gestito dal DSP del Reality Coprocessor",
            Media = "Cartucce ROM fino a 64 MB (tempi di caricamento nulli)",
            Summary = "Sviluppata in collaborazione con Silicon Graphics, portò nei salotti la grafica 3D con filtraggio delle texture, le 4 porte controller integrate e il celebre controller a tre impugnature con stick analogico e Rumble Pak.",
            NotableGames = "Super Mario 64, The Legend of Zelda: Ocarina of Time, GoldenEye 007, Mario Kart 64, Banjo-Kazooie, Star Fox 64.",
            WikiTitleIt = "Nintendo 64",
            WikiTitleEn = "Nintendo 64",
            CommonsPhotoFile = "File:N64-Console-Set.png"
        },
        ["gc"] = new()
        {
            SystemId = "gc",
            FullName = "Nintendo GameCube",
            Manufacturer = "Nintendo",
            Generation = "6ª Generazione (128-bit)",
            ReleaseYear = "2001 (JP/US) / 2002 (EU)",
            DiscontinuedYear = "2007",
            UnitsSold = "~21,74 milioni",
            FormFactor = "Console da casa",
            Cpu = "IBM PowerPC Gekko (32-bit) @ 486 MHz",
            Gpu = "ATI/ArtX Flipper @ 162 MHz • 480p progressive scan • shader hardware TEV",
            Memory = "24 MB 1T-SRAM principale + 16 MB SDRAM ARAM + 3 MB SRAM embedded",
            Audio = "DSP Macronix 16-bit @ 81 MHz (64 canali ADPCM 48 kHz + Dolby Pro Logic II)",
            Media = "Nintendo GameCube Optical Disc (mini-DVD 8 cm da 1,5 GB)",
            Summary = "Prima console Nintendo basata su supporto ottico: compatta, dotata di maniglia posteriore, 4 porte controller e hardware ATI/IBM estremamente efficiente capace di grafica a 60 fps e audio posizionale.",
            NotableGames = "Super Smash Bros. Melee, Metroid Prime, The Legend of Zelda: The Wind Waker, Super Mario Sunshine, Luigi's Mansion, Mario Kart: Double Dash!!.",
            WikiTitleIt = "Nintendo GameCube",
            WikiTitleEn = "GameCube",
            CommonsPhotoFile = "File:GameCube-Console-Set.png"
        },
        ["fds"] = new()
        {
            SystemId = "fds",
            FullName = "Family Computer Disk System (Famicom Disk System)",
            Manufacturer = "Nintendo",
            Generation = "3ª Generazione (8-bit, periferica)",
            ReleaseYear = "1986 (solo Giappone)",
            DiscontinuedYear = "1990 (giochi fino al 1992)",
            UnitsSold = "~4,44 milioni",
            FormFactor = "Unità floppy magnetica per Famicom",
            Cpu = "Famicom Ricoh 2A03 + controller RAM Adapter da 32 KB PRG / 8 KB CHR",
            Gpu = "Famicom Ricoh 2C02 PPU",
            Memory = "32 KB PRG-RAM + 8 KB CHR-RAM aggiuntive nel RAM Adapter",
            Audio = "Canale audio aggiuntivo a sintesi wavetable FM nel RAM Adapter",
            Media = "Dischetti magnetici Quick Disk riscrivibili da 112 KB (56 KB per lato)",
            Summary = "Periferica esclusiva per il mercato giapponese che aggiungeva al Famicom un lettore di floppy disk riscrivibili economici, introducendo i salvataggi su disco e permettendo la distribuzione tramite chioschi Nintendo Disk Writer.",
            NotableGames = "The Legend of Zelda (versione originale), Metroid, Kid Icarus, Super Mario Bros.: The Lost Levels, Castlevania.",
            WikiTitleIt = "Family Computer Disk System",
            WikiTitleEn = "Famicom Disk System",
            CommonsPhotoFile = "File:Nintendo-Famicom-Disk-System.png"
        },
        ["gb"] = new()
        {
            SystemId = "gb",
            FullName = "Game Boy / Game Boy Color",
            Manufacturer = "Nintendo",
            Generation = "4ª / 5ª Generazione (8-bit portatile)",
            ReleaseYear = "1989 (GB) / 1998 (GBC)",
            DiscontinuedYear = "2003",
            UnitsSold = "~118,69 milioni (GB + GBC combinati)",
            FormFactor = "Console portatile",
            Cpu = "Sharp LR35902 (ibrido Z80/8080) @ 4,19 MHz (GB) / 8,38 MHz (GBC)",
            Gpu = "Display LCD riflessivo 160×144 px • 4 toni di verde (GB) / 56 colori da 32.768 (GBC)",
            Memory = "8 KB WRAM + 8 KB VRAM (GB) / 32 KB WRAM + 16 KB VRAM (GBC)",
            Audio = "4 canali PSG stereo in cuffia (2 quadre, 1 onda programmabile, 1 rumore)",
            Media = "Cartucce ROM Game Pak (con supporto Game Link Cable per multiplayer)",
            Summary = "Ideato da Gunpei Yokoi seguendo la filosofia del \"pensiero laterale con tecnologia matura\", il Game Boy dominò il mercato portatile grazie all'autonomia record, alla robustezza e a fenomeni globali come Tetris e Pokémon.",
            NotableGames = "Tetris, Pokémon Rosso/Blu/Oro/Argento, The Legend of Zelda: Link's Awakening, Super Mario Land 2, Kirby's Dream Land.",
            WikiTitleIt = "Game Boy",
            WikiTitleEn = "Game Boy",
            CommonsPhotoFile = "File:Game-Boy-FL.png"
        },
        ["gba"] = new()
        {
            SystemId = "gba",
            FullName = "Game Boy Advance",
            Manufacturer = "Nintendo",
            Generation = "6ª Generazione (32-bit portatile)",
            ReleaseYear = "2001",
            DiscontinuedYear = "2010",
            UnitsSold = "~81,51 milioni",
            FormFactor = "Console portatile",
            Cpu = "ARM7TDMI 32-bit @ 16,78 MHz (+ Sharp LR35902 per retrocompatibilità GB/GBC)",
            Gpu = "LCD TFT 240×160 px (3:2) • 32.768 colori • rotazione/scaling hardware + 128 sprite",
            Memory = "32 KB IWRAM interna + 256 KB EWRAM esterna + 96 KB VRAM",
            Audio = "Dual 8-bit DAC Direct Sound DMA + 4 canali legacy Game Boy",
            Media = "Cartucce GBA Game Pak fino a 32 MB (retrocompatibile con GB/GBC)",
            Summary = "Portò una potenza paragonabile e superiore al SNES in formato tascabile a 32-bit, generando uno dei cataloghi portatili più apprezzati per pixel art, RPG tattici e action-adventure.",
            NotableGames = "Metroid Fusion, The Legend of Zelda: The Minish Cap, Mario Kart: Super Circuit, Golden Sun, Castlevania: Aria of Sorrow, Pokémon Smeraldo.",
            WikiTitleIt = "Game Boy Advance",
            WikiTitleEn = "Game Boy Advance",
            CommonsPhotoFile = "File:Nintendo-Game-Boy-Advance-Purple-FL.png"
        },
        ["nds"] = new()
        {
            SystemId = "nds",
            FullName = "Nintendo DS",
            Manufacturer = "Nintendo",
            Generation = "7ª Generazione (portatile)",
            ReleaseYear = "2004 (US/JP) / 2005 (EU)",
            DiscontinuedYear = "2013",
            UnitsSold = "~154,02 milioni (portatile più venduta di sempre)",
            FormFactor = "Console portatile a doppio schermo a conchiglia",
            Cpu = "ARM946E-S @ 67 MHz + ARM7TDMI @ 33 MHz",
            Gpu = "Doppio LCD 256×192 px (inferiore resistivo touchscreen) • motore 2D + 3D hardware",
            Memory = "4 MB RAM principale + 656 KB VRAM",
            Audio = "16 canali PCM/ADPCM stereo • altoparlanti stereo + microfono integrato",
            Media = "Nintendo DS Game Card (e slot GBA sui modelli DS / DS Lite) + Wi-Fi 802.11",
            Summary = "Con il design a conchiglia a due schermi, il touchscreen, il microfono e il Wi-Fi locale, ridefinì il gioco portatile aprendo l'esperienza a milioni di nuovi giocatori e diventando la console portatile più venduta della storia.",
            NotableGames = "Mario Kart DS, New Super Mario Bros., Pokémon Diamante/Perla/Nero, Castlevania: Dawn of Sorrow, Chrono Trigger DS, Professor Layton.",
            WikiTitleIt = "Nintendo DS",
            WikiTitleEn = "Nintendo DS",
            CommonsPhotoFile = "File:Nintendo-DS-Fat-Blue.png"
        },
        ["virtualboy"] = new()
        {
            SystemId = "virtualboy",
            FullName = "Virtual Boy",
            Manufacturer = "Nintendo",
            Generation = "5ª Generazione (32-bit \"3D da tavolo\")",
            ReleaseYear = "1995 (solo Giappone e Nord America)",
            DiscontinuedYear = "1996",
            UnitsSold = "~770.000",
            FormFactor = "Visore stereoscopico su treppiede da tavolo",
            Cpu = "NEC V810 RISC 32-bit @ 20 MHz",
            Gpu = "2 array lineari LED rossi + specchi oscillanti @ 50 Hz • 384×224 px per occhio",
            Memory = "128 KB WRAM + 512 KB VRAM/DRAM",
            Audio = "Generatore sonoro VSU a 6 canali (5 wavetable + 1 modulazione/rumore) stereo",
            Media = "Cartucce ROM Game Pak + controller simmetrico a doppio D-pad",
            Summary = "Esperimento visionario di Gunpei Yokoi dedicato alla stereoscopia 3D reale tramite LED rossi monocromatici su fondo nero. Nonostante il breve ciclo commerciale di appena un anno, è oggi un ricercatissimo pezzo di culto.",
            NotableGames = "Virtual Boy Wario Land, Mario's Tennis, Teleroboxer, Red Alarm, Galactic Pinball, Jack Bros.",
            WikiTitleIt = "Virtual Boy",
            WikiTitleEn = "Virtual Boy",
            CommonsPhotoFile = "File:Virtual-Boy-Set.png"
        },
        ["sg1000"] = new()
        {
            SystemId = "sg1000",
            FullName = "Sega SG-1000 / SC-3000",
            Manufacturer = "Sega",
            Generation = "3ª Generazione (8-bit)",
            ReleaseYear = "1983 (Giappone, lo stesso giorno del Famicom)",
            DiscontinuedYear = "1985",
            UnitsSold = "~2 milioni (stima)",
            FormFactor = "Console da casa",
            Cpu = "NEC 780C (clone Zilog Z80) @ 3,58 MHz",
            Gpu = "Texas Instruments TMS9918A • 256×192 px • 16 colori • 32 sprite",
            Memory = "1 KB RAM principale + 16 KB VRAM",
            Audio = "Texas Instruments SN76489 PSG (3 onde quadre + 1 rumore)",
            Media = "Cartucce ROM e Sega My Card (con Card Catcher)",
            Summary = "Prima console domestica mai prodotta da Sega, lanciata nel luglio 1983 per portare nei salotti le conversioni arcade e gettare le basi dell'architettura hardware che avrebbe poi dato vita al Master System.",
            NotableGames = "Flicky, Girl's Garden (primo gioco programmato da Yuji Naka), Congo Bongo, Zaxxon, Wonder Boy.",
            WikiTitleIt = "Sega SG-1000",
            WikiTitleEn = "SG-1000",
            CommonsPhotoFile = "File:Sega-SG-1000-Console-Set.png"
        },
        ["sms"] = new()
        {
            SystemId = "sms",
            FullName = "Sega Master System (Mark III)",
            Manufacturer = "Sega",
            Generation = "3ª Generazione (8-bit)",
            ReleaseYear = "1985 (JP) / 1986 (US) / 1987 (EU)",
            DiscontinuedYear = "1996 (EU) — ancora popolare in Brasile (Tectoy)",
            UnitsSold = "~10–13 milioni (escluso Brasile)",
            FormFactor = "Console da casa",
            Cpu = "Zilog Z80A @ 3,58 MHz",
            Gpu = "Sega VDP custom (derivato TMS9918) • 256×192 px • 32 colori da 64",
            Memory = "8 KB RAM principale + 16 KB VRAM",
            Audio = "SN76489 PSG integrato (+ chip FM Yamaha YM2413 su Mark III / versione JP)",
            Media = "Cartucce ROM e Sega Card (più occhiali 3D e pistola ottica Light Phaser)",
            Summary = "Evoluzione potenziata del Mark III, offriva colori più vividi e una risoluzione cromatica superiore rispetto al NES, riscuotendo un successo enorme in Europa, Oceania e soprattutto in Brasile.",
            NotableGames = "Alex Kidd in Miracle World, Phantasy Star, Wonder Boy III: The Dragon's Trap, Sonic the Hedgehog (8-bit), Shinobi.",
            WikiTitleIt = "Sega Master System",
            WikiTitleEn = "Master System",
            CommonsPhotoFile = "File:Sega-Master-System-Set.png"
        },
        ["gg"] = new()
        {
            SystemId = "gg",
            FullName = "Sega Game Gear",
            Manufacturer = "Sega",
            Generation = "4ª Generazione (8-bit portatile)",
            ReleaseYear = "1990 (JP) / 1991 (US/EU)",
            DiscontinuedYear = "1997",
            UnitsSold = "~10,62 milioni",
            FormFactor = "Console portatile retroilluminata a colori",
            Cpu = "Zilog Z80 @ 3,58 MHz",
            Gpu = "LCD STN retroilluminato 160×144 px • 32 colori simultanei da 4096",
            Memory = "8 KB RAM + 16 KB VRAM",
            Audio = "Texas Instruments SN76489 PSG stereo (altoparlante mono, stereo in cuffia)",
            Media = "Cartucce ROM (architettura strettamente imparentata con Master System)",
            Summary = "Risposta a colori e retroilluminata di Sega al Game Boy: pur richiedendo 6 batterie stilo per l'illuminazione dello schermo, portava l'esperienza del Master System ovunque e supportava persino un Tuner TV opzionale.",
            NotableGames = "Sonic the Hedgehog, Columns, Shinobi (GG), Defenders of Oasis, Shining Force: The Sword of Hajya.",
            WikiTitleIt = "Sega Game Gear",
            WikiTitleEn = "Game Gear",
            CommonsPhotoFile = "File:Sega-Game-Gear-WB.png"
        },
        ["genesis"] = new()
        {
            SystemId = "genesis",
            FullName = "Sega Mega Drive / Sega Genesis",
            Manufacturer = "Sega",
            Generation = "4ª Generazione (16-bit)",
            ReleaseYear = "1988 (JP) / 1989 (US) / 1990 (EU)",
            DiscontinuedYear = "1997",
            UnitsSold = "~30,75 milioni",
            FormFactor = "Console da casa",
            Cpu = "Motorola 68000 (16/32-bit) @ 7,67 MHz + Zilog Z80 @ 3,58 MHz (audio/retrocompatibilità)",
            Gpu = "Sega YM7101 VDP • 320×224 px • 64 colori da 512 • doppio scrolling parallelo",
            Memory = "64 KB 68K RAM + 64 KB VRAM + 8 KB Z80 Sound RAM",
            Audio = "Yamaha YM2612 FM (6 canali) + Texas Instruments SN76489 PSG",
            Media = "Cartucce ROM (espandibile con Sega CD e Sega 32X)",
            Summary = "Icona della generazione 16-bit e grande rivale dello SNES: grazie alla velocità della CPU Motorola 68000 (derivata dagli arcade Sega System 16) e alle mascotte come Sonic, conquistò il pubblico con uno stile veloce e aggressivo.",
            NotableGames = "Sonic the Hedgehog 1–3 & Knuckles, Streets of Rage 2, Gunstar Heroes, Shinobi III, Phantasy Star IV, Castlevania: Bloodlines.",
            WikiTitleIt = "Sega Mega Drive",
            WikiTitleEn = "Sega Genesis",
            CommonsPhotoFile = "File:Sega-Mega-Drive-EU-Mk1-wController-FL.png"
        },
        ["segacd"] = new()
        {
            SystemId = "segacd",
            FullName = "Sega CD / Mega-CD",
            Manufacturer = "Sega",
            Generation = "4ª Generazione (espansione CD-ROM 16-bit)",
            ReleaseYear = "1991 (JP) / 1992 (US) / 1993 (EU)",
            DiscontinuedYear = "1996",
            UnitsSold = "~2,24 milioni",
            FormFactor = "Espansione CD-ROM per Mega Drive / Genesis",
            Cpu = "Motorola 68000 aggiuntivo @ 12,5 MHz (in parallelo al 68000 del Mega Drive)",
            Gpu = "ASIC grafico dedicato con scaling e rotazione sprite/sfondi in hardware",
            Memory = "512 KB Program RAM + 256 KB Word RAM + 128 KB CD Cache",
            Audio = "Ricoh RF5C164 PCM (8 canali campionati) + tracce audio Red Book da CD",
            Media = "CD-ROM da 500–650 MB (giochi FMV, colonne sonore orchestrali/rock e RPG ampi)",
            Summary = "Add-on che dotava il Mega Drive di lettore CD-ROM, una seconda CPU Motorola più veloce, audio PCM/CD di qualità da studio e scaling hardware in stile Mode 7, inaugurando l'era multimediale su console.",
            NotableGames = "Sonic CD, Lunar: The Silver Star, Lunar: Eternal Blue, Snatcher, Popful Mail, Shining Force CD.",
            WikiTitleIt = "Sega Mega CD",
            WikiTitleEn = "Sega CD",
            CommonsPhotoFile = "File:Sega-CD-Model2-Set.png"
        },
        ["sega32x"] = new()
        {
            SystemId = "sega32x",
            FullName = "Sega 32X",
            Manufacturer = "Sega",
            Generation = "4ª/5ª Generazione (espansione 32-bit)",
            ReleaseYear = "1994 (US/JP) / 1995 (EU)",
            DiscontinuedYear = "1996",
            UnitsSold = "~665.000",
            FormFactor = "Espansione a cartuccia 32-bit per Mega Drive",
            Cpu = "Doppio Hitachi SH-2 RISC 32-bit @ 23 MHz",
            Gpu = "32X VDP framebuffer @ 32.768 colori in overlay sul VDP del Mega Drive",
            Memory = "256 KB SDRAM + 2 × 128 KB framebuffer VRAM",
            Audio = "PWM stereo a 10-bit gestito dagli SH-2 (sommato all'audio YM2612/PSG)",
            Media = "Cartucce 32X (e rarissimi titoli ibridi Sega CD 32X)",
            Summary = "Progettata come ponte economico a 32-bit prima dell'uscita del Saturn, sfruttava gli stessi due processori SH-2 della futura console offrendo brillanti conversioni arcade come Virtua Racing e Space Harrier.",
            NotableGames = "Knuckles' Chaotix, Virtua Racing Deluxe, Star Wars Arcade, Kolibri, Doom (32X), Tempo.",
            WikiTitleIt = "Sega 32X",
            WikiTitleEn = "32X",
            CommonsPhotoFile = "File:Sega-Genesis-Model2-32X.png"
        },
        ["saturn"] = new()
        {
            SystemId = "saturn",
            FullName = "Sega Saturn",
            Manufacturer = "Sega",
            Generation = "5ª Generazione (32-bit)",
            ReleaseYear = "1994 (JP) / 1995 (US/EU)",
            DiscontinuedYear = "1998 (US/EU) / 2000 (JP)",
            UnitsSold = "~9,26 milioni",
            FormFactor = "Console da casa",
            Cpu = "Doppio Hitachi SH-2 32-bit @ 28,6 MHz + coprocessore SCU DSP",
            Gpu = "VDP1 (poligoni quadrilateri e sprite) + VDP2 (sfondi 2D e rotazioni) • fino a 704×480 px",
            Memory = "2 MB Work RAM + 1,54 MB VRAM + 512 KB Audio RAM + 512 KB CD Buffer",
            Audio = "Motorola 68EC000 @ 11,3 MHz + Yamaha FH1 SCSP DSP (32 canali FM/PCM)",
            Media = "CD-ROM (+ porta cartucce per RAM 1MB/4MB, salvataggi o modem)",
            Summary = "Macchina dall'architettura multi-processore complessa ma potentissima nel 2D e nelle conversioni arcade da scheda ST-V/Model 2: amata dai giocatori giapponesi e da tutti gli appassionati di picchiaduro, shoot 'em up e RPG.",
            NotableGames = "Nights into Dreams..., Panzer Dragoon Saga, Sega Rally Championship, Virtua Fighter 2, Radiant Silvergun, Guardian Heroes.",
            WikiTitleIt = "Sega Saturn",
            WikiTitleEn = "Sega Saturn",
            CommonsPhotoFile = "File:Sega-Saturn-Console-Set-Mk2.png"
        },
        ["psx"] = new()
        {
            SystemId = "psx",
            FullName = "Sony PlayStation (PS1)",
            Manufacturer = "Sony Computer Entertainment",
            Generation = "5ª Generazione (32-bit)",
            ReleaseYear = "1994 (JP) / 1995 (US/EU)",
            DiscontinuedYear = "2006",
            UnitsSold = "~102,49 milioni (prima console a superare 100 milioni)",
            FormFactor = "Console da casa",
            Cpu = "LSI Logic R3000A (MIPS 32-bit) @ 33,87 MHz + Geometry Transformation Engine (GTE)",
            Gpu = "Sony GPU • 256×224 – 640×480 px • 16,7 milioni di colori • fino a 360.000 poligoni/s",
            Memory = "2 MB RAM principale + 1 MB VRAM + 512 KB Audio RAM",
            Audio = "24 canali ADPCM 16-bit @ 44,1 kHz + lettore CD audio Red Book",
            Media = "CD-ROM nero Sony (650 MB) + Memory Card rimovibili",
            Summary = "Nata dopo l'accordo interrotto con Nintendo per il Super NES CD-ROM, la prima PlayStation di Ken Kutaragi portò il videogioco al grande pubblico adulto con il formato CD economico, la grafica 3D e il controller DualShock.",
            NotableGames = "Final Fantasy VII, Metal Gear Solid, Gran Turismo, Resident Evil 2, Castlevania: Symphony of the Night, Crash Bandicoot, Tekken 3.",
            WikiTitleIt = "PlayStation (console)",
            WikiTitleEn = "PlayStation (console)",
            CommonsPhotoFile = "File:PSX-Console-wController.png"
        },
        ["psp"] = new()
        {
            SystemId = "psp",
            FullName = "PlayStation Portable (PSP)",
            Manufacturer = "Sony Computer Entertainment",
            Generation = "7ª Generazione (portatile 3D)",
            ReleaseYear = "2004 (JP) / 2005 (US/EU)",
            DiscontinuedYear = "2014",
            UnitsSold = "~80–82 milioni",
            FormFactor = "Console portatile multimediale widescreen",
            Cpu = "Dual MIPS R4000 (Allegrex + Media Engine) 32-bit fino a 333 MHz",
            Gpu = "GPU custom @ 166 MHz • LCD widescreen TFT 480×272 px (16:9) • 16,7M colori",
            Memory = "32 MB RAM (PSP-1000) / 64 MB RAM (PSP-2000/3000/Go) + 2 MB eDRAM",
            Audio = "Sintetizzatore Virtual Mobile Engine + decodifica hardware ATRAC3+/MP3/AAC",
            Media = "Universal Media Disc (UMD da 1,8 GB), Memory Stick Pro Duo, Wi-Fi 802.11b",
            Summary = "Prima incursione portatile di Sony, concepita come un \"Walkman del XXI secolo\": portava esperienze 3D vicine alla PlayStation 2 su uno splendido schermo widescreen insieme a musica, film UMD e multiplayer wireless ad-hoc.",
            NotableGames = "God of War: Chains of Olympus, Crisis Core: Final Fantasy VII, Monster Hunter Freedom Unite, Persona 3 Portable, Lumines, Daxter.",
            WikiTitleIt = "PlayStation Portable",
            WikiTitleEn = "PlayStation Portable",
            CommonsPhotoFile = "File:PSP-1000.png"
        },
        ["atari2600"] = new()
        {
            SystemId = "atari2600",
            FullName = "Atari 2600 (Video Computer System)",
            Manufacturer = "Atari",
            Generation = "2ª Generazione (8-bit)",
            ReleaseYear = "1977 (US) / 1978 (EU)",
            DiscontinuedYear = "1992",
            UnitsSold = "~30 milioni",
            FormFactor = "Console da casa",
            Cpu = "MOS Technology 6507 (variante 6502) @ 1,19 MHz",
            Gpu = "Atari TIA (Television Interface Adaptor) • senza framebuffer: disegno riga per riga",
            Memory = "128 byte RAM nel chip RIOT (niente VRAM)",
            Audio = "TIA a 2 canali mono (4-bit polinomiale/tono)",
            Media = "Cartucce ROM da 2 KB a 32 KB (controllo con joystick CX40, paddle, driving)",
            Summary = "La console che rese popolari le cartucce intercambiabili nei salotti di tutto il mondo. I programmatori dovevano sincronizzare il codice al pennello elettronico della TV con soli 128 byte di RAM, dando origine al gioco domestico moderno.",
            NotableGames = "Pitfall!, Space Invaders, Pac-Man, River Raid, Adventure, Yars' Revenge, Missile Command.",
            WikiTitleIt = "Atari 2600",
            WikiTitleEn = "Atari 2600",
            CommonsPhotoFile = "File:Atari-2600-Wood-4Sw-Set.png"
        },
        ["atari5200"] = new()
        {
            SystemId = "atari5200",
            FullName = "Atari 5200 SuperSystem",
            Manufacturer = "Atari",
            Generation = "2ª Generazione (8-bit)",
            ReleaseYear = "1982 (Nord America)",
            DiscontinuedYear = "1984",
            UnitsSold = "~1 milione",
            FormFactor = "Console da casa",
            Cpu = "Custom MOS 6502C @ 1,79 MHz",
            Gpu = "ANTIC + GTIA (architettura Atari 8-bit) • fino a 320×192 px • 256 colori",
            Memory = "16 KB DRAM",
            Audio = "Atari POKEY (4 canali indipendenti da 8-bit)",
            Media = "Cartucce ROM + 4 porte joystick analogici con tastierino numerico",
            Summary = "Basata sull'apprezzata architettura degli home computer Atari 400/800, offriva grafica e audio eccellenti per il 1982, pur venendo frenata dai fragili controller analogici non autocentranti e dall'assenza di retrocompatibilità con il 2600.",
            NotableGames = "Star Raiders, Centipede, Robotron: 2084, Ballblazer, Rescue on Fractalus!, Ms. Pac-Man.",
            WikiTitleIt = "Atari 5200",
            WikiTitleEn = "Atari 5200",
            CommonsPhotoFile = "File:Atari-5200-Console-Set.png"
        },
        ["atari7800"] = new()
        {
            SystemId = "atari7800",
            FullName = "Atari 7800 ProSystem",
            Manufacturer = "Atari",
            Generation = "3ª Generazione (8-bit)",
            ReleaseYear = "1986 (US) / 1989 (EU)",
            DiscontinuedYear = "1992",
            UnitsSold = "~3,77 milioni",
            FormFactor = "Console da casa",
            Cpu = "Atari SALLY 6502 @ 1,79 MHz (1,19 MHz in modalità Atari 2600)",
            Gpu = "MARIA GCC1702B • fino a 320×240 px • oltre 100 sprite su schermo con DMA",
            Memory = "4 KB RAM (espandibili tramite chip su cartuccia)",
            Audio = "TIA a 2 canali (o POKEY aggiuntivo integrato nella cartuccia)",
            Media = "Cartucce 7800 e piena retrocompatibilità hardware con cartucce Atari 2600",
            Summary = "Progettata da General Computer Corporation per competere con NES e Master System, poteva gestire un numero altissimo di sprite simultanei grazie al chip MARIA ed era interamente retrocompatibile con il catalogo Atari 2600.",
            NotableGames = "Food Fight, Xevious, Joust, Robotron: 2084, Ballblazer, Ninja Golf, Alien Brigade.",
            WikiTitleIt = "Atari 7800",
            WikiTitleEn = "Atari 7800",
            CommonsPhotoFile = "File:Atari-7800-Console-Set.png"
        },
        ["lynx"] = new()
        {
            SystemId = "lynx",
            FullName = "Atari Lynx",
            Manufacturer = "Atari (progetto Epyx)",
            Generation = "4ª Generazione (16-bit portatile)",
            ReleaseYear = "1989 (US) / 1990 (EU/JP)",
            DiscontinuedYear = "1995",
            UnitsSold = "~2–3 milioni",
            FormFactor = "Console portatile ambidestra a colori",
            Cpu = "Mikey (MOS 65SC02 custom 8-bit) @ 4 MHz + coprocessore blitter Suzy 16-bit @ 16 MHz",
            Gpu = "LCD retroilluminato a colori 160×102 px • 16 colori da 4096 • zoom/distorsione sprite hardware",
            Memory = "64 KB DRAM",
            Audio = "4 canali audio 8-bit + campionatore PCM (stereo su Lynx II)",
            Media = "Cartucce ROM Lynx + link ComLynx fino a 17 giocatori in rete!",
            Summary = "Prima console portatile con schermo LCD a colori retroilluminato della storia! Progettata dai creatori dell'Amiga presso Epyx, offriva scaling hardware degli sprite, tasti reversibili per mancini e multiplayer fino a 17 console collegate.",
            NotableGames = "California Games, Blue Lightning, Chip's Challenge, Rygar, Todd's Adventures in Slime World, Klax.",
            WikiTitleIt = "Atari Lynx",
            WikiTitleEn = "Atari Lynx",
            CommonsPhotoFile = "File:Atari-Lynx-I-Handheld.png"
        },
        ["intellivision"] = new()
        {
            SystemId = "intellivision",
            FullName = "Mattel Intellivision",
            Manufacturer = "Mattel Electronics",
            Generation = "2ª Generazione (16-bit)",
            ReleaseYear = "1979 (test) / 1980 (US) / 1982 (EU)",
            DiscontinuedYear = "1990",
            UnitsSold = "~3 milioni",
            FormFactor = "Console da casa",
            Cpu = "General Instrument CP1610 (16-bit) @ 894,886 kHz",
            Gpu = "GI STIC (Standard Television Interface Chip) • 159×96 px • 16 colori",
            Memory = "1.456 byte RAM totale (Scratchpad + System RAM)",
            Audio = "General Instrument AY-3-8914 (3 canali PSG) (+ modulo vocale Intellivoice)",
            Media = "Cartucce ROM + controller a disco direzionale a 16 direzioni e tastierino con overlay",
            Summary = "Prima console domestica con CPU a 16-bit e grande rivale dell'Atari 2600: si distingueva per simulazioni sportive realistiche, titoli strategici complessi, i caratteristici controller con schedine overlay e il sintetizzatore vocale Intellivoice.",
            NotableGames = "Astrosmash, Utopia, Night Stalker, Tron: Deadly Discs, Baseball, B-17 Bomber, BurgerTime.",
            WikiTitleIt = "Intellivision",
            WikiTitleEn = "Intellivision",
            CommonsPhotoFile = "File:Intellivision-Console-Set.png"
        },
        ["colecovision"] = new()
        {
            SystemId = "colecovision",
            FullName = "ColecoVision",
            Manufacturer = "Coleco",
            Generation = "2ª Generazione (8-bit)",
            ReleaseYear = "1982",
            DiscontinuedYear = "1985",
            UnitsSold = "~2 milioni",
            FormFactor = "Console da casa",
            Cpu = "Zilog Z80A @ 3,58 MHz",
            Gpu = "Texas Instruments TMS9928A • 256×192 px • 16 colori • 32 sprite",
            Memory = "1 KB Work RAM + 16 KB VRAM",
            Audio = "Texas Instruments SN76489A (3 onde quadre + 1 rumore)",
            Media = "Cartucce ROM (+ Expansion Module #1 per Atari 2600 e volante Turbo)",
            Summary = "Lanciata nel 1982 con il porting fedele di Donkey Kong in bundle, stupì il pubblico offrendo conversioni da sala giochi di qualità nettamente superiore alla concorrenza di seconda generazione.",
            NotableGames = "Donkey Kong, Zaxxon, Lady Bug, Venture, Montezuma's Revenge, Smurf: Rescue in Gargamel's Castle.",
            WikiTitleIt = "ColecoVision",
            WikiTitleEn = "ColecoVision",
            CommonsPhotoFile = "File:ColecoVision-wController-L.png"
        },
        ["vectrex"] = new()
        {
            SystemId = "vectrex",
            FullName = "Vectrex",
            Manufacturer = "General Consumer Electronics (GCE) / Milton Bradley",
            Generation = "2ª Generazione (8-bit vettoriale)",
            ReleaseYear = "1982 (US) / 1983 (EU/JP)",
            DiscontinuedYear = "1984",
            UnitsSold = "Stima ~100.000–250.000",
            FormFactor = "Console verticale compatta con monitor CRT integrato",
            Cpu = "Motorola MC68A09 @ 1,5 MHz",
            Gpu = "Monitor CRT monocromatico verticale 9\" a deflessione vettoriale X-Y (senza pixel)",
            Memory = "1 KB SRAM (+ 8 KB BIOS ROM con Mine Storm integrato)",
            Audio = "General Instrument AY-3-8912 (3 canali PSG) + amplificatore analogico",
            Media = "Cartucce ROM + mascherine colorate trasparenti (Overlay) applicabili sullo schermo",
            Summary = "L'unica console domestica della storia dotata di schermo CRT vettoriale X-Y integrato: nessuna griglia di pixel, ma fasci di elettroni purissimi che disegnano linee nitidissime a qualsiasi risoluzione, colorate tramite mascherine fisiche.",
            NotableGames = "Mine Storm (integrato), Scramble, Berzerk, Armor Attack, Spike, Star Trek, Protector.",
            WikiTitleIt = "Vectrex",
            WikiTitleEn = "Vectrex",
            CommonsPhotoFile = "File:Vectrex-Console-Set.png"
        },
        ["odyssey2"] = new()
        {
            SystemId = "odyssey2",
            FullName = "Magnavox Odyssey² / Philips Videopac G7000",
            Manufacturer = "Magnavox / Philips",
            Generation = "2ª Generazione (8-bit)",
            ReleaseYear = "1978 (EU) / 1979 (US)",
            DiscontinuedYear = "1984",
            UnitsSold = "~2 milioni",
            FormFactor = "Console ibrida con tastiera a membrana integrata",
            Cpu = "Intel 8048 (architettura MCS-48 8-bit) @ 1,79 MHz",
            Gpu = "Intel 8244 (NTSC) / 8245 (PAL) VDC • 160×200 px",
            Memory = "64 byte RAM interna CPU + 128 byte RAM esterna (+ 1 KB ROM BIOS)",
            Audio = "Generatore a registro di scorrimento 24-bit + modulo sintetizzatore The Voice!",
            Media = "Cartucce Videopac (spesso dotate di maniglia) + tastiera completa QWERTY",
            Summary = "Successore a microprocessore dello storico Odyssey del 1972: integrava una tastiera alfanumerica completa per giochi didattici, strategici e programmazione Basic, ottenendo grandissimo successo in Europa come Philips Videopac.",
            NotableGames = "K.C. Munchkin!, K.C.'s Krazy Chase!, Pick Axe Pete!, Quest for the Rings, Attack of the Timelord!.",
            WikiTitleIt = "Magnavox Odyssey²",
            WikiTitleEn = "Magnavox Odyssey 2",
            CommonsPhotoFile = "File:Magnavox-Odyssey-2-Console-Set.png"
        },
        ["pce"] = new()
        {
            SystemId = "pce",
            FullName = "PC Engine / TurboGrafx-16",
            Manufacturer = "NEC Home Electronics & Hudson Soft",
            Generation = "4ª Generazione (8-bit CPU / 16-bit GPU)",
            ReleaseYear = "1987 (JP) / 1989 (US)",
            DiscontinuedYear = "1994",
            UnitsSold = "~10 milioni (inclusi modelli derivati)",
            FormFactor = "Console compatta (tra le più piccole mai realizzate)",
            Cpu = "Hudson Soft HuC6280 (65C02 potenziato 8-bit) @ 7,16 MHz",
            Gpu = "Hudson HuC6270 VDC + HuC6260 VCE 16-bit • fino a 512×240 px • 482 colori da 512",
            Memory = "8 KB Work RAM + 64 KB Video RAM",
            Audio = "6 canali wavetable programmabili stereo (HuC6280)",
            Media = "HuCard (sottili schede grandi quanto una carta di credito)",
            Summary = "Progettata da Hudson Soft per NEC, fu la prima console dell'era 16-bit a battere il Famicom nelle classifiche giapponesi per diversi mesi, distinguendosi per le minuscole cartucce HuCard e per leggendari shoot 'em up arcade-perfect.",
            NotableGames = "Bonk's Adventure, PC Kid, R-Type, Blazing Lazers, Military Madness, Neutopia, Splatterhouse.",
            WikiTitleIt = "PC Engine",
            WikiTitleEn = "TurboGrafx-16",
            CommonsPhotoFile = "File:PC-Engine-Console-Set.png"
        },
        ["pcecd"] = new()
        {
            SystemId = "pcecd",
            FullName = "PC Engine CD-ROM² / TurboGrafx-CD",
            Manufacturer = "NEC Home Electronics & Hudson Soft",
            Generation = "4ª Generazione (primo sistema CD-ROM della storia)",
            ReleaseYear = "1988 (JP) / 1989 (US)",
            DiscontinuedYear = "1994",
            UnitsSold = "Primo lettore CD-ROM su console (parte dei ~10M ecosistemi PCE)",
            FormFactor = "Add-on CD-ROM² / Console integrate PC Engine Duo",
            Cpu = "HuC6280 @ 7,16 MHz",
            Gpu = "HuC6270 + HuC6260 (+ 2x VDC su SuperGrafx / Arcade Card RAM)",
            Memory = "64 KB CD-RAM (256 KB Super System Card, 2 MB con Arcade Card)",
            Audio = "6 canali wavetable + Oki ADPCM + audio CD Red Book stereo",
            Media = "CD-ROM² e Super CD-ROM² da 650 MB",
            Summary = "Nel dicembre 1988 divenne la prima console al mondo a utilizzare il formato CD-ROM, inaugurando dialoghi doppiati, filmati animati, colonne sonore orchestrali e capolavori come Castlevania: Rondo of Blood.",
            NotableGames = "Castlevania: Rondo of Blood (Dracula X), Ys Book I & II, Lords of Thunder, Gate of Thunder, Snatcher, Tengai Makyou II.",
            WikiTitleIt = "PC Engine",
            WikiTitleEn = "TurboGrafx-16",
            CommonsPhotoFile = "File:PC-Engine-Duo-Console-Set.png"
        },
        ["pcfx"] = new()
        {
            SystemId = "pcfx",
            FullName = "NEC PC-FX",
            Manufacturer = "NEC Home Electronics & Hudson Soft",
            Generation = "5ª Generazione (32-bit, orientata al 2D & FMV)",
            ReleaseYear = "1994 (solo Giappone)",
            DiscontinuedYear = "1998",
            UnitsSold = "~400.000",
            FormFactor = "Console verticale simile a un mini-tower PC",
            Cpu = "NEC V810 RISC 32-bit @ 21,5 MHz",
            Gpu = "HuC6271/6272/6261 • nessuna GPU 3D poligonale, ma decompressione Motion JPEG a 30 fps full-color",
            Memory = "2 MB RAM principale + 1 MB Shared + 1,25 MB VRAM",
            Audio = "Audio HuC6230 SoundBox (wavetable + doppio ADPCM) + CD Audio",
            Media = "CD-ROM + controller a 6 tasti + schede espansione FX-BMP",
            Summary = "Costruita con un insolito design a tower verticale, scelse di rinunciare al 3D poligonale per puntare interamente su animazioni stile anime a tutto schermo ad alta qualità (Motion JPEG) e giochi d'avventura giapponesi.",
            NotableGames = "Team Innocent, Zeroigar (Tyoushin Heiki Zeroigar), Kishin Douji Zenki FX, Der Langrisser FX, Battle Heat.",
            WikiTitleIt = "PC-FX",
            WikiTitleEn = "PC-FX",
            CommonsPhotoFile = "File:PC-FX-Console-Set.png"
        },
        ["ngp"] = new()
        {
            SystemId = "ngp",
            FullName = "Neo Geo Pocket / Neo Geo Pocket Color",
            Manufacturer = "SNK",
            Generation = "5ª/6ª Generazione (16-bit portatile)",
            ReleaseYear = "1998 (NGP monocromatico) / 1999 (NGPC)",
            DiscontinuedYear = "2001",
            UnitsSold = "~2 milioni",
            FormFactor = "Console portatile",
            Cpu = "Toshiba TLCS-900H 16-bit @ 6,144 MHz + Z80 @ 3,072 MHz (audio)",
            Gpu = "LCD riflessivo TFT 160×152 px • 146 colori da 4096 (NGPC)",
            Memory = "12 KB RAM principal + 4 KB Z80 RAM + 16 KB ROM BIOS",
            Audio = "Texas Instruments T6W28 PSG stereo (compatibile SN76489) + 2 DAC 8-bit",
            Media = "Cartucce ROM + leggendario microswitch joystick a 8 direzioni con click meccanico",
            Summary = "Celeberrima per il fantastico microstick meccanico cliccabile a 8 vie — considerato tra i migliori comandi direzionali mai montati su una portatile — e per le deliziose riduzioni chibi dei picchiaduro arcade SNK.",
            NotableGames = "SNK vs. Capcom: The Match of the Millennium, Metal Slug: 1st & 2nd Mission, Sonic The Hedgehog Pocket Adventure, King of Fighters R-2.",
            WikiTitleIt = "Neo Geo Pocket",
            WikiTitleEn = "Neo Geo Pocket Color",
            CommonsPhotoFile = "File:Neo-Geo-Pocket-Color-Blue-Left.png"
        },
        ["wonderswan"] = new()
        {
            SystemId = "wonderswan",
            FullName = "WonderSwan / WonderSwan Color / SwanCrystal",
            Manufacturer = "Bandai (progetto Gunpei Yokoi / Koto)",
            Generation = "5ª/6ª Generazione (16-bit portatile)",
            ReleaseYear = "1999 (WS) / 2000 (WSC) — solo Giappone",
            DiscontinuedYear = "2003",
            UnitsSold = "~3,5 milioni complessivi",
            FormFactor = "Portatile reversibile (orientamento orizzontale e verticale Tate)",
            Cpu = "NEC V30MZ 16-bit (compatibile x86 / 80186) @ 3,072 MHz",
            Gpu = "LCD TFT/FSTN 224×144 px • 8 toni di grigio (WS) / 241 colori da 4096 (WSC/Crystal)",
            Memory = "16 KB (WS) / 64 KB (WSC/Crystal) WRAM condivisa",
            Audio = "4 canali audio PCM a 4-bit + speaker mono / adattatore cuffie stereo",
            Media = "Cartucce ROM alimentate da una singola batteria AA (fino a 40 ore!)",
            Summary = "L'ultima console progettata dal leggendario creatore del Game Boy Gunpei Yokoi prima della sua scomparsa: leggerissima, dotata di doppio set di pulsanti per giocare sia in orizzontale che in verticale e capace di 30–40 ore con una sola pila AA.",
            NotableGames = "Final Fantasy I, II & IV, Gunpey, Judgement Silversword, Klonoa: Moonlight Museum, Digimon, Rockman & Forte.",
            WikiTitleIt = "WonderSwan",
            WikiTitleEn = "WonderSwan",
            CommonsPhotoFile = "File:WonderSwan-Color-Blue-Left.png"
        },
        ["arcade"] = new()
        {
            SystemId = "arcade",
            FullName = "Sistemi Arcade (MAME / FinalBurn Neo / Neo Geo)",
            Manufacturer = "Atari, Namco, Capcom, SNK, Sega, Konami, Taito, Midway…",
            Generation = "Età d'oro Arcade fino agli anni 2000",
            ReleaseYear = "1971 – oggi",
            DiscontinuedYear = "In attività (sale giochi / home arcade)",
            UnitsSold = "Milioni di cabinati in tutto il mondo",
            FormFactor = "Cabinato da sala giochi (CRT orizzontale/verticale/vettoriale)",
            Cpu = "Hardware dedicati su scheda JAMMA (Z80, Motorola 68000, MIPS, Hitachi SH-2…)",
            Gpu = "Schede video arcade custom 2D/3D (CPS-1/2/3, Neo Geo MVS, System 16, Atari Vector…)",
            Memory = "Variabile per scheda arcade (RAM statica veloce + ROM set dedicati)",
            Audio = "FM Yamaha YM2151/YM2610, Oki ADPCM, QSound, Namco WSG, sintesi discreta",
            Media = "Schede PCB multi-ROM ZIP/7z preservate da MAME e FinalBurn Neo (+ BIOS arcade)",
            Summary = "Le macchine originali da sala giochi hanno guidato per decenni la frontiera tecnologica dei videogiochi grazie a hardware dedicati senza compromessi, cabinati CRT PVM ad alta luminosità e controlli specializzati (joystick arcade, trackball, spinner, lightgun).",
            NotableGames = "Pac-Man, Ghosts'n Goblins, Street Fighter II, Metal Slug, Out Run, Asteroids, Tempest, DoDonPachi.",
            WikiTitleIt = "Videogioco arcade",
            WikiTitleEn = "Arcade video game",
            CommonsPhotoFile = "File:Donkey_Kong_arcade_at_the_QuakeCon_2005.png"
        },
        ["dos"] = new()
        {
            SystemId = "dos",
            FullName = "MS-DOS / IBM PC Compatibile",
            Manufacturer = "IBM / Microsoft",
            Generation = "Era Home & Retro PC (x86 16/32-bit)",
            ReleaseYear = "1981 – anni '90",
            DiscontinuedYear = "2000 (Windows ME / DOS 8.0)",
            UnitsSold = "Decine di milioni di PC compatibili",
            FormFactor = "Desktop PC / Tower + Monitor CRT VGA/SVGA + Tastiera & Mouse",
            Cpu = "Intel 8086 / 286 / 386 / 486 / Pentium (emulati dinamicamente da DOSBox Pure)",
            Gpu = "CGA, EGA, VGA, SVGA (320×200 fino a 640×480+)",
            Memory = "640 KB Base + EMS/XMS fino a 64 MB",
            Audio = "PC Speaker, AdLib, Sound Blaster 16, Roland MT-32 / General MIDI",
            Media = "Archivi .zip auto-avviabili (DOSBox Pure), .dosz, .exe, .bat",
            Summary = "La piattaforma PC che ha definito i generi FPS, strategici in tempo reale, simulatori e avventure grafiche tra gli anni '80 e '90. Con DOSBox Pure basta importare lo .zip del gioco senza creare file di configurazione manuali.",
            NotableGames = "DOOM, Prince of Persia, Dune II, Tie Fighter, Monkey Island, Civilization, Jazz Jackrabbit, Quake.",
            WikiTitleIt = "MS-DOS",
            WikiTitleEn = "MS-DOS",
            CommonsPhotoFile = "File:IBM_PC_5150.jpg"
        },
        ["amiga"] = new()
        {
            SystemId = "amiga",
            FullName = "Commodore Amiga (500 / 1200 / CD32)",
            Manufacturer = "Commodore International",
            Generation = "Home Computer 16/32-bit",
            ReleaseYear = "1985 (A1000) / 1987 (A500) / 1992 (A1200)",
            DiscontinuedYear = "1996",
            UnitsSold = "~4,8 milioni",
            FormFactor = "Computer all-in-one con tastiera integrata e lettore floppy da 3,5\"",
            Cpu = "Motorola 68000 @ 7,09 MHz (A500) / Motorola 68EC020 @ 14,18 MHz (A1200)",
            Gpu = "Chipset OCS/ECS/AGA (Agnus, Denise, Paula) • fino a 4096 colori HAM / 256k su AGA",
            Memory = "512 KB – 2 MB Chip RAM (+ Fast RAM espandibile)",
            Audio = "Chip Paula: 4 canali PCM hardware stereo a 8-bit DMA",
            Media = "Pacchetti WHDLoad (.lha), Floppy (.adf, .ipf, .m3u), Hardfile (.hdf) — opzionale Kickstart in BIOS/",
            Summary = "Uno dei computer più innovativi della storia: multitasking preemptive, grafica personalizzata con blitter/copper e audio digitale stereo a 4 canali quando i PC avevano ancora il solo beep. Per compatibilità massima puoi inserire kick34005.A500 e kick40068.A1200 nella cartella BIOS.",
            NotableGames = "Shadow of the Beast, Turrican II, Sensible World of Soccer, Cannon Fodder, Lemmings, Speedball 2, Pinball Dreams.",
            WikiTitleIt = "Amiga",
            WikiTitleEn = "Amiga",
            CommonsPhotoFile = "File:Amiga500_system.jpg"
        },
        ["c64"] = new()
        {
            SystemId = "c64",
            FullName = "Commodore 64 (C64)",
            Manufacturer = "Commodore International",
            Generation = "Home Computer 8-bit",
            ReleaseYear = "1982",
            DiscontinuedYear = "1994",
            UnitsSold = "~12,5 – 17 milioni (record assoluto singolo modello)",
            FormFactor = "Computer compatto a tastiera integrata (Breadbin / C64C)",
            Cpu = "MOS Technology 6510 (8-bit) @ 0,985 MHz (PAL) / 1,023 MHz (NTSC)",
            Gpu = "MOS VIC-II • 320×200 px • 16 colori fissi • 8 sprite hardware",
            Memory = "64 KB RAM + 20 KB ROM",
            Audio = "MOS 6581/8580 SID — leggendario sintetizzatore a 3 voci con filtri analogici",
            Media = "Immagini disco (.d64, .g64, .m3u), cassette (.t64, .tap), cartucce (.crt), eseguibili (.prg)",
            Summary = "L'home computer più venduto di tutti i tempi: portò la grafica con sprite hardware e il suono inconfondibile del chip SID nelle case di milioni di appassionati, alimentando una scena di sviluppo e demoscene leggendaria.",
            NotableGames = "The Last Ninja, Turrican, International Karate+, Impossible Mission, Paradroid, Maniac Mansion, Gianna Sisters.",
            WikiTitleIt = "Commodore 64",
            WikiTitleEn = "Commodore 64",
            CommonsPhotoFile = "File:Commodore-64-Computer-FL.jpg"
        },
        ["scummvm"] = new()
        {
            SystemId = "scummvm",
            FullName = "ScummVM (Avventure Grafiche)",
            Manufacturer = "ScummVM Team (LucasArts, Sierra, Revolution…)",
            Generation = "Engine Multipiattaforma Punta-e-Clicca",
            ReleaseYear = "2001 – oggi",
            DiscontinuedYear = "In sviluppo attivo",
            UnitsSold = "Decine di classici PC/Amiga/Mac supportati",
            FormFactor = "Macchina virtuale per avventure grafiche con mouse e tastiera",
            Cpu = "Interprete nativo ad alte prestazioni degli script originali (SCUMM, AGI, SCI, Broken Sword…)",
            Gpu = "320×200 fino a 640×480 con supporto scaling nitido e filtri",
            Memory = "Gestita dinamicamente dal core",
            Audio = "Audio digitale, MIDI / Roland MT-32 / AdLib / parlato originale",
            Media = "File .scummvm puntati alla cartella del gioco originale",
            Summary = "Esegue in modo nativo e impeccabile i grandi classici dell'avventura grafica anni '80 e '90 (LucasArts, Sierra, Revolution Software, Westwood) con controllo diretto via mouse e tastiera.",
            NotableGames = "The Secret of Monkey Island, Day of the Tentacle, Indiana Jones and the Fate of Atlantis, Broken Sword, Sam & Max, Gabriel Knight.",
            WikiTitleIt = "ScummVM",
            WikiTitleEn = "ScummVM",
            CommonsPhotoFile = "File:ScummVM_logo.png"
        },
        ["msx"] = new()
        {
            SystemId = "msx",
            FullName = "MSX / MSX2",
            Manufacturer = "Microsoft & ASCII Corporation (Sony, Philips, Panasonic…)",
            Generation = "Home Computer 8-bit Standard",
            ReleaseYear = "1983 (MSX1) / 1985 (MSX2)",
            DiscontinuedYear = "1993",
            UnitsSold = "~9 milioni (Giappone, Europa, Brasile)",
            FormFactor = "Computer compatto con tastiera integrata e doppio slot cartuccia",
            Cpu = "Zilog Z80A @ 3.58 MHz",
            Gpu = "Texas Instruments TMS9918A (MSX1) / Yamaha V9938 (MSX2, 512×424, 256 colori)",
            Memory = "8–64 KB RAM (MSX1) • 64–512 KB RAM + 128 KB VRAM (MSX2)",
            Audio = "General Instrument AY-3-8910 PSG (3 canali) + Yamaha YM2413 FM su MSX-MUSIC",
            Media = "Cartucce ROM (.rom/.mx1/.mx2), Floppy 3.5\" (.dsk) e Cassette (.cas)",
            Summary = "Standard unificato creato da Microsoft Japan e ASCII che permise a decine di produttori (Sony, Philips, Toshiba, Panasonic) di costruire computer compatibili, casa natale di saghe leggendarie come Metal Gear.",
            NotableGames = "Metal Gear, Metal Gear 2: Solid Snake, Vampire Killer, Nemesis / Gradius, Snatcher, King's Valley.",
            WikiTitleIt = "MSX",
            WikiTitleEn = "MSX",
            CommonsPhotoFile = "File:Sony_HB-F700P.jpg"
        },
        ["zxspectrum"] = new()
        {
            SystemId = "zxspectrum",
            FullName = "Sinclair ZX Spectrum",
            Manufacturer = "Sinclair Research",
            Generation = "Home Computer 8-bit",
            ReleaseYear = "1982 (Regno Unito / Europa)",
            DiscontinuedYear = "1992",
            UnitsSold = "~5 milioni",
            FormFactor = "Computer ultra-compatto con celebri tasti in gomma (48K) o tastiera meccanica (128K/+2/+3)",
            Cpu = "Zilog Z80A @ 3.50 MHz",
            Gpu = "256×192 pixel con attribute clash (15 colori su griglia 8×8)",
            Memory = "16 KB / 48 KB RAM (48K) • 128 KB RAM (128K / +2 / +3)",
            Audio = "Beeper interno 1-bit (48K) • Chip AY-3-8912 a 3 canali (128K / +2 / +3)",
            Media = "Musicassette (.tzx/.tap), Snapshot (.z80/.sna) e Floppy 3\" (.dsk/.trd)",
            Summary = "Il computer britannico che democratizzò l'informatica domestica in Europa negli anni '80, dando vita a una scena di programmatori leggendaria (Rare/Ultimate, Ocean, Codemasters) e a migliaia di classici indimenticabili.",
            NotableGames = "Manic Miner, Jet Set Willy, Sabre Wulf, Knight Lore, Elite, Target: Renegade, Dizzy.",
            WikiTitleIt = "Sinclair ZX Spectrum",
            WikiTitleEn = "ZX Spectrum",
            CommonsPhotoFile = "File:ZXSpectrum48k.jpg"
        },
        ["atarist"] = new()
        {
            SystemId = "atarist",
            FullName = "Atari ST / STE",
            Manufacturer = "Atari Corporation",
            Generation = "Home Computer 16/32-bit",
            ReleaseYear = "1985",
            DiscontinuedYear = "1993",
            UnitsSold = "~2 milioni",
            FormFactor = "Tastiera compatta all-in-one con porte MIDI integrate",
            Cpu = "Motorola 68000 @ 8 MHz",
            Gpu = "320×200 (16 colori), 640×200 (4 colori), 640×400 mono • Blitter & 4096 colori su STE",
            Memory = "512 KB – 4 MB RAM",
            Audio = "Yamaha YM2149F PSG (3 canali) + audio DMA stereo 8-bit su STE + MIDI Out/In",
            Media = "Floppy 3.5\" (.st, .msa, .stx, .ipf)",
            Summary = "Rivale storico dell'Amiga nel mondo 16-bit, celebre per il sistema operativo grafico GEM, per aver dominato gli studi musicali grazie alle porte MIDI di serie e per conversioni arcade e giochi 3D pionieristici.",
            NotableGames = "Dungeon Master, Starglider II, Carrier Command, Speedball 2, Xenon 2, F-15 Strike Eagle II.",
            WikiTitleIt = "Atari ST",
            WikiTitleEn = "Atari ST",
            CommonsPhotoFile = "File:Atari_1040STf.jpg"
        },
        ["amstradcpc"] = new()
        {
            SystemId = "amstradcpc",
            FullName = "Amstrad CPC 464 / 6128",
            Manufacturer = "Amstrad",
            Generation = "Home Computer 8-bit",
            ReleaseYear = "1984 (CPC 464) / 1985 (CPC 6128)",
            DiscontinuedYear = "1990",
            UnitsSold = "~3 milioni",
            FormFactor = "Tastiera con lettore cassette (464) o floppy 3\" (6128) integrato nella scocca",
            Cpu = "Zilog Z80A @ 4.0 MHz",
            Gpu = "Mode 0 (160×200, 16 colori), Mode 1 (320×200, 4 colori), Mode 2 (640×200, 2 colori) — 27 colori",
            Memory = "64 KB (CPC 464) • 128 KB (CPC 6128)",
            Audio = "General Instrument AY-3-8912 (3 canali stereo)",
            Media = "Floppy 3\" (.dsk), Cassette (.cdt) e Cartucce GX4000/Plus (.cpr)",
            Summary = "Sistema all-in-one venduto completo di monitor dedicato e supporto integrato, amatissimo in Francia, Spagna e Regno Unito per la grafica coloratissima in Mode 0 e l'enorme catalogo arcade.",
            NotableGames = "Sorcery+, Gryzor, Target: Renegade, Batman, Chase H.Q., Rick Dangerous, Head Over Heels.",
            WikiTitleIt = "Amstrad CPC",
            WikiTitleEn = "Amstrad CPC",
            CommonsPhotoFile = "File:Amstrad_CPC464.jpg"
        },
        ["apple2"] = new()
        {
            SystemId = "apple2",
            FullName = "Apple II / II+ / IIe (compatibile IIc)",
            Manufacturer = "Apple Computer",
            Generation = "Home Computer 8-bit",
            ReleaseYear = "1977 (Apple II) / 1983 (IIe) / 1984 (IIc)",
            DiscontinuedYear = "1993",
            UnitsSold = "~6 milioni (intera serie Apple II)",
            FormFactor = "Desktop con tastiera integrata e 8 slot di espansione interni",
            Cpu = "MOS 6502 / WDC 65C02 @ 1.023 MHz",
            Gpu = "Hi-Res 280×192 (6 colori), Double Hi-Res 560×192 (16 colori su IIe/IIc), Testo 40/80 colonne",
            Memory = "48–64 KB (II / II+) • 64–128 KB RAM (IIe Enhanced / IIc)",
            Audio = "Speaker interno 1-bit + scheda audio Mockingboard (doppio AY-3-8910 stereo)",
            Media = "Floppy 5.25\" (.dsk, .do, .po, .nib, .woz) e dischi ProDOS (.2mg, .hdv)",
            Summary = "Progettato da Steve Wozniak, è uno dei computer che hanno dato origine all'informatica personale moderna: leggendario per i suoi giochi di ruolo e avventure (Ultima, Wizardry, Karateka, Prince of Persia) e per l'architettura aperta.",
            NotableGames = "Prince of Persia, Karateka, Ultima IV, Lode Runner, Choplifter, Wizardry, The Oregon Trail.",
            WikiTitleIt = "Apple II",
            WikiTitleEn = "Apple II",
            CommonsPhotoFile = "File:Apple_IIe.jpg"
        },
        ["apple2gs"] = new()
        {
            SystemId = "apple2gs",
            FullName = "Apple IIGS (16-bit)",
            Manufacturer = "Apple Computer",
            Generation = "Home Computer 16-bit",
            ReleaseYear = "1986",
            DiscontinuedYear = "1992",
            UnitsSold = "~1.25 milioni",
            FormFactor = "Desktop modulare color platino con tastiera e mouse ADB (e rara Woz Limited Edition)",
            Cpu = "WDC 65C816 (16-bit) @ 2.8 MHz (retrocompatibile 6502)",
            Gpu = "Super Hi-Res 320×200 (fino a 256/3200 colori) e 640×200 (16 colori) — palette 4096 colori",
            Memory = "256 KB / 1 MB RAM base, espandibile fino a 8 MB",
            Audio = "Sintetizzatore wavetable Ensoniq ES5503 DOC (15 voci stereo digitali, 64 KB RAM dedicata)",
            Media = "Floppy 3.5\" 800 KB (.2mg, .woz), Floppy 5.25\" (.dsk) e Hard Disk ProDOS/GS/OS (.hdv, .2mg)",
            Summary = "L'apice evolutivo della famiglia Apple II: 'GS' sta per Graphics and Sound, grazie al formidabile chip sonoro Ensoniq a 15 voci e al sistema operativo grafico GS/OS in stile Macintosh a colori.",
            NotableGames = "The Immortal, Rastan, Arkanoid II, Zany Golf, Task Force, Out of This World, Xenocide, Marble Madness.",
            WikiTitleIt = "Apple IIGS",
            WikiTitleEn = "Apple IIGS",
            CommonsPhotoFile = "File:Apple_IIGS_computer.jpg"
        },
        ["vic20"] = new()
        {
            SystemId = "vic20",
            FullName = "Commodore VIC-20",
            Manufacturer = "Commodore International",
            Generation = "Home Computer 8-bit",
            ReleaseYear = "1980 (Giappone) / 1981 (USA & Europa)",
            DiscontinuedYear = "1985",
            UnitsSold = "~2.5 milioni (primo computer a superare 1 milione di unità)",
            FormFactor = "Home computer compatto color crema ('breadbin') con porta cartucce e datassette",
            Cpu = "MOS 6502 @ 1.02 MHz (NTSC) / 1.11 MHz (PAL)",
            Gpu = "MOS 6560/6561 VIC (176×184, 16 colori)",
            Memory = "5 KB RAM base (3.5 KB per BASIC), espandibile con cartucce +3K / +8K / +16K / +24K",
            Audio = "Chip VIC integrato (3 voci onda quadra + 1 canale rumore)",
            Media = "Cartucce ROM (.crt/.20/.40/.60/.a0/.b0), Cassette (.tap/.t64) e Floppy 5.25\" (.d64)",
            Summary = "Il predecessore del Commodore 64 e il primo computer domestico della storia a superare il milione di esemplari venduti: economico, coloratissimo e ricchissimo di conversioni arcade e classici di Jeff Minter.",
            NotableGames = "Gridrunner, Radar Rat Race, Omega Race, Blitz, Jelly Monsters, Scott Adams Adventures.",
            WikiTitleIt = "Commodore VIC-20",
            WikiTitleEn = "VIC-20",
            CommonsPhotoFile = "File:Commodore-VIC-20-FL.jpg"
        },
        ["plus4"] = new()
        {
            SystemId = "plus4",
            FullName = "Commodore 16 / Plus/4",
            Manufacturer = "Commodore International",
            Generation = "Home Computer 8-bit (Serie 264)",
            ReleaseYear = "1984",
            DiscontinuedYear = "1986",
            UnitsSold = "~1 milione (molto diffuso in Europa, Italia e Ungheria)",
            FormFactor = "Scocca scura antracite compatta con tasti cursore a croce e software ufficio in ROM (Plus/4)",
            Cpu = "MOS 7501 / 8501 @ 1.76 MHz",
            Gpu = "MOS 7360/8360 TED (320×200, 121 colori con 8 livelli di luminanza)",
            Memory = "16 KB RAM (C16 / C116) • 64 KB RAM (Plus/4)",
            Audio = "Chip TED integrato (2 canali onda quadra / rumore)",
            Media = "Cassette (.tap/.t64), Floppy 5.25\" (.d64/.g64) e Cartucce (.crt)",
            Summary = "Nati attorno al chip tuttofare TED con una splendida palette da 121 colori e BASIC 3.5 evoluto, il Commodore 16 e il Plus/4 hanno avuto un successo enorme in Europa e un'incredibile scena software dedicata.",
            NotableGames = "Jack Attack, Kikstart, Icicle Works, Mercenary, Winter Events, Pets Rescue, Treasure Island.",
            WikiTitleIt = "Commodore Plus/4",
            WikiTitleEn = "Commodore Plus/4",
            CommonsPhotoFile = "File:Commodore-Plus4-Computer-FL.jpg"
        },
        ["atari800"] = new()
        {
            SystemId = "atari800",
            FullName = "Atari 400 / 800 / 800XL / 130XE",
            Manufacturer = "Atari, Inc.",
            Generation = "Home Computer 8-bit",
            ReleaseYear = "1979 (400/800) / 1983 (800XL) / 1985 (130XE)",
            DiscontinuedYear = "1992",
            UnitsSold = "~4 milioni",
            FormFactor = "Home computer 8-bit con coprocessori grafici e sonori dedicati",
            Cpu = "MOS 6502B/C (SALLY) @ 1.79 MHz",
            Gpu = "ANTIC + CTIA/GTIA (fino a 320×192, 128/256 colori, Display Lists & Player/Missile Graphics)",
            Memory = "16–48 KB (400/800) • 64 KB (800XL) • 128 KB (130XE)",
            Audio = "POKEY (4 canali programmabili con distorsioni e rumore)",
            Media = "Floppy 5.25\" (.atr, .xfd, .atx), Eseguibili (.xex), Cartucce (.car) e Cassette (.cas)",
            Summary = "Progettati dal team di Jay Miner (poi creatore dell'Amiga), gli Atari 8-bit erano anni avanti sulla grafica hardware e sul suono rispetto ai contemporanei, con uno stile arcade inconfondibile.",
            NotableGames = "Star Raiders, M.U.L.E., Ballblazer, Rescue on Fractalus!, Boulder Dash, Alley Cat, Archon.",
            WikiTitleIt = "Famiglia Atari 8-bit",
            WikiTitleEn = "Atari 8-bit computers",
            CommonsPhotoFile = "File:Atari_800XL.jpg"
        },
        ["x68000"] = new()
        {
            SystemId = "x68000",
            FullName = "Sharp X68000",
            Manufacturer = "Sharp Corporation",
            Generation = "Home Computer / Workstation 16-bit",
            ReleaseYear = "1987 (Giappone)",
            DiscontinuedYear = "1993",
            UnitsSold = "~100.000 (macchina cult giapponese)",
            FormFactor = "Iconico case verticale nero a doppia torre con maniglia centrale e doppio floppy 5.25\"",
            Cpu = "Hitachi HD68000 @ 10 MHz (fino a 16 MHz XVI / 25 MHz 68030)",
            Gpu = "Chipset grafico custom (fino a 1024×1024, 65.536 colori, 128 sprite hardware, scrolling multi-layer)",
            Memory = "1–12 MB RAM + 1 MB VRAM",
            Audio = "Yamaha YM2151 FM (8 canali stereo) + OKI MSM6258 ADPCM + supporto MIDI Roland MT-32/SC-55",
            Media = "Floppy 5.25\" (.dim, .xdf, .2hd, .hdm) e Hard Disk (.hdf)",
            Summary = "Considerata la 'scheda arcade da scrivania' per eccellenza: usata da Capcom come devkit per il sistema CPS-1, vanta conversioni domestiche praticamente identiche ai cabinati da sala giochi.",
            NotableGames = "Akumajou Dracula (Castlevania Chronicles), Final Fight, Ghouls 'n Ghosts, Gradius II, Cho Ren Sha 68K, Strider.",
            WikiTitleIt = "Sharp X68000",
            WikiTitleEn = "X68000",
            CommonsPhotoFile = "File:Sharp_X68000_ACE.jpg"
        }
    };
}

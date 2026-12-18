using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

/// <summary>
/// Parses MAME <c>.lay</c> artwork descriptors and detects inner transparent screen windows
/// from PNG bezels (BezelProject / custom PNGs) with in-memory caching.
/// </summary>
public static class BezelLayoutParser
{
    private readonly record struct CacheKey(string Path, long LastWriteTicks, bool ForceScreenFilm);
    private static readonly ConcurrentDictionary<CacheKey, BezelLayout> _cache = new();

    public static readonly NormalizedRect GceVectrexZoomedScreenRect = new(0.34115, 0.12361, 0.31745, 0.69074);

    public static BezelLayout? LoadForImage(
        string imagePath,
        bool forceScreenFilm = false,
        string? sourceName = null,
        NormalizedRect? knownScreenRect = null)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return null;

        long ticks = 0;
        try { ticks = File.GetLastWriteTimeUtc(imagePath).Ticks; } catch { }

        var key = new CacheKey(Path.GetFullPath(imagePath), ticks, forceScreenFilm);
        if (knownScreenRect is { IsValid: true } known)
        {
            var (w, h) = ReadImageDimensions(imagePath);
            if (w > 0 && h > 0 && (double)w / h >= 1.5)
            {
                var knownLayout = new BezelLayout(imagePath, w, h, BezelKind.CabinetBezel, known, sourceName);
                _cache[key] = knownLayout;
                return knownLayout;
            }
        }

        if (_cache.TryGetValue(key, out var cached))
            return sourceName != null && cached.SourceName != sourceName
                ? cached with { SourceName = sourceName }
                : cached;

        var parsed = DetectFromImage(imagePath, forceScreenFilm, sourceName);
        if (parsed != null)
            _cache[key] = parsed;
        return parsed;
    }

    public static BezelLayout? TryLoadFromMameArtworkDir(string artworkDir, string? sourceName = "MAME Artwork")
    {
        if (string.IsNullOrWhiteSpace(artworkDir) || !Directory.Exists(artworkDir))
            return null;

        string layPath = Path.Combine(artworkDir, "default.lay");
        if (!File.Exists(layPath))
            return null;

        try
        {
            var doc = XDocument.Load(layPath);
            var root = doc.Root;
            if (root == null) return null;

            // Map <element name="..."><image file="..."/></element>
            var elementImages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in root.Elements("element"))
            {
                string? name = el.Attribute("name")?.Value;
                string? file = el.Elements("image").Select(i => i.Attribute("file")?.Value).FirstOrDefault(f => !string.IsNullOrWhiteSpace(f));
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(file))
                    elementImages[name] = file;
            }

            var views = root.Elements("view").ToList();
            if (views.Count == 0) return null;

            // Prefer views with both <screen> and an image element (<element ref="..."> or <bezel/overlay/backdrop element="...">)
            var scoredViews = views
                .Select(v =>
                {
                    string vName = v.Attribute("name")?.Value ?? "";
                    bool hasScreen = v.Elements("screen").Any();
                    var artNodes = v.Elements()
                        .Where(e => e.Name.LocalName is "element" or "bezel" or "overlay" or "backdrop")
                        .ToList();
                    bool hasImage = artNodes.Any(a =>
                    {
                        string? refName = a.Attribute("ref")?.Value ?? a.Attribute("element")?.Value;
                        return refName != null && elementImages.ContainsKey(refName);
                    });

                    int score = 0;
                    if (hasScreen) score += 100;
                    if (hasImage) score += 50;
                    if (vName.Contains("bezel", StringComparison.OrdinalIgnoreCase)) score += 20;
                    if (vName.Contains("clear", StringComparison.OrdinalIgnoreCase)) score += 15;
                    if (vName.Contains("artwork", StringComparison.OrdinalIgnoreCase)) score += 15;
                    if (vName.Contains("upright", StringComparison.OrdinalIgnoreCase)) score += 10;
                    if (vName.Contains("cocktail", StringComparison.OrdinalIgnoreCase)) score -= 30;
                    return (View: v, Score: score, HasScreen: hasScreen, HasImage: hasImage);
                })
                .Where(x => x.HasScreen && x.HasImage)
                .OrderByDescending(x => x.Score)
                .ToList();

            if (scoredViews.Count == 0)
                return null;

            var chosenView = scoredViews[0].View;
            var screenEl = chosenView.Elements("screen").FirstOrDefault();
            if (screenEl == null || !TryParseBounds(screenEl.Element("bounds"), out var screenBounds))
                return null;

            // Find primary bezel/backdrop image element and its bounds
            string? bestImgPath = null;
            (double X, double Y, double W, double H) bezelBounds = (0, 0, 0, 0);
            double bestScore = -1;

            foreach (var art in chosenView.Elements().Where(e => e.Name.LocalName is "element" or "bezel" or "backdrop" or "overlay"))
            {
                string? refName = art.Attribute("ref")?.Value ?? art.Attribute("element")?.Value;
                if (refName == null || !elementImages.TryGetValue(refName, out string? relFile))
                    continue;

                string candidateImg = Path.Combine(artworkDir, relFile);
                if (!File.Exists(candidateImg))
                    continue;

                if (!TryParseBounds(art.Element("bounds"), out var b))
                    continue;

                // Prefer largest element, breaking ties in favor of bezel-named elements over screen glare layers
                double score = b.W * b.H;
                if (refName.Contains("bezel", StringComparison.OrdinalIgnoreCase))
                    score *= 1.1;
                if (score > bestScore)
                {
                    bestScore = score;
                    bezelBounds = b;
                    bestImgPath = candidateImg;
                }
            }

            if (bestImgPath == null || bezelBounds.W <= 0 || bezelBounds.H <= 0)
                return null;

            var (imgW, imgH) = ReadImageDimensions(bestImgPath);
            if (imgW <= 0 || imgH <= 0)
                return null;

            double nx = Math.Clamp((screenBounds.X - bezelBounds.X) / bezelBounds.W, 0.0, 1.0);
            double ny = Math.Clamp((screenBounds.Y - bezelBounds.Y) / bezelBounds.H, 0.0, 1.0);
            double nw = Math.Clamp(screenBounds.W / bezelBounds.W, 0.0, 1.0 - nx);
            double nh = Math.Clamp(screenBounds.H / bezelBounds.H, 0.0, 1.0 - ny);

            var rect = new NormalizedRect(nx, ny, nw, nh);
            if (!rect.IsValid)
                return null;

            return new BezelLayout(bestImgPath, imgW, imgH, BezelKind.CabinetBezel, rect, sourceName);
        }
        catch
        {
            return null;
        }
    }

    private static BezelLayout? DetectFromImage(string imagePath, bool forceScreenFilm, string? sourceName)
    {
        try
        {
            BitmapSource source;
            using (var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0)
                    return null;
                source = decoder.Frames[0];
            }

            int w = source.PixelWidth;
            int h = source.PixelHeight;
            if (w <= 0 || h <= 0)
                return null;

            if (forceScreenFilm)
                return new BezelLayout(imagePath, w, h, BezelKind.ScreenFilm, NormalizedRect.Full, sourceName);

            BitmapSource bgra = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            bgra.CopyPixels(pixels, stride, 0);

            // Check center region alpha: a CabinetBezel has a transparent or tinted-glass window
            // surrounded by an opaque outer frame, or dual stacked windows (e.g. Nintendo DS).
            int cx = w / 2;
            int cy = h / 2;
            byte centerAlpha = GetAlpha(pixels, stride, cx, cy);
            byte topAlpha = GetAlpha(pixels, stride, cx, (int)(h * 0.30));
            byte botAlpha = GetAlpha(pixels, stride, cx, (int)(h * 0.70));
            byte borderAlpha = GetAlpha(pixels, stride, Math.Min(w - 1, 16), Math.Min(h - 1, 16));

            bool isDualWindow = centerAlpha >= 180 && topAlpha < 24 && botAlpha < 24 && borderAlpha >= 200;
            bool isTintedSingle = centerAlpha < 180 && borderAlpha >= 200;

            if (!isDualWindow && !isTintedSingle)
                return new BezelLayout(imagePath, w, h, BezelKind.ScreenFilm, NormalizedRect.Full, sourceName);

            byte alphaThreshold = centerAlpha < 24 || isDualWindow ? (byte)24 : (byte)180;

            int minX, maxX, minY, maxY;
            if (isDualWindow)
            {
                var topWin = ScanWindowAround(pixels, stride, w, h, cx, (int)(h * 0.30), alphaThreshold);
                var botWin = ScanWindowAround(pixels, stride, w, h, cx, (int)(h * 0.70), alphaThreshold);
                minX = Math.Min(topWin.MinX, botWin.MinX);
                maxX = Math.Max(topWin.MaxX, botWin.MaxX);
                minY = Math.Min(topWin.MinY, botWin.MinY);
                maxY = Math.Max(topWin.MaxY, botWin.MaxY);
            }
            else if (centerAlpha >= 24)
            {
                // Semi-transparent tinted screen (e.g. GCE Vectrex) may contain opaque printed artwork
                // inside the screen area: scan inward from the solid outer bezel edges instead of outward.
                var win = ScanTintedWindowFromEdges(pixels, stride, w, h, alphaThreshold);
                minX = win.MinX;
                maxX = win.MaxX;
                minY = win.MinY;
                maxY = win.MaxY;
            }
            else
            {
                var win = ScanWindowAround(pixels, stride, w, h, cx, cy, alphaThreshold);
                minX = win.MinX;
                maxX = win.MaxX;
                minY = win.MinY;
                maxY = win.MaxY;
            }

            double nx = (double)minX / w;
            double ny = (double)minY / h;
            double nw = (double)(maxX - minX + 1) / w;
            double nh = (double)(maxY - minY + 1) / h;

            if (nw < 0.20 || nh < 0.20 || (nw >= 0.98 && nh >= 0.98))
                return new BezelLayout(imagePath, w, h, BezelKind.ScreenFilm, NormalizedRect.Full, sourceName);

            return new BezelLayout(
                imagePath,
                w,
                h,
                BezelKind.CabinetBezel,
                new NormalizedRect(nx, ny, nw, nh),
                sourceName);
        }
        catch
        {
            return null;
        }
    }

    private static (int MinX, int MaxX, int MinY, int MaxY) ScanTintedWindowFromEdges(
        byte[] pixels, int stride, int w, int h, byte alphaThreshold)
    {
        int cx = w / 2;
        int cy = h / 2;
        int minX = cx, maxX = cx, minY = cy, maxY = cy;

        // Scan horizontally across a wide vertical band to find the outer bezel's inner left/right edges
        for (int dy = -h / 3; dy <= h / 3; dy += Math.Max(1, h / 36))
        {
            int y = Math.Clamp(cy + dy, 0, h - 1);
            int lx = 0;
            while (lx < cx && GetAlpha(pixels, stride, lx, y) >= alphaThreshold) lx++;
            if (lx < minX) minX = lx;

            int rx = w - 1;
            while (rx > cx && GetAlpha(pixels, stride, rx, y) >= alphaThreshold) rx--;
            if (rx > maxX) maxX = rx;
        }

        // Scan vertically across the inner horizontal span (avoiding top-center notch via multi-column min/max)
        int span = Math.Max(1, maxX - minX);
        int xStart = minX + span / 6;
        int xEnd = maxX - span / 6;
        int stepX = Math.Max(1, (xEnd - xStart) / 16);
        for (int x = xStart; x <= xEnd; x += stepX)
        {
            int ty = 0;
            while (ty < cy && GetAlpha(pixels, stride, x, ty) >= alphaThreshold) ty++;
            if (ty < minY) minY = ty;

            int by = h - 1;
            while (by > cy && GetAlpha(pixels, stride, x, by) >= alphaThreshold) by--;
            if (by > maxY) maxY = by;
        }

        return (minX, maxX, minY, maxY);
    }

    private static (int MinX, int MaxX, int MinY, int MaxY) ScanWindowAround(
        byte[] pixels, int stride, int w, int h, int seedX, int seedY, byte alphaThreshold)
    {
        int left = seedX;
        while (left > 0 && GetAlpha(pixels, stride, left - 1, seedY) < alphaThreshold) left--;

        int right = seedX;
        while (right < w - 1 && GetAlpha(pixels, stride, right + 1, seedY) < alphaThreshold) right++;

        int top = seedY;
        while (top > 0 && GetAlpha(pixels, stride, seedX, top - 1) < alphaThreshold) top--;

        int bottom = seedY;
        while (bottom < h - 1 && GetAlpha(pixels, stride, seedX, bottom + 1) < alphaThreshold) bottom--;

        int minX = left, maxX = right, minY = top, maxY = bottom;
        int stepY = Math.Max(1, (bottom - top) / 64);
        for (int y = top; y <= bottom; y += stepY)
        {
            int lx = seedX;
            while (lx > 0 && GetAlpha(pixels, stride, lx - 1, y) < alphaThreshold) lx--;
            int rx = seedX;
            while (rx < w - 1 && GetAlpha(pixels, stride, rx + 1, y) < alphaThreshold) rx++;
            if (lx < minX) minX = lx;
            if (rx > maxX) maxX = rx;
        }

        int stepX = Math.Max(1, (right - left) / 64);
        for (int x = left; x <= right; x += stepX)
        {
            int ty = seedY;
            while (ty > 0 && GetAlpha(pixels, stride, x, ty - 1) < alphaThreshold) ty--;
            int by = seedY;
            while (by < h - 1 && GetAlpha(pixels, stride, x, by + 1) < alphaThreshold) by++;
            if (ty < minY) minY = ty;
            if (by > maxY) maxY = by;
        }

        return (minX, maxX, minY, maxY);
    }

    private static byte GetAlpha(byte[] bgra, int stride, int x, int y) =>
        bgra[y * stride + x * 4 + 3];

    private static (int Width, int Height) ReadImageDimensions(string imagePath)
    {
        try
        {
            using var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count > 0)
                return (decoder.Frames[0].PixelWidth, decoder.Frames[0].PixelHeight);
        }
        catch { }
        return (0, 0);
    }

    private static bool TryParseBounds(XElement? boundsEl, out (double X, double Y, double W, double H) rect)
    {
        rect = default;
        if (boundsEl == null) return false;

        if (TryAttr(boundsEl, "x", out double x) &&
            TryAttr(boundsEl, "y", out double y) &&
            TryAttr(boundsEl, "width", out double w) &&
            TryAttr(boundsEl, "height", out double h))
        {
            rect = (x, y, w, h);
            return w > 0 && h > 0;
        }

        if (TryAttr(boundsEl, "left", out double l) &&
            TryAttr(boundsEl, "top", out double t) &&
            TryAttr(boundsEl, "right", out double r) &&
            TryAttr(boundsEl, "bottom", out double b))
        {
            rect = (l, t, r - l, b - t);
            return rect.W > 0 && rect.H > 0;
        }

        return false;
    }

    private static bool TryAttr(XElement el, string name, out double val)
    {
        val = 0;
        string? s = el.Attribute(name)?.Value;
        return !string.IsNullOrWhiteSpace(s) &&
               double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out val);
    }
}

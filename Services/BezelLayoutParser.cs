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

    public static BezelLayout? LoadForImage(string imagePath, bool forceScreenFilm = false, string? sourceName = null)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return null;

        long ticks = 0;
        try { ticks = File.GetLastWriteTimeUtc(imagePath).Ticks; } catch { }

        var key = new CacheKey(Path.GetFullPath(imagePath), ticks, forceScreenFilm);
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

            // Check center region alpha: a CabinetBezel has a transparent window (alpha < 24) at the center,
            // while a ScreenFilm (or opaque image) does not.
            int cx = w / 2;
            int cy = h / 2;
            const byte alphaThreshold = 24;

            if (GetAlpha(pixels, stride, cx, cy) >= alphaThreshold)
                return new BezelLayout(imagePath, w, h, BezelKind.ScreenFilm, NormalizedRect.Full, sourceName);

            // Expand outward from center along horizontal & vertical crosshairs to locate the inner window,
            // then refine bounding box across the inner window region (immune to outer transparent corners).
            int left = cx;
            while (left > 0 && GetAlpha(pixels, stride, left - 1, cy) < alphaThreshold) left--;

            int right = cx;
            while (right < w - 1 && GetAlpha(pixels, stride, right + 1, cy) < alphaThreshold) right++;

            int top = cy;
            while (top > 0 && GetAlpha(pixels, stride, cx, top - 1) < alphaThreshold) top--;

            int bottom = cy;
            while (bottom < h - 1 && GetAlpha(pixels, stride, cx, bottom + 1) < alphaThreshold) bottom--;

            // Refine vertical bounds across columns inside [left..right] (handles curved CRT corners)
            int minX = left, maxX = right, minY = top, maxY = bottom;
            int stepY = Math.Max(1, (bottom - top) / 64);
            for (int y = top; y <= bottom; y += stepY)
            {
                int lx = cx;
                while (lx > 0 && GetAlpha(pixels, stride, lx - 1, y) < alphaThreshold) lx--;
                int rx = cx;
                while (rx < w - 1 && GetAlpha(pixels, stride, rx + 1, y) < alphaThreshold) rx++;
                if (lx < minX) minX = lx;
                if (rx > maxX) maxX = rx;
            }

            int stepX = Math.Max(1, (right - left) / 64);
            for (int x = left; x <= right; x += stepX)
            {
                int ty = cy;
                while (ty > 0 && GetAlpha(pixels, stride, x, ty - 1) < alphaThreshold) ty--;
                int by = cy;
                while (by < h - 1 && GetAlpha(pixels, stride, x, by + 1) < alphaThreshold) by++;
                if (ty < minY) minY = ty;
                if (by > maxY) maxY = by;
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

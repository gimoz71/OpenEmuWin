using System;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenEmuWin.Models;

namespace OpenEmuWin.Services;

public enum DeviceBezelStyle
{
    None,
    CrtTv70sWoodgrain,
    CrtTv80s90sTrinitron,
    RetroMonitor1084,
    HandheldGameBoy,
    HandheldGba,
    HandheldHorizontal,
    HandheldNds,
    HandheldPsp,
    VirtualBoyVisor
}

public sealed record DeviceBezelResult(BezelLayout Layout, BitmapSource Image);

/// <summary>
/// Procedurally renders realistic 1920x1080 device bezels (vintage CRT TVs, retro computer monitors,
/// and floating handheld shells) with 3D bevels, specular highlights, and true alpha=0 inner cutouts.
/// </summary>
public static class DeviceBezelService
{
    private const int CanvasW = 1920;
    private const int CanvasH = 1080;

    private static readonly ConcurrentDictionary<DeviceBezelStyle, DeviceBezelResult> _cache = new();

    public static DeviceBezelStyle GetStyleForSystem(ConsoleSystem? system)
    {
        if (system == null) return DeviceBezelStyle.None;

        return system.Id.ToLowerInvariant() switch
        {
            "atari2600" or "atari5200" or "atari7800" or "intellivision" or "colecovision" or "odyssey2"
                => DeviceBezelStyle.CrtTv70sWoodgrain,

            "nes" or "fds" or "snes" or "genesis" or "sms" or "n64" or "psx" or "saturn" or "dc" or "pce" or "pcfx" or "3do" or "jaguar" or "gc"
                => DeviceBezelStyle.CrtTv80s90sTrinitron,

            "amiga" or "c64" or "atarist" or "msx" or "zxspectrum" or "amstradcpc" or "dos"
                or "apple2" or "apple2gs" or "vic20" or "plus4" or "atari800" or "x68000"
                => DeviceBezelStyle.RetroMonitor1084,

            "gb" => DeviceBezelStyle.HandheldGameBoy,
            "gba" => DeviceBezelStyle.HandheldGba,
            "gg" or "lynx" or "ngp" or "wswan" => DeviceBezelStyle.HandheldHorizontal,
            "nds" => DeviceBezelStyle.HandheldNds,
            "psp" => DeviceBezelStyle.HandheldPsp,
            "virtualboy" => DeviceBezelStyle.VirtualBoyVisor,

            _ => DeviceBezelStyle.None
        };
    }

    public static DeviceBezelResult? GetOrRender(ConsoleSystem? system, string? overrideKey = null)
    {
        DeviceBezelStyle style;
        if (!string.IsNullOrWhiteSpace(overrideKey) &&
            !string.Equals(overrideKey, "Auto", StringComparison.OrdinalIgnoreCase) &&
            Enum.TryParse<DeviceBezelStyle>(overrideKey, ignoreCase: true, out var parsed))
        {
            style = parsed;
        }
        else
        {
            style = GetStyleForSystem(system);
        }

        if (style == DeviceBezelStyle.None)
            return null;

        return _cache.GetOrAdd(style, RenderStyle);
    }

    private static DeviceBezelResult RenderStyle(DeviceBezelStyle style)
    {
        var (screenRect, cornerRadius) = GetScreenGeometry(style);

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var fullRect = new Rect(0, 0, CanvasW, CanvasH);
            var holeGeom = new RectangleGeometry(screenRect, cornerRadius, cornerRadius);
            var clipGeom = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(fullRect), holeGeom);

            dc.PushClip(clipGeom);

            switch (style)
            {
                case DeviceBezelStyle.CrtTv70sWoodgrain:
                    DrawCrtTv70sWoodgrain(dc, screenRect, cornerRadius);
                    break;
                case DeviceBezelStyle.CrtTv80s90sTrinitron:
                    DrawCrtTv80s90sTrinitron(dc, screenRect, cornerRadius);
                    break;
                case DeviceBezelStyle.RetroMonitor1084:
                    DrawRetroMonitor1084(dc, screenRect, cornerRadius);
                    break;
                case DeviceBezelStyle.HandheldGameBoy:
                    DrawHandheldGameBoy(dc, screenRect, cornerRadius);
                    break;
                case DeviceBezelStyle.HandheldGba:
                    DrawHandheldGba(dc, screenRect, cornerRadius);
                    break;
                case DeviceBezelStyle.HandheldHorizontal:
                    DrawHandheldHorizontal(dc, screenRect, cornerRadius);
                    break;
                case DeviceBezelStyle.HandheldNds:
                    DrawHandheldNds(dc, screenRect, cornerRadius);
                    break;
                case DeviceBezelStyle.HandheldPsp:
                    DrawHandheldPsp(dc, screenRect, cornerRadius);
                    break;
                case DeviceBezelStyle.VirtualBoyVisor:
                    DrawVirtualBoyVisor(dc, screenRect, cornerRadius);
                    break;
            }

            dc.Pop();
        }

        var rtb = new RenderTargetBitmap(CanvasW, CanvasH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();

        var norm = new NormalizedRect(
            screenRect.X / CanvasW,
            screenRect.Y / CanvasH,
            screenRect.Width / CanvasW,
            screenRect.Height / CanvasH);

        string label = style switch
        {
            DeviceBezelStyle.CrtTv70sWoodgrain => "TV CRT Anni '70 (Woodgrain)",
            DeviceBezelStyle.CrtTv80s90sTrinitron => "TV CRT Trinitron",
            DeviceBezelStyle.RetroMonitor1084 => "Monitor CRT Retro (1084S)",
            DeviceBezelStyle.HandheldGameBoy => "Scocca Game Boy",
            DeviceBezelStyle.HandheldGba => "Scocca GBA",
            DeviceBezelStyle.HandheldHorizontal => "Scocca Portatile",
            DeviceBezelStyle.HandheldNds => "Scocca Nintendo DS",
            DeviceBezelStyle.HandheldPsp => "Scocca PSP",
            DeviceBezelStyle.VirtualBoyVisor => "Visiera Virtual Boy",
            _ => "Cornice Dispositivo"
        };

        var layout = new BezelLayout($"device://{style}", CanvasW, CanvasH, BezelKind.CabinetBezel, norm, label);
        return new DeviceBezelResult(layout, rtb);
    }

    private static (Rect ScreenRect, double CornerRadius) GetScreenGeometry(DeviceBezelStyle style)
    {
        return style switch
        {
            DeviceBezelStyle.CrtTv70sWoodgrain => (new Rect(230, 90, 1200, 900), 26),
            DeviceBezelStyle.CrtTv80s90sTrinitron => (new Rect(336, 56, 1248, 936), 20),
            DeviceBezelStyle.RetroMonitor1084 => (new Rect(336, 56, 1248, 936), 14),
            DeviceBezelStyle.HandheldGameBoy => (new Rect(670, 124, 580, 522), 8),
            DeviceBezelStyle.HandheldGba => (new Rect(495, 220, 930, 620), 10),
            DeviceBezelStyle.HandheldHorizontal => (new Rect(540, 225, 840, 630), 10),
            DeviceBezelStyle.HandheldNds => (new Rect(670, 105, 580, 870), 8),
            DeviceBezelStyle.HandheldPsp => (new Rect(384, 216, 1152, 648), 8),
            DeviceBezelStyle.VirtualBoyVisor => (new Rect(384, 204, 1152, 672), 18),
            _ => (new Rect(336, 72, 1248, 936), 12)
        };
    }

    // -------------------------------------------------------------------------
    // Shared 3D Shading Helpers
    // -------------------------------------------------------------------------

    private static void DrawAmbientBackdrop(DrawingContext dc, Color center, Color edge)
    {
        var bg = new RadialGradientBrush(center, edge) { RadiusX = 0.9, RadiusY = 0.9 };
        dc.DrawRectangle(bg, null, new Rect(0, 0, CanvasW, CanvasH));
    }

    private static void DrawSoftDropShadow(DrawingContext dc, Rect target, double radius, int layers = 6, double spread = 28)
    {
        for (int i = layers; i >= 1; i--)
        {
            double frac = i / (double)layers;
            double pad = frac * spread;
            byte alpha = (byte)(36 * (1.0 - frac * 0.72));
            var r = new Rect(target.X - pad, target.Y - pad * 0.5 + 8, target.Width + pad * 2, target.Height + pad * 1.6);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)), null, r, radius + pad * 0.5, radius + pad * 0.5);
        }
    }

    private static void DrawRecessedScreenBevel(DrawingContext dc, Rect screen, double radius, Color topHighlight, Color mid, Color bottomShadow)
    {
        // Outer molded plastic recess
        var outer = new Rect(screen.X - 28, screen.Y - 26, screen.Width + 56, screen.Height + 52);
        var outerGrad = new LinearGradientBrush(bottomShadow, topHighlight, 90);
        dc.DrawRoundedRectangle(outerGrad, new Pen(new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)), 2.5), outer, radius + 16, radius + 16);

        // Inner sloped bezel with top-left light catch
        var midRect = new Rect(screen.X - 16, screen.Y - 15, screen.Width + 32, screen.Height + 30);
        var midGrad = new LinearGradientBrush(mid, bottomShadow, 115);
        dc.DrawRoundedRectangle(midGrad, new Pen(new SolidColorBrush(Color.FromArgb(95, 255, 255, 255)), 1), midRect, radius + 9, radius + 9);

        // Deep inner shadow lip touching the glass
        var lip = new Rect(screen.X - 4, screen.Y - 4, screen.Width + 8, screen.Height + 8);
        dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb(220, 4, 5, 7)), 8), lip, radius + 2, radius + 2);
    }

    private static void DrawGlowingLed(DrawingContext dc, Point center, double r, Color coreColor)
    {
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(40, coreColor.R, coreColor.G, coreColor.B)), null, center, r * 3.0, r * 3.0);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(100, coreColor.R, coreColor.G, coreColor.B)), null, center, r * 1.8, r * 1.8);
        var ledGrad = new RadialGradientBrush(Colors.White, coreColor) { GradientOrigin = new Point(0.35, 0.35) };
        dc.DrawEllipse(ledGrad, new Pen(new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)), 1), center, r, r);
    }

    private static void Draw3dDPad(DrawingContext dc, double cx, double cy, double armLen, double armThick, Color baseCol)
    {
        var shadow = Color.FromRgb((byte)(baseCol.R * 0.55), (byte)(baseCol.G * 0.55), (byte)(baseCol.B * 0.55));
        var hi = Color.FromRgb((byte)Math.Min(255, baseCol.R + 28), (byte)Math.Min(255, baseCol.G + 28), (byte)Math.Min(255, baseCol.B + 28));
        var grad = new LinearGradientBrush(hi, shadow, 90);
        var pen = new Pen(new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)), 2);

        // Recessed well
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)), null, new Point(cx, cy), armLen * 0.62, armLen * 0.62);
        dc.DrawRoundedRectangle(grad, pen, new Rect(cx - armThick / 2, cy - armLen / 2, armThick, armLen), 5, 5);
        dc.DrawRoundedRectangle(grad, pen, new Rect(cx - armLen / 2, cy - armThick / 2, armLen, armThick), 5, 5);
        // Center pivot dimple
        dc.DrawEllipse(new RadialGradientBrush(shadow, baseCol), null, new Point(cx, cy), armThick * 0.32, armThick * 0.32);
    }

    private static void Draw3dButton(DrawingContext dc, Point center, double r, Color baseCol)
    {
        var hi = Color.FromRgb((byte)Math.Min(255, baseCol.R + 48), (byte)Math.Min(255, baseCol.G + 48), (byte)Math.Min(255, baseCol.B + 48));
        var lo = Color.FromRgb((byte)(baseCol.R * 0.6), (byte)(baseCol.G * 0.6), (byte)(baseCol.B * 0.6));
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), null, new Point(center.X, center.Y + 3), r + 2, r + 2);
        var grad = new RadialGradientBrush(hi, lo) { GradientOrigin = new Point(0.32, 0.28) };
        dc.DrawEllipse(grad, new Pen(new SolidColorBrush(Color.FromArgb(190, 0, 0, 0)), 1.5), center, r, r);
    }

    // -------------------------------------------------------------------------
    // Procedural Device Renderers
    // -------------------------------------------------------------------------

    private static void DrawCrtTv70sWoodgrain(DrawingContext dc, Rect screen, double radius)
    {
        DrawAmbientBackdrop(dc, Color.FromRgb(26, 20, 16), Color.FromRgb(5, 4, 4));

        var cabinet = new Rect(140, 32, 1640, 1016);
        DrawSoftDropShadow(dc, cabinet, 24);

        // Rich multi-stop walnut veneer body
        var woodGrad = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        woodGrad.GradientStops.Add(new GradientStop(Color.FromRgb(118, 74, 44), 0.0));
        woodGrad.GradientStops.Add(new GradientStop(Color.FromRgb(86, 51, 29), 0.25));
        woodGrad.GradientStops.Add(new GradientStop(Color.FromRgb(68, 40, 22), 0.72));
        woodGrad.GradientStops.Add(new GradientStop(Color.FromRgb(42, 24, 13), 1.0));
        dc.DrawRoundedRectangle(woodGrad, new Pen(new SolidColorBrush(Color.FromRgb(26, 14, 7)), 4), cabinet, 24, 24);

        // Top veneer highlight edge
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(80, 210, 165, 120)), 2),
            new Point(cabinet.Left + 24, cabinet.Top + 2), new Point(cabinet.Right - 24, cabinet.Top + 2));

        // Organic woodgrain streaks (varied widths & alphas)
        var rng = new Random(1977);
        for (double y = cabinet.Top + 14; y < cabinet.Bottom - 14; y += 7)
        {
            byte a = (byte)rng.Next(10, 34);
            bool light = rng.Next(4) == 0;
            var col = light ? Color.FromArgb(a, 165, 110, 68) : Color.FromArgb(a, 18, 9, 4);
            dc.DrawLine(new Pen(new SolidColorBrush(col), rng.NextDouble() * 1.8 + 0.8),
                new Point(cabinet.Left + 10, y), new Point(cabinet.Right - 10, y));
        }

        // Recessed chrome-trimmed inner faceplate
        var face = new Rect(178, 60, 1564, 960);
        var faceGrad = new LinearGradientBrush(Color.FromRgb(38, 40, 44), Color.FromRgb(18, 19, 22), 90);
        dc.DrawRoundedRectangle(faceGrad, new Pen(new SolidColorBrush(Color.FromRgb(152, 138, 116)), 2.5), face, 16, 16);

        DrawRecessedScreenBevel(dc, screen, radius, Color.FromRgb(64, 66, 74), Color.FromRgb(32, 34, 38), Color.FromRgb(10, 11, 13));

        // Brushed aluminum control column on the right
        var panel = new Rect(1474, 88, 238, 904);
        var metalGrad = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };
        metalGrad.GradientStops.Add(new GradientStop(Color.FromRgb(148, 150, 154), 0.0));
        metalGrad.GradientStops.Add(new GradientStop(Color.FromRgb(108, 110, 114), 0.45));
        metalGrad.GradientStops.Add(new GradientStop(Color.FromRgb(74, 76, 80), 1.0));
        dc.DrawRoundedRectangle(metalGrad, new Pen(new SolidColorBrush(Color.FromRgb(22, 23, 26)), 3), panel, 10, 10);

        // Brushed horizontal metal micro-lines
        var brushPen = new Pen(new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)), 1);
        for (double y = panel.Top + 10; y < panel.Bottom - 10; y += 3)
            dc.DrawLine(brushPen, new Point(panel.Left + 4, y), new Point(panel.Right - 4, y));

        // VHF & UHF 3D knurled rotary dials with tick ring
        Draw3dRotaryDial(dc, new Point(1593, 210), 56, 12);
        Draw3dRotaryDial(dc, new Point(1593, 362), 48, 10);

        // Glowing amber power jewel
        DrawGlowingLed(dc, new Point(1593, 466), 6.5, Color.FromRgb(255, 175, 45));

        // Recessed speaker grille slats with inner shadow + lower highlight
        var slotDark = new Pen(new SolidColorBrush(Color.FromRgb(16, 17, 20)), 7);
        var slotHi = new Pen(new SolidColorBrush(Color.FromArgb(85, 210, 214, 220)), 1.5);
        for (double y = 532; y <= 942; y += 18)
        {
            dc.DrawLine(slotDark, new Point(1504, y), new Point(1682, y));
            dc.DrawLine(slotHi, new Point(1504, y + 4), new Point(1682, y + 4));
        }
    }

    private static void Draw3dRotaryDial(DrawingContext dc, Point center, double r, int ticks)
    {
        // Tick marks around dial
        var tickPen = new Pen(new SolidColorBrush(Color.FromRgb(40, 42, 46)), 2.2);
        for (int i = 0; i < ticks; i++)
        {
            double ang = i * (2 * Math.PI / ticks);
            var p1 = new Point(center.X + Math.Cos(ang) * (r + 5), center.Y + Math.Sin(ang) * (r + 5));
            var p2 = new Point(center.X + Math.Cos(ang) * (r + 12), center.Y + Math.Sin(ang) * (r + 12));
            dc.DrawLine(tickPen, p1, p2);
        }

        // Cast shadow under dial
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(130, 0, 0, 0)), null, new Point(center.X + 2, center.Y + 5), r + 3, r + 3);

        // Chrome outer ring
        var chromeGrad = new LinearGradientBrush(Color.FromRgb(220, 224, 230), Color.FromRgb(82, 86, 94), 45);
        dc.DrawEllipse(chromeGrad, new Pen(new SolidColorBrush(Color.FromRgb(30, 32, 36)), 2), center, r, r);

        // Dark bakelite inner face
        var faceGrad = new RadialGradientBrush(Color.FromRgb(64, 66, 72), Color.FromRgb(22, 24, 28))
        {
            GradientOrigin = new Point(0.35, 0.30)
        };
        dc.DrawEllipse(faceGrad, null, center, r * 0.80, r * 0.80);

        // Raised selector bar with specular edge
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)), 11),
            new Point(center.X - r * 0.54, center.Y - r * 0.24 + 2), new Point(center.X + r * 0.54, center.Y + r * 0.24 + 2));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(198, 202, 210)), 8),
            new Point(center.X - r * 0.54, center.Y - r * 0.24), new Point(center.X + r * 0.54, center.Y + r * 0.24));
    }

    private static void DrawCrtTv80s90sTrinitron(DrawingContext dc, Rect screen, double radius)
    {
        DrawAmbientBackdrop(dc, Color.FromRgb(18, 21, 28), Color.FromRgb(4, 5, 7));

        var chassis = new Rect(260, 22, 1400, 1036);
        DrawSoftDropShadow(dc, chassis, 22);

        var bodyGrad = new LinearGradientBrush(Color.FromRgb(54, 58, 68), Color.FromRgb(22, 24, 30), 90);
        dc.DrawRoundedRectangle(bodyGrad, new Pen(new SolidColorBrush(Color.FromRgb(82, 88, 102)), 2), chassis, 22, 22);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)), 1.5),
            new Point(chassis.Left + 24, chassis.Top + 2), new Point(chassis.Right - 24, chassis.Top + 2));

        DrawRecessedScreenBevel(dc, screen, radius, Color.FromRgb(52, 56, 64), Color.FromRgb(26, 28, 34), Color.FromRgb(10, 11, 14));

        // Bottom control strip
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(18, 20, 24)), 2), new Point(310, 1008), new Point(1610, 1008));
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(76, 82, 94)), 1), new Point(310, 1010), new Point(1610, 1010));

        DrawGlowingLed(dc, new Point(365, 1032), 4.5, Color.FromRgb(255, 62, 52));

        var btnGrad = new LinearGradientBrush(Color.FromRgb(78, 82, 92), Color.FromRgb(42, 44, 52), 90);
        for (int i = 0; i < 4; i++)
            dc.DrawRoundedRectangle(btnGrad, new Pen(new SolidColorBrush(Color.FromRgb(16, 18, 22)), 1), new Rect(1446 + i * 32, 1024, 22, 11), 2, 2);
    }

    private static void DrawRetroMonitor1084(DrawingContext dc, Rect screen, double radius)
    {
        DrawAmbientBackdrop(dc, Color.FromRgb(20, 22, 26), Color.FromRgb(5, 6, 8));

        var chassis = new Rect(260, 22, 1400, 1036);
        DrawSoftDropShadow(dc, chassis, 18);

        var beigeGrad = new LinearGradientBrush(Color.FromRgb(208, 202, 188), Color.FromRgb(142, 136, 124), 90);
        dc.DrawRoundedRectangle(beigeGrad, new Pen(new SolidColorBrush(Color.FromRgb(92, 86, 78)), 3), chassis, 18, 18);
        dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 252, 244)), 2),
            new Point(chassis.Left + 20, chassis.Top + 2), new Point(chassis.Right - 20, chassis.Top + 2));

        var innerMask = new Rect(screen.X - 32, screen.Y - 26, screen.Width + 64, screen.Height + 52);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(28, 30, 34)), null, innerMask, 14, 14);
        DrawRecessedScreenBevel(dc, screen, radius, Color.FromRgb(54, 56, 64), Color.FromRgb(26, 28, 32), Color.FromRgb(10, 11, 14));

        // Front control door + green LED
        var door = new Rect(1350, 1012, 250, 28);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(152, 146, 134), Color.FromRgb(118, 112, 102), 90),
            new Pen(new SolidColorBrush(Color.FromRgb(78, 74, 66)), 1.5), door, 4, 4);
        DrawGlowingLed(dc, new Point(1572, 1026), 4.5, Color.FromRgb(75, 235, 110));
    }

    private static void DrawHandheldGameBoy(DrawingContext dc, Rect screen, double radius)
    {
        DrawAmbientBackdrop(dc, Color.FromRgb(22, 24, 30), Color.FromRgb(4, 5, 7));

        var shell = new Rect(560, 28, 800, 1024);
        DrawSoftDropShadow(dc, shell, 36);

        var shellGrad = new LinearGradientBrush(Color.FromRgb(218, 215, 204), Color.FromRgb(166, 162, 150), 90);
        dc.DrawRoundedRectangle(shellGrad, new Pen(new SolidColorBrush(Color.FromRgb(102, 98, 90)), 3), shell, 36, 36);

        var lens = new Rect(610, 74, 700, 622);
        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(94, 98, 108), Color.FromRgb(68, 72, 80), 90),
            new Pen(new SolidColorBrush(Color.FromRgb(42, 44, 52)), 2), lens, 18, 18);

        DrawGlowingLed(dc, new Point(638, 340), 5.5, Color.FromRgb(245, 55, 55));
        DrawRecessedScreenBevel(dc, screen, radius, Color.FromRgb(58, 60, 68), Color.FromRgb(28, 30, 36), Color.FromRgb(10, 11, 14));

        Draw3dDPad(dc, 699, 823, 106, 34, Color.FromRgb(42, 44, 50));
        Draw3dButton(dc, new Point(1175, 838), 26, Color.FromRgb(166, 36, 88));
        Draw3dButton(dc, new Point(1250, 798), 26, Color.FromRgb(166, 36, 88));

        var slotDark = new Pen(new SolidColorBrush(Color.FromRgb(96, 93, 86)), 5);
        for (int i = 0; i < 5; i++)
            dc.DrawLine(slotDark, new Point(1150 + i * 24, 970), new Point(1172 + i * 24, 934));
    }

    private static void DrawHandheldGba(DrawingContext dc, Rect screen, double radius)
    {
        DrawAmbientBackdrop(dc, Color.FromRgb(16, 18, 28), Color.FromRgb(4, 5, 8));

        var shell = new Rect(140, 140, 1640, 800);
        DrawSoftDropShadow(dc, shell, 96);

        var gbaGrad = new LinearGradientBrush(Color.FromRgb(82, 86, 158), Color.FromRgb(42, 44, 92), 90);
        dc.DrawRoundedRectangle(gbaGrad, new Pen(new SolidColorBrush(Color.FromRgb(26, 28, 64)), 3), shell, 96, 96);

        var lens = new Rect(445, 186, 1030, 688);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(28, 30, 38)), null, lens, 22, 22);
        DrawRecessedScreenBevel(dc, screen, radius, Color.FromRgb(46, 48, 58), Color.FromRgb(24, 26, 32), Color.FromRgb(10, 11, 14));

        DrawGlowingLed(dc, new Point(1515, 315), 5.5, Color.FromRgb(80, 235, 120));
        Draw3dDPad(dc, 297, 453, 106, 34, Color.FromRgb(176, 180, 192));
        Draw3dButton(dc, new Point(1600, 485), 26, Color.FromRgb(176, 180, 192));
        Draw3dButton(dc, new Point(1675, 440), 26, Color.FromRgb(176, 180, 192));
    }

    private static void DrawHandheldHorizontal(DrawingContext dc, Rect screen, double radius)
    {
        DrawAmbientBackdrop(dc, Color.FromRgb(18, 20, 24), Color.FromRgb(4, 5, 7));

        var shell = new Rect(180, 145, 1560, 790);
        DrawSoftDropShadow(dc, shell, 84);

        var darkGrad = new LinearGradientBrush(Color.FromRgb(56, 60, 70), Color.FromRgb(26, 28, 34), 90);
        dc.DrawRoundedRectangle(darkGrad, new Pen(new SolidColorBrush(Color.FromRgb(80, 86, 98)), 2), shell, 84, 84);

        var lens = new Rect(495, 192, 930, 696);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(18, 20, 24)), null, lens, 20, 20);
        DrawRecessedScreenBevel(dc, screen, radius, Color.FromRgb(42, 44, 52), Color.FromRgb(22, 24, 30), Color.FromRgb(8, 9, 12));

        DrawGlowingLed(dc, new Point(340, 300), 5.5, Color.FromRgb(245, 65, 65));
        Draw3dButton(dc, new Point(335, 520), 44, Color.FromRgb(70, 74, 84));
        Draw3dButton(dc, new Point(1560, 550), 24, Color.FromRgb(76, 80, 92));
        Draw3dButton(dc, new Point(1625, 500), 24, Color.FromRgb(76, 80, 92));
    }

    private static void DrawHandheldNds(DrawingContext dc, Rect screen, double radius)
    {
        DrawAmbientBackdrop(dc, Color.FromRgb(18, 20, 26), Color.FromRgb(4, 5, 7));

        var shell = new Rect(575, 42, 770, 996);
        DrawSoftDropShadow(dc, shell, 32);

        var ndsGrad = new LinearGradientBrush(Color.FromRgb(62, 66, 78), Color.FromRgb(30, 33, 40), 90);
        dc.DrawRoundedRectangle(ndsGrad, new Pen(new SolidColorBrush(Color.FromRgb(92, 98, 114)), 2), shell, 32, 32);

        DrawRecessedScreenBevel(dc, screen, radius, Color.FromRgb(46, 50, 58), Color.FromRgb(24, 26, 32), Color.FromRgb(10, 11, 14));

        dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(84, 88, 102), Color.FromRgb(56, 60, 70), 90),
            null, new Rect(565, 528, 790, 24), 8, 8);
        DrawGlowingLed(dc, new Point(1312, 540), 4.5, Color.FromRgb(80, 230, 120));
    }

    private static void DrawHandheldPsp(DrawingContext dc, Rect screen, double radius)
    {
        DrawAmbientBackdrop(dc, Color.FromRgb(14, 16, 22), Color.FromRgb(4, 5, 7));

        var shell = new Rect(110, 148, 1700, 784);
        DrawSoftDropShadow(dc, shell, 120);

        var pspGrad = new LinearGradientBrush(Color.FromRgb(40, 42, 52), Color.FromRgb(14, 15, 20), 90);
        dc.DrawRoundedRectangle(pspGrad, new Pen(new SolidColorBrush(Color.FromRgb(160, 166, 178)), 3), shell, 120, 120);

        DrawRecessedScreenBevel(dc, screen, radius, Color.FromRgb(34, 36, 42), Color.FromRgb(18, 20, 24), Color.FromRgb(8, 9, 12));

        DrawGlowingLed(dc, new Point(1710, 620), 5.5, Color.FromRgb(75, 235, 115));
        Draw3dDPad(dc, 250, 387, 94, 30, Color.FromRgb(58, 62, 72));
        Draw3dButton(dc, new Point(250, 560), 28, Color.FromRgb(54, 58, 68));
        Draw3dButton(dc, new Point(1670, 360), 19, Color.FromRgb(58, 62, 72));
        Draw3dButton(dc, new Point(1670, 444), 19, Color.FromRgb(58, 62, 72));
        Draw3dButton(dc, new Point(1628, 402), 19, Color.FromRgb(58, 62, 72));
        Draw3dButton(dc, new Point(1712, 402), 19, Color.FromRgb(58, 62, 72));
    }

    private static void DrawVirtualBoyVisor(DrawingContext dc, Rect screen, double radius)
    {
        DrawAmbientBackdrop(dc, Color.FromRgb(28, 8, 10), Color.FromRgb(5, 2, 3));

        var visor = new Rect(280, 110, 1360, 860);
        DrawSoftDropShadow(dc, visor, 42);

        var vbGrad = new LinearGradientBrush(Color.FromRgb(68, 18, 22), Color.FromRgb(22, 5, 7), 90);
        dc.DrawRoundedRectangle(vbGrad, new Pen(new SolidColorBrush(Color.FromRgb(145, 32, 40)), 2), visor, 42, 42);

        DrawRecessedScreenBevel(dc, screen, radius, Color.FromRgb(52, 14, 18), Color.FromRgb(26, 8, 10), Color.FromRgb(10, 3, 4));
    }
}

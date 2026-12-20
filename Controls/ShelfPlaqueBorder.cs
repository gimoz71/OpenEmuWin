using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace OpenEmuWin.Controls;

/// <summary>
/// Vintage notched antique-brass library nameplate with bevelled metallic rim
/// and 3D domed rivets, rendered purely with frozen WPF vector brushes.
/// </summary>
public class ShelfPlaqueBorder : Decorator
{
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(
            nameof(IsActive),
            typeof(bool),
            typeof(ShelfPlaqueBorder),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsHighTechProperty =
        DependencyProperty.Register(
            nameof(IsHighTech),
            typeof(bool),
            typeof(ShelfPlaqueBorder),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public bool IsHighTech
    {
        get => (bool)GetValue(IsHighTechProperty);
        set => SetValue(IsHighTechProperty, value);
    }

    private const double CornerCut = 4.0;
    private const double SideRivetSpace = 15.0;

    private static readonly LinearGradientBrush BrassBodyBrush = CreateFrozenMultiLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromRgb(118, 92, 58)),
        (0.16, Color.FromRgb(92, 70, 42)),
        (0.55, Color.FromRgb(74, 55, 33)),
        (0.88, Color.FromRgb(56, 41, 24)),
        (1.00, Color.FromRgb(46, 33, 19)));

    private static readonly LinearGradientBrush BrassSheenBrush = CreateFrozenMultiLinear(
        new Point(0, 0), new Point(1, 0),
        (0.00, Color.FromArgb(40, 0, 0, 0)),
        (0.18, Color.FromArgb(26, 255, 226, 174)),
        (0.50, Color.FromArgb(14, 255, 232, 188)),
        (0.82, Color.FromArgb(26, 255, 226, 174)),
        (1.00, Color.FromArgb(45, 0, 0, 0)));

    private static readonly LinearGradientBrush OuterBevelBrush = CreateFrozenMultiLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromRgb(186, 152, 98)),
        (0.35, Color.FromRgb(138, 108, 66)),
        (0.75, Color.FromRgb(92, 69, 40)),
        (1.00, Color.FromRgb(64, 46, 26)));

    private static readonly LinearGradientBrush OuterBevelActiveBrush = CreateFrozenMultiLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromRgb(236, 198, 128)),
        (0.50, Color.FromRgb(188, 148, 86)),
        (1.00, Color.FromRgb(118, 88, 48)));

    private static readonly Pen OuterBevelPen = CreateFrozenPenBrush(OuterBevelBrush, 1.15);
    private static readonly Pen OuterBevelActivePen = CreateFrozenPenBrush(OuterBevelActiveBrush, 1.15);
    private static readonly Pen InnerHighlightPen = CreateFrozenPen(Color.FromArgb(72, 255, 232, 186), 0.75);

    private static Pen CreateFrozenPenBrush(Brush brush, double t)
    {
        var p = new Pen(brush, t);
        p.Freeze();
        return p;
    }
    private static readonly SolidColorBrush PlaqueShadowBrush = CreateFrozenSolid(Color.FromArgb(145, 8, 4, 2));
    private static readonly SolidColorBrush RivetShadowBrush = CreateFrozenSolid(Color.FromArgb(170, 18, 12, 6));
    private static readonly RadialGradientBrush RivetDomeBrush = CreateFrozenRivetBrush();

    // Hi-Tech matte dark gunmetal / anodized charcoal plaque matching the mockup
    private static readonly LinearGradientBrush TechBodyBrush = CreateFrozenMultiLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromArgb(245, 50, 56, 62)),
        (0.18, Color.FromArgb(245, 42, 47, 53)),
        (0.82, Color.FromArgb(248, 34, 39, 44)),
        (1.00, Color.FromArgb(250, 29, 33, 38)));
    private static readonly LinearGradientBrush TechSheenBrush = CreateFrozenMultiLinear(
        new Point(0, 0), new Point(1, 0),
        (0.00, Color.FromArgb(18, 0, 0, 0)),
        (0.25, Color.FromArgb(8, 200, 220, 236)),
        (0.50, Color.FromArgb(4, 210, 228, 240)),
        (0.75, Color.FromArgb(8, 200, 220, 236)),
        (1.00, Color.FromArgb(18, 0, 0, 0)));
    private static readonly Pen TechBevelPen = CreateFrozenPenBrush(CreateFrozenMultiLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromRgb(92, 102, 112)),
        (0.45, Color.FromRgb(64, 72, 80)),
        (1.00, Color.FromRgb(38, 44, 50))), 1.0);
    private static readonly Pen TechBevelActivePen = CreateFrozenPenBrush(CreateFrozenMultiLinear(
        new Point(0, 0), new Point(0, 1),
        (0.00, Color.FromRgb(148, 214, 242)),
        (0.50, Color.FromRgb(88, 168, 212)),
        (1.00, Color.FromRgb(52, 112, 152))), 1.0);
    private static readonly Pen TechInnerHighlightPen = CreateFrozenPen(Color.FromArgb(20, 210, 226, 238), 0.75);
    private static readonly RadialGradientBrush TechPinBrush = CreateFrozenTechPinBrush();

    private static RadialGradientBrush CreateFrozenTechPinBrush()
    {
        var gsc = new GradientStopCollection
        {
            new GradientStop(Color.FromRgb(166, 178, 188), 0.00),
            new GradientStop(Color.FromRgb(96, 106, 116), 0.48),
            new GradientStop(Color.FromRgb(42, 48, 54), 0.88),
            new GradientStop(Color.FromRgb(24, 28, 32), 1.00)
        };
        var b = new RadialGradientBrush(gsc)
        {
            Center = new Point(0.35, 0.32),
            GradientOrigin = new Point(0.32, 0.28),
            RadiusX = 0.65,
            RadiusY = 0.65
        };
        b.Freeze();
        return b;
    }

    private static SolidColorBrush CreateFrozenSolid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen CreateFrozenPen(Color c, double t)
    {
        var p = new Pen(CreateFrozenSolid(c), t);
        p.Freeze();
        return p;
    }

    private static LinearGradientBrush CreateFrozenMultiLinear(Point start, Point end, params (double offset, Color color)[] stops)
    {
        var gsc = new GradientStopCollection();
        foreach (var (offset, color) in stops)
            gsc.Add(new GradientStop(color, offset));
        var b = new LinearGradientBrush(gsc, start, end);
        b.Freeze();
        return b;
    }

    private static RadialGradientBrush CreateFrozenRivetBrush()
    {
        var gsc = new GradientStopCollection
        {
            new GradientStop(Color.FromRgb(236, 206, 150), 0.00),
            new GradientStop(Color.FromRgb(168, 134, 82), 0.45),
            new GradientStop(Color.FromRgb(92, 68, 38), 0.85),
            new GradientStop(Color.FromRgb(48, 34, 18), 1.00)
        };
        var b = new RadialGradientBrush(gsc)
        {
            Center = new Point(0.35, 0.32),
            GradientOrigin = new Point(0.32, 0.28),
            RadiusX = 0.65,
            RadiusY = 0.65
        };
        b.Freeze();
        return b;
    }

    private static StreamGeometry BuildNotchedRectGeometry(Rect r, double cut)
    {
        double c = Math.Min(cut, Math.Min(r.Width, r.Height) * 0.28);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(r.Left + c, r.Top), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(r.Right - c, r.Top), true, false);
            ctx.ArcTo(new Point(r.Right, r.Top + c), new Size(c, c), 0, false, SweepDirection.Counterclockwise, true, false);
            ctx.LineTo(new Point(r.Right, r.Bottom - c), true, false);
            ctx.ArcTo(new Point(r.Right - c, r.Bottom), new Size(c, c), 0, false, SweepDirection.Counterclockwise, true, false);
            ctx.LineTo(new Point(r.Left + c, r.Bottom), true, false);
            ctx.ArcTo(new Point(r.Left, r.Bottom - c), new Size(c, c), 0, false, SweepDirection.Counterclockwise, true, false);
            ctx.LineTo(new Point(r.Left, r.Top + c), true, false);
            ctx.ArcTo(new Point(r.Left + c, r.Top), new Size(c, c), 0, false, SweepDirection.Counterclockwise, true, false);
        }
        geo.Freeze();
        return geo;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child == null)
            return new Size(SideRivetSpace * 2, 24);

        double innerMaxW = Math.Max(0, constraint.Width - SideRivetSpace * 2);
        Child.Measure(new Size(innerMaxW, constraint.Height));
        return new Size(Child.DesiredSize.Width + SideRivetSpace * 2, Math.Max(22, Child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        if (Child != null)
        {
            double innerW = Math.Max(0, arrangeSize.Width - SideRivetSpace * 2);
            Child.Arrange(new Rect(SideRivetSpace, 0, innerW, arrangeSize.Height));
        }
        return arrangeSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = RenderSize.Width;
        double h = RenderSize.Height;
        if (w <= 4 || h <= 4) return;

        double cy = h * 0.5;
        double rxLeft = 7.5;
        double rxRight = w - 7.5;

        if (IsHighTech)
        {
            // Sleek brushed gunmetal / smoked-glass bevelled badge
            dc.DrawRoundedRectangle(PlaqueShadowBrush, null, new Rect(0, 1.5, w, h), 3.5, 3.5);
            var outerRect = new Rect(0.5, 0.5, w - 1.0, h - 1.0);
            dc.DrawRoundedRectangle(TechBodyBrush, IsActive ? TechBevelActivePen : TechBevelPen, outerRect, 3.5, 3.5);
            dc.DrawRoundedRectangle(TechSheenBrush, null, outerRect, 3.5, 3.5);
            if (w > 10 && h > 10)
                dc.DrawRoundedRectangle(null, TechInnerHighlightPen, new Rect(1.75, 1.75, w - 3.5, h - 3.5), 2.5, 2.5);

            const double tr = 2.0;
            dc.DrawEllipse(RivetShadowBrush, null, new Point(rxLeft, cy + 0.6), tr + 0.35, tr + 0.35);
            dc.DrawEllipse(TechPinBrush, null, new Point(rxLeft, cy), tr, tr);
            dc.DrawEllipse(RivetShadowBrush, null, new Point(rxRight, cy + 0.6), tr + 0.35, tr + 0.35);
            dc.DrawEllipse(TechPinBrush, null, new Point(rxRight, cy), tr, tr);
            return;
        }

        // 1. Subtle recessed drop shadow beneath the antique-brass plaque
        var shadowGeo = BuildNotchedRectGeometry(new Rect(0, 1.5, w, h), CornerCut);
        dc.DrawGeometry(PlaqueShadowBrush, null, shadowGeo);

        // 2. Main machined antique-brass body + brushed horizontal sheen
        var brassRect = new Rect(0.5, 0.5, w - 1.0, h - 1.0);
        var outerGeo = BuildNotchedRectGeometry(brassRect, CornerCut);
        dc.DrawGeometry(BrassBodyBrush, IsActive ? OuterBevelActivePen : OuterBevelPen, outerGeo);
        dc.DrawGeometry(BrassSheenBrush, null, outerGeo);

        // 3. Fine inner recessed groove highlight
        if (w > 10 && h > 10)
        {
            var innerGeo = BuildNotchedRectGeometry(new Rect(2.0, 2.0, w - 4.0, h - 4.0), Math.Max(1.8, CornerCut - 1.2));
            dc.DrawGeometry(null, InnerHighlightPen, innerGeo);
        }

        // 4. 3D domed antique-brass screws/rivets on left and right sides
        const double r = 2.4;

        dc.DrawEllipse(RivetShadowBrush, null, new Point(rxLeft, cy + 0.7), r + 0.4, r + 0.4);
        dc.DrawEllipse(RivetDomeBrush, null, new Point(rxLeft, cy), r, r);

        dc.DrawEllipse(RivetShadowBrush, null, new Point(rxRight, cy + 0.7), r + 0.4, r + 0.4);
        dc.DrawEllipse(RivetDomeBrush, null, new Point(rxRight, cy), r, r);
    }
}

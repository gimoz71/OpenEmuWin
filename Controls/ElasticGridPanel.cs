using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenEmuWin.Controls;

/// <summary>
/// Responsive fixed-item-width grid panel that distributes horizontal space smoothly
/// across columns (CSS space-between when rows can fill, left-aligned minimum gap when fewer items exist).
/// Eliminates WrapPanel resize lag and right-hand margin gaps on odd pixel widths and Maximize/Restore.
/// Also supports a wooden bookshelf rendering mode (Variant B: dark walnut shelves) whose shelf
/// ledges are derived directly from the arranged row coordinates to guarantee pixel-exact alignment
/// across window resizes, zoom changes, and DPI scales.
/// </summary>
public class ElasticGridPanel : Panel
{
    public static readonly DependencyProperty ItemWidthProperty =
        DependencyProperty.Register(
            nameof(ItemWidth),
            typeof(double),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata(190.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinHorizontalGapProperty =
        DependencyProperty.Register(
            nameof(MinHorizontalGap),
            typeof(double),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VerticalGapProperty =
        DependencyProperty.Register(
            nameof(VerticalGap),
            typeof(double),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ContentPaddingProperty =
        DependencyProperty.Register(
            nameof(ContentPadding),
            typeof(Thickness),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata(new Thickness(0), FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsShelfModeProperty =
        DependencyProperty.Register(
            nameof(IsShelfMode),
            typeof(bool),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShelfSlotHeightProperty =
        DependencyProperty.Register(
            nameof(ShelfSlotHeight),
            typeof(double),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata(165.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShelfThemeProperty =
        DependencyProperty.Register(
            nameof(ShelfTheme),
            typeof(string),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata("walnut", FrameworkPropertyMetadataOptions.AffectsRender));

    public double ItemWidth
    {
        get => (double)GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double MinHorizontalGap
    {
        get => (double)GetValue(MinHorizontalGapProperty);
        set => SetValue(MinHorizontalGapProperty, value);
    }

    public double VerticalGap
    {
        get => (double)GetValue(VerticalGapProperty);
        set => SetValue(VerticalGapProperty, value);
    }

    public Thickness ContentPadding
    {
        get => (Thickness)GetValue(ContentPaddingProperty);
        set => SetValue(ContentPaddingProperty, value);
    }

    public bool IsShelfMode
    {
        get => (bool)GetValue(IsShelfModeProperty);
        set => SetValue(IsShelfModeProperty, value);
    }

    public double ShelfSlotHeight
    {
        get => (double)GetValue(ShelfSlotHeightProperty);
        set => SetValue(ShelfSlotHeightProperty, value);
    }

    public string ShelfTheme
    {
        get => (string)GetValue(ShelfThemeProperty);
        set => SetValue(ShelfThemeProperty, value);
    }

    // Exact row coordinates recorded during ArrangeOverride so OnRender never drifts
    private readonly List<(double Y, double Height)> _arrangedRows = new();

    private static ImageBrush? _shelfFrontBrush;
    private static readonly LinearGradientBrush ShelfTopLedgeBrush = CreateFrozenMultiLinear(
        (0.00, Color.FromRgb(26, 16, 10)),
        (0.20, Color.FromRgb(46, 30, 19)),
        (0.75, Color.FromRgb(82, 54, 34)),
        (0.95, Color.FromRgb(106, 72, 46)),
        (1.00, Color.FromRgb(64, 42, 26)));
    private static readonly LinearGradientBrush ShelfUndersideShadowBrush = CreateFrozenMultiLinear(
        (0.00, Color.FromArgb(222, 4, 2, 1)),
        (0.18, Color.FromArgb(160, 5, 2, 1)),
        (0.45, Color.FromArgb(88, 6, 3, 1)),
        (0.76, Color.FromArgb(30, 6, 3, 1)),
        (1.00, Color.FromArgb(0, 6, 3, 1)));
    private static readonly LinearGradientBrush TopCavityShadowBrush = CreateFrozenMultiLinear(
        (0.00, Color.FromArgb(190, 4, 2, 1)),
        (0.35, Color.FromArgb(95, 5, 2, 1)),
        (0.75, Color.FromArgb(28, 6, 3, 1)),
        (1.00, Color.FromArgb(0, 6, 3, 1)));
    private static readonly LinearGradientBrush ShelfTopBevelBrush = CreateFrozenLinear(
        Color.FromArgb(115, 255, 224, 184), Color.FromArgb(0, 255, 224, 184));
    private static readonly LinearGradientBrush LeftVignetteBrush = CreateFrozenMultiHorizontal(
        (0.00, Color.FromArgb(195, 4, 2, 1)),
        (0.35, Color.FromArgb(92, 5, 2, 1)),
        (0.72, Color.FromArgb(24, 6, 3, 1)),
        (1.00, Color.FromArgb(0, 6, 3, 1)));
    private static readonly LinearGradientBrush RightVignetteBrush = CreateFrozenMultiHorizontal(
        (0.00, Color.FromArgb(0, 6, 3, 1)),
        (0.28, Color.FromArgb(24, 6, 3, 1)),
        (0.65, Color.FromArgb(92, 5, 2, 1)),
        (1.00, Color.FromArgb(195, 4, 2, 1)));
    private static readonly Pen ShelfBackCreasePen = CreateFrozenPen(Color.FromArgb(135, 10, 5, 2), 1.5);
    private static readonly Pen ShelfContactShadowPen = CreateFrozenPen(Color.FromArgb(175, 0, 0, 0), 2.5);
    private static readonly Pen ShelfBottomEdgePen = CreateFrozenPen(Color.FromArgb(195, 10, 5, 2), 1.5);
    private static readonly Pen ShelfTopHighlightPen = CreateFrozenPen(Color.FromArgb(98, 240, 196, 148), 1.0);

    // Refined matte frosted smoked-glass shelf matching the mockup's low-contrast silky finish
    private static readonly LinearGradientBrush TechTopLedgeBrush = CreateFrozenMultiLinear(
        (0.00, Color.FromArgb(140, 102, 112, 120)), // Soft subtle back glass edge
        (0.08, Color.FromArgb(128, 72, 81, 89)),
        (0.65, Color.FromArgb(132, 78, 87, 95)),
        (0.94, Color.FromArgb(148, 92, 102, 110)),
        (1.00, Color.FromArgb(172, 118, 129, 138))); // Muted silky front lip (no harsh white!)
    private static readonly LinearGradientBrush TechFrontGlassBrush = CreateFrozenMultiLinear(
        (0.00, Color.FromArgb(182, 108, 119, 128)), // Smooth continuation of front lip
        (0.07, Color.FromArgb(156, 66, 76, 84)),
        (0.42, Color.FromArgb(154, 64, 76, 86)),
        (0.70, Color.FromArgb(166, 78, 104, 118)),  // Soft upward neon diffusion inside frosted glass
        (0.88, Color.FromArgb(182, 102, 144, 162)), // Stronger misty ice-cyan scatter
        (1.00, Color.FromArgb(206, 138, 192, 214))); // Luminous bottom edge right above the LED strip
    private static readonly LinearGradientBrush TechLedHaloBrush = CreateFrozenMultiLinear(
        (0.00, Color.FromArgb(165, 176, 232, 248)),
        (0.32, Color.FromArgb(95, 134, 210, 236)),
        (0.72, Color.FromArgb(34, 96, 174, 208)),
        (1.00, Color.FromArgb(0, 82, 158, 194)));
    private static readonly LinearGradientBrush TechLedGlowBrush = CreateFrozenMultiLinear(
        (0.00, Color.FromArgb(136, 122, 198, 228)),
        (0.18, Color.FromArgb(88, 98, 172, 206)),
        (0.42, Color.FromArgb(46, 76, 144, 178)),
        (0.72, Color.FromArgb(18, 60, 118, 152)),
        (1.00, Color.FromArgb(0, 52, 108, 142)));
    private static readonly LinearGradientBrush TechTopCavityGlowBrush = CreateFrozenMultiLinear(
        (0.00, Color.FromArgb(105, 122, 198, 228)),
        (0.22, Color.FromArgb(62, 98, 172, 206)),
        (0.52, Color.FromArgb(28, 76, 144, 178)),
        (0.82, Color.FromArgb(10, 60, 118, 152)),
        (1.00, Color.FromArgb(0, 52, 108, 142)));
    private static readonly LinearGradientBrush TechLedStripBrush = CreateFrozenMultiHorizontal(
        (0.00, Color.FromArgb(160, 172, 228, 246)),
        (0.10, Color.FromArgb(225, 204, 242, 252)),
        (0.50, Color.FromArgb(245, 224, 248, 255)),
        (0.90, Color.FromArgb(225, 204, 242, 252)),
        (1.00, Color.FromArgb(160, 172, 228, 246)));
    private static readonly Pen TechBackCreasePen = CreateFrozenPen(Color.FromArgb(72, 18, 24, 30), 1.0);
    private static readonly Pen TechTopHighlightPen = CreateFrozenPen(Color.FromArgb(95, 168, 180, 190), 1.0);
    private static readonly Pen TechBottomRefractionPen = CreateFrozenPen(Color.FromArgb(80, 140, 196, 218), 0.85);

    private static LinearGradientBrush CreateFrozenMultiLinear(params (double offset, Color color)[] stops)
    {
        var gsc = new GradientStopCollection();
        foreach (var (offset, color) in stops)
            gsc.Add(new GradientStop(color, offset));
        var b = new LinearGradientBrush(gsc, new Point(0, 0), new Point(0, 1));
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush CreateFrozenMultiHorizontal(params (double offset, Color color)[] stops)
    {
        var gsc = new GradientStopCollection();
        foreach (var (offset, color) in stops)
            gsc.Add(new GradientStop(color, offset));
        var b = new LinearGradientBrush(gsc, new Point(0, 0), new Point(1, 0));
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush CreateFrozenLinear(Color top, Color bottom)
    {
        var b = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        b.Freeze();
        return b;
    }

    private static LinearGradientBrush CreateFrozenHorizontal(Color left, Color right)
    {
        var b = new LinearGradientBrush(left, right, new Point(0, 0), new Point(1, 0));
        b.Freeze();
        return b;
    }

    private static Pen CreateFrozenPen(Color color, double thickness)
    {
        var br = new SolidColorBrush(color);
        br.Freeze();
        var p = new Pen(br, thickness);
        p.Freeze();
        return p;
    }

    private static ImageBrush? GetShelfFrontBrush()
    {
        if (_shelfFrontBrush != null) return _shelfFrontBrush;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/Assets/Shelf/walnut_shelf.png", UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();

            var brush = new ImageBrush(bmp)
            {
                TileMode = TileMode.Tile,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 512, 36),
                Stretch = Stretch.Fill
            };
            brush.Freeze();
            _shelfFrontBrush = brush;
        }
        catch
        {
            return null;
        }
        return _shelfFrontBrush;
    }

    internal static int ComputeColumns(double availWidth, double itemWidth, double minGap)
    {
        if (double.IsNaN(availWidth) || double.IsInfinity(availWidth) || availWidth <= itemWidth)
            return 1;

        double stride = Math.Max(1.0, itemWidth + Math.Max(0.0, minGap));
        return Math.Max(1, (int)Math.Floor((availWidth + Math.Max(0.0, minGap) + 0.001) / stride));
    }

    private List<UIElement> GetVisibleChildren()
    {
        var visible = new List<UIElement>(InternalChildren.Count);
        foreach (UIElement child in InternalChildren)
        {
            if (child == null) continue;
            if (child.Visibility == Visibility.Collapsed)
            {
                child.Measure(new Size(0, 0));
                continue;
            }
            visible.Add(child);
        }
        return visible;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double itemW = Math.Max(1.0, ItemWidth);
        double minGap = Math.Max(0.0, MinHorizontalGap);
        double vGap = Math.Max(0.0, VerticalGap);
        Thickness pad = ContentPadding;

        var visible = GetVisibleChildren();
        int count = visible.Count;

        bool infiniteWidth = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width);
        double availW = infiniteWidth
            ? Math.Max(itemW + pad.Left + pad.Right, count * itemW + Math.Max(0, count - 1) * minGap + pad.Left + pad.Right)
            : Math.Max(0.0, availableSize.Width);

        if (count == 0)
            return new Size(infiniteWidth ? pad.Left + pad.Right : availableSize.Width, pad.Top + pad.Bottom);

        double innerW = Math.Max(itemW, availW - pad.Left - pad.Right);
        int cols = ComputeColumns(innerW, itemW, minGap);
        var childConstraint = new Size(itemW, double.PositiveInfinity);

        double totalHeight = 0.0;
        double rowHeight = 0.0;
        int col = 0;
        int rowCount = 0;

        for (int i = 0; i < count; i++)
        {
            UIElement child = visible[i];
            child.Measure(childConstraint);
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
            col++;

            if (col == cols || i == count - 1)
            {
                totalHeight += rowHeight;
                rowCount++;
                rowHeight = 0.0;
                col = 0;
            }
        }

        if (rowCount > 1)
            totalHeight += (rowCount - 1) * vGap;

        return new Size(infiniteWidth ? availW : availableSize.Width, totalHeight + pad.Top + pad.Bottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _arrangedRows.Clear();

        double itemW = Math.Max(1.0, ItemWidth);
        double minGap = Math.Max(0.0, MinHorizontalGap);
        double vGap = Math.Max(0.0, VerticalGap);
        Thickness pad = ContentPadding;

        var visible = new List<UIElement>(InternalChildren.Count);
        foreach (UIElement child in InternalChildren)
        {
            if (child == null || child.Visibility == Visibility.Collapsed)
                continue;
            visible.Add(child);
        }

        int count = visible.Count;
        if (count == 0)
        {
            InvalidateVisual();
            return finalSize;
        }

        double innerW = Math.Max(itemW, finalSize.Width - pad.Left - pad.Right);
        int cols = ComputeColumns(innerW, itemW, minGap);

        bool distributeAcrossRow = cols >= 2 && count >= cols;
        double gap = distributeAcrossRow
            ? Math.Max(minGap, (innerW - cols * itemW) / (cols - 1))
            : minGap;

        double y = pad.Top;
        int index = 0;

        while (index < count)
        {
            int rowItems = Math.Min(cols, count - index);
            double rowHeight = 0.0;
            for (int c = 0; c < rowItems; c++)
                rowHeight = Math.Max(rowHeight, visible[index + c].DesiredSize.Height);

            _arrangedRows.Add((y, rowHeight));

            for (int c = 0; c < rowItems; c++)
            {
                double x = (distributeAcrossRow && c == cols - 1)
                    ? pad.Left + Math.Max(0.0, innerW - itemW)
                    : pad.Left + c * (itemW + gap);
                visible[index + c].Arrange(new Rect(x, y, itemW, rowHeight));
            }

            y += rowHeight + vGap;
            index += rowItems;
        }

        InvalidateVisual();
        return finalSize;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (!IsShelfMode || RenderSize.Width <= 1 || RenderSize.Height <= 1)
            return;

        double w = RenderSize.Width;
        double h = RenderSize.Height;

        bool highTech = string.Equals(ShelfTheme, "hightech", StringComparison.OrdinalIgnoreCase);

        const double frontMargin = 8.0; // Recesses covers 8px onto the shelf surface
        const double ledgeHeight = 32.0; // 24px behind cover base + 8px visible in front
        const double plankHeight = 36.0;
        const double shadowHeight = 104.0;

        if (highTech)
        {
            // Soft diffused overhead light wash for the first row (matching the LED shelves below)
            dc.DrawRectangle(TechTopCavityGlowBrush, null, new Rect(0, 0, w, Math.Min(120.0, h)));

            const double ledGlowH = 135.0;

            foreach (var (rowY, _) in _arrangedRows)
            {
                double frontEdgeY = Math.Round(rowY + ShelfSlotHeight + frontMargin);

                // 1. Matte frosted smoked-glass top plane with subtle back edge
                dc.DrawRectangle(TechTopLedgeBrush, null, new Rect(0, frontEdgeY - ledgeHeight, w, ledgeHeight + 1));
                dc.DrawLine(TechBackCreasePen, new Point(0, frontEdgeY - ledgeHeight + 0.5), new Point(w, frontEdgeY - ledgeHeight + 0.5));

                // 2. Wide, smooth downward LED wash across the brushed aluminum wall below the shelf
                dc.DrawRectangle(TechLedGlowBrush, null, new Rect(0, frontEdgeY + plankHeight + 1, w, ledGlowH));

                // 3. Monolithic frosted glass front edge (single soft muted front lip — zero harsh white band)
                dc.DrawRectangle(TechFrontGlassBrush, null, new Rect(0, frontEdgeY + 1, w, plankHeight));
                dc.DrawLine(TechTopHighlightPen, new Point(0, frontEdgeY + 1.0), new Point(w, frontEdgeY + 1.0));
                dc.DrawLine(TechBottomRefractionPen, new Point(0, frontEdgeY + plankHeight + 0.5), new Point(w, frontEdgeY + plankHeight + 0.5));

                // 4. Crisp LED strip flush beneath the glass edge with downward-only bloom halo
                dc.DrawRectangle(TechLedHaloBrush, null, new Rect(0, frontEdgeY + plankHeight + 1.0, w, 6.0));
                dc.DrawRectangle(TechLedStripBrush, null, new Rect(0, frontEdgeY + plankHeight + 0.8, w, 1.8));
            }
        }
        else
        {
            var shelfBrush = GetShelfFrontBrush();
            Brush fallbackFront = shelfBrush ?? (Brush)new SolidColorBrush(Color.FromRgb(72, 48, 30));

            // Top cabinet recess shadow so the first row sits inside the bookcase cavity
            dc.DrawRectangle(TopCavityShadowBrush, null, new Rect(0, 0, w, Math.Min(68.0, h)));

            // Draw every shelf derived strictly from ArrangeOverride's exact row coordinates
            foreach (var (rowY, _) in _arrangedRows)
            {
                double frontEdgeY = Math.Round(rowY + ShelfSlotHeight + frontMargin);

                // 1. Top perspective wooden ledge surface (extends behind and 8px in front of covers)
                dc.DrawRectangle(ShelfTopLedgeBrush, null, new Rect(0, frontEdgeY - ledgeHeight, w, ledgeHeight + 1));
                dc.DrawLine(ShelfBackCreasePen, new Point(0, frontEdgeY - ledgeHeight + 0.5), new Point(w, frontEdgeY - ledgeHeight + 0.5));

                // 2. Diffused overhead ambient occlusion cast beneath the shelf onto the back wall below
                dc.DrawRectangle(ShelfUndersideShadowBrush, null, new Rect(0, frontEdgeY + plankHeight, w, shadowHeight));

                // 3. Front thick walnut plank (TranslateTransform anchors texture Y=0 to the plank top edge!)
                dc.PushTransform(new TranslateTransform(0, frontEdgeY + 1));
                dc.DrawRectangle(fallbackFront, null, new Rect(0, 0, w, plankHeight));
                dc.Pop();
                dc.DrawRectangle(ShelfTopBevelBrush, null, new Rect(0, frontEdgeY + 1, w, 5.0));
                dc.DrawLine(ShelfTopHighlightPen, new Point(0, frontEdgeY + 1.5), new Point(w, frontEdgeY + 1.5));
                dc.DrawLine(ShelfBottomEdgePen, new Point(0, frontEdgeY + plankHeight + 0.5), new Point(w, frontEdgeY + plankHeight + 0.5));
            }
        }

        // Deeper side wall vignettes to recess the bookcase inside the dark app frame
        double vigW = Math.Min(64.0, w * 0.10);
        dc.DrawRectangle(LeftVignetteBrush, null, new Rect(0, 0, vigW, h));
        dc.DrawRectangle(RightVignetteBrush, null, new Rect(w - vigW, 0, vigW, h));
    }
}

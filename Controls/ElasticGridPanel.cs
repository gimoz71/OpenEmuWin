using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace OpenEmuWin.Controls;

/// <summary>
/// Responsive fixed-item-width grid panel that distributes horizontal space smoothly
/// across columns (CSS space-between when rows can fill, left-aligned minimum gap when fewer items exist).
/// Eliminates WrapPanel resize lag and right-hand margin gaps on odd pixel widths and Maximize/Restore.
/// </summary>
public class ElasticGridPanel : Panel
{
    public static readonly DependencyProperty ItemWidthProperty =
        DependencyProperty.Register(
            nameof(ItemWidth),
            typeof(double),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata(190.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty MinHorizontalGapProperty =
        DependencyProperty.Register(
            nameof(MinHorizontalGap),
            typeof(double),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty VerticalGapProperty =
        DependencyProperty.Register(
            nameof(VerticalGap),
            typeof(double),
            typeof(ElasticGridPanel),
            new FrameworkPropertyMetadata(20.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange));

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

        var visible = GetVisibleChildren();
        int count = visible.Count;

        bool infiniteWidth = double.IsInfinity(availableSize.Width) || double.IsNaN(availableSize.Width);
        double availW = infiniteWidth
            ? Math.Max(itemW, count * itemW + Math.Max(0, count - 1) * minGap)
            : Math.Max(0.0, availableSize.Width);

        if (count == 0)
            return new Size(infiniteWidth ? 0.0 : availableSize.Width, 0.0);

        int cols = ComputeColumns(availW, itemW, minGap);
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

        return new Size(infiniteWidth ? availW : availableSize.Width, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double itemW = Math.Max(1.0, ItemWidth);
        double minGap = Math.Max(0.0, MinHorizontalGap);
        double vGap = Math.Max(0.0, VerticalGap);

        var visible = new List<UIElement>(InternalChildren.Count);
        foreach (UIElement child in InternalChildren)
        {
            if (child == null || child.Visibility == Visibility.Collapsed)
                continue;
            visible.Add(child);
        }

        int count = visible.Count;
        if (count == 0)
            return finalSize;

        double w = Math.Max(itemW, finalSize.Width);
        int cols = ComputeColumns(w, itemW, minGap);

        bool distributeAcrossRow = cols >= 2 && count >= cols;
        double gap = distributeAcrossRow
            ? Math.Max(minGap, (w - cols * itemW) / (cols - 1))
            : minGap;

        double y = 0.0;
        int index = 0;

        while (index < count)
        {
            int rowItems = Math.Min(cols, count - index);
            double rowHeight = 0.0;
            for (int c = 0; c < rowItems; c++)
                rowHeight = Math.Max(rowHeight, visible[index + c].DesiredSize.Height);

            for (int c = 0; c < rowItems; c++)
            {
                double x = (distributeAcrossRow && c == cols - 1)
                    ? Math.Max(0.0, w - itemW)
                    : c * (itemW + gap);
                visible[index + c].Arrange(new Rect(x, y, itemW, rowHeight));
            }

            y += rowHeight + vGap;
            index += rowItems;
        }

        return finalSize;
    }
}

using System.Windows;
using System.Windows.Controls;

namespace CineBook.Controls;

/// <summary>Lưới tự chia cột theo chiều rộng: các ô rộng bằng nhau và lấp kín hàng.</summary>
public class AutoColumnPanel : Panel
{
    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
        nameof(MinColumnWidth), typeof(double), typeof(AutoColumnPanel),
        new FrameworkPropertyMetadata(250.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinColumnWidth
    {
        get => (double)GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    private (int Columns, double Width) Layout(double available)
    {
        if (double.IsInfinity(available)) available = MinColumnWidth * Math.Max(1, InternalChildren.Count);
        var columns = Math.Max(1, (int)(available / MinColumnWidth));
        return (columns, available / columns);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (columns, width) = Layout(availableSize.Width);
        double total = 0, row = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            child.Measure(new Size(width, double.PositiveInfinity));
            row = Math.Max(row, child.DesiredSize.Height);
            if (i % columns != columns - 1 && i != InternalChildren.Count - 1) continue;
            total += row;
            row = 0;
        }
        return new Size(columns * width, total);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, width) = Layout(finalSize.Width);
        double top = 0;
        for (var start = 0; start < InternalChildren.Count; start += columns)
        {
            var count = Math.Min(columns, InternalChildren.Count - start);
            double height = 0;
            for (var i = 0; i < count; i++) height = Math.Max(height, InternalChildren[start + i].DesiredSize.Height);
            for (var i = 0; i < count; i++) InternalChildren[start + i].Arrange(new Rect(i * width, top, width, height));
            top += height;
        }
        return finalSize;
    }
}

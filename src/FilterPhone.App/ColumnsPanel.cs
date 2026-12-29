using System.Windows;
using System.Windows.Controls;

namespace FilterPhone.App;

/// <summary>Cards in columns of equal width, as many as fit; the cards of a row have the same height.</summary>
public sealed class ColumnsPanel : Panel
{
    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(nameof(MinColumnWidth), typeof(double),
        typeof(ColumnsPanel), new FrameworkPropertyMetadata(220.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(nameof(Gap), typeof(double),
        typeof(ColumnsPanel), new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinColumnWidth
    {
        get => (double)GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? MinColumnWidth * Math.Max(1, InternalChildren.Count) : availableSize.Width;
        var (_, column) = Columns(width);
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(column, double.PositiveInfinity));
        }
        var rows = Rows(width).ToList();
        return new Size(width, rows.Sum(r => r.Height) + (Gap * Math.Max(0, rows.Count - 1)));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (_, column) = Columns(finalSize.Width);
        var y = 0.0;
        foreach (var (cards, height) in Rows(finalSize.Width))
        {
            for (var i = 0; i < cards.Length; i++)
            {
                cards[i].Arrange(new Rect(i * (column + Gap), y, column, height));
            }
            y += height + Gap;
        }
        return finalSize;
    }

    private (int Count, double Width) Columns(double width)
    {
        var count = Math.Max(1, (int)((width + Gap) / (MinColumnWidth + Gap)));
        return (count, Math.Max(0, (width - (Gap * (count - 1))) / count));
    }

    private IEnumerable<(UIElement[] Cards, double Height)> Rows(double width) =>
        InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).Chunk(Columns(width).Count)
            .Select(row => (row, row.Max(c => c.DesiredSize.Height)));
}

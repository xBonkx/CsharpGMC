using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

/// <summary>
/// Children of one row share its width equally, but none gets narrower than its content:
/// the QBoxLayout rule of the Python sidebar, where both actions have stretch 1 and the
/// minimum size hint bounds the share.
/// </summary>
public sealed class StretchPairPanel : Panel
{
    public static readonly DependencyProperty GapProperty = DependencyProperty.Register(
        nameof(Gap), typeof(double), typeof(StretchPairPanel),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private double[] _minimums = [];

    /// <summary>Content widths of the last measure: the lower bounds of the shares.</summary>
    internal IReadOnlyList<double> Minimums => _minimums;

    public double Gap
    {
        get => (double)GetValue(GapProperty);
        set => SetValue(GapProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = VisibleChildren();
        if (children.Length == 0) return new Size(0, 0);
        var height = double.IsInfinity(availableSize.Height) ? double.PositiveInfinity : availableSize.Height;
        foreach (var child in children) child.Measure(new Size(double.PositiveInfinity, height));
        _minimums = children.Select(child => child.DesiredSize.Width).ToArray();
        var width = double.IsInfinity(availableSize.Width) ? _minimums.Sum() : Math.Max(0, availableSize.Width - Gap * (children.Length - 1));
        var widths = Share(width, _minimums);
        for (var index = 0; index < children.Length; index++)
            children[index].Measure(new Size(widths[index], height));
        return new Size(widths.Sum() + Gap * (children.Length - 1), children.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = VisibleChildren();
        var widths = children.Length == _minimums.Length
            ? Share(Math.Max(0, finalSize.Width - Gap * (children.Length - 1)), _minimums)
            : new double[children.Length];
        var x = 0d;
        for (var index = 0; index < children.Length; index++)
        {
            children[index].Arrange(new Rect(x, 0, widths[index], finalSize.Height));
            x += widths[index] + Gap;
        }
        return finalSize;
    }

    /// <summary>Equal shares; a child whose content needs more takes its minimum, the rest is shared again.</summary>
    internal static double[] Share(double available, IReadOnlyList<double> minimums)
    {
        var widths = new double[minimums.Count];
        var free = Enumerable.Range(0, minimums.Count).ToList();
        var used = 0d;
        while (free.Count > 0)
        {
            var share = Math.Max(0, (available - used) / free.Count);
            var locked = free.Where(index => minimums[index] > share).ToArray();
            if (locked.Length == 0)
            {
                foreach (var index in free) widths[index] = share;
                break;
            }
            foreach (var index in locked)
            {
                widths[index] = minimums[index];
                used += minimums[index];
            }
            free.RemoveAll(locked.Contains);
        }
        return widths;
    }

    private UIElement[] VisibleChildren() =>
        InternalChildren.OfType<UIElement>().Where(child => child.Visibility != Visibility.Collapsed).ToArray();
}

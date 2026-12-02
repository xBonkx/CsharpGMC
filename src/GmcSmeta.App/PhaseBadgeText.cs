using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Centers the visible glyphs, rather than the font's advance/line box, in a phase badge.</summary>
public sealed class PhaseBadgeText : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(PhaseBadgeText),
        new FrameworkPropertyMetadata(string.Empty,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private FormattedText FormatText() => new(
        Text ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection,
        new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize,
        Foreground, null, TextOptions.GetTextFormattingMode(this),
        VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size constraint)
    {
        if (string.IsNullOrEmpty(Text))
            return new Size();

        var text = FormatText();
        var ink = text.BuildGeometry(new Point()).Bounds;
        return new Size(
            Math.Max(text.WidthIncludingTrailingWhitespace, ink.IsEmpty ? 0 : ink.Width),
            Math.Max(text.Height, ink.IsEmpty ? 0 : ink.Height));
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (string.IsNullOrEmpty(Text))
            return;

        var text = FormatText();
        var geometry = text.BuildGeometry(new Point());
        var ink = geometry.Bounds;
        if (ink.IsEmpty)
            return;

        // Draw the exact geometry measured above; DrawText can re-snap glyph
        // origins to the font grid, shifting narrow digits at fractional DPI.
        drawingContext.PushTransform(new TranslateTransform(
            (RenderSize.Width - ink.Width) / 2 - ink.X,
            (RenderSize.Height - ink.Height) / 2 - ink.Y));
        drawingContext.DrawGeometry(Foreground, null, geometry);
        drawingContext.Pop();
    }
}

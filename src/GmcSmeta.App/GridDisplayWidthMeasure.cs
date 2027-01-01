using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Measures displayed strings without realizing DataGrid containers.
/// Bounded exact-string shaping can also be reused across passes by a caller
/// that proves the same font, DPI and projection before retaining this instance.</summary>
internal sealed class GridDisplayWidthMeasure(DataGrid grid, double? pixelsPerDip = null)
{
    private readonly Typeface _typeface = new(grid.FontFamily, grid.FontStyle, FontWeights.Bold, grid.FontStretch);
    private readonly double _size = grid.FontSize;
    private readonly double _dpi = pixelsPerDip ?? VisualTreeHelper.GetDpi(grid).PixelsPerDip;
    private static readonly CultureInfo DisplayCulture = CultureInfo.GetCultureInfo("ru-RU");
    // A reusable cache must bound retained characters as well as entry count.
    // Longer strings are still measured exactly; only retention is bypassed.
    private const int MaxCachedTextLength = 256;
    private readonly Dictionary<char, double> _digits = new();
    private readonly Dictionary<string, double> _texts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _headerWords = new(StringComparer.Ordinal);
    // Retained fitters revisit identical complete headers in later passes.
    // Store their raw longest-word shape, not an inset-specific width, and
    // retain only a bounded number/length of exact strings.
    private const int MaxCachedHeaders = 128;
    private readonly Dictionary<string, double?> _headers = new(StringComparer.Ordinal);

    private double Shape(string text) => new FormattedText(text, DisplayCulture,
        FlowDirection.LeftToRight, _typeface, _size, Brushes.Black, _dpi).WidthIncludingTrailingWhitespace;

    internal double Text(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        if (_texts.TryGetValue(text, out var cached)) return cached;
        double width;
        // Only simple numeric strings use the inexpensive additive path.
        if (text.All(ch => char.IsAsciiDigit(ch) || ch is ' ' or '\u00a0' or '\u202f' or ',' or '.' or '-' or '−' or '+' or '%' or '₽'))
        {
            width = 0;
            foreach (var ch in text)
            {
                if (!_digits.TryGetValue(ch, out var glyph))
                    _digits[ch] = glyph = Shape(ch.ToString());
                width += glyph;
            }
        }
        else width = Shape(text);
        if (_texts.Count < 4096 && text.Length <= MaxCachedTextLength) _texts.Add(text, width);
        return width;
    }

    private static double HeaderWidth(double shaped, double inset) => Math.Max(0, Math.Ceiling(shaped + inset));

    internal double Header(string text, double inset = 18)
    {
        var length = text.Length;
        if (!_headers.TryGetValue(text, out var longest))
        {
            // A null maximum distinguishes an empty/whitespace header from
            // a real zero-width word, preserving the original zero result
            // independently of the caller's inset.
            longest = null;
            foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                // Headers must retain full shaping, even for numeric words.
                // Cache raw widths, not padded/rounded values.
                if (!_headerWords.TryGetValue(word, out var shaped))
                {
                    shaped = Shape(word);
                    if (_headerWords.Count < 256 && word.Length <= MaxCachedTextLength) _headerWords.Add(word, shaped);
                }
                longest = longest is double previous ? Math.Max(previous, shaped) : shaped;
            }
            if (_headers.Count < MaxCachedHeaders && length <= MaxCachedTextLength)
                _headers.Add(text, longest);
        }
        // Ceiling and the common inset are monotone in the raw shape: the
        // longest shaped word yields the same maximum as rounding each word.
        return longest is double width ? HeaderWidth(width, inset) : 0;
    }

    // Match the estimate cell's horizontal inset and the optional 22-DIP
    // expand affordance, without changing its template or selection semantics.
    internal double Cell(string text, double extra = 0) => Math.Ceiling(Text(text) + 12 + extra);
}

using System.Globalization;

namespace GmcSmeta.Core.Domain;

/// <summary>The Windows clipboard supersedes stale in-process editor copies.</summary>
public static class EstimateClipboardPolicy
{
    public static bool IsOwned(bool previouslyCopied, string? textWhenCopied, string? actualText,
        string? tokenWhenCopied, string? actualToken) =>
        previouslyCopied && textWhenCopied is not null &&
        !string.IsNullOrEmpty(tokenWhenCopied) &&
        string.Equals(tokenWhenCopied, actualToken, StringComparison.Ordinal) &&
        string.Equals(textWhenCopied, actualText, StringComparison.Ordinal);

    public static bool IsExternalText(bool previouslyCopied, string? textWhenCopied, string? actualText,
        string? tokenWhenCopied, string? actualToken) =>
        !string.IsNullOrWhiteSpace(actualText) &&
        !IsOwned(previouslyCopied, textWhenCopied, actualText, tokenWhenCopied, actualToken);

    public static bool TryParseNumberColumn(string? text, out List<decimal> values)
    {
        values = new List<decimal>();
        if (string.IsNullOrWhiteSpace(text)) return false;
        // A blank cell inside a copied Excel column must not shift all later numbers.
        // Excel may append a trailing newline, which is harmless.
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var last = lines.Length - 1;
        while (last >= 0 && string.IsNullOrWhiteSpace(lines[last])) last--;
        for (var i = 0; i <= last; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) return false;
            if (!decimal.TryParse(line.Replace(',', '.'), NumberStyles.Any,
                    CultureInfo.InvariantCulture, out var value) || value < 0m ||
                value > GmcSmeta.Core.NumberText.MaxNumber)
                return false;
            values.Add(value);
        }
        return values.Count > 0;
    }

    /// <summary>
    /// Distinguish a numeric Excel column with internal blanks from a table of
    /// position descriptions, so Ctrl+V never imports it as new estimate rows.
    /// </summary>
    public static bool NumericColumnHasGaps(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var last = lines.Length - 1;
        while (last >= 0 && string.IsNullOrWhiteSpace(lines[last])) last--;
        var hasBlank = false;
        var hasNumber = false;
        for (var i = 0; i <= last; i++)
        {
            var value = lines[i].Trim();
            if (value.Length == 0) { hasBlank = true; continue; }
            if (!decimal.TryParse(value.Replace(',', '.'), NumberStyles.Any,
                    CultureInfo.InvariantCulture, out _))
                return false;
            hasNumber = true;
        }
        return hasBlank && hasNumber;
    }
}

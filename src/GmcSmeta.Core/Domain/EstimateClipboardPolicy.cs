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

    public enum NumberColumnKind { Other, Numbers, Gaps }

    // Classify once. Internal blanks are distinct from trailing Excel line
    // endings. Keep NumberStyles.Any and the old gap precedence even when
    // a parsed numeric value is outside the permitted write range.
    public static NumberColumnKind ClassifyNumberColumn(string? text, out List<decimal> values)
    {
        values = new List<decimal>();
        if (string.IsNullOrWhiteSpace(text)) return NumberColumnKind.Other;
        using var reader = new System.IO.StringReader(text);
        bool pendingBlank = false, hasGap = false, invalidValue = false;
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0) { pendingBlank = true; continue; }
            if (!decimal.TryParse(line.Replace(',', '.'), NumberStyles.Any,
                    CultureInfo.InvariantCulture, out var value))
            {
                values.Clear();
                return NumberColumnKind.Other;
            }
            hasGap |= pendingBlank;
            pendingBlank = false;
            invalidValue |= value < 0m || value > GmcSmeta.Core.NumberText.MaxNumber;
            values.Add(value);
        }
        if (hasGap)
        {
            values.Clear();
            return NumberColumnKind.Gaps;
        }
        if (invalidValue || values.Count == 0)
        {
            values.Clear();
            return NumberColumnKind.Other;
        }
        return NumberColumnKind.Numbers;
    }

    public static bool TryParseNumberColumn(string? text, out List<decimal> values) =>
        ClassifyNumberColumn(text, out values) == NumberColumnKind.Numbers;

    /// <summary>A numeric Excel column with internal blanks must not be
    /// reinterpreted as new estimate positions.</summary>
    public static bool NumericColumnHasGaps(string? text) =>
        ClassifyNumberColumn(text, out _) == NumberColumnKind.Gaps;
}

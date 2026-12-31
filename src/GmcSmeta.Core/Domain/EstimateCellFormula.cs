using System.Globalization;
using GmcSmeta.Core;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GmcSmeta.Core.Domain;

/// <summary>Transient numbered picks are expanded to ordinary arithmetic before the existing SQL save.</summary>
public static class EstimateCellFormula
{
    // A substituted pick contributes at least "(0)", even after normalization.
    // Count occurrences, not unique IDs, because repeated picks also expand.
    private const int MaxPickOccurrences = NumberText.MaxNormalizedLength / 3;

    private static readonly Regex Token = new(@"\[(\d+)\]", RegexOptions.CultureInvariant);

    public static string Read(string? json, string field)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "";
        }
        catch (JsonException) { }
        return "";
    }

    public static IReadOnlyList<int> References(string? expression)
    {
        if (string.IsNullOrEmpty(expression)) return Array.Empty<int>();
        // The same regex and occurrence limit define the token stream. Its
        // sole capture is the digits between the two literal brackets.
        // Match spans and the bounded unique list avoid per-pick allocations
        // during editor TextChanged; only the final non-empty array escapes.
        Span<int> references = stackalloc int[MaxPickOccurrences];
        var unique = 0;
        var count = 0;
        foreach (var match in Token.EnumerateMatches(expression))
        {
            // Do not hand the caller a partial dependency list.
            if (++count > MaxPickOccurrences) return Array.Empty<int>();
            if (!int.TryParse(expression.AsSpan(match.Index + 1, match.Length - 2), out var n) || n <= 0)
                continue;
            if (references[..unique].IndexOf(n) >= 0) continue;
            references[unique++] = n;
        }
        return unique == 0 ? Array.Empty<int>() : references[..unique].ToArray();
    }

    public static string? Expand(string text, IReadOnlyDictionary<int, decimal> values) =>
        Expand(text, values, out _);

    private static string? Expand(string text, IReadOnlyDictionary<int, decimal> values, out decimal number)
    {
        number = default;
        // Match used to reject a runtime null argument before scanning.
        ArgumentNullException.ThrowIfNull(text, "input");
        Span<(int Index, int Length)> picks = stackalloc (int, int)[MaxPickOccurrences];
        var count = 0;
        foreach (var match in Token.EnumerateMatches(text))
        {
            // Reject before any lookup, including repeated/invalid IDs.
            if (count == MaxPickOccurrences) return null;
            picks[count++] = (match.Index, match.Length);
        }

        var result = text;
        if (count != 0)
        {
            Span<decimal> picked = stackalloc decimal[MaxPickOccurrences];
            var missing = false;
            for (var i = 0; i < count; i++)
            {
                var (index, length) = picks[i];
                // Keep lookups ordered, even after an earlier missing pick.
                if (!int.TryParse(text.AsSpan(index + 1, length - 2), out var n) ||
                    !values.TryGetValue(n, out picked[i]))
                    missing = true;
            }
            if (missing) return null;

            // Reuse the bounded spans instead of a second regex scan, Match
            // captures, token substrings and one replacement string per pick.
            const string format = "0.############################";
            Span<char> buffer = stackalloc char[32];
            var builder = new StringBuilder(Math.Min(text.Length, NumberText.MaxNormalizedLength));
            var previousEnd = 0;
            for (var i = 0; i < count; i++)
            {
                var (index, length) = picks[i];
                builder.Append(text.AsSpan(previousEnd, index - previousEnd)).Append('(');
                if (picked[i].TryFormat(buffer, out var written, format, CultureInfo.InvariantCulture))
                    builder.Append(buffer[..written]);
                else
                    builder.Append(picked[i].ToString(format, CultureInfo.InvariantCulture));
                builder.Append(')');
                previousEnd = index + length;
            }
            builder.Append(text.AsSpan(previousEnd));
            result = builder.ToString();
        }
        if (NumberText.Parse(result) is not decimal parsed) return null;
        number = parsed;
        return result;
    }

    public static (string? Input, string? Error) ResolveCommit(string text,
        IReadOnlyDictionary<int, decimal> values, string? capturedRevision, string currentRevision,
        bool conflict, int pendingWrites, bool stage)
    {
        if (capturedRevision != currentRevision || conflict || pendingWrites != 0 ||
            string.IsNullOrWhiteSpace(currentRevision))
            return (null, "Проверьте формулу (до 40 символов после подстановки) и актуальность сметы.");
        return ResolveInput(text, values, stage);
    }

    /// <summary>Resolve arithmetic after the caller has verified its own displayed snapshot.</summary>
    public static (string? Input, string? Error) ResolveInput(string text,
        IReadOnlyDictionary<int, decimal> values, bool stage)
    {
        var expanded = Expand(text, values, out var number);
        if (expanded is null)
            return (null, "Проверьте формулу (до 40 символов после подстановки) и актуальность сметы.");
        var formula = NumberText.FormulaText(expanded);
        if (stage && (number < 0 || formula is not null &&
            decimal.Round(number, 6) <= StageAllocationPresentation.Epsilon))
            return (null, "Формула этапа должна давать положительное количество; для удаления введите 0.");
        var input = formula is null && !(stage && number <= StageAllocationPresentation.Epsilon)
            ? "=(" + number.ToString(CultureInfo.InvariantCulture) + ")" : expanded;
        return (input, null);
    }
}

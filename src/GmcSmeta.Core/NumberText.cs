using System.Globalization;
using System.Text.RegularExpressions;

namespace GmcSmeta.Core;

/// <summary>
/// Ввод чисел в смете — перенос common.parse_number / formula_text.
/// Принимает «1 234,5», «12*1,15», «=4+5»; возвращает null для текста, бесконечностей,
/// степеней и чисел больше триллиона. Считает на decimal, без двоичных хвостов float.
/// </summary>
public static class NumberText
{
    public const decimal MaxNumber = 1_000_000_000_000m;   // триллион — как MAX_NUMBER в Python

    // Shared presentation culture for the КП, Материалы and Сводная grids.
    internal static readonly NumberFormatInfo DisplayNumber = NumberFormatInfo.ReadOnly(new NumberFormatInfo
    {
        NumberDecimalSeparator = ",", NumberGroupSeparator = " ", NumberNegativePattern = 1
    });

    internal const int MaxNormalizedLength = 40;

    private static readonly Regex Plain = new(@"^[+-]?(\d+\.?\d*|\.\d+)$", RegexOptions.CultureInvariant);
    private static readonly Regex Expression = new(@"^[0-9+\-*/().\s]+$", RegexOptions.CultureInvariant);

    /// <summary>«1 234,5» → 1234.5; «12*1,15» → 13.8; мусор → null.</summary>
    public static decimal? Parse(string? text)
    {
        var t = Normalize(text);
        if (t.Length == 0 || t.Length > MaxNormalizedLength || t.Contains("**", StringComparison.Ordinal))
            return null;

        decimal value;
        if (Plain.IsMatch(t))
        {
            if (!decimal.TryParse(t, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out value))
                return null;
        }
        else if (!TryEvaluate(t, out value))
        {
            return null;
        }

        if (value == 0m) return 0m;                  // без «-0»
        if (Math.Abs(value) > MaxNumber) return null;
        return value;
    }

    // Compare plain digits, not parsed decimal/double values that could
    // round a real edit away. Preserve sign, integer digits and SQL NULL text.
    internal static bool SamePlainLiteral(string displayed, string input)
    {
        if (input.Length > MaxNormalizedLength || input.Contains('=')) return false;
        var normalized = Normalize(input.Trim());
        return Plain.IsMatch(displayed) && Plain.IsMatch(normalized) &&
            WithoutFractionZeros(displayed).SequenceEqual(WithoutFractionZeros(normalized));

        static ReadOnlySpan<char> WithoutFractionZeros(string text) => text.Contains('.')
            ? text.AsSpan().TrimEnd('0').TrimEnd('.') : text.AsSpan();
    }

    /// <summary>Формула для повторного показа в ячейке: «4+5» → «=4+5»; обычное число → null.</summary>
    public static string? FormulaText(string? text)
    {
        var t = (text ?? "").Trim();
        var body = t.TrimStart('=').Trim();
        if (body.Length == 0) return null;
        var plain = Normalize(body);
        return Plain.IsMatch(plain) ? null : "=" + body;
    }

    /// <summary>Количество для показа/правки: целое без дробной части, иначе до трёх знаков через запятую.</summary>
    public static string QtyText(decimal value)
    {
        if (value == decimal.Truncate(value))
            return decimal.Truncate(value).ToString(CultureInfo.InvariantCulture);
        // common.py qty_text(): f"{v:.3f}" of the float, trailing zeros removed (1,2345 -> «1,234»)
        Span<char> buffer = stackalloc char[40]; // decimal: at most 29 integer digits, sign, comma and 3 decimals
        if (!((double)value).TryFormat(buffer, out var length, "F3", DisplayNumber))
            throw new InvalidOperationException("Quantity display exceeds decimal range.");
        return ((ReadOnlySpan<char>)buffer[..length]).TrimEnd('0').TrimEnd(',').ToString();
    }

    /// <summary>Нормализация, общая для числа и формулы: пробелы, запятая, рубль, тире.</summary>
    internal static string Normalize(string? text)
    {
        var t = (text ?? "")
            .Replace("\u00a0", "", StringComparison.Ordinal)
            .Replace("\u202f", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal)
            .Replace(",", ".", StringComparison.Ordinal)
            .Replace("₽", "", StringComparison.Ordinal)
            .Replace("−", "-", StringComparison.Ordinal)
            .Replace("–", "-", StringComparison.Ordinal);
        return t.TrimStart('=');
    }

    /// <summary>Только цифры и + - * / ( ). Рекурсивный разбор, без eval и без степеней.</summary>
    internal static bool TryEvaluate(string text, out decimal value)
    {
        value = 0m;
        // Both NumberText and the KS-2 plain-arithmetic adapter use this bounded grammar.
        if (text.Length == 0 || text.Length > MaxNormalizedLength || text.Contains("**", StringComparison.Ordinal) ||
            !Expression.IsMatch(text)) return false;
        try
        {
            var at = 0;
            var result = ParseSum(text, ref at);
            SkipSpaces(text, ref at);
            if (at != text.Length) return false;
            value = result;
            return true;
        }
        catch (DivideByZeroException) { return false; }
        catch (OverflowException) { return false; }
        catch (FormatException) { return false; }
    }

    private static decimal ParseSum(string text, ref int at)
    {
        var value = ParseProduct(text, ref at);
        while (true)
        {
            SkipSpaces(text, ref at);
            if (at >= text.Length || (text[at] != '+' && text[at] != '-')) return value;
            var op = text[at++];
            var right = ParseProduct(text, ref at);
            value = op == '+' ? value + right : value - right;
        }
    }

    private static decimal ParseProduct(string text, ref int at)
    {
        var value = ParseFactor(text, ref at);
        while (true)
        {
            SkipSpaces(text, ref at);
            if (at >= text.Length || (text[at] != '*' && text[at] != '/')) return value;
            var op = text[at++];
            var right = ParseFactor(text, ref at);
            if (op == '*') value *= right;
            else value = right == 0m ? throw new DivideByZeroException() : value / right;
        }
    }

    private static decimal ParseFactor(string text, ref int at)
    {
        SkipSpaces(text, ref at);
        if (at >= text.Length) throw new FormatException();
        if (text[at] == '+') { at++; return ParseFactor(text, ref at); }
        if (text[at] == '-') { at++; return -ParseFactor(text, ref at); }
        if (text[at] == '(')
        {
            at++;
            var inside = ParseSum(text, ref at);
            SkipSpaces(text, ref at);
            if (at >= text.Length || text[at] != ')') throw new FormatException();
            at++;
            return inside;
        }

        var start = at;
        while (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] == '.')) at++;
        if (start == at) throw new FormatException();
        return decimal.Parse(text[start..at], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    private static void SkipSpaces(string text, ref int at)
    {
        while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
    }
}

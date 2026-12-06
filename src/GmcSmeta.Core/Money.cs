using System.Globalization;
using System.Numerics;

namespace GmcSmeta.Core;

/// <summary>
/// Деньги проекта. Внутри — <see cref="decimal"/> (точные десятичные дроби),
/// округление — до копеек «половина вверх», как это делает Excel и бухгалтерия
/// (в Python-версии для этого был костыль xround вокруг float).
/// </summary>
public static class Money
{
    /// <summary>Полкопейки и выше — вверх. Так считает Excel (4882,895 → 4882,90).</summary>
    public static decimal Round2(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>Сумма строки: количество × цена, округлённая до копеек.</summary>
    public static decimal Amount(decimal qty, decimal price) => Round2(qty * price);

    /// <summary>НДС, уже включённый в сумму: total × ставка / (100 + ставка).</summary>
    public static decimal VatIncluded(decimal total, decimal rate) =>
        rate == 0m ? 0m : total * rate / (100m + rate);

    /// <summary>НДС сверху (форма заказчика «ДНС»): net × ставка / 100, до копеек.</summary>
    public static decimal VatOnTop(decimal net, decimal rate) => Round2(net * rate / 100m);

    /// <summary>Сумма без НДС, если НДС в цене уже есть.</summary>
    public static decimal NetFromGross(decimal total, decimal rate) =>
        rate == 0m ? total : total * 100m / (100m + rate);

    /// <summary>Число из базы (REAL) в decimal: без «хвостов» двоичной дроби, максимум 6 знаков.</summary>
    public static decimal FromDouble(double value) =>
        double.IsFinite(value) ? decimal.Round((decimal)value, 6, MidpointRounding.AwayFromZero) : 0m;

    /// <summary>Деньги для текста и подсказок: 1 234 567,89 (русский формат).</summary>
    public static string Format(decimal value)
    {
        // common.py money() formats a float and Python rounds the exact binary value half-to-even:
        // 178,125 -> «178,12». The model keeps its half-up Round2; only the text follows the reference.
        if (Math.Abs(value) >= 1_000_000_000_000_000m) return value.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));
        var parts = PythonFixed((double)value, 2).Split('.');
        var negative = parts[0].StartsWith('-');
        var whole = parts[0].TrimStart('-', '0');
        if (whole.Length == 0) whole = "0";
        for (var at = whole.Length - 3; at > 0; at -= 3) whole = whole.Insert(at, " ");   // Python uses a plain space
        return (negative ? "-" : "") + whole + "," + parts[1];
    }

    /// <summary>f"{value:.F}" of Python: the exact binary value rounded half-to-even, no group separators.</summary>
    internal static string PythonFixed(double value, int decimals)
    {
        var bits = BitConverter.DoubleToUInt64Bits(Math.Abs(value));
        var biased = (int)((bits >> 52) & 0x7FF);
        var exponent = biased == 0 ? -1074 : biased - 1075;
        var mantissa = new BigInteger(bits & ((1UL << 52) - 1) | (biased == 0 ? 0UL : 1UL << 52));
        var numerator = mantissa * BigInteger.Pow(10, decimals);
        var denominator = BigInteger.One;
        if (exponent >= 0) numerator <<= exponent; else denominator <<= -exponent;
        var scaled = BigInteger.DivRem(numerator, denominator, out var remainder);
        if (remainder * 2 > denominator || (remainder * 2 == denominator && !scaled.IsEven)) scaled++;
        var text = scaled.ToString();
        if (decimals > 0)
        {
            if (text.Length <= decimals) text = text.PadLeft(decimals + 1, '0');
            text = text.Insert(text.Length - decimals, ".");
        }
        return (double.IsNegative(value) ? "-" : "") + text;
    }
}

using System.Globalization;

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
    public static decimal Amount(decimal qty, decimal price) => Amount(qty, price, MidpointRounding.AwayFromZero);

    // Explicit for the existing cost-summary projection; other callers retain the ordinary half-up policy.
    internal static decimal Amount(decimal qty, decimal price, MidpointRounding midpoint) =>
        decimal.Round(qty * price, 2, midpoint);

    // Display cents only for an explicitly unrounded ordinary native sale.
    // Modern .NET fixed formatting rounds the actual IEEE product to nearest/even;
    // converting either input/product to decimal or calling Math.Round(double,2)
    // first loses which side of a half-kopeck it was on (e.g. 1 * 2.675).
    internal static bool TryNativeSaleProduct(double qty,double price,out double product)
    {
        product=qty*price;
        // Both existing display operands must fit in decimal. Bound the product so its
        // integer and fractional digits can be parsed without losing either kopeck.
        return double.IsFinite(product) && Math.Abs(qty)<=1e27 && Math.Abs(price)<=1e27 && Math.Abs(product)<=1e25;
    }

    // Do the cent conversion only when the exact amount is actually requested.
    // Merely retaining native inputs for an off-screen row must not format it.
    internal static decimal NativeSaleCents(double provenProduct)
    {
        Span<char> text=stackalloc char[32];
        if (provenProduct.TryFormat(text,out int written,"F2",CultureInfo.InvariantCulture) &&
            decimal.TryParse(text[..written],NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,out var amount)) return amount;
        throw new ArgumentOutOfRangeException(nameof(provenProduct));
    }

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

    /// <summary>Неокруглённая цена из проекции для редактора; не заменяет native SQL evidence.</summary>
    public static string EditorText(decimal value) => value.ToString("0.############################", NumberText.DisplayNumber);

    /// <summary>Деньги для текста и подсказок: 1 234 567,89 (русский формат).</summary>
    public static string Format(decimal value)
    {
        // common.py money() formats a float and Python rounds the exact binary value half-to-even:
        // 178,125 -> «178,12». The model keeps its half-up Round2; only the text follows the reference.
        if (Math.Abs(value) >= 1_000_000_000_000_000m) return value.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));
        return ((double)value).ToString("N2", NumberText.DisplayNumber);
    }
}

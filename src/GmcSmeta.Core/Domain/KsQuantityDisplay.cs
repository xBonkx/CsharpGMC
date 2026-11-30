using System.Globalization;

namespace GmcSmeta.Core.Domain;

/// <summary>Formatting only; never round the persisted quantity when opening its editor.</summary>
public static class KsQuantityDisplay
{
    private static readonly NumberFormatInfo Ru = CreateFormat();
    private const string Fraction = "############################";

    private static NumberFormatInfo CreateFormat()
    {
        var format = (NumberFormatInfo)CultureInfo.GetCultureInfo("ru-RU").NumberFormat.Clone();
        format.NumberGroupSeparator = " ";
        return NumberFormatInfo.ReadOnly(format);
    }

    public static string Display(decimal value) => value.ToString("#,##0." + Fraction, Ru);

    // In the editor no grouping separator can be mistaken for part of a formula.
    public static string Editor(decimal value, bool hasValue) =>
        hasValue ? value.ToString("0." + Fraction, Ru) : "";
}

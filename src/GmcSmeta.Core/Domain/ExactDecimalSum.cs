namespace GmcSmeta.Core.Domain;

/// <summary>Conservative proof for changing the order of decimal sums:
/// at most 100,000 signed contributions, each within 10^12 and 8 fractional
/// digits. The sum of absolute contributions stays within 10^17, with
/// a scaled coefficient <= 10^25, inside decimal's 96-bit coefficient.
/// Subtract the old contribution before adding the new one.</summary>
internal static class ExactDecimalSum
{
    internal const int MaxContributions = 100_000;
    internal static bool Fits(decimal value) =>
        value >= -1_000_000_000_000m && value <= 1_000_000_000_000m &&
        decimal.Round(value, 8) == value;
}

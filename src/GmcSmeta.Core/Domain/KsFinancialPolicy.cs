using System.Text.Json;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Act financial rules (Python Act.materials/net/total/vat). Both the contract
/// KS list and cumulative KS-3 must use the same VAT-inclusive gross amount.
/// No database access: this is also used by regression tests.
/// </summary>
public static class KsFinancialPolicy
{
    public sealed record Amounts(decimal Materials, decimal Smr, decimal Transport,
        decimal Pnr, decimal Net, decimal Vat, decimal Gross, decimal Ks3Net);

    public static bool HasRule(string? json, string rule)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty(rule, out var enabled) &&
                   enabled.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // ActList reads native SQL FLOAT operands without the grid's six-decimal rounding.
    internal static decimal NativeDecimal(double value) => decimal.Parse(value.ToString("R",
        System.Globalization.CultureInfo.InvariantCulture),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture);

    public static decimal Materials(IEnumerable<(decimal Quantity, decimal Price)> lines,
        bool rowsExact, bool roundEachRow)
    {
        var accumulator = new MaterialAccumulator(rowsExact, roundEachRow);
        foreach (var (quantity, price) in lines)
            accumulator.Add(quantity, price);
        return accumulator.Total;
    }

    // The accepted material operand also drives the matching editable print row.
    // Keep the 9-digit product normalization before half-up cent rounding.
    internal static decimal MaterialRowAmount(decimal quantity,decimal price,bool rowsExact,bool roundEachRow)
    {
        var product=quantity*price;
        if(roundEachRow && !rowsExact) product=decimal.Round(product,9,MidpointRounding.ToEven);
        return rowsExact ? product : decimal.Round(product,2,roundEachRow
            ? MidpointRounding.AwayFromZero : MidpointRounding.ToEven);
    }

    // The same rounding path for enumerable reports and streaming SQL reads.
    // One running sum per act, not one retained tuple per material line.
    internal struct MaterialAccumulator(bool rowsExact, bool roundEachRow)
    {
        private decimal _total;
        public int Count { get; private set; }
        public decimal Total => TotalWithout(0m);
        internal decimal TotalWithout(decimal exactTerm) => decimal.Round(_total-exactTerm,2,
            rowsExact ? MidpointRounding.AwayFromZero : MidpointRounding.ToEven);

        public void Add(decimal quantity,decimal price) => AddTerm(quantity,price);
        internal decimal AddTerm(decimal quantity,decimal price)
        {
            var term=MaterialRowAmount(quantity,price,rowsExact,roundEachRow);
            _total+=term;
            Count=checked(Count+1);
            return term;
        }
    }

    public static Amounts Calculate(decimal materials, decimal smr,
        decimal transport, decimal pnr, decimal vatRate, bool vatOnTop,
        long grossAdjustmentCents = 0, decimal discountPercent = 0m, long manualTotalCents = -1)
    {
        if (vatRate < 0m || vatRate > 100m)
            throw new ArgumentOutOfRangeException(nameof(vatRate));
        var net = decimal.Round(materials + smr + transport + pnr, 2,
            MidpointRounding.ToEven);
        if (!vatOnTop)
        {
            var gross = DiscountPolicy.Payable(net, discountPercent, manualTotalCents);
            var vatIncluded = decimal.Round(gross * vatRate / (100m + vatRate), 2,
                MidpointRounding.ToEven);
            return new Amounts(materials, smr, transport, pnr,
                net, vatIncluded, gross, gross - vatIncluded);
        }

        var vat = decimal.Round(net * vatRate / 100m, 2,
            MidpointRounding.ToEven);
        var adjustment = grossAdjustmentCents / 100m;
        var adjustedGross = DiscountPolicy.Payable(net + vat + adjustment, discountPercent, manualTotalCents);
        return new Amounts(materials, smr, transport, pnr,
            net, vat, adjustedGross, adjustedGross - vat);
    }
}

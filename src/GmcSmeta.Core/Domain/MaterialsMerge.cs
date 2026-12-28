using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Same-material grouping and aggregates. No UI, write or database access.</summary>
public static class MaterialsMerge
{
    public sealed record Summary(decimal Qty, decimal Sum, decimal CostSum, decimal Covered,
        IReadOnlySet<decimal> Prices, IReadOnlySet<decimal?> Costs, IReadOnlySet<string> Suppliers,
        IReadOnlySet<string> Notes, decimal? SingleMarkup, IReadOnlySet<decimal?> Markups);

    // Cost keys deliberately preserve internal spaces, ё and unit punctuation.
    private static readonly ConditionalWeakTable<string,string> Normalized = new();
    private static string Normalize(string? text) => string.IsNullOrEmpty(text) ? "" :
        Normalized.GetValue(text, static value => value.Trim().ToLowerInvariant());

    // Shared by actual cost-tab grouping and the scoped SQL membership proof.
    public static (string Name, string Unit) IdentityKey(string? name, string? unit) =>
        (Normalize(name), Normalize(unit));

    public static IEnumerable<List<CostMaterialsPosition>> Groups(IEnumerable<CostMaterialsPosition> positions)
    {
        foreach (var group in CostViewGroups.InFirstSeenOrder(positions, static p => IdentityKey(p.Name, p.Unit)))
            yield return group.Members;
    }

    // Only the edited cell, never aggregates or the writer's originals. For a merged price
    // use exactly the same per-member rounding as MaterialsMerge.Summarize before formatting.
    internal static string? PreparedCellText(IEnumerable<SqlWriteChange> changes, IReadOnlyList<long> ids, string field)
    {
        var values = changes.Where(c => c.Target.Entity == SqlWriteEntity.Position && c.Target.Field == field)
            .OrderBy(c => c.Target.Id).ToArray();
        if (values.Length == 0 || !values.Select(c => c.Target.Id).SequenceEqual(ids)) return null;
        string? text = null;
        foreach (var c in values)
        {
            var next = (field, c.Desired.Value) switch
            {
                ("qty", double q) when ids.Count == 1 && q >= 0d && q < (double)decimal.MaxValue =>
                    NumberText.QtyText(Money.FromDouble(q)),
                ("cost_note", null) => "", ("cost_note", string note) => note,
                ("purchase_price", null) => "", ("price", null) => Money.Format(0m),
                ("price" or "purchase_price", double d) when d >= 0d && d < (double)decimal.MaxValue =>
                    Money.Format(Money.Round2(Money.FromDouble(d))),
                _ => null
            };
            if (next is null || text is not null && next != text) return null;
            text = next;
        }
        return text;
    }

    public static Summary Summarize(IEnumerable<CostMaterialsPosition> positions)
    {
        decimal qty = 0m, sum = 0m, costSum = 0m, cov = 0m;
        var prices = new HashSet<decimal>();
        var costs = new HashSet<decimal?>();
        var suppliers = new HashSet<string>();
        var notes = new HashSet<string>();
        decimal? oneMarkup = null;
        var markupValues = new HashSet<decimal?>();
        foreach (var p in positions)
        {
            qty += p.Qty;
            var amount = Money.Amount(p.Qty, p.Price);
            sum += amount;
            prices.Add(Money.Round2(p.Price));
            var cu = p.UnitCost;
            costs.Add(cu is decimal unit ? Money.Round2(unit) : null);
            if (cu is decimal u)
            {
                costSum += u * p.Qty;
                if (p.Price != 0m) cov += amount;
            }
            suppliers.Add(p.Supplier);
            notes.Add(p.CostNote);
            markupValues.Add(cu is decimal uu && p.Price != 0m && uu != 0m
                ? Money.Round2((p.Price / uu - 1m) * 100m) : null);
        }
        oneMarkup = markupValues.Count == 1 ? markupValues.First() : null;
        return new(qty, sum, costSum, cov, prices, costs, suppliers, notes, oneMarkup, markupValues);
    }
}

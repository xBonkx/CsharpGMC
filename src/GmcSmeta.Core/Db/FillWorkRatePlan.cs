using System.Text.Json;
using System.Text.Json.Nodes;

namespace GmcSmeta.Core.Db;

// The ordered SQL input is the displayed document BEFORE any updates. Keep the donor identity
// and nullable original, not just the output amount, for transactional comparison and own Undo.
internal static class FillWorkRatePlan
{
    internal sealed record Row(long Id, string Key, long? CatalogId, double? Work, bool IsEstimateLine,
        string SystemName, string PositionName);
    internal readonly record struct Source(long PositionId, double Work);
    internal readonly record struct Choice(Row Target, Source Donor)
    {
        internal bool ChangesValue => Math.Abs((Target.Work ?? 0d) - Donor.Work) > 0.0000001;
    }

    internal static string RemoveWorkFormula(string? original)
    {
        try
        {
            var formulas = string.IsNullOrWhiteSpace(original) ? new JsonObject() :
                JsonNode.Parse(original) as JsonObject ?? throw new FormatException("Некорректный JSON формул.");
            formulas.Remove("work_price");
            return formulas.ToJsonString();
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            throw new InvalidOperationException("Нельзя безопасно обновить формулы позиции: " + ex.Message);
        }
    }

    internal static IEnumerable<Choice> Select(IReadOnlyList<Row> rows,
        IReadOnlyDictionary<long, Source> latestPositiveByCatalog, bool onlyEmpty, bool preserveExplicitZero = false)
    {
        var firstByName = new Dictionary<string, Source>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row.Work is double work && work != 0d) firstByName.TryAdd(row.Key, new(row.Id, work));

        foreach (var row in rows)
        {
            // S-01 preserves deliberately entered zero; the legacy caller
            // keeps its previous Python-compatible definition of empty.
            if (!row.IsEstimateLine || (onlyEmpty &&
                (preserveExplicitZero ? row.Work.HasValue : (row.Work ?? 0d) != 0d))) continue;
            if (firstByName.TryGetValue(row.Key, out var fromDocument)) yield return new(row, fromDocument);
            else if (row.CatalogId is long id && latestPositiveByCatalog.TryGetValue(id, out var fromCatalog))
                yield return new(row, fromCatalog);
        }
    }

    // Reuse the SQL image that the interactive path already reads for Undo just before COMMIT.
    // The target price and formula are exact, and an unrelated pre-existing price may not drift.
    internal static bool MatchesReceipt(IReadOnlyList<Row> original,
        IReadOnlyDictionary<long, (double Work, string Formulas)> written,
        IReadOnlyList<Dictionary<string, object?>> after)
    {
        if (after.Count != original.Count) return false;
        var remaining = original.ToDictionary(row => row.Id);
        foreach (var item in after)
        {
            long id = item.GetValueOrDefault("id") switch { long l => l, int i => i, _ => -1 };
            if (!remaining.Remove(id, out var row) || !item.TryGetValue("work_price", out var value)) return false;
            var expected = row.Work;
            if (written.TryGetValue(id, out var edit))
            {
                if (item.GetValueOrDefault("formulas") is not string formula ||
                    !string.Equals(formula, edit.Formulas, StringComparison.Ordinal)) return false;
                expected = edit.Work;
            }
            if (expected is double price
                ? value is not double observed || BitConverter.DoubleToInt64Bits(observed) != BitConverter.DoubleToInt64Bits(price)
                : value is not null) return false;
        }
        return true;
    }
}

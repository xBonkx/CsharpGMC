namespace GmcSmeta.Core.Domain;

public enum GrandSmetaKs2ComparisonStatus
{
    NotProved,
    CacheMismatch,
    MatchesCachedArithmetic
}

/// <summary>Compares only the documented two-step GRAND material-row arithmetic, using saved numeric values.
/// Neither a formula's identity/freshness nor financial posting eligibility is established by this check.</summary>
public static class GrandSmetaKs2FinancialComparison
{
    public static GrandSmetaKs2ComparisonResult Compare(GrandSmetaXmlEstimate estimate, GrandSmetaKs2Row row)
    {
        ArgumentNullException.ThrowIfNull(estimate);
        ArgumentNullException.ThrowIfNull(row);
        var position = row.MatchedPosition;
        if (row.ReviewReasons.Count != 0 || position is null)
            return Unproved("Строка не сопоставлена однозначно с XML.");
        var owners = estimate.Chapters.SelectMany(c => c.Positions)
            .Where(p => p.Number == row.EstimateNumber).Take(2).ToArray();
        if (owners.Length != 1 || !ReferenceEquals(owners[0], position) ||
            row.Code.Trim() != position.Code.Trim() || row.Caption.Trim() != position.Caption.Trim() ||
            row.Unit.Trim() != position.Unit.Trim())
            return Unproved("Нет точного совпадения позиции в исходном снимке XML.");

        var components = position.BasePriceComponents;
        decimal? Component(string key) => components.TryGetValue(key, out var value) ? value.DecimalValue : null;
        if (Component("PZ") is not {} pz || pz <= 0m || Component("MT") != pz ||
            components.Any(p => p.Key is not ("PZ" or "MT") &&
                (p.Key is not ("OZ" or "EM" or "ZM") || p.Value.DecimalValue != 0m)) ||
            position.Resources.Any(r => r.Name != "Mat") || position.Works.Count != 0)
            return Unproved("Не доказана материальная расценка PZ=MT без других составляющих.");

        if (string.IsNullOrWhiteSpace(position.IndexCode))
            return Unproved("В XML не указан IndexCode позиции.");
        var indices = estimate.Indexes.Where(i => i.Code == position.IndexCode).Take(2).ToArray();
        if (indices.Length != 1 || !indices[0].Components.TryGetValue("MT", out var mt) ||
            mt.DecimalValue is not {} index || index <= 0m)
            return Unproved("Не доказан единственный положительный индекс MT для XML IndexCode.");

        // L must explicitly be the identity coefficient; blanks and unparsed expressions are not assumed to be 1.
        if (row.BaseCoefficients.DecimalValue != 1m)
            return Unproved("Не подтверждён нейтральный коэффициент L=1.");
        if (row.BaseUnitPrice.DecimalValue is not {} unit || row.PriceIndex.DecimalValue is not {} savedIndex ||
            row.AdjustedQuantity.DecimalValue is not {} qty || qty < 0 ||
            row.BaseCost.DecimalValue is not {} savedBase || row.CurrentCost.DecimalValue is not {} savedCurrent)
            return Unproved("Не подтверждены сохранённые числовые значения K, N, J, M, O.");

        var issues = new List<string>();
        if (unit != pz) issues.Add("Базисная цена K не совпадает с XML PZ.");
        if (savedIndex != index) issues.Add("Индекс N не совпадает с XML MT.");
        if (issues.Count != 0) return new(GrandSmetaKs2ComparisonStatus.CacheMismatch, null, null, issues.AsReadOnly());
        try
        {
            // Use saved adjusted quantity J, not a reconstruction from H/I. Follow the audit's two
            // separate, half-up currency roundings. Do not evaluate XML Fx or the Excel formulas.
            var expectedBase = decimal.Round(unit * qty, 2, MidpointRounding.AwayFromZero);
            var expectedCurrent = decimal.Round(expectedBase * index, 2, MidpointRounding.AwayFromZero);
            if (savedBase != expectedBase) issues.Add("Базисный итог M не совпадает с округлённым K×J.");
            if (savedCurrent != expectedCurrent) issues.Add("Текущий итог O не совпадает с округлённым базисным итогом × N.");
            return new(issues.Count == 0 ? GrandSmetaKs2ComparisonStatus.MatchesCachedArithmetic :
                GrandSmetaKs2ComparisonStatus.CacheMismatch, expectedBase, expectedCurrent, issues.AsReadOnly());
        }
        catch (OverflowException)
        {
            return Unproved("Числа превышают предел сравнения decimal.");
        }

        static GrandSmetaKs2ComparisonResult Unproved(string reason) =>
            new(GrandSmetaKs2ComparisonStatus.NotProved, null, null, Array.AsReadOnly(new[] { reason }));
    }
}

public sealed record GrandSmetaKs2ComparisonResult(GrandSmetaKs2ComparisonStatus Status,
    decimal? ExpectedBaseCost, decimal? ExpectedCurrentCost, IReadOnlyList<string> ReviewReasons);

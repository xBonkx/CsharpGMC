using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using System.Globalization;

internal static class SummaryProjectionMoneyChecks
{
    internal static void Run()
    {
        var work = new CostSummaryRow(1, 1, "Монтаж П1", "шт", 2m, "",
            6m, 0m, 10m, 20m, false, false, false, false,
            3m, 40m, 5m, 10m, false, 3m, false, true);
        var material = work with { Id = 2, Name = "Воздуховод", Work = false, MSell = 80m };
        var data = new CostSummaryData([(1L, "П1", false)], [work, material],
            [("Прочие затраты", 90m, 15m, "works"),
             ("Куплено вне КП", 50m, 0m, "mat"),
             ("Транспорт", 12m, 25m, "trans")], [], 0m);
        var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        EstimateView.SummaryProjection Project(CostSummaryData snapshot) => EstimateView.BuildSummaryProjection(
            new(snapshot, new CostSummarySearchIndex(snapshot.Rows, labels), labels, null, "", "kp", "kp",
                false, CostMissingPrice.None, new(), new(), new()), default);
        var projection = Project(data);
        var rows = projection.Rows;
        var contributions = rows.Where(r => r.IsPositionRow || r.IsExtraRow).ToArray();
        Require(contributions.Length == 5, "Expected two positions and three articles, not system/total headers.");
        var w = rows.Single(r => r.IsPositionRow && r.PositionId == work.Id);
        var m = rows.Single(r => r.IsPositionRow && r.PositionId == material.Id);
        Require(w.PriceUnitRaw == "40" && m.PriceUnitRaw == "40" && w.MSellText == "" &&
            w.WSellText == Money.Format(20m) && m.MSellText == Money.Format(80m),
            "Material retail input and the work/material columns for these rows changed.");
        var repriced = Project(data with { Rows = [work with { UPrice = 999m, MSell = 1998m },
            material with { UPrice = 41m, MSell = 82m }] }).Rows;
        Require(repriced.Single(r => r.IsPositionRow && r.PositionId == work.Id).PriceUnitRaw == "999" &&
            repriced.Single(r => r.IsPositionRow && r.PositionId == material.Id).PriceUnitRaw == "41",
            "After repricing both row kinds must show the new retail editor value.");
        var extra = rows.Single(r => r.IsExtraRow && r.Name == "Прочие затраты");
        Require(extra.MCostText == "" && extra.MSellText == "" && extra.WCostText == Money.Format(90m) &&
            extra.WSellText == Money.Format(15m) && extra.WorkMarginText == Money.Format(-75m),
            "Extra work expense belongs in SMR, not materials.");
        var materialExpense = rows.Single(r => r.IsExtraRow && r.Name == "Куплено вне КП");
        Require(materialExpense.MCostText == Money.Format(50m) && materialExpense.WCostText == "",
            "Out-of-KP expense belongs in materials.");
        var transport = rows.Single(r => r.IsTransport);
        Require(transport.IsExtraRow && transport.MemberIds.Length == 0 && transport.MCostText == "" &&
            transport.MSellText == "" && transport.WCostText == "" && transport.WSellText == "" &&
            transport.TotalCostText == Money.Format(12m) && transport.TotalSellText == Money.Format(25m),
            "Transport must stay a separate non-position article, not materials.");
        decimal Parse(string s) => s is "" or "—" ? 0m : decimal.Parse(s, CultureInfo.GetCultureInfo("ru-RU"));
        var total = rows.Single(r => r.IsTotalRow);
        Require(contributions.Sum(r => Parse(r.TotalCostText)) == 184m && total.TotalCostText == Money.Format(184m),
            "Summary lost or duplicated a cost.");
        Require(contributions.Sum(r => Parse(r.TotalSellText)) == 160m && total.TotalSellText == Money.Format(160m) &&
            projection.Amounts.DocumentSell == 105m, "Keep the 160 position/article sum separate from the 105 document sale.");
        Console.WriteLine("Active Summary projection checks passed (no SQL used by this check).");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

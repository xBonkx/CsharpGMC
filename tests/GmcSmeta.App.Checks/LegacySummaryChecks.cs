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
        MixedDiscountFactGroups();
        Console.WriteLine("Active Summary projection checks passed (no SQL used by this check).");
    }

    // Actual embedded Summary projector and same read-only shape/row links
    // used after the real mixed writer in FixedSmrPriceDiscountPreviewTests.
    private static void MixedDiscountFactGroups()
    {
        CostSummaryRow Row(long id,string name,string supplier,decimal price,decimal? fact) =>
            SqlServerCostSummary.FinalizeRow(new CostSummaryRow(id,1,name,"шт",3m,supplier,0m,0m,0m,0m,
                false,false,false,false,fact,price,null,null,fact.HasValue,null,false,false,FactPrice:fact),
                roundClientRows:true);
        var sale=Row(19,"Труба","Снаб",123.45m,null);
        var invoice=Row(20,"Труба","Снаб",1m,null); // whole-ruble discount leaves 1 unchanged
        var untouched=Row(21,"Отвод","Другой",5m,4m);
        var source=new CostSummaryData([(1L,"Система",false)],[sale,invoice,untouched],[],[],34.57m)
            {RoundClientRows=true};
        var result=source with {Rows=[Row(19,"Труба","Снаб",111m,null),Row(20,"Труба","Снаб",1m,27.25m),untouched],SmrContract=31.11m};
        var labels=new Dictionary<long,string>{{1,"Система"}};
        EstimateView.SummaryProjection View(CostSummaryData data,string mode,bool filtered,bool collapsed) =>
            EstimateView.BuildSummaryProjection(new(data,new CostSummarySearchIndex(data.Rows,labels),labels,null,"",mode,"cost",
                filtered,filtered?CostMissingPrice.MaterialCost:CostMissingPrice.None,new(),new(),
                collapsed?new HashSet<string>{"Снаб"}:new HashSet<string>()),default);
        foreach (var (mode,collapsed) in new[]{("same",false),("sup",false),("sup",true)})
        {
            var before=View(source,mode,false,collapsed);
            var after=View(result,mode,false,collapsed);
            var oldGroup=before.Rows.Single(r=>r.MemberIds.Order().SequenceEqual(new long[]{19,20}));
            var newGroup=after.Rows.Single(r=>r.MemberIds.Order().SequenceEqual(new long[]{19,20}));
            var order=SummaryRowSequence.PreviewOrder(before.Rows,after.Rows,out var same);
            Require(order is not null && same && order.Any(r=>ReferenceEquals(r,oldGroup)) &&
                oldGroup.MemberIds.Order().SequenceEqual(new long[]{19,20}) &&
                newGroup.MCostText==Money.Format(81.75m) && newGroup.MSellText==Money.Format(336m) &&
                after.MCost==93.75m && after.MSell==351m,
                "Mixed discount/invoice lost the real grouped member order, both amounts or unaffected row.");
            oldGroup.LinkMoney(newGroup);
            Require(ReferenceEquals(oldGroup.ShownMoney.Value,newGroup) && oldGroup.MCostText=="" &&
                oldGroup.ShownMoney.Value.MCostText==Money.Format(81.75m),
                "A provisional group must display the new fact without replacing its native row.");
            oldGroup.LinkMoney(null);
            Require(ReferenceEquals(oldGroup.ShownMoney.Value,oldGroup),"Group retirement must restore the original row.");
            var filteredBefore=View(source,mode,true,collapsed);
            var filteredAfter=View(result,mode,true,collapsed);
            var filteredOrder=SummaryRowSequence.PreviewOrder(filteredBefore.Rows,filteredAfter.Rows,out var sameFilter);
            Require(filteredOrder is not null && !sameFilter && filteredBefore.Shown==2 && filteredAfter.Shown==1 &&
                filteredAfter.MCost==0m && filteredAfter.MSell==333m &&
                filteredAfter.Rows.All(r=>!r.MemberIds.Contains(20L)) &&
                source.Rows[1].FactPrice==null && ReferenceEquals(result.Rows[2],untouched),
                "The first fact must retire its missing-cost cohort without touching confirmed membership.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

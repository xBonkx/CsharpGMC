using System.Data;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsTwoFamilyContractTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private readonly Guid _epoch = Guid.NewGuid(), _session = Guid.NewGuid();

    // Frozen native component-quantity evidence, not a row reconstructed from grid text.
    private SqlPurchasePriceKeyCommand Quantity(long child, long parent, string input, Guid? session = null)
    {
        var row = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key, object? value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{key}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(row, value);
        Set(nameof(row.Schema32Fixture), true); Set(nameof(row.ProtocolEpoch), _epoch);
        Set(nameof(row.ContractId), 12L); Set(nameof(row.ObjectId), 13L); Set(nameof(row.SystemId), 14L);
        Set(nameof(row.PositionId), child); Set(nameof(row.ParentId), parent); Set(nameof(row.ComponentNumeric), true);
        Set(nameof(row.Field), "note"); Set(nameof(row.Name), SqlWriteValue.From("Болт")); Set(nameof(row.Unit), SqlWriteValue.From("шт"));
        Set(nameof(row.CatalogId), SqlWriteValue.From(null)); Set(nameof(row.Form), SqlWriteValue.From(""));
        return SqlPurchasePriceKeyCommand.CreateOwnedLogical(Nonce, new SqlScopedNumericCell(row, SqlPositionNumericField.Quantity,
            SqlWriteValue.From(6d), SqlWriteValue.From(null)), Guid.NewGuid(), session ?? _session, input, requireInEstimate: true);
    }
    private static SqlWritePreparedCommand Prepare(SqlPurchasePriceKeyCommand n) => SqlWriteExecutor.Prepare(n.Intent, n);
    private static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand n) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(n.Intent, n.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));

    [Fact]
    public void FifoAdmitsDisjointLiteralWritersAndRequiresTheOwnReceiptOfEach()
    {
        var a = Quantity(2, 1, "9"); var b = Quantity(4, 3, "5");
        var first = Prepare(a); var next = Prepare(b);
        Assert.True(SqlServerCostSummary.IndependentMaterialComponents(first, next));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponents(first, Prepare(Quantity(5, 1, "8"))));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponents(first, Prepare(Quantity(1, 4, "8"))));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponents(first, Prepare(Quantity(2, 3, "7"))));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponents(first, Prepare(Quantity(4, 3, "2+3"))));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponents(first, Prepare(Quantity(4, 3, "5", Guid.NewGuid()))));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponents(first, Prepare(Quantity(4, 3, "6"))));
        var old = Confirm(a); var recent = Confirm(b);
        var snapshot = new Dictionary<(long,string), SqlScopedNumericCell> {
            [(2,"qty")] = a.AdvanceOwnedLogical(_session, old), [(4,"qty")] = b.AdvanceOwnedLogical(_session, recent) };
        Assert.True(a.MatchesOwnedReadback(old.Receipt!, snapshot)); Assert.True(b.MatchesOwnedReadback(recent.Receipt!, snapshot));
        Assert.False(b.MatchesOwnedReadback(old.Receipt!, snapshot));
        snapshot.Remove((2,"qty")); Assert.False(a.MatchesOwnedReadback(old.Receipt!, snapshot));
        var undoB = b.CreateInverse(_session, recent, Guid.NewGuid());
        var undoA = a.CreateInverse(_session, old, Guid.NewGuid());
        Assert.Equal(6d, undoB.Intent.Changes.Single(c => c.Target.Id == 4 && c.Target.Field == "qty").Desired.Value);
        Assert.Equal(6d, undoA.Intent.Changes.Single(c => c.Target.Id == 2 && c.Target.Field == "qty").Desired.Value);
        Assert.Throws<InvalidOperationException>(() => a.CreateInverse(_session, recent, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => b.CreateInverse(_session, new(SqlWriteExecutionState.Unconfirmed), Guid.NewGuid()));
    }

    [Fact]
    public void BothCompleteTreesMustMatchIncludingUneditedSiblingsAndCanonicalTotals()
    {
        var a = Quantity(2, 1, "9"); var b = Quantity(4, 3, "5");
        using var settings = new DataTable(); settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test", """{"round_rows":true,"vat_top":true}""");
        using var reader = settings.CreateDataReader(); var rules = TagRules.Read(reader);
        var terms = new TotalsContract(12, "kp", "test", 22m, "percent", 0m, 4.25m, 5m, 3m, 7m);
        EstimateRow Row(int id, int? parent, decimal qty, decimal price, decimal plan) =>
            new(RowKind.Position, parent is null ? 1 : 2, id, id, parent.HasValue, id.ToString(), parent is null ? "Клапан" : "Болт",
                "шт", qty, price, Money.Round2(qty * price), plan, false, "")
                { ParentPositionId = parent, SystemId = 14, WorkPrice = 1m };
        EstimateRow[] rows = [Row(1,null,1m,14.555m,8m), Row(2,1,6m,99m,1.25m), Row(3,null,3m,11.115m,2m),
            Row(4,3,6m,90m,4.75m), Row(5,3,7m,12m,4m)];
        var section = new EstimateRow(RowKind.System, 0, 0, 0, false, "", "П1", "", 0,0,0,null,false,"") { SystemId = 14 };
        ContractTotals Total(IEnumerable<EstimateRow> r) => Totals.CalculateOne(rules, terms, [new(14, 0m)],
            r.Select(p => new TotalsPosition(p.SystemId, p.Qty, p.Price, p.WorkPrice!.Value, false, p.IsSub)).ToArray(), rows.Length);
        var before = Total(rows);
        var estimate = new EstimateDocument(12,"","","","","test",22m,true,false,"",1,5,[section,..rows],rows,before)
            { RoundRows = true, SmrMode = terms.SmrMode, SmrPercent = terms.SmrPercent, Statistics = new(before.Materials,before.Smr,0m) };
        var materials = new CostMaterialsData([], rows.Select(r => new CostMaterialsPosition(r.Id,14,r.ParentPositionId,
            r.Name, r.Unit, r.Qty, r.Price, r.PurchasePrice, r.Id == 4 ? 1.5m : null,"","","",false)).ToArray(),terms.Transport,null,false);
        SqlServerCostSummary.MaterialsComponentInput[] pair = [new(2,1,a.Intent.Changes), new(4,3,b.Intent.Changes)];
        var expected = Total(rows.Select(r => r.Id switch { 2 => r with { Qty = 9m }, 4 => r with { Qty = 5m }, _ => r }));
        Assert.Equal(before, expected);
        var shown = SqlServerCostSummary.PreviewMaterialsComponentFamily(estimate, materials, pair.Reverse(), default);
        Assert.Equal(expected, shown);
        var tab = SqlServerCostTotals.ProjectTotals(new(0,0,0,0,0,0,expected.Materials,expected.Smr), expected,0,true,false,false,
            0,expected.Pnr,0,expected.Transport,0,0,0);
        Assert.Equal(tab.Total,shown!.Total); Assert.Equal(tab.DiscountPercent,shown.DiscountPercent); Assert.Equal(tab.Vat, shown.Vat);
        var after = materials with { Positions = materials.Positions.Select(p => p.Id switch
            { 2 => p with { Qty = 9m }, 4 => p with { Qty = 5m }, _ => p }).ToArray() };
        var oldTiles = MaterialsTileTotals.CountSnapshot(materials.Positions);
        var delta = MaterialsTileTotals.TryApplyExactTotalDelta(oldTiles, MaterialsKpPatchPlan.TryCreate(materials,after,2,"kp")!);
        Assert.Equal(MaterialsTileTotals.Count(after.Positions),delta!.Total);
        Assert.Equal(oldTiles.Total.Cost + 3m*1.25m - 1.5m,delta.Total.Cost);
        Assert.Equal(oldTiles.Total.Rev,delta.Total.Rev);
        ContractTotals? With(IEnumerable<CostMaterialsPosition> p) => SqlServerCostSummary.PreviewMaterialsComponentFamily(
            estimate, materials with { Positions = p.ToArray() }, pair, default);
        Assert.Null(With(materials.Positions.Where(p => p.Id != 5)));
        Assert.Null(With(materials.Positions.Select(p => p.Id == 5 ? p with { ParentId = 1 } : p)));
        Assert.Null(With(materials.Positions.Select(p => p.Id == 3 ? p with { ParentId = 1 } : p)));
        Assert.Null(With(materials.Positions.Select(p => p.Id == 5 ? p with { ParentId = 2 } : p)));
        Assert.Null(With(materials.Positions.Select(p => p.Id == 5 ? p with { Plan = 8m } : p)));
        Assert.Null(With(materials.Positions.Select(p => p.Id == 1 ? p with { IsAreaSummary = true } : p)));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(estimate with { MoneyFromStages = true },materials,pair,default));
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.PreviewMaterialsComponentFamily(estimate,materials,pair,new(true)));
    }
}

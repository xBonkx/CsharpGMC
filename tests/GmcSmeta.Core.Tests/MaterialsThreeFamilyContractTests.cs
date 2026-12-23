using System.Data;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsThreeFamilyContractTests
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
    public void ThirdChildRequiresAllPairwiseProofsAndItsOwnExactReceipt()
    {
        var a = Quantity(2, 1, "9"); var b = Quantity(4, 3, "5"); var c = Quantity(6, 5, "8");
        var first = Prepare(a); var second = Prepare(b); var third = Prepare(c);
        Assert.True(SqlServerCostSummary.IndependentMaterialFamilies([first, second, third]));
        // Independent of the first command alone is not enough.
        Assert.False(SqlServerCostSummary.IndependentMaterialFamilies([first, second, Prepare(Quantity(6, 3, "8"))]));
        Assert.False(SqlServerCostSummary.IndependentMaterialFamilies([first, second, Prepare(Quantity(6, 4, "8"))]));
        Assert.False(SqlServerCostSummary.IndependentMaterialFamilies([first, second, Prepare(Quantity(6, 5, "2+6"))]));
        var aa = Confirm(a); var bb = Confirm(b); var cc = Confirm(c);
        (ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)[] receipts = [(c,cc.Receipt!), (a,aa.Receipt!), (b,bb.Receipt!)];
        Assert.Equal(new long[]{6,2,4}, SqlServerCostSummary.MaterialComponentReceiptIds(receipts,[first,second,third]));
        Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds(receipts,[first,second,Prepare(Quantity(6,5,"7"))]));
        Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds([(c,bb.Receipt!),(a,aa.Receipt!),(b,bb.Receipt!)],[first,second,third]));
        Assert.Equal(new long[]{2,6}, SqlServerCostSummary.MaterialComponentReceiptIds([(a,aa.Receipt!), (c,cc.Receipt!)],null));
        var snapshot = new Dictionary<(long,string), SqlScopedNumericCell> {
            [(2,"qty")] = a.AdvanceOwnedLogical(_session,aa), [(4,"qty")] = b.AdvanceOwnedLogical(_session,bb),
            [(6,"qty")] = c.AdvanceOwnedLogical(_session,cc) };
        Assert.All(receipts, x => Assert.True(((SqlPurchasePriceKeyCommand)x.Adapter).MatchesOwnedReadback(x.Receipt,snapshot)));
        snapshot.Remove((6,"qty")); Assert.False(c.MatchesOwnedReadback(cc.Receipt!,snapshot));
        var undo = c.CreateInverse(_session, cc, Guid.NewGuid());
        Assert.Equal(6d,undo.Intent.Changes.Single(x => x.Target.Id == 6 && x.Target.Field == "qty").Desired.Value);
        Assert.Throws<InvalidOperationException>(() => c.CreateInverse(_session,bb,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => c.CreateInverse(_session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullPreviewMatchesNativeInputsAllFamiliesAndTotalsWithoutWritingOriginals(bool fourth)
    {
        var a = Prepare(Quantity(2,1,"9")); var b = Prepare(Quantity(4,3,"5")); var c = Prepare(Quantity(6,5,"8"));
        using var settings = new DataTable(); settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test", """{"round_rows":true,"vat_top":true}""");
        using var reader = settings.CreateDataReader(); var rules = TagRules.Read(reader);
        var terms = new TotalsContract(12,"kp","test",22m,"percent",0m,4.25m,5m,3m,7m);
        EstimateRow Row(int id, int? parent, decimal qty, decimal price, decimal plan) =>
            new(RowKind.Position,parent.HasValue ? 2 : 1,id,id,parent.HasValue,id.ToString(),parent.HasValue ? "Болт" : "Клапан",
                "шт",qty,price,Money.Round2(qty*price),plan,false,"") { ParentPositionId = parent, SystemId = 14, WorkPrice = 1m };
        EstimateRow[] rows = [Row(1,null,1m,14.555m,8m),Row(2,1,6m,99m,1.25m),Row(3,null,3m,11.115m,2m),
            Row(4,3,6m,90m,4.75m),Row(5,null,2m,20.515m,9m),Row(6,5,6m,80m,2.75m),Row(7,5,7m,12m,4m)];
        if (fourth) rows = [..rows,Row(8,null,1m,14m,8m),Row(9,8,6m,50m,2.50m)];
        var section = new EstimateRow(RowKind.System,0,0,0,false,"","П1","",0,0,0,null,false,"") { SystemId = 14 };
        ContractTotals Total(IEnumerable<EstimateRow> r) => Totals.CalculateOne(rules,terms,[new(14,0m)],r.Select(p =>
            new TotalsPosition(p.SystemId,p.Qty,p.Price,p.WorkPrice!.Value,false,p.IsSub)).ToArray(),rows.Length);
        var before = Total(rows);
        var e = new EstimateDocument(12,"","","","","test",22m,true,false,"",1,rows.Length,[section,..rows],rows,before)
            { RoundRows = true, SmrMode = terms.SmrMode, SmrPercent = terms.SmrPercent, Statistics = new(before.Materials,before.Smr,0m) };
        var m = new CostMaterialsData([],rows.Select(r => new CostMaterialsPosition(r.Id,14,r.ParentPositionId,r.Name,r.Unit,
            r.Qty,r.Price,r.PurchasePrice,r.Id == 4 ? 1.5m : null,"","","",false)).ToArray(),terms.Transport,null,false);
        SqlServerCostSummary.MaterialsComponentInput[] series =
            [new(2,1,a.Intent.Changes,a),new(4,3,b.Intent.Changes,b),new(6,5,c.Intent.Changes,c)];
        if (fourth)
        {
            var d = Prepare(Quantity(9,8,"8"));
            series = [..series,new(9,8,d.Intent.Changes,d)];
            var prefix = new[] {a,b,c};
            var cmds = new[] {a,b,c,d};
            var receipts = cmds.Select(cmd => (cmd.Adapter, Confirm((SqlPurchasePriceKeyCommand)cmd.Adapter).Receipt!)).ToArray();
            Assert.Equal(new long[]{9,6,4,2},SqlServerCostSummary.MaterialComponentReceiptIds(receipts.Reverse(),cmds));
            Assert.Equal(new long[]{2,4,6},SqlServerCostSummary.MaterialComponentReceiptIds(receipts.Take(3),cmds));
            Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds(receipts.Skip(1),cmds));
            Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds(receipts, prefix));
            Assert.False(SqlServerCostSummary.IndependentMaterialFamilies([..prefix,Prepare(Quantity(9,3,"8"))]));
            Assert.False(SqlServerCostSummary.IndependentMaterialFamilies([..prefix,Prepare(Quantity(9,8,"8",Guid.NewGuid()))]));
            Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[..series[..3],series[3] with { Writer=null }],default));
        }
        if (!fourth)
        {
            // The SQL writer already evaluated the formula. Its exact scalar postimage
            // drives procurement; the normal contract calculator still excludes children.
            var formula = Quantity(2,1,"=1/8");
            var native = Prepare(formula);
            var pair = new SqlServerCostSummary.MaterialsComponentInput(2,1,native.Intent.Changes,native);
            Assert.Equal((2,1), SqlServerCostSummary.MaterialComponentOwner(formula));
            Assert.Null(SqlServerCostSummary.LiteralMaterialComponent(formula));
            Assert.Equal(before, SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[pair],default));
            var changed = m.Positions[1] with { Qty = .125m };
            var tiles = MaterialsTileTotals.Count(m.Positions.Select(p => p.Id == 2 ? changed : p).ToArray());
            Assert.Equal(MaterialsTileTotals.Count(m.Positions).Cost + (.125m-6m)*1.25m,tiles.Cost);
            Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[pair with { Writer=null }],default));
            Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[pair with { Writer=a }],default));
            Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[pair,series[1]],default));
            Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[series[1],pair],default));
            Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Locked=true },[pair],default));
            Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Positions=m.Positions.Select(p =>
                p.Id == 2 ? p with { Name="Другая строка" } : p).ToArray() },[pair],default));
            Assert.False(SqlServerCostSummary.IndependentMaterialComponents(native,b));
        }
        var projected = rows.Select(r => r.Id switch {2 => r with { Qty=9m },4 => r with { Qty=5m },6 or 9 => r with { Qty=8m },_ => r}).ToArray();
        var expected = Total(projected);
        var total = SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,series,default);
        var tab = SqlServerCostTotals.ProjectTotals(new(0,0,0,0,0,0,expected.Materials,expected.Smr),expected,0,true,false,false,
            0,expected.Pnr,0,expected.Transport,0,0,0);
        Assert.Equal(before,expected); Assert.Equal(expected,total);
        Assert.Equal(tab.Total,total!.Total); Assert.Equal(tab.Vat,total.Vat); Assert.Equal(tab.DiscountPercent,total.DiscountPercent);

        var familyProjection = EstimateEditPreview.TryComponentQuantities(e,series.Select(s => new EstimateEditPreview.Edit(s.Child,"qty",
            s.Child switch {2 => "9", 4 => "5", _ => "8"})).ToArray(),series.ToDictionary(s => s.Child,s => s.Parent),default);
        Assert.Equal(expected,familyProjection!.Totals);
        foreach (var original in rows.Where(r => !r.IsSub || r.Id == 7))
            Assert.Equal(original,familyProjection.PositionsInOrder.Single(r => r.Id == original.Id));
        var after = m with { Positions = m.Positions.Select((p,i) => p with { Qty = projected[i].Qty }).ToArray() };
        var old = MaterialsTileTotals.CountSnapshot(m.Positions);
        var patch = MaterialsKpPatchPlan.TryCreate(m,after,series.Length,"kp")!;
        var delta = MaterialsTileTotals.TryApplyExactTotalDelta(old,patch);
        Assert.Equal(MaterialsTileTotals.Count(after.Positions),delta!.Total); Assert.Equal(old.Total.Cost+7.75m+(fourth ? 5m : 0m),delta.Total.Cost);
        Assert.Equal(old.Total.Cov,delta.Total.Cov); Assert.Equal(old.Total.Rev,delta.Total.Rev);
        Assert.True(SqlServerCostSummary.MatchesComponentSnapshot(c,m.Positions[5],after.Positions[5]));
        Assert.False(SqlServerCostSummary.MatchesComponentSnapshot(c,m.Positions[5],after.Positions[5] with { Price=70m }));
        Assert.False(SqlServerCostSummary.MatchesComponentSnapshot(c,m.Positions[5] with { Qty=3m }));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[series[0],series[1],series[2] with { Writer=null }],default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[series[0],series[1],series[2] with { Writer=b }],default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Positions = m.Positions.Take(6).ToArray() },series,default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Positions = m.Positions.Select(p =>
            p.Id == 7 ? p with { ParentId=6 } : p).ToArray() },series,default));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Locked=true },series,default));
        Assert.Throws<OperationCanceledException>(() => SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,series,new(true)));
        Assert.Equal(6m,m.Positions[5].Qty); Assert.Equal(6m,e.PositionsInOrder[5].Qty);
    }
}

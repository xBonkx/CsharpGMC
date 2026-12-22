using System.Data;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsComponentRootSaleTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private readonly Guid _epoch = Guid.NewGuid(), _session = Guid.NewGuid();

    private SqlWritePreparedCommand Command(long id, long? parent, string input, Guid? session = null)
    {
        var row = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key,object? value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{key}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(row,value);
        Set(nameof(row.Schema32Fixture),true); Set(nameof(row.ProtocolEpoch),_epoch); Set(nameof(row.ContractId),12L);
        Set(nameof(row.ObjectId),13L); Set(nameof(row.SystemId),14L); Set(nameof(row.PositionId),id);
        Set(nameof(row.ParentId),parent); Set(nameof(row.ComponentNumeric),parent.HasValue); Set(nameof(row.Field),"note");
        Set(nameof(row.Name),SqlWriteValue.From(parent.HasValue ? "Болт" : "Муфта")); Set(nameof(row.Unit),SqlWriteValue.From("шт"));
        Set(nameof(row.CatalogId),SqlWriteValue.From(null)); Set(nameof(row.Form),SqlWriteValue.From(""));
        var cell = new SqlScopedNumericCell(row,parent.HasValue ? SqlPositionNumericField.Quantity : SqlPositionNumericField.SalePrice,
            SqlWriteValue.From(parent.HasValue ? 6d : 10.015d),SqlWriteValue.From(null));
        var n = parent.HasValue
            ? SqlPurchasePriceKeyCommand.CreateOwnedLogical(Nonce,cell,Guid.NewGuid(),session ?? _session,input,requireInEstimate:true)
            : SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(Nonce,cell,Guid.NewGuid(),session ?? _session,input);
        return SqlWriteExecutor.Prepare(n.Intent,n);
    }

    private static SqlWriteExecutionResult Confirm(SqlWritePreparedCommand cmd) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));

    [Fact]
    public void FIFOAndReadbackOwnTwoDifferentOperationsNotAnAtomicOrRepeatWrite()
    {
        var qty = Command(2,1,"9"); var sale = Command(4,null,"12.345");
        Assert.True(SqlServerCostSummary.IndependentMaterialComponentSale(qty,sale));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentSale(sale,qty));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentSale(qty,Command(1,null,"12")));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentSale(qty,Command(2,null,"12")));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentSale(qty,Command(4,null,"2+10")));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentSale(qty,Command(4,null,"12",Guid.NewGuid())));
        var q = (SqlPurchasePriceKeyCommand)qty.Adapter; var p = (SqlPurchasePriceKeyCommand)sale.Adapter;
        var qr = Confirm(qty); var pr = Confirm(sale);
        var cells = new Dictionary<(long,string),SqlScopedNumericCell> {
            [(2,"qty")]=q.AdvanceOwnedLogical(_session,qr), [(4,"price")]=p.AdvanceOwnedLogical(_session,pr) };
        Assert.True(q.MatchesOwnedReadback(qr.Receipt!,cells)); Assert.True(p.MatchesOwnedReadback(pr.Receipt!,cells));
        Assert.Equal(new long[]{2}, SqlServerCostSummary.MaterialComponentReceiptIds([(p,pr.Receipt!),(q,qr.Receipt!)],[qty,sale]));
        Assert.Equal(new long[]{2}, SqlServerCostSummary.MaterialComponentReceiptIds([(q,qr.Receipt!)],[qty,sale]));
        Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds([(q,qr.Receipt!),(p,qr.Receipt!)],[qty,sale]));
        var priceUndo = p.CreateInverse(_session,pr,Guid.NewGuid());
        var quantityUndo = q.CreateInverse(_session,qr,Guid.NewGuid());
        Assert.Equal(10.015d,priceUndo.Intent.Changes.Single(c => c.Target.Field=="price").Desired.Value);
        Assert.Equal(6d,quantityUndo.Intent.Changes.Single(c => c.Target.Field=="qty").Desired.Value);
        Assert.Throws<InvalidOperationException>(() => p.CreateInverse(_session,qr,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => p.CreateInverse(_session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(true,"percent")]
    [InlineData(false,"pos")]
    public void CompleteMixedPostimageChangesPayableAndTilesAndKeepsParentAndHiddenSibling(bool vatTop,string mode)
    {
        var q = Command(2,1,"9"); var s = Command(4,null,"12.345");
        SqlServerCostSummary.MaterialsComponentInput child = new(2,1,q.Intent.Changes,q);
        using var settings = new DataTable(); settings.Columns.Add("key"); settings.Columns.Add("rules");
        settings.Rows.Add("test",vatTop ? """{"round_rows":true,"vat_top":true}""" : "{}");
        using var reader = settings.CreateDataReader(); var rules = TagRules.Read(reader);
        var terms = new TotalsContract(12,"kp","test",22m,mode,0m,4.25m,5m,3m,7m);
        EstimateRow Row(int id,int? parent,string name,decimal qty,decimal price,decimal plan) =>
            new(RowKind.Position,parent.HasValue ? 2 : 1,id,id,parent.HasValue,id.ToString(),name,"шт",qty,price,Money.Round2(qty*price),plan,false,"")
                { SystemId=14,ParentPositionId=parent,WorkPrice=1.531m };
        EstimateRow[] rows = [Row(1,null,"Насос",3m,14.555m,8m),Row(2,1,"Болт",6m,99m,3m),
            Row(3,1,"Шайба",7m,20m,4m),Row(4,null,"Муфта",3m,10.015m,2.1m)];
        var header = new EstimateRow(RowKind.System,0,0,0,false,"","П1","",0,0,0,null,false,"") { SystemId=14 };
        ContractTotals Total(IEnumerable<EstimateRow> r) => Totals.CalculateOne(rules,terms,[new(14,0m)],
            r.Select(p=>new TotalsPosition(p.SystemId,p.Qty,p.Price,p.WorkPrice!.Value,false,p.IsSub)).ToArray(),rows.Length);
        var before = Total(rows);
        var e = new EstimateDocument(12,"","","","","test",22m,vatTop,false,"",1,rows.Length,[header,..rows],rows,before)
            { RoundRows=vatTop,SmrMode=mode,SmrPercent=terms.SmrPercent,Statistics=new(before.Materials,before.Smr,0m) };
        var m = new CostMaterialsData([],rows.Select(r=>new CostMaterialsPosition(r.Id,14,r.ParentPositionId,r.Name,r.Unit,
            r.Qty,r.Price,r.PurchasePrice,r.Id==2 ? 1.25m : null,"","","",false)).ToArray(),terms.Transport,null,false);
        var post = rows.Select(r=>r.Id switch { 2=>r with { Qty=9m },4=>r with { Price=12.345m },_=>r }).ToArray();
        var expected=Total(post);
        var total=SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[child],default,s);
        Assert.NotEqual(before.Total,expected.Total); Assert.Equal(expected,total);
        var tab=SqlServerCostTotals.ProjectTotals(new(0,0,0,0,0,0,expected.Materials,expected.Smr),expected,0,vatTop,false,false,
            0,expected.Pnr,0,expected.Transport,0,0,0);
        Assert.Equal(tab.Total,total!.Total); Assert.Equal(tab.Vat,SqlServerCostTotals.DisplayVat(total,vatTop));
        Assert.Equal(tab.DiscountPercent,total.DiscountPercent);
        var projected=EstimateEditPreview.TryComponentQuantities(e,[new(2,"qty","9")],new Dictionary<int,int>{[2]=1},default,new(4,"price","12.345"));
        Assert.Equal(expected,projected!.Totals); Assert.Equal(rows[0],projected.PositionsInOrder[0]); Assert.Equal(rows[2],projected.PositionsInOrder[2]);
        var old=MaterialsTileTotals.CountSnapshot(m.Positions);
        var next=m with { Positions=m.Positions.Select((p,i)=>p with { Qty=post[i].Qty,Price=post[i].Price }).ToArray() };
        var delta=MaterialsTileTotals.TryApplyExactTotalDelta(old,MaterialsKpPatchPlan.TryCreate(m,next,2,"kp")!);
        Assert.Equal(MaterialsTileTotals.Count(next.Positions),delta!.Total);
        Assert.Equal(old.Total.Cost+3.75m,delta.Total.Cost); Assert.Equal(old.Total.Rev+6.99m,delta.Total.Rev);
        Assert.Equal(old.Total.Cov-old.Total.Cost+6.99m-3.75m,delta.Total.Cov-delta.Total.Cost);
        Assert.True(SqlServerCostSummary.MatchesRootSaleSnapshot(s,m.Positions[3],next.Positions[3]));
        Assert.False(SqlServerCostSummary.MatchesRootSaleSnapshot(s,m.Positions[3],next.Positions[3] with { Plan=0m }));
        ContractTotals? With(IEnumerable<CostMaterialsPosition> p)=>SqlServerCostSummary.PreviewMaterialsComponentFamily(
            e,m with { Positions=p.ToArray() },[child],default,s);
        Assert.Null(With(m.Positions.Where(p=>p.Id!=3)));
        Assert.Null(With(m.Positions.Select(p=>p.Id==4?p with { Price=10.02m }:p)));
        Assert.Null(With(m.Positions.Select(p=>p.Id==4?p with { Fact=2m }:p)));
        Assert.Null(With(m.Positions.Select(p=>p.Id==3?p with { ParentId=4 }:p)));
        Assert.Null(With(m.Positions.Append(m.Positions[1] with { Id=5, ParentId=4 })));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[child with { Writer=null }],default,s));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e with { MoneyFromStages=true },m,[child],default,s));
        Assert.Throws<OperationCanceledException>(()=>SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[child],new(true),s));
        Assert.Equal(before,e.Totals); Assert.Equal(6m,m.Positions[1].Qty); Assert.Equal(10.015m,m.Positions[3].Price);
    }
}

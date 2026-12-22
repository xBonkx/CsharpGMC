using System.Data;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsComponentRootPlanTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private readonly Guid _epoch = Guid.NewGuid(), _session = Guid.NewGuid();
    private SqlPurchasePriceKeyCommand Number(long id,long? parent,double? original,string input)
    {
        var row=(SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string key,object? value)=>typeof(SqlNoteWriteBaseline)
            .GetField($"<{key}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(row,value);
        Set(nameof(row.Schema32Fixture),true); Set(nameof(row.ProtocolEpoch),_epoch); Set(nameof(row.ContractId),12L);
        Set(nameof(row.ObjectId),13L); Set(nameof(row.SystemId),14L); Set(nameof(row.PositionId),id);
        Set(nameof(row.ParentId),parent); Set(nameof(row.ComponentNumeric),parent.HasValue); Set(nameof(row.Field),"note");
        Set(nameof(row.Name),SqlWriteValue.From(parent.HasValue?"Болт":"Муфта")); Set(nameof(row.Unit),SqlWriteValue.From("шт"));
        Set(nameof(row.CatalogId),SqlWriteValue.From(null)); Set(nameof(row.Form),SqlWriteValue.From(""));
        var cell = new SqlScopedNumericCell(row,parent.HasValue?SqlPositionNumericField.Quantity:SqlPositionNumericField.PurchasePrice,
            SqlWriteValue.From(original),SqlWriteValue.From(null));
        return parent.HasValue
            ? SqlPurchasePriceKeyCommand.CreateOwnedLogical(Nonce,cell,Guid.NewGuid(),_session,input,requireInEstimate:true)
            : SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(Nonce,cell,Guid.NewGuid(),_session,input);
    }
    private static SqlWritePreparedCommand Prepare(SqlPurchasePriceKeyCommand n)=>SqlWriteExecutor.Prepare(n.Intent,n);
    private static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand n)=>new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(n.Intent,n.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));

    [Fact]
    public void OnlyTheGuardedPlanEntersThePairAndBothReceiptsRemainIndependent()
    {
        var q = Number(2,1,6,"9"); var plain = Number(4,null,null,"3.45"); var plan = plain.WithUnsignedComponentPlan();
        var qty = Prepare(q); var second = Prepare(plan);
        var unlocked = new SqlWriteExpectation(new(SqlWriteEntity.Contract,12,"locked"),SqlWriteValue.From(false));
        Assert.DoesNotContain(unlocked,plain.Intent.Expectations);
        Assert.Contains(unlocked,plan.Intent.Expectations);
        Assert.NotEqual(plain.Intent.RequestFingerprint,plan.Intent.RequestFingerprint);
        Assert.Equal(plain.Intent.Changes.ToArray(),plan.Intent.Changes.ToArray());
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentPrice(qty,Prepare(plain)));
        Assert.True(SqlServerCostSummary.IndependentMaterialComponentPrice(qty,second));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentSale(qty,second));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentPrice(qty,Prepare(Number(1,null,null,"3.45").WithUnsignedComponentPlan())));
        Assert.Throws<SqlWriteDependencyException>(()=>Number(4,null,2,"1+3").WithUnsignedComponentPlan());
        var qr = Confirm(q); var pr = Confirm(plan);
        Assert.Equal(new long[]{2},SqlServerCostSummary.MaterialComponentReceiptIds([(plan,pr.Receipt!),(q,qr.Receipt!)],[qty,second]));
        Assert.Null(SqlServerCostSummary.MaterialComponentReceiptIds([(plan,Confirm(plain).Receipt!),(q,qr.Receipt!)],[qty,second]));
        var cells = new Dictionary<(long,string),SqlScopedNumericCell>{
            [(2,"qty")]=q.AdvanceOwnedLogical(_session,qr), [(4,"purchase_price")]=plan.AdvanceOwnedLogical(_session,pr) };
        Assert.True(q.MatchesOwnedReadback(qr.Receipt!,cells)); Assert.True(plan.MatchesOwnedReadback(pr.Receipt!,cells));
        cells.Remove((4,"purchase_price")); Assert.False(plan.MatchesOwnedReadback(pr.Receipt!,cells));
        var undo = plan.CreateInverse(_session,pr,Guid.NewGuid());
        Assert.Contains(unlocked,undo.Intent.Expectations);
        Assert.Null(undo.Intent.Changes.Single(c=>c.Target.Field=="purchase_price").Desired.Value);
        var redo = undo.CreateInverse(_session,Confirm(undo),Guid.NewGuid());
        Assert.Contains(unlocked,redo.Intent.Expectations);
        Assert.Equal(3.45d,redo.Intent.Changes.Single(c=>c.Target.Field=="purchase_price").Desired.Value);
        Assert.Equal(6d,q.CreateInverse(_session,qr,Guid.NewGuid()).Intent.Changes.Single(c=>c.Target.Field=="qty").Desired.Value);
        Assert.Throws<InvalidOperationException>(()=>plan.CreateInverse(_session,qr,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>plan.CreateInverse(_session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(2.1d)]
    public void MixedPlanChangesProcurementAndCoverageNotTheContract(double? previous)
    {
        decimal? oldPlan=previous is double native?Money.FromDouble(native):null;
        var q=Prepare(Number(2,1,6,"9")); var p=Prepare(Number(4,null,previous,"3.45").WithUnsignedComponentPlan());
        SqlServerCostSummary.MaterialsComponentInput child=new(2,1,q.Intent.Changes,q);
        using var settings=new DataTable(); settings.Columns.Add("key");settings.Columns.Add("rules");
        settings.Rows.Add("test","""{"round_rows":true,"vat_top":true}""");
        using var reader=settings.CreateDataReader(); var rules=TagRules.Read(reader);
        var terms=new TotalsContract(12,"kp","test",22m,"percent",0m,4.25m,5m,3m,7m);
        EstimateRow Row(int id,int? parent,string name,decimal qty,decimal price,decimal? plan)=>
            new(RowKind.Position,parent.HasValue?2:1,id,id,parent.HasValue,id.ToString(),name,"шт",qty,price,Money.Round2(qty*price),plan,false,"")
                { SystemId=14,ParentPositionId=parent,WorkPrice=1.531m };
        EstimateRow[] rows=[Row(1,null,"Насос",3m,14.555m,8m),Row(2,1,"Болт",6m,99m,3m),
            Row(3,1,"Шайба",7m,20m,4m),Row(4,null,"Муфта",3m,10.015m,oldPlan)];
        var header=new EstimateRow(RowKind.System,0,0,0,false,"","П1","",0,0,0,null,false,""){ SystemId=14 };
        ContractTotals Total(IEnumerable<EstimateRow> r)=>Totals.CalculateOne(rules,terms,[new(14,0m)],r.Select(x=>
            new TotalsPosition(x.SystemId,x.Qty,x.Price,x.WorkPrice!.Value,false,x.IsSub)).ToArray(),rows.Length);
        var before=Total(rows);
        var e=new EstimateDocument(12,"","","","","test",22m,true,false,"",1,rows.Length,[header,..rows],rows,before)
            { RoundRows=true,SmrMode=terms.SmrMode,SmrPercent=terms.SmrPercent,Statistics=new(before.Materials,before.Smr,0m) };
        var m=new CostMaterialsData([],rows.Select(r=>new CostMaterialsPosition(r.Id,14,r.ParentPositionId,r.Name,r.Unit,
            r.Qty,r.Price,r.PurchasePrice,r.Id==2?1.25m:null,"","","",false)).ToArray(),terms.Transport,null,false);
        var post=rows.Select(r=>r.Id switch {2=>r with { Qty=9m },4=>r with { PurchasePrice=3.45m },_=>r}).ToArray();
        var total=SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[child],default,p);
        Assert.Equal(Total(post),total); Assert.Equal(before,total);
        var tab=SqlServerCostTotals.ProjectTotals(new(0,0,0,0,0,0,before.Materials,before.Smr),before,0,true,false,false,
            0,before.Pnr,0,before.Transport,0,0,0);
        Assert.Equal(tab.Total,total!.Total); Assert.Equal(tab.Vat,total.Vat); Assert.Equal(tab.DiscountPercent,total.DiscountPercent);
        var next=m with { Positions=m.Positions.Select((x,i)=>x with { Qty=post[i].Qty,Plan=post[i].PurchasePrice }).ToArray() };
        var old=MaterialsTileTotals.CountSnapshot(m.Positions);
        var change=MaterialsTileTotals.TryApplyExactTotalDelta(old,MaterialsKpPatchPlan.TryCreate(m,next,2,"kp")!);
        var now=change!.Total;
        Assert.Equal(MaterialsTileTotals.Count(next.Positions),now); Assert.Equal(old.Total.Rev,now.Rev);
        Assert.Equal(old.Total.Cost + 3.75m + 3m*(3.45m-(oldPlan??0m)),now.Cost);
        Assert.Equal(old.Total.Cov + (oldPlan.HasValue?0m:30.045m),now.Cov);
        Assert.Equal(old.Total.Missing-(oldPlan.HasValue?0:1),now.Missing);
        Assert.True(SqlServerCostSummary.MatchesRootPriceSnapshot(p,m.Positions[3],next.Positions[3]));
        Assert.False(SqlServerCostSummary.MatchesRootPriceSnapshot(p,m.Positions[3],next.Positions[3] with { Price=12m }));
        Assert.False(SqlServerCostSummary.MatchesRootPriceSnapshot(p,m.Positions[3] with { Plan=oldPlan.HasValue?null:0m }));
        Assert.False(SqlServerCostSummary.MatchesRootPriceSnapshot(p,m.Positions[3] with { Fact=1m }));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Locked=true },[child],default,p));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Positions=m.Positions.Where(x=>x.Id!=3).ToArray() },[child],default,p));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Positions=m.Positions.Select(x=>
            x.Id==4?x with { NativeProcurementId=17 }:x).ToArray() },[child],default,p));
        Assert.Equal(before,e.Totals); Assert.Equal(oldPlan,m.Positions[3].Plan); Assert.Equal(6m,m.Positions[1].Qty);
    }
}

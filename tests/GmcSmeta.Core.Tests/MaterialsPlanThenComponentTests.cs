using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsPlanThenComponentTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private readonly Guid _epoch = Guid.NewGuid(), _session = Guid.NewGuid();

    private SqlScopedNumericCell Original(long id, long? parent, double? previous, string? formula = null)
    {
        using var native = new DataTable();
        Type[] types = [typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string),typeof(long)];
        foreach (var t in types) native.Columns.Add("c"+native.Columns.Count,t);
        native.Rows.Add(_epoch,14L,13L,"Строка "+id,"шт",DBNull.Value,"","КП","Система","",(object?)parent ?? DBNull.Value);
        using var r = native.CreateDataReader(); Assert.True(r.Read());
        var basis = new SqlNoteWriteBaseline(r,12,id,true,parentOrdinal:10,componentNumeric:parent.HasValue);
        return new SqlScopedNumericCell(basis,parent.HasValue ? SqlPositionNumericField.Quantity : SqlPositionNumericField.PurchasePrice,
            SqlWriteValue.From(previous),SqlWriteValue.From(formula));
    }

    private SqlPurchasePriceKeyCommand Number(long id, long? parent, double? previous, string input)
    {
        var cell = Original(id,parent,previous);
        return parent.HasValue
            ? SqlPurchasePriceKeyCommand.CreateOwnedLogical(Nonce,cell,Guid.NewGuid(),_session,input,requireInEstimate:true)
            : SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(Nonce,cell,Guid.NewGuid(),_session,input);
    }

    private static SqlWritePreparedCommand Prepare(SqlPurchasePriceKeyCommand n) => SqlWriteExecutor.Prepare(n.Intent,n);
    private static SqlWriteExecutionResult Confirm(SqlPurchasePriceKeyCommand n) => new(SqlWriteExecutionState.ConfirmedApplied,
        new SqlWriteReceipt(n.Intent,n.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));

    [Fact]
    public void OffscreenLeafFromFullSnapshotSkipsFormulaAndRequiresTheSameNativePublication()
    {
        CostMaterialsPosition Row(long id, long? parent) =>
            new(id,14,parent,"Строка "+id,"шт",2,4m,2m,null,"","","",false);
        var parent = Row(52,null); var folded = Row(53,52); var formula = Row(51,52);
        var root = Row(1,null); var hidden = new CostMaterialsData([(14,"Система",false,null)],
            [root,parent,formula,folded],0,null,false);
        var leafQty = Original(53,52,2d);
        var numbers = new Dictionary<(long,string),SqlScopedNumericCell> {
            [(51,"qty")] = Original(51,52,2d,"2"), [(53,"qty")] = leafQty };
        var roots = new Dictionary<long,CostMaterialsPosition> { [52] = parent };
        var nonLeaves = new HashSet<long> {52};
        SqlServerCostSummary.MaterialPlanLeaf? Find(CostMaterialsData data) =>
            SqlServerCostSummary.FindMaterialPlanLeaf(data,roots,nonLeaves,numbers,12,_epoch,default);
        var witness = Assert.IsType<SqlServerCostSummary.MaterialPlanLeaf>(Find(hidden));
        var index = hidden.Positions.ToDictionary(p=>p.Id);
        Assert.True(witness.IsCurrent(root.Id,index,numbers,12,_epoch));
        index[53] = folded with {}; // an equal snapshot can reuse its published WPF hierarchy
        Assert.True(witness.IsCurrent(root.Id,index,numbers,12,_epoch));
        Assert.False(witness.IsCurrent(52,index,numbers,12,_epoch));
        Assert.False(witness.IsCurrent(root.Id,index,numbers,13,_epoch));
        Assert.False(witness.IsCurrent(root.Id,index,numbers,12,Guid.NewGuid()));
        index[53] = folded with {Qty=3m};
        Assert.False(witness.IsCurrent(root.Id,index,numbers,12,_epoch));
        Assert.Null(Find(hidden with {Positions=[root,parent,formula,index[53]]}));
        index[53] = folded; numbers[(53,"qty")] = Original(53,52,2d);
        Assert.False(witness.IsCurrent(root.Id,index,numbers,12,_epoch));
        Assert.Null(Find(hidden with {Locked=true}));
        nonLeaves.Add(53); Assert.Null(Find(hidden)); // nested child cannot justify the plan writer
        nonLeaves.Remove(53); numbers.Remove((53,"qty")); Assert.Null(Find(hidden));
    }

    [Fact]
    public void GuardBelongsToTheFirstTicketBeforeAdmissionAndNeverRetrofittedToARegularReceipt()
    {
        var open = new CostMaterialsData([],[],0,null,false);
        var plain = Number(1,null,null,"7.35"); var q = Number(3,2,2,"3.5");
        Assert.Same(plain,SqlServerCostSummary.ProtectMaterialPlanOrigin(plain,open with { Locked=true }));
        foreach (var standalone in new[] { Number(1,null,7.35,"7.35"),Number(1,null,7.35,""),Number(1,null,7.35,"7+2"),q })
            Assert.Same(standalone,SqlServerCostSummary.ProtectMaterialPlanOrigin(standalone,open));
        var guarded = SqlServerCostSummary.ProtectMaterialPlanOrigin(plain,open);
        var first = Prepare(guarded); var second = Prepare(q);
        var unlocked = new SqlWriteExpectation(new(SqlWriteEntity.Contract,12,"locked"),SqlWriteValue.From(false));
        Assert.DoesNotContain(unlocked,plain.Intent.Expectations); Assert.Contains(unlocked,first.Intent.Expectations);
        Assert.Equal(plain.Intent.OperationId,first.Intent.OperationId); Assert.NotEqual(plain.Intent.RequestFingerprint,first.Intent.RequestFingerprint);
        Assert.True(SqlServerCostSummary.IndependentMaterialComponentPrice(second,first));
        Assert.False(SqlServerCostSummary.IndependentMaterialComponentPrice(second,Prepare(plain)));
        var ps = Confirm(guarded); var qs = Confirm(q);
        long[]? Read(params (ISqlWriteAdapter,SqlWriteReceipt)[] records) =>
            SqlServerCostSummary.MaterialComponentReceiptIds(records,[first,second]);
        Assert.Null(Read((guarded,ps.Receipt!))); // root-only prefix needs no child projection
        Assert.Null(Read((q,qs.Receipt!))); Assert.Null(Read((guarded,Confirm(plain).Receipt!),(q,qs.Receipt!)));
        Assert.Equal(new long[]{3},Read((q,qs.Receipt!),(guarded,ps.Receipt!)));
        var cells = new Dictionary<(long,string),SqlScopedNumericCell> {
            [(1,"purchase_price")]=guarded.AdvanceOwnedLogical(_session,ps),[(3,"qty")]=q.AdvanceOwnedLogical(_session,qs) };
        Assert.True(guarded.MatchesOwnedReadback(ps.Receipt!,cells)); Assert.True(q.MatchesOwnedReadback(qs.Receipt!,cells));
        cells.Remove((3,"qty")); Assert.False(q.MatchesOwnedReadback(qs.Receipt!,cells));
        Assert.Equal(2d,q.CreateInverse(_session,qs,Guid.NewGuid()).Intent.Changes.Single(c=>c.Target.Field=="qty").Desired.Value);
        var undo = guarded.CreateInverse(_session,ps,Guid.NewGuid());
        Assert.Null(undo.Intent.Changes.Single(c=>c.Target.Field=="purchase_price").Desired.Value); Assert.Contains(unlocked,undo.Intent.Expectations);
        Assert.Throws<InvalidOperationException>(()=>guarded.CreateInverse(_session,Confirm(plain),Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>q.CreateInverse(_session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    public void BothPaintsKeepContractTotalsAndMatchExactCostCoverageAndMissingCount(double? previous)
    {
        EstimateRow Row(int id,int? parent,decimal q,decimal p,decimal? plan)=>new(RowKind.Position,parent.HasValue?2:1,id,id,
            parent.HasValue,id.ToString(),"Строка "+id,"шт",q,p,Money.Round2(q*p),plan,false,""){ SystemId=14,ParentPositionId=parent };
        EstimateRow[] rows=[Row(1,null,5,5.25m,(decimal?)previous),Row(2,null,4,10m,1m),Row(3,2,2,14m,2m),Row(4,2,1,7m,3m)];
        var header=new EstimateRow(RowKind.System,0,0,0,false,"","Система","",0,0,0,null,false,""){SystemId=14};
        var confirmed=new ContractTotals(12,"kp","test",22,0,0,0,0,0,4,0,0,3);
        var basis=new EstimateDocument(12,"","","","","test",22,true,false,"",1,4,[header,..rows],rows,confirmed){
            RoundRows=true,SmrMode="percent",SmrPercent=4 };
        var e=EstimateDeletePreview.Calculate(basis,basis.Rows,true);
        var positions=rows.Select(r=>new CostMaterialsPosition(r.Id,14,r.ParentPositionId,r.Name,r.Unit,
            r.Qty,r.Price,r.PurchasePrice,r.Id==3?1.25m:null,"","","",false)).ToArray();
        var m=new CostMaterialsData([],positions,0,null,false);
        var p=Prepare(SqlServerCostSummary.ProtectMaterialPlanOrigin(Number(1,null,previous,"7.35"),m));
        var q=Prepare(Number(3,2,2,"3.5"));
        SqlServerCostSummary.MaterialsComponentInput child=new(3,2,q.Intent.Changes,q);
        var after=m with { Positions=positions.Select(x=>x.Id switch { 1=>x with { Plan=7.35m },3=>x with { Qty=3.5m },_=>x }).ToArray() };
        Assert.True(SqlServerCostSummary.MatchesRootPriceSnapshot(p,positions[0],after.Positions[0]));
        Assert.False(SqlServerCostSummary.MatchesRootPriceSnapshot(p,positions[0] with { Plan=previous is null ? 0m : null }));
        Assert.Equal(e.Totals,SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m,[child],default,p));
        var old=MaterialsTileTotals.CountSnapshot(positions);
        var tiles=MaterialsTileTotals.TryApplyExactTotalDelta(old,MaterialsKpPatchPlan.TryCreate(m,after,2,"kp")!)!.Total;
        Assert.Equal(MaterialsTileTotals.Count(after.Positions),tiles); Assert.Equal(old.Total.Rev,tiles.Rev);
        Assert.Equal(old.Total.Cost + 5m*7.35m + 1.5m*1.25m,tiles.Cost);
        Assert.Equal(old.Total.Cov + (previous is null ? 5m*5.25m : 0m),tiles.Cov);
        Assert.Equal(old.Total.Missing-(previous is null ? 1 : 0),tiles.Missing);
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e,m with { Positions=positions[..3] },[child],default,p));
        Assert.Null(SqlServerCostSummary.PreviewMaterialsComponentFamily(e with { Locked=true },m,[child],default,p));
    }
}

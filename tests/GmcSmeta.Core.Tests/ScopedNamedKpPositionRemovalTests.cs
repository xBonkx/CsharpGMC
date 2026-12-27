using GmcSmeta.Core.Db;
using Row=GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedNamedKpPositionRemovalTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private static readonly SqlSectionIdentity Owner=new(12,14,Guid.NewGuid(),"kp","kp",
        null,null,null,"",null,null,null,false,true);
    private static Row Native(long id,long? parent=null) =>
        new(id,17,parent,null,false,SqlWriteValue.From("Воздуховод"),SqlWriteValue.From("м"),
            SqlWriteValue.From(null),SqlWriteValue.From(6d),SqlWriteValue.From(1.25d),SqlWriteValue.From(null),
            SqlWriteValue.From("""{"qty":"=2*3"}"""));
    private static SqlEstimateIdentityOriginal Original(SqlSectionIdentity owner,bool estimateCells=true) =>
        new(Nonce,owner,[Native(1),Native(2,1),Native(3,1)]){EstimateCells=estimateCells};

    [Fact]
    public void NamedOrdinaryKpAdmitsSiblingsWithOneRetainedParentButNotRootsOrSpecialForm()
    {
        var named=Original(Owner);
        Assert.True(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(named,[2]));
        Assert.True(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(named,[3,2]));
        foreach(var ids in new long[][]{[],[1],[1,2],[2,9],[9]})
            Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(named,ids));
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(Original(Owner,false),[2]));
        foreach(var owner in new[]{
            Owner with {Form="general"},Owner with {Form="main"},Owner with {Locked=true},
            Owner with {Kind="main"},Owner with {Kind="dop"},Owner with {CompanyId=5},
            Owner with {StageOf=23},Owner with {AgreementId=25},Owner with {BaseContractId=26},
            Owner with {AnnexNumber="1"},Owner with {ParentKind="main"}})
            Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(Original(owner),[2]));
        // Preserve the existing empty-form eligibility; this is not a new
        // contract-level permission for other forms or special documents.
        Assert.True(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(Original(Owner with {Form=""}),[1]));
    }

    private static Dictionary<SqlWriteTarget,SqlWriteValue> Cells(SqlEstimateIdentityOriginal identity)
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        foreach(var row in identity.Rows.Values)
        {
            void Cell(string field,object? value)=>cells.Add(new(SqlWriteEntity.Position,row.Id,field),SqlWriteValue.From(value));
            Cell("qty",6d); Cell("price",row.Parent is null?10d:0d); Cell("purchase_price",2d);
            Cell("work_price",null); Cell("formulas",row.Formulas.Value);
        }
        return cells;
    }

    [Fact]
    public void LocalFormulaAndManualAreaChildPlanOwnsOnlySelectedNativeIdAndRetainsFamily()
    {
        var identity=Original(Owner);
        var cells=Cells(identity);
        var plan=Assert.IsType<SqlEstimateIdentityCommand.PositionRemovalSelection>(
            SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[2]));
        Assert.Equal(new long[]{2},plan.Physical.Order().ToArray());
        Assert.Equal(new long[]{1,3},plan.Retained);
        var key=new SqlWriteTarget(SqlWriteEntity.Position,3,"qty");
        cells[key]=SqlWriteValue.From(double.BitIncrement(6d));
        Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[2]));
        cells[key]=SqlWriteValue.From(6d);
        foreach(var changed in new[]{
            identity.Rows[3] with {Extra=SqlWriteValue.From("""{"m2_sys":17,"m2_order":1}""")},
            identity.Rows[3] with {Formulas=SqlWriteValue.From("""{"qty":"=@2"}""")},
            identity.Rows[3] with {Parent=2},
            identity.Rows[3] with {StageSource=88}})
        {
            var changedIdentity=new SqlEstimateIdentityOriginal(Nonce,Owner,[identity.Rows[1],identity.Rows[2],changed])
                {EstimateCells=true};
            Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(changedIdentity,Cells(changedIdentity),[2]));
        }
    }

    [Fact]
    public void SiblingSelectionOwnsOnlyChosenComponentsAndKeepsNativeFormulaAndAreaWitnesses()
    {
        var identity=new SqlEstimateIdentityOriginal(Nonce,Owner,
            [Native(1),Native(2,1),Native(3,1),Native(4,1),Native(5),Native(6,5)]){EstimateCells=true};
        var cells=Cells(identity);
        var plan=Assert.IsType<SqlEstimateIdentityCommand.PositionRemovalSelection>(
            SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[4,2]));
        Assert.Equal(new long[]{2,4},plan.Physical.Order().ToArray());
        Assert.Equal(new long[]{1,3},plan.Retained);
        Assert.True(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,[4,2]));
        Assert.True(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,[2,6]));
        Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[2,2]));
        // Both every selected row and the unselected sibling need the exact
        // current native operand; an equal displayed amount is not proof.
        foreach(var id in new long[]{2,3,4})
        {
            var key=new SqlWriteTarget(SqlWriteEntity.Position,id,"qty");
            cells[key]=SqlWriteValue.From(double.BitIncrement(6d));
            Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[4,2]));
            cells[key]=SqlWriteValue.From(6d);
        }
        var synthetic=new SqlFinancialGraphOriginal(Nonce,Owner,new SqlLinkedFinancialGraph.Snapshot(Owner.ContractId,cells))
            {EstimateCells=true};
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,synthetic,[4,2]));
    }

    [Fact]
    public void DistinctRetainedRootsInOneSectionOwnOnlySelectedChildrenAndRejectUnprovedSecondFamily()
    {
        Row[] rows=[Native(1),Native(2,1),Native(3,1),Native(4),Native(5,4),Native(6,4),Native(7),Native(8,7)];
        SqlEstimateIdentityOriginal Make(IEnumerable<Row> source)=>new(Nonce,Owner,source){EstimateCells=true};
        var identity=Make(rows);
        long[] ids=[5,2];
        Assert.True(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,ids));
        var cells=Cells(identity);
        var plan=Assert.IsType<SqlEstimateIdentityCommand.PositionRemovalSelection>(
            SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,ids));
        Assert.Equal(new long[]{2,5},plan.Physical.Order().ToArray());
        Assert.Equal(new long[]{1,3,4,6},plan.Retained);
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,[2,5,8]));
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,[2,4,5]));
        var cross=Make(rows.Select(r=>r.Id is 4 or 5 or 6?r with {System=18}:r));
        Assert.True(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(cross,ids));
        var crossPlan=Assert.IsType<SqlEstimateIdentityCommand.PositionRemovalSelection>(
            SqlEstimateIdentityCommand.PlanPositionRemovalFamily(cross,Cells(cross),ids));
        Assert.Equal(new long[]{2,5},crossPlan.Physical.Order().ToArray());
        Assert.Equal(new long[]{1,3,4,6},crossPlan.Retained);
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(cross,[2,3,5]));
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(cross,[1,5]));
        var badParent=Make(cross.Rows.Values.Select(r=>r.Id==5?r with {Parent=1}:r));
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(badParent,ids));
        var mismatched=Make(cross.Rows.Values.Select(r=>r.Id==4?r with {System=17}:r));
        Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(mismatched,Cells(mismatched),ids));
        var crossCells=Cells(cross);
        crossCells[new(SqlWriteEntity.Position,6,"qty")]=SqlWriteValue.From(double.BitIncrement(6d));
        Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(cross,crossCells,ids));
        foreach(var id in new long[]{1,2,3,4,5,6})
        {
            var key=new SqlWriteTarget(SqlWriteEntity.Position,id,"qty");
            cells[key]=SqlWriteValue.From(double.BitIncrement(6d));
            Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,ids));
            cells[key]=SqlWriteValue.From(6d);
        }
        foreach(var changed in new[]{rows[3] with {Parent=7},rows[4] with {StageSource=88},
            rows[5] with {Extra=SqlWriteValue.From("""{"m2_sys":17,"m2_order":1}""")}})
        {
            var bad=Make(rows.Select(r=>r.Id==changed.Id?changed:r));
            Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(bad,Cells(bad),ids));
        }
        var synthetic=new SqlFinancialGraphOriginal(Nonce,Owner,new SqlLinkedFinancialGraph.Snapshot(Owner.ContractId,cells))
            {EstimateCells=true};
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,synthetic,ids));
    }

    [Fact]
    public void StandaloneNamedRootOwnsOnlyItselfAndRequiresAProvedNativePeerInItsSection()
    {
        SqlEstimateIdentityOriginal Make(params Row[] rows)=>new(Nonce,Owner,rows){EstimateCells=true};
        var a=Native(3);var b=Native(4);
        var identity=Make(Native(1),Native(2,1),a,b);
        Assert.True(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,[3]));
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,[1]));
        var cells=Cells(identity);
        Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[3,4]));
        var plan=Assert.IsType<SqlEstimateIdentityCommand.PositionRemovalSelection>(
            SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[3]));
        Assert.Equal(new long[]{3},plan.Physical.Order().ToArray());
        Assert.Equal(new long[]{4},plan.Retained);
        foreach(var bad in new[]{Make(a),Make(a,b with {System=18}),Make(a,b,Native(5,4)),
            Make(a,b with {Extra=SqlWriteValue.From("""{"m2_sys":17,"m2_order":1}""")}),
            Make(a,b with {StageSource=88}),Make(a with {Outside=true},b)})
            Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(bad,Cells(bad),[3]));
        foreach(var id in new long[]{3,4})
        {
            var key=new SqlWriteTarget(SqlWriteEntity.Position,id,"qty");
            cells[key]=SqlWriteValue.From(double.BitIncrement(6d));
            Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[3]));
            cells[key]=SqlWriteValue.From(6d);
        }
        var synthetic=new SqlFinancialGraphOriginal(Nonce,Owner,new SqlLinkedFinancialGraph.Snapshot(Owner.ContractId,cells))
            {EstimateCells=true};
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,synthetic,[3]));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(16)]
    public void NamedStandaloneRootsKeepEveryIndependentPeerAndOnlyRestoreTheirExplicitSelection(int count)
    {
        SqlEstimateIdentityOriginal Make(IEnumerable<Row> rows)=>new(Nonce,Owner,rows){EstimateCells=true};
        var selected=Enumerable.Range(1,count).Select(i=>(long)i).Reverse().ToArray();
        long peer=count+1,otherPeer=count+2,foreignSection=count+3;
        var rows=selected.Select(id=>Native(id)).Concat([Native(peer),Native(otherPeer),Native(foreignSection) with {System=18}]).ToArray();
        var identity=Make(rows);
        var cells=Cells(identity);
        Assert.True(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,selected));
        var plan=Assert.IsType<SqlEstimateIdentityCommand.PositionRemovalSelection>(
            SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,selected));
        Assert.True(plan.Physical.SetEquals(selected));
        Assert.Equal(new[]{peer,otherPeer},plan.Retained);
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,[selected[0],foreignSection]));
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemovalOwner(identity,Enumerable.Range(1,17).Select(i=>(long)i).ToArray()));
        Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[selected[0],selected[0]]));
        Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,[selected[0],foreignSection]));
        var last=Make(rows.Where(r=>r.Id!=peer && r.Id!=otherPeer));
        Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(last,Cells(last),selected));
        foreach(var id in selected.Concat([peer,otherPeer]))
        {
            var key=new SqlWriteTarget(SqlWriteEntity.Position,id,"qty");
            cells[key]=SqlWriteValue.From(double.BitIncrement(6d));
            Assert.Null(SqlEstimateIdentityCommand.PlanPositionRemovalFamily(identity,cells,selected));
            cells[key]=SqlWriteValue.From(6d);
        }
        var synthetic=new SqlFinancialGraphOriginal(Nonce,Owner,new SqlLinkedFinancialGraph.Snapshot(Owner.ContractId,cells))
            {EstimateCells=true};
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,synthetic,selected));
    }

    [Fact]
    public void NamedChildStillRequiresCompleteNativeGraphAndCannotUseSyntheticFormulaMap()
    {
        var identity=Original(Owner);
        var cells=Cells(identity);
        // Real arithmetic and manual area in the source rows are not enough:
        // the nonlegacy owner needs the native, same-checkpoint financial graph.
        Assert.True(new SqlPositionOrderOriginal.ColorFormulaNative(2,true,"""{"qty":"=2*3"}""",6d,0d,2d,null).IsLocal);
        Assert.False(new SqlPositionOrderOriginal.ColorFormulaNative(2,true,"""{"qty":"=2*3"}""",6.01d,0d,2d,null).IsLocal);
        Assert.False(new SqlPositionOrderOriginal.ColorFormulaNative(2,true,"""{"qty":"=@3"}""",6d,0d,2d,null).IsLocal);
        var graph=new SqlLinkedFinancialGraph.Snapshot(Owner.ContractId,cells);
        var financial=new SqlFinancialGraphOriginal(Nonce,Owner,graph){EstimateCells=true};
        Assert.False(graph.HasCompleteNativeSnapshot);
        Assert.False(SqlEstimateIdentityCommand.SupportsPositionRemoval(identity,financial,[2]));
    }
}

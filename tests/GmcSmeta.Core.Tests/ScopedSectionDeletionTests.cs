using GmcSmeta.Core.Db;
using Command=GmcSmeta.Core.Db.SqlEstimateIdentityCommand;
using Section=GmcSmeta.Core.Db.SqlServerDatabase.SectionEntry;
using Native=GmcSmeta.Core.Db.SqlServerDatabase.SectionNativeFields;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSectionDeletionTests
{
    private static readonly SqlSectionIdentity Owner=new(42,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
    private static Section S(long id,long? parent,int order,long? stage=null) =>
        new(id,parent,order,"Система "+id){Native=new Native("Система "+id,null,"","",stage)};
    private static SqlSectionCreateCommand.Original Basis(params Section[] rows) =>
        new(Owner,new SqlServerDatabase.SectionAuditTitleBasis("kp","","","КП"),rows);

    [Fact]
    public void CompleteSectionDeletionCoversRootAndDirectSubsectionsOrOnlyChosenSubsection()
    {
        var sections=new[]{S(7,null,3),S(8,7,9),S(9,7,11),S(10,null,5),S(11,10,7)};
        var basis=Basis(sections);
        Assert.Equal(new long[]{7,8,9},Command.SectionDeletionClosure(basis,7));
        Assert.Equal(new long[]{8},Command.SectionDeletionClosure(basis,8));
        Assert.Null(Command.SectionDeletionClosure(basis,888));
        Assert.Equal(new[]{sections[3] with {Order=0},sections[4] with {Order=1}},
            SqlServerDatabase.PlanSectionDeletion(sections,7));
        Assert.Equal(new[]{sections[0] with {Order=0},sections[2] with {Order=1},sections[3] with {Order=2},
            sections[4] with {Order=3}},SqlServerDatabase.PlanSectionDeletion(sections,8));
        Assert.Equal(new long[]{7},Command.SectionDeletionClosure(Basis(sections[0]),7));
        Assert.Empty(SqlServerDatabase.PlanSectionDeletion([sections[0]],7));
        Assert.Null(Command.SectionDeletionClosure(basis with {Identity=Owner with {Locked=true}},7));
        Assert.Null(Command.SectionDeletionClosure(Basis(sections[0],S(8,7,1),S(9,8,2)),7));
        Assert.Null(Command.SectionDeletionClosure(Basis(sections[0],S(8,99,1)),7));
        Assert.Null(Command.SectionDeletionClosure(Basis(sections[0],S(8,7,1,44)),7));
        Assert.Null(Command.SectionDeletionClosure(Basis(sections[0] with {Native=null}),7));
        Assert.Null(Command.SectionDeletionClosure(Basis(sections[0],sections[0]),7));
    }

    [Fact]
    public void PermanentDeletionSharesNativeClosureAndChecksSemanticEdgesOnBothSidesOfTypedReceipt()
    {
        var code=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.SectionDelete.cs");
        var apply=code.Split("private SqlWriteReceipt ApplySectionDelete(",2)[1]
            .Split("private IReadOnlyDictionary",2)[0];
        const string guard="SqlKpCopyUndoSql.RequireSemanticDeletionEdges";
        Assert.Equal(2,apply.Split(guard,StringSplitOptions.None).Length-1);
        Assert.True(apply.IndexOf(guard,StringComparison.Ordinal)<apply.IndexOf("DeleteScopedSection(",StringComparison.Ordinal));
        var receipt=apply.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal);
        Assert.True(receipt>0 && apply.IndexOf("terminal();",StringComparison.Ordinal)>receipt &&
            apply.LastIndexOf(guard,StringComparison.Ordinal)>receipt);
        Assert.Contains("allowOwnedAreaOrigins:true",apply);
        Assert.Contains("verifyRetiredPositions:true",apply);
        Assert.Contains("SqlWriteGeneratedIds.Encode(Intent,Nonce,plan.RetiredIds,firstNamespaceCount:plan.Systems.Length)",apply);
        Assert.Contains("checkpoint.Cursor.Version!=shown.Version",code);
        Assert.Contains("state.Orders.Keys.ToHashSet().SetEquals(ids)",code);
        Assert.Contains("MatchesResizeDisplayed",code);
        Assert.Contains("RequireRemovedStageRows(conn,tx,contract,plan.Systems,plan.Positions,token)",code);
        var shared=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerSectionActions.cs");
        Assert.Contains("try { DeleteSectionClosure(conn,tx,contractId,chosen,removed); }",shared);
        Assert.Contains("DeleteSectionClosure(conn,tx,owner.ContractId,chosen,removed,exactRows);",shared);
        Assert.Contains("SELECT id FROM #doomed_rows ORDER BY id",shared);
        var app=AppResourceSource.ReadSource("EstimateView.ScopedSectionDelete.cs");
        Assert.Contains("new DeletePositionsDialog(row.Name)",app);
        Assert.Contains("dialog.ShowDialog()!=true || !Current()",app);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",app);
        Assert.Contains("PrepareSectionDeletionAsync",app);
        Assert.DoesNotContain("SqlServerDatabase.DeleteSection(",app);
        var history=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("SqlEstimateIdentityCommand { IsPermanentSectionDelete:true }",history);
        var inverse=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.cs");
        Assert.Contains("if (IsPermanentSectionDelete) throw",inverse);
    }
}

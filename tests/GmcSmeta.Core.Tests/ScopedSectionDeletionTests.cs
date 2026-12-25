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

    [Theory]
    [InlineData("kp","спецформа",false,false)]
    [InlineData("main","legal",true,false)]
    [InlineData("main","legal",true,true)]
    [InlineData("main","historic",false,false)]
    [InlineData("dop","legal",true,false)]
    [InlineData("dop","legal",true,true)]
    [InlineData("dop","historic",false,false)]
    public void OrdinaryLegalClosureDoesNotGrantSystemCreation(string kind,string form,bool mapped,bool numbered)
    {
        var owner=Owner with {
            Kind=kind,Form=form,AgreementId=mapped?80:null,AgreementVersion=mapped?"0000000000000001":null,
            CompanyId=mapped?90:null,BaseContractId=mapped&&kind=="dop"?21:null,
            Number=kind=="kp"?null:"Договор №42",BaseNumber=mapped&&kind=="dop"?"Договор №21":null,
            AnnexNumber=numbered&&kind=="main"?"1":""
        };
        var tree=new[]{S(7,null,3),S(8,7,9),S(9,7,11),S(10,null,5)};
        var basis=Basis(tree) with { Identity=owner,Title=new(kind,owner.Number,"25.12.2026","Документ") };
        Assert.False(SqlSectionCreateCommand.Supports(owner));
        Assert.True(Command.SupportsSectionDeletion(owner));
        Assert.Equal(new long[]{7,8,9},Command.SectionDeletionClosure(basis,7));
        Assert.Equal(new long[]{9},Command.SectionDeletionClosure(basis,9));
        Assert.Null(Command.SectionDeletionClosure(basis with {Identity=owner with {Locked=true}},7));
        Assert.Null(Command.SectionDeletionClosure(basis with {Identity=owner with {StageOf=99}},7));
        Assert.Null(Command.SectionDeletionClosure(basis with {Identity=owner with {Kind="unknown"}},7));
        Assert.Null(Command.SectionDeletionClosure(basis with {Identity=owner with {Schema32Fixture=false}},7));
        Assert.Null(Command.SectionDeletionClosure(basis with {Sections=[tree[0],S(8,7,9,99)]},7));
        var scopes=owner.IdentityScopes().ToArray();
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,owner.ContractId,SqlWriteScopeRole.Structure),
            SqlWriteLockMode.Exclusive),scopes);
        if(owner.AgreementId is long agreement)
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Agreement,agreement,SqlWriteScopeRole.State),
                SqlWriteLockMode.Shared),scopes);
        if(owner.BaseContractId is long main)
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,main,SqlWriteScopeRole.Membership),
                SqlWriteLockMode.Shared),scopes);
    }

    [Fact]
    public void LegalDeletionUsesNumberedHistoricalOwnerButNeverLiveLabelOrSignedStagePermission()
    {
        var sql=SqlSectionOrderOriginal.SectionDeletionIdentitySql;
        Assert.Contains("r.agreement_id IS NULL AND r.base_contract_id IS NULL",sql);
        Assert.Contains("DATALENGTH(r.annex_number) BETWEEN 2 AND 400",sql);
        Assert.Contains("DATALENGTH(b.annex_number) BETWEEN 0 AND 400",sql);
        Assert.Contains("c.form IS NOT NULL",sql);
        Assert.Contains("c.locked=0",sql);
        Assert.Contains("c.stage_of IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id AND a.signed IS NULL)",sql);
        Assert.Contains("a.signed<>0 OR c.kind=N'kp'",sql);
        Assert.Contains(SqlSectionOrderOriginal.OwnedStructureGraphSql,sql);
        Assert.DoesNotContain("owner.stage_of=d.id",sql); // no live-label cross-stage exemption
        Assert.DoesNotContain(SqlSectionOrderOriginal.OwnedStructureGraphSql,SqlSectionOrderOriginal.RenameOrderIdentitySql);
        Assert.DoesNotContain("DATALENGTH(r.annex_number) BETWEEN 2 AND 400",SqlSectionOrderOriginal.OwnedIdentitySql);
        var creation=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlSectionCreateCommand.cs");
        Assert.Contains("var readIdentity=writing || sectionDelete",creation);
        Assert.Contains("sectionDelete ? SqlSectionOrderOriginal.SectionDeletionIdentitySql",creation);
        Assert.Contains("sectionDelete ? SqlEstimateIdentityCommand.SupportsSectionDeletion(owner) : Supports(owner)",creation);
        Assert.Contains("d.stage_of=@id OR ",creation); // dependent stage/legal child remains refused
        Assert.Contains("d.base_contract_id=@id",creation);
        Assert.Contains("snapshotIdentity is not null && owner!=snapshotIdentity",creation);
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
        Assert.Contains("sectionDelete:true),basis)",code);
        Assert.Contains("Read(conn,tx,contract,default,sectionDelete:true)",apply);
        Assert.Contains("plan.Basis with { Sections=plan.Remaining }",apply);
        Assert.Contains("Read(conn,tx,contract,token,original.Owner,sectionDelete:true)",code);
        Assert.Contains("original.Owner.IdentityScopes(exclusiveContract:true)",code);
        Assert.Contains("RequireRemovedStageRows(conn,tx,contract,plan.Systems,plan.Positions,token)",code);
        var shared=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerSectionActions.cs");
        Assert.Contains("try { DeleteSectionClosure(conn,tx,contractId,chosen,removed); }",shared);
        Assert.Contains("DeleteSectionClosure(conn,tx,owner.ContractId,chosen,removed,exactRows);",shared);
        Assert.Contains("SELECT id FROM #doomed_rows ORDER BY id",shared);
        var app=AppResourceSource.ReadSource("EstimateView.ScopedSectionDelete.cs");
        Assert.Contains("new DeletePositionsDialog(row.Name)",app);
        Assert.Contains("dialog.ShowDialog()!=true || !Current()",app);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",app);
        Assert.Contains("_scopedSectionDeleteOriginal is { } basis",app);
        Assert.Contains("ScopedStructureContextReady(snapshot,operationIdentity:basis.Identity)",app);
        Assert.Contains("original.Owner==basis.Identity",app);
        Assert.DoesNotContain("_scopedSystemCreateOriginal",app);
        Assert.Contains("PrepareSectionDeletionAsync",app);
        Assert.DoesNotContain("SqlServerDatabase.DeleteSection(",app);
        var history=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("SqlEstimateIdentityCommand { IsPermanentSectionDelete:true }",history);
        Assert.Contains("SectionDeleteOriginal:sectionDeleteOriginal",history);
        Assert.Contains("SqlSectionCreateCommand.Read(conn,tx,_contractId,ct,sectionOwner.Owner,sectionDelete:true)",history);
        Assert.Contains("SqlSectionCreateCommand.MatchesDisplayed(original,document)",history);
        Assert.Contains("_scopedSectionDeleteOriginal = loaded.SectionDeleteOriginal",AppResourceSource.ReadSource("EstimateView.xaml.cs"));
        var inverse=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.cs");
        Assert.Contains("if (IsPermanentSectionDelete) throw",inverse);
    }
}

using System.Data;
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
        Assert.Contains("""var dependentGuard=sectionDelete?"":""",creation); // creation/copy still require absence
        Assert.Contains("d.stage_of=@id OR ",creation);
        Assert.Contains("d.base_contract_id=@id",creation);
        Assert.Contains("WHERE stage_of=@id OR base_contract_id=@id ORDER BY id",creation);
        Assert.Contains("current.DeletionDependents.SequenceEqual(expected.DeletionDependents)",creation);
        Assert.Contains("snapshotIdentity is not null && owner!=snapshotIdentity",creation);
    }

    private static SqlSectionIdentity LegalMain=>Owner with { Kind="main",AgreementId=80,CompanyId=90,
        AgreementVersion="0000000000000001",Number="Договор №42",AnnexNumber="1" };

    private static object?[] Stage(bool locked=false)=>[51L,8L,"kp",80L,90L,null,42L,0,locked,"","",null];
    private static object?[] Dop(bool locked=false)=>[61L,8L,"dop",80L,90L,42L,null,false,locked,"","legal","ДС №61"];

    private static SqlSectionCreateCommand.DeletionDependent NativeDependent(object?[] row,SqlSectionIdentity owner)
    {
        using var table=new DataTable();
        for(int i=0;i<row.Length;i++) table.Columns.Add("c"+i,typeof(object));
        table.Rows.Add(row.Select(v=>v??DBNull.Value).ToArray());
        using var reader=table.CreateDataReader();
        Assert.True(reader.Read());
        return SqlSectionCreateCommand.ReadDeletionDependent(reader,owner);
    }

    [Fact]
    public void ExactDirectLegalAndPhysicalStageOwnersAreRetainedWithoutCreationAdmission()
    {
        var owner=LegalMain;
        var stage=NativeDependent(Stage(locked:true),owner);
        var dop=NativeDependent(Dop(locked:true),owner);
        Assert.Equal(new SqlSectionCreateCommand.DeletionDependent(51,true,true),stage);
        Assert.Equal(new SqlSectionCreateCommand.DeletionDependent(61,false,true),dop);
        Assert.False(SqlSectionCreateCommand.Supports(owner));
        var tree=new[]{S(7,null,3),S(8,7,9),S(10,null,5)};
        var basis=Basis(tree) with { Identity=owner,DeletionDependents=[stage,dop] };
        Assert.Equal(new[]{7L,8L},Command.SectionDeletionClosure(basis,7));
        Assert.False(SqlSectionCreateCommand.SameSections(basis,basis with { DeletionDependents=[stage] }));
        Assert.False(SqlSectionCreateCommand.SameSections(basis,basis with { DeletionDependents=[stage,dop with { Locked=false }] }));
        foreach(var (native,field,value) in new (object?[],int,object?)[]{
            (Stage(),1,999L),(Stage(),2,"main"),(Stage(),3,null),(Stage(),4,91L),
            (Stage(),5,42L),(Stage(),6,99L),(Stage(),7,1),(Stage(),8,null),(Stage(),9,"1"),
            (Dop(),2,"kp"),(Dop(),5,99L),(Dop(),6,42L),(Dop(),10,null),(Dop(),11,"")})
        {
            native[field]=value;
            Assert.Throws<SqlWriteDependencyException>(()=>NativeDependent(native,owner));
        }
        Assert.Throws<SqlWriteDependencyException>(()=>NativeDependent(Dop(),owner with { AgreementId=null }));
    }

    private static SqlLinkedFinancialGraph.Snapshot RetainedGraph()
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Cell(SqlWriteEntity entity,long id,string field,object? value)=>cells.Add(new(entity,id,field),SqlWriteValue.From(value));
        foreach(var doc in new[]{42L,51L})
        {
            Cell(SqlWriteEntity.Contract,doc,"object_id",8L);
            Cell(SqlWriteEntity.Contract,doc,"locked",doc==51);
            Cell(SqlWriteEntity.Contract,doc,"smr_amount",100.125d);
            Cell(SqlWriteEntity.Contract,doc,"transport_amount",17.25d);
        }
        void System(long id,long owner,long? source)
        {
            Cell(SqlWriteEntity.System,id,"contract_id",owner);
            Cell(SqlWriteEntity.System,id,"stage_sys_src",source);
            Cell(SqlWriteEntity.System,id,"smr_amount",7.25d);
        }
        System(7,42,null);System(8,42,null);System(10,42,null);System(90,51,10);
        void Row(long id,long system,long? source,long? parent)
        {
            Cell(SqlWriteEntity.Position,id,"system_id",system);
            Cell(SqlWriteEntity.Position,id,"stage_src",source);
            Cell(SqlWriteEntity.Position,id,"parent_id",parent);
            Cell(SqlWriteEntity.Position,id,"qty",2.67543249d);
            Cell(SqlWriteEntity.Position,id,"price",3.125d);
        }
        Row(100,7,null,null);Row(101,8,null,null);Row(102,10,null,null);Row(200,90,102,null);
        Cell(SqlWriteEntity.Act,801,"contract_id",51L);
        Cell(SqlWriteEntity.Act,801,"signed",true);
        Cell(SqlWriteEntity.ActLine,901,"act_id",801L);
        Cell(SqlWriteEntity.ActLine,901,"position_id",200L);
        Cell(SqlWriteEntity.ActLine,901,"price",4.125d);
        return new(42,cells);
    }

    [Fact]
    public void OnlyTheDoomedSourceNativeGraphDisappearsAndUnrelatedSignedStageIsExact()
    {
        var graph=RetainedGraph();
        var systems=new HashSet<long>{7,8};var positions=new HashSet<long>{100,101};
        var expected=Assert.IsType<SqlLinkedFinancialGraph.Snapshot>(Command.ProjectSectionDeletionGraph(graph,42,systems,positions));
        var untouched=graph.Cells.Where(p=>!(p.Key.Entity==SqlWriteEntity.System&&systems.Contains(p.Key.Id) ||
            p.Key.Entity==SqlWriteEntity.Position&&positions.Contains(p.Key.Id))).ToDictionary();
        Assert.Equal(SqlLinkedFinancialGraph.Digest(new(42,untouched)),SqlLinkedFinancialGraph.Digest(expected));
        Assert.All(untouched,p=>Assert.Equal(p.Value,expected.Cells[p.Key]));
        Assert.Contains(new SqlWriteTarget(SqlWriteEntity.ActLine,901,"price"),expected.Cells.Keys);
        Assert.Equal(SqlWriteValue.From(4.125d),expected.Cells[new(SqlWriteEntity.ActLine,901,"price")]);
        foreach(var key in new SqlWriteTarget[]{new(SqlWriteEntity.ActLine,901,"price"),
            new(SqlWriteEntity.Position,102,"price"),new(SqlWriteEntity.Position,200,"qty"),
            new(SqlWriteEntity.Contract,51,"smr_amount"),new(SqlWriteEntity.Contract,42,"transport_amount")})
        {
            var changed=untouched.ToDictionary();
            changed[key]=SqlWriteValue.From(Math.BitIncrement((double)changed[key].Value!));
            Assert.NotEqual(SqlLinkedFinancialGraph.Digest(expected),SqlLinkedFinancialGraph.Digest(new(42,changed)));
        }
        Assert.Null(Command.ProjectSectionDeletionGraph(graph,42,systems,new HashSet<long>{100}));
        Assert.Null(Command.ProjectSectionDeletionGraph(graph,42,new HashSet<long>{90},new HashSet<long>{200}));
        foreach(var (key,refId) in new (SqlWriteTarget,long)[]{
            (new(SqlWriteEntity.System,90,"stage_sys_src"),7),(new(SqlWriteEntity.Position,200,"stage_src"),100),
            (new(SqlWriteEntity.Position,102,"parent_id"),100),(new(SqlWriteEntity.ActLine,901,"position_id"),101)})
        {
            var linked=graph.Cells.ToDictionary();
            linked[key]=SqlWriteValue.From(refId);
            Assert.Null(Command.ProjectSectionDeletionGraph(new(42,linked),42,systems,positions));
        }
        // An empty ordinary section still rejects an incoming stage system link.
        var empty=graph.Cells.Where(p=>!(p.Key.Entity==SqlWriteEntity.Position&&p.Key.Id==100)).ToDictionary();
        Assert.NotNull(Command.ProjectSectionDeletionGraph(new(42,empty),42,new HashSet<long>{7},new HashSet<long>()));
        empty[new(SqlWriteEntity.System,90,"stage_sys_src")]=SqlWriteValue.From(7L);
        Assert.Null(Command.ProjectSectionDeletionGraph(new(42,empty),42,new HashSet<long>{7},new HashSet<long>()));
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
        var peerBefore=apply.IndexOf("RequireSectionDeletionPeers(conn,tx,plan,after:false,default)",StringComparison.Ordinal);
        var peerAfter=apply.IndexOf("RequireSectionDeletionPeers(conn,tx,plan,after:true,default)",StringComparison.Ordinal);
        Assert.True(peerBefore>=0 && peerBefore<apply.IndexOf(guard,StringComparison.Ordinal));
        Assert.True(receipt<peerAfter && peerAfter<apply.LastIndexOf(guard,StringComparison.Ordinal));
        Assert.Contains("CaptureSectionDeletionPeers(conn,tx,owner,basis,systems,state.Ids,ct)",code);
        Assert.Contains("section_deletion_retained",code);
        Assert.Contains("RequireSectionDeletionPeers(conn,tx,plan,after:true,token)",code);
        var peers=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.SectionDelete.Dependents.cs");
        Assert.Contains("ReadArticleFinancialWitness(conn,tx,owner.ContractId,owner,[]",peers);
        Assert.Contains("preserveDirectTransportPeers:true",peers);
        Assert.Contains("ReadRetainedStageContent(conn,tx",peers);
        Assert.Contains("ReadRetainedDopContent(conn,tx",peers);
        Assert.Contains("SqlLinkedFinancialGraph.Digest(graph)",peers);
        Assert.Contains("SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive",peers);
        var retained=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerWorkspace.ContractLockCommand.cs");
        Assert.Contains("Read(conn,tx,id,parent.ProtocolEpoch,token,includeContent:true,retainReadLocks:true)",retained);
        Assert.Contains("return RetainedContentDigest(state)",retained);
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

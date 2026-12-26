using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedExcelReplaceTests
{
    private static SqlEstimateIdentityOriginal.Row Row(long id,long system=17,long? parent=null) =>
        new(id,system,parent,null,false,SqlWriteValue.From("Прежняя"),SqlWriteValue.From("м"),
            SqlWriteValue.From(4L),SqlWriteValue.From(2d),SqlWriteValue.From(null),SqlWriteValue.From("{\"imported\":true}"),
            SqlWriteValue.From("""{"qty":"1+1","price":"4*5","purchase_price":"2*3","work_price":"10/2"}"""))
        { Price=SqlWriteValue.From(20d),Purchase=SqlWriteValue.From(null),Order=SqlWriteValue.From(3) };

    [Fact]
    public void GeneratedCatalogUndoAndRedoUseConfirmedIdsOnly()
    {
        var undo=SqlEstimateIdentityCommand.ReverseExcelCatalog(new(0,null),new(null,77));
        Assert.Equal(new SqlEstimateIdentityCommand.CatalogDelta(77,null),undo);
        Assert.Equal(new SqlEstimateIdentityCommand.CatalogDelta(null,77),
            SqlEstimateIdentityCommand.ReverseExcelCatalog(new(null,0),undo));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ReverseExcelCatalog(new(0,4),new(4,null)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ReverseExcelCatalog(new(0,4),new(5,77)));
    }

    [Fact]
    public void LinkedFirstSupplierBindsOneNativeRootAndTheActualGeneratedCatalogInBothDirections()
    {
        var owner=new SqlSectionIdentity(41,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var old=Row(10);
        var next=SqlEstimateIdentityCommand.PlanExcelReplacement(old,new(10,"Новая",null,null,null,null))
            with {Catalog=SqlWriteValue.From(0L)};
        var absence=new SqlMaterialSupplierAbsence(41,10,owner.ProtocolEpoch,17,8,null,"Прежняя","м",false,null,null)
            {OrdinaryRootForm=""};
        var link=new SqlSummaryWorkbookSupplierLink(absence,4L,"Новая","м",0L);
        Assert.True(SqlEstimateIdentityCommand.MatchesSupplierTransitionNative(owner,old,next,link));
        foreach(var changed in new[]{link with {Before=absence with {PositionId=11}},link with {Before=absence with {SystemId=99}},
            link with {Before=absence with {Name="чужое имя"}},link with {AfterName="другое имя"},
            link with {BeforeCatalogId=8},link with {AfterCatalogId=77}})
            Assert.False(SqlEstimateIdentityCommand.MatchesSupplierTransitionNative(owner,old,next,changed));
        Assert.False(SqlEstimateIdentityCommand.MatchesSupplierTransitionNative(owner with {Locked=true},old,next,link));
        Assert.False(SqlEstimateIdentityCommand.MatchesSupplierTransitionNative(owner with {CompanyId=8},old,next,link));
        Assert.False(SqlEstimateIdentityCommand.MatchesSupplierTransitionNative(owner,old,next with {Parent=12},link));
        Assert.Equal(77L,SqlEstimateIdentityCommand.ResolveSupplierTransitionCatalog(link,false,new(4L,77L)));
        Assert.Equal(77L,SqlEstimateIdentityCommand.ResolveSupplierTransitionCatalog(link,true,new(77L,4L)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ResolveSupplierTransitionCatalog(link,false,new(5L,77L)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ResolveSupplierTransitionCatalog(link,false,new(4L,4L)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ResolveSupplierTransitionCatalog(link,true,new(null,4L)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ResolveSupplierTransitionCatalog(link with {AfterCatalogId=78},false,new(4L,77L)));
    }

    [Fact]
    public void RetainedRenameMayKeepTheSameExactCatalogForAnEquivalentKeyButNotAnUnprovedKey()
    {
        var owner=new SqlSectionIdentity(41,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var old=Row(10);
        var next=SqlEstimateIdentityCommand.PlanExcelReplacement(old,new(10,"ПРЕЖНЯЯ",null,null,null,null));
        var identity=new SqlMaterialSupplierAbsence(41,10,owner.ProtocolEpoch,17,8,null,"Прежняя","м",false,null,null)
            {OrdinaryRootForm=""};
        var link=new SqlSummaryWorkbookSupplierLink(identity,4L,"ПРЕЖНЯЯ","м",4L);
        Assert.False(SqlEstimateIdentityCommand.MatchesSupplierTransitionNative(owner,old,next,link));
        Assert.True(SqlEstimateIdentityCommand.MatchesSupplierTransitionNative(owner,old,next,link,requireActualCatalogChange:false));
        Assert.Equal(4L,SqlEstimateIdentityCommand.ResolveSupplierTransitionCatalog(link,false,new(4L,4L),requireActualCatalogChange:false));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ResolveSupplierTransitionCatalog(
            link with {AfterName="Другой ключ"},false,new(4L,4L),requireActualCatalogChange:false));
    }

    [Fact]
    public void LinkedIdentityOnlyAdmitsItsOwnExactProcurementAndRequiresAbsenceBeforeInverseDml()
    {
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.cs");
        Assert.Contains("AND NOT EXISTS(SELECT 1 FROM dbo.procurement q",sql);
        Assert.Contains("q.position_id=p.id AND q.id=@ownProcurement AND ",sql);
        Assert.Contains("retainedProcurement is null ? \"q.supplier_id=@ownSupplier\"",sql);
        Assert.Contains("q.supplier_id IS NULL AND @ownSupplier IS NULL",sql);
        Assert.Contains("q.position_id=p.id AND q.id<>@ownProcurement",sql);
        Assert.Contains("proof.OperationId!=operation || proof.Session!=Intent.ClientSessionId || proof.Epoch!=Intent.ProtocolEpoch",sql);
        Assert.Contains("proof.PositionId!=link.Before.PositionId",sql);
        Assert.Contains("RequireOwnProcurement(link,priorOwnProcurement,removing,command.previous?.OperationId??Guid.Empty)",sql);
        Assert.Contains("if(removing && !command.ReadExcelReplacementLeafEvidence(conn,tx,default,pin:true).SequenceEqual(state.Leaves))",sql);
        Assert.Contains("terminal.CatalogId!=ResolveSupplierCatalog(link,removing,childReceipt)",sql);
        Assert.Contains("return removing?null:own;",sql);
    }

    [Fact]
    public void ExistingPlannedProcurementMustKeepItsExactPhysicalIdentityAndAllUneditedFields()
    {
        var before=new SqlSummaryWorkbookRetainedProcurement(10,55,new SqlServerSuppliers.Identity(7,"Поставщик"),
            new DateTime(2026,1,1),"Автор",new string('A',64));
        Assert.True(SqlEstimateIdentityCommand.MatchesRetainedProcurement(before,before,false));
        var after=before with {Supplier=new SqlServerSuppliers.Identity(8,"Другой"),UpdatedAt=new DateTime(2026,2,1)};
        Assert.False(SqlEstimateIdentityCommand.MatchesRetainedProcurement(before,after,false));
        Assert.True(SqlEstimateIdentityCommand.MatchesRetainedProcurement(before,after,true));
        foreach(var changed in new[]{after with {NativeDigest=new string('B',64)}, after with {ProcurementId=56},
            after with {PositionId=11}})
            Assert.False(SqlEstimateIdentityCommand.MatchesRetainedProcurement(before,changed,true));

        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.cs");
        Assert.Contains("SqlMaterialSupplierCreateCommand.ReadWorkbookRetainedProcurement(conn,tx,",sql);
        Assert.Contains("retainedProcurement.PositionId,ct)!=retainedProcurement",sql);
        Assert.Contains("current.NativeDigest==original.NativeDigest && (confirmedSupplierChange || current==original)",sql);
        Assert.Contains("own.Current!=current || own.OperationId!=operation",sql);
        Assert.Contains("state.RetainedLink=retained; state.Removing=reverse",sql);
        Assert.Contains("var expected=RequireRetainedState(current,Intent.OperationId)",sql);
        Assert.Contains("retainedProcurement:expected).SequenceEqual(state.Leaves)",sql);
        Assert.Contains("retainedProcurement:current",sql);
        Assert.Contains("new(catalog,link.Before,null)",sql);
        Assert.Contains("ResolveRetainedCatalog(retained,reverse,receipt)",sql);
        Assert.Contains("return new RetainedWorkbookReplacementPart(inverse,link,!reversing)",sql);
    }

    [Fact]
    public void SameCountReplacementKeepsPhysicalIdImportAndUnchangedFormulas()
    {
        var old=Row(10);
        var edit=SqlEstimateIdentityCommand.PlanExcelReplacement(old,new(10,"Новая",null,2,23,0));
        Assert.Equal(old.Id,edit.Id);
        Assert.Equal(old.Order,edit.Order);
        Assert.Equal(old.Extra,edit.Extra);
        Assert.Equal(old.Quantity,edit.Quantity);
        Assert.Equal(old.Unit,edit.Unit);
        Assert.True(edit.Price.MatchesNative(23d));
        Assert.True(edit.Purchase.MatchesNative(0d));
        Assert.Contains("qty",(string)edit.Formulas.Value!);
        Assert.Contains("work_price",(string)edit.Formulas.Value!);
        Assert.DoesNotContain("\"price\"",(string)edit.Formulas.Value!);
        Assert.DoesNotContain("purchase_price",(string)edit.Formulas.Value!);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlEstimateIdentityCommand.PlanExcelReplacement(old,new(99,"Новая",null,1,null,null)));
    }

    [Fact]
    public void ReplacementAdmitsNestedFamiliesButNotForeignOrSelectedComponents()
    {
        var owner=new SqlSectionIdentity(41,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var original=new SqlEstimateIdentityOriginal(Guid.NewGuid().ToString("N"),owner,
            [Row(10),Row(11),Row(12,18),Row(13,17,11),Row(14,17,13),Row(15,17,14)]);
        Assert.True(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10]));
        Assert.True(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10,12]));
        Assert.True(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10,11]));
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10,13]));
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10,10]));
        foreach(var ineligible in new[]
        {
            new[]{Row(13,17,11),Row(14,18,13)},
            new[]{Row(13,17,11),Row(14,17,13),Row(15) with {StageSource=14}},
            new[]{Row(13,17,11),Row(14,17,13) with {Outside=true}},
            new[]{Row(13,18,11)},
            new[]{Row(13,17,11) with {StageSource=42}},
            new[]{Row(13,17,11) with {Outside=true}},
            new[]{Row(13,17,11),Row(14) with {StageSource=13}},
        })
        {
            var invalid=new SqlEstimateIdentityOriginal(original.Nonce,owner,new[]{Row(11)}.Concat(ineligible));
            Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(invalid,[11]));
        }
        var chain=Enumerable.Range(11,130).Select(i=>Row(i,17,i==11?null:i-1)).ToArray();
        Assert.True(SqlEstimateIdentityCommand.SupportsExcelReplacement(new(original.Nonce,owner,chain[..^1]),[11]));
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(new(original.Nonce,owner,chain),[11]));
        var locked=new SqlEstimateIdentityOriginal(original.Nonce,owner with {Locked=true},original.Rows.Values);
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(locked,[11]));
    }

    [Theory]
    [InlineData("main","",true,false)]
    [InlineData("main","",true,true)]
    [InlineData("dop","",true,false)]
    [InlineData("main","",false,false)]
    [InlineData("dop","",false,false)]
    [InlineData("kp","kp",false,false)]
    [InlineData("kp","r4",false,false)]
    public void ExtendedReplacementOwnerRequiresExactEstimateCellAndIndependentFinancialGraph(string kind,string form,bool legal,bool numbered)
    {
        var owner=new SqlSectionIdentity(41,8,Guid.NewGuid(),form,kind,legal?9L:null,legal?4L:null,
            legal && kind=="dop"?40L:null,numbered?"1":"",legal?"0000000000000001":null,
            legal?"Договор":null,legal&&kind=="dop"?"Основание":null,false,true);
        var original=new SqlEstimateIdentityOriginal(Guid.NewGuid().ToString("N"),owner,[Row(10),Row(11,17,10)]){EstimateCells=true};
        Assert.True(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[10]));
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[11]));
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        { [new(SqlWriteEntity.Contract,41,"kind")]=SqlWriteValue.From(kind) };
        var financial=new SqlFinancialGraphOriginal(original.Nonce,owner,new(41,cells)){EstimateCells=true};
        Assert.True(SqlEstimateIdentityCommand.SupportsExcelReplacementFinancial(original,financial));
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacementFinancial(original,financial with{Identity=owner with{CompanyId=99}}));
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacementFinancial(original,financial with{EstimateCells=false}));
        foreach(var entity in new[]{SqlWriteEntity.Act,SqlWriteEntity.ActLine,SqlWriteEntity.Contract})
        {
            var changed=cells.ToDictionary(p=>p.Key,p=>p.Value);
            changed[new(entity,77,"name")]=SqlWriteValue.From("Не входит в независимую замену");
            Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacementFinancial(original,financial with{Graph=new(41,changed)}));
        }
        foreach(var wrong in new[]{owner with{Locked=true},owner with{StageOf=40,ParentKind="kp"},owner with{Kind="unknown"}})
        {
            var ineligible=new SqlEstimateIdentityOriginal(original.Nonce,wrong,original.Rows.Values){EstimateCells=true};
            Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(ineligible,[10]));
        }
        Assert.False(SqlEstimateIdentityCommand.SupportsExcelReplacement(new(original.Nonce,owner,original.Rows.Values),[10]));
    }

    [Fact]
    public void CrossSectionReplacementRequiresExactScreenOrderWithSubsectionsGroupedUnderTheirParent()
    {
        var owner=new SqlSectionIdentity(41,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var original=new SqlEstimateIdentityOriginal(Guid.NewGuid().ToString("N"),owner,
            [Row(10),Row(12,18),Row(14,19)]);
        EstimateRow Header(int id,int? parent=null) => new(RowKind.System,0,0,0,false,"","Раздел","",
            0,0,0,null,false,"") {SystemId=id,ParentSystemId=parent};
        var estimate=new EstimateDocument(41,"","","","","",22,false,false,"",3,0,
            [Header(18),Header(17),Header(19,17)],[],new(41,"kp","",22,0,0,0,0,0,0))
        {
            NativeSectionOrders=new Dictionary<int,int?>{{17,9},{18,8},{19,1}},
            NativeSectionSources=new Dictionary<int,long?>{{17,null},{18,null},{19,null}}
        };
        var sections=SqlSectionOrderOriginal.FromDisplayed(owner,estimate);
        SqlEstimateIdentityCommand.ExcelReplacement At(int id) => new(new(id,"Новая",null,null,null,null),3);
        Assert.True(SqlEstimateIdentityCommand.SupportsExcelReplacement(original,[12,10,14]));
        SqlEstimateIdentityCommand.RequireExcelReplacementOrder(original,[At(12),At(10),At(14)],sections);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlEstimateIdentityCommand.RequireExcelReplacementOrder(original,[At(10),At(12),At(14)],sections));
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlEstimateIdentityCommand.RequireExcelReplacementOrder(original,[At(12),At(10),At(14)],null));
        var reparented=estimate with
        {
            Rows=[Header(18),Header(19,18),Header(17)]
        };
        var other=SqlSectionOrderOriginal.FromDisplayed(owner,reparented);
        Assert.False(other.SameScope(sections));
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlEstimateIdentityCommand.RequireExcelReplacementOrder(original,[At(12),At(10),At(14)],other));
    }

    [Fact]
    public void ScopedSameCountDoesNotInvokeLegacyReplacementAndHasOneTerminalJournal()
    {
        var app=AppResourceSource.ReadSource("EstimateView.ExcelReplace.cs");
        Assert.Contains("if(!dialog.SameCount)",app);
        Assert.Contains("PrepareResizeAsync",app);
        Assert.Contains("ownerBeforeAdmission:BeforeAdmission",app);
        Assert.DoesNotContain("SqlServerDatabase.ReplaceRows(",app);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.cs");
        var journal=sql.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var prepare=sql.IndexOf("private ExcelReplacementExecution PrepareExcelReplacementExecution",StringComparison.Ordinal);
        var apply=sql.IndexOf("private SqlWriteReceipt ExecuteExcelReplacement",StringComparison.Ordinal);
        var wrapper=sql.IndexOf("private SqlWriteReceipt ApplyExcelReplacementAndRecord",StringComparison.Ordinal);
        var terminal=sql.IndexOf("private void VerifyExcelReplacementExecution",StringComparison.Ordinal);
        Assert.True(prepare>=0 && apply>prepare && wrapper>apply && journal>wrapper && terminal>journal);
        Assert.Contains("RequireCurrent(conn,tx,before",sql[prepare..apply]);
        Assert.Contains("RequireCurrent(conn,tx,after",sql[terminal..]);
        Assert.Contains("var state=PrepareExcelReplacementExecution(conn,tx);",sql[wrapper..journal]);
        Assert.Contains("var receipt=ExecuteExcelReplacement(conn,tx,state);",sql[wrapper..journal]);
        Assert.Contains("VerifyExcelReplacementExecution(conn,tx,state,()=>ReadProof(conn,tx,new(intent),default)",sql[journal..terminal]);
        Assert.Single(sql.Split("SqlWriteReceiptStore.Record(",StringSplitOptions.None).Skip(1));
        Assert.Contains("ReadProof(conn,tx,history",sql);
        Assert.Contains("ReadExcelReplacementLeafEvidence",sql);
    }
    [Fact]
    public void ComposedReplacementUsesTheSamePreimageMutationAndTerminalProofWithoutChildJournal()
    {
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.cs");
        var stage=sql[sql.IndexOf("private class WorkbookReplacementPart",StringComparison.Ordinal)..
            sql.IndexOf("private void RequireExcelReplacementReceiptPostimage",StringComparison.Ordinal)];
        Assert.Contains("command.PrepareExcelReplacementExecution(conn,tx,priorArtifact)",stage);
        Assert.Contains("command.ExecuteExcelReplacement(conn,tx,state)",stage);
        Assert.Contains("command.VerifyExcelReplacementExecution(c,t,state",stage);
        Assert.Contains("command.DecodeProof(artifact,new(Intent))",stage);
        Assert.Contains("command.CreateInverse(session,confirmedPart,operation).AsWorkbookPart()",stage);
        Assert.Contains("(command.previous is null)!=(priorArtifact is null)",stage);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(session,Intent,confirmedPart)",stage);
        Assert.Contains("command.RequireExcelReplacementReceiptPostimage(conn,tx,proof,token,ownProcurement,retainedProcurement,grouped)",stage);
        Assert.DoesNotContain("SqlWriteReceiptStore.Record",stage);
        Assert.DoesNotContain("ReadProof(",stage);
        Assert.Contains("!ReferenceEquals(state.Transaction,tx)",sql);
        Assert.Contains("state.Applied=true",sql);
        Assert.Contains("AND NOT EXISTS(SELECT 1 FROM dbo.procurement",sql);
        Assert.Contains("excelReplacementTerms is not null)",sql);
    }

    [Fact]
    public void ExtendedReplacementReusesNativeTermsAndLegalPeerProofForBothAtomicOperations()
    {
        var owner=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.Owner.cs");
        Assert.Contains("graph.HasOtherContract",owner);
        Assert.Contains("financial.Graph.HasCompleteNativeSnapshot",owner);
        Assert.Contains("RetainReplacementPeers(SqlLinkedFinancialGraph.Read(conn,tx,owner.ContractId),physicalIds)",owner);
        Assert.Contains("SqlWriteEntity.Act or SqlWriteEntity.ActLine",owner);
        Assert.Contains("current.Version!=shown.Version",owner);
        Assert.Contains("dbo.acts a{hold} WHERE a.contract_id=@owner",owner);
        Assert.Contains("dbo.act_lines al{hold} ON al.position_id=p.id",owner);
        Assert.Contains("SqlLinkedFinancialGraph.SystemLiteralTermsSql",owner);
        Assert.Contains("DecodeLiteralTermsCurrent(reader,graph,token,includeSystems:true,allowOtherModes:true)",owner);
        Assert.Contains("ReadArticleFinancialWitness(conn,tx,owner.ContractId,owner,[],token,preserveDirectTransportPeers:true)",owner);
        Assert.Contains("new(SqlWriteEntity.Agreement,agreement,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive",owner);
        var same=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.cs");
        var journal=same.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        Assert.True(same.IndexOf("RequireExcelReplacementTerms(conn,tx,default)",StringComparison.Ordinal)<journal);
        Assert.True(same.LastIndexOf("RequireExcelReplacementTerms(conn,tx,token,terminal:true)",StringComparison.Ordinal)>journal);
        Assert.Contains("estimateCells:excelReplacementTerms is not null",same);
        var resize=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.Resize.cs");
        Assert.Contains("CaptureExcelReplacementTerms(conn,tx,owner,financial,roots,shown,checkpoint.Cursor,ct)",resize);
        Assert.Contains("RequireExcelReplacementTerms(conn,tx,default,physicalIds:source.Ids);",resize);
        Assert.Contains("RequireExcelReplacementTerms(conn,tx,ct,terminal:true,physicalIds:state.Ids);",resize);
        Assert.Contains("new(Intent),excelReplacementSections,excelReplacementTerms",resize);
        var undo=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.cs");
        Assert.Contains("excelReplacementTerms:excelReplacementTerms?.Reverse()",undo);
        var order=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlSectionOrderCommand.cs");
        Assert.Contains("estimateCells?EstimateCellIdentitySql:RenameOrderIdentitySql",order);
        var ui=AppResourceSource.ReadSource("EstimateView.ExcelReplace.cs");
        Assert.Contains("SupportsExcelReplacementFinancial(original,financial.Original)",ui);
        Assert.Contains("owner,sections,financial.Original",ui);
        Assert.Contains("TryRunScopedExcelReplacementHistoryAsync",ui);
        Assert.Contains("MatchesExcelReplacementOwner(identity)",ui);
        Assert.Contains("SqlLinkedFinancialGraph.RestoreChanges(conn,tx,terminal,terms.Graph)",same);
        Assert.Contains("SqlServerDatabase.SyncActWork(conn,tx,terms.RecalculateActs??[])",same);
        Assert.Contains("ProjectLinkedSaleLegal(basis,terminal!.Graph,allowReplacementSmrCorrection:true)",owner);
        Assert.Contains(".Concat(excelReplacementTerms?.ActChanges??[])",undo);
        var witness=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlStageTargetCommand.FinancialArticles.cs");
        Assert.Contains("a.contract_id=@full AND a.signed=0",witness);
        Assert.Contains("@replacementSmrActs x WHERE x.id=a.id",witness);
        Assert.Contains("c.Target.Entity==SqlWriteEntity.Act).Select(c=>c.Target.Id)",witness);
    }

    [Fact]
    public void DependentReplacementRetainsUnrelatedStagesAndSignedActPricesAndOwnsOnlyExactDraftLine()
    {
        var old=Row(10);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=SqlWriteValue.From(value);
        Set(SqlWriteEntity.Contract,41,"smr_mode","sum");
        Set(SqlWriteEntity.Contract,42,"stage_of",41L);
        Set(SqlWriteEntity.Position,10,"price",20d);
        Set(SqlWriteEntity.Position,99,"price",19d);
        Set(SqlWriteEntity.Position,99,"stage_src",77L);
        foreach(var (act,line,signed) in new[]{(51L,61L,false),(52L,62L,true)})
        {
            Set(SqlWriteEntity.Act,act,"signed",signed);
            Set(SqlWriteEntity.Act,act,"contract_id",41L);
            Set(SqlWriteEntity.ActLine,line,"act_id",act);
            Set(SqlWriteEntity.ActLine,line,"position_id",10L);
            Set(SqlWriteEntity.ActLine,line,"price",17d);
        }
        var source=new SqlLinkedFinancialGraph.Snapshot(41,cells);
        var before=new Dictionary<long,SqlEstimateIdentityOriginal.Row>{{10,old}};
        var after=new Dictionary<long,SqlEstimateIdentityOriginal.Row>{{10,old with {Price=SqlWriteValue.From(23d)}}};
        var projected=SqlEstimateIdentityCommand.ProjectReplacementActs(source,before,after,new HashSet<long>{10});
        var retained=SqlEstimateIdentityCommand.RetainReplacementPeers(source,new HashSet<long>{10});
        var terminal=SqlEstimateIdentityCommand.RetainReplacementPeers(projected.Graph,new HashSet<long>{10});
        var effect=Assert.Single(SqlLinkedFinancialGraph.Changes(retained,terminal));
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.ActLine,61,"price"),effect.Target);
        Assert.Equal(SqlWriteValue.From(17d),effect.Expected);
        Assert.Equal(SqlWriteValue.From(23d),effect.Desired);
        Assert.Equal(SqlWriteValue.From(17d),terminal.Cells[new(SqlWriteEntity.ActLine,62,"price")]);
        Assert.Equal(SqlWriteValue.From(19d),terminal.Cells[new(SqlWriteEntity.Position,99,"price")]);
        Assert.Empty(projected.Acts);
        // A replaced source may itself be referenced by an act in another
        // document, even signed. Old price propagation rejected that edge.
        Set(SqlWriteEntity.Act,52,"contract_id",42L);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ProjectReplacementActs(
            new(41,cells),before,after,new HashSet<long>{10}));
    }

    [Fact]
    public void IncomingDirectStageSourceAllowsOnlyPurchaseReplacementAndKeepsTheStageNativeGraph()
    {
        var old=Row(10);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=SqlWriteValue.From(value);
        Set(SqlWriteEntity.Contract,41,"object_id",8L);
        Set(SqlWriteEntity.Contract,41,"smr_mode","sum");
        Set(SqlWriteEntity.Contract,42,"stage_of",41L);
        Set(SqlWriteEntity.Contract,42,"object_id",8L);
        Set(SqlWriteEntity.System,18,"contract_id",42L);
        Set(SqlWriteEntity.Position,99,"stage_src",10L);
        Set(SqlWriteEntity.Position,99,"system_id",18L);
        Set(SqlWriteEntity.Position,99,"parent_id",null);
        Set(SqlWriteEntity.Position,99,"out_of_kp",false);
        Set(SqlWriteEntity.Position,99,"purchase_price",17.0000001d);
        Set(SqlWriteEntity.Position,99,"price",19d);
        Set(SqlWriteEntity.Position,99,"qty",1d);
        var graph=new SqlLinkedFinancialGraph.Snapshot(41,cells);
        var before=new Dictionary<long,SqlEstimateIdentityOriginal.Row>{{10,old}};
        var physical=new HashSet<long>{10};
        var purchase=SqlEstimateIdentityCommand.PlanExcelReplacement(old,new(10,null,null,null,null,0));
        var after=new Dictionary<long,SqlEstimateIdentityOriginal.Row>{{10,purchase}};
        var terminal=SqlEstimateIdentityCommand.ProjectReplacementActs(graph,before,after,physical);
        Assert.True(SqlLinkedFinancialGraph.Same(graph,terminal.Graph));
        Assert.True(purchase.Purchase.MatchesNative(0d));
        Assert.DoesNotContain("purchase_price",(string)purchase.Formulas.Value!);
        Assert.Contains("qty",(string)purchase.Formulas.Value!);
        Assert.Equal(new[]{(Id:99L,Source:10L)},SqlEstimateIdentityCommand.ReplacementIncomingStages(graph,physical));
        foreach(var changed in new[]{purchase with {Price=SqlWriteValue.From(22d)},purchase with {Quantity=SqlWriteValue.From(3d)},
            purchase with {Name=SqlWriteValue.From("Новое")},purchase with {Unit=SqlWriteValue.From("шт")}})
        {
            after[10]=changed;
            Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ProjectReplacementActs(graph,before,after,physical));
        }
        after[10]=purchase;
        Set(SqlWriteEntity.Contract,42,"object_id",9L);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.ProjectReplacementActs(new(41,cells),before,after,physical));
    }

    [Theory]
    [InlineData(99,10,false,true)]
    [InlineData(99,11,false,false)]
    [InlineData(98,10,false,false)]
    [InlineData(99,10,true,false)]
    public void IncomingStageRangeRequiresEveryExactNativeEdge(long id,long source,bool extra,bool allowed)
    {
        using var table=new DataTable();
        table.Columns.Add("id",typeof(long));table.Columns.Add("stage_src",typeof(long));
        table.Rows.Add(id,source);
        if(extra)table.Rows.Add(100L,10L);
        using var reader=table.CreateDataReader();
        void Require()=>SqlEstimateIdentityCommand.RequireReplacementIncomingStages(reader,[(99L,10L)],default);
        if(allowed)Require();
        else Assert.Throws<SqlWriteDependencyException>(Require);
    }

    [Theory]
    [InlineData(17d)]
    [InlineData(23d)] // The draft line may already have the desired sale price.
    public void PlainUnsignedPosDraftRestoresNativeWorkEvenWithoutAnActualActPriceChange(double linePrice)
    {
        const long owner=41;
        var identity=new SqlSectionIdentity(owner,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var old=Row(10);
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=SqlWriteValue.From(value);
        Set(SqlWriteEntity.Contract,owner,"smr_mode","pos");
        Set(SqlWriteEntity.Position,10,"system_id",17L);
        Set(SqlWriteEntity.Position,10,"price",20d);
        foreach(var (act,line,isSigned,price,qty,work,smr) in new[]{(51L,61L,false,linePrice,2d,3d,5d),(52L,62L,true,17d,1d,4d,4d)})
        {
            Set(SqlWriteEntity.Act,act,"signed",isSigned);
            Set(SqlWriteEntity.Act,act,"contract_id",owner);
            Set(SqlWriteEntity.Act,act,"smr_amount",smr);
            Set(SqlWriteEntity.ActLine,line,"act_id",act);
            Set(SqlWriteEntity.ActLine,line,"position_id",10L);
            Set(SqlWriteEntity.ActLine,line,"price",price);
            Set(SqlWriteEntity.ActLine,line,"qty",qty);
            Set(SqlWriteEntity.ActLine,line,"work_price",work);
        }
        var graph=new SqlLinkedFinancialGraph.Snapshot(owner,cells);
        var physical=new HashSet<long>{10};
        var before=new Dictionary<long,SqlEstimateIdentityOriginal.Row>{{10,old}};
        var after=new Dictionary<long,SqlEstimateIdentityOriginal.Row>{{10,old with {Price=SqlWriteValue.From(23d)}}};
        var terminal=SqlEstimateIdentityCommand.ProjectReplacementActs(graph,before,after,physical);
        var effects=SqlLinkedFinancialGraph.Changes(SqlEstimateIdentityCommand.RetainReplacementPeers(graph,physical),
            SqlEstimateIdentityCommand.RetainReplacementPeers(terminal.Graph,physical));
        var charge=Assert.Single(effects.Where(c=>c.Target.Entity==SqlWriteEntity.Act));
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Act,51,"smr_amount"),charge.Target);
        Assert.True(charge.Expected.MatchesNative(5d));
        Assert.True(charge.Desired.MatchesNative(6d));
        Assert.All(effects,c=>Assert.True(c.Target.Id is 51 or 61));
        Assert.Equal(new[]{51L},terminal.Acts);
        var date=new DateTime(2026,1,1);
        SqlServerActs.ActInfo Act(long id,bool isSigned,decimal materials,decimal smr)
        {
            var m=KsFinancialPolicy.Calculate(materials,smr,2m,1m,20m,true,discountPercent:3m);
            return new(id,isSigned?"1":"2",isSigned?date.AddDays(-1):date,null,null,isSigned,1,m.Gross,
                ContractId:owner,Ks3Net:m.Ks3Net,Vat:m.Vat,Materials:materials,Smr:smr,Transport:2m,Pnr:1m,VatRate:20m,
                VatOnTop:true,RowsExact:true,DiscountPercent:3m);
        }
        var signed=Act(52,true,17m,4m);
        var draft=Act(51,false,(decimal)linePrice*2m,5m);
        var document=new SqlServerKsContractScope.Document(owner,8,"kp","","",null,"",20m,"","pos");
        var scope=new SqlServerKsContractScope.Scope(owner,"",[document],[signed,draft]);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),identity,graph){EstimateCells=true};
        var basis=new SqlFinancialGraphCommand.LinkedSaleBasis(original,identity,scope,[new(17,owner,null,0)],"native-peer",
            new Dictionary<long,(SqlWriteValue Smr,SqlWriteValue Transport)>());
        var result=SqlFinancialGraphCommand.ProjectLinkedSaleLegal(basis,terminal.Graph,allowReplacementSmrCorrection:true)!;
        Assert.Equal(signed,result.Acts[0]);
        Assert.Equal(46m,result.Acts[1].Materials);
        Assert.Equal(6m,result.Acts[1].Smr);
        var money=KsFinancialPolicy.Calculate(46m,6m,2m,1m,20m,true,discountPercent:3m);
        Assert.Equal(money.Gross,result.Acts[1].Total);
        Assert.Equal(money.Vat,result.Acts[1].Vat);
        Assert.Equal(money.Ks3Net,result.Acts[1].Ks3Net);
        var allocated=scope with {Acts=[signed,draft with {SmrBySystem=true}]};
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.ProjectLinkedSaleLegal(
            basis with {Legal=allocated},terminal.Graph,allowReplacementSmrCorrection:true));
        var wrongBefore=scope with {Acts=[signed,draft with {Smr=7m}]};
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.ProjectLinkedSaleLegal(
            basis with {Legal=wrongBefore},terminal.Graph,allowReplacementSmrCorrection:true));
    }

    [Fact]
    public void SameCountFamilyEvidencePinsOwnershipAndAllLedgerEdgesThroughReadbackAndUndo()
    {
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.cs");
        var family=sql.Split("private static string ReadExcelReplacementFamily(",2)[1]
            .Split("private void RequireExcelReplacementFamily(",2)[0];
        foreach(var edge in new[]{"c.parent_id=p.id","c.stage_src=p.id","dbo.act_lines","dbo.procurement","dbo.movements","dbo.shipment_lines"})
            Assert.Contains(edge,family);
        Assert.Contains("h.contract_id=@contract AND h.signed = 0",family);
        Assert.Contains("h.object_id=@object AND h.fixed=0",family);
        Assert.Contains("sy.contract_id=@contract",family);
        Assert.Contains("SqlInteger.ReadInt64(reader,parent)!=child.Parent",family);
        Assert.Contains("SqlNativeValueWitness.WriteEvidence",family);
        var journal=sql.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        Assert.True(sql.IndexOf("RequireExcelReplacementFamily(conn,tx,default,pin:true)",StringComparison.Ordinal)<journal);
        Assert.True(sql.LastIndexOf("RequireExcelReplacementFamily(conn,tx,token,pin:true)",StringComparison.Ordinal)>journal);
        var undo=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.cs");
        Assert.Contains("excelReplacementFamily: excelReplacementFamily",undo);
        var read=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.Sql.cs");
        Assert.Contains("RequireExcelReplacementReceiptPostimage(conn,tx,proof,token)",read);
        Assert.Contains("RequireExcelReplacementFamily(conn,tx,token,pin:false)",sql);
    }

    private static string FamilyDigest(int? purchase=100,int denied=-1,int sets=4,int parent=10,bool unlinked=false,int onlySet=-1,
        bool nested=false,int nestedParent=11,int nestedValue=7,bool extraChild=false)
    {
        var data=new DataSet();
        DataTable Table(params string[] fields)
        {
            var table=data.Tables.Add();
            foreach(var field in fields) table.Columns.Add(field,typeof(int));
            return table;
        }
        var positions=Table("id","system_id","parent_id","native_payload");
        positions.Rows.Add(11,17,parent,5);
        if(nested) positions.Rows.Add(12,17,nestedParent,nestedValue);
        if(extraChild) positions.Rows.Add(13,17,12,8);
        for(int i=0;i<sets;i++)
        {
            var table=Table("id","position_id",i==0?"amount":"allowed");
            if(unlinked ? i==onlySet : i!=0 || purchase.HasValue) table.Rows.Add(42,nested?12:11,i==0?purchase!.Value:i==denied?0:1);
        }
        using var reader=data.CreateDataReader();
        return SqlEstimateIdentityCommand.ExcelFamilyDigest(reader,nested ? [Row(11,17,10),Row(12,17,11)] : [Row(11,17,10)],default,unlinked);
    }

    [Fact]
    public void FamilyEvidenceDetectsPurchaseChangesAndRemovedLinks()
    {
        var baseline=FamilyDigest();
        Assert.Equal(baseline,FamilyDigest());
        Assert.NotEqual(baseline,FamilyDigest(101));
        Assert.NotEqual(baseline,FamilyDigest(null));
        Assert.Throws<SqlWriteDependencyException>(()=>FamilyDigest(parent:12));
        Assert.Throws<SqlWriteDependencyException>(()=>FamilyDigest(sets:3));
        Assert.Throws<SqlWriteDependencyException>(()=>FamilyDigest(sets:5));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void CostTabFamilyEvidenceRefusesEvenOrdinaryLinkedRows(int set)
    {
        Assert.Equal(FamilyDigest(unlinked:true),FamilyDigest(unlinked:true));
        Assert.Throws<SqlWriteDependencyException>(()=>FamilyDigest(unlinked:true,onlySet:set));
        Assert.Throws<SqlWriteDependencyException>(()=>FamilyDigest(unlinked:true,onlySet:set,nested:true));
    }

    [Fact]
    public void CostTabNestedFamilyRetainsExactNativeDescendantValuesAndEdges()
    {
        var original=FamilyDigest(unlinked:true,nested:true);
        Assert.Equal(original,FamilyDigest(unlinked:true,nested:true));
        Assert.NotEqual(original,FamilyDigest(unlinked:true,nested:true,nestedValue:8));
        Assert.Throws<SqlWriteDependencyException>(()=>FamilyDigest(unlinked:true,nested:true,nestedParent:10));
        Assert.Throws<SqlWriteDependencyException>(()=>FamilyDigest(unlinked:true,nested:true,extraChild:true));
    }

    private static string RetainedPlanDigest(int id=42,int position=12,int clean=1,long touchTicks=0,
        string? supplierName="Поставщик",string user="Коллега",bool missing=false,bool extra=false,int linkedSet=-1,bool rootOnly=false,string buyName="Прежнее закупочное имя",double? fact=null,
        bool expectsFact=false,decimal? rootFact=null)
    {
        var touch=new DateTime(2026,1,2).AddTicks(touchTicks);
        var plans=new List<object?[]>();
        if(!missing) plans.Add([id,position,touch,user,7L,supplierName,buyName,fact,clean]);
        if(extra) plans.Add([43,11,touch,user,7L,"Поставщик",buyName,null,1]);
        // Unlike SqlDataReader, DataTableReader.GetChars expects char[], not
        // string. Reuse the scripted SQL reader for the native text contract.
        var sets=new List<(string[] Names,object?[][] Rows)>
        {
            (["id","system_id","parent_id"],rootOnly?[]:[[11,17,10],[12,17,11]]),
            (["id","position_id","updated_at","updated_by","supplier_id","supplier_name","buy_name","cost_price","clean_plan"],plans.ToArray())
        };
        for(var i=1;i<4;i++) sets.Add((["id","position_id","allowed"],i==linkedSet?[[80,12,1]]:[]));
        using var reader=ScriptedReader.Of(sets.ToArray());
        return SqlEstimateIdentityCommand.ExcelFamilyDigest(reader,rootOnly?[]:[Row(11,17,10),Row(12,17,11)],default,
            unlinked:true,retainedPlans:new Dictionary<long,long>{{rootOnly?10:12,42}},
            retainedFacts:expectsFact?new HashSet<long>{rootOnly?10:12}:null,retainedRootFact:rootFact);
    }

    [Fact]
    public void CostTabNestedPlanRetainsExactNativeIdCleanTupleSupplierAndTouch()
    {
        var digest=RetainedPlanDigest();
        Assert.Equal(digest,RetainedPlanDigest());
        Assert.NotEqual(digest,RetainedPlanDigest(touchTicks:1));
        Assert.NotEqual(digest,RetainedPlanDigest(user:"Другой"));
        Assert.NotEqual(digest,RetainedPlanDigest(supplierName:"Другой"));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(id:43));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:11));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(clean:0));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(missing:true));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(extra:true));
        for(var i=1;i<4;i++) Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(linkedSet:i));
        var proof=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.ExcelReplace.cs");
        Assert.Contains("CASE WHEN {planEligibility} THEN 1 ELSE 0 END AS clean_plan",proof);
        Assert.Contains("SqlServerRateTransfer.RetainedBuyPlanAmountTuple",proof);
        Assert.Contains("SqlServerRateTransfer.CanonicalRetainedBuyPlan;",proof);
        Assert.Contains("planEligibility=planTuple+\" AND (p.id IN (\"+extra",proof);
        Assert.Contains("SELECT pr.*,sp.name AS supplier_name",proof);
        Assert.Contains("retainedPlans:family.RetainedPlans",proof);
    }

    [Fact]
    public void CostTabRootOnlyPlanUsesTheSameExactRetainedWitnessWithoutChildren()
    {
        var exact=RetainedPlanDigest(position:10,rootOnly:true);
        Assert.Equal(exact,RetainedPlanDigest(position:10,rootOnly:true));
        Assert.NotEqual(exact,RetainedPlanDigest(position:10,rootOnly:true,buyName:"Новое имя"));
        Assert.NotEqual(exact,RetainedPlanDigest(position:10,rootOnly:true,buyName:"Прежнее закупочное имя "));
        Assert.NotEqual(exact,RetainedPlanDigest(position:10,rootOnly:true,touchTicks:1));
        Assert.NotEqual(exact,RetainedPlanDigest(position:10,rootOnly:true,supplierName:"Другой"));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:10,rootOnly:true,id:99));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:11,rootOnly:true));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:10,rootOnly:true,clean:0));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:10,rootOnly:true,missing:true));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:10,rootOnly:true,extra:true));
    }

    [Fact]
    public void IdentityOnlyKindChangeRetainsSeparateExactRootAndChildFactWithoutOwningItsPrice()
    {
        var root=RetainedPlanDigest(position:10,rootOnly:true,fact:0d,expectsFact:true,rootFact:0m);
        Assert.Equal(root,RetainedPlanDigest(position:10,rootOnly:true,fact:0d,expectsFact:true,rootFact:0m));
        // A tiny native drift with the same displayed price still changes the whole digest.
        Assert.NotEqual(root,RetainedPlanDigest(position:10,rootOnly:true,fact:0.000000001d,expectsFact:true,rootFact:0m));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:10,rootOnly:true,fact:null,expectsFact:true,rootFact:0m));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:10,rootOnly:true,fact:1d,expectsFact:true,rootFact:0m));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:10,rootOnly:true,fact:0d,expectsFact:true,rootFact:0m,clean:0));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(position:10,rootOnly:true,fact:0d,expectsFact:true,rootFact:0m,linkedSet:1));
        var child=RetainedPlanDigest(fact:54.375d,expectsFact:true);
        Assert.NotEqual(child,RetainedPlanDigest(fact:54.375000001d,expectsFact:true));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(fact:null,expectsFact:true));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(fact:-1d,expectsFact:true));
        Assert.Throws<SqlWriteDependencyException>(()=>RetainedPlanDigest(fact:1d,expectsFact:true,touchTicks:1,clean:0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FamilyEvidenceRejectsProtectedOrForeignDocuments(int set) =>
        Assert.Throws<SqlWriteDependencyException>(()=>FamilyDigest(denied:set));

    [Theory]
    [InlineData(5,3)]
    [InlineData(3,5)]
    public void ResizeKeepsUnselectedPeersAndChecksExactOutput(int count,int incoming)
    {
        var old=Enumerable.Range(1,count+2).ToDictionary(i=>(long)i,i=>i*10);
        var systems=old.Keys.ToDictionary(id=>id,_=>7L);
        var removed=old.Keys.Where(id=>id!=1 && id!=3).ToHashSet();
        var made=Enumerable.Range(20,incoming).Select(i=>(long)i).ToArray();
        var output=new long[]{1}.Concat(made).Append(3).ToArray();
        var actual=output.Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>x.i);
        var membership=output.ToDictionary(id=>id,_=>7L);
        void Check()=>SqlEstimateIdentityCommand.RequireResizeOrder(old,systems,[7],removed,2,made,actual,membership);
        Check();
        Assert.Equal(30,old[3]);
        actual[3]++;
        Assert.Throws<SqlWriteDependencyException>(Check);
        actual[3]--;
        membership[20]=8;
        Assert.Throws<SqlWriteDependencyException>(Check);
        membership[20]=7;
        actual.Remove(1);
        Assert.Throws<SqlWriteDependencyException>(Check);
    }

    [Fact]
    public void ResizeAcrossSectionsUsesFirstDisplayedSectionAndCompactsOthers()
    {
        Dictionary<long,int> old=new(){[1]=0,[2]=10,[3]=11,[4]=20};
        Dictionary<long,long> sections=new(){[1]=8,[2]=7,[3]=7,[4]=8};
        Dictionary<long,int> actual=new(){[9]=0,[3]=1,[4]=0};
        Dictionary<long,long> membership=new(){[9]=7,[3]=7,[4]=8};
        SqlEstimateIdentityCommand.RequireResizeOrder(old,sections,[7,8],new HashSet<long>{1,2},2,[9],actual,membership);
    }

    [Fact]
    public void ResizeRequiresOriginalPhysicalIdentityAndCompleteAcyclicFamily()
    {
        var shown=Row(10);
        var native=new Dictionary<string,object?>
        {
            ["id"]=10L,["system_id"]=17L,["parent_id"]=null,["stage_src"]=null,["out_of_kp"]=0,
            ["name"]=shown.Name.Value,["unit"]=shown.Unit.Value,["catalog_item_id"]=shown.Catalog.Value,
            ["qty"]=shown.Quantity.Value,["area_manual"]=shown.Manual.Value,["extra_json"]=shown.Extra.Value,
            ["formulas"]=shown.Formulas.Value
        };
        Assert.True(SqlEstimateIdentityCommand.MatchesResizeDisplayed(shown,native));
        foreach(var (key,changed) in new (string,object?)[]
        {("parent_id",11L),("system_id",99L),("stage_src",20L),("out_of_kp",null),("out_of_kp",1),
         ("qty",Math.BitIncrement(2d)),("catalog_item_id",5L),("formulas","{}"),("extra_json","{}")})
        {
            var original=native[key]; native[key]=changed;
            Assert.False(SqlEstimateIdentityCommand.MatchesResizeDisplayed(shown,native));
            native[key]=original;
        }
        var members=new HashSet<long>{10,11,12};
        var sections=new Dictionary<long,long>{{10,17},{11,17},{12,17}};
        var parents=new Dictionary<long,long?>{{10,null},{11,10},{12,11}};
        void Check()=>SqlEstimateIdentityCommand.RequireResizeFamily(members,sections,parents);
        Check();
        sections[12]=18;
        Assert.Throws<SqlWriteDependencyException>(Check);
        sections[12]=17; parents[11]=99;
        Assert.Throws<SqlWriteDependencyException>(Check);
        parents[11]=12;
        Assert.Throws<SqlWriteDependencyException>(Check);
        parents[11]=10; Check();
    }

    [Fact]
    public void ResizeChecksRetainedPeersParentsAndDoesNotNestFreshRows()
    {
        Dictionary<long,int> old=new(){[1]=0,[2]=1,[3]=2,[4]=3};
        Dictionary<long,long> sections=old.Keys.ToDictionary(id=>id,_=>7L);
        Dictionary<long,long?> parents=new(){[1]=null,[2]=1,[3]=null,[4]=3};
        Dictionary<long,int> made=new(){[1]=0,[2]=1,[9]=2};
        Dictionary<long,long> target=made.Keys.ToDictionary(id=>id,_=>7L);
        Dictionary<long,long?> actualParents=new(){[1]=null,[2]=1,[9]=null};
        void Check()=>SqlEstimateIdentityCommand.RequireResizeOrder(old,sections,[7],new HashSet<long>{3,4},3,
            [9],made,target,parents,actualParents);
        Check();
        actualParents[2]=9;
        Assert.Throws<SqlWriteDependencyException>(Check);
        actualParents[2]=1; actualParents[9]=1;
        Assert.Throws<SqlWriteDependencyException>(Check);
    }

    [Fact]
    public void DestructiveReplacementAndItsInverseUseSharedDependencyProofBeforeDeleteAndAfterJournal()
    {
        var code=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlEstimateIdentityCommand.Resize.cs");
        var apply=code.Split("private SqlWriteReceipt ApplyResize(",2)[1]
            .Split("internal static byte[] EncodeResizeProof",2)[0];
        const string guard="SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,contract,";
        Assert.Contains("source.Ids.Concat(plan.Restore.Ids).ToArray()",apply);
        Assert.Contains(guard+"affected,[]",apply);
        Assert.Contains("var restoredRoot=plan.Removal is not null && made.Length!=0;",apply);
        Assert.Contains(guard+"restoredRoot?made:source.Ids,[]",apply);
        Assert.Equal(2,apply.Split(guard,StringSplitOptions.None).Length-1);
        Assert.True(apply.IndexOf(guard,StringComparison.Ordinal)<apply.IndexOf("DeleteReplaced(",StringComparison.Ordinal));
        Assert.True(apply.LastIndexOf(guard,StringComparison.Ordinal)>apply.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal));
        Assert.Contains("verifyRetiredPositions:!restoredRoot",apply);
        Assert.Contains("RequireResizeReceipt(conn,tx,history,source,default,plan.Restore!.Ids)",apply);
        Assert.Contains("result.Digest!=expected.Digest",apply);
        Assert.Contains("SqlServerUndo.InsertRows",apply); // restores selected native snapshot, not a document rewrite
        Assert.Contains("LEFT JOIN dbo.suppliers",code);
        Assert.Contains("s.stage_sys_src IS NULL",code);
    }

    [Fact]
    public void ResizeProofRejectsChangedRowsWrongIdOrderTruncationAndOtherOperation()
    {
        var nonce=Guid.NewGuid().ToString("N");
        var intent=new SqlWriteIntent(Guid.NewGuid(),Guid.NewGuid(),SqlSchema32NoteCommand.CommandKind,
            [new(new(SqlWriteEntity.System,17,"excel_resize"),SqlWriteValue.From("old"),SqlWriteValue.From("new"))],
            atomicGroupId:Guid.NewGuid(),protocolEpoch:Guid.NewGuid());
        var request=new SqlWriteGeneratedIds.RequestIdentity(intent);
        var digest=new string('A',64);
        long[] ids=[52,14,39];
        var proof=SqlEstimateIdentityCommand.EncodeResizeProof(intent,nonce,ids,digest);
        SqlEstimateIdentityCommand.VerifyResizeProof(proof,request,nonce,ids,digest);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.VerifyResizeProof(
            proof,request,nonce,[14,52,39],digest));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.VerifyResizeProof(
            proof[..^1],request,nonce,ids,digest));
        Assert.Throws<InvalidDataException>(()=>SqlEstimateIdentityCommand.VerifyResizeProof(
            proof,request with {OperationId=Guid.NewGuid()},nonce,ids,digest));
        proof[^1]^=1;
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.VerifyResizeProof(
            proof,request,nonce,ids,digest));
    }
}

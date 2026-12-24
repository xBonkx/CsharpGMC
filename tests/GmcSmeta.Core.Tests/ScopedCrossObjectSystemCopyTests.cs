using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using E = GmcSmeta.Core.Db.SqlServerDatabase.SectionEntry;
using Order = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedCrossObjectSystemCopyTests
{
    private const string Nonce = "112345678901234567890123456789ab";
    private readonly Guid session = Guid.NewGuid(),epoch = Guid.NewGuid(),operation = Guid.NewGuid();
    private SqlSectionIdentity Owner(long id) => new(id,21,epoch,"","kp",null,null,null,"",null,null,null,false,true);
    private static E Header(long id,int order,string name) => new(id,null,order,name)
        { Native=new(name,null,"","",null) };
    private SqlSectionCreateCommand.Original Target => new(Owner(50) with { ObjectId=38 },new("kp","2","2026-02-01","Второе КП"),
        [Header(13,0,"Существующая")]);
    private SqlSystemCopyCommand.Basis Source => new(Owner(44),7,[new Order(7,null,0),new Order(8,null,1)],
        [new(10,null,0),new(11,10,0)],new string('A',64)) { Destination=Target,CrossObjects=new(44,21,50,38) };
    private SqlSystemCopyCommand Copy(SqlSystemCopyCommand.Basis? basis = null) =>
        SqlSystemCopyCommand.Create(Nonce,basis ?? Source,"Новая",operation,session);
    private static SqlWriteExecutionResult Confirm(SqlSystemCopyCommand c,byte[] payload) => new(SqlWriteExecutionState.ConfirmedApplied,
        new(c.Intent,c.Intent.Changes.Select(w => new SqlWriteAppliedChange(w.Target,w.Expected,w.Desired))) { GeneratedIdentity=payload });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneDestinationReceiptUsesBothPinnedObjectFencesAndOnlyActualIdsForUndo(bool subsection)
    {
        var source=subsection?Source with {Order=[new(8,null,0),new(7,8,1)],
            Positions=[new(10,null,0,7),new(11,10,1,7)]}:Source;
        var c = Copy(source);
        Assert.True(c.OwnsCopy(44,7,50,"Новая"));
        Assert.True(c.OwnsHistoryDestination(44,21,50,38));
        Assert.False(c.OwnsHistoryDestination(44,21,50,21));
        Assert.False(c.OwnsHistoryDestination(44,38,50,21));
        var plan = SqlWriteExecutor.Prepare(c.Intent,c).ExecutionScope;
        foreach (var (doc,obj) in new[]{(44L,21L),(50L,38L)})
        {
            foreach (var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Membership})
                Assert.Contains(plan.Requests,r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Object,obj,role) && r.Mode==SqlWriteLockMode.Shared);
            foreach (var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Aggregate})
                Assert.Contains(plan.Requests,r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Contract,doc,role) && r.Mode==SqlWriteLockMode.Exclusive);
            Assert.Contains(c.Intent.Expectations,e => e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,doc,"object_id") && Equals(e.Expected.Value,obj));
            Assert.Contains(c.Intent.Expectations,e => e.Target==new SqlWriteTarget(SqlWriteEntity.Object,obj,"archived") && Equals(e.Expected.Value,false));
        }
        Assert.Equal(50L,c.Intent.Changes.Single().Target.Id);
        var map=new SqlKpCopyReceiptMap(7,84,[new(7,84)],[new(10,110),new(11,115)],new string('B',64));
        var added=Assert.Single(c.MappedSections(map));
        Assert.Equal(new Order(84,null,1),added); // the destination is a standalone system
        Assert.True(SqlSystemCopyCommand.MatchesDestinationTree(Target,Target with
            {Sections=[..Target.Sections,Header(84,1,"Новая")]},[added]));
        if(subsection) Assert.Contains(c.Intent.Expectations,e=>e.Target.Id==7 &&
            e.Target.Field=="copy_original_parent" && e.Expected.MatchesNative(8L));
        var payload=map.Encode(c.Intent,Nonce);
        var result=Confirm(c,payload);
        Assert.False(c.MatchesOwnCreatedCopy(84,session,result));
        var undo=c.InvertStoredCopy(session,result,Guid.NewGuid(),payload);
        Assert.True(undo.IsUndo);
        Assert.Equal(c.CrossObjects,undo.CrossObjects);
        Assert.True(undo.OwnsHistoryDestination(44,21,50,38));
        Assert.True(undo.RemovesCopyWithId(84));
        Assert.False(undo.RemovesCopyWithId(7)); Assert.False(undo.RemovesCopyWithId(8));
        Assert.Equal(added,Assert.Single(undo.MappedSections(map)));
        Assert.Equal(50L,undo.Intent.Changes.Single().Target.Id);
        if(subsection)
        {
            var extraParent=new SqlKpCopyReceiptMap(7,84,[new(7,84),new(8,85)],map.Positions,new string('B',64)).Encode(c.Intent,Nonce);
            Assert.Throws<SqlWriteDependencyException>(()=>c.InvertStoredCopy(session,Confirm(c,extraParent),Guid.NewGuid(),extraParent));
            Assert.Equal(new SqlSystemCopyCommand.Position[]{new(110,null,0,84),new(115,110,1,84)},
                SqlSystemCopyCommand.RemapPositions(source.Positions,map));
        }
        var moved=source with { Destination=Target with { Identity=Target.Identity with { ObjectId=39 } },
            CrossObjects=new(44,21,50,39) };
        var other=Copy(moved);
        Assert.NotEqual(c.Intent.RequestFingerprint,other.Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => c.InvertStoredCopy(session,result,Guid.NewGuid(),map.Encode(other.Intent,Nonce)));
        Assert.Throws<InvalidOperationException>(() => c.InvertStoredCopy(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid(),payload));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RenamedMovedSignedOrUnreviewedTargetAndUnprovedStageStayClosed(bool subsection)
    {
        var basis=subsection?Source with {Order=[new(8,null,0),new(7,8,1)]}:Source;
        foreach (var review in new SqlSystemCopyCommand.ReviewedOwners?[] { null,
            new(50,38,44,21),new(44,21,50,39),new(44,21,51,38),new(43,21,50,38),new(44,22,50,38) })
            Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with { CrossObjects=review }));
        foreach (var invalid in new[]{Target.Identity with {Locked=true},Target.Identity with {AgreementId=21},
            Target.Identity with {StageOf=40},Target.Identity with {ObjectId=21},Target.Identity with {ProtocolEpoch=Guid.NewGuid()}})
            Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with {Destination=Target with { Identity=invalid }}));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with {Owner=basis.Owner with {Locked=true}}));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with {Destination=null}));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with {Order=[new Order(8,null,0),new Order(7,8,1),new Order(9,7,2)]}));
        if(subsection) Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with
            {Owner=basis.Owner with {StageOf=40,ParentKind="kp"},Allocations=null}));
        var observed=Target with { Sections=[..Target.Sections,Header(84,1,"Новая")] };
        Assert.True(SqlSystemCopyCommand.MatchesDestination(Target,observed,84));
        Assert.False(SqlSystemCopyCommand.MatchesDestination(Target,observed with { Identity=Target.Identity with { ObjectId=21 } },84));
        Assert.False(SqlSystemCopyCommand.MatchesDestination(Target,observed with { Title=observed.Title with { Name="Другое" } },84));
    }

    [Fact]
    public void BothNativeOwnersArePinnedBeforeInsertionAndAfterJournalWithTheSamePhysicalMap()
    {
        static string Read(string name) => File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db",name));
        var physical=Read("SqlServerSystemCopy.cs").Split("internal static CopiedGraph? CopyGraphInTransaction",2)[1];
        Assert.Contains("var reviewed = scoped?.CrossObjects;",physical);
        Assert.Contains("@cross=0 AND source.object_id=target.object_id",physical);
        Assert.Contains("@cross=1 AND source.object_id=@fromObject AND target.object_id=@toObject",physical);
        Assert.Contains("so.id=source.object_id AND ISNULL(so.archived,0)=0",physical);
        var terminal=Read("SqlPositionCopy.cs").Split("internal static void VerifySectionMap",2)[1].Split("internal static void VerifyContractMap",2)[0];
        Assert.Contains("var toObject = objectId;",terminal);
        Assert.Contains("!scope.OwnsHistoryDestination(sourceContract,objectId,targetContract,pair.ToObject)",terminal);
        Assert.Contains("d.id=@target AND d.object_id=@toObject",terminal);
        Assert.Contains("s.id=@source AND s.object_id=@object",terminal);
        Assert.Contains("k.src_system,k.dst_system,k.src_parent,k.dst_parent",terminal);
        var command=Read("SqlSystemCopyCommand.cs");
        var forward=command.Split("var graph = SqlServerSystemCopy.CopyGraphInTransaction",2)[1];
        Assert.True(forward.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal) <
            forward.IndexOf("SqlPositionCopy.VerifySectionMap(",StringComparison.Ordinal));
        var admission=Read("SqlSystemCopyCommand.CrossSource.cs");
        Assert.Contains("Catalog.Key(Read(3), Read(4)) != Read(6)",admission);
        Assert.Contains("p.system_id=e.system_id",admission);
        Assert.Contains("k.catalog_item_id,k.catalog_item_id,k.source_row,k.source_row",terminal);
        Assert.Contains("AreaCollapsePlan.RemapOriginalLocation(extra, origins)",Read("SqlPositionCopy.cs"));
        Assert.True(physical.IndexOf("mappedSections.Add",StringComparison.Ordinal) <
            physical.IndexOf("SqlPositionCopy.CopyMappedTree",StringComparison.Ordinal));
    }

    [Fact]
    public void PortableArithmeticExcelAndAreaMetadataKeepTheirMeaning()
    {
        var imported = ExcelSourceIdentity.Initial("""{"B":"код"}""","Клапан",2);
        var extra = AreaCollapsePlan.CollapsedMetadata(imported,8,2);
        SqlSystemCopyCommand.RequirePortableExtra(extra);
        Assert.True(SqlSystemCopyCommand.CopyFormulaValuesMatch("""{"qty":"=1+1","price":"=20/2"}""",true,2,10,null));
        var remapped = AreaCollapsePlan.RemapOriginalLocation(extra,new Dictionary<long,long>{{7,81},{8,82}});
        Assert.Equal((82L,2), AreaCollapsePlan.OriginalLocation(remapped)!.Value);
        Assert.Equal("Клапан", ExcelSourceIdentity.FirstName(remapped));
        Assert.Throws<InvalidOperationException>(() =>
            AreaCollapsePlan.RemapOriginalLocation(extra,new Dictionary<long,long>{{7,81}}));
        foreach (var invalid in new[]{"""{"qty":"=[7]*2"}""","""{"qty":"=1/0"}""",
            """{"price":"=1+1","price":"=2+2"}""","""{"qty":12}""","""{"unknown":"=1+2"}"""})
            Assert.False(SqlSystemCopyCommand.CopyFormulaValuesMatch(invalid,true,2,2,null));
        foreach (var invalid in new[]{"[1]","""{"m2_sys":8}""","""{"m2":{} }""","""{"m2_order":1}"""})
            Assert.Throws<SqlWriteDependencyException>(() => SqlSystemCopyCommand.RequirePortableExtra(invalid));
    }

    [Fact]
    public void ChooserDefaultsToLocalAndCrossObjectCopyRequiresASecondExplicitDecision()
    {
        var picker=AppResourceSource.ReadSource("EstimateView.SystemCopy.cs");
        Assert.Contains("Показать КП других объектов",picker);
        Assert.Contains("d.ObjectId == from.ObjectId || across.IsChecked == true",picker);
        Assert.Contains("owners.FromObject != from.ObjectId",picker);
        Assert.Contains("owners.ToObject != target.ObjectId",picker);
        Assert.Contains("MessageBoxResult.No) != MessageBoxResult.Yes",picker);
        Assert.Contains("!ReferenceEquals(CheckedDestination,proof)",picker);
        Assert.Contains("подраздел как отдельную систему",picker);
        var shell=AppResourceSource.ReadSource("MainWindow.ScopedSystemCopy.cs");
        Assert.Contains("CanStartDocumentMutation(target)",shell);
        Assert.Contains("copy.OwnsHistoryDestination(source.Id,source.ObjectId,target.Id,target.ObjectId)",shell);
    }
    [Fact]
    public void WholeTreeReceiptRequiresExactSectionsAndPositionOwners()
    {
        var basis = Source with
        {
            Order = [new(7,null,0), new(5,7,1), new(8,7,2), new(9,null,3)],
            Positions = [new(10,null,0,7), new(11,null,0,5), new(12,11,1,5)]
        };
        var command = Copy(basis);
        SqlKpCopyReceiptMap Map(params SqlKpCopyReceiptMap.Edge[] sections) =>
            new(7,84,sections,[new(10,110),new(11,111),new(12,112)],new string('B',64));
        SqlSystemCopyCommand Undo(SqlKpCopyReceiptMap receipt)
        {
            var bytes = receipt.Encode(command.Intent,Nonce);
            return command.InvertStoredCopy(session,Confirm(command,bytes),Guid.NewGuid(),bytes);
        }
        var map = Map(new(7,84),new(5,85),new(8,86));
        Assert.True(Undo(map).RemovesCopyWithId(84));
        Assert.Equal(new SqlSystemCopyCommand.Position[]{new(110,null,0,84),new(111,null,0,85),new(112,111,1,85)},
            SqlSystemCopyCommand.RemapPositions(basis.Positions,map));
        Assert.Throws<SqlWriteDependencyException>(() => Undo(Map(new(7,84),new(5,85))));
        Assert.Throws<SqlWriteDependencyException>(() => Undo(Map(new(7,84),new(5,85),new(8,13))));
        Assert.Throws<SqlWriteDependencyException>(() => Undo(Map(new(7,84),new(9,85),new(8,86))));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with
            { Positions=[new(10,null,0,7),new(11,10,1,5)] }));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with
            { Order=[new(7,null,0),new(5,7,1,42),new(8,7,2)] }));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StageCopyPinsParentAndAllocationsAndDetachesNewRows(bool subsection)
    {
        var stage = Source with
        {
            Owner = Owner(44) with { StageOf=42, ParentKind="kp" },
            Order = subsection ? [new(8,null,0,80),new(7,8,1,70)] : [new(7,null,0,70),new(8,null,1)],
            Positions = [new(10,null,0,7,100),new(11,10,1,7,101)],
            Allocations = new string('C',64)
        };
        var command = Copy(stage);
        var plan = SqlWriteExecutor.Prepare(command.Intent,command).ExecutionScope;
        foreach (var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,
            SqlWriteScopeRole.Membership,SqlWriteScopeRole.Aggregate})
            Assert.Contains(plan.Requests,r => r.Key==new SqlWriteScopeKey(SqlWriteEntity.Contract,42,role)
                && r.Mode==SqlWriteLockMode.Exclusive);
        Assert.NotEqual(command.Intent.RequestFingerprint,Copy(stage with {Allocations=new string('D',64)}).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Copy(stage with {Allocations=null}));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(stage with {Owner=Owner(44)}));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(stage with {Destination=null,CrossObjects=null}));
        var map=new SqlKpCopyReceiptMap(7,84,[new(7,84)],[new(10,110),new(11,115)],new string('B',64));
        Assert.All(SqlSystemCopyCommand.RemapPositions(stage.Positions,map),p => Assert.Null(p.StageSource));
        Assert.Equal(new Order(84,null,1),Assert.Single(command.MappedSections(map)));
        if(subsection) Assert.Contains(command.Intent.Expectations,e=>e.Target.Id==7 &&
            e.Target.Field=="copy_original_parent" && e.Expected.MatchesNative(8L));
        var payload=map.Encode(command.Intent,Nonce);
        var undo=command.InvertStoredCopy(session,Confirm(command,payload),Guid.NewGuid(),payload);
        Assert.Contains(undo.Intent.Expectations,e => e.Target.Field=="copy_stage_allocations" &&
            Equals(e.Expected.Value,stage.Allocations));
        Assert.True(undo.RemovesCopyWithId(84));
        Assert.False(undo.RemovesCopyWithId(7)); Assert.False(undo.RemovesCopyWithId(8));
        Assert.Equal(new Order(84,null,1),Assert.Single(undo.MappedSections(map)));
        Assert.Throws<SqlWriteDependencyException>(()=>Copy(stage with
            {Owner=stage.Owner with {Locked=true}}));
        Assert.Throws<SqlWriteDependencyException>(()=>Copy(stage with
            {Destination=Target with {Identity=Target.Identity with {StageOf=42}}}));
        var parent = Copy(stage with { Destination=Target with { Identity=Owner(42) }, CrossObjects=null });
        Assert.True(parent.OwnsCopy(44,7,42,"Новая"));
        Assert.Equal(new Order(84,null,1),Assert.Single(parent.MappedSections(map)));
        var same=Copy(stage with {Destination=Target with {Identity=Owner(51)},CrossObjects=null});
        Assert.True(same.OwnsCopy(44,7,51,"Новая"));
        Assert.Equal(new Order(84,null,1),Assert.Single(same.MappedSections(map)));
        var ui=AppResourceSource.ReadSource("EstimateView.ScopedSystemCopy.cs");
        Assert.Contains("owner.StageOf is null || Window.GetWindow(this) is MainWindow shell",ui);
        Assert.Contains("CaptureDisplayed(snapshot,source,owner.StageOf.HasValue)",ui);
        Assert.Contains("if (owner.StageOf.HasValue) return;",ui);
        Assert.DoesNotContain("owner.StageOf.HasValue && source.ParentSystemId is not null",ui);
    }

    [Fact]
    public void WholeAreaKeepsLocalHomesAndRehomesOnlyVerifiedExternalContributors()
    {
        var copy=Copy(Source with {Order=[new(7,null,0),new(9,7,1),new(8,null,2)],
            Positions=[new(10,null,0,9),new(11,10,1,9)]});
        var homes=copy.CopyOrigins(new Dictionary<long,long>{{7,81},{9,82}});
        const string extra="""{"sheet":{"cells":[1,2,"A"]},"B":"вентиляция"}""";
        SqlSystemCopyCommand.RequirePortableExtra(extra);
        string Remap(long id) => AreaCollapsePlan.RemapOriginalLocation(
            AreaCollapsePlan.CollapsedMetadata(extra,id,3),homes);
        Assert.Equal((82L,3),AreaCollapsePlan.OriginalLocation(Remap(9))!.Value);
        Assert.Equal((81L,3),AreaCollapsePlan.OriginalLocation(Remap(8))!.Value);
        Assert.Contains("cells",Remap(8));
        Assert.Throws<InvalidOperationException>(() => Remap(999));
        Assert.Throws<SqlWriteDependencyException>(() => copy.CopyOrigins(new Dictionary<long,long>{{7,81}}));
        const string formulas="""{"qty":"=2*3","work_price":"=5+1"}""";
        Assert.True(SqlSystemCopyCommand.CopyFormulaValuesMatch(formulas,true,6,null,null,6));
        Assert.False(SqlSystemCopyCommand.CopyFormulaValuesMatch(formulas,true,6,null,null,5));
    }
}

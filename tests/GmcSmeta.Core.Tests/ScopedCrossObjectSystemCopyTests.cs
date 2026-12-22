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

    [Fact]
    public void OneDestinationReceiptUsesBothPinnedObjectFencesAndOnlyActualIdsForUndo()
    {
        var c = Copy();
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
        var payload=map.Encode(c.Intent,Nonce);
        var result=Confirm(c,payload);
        Assert.False(c.MatchesOwnCreatedCopy(84,session,result));
        var undo=c.InvertStoredCopy(session,result,Guid.NewGuid(),payload);
        Assert.True(undo.IsUndo);
        Assert.Equal(c.CrossObjects,undo.CrossObjects);
        Assert.True(undo.OwnsHistoryDestination(44,21,50,38));
        Assert.True(undo.RemovesCopyWithId(84));
        Assert.False(undo.RemovesCopyWithId(7));
        Assert.Equal(50L,undo.Intent.Changes.Single().Target.Id);
        var moved=Source with { Destination=Target with { Identity=Target.Identity with { ObjectId=39 } },
            CrossObjects=new(44,21,50,39) };
        var other=Copy(moved);
        Assert.NotEqual(c.Intent.RequestFingerprint,other.Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => c.InvertStoredCopy(session,result,Guid.NewGuid(),map.Encode(other.Intent,Nonce)));
        Assert.Throws<InvalidOperationException>(() => c.InvertStoredCopy(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid(),payload));
    }

    [Fact]
    public void RenamedMovedSignedOrUnreviewedTargetAndSubsectionStayClosed()
    {
        var basis=Source;
        foreach (var review in new SqlSystemCopyCommand.ReviewedOwners?[] { null,
            new(50,38,44,21),new(44,21,50,39),new(44,21,51,38),new(43,21,50,38),new(44,22,50,38) })
            Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with { CrossObjects=review }));
        foreach (var invalid in new[]{Target.Identity with {Locked=true},Target.Identity with {AgreementId=21},
            Target.Identity with {StageOf=40},Target.Identity with {ObjectId=21},Target.Identity with {ProtocolEpoch=Guid.NewGuid()}})
            Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with {Destination=Target with { Identity=invalid }}));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with {Owner=basis.Owner with {Locked=true}}));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with {Destination=null}));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(basis with {Order=[new Order(8,null,0),new Order(7,8,1)]}));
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
        Assert.Contains("p.catalog_item_id IS NULL AND p.source_row IS NULL",command);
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
        var shell=AppResourceSource.ReadSource("MainWindow.ScopedSystemCopy.cs");
        Assert.Contains("CanStartDocumentMutation(target)",shell);
        Assert.Contains("copy.OwnsHistoryDestination(source.Id,source.ObjectId,target.Id,target.ObjectId)",shell);
    }
}

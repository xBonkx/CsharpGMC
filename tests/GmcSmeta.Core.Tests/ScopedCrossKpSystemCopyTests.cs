using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using E = GmcSmeta.Core.Db.SqlServerDatabase.SectionEntry;
using Order = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedCrossKpSystemCopyTests
{
    private const string Nonce = "112345678901234567890123456789ab";
    private readonly Guid session = Guid.NewGuid(),epoch = Guid.NewGuid(),operation = Guid.NewGuid();
    private SqlSectionIdentity Owner(long id) => new(id,21,epoch,"","kp",null,null,null,"",null,null,null,false,true);
    private static E Header(long id,int order,string name) => new(id,null,order,name)
        { Native=new(name,null,"","",null) };
    private SqlSectionCreateCommand.Original Target => new(Owner(50),new("kp","2","2026-02-01","Второе КП"),
        [Header(13,0,"Существующая")]);
    private SqlSystemCopyCommand.Basis Source => new(Owner(44),7,[new Order(7,null,0),new Order(8,null,1)],
        [new(10,null,0),new(11,10,0)],new string('A',64)) { Destination=Target };
    private SqlSystemCopyCommand Copy(SqlSystemCopyCommand.Basis? basis = null) =>
        SqlSystemCopyCommand.Create(Nonce,basis ?? Source,"Новая",operation,session);
    private static SqlWriteExecutionResult Confirm(SqlSystemCopyCommand c,byte[] payload) => new(SqlWriteExecutionState.ConfirmedApplied,
        new(c.Intent,c.Intent.Changes.Select(w => new SqlWriteAppliedChange(w.Target,w.Expected,w.Desired))) { GeneratedIdentity=payload });

    [Fact]
    public void CrossCopyLocksBothOwnersAndBindsAppendAndActualIdHistoryToTheDestination()
    {
        var c = Copy();
        Assert.True(c.OwnsCopy(44,7,50,"Новая"));
        Assert.False(c.OwnsCopy(44,7,44,"Новая"));
        Assert.False(c.OwnsCopy(50,7,44,"Новая"));
        Assert.Equal(50L,c.Intent.Changes.Single().Target.Id);
        var plan = SqlWriteExecutor.Prepare(c.Intent,c).ExecutionScope;
        foreach (var owner in new long[]{44,50})
            foreach (var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Aggregate})
                Assert.Contains(plan.Requests,r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Contract,owner,role) && r.Mode==SqlWriteLockMode.Exclusive);
        var map = new SqlKpCopyReceiptMap(7,84,[new(7,84)],[new(10,110),new(11,115)],new string('B',64));
        var payload = map.Encode(c.Intent,Nonce);
        var confirmed = Confirm(c,payload);
        Assert.False(c.MatchesOwnCreatedCopy(84,session,confirmed)); // no fictitious row in source editor
        var undo = c.InvertStoredCopy(session,confirmed,Guid.NewGuid(),payload);
        Assert.True(undo.RemovesCopyWithId(84)); Assert.False(undo.RemovesCopyWithId(7));
        Assert.False(undo.OwnsCopy(44,7,50,"Новая"));
        Assert.Equal(50L,undo.Intent.Changes.Single().Target.Id);
        Assert.Contains(undo.Intent.Expectations,e => e.Target.Field=="copy_destination_native" && Equals(e.Expected.Value,map.DestinationDigest));
        Assert.Equal(new[]{new SqlSystemCopyCommand.Position(110,null,0),new SqlSystemCopyCommand.Position(115,110,0)},
            SqlSystemCopyCommand.RemapPositions(Source.Positions,map));
        Assert.Throws<InvalidOperationException>(() => c.InvertStoredCopy(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid(),payload));
        Assert.Throws<InvalidOperationException>(() => c.InvertStoredCopy(Guid.NewGuid(),confirmed,Guid.NewGuid(),payload));
        var foreign = map.Encode(Copy(Source with {Destination=Target with { Identity=Owner(51) }}).Intent,Nonce);
        Assert.Throws<SqlWriteDependencyException>(() => c.InvertStoredCopy(session,confirmed,Guid.NewGuid(),foreign));
    }

    [Fact]
    public void CopySubsectionToSameObjectKpAppendsIndependentRootAndOwnUndoUsesOnlyMappedRows()
    {
        var source=Source with {Order=[new(8,null,0),new(7,8,1)],
            Positions=[new(10,null,0,7),new(11,10,1,7)]};
        var c=Copy(source);
        Assert.True(c.OwnsCopy(44,7,50,"Новая"));
        Assert.Contains(c.Intent.Expectations,e=>e.Target.Id==7 && e.Target.Field=="copy_original_parent" &&
            e.Expected.MatchesNative(8L));
        var plan=SqlWriteExecutor.Prepare(c.Intent,c).ExecutionScope;
        foreach(var id in new long[]{44,50})
            Assert.Contains(plan.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Contract,id,SqlWriteScopeRole.Structure) &&
                r.Mode==SqlWriteLockMode.Exclusive);
        var map=new SqlKpCopyReceiptMap(7,84,[new(7,84)],[new(10,110),new(11,115)],new string('B',64));
        var added=Assert.Single(c.MappedSections(map));
        Assert.Equal(new Order(84,null,1),added);
        Assert.Equal(new Order(84,8,2),Assert.Single(Copy(source with {Destination=null}).MappedSections(map)));
        Assert.True(SqlSystemCopyCommand.MatchesDestinationTree(Target,Target with
            {Sections=[..Target.Sections,Header(84,1,"Новая")]},[added]));
        Assert.False(SqlSystemCopyCommand.MatchesDestinationTree(Target,Target with
            {Sections=[..Target.Sections,Header(84,1,"Новая") with {ParentId=13}]},[added]));
        Assert.Equal(new SqlSystemCopyCommand.Position[]{new(110,null,0,84),new(115,110,1,84)},
            SqlSystemCopyCommand.RemapPositions(source.Positions,map));
        var bytes=map.Encode(c.Intent,Nonce);
        var confirmed=Confirm(c,bytes);
        var undo=c.InvertStoredCopy(session,confirmed,Guid.NewGuid(),bytes);
        Assert.True(undo.RemovesCopyWithId(84));
        Assert.False(undo.RemovesCopyWithId(7)); Assert.False(undo.RemovesCopyWithId(8));
        Assert.Equal(added,Assert.Single(undo.MappedSections(map)));
        Assert.Equal(50L,undo.Intent.Changes.Single().Target.Id);
        Assert.Throws<SqlWriteDependencyException>(()=>Copy(source with {Owner=source.Owner with {StageOf=40,ParentKind="kp"},
            Allocations=new string('D',64)}));
        Assert.Throws<SqlWriteDependencyException>(()=>Copy(source with {Destination=Target with {Identity=Owner(50) with {ObjectId=22}},
            CrossObjects=new(44,21,50,23)}));

        var route=AppResourceSource.ReadSource("EstimateView.ScopedSystemCopy.cs");
        Assert.Contains("var destinations = main is not null ? main.ScopedSystemCopyDestinations(_doc,this)",route);
        Assert.Contains("sourceIsSubsection:source.ParentSystemId.HasValue",route);
        var physical=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerSystemCopy.cs");
        Assert.Contains("var subsection = same && srcParent is not null;",physical);
        Assert.Contains("var targetParent = subsection ? srcParent : null;",physical);
    }

    [Fact]
    public void DestinationPostimageOnlyAcceptsTheExactNewRootAtTheEndAndPreservesAllOldNativeFields()
    {
        var target = Target;
        var added = Header(84,1,"Новая");
        var observed = target with {Sections=[..target.Sections,added]};
        Assert.True(SqlSystemCopyCommand.MatchesDestination(target,target,null));
        Assert.True(SqlSystemCopyCommand.MatchesDestination(target,observed,84));
        Assert.False(SqlSystemCopyCommand.MatchesDestination(target,observed,null));
        Assert.False(SqlSystemCopyCommand.MatchesDestination(target,observed,85));
        Assert.False(SqlSystemCopyCommand.MatchesDestination(target,observed with { Identity=Owner(51) },84));
        Assert.False(SqlSystemCopyCommand.MatchesDestination(target,observed with { Sections=[target.Sections[0] with
            { Native=target.Sections[0].Native! with {Heading="Чужая правка"} },added] },84));
        Assert.False(SqlSystemCopyCommand.MatchesDestination(target,observed with { Sections=[..target.Sections,added with {ParentId=13}] },84));
        Assert.False(SqlSystemCopyCommand.MatchesDestination(target,observed with { Sections=[..target.Sections,added,Header(85,2,"Другая")] },84));
        Assert.NotEqual(Copy().Intent.RequestFingerprint,Copy(Source with { Destination=Target with
            { Sections=[Header(13,0,"Изменено")] } }).Intent.RequestFingerprint);
        Assert.NotEqual(Copy().Intent.RequestFingerprint,Copy(Source with { NativeDigest=new string('E',64) }).Intent.RequestFingerprint);
    }

    [Fact]
    public void PickerAndHistoryStayDisabledWithoutTheirDestinationAndNeverPaintASourceCopy()
    {
        var picker = AppResourceSource.ReadSource("EstimateView.SystemCopy.cs");
        Assert.Contains("CheckedDestination = null;",picker);
        Assert.Contains("CheckedDestination?.Destination?.Identity.ContractId == target.Id",picker);
        Assert.Contains("request.IsCancellationRequested || !ReferenceEquals(Target,target)",picker);
        var route = AppResourceSource.ReadSource("EstimateView.ScopedSystemCopy.cs");
        var cross = route.Split("if (target.Id != _contractId)",2)[1].Split("var seed = _nextPendingInsertId",2)[0];
        Assert.Contains("other.Identity.ContractId != target.Id",cross);
        Assert.Contains("ownerBeforeAdmission: () => DestinationCurrent(target)",cross);
        Assert.Contains("main.RefreshSystemCopyTarget(target.Id)",cross);
        Assert.DoesNotContain("ScopedSystemCopyDisplay",cross);
        Assert.DoesNotContain("CopySystemTo(",cross);
        Assert.Contains("!ScopedCopyHistoryTargetCurrent(other)",AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs"));
    }

    [Fact]
    public void InvalidTargetOwnerAndNestedOrIncompleteLayoutsCannotCreateACommand()
    {
        var target = Target;
        foreach (var owner in new[]{Owner(44),Owner(50) with { Locked=true },Owner(50) with { ObjectId=22 },
            Owner(50) with { StageOf=1 },Owner(50) with { AgreementId=20 },Owner(50) with { ProtocolEpoch=Guid.NewGuid() }})
            Assert.Throws<SqlWriteDependencyException>(() => Copy(Source with { Destination=target with {Identity=owner} }));
        foreach (var row in new[]{Header(7,0,"Совпадение ID"),Header(13,1,"Пропуск порядка"),Header(13,0,"Подраздел") with {ParentId=14},
            Header(13,0,"Нет снимка") with {Native=null}})
            Assert.Throws<SqlWriteDependencyException>(() => Copy(Source with { Destination=target with {Sections=[row]} }));
        Assert.Throws<SqlWriteDependencyException>(() => Copy(Source with { Order=[new Order(8,null,0),new Order(7,8,1),new Order(9,7,2)] }));
        Assert.True(Copy(Source with {Destination=target with {Sections=[]}}).OwnsCopy(44,7,50,"Новая"));
    }
}

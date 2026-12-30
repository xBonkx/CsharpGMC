using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlDirectoryReorderTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private static PeoplePerson Person(long id,int rank,bool active=true)=>new(id,$"QA {id}","post","","note","","",active,rank);
    private static PeopleCar Car(long id,int rank,bool active=true)=>new(id,$"QA {id}",$"plate {id}","note",active,rank);
    private SqlCarActiveCommand.Snapshot Basis()=>new(floor,
        PeopleRules.SortPeople([Person(1,1),Person(2,2,false),Person(3,3),Person(4,0)]),
        PeopleRules.SortCars([Car(1,1),Car(2,2,false),Car(3,3),Car(4,0)]),PersonReorderReady:true,CarReorderReady:true);
    private SqlDirectoryReorderCommand Make(bool person,bool showInactive,long selected,int delta,SqlCarActiveCommand.Snapshot? basis=null)
    {
        basis??=Basis();
        var loaded=person?basis.People.Where(row=>showInactive||row.Active).Select(row=>row.Id).ToArray():
            basis.Cars.Where(row=>showInactive||row.Active).Select(row=>row.Id).ToArray();
        return new(nonce,basis,person,showInactive,loaded,selected,delta,Guid.NewGuid(),session);
    }

    [Fact]
    public void LegacySingleAnchorSwapRetainsNonAnchorSelectionAndLoadedOrder()
    {
        long[] source=[1,2,3,4,5];
        Assert.Equal([1L,3L,2L,4L,5L],PeopleEntrySelection.MoveOne(source,3,-1));
        Assert.Equal([1L,2L,4L,3L,5L],PeopleEntrySelection.MoveOne(source,3,+1));
        Assert.Equal([1L,2L,3L,4L,5L],source); // input is not mutated
        Assert.Null(PeopleEntrySelection.MoveOne(source,1,-1));
        Assert.Null(PeopleEntrySelection.MoveOne(source,5,+1));
        Assert.Null(PeopleEntrySelection.MoveOne(source,99,+1));
        Assert.Null(PeopleEntrySelection.MoveOne(source,3,2));
        Assert.Null(PeopleEntrySelection.MoveOne([1,1,2],1,+1));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void ActiveOnlyRanksRenumberLoadedPartitionAndPreserveInactivePeer(bool person)
    {
        var command=Make(person,showInactive:false,selected:3,delta:-1);
        var intent=command.Intent;
        var entity=person?SqlWriteEntity.Person:SqlWriteEntity.Car;
        Assert.Equal(person?SqlDirectoryReorderCommand.PersonFixtureKind:SqlDirectoryReorderCommand.FixtureKind,intent.Kind);
        Assert.True(SqlDirectoryReorderCommand.HasExactIntentShape(intent));
        Assert.Equal([1L,3L,4L],intent.Changes.Select(c=>c.Target.Id));
        Assert.Equal([2,1,3],intent.Changes.Select(c=>(int)c.Desired.Value!));
        Assert.All(intent.Changes,c=>{Assert.Equal(entity,c.Target.Entity);Assert.Equal(SqlDirectoryReorderCommand.RankField,c.Target.Field);});
        Assert.DoesNotContain(intent.Changes,c=>c.Target.Id==2);
        var scope=Assert.Single(command.PrepareScope(intent).Requests);
        Assert.Equal(new SqlWriteScopeKey(entity,1,SqlWriteScopeRole.Structure,SqlDirectoryReorderCommand.OrderField),scope.Key);
        Assert.Equal(SqlWriteLockMode.Exclusive,scope.Mode);
        var native=person?Basis().People.Select(SqlDirectoryReorderCommand.Project).ToArray():Basis().Cars.Select(SqlDirectoryReorderCommand.Project).ToArray();
        command.RequireDisplayedOriginal(native);
        var now=new DateTime(2026,12,30,1,2,3);var dates=native.ToDictionary(row=>row.Id,row=>now);
        var before=new SqlServerPeopleAccess.DirectoryReorderFrame(native,dates);
        var terminal=person?PeopleRules.SortPeople(Basis().People.Select(row=>row with {SortOrder=row.Id switch {1=>2,3=>1,4=>3,_=>row.SortOrder}})).Select(SqlDirectoryReorderCommand.Project).ToArray():
            PeopleRules.SortCars(Basis().Cars.Select(row=>row with {SortOrder=row.Id switch {1=>2,3=>1,4=>3,_=>row.SortOrder}})).Select(SqlDirectoryReorderCommand.Project).ToArray();
        var confirmed=new SqlServerPeopleAccess.DirectoryReorderFrame(terminal,dates);
        command.RequireNativeTerminal(before,confirmed);
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireDisplayedOriginal(native.Select(row=>row.Id==2?row with {Active=true}:row).ToArray()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireDisplayedOriginal(native.Select(row=>row.Id==1?row with {Rank=9}:row).ToArray()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireNativeTerminal(before,confirmed with {Rows=terminal.Select(row=>row.Id==2?row with {Rank=8}:row).ToArray()}));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireNativeTerminal(before,confirmed with {Rows=terminal.Select(row=>row.Id==1?row with {Identity="changed"}:row).ToArray()}));
        var changedDates=new Dictionary<long,DateTime>(dates){{99,now}};
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireNativeTerminal(before,confirmed with {CreatedAt=changedDates}));
    }

    [Fact]
    public void ShowInactiveMovesPhysicalAnchorExactlyAndBoundaryOrStaleDisplayRefuse()
    {
        var basis=Basis();
        var command=Make(false,true,2,+1,basis);
        Assert.Equal([2L,3L,4L],command.Intent.Changes.Select(c=>c.Target.Id));
        Assert.Equal([3,2,4],command.Intent.Changes.Select(c=>(int)c.Desired.Value!));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(false,true,1,-1,basis));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(false,true,4,+1,basis));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(true,false,2,+1,basis));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(false,true,2,+1,basis with {CarReorderReady=false}));
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlDirectoryReorderCommand(nonce,basis,false,true,[1,3,2,4],2,+1,Guid.NewGuid(),session));
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void ExactIntentAndConfirmedOwnReadbackCannotUseWrongFieldsOrFabricatedUndo(bool person)
    {
        var command=Make(person,false,3,-1);var intent=command.Intent;
        var changes=intent.Changes.ToArray();var digest=intent.Expectations.Single(x=>x.Target.Field==SqlDirectoryReorderCommand.OrderField);
        var fake=changes.ToArray();fake[0]=fake[0] with {Target=new(fake[0].Target.Entity,fake[0].Target.Id,"active")};
        Assert.False(SqlDirectoryReorderCommand.HasExactIntentShape(new(Guid.NewGuid(),session,intent.Kind,fake,[digest],protocolEpoch:floor.ProtocolEpoch)));
        Assert.False(SqlDirectoryReorderCommand.HasExactIntentShape(new(Guid.NewGuid(),session,intent.Kind,changes,protocolEpoch:floor.ProtocolEpoch)));
        Assert.False(SqlDirectoryReorderCommand.HasExactIntentShape(new(Guid.NewGuid(),session,intent.Kind,changes,[digest with {Expected=SqlWriteValue.From("wrong") }],protocolEpoch:floor.ProtocolEpoch)));
        fake=changes.ToArray();fake[0]=fake[0] with {Desired=fake[1].Desired};
        Assert.False(SqlDirectoryReorderCommand.HasExactIntentShape(new(Guid.NewGuid(),session,intent.Kind,fake,[digest],protocolEpoch:floor.ProtocolEpoch)));
        var receipt=new SqlWriteReceipt(intent,changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        Assert.Null(receipt.GeneratedIdentity);
        var decoded=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),intent);
        Assert.Equal(receipt.Changes,decoded.Changes);
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var basis=Basis();
        var after=person?basis with {People=PeopleRules.SortPeople(basis.People.Select(row=>row with {SortOrder=row.Id switch {1=>2,3=>1,4=>3,_=>row.SortOrder}}))}:
            basis with {Cars=PeopleRules.SortCars(basis.Cars.Select(row=>row with {SortOrder=row.Id switch {1=>2,3=>1,4=>3,_=>row.SortOrder}}))};
        Assert.True(command.AssessReadback(after,result));
        Assert.False(command.AssessReadback(basis,result));
        Assert.Throws<InvalidOperationException>(()=>command.AssessReadback(after,new(SqlWriteExecutionState.Unconfirmed)));
    }

    [Fact]
    public void OneRankWriterAndQueueWithNoMetaRevisionOrInventedInverse()
    {
        var app=AppResourceSource.AppDirectory();var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var legacy=File.ReadAllText(Path.Combine(db,"SqlServerPeopleAccess.cs"));
        Assert.Contains("ApplyDirectoryOrderCore(conn,tx,person,ids.Select",legacy);
        var writer=File.ReadAllText(Path.Combine(db,"SqlServerPeopleAccess.Reorder.cs"));
        Assert.Contains("UPDATE actual SET sort_order=wanted.[rank]",writer);
        Assert.Contains("actual.sort_order=wanted.[original]",writer);
        Assert.Contains("SqlDmlCount.Execute(cmd)!=writes.Count",writer);
        var adapter=File.ReadAllText(Path.Combine(db,"SqlDirectoryReorderCommand.cs"));
        var write=adapter.IndexOf("ApplyDirectoryOrderCore(conn,tx,IsPerson,writes)",StringComparison.Ordinal);
        var journal=adapter.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        Assert.True(write>=0&&journal>write&&adapter.IndexOf("RequireNativeTerminal(native,terminal)",StringComparison.Ordinal)>journal);
        Assert.Contains("historyAfter.Digest!=history.Digest",adapter);
        Assert.DoesNotContain("Bump(",adapter);Assert.DoesNotContain("AppLock(",adapter);Assert.DoesNotContain(".Commit(",adapter);
        var ui=File.ReadAllText(Path.Combine(app,"PeopleWindow.Scoped.cs"));
        Assert.Contains("SubmitScopedDirectoryAsync(new(null,basis.Cursor,Reorder:command),basis)",ui);
        Assert.Contains("ReconcileOwnedSchema32(",ui);
        var move=ui[ui.IndexOf("else if(pending.Reorder is not null)",StringComparison.Ordinal)..ui.IndexOf("else if (matches)",ui.IndexOf("else if(pending.Reorder is not null)",StringComparison.Ordinal),StringComparison.Ordinal)];
        Assert.DoesNotContain("_scopedUndo.Add",move);
        Assert.Contains("PersonUpButton.IsEnabled=CanMoveScopedDirectory(true,-1)",ui);
        Assert.Contains("CarDownButton.IsEnabled=CanMoveScopedDirectory(false,+1)",ui);
        var click=File.ReadAllText(Path.Combine(app,"PeopleWindow.xaml.cs"));
        Assert.Contains("PeopleEntrySelection.MoveOne(loaded,selected.Value,delta)",click);
        Assert.Contains("if(IsScoped) { await MoveScopedDirectoryAsync(person,delta); return; }",click);
    }
}

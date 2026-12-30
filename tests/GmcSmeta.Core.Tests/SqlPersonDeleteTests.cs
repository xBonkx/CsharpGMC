using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlPersonDeleteTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private static readonly DateTime Created=new(2026,1,1,1,2,3);
    private static PeoplePerson Person(long id,bool active=true)=>new(id,$"QA {id}","post","01.02.2000","note","gen","post gen",active,2);
    private static SqlServerPeopleAccess.DirectoryHistoryProof History(params long[] referenced)=>new("history fingerprint",referenced.ToHashSet());
    private SqlCarActiveCommand.Snapshot Basis()=>new(floor,[Person(1),Person(2,false)],[],
        PersonDeletion:new(new Dictionary<long,DateTime>{{1,Created}},History(2)));
    private SqlPersonDeleteCommand Make(long id=1,SqlCarActiveCommand.Snapshot? basis=null)=>
        new(nonce,basis??Basis(),id,Guid.NewGuid(),session);

    [Fact]
    public void SingleUnreferencedEmployeeUsesOnlyExactExistingPhysicalAbsenceReceipt()
    {
        var command=Make();var intent=command.Intent;var change=Assert.Single(intent.Changes);
        Assert.Equal(SqlPersonDeleteCommand.FixtureKind,intent.Kind);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Person,1,SqlPersonDeleteCommand.DeleteField),change.Target);
        Assert.Equal(SqlPersonDeleteCommand.NativeIdentity(Person(1),Created),change.Expected.Value);
        Assert.Null(change.Desired.Value);
        Assert.True(SqlPersonDeleteCommand.HasExactIntentShape(intent));
        Assert.False(SqlPersonCreateCommand.HasExactIntentShape(intent));
        Assert.False(SqlDirectoryReorderCommand.HasExactIntentShape(intent));
        Assert.False(SqlCarActiveCommand.HasExactPersonIntentShape(intent));
        var scope=command.PrepareScope(intent).Requests;
        Assert.Equal(2,scope.Count);
        Assert.Contains(scope,s=>s.Key==new SqlWriteScopeKey(SqlWriteEntity.Person,1,SqlWriteScopeRole.Identity)&&s.Mode==SqlWriteLockMode.Exclusive);
        Assert.Contains(scope,s=>s.Key==SqlWriteScopeKey.ForField(new(SqlWriteEntity.Person,1,SqlCarActiveCommand.ActiveField))&&s.Mode==SqlWriteLockMode.Exclusive);
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        Assert.Null(receipt.GeneratedIdentity);
        Assert.Equal(receipt.Changes,SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),intent).Changes);
        Assert.Throws<InvalidOperationException>(()=>command.Apply(null!,null!,intent)); // cannot use generic unjournaled Apply
    }

    [Fact]
    public void DisabledAbsentLinkedAndContradictoryEligibilityCannotBecomeDeletion()
    {
        Assert.Throws<SqlWriteDependencyException>(()=>Make(1,Basis() with {PersonDeletion=null}));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(2)); // actual historical peer must use active toggle
        Assert.Throws<SqlWriteDependencyException>(()=>Make(99));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(1,Basis() with {People=[Person(2,false)]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(1,Basis() with {PersonDeletion=new(new Dictionary<long,DateTime>{{1,Created}},History(1))}));
        var command=Make();command.RequireUnreferenced(History(2,99));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireUnreferenced(History(1,2))); // reference added by another client before write
        // Unlinked inactive is also eligible; the legacy physical DELETE did
        // not reactivate it. Linked inactive is still excluded.
        var inactiveBasis=Basis() with {People=[Person(1,false),Person(2,false)]};
        var inactive=Make(1,inactiveBasis);inactive.RequireNativeOriginal(Person(1,false),Created);
    }

    [Fact]
    public void ConcurrentTextActivityRankOrPhysicalGenerationChangeRejectsExactOriginal()
    {
        var command=Make();command.RequireNativeOriginal(Person(1),Created);
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireNativeOriginal(Person(1,false),Created));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireNativeOriginal(Person(1) with {SortOrder=3},Created));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireNativeOriginal(Person(1) with {Note="peer changed"},Created));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireNativeOriginal(Person(1) with {Fio="peer renamed"},Created));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireNativeOriginal(Person(1),Created.AddTicks(1)));
        Assert.Throws<SqlWriteDependencyException>(()=>command.RequireNativeOriginal(Person(99),Created));
    }

    [Fact]
    public void ExactIntentNeverAdmitsBulkCarActiveOrFabricatedOriginal()
    {
        var cmd=Make();var c=cmd.Intent.Changes.Single();
        SqlWriteIntent Test(SqlWriteChange change)=>new(Guid.NewGuid(),session,cmd.Kind,[change],protocolEpoch:floor.ProtocolEpoch);
        Assert.False(SqlPersonDeleteCommand.HasExactIntentShape(Test(c with {Target=new(SqlWriteEntity.Car,1,SqlPersonDeleteCommand.DeleteField)})));
        Assert.False(SqlPersonDeleteCommand.HasExactIntentShape(Test(c with {Target=new(SqlWriteEntity.Person,1,"active")})));
        Assert.False(SqlPersonDeleteCommand.HasExactIntentShape(Test(c with {Expected=SqlWriteValue.From("wrong")})));
        Assert.False(SqlPersonDeleteCommand.HasExactIntentShape(Test(c with {Desired=SqlWriteValue.From(false)})));
        Assert.False(SqlPersonDeleteCommand.HasExactIntentShape(new(Guid.NewGuid(),session,cmd.Kind,
            [c,c with {Target=new(SqlWriteEntity.Person,2,SqlPersonDeleteCommand.DeleteField)}],protocolEpoch:floor.ProtocolEpoch)));
        Assert.False(SqlPersonDeleteCommand.HasExactIntentShape(new(Guid.NewGuid(),session,cmd.Kind,[c],
            [new(new(SqlWriteEntity.Person,2,"active"),SqlWriteValue.From(true))],protocolEpoch:floor.ProtocolEpoch)));
    }

    [Theory]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\",\"birth\":\"\"}],\"cars\":[{\"id\":44,\"model\":\"C\",\"plate\":\"D\"}],\"intro\":\"\",\"requisites\":\"\"}",12)]
    [InlineData("list","{\"People\":[{\"Id\":13,\"Fio\":\"A\",\"Post\":\"B\",\"Birth\":\"\"}],\"Cars\":[],\"Intro\":\"\",\"Requisites\":\"\",\"CompanyId\":null,\"Company\":\"\",\"Signer\":\"\",\"OperationId\":\"10303be6-bc60-4fd4-81f2-5b63a407807f\"}",13)]
    [InlineData("order","{\"person_id\":21,\"person\":\"QA\",\"people\":[],\"cars\":[],\"files\":[],\"intro\":\"\",\"requisites\":\"\"}",21)]
    [InlineData("order","{\"PersonId\":22,\"Person\":\"QA\",\"Files\":[],\"Number\":\"N\",\"OperationId\":\"10303be6-bc60-4fd4-81f2-5b63a407807f\",\"AgreementId\":18,\"DocumentId\":40,\"ContractReference\":\"R\"}",22)]
    public void ReviewedHistoricalLayoutsRetainEveryKnownEmployeeReference(string kind,string data,long id)=>
        Assert.Equal(id,Assert.Single(SqlServerPeopleAccess.PersonDeleteHistoryReferences(kind,data)));

    [Theory]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\"}],\"cars\":[],\"other_people\":[{\"id\":1}]}")]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\",\"person_id\":1}],\"cars\":[]}")]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\"}],\"cars\":[{\"id\":1,\"model\":\"C\",\"plate\":\"D\",\"person_id\":1}]}")]
    [InlineData("list","{\"people\":[{\"id\":12,\"Id\":1,\"fio\":\"A\",\"post\":\"B\"}],\"cars\":[]}")]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":{\"id\":1}}],\"cars\":[]}")]
    [InlineData("list","{\"people\":[],\"cars\":[]}")]
    [InlineData("order","{\"person_id\":21,\"person_ids\":[1]}")]
    [InlineData("order","{\"person_id\":21,\"people\":[{\"id\":1}]}")]
    [InlineData("order","{\"person_id\":21,\"files\":[{\"id\":1}]}")]
    [InlineData("order","{\"person_id\":21,\"PersonId\":1}")]
    [InlineData("order","{\"person_id\":21,\"cars\":null}")]
    [InlineData("order","{\"person_id\":21,\"people\":[],\"people\":[]}")]
    [InlineData("order","{\"person_id\":21")]
    [InlineData("unknown","{\"person_id\":21}")]
    public void UnknownOrAmbiguousHistoricalPayloadNeverBecomesAbsence(string kind,string data)
    {
        var ex=Record.Exception(()=>SqlServerPeopleAccess.PersonDeleteHistoryReferences(kind,data));
        Assert.True(ex is SqlWriteDependencyException or InvalidDataException or JsonException);
    }

    [Fact]
    public void ConfirmedReadbackRequiresSameGenerationAndEmployeeAndHistoryAbsence()
    {
        var command=Make();var after=Basis() with {People=[Person(2,false)],PersonDeletion=null};
        Assert.True(command.Matches(after,History(2))); // compatible readback survives optional disable
        Assert.False(command.Matches(Basis(),History(2)));
        Assert.False(command.Matches(after,History(1,2)));
        Assert.False(command.Matches(after with {Cursor=new(Guid.NewGuid(),13,9,47)},History(2)));
    }

    [Fact]
    public void ScopedDeleteReusesNativeStatementStrictHeldHistoryAndExistingReceiptQueue()
    {
        var app=AppResourceSource.AppDirectory();var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var legacy=File.ReadAllText(Path.Combine(db,"SqlServerPeopleAccess.cs"));
        Assert.Contains("var used = HasDirectoryReferences(conn, tx, person, [id]);",legacy);
        Assert.Contains("ApplyDirectoryDeleteOrDeactivateCore(conn,tx,person,id,used);",legacy);
        Assert.Contains("ApplyDirectoryDeleteOrDeactivateCore(conn,tx,person:true,id,used:false);",legacy);
        var adapter=File.ReadAllText(Path.Combine(db,"SqlPersonDeleteCommand.cs"));
        var scope=adapter.IndexOf("ReadPeopleActiveForUpdate(conn,tx,[PersonId])",StringComparison.Ordinal);
        var check=adapter.IndexOf("LockPersonDeleteHistory(conn,tx)",StringComparison.Ordinal);
        var delete=adapter.IndexOf("DeleteUnreferencedPersonCore(conn,tx,PersonId)",StringComparison.Ordinal);
        var journal=adapter.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var terminal=adapter.LastIndexOf("LockPersonDeleteHistory(conn,tx)",StringComparison.Ordinal);
        Assert.True(scope>=0&&check>scope&&delete>check&&journal>delete&&terminal>journal);
        Assert.Contains("VerifyDirectoryMutation(conn,tx,person:true,[PersonId],removed:",adapter);
        Assert.Contains("terminal.Digest!=history.Digest",adapter);
        Assert.Contains("ReadPersonDeleteTimeForUpdate",adapter);
        Assert.DoesNotContain("AppLock(",adapter);Assert.DoesNotContain("Bump(",adapter);Assert.DoesNotContain(".Commit(",adapter);
        var proof=File.ReadAllText(Path.Combine(db,"SqlServerPeopleAccess.PersonDelete.cs"));
        Assert.Contains("activeShapeProven:false,\"DELETE\",generated:false",proof);
        Assert.Contains("activeShapeProven:false,\"SELECT\",generated:false",proof);
        Assert.Contains("N'person_id',N'personid',N'employee_id'",proof);
        var view=File.ReadAllText(Path.Combine(app,"PeopleWindow.Scoped.cs"));
        Assert.Contains("PersonDeleteButton.IsEnabled=CanDeleteScopedPerson()",view);
        Assert.Contains("PeopleGrid.SelectedItems.Count==1",view);
        Assert.Contains("deletion.Eligible.ContainsKey(person.Id)",view);
        Assert.Contains("MessageBoxResult.No)!=MessageBoxResult.Yes",view);
        Assert.Contains("SubmitScopedDirectoryAsync(new(null,basis.Cursor,Deletion:command),basis)",view);
        Assert.Contains("ReconcileOwnedSchema32(",view);
        var noUndo=view[view.IndexOf("else if(pending.Deletion is not null)",StringComparison.Ordinal)..
            view.IndexOf("else if (matches)",view.IndexOf("else if(pending.Deletion is not null)",StringComparison.Ordinal),StringComparison.Ordinal)];
        Assert.DoesNotContain("_scopedUndo.Add",noUndo);
        var click=File.ReadAllText(Path.Combine(app,"PeopleWindow.xaml.cs"));
        Assert.Contains("if(IsScoped) { if(person)await DeleteScopedPersonAsync(entries,revision); return; }",click);
        var ready=File.ReadAllText(Path.Combine(db,"SqlCarActiveCommand.cs"));
        Assert.Contains("SqlWriteProtocolAdmission.IsFixture32Kind(deleteKind)&&kinds.Contains(deleteKind)",ready);
    }
}

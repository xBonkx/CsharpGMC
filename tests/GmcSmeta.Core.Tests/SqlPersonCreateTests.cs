using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlPersonCreateTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private PeoplePerson Draft()=>new(0,"  Пётр  Иванов ","  монтажник  ","1.2.2000","примечание\r\n",
        "Петра Иванова","монтажника",true,0){Selected=true};
    private SqlCarActiveCommand.Snapshot Basis()=>new(floor,[],[],PersonCreateReady:true);
    private SqlPersonCreateCommand Make(PeoplePerson? draft=null,SqlCarActiveCommand.Snapshot? basis=null)=>
        new(nonce,basis??Basis(),draft??Draft(),Guid.NewGuid(),session);

    [Fact]
    public void OneNewPhysicalRowHasExactCreationIntentAndNoActiveToggleAlias()
    {
        var input=SqlServerPeopleAccess.ConfirmNewPersonDraft(Draft());
        Assert.Equal("Пётр Иванов",input.Fio);
        Assert.Equal("монтажник",input.Post);
        Assert.Equal("01.02.2000",input.Birth);
        Assert.Equal("примечание\r\n",input.Note);
        Assert.False(input.Selected);
        var command=Make();
        var change=Assert.Single(command.Intent.Changes);
        Assert.Equal(SqlPersonCreateCommand.FixtureKind,command.Intent.Kind);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Person,1,SqlPersonCreateCommand.CreationField),change.Target);
        Assert.Null(change.Expected.Value);
        Assert.Equal(SqlCarActiveCommand.PersonIdentity(input),change.Desired.Value);
        Assert.True(SqlPersonCreateCommand.HasExactIntentShape(command.Intent));
        Assert.False(SqlCarActiveCommand.HasExactPersonIntentShape(command.Intent));
        var scope=Assert.Single(command.PrepareScope(command.Intent).Requests);
        Assert.Equal(new SqlWriteScopeKey(SqlWriteEntity.Person,1,SqlWriteScopeRole.CatalogKey,SqlPersonCreateCommand.CreationField),scope.Key);
        Assert.Equal(SqlWriteLockMode.Exclusive,scope.Mode);
        var spoof=new SqlWriteIntent(Guid.NewGuid(),session,command.Kind,
            [change with {Target=new(SqlWriteEntity.Car,1,SqlPersonCreateCommand.CreationField)}],protocolEpoch:floor.ProtocolEpoch);
        Assert.False(SqlPersonCreateCommand.HasExactIntentShape(spoof));
        Assert.False(SqlPersonCreateCommand.HasExactIntentShape(new(Guid.NewGuid(),session,command.Kind,
            [change with {Desired=SqlWriteValue.From("not a digest")}],protocolEpoch:floor.ProtocolEpoch)));
        Assert.False(SqlPersonCreateCommand.HasExactIntentShape(new(Guid.NewGuid(),session,command.Kind,[change],
            [new(new(SqlWriteEntity.Person,99,"active"),SqlWriteValue.From(true))],protocolEpoch:floor.ProtocolEpoch)));
    }

    [Fact]
    public void MissingCapabilityExistingIdAndDuplicateNamesNeverBecomeAWrite()
    {
        Assert.Throws<SqlWriteDependencyException>(()=>Make(basis:Basis() with {PersonCreateReady=false}));
        Assert.Throws<ArgumentException>(()=>Make(Draft() with {Id=12}));
        Assert.Throws<ArgumentException>(()=>Make(Draft() with {Active=false}));
        Assert.Throws<ArgumentException>(()=>Make(Draft() with {SortOrder=1}));
        Assert.Throws<ArgumentException>(()=>Make(Draft() with {Note=new string('x',SqlServerPeopleAccess.MaxPersonCreateNote+1)}));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(basis:Basis() with {
            People=[Draft() with {Id=12,Fio="ПЕТР ИВАНОВ",Active=false}]}));
        var native=SqlServerPeopleAccess.ConfirmNewPersonDraft(Draft());
        var before=new Dictionary<long,string>{{12,"Другой сотрудник"}};
        SqlServerPeopleAccess.RequireUniqueNewPerson(before,native);
        var after=new Dictionary<long,string>(before){{55,native.Fio}};
        SqlServerPeopleAccess.RequireUniqueNewPerson(after,native,55,before);
        after[99]="ПЕТР ИВАНОВ";
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerPeopleAccess.RequireUniqueNewPerson(after,native,55,before));
        after.Remove(99); after[12]="подмена";
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerPeopleAccess.RequireUniqueNewPerson(after,native,55,before));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerPeopleAccess.RequireUniqueNewPerson(new Dictionary<long,string>{{12," ПЕТР   ИВАНОВ "}},native));
    }

    [Fact]
    public void ReadbackUsesOnlyExactOwnGeneratedIdentityAndNativePostimage()
    {
        var command=Make();
        var native=SqlServerPeopleAccess.ConfirmNewPersonDraft(Draft()) with {Id=55};
        var bytes=SqlWriteGeneratedIds.Encode(command.Intent,nonce,[55L]);
        Assert.Equal(55L,command.DecodeConfirmedId(bytes,bytes));
        Assert.Equal(55L,command.DecodeConfirmedId(bytes,null)); // recovery keeps exact journal identity
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(null,bytes));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(bytes,SqlWriteGeneratedIds.Encode(command.Intent,nonce,[56L])));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(SqlWriteGeneratedIds.Encode(command.Intent,Guid.NewGuid().ToString("N"),[55L]),null));
        var after=Basis() with {People=[native]};
        Assert.True(command.Matches(after,55));
        Assert.False(command.Matches(after,56));
        Assert.False(command.Matches(after with {People=[native with {Note="peer"}]},55));
        Assert.False(command.Matches(after with {People=[native,native with {Id=56}]},55));
        Assert.False(command.Matches(after with {Cursor=new(Guid.NewGuid(),13,9,47)},55));
        var change=command.Intent.Changes.Single();
        var receipt=new SqlWriteReceipt(command.Intent,[new(change.Target,change.Expected,change.Desired)]){GeneratedIdentity=bytes};
        var decoded=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),command.Intent);
        Assert.Equal(receipt.Changes,decoded.Changes);
    }

    [Theory]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\"}],\"cars\":[]}",12)]
    [InlineData("list","{\"People\":[{\"Id\":13,\"Fio\":\"A\",\"Post\":\"B\"}],\"Cars\":[]}",13)]
    [InlineData("order","{\"person_id\":21}",21)]
    [InlineData("order","{\"person_id\":21,\"people\":[],\"cars\":[],\"intro\":\"\",\"requisites\":\"\",\"files\":[]}",21)]
    [InlineData("order","{\"person_id\":21,\"cars\":[]}",21)]
    [InlineData("order","{\"PersonId\":22}",22)]
    public void ExistingHistoryNativeIdsAreNotReusable(string kind,string data,long id)=>
        Assert.Equal(id,Assert.Single(SqlServerPeopleAccess.PersonHistoryReferences(kind,data)));

    [Theory]
    [InlineData("list","{}")]
    [InlineData("list","{\"people\":[{\"id\":12,\"Id\":13,\"fio\":\"A\",\"post\":\"B\"}],\"cars\":[]}")]
    [InlineData("list","{\"People\":[{\"Id\":0,\"Fio\":\"A\",\"Post\":\"B\"}],\"Cars\":[]}")]
    [InlineData("order","{\"person_id\":21,\"PersonId\":22}")]
    [InlineData("order","{\"PersonId\":\"22\"}")]
    [InlineData("order","{\"PersonId\":22,\"people\":[]}")]
    [InlineData("order","{")]
    [InlineData("unexpected","{\"person_id\":21}")]
    public void MissingOrAmbiguousHistoricalIdentityCannotProveAbsence(string kind,string data)
    {
        var ex=Record.Exception(()=>SqlServerPeopleAccess.PersonHistoryReferences(kind,data));
        Assert.True(ex is SqlWriteDependencyException or InvalidDataException or JsonException);
    }

    [Fact]
    public void SameLegacyInsertAndReadbackAreJournalledOnlyOnceAndNeverReplayed()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var source=File.ReadAllText(Path.Combine(db,"SqlPersonCreateCommand.cs"));
        var apply=source.Split("internal SqlWriteReceipt ApplyAndRecord(")[1].Split("internal long DecodeConfirmedId")[0];
        var keys=apply.IndexOf("LockPersonCreateKeys(conn,tx)",StringComparison.Ordinal);
        var history=apply.IndexOf("LockPersonCreateHistory(conn,tx)",StringComparison.Ordinal);
        var insert=apply.IndexOf("InsertPersonCore(conn,tx,desired)",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var terminal=apply.LastIndexOf("LockPersonCreateHistory(conn,tx)",StringComparison.Ordinal);
        Assert.True(keys>=0 && history>keys && insert>history && journal>insert && terminal>journal);
        Assert.Contains("history.Referenced.Contains(id)",apply);
        Assert.Contains("terminal.Digest!=history.Digest",apply);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload",source);
        Assert.DoesNotContain("Bump(",source);
        Assert.DoesNotContain("AppLock(",source);
        Assert.DoesNotContain(".Commit(",source);
        var legacy=File.ReadAllText(Path.Combine(db,"SqlServerPeopleAccess.cs"));
        Assert.Contains("id = InsertPersonCore(conn, tx, row);",legacy);
        Assert.Contains("OUTPUT INSERTED.id INTO @made(id) VALUES",legacy);
        var ui=File.ReadAllText(Path.Combine(app,"PeopleWindow.Scoped.cs"));
        Assert.Contains("PersonAddButton.IsEnabled = CanCreateScopedPerson()",ui);
        Assert.Contains("!IsAccess && ScopedAdmissionCurrent && _scopedBasis is { PersonCreateReady: true }",ui);
        Assert.Contains("SubmitScopedDirectoryAsync(new(null,basis.Cursor,Creation:command),basis)",ui);
        Assert.Contains("ReconcileOwnedSchema32(",ui);
        Assert.Contains("if (pending.IsCreation)",ui);
        var gate=File.ReadAllText(Path.Combine(db,"SqlCarActiveCommand.cs"));
        Assert.Contains("SqlWriteProtocolAdmission.IsFixture32Kind(createKind)",gate);
        Assert.Contains("SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(createKind) && kinds.Contains(createKind)",gate);
    }
}

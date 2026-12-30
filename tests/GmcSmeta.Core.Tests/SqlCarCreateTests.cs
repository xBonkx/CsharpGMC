using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCarCreateTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private static PeopleCar Draft()=>new(0,"  QA  car "," a123bc 77 ","note\r\n ",true,0){Selected=true};
    private SqlCarActiveCommand.Snapshot Basis()=>new(floor,[],[],CarCreateReady:true);
    private SqlCarCreateCommand Make(PeopleCar? draft=null,SqlCarActiveCommand.Snapshot? basis=null)=>
        new(nonce,basis??Basis(),draft??Draft(),Guid.NewGuid(),session);

    [Fact]
    public void IntentIsExactNewPhysicalCarNotActiveToggleOrPerson()
    {
        var native=SqlServerPeopleAccess.ConfirmNewCarDraft(Draft());
        Assert.Equal("QA car",native.Model); Assert.Equal("A123BC 77",native.Plate);
        Assert.Equal("note\r\n ",native.Note); Assert.False(native.Selected);
        var command=Make(); var change=Assert.Single(command.Intent.Changes);
        Assert.Equal(SqlCarCreateCommand.FixtureKind,command.Intent.Kind);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Car,1,SqlCarCreateCommand.CreationField),change.Target);
        Assert.Null(change.Expected.Value);
        Assert.Equal(SqlCarCreateCommand.CarIdentity(native),change.Desired.Value);
        Assert.True(SqlCarCreateCommand.HasExactIntentShape(command.Intent));
        Assert.False(SqlPersonCreateCommand.HasExactIntentShape(command.Intent));
        Assert.False(SqlCarActiveCommand.HasExactPersonIntentShape(command.Intent));
        var scope=Assert.Single(command.PrepareScope(command.Intent).Requests);
        Assert.Equal(new SqlWriteScopeKey(SqlWriteEntity.Car,1,SqlWriteScopeRole.CatalogKey,SqlCarCreateCommand.CreationField),scope.Key);
        Assert.Equal(SqlWriteLockMode.Exclusive,scope.Mode);
        Assert.False(SqlCarCreateCommand.HasExactIntentShape(new(Guid.NewGuid(),session,command.Kind,
            [change with {Target=new(SqlWriteEntity.Person,1,SqlCarCreateCommand.CreationField)}],protocolEpoch:floor.ProtocolEpoch)));
        Assert.False(SqlCarCreateCommand.HasExactIntentShape(new(Guid.NewGuid(),session,command.Kind,
            [change with {Target=new(SqlWriteEntity.Car,1,"active")}],protocolEpoch:floor.ProtocolEpoch)));
        Assert.False(SqlCarCreateCommand.HasExactIntentShape(new(Guid.NewGuid(),session,command.Kind,[change],
            [new(new(SqlWriteEntity.Car,99,"active"),SqlWriteValue.From(false))],protocolEpoch:floor.ProtocolEpoch)));
    }

    [Fact]
    public void NativePlateRulesRejectActiveInactiveAndStaleDuplicatesButAllowUnnumberedCar()
    {
        var native=SqlServerPeopleAccess.ConfirmNewCarDraft(Draft());
        Assert.Throws<SqlWriteDependencyException>(()=>Make(basis:Basis() with {CarCreateReady=false}));
        Assert.Throws<ArgumentException>(()=>Make(Draft() with {Id=12}));
        Assert.Throws<ArgumentException>(()=>Make(Draft() with {Active=false}));
        Assert.Throws<ArgumentException>(()=>Make(Draft() with {SortOrder=1}));
        Assert.Throws<ArgumentException>(()=>Make(Draft() with {Plate=" ",Model=" "}));
        Assert.Throws<ArgumentException>(()=>Make(Draft() with {Note=new string('x',SqlServerPeopleAccess.MaxPersonCreateNote+1)}));
        const string cyrillicPlate="\u0410123\u0412\u042177";
        foreach(var active in new[]{true,false})
            Assert.Throws<SqlWriteDependencyException>(()=>Make(basis:Basis() with {
                Cars=[Draft() with {Id=12,Plate=cyrillicPlate,Active=active}]}));
        var before=new Dictionary<long,string>{{12,"X99"}};
        SqlServerPeopleAccess.RequireUniqueNewCar(before,native);
        var after=new Dictionary<long,string>(before){{55,native.Plate}};
        SqlServerPeopleAccess.RequireUniqueNewCar(after,native,55,before);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerPeopleAccess.RequireUniqueNewCar(new Dictionary<long,string>{{12,cyrillicPlate}},native));
        after[12]="peer changed";
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerPeopleAccess.RequireUniqueNewCar(after,native,55,before));
        var blank=SqlServerPeopleAccess.ConfirmNewCarDraft(Draft() with {Plate=" ",Model="unnumbered"});
        var unnumbered=new Dictionary<long,string>{{12,""}};
        SqlServerPeopleAccess.RequireUniqueNewCar(unnumbered,blank);
        SqlServerPeopleAccess.RequireUniqueNewCar(new Dictionary<long,string>(unnumbered){{55,""}},blank,55,unnumbered);
    }

    [Fact]
    public void ExistingNativePeersIncludingActivityAndCreatedAtAreNotChanged()
    {
        var original=Draft() with {Id=12,Plate="X-99",Active=false,Selected=false};
        var made=SqlServerPeopleAccess.ConfirmNewCarDraft(Draft()) with {Id=55};
        var now=new DateTime(2026,12,30,1,2,3,DateTimeKind.Utc);
        var before=new SqlServerPeopleAccess.CarCreationKeys(new(){{12,original.Plate}},new(){{12,new(original,now)}});
        var after=new SqlServerPeopleAccess.CarCreationKeys(new(){{12,original.Plate},{55,made.Plate}},
            new(){{12,new(original,now)},{55,new(made,now.AddSeconds(1))}});
        SqlServerPeopleAccess.RequireCarCreationPeers(before,after,55);
        after.Peers[12]=new(original with {Active=true},now);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerPeopleAccess.RequireCarCreationPeers(before,after,55));
        after.Peers[12]=new(original,now.AddSeconds(1));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerPeopleAccess.RequireCarCreationPeers(before,after,55));
    }

    [Fact]
    public void OwnGeneratedIdentityAndExactNativeReadback()
    {
        var command=Make(); var native=SqlServerPeopleAccess.ConfirmNewCarDraft(Draft()) with {Id=55};
        var bytes=SqlWriteGeneratedIds.Encode(command.Intent,nonce,[55L]);
        Assert.Equal(55L,command.DecodeConfirmedId(bytes,bytes));
        Assert.Equal(55L,command.DecodeConfirmedId(bytes,null));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(null,bytes));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(bytes,SqlWriteGeneratedIds.Encode(command.Intent,nonce,[56L])));
        Assert.Throws<InvalidDataException>(()=>command.DecodeConfirmedId(SqlWriteGeneratedIds.Encode(command.Intent,Guid.NewGuid().ToString("N"),[55L]),null));
        var after=Basis() with {Cars=[native]};
        Assert.True(command.Matches(after,55));
        Assert.False(command.Matches(after,56));
        Assert.False(command.Matches(after with {Cars=[native with {Active=false}]},55));
        Assert.False(command.Matches(after with {Cars=[native,native with {Id=56}]},55));
        Assert.False(command.Matches(after with {Cursor=new(Guid.NewGuid(),13,9,47)},55));
        var noPlate=SqlServerPeopleAccess.ConfirmNewCarDraft(Draft() with {Plate=""}) with {Id=55};
        var blankCommand=Make(Draft() with {Plate=""});
        Assert.True(blankCommand.Matches(Basis() with {Cars=[noPlate,noPlate with {Id=56}]},55));
    }

    [Theory]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\"}],\"cars\":[{\"id\":44,\"model\":\"C\",\"plate\":\"D\"}]}",44)]
    [InlineData("list","{\"People\":[{\"Id\":13,\"Fio\":\"A\",\"Post\":\"B\"}],\"Cars\":[{\"Id\":45,\"Model\":\"C\",\"Plate\":\"D\"}]}",45)]
    public void HistoricalCarIDsAreNotEmployeeIDs(string kind,string data,long id)=>
        Assert.Equal(id,Assert.Single(SqlServerPeopleAccess.CarHistoryReferences(kind,data)));

    [Fact]
    public void OrdersHavePersonNotCarReferences()
    {
        Assert.Empty(SqlServerPeopleAccess.CarHistoryReferences("order","{\"PersonId\":21}"));
        Assert.Equal(21L,Assert.Single(SqlServerPeopleAccess.PersonHistoryReferences("order","{\"PersonId\":21}")));
    }

    [Theory]
    [InlineData("{\"person_id\":21,\"people\":[],\"cars\":[],\"intro\":\"\",\"requisites\":\"\",\"files\":[]}")]
    [InlineData("{\"cars\":[],\"people\":[],\"person_id\":21}")]
    [InlineData("{\"person_id\":21,\"people\":[]}")]
    [InlineData("{\"person_id\":21,\"cars\":[]}")]
    public void ReviewedHistoricalOrderEmptyGroupsKeepExactPersonAndNoCarReference(string payload)
    {
        Assert.Equal(21L,Assert.Single(SqlServerPeopleAccess.PersonHistoryReferences("order",payload)));
        Assert.Empty(SqlServerPeopleAccess.CarHistoryReferences("order",payload));
    }

    [Theory]
    [InlineData("{\"person_id\":21,\"people\":[{\"id\":44}]}")]
    [InlineData("{\"person_id\":21,\"cars\":[{\"id\":45}]}")]
    [InlineData("{\"person_id\":21,\"people\":[],\"people\":[]}")]
    [InlineData("{\"person_id\":21,\"cars\":[],\"CARS\":[]}")]
    [InlineData("{\"person_id\":21,\"People\":[]}")]
    [InlineData("{\"PersonId\":21,\"people\":[],\"cars\":[]}")]
    [InlineData("{\"PERSON_ID\":21,\"people\":[]}")]
    [InlineData("{\"person_id\":21,\"PersonId\":21,\"cars\":[]}")]
    [InlineData("{\"person_id\":\"21\",\"people\":[]}")]
    [InlineData("{\"person_id\":21.5,\"people\":[]}")]
    [InlineData("{\"person_id\":21,\"people\":null}")]
    [InlineData("{\"person_id\":21,\"cars\":{}}")]
    [InlineData("{\"person_id\":21,\"cars\":[]")]
    public void EmptyGroupExceptionNeverInterpretsAmbiguousOrUnknownReferenceAsAbsent(string payload)
    {
        foreach(var person in new[]{true,false})
        {
            var ex=Record.Exception(()=>person?SqlServerPeopleAccess.PersonHistoryReferences("order",payload):
                SqlServerPeopleAccess.CarHistoryReferences("order",payload));
            Assert.True(ex is SqlWriteDependencyException or InvalidDataException or JsonException);
        }
    }

    [Theory]
    [InlineData("order","{\"PersonId\":22,\"CarId\":45}")]
    [InlineData("order","{\"PersonId\":22,\"cars\":[]}")]
    [InlineData("order","{\"PersonId\":22,\"person_id\":23}")]
    [InlineData("list","{}")] [InlineData("unexpected","{\"PersonId\":22}")]
    public void AmbiguousOrUnreviewedReferenceCannotProveAbsence(string kind,string data)
    {
        var ex=Record.Exception(()=>SqlServerPeopleAccess.CarHistoryReferences(kind,data));
        Assert.True(ex is SqlWriteDependencyException or InvalidDataException or JsonException);
    }

    [Fact]
    public void CarAddReusesOriginalDialogAndNativeInsertWithOneTerminalReceipt()
    {
        var app=AppResourceSource.AppDirectory(); var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var src=File.ReadAllText(Path.Combine(db,"SqlCarCreateCommand.cs"));
        var apply=src.Split("internal SqlWriteReceipt ApplyAndRecord(")[1].Split("internal long DecodeConfirmedId")[0];
        var keys=apply.IndexOf("LockCarCreateKeys(conn,tx)",StringComparison.Ordinal);
        var history=apply.IndexOf("LockCarCreateHistory(conn,tx)",StringComparison.Ordinal);
        var insert=apply.IndexOf("InsertCarCore(conn,tx,desired)",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        var terminal=apply.LastIndexOf("LockCarCreateHistory(conn,tx)",StringComparison.Ordinal);
        Assert.True(keys>=0 && history>keys && insert>history && journal>insert && terminal>journal);
        Assert.Contains("history.Referenced.Contains(id)",apply);
        Assert.Contains("terminal.Digest!=history.Digest",apply);
        Assert.Contains("RequireCarCreationPeers(before,terminalKeys,id)",apply);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload",src);
        Assert.DoesNotContain("Bump(",src); Assert.DoesNotContain("AppLock(",src); Assert.DoesNotContain(".Commit(",src);
        var legacy=File.ReadAllText(Path.Combine(db,"SqlServerPeopleAccess.cs"));
        Assert.Contains("id = InsertCarCore(conn, tx, row);",legacy);
        Assert.Contains("row = NormalizeCar(row);",legacy);
        var ui=File.ReadAllText(Path.Combine(app,"PeopleWindow.Scoped.cs"));
        Assert.Contains("CarAddButton.IsEnabled = CanCreateScopedCar()",ui);
        Assert.Contains("!IsAccess && ScopedAdmissionCurrent && _scopedBasis is { CarCreateReady: true }",ui);
        Assert.Contains("SubmitScopedDirectoryAsync(new(null,basis.Cursor,CarCreation:command),basis)",ui);
        Assert.Contains("ReconcileOwnedSchema32(",ui);
        Assert.Contains("if (pending.IsCreation)",ui);
        var click=File.ReadAllText(Path.Combine(app,"PeopleWindow.xaml.cs"));
        Assert.Contains("if (IsScoped) { await CreateScopedCarAsync(); return; }",click);
        Assert.Contains("PromptNewCar()",click);
        var gate=File.ReadAllText(Path.Combine(db,"SqlCarActiveCommand.cs"));
        Assert.Contains("SqlWriteProtocolAdmission.IsFixture32Kind(carKind)",gate);
        Assert.Contains("SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(carKind) && kinds.Contains(carKind)",gate);
    }
}

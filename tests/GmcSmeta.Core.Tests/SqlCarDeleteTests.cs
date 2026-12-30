using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlCarDeleteTests
{
    private readonly string nonce=Guid.NewGuid().ToString("N");
    private readonly Guid session=Guid.NewGuid();
    private readonly SqlWriteFeedCursor floor=new(Guid.NewGuid(),13,9,47);
    private static readonly DateTime Created=new(2026,1,1,1,2,3);
    private static PeopleCar Car(long id,bool active=true)=>new(id,$"QA {id}",$"QA{id}","note",active,2);
    private static PeoplePerson Person(long id)=>new(id,$"Person {id}","post","","note","gen","post gen",true,1);
    private static SqlServerPeopleAccess.DirectoryHistoryProof History(params long[] referenced)=>new("history fingerprint",referenced.ToHashSet());
    private SqlCarActiveCommand.Snapshot Basis()=>new(floor,[Person(1)],[Car(1),Car(2,false)],
        PersonDeletion:new(new Dictionary<long,DateTime>(),History(1)),CarDeletion:new(new Dictionary<long,DateTime>{{1,Created}},History(2)));
    private SqlCarDeleteCommand Make(long id=1,SqlCarActiveCommand.Snapshot? basis=null)=>new(nonce,basis??Basis(),id,Guid.NewGuid(),session);

    [Fact]
    public void SingleUnreferencedCarIsIndependentOfNumericallyIdenticalPersonAndUsesExactNonGeneratedAbsence()
    {
        var cmd=Make();var intent=cmd.Intent;var change=Assert.Single(intent.Changes);
        Assert.False(cmd.IsPerson);Assert.Equal(1,cmd.TargetId);Assert.Equal(SqlCarDeleteCommand.FixtureKind,intent.Kind);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Car,1,SqlCarDeleteCommand.DeleteField),change.Target);
        Assert.Equal(SqlCarDeleteCommand.NativeIdentity(Car(1),Created),change.Expected.Value);Assert.Null(change.Desired.Value);
        Assert.True(SqlCarDeleteCommand.HasExactIntentShape(intent));Assert.False(SqlPersonDeleteCommand.HasExactIntentShape(intent));
        Assert.False(SqlDirectoryReorderCommand.HasExactIntentShape(intent));Assert.False(SqlCarCreateCommand.HasExactIntentShape(intent));
        var scope=cmd.PrepareScope(intent).Requests;Assert.Equal(2,scope.Count);
        Assert.Contains(scope,s=>s.Key==new SqlWriteScopeKey(SqlWriteEntity.Car,1,SqlWriteScopeRole.Identity)&&s.Mode==SqlWriteLockMode.Exclusive);
        Assert.Contains(scope,s=>s.Key==SqlWriteScopeKey.ForField(new(SqlWriteEntity.Car,1,SqlCarActiveCommand.ActiveField))&&s.Mode==SqlWriteLockMode.Exclusive);
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]);
        Assert.Null(receipt.GeneratedIdentity);Assert.Equal(receipt.Changes,SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),intent).Changes);
        Assert.Throws<InvalidOperationException>(()=>cmd.Apply(null!,null!,intent)); // cannot enter unjournaled generic Apply
        Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(cmd.Kind));
        Assert.DoesNotContain(cmd.Kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(cmd.Kind,SqlWriteProtocolAdmission.Fixture32Kinds);
    }

    [Fact]
    public void ExactCarAdapterRegistrationIsIndependentNonGeneratedAndRejectsForgedPreparedIdentity()
    {
        var cmd=Make();var intent=cmd.Intent;var c=intent.Changes.Single();intent.RequireDurableTargets();
        var prepared=SqlWriteExecutor.Prepare(intent,cmd);
        Assert.True(SqlDirectoryDeleteCommand.OwnsIntent(cmd,intent,nonce));Assert.Equal(nonce,prepared.FixtureNonce);
        Assert.Equal(nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(cmd.Kind,cmd));
        var other=Make();Assert.False(SqlDirectoryDeleteCommand.OwnsIntent(other,intent,nonce));Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.Prepare(intent,other));
        var forgedOther=new SqlWritePreparedCommand(intent,other,prepared.DomainScope,prepared.ExecutionScope,nonce);
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.ExecutePrepared("never open SQL",forgedOther));
        var forgedNonce=new SqlWritePreparedCommand(intent,cmd,prepared.DomainScope,prepared.ExecutionScope,Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(()=>SqlWriteExecutor.ExecutePrepared("never open SQL",forgedNonce));
        var personBasis=Basis() with {PersonDeletion=new(new Dictionary<long,DateTime>{{1,Created}},History(2))};
        var person=new SqlPersonDeleteCommand(nonce,personBasis,1,Guid.NewGuid(),session);
        Assert.False(SqlDirectoryDeleteCommand.OwnsIntent(person,intent,nonce));Assert.Equal("adapter",Assert.Throws<ArgumentException>(()=>SqlWriteExecutor.Prepare(intent,person)).ParamName);
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlWriteIntent(Guid.NewGuid(),session,cmd.Kind,[c with {Desired=SqlWriteValue.From(false)}],protocolEpoch:floor.ProtocolEpoch).RequireDurableTargets());
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlWriteIntent(Guid.NewGuid(),session,cmd.Kind,[c with {Target=new(SqlWriteEntity.Person,1,SqlCarDeleteCommand.DeleteField)}],protocolEpoch:floor.ProtocolEpoch).RequireDurableTargets());
        using var entry=new SqlCommand();SqlWriteProtocolAdmission.AppendEnter(entry,intent,schema32FixtureNonce:nonce);
        Assert.Equal(cmd.Kind,entry.Parameters["@kind"].Value);Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind)",entry.CommandText);
        Assert.DoesNotContain(SqlWriteGeneratedIds.RequireStandardGeneratedIdentitySlotSql,entry.CommandText);
        using var fence=new SqlCommand();SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(fence,intent.Kind);
        Assert.Equal(cmd.Kind,fence.Parameters["@catalogFenceKind"].Value);Assert.Contains(SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate,fence.CommandText);
        Assert.Contains("protocol_version=2 AND enabled=1",fence.CommandText);Assert.False(fence.Parameters.Contains("@generatedFenceKind"));
    }

    [Fact]
    public void OptionalCarReadinessCannotBeInheritedFromPersonOrCreateKindAndDoesNotChangeDefaults()
    {
        var kind=SqlCarDeleteCommand.FixtureKind;var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(c=>c.Kind==kind);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind.ToUpperInvariant()));
        Assert.False(capability.RequiresGeneratedIdentity);Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        Assert.Equal("MISSING",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,0,true,false,personDeleteShape:true,directoryCreateShape:true).Status);
        Assert.Equal("ADAPTER_DISABLED",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,2,true,false,carDeleteShape:true).Reason);
        Assert.Equal("CAR_DELETE_NATIVE_SHAPE_OR_RIGHTS_NOT_VERIFIED",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,false,personDeleteShape:true,directoryCreateShape:true).Reason);
        Assert.Equal("INCOMPATIBLE",SqlRuntimeOptionalAdapterStatus.Classify(capability,false,1,true,false,carDeleteShape:true).Status);
        Assert.Equal("READY",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,false,carDeleteShape:true).Status);
        using var legacy=new SqlCommand();using var guidRuntime=new SqlCommand();var proof=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(legacy,false);var guidProof=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(guidRuntime,true);
        const string parameter="@manifestCarDeleteKind";Assert.Equal(kind,legacy.Parameters[parameter].Value);Assert.Equal(kind,guidRuntime.Parameters[parameter].Value);
        Assert.Contains("DATALENGTH("+parameter+")",proof);Assert.Contains("DATALENGTH("+parameter+")",guidProof);
        Assert.Contains(" + CASE WHEN flags.k56=1 THEN 1 ELSE 0 END",proof);Assert.Contains(" + CASE WHEN flags.k59=1 THEN 1 ELSE 0 END",guidProof);
        Assert.Contains(" + CASE WHEN flags.k53=1 THEN 1 ELSE 0 END",proof);Assert.Contains(" + CASE WHEN flags.k34=1 AND flags.k47=1 AND flags.k54=1 THEN 1 ELSE 0 END",proof);
        Assert.Contains(" + CASE WHEN flags.k55=1 AND flags.k45=1 AND flags.k41=1 AND flags.k40=1 AND flags.k39=1 THEN 1 ELSE 0 END",proof);
    }

    [Fact]
    public void ExplicitCarActivationAndReadOnlyInspectionDoNotChangeOfficeOrDefaultInstaller()
    {
        var app=AppResourceSource.AppDirectory();var db=Path.Combine(app,"..","GmcSmeta.Core","Db");var tools=Path.Combine(app,"..","..","tools","runtime-setup","GmcSmeta.RuntimeSetup");
        var internals=File.ReadAllText(Path.Combine(db,"SqlRuntimeObjectCreateUpgrade.cs"));var activation=internals[internals.IndexOf("internal static bool EnableCarDelete",StringComparison.Ordinal)..internals.IndexOf("internal static bool EnableCompanyDelete",StringComparison.Ordinal)];
        Assert.Contains("SqlCarDeleteCommand.FixtureKind",activation);Assert.Contains("SqlServerPeopleAccess.ReviewedCarDeleteShape",activation);
        Assert.DoesNotContain("EnablePersonDelete",activation);Assert.DoesNotContain("EnableCarCreate",activation);Assert.DoesNotContain("GRANT",activation);Assert.DoesNotContain("HasExactGeneratedIdentitySlot",activation);
        Assert.DoesNotContain("EnableCarDelete",File.ReadAllText(Path.Combine(db,"SqlRuntimeInstaller.cs")));Assert.DoesNotContain("EnableCarDelete",File.ReadAllText(Path.Combine(tools,"RuntimeOfficeProtocolApply.cs")));
        var setup=File.ReadAllText(Path.Combine(tools,"Program.cs"));Assert.Contains("--enable-car-delete",setup);Assert.Contains("Inspect --car-delete-status; do not retry an uncertain activation.",setup);
        var status=setup[setup.IndexOf("if (optionalStatus || supplierDirectoryStatus || directoryCreateStatus || directoryReorderStatus || personDeleteStatus || carDeleteStatus)",StringComparison.Ordinal)..setup.IndexOf("using var conn = new SqlConnection(target.ConnectionString)",StringComparison.Ordinal)];
        Assert.Contains("entry.Kind==SqlCarDeleteCommand.FixtureKind",status);Assert.Contains("SqlRuntimeOptionalAdapterStatus.Read",status);Assert.DoesNotContain("Backup(",status);Assert.DoesNotContain("EnableKind",status);
        var preparation=File.ReadAllText(Path.Combine(db,"SqlWritePreparation.cs"));Assert.Contains("or SqlCarDeleteCommand.FixtureKind)",preparation);Assert.Contains("SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(command, intent.Kind)",preparation);
    }

    [Fact]
    public void DisabledMissingLinkedContradictoryOrStaleCarCannotBecomeDeletion()
    {
        Assert.Throws<SqlWriteDependencyException>(()=>Make(1,Basis() with {CarDeletion=null}));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(2));Assert.Throws<SqlWriteDependencyException>(()=>Make(99));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(1,Basis() with {Cars=[Car(2,false)]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Make(1,Basis() with {CarDeletion=new(new Dictionary<long,DateTime>{{1,Created}},History(1))}));
        var cmd=Make();cmd.RequireUnreferenced(History(2,99));Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireUnreferenced(History(1,2)));
        cmd.RequireNativeOriginal(Car(1),Created);
        foreach(var changed in new[]{Car(1,false),Car(1) with {SortOrder=3},Car(1) with {Note="peer changed"},Car(1) with {Model="peer model"},Car(1) with {Plate="peer plate"},Car(99)})
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireNativeOriginal(changed,Created));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireNativeOriginal(Car(1),Created.AddTicks(1)));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireNativeOriginal(Person(1),Created));
        Make(1,Basis() with {Cars=[Car(1,false),Car(2,false)]}).RequireNativeOriginal(Car(1,false),Created);
    }

    [Fact]
    public void CarIntentCannotBecomeBulkPersonActiveRankOrFabricatedOriginal()
    {
        var cmd=Make();var c=cmd.Intent.Changes.Single();
        SqlWriteIntent Test(SqlWriteChange change)=>new(Guid.NewGuid(),session,cmd.Kind,[change],protocolEpoch:floor.ProtocolEpoch);
        Assert.False(SqlCarDeleteCommand.HasExactIntentShape(Test(c with {Target=new(SqlWriteEntity.Person,1,SqlCarDeleteCommand.DeleteField)})));
        Assert.False(SqlCarDeleteCommand.HasExactIntentShape(Test(c with {Target=new(SqlWriteEntity.Car,1,SqlPersonDeleteCommand.DeleteField)})));
        Assert.False(SqlCarDeleteCommand.HasExactIntentShape(Test(c with {Target=new(SqlWriteEntity.Car,1,"active")})));
        Assert.False(SqlCarDeleteCommand.HasExactIntentShape(Test(c with {Expected=SqlWriteValue.From("wrong")})));
        Assert.False(SqlCarDeleteCommand.HasExactIntentShape(Test(c with {Expected=SqlWriteValue.From(new string('a',64))})));
        Assert.False(SqlCarDeleteCommand.HasExactIntentShape(Test(c with {Desired=SqlWriteValue.From(false)})));
        Assert.False(SqlCarDeleteCommand.HasExactIntentShape(new(Guid.NewGuid(),session,cmd.Kind,[c,c with {Target=new(SqlWriteEntity.Car,2,SqlCarDeleteCommand.DeleteField)}],protocolEpoch:floor.ProtocolEpoch)));
        Assert.False(SqlCarDeleteCommand.HasExactIntentShape(new(Guid.NewGuid(),session,cmd.Kind,[c],[new(new(SqlWriteEntity.Car,2,"active"),SqlWriteValue.From(true))],protocolEpoch:floor.ProtocolEpoch)));
        Assert.False(SqlCarDeleteCommand.HasExactIntentShape(new(Guid.NewGuid(),session,cmd.Kind,[c],atomicGroupId:Guid.NewGuid(),protocolEpoch:floor.ProtocolEpoch)));
    }

    [Theory]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\",\"birth\":\"\"}],\"cars\":[{\"id\":44,\"model\":\"C\",\"plate\":\"D\"}],\"intro\":\"\",\"requisites\":\"\"}",44)]
    [InlineData("list","{\"People\":[{\"Id\":13,\"Fio\":\"A\",\"Post\":\"B\",\"Birth\":\"\"}],\"Cars\":[{\"Id\":43,\"Model\":\"X\",\"Plate\":\"Y\"}],\"Intro\":\"\",\"Requisites\":\"\",\"CompanyId\":null,\"Company\":\"\",\"Signer\":\"\",\"OperationId\":\"10303be6-bc60-4fd4-81f2-5b63a407807f\"}",43)]
    public void ExactHistoricalListRetainsEveryCarReference(string kind,string data,long id)=>Assert.Equal(id,Assert.Single(SqlServerPeopleAccess.CarDeleteHistoryReferences(kind,data)));

    [Fact]
    public void ExactOrdersReferOnlyToEmployeeAndDoNotConfuseSameIntegerCarId()
    {
        const string legacy="{\"person_id\":21,\"person\":\"QA\",\"people\":[],\"cars\":[],\"files\":[],\"intro\":\"\",\"requisites\":\"\"}";
        const string current="{\"PersonId\":22,\"Person\":\"QA\",\"Files\":[],\"Number\":\"N\",\"OperationId\":\"10303be6-bc60-4fd4-81f2-5b63a407807f\",\"AgreementId\":18,\"DocumentId\":40,\"ContractReference\":\"R\"}";
        Assert.Empty(SqlServerPeopleAccess.CarDeleteHistoryReferences("order",legacy));Assert.Empty(SqlServerPeopleAccess.CarDeleteHistoryReferences("order",current));
        Assert.Equal(21,Assert.Single(SqlServerPeopleAccess.PersonDeleteHistoryReferences("order",legacy)));Assert.Equal(22,Assert.Single(SqlServerPeopleAccess.PersonDeleteHistoryReferences("order",current)));
    }

    [Theory]
    [InlineData("order","{\"person_id\":21,\"car_id\":1}")]
    [InlineData("order","{\"person_id\":21,\"CarId\":1}")]
    [InlineData("order","{\"person_id\":21,\"cars\":[{\"id\":1}]}")]
    [InlineData("order","{\"person_id\":21,\"cars\":null}")]
    [InlineData("order","{\"person_id\":21,\"vehicle_id\":1}")]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\"}],\"cars\":[{\"id\":1,\"Id\":44,\"model\":\"C\",\"plate\":\"D\"}]}")]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\"}],\"cars\":[{\"model\":\"C\",\"plate\":\"D\"}]}")]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\",\"car_id\":1}],\"cars\":[]}")]
    [InlineData("list","{\"people\":[{\"id\":12,\"fio\":\"A\",\"post\":\"B\"}],\"cars\":[],\"unknown_cars\":[{\"id\":1}]}")]
    [InlineData("unknown","{\"car_id\":1}")]
    public void UnknownOrAmbiguousHistoricalCarReferenceNeverBecomesAbsence(string kind,string data)
    {
        var ex=Record.Exception(()=>SqlServerPeopleAccess.CarDeleteHistoryReferences(kind,data));
        Assert.True(ex is SqlWriteDependencyException or InvalidDataException or JsonException);
    }

    [Fact]
    public void ConfirmedCarReadbackRequiresSameGenerationAndCarAbsenceNotPersonAbsence()
    {
        var cmd=Make();var after=Basis() with {Cars=[Car(2,false)],CarDeletion=null};
        Assert.True(cmd.Matches(after,History(2)));Assert.False(cmd.Matches(Basis(),History(2)));Assert.False(cmd.Matches(after,History(1,2)));
        Assert.False(cmd.Matches(after with {Cursor=new(Guid.NewGuid(),13,9,47)},History(2)));
    }

    [Fact]
    public void CarUsesSameExactNativeWriterAndOptionalProofNotLegacyFallbackOrMassDeletion()
    {
        var app=AppResourceSource.AppDirectory();var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var native=File.ReadAllText(Path.Combine(db,"SqlServerPeopleAccess.PersonDelete.cs"));var shared=File.ReadAllText(Path.Combine(db,"SqlPersonDeleteCommand.cs"));
        Assert.Contains("ReviewedCarDirectoryShape(conn,tx,\"DELETE\",generated:false)&&ReviewedDirectoryDeletionReferences(conn,tx,person:false)",native);
        Assert.Contains("ReviewedCarDirectoryShape(conn,tx,\"SELECT\",generated:false)&&ReviewedDirectoryDeletionReferences(conn,tx,person:false)",native);
        Assert.Contains("N'car_id',N'carid',N'cars_id',N'carsid',N'vehicle_id',N'vehicleid'",native);
        var shape=File.ReadAllText(Path.Combine(db,"SqlServerPeopleAccess.CarCreate.cs"));Assert.Contains("NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE parent_object_id=@c OR referenced_object_id=@c)",shape);
        Assert.Contains("SqlCarDeleteCommand : SqlDirectoryDeleteCommand",shared);Assert.Contains("SqlPersonDeleteCommand : SqlDirectoryDeleteCommand",shared);
        Assert.Contains("snapshot.DeletionHistory?.For(IsPerson)",shared);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(shared,"SqlWriteReceiptStore.Record\\(conn,tx,intent,receipt\\)").Cast<System.Text.RegularExpressions.Match>());
        var snapshot=File.ReadAllText(Path.Combine(db,"SqlCarActiveCommand.cs"));Assert.Contains("if(!historyAttempted){historyAttempted=true;deleteHistory=SqlServerPeopleAccess.ReadDirectoryDeleteHistory",snapshot);
        var view=File.ReadAllText(Path.Combine(app,"PeopleWindow.Scoped.cs"));Assert.Contains("CarDeleteButton.IsEnabled=CanDeleteScopedDirectory(false)",view);
        Assert.Contains("entries.Length!=1||!CanDeleteScopedDirectory(person)",view);Assert.Contains("(person?basis.PersonDeletion:basis.CarDeletion)",view);
    }

    [Fact]
    public void DirectoryContextMenuSharesSingleDeleteAdmissionAndCapturedToolbarRoute()
    {
        var app = AppResourceSource.AppDirectory();
        var window = File.ReadAllText(Path.Combine(app, "PeopleWindow.xaml.cs")).ReplaceLineEndings("\n");
        var menu = window[window.IndexOf("private void OpenEntryMenu(", StringComparison.Ordinal)..
            window.IndexOf("private async void ChangeActive(", StringComparison.Ordinal)];
        var target = menu.IndexOf("ContextMenuTarget.SelectRow<PeoplePerson>(grid, e)", StringComparison.Ordinal);
        var entries = menu.IndexOf("var entries = SelectedEntries(person);", StringComparison.Ordinal);
        var active = menu.IndexOf("var canChangeActive = !IsScoped || CanChangeScopedActive(person);", StringComparison.Ordinal);
        var deletion = menu.IndexOf("var canDelete = !IsScoped || CanDeleteScopedDirectory(person);", StringComparison.Ordinal);
        var activeMenu = menu.IndexOf("if (canChangeActive)", StringComparison.Ordinal);
        var deletionMenu = menu.IndexOf("if (canDelete)", StringComparison.Ordinal);
        Assert.True(target >= 0 && entries > target && active > entries && deletion > active &&
            activeMenu > deletion && deletionMenu > activeMenu);
        Assert.Contains("ContextMenuTarget.SelectRow<PeopleCar>(grid, e)", menu);
        Assert.Contains("if (!canChangeActive && !canDelete) return;", menu);
        Assert.Contains("if (!_operationBusy && IsMenuSnapshot(person, entries, revision)) action();", menu);
        Assert.Contains("var revision = _revision;", menu);
        Assert.Contains("if (menu.Items.Count > 0) menu.Items.Add(new Separator());", menu[deletionMenu..]);
        Assert.Contains("Add(\"Удалить из базы…\", \"Trash\", () => DeleteEntries(person, entries, revision), danger: true);",
            menu[deletionMenu..]);
        Assert.DoesNotContain("DeleteEntries(person, entries, revision)", menu[..deletionMenu]);
        Assert.DoesNotContain("SqlDirectoryDeleteCommand", menu);
        Assert.DoesNotContain("DeleteOrDeactivateBatch", menu);

        var delete = window[window.IndexOf("private void PersonDelete_Click(", StringComparison.Ordinal)..
            window.IndexOf("private async void Move(", StringComparison.Ordinal)];
        Assert.Contains("DeleteEntries(true, SelectedEntries(true), _revision);", delete);
        Assert.Contains("DeleteEntries(false, SelectedEntries(false), _revision);", delete);
        Assert.Contains("if(IsScoped) { await DeleteScopedDirectoryAsync(person,entries,revision); return; }", delete);
        Assert.True(delete.IndexOf("DeleteScopedDirectoryAsync", StringComparison.Ordinal) <
            delete.IndexOf("DeleteOrDeactivateBatch", StringComparison.Ordinal));

        var scoped = File.ReadAllText(Path.Combine(app, "PeopleWindow.Scoped.cs")).ReplaceLineEndings("\n");
        var predicate = scoped[scoped.IndexOf("private bool CanDeleteScopedDirectory(", StringComparison.Ordinal)..
            scoped.IndexOf("private Task DeleteScopedDirectoryAsync(", StringComparison.Ordinal)];
        Assert.Contains("!IsAccess&&ScopedAdmissionCurrent&&_scopedBasis", predicate);
        Assert.Contains("ReferenceEquals(_scopedPeopleSource,_people)&&ReferenceEquals(_scopedCarsSource,_cars)", predicate);
        Assert.Contains("_pendingCarActive is null&&!_loading&&!_operationBusy&&!_inlinePending", predicate);
        Assert.Contains("(person?basis.PersonDeletion:basis.CarDeletion) is { } deletion", predicate);
        Assert.Contains("SelectedItems.Count==1", predicate);
        Assert.Contains("deletion.Eligible.ContainsKey(id)", predicate);
        Assert.Contains("PersonDeleteButton.IsEnabled=CanDeleteScopedDirectory(true);", scoped);
        Assert.Contains("CarDeleteButton.IsEnabled=CanDeleteScopedDirectory(false);", scoped);
        var submit = scoped[scoped.IndexOf("private Task DeleteScopedDirectoryAsync(", StringComparison.Ordinal)..
            scoped.IndexOf("private async Task ReloadScopedDirectoryAsync(", StringComparison.Ordinal)];
        Assert.Contains("entries.Length!=1||!CanDeleteScopedDirectory(person)||!IsMenuSnapshot(person,entries,revision)", submit);
        Assert.Contains("MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No", submit);
        Assert.Contains("!ReferenceEquals(basis,_scopedBasis)||!ScopedAdmissionCurrent||!IsMenuSnapshot(person,entries,revision)", submit);
        Assert.Contains("!proof.Eligible.ContainsKey(id)", submit);
        Assert.Contains("await SubmitScopedDirectoryAsync(new(null,basis.Cursor,Deletion:command),basis);", submit);
    }
}

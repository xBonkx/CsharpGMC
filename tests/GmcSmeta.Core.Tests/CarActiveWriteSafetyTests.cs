using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CarActiveWriteSafetyTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private static readonly Guid Epoch = Guid.Parse("11111111-1111-4111-8111-111111111111");

    private static SqlWriteFeedCursor Cursor(long version = 10, Guid? epoch = null) =>
        new(epoch ?? Epoch, version, 1, 42);

    private static SqlCarActiveCommand.Snapshot Basis(long version = 10, params PeopleCar[]? cars) =>
        new(Cursor(version), [], cars is { Length: > 0 } ? cars :
        [
            new(1, "A", "A001AA", "", true, 1),
            new(2, "B", "B002BB", "", false, 2),
            new(3, "C", "C003CC", "", true, 3),
        ]);

    private static SqlWriteExecutionResult Confirmed(SqlCarActiveCommand command)
    {
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes
            .Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        return new(SqlWriteExecutionState.ConfirmedApplied, receipt);
    }

    [Fact]
    public void CarEntityAndFixtureKindAreAppendedToTheReviewedRegistry()
    {
        Assert.Equal(13, (int)SqlWriteEntity.Car);
        Assert.Equal(12, (int)SqlWriteEntity.Tag);
        Assert.Equal("fixture32_car_active", SqlCarActiveCommand.FixtureKind);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlCarActiveCommand.FixtureKind));
        Assert.Contains(SqlCarActiveCommand.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        using var command = new Microsoft.Data.SqlClient.SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command);
        var expected = Enumerable.Range(0, (int)command.Parameters["@manifestKindCount"].Value!)
            .Select(i => (string)command.Parameters["@manifestKind" + i].Value!);
        Assert.Contains(SqlCarActiveCommand.FixtureKind, expected);
        Assert.Contains(command.Parameters.Cast<Microsoft.Data.SqlClient.SqlParameter>(),
            p => p.ParameterName == "@manifestLinkedNoteKind");
        Assert.Contains("schema_version", manifest + SqlWriteProtocolAdmission.Fixture32SchemaPredicate);
    }

    [Fact]
    public void CreateBindsExactDisplayedOriginalsAndTypedFieldScopes()
    {
        var basis = Basis(cars: [new(3, "C", "C003CC", "", true, 1), new(1, "A", "A001AA", "", true, 2)]);
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var command = SqlCarActiveCommand.Create(Nonce, basis, [3, 1], false, operation, session);

        Assert.Equal(Nonce, command.FixtureNonce);
        Assert.Equal(operation, command.Intent.OperationId);
        Assert.Equal(session, command.Intent.ClientSessionId);
        Assert.Equal(Epoch, command.Intent.ProtocolEpoch);
        Assert.Equal(SqlCarActiveCommand.FixtureKind, command.Intent.Kind);
        Assert.Equal(command.Intent.Changes.Select(c => c.Target), command.Intent.Expectations.Select(e => e.Target));
        Assert.All(command.Intent.Expectations, e => Assert.Equal(true, e.Expected.Value));
        Assert.Equal([1L, 3L], command.Intent.Changes.Select(c => c.Target.Id));
        Assert.All(command.Intent.Changes, c =>
        {
            Assert.Equal(SqlWriteEntity.Car, c.Target.Entity);
            Assert.Equal("active", c.Target.Field);
            Assert.Equal(true, c.Expected.Value);
            Assert.Equal(false, c.Desired.Value);
        });

        var scope = command.PrepareScope(command.Intent);
        Assert.Equal(2, scope.Requests.Count);
        Assert.All(scope.Requests, r =>
        {
            Assert.Equal(SqlWriteLockMode.Exclusive, r.Mode);
            Assert.Contains("/Car/", r.Key.Resource);
            Assert.Contains("/Field/active", r.Key.Resource);
        });
        Assert.Contains(scope.Requests, r => r.Key.Resource.Contains("00000000000000000001", StringComparison.Ordinal));
        Assert.Contains(scope.Requests, r => r.Key.Resource.Contains("00000000000000000003", StringComparison.Ordinal));
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(Nonce, prepared.FixtureNonce);
    }

    [Fact]
    public void CreateRejectsNoOpMissingDuplicateInvalidAndOversizedTargets()
    {
        var basis = Basis();
        Assert.Throws<ArgumentException>(() =>
            SqlCarActiveCommand.Create(Nonce, basis, [1], true, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlCarActiveCommand.Create(Nonce, basis, [99], false, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() =>
            SqlCarActiveCommand.Create(Nonce, basis, [1, 1], false, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() =>
            SqlCarActiveCommand.Create(Nonce, basis, [0], false, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() =>
            SqlCarActiveCommand.Create(Nonce, basis, [], false, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() =>
            SqlCarActiveCommand.Create(Nonce, basis, Enumerable.Range(1, SqlCarActiveCommand.MaxTargets + 1)
                .Select(i => (long)i).ToArray(), false, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() =>
            SqlCarActiveCommand.Create("bad", basis, [1], false, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlCarActiveCommand.Create(Nonce, null!, [1], false, Guid.NewGuid(), Guid.NewGuid()));

        var partial = new SqlWriteFeedCursor(Epoch, 5, 1, 42, 10, 6, Guid.NewGuid());
        var partialBasis = new SqlCarActiveCommand.Snapshot(partial, [], basis.Cars);
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlCarActiveCommand.Create(Nonce, partialBasis, [1], false, Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void UndoRedoAndReadbackRequireTheExactConfirmedReceiptAndContinuation()
    {
        var basis = Basis();
        var session = Guid.NewGuid();
        var command = SqlCarActiveCommand.Create(Nonce, basis, [1], false, Guid.NewGuid(), session);
        var confirmed = Confirmed(command);

        Assert.True(SqlWriteReceipt.IsConfirmed(session, command.Intent, confirmed));
        Assert.False(SqlWriteReceipt.IsConfirmed(session, command.Intent,
            new(SqlWriteExecutionState.ConfirmedApplied)));
        Assert.False(SqlWriteReceipt.IsConfirmed(Guid.NewGuid(), command.Intent, confirmed));

        var after = Basis(version: 11, cars: [new(1, "A", "A001AA", "", false, 1)]);
        Assert.True(command.AssessReadback(after, confirmed));
        Assert.False(command.AssessReadback(Basis(version: 11), confirmed));
        Assert.False(command.AssessReadback(Basis(version: 11, cars: [new(2, "B", "B002BB", "", false, 2)]), confirmed));
        Assert.False(command.AssessReadback(Basis(version: 9, cars: [new(1, "A", "A001AA", "", false, 1)]), confirmed));
        Assert.False(command.AssessReadback(new SqlCarActiveCommand.Snapshot(
            Cursor(11, Guid.NewGuid()), [], [new PeopleCar(1, "A", "A001AA", "", false, 1)]), confirmed));
        Assert.Throws<InvalidOperationException>(() =>
            command.AssessReadback(after, new(SqlWriteExecutionState.ConfirmedApplied)));

        var inverse = command.CreateInverse(session, confirmed, Guid.NewGuid(), Cursor(11));
        Assert.Equal(session, inverse.Intent.ClientSessionId);
        Assert.Equal(Nonce, inverse.FixtureNonce);
        Assert.NotEqual(command.Intent.OperationId, inverse.Intent.OperationId);
        Assert.Equal(SqlWriteEntity.Car, inverse.Intent.Changes.Single().Target.Entity);
        Assert.Equal(1L, inverse.Intent.Changes.Single().Target.Id);
        Assert.Equal(false, inverse.Intent.Changes.Single().Expected.Value);
        Assert.Equal(true, inverse.Intent.Changes.Single().Desired.Value);

        var inverseConfirmed = Confirmed(inverse);
        Assert.True(inverse.AssessReadback(Basis(version: 12), inverseConfirmed));
        Assert.False(inverse.AssessReadback(after, inverseConfirmed));
        var redo = inverse.CreateInverse(session, inverseConfirmed, Guid.NewGuid(), Cursor(12));
        Assert.Equal(true, redo.Intent.Changes.Single().Expected.Value);
        Assert.Equal(false, redo.Intent.Changes.Single().Desired.Value);
        Assert.Throws<InvalidOperationException>(() =>
            command.CreateInverse(Guid.NewGuid(), confirmed, Guid.NewGuid(), Cursor(11)));
        Assert.Throws<ArgumentException>(() => command.CreateInverse(session, confirmed, Guid.NewGuid(),
            new SqlWriteFeedCursor(Epoch, 5, 1, 42, 10, 6, Guid.NewGuid())));
    }

    [Fact]
    public void EmployeeToggleUsesDistinctOptionalKindAndExactOwnUndoRedoWithoutCarAlias()
    {
        var people = new PeoplePerson[] { new(1,"Employee A","post","birth","note","fio gen","post gen",true,1),
            new(3,"Employee C","post","birth","note","fio gen","post gen",true,2) };
        var basis = Basis() with { People = people, PersonActiveReady = true };
        var session = Guid.NewGuid();
        Assert.Throws<SqlWriteDependencyException>(() => SqlCarActiveCommand.Create(Nonce,
            basis with { PersonActiveReady = false },[1],false,Guid.NewGuid(),session,person:true));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCarActiveCommand.Create(Nonce,basis,[2],false,Guid.NewGuid(),session,person:true));
        Assert.Throws<ArgumentException>(() => SqlCarActiveCommand.Create(Nonce,basis,[1],true,Guid.NewGuid(),session,person:true));
        Assert.Throws<ArgumentException>(() => SqlCarActiveCommand.Create(Nonce,basis,[1,1],false,Guid.NewGuid(),session,person:true));
        var employee = SqlCarActiveCommand.Create(Nonce,basis,[3,1],false,Guid.NewGuid(),session,person:true);
        var car = SqlCarActiveCommand.Create(Nonce,basis,[1],false,Guid.NewGuid(),session);
        Assert.Equal(19,(int)SqlWriteEntity.Person);
        Assert.Equal(13,(int)SqlWriteEntity.Car);
        Assert.Equal("fixture32_person_active",employee.Kind);
        Assert.Equal(SqlCarActiveCommand.PersonFixtureKind,employee.Intent.Kind);
        Assert.True(employee.IsPerson);
        Assert.False(car.IsPerson);
        Assert.Equal([1L,3L],employee.Intent.Changes.Select(c=>c.Target.Id));
        Assert.All(employee.Intent.Changes,c=>
        {
            Assert.Equal(SqlWriteEntity.Person,c.Target.Entity);
            Assert.Equal("active",c.Target.Field);
            Assert.Equal(true,c.Expected.Value);
            Assert.Equal(false,c.Desired.Value);
        });
        var expectations=employee.Intent.Expectations.Where(e=>e.Target.Field==SqlCarActiveCommand.PersonIdentityField).ToArray();
        Assert.Equal(2,expectations.Length);
        Assert.All(expectations,e=>Assert.Equal(SqlCarActiveCommand.PersonIdentity(people.Single(p=>p.Id==e.Target.Id)),e.Expected.Value));
        Assert.Equal(4,employee.PrepareScope(employee.Intent).Requests.Count);
        Assert.False(employee.PrepareScope(employee.Intent).ConflictsWith(car.PrepareScope(car.Intent)));
        Assert.Equal(Nonce,SqlWriteExecutor.Prepare(employee.Intent,employee).FixtureNonce);
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(employee.Kind,car));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(car.Kind,employee));
        var disguised = new SqlWriteIntent(Guid.NewGuid(),session,car.Kind,employee.Intent.Changes,protocolEpoch:Epoch);
        Assert.Throws<SqlWriteDependencyException>(()=>disguised.RequireDurableTargets());

        var direct=Confirmed(employee);
        var decoded=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(direct.Receipt!),employee.Intent);
        Assert.Equal(direct.Receipt!.Changes,decoded.Changes);
        var after=basis with { Cursor=Cursor(11),People=people.Select(p=>p with {Active=false}).ToArray() };
        Assert.True(employee.AssessReadback(after,direct));
        Assert.False(employee.AssessReadback(basis,direct));
        Assert.False(employee.AssessReadback(after with {People=[people[0] with {Active=false}]},direct));
        Assert.False(employee.AssessReadback(after with {People=[people[0] with {Active=false,Fio="changed"},people[1] with {Active=false}]},direct));
        Assert.False(employee.AssessReadback(after with {People=[people[0] with {Active=false,Note="changed"},people[1] with {Active=false}]},direct));
        Assert.True(employee.AssessReadback(after with {PersonActiveReady=false},direct)); // confirmed readback survives disable
        Assert.Throws<InvalidOperationException>(()=>employee.CreateInverse(Guid.NewGuid(),direct,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>employee.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
        var inverse=employee.CreateInverse(session,direct,Guid.NewGuid(),Cursor(11));
        Assert.Equal(employee.Kind,inverse.Kind);
        Assert.Equal(expectations,inverse.Intent.Expectations.Where(e=>e.Target.Field==SqlCarActiveCommand.PersonIdentityField));
        var inverseReceipt=Confirmed(inverse);
        Assert.True(inverse.AssessReadback(basis with {Cursor=Cursor(12)},inverseReceipt));
        var redo=inverse.CreateInverse(session,inverseReceipt,Guid.NewGuid(),Cursor(12));
        Assert.Equal(employee.Intent.Changes,redo.Intent.Changes);
        Assert.Equal(expectations,redo.Intent.Expectations.Where(e=>e.Target.Field==SqlCarActiveCommand.PersonIdentityField));
        Assert.Equal(3,new[]{employee.Intent.OperationId,inverse.Intent.OperationId,redo.Intent.OperationId}.Distinct().Count());
    }

    [Fact]
    public void EmployeeToggleRequiresExplicitReviewedManifestNativeShapeAndRecoveryFence()
    {
        var kind=SqlCarActiveCommand.PersonFixtureKind;
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(c=>c.Kind==kind);
        Assert.Equal("MISSING",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,0,true,false).Status);
        Assert.Equal("INCOMPATIBLE",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,false).Status);
        Assert.Equal("READY",SqlRuntimeOptionalAdapterStatus.Classify(capability,true,1,true,false,personShape:true).Status);
        using var recovery=new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(recovery,kind);
        Assert.Equal(kind,recovery.Parameters["@catalogFenceKind"].Value);
        Assert.Contains("protocol_version=2 AND enabled=1",recovery.CommandText);
        Assert.Contains(SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate,recovery.CommandText);
        var app=AppResourceSource.AppDirectory();
        var core=Path.Combine(Directory.GetParent(app)!.FullName,"GmcSmeta.Core","Db");
        var adapter=File.ReadAllText(Path.Combine(core,"SqlCarActiveCommand.cs"));
        var record=adapter.IndexOf("if (record) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);",StringComparison.Ordinal);
        Assert.True(record>=0 && adapter.IndexOf("if (IsPerson) VerifyPersonRows(conn,tx,after:true)",StringComparison.Ordinal)>record);
        var native=File.ReadAllText(Path.Combine(core,"SqlServerPeopleAccess.Snapshot.cs"));
        Assert.Contains("FROM dbo.people actual WITH (UPDLOCK,HOLDLOCK)",native);
        Assert.Contains("JOIN OPENJSON(@ids)",native);
        Assert.Contains("i.is_primary_key=1 AND i.is_unique=1 AND i.is_disabled=0",native);
    }
    [Fact]
    public void ScopedCarActiveWriterReusesLegacyDmlCountAndPostJournalNativeProof()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlCarActiveCommand.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(root!.FullName, Path.Combine(parts)));

        var adapter = Read("src", "GmcSmeta.Core", "Db", "SqlCarActiveCommand.cs");
        Assert.DoesNotContain("Bump(", adapter);
        Assert.DoesNotContain("AppLock(", adapter);
        Assert.DoesNotContain("BeginTransaction", adapter);
        Assert.DoesNotContain("tx.Commit", adapter);
        Assert.Contains("SqlServerPeopleAccess.ApplyActiveCore(conn, tx, person: IsPerson, values)", adapter);
        var apply = adapter.IndexOf("private SqlWriteReceipt ApplyCore(", StringComparison.Ordinal);
        var applyBody = adapter[apply..];
        var applyCore = applyBody.IndexOf("SqlServerPeopleAccess.ApplyActiveCore(", StringComparison.Ordinal);
        var record = applyBody.IndexOf("if (record) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", StringComparison.Ordinal);
        var verify = applyBody.IndexOf("SqlServerPeopleAccess.VerifyCarActive(conn, tx, values);", StringComparison.Ordinal);
        Assert.True(applyCore >= 0 && record > applyCore && verify > record);
        Assert.Contains("SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result)", adapter);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result)", adapter);

        var people = Read("src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.cs");
        var batch = people[people.IndexOf("public string SetActiveBatch(", StringComparison.Ordinal)..
            people.IndexOf("internal static void ApplyActiveCore(", StringComparison.Ordinal)];
        var check = batch.IndexOf("CheckRevision(conn, tx, expectedRevision);", StringComparison.Ordinal);
        var applyCall = batch.IndexOf("ApplyActiveCore(conn, tx, person, selected, active);", StringComparison.Ordinal);
        var bump = batch.IndexOf("var rev = Bump(conn, tx);", StringComparison.Ordinal);
        var verifyLegacy = batch.IndexOf("VerifyDirectoryMutation(conn, tx, person, selected, active: active);", StringComparison.Ordinal);
        var commit = batch.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(check >= 0 && applyCall > check && bump > applyCall && verifyLegacy > bump && commit > verifyLegacy);
        Assert.Contains("\"UPDATE dbo.\" + (person ? \"people\" : \"cars\") + \" SET active=@active WHERE id=@id\"", people);
        Assert.Contains("if (SqlDmlCount.Execute(cmd) != 1) throw new DBConcurrencyException(\"Запись больше не существует.\");", people);

        var snapshot = Read("src", "GmcSmeta.Core", "Db", "SqlServerPeopleAccess.Snapshot.cs");
        Assert.Contains("FROM dbo.cars actual WITH (UPDLOCK,HOLDLOCK)", snapshot);
        Assert.Contains("OPENJSON(@expected)", snapshot);
        Assert.Contains("WITH (id bigint 'strict $.id', active bit 'strict $.active') expected", snapshot);
        Assert.Contains("LEFT JOIN dbo.cars actual ON actual.id=expected.id", snapshot);
        Assert.Contains("VerifyCarActive(conn, tx, values)", adapter);

        var executor = Read("src", "GmcSmeta.Core", "Db", "SqlWriteExecutor.cs");
        Assert.Contains("if (adapter is SqlCarActiveCommand car)\n                return (SqlWriteJournalResult.Recorded(car.ApplyAndRecord(conn, tx, intent)), false);",
            executor.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ScopedCarActionRequiresCurrentSelectionAndSharesAdmissionWithWriter()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.Scoped.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name))
            .ReplaceLineEndings("\n");

        var scoped = Read("PeopleWindow.Scoped.cs");
        var predicate = scoped[scoped.IndexOf("private bool CanChangeScopedActive(bool person)", StringComparison.Ordinal)..
            scoped.IndexOf("private async Task ReloadScopedDirectoryAsync", StringComparison.Ordinal)];
        Assert.Contains("ScopedAdmissionCurrent && _scopedBasis is not null", predicate);
        Assert.Contains("ReferenceEquals(_scopedCarsSource, _cars)", predicate);
        Assert.Contains("_pendingCarActive is null && !_loading && !_operationBusy && !_inlinePending", predicate);
        Assert.Contains("CarsGrid.SelectedItems.OfType<PeopleCar>().Any()", predicate);
        Assert.Contains("if (!IsScoped || _closed) return;", predicate);
        Assert.Contains("CarActiveButton.IsEnabled = CanChangeScopedActive(false);", predicate);
        Assert.Contains("PersonActiveButton.IsEnabled = CanChangeScopedActive(true);", predicate);
        Assert.Contains("_scopedBasis.PersonActiveReady && PeopleGrid.SelectedItems.OfType<PeoplePerson>().Any()", predicate);
        Assert.Contains("ReferenceEquals(_scopedPeopleSource, _people)", predicate);

        var submit = scoped[scoped.IndexOf("private Task ChangeActiveScopedAsync", StringComparison.Ordinal)..
            scoped.IndexOf("private void BeginUndoScopedCarActive", StringComparison.Ordinal)];
        var admission = submit.IndexOf("if (!CanChangeScopedActive(person)) return Task.CompletedTask;", StringComparison.Ordinal);
        var owner = submit.IndexOf("if (!IsMenuSnapshot(person, entries, revision)) return Task.CompletedTask;", StringComparison.Ordinal);
        var changes = submit.IndexOf("PeopleEntrySelection.ChangedIds(entries, active)", StringComparison.Ordinal);
        var command = submit.IndexOf("SqlCarActiveCommand.Create(", StringComparison.Ordinal);
        Assert.True(admission >= 0 && owner > admission && changes > owner && command > changes);
        Assert.Contains("basis is null || !ReferenceEquals(_scopedCarsSource, _cars)", submit);
        Assert.Contains("await SubmitScopedCarActiveAsync(command, basis, isUndo: false, isRedo: false)", submit);

        var xaml = System.Xml.Linq.XDocument.Parse(Read("PeopleWindow.xaml"));
        System.Xml.Linq.XNamespace names = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = Assert.Single(xaml.Descendants().Where(element =>
            element.Name.LocalName == "DataGrid" && (string?)element.Attribute(names + "Name") == "CarsGrid"));
        Assert.Equal("Selection_Changed", (string?)grid.Attribute("SelectionChanged"));
        var code = Read("PeopleWindow.xaml.cs");
        var selection = code[code.IndexOf("private void Selection_Changed", StringComparison.Ordinal)..
            code.IndexOf("private void People_PreviewKeyDown", StringComparison.Ordinal)];
        Assert.Contains("UpdateCounts();", selection);
        Assert.Contains("if (ReferenceEquals(sender, CarsGrid) || ReferenceEquals(sender, PeopleGrid)) UpdateScopedControls();", selection);
    }

    [Fact]
    public void ScopedPeopleViewKeepsActiveTogglesAndOwnUndoRedoWithSharedDirectoryReceiptSlot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.Scoped.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(root!.FullName, Path.Combine(parts)));

        var scoped = Read("src", "GmcSmeta.App", "PeopleWindow.Scoped.cs");
        Assert.Contains("SqlCarActiveCommand.Create(_scopedNonce!, basis, ids, active,", scoped);
        Assert.Contains("previous.Command.CreateInverse(_scopedSession, previous.Result,", scoped);
        Assert.Contains("ack = await queue.EnqueueScoped(prepared, reservation);", scoped);
        Assert.Contains("await queue.SealScopedAndDrainAsync();", scoped);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(", scoped);
        var carReconcile=scoped.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32(",StringComparison.Ordinal);
        var carGuard=scoped.IndexOf("RequireCarAttemptCurrent(pending);",carReconcile,StringComparison.Ordinal);
        var carNonApp=scoped.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(_scopedSession, pending.Intent, result,",carGuard,StringComparison.Ordinal);
        Assert.True(carReconcile>=0 && carGuard>carReconcile && carNonApp>carGuard);
        Assert.Contains("pending.Command!.CaptureReadbackAsync(_scopedConnectionString, confirmed)", scoped);
        Assert.Contains("pending.Command!.AssessReadback(fresh, confirmed)", scoped);
        Assert.DoesNotContain("ImportButton", scoped);
        Assert.Contains("PersonUpButton, PersonDownButton, PersonAddButton,", scoped);
        Assert.Contains("PersonDeleteButton, CarUpButton, CarDownButton, CarAddButton, CarDeleteButton", scoped);
        Assert.Contains("PersonAddButton.IsEnabled = CanCreateScopedPerson();", scoped);

        var window = Read("src", "GmcSmeta.App", "PeopleWindow.xaml.cs").ReplaceLineEndings("\n");
        var change = window[window.IndexOf("private async void ChangeActive(", StringComparison.Ordinal)..
            window.IndexOf("private void ToggleSelectedActive(", StringComparison.Ordinal)];
        Assert.Contains("if (IsScoped)\n        {\n            await ChangeActiveScopedAsync(person, entries, active, revision);\n            return;\n        }", change);
        Assert.Contains("await MutateAsync(expected => _db.SetActiveBatch(person, ids, active, expected));", change);
        var menu = window[window.IndexOf("private void OpenEntryMenu(",StringComparison.Ordinal)..
            window.IndexOf("private async void ChangeActive(",StringComparison.Ordinal)];
        Assert.Contains("if (IsScoped && (_pendingCarActive is not null || _scopedBasis is null)) return;",menu);
        Assert.Contains("var canChangeActive = !IsScoped || CanChangeScopedActive(person);",menu);
        Assert.Contains("var canDelete = !IsScoped || CanDeleteScopedDirectory(person);",menu);
        Assert.Contains("if (!canChangeActive && !canDelete) return;",menu);
        Assert.Contains("if (!_operationBusy && IsMenuSnapshot(person, entries, revision)) action();",menu);
        Assert.Contains("if (canChangeActive)",menu);
        Assert.Contains("if (canDelete)",menu);
        Assert.DoesNotContain("person && !_scopedBasis.PersonActiveReady",menu);
        Assert.Contains("DeleteEntries(person, entries, revision)",menu);
        Assert.Contains("ChangeActive(person, entries, false, revision)",menu);
        Assert.Contains("ChangeActive(person, entries, true, revision)",menu);

        var host = Read("src", "GmcSmeta.App", "MainWindow.PeopleWorkspace.cs");
        Assert.Contains("var nonce = ScopedShellNonce;", host);
        Assert.Contains("view = new PeopleView(connection, null, null, nonce, displayed,", host);
        Assert.Contains("ScopedAdmissionCurrent", host);
        Assert.Contains("legacyAdmission: () =>", host);

        var nav = Read("src", "GmcSmeta.App", "MainWindow.Navigation.cs");
        Assert.Contains("OpenPeopleWorkspace, \"Users\"", nav);
        Assert.Contains("people.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null;", nav);
        Assert.DoesNotContain("OpenPeopleWorkspace, \"Users\", writes: true", nav);
    }
}

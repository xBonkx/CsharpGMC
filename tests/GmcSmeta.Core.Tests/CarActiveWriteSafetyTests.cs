using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class CarActiveWriteSafetyTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private static readonly Guid Epoch = Guid.Parse("11111111-1111-4111-8111-111111111111");

    private static SqlWriteFeedCursor Cursor(long version = 10, Guid? epoch = null) =>
        new(epoch ?? Epoch, version, 1, 42);

    private static SqlDirectoryActiveCommand.Snapshot Basis(long version = 10, params PeopleCar[]? cars) =>
        new(Cursor(version), [], cars is { Length: > 0 } ? cars :
        [
            new(1, "A", "A001AA", "", true, 1),
            new(2, "B", "B002BB", "", false, 2),
            new(3, "C", "C003CC", "", true, 3),
        ]);

    private static SqlWriteExecutionResult Confirmed(SqlDirectoryActiveCommand command)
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
        Assert.Equal(14, (int)SqlWriteEntity.Person);
        Assert.Equal("fixture32_car_active", SqlCarActiveCommand.FixtureKind);
        Assert.Equal("fixture32_person_active", SqlPersonActiveCommand.FixtureKind);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlCarActiveCommand.FixtureKind));
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlPersonActiveCommand.FixtureKind));
        Assert.Contains(SqlCarActiveCommand.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(SqlPersonActiveCommand.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        using var command = new Microsoft.Data.SqlClient.SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command);
        var expected = Enumerable.Range(0, (int)command.Parameters["@manifestKindCount"].Value!)
            .Select(i => (string)command.Parameters["@manifestKind" + i].Value!);
        Assert.Contains(SqlCarActiveCommand.FixtureKind, expected);
        Assert.Contains(SqlPersonActiveCommand.FixtureKind, expected);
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
            SqlCarActiveCommand.Create(Nonce, basis, Enumerable.Range(1, SqlDirectoryActiveCommand.MaxTargets + 1)
                .Select(i => (long)i).ToArray(), false, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() =>
            SqlCarActiveCommand.Create("bad", basis, [1], false, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlCarActiveCommand.Create(Nonce, null!, [1], false, Guid.NewGuid(), Guid.NewGuid()));

        var partial = new SqlWriteFeedCursor(Epoch, 5, 1, 42, 10, 6, Guid.NewGuid());
        var partialBasis = new SqlDirectoryActiveCommand.Snapshot(partial, [], basis.Cars);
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
        Assert.False(command.AssessReadback(new SqlDirectoryActiveCommand.Snapshot(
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
    public void PersonActiveUsesPersonEntityDisplayedOriginalsAndOwnInverse()
    {
        var basis = new SqlDirectoryActiveCommand.Snapshot(Cursor(),
            [
                new PeoplePerson(1, "Иванов Иван", "Монтажник", "", "", "Иванов", "Иван", true, 1),
                new PeoplePerson(2, "Петров Пётр", "Мастер", "", "", "Петров", "Пётр", false, 2)
            ], []);
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var command = SqlPersonActiveCommand.Create(Nonce, basis, [1], false, operation, session);
        var change = Assert.Single(command.Intent.Changes);

        Assert.Equal("fixture32_person_active", command.Kind);
        Assert.Equal("fixture32_person_active", SqlPersonActiveCommand.FixtureKind);
        Assert.True(command.IsPerson);
        Assert.Equal(SqlWriteEntity.Person, change.Target.Entity);
        Assert.Equal(1L, change.Target.Id);
        Assert.Equal("active", change.Target.Field);
        Assert.Equal(true, change.Expected.Value);
        Assert.Equal(false, change.Desired.Value);
        Assert.Equal(operation, command.Intent.OperationId);
        Assert.Equal(session, command.Intent.ClientSessionId);
        var scope = Assert.Single(command.PrepareScope(command.Intent).Requests);
        Assert.Contains("/Person/", scope.Key.Resource);
        Assert.Contains("/Field/active", scope.Key.Resource);

        Assert.Throws<ArgumentException>(() =>
            SqlPersonActiveCommand.Create(Nonce, basis, [1], true, Guid.NewGuid(), session));
        Assert.Throws<ArgumentException>(() =>
            SqlPersonActiveCommand.Create(Nonce, basis, [2], false, Guid.NewGuid(), session));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlPersonActiveCommand.Create(Nonce, basis, [99], false, Guid.NewGuid(), session));
        Assert.Throws<ArgumentException>(() =>
            SqlPersonActiveCommand.Create(Nonce, basis, [1, 1], false, Guid.NewGuid(), session));
        Assert.Throws<ArgumentException>(() =>
            SqlPersonActiveCommand.Create(Nonce, basis, [], false, Guid.NewGuid(), session));

        var confirmed = Confirmed(command);
        Assert.True(SqlWriteReceipt.IsConfirmed(session, command.Intent, confirmed));
        Assert.False(command.AssessReadback(basis, confirmed));
        var after = new SqlDirectoryActiveCommand.Snapshot(Cursor(11),
            [new PeoplePerson(1, "Иванов Иван", "Монтажник", "", "", "Иванов", "Иван", false, 1)],
            []);
        Assert.True(command.AssessReadback(after, confirmed));
        var inverse = command.CreateInverse(session, confirmed, Guid.NewGuid(), Cursor(11));
        Assert.IsType<SqlPersonActiveCommand>(inverse);
        var inverseChange = Assert.Single(inverse.Intent.Changes);
        Assert.Equal(SqlWriteEntity.Person, inverseChange.Target.Entity);
        Assert.Equal(1L, inverseChange.Target.Id);
        Assert.Equal(false, inverseChange.Expected.Value);
        Assert.Equal(true, inverseChange.Desired.Value);
        var restored = new SqlDirectoryActiveCommand.Snapshot(Cursor(12),
            [new PeoplePerson(1, "Иванов Иван", "Монтажник", "", "", "Иванов", "Иван", true, 1)],
            []);
        Assert.True(inverse.AssessReadback(restored, Confirmed(inverse)));
    }

    [Fact]
    public void ScopedCarActiveWriterReusesLegacyDmlCountAndPostJournalNativeProof()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlCarActiveCommand.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(root!.FullName, Path.Combine(parts)));

        var adapter = Read("src", "GmcSmeta.Core", "Db", "SqlDirectoryActiveCommand.cs");
        Assert.DoesNotContain("Bump(", adapter);
        Assert.DoesNotContain("AppLock(", adapter);
        Assert.DoesNotContain("BeginTransaction", adapter);
        Assert.DoesNotContain("tx.Commit", adapter);
        Assert.Contains("SqlServerPeopleAccess.ApplyActiveCore(conn, tx, Person, values)", adapter);
        var apply = adapter.IndexOf("private SqlWriteReceipt ApplyCore(", StringComparison.Ordinal);
        var applyBody = adapter[apply..];
        var applyCore = applyBody.IndexOf("SqlServerPeopleAccess.ApplyActiveCore(", StringComparison.Ordinal);
        var record = applyBody.IndexOf("if (record) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);", StringComparison.Ordinal);
        var verify = applyBody.IndexOf("SqlServerPeopleAccess.VerifyActive(conn, tx, Person, values);", StringComparison.Ordinal);
        Assert.True(applyCore >= 0 && record > applyCore && verify > record);
        Assert.Contains("SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result)", adapter);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result)", adapter);
        var carAdapter = Read("src", "GmcSmeta.Core", "Db", "SqlCarActiveCommand.cs");
        Assert.Contains("SqlDirectoryActiveCommand", carAdapter);
        Assert.Contains("FixtureKind = \"fixture32_car_active\"", carAdapter);
        Assert.Contains("SqlWriteEntity.Car", carAdapter);
        var personAdapter = Read("src", "GmcSmeta.Core", "Db", "SqlPersonActiveCommand.cs");
        Assert.Contains("SqlDirectoryActiveCommand", personAdapter);
        Assert.Contains("FixtureKind = \"fixture32_person_active\"", personAdapter);
        Assert.Contains("SqlWriteEntity.Person", personAdapter);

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
        Assert.Contains("var table = person ? \"people\" : \"cars\";", snapshot);
        Assert.Contains("FROM dbo.{table} actual WITH (UPDLOCK,HOLDLOCK)", snapshot);
        Assert.Contains("LEFT JOIN dbo.{table} actual ON actual.id=expected.id", snapshot);
        Assert.Contains("OPENJSON(@expected)", snapshot);
        Assert.Contains("WITH (id bigint 'strict $.id', active bit 'strict $.active') expected", snapshot);
        Assert.Contains("internal static void VerifyCarActive(", snapshot);
        Assert.Contains("internal static void VerifyPersonActive(", snapshot);
        Assert.Contains("ReadCarActiveForUpdate(", snapshot);
        Assert.Contains("ReadPersonActiveForUpdate(", snapshot);

        var executor = Read("src", "GmcSmeta.Core", "Db", "SqlWriteExecutor.cs");
        Assert.Contains("if (adapter is SqlDirectoryActiveCommand directory)\n                return (SqlWriteJournalResult.Recorded(directory.ApplyAndRecord(conn, tx, intent)), false);",
            executor.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void ScopedPeopleViewExposesOnlyTheCarToggleAndOwnUndoRedo()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "PeopleWindow.Scoped.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(params string[] parts) => File.ReadAllText(Path.Combine(root!.FullName, Path.Combine(parts)));

        var scoped = Read("src", "GmcSmeta.App", "PeopleWindow.Scoped.cs");
        Assert.Contains("if (person)", scoped);
        Assert.Contains("command = SqlPersonActiveCommand.Create(_scopedNonce!, basis, ids, active,", scoped);
        Assert.Contains("command = SqlCarActiveCommand.Create(_scopedNonce!, basis, ids, active,", scoped);
        Assert.Contains("SqlPersonActiveCommand.Create", scoped);
        Assert.Contains("previous.Command.CreateInverse(_scopedSession, previous.Result,", scoped);
        Assert.Contains("ack = await queue.EnqueueScoped(prepared, reservation);", scoped);
        Assert.Contains("await queue.SealScopedAndDrainAsync();", scoped);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(", scoped);
        Assert.Contains("pending.Command.CaptureReadbackAsync(_scopedConnectionString, confirmed)", scoped);
        Assert.Contains("pending.Command.AssessReadback(fresh, confirmed)", scoped);
        Assert.Contains("PersonActiveButton.IsEnabled = enabled;", scoped);
        Assert.Contains("ImportButton, PersonUpButton, PersonDownButton, PersonAddButton,", scoped);
        Assert.Contains("PersonDeleteButton, CarUpButton, CarDownButton, CarAddButton, CarDeleteButton", scoped);
        Assert.DoesNotContain("PersonAddButton, PersonActiveButton,", scoped);

        var window = Read("src", "GmcSmeta.App", "PeopleWindow.xaml.cs").ReplaceLineEndings("\n");
        var change = window[window.IndexOf("private async void ChangeActive(", StringComparison.Ordinal)..
            window.IndexOf("private void ToggleSelectedActive(", StringComparison.Ordinal)];
        Assert.Contains("if (IsScoped)\n        {\n            await ChangeDirectoryActiveScopedAsync(person, entries, active, revision);\n            return;\n        }", change);
        Assert.Contains("await MutateAsync(expected => _db.SetActiveBatch(person, ids, active, expected));", change);
        Assert.Contains("if (IsScoped) { OpenScopedEntryMenu(person, e); return; }", window);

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

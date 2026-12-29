using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using CreateCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectCreateCommand;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedObjectCreateSourceTests
{
    [Fact]
    public void CurrentObjectButtonUsesTheOwnedWriterWithoutFallingBack()
    {
        var shell = AppResourceSource.ReadSource("MainWindow.xaml.cs");
        var branch = shell.Split("private void EditObjectProperties(int? id)")[1]
            .Split("private void ObjectNewContract_Click")[0];
        Assert.Contains("RunOwnedObjectCreateAsync(nonce)", branch);
        Assert.Contains("SqlWritesEnabled || CanOfferOwnedObjectCreate", shell);
    }

    [Fact]
    public void CreationSharesTheLegacyInsertButReadsBackAfterProvisionalJournal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var db = Path.Combine(root!.FullName, "src/GmcSmeta.Core/Db");
        var legacy = File.ReadAllText(Path.Combine(db, "SqlServerWorkspace.cs"));
        Assert.Contains("InsertObject(conn, tx, v", legacy);
        var scoped = File.ReadAllText(Path.Combine(db, "SqlServerWorkspace.ObjectCreate.cs"));
        Assert.Contains("InsertObject(conn, tx, desired", scoped);
        Assert.DoesNotContain("BumpRevision", scoped);
        Assert.DoesNotContain("CheckRevision", scoped);
        var record = scoped.IndexOf("SqlWriteReceiptStore.Record", StringComparison.Ordinal);
        var check = scoped.IndexOf("RequireCreatedObject(", record, StringComparison.Ordinal);
        Assert.True(record >= 0 && check > record);
        var terminal = scoped.IndexOf("ReadCreatedIdentity(conn, tx, intent, default)", check, StringComparison.Ordinal);
        Assert.True(terminal > check);
        Assert.Contains("!generated.AsSpan().SequenceEqual(stored)", scoped[terminal..]);
        Assert.Contains("SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent)", scoped);
        Assert.Contains("SqlWriteGeneratedIds.PayloadBytes(1), token)", scoped);
        Assert.DoesNotContain("SqlWriteGeneratedIds.Read(conn", scoped);
        var confirmed = scoped[scoped.IndexOf("internal Task<Created> ReadConfirmedAsync", StringComparison.Ordinal)..];
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(owner, Intent, result)", confirmed);
        Assert.Contains("ReadCreatedIdentity(conn, tx, Intent, token)", confirmed);
        Assert.Contains("!acknowledged.AsSpan().SequenceEqual(stored)", confirmed);
        Assert.Contains("SqlWriteGeneratedIds.Decode(stored, Intent, FixtureNonce, 1)", confirmed);
        Assert.Equal(2, scoped.Split("SqlWriteGeneratedIds.IsFixtureColumnInstalled(").Length - 1);
    }

    [Fact]
    public void IntentBindsFieldsToOneNewIdentityWithoutTouchingOtherObjects()
    {
        const string nonce = "1bf01234567890123456789012345678";
        var basis = new CreateCommand.Basis(new(Guid.NewGuid(), 7, 2, 1), [new("form_a", "А")]);
        var owner = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var request = new CreateCommand(nonce, basis, new("Объект", Form: "form_a"), operation, owner);
        var changed = new CreateCommand(nonce, basis, new("Объект", Note: "Другая заметка", Form: "form_a"), operation, owner);
        Assert.NotEqual(request.Intent.RequestFingerprint, changed.Intent.RequestFingerprint);
        var scope = Assert.Single(request.PrepareScope(request.Intent).Requests);
        Assert.EndsWith("/Structure/object_creation", scope.Key.Resource);
        Assert.Throws<ArgumentException>(() => request.PrepareScope(changed.Intent));
        Assert.Throws<SqlWriteDependencyException>(() => new CreateCommand(nonce, basis,
            new("Объект", Form: "FORM_A"), operation, owner));
        var stored = SqlWriteGeneratedIds.Encode(request.Intent, nonce, [42L]);
        Assert.Equal(42, Assert.Single(SqlWriteGeneratedIds.Decode(stored, request.Intent, nonce, 1)));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(stored, changed.Intent, nonce, 1));
    }

    [Fact]
    public void UnknownCommitReconcilesTheSameOperationWithoutSendingSqlAgain()
    {
        var shell = AppResourceSource.ReadSource("MainWindow.OwnedObjectCreate.cs");
        Assert.Contains("return; // Recovery never opens the form", shell);
        Assert.Contains("Closing += ObjectCreateClosing", shell);
        var recovery = shell.Split("private async Task ResolveOwnedObjectCreateAsync")[1];
        var reconcile = recovery.IndexOf("SqlWriteExecutor.ReconcileOwnedSchema32", StringComparison.Ordinal);
        var guard = recovery.IndexOf("if (!SameShell()) throw new SqlWriteDependencyException", reconcile, StringComparison.Ordinal);
        var settle = recovery.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(_objectCreateSession, intent, result, journalOnly: true)", StringComparison.Ordinal);
        Assert.True(reconcile >= 0 && guard > reconcile && settle > guard);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32", recovery);
        Assert.DoesNotContain("ExecutePrepared", recovery);
        Assert.Contains("ReadConfirmedAsync", recovery);
        Assert.Contains("pending.CanOpenCard()", recovery);
    }

    [Fact]
    public void ExistingDatabaseOptInPinsExactInstalledIdentityAndUpdatesOnlyOneNewKind()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs"));
        Assert.Contains("SqlWriteScopeLocks.AcquireAdministrativeProtocol(conn,tx,target);",source);
        var locks=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlWriteScopeLocks.cs"));
        var gate=locks.Split("internal static void AcquireAdministrativeProtocol(")[1]
            .Split("internal static void AcquireApprovedOfficeAccessProtocol(")[0];
        var identityGate=gate.IndexOf("target.RequireIdentity(connection,transaction);",StringComparison.Ordinal);
        var idleGate=gate.IndexOf("SqlRuntimeInstaller.RequireIdle(connection,transaction);",StringComparison.Ordinal);
        var lockGate=gate.IndexOf("AcquireAdministrativeProtocolCore(connection,transaction);",StringComparison.Ordinal);
        Assert.True(identityGate>=0&&idleGate>identityGate&&lockGate>idleGate);
        Assert.Contains("RequireAdministrativeTransaction(connection,transaction)",gate);
        var exclusive=locks.Split("private static void AcquireAdministrativeProtocolCore(")[1]
            .Split("internal static void AppendAcquisition(")[0];
        Assert.Contains("SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive",exclusive);
        Assert.Contains("BindAcquisition(command,plan,0)",exclusive);
        Assert.Contains("WHERE id=1 AND protocol_version=2 AND epoch=@epoch", source);
        Assert.Contains("SqlRuntimeSecurity.ActiveDeploymentPredicate",source);
        Assert.Contains("SqlRuntimeSecurity.IdentityPredicateFor(version)",source);
        Assert.Contains("identity.Replace(\"@nonce\",\"@deployment\",StringComparison.Ordinal)",source);
        var identity=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlRuntimeSecurity.cs"));
        Assert.Contains("CONVERT(varbinary(64),r.deployment_id)=CONVERT(varbinary(64),@nonce)",identity);
        Assert.Contains("r.epoch=p.epoch AND p.protocol_version=2",identity);
        Assert.Contains("CompleteGuardCoveragePredicate", source);
        var common = source.Split("private static void RequireUpgrade(")[1].Split("private static void RequireExactInstallation(")[0];
        Assert.Contains("RequireExactInstallation(conn, tx, deployment, epoch);",common);
        foreach (var (method,mutation) in new[] {
            ("private static bool EnableKind(", "SqlDmlCount.Execute(cmd)"),
            ("internal static bool PrepareCatalogPurchase(", "SqlCatalogPurchaseIndexes.Ensure(conn, tx)") })
        {
            var body=source.Split(method)[1].Split("\n    }")[0];
            var check=body.IndexOf("RequireUpgrade(conn, tx, target, deployment, epoch);",StringComparison.Ordinal);
            var change=body.IndexOf(mutation,StringComparison.Ordinal);
            Assert.True(check>=0 && change>check &&
                body.IndexOf("RequireExactInstallation(conn, tx, deployment, epoch);",StringComparison.Ordinal)>change);
        }
        Assert.Contains("INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,1)", source);
        Assert.DoesNotContain("UPDATE dbo.gmc_write_adapters", source);
        Assert.DoesNotContain("ALTER DATABASE", source);
    }
}

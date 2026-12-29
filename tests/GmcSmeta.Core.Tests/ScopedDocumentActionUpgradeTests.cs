namespace GmcSmeta.Core.Tests;

public sealed class ScopedDocumentActionUpgradeTests
{
    [Fact]
    public void OnlyTheTwoNamedAdministrativeOptInsMayEnableDocumentActions()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var program = File.ReadAllText(Path.Combine(root!.FullName, "tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs"));
        Assert.Contains("\"--enable-empty-dop\" or \"--enable-kp-application\"", program);
        Assert.Contains("EnableDocumentAction(conn, tx, target", program);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs"));
        Assert.Contains("SqlEmptyDopCreateCommand.FixtureKind", source);
        Assert.Contains("SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind", source);
        Assert.Contains("SqlExcelCreateCommand.ReviewedLegalShape", source);
        Assert.Contains("SqlKpApplicationCommand.ReviewedIndexes", source);
        Assert.Contains("SqlWriteScopeLocks.AcquireAdministrativeProtocol(conn,tx,target);",source);
        var locks=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlWriteScopeLocks.cs"));
        var gate=locks.Split("internal static void AcquireAdministrativeProtocol(")[1]
            .Split("internal static void AcquireApprovedOfficeAccessProtocol(")[0];
        var identity=gate.IndexOf("target.RequireIdentity(connection,transaction);",StringComparison.Ordinal);
        var idle=gate.IndexOf("SqlRuntimeInstaller.RequireIdle(connection,transaction);",StringComparison.Ordinal);
        var acquire=gate.IndexOf("AcquireAdministrativeProtocolCore(connection,transaction);",StringComparison.Ordinal);
        Assert.True(identity>=0&&idle>identity&&acquire>idle);
        Assert.Contains("RequireAdministrativeTransaction(connection,transaction)",gate);
        Assert.Contains("INSERT dbo.gmc_write_adapters(kind,protocol_version,enabled) VALUES(@kind,2,1)", source);
        Assert.DoesNotContain("UPDATE dbo.gmc_write_adapters", source);
    }

    [Fact]
    public void SystemCopyOptInUsesBackupAndRefusesMissingNativeUndoShapeWithoutNewPrivileges()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var program = File.ReadAllText(Path.Combine(root!.FullName, "tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs"));
        var route = program.IndexOf("=> SqlRuntimeObjectCreateUpgrade.EnableSystemCopy", StringComparison.Ordinal);
        var backup = program.IndexOf("var backupPath = Backup(conn, target", StringComparison.Ordinal);
        Assert.True(backup >= 0 && route > backup);
        Assert.Contains("RuntimeDatabaseBackup.Create(conn,target.Database,()=>target.RequireIdentity(conn),stamp)",program);
        var backupSource=File.ReadAllText(Path.Combine(root.FullName,"tools/runtime-setup/GmcSmeta.RuntimeSetup/RuntimeDatabaseBackup.cs"));
        var backupCommand=backupSource.Split("internal static string Create(")[1].Split("internal static string RequireNewOfficePath(")[0];
        Assert.Contains("requireIdentity(); SqlRuntimeInstaller.RequireIdle(conn);",backupCommand);
        Assert.Contains("BackupCommand(conn,database,backup)",backupCommand);
        Assert.Contains("RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM;",backupCommand);
        Assert.Contains("TO DISK=@file WITH COPY_ONLY,CHECKSUM;",backupSource);
        var upgrade = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs"));
        var method=upgrade.Split("internal static bool EnableSystemCopy")[1].Split("internal static bool EnableKpCopy")[0];
        Assert.Contains("EnableKind(conn, tx, target, deployment, epoch, SqlSystemCopyCommand.FixtureKind, ReviewedSystemShape)",method);
        var review=upgrade.Split("private static bool ReviewedSystemShape")[1].Split("internal static bool EnableCompanyCreate")[0];
        Assert.Contains("HasExactGeneratedIdentitySlot(c, t) &&",review);
        Assert.Contains("SqlKpCopyUndoSql.IsSystemSchemaEligible(c, t, default)",review);
        Assert.Contains("SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate", upgrade);
        var shared = upgrade.Split("private static bool EnableKind")[1].Split("private static void RequireExactInstallation")[0];
        Assert.Contains("RequireUpgrade(conn, tx, target, deployment, epoch);",shared);
        var gate=upgrade.Split("private static void RequireUpgrade(")[1].Split("private static void RequireExactInstallation(")[0];
        Assert.Contains("SqlWriteScopeLocks.AcquireAdministrativeProtocol(conn,tx,target);",gate);
        var locks=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlWriteScopeLocks.cs"));
        var protocol=locks.Split("private static void AcquireAdministrativeProtocolCore(")[1].Split("internal static void AppendAcquisition(")[0];
        Assert.Contains("SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive",protocol);
        Assert.Contains("BindAcquisition(command,plan,0)",protocol);
        var shape = shared.IndexOf("reviewedShape?.Invoke(conn, tx)", StringComparison.Ordinal);
        var insert = shared.IndexOf("INSERT dbo.gmc_write_adapters", StringComparison.Ordinal);
        Assert.True(shape >= 0 && insert > shape);
        Assert.Contains("RequireExactInstallation(conn, tx, deployment, epoch);", shared[(insert + 1)..]);
        Assert.DoesNotContain("prepareMissing", method);
        Assert.DoesNotContain("GRANT ", method, StringComparison.OrdinalIgnoreCase);
    }
    [Fact]
    public void PositionPromotionOptInReusesTheGuardedSystemShapeAndCanOnlyRegisterItsOwnKind()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var program = File.ReadAllText(Path.Combine(root!.FullName, "tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs"));
        var options=program.Split("var upgrade = prepareAccess || args is [")[1].Split(", _, _, _]")[0];
        Assert.Contains("or \"--enable-position-to-section\"", options);
        Assert.Contains("or \"--prepare-catalog-purchase\"", options);
        var route = program.IndexOf("\"--enable-position-to-section\" => SqlRuntimeObjectCreateUpgrade.EnablePositionToSection", StringComparison.Ordinal);
        var backup = program.IndexOf("var backupPath = Backup(conn, target", StringComparison.Ordinal);
        var commit = program.IndexOf("tx.Commit();", backup, StringComparison.Ordinal);
        Assert.True(backup >= 0 && route > backup && commit > route);
        var upgrade = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs"));
        Assert.Contains("EnableKind(conn, tx, target, deployment, epoch, SqlPositionToSectionCommand.FixtureKind, ReviewedSystemShape)", upgrade);
        Assert.Contains("EnableKind(conn, tx, target, deployment, epoch, SqlSystemCopyCommand.FixtureKind, ReviewedSystemShape)", upgrade);
    }


    [Fact]
    public void EmptyDopLifecycleOptInUsesOneProtectedTransactionAndDoesNotInstallHalfPair()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var program = File.ReadAllText(Path.Combine(root!.FullName, "tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs"));
        Assert.Contains("or \"--enable-empty-dop-trash\"", program);
        var backup = program.IndexOf("var backupPath = Backup(conn, target", StringComparison.Ordinal);
        var route = program.IndexOf("\"--enable-empty-dop-trash\" => SqlRuntimeObjectCreateUpgrade.EnableEmptyDopTrash", StringComparison.Ordinal);
        var commit = program.IndexOf("tx.Commit();", backup, StringComparison.Ordinal);
        Assert.True(backup >= 0 && route > backup && commit > route);
        Assert.Contains("UNKNOWN_COMMIT_REQUIRES_INSPECTION", program[commit..]);
        Assert.Contains("--optional-kinds-status; do not retry an uncertain activation", program[commit..]);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs"));
        var pair = source.Split("internal static void RequireEmptyDopTrashNativePrerequisites")[1].Split("internal static bool EnablePositionToSection")[0];
        Assert.Contains("RequireActivationPrerequisites(conn, tx)", pair);
        Assert.Contains("RequireRestorableNativeColumns(conn, tx, includeTree: false)", pair);
        Assert.Contains("ReviewedLegalShape(conn, tx, default, ds: true)", pair);
        Assert.Contains("SqlEmptyKpFolderIndex.Ready(conn, tx)", pair);
        Assert.Contains("HasExactGeneratedIdentitySlot(c, t)", pair);
        Assert.Contains("pairedKind: SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind", pair);
        Assert.DoesNotContain(".Ensure(", pair);
        var common = source.Split("private static bool EnableKind(")[1].Split("internal static void RequirePairedAdapterPresence")[0];
        var proof = common.IndexOf("RequirePairedAdapterPresence(exists, ReadExactPresence(pairedKind))", StringComparison.Ordinal);
        var insert = common.IndexOf("INSERT dbo.gmc_write_adapters", StringComparison.Ordinal);
        Assert.True(proof >= 0 && insert > proof);
        Assert.Contains("cmd.CommandText += \",(@pairedKind,2,1)\"", common);
        Assert.Contains("SqlDmlCount.Execute(cmd) != (pairedKind is null ? 1 : 2)", common);
        Assert.Contains("RequireExactInstallation(conn, tx, deployment, epoch);",common[insert..]);
        Assert.DoesNotContain("UPDATE dbo.gmc_write_adapters",source);
    }
}

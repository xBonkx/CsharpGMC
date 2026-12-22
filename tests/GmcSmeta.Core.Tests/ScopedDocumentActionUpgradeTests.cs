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
        Assert.Contains("target.RequireIdentity(conn, tx)", source);
        Assert.Contains("SqlRuntimeInstaller.RequireIdle(conn, tx)", source);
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
        Assert.Contains("WITH COPY_ONLY,CHECKSUM; RESTORE VERIFYONLY FROM DISK=@file WITH CHECKSUM;", program);
        var upgrade = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlRuntimeObjectCreateUpgrade.cs"));
        var method = upgrade.Split("internal static bool EnableSystemCopy")[1].Split("internal static bool EnableFirstReceipt")[0];
        Assert.Contains("EnableKind(conn, tx, target, deployment, epoch, SqlSystemCopyCommand.FixtureKind", method);
        Assert.Contains("HasExactGeneratedIdentitySlot(c, t) &&", method);
        Assert.Contains("SqlKpCopyUndoSql.IsSystemSchemaEligible(c, t, default)", method);
        Assert.Contains("SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate", upgrade);
        var shared = upgrade.Split("private static bool EnableKind")[1].Split("private static void RequireExactInstallation")[0];
        Assert.Contains("SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive", shared);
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
        var options = program.Split("var upgrade = args is [")[1].Split(", _, _, _]")[0];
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

}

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
}

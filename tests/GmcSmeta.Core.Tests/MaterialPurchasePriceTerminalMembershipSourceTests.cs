namespace GmcSmeta.Core.Tests;

public sealed class MaterialPurchasePriceTerminalMembershipSourceTests
{
    [Fact]
    public void OwnedGroupedPriceRechecksMembershipAfterBusinessAndAuditTriggers()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));

        var command = Read("SqlPurchasePriceKeyCommand.cs");
        Assert.Contains("Field == SqlPositionNumericField.PurchasePrice && displayGroup?.IsOwnedMaterials == true", command);
        var writer = Read("SqlPurchasePriceWriteSql.cs");
        var audit = writer.IndexOf("Guarded numeric audit incomplete", StringComparison.Ordinal);
        var terminal = writer.IndexOf("terminalGroup!.BindCurrent(cmd)", StringComparison.Ordinal);
        Assert.True(audit >= 0 && terminal > audit);
        Assert.Contains("terminalGroup is not null && changedCount > 0", writer);
        Assert.Contains("terminalGroup!.ReadCurrentResult(reader)", writer);
    }
}

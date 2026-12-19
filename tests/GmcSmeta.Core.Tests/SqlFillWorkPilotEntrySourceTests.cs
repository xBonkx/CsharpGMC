namespace GmcSmeta.Core.Tests;
public sealed class SqlFillWorkPilotEntrySourceTests
{
    [Fact]
    public void FillWorkPilotHasItsOwnExactFreshLocalDbRoute()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "tests", "GmcSmeta.Pilot.E2E")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "tests", "GmcSmeta.Pilot.E2E", name));
        var cli = Read("Program.cs");
        Assert.Contains("args.Contains(SqlScopedFillWorkPilot.Flag, StringComparer.Ordinal)", cli);
        Assert.Contains("args is [SqlScopedFillWorkPilot.Flag]", cli);
        Assert.Contains("Run(fillWorkRatesOnly: true)", cli);
        var runner = Read("SqlConcurrencyBaselineChecks.cs");
        var fresh = runner.IndexOf("strictFixtureOnly || financialGraphOnly || fillWorkRatesOnly", StringComparison.Ordinal);
        var instance = runner.IndexOf("GMC_S01_NEW_INSTANCE", StringComparison.Ordinal);
        var connect = runner.IndexOf("master.Open()", StringComparison.Ordinal);
        Assert.True(fresh >= 0 && fresh < instance && instance < connect);
        Assert.Contains("SqlScopedFillWorkPilot.Seed(conn, tx, nonce)", runner);
        Assert.Contains("SqlScopedFillWorkPilot.Run(cs, nonce, seed)", runner);
    }
}

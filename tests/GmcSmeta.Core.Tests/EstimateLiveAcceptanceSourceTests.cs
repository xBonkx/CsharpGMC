namespace GmcSmeta.Core.Tests;

/// <summary>Wiring and guards of the PERF-009/040 live estimate acceptance.</summary>
public sealed class EstimateLiveAcceptanceSourceTests
{
    [Fact]
    public void LiveCheckIsWiredToItsPilotScenario()
    {
        var program = Source("tests/GmcSmeta.App.Checks/Program.cs");
        Assert.Contains("args[0] == \"--estimate-live-check\"", program);
        Assert.Contains("EstimateLiveChecks.Run(args[1]);", program);
        var cases = Source("tests/GmcSmeta.Pilot.E2E/PilotCases.cs");
        Assert.Contains("caseName == \"estimate-live\"", cases);
        Assert.Contains("PilotEstimateLiveAcceptance.Run(p)", cases);
    }

    [Fact]
    public void PilotScenarioSeedsThroughProductApisAndKeepsTheProfileIsolated()
    {
        var scenario = Source("tests/GmcSmeta.Pilot.E2E/PilotEstimateLiveAcceptance.cs");
        Assert.Contains("SqlServerWorkspace.CreateEmptyContract(", scenario);
        Assert.Contains("SqlServerDatabase.AddSection(", scenario);
        // The only direct statement is the bulk fixture of named rows.
        Assert.DoesNotContain("UPDATE dbo.", scenario);
        Assert.DoesNotContain("DELETE ", scenario);
        Assert.Contains("Invoke-IsolatedWpf.ps1", scenario);
        // A crashed check must never pass by its exit code alone.
        Assert.Contains("\"PASS PERF-040:\"", scenario);
        // The real editor stores preferences on unload.
        Assert.Contains("start.Environment[\"APPDATA\"]", scenario);
        Assert.Contains("start.Environment[\"LOCALAPPDATA\"]", scenario);
    }

    [Fact]
    public void LiveCheckRefusesOtherDatabasesAndKillsOnlyItsOwnBlockedSession()
    {
        var check = Source("tests/GmcSmeta.App.Checks/EstimateLiveChecks.cs");
        Assert.Contains("catalog.StartsWith(\"GmcSmetaPilot_\", StringComparison.OrdinalIgnoreCase)", check);
        Assert.Contains("e.Handled = true;", check);
        Assert.DoesNotContain("Loaded += ", check);
        // The killed session is the one blocked by the lock this check holds.
        Assert.Contains("WHERE blocking_session_id=@holder", check);
        Assert.Contains("_connection.ServerProcessId", check);
    }

    private static string Source(string relative)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, relative));
    }
}

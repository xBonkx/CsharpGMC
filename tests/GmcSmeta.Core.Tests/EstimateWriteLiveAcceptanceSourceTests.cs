namespace GmcSmeta.Core.Tests;

/// <summary>Wiring and guards of the PERF-015/016 live estimate write acceptance.</summary>
public sealed class EstimateWriteLiveAcceptanceSourceTests
{
    [Fact]
    public void LiveCheckIsWiredToItsPilotScenario()
    {
        var program = Source("tests/GmcSmeta.App.Checks/Program.cs");
        Assert.Contains("args[0] == \"--estimate-write-live-check\"", program);
        Assert.Contains("EstimateWriteLiveChecks.Run(args[1]);", program);
        var cases = Source("tests/GmcSmeta.Pilot.E2E/PilotCases.cs");
        Assert.Contains("caseName == \"estimate-write-live\"", cases);
        Assert.Contains("PilotEstimateWriteLiveAcceptance.Run(p)", cases);
    }

    [Fact]
    public void PilotScenarioSeedsThroughProductApisAndKeepsTheProfileIsolated()
    {
        var scenario = Source("tests/GmcSmeta.Pilot.E2E/PilotEstimateWriteLiveAcceptance.cs");
        Assert.Contains("SqlServerWorkspace.CreateEmptyContract(", scenario);
        Assert.Contains("SqlServerDatabase.AddSection(", scenario);
        // The only direct statement is the bulk fixture of named rows.
        Assert.DoesNotContain("UPDATE dbo.", scenario);
        Assert.DoesNotContain("DELETE ", scenario);
        Assert.Contains("Invoke-IsolatedWpf.ps1", scenario);
        // A crashed check must never pass by its exit code alone.
        Assert.Contains("\"PASS PERF-016:\"", scenario);
        // The real editor stores preferences on unload.
        Assert.Contains("start.Environment[\"APPDATA\"]", scenario);
        Assert.Contains("start.Environment[\"LOCALAPPDATA\"]", scenario);
    }

    [Fact]
    public void LiveCheckRefusesOtherDatabasesAndClosesTwiceDuringAWrite()
    {
        var check = Source("tests/GmcSmeta.App.Checks/EstimateWriteLiveChecks.cs");
        Assert.Contains("catalog.StartsWith(\"GmcSmetaPilot_\", StringComparison.OrdinalIgnoreCase)", check);
        Assert.Contains("e.Handled = true;", check);
        Assert.DoesNotContain("Loaded += ", check);
        // The first close is deferred until the queued writes are saved; only then the window closes.
        Assert.Contains("Закрытие отложено: SQL Server ещё сохраняет правки.", check);
        Assert.Contains("\"the writes queued before the close\"", check);
        Assert.Contains("\"the second close\"", check);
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

namespace GmcSmeta.Core.Tests;

/// <summary>Wiring and guards of the PERF-034/020 live director and acts acceptance.</summary>
public sealed class DirectorActsLiveAcceptanceSourceTests
{
    [Fact]
    public void LiveCheckIsWiredToItsPilotScenario()
    {
        var program = Source("tests/GmcSmeta.App.Checks/Program.cs");
        Assert.Contains("args[0] == \"--director-acts-live-check\"", program);
        Assert.Contains("DirectorActsLiveChecks.Run(args[1]);", program);
        var cases = Source("tests/GmcSmeta.Pilot.E2E/PilotCases.cs");
        Assert.Contains("caseName == \"director-acts-live\"", cases);
        Assert.Contains("PilotDirectorActsLiveAcceptance.Run(p)", cases);
    }

    [Fact]
    public void PilotScenarioSeedsThroughProductApisAndRequiresThePassLine()
    {
        var scenario = Source("tests/GmcSmeta.Pilot.E2E/PilotDirectorActsLiveAcceptance.cs");
        Assert.Contains("SqlServerActs.Create(", scenario);
        Assert.Contains("SqlServerActs.SetQty(", scenario);
        Assert.Contains("SqlServerActs.ToggleSigned(", scenario);
        Assert.Contains("SqlServerDatabase.SaveCell(", scenario);
        Assert.DoesNotContain("INSERT ", scenario);
        Assert.DoesNotContain("UPDATE dbo.", scenario);
        Assert.DoesNotContain("DELETE ", scenario);
        Assert.Contains("Invoke-IsolatedWpf.ps1", scenario);
        // A crashed check must never pass by its exit code alone.
        Assert.Contains("\"PASS PERF-020:\"", scenario);
    }

    [Fact]
    public void LiveCheckRefusesOtherDatabasesAndHoldsOnlyNamedTables()
    {
        var check = Source("tests/GmcSmeta.App.Checks/DirectorActsLiveChecks.cs");
        Assert.Contains("catalog.StartsWith(\"GmcSmetaPilot_\", StringComparison.OrdinalIgnoreCase)", check);
        Assert.Contains("open.UiThreadCommands == 0", check);
        Assert.Contains("acts[i % acts.Length].Id", check);
        Assert.Contains("e.Handled = true;", check);
        // No handler of Loaded/Unloaded: those can run inside a window message.
        Assert.DoesNotContain("Loaded += ", check);
        Assert.DoesNotContain("Unloaded += ", check);
        var support = Source("tests/GmcSmeta.App.Checks/ShipmentLiveSupport.cs");
        Assert.Contains("char.IsLetterOrDigit(c) || c is '_' or '.' or '[' or ']'", support);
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

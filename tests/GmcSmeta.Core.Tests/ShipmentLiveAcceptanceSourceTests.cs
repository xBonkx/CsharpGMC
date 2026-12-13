namespace GmcSmeta.Core.Tests;

/// <summary>Wiring and guards of the PERF-027/028 live shipment acceptance.</summary>
public sealed class ShipmentLiveAcceptanceSourceTests
{
    [Fact]
    public void LiveShipmentCheckIsWiredToItsPilotScenario()
    {
        var program = Source("tests/GmcSmeta.App.Checks/Program.cs");
        Assert.Contains("args[0] == \"--shipment-live-check\"", program);
        Assert.Contains("ShipmentLiveChecks.Run(args[1]);", program);
        var cases = Source("tests/GmcSmeta.Pilot.E2E/PilotCases.cs");
        Assert.Contains("caseName == \"shipment-live\"", cases);
        Assert.Contains("PilotShipmentLiveAcceptance.Run(p)", cases);
    }

    [Fact]
    public void PilotScenarioSeedsThroughProductApisAndRequiresThePassLine()
    {
        var scenario = Source("tests/GmcSmeta.Pilot.E2E/PilotShipmentLiveAcceptance.cs");
        // Shipments, lines, the issue and movements come from the product writers.
        Assert.Contains("SqlServerShipments.Create(", scenario);
        Assert.Contains("SqlServerShipments.AddRowsBatch(", scenario);
        Assert.Contains("SqlServerShipments.Fix(", scenario);
        Assert.Contains("SqlServerProcurement.AddMovements(", scenario);
        Assert.Contains("SqlServerDatabase.SaveCell(", scenario);
        // The only direct statement is the bulk fixture of material rows.
        Assert.DoesNotContain("UPDATE dbo.", scenario);
        Assert.DoesNotContain("DELETE ", scenario);
        Assert.Contains("Invoke-IsolatedWpf.ps1", scenario);
        // A crashed check must never pass by its exit code alone.
        Assert.Contains("\"PASS PERF-028:\"", scenario);
    }

    [Fact]
    public void LiveCheckRefusesOtherDatabasesAndNeverThrowsInsideLoaded()
    {
        var check = Source("tests/GmcSmeta.App.Checks/ShipmentLiveChecks.cs");
        Assert.Contains("catalog.StartsWith(\"GmcSmetaPilot_\", StringComparison.OrdinalIgnoreCase)", check);
        Assert.Contains("step.UiThreadCommands == 0", check);
        // The cancelled read must be waiting on the server when it is cancelled.
        Assert.Contains("sql.Pending(\"cancel\", \"ShipmentsOf\") == 1", check);
        // Loaded can run inside a window message, where a thrown exception kills the process.
        Assert.Contains("Require(host.LoadingProblem is null", check);
        Assert.Contains("e.Handled = true;", check);
        var support = Source("tests/GmcSmeta.App.Checks/ShipmentLiveSupport.cs");
        Assert.Contains("internal string? LoadingProblem { get; private set; }", support);
        Assert.DoesNotContain("OnLoaded(Action", support);
        // The exclusive lock is released by the caller and by the safety deadline.
        Assert.Contains("_release.Wait(TimeSpan.FromSeconds(30));", support);
        Assert.Contains("WITH (TABLOCKX, HOLDLOCK)", support);
    }

    [Fact]
    public void IsolatedWpfLauncherDoesNotReportACrashAsSuccess()
    {
        // PowerShell 5.1 turns `exit` of the crashed .NET code 0xE0434352 into 0.
        var script = Source("tools/local-qa/Invoke-IsolatedWpf.ps1");
        Assert.Contains("if ($resultCode -gt [int]::MaxValue) { exit 1 }", script);
        Assert.Contains("exit ([int]$resultCode)", script);
        Assert.DoesNotContain("exit $resultCode", script);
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

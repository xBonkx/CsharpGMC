namespace GmcSmeta.Core.Tests;

public sealed class BatchWriteEvidenceSourceTests
{
    [Fact]
    public void BatchProbeRegisteredAndEveryRowVerifiedOnIndependentConnection()
    {
        var cases = Read("tests/GmcSmeta.Pilot.E2E/PilotCases.cs");
        var s = Read("tests/GmcSmeta.Pilot.E2E/PilotBatchWriteEvidence.cs");
        Assert.Contains("PilotBatchWriteEvidence.Run(p)", cases);
        Assert.Contains("const int Rows = 120", s);
        Assert.Contains("const int Runs = 30", s);
        Assert.Contains("Pooling = false", s);
        Assert.Contains("p.RequireOwned(independent)", s);
        Assert.Contains("current.JournalCount == pair.Value.JournalCount + 1", s);
        Assert.Contains("OnlyWorkPriceFormulaRemoved(pair.Value.Formulas, current.Formulas)", s);
        Assert.Contains(": current == pair.Value", s);
        Assert.Contains("SqlServerDatabase.Revision(independent) == result.Revision", s);
        Assert.Contains("ex.GetType().Name, Rows", s);
    }

    private static string Read(string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }
}

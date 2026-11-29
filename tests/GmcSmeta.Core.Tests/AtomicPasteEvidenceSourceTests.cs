namespace GmcSmeta.Core.Tests;

public sealed class AtomicPasteEvidenceSourceTests
{
    [Fact]
    public void AtomicPasteProducerChecksExactRowsAndSignedPricesOnFreshOwnedConnection()
    {
        const string relative = "tests/GmcSmeta.Pilot.E2E/PilotAtomicNumericPasteCases.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("private const int Rows = 2500", source);
        Assert.Contains("private const int Runs = 30", source);
        Assert.Contains("i <= Runs", source);
        Assert.Contains("Pooling = false", source);
        Assert.Contains("p.RequireOwned(independent)", source);
        Assert.Contains("current.JournalCount == pair.Value.JournalCount + 1", source);
        Assert.Contains("OnlyPriceFormulaRemoved(pair.Value.Formulas, current.Formulas)", source);
        Assert.Contains("pair.Value.Signed ? pair.Value.Price : value", source);
        Assert.Contains("readRevision == saved.Revision", source);
        Assert.Contains("SqlServerDatabase.Revision(independent) == saved.Revision", source);
        Assert.Contains("p.RecordWriteEvidence(Operation, i", source);
        Assert.Contains("acknowledged, verified, ex.GetType().Name, Rows", source);
    }
}

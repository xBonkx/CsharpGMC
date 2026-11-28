namespace GmcSmeta.Core.Tests;

public sealed class WriteRetentionEvidenceSourceTests
{
    [Fact]
    public void WriteLatencyProbeRequiresIndependentExactReadbackAndOneJournalEntry()
    {
        var s = Read("tests/GmcSmeta.Pilot.E2E/PilotCases.cs");
        Assert.Contains("const int runs = 30", s);
        Assert.Contains("i <= runs", s);
        Assert.Contains("i == 0 ? \"WARMUP\" : \"OK\"", s);
        Assert.Contains("p.RequireOwned(independent)", s);
        Assert.Contains("SqlServerDatabase.Revision(independent) == result.Revision", s);
        Assert.Contains("entries == 1", s);
        Assert.Contains("p.RecordWriteEvidence(operation, i, status, phase", s);
        Assert.Contains("finished ?? stopped", s);
    }

    [Fact]
    public void WriteReportCarriesUnroundedRawIntervalsAndRunIdentity()
    {
        var s = Read("tests/GmcSmeta.Pilot.E2E/Program.cs");
        Assert.Contains("run_id = _runId", s);
        Assert.Contains("stopwatch_frequency = Stopwatch.Frequency", s);
        Assert.Contains("write_evidence = _writeEvidence", s);
        Assert.Contains("ReadbackStartedTimestamp", s);
        Assert.Contains("CommitAcknowledged, bool ReadbackVerified", s);
    }

    [Fact]
    public void RetentionProbeChecksFinalDocumentAndIndependentRevision()
    {
        var s = Read("tests/GmcSmeta.App.Checks/WorkspaceRetentionChecks.cs");
        Assert.Contains("offset < 3", s);
        Assert.Contains("ReadyFor(host, expected[finalId], originalRevision)", s);
        Assert.Contains("view.MatchesDocumentIdentity(expected)", s);
        Assert.Contains("view.CanReuseCacheRevision(revision)", s);
        Assert.Contains("v.CanReleaseCachedView", s);
        Assert.Contains("ReadRevision() == originalRevision", s);
        Assert.Contains("revisionStable = stable", s);
        Assert.Contains("status = stable ? \"MEASURED\" : \"INCOMPLETE\"", s);
        Assert.Contains("FileMode.CreateNew", s);
        Assert.Contains("run_id = runId, cycle, phase", s);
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

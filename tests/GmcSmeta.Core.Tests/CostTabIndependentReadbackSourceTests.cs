namespace GmcSmeta.Core.Tests;

/// <summary>
/// Both cost-tab queues publish a colleague's independent cells with the confirmed write
/// only through the evidence rule, reconcile Undo with that read, and keep the former
/// full-readback path for everything else.
/// </summary>
public sealed class CostTabIndependentReadbackSourceTests
{
    [Theory]
    [InlineData("EstimateView.CostSummary.Queue.cs", "committedBaseline")]
    [InlineData("EstimateView.CostTabQueue.cs", "receiptBaseline")]
    public void QueuesAcceptOnlyTheProvenIndependentReadbackAndReconcileUndo(string file, string receipt)
    {
        var source = ReadApp(file);
        var worker = source.IndexOf("CostTabRevisionPolicy.ReadConfirmedSnapshot(contract,", StringComparison.Ordinal);
        Assert.True(worker >= 0);
        Assert.Contains(receipt + ", writtenSince, () => SqlServerDatabase.Revision(conn)", source[worker..]);
        Assert.Contains("() => SqlServerDatabase.ReadCellWriteBaseline(conn, null, contract)", source[worker..]);
        Assert.Contains("?? throw new InvalidOperationException", source[worker..]);
        Assert.Equal(1, Count(source, "ReconcilePublishedDocument("));
        Assert.Contains("if (observed.Independent) undo?.ReconcilePublishedDocument(contract, observed.Baseline);", source);
        Assert.Equal(2, Count(source, "Independent: accepted.Independent"));
        if (file == "EstimateView.CostTabQueue.cs")
        {
            Assert.Contains("if (!await ConfirmCostUndoHeadAsync(connection, contract, revision, historyHead) &&\n" +
                "                    AcceptedCostWriteCurrent(contract, connection, undo))\n" +
                "                    undo?.Forget(contract);", source.Replace("\r\n", "\n"));
        }
        else
        {
            Assert.Contains("if (!await ConfirmCostUndoHeadAsync(connection, contract, revision, historyHead))", source);
            Assert.Contains("undo?.Forget(contract);", source);
        }
        Assert.Contains("RecordFailedCostEdits(", source);
        Assert.Contains("knownRejected: ex is CostTabWriteRejected", source);
        var recorded = source.IndexOf("writtenSince ??= before;", StringComparison.Ordinal);
        Assert.True(recorded >= 0 && recorded < worker);
        Assert.Contains("acknowledged = true;", source[..recorded]);
        Assert.Equal(1, Count(source, "writtenSince ??= before;"));
    }

    [Fact]
    public void SharedFenceReadsDataAndBaselineBeforeCheckingRevisionAndEvidence()
    {
        var policy = ReadApp("../GmcSmeta.Core/Db/CostTabRevisionPolicy.cs");
        var read = policy.IndexOf("var data = projected.Success ? projected.Data : readData();", StringComparison.Ordinal);
        var baseline = policy.IndexOf("var baseline = reuse ? committed : readBaseline();", StringComparison.Ordinal);
        var fence = policy.IndexOf("if (head != readRevision()) continue;", StringComparison.Ordinal);
        var unchanged = policy.IndexOf("var unchanged = head == expected || committed?.MatchesDocument(baseline) == true;", StringComparison.Ordinal);
        var evidence = policy.IndexOf("committed?.AcceptsIndependentReadback(writtenSince, baseline) != true)) break;", StringComparison.Ordinal);
        var publish = policy.IndexOf("return new(data, baseline, head, !unchanged);", StringComparison.Ordinal);
        Assert.True(read >= 0 && baseline > read && fence > baseline &&
            unchanged > fence && evidence > unchanged && publish > evidence);
        Assert.Contains("baseline.ContractId != contractId", policy);
        Assert.Contains("committed.Snapshot.IsSqlReadback", policy);
        var materials = ReadApp("EstimateView.CostTabQueue.cs");
        Assert.Contains("projectCommitted:", materials);
        Assert.Contains("SqlServerCostSummary.TryMaterialsFromPublishedBaseline(baseline, contract,", materials);
        Assert.Contains("typeof(T) == typeof(CostMaterialsData)", materials);
    }

    [Fact]
    public void SharedFailureDrainKeepsUnknownCommitAndUndoEvidence()
    {
        var source = ReadApp("EstimateView.CostTabQueue.cs");
        Assert.Contains("var inFlight = ReferenceEquals(pending, writing);", source);
        Assert.Contains("var committed = inFlight && acknowledged;", source);
        Assert.Contains("inFlight && sqlStarted && !knownRejected, error.Message", source);
        Assert.Contains("completion(pending).TrySetResult(committed);", source);
        Assert.Contains("current.Equals(historyHead)", source);
        Assert.Contains("catch { return false; }", source);
        Assert.Contains("knownRejected: ex is CostTabWriteRejected or System.Data.DBConcurrencyException",
            ReadApp("EstimateView.CostSummary.Queue.cs"));
    }

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0;
             at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    private static string ReadApp(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null &&
            !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file))
            .Replace("\r\n", "\n");
    }
}

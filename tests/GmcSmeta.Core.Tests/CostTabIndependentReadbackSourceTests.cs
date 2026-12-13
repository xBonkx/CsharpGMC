namespace GmcSmeta.Core.Tests;

/// <summary>
/// Both cost-tab queues publish a colleague's independent cells with the confirmed write
/// only through the evidence rule, reconcile Undo with that read, and keep the former
/// full-readback path for everything else.
/// </summary>
public sealed class CostTabIndependentReadbackSourceTests
{
    [Theory]
    [InlineData("EstimateView.CostSummary.Queue.cs", "committedBaseline", "baseline")]
    [InlineData("EstimateView.CostTabQueue.cs", "receiptBaseline", "freshBaseline")]
    public void QueuesAcceptOnlyTheProvenIndependentReadbackAndReconcileUndo(
        string file, string receipt, string read)
    {
        var source = ReadApp(file);
        var worker = source.IndexOf("if (head != SqlServerDatabase.Revision(conn)) continue;", StringComparison.Ordinal);
        Assert.True(worker >= 0);
        var tail = source[worker..];
        // The unchanged document keeps its former rule; the newer one needs the evidence rule.
        var accept = tail.IndexOf("if (" + read + " is null || (!unchanged &&", StringComparison.Ordinal);
        var rule = tail.IndexOf(receipt + "?.AcceptsIndependentReadback(writtenSince, " + read + ") != true)) break;", StringComparison.Ordinal);
        Assert.True(accept >= 0 && rule > accept);
        var unchanged = tail.IndexOf("var unchanged = head == ", StringComparison.Ordinal);
        Assert.True(unchanged >= 0 && unchanged < accept);
        Assert.Contains("?.MatchesDocument(" + read + ") == true;", tail[unchanged..accept]);
        // Only an accepted independent image reconciles the history; the failure path is unchanged.
        Assert.Equal(1, Count(source, "ReconcilePublishedDocument("));
        Assert.Contains("if (observed.Independent) undo?.ReconcilePublishedDocument(contract, observed.Baseline);", source);
        Assert.Equal(2, Count(source, "Independent: !unchanged"));
        Assert.Contains("if (!historyConfirmed) undo?.Forget(contract);", source);
        // The first before-image of the drain is captured after a confirmed write only.
        var recorded = source.IndexOf("writtenSince ??= before;", StringComparison.Ordinal);
        Assert.True(recorded >= 0 && recorded < worker);
        Assert.Contains("acknowledged = true;", source[..recorded]);
        Assert.Equal(1, Count(source, "writtenSince ??= before;"));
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

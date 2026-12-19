namespace GmcSmeta.Core.Tests;

public sealed class ScopedAreaWpfRoutingTests
{
    private static string ReadApp(string file)
    {
        for (var root = new DirectoryInfo(AppContext.BaseDirectory); root is not null; root = root.Parent)
        {
            var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
            if (Directory.Exists(app)) return File.ReadAllText(Path.Combine(app, file));
        }
        throw new DirectoryNotFoundException("GmcSmeta.App");
    }

    [Fact]
    public void NormalAreaButtonsSplitAtTheGrantedScopedRoute()
    {
        var buttons = ReadApp("EstimateView.AreaCollapse.cs");
        Assert.Contains("if (_scopedReadNonce is not null) _ = CollapseScopedAreaBySystemAsync();", buttons);
        Assert.Contains("if (_scopedReadNonce is not null) _ = ExpandOwnScopedAreaAsync();", buttons);
        Assert.Contains("else TransformArea(whole: false)", buttons);
        Assert.Contains("else ExpandArea(null)", buttons);
        Assert.Contains("TransformArea(whole: true, rectangularOnly: true)", buttons);
    }

    [Fact]
    public void ScopedModalUsesPublishedOwnerAndNeverReplaysTheMutationToRecoverReceipt()
    {
        var route = ReadApp("EstimateView.ScopedArea.cs");
        var common = ReadApp("EstimateView.ScopedDiscount.cs");
        Assert.Contains("ReferenceEquals(area.Displayed, snapshot)", route);
        Assert.Contains("ReferenceEquals(area.Cursor, _scopedCursor)", route);
        Assert.Contains("visit == _scopedEstimateVisit", route);
        Assert.Contains("stageVisit == _inlineStagesVersion", route);
        Assert.Contains("ownerBeforeAdmission: owner", route);
        Assert.Contains("Current() && OwnAreaHistoryStepCurrent", route);
        Assert.Contains("ReadScopedAreaProjection(conn, tx, nonce, document", common);
        Assert.Contains("AttachCommittedIds(conn, tx, confirmed, token)", route);
        Assert.Contains("command.MatchesReadback(inspection, hydrated)", route);
        Assert.DoesNotContain("ExecutePrepared(", route);
        Assert.DoesNotContain("SqlServerDatabase.CollapseArea(", route);
        Assert.DoesNotContain("SqlServerDatabase.ExpandArea(", route);
        Assert.Contains("ReconcileOwnedSchema32(connectionString, nonce, pending.Command.Intent)", common);
    }

    [Fact]
    public void ScopedHistoryHydratesOnlyItsMatchingConfirmedStep()
    {
        var route = ReadApp("EstimateView.ScopedArea.cs");
        var common = ReadApp("EstimateView.ScopedDiscount.cs");
        Assert.Contains("PrepareOwnExpand(previous.Result", route);
        Assert.Contains("PrepareOwnRedo(previous.Result", route);
        Assert.Contains("ReferenceEquals(last.Command, pending)", route);
        Assert.Contains("history[^1] = (last.Command, hydrated)", route);
        Assert.Contains("if (pending.Command.Adapter is SqlAreaBySystemCommand)", common);
        Assert.Contains("PublishScopedAreaReadback(loaded.Area", common);
    }
}

namespace GmcSmeta.Core.Tests;

public sealed class OwnedKs3PreviousGroupSourceTests
{
    [Fact]
    public void PreviousRowOpensTheExactGroupThroughTheExistingReadOnlyRouteRegardlessOfSignature()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));

        Assert.Contains("MouseDoubleClick=\"PreviousGrid_DoubleClick\"", Source("KsGroupReportWindow.xaml"));
        var view = Source("KsGroupReportWindow.xaml.cs");
        Assert.Contains("var history=requiredHistory?.ToArray()", view);
        Assert.Contains("!package.Report.Acts.SequenceEqual(history)", view);
        Assert.Contains("historyInspection:history is not null", view);
        Assert.Contains("!_historyInspection && !_closed && !_exportInProgress", view);
        Assert.Contains("var openOwnedFill = !_historyInspection && IsSavedGroup", view);
        var report = view.Split("private void PreviousGrid_DoubleClick(", StringSplitOptions.None)[1]
            .Split("private void History_Changed", StringSplitOptions.None)[0];
        Assert.Contains("package.Report.Previous.Any(row => ReferenceEquals(row, previous))", report);
        Assert.Contains("ItemsControl.ContainerFromElement(PreviousGrid, source)", report);
        Assert.Contains("!IsSavedGroup || !IsEmbeddedInstalled", report);
        Assert.Contains("OpenOwnedPreviousGroup is not { } open", report);
        Assert.Contains("!open(package, previous)", report);

        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("expectedAgreementId:scope.LegalAgreementId, requiredHistory:requiredHistory", tree);
        Assert.Contains("if (requiredHistory is null) report.TryOwnedGroupActions", tree);
        var previous = tree.Split("report.OpenOwnedPreviousGroup =", StringSplitOptions.None)[1]
            .Split("report.OpenOwnedReadOnlyAct =", StringSplitOptions.None)[0];
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor) && CoversOwnedLaunch(package.ReadCursor)", previous);
        Assert.Contains("IsCompletedContinuationOf(_scopedOverviewFeedCursor ?? cursor)", previous);
        Assert.Contains("SqlServerKsContractScope.MatchesGroupWrite(scope, package.Scope)", previous);
        Assert.Contains("g.Key == previous.Key", previous);
        Assert.Contains("(g.Signed || g.Date == previous.Date && g.Total == previous.Gross)", previous);
        Assert.Contains("OpenGroupKs3(history.Key, sourceDocumentId:report.SourceDocumentId, requiredHistory:history.Acts)", previous);
        Assert.DoesNotContain("TryOwnedGroupActions = ", previous);
        Assert.DoesNotContain("InitialExport =", previous);
        Assert.Contains("TryOpenOwnedAct(requested, cursor, key, lines, printCursor)", tree);
        Assert.Contains("FromTree: shownReportCursor is null", Source("AllContractActsWindow.Selection.cs"));
        var workspace = Source("ContractActsWorkspace.OwnedKs2.cs");
        Assert.Contains("if (target.FromTree && target.ReportLines is null", workspace);
        Assert.Contains("await editor.BindOwnedLinkedSchema32ReadOnlyAsync", workspace);
    }
}

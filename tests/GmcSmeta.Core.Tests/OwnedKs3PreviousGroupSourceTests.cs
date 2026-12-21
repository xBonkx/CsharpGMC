namespace GmcSmeta.Core.Tests;

public sealed class OwnedKs3PreviousGroupSourceTests
{
    [Fact]
    public void PreviousRowOpensTheExactSignedGroupThroughTheExistingReadOnlyRoute()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));

        Assert.Contains("MouseDoubleClick=\"PreviousGrid_DoubleClick\"", Source("KsGroupReportWindow.xaml"));
        var view = Source("KsGroupReportWindow.xaml.cs");
        Assert.Contains("!package.Report.Acts.SequenceEqual(requiredSignedHistory) || package.Report.Acts.Any(a => !a.Signed)", view);
        var report = view.Split("private void PreviousGrid_DoubleClick(", StringSplitOptions.None)[1]
            .Split("private void History_Changed", StringSplitOptions.None)[0];
        Assert.Contains("package.Report.Previous.Any(row => ReferenceEquals(row, previous))", report);
        Assert.Contains("ItemsControl.ContainerFromElement(PreviousGrid, source)", report);
        Assert.Contains("!IsSavedGroup || !IsEmbeddedInstalled", report);
        Assert.Contains("OpenOwnedPreviousGroup is not { } open", report);
        Assert.Contains("!open(package, previous)", report);

        var tree = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("expectedAgreementId:scope.LegalAgreementId, requiredSignedHistory:requiredSignedHistory", tree);
        Assert.Contains("if (requiredSignedHistory is null) report.TryOwnedGroupActions", tree);
        var previous = tree.Split("report.OpenOwnedPreviousGroup =", StringSplitOptions.None)[1]
            .Split("report.OpenOwnedReadOnlyAct =", StringSplitOptions.None)[0];
        Assert.Contains("ReferenceEquals(cursor, _scopedCursor) && CoversOwnedLaunch(package.ReadCursor)", previous);
        Assert.Contains("IsCompletedContinuationOf(_scopedOverviewFeedCursor ?? cursor)", previous);
        Assert.Contains("SqlServerKsContractScope.MatchesGroupWrite(scope, package.Scope)", previous);
        Assert.Contains("g.Signed && g.Key == previous.Key", previous);
        Assert.Contains("OpenGroupKs3(history.Key, sourceDocumentId:report.SourceDocumentId, requiredSignedHistory:history.Acts)", previous);
        Assert.DoesNotContain("TryOwnedGroupActions = ", previous);
        Assert.DoesNotContain("InitialExport =", previous);
    }
}

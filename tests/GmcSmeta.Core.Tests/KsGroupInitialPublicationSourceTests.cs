namespace GmcSmeta.Core.Tests;

public sealed class KsGroupInitialPublicationSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void OneShotOwnedReportStartsOnVisibleVisitAndNeverPublishesAnOlderVisit()
    {
        var source = Source("KsGroupReportWindow.xaml.cs");
        Assert.Contains("if (_closed || _initialReadStarted || !IsLoaded || IsScopedReadOnly && !IsVisible) return;", source);
        Assert.Contains("(!IsScopedReadOnly || IsVisible && visit == _visibilityGeneration)", source);
        Assert.Contains("return CurrentView();", source);
    }

    [Fact]
    public void StagedRowsAndCommandsAreNotAuthorityUntilTerminalSourceAndFloorProof()
    {
        var source = Source("KsGroupReportWindow.xaml.cs");
        var files = source.IndexOf("private async void Excel_Click", StringComparison.Ordinal);
        var initial = source[..files];
        Assert.Contains("ReferenceEquals(ActGrid.ItemsSource, actsSource)", initial);
        Assert.Contains("ReferenceEquals(PreviousGrid.ItemsSource, previousSource)", initial);
        Assert.Contains("OpeningGridRows.BindReadOnly(ActGrid, r.Acts, CanContinue", initial);
        Assert.Contains("OpeningGridRows.BindReadOnly(PreviousGrid, r.Previous, CanContinue", initial);
        Assert.Contains("await Task.WhenAll(actsPaint, previousPaint)", initial);
        Assert.Contains("actsSource is null || previousSource is null || !CanContinue()", initial);
        var controls = initial.IndexOf("SetExportButtons(true, CanPublish, package)", StringComparison.Ordinal);
        var authority = initial.IndexOf("_package=package;", StringComparison.Ordinal);
        Assert.True(controls >= 0 && authority > controls);
        Assert.Contains("return CurrentView();", initial);
        Assert.Contains("!package.ReadCursor!.IsCompletedContinuationOf(_scopedReadFloor!.Invoke())", initial);
    }

    [Fact]
    public void AbortedInitialPresentationRemovesOnlyItsUnpublishedRowsAndCommands()
    {
        var source = Source("KsGroupReportWindow.xaml.cs");
        Assert.Contains("if (IsScopedReadOnly && !committed && !_closed && _package is null)", source);
        Assert.Contains("SetInitialProjectionVisibility(Visibility.Hidden);", source);
        Assert.Contains("ActGrid.ItemsSource = null;", source);
        Assert.Contains("PreviousGrid.ItemsSource = null;", source);
        Assert.Contains("x:Name=\"ReportRowsPanel\"", Source("KsGroupReportWindow.xaml"));
    }
}

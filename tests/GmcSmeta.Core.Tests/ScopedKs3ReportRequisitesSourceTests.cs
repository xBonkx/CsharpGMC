namespace GmcSmeta.Core.Tests;

public sealed class ScopedKs3ReportRequisitesSourceTests
{
    [Fact]
    public void OpenSavedKs3CanViewOnlyItsExactPublishedReportRequisites()
    {
        var source = AppResourceSource.ReadSource("KsGroupReportWindow.xaml.cs");
        var gate = source.Split("private bool CanViewReportRequisites(", StringSplitOptions.None)[1]
            .Split("private void UpdateReportRequisitesCommand(", StringSplitOptions.None)[0];
        Assert.Contains("!IsScopedReadOnly || !IsSavedGroup || !IsEmbeddedInstalled", gate);
        Assert.Contains("!ReferenceEquals(_package, package)", gate);
        Assert.Contains("package.Scope.SelectedDocumentId != _contractId", gate);
        Assert.Contains("d.ObjectId == package.Requisites.ObjectId", gate);
        Assert.Contains("cursor.IsCompletedContinuationOf(floor)", gate);
        var open = source.Split("private void ViewReportRequisites_Click(", StringSplitOptions.None)[1]
            .Split("private void UpdateCardCommands(", StringSplitOptions.None)[0];
        Assert.Contains("FromReportSnapshot(package.Requisites)", open);
        Assert.Contains("visit != _visibilityGeneration || !CanViewReportRequisites(package, owner)", open);
        Assert.DoesNotContain("Async", open);
    }

    [Fact]
    public void ReportSnapshotDoesNotReadOrExposeAnyWriter()
    {
        var source = AppResourceSource.ReadSource("KsRequisitesWindow.xaml.cs");
        var open = source.Split("private KsRequisitesWindow(SqlServerKsRequisites.Values report)", StringSplitOptions.None)[1]
            .Split("private async void OnLoaded(", StringSplitOptions.None)[0];
        Assert.Contains("SetFieldsReadOnly();", open);
        Assert.Contains("DisplayValues(report);", open);
        Assert.Contains("SaveButton.Visibility = UndoSitePartButton.Visibility = Visibility.Collapsed;", open);
        Assert.DoesNotContain("Loaded +=", open);
        Assert.DoesNotContain("_loaded =", open);
        Assert.Contains("if (_reportSnapshotOnly) return;", source.Split("private async void Save_Click(", StringSplitOptions.None)[1]);
    }
}

namespace GmcSmeta.Core.Tests;

public sealed class KsEmbeddedRoutesSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Fact]
    public void OverviewPassesExactSourceAndActToExistingEditor()
    {
        var overview = Source("AllContractActsWindow.xaml.cs");
        Assert.Contains("_scope.Documents.Any(document => document.Id == act.ContractId)", overview);
        Assert.Contains("open(this, act);", overview);
        Assert.DoesNotContain("new ActsWindow(", overview);
        var host = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("var sourceId = checked((int)act.ContractId);", host);
        Assert.Contains("EmbeddedEditor.TryBindOverviewAct(_connectionString, sourceId, act.SourceName, act.Id)", host);
        Assert.Contains("!ReferenceEquals(_allActs, overview)", host);
        Assert.Contains("EmbeddedEditor.HasCacheActivity", host);
        Assert.Contains("var contractId = _contractId;", host); // summary retains original source
        Assert.Contains("ActSourceText.Text = act.SourceName;", host);
        var editor = Source("ActsEditorView.xaml.cs");
        Assert.Contains("_actLoadRequired || HasCacheActivity", editor);
        Assert.Contains("BindDocument(connectionString, contractId, title, actId, exactAct: true)", editor);
        var loader = Source("ActsEditorView.Loading.cs");
        Assert.Contains("var exactRequested = _exactOverviewActId == requested;", loader);
        var guard = loader.IndexOf("if (exactRequested && !acts.Any(a => a.Id == requestedId))", StringComparison.Ordinal);
        var fallback = loader.IndexOf("KsWorkspaceProjection.ResolveActId(acts, requestedId)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && fallback > guard);
    }

    [Fact]
    public void GroupReportUsesExistingControlAndCancelsWhenLeavingHost()
    {
        var export = Source("ActsEditorView.Export.cs");
        Assert.Contains("new KsGroupReportWindow(_connectionString, _contractId, key, expectedRevision, memberActId: memberActId)", export);
        Assert.Contains("open(this, report);", export);
        Assert.DoesNotContain("host.ShowDialog()", export);
        var host = Source("ContractActsWorkspace.GroupReport.cs");
        Assert.Contains("EditorGroupHost.Content = report;", host);
        Assert.Contains("report.Dispose();", host);
        Assert.Contains("EmbeddedEditor.Visibility = Visibility.Visible;", host);
        Assert.Contains("EmbeddedEditor.RefreshOnTabReturn();", host);
        var workspace = Source("ContractActsWorkspace.xaml.cs");
        Assert.Contains("GroupReportRequested += (_, report) => ShowEditorGroupReport(report)", workspace);
        Assert.Contains("Unloaded += (_, _) => { CloseEditorGroupReport(refresh: false);", workspace);
        Assert.Contains("if (progress)", workspace);
        Assert.Contains("CloseEditorGroupReport(refresh: false);", workspace);
        Assert.Contains("x:Name=\"EditorGroupHost\"", Source("ContractActsWorkspace.xaml"));
    }
}

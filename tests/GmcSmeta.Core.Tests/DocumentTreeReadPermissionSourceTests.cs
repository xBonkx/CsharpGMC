namespace GmcSmeta.Core.Tests;

public sealed class DocumentTreeReadPermissionSourceTests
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
    public void ReadCommandsDoNotRequirePilotButWriteCommandsDo()
    {
        var code = Source("MainWindow.xaml.cs");
        var start = code.IndexOf("private void NavigationTree_ContextMenuOpening", StringComparison.Ordinal);
        var end = code.IndexOf("private TreeViewItem? NavigationNodeUnderMouse", start, StringComparison.Ordinal);
        var menu = code[start..end];
        Assert.Contains("bool CanWriteMenu() => MenuCurrent() && SqlWritesEnabled", menu);
        Assert.Contains("if (CanWriteMenu()) RunDocumentCommand(action)", menu);
        Assert.Contains("RunDocumentCommand(() => ExportEstimate(doc))", menu);
        Assert.Contains("RunDocumentCommand(() => OpenHistory(doc.Id))", menu);
        Assert.Contains("RunDocumentWrite(() => OpenActs(doc))", menu);
        Assert.Contains("activeWrite && (doc.Kind is \"main\" or \"dop\")", menu);
    }

    [Fact]
    public void OrdinaryKpTreeMenuHidesContractWorkspacesAndEditorDuplicates()
    {
        var code = Source("MainWindow.xaml.cs");
        var start = code.IndexOf("else if (target is { Tag: DocRow doc })", StringComparison.Ordinal);
        var end = code.IndexOf("menu.PlacementTarget =", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var menu = code[start..end];
        Assert.Contains("var compactKp = doc.Kind == \"kp\" && !doc.IsStage && !doc.StageRest;", menu);
        Assert.Contains("if (contractWorkspace)\n            {", menu.Replace("\r\n", "\n"));
        var gate = menu.IndexOf("if (contractWorkspace)", StringComparison.Ordinal);
        var files = menu.IndexOf("AddDocumentFileMenu", StringComparison.Ordinal);
        Assert.True(gate >= 0 && files > gate);
        var workspace = menu[gate..files];
        Assert.Contains("OpenProcurement(doc)", workspace);
        Assert.Contains("OpenShipments(doc)", workspace);
        Assert.Contains("OpenActs(doc)", workspace);
        Assert.DoesNotContain("TransferRates(doc)", menu);
        Assert.Equal(2, menu.Split("if (!compactKp)").Length - 1);
        Assert.Contains("if (!compactKp || doc.IsKpArchived)", menu);
        Assert.Contains("ToggleKpArchive(doc)", menu);
        Assert.Contains("if (!doc.IsKpArchived)", menu);
        Assert.Contains("RunDocumentWrite(() => DeleteSqlServerContractFlow(doc))", menu);
        Assert.Contains("RunDocumentCommand(() => ExportEstimate(doc))", menu);
        var editor = Source("EstimateView.DocumentActions.cs");
        foreach (var route in new[] { "TransferRates_Click", "ToggleInlineStages_Click", "CompareDocs_Click",
            "ShowHistory_Click", "EditTitle_Click" })
            Assert.Contains(route, editor);
    }

    [Fact]
    public void StageRouteValidatesFullParentAndDoesNotFallbackToUnrelatedDocument()
    {
        var code = Source("MainWindow.SqlServer.cs");
        Assert.Contains("fullId != (doc.StageOf ?? doc.Id)", code);
        Assert.Contains("!DocumentMatchesServer(full, captured.Revision)", code);
        Assert.Contains("!CanStartDocumentMutation(full)", code);
        Assert.Equal(3, code.Split("if (!CanOpenContractWorkspace(doc)) return;").Length - 1);
    }

    [Fact]
    public void ExportsRejectChangedMetadataAndPendingWrites()
    {
        var export = Source("MainWindow.ContractExport.cs");
        Assert.Contains("!CanStartDocumentMutation(doc) || !DocumentLocallyCurrent(doc)", export);
        Assert.Contains("Equals(DocumentMetadata(expected), DocumentMetadata(snapshot.Header))", export);
        var simple = Source("MainWindow.SqlServer.cs");
        Assert.Contains("!DocumentMatchesServer(doc, revision)", simple);
        Assert.Contains("Данные изменились во время чтения сметы", simple);
        var scoped = simple[simple.IndexOf("private async void ExportEstimate", StringComparison.Ordinal)..
            simple.IndexOf("private void OpenProcurement", StringComparison.Ordinal)];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", scoped);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, token, displayed)", scoped);
        Assert.Contains("Workspace.ReadDocumentMetadata(conn, doc.Id, token, tx)", scoped);
        Assert.Contains("EstimateReader.LoadSqlAsync(conn, doc.Id, token, tx, includeDiscount: true)", scoped);
        Assert.Contains("if (!DocumentFileRouteCurrent(route) || !CanStartDocumentMutation(doc)", scoped);
        Assert.True(scoped.IndexOf("if (!DocumentFileRouteCurrent(route) || !CanStartDocumentMutation(doc)", StringComparison.Ordinal) <
            scoped.IndexOf("XlsxExport.Save", StringComparison.Ordinal));
    }
}

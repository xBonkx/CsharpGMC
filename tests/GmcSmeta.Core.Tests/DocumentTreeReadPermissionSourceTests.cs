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
        var factory = code.IndexOf("internal ContextMenu BuildNavigationContextMenu(TreeViewItem? target)", StringComparison.Ordinal);
        Assert.True(factory >= 0);
        Assert.Contains("var menu = BuildNavigationContextMenu(target);", code[..factory]);
        Assert.Contains("ContextMenuTarget.OpenRowMenu(keyboard ? target! : NavigationTree, e, menu);", code[..factory]);
        var start = code.IndexOf("else if (target is { Tag: DocRow doc })", factory, StringComparison.Ordinal);
        var end = code.IndexOf("private TreeViewItem? NavigationNodeUnderMouse", start, StringComparison.Ordinal);
        Assert.True(start >= factory && end > start);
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
        Assert.Contains("if (!doc.IsKpArchived || menuNonce is not null) AddDocumentFileMenu(menu, doc, ValidDocumentTarget);", menu);
        Assert.Contains("if (archiveReadOnly && (doc.Kind != \"kp\" || route is not { Nonce: not null, Cursor.IsPartial: false })) return;", code);
        Assert.Contains("if (current?.IsCompletedContinuationOf(route.Cursor) != true) return;", code);
        Assert.Contains("expectedObjectId: doc.ObjectId, displayed: floor,", code);
        Assert.Contains("pinnedReadOnly: archiveReadOnly", code);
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
        var ownedStart = scoped.IndexOf("if (route.Nonce is { } nonce)", StringComparison.Ordinal);
        var legacyStart = scoped.IndexOf("var revision = SqlServerDatabase.Revision(_serverConn);", StringComparison.Ordinal);
        Assert.True(ownedStart >= 0 && legacyStart > ownedStart);
        var owned = scoped[ownedStart..legacyStart];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", owned);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, token, displayed)", owned);
        Assert.Contains("Workspace.ReadDocumentMetadata(conn, doc.Id, token, tx)", owned);
        Assert.Contains("EstimateReader.LoadSqlAsync(conn, doc.Id, token, tx, includeDiscount: true)", owned);
        Assert.Contains("return (Projection: ReadProjection(conn, tx, token), Cursor: cursor,", owned);
        Assert.Contains("ReadKinds: SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, token)", owned);
        Assert.Contains("renderedKinds = snapshot.ReadKinds;", owned);
        Assert.Contains("validatedCursor = await RequireOwnedKpExportCurrentAsync(connection, nonce, renderedCursor,", owned);
        Assert.Contains("renderedCursor = snapshot.Cursor;", owned);
        Assert.Contains("live?.IsCompletedContinuationOf(displayed) != true", owned);
        Assert.Contains("renderedCursor.IsCompletedContinuationOf(live)", owned);
        Assert.Contains("!DocumentFileRouteCurrent(route) || !ReferenceEquals(page, PageHost.Content)", owned);
        Assert.Contains("mode != CurrentMode || !CanStartDocumentMutation(doc) || !DocumentLocallyCurrent(doc)", owned);
        Assert.Contains("await ContractDocumentSave.XlsxAsync", owned);
        Assert.Contains("}, System.Threading.CancellationToken.None, IsCurrent, RequireFresh);", owned);
        Assert.Contains("return;", owned);
        Assert.DoesNotContain("SqlServerDatabase.Revision", owned);
        Assert.DoesNotContain("ReadLegacyRevision", owned);
        Assert.DoesNotContain("XlsxExport.Save", owned);
        Assert.Contains("FillEstimateExport(sheet, snapshot.Projection.Estimate)", owned);
        Assert.Contains("FillEstimateExport(sheet, legacyEstimate)", scoped[legacyStart..]);
    }
}

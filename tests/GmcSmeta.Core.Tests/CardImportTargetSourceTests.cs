namespace GmcSmeta.Core.Tests;

public sealed class CardImportTargetSourceTests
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
    public void CardPdfAndFileCommandsRejectPreviousPageOrDocument()
    {
        var code = Source("MainWindow.xaml.cs");
        // The common modal read-owner predicate replaced the inline guard:
        // route + captured mode + exact card, with no visual-state dependency after the modal opens.
        var owner = code[code.IndexOf("private bool AttachmentReadOwnerCurrent(", StringComparison.Ordinal)..
            code.IndexOf("private void AddDocumentFileMenu(", StringComparison.Ordinal)];
        Assert.Contains("DocumentFileRouteCurrent(route) && mode == CurrentMode &&", owner);
        Assert.Contains("(cardOwner ? CardDocumentCurrent(doc) : _docs.Any(current => current.Id == doc.Id && Equals(current, doc)))", owner);
        var card = code[code.IndexOf("private bool CardDocumentCurrent(", StringComparison.Ordinal)..
            code.IndexOf("private async void CardSignedPdf_Click(", StringComparison.Ordinal)];
        Assert.Contains("!_objectCardTransitionPending && ReferenceEquals(PageHost.Content, ObjectPage)", card);
        Assert.Contains("_selectedObject?.Id == doc.ObjectId", card);
        Assert.Contains("_objects.Any(row => Equals(row, _selectedObject))", card);
        Assert.Contains("_docs.Any(current => Equals(current, doc))", card);
        Assert.Contains("sender is Button { Tag: int id, IsLoaded: true }", card);
        Assert.Contains("(doc.Kind is \"main\" or \"dop\")", card);
        Assert.Contains("CardDocumentCurrent(doc)) : null;", card);

        var direct = code[code.IndexOf("private async void CardSignedPdf_Click(", StringComparison.Ordinal)..
            code.IndexOf("private void CardSignedPdfMenu_Click(", StringComparison.Ordinal)];
        Assert.Contains("CardFileTarget(sender) is { } doc", direct);
        Assert.Contains("CaptureDocumentFileRoute(connection) is { } route", direct);
        Assert.Contains("var mode = CurrentMode;", direct);
        Assert.Contains("await AttachmentWindow.OpenSignedAsync(this, route.Connection, doc.Id, doc.Title, () =>", direct);
        Assert.Contains("AttachmentReadOwnerCurrent(route, doc, mode, cardOwner: true),", direct);

        var split = code[code.IndexOf("private void CardSignedPdfMenu_Click(", StringComparison.Ordinal)..
            code.IndexOf("private void CardFiles_Click(", StringComparison.Ordinal)];
        Assert.Contains("CardFileTarget(sender) is not { } doc", split);
        Assert.Contains("CaptureDocumentFileRoute(connection) is not { } route", split);
        Assert.Contains("var mode = CurrentMode;", split);
        Assert.Contains("bool ReadTarget() => AttachmentReadOwnerCurrent(route, doc, mode, cardOwner: true);", split);
        Assert.Contains("if (button.IsLoaded && ReadTarget())", split);
        Assert.Contains("readAdmission: ReadTarget", split);
        Assert.Contains("new MenuItem { Header = \"Добавить / выбрать подписанный PDF…\" }", split);

        var files = code[code.IndexOf("private void CardFiles_Click(", StringComparison.Ordinal)..
            code.IndexOf("private void DocumentCard_Click(", StringComparison.Ordinal)];
        Assert.Contains("CardFileTarget(sender) is { } doc", files);
        Assert.Contains("CaptureDocumentFileRoute(connection) is { } route && DocumentFileRouteCurrent(route)", files);
        Assert.Contains("var mode = CurrentMode;", files);
        Assert.Contains("bool ReadTarget() => AttachmentReadOwnerCurrent(route, doc, mode, cardOwner: true);", files);
        Assert.Contains("readAdmission: ReadTarget", files);

        Assert.Contains("button.IsLoaded && button.IsVisible && button.IsEnabled", code);
        Assert.Contains("Equals(button.Tag, id) && mode == CurrentMode && CardDocumentCurrent(target)", code);
    }

    [Fact]
    public void NewDocumentImportUsesFreshActiveObjectMetadataAndRejectsMissingPreferredTarget()
    {
        var code = Source("MainWindow.ExcelImport.cs");
        Assert.Contains("preferredObjectId is not null && preferred is null", code);
        Assert.Contains("!objects.Any(obj => Equals(obj, preferred))", code);
        Assert.Contains("freshDocuments = Workspace.ReadAllDocumentMetadata(conn)", code);
        Assert.DoesNotContain("Режим импорта Excel", code);
        Assert.Contains("preview.ShowDialog() != true || !ContextCurrent() || !await FileCurrentAsync()", code);
        var existing = Source("EstimateView.SpecificationUpdate.cs");
        Assert.Contains("baseline.MatchesDocument(plan.DocumentBaseline)",existing);
        Assert.Contains("!PreviewCurrent() || plan.ContractId != _contractId || !sameDocument",existing);
        Assert.Contains("expected => expected == revision",existing);
        Assert.Contains("TargetCurrent,",existing);
        Assert.Contains("ReferenceEquals(document, _doc)",existing);
        Assert.Contains("ReferenceEquals(displayed, _scopedCursor)",existing);
    }

    [Fact]
    public void ObjectPropertyDialogUsesCapturedRevisionAndMode()
    {
        var code = Source("MainWindow.SqlServer.cs");
        Assert.Contains("captured?.Revision ?? SqlServerDatabase.Revision(_serverConn)", code);
        Assert.Contains("revision != SqlServerDatabase.Revision(_serverConn)", code);
        Assert.Contains("connection != _sqlConnectionString || mode != CurrentMode", code);
    }
}

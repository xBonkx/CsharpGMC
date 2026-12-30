using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class ActMenuSourceTests
{
    [Fact]
    public void ThreePurposeMenusKeepAllHandlersAndSharedIcons()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ActsEditorView.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine(app, "ActsEditorView.xaml"));
        var code = File.ReadAllText(Path.Combine(app, "ActsEditorView.xaml.cs"));
        var expected = new (string Click, string Name, string Glyph)[]
        {
            ("ExportAct_Click", "ExportActMenuItem", "Download"),
            ("FillRest_Click", "FillRestButton", "Check"),
            ("CloseSections_Click", "CloseSectionsMenuItem", "Layers"),
            ("ClearSelected_Click", "ClearButton", "X"),
            ("PreSignCheck_Click", "PreSignMenuItem", "Alert"),
            ("ExportVor_Click", "VorMenuItem", "Download"),
            ("ExportAll_Click", "ExportAllMenuItem", "Download"),
            ("AddExtra_Click", "ExtraMenuItem", "Plus"),
            ("DeleteAct_Click", "DeleteActMenuItem", "Trash"),
            ("ActDiscount_Click", "ActDiscountMenuItem", "Edit"),
            ("SectionAmounts_Click", "SectionAmountsMenuItem", "Layers"),
            ("FillIssued_Click", "IssuedMenuItem", "Upload"),
            ("FillAllRest_Click", "RestAllMenuItem", "Check"),
        };
        foreach (var (click, name, glyph) in expected)
        {
            var item = Assert.Single(document.Descendants(wpf + "MenuItem")
                .Where(e => (string?)e.Attribute("Click") == click));
            Assert.Equal(name, (string?)item.Attribute(xaml + "Name"));
            Assert.Null(item.Attribute("Foreground"));
            Assert.Contains("ContextMenuIcons.Set(" + name + ", \"" + glyph + "\"", code);
        }
        Assert.Contains("ContextMenuIcons.Set(DeleteActMenuItem, \"Trash\", danger: true);", code);
        Assert.Contains("DeleteActMenuItem.IsEnabled = !_signed && !_contractLocked;", code);
        Assert.Contains("ExtraMenuItem.IsEnabled = !_signed && !_contractLocked;", code);
        Assert.Contains("IssuedMenuItem.IsEnabled = !_signed && !_contractLocked;", code);
        var menus = document.Descendants(wpf + "ContextMenu")
            .Where(e => (string?)e.Attribute("Opened") == "ActMoreMenu_Opened").ToArray();
        Assert.Equal(3, menus.Length);
        var items = menus.SelectMany(m => m.Elements(wpf + "MenuItem")).ToArray();
        Assert.Equal(expected.Length + 1, items.Length);
        // Rejected input is retained by its own copy/recovery item, invisible
        // until there is an actual rejected draft to inspect.
        var recovery = Assert.Single(items.Where(e => (string?)e.Attribute("Click") == "LastRejectedQuantity_Click"));
        Assert.Equal("LastRejectedQuantity", (string?)recovery.Attribute(xaml + "Name"));
        Assert.Equal("Collapsed", (string?)recovery.Attribute("Visibility"));
        Assert.Contains("LastRejectedQuantity.Visibility=Visibility.Visible;",
            File.ReadAllText(Path.Combine(app, "ActsEditorView.ScopedRecovery.cs")));
        void AssertMenu(string button, params string[] handlers)
        {
            var owner = Assert.Single(document.Descendants(wpf + "Button")
                .Where(e => (string?)e.Attribute(xaml + "Name") == button));
            var menu = Assert.Single(owner.Descendants(wpf + "ContextMenu"));
            Assert.Equal(handlers, menu.Elements(wpf + "MenuItem").Select(e => (string?)e.Attribute("Click")));
            Assert.Equal("HeaderMore_Click", (string?)owner.Attribute("Click"));
        }
        AssertMenu("CloseVolumesButton", "FillRest_Click", "CloseSections_Click", "FillIssued_Click",
            "FillAllRest_Click", "ClearSelected_Click");
        AssertMenu("SaveButton", "ExportAct_Click", "ExportVor_Click", "ExportAll_Click");
        AssertMenu("MoreButton", "LastRejectedQuantity_Click", "PreSignCheck_Click", "ActDiscount_Click", "SectionAmounts_Click",
            "AddExtra_Click", "DeleteAct_Click");
        Assert.DoesNotContain("BarMore_Click", code);
        Assert.Contains("var ready = IsVisible && target is not null && current is not null && _sheet is not null;", code);
        Assert.Contains("var menuTarget = _scopedReadNonce is null ? CaptureActCommand() : CaptureScopedReadTarget();", code);
        Assert.Contains("IsVisible && IsCurrentReadCommand(menuTarget)", code);
        Assert.Contains("bool CanExecute() => menuTarget.ScopedNonce is null", code);
        Assert.Contains("DeleteActMenuItem.IsEnabled = editable || ScopedDeleteCanSubmit", code);
        Assert.Contains("ExtraMenuItem.IsEnabled = editable || ScopedExtraCanSubmit && scopedExport is not null;", code);
        Assert.Contains("IssuedMenuItem.IsEnabled = editable || scopedExport is not null && CanFillScopedIssued()", code);
        Assert.Contains("IssuedMenuItem.Tag=scopedSnapshot;", code);
        Assert.Contains("await FillScopedIssuedAsync(sender);", code);
        Assert.Contains("RestAllMenuItem.IsEnabled = editable && !manualSections && _totals is not null ||", code);
        Assert.Contains("FillRestButton.IsEnabled = editable && hasSelection ||", code);
        Assert.Contains("ClearButton.IsEnabled=_scopedReadNonce is null ? FillRestButton.IsEnabled",code);
        Assert.Contains("CanRead() && CanClearScopedSelection(menuRows, resolve)",code);
        Assert.Contains("bool CanFill(Func<List<KsBatchPosition>>? resolve = null)", code);
        Assert.Contains("CanRead() && CanFillScopedSelection(menuRows, resolve);", code);
        Assert.Contains("if (CanFill()) FillRest_Click(sender, new RoutedEventArgs());", code);
        Assert.Contains("rest.IsEnabled = CanFill(ResolveOpeningStates);", code);
        Assert.Contains("clear.IsEnabled = CanClear(ResolveOpeningStates)", code);
        Assert.Contains("openingStates ??= SelectedPositionStates(menuRows)", code);
        Assert.Contains("resolve?.Invoke() ?? SelectedPositionStates(rows)", code);
        Assert.Contains("scopedExport is not null && CanFillScopedSelection(ActSelectedRows()", code);
        Assert.Contains("if (!ScopedCanSubmit || ScopedChargeHasPendingInput()) return false;", code);
        Assert.Contains("edits.Count > 0 && edits.All(edit => _scopedInputs!.Quantities.ContainsKey(edit.PositionId))", code);

        Assert.Contains("await ClearScopedMixedAsync(scopedTarget,mixedSheet,scopedSelection,scopedEdits)",code);
        Assert.Contains("ExportActMenuItem.IsEnabled = exportReady && !_exportInProgress;", code);
        Assert.Contains("PreSignMenuItem.IsEnabled = exportReady && !_exportInProgress;", code);
        Assert.Contains("FillRestButton.Tag=ClearButton.Tag=CloseSectionsMenuItem.Tag=RestAllMenuItem.Tag=scopedSnapshot;", code);
        Assert.DoesNotContain("ExportGroupMenuItem", code);
        Assert.DoesNotContain(document.Descendants(wpf + "MenuItem"), e => (string?)e.Attribute("Click") == "ExportGroup_Click");
        var tree = File.ReadAllText(Path.Combine(app, "AllContractActsWindow.ActCommands.cs"));
        Assert.DoesNotContain("Add(\"Открыть КС-2\"", tree);
    }
    [Fact]
    public void AddExtraOwnsOneFlightAcrossModalAndAsyncPreparationUntilTerminalResult()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var code = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ActsEditorView.MoreCommands.cs"));
        var start = code.IndexOf("private async void AddExtra_Click", StringComparison.Ordinal);
        var core = code.IndexOf("private async Task AddExtraCoreAsync", StringComparison.Ordinal);
        Assert.True(start >= 0 && core > start);
        var handler = code[start..core];
        var reject = handler.IndexOf("if (_openingExtraAdd) return;", StringComparison.Ordinal);
        var acquire = handler.IndexOf("_openingExtraAdd = true;", StringComparison.Ordinal);
        var awaitCore = handler.IndexOf("try { await AddExtraCoreAsync(sender); }", StringComparison.Ordinal);
        var release = handler.IndexOf("finally { _openingExtraAdd = false; }", StringComparison.Ordinal);
        Assert.True(reject >= 0 && acquire > reject && awaitCore > acquire && release > awaitCore);
        Assert.Contains("bool CanAddHere() => IsVisible && owner.IsLoaded && ReferenceEquals(Window.GetWindow(this), owner)", code[core..]);
        // Exactly one caller and the method declaration: no unguarded entry to the core.
        Assert.Equal(3, code.Split("AddExtraCoreAsync(", StringSplitOptions.None).Length);
    }

    [Fact]
    public void AddExtraChecksThePublishedScopedWriterNotTheLegacyReadOnlySnapshot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var code = File.ReadAllText(Path.Combine(app, "ActsEditorView.MoreCommands.cs"));
        var add = code[code.IndexOf("private async void AddExtra_Click", StringComparison.Ordinal)..];
        // Normal scoped snapshots intentionally leave the legacy writer disabled.
        Assert.Contains("totals,rules,shared,false,", File.ReadAllText(Path.Combine(app, "ActsEditorView.Loading.cs")));
        Assert.Contains("scoped ? ScopedExtraCanSubmit && _details is { Signed: false, ContractLocked: false } : !_contractLocked", add);
        Assert.Contains("ReferenceEquals(Window.GetWindow(this), owner)", add);
        Assert.Contains("ReferenceEquals(_sheet, sheet)", add);
        Assert.Contains("IsCurrentReadCommand(target)", add);
        Assert.DoesNotContain("|| _contractLocked", add);
        var basis = add.IndexOf("await ReadScopedExtraAsync", StringComparison.Ordinal);
        var submit = add.IndexOf("await SubmitScopedExtraAsync", StringComparison.Ordinal);
        var dialog = add.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        Assert.True(dialog > 0 && basis > dialog && submit > basis);
        Assert.Contains("CanAddHere()", add[..add.IndexOf("long defaultSystem", StringComparison.Ordinal)]);
        Assert.Contains("!CanAddHere()", add[dialog..basis]);
        Assert.Contains("!CanAddHere()", add[basis..submit]);
        Assert.Contains("s.Id == value.SystemId", add[dialog..basis]);
        Assert.Contains("!GridEditInteraction.TryCommitEditor(ActGrid) || !CanAddHere()", add[basis..submit]);
    }

    [Fact]
    public void MoreCommandsCaptureSnapshotAndNeverWriteInsideAddDialog()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ActsEditorView.MoreCommands.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        string Read(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", name));
        var more = Read("GmcSmeta.App/ActsEditorView.MoreCommands.cs");
        Assert.Contains("ReferenceEquals(snapshot.Sheet, _sheet)", more);
        Assert.Contains("SequenceEqual(snapshot.Selection)", more);
        Assert.Contains("!SameSnapshot()", more);
        Assert.Contains("if (head != target.Revision)", more);
        Assert.Contains("SqlServerDatabase.ReadCellWriteBaseline(conn, null, target.ContractId)", more);
        Assert.Contains("baseline?.MatchesDocument(actual) != true || SqlServerDatabase.Revision(conn) != head", more);
        Assert.Contains("if (SqlServerDatabase.Revision(conn) != head)", more);
        Assert.Contains("target.Revision, target.ContractId, target.WriteBaseline", more);
        Assert.DoesNotContain("GetAwaiter().GetResult()", more);
        Assert.True(more.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal) <
            more.IndexOf("await RunActWriteAsync", StringComparison.Ordinal));
        Assert.Contains("r.PositionId == createdId", more);
        Assert.True(more.IndexOf("dialog.ShowDialog()",StringComparison.Ordinal) <
            more.IndexOf("await SubmitScopedExtraAsync",StringComparison.Ordinal));
        Assert.Contains("systems = scoped ? sheet.Systems",more);
        Assert.Contains("await ReadScopedExtraAsync(target,sheet,value.SystemId)",more);
        var code = Read("GmcSmeta.App/ActsEditorView.xaml.cs");
        Assert.Contains("item.Tag = snapshot", code);
        Assert.Contains("CaptureMoreCommand(sender, selectionRequired: true)", code);
        Assert.Contains("!ReferenceEquals(sheet, _sheet)", code);
        var export = Read("GmcSmeta.App/ActsEditorView.Export.cs");
        // Group report navigation now belongs to the tree, not the act export menu.
        var tree = Read("GmcSmeta.App/AllContractActsWindow.xaml.cs");
        Assert.Contains("!_groups.Any(g => g.Key == key) || ReportRequested is not { } open", tree);
        Assert.Contains("expectedAgreementId:scope.LegalAgreementId", tree);
        Assert.Contains("report.EmbeddedSourceCurrent = () => CanUseTree && ReferenceEquals(scope, _scope) && _selectedGroupKey == key;", tree);
        Assert.Contains("return report.IsEmbeddedInstalled;", tree);
        Assert.Contains("var target = CaptureReadCommand(sender);", export);
        Assert.Contains("SequenceEqual(snapshot.Selection)", export);
        foreach (var handler in new[] { "FillRest_Click", "ClearSelected_Click", "CloseSections_Click" })
        {
            var start = code.IndexOf("private async void " + handler, StringComparison.Ordinal);
            Assert.True(start >= 0);
            var next = code.IndexOf("var target = CaptureMoreCommand(sender", start, StringComparison.Ordinal);
            var end=code.IndexOf("private async void ",start+16,StringComparison.Ordinal);
            Assert.InRange(next,start+1,end<0 ? code.Length-1 : end-1);
            var scopedGuard=code.IndexOf("CaptureReadCommand(sender",start,StringComparison.Ordinal);
            Assert.True(scopedGuard>start && scopedGuard<next);
        }
        Assert.Matches(@"audit\.Revision\s*!=\s*target\.Revision", Read("GmcSmeta.App/ActsEditorView.PreSign.cs"));
        Assert.Contains("before != expectedRevision", Read("GmcSmeta.Core/Db/SqlServerKsPrintData.cs"));
    }
}

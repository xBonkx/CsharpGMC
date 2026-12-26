using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class KsSummaryPresentationSourceTests
{
    [Theory]
    [InlineData("_summaryCancellation is not null", "Дождитесь загрузки сводной")]
    [InlineData("!CanExportOwnedProgress(_ownedProgressCursor)", "refreshMessage")]
    [InlineData("!CoversProgressFloor(cursor, boundOwner.Cursor, recheck: true)", "refreshMessage")]
    public void BlockedVisibleExportExplainsHowToRetryWithoutOpeningAFile(string guard, string message)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.App", "ContractActsWorkspace.Export.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, path));
        var click = code.IndexOf("private async void SummaryExport_Click", StringComparison.Ordinal);
        var dialog = code.IndexOf("ContractDocumentSave.Destination", click, StringComparison.Ordinal);
        var start = code[click..dialog];
        var condition = start.IndexOf(guard, StringComparison.Ordinal);
        Assert.True(condition >= 0);
        var denial = start[condition..].Split("return;", 2)[0];
        Assert.Contains("ExplainSummaryExportBlock(", denial);
        Assert.Contains(message, denial);
        if (message == "refreshMessage") Assert.Contains("Не удалось подтвердить актуальность сводной", start);
    }

    [Fact]
    public void SummaryKeepsAllDataWithSeparateCompactAndDetailedColumnProfiles()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var path = Path.Combine("src", "GmcSmeta.App", "ContractActsWorkspace.xaml");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var doc = XDocument.Load(Path.Combine(root.FullName, path));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement Named(string name) => Assert.Single(doc.Descendants().Where(e => (string?)e.Attribute(x + "Name") == name));
        var toggle = Named("SummaryByActToggle");
        Assert.Equal("SummaryByAct_Changed", (string?)toggle.Attribute("Checked"));
        Assert.Equal("SummaryByAct_Changed", (string?)toggle.Attribute("Unchecked"));
        Assert.Equal("Expander", Named("ExtraBox").Name.LocalName);
        Assert.Equal("False", (string?)Named("ExtraBox").Attribute("IsExpanded"));
        Assert.Contains(Named("ExtraGrid"), Named("ExtraBox").Descendants());
        Assert.Equal("EqualGapTilePanel", Named("SummaryTilesPanel").Name.LocalName);
        Assert.Equal("EqualGapTilePanel", Named("ExtrasTilesPanel").Name.LocalName);
        foreach (var panel in new[] { Named("SummaryTilesPanel"), Named("ExtrasTilesPanel") })
        {
            Assert.Equal("Grid", panel.Parent!.Name.LocalName);
            Assert.Equal("{StaticResource LayoutTotalsTileGap}", (string?)panel.Attribute("Gap"));
            Assert.All(panel.Elements(), tile => Assert.Equal("{StaticResource KsProgressTile}", (string?)tile.Attribute("Style")));
        }
        var tileStyle=Assert.Single(doc.Descendants().Where(e => (string?)e.Attribute(x+"Key")=="KsProgressTile"));
        Assert.Equal("{StaticResource KsFooterTile}",(string?)tileStyle.Attribute("BasedOn"));
        Assert.Contains(tileStyle.Elements(), e=>(string?)e.Attribute("Property")=="CornerRadius" && (string?)e.Attribute("Value")=="8");
        Assert.Contains(tileStyle.Elements(), e=>(string?)e.Attribute("Property")=="Padding" && (string?)e.Attribute("Value")=="12,8");
        Assert.Equal("SummaryGrid_SelectionChanged",(string?)Named("SummaryGrid").Attribute("SelectedCellsChanged"));
        Assert.Equal("Collapsed",(string?)Named("SummarySelectionTotal").Attribute("Visibility"));
        Assert.Equal("Right",(string?)Named("SummarySelectionTotal").Attribute("HorizontalAlignment"));
        Assert.Equal("#1D4ED8", (string?)Named("SumTotalValue").Attribute("Foreground"));
        Assert.Equal("SummaryWrap_Click", (string?)Named("SummaryWrapToggle").Attribute("Click"));
        Assert.Equal("SummaryExport_Click", (string?)Named("SummaryExportButton").Attribute("Click"));
        var code = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.xaml.cs"));
        var presentation = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.SummaryPresentation.cs"));
        Assert.Contains("var contractId = _contractId;", code);
        Assert.Contains("SummarySourceText.Text = \"Сводная: \" + title;", code);
        Assert.Contains("SqlServerActs.SummaryWithExtras(conn, contractId, token", code);
        var owned = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.OwnedKs2.cs"));
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce", owned);
        Assert.Contains("CaptureOwnedProjectionCheckpoint(conn, tx, ct", owned);
        Assert.Contains("if (checkpoint.Unchanged)", owned);
        Assert.Contains("Totals.ReadOneWithRules(conn, contract, ct, tx, rehearsalSchema: 32)", owned);
        Assert.Contains("snapshotRules: rules, snapshotForm: totals.Form, transaction: tx, rehearsalSchema: 32", owned);
        Assert.Contains("RequireEpoch(expected, checkpoint.Cursor.ProtocolEpoch)", owned);
        Assert.Contains("ReferenceEquals(displayed, _ownedProgressCursor)", owned);
        Assert.Contains("ReferenceEquals(observed, _ownedProgressObserved)", owned);
        Assert.Contains("ReferenceEquals(launch, _ownedKs2LaunchCursor)", owned);
        Assert.Contains("ReferenceEquals(editor, EmbeddedEditor.ScopedReadCursor)", owned);
        var checkpoint = owned.IndexOf("var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint", StringComparison.Ordinal);
        var reuse = owned.IndexOf("if (checkpoint.Unchanged)", checkpoint, StringComparison.Ordinal);
        var fences = owned[checkpoint..reuse];
        Assert.Contains("!cursor.IsCompletedContinuationOf(launch)", fences);
        Assert.Contains("!cursor.IsCompletedContinuationOf(displayed)", fences);
        Assert.Contains("!cursor.IsCompletedContinuationOf(observed)", fences);
        Assert.Contains("!cursor.IsCompletedContinuationOf(editor)", fences);
        var observation = owned.IndexOf("_ownedProgressObserved = result.Checkpoint.Cursor;", StringComparison.Ordinal);
        var publish = owned.IndexOf("PublishProgress(summary, result.Extras!", observation, StringComparison.Ordinal);
        var admitted = owned.IndexOf("_ownedProgressCursor = result.Checkpoint.Cursor;", publish, StringComparison.Ordinal);
        Assert.True(observation >= 0 && publish > observation && admitted > publish);
        Assert.Contains("if (publishing ? !SameVisit() : !Current()) return;", owned);
        Assert.Contains("launchCursor.Version > prior.Version", owned);
        Assert.DoesNotContain("_ownedProgressObserved = null", code);
        Assert.DoesNotContain("_ownedProgressObserved = null", owned);
        Assert.Contains("await _ownedProgressReadGate.WaitAsync(token)", owned);
        Assert.Contains("finally { _ownedProgressReadGate.Release(); }", owned);
        Assert.Contains("PublishProgress(summary, result.Extras!, result.Totals, \"\", CanContinuePublication, prepared)", owned);
        Assert.Contains("_ownedProgressTimer?.Stop();", owned);
        Assert.Contains("SummaryGrid.IsMouseCaptureWithin", owned);
        Assert.DoesNotContain("SqlServerDatabase.Revision", owned);
        var export = File.ReadAllText(Path.Combine(app, "ContractActsWorkspace.Export.cs"));
        Assert.Contains("!CanExportOwnedProgress(_ownedProgressCursor)", export);
        Assert.Contains("ReferenceEquals(cursor, _ownedProgressCursor)", export);
        Assert.Contains("nonce is null || OwnedVisitCurrent(verified)", export);
        Assert.Contains("cursor is { IsPartial: false }", export);
        Assert.Contains("CoversProgressFloor(cursor, launch, recheck)", export);
        Assert.Contains("CoversProgressFloor(cursor, observed, recheck)", export);
        Assert.Contains("CoversProgressFloor(cursor, editor, recheck)", export);
        var dialog = export.IndexOf("ContractDocumentSave.Destination", StringComparison.Ordinal);
        var afterDialog = export.IndexOf("if (path is null || !IsCurrent()) return;", dialog, StringComparison.Ordinal);
        var stage = export.IndexOf("await Task.Run(() => ExportFilePublication.Stage", StringComparison.Ordinal);
        var afterStage = export.IndexOf("if (!IsCurrent()) return;", stage, StringComparison.Ordinal);
        var exportPublish = export.IndexOf("await Task.Run(prepared.Publish)", StringComparison.Ordinal);
        Assert.True(dialog >= 0 && afterDialog > dialog && stage > afterDialog &&
            afterStage > stage && exportPublish > afterStage);
        Assert.Contains("KsProgressExcelVerification.SaveAndVerify", export);
        var sameColumns = code.IndexOf("_summaryColumnKeys.SequenceEqual(keys)", StringComparison.Ordinal);
        var reusedProfile = code.IndexOf("ApplySummaryColumnProfile();", sameColumns, StringComparison.Ordinal);
        var rebuild = code.IndexOf("while (SummaryGrid.Columns.Count > 4)", sameColumns, StringComparison.Ordinal);
        Assert.True(sameColumns >= 0 && reusedProfile > sameColumns && rebuild > reusedProfile);
        Assert.Contains("TableColumnMenu.SetDefaultHidden(column, !detailed)", presentation);
        Assert.Contains("detailed ? \"contract-acts-summary\"", presentation);
        Assert.Contains("\"contract-acts-summary-compact\"", presentation);
        Assert.Contains("ownHeaderMenu: true", presentation);
        Assert.Contains("ClearSummaryPresentation();", code);
        Assert.Contains("keys.Length + 9",code);
        Assert.Contains("AddTextColumn(\"Цена за ед., ₽\", nameof(KsSummaryVm.Price)",code);
        Assert.Contains("AddTextColumn(\"Σ Остаток, ₽\", nameof(KsSummaryVm.LeftSum)",code);
        Assert.DoesNotContain("AddTextColumn(\"Остаток, ₽\"",code);
        Assert.Contains("sortProperty: nameof(KsSummaryVm.PriceRaw)",code);
        Assert.Contains("sortProperty: nameof(KsSummaryVm.LeftSumRaw)",code);
        Assert.Contains("TableColumnMenu.SetStableId(column, property)",code);
        Assert.Contains("PriceRaw = p.Price",code);
        Assert.Contains("LeftSumRaw = p.LeftSum",code);
        Assert.Contains("SummaryPage.IsVisibleChanged",code);
        Assert.Contains("ResetSummarySelection();",code);
        Assert.Contains("GridSelectionScope.Rows(SummaryGrid).OfType<KsSummaryVm>()",presentation);
        Assert.Contains("ReferenceEquals(row, current)",presentation);
        Assert.Contains("SelectedRemainderSum(selected.Select(row => (row.PositionId, row.LeftSumRaw)))",presentation);
        Assert.Contains("Σ выделено: {Money.Format(value)} ₽",presentation);
        Assert.Contains("ResetSummarySelection(clearCells: false);",presentation);
        Assert.Contains("version != _summarySelectionVersion",presentation);
        Assert.DoesNotContain("Task.Delay",presentation);
        Assert.DoesNotContain("SqlServer",presentation);
        Assert.Contains("value.Text = \"—\";", presentation);
    }
}

using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedExportSourceTests
{
    [Fact]
    public void ShipmentExportBindsPublishedNativeLinesAndFinalLiveOwner()
    {
        var ui = Source("ShipmentsPane.xaml.cs");
        var load = Source("ShipmentsPane.Loading.cs");
        Assert.Contains("ReferenceEquals(visibleLines, _scopedPublishedPrintLines)", ui);
        Assert.Contains("verified.IsCompletedContinuationOf(live)", ui);
        Assert.Contains("printEvidence: printLines", load);
        Assert.Contains("_scopedPublishedPrintLines = snapshot.PrintLines", load);
    }

    [Fact]
    public void SummaryExportChecksExactSourceProjectionWhenNonTrashJournalMoves()
    {
        var source = Source("EstimateView.SummaryExcel.cs");
        Assert.Contains("validatedCursor = await SqlKpExportProjection.VerifyAsync", source);
        Assert.Contains("SqlServerCostSummary.Summary(conn, contract, out var totals, out _, inner,", source);
        Assert.Contains("SqlKpExportProjection.SameSummary(data, fresh)", source);
        Assert.Contains("data?.Rows.FirstOrDefault()?.ProcurementIdentityKnown == true", source);
        Assert.Contains("rehearsalSchema: 32, includeProcurementIdentity: includeProcurementIdentity", source);
        Assert.Contains("validatedCursor.IsCompletedContinuationOf(_summaryFeedObserved)", source);
        Assert.Contains("validatedCursor.IsCompletedContinuationOf(_scopedCursor)", source);
    }

    [Fact]
    public void ContractExportChecksActualProjectionInTheSameFinalBoundedSnapshot()
    {
        var route = Source("MainWindow.ContractExport.cs");
        Assert.Contains("ReadCompleteWindow(conn, tx, cursor, out var minimum, token: ct)", route);
        Assert.Contains("SqlKpExportProjection.Confirm(", route);
        Assert.Contains("ReadKpPrintProjection(conn, expected.Header.Id, tx, ct)", route);
        Assert.Contains("validatedCursor.IsCompletedContinuationOf(live)", route);
        Assert.Contains("live.IsCompletedContinuationOf(renderedCursor)", route);
        var simple = Source("MainWindow.SqlServer.cs");
        Assert.Contains("ReadProjection(conn, tx, ct)", simple);
        Assert.Contains("SqlKpExportProjection.SameEstimate(expected.Estimate, fresh.Estimate)", simple);
        Assert.Contains("validatedCursor.IsCompletedContinuationOf(live)", simple);
    }

    [Fact]
    public void InvalidPrintIdIsRejectedBeforeConnectionAccess()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Workspace.ReadDocumentMetadata(null!, 0));
    }

    [Fact]
    public void ExportUsesScopedHeaderAndCapturedProfile()
    {
        var source = Source("MainWindow.ContractExport.cs");
        Assert.Contains("Workspace.ReadDocumentMetadata(conn, contractId, token)", source);
        Assert.DoesNotContain("Workspace.Documents(conn)", source);
        Assert.DoesNotContain("SqlServerWorkspace.ReadContract(conn, contractId)", source);
        Assert.DoesNotContain("TagRules.Load(conn)", source);
        Assert.Contains("requisites.RawSmrPercent", source);
        Assert.Contains("estimate.PrintManualNumbering", source);
        Assert.Contains("LoadKpPrintData(connectionString, expected.Id, expectedRevision)", source);
        Assert.Contains("LoadKpPrintData(connectionString, doc, expectedRevision, nonce, displayed)", source);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32OnWorker", source);
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, token, displayed)", source);
        Assert.Contains("ReadKpPrintProjection(conn, expected.Id, tx, token)", source);
        Assert.Contains("EstimateReader.ReadSqlDocumentAsync(conn, contractId, token, transaction,", source);
        Assert.Contains("includeDiscount: true, captureNativeSectionOrders: false, withMetadata: true", source);
        Assert.Contains("header = RequireHeader(read.Metadata);", source);
        Assert.Contains("estimate = read.Document;", source);
        Assert.Contains("SqlServerKpRequisites.Read(conn, contractId, transaction, token)", source);
        Assert.Contains("CaptureDocumentFileRoute(connectionString)", source);
        Assert.Contains("route.Cursor", source);
        Assert.Contains("{ Cursor = cursor, ReadKinds = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, token) }", source);
        Assert.Contains("live?.IsCompletedContinuationOf(displayed) != true", source);
        Assert.Contains("renderedCursor.IsCompletedContinuationOf(live)", source);
        Assert.Contains("ReferenceEquals(page, PageHost.Content)", source);
        Assert.Contains("}, IsCurrent, nonce is null ? null : RequireFresh);", source);
        Assert.Contains("}, CancellationToken.None, IsCurrent, nonce is null ? null : RequireFresh);", source);
        Assert.Equal(2, source.Split("rendered = snapshot;").Length - 1);
        Assert.Contains("validatedCursor = await RequireOwnedKpExportCurrentAsync(connectionString, nonce!", source);
        Assert.Contains("expected.Cursor, expected.ReadKinds", source);
        Assert.Contains("SqlFeedSnapshot.IsSchema32ReadAdmitted(conn, tx, ct)", source);
        Assert.Contains("if (cursor is not { IsPartial: false } || kinds is null)", source);
        var projection = source[source.IndexOf("private static KpSnapshot ReadKpPrintProjection", StringComparison.Ordinal)..
            source.IndexOf("private static KpSnapshot LoadKpPrintData(string connectionString, DocRow", StringComparison.Ordinal)];
        Assert.DoesNotContain("SqlServerDatabase.Revision", projection);
        Assert.Equal(2, projection.Split("conn, transaction))").Length - 1);
        Assert.Contains("if (_kpExportInProgress ||", source);
        Assert.Contains("finally { _kpExportInProgress = false; }", source);
    }

    [Fact]
    public void ScopedKpEditorExportRetainsExactDisplayedOwnerThroughBothSaveFormats()
    {
        var header = Source("EstimateView.Header.cs");
        var common = header[header.IndexOf("private bool KpExportTransferConfirmed", StringComparison.Ordinal)..
            header.IndexOf("private bool CanOpenKpExportMenu", StringComparison.Ordinal)];
        Assert.Contains("nonce is null && _summaryDocumentReadbackPending && _summaryTransferredSystemsRevision == revision", common);
        Assert.Contains("!_detached && IsLoaded && IsEnabled && !_serverConflict", common);
        Assert.Contains("CanTransferDocument && ReferenceEquals(snapshot, _estimate) && ReferenceEquals(document, _doc)", common);
        Assert.Contains("nonce == _scopedReadNonce", common);
        Assert.Contains("cursor is { IsPartial: false } && cursor == _scopedCursor && ScopedEstimateReady(snapshot)", common);
        Assert.Contains("!string.IsNullOrWhiteSpace(revision) && revision == _serverRevision", common);
        Assert.Contains("revision == _publishedEstimateRevision || KpExportTransferConfirmed(nonce, revision)", common);
        Assert.Contains("main.IsCurrentEstimatePage(_contractId, _objectId, this)", common);
        Assert.DoesNotContain("Locked", common); // A settled locked document remains exportable.

        var admission = header[header.IndexOf("private bool CanOpenKpExportMenu", StringComparison.Ordinal)..
            header.IndexOf("private void ExportExcelPdf_Click", StringComparison.Ordinal)];
        Assert.Contains("KpExportMenuCurrent(main, snapshot, _doc, _serverRevision, _scopedReadNonce, _scopedCursor)", admission);
        Assert.Contains("new CommandBinding(KpExportMenuCommand, ExportExcelPdf_Click", admission);
        Assert.Contains("e.CanExecute = CanOpenKpExportMenu();", admission);
        Assert.Contains("ExportButton.Command = KpExportMenuCommand;", admission);
        Assert.Contains("InitializeHeaderMenuActions();", Source("EstimateView.xaml.cs"));

        var editor = header[header.IndexOf("private void ExportExcelPdf_Click", StringComparison.Ordinal)..
            header.IndexOf("private void CopyContract_Click", StringComparison.Ordinal)];
        Assert.Contains("bool TransferConfirmed() => KpExportTransferConfirmed(nonce, revision);", editor);
        Assert.Contains("bool Current() => KpExportMenuCurrent(main, snapshot, document, revision, nonce, cursor);", editor);
        var open = editor.IndexOf("if (!Current())", StringComparison.Ordinal);
        var menu = editor.IndexOf("var menu = new ContextMenu { PlacementTarget = ExportButton", StringComparison.Ordinal);
        var click = editor.IndexOf("item.Click +=", StringComparison.Ordinal);
        var recheck = editor.IndexOf("if (!Current())", click, StringComparison.Ordinal);
        var export = editor.IndexOf("main.ExportKpDocument(document,", StringComparison.Ordinal);
        Assert.True(open >= 0 && menu > open && click > menu && recheck > click && export > recheck);
        Assert.Contains("editorOwnerCurrent: nonce is null ? null : Current", editor);

        var route = Source("MainWindow.ContractExport.cs");
        Assert.Contains("pdf, vatLine, expectedRevision, editorOwnerCurrent);", route);
        var guard = route[route.IndexOf("bool IsCurrent()", StringComparison.Ordinal)..
            route.IndexOf("// Python kp_export._default_file", StringComparison.Ordinal)];
        Assert.Contains("editorOwnerCurrent?.Invoke() == false", guard);
        Assert.Contains("renderedCursor.IsCompletedContinuationOf(live)", guard);
        Assert.Contains("}, IsCurrent, nonce is null ? null : RequireFresh);", route);
        Assert.Contains("}, CancellationToken.None, IsCurrent, nonce is null ? null : RequireFresh);", route);

        var save = Source("ContractDocumentSave.cs");
        Assert.Contains("if (path is null || cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false)", save);
        Assert.Contains("if (path is null || isCurrent?.Invoke() == false)", save);
        var staged = save[save.IndexOf("prepared = await Task.Run", StringComparison.Ordinal)..
            save.IndexOf("prepared.Publish()", StringComparison.Ordinal)];
        Assert.Contains("if (cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false) return false;", staged);
        var proof = staged.IndexOf("await requireFresh(cancellationToken);", StringComparison.Ordinal);
        var lastCheck = staged.LastIndexOf("if (cancellationToken.IsCancellationRequested || isCurrent?.Invoke() == false) return false;", StringComparison.Ordinal);
        Assert.True(proof >= 0 && lastCheck > proof);
        Assert.DoesNotContain("await ", staged[lastCheck..]);
        Assert.DoesNotContain("Task.Run", staged[lastCheck..]);
    }

    [Theory]
    [InlineData("Excel", "false")]
    [InlineData("PDF", "true")]
    public void VatLineInEditorUsesTheSameCustomerFormatAsTheTreeAndKeepsTheScopedSaveGuard(
        string format, string pdf)
    {
        var header = Source("EstimateView.Header.cs");
        var editor = header[header.IndexOf("private void ExportExcelPdf_Click", StringComparison.Ordinal)..
            header.IndexOf("private void CopyContract_Click", StringComparison.Ordinal)];
        var guarded = editor.Split("if (_isKp && nonce is not null)", 2)[1].Split("Item(\"Excel — закуп-розница", 2)[0];
        Assert.Contains($"""Item("{format} — КП с выделением НДС", pdf: {pdf}, vatLine: true);""", guarded);
        var tree = Source("MainWindow.xaml.cs");
        Assert.Contains($"""AddKpExport("КП — {format}, с выделением НДС", pdf: {pdf}, vatLine: true);""", tree);
        Assert.Contains("bool internalPrices = false, bool positional = false, bool vatLine = false", editor);
        Assert.Contains("pdf: pdf, vatLine: vatLine, expectedRevision: nonce is null ? revision : null", editor);
        var common = header[header.IndexOf("private bool KpExportMenuCurrent", StringComparison.Ordinal)..
            header.IndexOf("private bool CanOpenKpExportMenu", StringComparison.Ordinal)];
        Assert.Contains("CanTransferDocument && ReferenceEquals(snapshot, _estimate) && ReferenceEquals(document, _doc)", common);
        Assert.Contains("cursor is { IsPartial: false } && cursor == _scopedCursor && ScopedEstimateReady(snapshot)", common);
        Assert.Contains("bool Current() => KpExportMenuCurrent(main, snapshot, document, revision, nonce, cursor);", editor);
        var click = editor.IndexOf("item.Click +=", StringComparison.Ordinal);
        var recheck = editor.IndexOf("if (!Current())", click, StringComparison.Ordinal);
        var export = editor.IndexOf("main.ExportKpDocument(document,", StringComparison.Ordinal);
        Assert.True(click >= 0 && recheck > click && export > recheck);
        Assert.Contains("editorOwnerCurrent: nonce is null ? null : Current", editor);
    }

    [Fact]
    public void LegacyExportBatchesAdmissionWithBothRevisionReads()
    {
        var source = Source("MainWindow.ContractExport.cs");
        var legacy = source[source.IndexOf("private static KpSnapshot LoadKpPrintData", StringComparison.Ordinal)..
            source.IndexOf("private static KpSnapshot ReadKpPrintProjection", StringComparison.Ordinal)];
        var guarded = legacy.Split("SqlWriteClientAdmission.ReadLegacyRevision(conn)", StringSplitOptions.None);
        Assert.Equal(3, guarded.Length);
        Assert.Contains("ReadKpPrintProjection(conn, contractId, null, default)", guarded[1]);
        Assert.DoesNotContain("SqlServerDatabase.Revision(conn)", legacy);

        Assert.Contains("IF @footprint=0 BEGIN " + SqlServerDatabase.RevisionSql,
            SqlWriteClientAdmission.LegacyRevisionSql);
        Assert.Contains("ELSE SELECT @footprint", SqlWriteClientAdmission.LegacyRevisionSql);
        Assert.Equal("42", SqlWriteClientAdmission.DecodeLegacyRevision("42"));
        Assert.Equal("", SqlWriteClientAdmission.DecodeLegacyRevision(null));
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.DecodeLegacyRevision(1));
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.DecodeLegacyRevision(-1));
        Assert.Throws<InvalidOperationException>(() => SqlWriteClientAdmission.DecodeLegacyRevision(0));
    }

    [Fact]
    public void ControlReportChecksRevisionAfterReaderDisposalAndGuardsLateDialog()
    {
        var source = Source("ProcurementControlExport.cs");
        Assert.Contains("ProcurementRequestPlanner.ReadReport(connectionString, contractId,", source);
        Assert.Contains("ProcurementRequestPlanner.ReportKind.Control", source);
        var pane = Source("ProcurementPane.Exports.cs");
        Assert.Contains("if (_controlExportBusy || !BuyReadAdmissionCurrent || !IsLoaded) return;", pane);
        Assert.Contains("dialog.ShowDialog(Window.GetWindow(this)) != true || !IsCurrent()", pane);
        Assert.Contains("nonce is null ? LegacyBuyAdmissionCurrent : ScopedBuyReportReady", pane);
        Assert.Contains("if (!IsCurrent()) return;", pane);
        Assert.Contains("finally { _controlExportBusy = false; }", pane);
    }

    [Fact]
    public void OwnedControlReportPinsPublishedFilterVisitWithoutFilteringReportRows()
    {
        var pane = Source("ProcurementPane.Exports.cs");
        var control = pane[pane.IndexOf("private async void ProcurementExport_Click", StringComparison.Ordinal)..
            pane.IndexOf("private async void ProcurementShopOrder_Click", StringComparison.Ordinal)];
        var capture = control.IndexOf("var filter = nonce is null ? null : _publishedBuyFilter;", StringComparison.Ordinal);
        var guard = control.IndexOf("ReferenceEquals(filter, _publishedBuyFilter) && filter == CurrentBuyFilter()", StringComparison.Ordinal);
        var worker = control.IndexOf("await Task.Run", StringComparison.Ordinal);
        Assert.True(capture >= 0 && guard > capture && worker > guard);
        Assert.Contains("filter is null || filter != CurrentBuyFilter()", control);
        Assert.Contains("ProcurementControlExport.ReadOwned(_connectionString, nonce, _contractId, launchFloor!)", control);
    }

    [Fact]
    public void BothProcurementFormatsDemandShownRowsAndLiveOwnerFloor()
    {
        var pane = Source("ProcurementPane.Exports.cs");
        var control = pane[pane.IndexOf("private async void ProcurementExport_Click", StringComparison.Ordinal)..
            pane.IndexOf("private async void ProcurementShopOrder_Click", StringComparison.Ordinal)];
        var shop = pane[pane.IndexOf("private async void ProcurementShopOrder_Click", StringComparison.Ordinal)..
            pane.IndexOf("private static async Task<bool> PublishBuyReportAsync", StringComparison.Ordinal)];
        foreach (var route in new[] { control, shop })
        {
            Assert.Contains("RequireShownReportRows", route);
            Assert.Contains("ScopedBuyReportFloor", route);
            Assert.Contains("ReferenceEquals(window, Window.GetWindow(this))", route);
        }
        var helper = pane[pane.IndexOf("private static async Task<bool> PublishBuyReportAsync", StringComparison.Ordinal)..
            pane.IndexOf("private static void TryOpenExport", StringComparison.Ordinal)];
        var publication = helper.IndexOf("prepared.PublishIfProvenAsync(isCurrent,", StringComparison.Ordinal);
        var verify = helper.IndexOf("VerifyOwnedReportAsync", StringComparison.Ordinal);
        var floor = helper.IndexOf("cursor.IsCompletedContinuationOf(currentFloor())", StringComparison.Ordinal);
        Assert.True(publication >= 0 && verify > publication && floor > verify);
    }

    [Fact]
    public void OwnedProcurementReportsStageBeforeCheckingOwnerAndPublishing()
    {
        var source = Source("ProcurementPane.Exports.cs");
        var controlStart = source.IndexOf("private async void ProcurementExport_Click", StringComparison.Ordinal);
        var shopStart = source.IndexOf("private async void ProcurementShopOrder_Click", StringComparison.Ordinal);
        var helperStart = source.IndexOf("private static async Task<bool> PublishBuyReportAsync", StringComparison.Ordinal);
        var helperEnd = source.IndexOf("private static void TryOpenExport", StringComparison.Ordinal);
        Assert.True(controlStart >= 0 && shopStart > controlStart && helperStart > shopStart && helperEnd > helperStart);
        var control = source[controlStart..shopStart];
        var shop = source[shopStart..helperStart];
        foreach (var route in new[] { control, shop })
        {
            Assert.Contains("if (!await PublishBuyReportAsync(", route);
            Assert.Contains("nonce is null ? null : IsCurrent, _connectionString, nonce,", route);
            Assert.Contains("visit == _controlExportVisibilityGeneration", route);
            Assert.Contains("ReferenceEquals(basis, _scopedBuySnapshot)", route);
            Assert.Contains("ReferenceEquals(observed, _scopedBuyHistoryCursor)", route);
            Assert.DoesNotContain("ExportFilePublication.Write", route);
        }
        Assert.Contains("selectionVersion == _scopedBuySelectionVersion", shop);
        var helper = source[helperStart..helperEnd];
        Assert.Contains("if (nonce is null)", helper);
        Assert.Contains("if (isCurrent is null) throw", helper);
        Assert.Contains("await Task.Run(() => ExportFilePublication.Write(destination, render));", helper);
        var stage = helper.IndexOf("using var prepared = await Task.Run(() => ExportFilePublication.Stage(destination, render));", StringComparison.Ordinal);
        var publication = helper.IndexOf("return await prepared.PublishIfProvenAsync(isCurrent,", StringComparison.Ordinal);
        var freshness = helper.IndexOf("token => ProcurementRequestPlanner.VerifyOwnedReportAsync(connectionString, nonce, report, selected, token)", StringComparison.Ordinal);
        var floor = helper.IndexOf("cursor => cursor.IsCompletedContinuationOf(currentFloor())", StringComparison.Ordinal);
        Assert.True(stage >= 0 && publication > stage && freshness > publication && floor > freshness);
        var shared = Source("../GmcSmeta.Core/ExportFilePublication.cs");
        var probe = shared.IndexOf("var proof = await prove(token);", StringComparison.Ordinal);
        var final = shared.IndexOf("!isCurrent() || !proofIsCurrent(proof)", StringComparison.Ordinal);
        var rename = shared.IndexOf("Publish(overwrite);", final, StringComparison.Ordinal);
        Assert.True(probe >= 0 && final > probe && rename > final);
        Assert.DoesNotContain("await ", shared[final..rename]);
        Assert.DoesNotContain("Task.Run", shared[final..rename]);
        Assert.Contains("snapshot.OwnedReport, null, () => ScopedBuyReportFloor(observed)", control);
        Assert.Contains("snapshot.report, selectedIds, () => ScopedBuyReportFloor(observed)", shop);
        Assert.Contains("OwnedReport = report", Source("ProcurementControlExport.cs"));
        Assert.Contains("scopedReportOwner: () => nonce == ScopedShellNonce", Source("MainWindow.SqlServer.cs"));
        Assert.Contains("CanOpenOwnedFiles(_sqlConnectionString, nonce)", Source("EstimateView.xaml.cs"));
    }

    [Fact]
    public async Task ProcurementFreshnessRequiresCompleteReportBasisBeforeConnecting()
    {
        await Assert.ThrowsAsync<SqlWriteDependencyException>(() =>
            ProcurementRequestPlanner.VerifyOwnedReportAsync("invalid", "invalid", null, null));
    }

    [Fact]
    public void ShipmentExportProvesRenderedSnapshotAndRetainsOwnerInBothFormats()
    {
        var source = Source("ShipmentsPane.xaml.cs");
        var export = source[source.IndexOf("private async Task ExportShipmentAsync", StringComparison.Ordinal)..];
        Assert.Contains("return rendered = SqlServerShipmentPrintData.ReadOwnedOnWorker", export);
        Assert.Contains("_objectId, current.Id, rendered, token", export);
        Assert.Contains("visit == _receiptVisibilityGeneration && selection == _shipmentSelectionGeneration", export);
        Assert.Contains("ReferenceEquals(basis, _objectSnapshot)", export);
        Assert.Contains("ReferenceEquals(displayed, _scopedShipmentCursor)", export);
        Assert.Equal(2, export.Split("requireFresh: nonce is null ? null : RequireFresh").Length - 1);
        Assert.Contains("SqlServerShipmentPrintData.Read(conn, _objectId, current.Id, revision)", export);
        Assert.Contains("if (saved && CurrentExport())", export);
    }

    [Fact]
    public async Task ShipmentFreshnessRequiresCompletePrintBasisBeforeConnecting()
    {
        await Assert.ThrowsAsync<SqlWriteDependencyException>(() =>
            SqlServerShipmentPrintData.RequireOwnedPrintCurrentAsync("invalid", "invalid", 1, 2, null));
    }

    [Fact]
    public void SummaryExportCancelledOnDetachAndAuthoritativeInvalidation()
    {
        Assert.Contains("_summaryExcelCancellation?.Cancel();", Source("EstimateView.xaml.cs"));
        Assert.Contains("_summaryExcelCancellation?.Cancel();", Source("EstimateView.CostSummary.cs"));
    }

    [Fact]
    public void SummaryExportUsesExactPublishedObservationAndSharedFileProof()
    {
        var source = Source("EstimateView.SummaryExcel.cs");
        var export = source[source.IndexOf("internal async void SummaryExcel_Click", StringComparison.Ordinal)..
            source.IndexOf("internal static class SummaryDisplayedExcel", StringComparison.Ordinal)];
        Assert.Contains("ReferenceEquals(cursor, _summaryFeedBasis)", export);
        Assert.Contains("observed.IsCompletedContinuationOf(cursor)", export);
        Assert.Contains("ReferenceEquals(observed, _summaryFeedObserved)", export);
        Assert.Contains("ReferenceEquals(kinds, _summaryFeedKinds)", export);
        Assert.Contains("ReferenceEquals(amounts?.Data, data)", export);
        Assert.Contains("ReferenceEquals(rows, SummaryGrid?.ItemsSource)", export);
        Assert.Contains("visit == _summaryFeedVisit && load == _summaryLoadVersion", export);
        Assert.Contains("SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)", export);
        Assert.Contains("_summaryDeferredRows is null && !HasGridEdit(SummaryGrid)", export);
        Assert.Contains("SqlKpExportProjection.VerifyAsync(connection, nonce, observed, kinds,", export);
        Assert.Contains("isCurrent: nonce is null ? null : CurrentExport", export);
        Assert.Contains("requireFresh: nonce is null ? null : RequireFresh", export);
        Assert.Contains("_scopedEstimatePollCancellation?.Cancel();", export);
        Assert.Contains("_summaryExcelCancellation is null && !_summarySearchProjection.IsPending",
            Source("EstimateView.ScopedSummaryFeed.cs"));
        Assert.DoesNotContain("SqlServerDatabase.Revision", export);
        Assert.Contains("transaction: tx, rehearsalSchema: 32", export);
        Assert.DoesNotContain("supplierWitnesses:", export);
    }

    [Fact]
    public void MaterialsWorkbookRechecksExactInputsAndLiveEstimateFloorBeforePublishing()
    {
        var source = Source("EstimateView.Materials.cs");
        var export = source[source.IndexOf("private async void MaterialsExport_Click", StringComparison.Ordinal)..
            source.IndexOf("private async void MatTileTrans_Click", StringComparison.Ordinal)];
        Assert.Contains("SqlKpExportProjection.VerifyAsync(connection, nonce, observed, kinds", export);
        Assert.Contains("ReadMaterialsExportInSnapshot", export);
        Assert.Contains("SameWorkbookInputs", export);
        Assert.Contains("validatedCursor.IsCompletedContinuationOf(LiveEstimateFloor())", export);
        Assert.Contains("validatedCursor.IsCompletedContinuationOf(_materialsFeedObserved)", export);
        Assert.Contains("ReferenceEquals(metadata, _doc)", export);
    }

    [Fact]
    public void MaterialsExportUsesPublishedSnapshotAndSharedFileProof()
    {
        var source = Source("EstimateView.Materials.cs");
        var export = source[source.IndexOf("private async void MaterialsExport_Click", StringComparison.Ordinal)..
            source.IndexOf("private async void MatTileTrans_Click", StringComparison.Ordinal)];
        Assert.Contains("ScopedEstimateReady(document) && CanTransferDocument", export);
        Assert.Contains("ReferenceEquals(cursor, _materialsFeedBasis)", export);
        Assert.Contains("observed.IsCompletedContinuationOf(cursor)", export);
        Assert.Contains("ReferenceEquals(observed, _materialsFeedObserved)", export);
        Assert.Contains("ReferenceEquals(kinds, _materialsFeedKinds)", export);
        Assert.Contains("ReferenceEquals(displayedRows, MaterialsGrid?.ItemsSource) && filter == ExportFilter()", export);
        Assert.Contains("visit == _materialsFeedVisit && load == _materialsLoadVersion", export);
        Assert.Contains("order == _materialsOrderVersion && mode == _materialsMode && sort == _materialsSort", export);
        Assert.Contains("!_materialsSearchProjection.IsPending && !HasGridEdit(MaterialsGrid)", export);
        Assert.Contains("visibleRows.Filter(filter.Query, filter.NoCost, filter.NoPrice, filter.SystemId, export: true)", export);
        Assert.Contains("SqlKpExportProjection.VerifyAsync(connection, nonce, observed, kinds", export);
        Assert.Contains("fresh => basis.SameWorkbookInputs(fresh, ct)", export);
        Assert.DoesNotContain("SqlFeedSnapshot.RunOwnedSchema32Async", export);
        Assert.Contains("isCurrent: nonce is null ? null : CurrentExport", export);
        Assert.Contains("requireFresh: nonce is null ? null : RequireFresh", export);
        Assert.Contains("ReferenceEquals(_scopedEstimatePollOwner, MaterialsPanel)", export);
        Assert.Contains("_materialsExcelCancellation?.Cancel();", source);
        Assert.Contains("_materialsExcelCancellation is null && !_materialsLoading", Source("EstimateView.ScopedMaterialsFeed.cs"));
        Assert.DoesNotContain("SqlServerDatabase.Revision", export);
        Assert.DoesNotContain("SqlServerCostSummary.MaterialsDataInSnapshot", export);
    }

    [Fact]
    public void EmbeddedKsWorkbookProvesExactOrderedReportAndReadsCurrentHostFloorAtCommit()
    {
        var source = Source("ContractActsWorkspace.Export.cs");
        var stage = source.IndexOf("await Task.Run(() => ExportFilePublication.Stage", StringComparison.Ordinal);
        var verify = source.IndexOf("SqlKpExportProjection.VerifyAsync(connection, nonce, cursor, kinds", StringComparison.Ordinal);
        var anchoredInputs = source.IndexOf("SameWorkbookInputs", StringComparison.Ordinal);
        var publish = source.IndexOf("prepared.PublishIfProvenAsync(ViewCurrent,", StringComparison.Ordinal);
        Assert.True(stage >= 0 && publish > stage && verify > publish && anchoredInputs > verify);
        Assert.Contains("proof => OwnedVisitCurrent(verified = proof)", source);
        Assert.Contains("proof ?? cursor", source);
        Assert.Contains("ReferenceEquals(owner, Window.GetWindow(this))", source);
        Assert.Contains("ReferenceEquals(totals, _totals)", source);
    }

    [Fact]
    public void ContractKsSummaryMustProveRenderedSnapshotAgainstFreshSqlBeforePublishing()
    {
        var source = Source("ContractActsWorkspace.Export.cs");
        var stage = source.IndexOf("await Task.Run(() => ExportFilePublication.Stage", StringComparison.Ordinal);
        var probe = source.IndexOf("SqlKpExportProjection.VerifyAsync(connection, nonce, cursor, kinds", StringComparison.Ordinal);
        var proof = source.IndexOf("SqlKsProgressExportProjection.SameWorkbookInputs", StringComparison.Ordinal);
        var recheck = source.IndexOf("proof => OwnedVisitCurrent(verified = proof)", StringComparison.Ordinal);
        var publish = source.IndexOf("prepared.PublishIfProvenAsync(ViewCurrent,", StringComparison.Ordinal);
        Assert.True(stage >= 0 && publish > stage && probe > publish && proof > probe && recheck > proof);
        Assert.Contains("SqlKsProgressExportProjection.Read(conn, tx, contract, readToken)", source);
        Assert.Contains("connection == _connectionString && contract == _contractId", source);
        Assert.Contains("if (nonce is null)", source[stage..probe]);
        Assert.Matches(@"if \(nonce is null\)\s*await Task\.Run\(prepared\.Publish\);\s*else if \(!await prepared\.PublishIfProvenAsync", source[stage..probe]);
        Assert.Contains("CoversProgressFloor(proof ?? cursor, live.Cursor, recheck: proof is null)", source);
        Assert.DoesNotContain("SqlServerDatabase.Revision", source);
        Assert.DoesNotContain("CaptureOwnedProjectionCheckpoint", source);
    }

    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }
}

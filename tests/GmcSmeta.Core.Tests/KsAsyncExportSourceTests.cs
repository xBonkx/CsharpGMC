namespace GmcSmeta.Core.Tests;

public sealed class KsAsyncExportSourceTests
{
    [Fact]
    public void ExportsAwaitWorkerAndPublishOnlyAfterContextCheck()
    {
        var code = AppResourceSource.ReadSource("ActsEditorView.Export.cs");
        var start = code.IndexOf("private async void ExportAct_Click(", StringComparison.Ordinal);
        var end = code.IndexOf("private void ExportGroup_Click(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var export = code[start..end];
        Assert.DoesNotContain("GetAwaiter().GetResult()", export);
        Assert.Contains("private async void ExportVor_Click(", export);
        Assert.Contains("private async void ExportAll_Click(", export);
        Assert.Contains("await read(token)", export);
        Assert.Contains("SqlServerKsPrintData.ReadOwnedActAsync", export);
        Assert.Contains("SqlServerKsPrintData.ReadOwnedAllAsync", export);
        Assert.Contains("allowFill:target.ScopedNonce is null", export);
        Assert.Contains("IsCurrentReadCommand(target)", export);
        Assert.Contains("ScopedReadCursor is not { IsPartial:false } cursor", code);
        Assert.Contains("!observed.IsCompletedContinuationOf(cursor)", code);
        var captureStart = code.IndexOf("private ActCommandTarget? CaptureScopedReadTarget()", StringComparison.Ordinal);
        var captureEnd = code.IndexOf("private ActCommandTarget? CaptureReadCommand(", StringComparison.Ordinal);
        Assert.True(captureStart >= 0 && captureEnd > captureStart);
        var capture = code[captureStart..captureEnd];
        Assert.Contains("GridEditInteraction.HasLayoutBlockingEdit(ActGrid) || ScopedChargeHasPendingInput()", capture);
        Assert.DoesNotContain("GridEditInteraction.HasPendingEdit(ActGrid)", capture);
        Assert.Contains("CaptureScopedReadTarget()==target", capture);
        Assert.Contains("!observed.IsCompletedContinuationOf(target.ScopedCursor)", export);
        Assert.Contains("exportCursor is not null && !exportCursor.IsCompletedContinuationOf(observed)", export);
        Assert.Contains("many.All(p => ReferenceEquals(p.ReadCursor, batchCursor) &&", export);
        Assert.Contains("ReferenceEquals(p.ReadKinds, batchKinds)", export);
        var snapshotRead = export.IndexOf("var snapshot = await read(token);", StringComparison.Ordinal);
        var evidence = export.IndexOf("(exportCursor, exportKinds) = snapshot switch", StringComparison.Ordinal);
        var evidenceGuard = export.IndexOf("RequireExportContext();", evidence, StringComparison.Ordinal);
        Assert.True(snapshotRead >= 0 && evidence > snapshotRead && evidenceGuard > evidence);
        Assert.Contains("await Task.Run(() => ExportFilePublication.Stage(destination,", export);
        Assert.Contains("phases = render(snapshot, stream, token);", export);
        Assert.Contains("token.ThrowIfCancellationRequested();", export);
        Assert.Contains("build={phases.BuildMs}ms; save={phases.SaveMs}ms", export);
        var stage = export.IndexOf("phases = render(snapshot, stream, token);", StringComparison.Ordinal);
        var guard = export.IndexOf("RequireExportContext();", stage, StringComparison.Ordinal);
        var publish = export.IndexOf("await Task.Run(prepared.Publish);", StringComparison.Ordinal);
        Assert.True(stage >= 0 && guard > stage && publish > guard);
        Assert.DoesNotContain("new MemoryStream()", export);
        Assert.Contains("attachment == _exportAttachmentGeneration", export);
        Assert.Contains("RequireCurrentActCommand(target);", export);
        Assert.Contains("if (_exportInProgress) return;", export);
        Assert.Contains("await Task.Run(prepared.Dispose);", export);
    }

    [Fact]
    public void OwnedActPublicationDoesNotQueueBetweenFinalGuardAndCommit()
    {
        var code = AppResourceSource.ReadSource("ActsEditorView.Export.cs").Replace("\r\n", "\n");
        var stage = code.IndexOf("var renderMs = timings.ElapsedMilliseconds;", StringComparison.Ordinal);
        var end = code.IndexOf("System.Diagnostics.Trace.WriteLine", stage, StringComparison.Ordinal);
        Assert.True(stage >= 0 && end > stage);
        var route = code[stage..end];
        var probe = route.IndexOf("await SqlServerKsPrintData.RequireOwnedExportUnchangedAsync(", StringComparison.Ordinal);
        var guard = route.IndexOf("RequireExportContext();", probe < 0 ? 0 : probe, StringComparison.Ordinal);
        Assert.True(probe >= 0 && guard > probe);
        Assert.Contains("target.ConnectionString, exportNonce, exportCursor, exportKinds, token", route);
        Assert.Matches(@"RequireExportContext\(\);\s*}\s*timings\.Restart\(\);\s*if \(target\.ScopedNonce is null\)\s*await Task\.Run\(prepared\.Publish\);\s*else\s*prepared\.Publish\(\);", route);
    }

    [Fact]
    public void GroupExportsStageInBackgroundAndGuardPublication()
    {
        var code = AppResourceSource.ReadSource("KsGroupReportWindow.xaml.cs")
            .Replace("\r\n", "\n");
        Assert.Contains("private async void Excel_Click(", code);
        Assert.Contains("private async void Pdf_Click(", code);
        Assert.Contains("private async void Vor_Click(", code);
        Assert.Contains("KsCustomerForms.Create(p)", code);
        Assert.Contains("await _scopedRead(token)", code);
        Assert.Contains("!IsScopedReadOnly && !_closed", code);
        Assert.Contains("allowFill:!IsScopedReadOnly", code);
        Assert.Contains("KsPdfForms.Create(p)", code);
        Assert.Contains("KsVorForms.Create(p, act.Id)", code);
        Assert.Contains("_vorMenuAct = SelectedReportAct();", code);
        Assert.Contains("!ReferenceEquals(act, ActGrid.SelectedItem)", code);
        Assert.Contains("a.Id == act.Id && a.ContractId == act.ContractId", code);
        Assert.DoesNotContain("?? p.Report.Acts.FirstOrDefault()", code);
        Assert.Contains("if (r.Acts.Count == 1) ActGrid.SelectedItem = r.Acts[0];", code);
        Assert.Contains("if (_closed || _exportInProgress) return;", code);
        Assert.Contains("ContractDocumentSave.Destination(owner,", code);
        Assert.Contains("if (path is null || !IsCurrent()) return;", code);
        Assert.Contains("_actSelectionGeneration++;", code);
        Assert.Contains("_vorMenuSelectionGeneration = _actSelectionGeneration;", code);
        Assert.Contains("IsScopedReadOnly && _vorMenuSelectionGeneration != _actSelectionGeneration", code);
        Assert.Contains("selectedAct: act", code);
        Assert.Contains("IsLoaded && IsVisible && ReferenceEquals(package, _package)", code);
        Assert.Contains("selectionGeneration == _actSelectionGeneration", code);
        Assert.Contains("ReferenceEquals(selectedAct, ActGrid.SelectedItem)", code);
        Assert.Contains("new[] { printPackage }, () => IsCurrent() && IsLoaded && IsVisible", code);
        Assert.Contains("await Task.Run(() => ExportFilePublication.Stage(destination, render), token);", code);
        var check = code.IndexOf("if (!IsCurrent()) return;", code.IndexOf("ExportFilePublication.Stage(destination, render)", StringComparison.Ordinal), StringComparison.Ordinal);
        var probe = code.IndexOf("await SqlServerKsPrintData.RequireOwnedExportUnchangedAsync", StringComparison.Ordinal);
        var finalGuard = code.IndexOf("if (!IsCurrent()) return;", probe < 0 ? 0 : probe, StringComparison.Ordinal);
        var publish = code.IndexOf("prepared.Publish();", StringComparison.Ordinal);
        var cancellation = code.IndexOf("token.ThrowIfCancellationRequested();", StringComparison.Ordinal);
        Assert.True(check >= 0 && probe > check && finalGuard > probe && publish > finalGuard && cancellation > publish);
        Assert.Contains("package.ReadCursor, package.ReadKinds, token", code);
        Assert.Contains("visit == _visibilityGeneration", code);
        Assert.Contains("IsVisibleChanged += (_,_) => ++_visibilityGeneration", code);
        Assert.Matches(@"if \(IsScopedReadOnly\)\s*prepared\.Publish\(\);\s*else\s*await Task\.Run", code[finalGuard..]);
        Assert.Contains("_lifetime.Cancel();", code);
        Assert.Contains("catch (OperationCanceledException) when (token.IsCancellationRequested)", code);
        Assert.Contains("await Task.Run(prepared.Dispose);", code);
        Assert.Contains("if (!_closed) SetExportButtons(_package is not null);", code);
        Assert.DoesNotContain("XlsxExport.SaveCreatedWorkbook(", code);
        Assert.DoesNotContain("KsPdfForms.Save(", code);
    }

    [Fact]
    public void ContractorReadUsesBoundedObjectScopedParameterizedBatches()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerKsPrintData.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var code = File.ReadAllText(Path.Combine(db, "SqlServerKsPrintData.Contractors.cs"));
        var package = File.ReadAllText(Path.Combine(db, "SqlServerKsPrintData.cs"));
        Assert.Contains("documents.GroupBy(d => d.ObjectId).SelectMany(g => g.Chunk(500))", code);
        Assert.Contains("WHERE c.object_id=@obj AND c.id IN (", code);
        Assert.Contains("cmd.Parameters.Add(\"@obj\", SqlDbType.BigInt).Value = batch[0].ObjectId;", code);
        Assert.Contains("cmd.Parameters.Add(parameters[i], SqlDbType.BigInt).Value = batch[i].Id;", code);
        Assert.Contains("RequireContractorCoverage(documents, contractors);", code);
        Assert.Contains("ReadContractors(conn, scope.Documents, token, transaction)", package);
        Assert.Contains("SqlServerKsRequisites.Read(conn, contractId, token, transaction)", package);
        Assert.Contains("SqlServerAgreements.ReadEnabled(conn, objectId, transaction, token)", package);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", package);
        Assert.Contains("SqlFeedSnapshot.CaptureSchema32ReadCursor", package);
        Assert.Contains("internal SqlWriteFeedCursor? ReadCursor { get; init; }", package);
        Assert.Contains("var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);", package);
        Assert.Contains("return read(conn,tx,scope,cursor,kinds,ct);", package);
        Assert.Contains("with { ReadCursor = cursor, ReadKinds = kinds }", package);
        Assert.Equal(2, package.Split("SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct)", StringSplitOptions.None).Length - 1);
        Assert.Contains("ScopeReports(readCursor is null ? snapshot : snapshot with { ReadCursor = readCursor, ReadKinds = readKinds }, reports, token)", package);
        Assert.Contains("probeCursor:cursor,probeKinds:kinds", package);
        Assert.Contains("if(!checkpoint.Unchanged || checkpoint.HistoryLost)", package);
        Assert.Contains("if(cursor is not { IsPartial:false } || kinds is null)", package);
        Assert.Contains("snapshot with { Report = report, Lines = lines[index].AsReadOnly() }", package);
        Assert.Contains("ReadGroupCore(conn,contractId,scope,groupKey", package);
        Assert.Contains("KsLegalRequisites.RequirePrintAgreement(scope, report, legalSources, groupReport)", package);
    }

}

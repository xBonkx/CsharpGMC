using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsAsyncExportSourceTests
{
    [Fact]
    public void StandaloneActProofUsesExactNativeSheetAndAppliedNumbering()
    {
        var system = new SqlServerActs.ActSheetSystem(4, "System", false, 0);
        var row = new SqlServerActs.ActSheetRow(10, 4, "1", "Name", "m", 2m, 4m, 3m, false, "I",
            8, 2m, "1+1", 4m, 3m, 0m, 2m, true) { NativeLineBits = (1, 2, 3) };
        SqlServerActs.ActSheetData Sheet() => new([system with { }], [row with { }],
            new Dictionary<long, string> { [10] = "1" }, new Dictionary<long, string> { [10] = "1.1" }, true, "r4");
        var expected = Sheet();
        var fresh = Sheet();
        Assert.True(SqlServerKsPrintData.SameEditorSheet(expected, fresh));
        Assert.False(SqlServerKsPrintData.SameEditorSheet(expected,
            fresh with { Positions = [row with { NativeLineBits = (2, 2, 3) }] }));
        Assert.False(SqlServerKsPrintData.SameEditorSheet(expected,
            fresh with { Positions = [row with { LineFormula = "2+0" }] }));
        Assert.False(SqlServerKsPrintData.SameEditorSheet(expected,
            fresh with { Positions = [row with { LineId = 9 }] }));
        Assert.False(SqlServerKsPrintData.SameEditorSheet(expected,
            fresh with { Systems = [system with { ParentId = 5 }] }));
        Assert.False(SqlServerKsPrintData.SameEditorSheet(expected,
            fresh with { RefNumbers = new Dictionary<long, string> { [10] = "2" } }));
        Assert.False(SqlServerKsPrintData.SameEditorSheet(expected, fresh with { NumManual = false }));
        Assert.False(SqlServerKsPrintData.SameEditorSheet(expected, fresh with { Form = "dns" }));
    }

    [Fact]
    public void StandaloneActBatchProofBindsEveryRealWorkbookTabInOrderAndKeepsBoundedHistory()
    {
        var day = new DateTime(2026, 12, 17);
        var first = GroupPackage(day);
        var second = GroupPackage(day.AddDays(1));
        var epoch = Guid.NewGuid();
        var displayed = new SqlWriteFeedCursor(epoch, 10, 2, 9);
        var final = new SqlWriteFeedCursor(epoch, 11, 2, 9);
        IReadOnlySet<string> kinds = new HashSet<string>();
        var page = new SqlWriteFeedPage(final, [new(Guid.NewGuid(), Guid.NewGuid(), epoch, "", 11,
            [new(SqlWriteEntity.Contract, 77, "number")])]);
        Assert.Same(final, SqlKpExportProjection.Confirm(displayed, kinds, page, 10, kinds, () =>
            SqlServerKsPrintData.SameEditorExport([first, second], [GroupPackage(day), GroupPackage(day.AddDays(1))], default)));
        Assert.False(final.IsCompletedContinuationOf(new SqlWriteFeedCursor(epoch, 12, 2, 9)));
        Assert.False(SqlServerKsPrintData.SameEditorExport([first, second], [second, first], default));
        Assert.False(SqlServerKsPrintData.SameEditorExport([first, second], [first], default));
        Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(displayed, kinds, page, 11, kinds,
            () => throw new InvalidOperationException("Expired history cannot allow a final reread.")));
    }

    [Fact]
    public void StandaloneActExportReconcilesLaterReadWithAcceptedNativeEditorBeforeRendering()
    {
        var ui = AppResourceSource.ReadSource("ActsEditorView.Export.cs");
        Assert.Contains("requiredEditorDisplay: proof", ui);
        Assert.Contains("SameEditorSheet(sheet, freshSheet)", ui);
        Assert.Contains("appliedOptions", ui);
        Assert.Contains("validatedCursor = await SqlServerKsPrintData.ProveOwnedEditorExportAsync", ui);
        Assert.Contains("validatedCursor is not null && !validatedCursor.IsCompletedContinuationOf(observed)", ui);
    }

    [Fact]
    public void ReadOnlyGroupProofBindsFullRowsWitnessesLegalScopeDeductionsAndHistory()
    {
        var day = new DateTime(2026, 12, 17);
        var original = GroupPackage(day);
        var reloaded = GroupPackage(day);
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 10, 2, 9);
        var next = new SqlWriteFeedCursor(epoch, 11, 2, 9);
        IReadOnlySet<string> kinds = new HashSet<string>();
        var news = new SqlWriteFeedPage(next, [new(Guid.NewGuid(), Guid.NewGuid(), epoch, "", 11,
            [new(SqlWriteEntity.Contract, 77, "number")])]);
        Assert.Same(next, SqlKpExportProjection.Confirm(cursor, kinds, news, 10, kinds,
            () => SqlServerKsPrintData.SameGroupExport(original, reloaded)));
        Assert.False(next.IsCompletedContinuationOf(new SqlWriteFeedCursor(epoch, 12, 2, 9)));

        var changed = new[]
        {
            reloaded with { Lines = [reloaded.Lines[0] with { Witness = reloaded.Lines[0].Witness!.Value with { Formula = "2+0" } }] },
            reloaded with { Lines = [reloaded.Lines[0] with { Witness = reloaded.Lines[0].Witness!.Value with { ActLineId = 99 } }] },
            reloaded with { Sections = [new(5, 1, "Other")] },
            reloaded with { Report = reloaded.Report with { Deductions = new(0m, 1m) } },
            reloaded with { Report = reloaded.Report with { Previous = [new("Old", day.AddDays(-1), 2m, 0m, 2m)] } },
            reloaded with { Requisites = reloaded.Requisites with { CustomerPosition = "Other" } },
            reloaded with { LegalAgreements = new Dictionary<long, KsLegalRequisites.Agreement>
                { [1] = reloaded.LegalAgreements[1] with { Number = "Other" } } },
            reloaded with { Contractors = new Dictionary<long, SqlServerKsPrintData.Contractor>
                { [1] = reloaded.Contractors[1] with { SignerPosition = "Other" } } },
            reloaded with { Scope = reloaded.Scope with { OptionalDeductionsActIds = new HashSet<long>() } }
        };
        foreach (var fresh in changed)
            Assert.Throws<SqlWriteDependencyException>(() => SqlKpExportProjection.Confirm(cursor, kinds, news, 10, kinds,
                () => SqlServerKsPrintData.SameGroupExport(original, fresh)));
    }

    private static SqlServerKsPrintData.Package GroupPackage(DateTime day)
    {
        var act = new SqlServerActs.ActInfo(2, "A", day, day, day, true, 1, 4m, ContractId: 1, Ks3Net: 4m);
        var scope = new SqlServerKsContractScope.Scope(1, "A",
            [new(1, 12, "main", "A", "B", null, "r4", 20m, "Site")], [act])
            { OptionalDeductionsActIds = new HashSet<long> { 2 }, LegalAgreementId = 3 };
        var report = new KsGroupReport("A", "A", day, day, day, 4m, 0m, 4m, 4m, 4m, [act], [])
            { Deductions = new(1m, 0m) };
        var line = new SqlServerKsPrintData.Line(2, "S", "N", "m", "1", 2m, 2m, 0m, false)
            { Witness = new(10, 4, BitConverter.DoubleToInt64Bits(2.0), BitConverter.DoubleToInt64Bits(2.0), null, "1+1") };
        var contractor = new SqlServerKsPrintData.Contractor(1, "Date", "Company", "Legal", "Chief", "Name");
        return new(scope, report, new(12, "Site", "Customer", "Site", "Org", "Chief", "Name",
            "", "", "", "", "Work", "", "Part"), [line],
            new Dictionary<long, SqlServerKsPrintData.Contractor> { [1] = contractor })
        {
            Sections = [new(5, 1, "S")],
            LegalAgreements = new Dictionary<long, KsLegalRequisites.Agreement> { [1] = new(3, "A", "Date", contractor) }
        };
    }

    [Fact]
    public void ReadOnlyGroupExportProvesTheSameLaunchRouteAndFinalFloor()
    {
        var ui = AppResourceSource.ReadSource("KsGroupReportWindow.xaml.cs");
        Assert.Contains("ProveOwnedGroupExportAsync(_connectionString,", ui);
        Assert.Contains("_contractId, _groupKey, _selectedActIds, _memberActId, package, ct", ui);
        Assert.Contains("proved.IsCompletedContinuationOf(_scopedReadFloor!.Invoke())", ui);
    }

    [Fact]
    public void ExportsAwaitWorkerAndPublishOnlyAfterContextCheck()
    {
        var code = AppResourceSource.ReadSource("ActsEditorView.Export.cs");
        var start = code.IndexOf("private async void ExportAct_Click(", StringComparison.Ordinal);
        var end = code.Length; // ExportGroup_Click was retired; all remaining handlers belong to this editor export route.
        Assert.True(start >= 0 && end > start);
        var export = code[start..end];
        Assert.DoesNotContain("GetAwaiter().GetResult()", export);
        Assert.Contains("private async void ExportVor_Click(", export);
        Assert.Contains("private async void ExportAll_Click(", export);
        Assert.Contains("await read(token, proof)", export);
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
        var snapshotRead = export.IndexOf("var snapshot = await read(token, proof);", StringComparison.Ordinal);
        var evidence = export.IndexOf("(exportCursor, exportKinds) = snapshot switch", StringComparison.Ordinal);
        var evidenceGuard = export.IndexOf("RequireExportContext();", evidence, StringComparison.Ordinal);
        Assert.True(snapshotRead >= 0 && evidence > snapshotRead && evidenceGuard > evidence);
        Assert.Contains("await Task.Run(() => ExportFilePublication.Stage(destination,", export);
        Assert.Contains("phases = render(snapshot, stream, token);", export);
        Assert.Contains("token.ThrowIfCancellationRequested();", export);
        Assert.Contains("build={phases.BuildMs}ms; save={phases.SaveMs}ms", export);
        var stage = export.IndexOf("phases = render(snapshot, stream, token);", StringComparison.Ordinal);
        var guard = export.IndexOf("RequireExportContext(allowObservedAdvance: true);", stage, StringComparison.Ordinal);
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
        var probe = route.IndexOf("await SqlServerKsPrintData.ProveOwnedEditorExportAsync(", StringComparison.Ordinal);
        var guard = route.IndexOf("RequireExportContext();", probe < 0 ? 0 : probe, StringComparison.Ordinal);
        Assert.True(probe >= 0 && guard > probe);
        Assert.Contains("rendered!, exportCursor, exportKinds, token", route);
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
        Assert.Contains("bool CurrentWarning() => IsCurrent() && IsLoaded && IsVisible", code);
        Assert.Contains("ReferenceEquals(printPackage, _package)", code);
        Assert.Contains("CurrentWarning, allowFill:!IsScopedReadOnly, openOwnedFill: openOwnedFill", code);
        Assert.Contains("await Task.Run(() => ExportFilePublication.Stage(destination, render), token);", code);
        var check = code.IndexOf("if (!IsCurrent()) return;", code.IndexOf("ExportFilePublication.Stage(destination, render)", StringComparison.Ordinal), StringComparison.Ordinal);
        var publication = code.IndexOf("!await prepared.PublishIfProvenAsync(IsCurrent,", StringComparison.Ordinal);
        var probe = code.IndexOf("ct => SqlServerKsPrintData.ProveOwnedGroupExportAsync", StringComparison.Ordinal);
        var floor = code.IndexOf("proved => proved.IsCompletedContinuationOf(_scopedReadFloor!.Invoke())", StringComparison.Ordinal);
        var cancellation = code.IndexOf("token.ThrowIfCancellationRequested();", floor < 0 ? 0 : floor, StringComparison.Ordinal);
        var legacyPublish = code.IndexOf("prepared.Publish();", cancellation < 0 ? 0 : cancellation, StringComparison.Ordinal);
        Assert.True(check >= 0 && publication > check && probe > publication && floor > probe &&
            cancellation > floor && legacyPublish > cancellation);
        Assert.Contains("_contractId, _groupKey, _selectedActIds, _memberActId, package, ct", code);
        Assert.Contains("visit == _visibilityGeneration", code);
        var visibility = code.IndexOf("IsVisibleChanged += (_, _)", StringComparison.Ordinal);
        var advanceVisit = code.IndexOf("++_visibilityGeneration;", StringComparison.Ordinal);
        var visibleRead = code.IndexOf("if (IsScopedReadOnly && IsVisible) StartInitialRead();", StringComparison.Ordinal);
        Assert.True(visibility >= 0 && visibility < advanceVisit && advanceVisit < visibleRead);
        Assert.Matches(@"if \(IsScopedReadOnly\)\s*\{\s*if \(!await prepared\.PublishIfProvenAsync", code[check..]);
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
        Assert.Contains("SqlServerAgreements.CompaniesForLegalCards(conn, transaction, cards.Values, token)", package);
        Assert.DoesNotContain("SqlServerAgreements.Companies(conn, transaction, token)", package);
        Assert.Contains("legalSources[id] = KsLegalRequisites.FromLegalCard(id, legal, companies)", package);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async", package);
        Assert.Contains("SqlFeedSnapshot.CaptureSchema32ReadCursor", package);
        Assert.Contains("internal SqlWriteFeedCursor? ReadCursor { get; init; }", package);
        Assert.Contains("var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);", package);
        Assert.Contains("return read(conn,tx,scope,cursor,kinds,ct);", package);
        Assert.Contains("with { ReadCursor = cursor, ReadKinds = kinds }", package);
        Assert.Equal(2, package.Split("SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct)", StringSplitOptions.None).Length - 1);
        Assert.Contains("ScopeReports(readCursor is null ? snapshot : snapshot with { ReadCursor = readCursor, ReadKinds = readKinds }, reports, token)", package);
        Assert.Contains("SqlKpExportProjection.VerifyAsync<IReadOnlyList<Package>>(cs, nonce, renderedCursor, renderedKinds,", package);
        Assert.Contains("fresh => SameEditorExport(rendered, fresh, token), token", package);
        var proof = File.ReadAllText(Path.Combine(db, "SqlKpExportProjection.cs"));
        Assert.Contains("if (cursor is not { IsPartial: false } || kinds is null)", proof);
        Assert.Contains("SqlWriteNotificationFeed.ReadCompleteWindow(conn, tx, cursor, out var minimum, token: ct)", proof);
        Assert.Contains("!SqlFeedSnapshot.CannotRetainHistory(page.Cursor, cursor, minimum)", proof);
        Assert.Contains("snapshot with { Report = report, Lines = lines[index].AsReadOnly() }", package);
        Assert.Contains("ReadGroupCore(conn,contractId,scope,groupKey", package);
        Assert.Contains("KsLegalRequisites.RequirePrintAgreement(scope, report, legalSources, groupReport)", package);
    }

}

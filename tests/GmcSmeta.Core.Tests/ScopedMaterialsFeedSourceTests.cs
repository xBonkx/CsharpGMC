namespace GmcSmeta.Core.Tests;

public sealed class ScopedMaterialsFeedSourceTests
{
    [Fact]
    public void MissingOrRevokedMaterialsUseOneFullPollOnlyWhileTheOriginalVisitRemainsIdle()
    {
        var feed = Source("EstimateView.ScopedMaterialsFeed.cs");
        var gate = feed[feed.IndexOf("private bool CanPollScopedMaterials(bool foreground = false)", StringComparison.Ordinal)..
            feed.IndexOf("private async Task PollScopedMaterialsAsync(bool foreground = false)", StringComparison.Ordinal)];
        Assert.DoesNotContain("_materialsData is not null", gate);
        Assert.DoesNotContain("_materialsRevision.Length != 0", gate);
        Assert.Contains("!HasGridEdit(MaterialsGrid)", gate);
        Assert.Contains("Keyboard.FocusedElement is TextBox", gate);
        var poll = feed[feed.IndexOf("if (!CanPollScopedMaterials(foreground)", StringComparison.Ordinal)..];
        Assert.Contains("var canProbe = previous is not null && displayed is { IsPartial: false }", poll);
        Assert.Contains("ReferenceEquals(basis, displayed) && displayed.IsCompletedContinuationOf(owner)", poll);
        Assert.Contains("initialRevision.Length != 0 && initialRevision == revision", poll);
        Assert.Contains("var checkpoint = canProbe", poll);
        Assert.Contains(": CaptureMaterialsRecoveryCheckpoint(conn, tx, ct, owner, basis, observed)", poll);
        Assert.Contains("var published = canProbe &&", poll);
        Assert.Equal(1, poll.Split("RunOwnedSchema32Async").Length - 1);
        Assert.Contains("ReferenceEquals(document, _estimate) && ReferenceEquals(basis, _materialsFeedBasis)", poll);
        Assert.Contains("_materialsLoadVersion == version && _materialsFeedVisit == visit", poll);
        Assert.Contains("_serverRevision == revision && _materialsRevision == initialRevision", poll);
        Assert.Contains("!token.IsCancellationRequested && CanPollScopedMaterials(foreground)", poll);
        var changed = poll.IndexOf("if (result.Snapshot is { } snapshot)", StringComparison.Ordinal);
        var capture = poll.IndexOf("var options = CaptureMaterialsProjectionOptions();", StringComparison.Ordinal);
        Assert.True(changed >= 0 && capture > changed);
        Assert.Contains("if (viewAtStart != (_materialsMode, _materialsSort, _materialsOrderVersion)) return;", poll[changed..capture]);
        var prepare = poll.IndexOf("var prepared = await", StringComparison.Ordinal);
        var publish = poll.IndexOf("else PublishScopedMaterialsSnapshot(snapshot, prepared, revision,", StringComparison.Ordinal);
        Assert.True(prepare >= 0 && publish > prepare && poll[prepare..publish].Contains("if (!Current()"));
    }

    [Fact]
    public void SettledMaterialsUsesSharedWorkerAndOnlyReadsFullSnapshotOnChangedWindow()
    {
        var timer = Source("EstimateView.ScopedFeed.cs");
        Assert.Contains("MaterialsPanel.IsVisibleChanged", timer);
        Assert.Contains("await PollScopedMaterialsAsync();", timer);
        var route = Source("EstimateView.ScopedMaterialsFeed.cs");
        // A no-op poll advances the probe, not the originals still backing the grid.
        Assert.Contains("probeCursor: probeCursor, probeKinds: probeKinds, retainedDisplayed: SqlFeedSnapshot.OldestDisplayed(owner,displayed))", route);
        Assert.Contains("_materialsFeedVisit == visit", route);
        Assert.Contains("!HasGridEdit(MaterialsGrid)", route);
        Assert.Contains("ReferenceEquals(displayed, _scopedMaterialsCursor)", route);
        Assert.Contains("!checkpoint.Unchanged && checkpoint.Cursor.IsCompletedContinuationOf(owner)", route);
        Assert.Contains("checkpoint.Cursor.IsCompletedContinuationOf(probeCursor)", route);
        Assert.Contains("!result.Checkpoint.Cursor.IsCompletedContinuationOf(probeCursor)", route);
        Assert.Contains("_materialsFeedObserved = scoped.Cursor;", route);
        Assert.Contains("_materialsFeedBasis = scoped.Cursor;", route);
        Assert.Contains("_materialsFeedKinds = scoped.EnabledKinds;", route);
        Assert.Contains("MinimumValidVersion = checkpoint.MinimumValidVersion",route);
        Assert.Contains("RequestExpiredParentReadback(parent,scoped.Cursor,scoped.MinimumValidVersion)",route);
        Assert.Contains("ReadScopedMaterialsSnapshot(conn, tx, nonce, contract, kind, checkpoint, ct, stageGroupHint,ordinaryHint:ordinaryHint,companyFirstHint:companyFirstHint,derivedParent:derivedParent)", route);
        Assert.Contains("SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint", route);
        Assert.Contains("token, companyFirstHint,companyRootExclusion), checkpoint.HistoryLost)", route);
        Assert.Contains("CaptureMaterialsCompanyRootExclusion(tx,contract,kind,checkpoint,common,articles,stageGroupHint)", route);
        // Таблица, операнды наценки и граф читают позиции одним пакетом; без допуска графа
        // наценка тоже недоступна, поэтому отдельного legacy-чтения не появляется.
        Assert.Contains("SqlMaterialsSnapshotRead.Read(conn, tx, contract, token,", route);
        Assert.Contains("graphAndMarkup: financial, displayReady: displayReady,", route);
        Assert.Contains("captureRootExtras: financial && enabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)", route);
        Assert.Contains("openingSales:financial && !checkpoint.HistoryLost?SqlOrdinarySaleOpening.Begin(tx,contract,nonce,cursor,ordinaryHint):null", route);
        Assert.Contains("Markup = ReadScopedMaterialsMarkup(common, data, cursor)", route);
        Assert.Contains("Financial = ReadScopedFinancialBasis(conn, tx, nonce, contract, cursor, enabledKinds, token, shared: common)", route);
        Assert.DoesNotContain("SqlMaterialMarkupOriginal.ReadCurrent(", route);
        Assert.DoesNotContain("ReadRootMembership(", route);
        Assert.Contains("var probeKinds = _materialsFeedKinds;", route);
        var revoke=route.IndexOf("_scopedMaterialsCursor = null;",StringComparison.Ordinal);
        Assert.True(revoke>=0);
        Assert.DoesNotContain("_materialsFeedObserved = null",route);
        Assert.Equal(1, route.Split("RunOwnedSchema32Async", StringSplitOptions.None).Length - 1);
        var normalPoll = route[route.IndexOf("if (!CanPollScopedMaterials(foreground)", StringComparison.Ordinal)..];
        Assert.DoesNotContain("LoadMaterialsAsync", normalPoll);
        Assert.Equal(1, route.Split("await LoadMaterialsAsync(force: true, supplierRetry: pending)", StringSplitOptions.None).Length - 1);
        Assert.Contains("if (!Current() || _materialsMode != options.Mode || _materialsSort != options.Sort || options.OrderVersion != _materialsOrderVersion) return;", route);
        Assert.Contains("PublishScopedMaterialsSnapshot(scoped, prepared, expected, supplierPublication, supplierMatches,", Source("EstimateView.Materials.cs"));
        Assert.Contains("!_materialsProjection.IsPending && !_materialsSearchProjection.IsPending", route);
        Assert.Contains("ReferenceEquals(previous, _materialsData)", route);
        Assert.Contains("ReferenceEquals(observed, _materialsFeedObserved)", route);
        Assert.Contains("!System.Windows.Interop.ComponentDispatcher.IsThreadModal", route);
        Assert.Contains("Mouse.LeftButton == MouseButtonState.Released", route);
        var pollFailure = route[route.LastIndexOf("catch (Exception ex)", StringComparison.Ordinal)..];
        Assert.Contains("if (!Current()) return;", pollFailure);
        Assert.Contains("_materialsRevision = \"\";", pollFailure);
        Assert.Contains("_scopedMaterialsCells = null;", pollFailure);
        Assert.Contains("_scopedMaterialsArticles = null;", pollFailure);
        Assert.Contains("_scopedMaterialsCursor = null;", pollFailure);
        Assert.DoesNotContain("_materialsFeedObserved = null", pollFailure);
        Assert.Contains("UpdateUndoButtons();", pollFailure);
        Assert.Contains("ReferenceEquals(_materialsKpPublished, previous)", route);
        Assert.Contains("ReferenceEquals(ordered.Data, previous)", route);
        Assert.Contains("MaterialsProjection.TryReuseEqualReadback(previous, snapshot.Data, token)", route);
        var equalBranch = route[route.IndexOf("if (prepared is null)", StringComparison.Ordinal)..
            route.IndexOf("else PublishScopedMaterialsSnapshot(snapshot, prepared, revision,", StringComparison.Ordinal)];
        Assert.Contains("PublishScopedMaterialsEvidence(snapshot);", equalBranch);
        Assert.Contains("UpdateUndoButtons();", equalBranch[equalBranch.IndexOf("_materialsRevision = revision;", StringComparison.Ordinal)..]);
        Assert.DoesNotContain("MaterialsRebuild", equalBranch);
        Assert.Contains("_scopedMaterialsCells = scoped.Cells;", route);
        Assert.Contains("_scopedMaterialsArticles = scoped.Articles;", route);
        var publishStart = route.IndexOf("private void PublishScopedMaterialsSnapshot(", StringComparison.Ordinal);
        var publishEnd = route.IndexOf("private void PublishScopedMaterialsEvidence(", publishStart, StringComparison.Ordinal);
        var publication = route[publishStart..publishEnd];
        var fence = publication.IndexOf("_materialsRevision = \"\";", StringComparison.Ordinal);
        var cache = publication.IndexOf("MaterialsPrepareCache();", StringComparison.Ordinal);
        var rebuild = publication.IndexOf("MaterialsRebuild(preserveRows: true,preferAddressedGroupPatch:preferAddressedGroupPatch);", StringComparison.Ordinal);
        var evidence = publication.IndexOf("PublishScopedMaterialsEvidence(scoped);", StringComparison.Ordinal);
        var admit = publication.IndexOf("_materialsRevision = localRevision;", StringComparison.Ordinal);
        Assert.True(fence >= 0 && cache > fence && rebuild > cache && evidence > rebuild && admit > evidence);
        Assert.Contains("UpdateUndoButtons();", publication[admit..]);
        Assert.Contains("if (scoped.HistoryLost) ClearScopedEstimateHistory();", route);
        var publishEvidence = route[publishEnd..route.IndexOf("private bool CanPollScopedMaterials(bool foreground = false)", publishEnd, StringComparison.Ordinal)];
        var historyFence = publishEvidence.IndexOf("if (scoped.HistoryLost) ClearScopedEstimateHistory();", StringComparison.Ordinal);
        Assert.True(historyFence >= 0 && historyFence < publishEvidence.IndexOf("_scopedMaterialsCursor = scoped.Cursor;", StringComparison.Ordinal));
        Assert.Contains("_scopedMaterialsCells = null;", publication[admit..]);
        Assert.Contains("_scopedMaterialsArticles = null;", publication[admit..]);
        Assert.Contains("_scopedMaterialsCursor = null;", publication[admit..]);
        Assert.DoesNotContain("_materialsFeedObserved = null", publication);
        Assert.Contains("ReadDirectOwned(conn, tx, contract, kind, token,", route);
        Assert.Contains("includeTransportNote: true", route);
        var materials = Source("EstimateView.Materials.cs");
        var click = materials[materials.IndexOf("private async void MatTileTrans_Click", StringComparison.Ordinal)..];
        var owned = click.IndexOf("await EditScopedMaterialsTransportAsync();", StringComparison.Ordinal);
        var legacy = click.IndexOf("SqlServerCostOperations.SaveTransport", StringComparison.Ordinal);
        Assert.True(owned >= 0 && legacy > owned);
        Assert.Contains("return;", click[owned..legacy]);
        var scoped = click[click.IndexOf("private async Task EditScopedMaterialsTransportAsync", StringComparison.Ordinal)..];
        Assert.Contains("original.SameTransportEvidence(fresh)", scoped);
        Assert.Contains("ReferenceEquals(original, _scopedMaterialsArticles)", scoped);
        Assert.Contains("ReferenceEquals(displayed, _scopedMaterialsCursor)", scoped);
        Assert.Contains("SqlServerCostOperations.ReadSupplierCosts(conn, tx, contract, false, ct)", scoped);
        Assert.Contains("SqlTotalsArticleCommand.CreateOwnedTransport(nonce, original", scoped);
        Assert.Contains("await SubmitScopedEstimateAsync", scoped);
        Assert.Contains("new CostTransportDialog(current, suppliers, original.Locked.Value is true,", scoped);
        Assert.Contains("original.StageGroup && !groupTransport ?", scoped);
        Assert.Contains("original.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount)", scoped);
        Assert.Contains("var groupTransport = stageTransport || parentTransport;", scoped);
        Assert.Contains("original.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount)", scoped);
        Assert.Contains("_scopedFeedKinds?.Contains(SqlStageTargetCommand.FixtureKind) == true", scoped);
        Assert.Contains("groupTransport && dialog.CustomerAmount != current.Customer", scoped);
        Assert.Contains("SqlStageTargetCommand.CaptureOwnedParentMoneyAsync(connection, nonce,", scoped);
        Assert.Contains("SqlStageTargetCommand.CreateParentTransportOwnedSchema32(nonce, parent, original,", scoped);
        Assert.True(scoped.IndexOf("Контекст транспорта полного КП изменился.", StringComparison.Ordinal) <
            scoped.IndexOf("SqlStageTargetCommand.CreateParentTransportOwnedSchema32", StringComparison.Ordinal));
        Assert.Contains("SqlTotalsArticlePolicy.Prepare(SqlTotalsArticle.TransportAmount, dialog.CustomerAmount)", scoped);
        Assert.Contains("SqlStageTargetCommand.CaptureOwnedArticleMoneyAsync(connection, nonce,", scoped);
        Assert.Contains("SqlStageTargetCommand.CreateTransportOwnedSchema32(nonce, stage, original,", scoped);
        Assert.True(scoped.IndexOf("Контекст транспорта этапа изменился.", StringComparison.Ordinal) <
            scoped.IndexOf("SqlStageTargetCommand.CreateTransportOwnedSchema32", StringComparison.Ordinal));
        Assert.Contains("dialog.PreserveCalculationNote", scoped);
        var dialog = Source("CostTransportDialog.cs");
        Assert.Contains("_customer.Text == initialCustomerText", dialog);
        Assert.Contains("unchangedCost ? current.Cost", dialog);
        Assert.Contains("CalculationNote = current.Note", dialog);
        Assert.DoesNotContain("SqlServerDatabase.Revision", scoped);
        Assert.DoesNotContain("SqlServerCostOperations.SaveTransport", scoped);
        Assert.True(scoped.IndexOf("if (!Current()) throw", StringComparison.Ordinal) <
            scoped.IndexOf("await SubmitScopedEstimateAsync", StringComparison.Ordinal));
        Assert.Contains("_scopedMaterialsCursor = scoped.Cursor;", route);
        Assert.DoesNotContain("SqlServerDatabase.Revision", route);
    }

    [Fact]
    public void ExplicitMaterialsRecoveryKeepsLastDisplayedHistoryFloorAfterNoOpFeedAdvance()
    {
        var route = Source("EstimateView.Materials.cs");
        var read = route[route.IndexOf("private async Task LoadMaterialsAsync(", StringComparison.Ordinal)..
            route.IndexOf("private void MaterialsPrepareCache()", StringComparison.Ordinal)];
        Assert.Contains("var materialsBasis = _materialsFeedBasis;", read);
        Assert.Contains("CaptureMaterialsRecoveryCheckpoint(conn, tx, ct, owner, materialsBasis, observed)", read);
        var feed = Source("EstimateView.ScopedMaterialsFeed.cs");
        var checkpoint = feed[feed.IndexOf("private static SqlFeedSnapshot.OwnedProjectionCheckpoint CaptureMaterialsRecoveryCheckpoint(", StringComparison.Ordinal)..
            feed.IndexOf("private bool CanPollScopedMaterials(bool foreground = false)", StringComparison.Ordinal)];
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(owner, materialsBasis)", checkpoint);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(newestDisplay, observed)", checkpoint);
        Assert.Contains("SqlFeedSnapshot.OldestDisplayed(owner,materialsBasis)", checkpoint);
        Assert.Contains("displayed: oldestDisplay, probeCursor: newest", checkpoint);
        Assert.DoesNotContain("probeKinds:", checkpoint);
        var guard = read.IndexOf("!ReferenceEquals(materialsBasis, _materialsFeedBasis)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < read.IndexOf("PublishScopedMaterialsSnapshot(scoped", StringComparison.Ordinal));
    }

    [Fact]
    public void ReentrantMaterialsBindingCannotAdmitOrRevokeAnotherVisitsEvidence()
    {
        var route = Source("EstimateView.ScopedMaterialsFeed.cs");
        var publication = route[route.IndexOf("private void PublishScopedMaterialsSnapshot(", StringComparison.Ordinal)..
            route.IndexOf("private void PublishScopedMaterialsEvidence(", StringComparison.Ordinal)];
        Assert.Contains("_materialsFeedVisit == visit && _materialsLoadVersion == load", publication);
        Assert.Contains("ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor)", publication);
        Assert.Contains("ReferenceEquals(displayed, _scopedMaterialsCursor) && ReferenceEquals(observed, _materialsFeedObserved)", publication);
        Assert.Contains("ReferenceEquals(scoped.Data, _materialsData)", publication);
        var rebuild = publication.IndexOf("MaterialsRebuild(preserveRows: true,preferAddressedGroupPatch:preferAddressedGroupPatch);", StringComparison.Ordinal);
        var guard = publication.IndexOf("if (!PublicationCurrent()) return;", rebuild, StringComparison.Ordinal);
        var evidence = publication.IndexOf("PublishScopedMaterialsEvidence(scoped);", StringComparison.Ordinal);
        Assert.True(rebuild >= 0 && guard > rebuild && evidence > guard);
        var failedBinding = publication.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
        Assert.True(failedBinding > evidence);
        Assert.Contains("if (!PublicationCurrent()) return;", publication[failedBinding..]);

        var changed = route.IndexOf("else PublishScopedMaterialsSnapshot(snapshot, prepared, revision,", StringComparison.Ordinal);
        Assert.True(changed >= 0);
        var unchanged = route.IndexOf("_materialsFeedBasis = _scopedMaterialsCursor;", changed, StringComparison.Ordinal);
        Assert.True(unchanged > changed);
        Assert.Contains("return;", route[changed..unchanged]);
        Assert.Contains("if (!result.Checkpoint.Unchanged) return;", route[changed..unchanged]);
    }

    [Fact]
    public void ComponentRequestUsesAnExactRowAsSupplierHintAndDoesNotBookComponent()
    {
        var menu = Source("EstimateView.Materials.cs");
        Assert.Contains("selection is [var selected] && ReferenceEquals(hit, selected)", menu);
        Assert.Contains("IsSub: true, IsGroup: false, IsSystemHeader: false, Supplier.Length: > 0,", menu);
        Assert.Contains("Source.NativeProcurementId: > 0", menu);
        Assert.Contains("Заявка на обычные позиции поставщика…", menu);
        Assert.Contains("OpenScopedMaterialsRequestAsync(hit.Supplier, CanExecute)", menu);
        var route = Source("EstimateView.MaterialsRequest.cs");
        var hint = route.IndexOf("!string.Equals(dialog.Supplier, componentSupplier, StringComparison.Ordinal)", StringComparison.Ordinal);
        Assert.True(hint >= 0 && hint < route.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal));
        Assert.Contains("ScopedPublication = new(connection, nonce, snapshot, Current, CurrentFloor)", route);
        Assert.Contains("RequireMarkedRequestRows(snapshot, selectedSupplier, onlyNew, marked)", route);
        Assert.Contains("componentOwner?.Invoke() != false", route);
        Assert.Contains("ownerBeforeAdmission: () => !estimate.Locked && OwnerCurrent()", route);
    }

    [Fact]
    public void SupplierRequestUsesTheEstimateOwnerAndChecksExactAckAndUndo()
    {
        var materials=Source("EstimateView.Materials.cs");
        var click=materials[materials.IndexOf("private async void MaterialsRequest_Click",StringComparison.Ordinal)..
            materials.IndexOf("private async void MaterialsExport_Click",StringComparison.Ordinal)];
        var scoped=click.IndexOf("await OpenScopedMaterialsRequestAsync();",StringComparison.Ordinal);
        var legacy=click.IndexOf("SqlServerProcurement.SetProc(",StringComparison.Ordinal);
        Assert.True(scoped>=0 && legacy>scoped);
        Assert.Contains("return;",click[scoped..legacy]);
        var menuStart=materials.IndexOf("private void MaterialsGrid_ContextMenuOpening",StringComparison.Ordinal);
        Assert.True(menuStart>=0);
        var groupedMenu=materials.IndexOf("else if (scopedMarkup || scopedRequest || scopedSupplier || scopedCatalog)",menuStart,StringComparison.Ordinal);
        Assert.True(groupedMenu>menuStart);
        var nextMenu=materials.IndexOf("if (colorIds.Length > 0)",groupedMenu,StringComparison.Ordinal);
        Assert.True(menuStart>=0 && groupedMenu>menuStart && nextMenu>groupedMenu);
        Assert.Contains("var scopedRequest = scoped && (ids.Count > 0 || componentRequest) && ScopedMaterialsRequestReady;", materials[menuStart..groupedMenu]);
        Assert.Contains("if (scopedRequest) Add(componentRequest ?", materials[groupedMenu..nextMenu]);
        Assert.Contains("componentRequest ? async (_, _) => await OpenScopedMaterialsRequestAsync(hit.Supplier, CanExecute)", materials[groupedMenu..nextMenu]);
        Assert.Contains(": MaterialsRequest_Click, \"File\")", materials[groupedMenu..nextMenu]);
        var route=Source("EstimateView.MaterialsRequest.cs");
        Assert.Contains("captureRequestOriginals: true",route);
        Assert.Contains("visit == _materialsFeedVisit",route);
        Assert.Contains("version == _materialsLoadVersion",route);
        Assert.Contains("ReferenceEquals(displayed, _scopedMaterialsCursor)",route);
        Assert.Contains("ReferenceEquals(owner, _scopedCursor)",route);
        Assert.Contains("ReferenceEquals(data, _materialsData)",route);
        var saved=route.IndexOf("dialog.ShowDialog()",StringComparison.Ordinal);
        var proof=route.IndexOf("RequireMarkedRequestRows",StringComparison.Ordinal);
        var prepare=route.IndexOf("CreateOwnedSupplierRequest",StringComparison.Ordinal);
        var submit=route.IndexOf("await SubmitScopedEstimateAsync",StringComparison.Ordinal);
        Assert.True(proof>=0 && prepare>proof && saved>prepare && submit>saved);
        Assert.Contains("PrepareMarking = (selectedSupplier, onlyNew, marked, number)",route);
        Assert.Contains("return SqlWriteExecutor.Prepare(command.Intent, command);",route);
        Assert.Contains("dialog.PreparedMarking is not { } prepared",route);
        Assert.Contains("if (!Current() || estimate.Locked",route);
        Assert.Contains("snapshot.RequestBasis",route);
        Assert.Contains("recoveryPositions: command.PositionIds.ToArray()",route);
        Assert.DoesNotContain("SetProc(",route);
        Assert.DoesNotContain("SqlServerDatabase.Revision",route);
        Assert.DoesNotContain("new ProcurementPane(",route);
        var history=Source("EstimateView.ScopedDiscount.cs");
        Assert.Contains("SqlProcurementFieldCommand procurement => PrepareInverse(procurement.CreateInverse",history);
        Assert.Contains("SqlProcurementFieldCommand procurement => SqlWriteExecutor.Prepare",history);
        Assert.Contains("or SqlProcurementFieldCommand or", history);
        var structuralAck = history.IndexOf("return MatchesScopedStructuralChange(loaded,change)", StringComparison.Ordinal);
        Assert.True(structuralAck >= 0);
        var dispatch = history.LastIndexOf("if (pending.Command.Adapter is ", structuralAck, StringComparison.Ordinal);
        Assert.True(dispatch >= 0);
        Assert.Contains("SqlProcurementFieldCommand", history[dispatch..structuralAck]);
        Assert.Contains("return procurement.ReadRequestReceiptValues(conn, tx, contractId, ct);",
            Source("EstimateView.ScopedStructure.cs"));
    }

    [Fact]
    public void StandaloneComponentSupplierAssignmentKeepsNativeOwnershipAndLocalUndo()
    {
        var route = Source("EstimateView.Materials.Supplier.cs");
        Assert.Contains("original.NativeParentId == source.ParentId", route);
        Assert.Contains("root.ParentId is null && root.SystemId == source.SystemId", route);
        Assert.Contains("SqlSupplierChoice.TryResolveDirectoryName(basis.Directory, input", route);
        var core = Source("../GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs");
        var factory = core[core.IndexOf("internal static SqlProcurementFieldCommand AssignOwnedMaterialSupplier",
            StringComparison.Ordinal)..core.IndexOf("// The order dialog specifies stage", StringComparison.Ordinal)];
        Assert.Contains("rows.Length != 1 || rows[0].LegalOwner is not null || keys.Length != 0 || supplierTransition is not null", factory);
        Assert.Contains("explicitValues: row => (SqlWriteValue.From(desired?.Id), row.Companion!)", factory);
        Assert.Contains("!before.SameOwnership(now)", core);
        Assert.Contains("ReadRequestReceiptValues(connection, transaction, ContractId, default)", core);
        Assert.Contains("return new(advanced, inverse, supplierChoices", core);
    }

    [Fact]
    public void AllScopedMaterialsEditorsRequireOriginalVisitAndSnapshot()
    {
        var route = Source("EstimateView.Materials.cs");
        var start=route.IndexOf("private ScopedMaterialsEditor? CaptureMaterialsEdit(",StringComparison.Ordinal);
        var end=route.IndexOf("// Read only the original from the route",start,StringComparison.Ordinal);
        Assert.True(start>=0 && end>start);
        var capture=route[start..end];
        Assert.Contains("_materialsFeedVisit, _materialsData!, ScopedMaterialsFinancialSale(scopedRow, field, cursor)",capture);
        Assert.Contains("_scopedMaterialsEditor=CaptureMaterialsEdit(scopedRow,e.Column,field,cursor,nonce,ids,groupPrice);",route);
        Assert.Contains("CaptureMaterialsEdit(row,e.Column,field,cursor,nonce,[id],null)",route);
        var submit = route[route.IndexOf("private bool TrySubmitScopedMaterialsCell(", StringComparison.Ordinal)..
            route.IndexOf("private SqlWritePreparedCommand PrepareScopedMaterialsEdit(", StringComparison.Ordinal)];
        var guard = submit.IndexOf("editor.Visit != _materialsFeedVisit || !ReferenceEquals(editor.Snapshot, _materialsData) ||", StringComparison.Ordinal);
        Assert.True(guard >= 0);
        var noOp=submit.IndexOf("if ((field==\"purchase_price\" && editor.FinancialRoot is {} planRoot", StringComparison.Ordinal);
        Assert.True(noOp>guard);
        Assert.Contains("MaterialsEditorUnchanged(editor,input) && FinancialRootInputUnchanged(planRoot.Financial,row.PositionId,field,input)",submit[noOp..]);
        Assert.Contains("CostEditorUnchanged(editor.NativeLiteral,editor.Input,input)",route);
        Assert.Contains("editor.PreserveUntouchedRetail && NativeSaleEditorUnchanged(sale,input)",route);
        Assert.Contains("editor.Cursor != _scopedMaterialsCursor || editor.Nonce != _scopedReadNonce", submit[guard..noOp]);
        Assert.Contains("editor.Contract != _contractId", submit[guard..noOp]);
        Assert.Contains("!ids.SequenceEqual(editor.Ids))", submit[guard..noOp]);
        Assert.True(guard < submit.IndexOf("MaterialsEditPolicy.Validate(", StringComparison.Ordinal));
        Assert.True(guard < submit.IndexOf("PrepareScopedMaterialsEdit(originals", StringComparison.Ordinal));
    }

    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }
}

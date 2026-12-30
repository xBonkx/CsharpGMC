using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;
namespace GmcSmeta.Core.Tests;

public sealed class MaterialsSnapshotProjectionSourceTests
{
    private static string Read(string name,string project="GmcSmeta.Core")
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src",project))) root=root.Parent;
        Assert.NotNull(root);return File.ReadAllText(Path.Combine(root!.FullName,"src",project,name));
    }
    [Fact]
    public void LinkedOrdinaryMaterialsSaleUsesItsOwnBackgroundPreparationAndRetainsPurchaseGate()
    {
        var app = Read("EstimateView.Materials.cs", "GmcSmeta.App");
        Assert.Contains("ScopedMaterialsFinancialSale(row, field, cursor)", app);
        Assert.Contains("ReferenceEquals(editor.FinancialSale, _scopedMaterialsFinancial)", app);
        Assert.Contains("prepared = await Task.Run(", app);
        Assert.Contains("ownerBeforeAdmission: Current", app);
        Assert.Contains("ScopedExistingMaterialsPrice(row, field, cursor)", app);
    }

    [Fact]
    public void DerivedMaterialPriceRetainsIdleFullOwnerAndNeverEntersLeafQueue()
    {
        var app=Read("EstimateView.Materials.cs","GmcSmeta.App");
        var gate=app[app.IndexOf("private ScopedFinancialBasis? ScopedMaterialsFinancialSale(",StringComparison.Ordinal)..
            app.IndexOf("private (ScopedFinancialBasis Financial",StringComparison.Ordinal)];
        Assert.Contains("if(source.IsAreaSummary && (_scopedCellBurst is not null || _inputReadback is not null",gate);
        Assert.Contains("!ReferenceEquals(_scopedIdentityCursor,owner)",gate);
        Assert.Contains("SupportsMaterialsDerivedRootSale(basis.Original,identity,source,allowLegacyWithoutProcurement:true)",gate);
        var derived=Read("Db/SqlFinancialGraphCommand.cs");
        Assert.Contains("var legacy=allowLegacyWithoutProcurement && source.NativeProcurementId is null",derived);
        Assert.Contains("source.NativeCostValues is {SupplierKnown:true,SupplierId:null}",derived);
        Assert.Contains("costs.MatchesBefore(\"cost_price\",SqlWriteValue.From(null))",derived);
        Assert.Contains("identity.HasChildren(source.Id)",derived);
        Assert.Contains("legacy ? IsLegacyAreaSummary(root.Extra.Value as string) : SqlEstimateIdentityOriginal.Summary(root)",derived);
        Assert.Contains("""SqlFinancialGraphCommand.CreateCells(editor.FinancialSale!.Original, "price" """.TrimEnd(),app);
        Assert.Contains("Source is not { ParentId: null, NativeProcurementId: null, Fact: null, Work: false, IsAreaSummary: false }",app);
        Assert.Contains("""source.IsAreaSummary) && field != "cost_note" """.TrimEnd(),app);
        var identity=Read("EstimateView.CostTabIdentity.cs","GmcSmeta.App");
        Assert.Contains("ParentId: null, IsAreaSummary: false, Work: false",identity);
    }

    [Fact]
    public void DerivedMaterialsPlanComparesAlreadyReadGraphsOnlyOnNativeWorkerAndPinsTheirReferences()
    {
        var app=Read("EstimateView.Materials.cs","GmcSmeta.App");
        var gate=app[app.IndexOf("ScopedMaterialsFinancialPlan(MaterialsRow",StringComparison.Ordinal)..
            app.IndexOf("internal static IReadOnlySet<Guid>? ConfirmMaterialNoteSeries",StringComparison.Ordinal)];
        Assert.Contains("_scopedCellBurst is not null || _inputReadback is not null || _scopedWritePending",gate);
        Assert.Contains("financial.DerivedMaterialsGraph?.Matches(_scopedEstimateFinancial,owner,financial,_scopedFeedKinds,_materialsFeedKinds)!=true",gate);
        Assert.DoesNotContain("SqlLinkedFinancialGraph.Same(",gate);
        Assert.Contains("purchase.Financial.DerivedMaterialsGraph?.Matches(",app);
        Assert.Contains("var derivedParent=CaptureDerivedMaterialsParent(_estimate,_scopedCursor,readNonce)",app);
        var feed=Read("EstimateView.ScopedMaterialsFeed.cs","GmcSmeta.App");
        Assert.Contains("ReferenceEquals(tab.Original.Graph,common.Graph)",feed);
        Assert.Contains("ProveDerivedMaterialsGraph(derivedParent,tab,checkpoint,nonce,contract,token)",feed);
        Assert.Contains("SqlFinancialGraphOriginal.MatchesWarmNativeSummary(parent,nonce,contract,checkpoint)",feed);
        Assert.Contains("parent.Original.Graph.HasLinkedWarmTerms",feed);
        Assert.Contains("SqlLinkedFinancialGraph.Same(parent.Original.Graph,tab.Original.Graph)",feed);
        Assert.Contains("new(parent,tab.Original,tab.Cursor)",feed);
        Assert.Contains("var derivedParent=CaptureDerivedMaterialsParent(document,owner,nonce)",feed);
        Assert.Contains("derivedParent:derivedParent",feed);
        var basis=Read("EstimateView.FinancialGraph.cs","GmcSmeta.App");
        Assert.Contains("ReferenceEquals(Parent.Original,parent.Original)",basis);
        Assert.Contains("ReferenceEquals(Parent.Cursor,parentCursor)",basis);
        Assert.Contains("ReferenceEquals(Tab,tab.Original) && ReferenceEquals(TabCursor,tab.Cursor)",basis);
        Assert.Contains("Parent.EnabledKinds.SetEquals(parentKinds) && Parent.EnabledKinds.SetEquals(tabKinds)",basis);
        var warm=Read("EstimateView.Materials.Prewarm.cs","GmcSmeta.App");
        Assert.Contains("CleanCompanyMaterialsNativeOwner(document,cursor,nonce) is not null",warm);
        Assert.Contains("? CaptureWarmSummarySource(document,cursor):null",warm);
        // Post-ACK reload starts the existing Materials worker before the
        // parent finishes publication, so only its exact staged native
        // operand is borrowed. Editor admission remains post-publication.
        Assert.Contains("?? stagedDerivedParent",app);
        Assert.Contains("!ScopedEstimateReady(document) || !OrdinaryEstimateMoneyOwner",gate);
        Assert.Contains("ReferenceEquals(loaded.Estimate,document) && ReferenceEquals(loaded.ScopedCursor,cursor)",warm);
        Assert.Contains("ReferenceEquals(financial,_scopedEstimateFinancial) && ReferenceEquals(kinds,_scopedFeedKinds)",warm);
        Assert.Contains("ReferenceEquals(identity,_scopedStructureIdentity)",warm);
        Assert.Contains("CleanCompanyMaterialsNativeOwner(document,cursor,nonce)==identity",warm);
        var parent=Read("EstimateView.xaml.cs","GmcSmeta.App");
        Assert.Contains("FocusOwnerCurrent() ? CaptureStagedDerivedMaterialsParent(scopedInsert,est,focusCursor):null",parent);
        Assert.Contains("scopedContinuation ? loaded : null",parent);
        var verify=parent.IndexOf("!VerifyScopedFinancialReadback(loaded, scopedContinuation)",StringComparison.Ordinal);
        Assert.True(verify>=0 && parent.IndexOf("_publishedEstimateRevision = identityChanged ? \"\" : loaded.Revision;",verify,StringComparison.Ordinal)>verify);
        var admission=Read("EstimateView.ScopedDiscount.cs","GmcSmeta.App");
        Assert.Contains("_publishedEstimateRevision == _serverRevision",admission);
        Assert.Contains("_reloadCancellation is null && !_refreshing",admission);
    }

    [Fact]
    public void StandalonePlannedMarkupReusesDisplayedNumericCellsAndJournalWitness()
    {
        var grid=Read("EstimateView.Materials.cs","GmcSmeta.App");
        var target=Read("EstimateView.Materials.InvoiceFact.cs","GmcSmeta.App");
        Assert.Contains("ScopedMaterialFactMarkupTarget(row, cursor) ?? ScopedMaterialPlanMarkupTarget(row)",grid);
        Assert.Contains("Fact: null, Plan: decimal plan",target);
        Assert.Contains("ScopedMaterialsTargets(row, \"price\") is { Length: 1 }",target);
        Assert.Contains("ScopedMaterialsTargets(row, \"purchase_price\") is { Length: 1 }",target);
        Assert.Contains("CreateOwnedMaterialPlanMarkup(nonce",grid);
        var writer=Read("Db/SqlPurchasePriceWriteSql.cs");
        Assert.Contains("MaterialPlanMarkupProcurementAbsent",writer);
        Assert.Contains("CONVERT(binary(8),p.purchase_price)=CONVERT(binary(8),@mp_cost)",writer);
        Assert.Contains("MaterialPlanMarkupReceiptEligibility",writer);
        Assert.Contains("HOLDLOCK, FORCESEEK",Read("Db/SqlPlainPositionRead.cs"));
        var journal=writer.IndexOf("SqlWriteReceiptStore.Record(",StringComparison.Ordinal);
        Assert.True(journal>=0 && writer.IndexOf("replay + finalRead",journal,StringComparison.Ordinal)>journal);
    }

    [Fact]
    public void SupplierOrdinalStaysBoundToSqlContextWireShape()
    {
        var code=Read("Db/SqlServerDatabase.CellConcurrency.cs");
        var start=code.IndexOf("const string sql =",StringComparison.Ordinal);var end=code.IndexOf("var snapshot =",start,StringComparison.Ordinal);
        var sql=code[start..end];var supplier=sql.IndexOf("(SELECT su.id,su.name",StringComparison.Ordinal);
        Assert.True(supplier>0);Assert.Equal(MaterialsSnapshotProjection.SuppliersContextOrdinal,Regex.Matches(sql[..supplier],"FOR JSON PATH").Count);
        Assert.Equal(MaterialsSnapshotProjection.ContextFieldCount,Regex.Matches(sql,"FOR JSON PATH").Count);
    }
    [Fact]
    public void ExistingPublishedGuardAndTwoRevisionFenceSurroundProjectionAndFallback()
    {
        var code=Read("EstimateView.Materials.cs","GmcSmeta.App");
        var capture=code.IndexOf("var publishedBaseline = readNonce is null ? CapturePublishedCostBaseline(expected, force) : null;",StringComparison.Ordinal);
        var worker=code.IndexOf("var snapshot = await Task.Run(",capture,StringComparison.Ordinal);
        var before=code.IndexOf("SqlServerDatabase.RevisionAsync(conn, token)",worker,StringComparison.Ordinal);
        var project=code.IndexOf("SqlServerCostSummary.TryMaterialsFromPublishedBaseline(publishedBaseline,",before,StringComparison.Ordinal);
        var fallback=code.IndexOf("?? SqlServerCostSummary.MaterialsData(conn, contract, token)",project,StringComparison.Ordinal);
        var after=code.IndexOf("revision != await SqlServerDatabase.RevisionAsync(conn, token)",fallback,StringComparison.Ordinal);
        var guard=code.IndexOf("!CostReadCurrent(request, version, _materialsLoadVersion, contract, connection)",after,StringComparison.Ordinal);
        Assert.True(capture>=0 && worker>capture && before>worker && project>before && fallback>project && after>fallback && guard>after);
        Assert.Contains("!ConfirmCostTabRevision(expected, snapshot.revision)",code[guard..]);
        Assert.Contains("CacheReadOrWriteInProgress",Read("EstimateView.CostTabQueue.cs","GmcSmeta.App"));
    }
    [Fact]
    public void OwnedMaterialsReadUsesOneSnapshotAndNeverFallsThroughToLegacy()
    {
        var code=Read("EstimateView.Materials.cs","GmcSmeta.App");
        var load=code.IndexOf("private async Task LoadMaterialsAsync(",StringComparison.Ordinal);
        var scoped=code.IndexOf("if (readNonce is { } nonce)",load,StringComparison.Ordinal);
        var legacy=code.IndexOf("var snapshot = await Task.Run(",scoped,StringComparison.Ordinal);
        Assert.True(load>=0 && scoped>load && legacy>scoped);
        var branch=code[scoped..legacy];
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async",branch);
        var capture=branch.IndexOf("CaptureMaterialsRecoveryCheckpoint(conn, tx, ct, owner, materialsBasis, observed)",StringComparison.Ordinal);
        var snapshot=branch.IndexOf("ReadScopedMaterialsSnapshot(conn, tx, nonce, contract, kind, checkpoint, ct, stageGroupHint,",StringComparison.Ordinal);
        Assert.True(capture>=0 && snapshot>capture);
        var feed=Read("EstimateView.ScopedMaterialsFeed.cs","GmcSmeta.App");
        var helper=feed[feed.IndexOf("private static SqlFeedSnapshot.OwnedProjectionCheckpoint CaptureMaterialsRecoveryCheckpoint(",StringComparison.Ordinal)..
            feed.IndexOf("private bool CanPollScopedMaterials(bool foreground = false)",StringComparison.Ordinal)];
        var displayedFloor=helper.IndexOf("var newestDisplay = SqlFeedSnapshot.RequireRecoveryBasis(owner, materialsBasis);",StringComparison.Ordinal);
        var observedFloor=helper.IndexOf("var newest = SqlFeedSnapshot.RequireRecoveryBasis(newestDisplay, observed);",StringComparison.Ordinal);
        var earliest=helper.IndexOf("var oldestDisplay = SqlFeedSnapshot.OldestDisplayed(owner,materialsBasis);",StringComparison.Ordinal);
        var checkpoint=helper.IndexOf("return SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,",StringComparison.Ordinal);
        Assert.True(displayedFloor>=0 && observedFloor>displayedFloor && earliest>observedFloor && checkpoint>earliest);
        Assert.Contains("SqlFeedSnapshot.OldestDisplayed(owner,materialsBasis)",helper[earliest..checkpoint]);
        Assert.Contains("displayed: oldestDisplay, probeCursor: newest);",helper[checkpoint..]);
        // The owned read is one position read for the table, the markup operands and the graph.
        Assert.Contains("var financial = !cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind);",feed);
        Assert.Contains("SqlMaterialsSnapshotRead.Read(conn, tx, contract, token,",feed);
        Assert.Contains("captureProcurementIdentity: financial || enabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind)",feed);
        Assert.Contains("graphAndMarkup: financial, displayReady: displayReady,",feed);
        Assert.Contains("captureRootExtras: financial && enabledKinds.Contains(SqlSchema32NoteCommand.CommandKind)",feed);
        Assert.Contains("ReadScopedMaterialsCells(conn, tx, nonce, contract, common, cursor, token,",feed);
        var opening=feed.IndexOf("var common = SqlMaterialsSnapshotRead.Read(",StringComparison.Ordinal);
        var roots=feed.IndexOf("var cells = ReadScopedMaterialsCells(",StringComparison.Ordinal);
        Assert.True(opening>=0 && roots>opening);
        Assert.Contains("ReadScopedMaterialsSuppliers(conn, tx, contract, data, cursor, enabledKinds, token, companyFirstHint,companyRootExclusion), checkpoint.HistoryLost",feed);
        Assert.Contains("Markup = ReadScopedMaterialsMarkup(common, data, cursor)",feed);
        Assert.Contains("shared: common)",feed);
        var common=Read("Db/SqlMaterialsSnapshotRead.cs");
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn, tx)",common);
        Assert.Contains("if (!graphAndMarkup)",common);
        Assert.Contains("MaterialsDataInSnapshot(conn, tx, contractId, token, captureProcurementIdentity)",common);
        Assert.Contains("new SqlCommand((openingSales?.Prefix(\"@owner\")??\"\")+BatchSql, conn, tx)",common);
        Assert.Contains("SqlLinkedFinancialGraph.BatchSql(PositionsSql, materialSystems: true)",common);
        Assert.Contains("catch (SqlLinkedFinancialGraph.IncompleteMaterialSystems)",common);
        Assert.Contains("return DisplayOnly();",common);
        Assert.Contains("graph = SqlLinkedFinancialGraph.Read(owner, r, new(Capture, PositionGraphOrdinals,",common);
        Assert.Contains("displayReady is null ? null : () => displayReady(display = BuildDisplay())",common);
        Assert.DoesNotContain("MaterialsRootProofSql",common); // no extra eligibility predicates in the opening SQL
        Assert.Contains("new SqlMaterialMarkupOriginal.OperandReader(owner)",common);
        Assert.Contains("SqlMaterialMarkupOriginal.Membership(roots, out var digest)",common);
        Assert.Contains("SqlServerCostSummary.ReadMaterialsPosition(row, PositionOrdinals, captureProcurementIdentity)",common);
        Assert.DoesNotContain("RevisionAsync",common);
        Assert.DoesNotContain("ReadCurrent(",common);
        Assert.Contains("!ReferenceEquals(displayed, _estimate) || !ReferenceEquals(owner, _scopedCursor)",branch);
        Assert.Contains("!ReferenceEquals(materialsBasis, _materialsFeedBasis) ||",branch);
        Assert.Contains("!ReferenceEquals(observed, _materialsFeedObserved) ||",branch);
        Assert.Contains("!ReferenceEquals(supplierPublication, _materialsSupplierPublication) ||",branch);
        Assert.Contains("HasGridEdit(MaterialsGrid)",branch);
        Assert.Contains("PublishScopedMaterialsSnapshot(scoped, prepared, expected, supplierPublication, supplierMatches,",branch);
        Assert.Contains("pricePreviewReadback, prewarm, identityReadback);",branch);
        Assert.Contains("_scopedReadNonce != nonce ||",branch);
        Assert.Contains("!MaterialsLoadVisitMatches(visit, _materialsFeedVisit, prewarm,",branch);
        Assert.Contains("_visibleEstimateMode == \"materials\" && MaterialsPanel.IsVisible) ||",branch);
        Assert.Contains("owner is not { IsPartial: false }",branch);
        Assert.Contains("if (_scopedReadNonce is not null) return;",branch);
        Assert.Contains("_scopedEstimatePollCancellation?.Cancel();",code[load..scoped]);
        Assert.Contains("_materialsCellBaseline = null",feed);
        Assert.Contains("_materialsFeedKinds = scoped.EnabledKinds;",feed);
        Assert.DoesNotContain("_materialsFeedKinds = null;",feed);
        Assert.DoesNotContain("RevisionAsync",branch);
        Assert.DoesNotContain("ReadCellWriteBaseline",branch);
        var endSnapshot=branch.IndexOf("}, token);",StringComparison.Ordinal);
        var projection=branch.IndexOf("PrepareMaterialsProjection(scoped.Data",StringComparison.Ordinal);
        Assert.True(endSnapshot>=0 && projection>endSnapshot);
        var db=Read("Db/SqlServerCostSummary.Materials.cs");
        Assert.Contains("SqlFeedSnapshot.RequireSnapshot(conn, tx)",db);
        Assert.Contains("var sql = captureProcurementIdentity ? MaterialsReadBatchSql.Replace(",db);
        Assert.Contains("StringComparison.Ordinal) : MaterialsReadBatchSql",db);
        Assert.Contains("new SqlCommand(sql, conn, tx)",db);
        // One table decoder for the legacy batch row and the shared Materials batch row.
        Assert.Contains("positions.Add(ReadMaterialsPosition(r, BatchPositionOrdinals, captureProcurementIdentity));",db);
        Assert.Contains("new(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14)",db);
        Assert.Contains("captureProcurementIdentity && !r.IsDBNull(o.ProcurementId)",db);
    }

    [Fact]
    public void OwnedMaterialsNumericEditsUseDisplayedOriginalAndSharedQueueOnly()
    {
        var code=Read("EstimateView.Materials.cs","GmcSmeta.App");
        var start=code.IndexOf("private sealed record ScopedMaterialsEditor(",StringComparison.Ordinal);
        var end=code.IndexOf("private bool MaterialsWriteContextCurrent",start,StringComparison.Ordinal);
        Assert.True(start>=0 && end>start);
        var scoped=code[start..end];
        Assert.Contains("ScopedEstimateReady(estimate)",scoped);
        Assert.Contains("row.IsSystemHeader || row.IsWork",scoped);
        Assert.Contains("row.IsSub && field is not (\"unit\" or \"qty\" or \"purchase_price\" or \"cost_price\" or \"cost_note\" or \"cost_color\" or \"supplier\")",scoped);
        Assert.Contains("!originals.Numbers.TryGetValue((id, field), out var number)",scoped);
        Assert.Contains("number.Identity.ComponentNumeric != source.ParentId.HasValue",scoped);
        Assert.Contains("var expectedField = field switch",scoped);
        Assert.Contains("\"qty\" => SqlPositionNumericField.Quantity",scoped);
        Assert.Contains("\"price\" when source.ParentId is null => SqlPositionNumericField.SalePrice",scoped);
        Assert.Contains("\"purchase_price\" => SqlPositionNumericField.PurchasePrice",scoped);
        Assert.Contains("number.Field == expectedField",scoped);
        Assert.DoesNotContain("return source.ParentId is null;",scoped);
        Assert.Contains("number.Identity.ProtocolEpoch == cursor.ProtocolEpoch",scoped);
        Assert.Contains("number.ContractId == _contractId && number.PositionId == id",scoped);
        Assert.Contains("number.Identity.SystemId == source.SystemId",scoped);
        Assert.Contains("number.Identity.ParentId == source.ParentId",scoped);
        Assert.Contains("number.Identity.Name.Value as string ?? \"\", source.Name",scoped);
        Assert.Contains("number.Identity.Unit.Value as string ?? \"\", source.Unit",scoped);
        Assert.Contains("null => field switch { \"qty\" => source.Qty == 0m, \"price\" => source.Price == 0m, _ => source.Plan is null }",scoped);
        Assert.Contains("double native => field switch",scoped);
        Assert.Contains("\"qty\" => source.Qty == Money.FromDouble(native)",scoped);
        Assert.Contains("\"price\" => source.Price == Money.FromDouble(native)",scoped);
        Assert.Contains("_ => source.Plan == Money.FromDouble(native)",scoped);
        Assert.Contains("row.Price == _materialsById[row.PositionId].Price",scoped);
        Assert.Contains("string.Equals(row.PriceRaw, MaterialsSaleInput(_materialsById[row.PositionId])",scoped);
        Assert.Contains("string.Equals(row.PriceText, MatMoney(_materialsById[row.PositionId].Price)",scoped);
        Assert.Contains("ids.Select(id => Money.Round2(_materialsById[id].Price)).ToHashSet()",scoped);
        Assert.Contains("!string.Equals(row.PriceText, MaterialsMergedPriceText(prices)",scoped);
        Assert.Contains("PriceRaw = MaterialsSaleInput(p)",code);
        Assert.Contains("PriceText = MaterialsMergedPriceText(prices)",code);
        Assert.Contains("row.Plan == _materialsById[row.PositionId].Plan",scoped);
        Assert.Contains("row.HasFact == (_materialsById[row.PositionId].Fact is not null)",scoped);
        Assert.Contains("row.UnitCost == _materialsById[row.PositionId].UnitCost",scoped);
        Assert.Contains("string.Equals(row.CostRaw, MaterialsPlanInput(_materialsById[row.PositionId])",scoped);
        Assert.Contains("!string.Equals(row.CostText, MaterialsMergedCostText(costs)",scoped);
        Assert.Contains("CostRaw = MaterialsPlanInput(p)",code);
        Assert.Contains("CostText = MaterialsMergedCostText(costs)",code);
        Assert.Contains("root.SystemId != source.SystemId",scoped);
        Assert.Contains("row.IsSub == (_materialsById[row.PositionId].ParentId is not null)",scoped);
        Assert.Contains("Equals(row.Source, _materialsById[row.PositionId])",scoped);
        Assert.Contains("_materialsMode != \"same\"",scoped);
        // Filters change visibility, not the full group represented by its aggregate.
        Assert.DoesNotContain("!string.IsNullOrWhiteSpace(MaterialsSearch?.Text)",scoped);
        Assert.DoesNotContain("MaterialsNoCostToggle?.IsChecked == true || MaterialsNoPriceToggle?.IsChecked == true",scoped);
        Assert.Contains("_materialsSearchProjection.IsPending || _materialsProjection.IsPending",scoped);
        Assert.Contains("row.MemberIds.Order().ToArray()",scoped);
        Assert.Contains("включая скрытые фильтром",code);
        Assert.Contains("Изменение группы: все {scopedRow.MemberIds.Length} позиций",code);
        Assert.Contains("Select(p => p.Id).Order().SequenceEqual(ids)",scoped);
        Assert.Contains("SqlCostGroupOriginal.FromOwnedMaterials(rows, groupKeys)",scoped);
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup",scoped);
        Assert.Contains("!cursor.IsCompletedContinuationOf(owner)",scoped);
        Assert.Contains("original.ProtocolEpoch == cursor.ProtocolEpoch",scoped);
        Assert.Contains("original.ContractId == _contractId",scoped);
        Assert.Contains("original.SystemId == source.SystemId",scoped);
        Assert.Contains("original.ParentId == source.ParentId",scoped);
        Assert.Contains("string.Equals(original.OriginalNote.Value as string ?? \"\",",scoped);
        Assert.Contains("field == \"cost_note\" ? source.CostNote : source.CostColor, StringComparison.Ordinal)",scoped);
        Assert.Contains("_materialsFeedObserved?.IsCompletedContinuationOf(cursor) != true",scoped);
        Assert.Contains("editor.Visit != _materialsFeedVisit || !ReferenceEquals(editor.Snapshot, _materialsData)",scoped);
        Assert.Contains("editor.Cursor != _scopedMaterialsCursor || editor.Nonce != _scopedReadNonce",scoped);
        Assert.Contains("string.Equals(row.NoteText, _materialsById[row.PositionId].CostNote, StringComparison.Ordinal)",scoped);
        Assert.Contains("var first = _materialsById[ids[0]].CostNote;",scoped);
        Assert.Contains("!string.Equals(row.NoteText, shown, StringComparison.Ordinal)",scoped);
        var shared=Read("EstimateView.ScopedCells.cs","GmcSmeta.App");
        Assert.Contains("ReadScopedCellsForIds(",scoped);
        Assert.DoesNotContain("SqlPlainPositionRead.ReviewSchema32NoteTargets",scoped);
        Assert.Contains("SqlPlainPositionRead.ReviewSchema32NoteTargets",shared);
        Assert.DoesNotContain("ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)",shared);
        Assert.Contains("SqlFeedSnapshot.Batches(eligible, fields)",shared);
        Assert.Contains("projection.Notes.Count != requiredNotes",shared);
        Assert.Contains("SqlPlainPositionRead.PrepareReviewTargets(conn, tx, nonce, reviewTargets, token, materialRootReview)",shared);
        Assert.Contains("materialRootReview?.IsCurrent(conn, tx, contractId, expectedEpoch) == true",shared);
        Assert.Contains("eligible.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)",shared);
        Assert.Contains("ownedRoots = OwnedRootProjection.Materials",shared);
        Assert.Contains("projection.ProjectedRows : batch.Count",shared);
        Assert.Contains("materialOpening?.Read(conn,tx,contractId,fields,epoch,ids,eligible,budget,token)",shared);
        Assert.Contains("budget=prepared.Budget",shared);
        Assert.Contains("combineEstimateRoots: completeCursor && !noteOnly && !document.Locked && !document.MoneyFromStages",shared);
        Assert.Contains("ownedRoots = OwnedRootProjection.Estimate",shared);
        Assert.Contains("ownedRoots: ownedRoots",shared);
        Assert.Contains("completeCursor: !cursor.IsPartial",Read("EstimateView.ScopedDiscount.cs","GmcSmeta.App"));
        Assert.Contains("VerifyOwnedRootRow(reader, position, targets[0].Fields, ownedRoots, includeCostNote)",Read("Db/SqlPlainPositionRead.cs"));
        var review=Read("Db/SqlPlainPositionRead.cs");
        var reviewStart=review.IndexOf("internal static IReadOnlyList<(long ContractId, long PositionId)> PrepareReviewTargets(",StringComparison.Ordinal);
        var reviewEnd=review.IndexOf("internal static IReadOnlyList<T> Read<T>",reviewStart,StringComparison.Ordinal);
        var reviewBody=review[reviewStart..reviewEnd];
        Assert.Contains("tx.IsolationLevel != IsolationLevel.Snapshot",reviewBody);
        Assert.Contains("targets.Select(t => t.PositionId).Distinct().Count() != targets.Count",reviewBody);
        var admission=reviewBody.IndexOf("SqlWriteClientAdmission.RequireOwnedFixture",StringComparison.Ordinal);
        var chunks=reviewBody.IndexOf("foreach (var chunk in targets.Chunk",StringComparison.Ordinal);
        Assert.True(admission>=0 && chunks>admission);
        Assert.Equal(1,Regex.Matches(reviewBody,"RequireOwnedFixture\\(").Count);
        Assert.Contains("ordinal >= chunk.Length",reviewBody);
        Assert.Contains("SqlScopedNumericCell.FromProjection",shared);
        Assert.Contains("originals.Numbers[(id, field)]",scoped);
        Assert.Contains("originals.AdditionalText[(id, field)]",scoped);
        Assert.Contains("SqlCostGroupOriginal.FromOwnedMaterialNotes(rows, groupKeys)",scoped);
        Assert.Contains("SqlSchema32NoteCommand.CreateGroup",scoped);
        Assert.Contains("DisplayGroup?.RequireCurrent(connection, transaction)",Read("Db/SqlNoteWriteBatchAdapter.cs"));
        Assert.Contains("displayGroup: _implementation.DisplayGroup",Read("Db/SqlSchema32NoteCommand.cs"));
        Assert.Contains("SqlSchema32NoteCommand.Create",scoped);
        Assert.Contains("\"Наименование\" => \"name\"",code);
        Assert.Contains("\"Ед.\" => \"unit\"",code);
        Assert.Contains("\"name\" => row.Name, \"unit\" => row.Unit",scoped);
        Assert.Contains("if (row.IsGroup || row.IsSub && (field != \"unit\" ||",scoped);
        Assert.Contains("_materialsFeedKinds?.Contains(SqlMaterialComponentUnitCommand.FixtureKind) != true) || !_materialsById.TryGetValue(row.PositionId, out var identitySource)",scoped);
        Assert.Contains("string.Equals(row.Name, identitySource.Name, StringComparison.Ordinal)",scoped);
        Assert.Contains("string.Equals(row.Unit, identitySource.Unit, StringComparison.Ordinal)",scoped);
        Assert.Contains("field = row.IsSub ? \"qty\" : \"price\"; // admission only",scoped);
        Assert.Contains("if (ids.Length != 1 || groups.Count != 0)",scoped);
        Assert.Contains("originals.Numbers[(ids[0], \"price\")].Identity.WithProjectedIdentityText(field)",scoped);
        Assert.Contains("SqlSchema32NoteCommand.Create(nonce, original, operation, _scopedSession, value)",scoped);
        Assert.Contains("target.Field is \"cost_color\" or \"basis\" or \"cost_note\"",shared);
        var history=Read("EstimateView.ScopedDiscount.cs","GmcSmeta.App");
        var includeCostNote=history.IndexOf("includeCostNote:",StringComparison.Ordinal);
        var expectedEpoch=history.IndexOf("expectedEpoch:",includeCostNote,StringComparison.Ordinal);
        var receiptNotes=history[includeCostNote..expectedEpoch];
        Assert.Equal("includeCostNote: pending?.Intent.Changes.Any(c => c.Target.Field == \"cost_note\" || " +
            "c.Target.Field == \"cost_color\" && pending.Adapter is not (SqlSchema32NoteCommand { IsEstimateColorSelection: true } or " +
            "SqlSchema32NoteCommand { IsDirectEstimateColor: true })) == true || materialNoteTail.Length!=0,",
            string.Join(" ",receiptNotes.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)));
        Assert.Contains("SqlPurchasePriceKeyCommand.CreateOwnedLogical",scoped);
        Assert.Contains("SubmitScopedCellAsync",scoped);
        Assert.DoesNotContain("QueueMaterialsCells",scoped);
        Assert.DoesNotContain("SaveSummaryCells",scoped);
        Assert.Contains("targets.SetEquals(ids)",scoped);
        Assert.DoesNotContain("rows.Length > 1 && rows.Any(row => row.IsGroup)",scoped);
        Assert.Contains("selection.Where(row => row.IsGroup).ToArray()",scoped);
        var groupProof=Read("Db/SqlCostGroupOriginal.cs");
        Assert.Contains("var expectedIds = estimateColorGroupIds ?? summaryFullGroupIds ?? materialGroupIds ?? PositionIds",groupProof);
        Assert.Contains("GroupIds = materialGroupIds",groupProof);
        Assert.Contains("materialKeys.Contains(MaterialsMerge.IdentityKey(name, unit))",groupProof);
        Assert.Contains("!ReferenceEquals(originals, _scopedMaterialsCells)",code);
        Assert.Contains("!current.SequenceEqual(selection)",code);
        Assert.Contains("await SubmitScopedMaterialsSelectionAsync(field, ids, field == \"price\" ? \"0\" : \"\", current",code);
        Assert.Contains("await SubmitScopedMaterialsSelectionAsync(\"cost_color\", ids, color, selection",code);
        var projectionSource=Read("Db/SqlPositionFeedProjection.cs");
        Assert.Contains("identity.WithProjectedText(reader, \"cost_color\", ordinal + 1)",projectionSource);
        Assert.Contains("@supplierDependent=1",Read("Db/SqlCostGroupOriginal.cs"));
        Assert.Contains("estimate.Locked && field is not (\"purchase_price\" or \"cost_note\" or \"cost_color\" or \"supplier\")",scoped);
        Assert.Contains("data.Locked ? SqlPositionFeedFields.PurchasePrice",scoped);
        Assert.Contains("token, includeCostNote: true, expectedEpoch: cursor.ProtocolEpoch",scoped);
        Assert.Contains("costTextIds: data.Positions.Where(p => p.ParentId is not null",scoped);
        Assert.Contains("costTextIds: includeCostNote && !noteOnly",shared);
        Assert.Contains("SqlPlainPositionRead.ReadSchema32ComponentValues(conn, tx,",shared);
        Assert.Contains("includeNumeric: chunk.Any(componentIds.Contains) && primaryAdmitted",shared);
        Assert.Contains("if (componentIds.Contains(pair.Note.PositionId))",shared);
        Assert.Contains("componentNumericIds: data.Positions.Where(p => p.ParentId is not null",scoped);
        Assert.Contains("field == \"qty\" && root.IsAreaSummary",scoped);
        Assert.Contains("includeQuantity && !SqlFlag.Read(reader, 18)",review);
        Assert.Contains("SqlPurchasePriceOriginal.IsPlainManualArea(reader, 16, budget)",review);
        Assert.Contains("SqlPurchasePriceOriginal.IsPlainManualArea(reader, 17, budget)",review);
        Assert.Contains("pair.Note.ProtocolEpoch != expectedEpoch ||",shared);
        Assert.Contains("pair.Color is { } color && color.ProtocolEpoch != expectedEpoch",shared);
        Assert.Contains("pair.Color is { } componentColor",shared);
        Assert.Contains("p.parent_id,p.cost_color",review);
        Assert.Contains("CostTextPositionEligibility",review);
        Assert.Contains("cp.system_id=p.system_id",review);
        Assert.Contains("cp.parent_id IS NULL AND cp.stage_src IS NULL",review);
        Assert.Contains("CostTextReceiptEligibility",Read("Db/SqlNoteWriteSql.cs"));
        Assert.Contains("rows.Where(row => row.ParentId is null)",groupProof);
        foreach (var original in new[] { Read("Db/SqlScopedNumericCell.cs"), Read("Db/SqlPurchasePriceOriginal.cs") })
        {
            Assert.Contains("identity.ParentId is not null && !identity.ComponentNumeric",original);
            Assert.Contains("identity.ComponentNumeric && field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.ManualArea)",original);
        }
        Assert.Contains("this.originals.Any(o => o.ComponentNumeric)",Read("Db/SqlNoteWriteBatchAdapter.cs"));
        Assert.Contains("now.ComponentNumeric == before.ComponentNumeric",review);
        Assert.Contains("includeComponents: originals.Any(o => o.Identity.ComponentNumeric)",Read("Db/SqlPurchasePriceKeyCommand.cs"));
        var numericSql=Read("Db/SqlPurchasePriceWriteSql.cs");
        Assert.Contains("SqlPlainPositionRead.ComponentParentExtra",numericSql);
        Assert.Contains("SqlPlainPositionRead.CostTextReceiptEligibility",numericSql);
        Assert.Contains("edit.Original.Identity.ComponentNumeric",numericSql);
        Assert.Contains("requireInEstimate: true",scoped);
        Assert.Contains("allowSignedPurchase: (fields & ~(SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.WorkCost)) == 0 && !includeEstimateFields",shared);
        Assert.Contains("document.Locked ? SqlPositionFeedFields.PurchasePrice",shared);
        Assert.Contains("includeEstimateFields: !document.Locked",shared);
        var readback=Read("EstimateView.ScopedDiscount.cs","GmcSmeta.App");
        Assert.Contains("ReadScopedCells(conn, tx, nonce, _contractId, document, ct,",readback);
        Assert.Contains("pending?.Adapter is SqlPurchasePriceKeyCommand planning && !planning.IsOwnedSummarySupplierWorkCost",readback);
        Assert.Contains("planning.Field is (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell)",readback);
        Assert.Contains("(!planning.IsIndependentSummaryWork || cells is not null && planning.PositionIds.All(id=>cells.Numbers.ContainsKey((id,\"purchase_price\")))))",readback);
        Assert.Contains("if (planning.HasMarkupCostDependency) field |= SqlPositionFeedFields.WorkCost;",readback);
        Assert.Contains("pending.Intent.Changes.Select(change => change.Target.Id), field, ct, expectedEpoch: cursor.ProtocolEpoch",readback);
        Assert.Contains("requireInEstimate: RequiresInEstimate",Read("Db/SqlPurchasePriceKeyCommand.cs"));
        // WPF keeps the original through ordinary validation failure. The
        // current exact editor/recovery ticket (rather than a replacement
        // row/column) alone may hand it off or clear the scoped context.
        var editEnd = code[code.IndexOf("private void MaterialsGrid_CellEditEnding",StringComparison.Ordinal)..];
        var scopedEnd = editEnd[..editEnd.IndexOf("if (!MaterialsCellReady)",StringComparison.Ordinal)];
        Assert.Contains("var exactOrigin=_materialsEditorOrigins.Original(e,endingEditor);",scopedEnd);
        Assert.Contains("ReferenceEquals(active.Column,e.Column)",scopedEnd);
        Assert.Contains("ReferenceEquals(active.Row,e.Row.Item) || ReferenceEquals(active.SupplierNote?.Visual,e.Row.Item)",scopedEnd);
        Assert.Contains("if(scoped is not null && ReferenceEquals(scoped,_scopedMaterialsEditor))_scopedMaterialsEditor=null;",scopedEnd);
        Assert.Contains("if(purchase is not null && ReferenceEquals(purchase,_addressedMaterialsPurchase))_addressedMaterialsPurchase=null;",scopedEnd);
        Assert.Contains("Action? onReserved=scoped.GroupPriceHandoff && ReferenceEquals(scoped,exactOrigin) && MaterialsEditorRecoveryOwner(scoped)?GroupReserved:",scopedEnd);
        Assert.Contains("ReferenceEquals(scoped,active) && (TracksMaterialsEditor(scoped) && !scoped.GroupPriceHandoff",scopedEnd);
        Assert.Contains("_doc.CompanyId is >0 && scoped.Field==\"supplier\")?ScalarReserved:null;",scopedEnd);
        Assert.Contains("if(scoped is null || e.Row.Item is not MaterialsRow scopedRow || endingEditor is null)",scopedEnd);
        Assert.Contains("e.Cancel=!TrySubmitScopedMaterialsCell(scoped,scopedRow,e.Column,raw,onReserved) && !reserved;",scopedEnd);
        var reserve = scopedEnd.IndexOf("void GroupReserved()",StringComparison.Ordinal);
        var submit = scopedEnd.IndexOf("!TrySubmitScopedMaterialsCell",StringComparison.Ordinal);
        var clear = scopedEnd.IndexOf("if (!e.Cancel)",submit,StringComparison.Ordinal);
        Assert.True(reserve>=0 && submit>reserve && clear>submit);
        Assert.Contains("scoped.GroupReservationAccepted=true;",scopedEnd[reserve..submit]);
        Assert.Contains("scoped.HandedOffInput=raw;",scopedEnd[reserve..submit]);
        Assert.Contains("ResolveNativeEditor(raw);",scopedEnd[reserve..submit]);
        Assert.Contains("ClearEdit();",scopedEnd[reserve..submit]);
        Assert.Contains("if(exactOrigin is not null && exactOrigin.RecoveredDraft!=raw)exactOrigin.HandedOffInput=raw;",scopedEnd[clear..]);
        Assert.Contains("ClearEdit();",scopedEnd[clear..]);
        Assert.Contains("if (e.EditAction != DataGridEditAction.Commit)",scopedEnd);
        Assert.Contains("if(!FinishRetiredMaterialsEditor(exactOrigin,endingEditor.Text)){e.Cancel=true;return;}",scopedEnd);
        Assert.Contains("ReferenceEquals(editor.Originals, _scopedMaterialsCells)",scoped);
        Assert.Contains("ids.SequenceEqual(editor.Ids)",scoped);
        Assert.Contains("if (active is not null || _scopedReadNonce is not null || _addressedMaterialsPurchase is not null)",scopedEnd);
        Assert.Contains("componentNumericIds: (pending?.Adapter as SqlPurchasePriceKeyCommand)?.ComponentPositionIds",readback);
        Assert.Contains("ActiveEstimateDeleteWriter() => _scopedReadNonce is null",
            Read("EstimateView.CommandSelection.cs","GmcSmeta.App"));
    }


    [Fact]
    public void EstimateDirectComponentQuantityAndPurchaseUseNativeSiblingProjectionNotMaterialsNotesOrPaste()
    {
        var app=Read("EstimateView.ScopedCells.cs","GmcSmeta.App");
        var read=Read("Db/SqlPlainPositionRead.cs","GmcSmeta.Core");
        var original=Read("Db/SqlPurchasePriceOriginal.cs","GmcSmeta.Core");
        Assert.Contains("includeQuantity: wantQuantity", app);
        Assert.Contains("""numbers.TryAdd((area.PositionId, SqlPositionNumericPolicy.Column(area.Field)), SqlScopedNumericCell.From(area))""", app);
        Assert.Contains("""(row.IsSub && field is not ("note" or "area_manual" or "basis" or "qty" or "purchase_price"))""", app);
        Assert.Contains("""!(row.IsSub && field == "qty")""", app);
        Assert.Contains("includePurchase: wantQuantity && (fields & SqlPositionFeedFields.PurchasePrice) != 0",app);
        Assert.Contains("if (includeComponentPurchase && !includeComponentQuantity)",read);
        Assert.Contains("""includeComponentPurchase ? ",p.purchase_price" : "" """.TrimEnd(),read);
        Assert.Contains("reader.IsDBNull(18) ? null : reader.GetDouble(18)",original);
        Assert.Contains("map, SqlPositionNumericField.PurchasePrice",original);
        // Price paste continues to skip children; only the direct editor gains a native purchase key.
        Assert.Contains("""if (field != "qty" && row.Source.ParentPositionId is not null) continue;""",
            Read("EstimateView.Work.cs","GmcSmeta.App"));
        Assert.Contains("includeComponentQuantity: includeQuantity", original);
        Assert.Contains("new SqlPurchasePriceOriginal(identity,", original);
        Assert.Contains("SqlPositionNumericField.Quantity", original);
        Assert.Contains("""includeComponentQuantity ? ",p.qty,p.formulas" : "" """.TrimEnd(), read);
    }

    [Fact]
    public void OrdinaryComponentManualAreaUsesSameOwnedOriginalAndNativeReceipt()
    {
        var app=Read("EstimateView.ScopedCells.cs","GmcSmeta.App");
        var read=Read("Db/SqlPlainPositionRead.cs","GmcSmeta.Core");
        var original=Read("Db/SqlPurchasePriceOriginal.cs","GmcSmeta.Core");
        var write=Read("Db/SqlPurchasePriceWriteSql.cs","GmcSmeta.Core");
        Assert.Contains("ordinaryAreaParents = noteOnly || document.Locked ? null",app);
        Assert.Contains("componentAreaIds: ordinaryAreaChildren",app);
        Assert.Contains("r.ParentPositionId is int parent && ordinaryAreaParents.Contains(parent)",app);
        Assert.Contains("SqlPurchasePriceOriginal.ReadSchema32ComponentAreas(conn, tx,",app);
        Assert.Contains("numbers.Add((area.PositionId, \"area_manual\"), SqlScopedNumericCell.From(area))",app);
        Assert.Contains("var areaBudget = budget.Fork();",app);
        Assert.Contains("catch (SqlWriteDependencyException) { /* component area remains read-only */ }",app);
        Assert.True(app.IndexOf("var areaBudget = budget.Fork();", StringComparison.Ordinal) >
            app.IndexOf("// The combined plain projection already carries root colors.", StringComparison.Ordinal));
        var edit=app[app.IndexOf("private bool CanEditScopedCell",StringComparison.Ordinal)..
            app.IndexOf("private bool CanPasteScopedNumber",StringComparison.Ordinal)];
        Assert.Contains("(row.IsSub && field is not (\"note\" or \"area_manual\" or \"basis\" or \"qty\" or \"purchase_price\"))",edit);
        Assert.Contains("(row.IsAreaSummary && field is not (\"note\" or \"basis\")) || row.OutOfKp",edit);
        Assert.Contains("originals.Numbers.ContainsKey((row.Id, field))",edit);
        Assert.Contains("tx.IsolationLevel != IsolationLevel.Snapshot",read);
        Assert.Contains("includeComponents: true, token: token, allowIneligible: true",original);
        Assert.Contains("!IsPlainManualArea(reader, 14, budget)",original);
        Assert.Contains("!IsPlainManualArea(reader, 14, budget!)",original);
        Assert.Contains("includeComponents ? 15 : 13",original);
        Assert.Contains("if (field == SqlPositionNumericField.ManualArea && !componentNumeric)",write);
        Assert.Contains("Append(SqlPlainPositionRead.CostTextReceiptEligibility)",write);
        Assert.Contains("!SqlPurchasePriceOriginal.IsPlainManualArea(reader, 6, areaBudget)",write);
        Assert.Contains("(field is SqlPositionNumericField.Quantity or SqlPositionNumericField.ManualArea)",write);
    }

}

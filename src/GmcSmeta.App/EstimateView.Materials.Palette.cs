using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record MaterialsPalette(SqlWriteFeedCursor Cursor,
        IReadOnlyDictionary<long, SqlNoteWriteBaseline> Originals);
    private MaterialsPalette? _scopedMaterialsPalette;

    // One foreground opening/prewarm can borrow the immutable parent map.
    // No new cache: the normal load/owner publication owns its lifetime.
    private sealed record MaterialsPaletteLoan(SqlWriteFeedCursor Cursor, IReadOnlySet<string> Kinds,
        SqlSectionIdentity Identity, ScopedCells Cells);

    // Workspace projects LegalIdentity.CompanyId from the LEFT JOIN to
    // agreements, not from c.company_id. An ordinary unlinked company KP
    // has no agreement card; a present conflicting card is never a loan.
    private static bool PaletteCompanyLegalMetadataMatches(DocRow doc) =>
        doc is {Kind:"kp",CompanyId:>0,Locked:false,IsKpArchived:false,StageOf:null,
            StageRest:false,BaseContractId:null} &&
        (doc.LegalIdentity is null || doc.LegalIdentity is {AgreementId:null,ActiveCard:false,
            Number:"",Date:"",CompanyId:null,AnnexNumber:""});

    private MaterialsPaletteLoan? CaptureMaterialsPaletteLoan()
    {
        if (_materialsData is not null || _materialsFeedBasis is not null || _materialsFeedObserved is not null ||
            _scopedMaterialsPalette is not null || _materialsSupplierPublication is not null ||
            _scopedReadNonce is not { } nonce || _scopedCursor is not { IsPartial:false } owner ||
            _scopedFeedKinds is not { } kinds || _estimate is not { } document ||
            _scopedCells is not { } cells || !ScopedEstimateReady(document) || !CanTransferDocument ||
            HasScopedCloseBarrier || _reloadAfterAttach || _reloadTimer.IsEnabled ||
            _scopedWritePending || _scopedCellBurst is not null || _scopedConfirmedReadback is not null ||
            _scopedUnresolved is not null || HasActiveCostGridEdit() ||
            Window.GetWindow(this) is not MainWindow main || !main.IsCurrentEstimatePage(_contractId,_objectId,this) ||
            !PaletteCompanyLegalMetadataMatches(_doc) || _doc.Id!=_contractId || _doc.ObjectId!=_objectId ||
            CleanCompanyMaterialsNativeOwner(document,owner,nonce) is not { } identity)
            return null;
        return new(owner,kinds,identity,cells);
    }

    private static bool MatchesMaterialsPaletteRoot(SqlNoteWriteBaseline original, SqlSectionIdentity owner,
        SqlLinkedFinancialGraph.Snapshot graph, CostMaterialsPosition row)
    {
        bool Raw(string field,SqlWriteValue value) =>
            graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,field),out var actual) && actual.Equals(value);
        return row.ParentId is null && !row.IsAreaSummary && original.IsIndependentCompanyRootColor &&
            original.NoteOwner==owner && original.ProtocolEpoch==owner.ProtocolEpoch &&
            original.ObjectId==owner.ObjectId && original.ContractId==owner.ContractId &&
            original.PositionId==row.Id && original.SystemId==row.SystemId &&
            Raw("name",original.Name) && Raw("unit",original.Unit) &&
            Raw("system_id",SqlWriteValue.From(row.SystemId)) &&
            Raw("parent_id",SqlWriteValue.From(null)) && Raw("stage_src",SqlWriteValue.From(null)) &&
            Raw("out_of_kp",SqlWriteValue.From(false)) &&
            string.Equals(original.Name.Value as string??"",row.Name,StringComparison.Ordinal) &&
            string.Equals(original.Unit.Value as string??"",row.Unit,StringComparison.Ordinal) &&
            string.Equals(original.OriginalNote.Value as string??"",row.CostColor,StringComparison.Ordinal);
    }

    private static void ChargeBorrowedPaletteColor(SqlFeedProjectionBudget budget,SqlNoteWriteBaseline color)
    {
        // Exactly the paired native decoder's identity, color, and owner
        // text charges; borrowing cannot exceed the optional read's cap.
        budget.ChargeIdentity(color);
        budget.Charge(color.OriginalNote);
        var owner=color.NoteOwner!;
        foreach(var text in new[]{owner.Form,owner.Kind,owner.AnnexNumber,owner.AgreementVersion,
            owner.Number,owner.BaseNumber,owner.ParentKind})
            if(text is not null)budget.Charge(text.Length);
    }

    // Keep the existing Materials palette originals and its signed/group
    // policy untouched. Only missing ordinary unsigned rows use the same
    // owner-aware scalar color read and writer as in the Estimate grid.
    private static MaterialsPalette? ReadMaterialsPalette(SqlConnection conn, SqlTransaction tx,
        int contract, string kind, CostMaterialsData data, ScopedCells? cells, SqlWriteFeedCursor cursor,
        IReadOnlySet<string> enabledKinds, CancellationToken token, bool isPhysicalStage,
        MaterialsPaletteLoan? loan = null, SqlLinkedFinancialGraph.Snapshot? graph = null)
    {
        if (kind != "kp" || isPhysicalStage || data.Locked || cursor.IsPartial ||
            !enabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) ||
            !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Note, token))
            return null;
        // A work row has a physical cost_color just like a material root.
        // This scalar owner proof authorizes no supplier or money operation.
        var candidates = data.Positions.Where(p => p.ParentId is null && !p.IsAreaSummary &&
            cells?.AdditionalText.ContainsKey((p.Id, "cost_color")) != true);
        // Keep the former material-only capability if extra work rows exceed
        // the optional projection budget. Never make an admitted subset look
        // like the complete selection: Capture checks every selected ID.
        return Read(candidates,loan) ??
            (candidates.Any(p => p.Work) ? Read(candidates.Where(p => !p.Work),loan) : null);

        MaterialsPalette? Read(IEnumerable<CostMaterialsPosition> rows,MaterialsPaletteLoan? reuse)
        {
            var selection = rows.Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
            if (selection.Length is < 1 or > SqlFeedSnapshot.MaxLargeRows) return null;
            var budget = new SqlFeedProjectionBudget();
            var originals = new Dictionary<long, SqlNoteWriteBaseline>();
            var missingNotes = new HashSet<long>(); // never fetch customer notes for internal colors
            try
            {
                var unresolved = new List<long>(selection.Length);
                foreach(var row in selection)
                {
                    token.ThrowIfCancellationRequested();
                    if(reuse is not null && graph is not null &&
                        reuse.Cells.AdditionalText.TryGetValue((row.Id,"cost_color"),out var original) &&
                        MatchesMaterialsPaletteRoot(original,reuse.Identity,graph,row))
                    {
                        ChargeBorrowedPaletteColor(budget,original);
                        if(!originals.TryAdd(row.Id,original))return null;
                    }
                    else unresolved.Add(row.Id);
                }
                int borrowed=originals.Count;
                foreach (var chunk in unresolved.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                    foreach (var pair in SqlPlainPositionRead.ReadSchema32EstimateColors(conn, tx,
                        chunk.Select(id => ((long)contract, id)).ToArray(), missingNotes, budget, token))
                    {
                        var color = pair.Color;
                        if (color.ProtocolEpoch != cursor.ProtocolEpoch || color.ContractId != contract ||
                            color.NoteOwner is not { Kind: "kp", CompanyId: > 0, AgreementId: null,
                                BaseContractId: null, StageOf: null, Locked: false } ||
                            color.ParentId is not null || color.StageSourceId is not null)
                            continue;
                        if (!originals.TryAdd(color.PositionId, color)) return null;
                    }
                if(borrowed>0)StartupTrace.Sample("materials_palette_parent_reused",borrowed,unresolved.Count);
                return originals.Count == 0 ? null : new(cursor, originals);
            }
            catch (SqlWriteDependencyException) { return null; }
        }
    }

    private bool MaterialsColorSelectionReady(long[] ids) =>
        ScopedMaterialsSelection("cost_color", ids) is not null || CanUseMaterialsPalette(ids);

    private bool CanUseMaterialsPalette(long[] ids) => CaptureMaterialsPaletteSelection(ids) is not null;

    private (MaterialsPalette Palette, MaterialsRow[] Rows, SqlNoteWriteBaseline[] Originals)?
        CaptureMaterialsPaletteSelection(long[] ids)
    {
        if (ids.Length is < 1 or > SqlFeedSnapshot.MaxLargeRows || _estimate is not { Locked: false } document ||
            !ScopedEstimateReady(document) || !ScopedInlineNoteReady ||
            _scopedMaterialsPalette is not { } palette || !MaterialsPaletteCurrent(palette) ||
            _materialsData is not { Locked: false })
            return null;
        var selection = GridSelectionScope.Rows(MaterialsGrid).OfType<MaterialsRow>().ToArray();
        var rows = MaterialsColorRectangle(selection) ? selection.Where(row => !row.IsSystemHeader).ToArray() : selection;
        // Never expand a group/header or combine two original shapes. Keep
        // the complete raw rectangle as the async owner fence.
        if (rows.Length != ids.Length) return null;
        var remaining = ids.ToHashSet();
        var originals = new SqlNoteWriteBaseline[rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            if (rows[i] is not { IsGroup: false, IsSub: false, IsSystemHeader: false,
                    Source: { ParentId: null, IsAreaSummary: false } source } row ||
                row.PositionId != source.Id || row.IsWork != source.Work || !remaining.Remove(source.Id) ||
                !_materialsById.TryGetValue(source.Id, out var shown) || !ReferenceEquals(source, shown) ||
                !palette.Originals.TryGetValue(source.Id, out var native) ||
                native.ContractId != _contractId || native.ProtocolEpoch != palette.Cursor.ProtocolEpoch ||
                source.Work && (!native.IsIndependentCompanyRootColor || native.NoteOwner?.CompanyId != _doc.CompanyId) ||
                native.SystemId != source.SystemId ||
                !string.Equals(native.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) ||
                !string.Equals(native.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal) ||
                !string.Equals(native.OriginalNote.Value as string ?? "", source.CostColor, StringComparison.Ordinal))
                return null;
            originals[i] = native;
        }
        return remaining.Count == 0 ? (palette, selection, originals) : null;
    }

    private bool MaterialsPaletteCurrent(MaterialsPalette palette) =>
        !_detached && _visibleEstimateMode == "materials" && MaterialsPanel.IsVisible &&
        _scopedMaterialsCursor is { IsPartial: false } cursor && ReferenceEquals(palette.Cursor, cursor) &&
        _scopedCursor is { } owner && cursor.IsCompletedContinuationOf(owner) &&
        _materialsFeedObserved?.IsCompletedContinuationOf(cursor) == true &&
        _materialsFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind) == true &&
        ReferenceEquals(palette, _scopedMaterialsPalette) &&
        _materialsRevision == _serverRevision && !_materialsLoading && !_materialsBusy &&
        !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
        !_materialsSearchProjection.IsPending && !_materialsProjection.IsPending && !HasGridEdit(MaterialsGrid);

    private async Task<bool> TrySetMaterialsPaletteAsync(long[] ids, string color)
    {
        if (_scopedReadNonce is not { } nonce || CaptureMaterialsPaletteSelection(ids) is not { } selected)
            return false;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var visit = _materialsFeedVisit;
        var load = _materialsLoadVersion;
        var order = _materialsOrderVersion;
        var owner = _scopedCursor;
        var observed = _materialsFeedObserved;
        var grid = MaterialsGrid;
        var items = grid.ItemsSource;
        var snapshot = _materialsData;
        var session = _scopedSession;
        bool OwnerCurrent() => MaterialsPaletteCurrent(selected.Palette) && contract == _contractId &&
            nonce == _scopedReadNonce && connection == _sqlConnectionString && session == _scopedSession &&
            visit == _materialsFeedVisit && load == _materialsLoadVersion && order == _materialsOrderVersion &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(observed, _materialsFeedObserved) &&
            ReferenceEquals(snapshot, _materialsData) &&
            ReferenceEquals(grid, MaterialsGrid) && ReferenceEquals(items, grid.ItemsSource) &&
            ContextMenuTarget.MenuScopeCurrent<MaterialsRow>(grid, selected.Rows, null);
        try
        {
            await RunScopedPalettePreparationAsync(() =>
            {
                var command = SqlSchema32NoteCommand.CreateEstimateColor(nonce, selected.Originals,
                    Guid.NewGuid(), session, color, Guid.NewGuid(), [], []);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }, OwnerCurrent, prepared => SubmitMaterialsMenuEditAsync(prepared, ids, "Цвет материалов",
                "cost_color", color, ownerBeforeAdmission: OwnerCurrent), progress: null);
        }
        catch (Exception ex)
        {
            _cellRecovery.RecordFailure(_cellRecovery.Begin(ids, "cost_color", color, "Цвет материалов"),
                false, ex.Message);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
        return true;
    }
}

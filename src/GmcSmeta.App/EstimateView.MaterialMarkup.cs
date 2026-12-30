using System.Windows;
using System.Globalization;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record ScopedMaterialsMarkupBasis(SqlWriteFeedCursor Cursor,
        IReadOnlyDictionary<long, SqlMaterialMarkupOriginal> Originals, IReadOnlyList<long> FullRootMembership,
        string SelectionDigest);
    private ScopedMaterialsMarkupBasis? _scopedMaterialsMarkup;

    // Operands and root membership come from the same Snapshot batch as the shown table
    // (SqlMaterialsSnapshotRead), already bounded by the native operand reader.
    private static ScopedMaterialsMarkupBasis? ReadScopedMaterialsMarkup(SqlMaterialsSnapshotRead.Result common,
        CostMaterialsData data, SqlWriteFeedCursor cursor)
    {
        var markup = common.Markup;
        if (markup is null || markup.Originals.Values.Any(row => row.Sale.ProtocolEpoch != cursor.ProtocolEpoch)) return null;
        if (markup.ConfirmDisplayedRoots(data.Positions) is not { } membership) return null;
        return new(cursor, markup.Originals, membership, markup.SelectionDigest);
    }

    private bool MatchesScopedMaterialsMarkup(long id, ScopedMaterialsMarkupBasis basis)
    {
        if (!_materialsById.TryGetValue(id, out var source) || source.ParentId is not null ||
            !basis.Originals.TryGetValue(id, out var row) || row.Sale.ContractId != _contractId ||
            row.Sale.ProtocolEpoch != basis.Cursor.ProtocolEpoch || row.Sale.Identity.SystemId != source.SystemId ||
            row.ProcurementId != source.NativeProcurementId ||
            !string.Equals(row.Sale.Identity.Name.Value as string ?? "", source.Name, StringComparison.Ordinal) ||
            !string.Equals(row.Sale.Identity.Unit.Value as string ?? "", source.Unit, StringComparison.Ordinal)) return false;
        decimal? Display(SqlWriteValue value) => value.Value is double raw ? Money.FromDouble(raw) : null;
        return (Display(row.Sale.Price) ?? 0m) == source.Price &&
            Display(row.Plan.Price) == source.Plan && Display(row.Fact) == source.Fact;
    }
    private async Task<SqlWritePreparedCommand> PrepareScopedMaterialMarkupHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous, SqlFinancialGraphCommand markup,
        Guid operation, Action<Func<bool>> handoffOwner)
    {
        var mode = _visibleEstimateMode;
        var materials = mode == "materials";
        var basis = materials ? _scopedMaterialsFinancial : _scopedEstimateFinancial;
        var displayed = materials ? _scopedMaterialsCursor : _scopedCursor;
        var observed = _scopedFeedCursor;
        var materialsObserved = materials ? _materialsFeedObserved : null;
        var displayedKinds = materials ? _materialsFeedKinds : _scopedFeedKinds;
        var shellCursor = _scopedCursor;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var session = _scopedSession;
        var window = Window.GetWindow(this);
        var estimate = _estimate;
        var stack = undo ? _scopedUndo : _scopedRedo;
        long Visit() => mode switch
        {
            "materials" => _materialsFeedVisit, "summary" => _summaryFeedVisit,
            "totals" => _totalsFeedVisit, _ => _scopedEstimateVisit
        };
        var visit = Visit();
        var stages = _inlineStagesVersion;
        var materialOwner = materials
            ? CaptureMaterialsScalarHistoryOwner(undo, previous, () => MaterialHistoryPublicationCurrent(markup.Kind, nonce))
            : null;

        bool Current() => nonce is not null && _scopedReadNonce == nonce && _sqlConnectionString == connection &&
            _contractId == contract && _scopedSession == session && _visibleEstimateMode == mode && Visit() == visit &&
            _inlineStagesVersion == stages && ReferenceEquals(basis, materials ? _scopedMaterialsFinancial : _scopedEstimateFinancial) &&
            FinancialBasisCurrent(basis, materials ? _scopedMaterialsCursor : _scopedCursor) &&
            ReferenceEquals(shellCursor, _scopedCursor) && ReferenceEquals(observed, _scopedFeedCursor) &&
            ReferenceEquals(materialsObserved, materials ? _materialsFeedObserved : null) &&
            ReferenceEquals(displayedKinds, materials ? _materialsFeedKinds : _scopedFeedKinds) &&
            _scopedFeedKinds?.Contains(markup.Kind) == true && !_detached && IsLoaded && IsVisible && IsEnabled &&
            window is not null && ReferenceEquals(window, Window.GetWindow(this)) && ReferenceEquals(estimate, _estimate) &&
            !_serverConflict && _publishedEstimateRevision == _serverRevision && stack.Count != 0 &&
            ReferenceEquals(stack[^1].Command, previous.Command) && ReferenceEquals(stack[^1].Result, previous.Result) &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && materialOwner?.Invoke() != false;

        if (nonce is null || displayed is null || basis is null || !Current())
            throw new SqlWriteDependencyException("Обновите Материалы перед отменой или повтором наценки.");

        var floor = SqlFeedSnapshot.RequireRecoveryBasis(
            SqlFeedSnapshot.RequireRecoveryBasis(displayed, observed), materialsObserved) ?? displayed;
        var prepared = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, token) =>
        {
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, token,
                displayed: floor, retainedDisplayed: displayed);
            if (checkpoint.HistoryLost || !checkpoint.Cursor.IsCompletedContinuationOf(floor) ||
                !checkpoint.EnabledKinds.Contains(markup.Kind))
                throw new SqlWriteDependencyException("Изменилось поколение истории наценки.");
            var fresh = markup.ReadMaterialMarkupHistoryBasis(conn, tx, nonce, basis.Original, displayed, checkpoint, displayedKinds, token);
            // Do not incorporate a peer change the user has not seen yet.
            if (fresh.Original.Identity != basis.Original.Identity || fresh.Original.FixtureNonce != basis.Original.FixtureNonce ||
                !SqlLinkedFinancialGraph.Same(basis.Original.Graph, fresh.Original.Graph))
                throw new SqlWriteDependencyException("Данные изменились. Обновите Материалы и повторите отмену или повтор.");
            token.ThrowIfCancellationRequested();
            var inverse = markup.CreateMaterialMarkupHistoryInverse(session, previous.Result, operation, fresh);
            return SqlWriteExecutor.Prepare(inverse.Intent, inverse);
        }, CancellationToken.None);

        if (!ScopedHistoryReady(undo) || !Current())
            throw new SqlWriteDependencyException("Материалы или история изменились во время подготовки.");
        // The existing handoff can run synchronous status callbacks. Pass
        // this owner to its existing last check before the FIFO is reserved.
        handoffOwner(Current);
        return prepared;
    }

    private sealed class LiteralSeriesNatives(CellReadback basis) : List<SqlPurchasePriceOriginal>(2 * basis.Writes.Length)
    {
        internal CellReadback Basis { get; } = basis;
    }

    private static LiteralSeriesNatives? CaptureLiteralSeriesNatives(CellReadback? basis) =>
        basis is { Journal: null } && SqlPurchasePriceKeyCommand.IsIndependentLiteralSeries(basis.Writes)
            ? new(basis) : null;

    private static bool CurrentCompanyRoot(SqlConnection connection,SqlTransaction transaction,SqlSectionIdentity owner,long id,CancellationToken token)
    {
        try { SqlFinancialGraphCommand.RequireIndependentCompanyRow(connection,transaction,owner,id,token); return true; }
        catch(SqlWriteDependencyException) { return false; }
    }

    private static SqlFinancialGraphOriginal? AdvanceOwnCompanyQuantity(SqlConnection connection,SqlTransaction transaction,
        SqlFinancialGraphCommand company,SqlWriteReceipt receipt,SqlFinancialGraphOriginal displayed,
        SqlEstimateIdentityOriginal readIdentity,SqlWriteFeedCursor floor,SqlWriteFeedPage page,Guid session,CancellationToken token,
        SqlWriteValue? nativeSale=null)
    {
        bool RootCurrent(long id)=>CurrentCompanyRoot(connection,transaction,readIdentity.Owner,id,token);
        bool TermsCurrent()=>SqlLinkedFinancialGraph.LiteralTermsCurrent(connection,transaction,displayed.Graph,token);
        return company.AfterOwnCompanyQuantity(displayed,readIdentity,floor,page,receipt,session,RootCurrent,TermsCurrent,nativeSale);
    }

    private sealed record CompanyScalarSparse(EstimateDocument Document,DocRow Metadata,
        SqlEstimateIdentityOriginal? Identity,ScopedFinancialBasis Financial,IReadOnlySet<Guid>? IdentityReceipts=null,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? StructuralReceipt=null);

    // The same bounded native row SELECT serves the displayed positions and the
    // retained complete KP identity map. Publish neither until the existing
    // company graph readback confirms these exact receipts and current terms.
    private static CompanyScalarSparse? TryReadOwnCompanyScalarSparse(SqlConnection conn,SqlTransaction tx,string nonce,int contract,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page, SqlWriteFeedCursor cursor,CellReadback sparse,
        SqlEstimateIdentityOriginal before,ScopedFinancialBasis? prior,Guid session,CancellationToken token,
        SqlFeedSnapshot.OwnedProjectionCheckpoint? checkpoint=null)
    {
        if(sparse.Document.MoneyFromStages)
            return TryReadLinkedQuantities(conn,tx,nonce,contract,floor,page,cursor,sparse,before,prior,session,token,checkpoint);
        if (prior is null || !ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) ||
            !before.EstimateCells || before.Nonce!=nonce || prior.Original.Identity!=before.Owner ||
            prior.Original is not { EstimateCells:true, SummaryLink:null } || prior.Original.FixtureNonce!=nonce ||
            sparse is not { Journal:null, Expense:null, HeaderOriginal:null, MixedTotals:null } ||
            sparse.Writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            sparse.Document.ContractId!=contract || sparse.Document.Locked || sparse.Document.MoneyFromStages ||
            sparse.Document.SmrMode is not ("sum" or "pos" or "percent")) return null;
        if (!page.ProvesCellWrites(floor,sparse.Writes.Select(w=>w.Receipt).ToArray(),exactFifo:sparse.Writes.Length>1)) return null;
        var values=new List<SqlWriteAppliedChange>(sparse.Writes.Length);
        foreach(var (command,receipt) in sparse.Writes)
        {
            var value=command switch
            {
                SqlFinancialGraphCommand company => company.OwnLiteralCompanyQuantity(receipt,session) ??
                    (sparse.Writes.Length==1 ? company.OwnLiteralCompanySale(receipt,session) ?? company.OwnLiteralCompanyPlan(receipt,session) : null),
                SqlEstimateIdentityCommand identity when sparse.Writes.Length==1 || identity.ForwardQuantityInput is not null =>
                    identity.OwnLiteralCompanyQuantity(receipt,session,before),
                _=>null
            };
            if(value is null || values.Any(v=>v.Target.Id==value.Target.Id) || sparse.Cells.Numbers.ContainsKey((value.Target.Id,value.Target.Field)) ||
                !before.Rows.ContainsKey(value.Target.Id)) return null;
            values.Add(value);
        }
        bool companyPlan=values is [var planValue] && planValue.Target.Field=="purchase_price";
        if(!companyPlan && !SqlFinancialGraphCommand.SupportsDirectCompanyQuantities(prior.Original,values.Select(v=>v.Target.Id))) return null;
        try
        {
            if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token)) return null;
            var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,contract,token,renameAndOrder:true);
            var metadata=Workspace.ReadDocumentMetadata(conn,contract,token,tx);
            if (owner!=before.Owner || metadata is null || !SqlEstimateIdentityOriginal.MatchesDisplayOwner(sparse.Document,metadata,owner,floor) ||
                metadata.Title!=sparse.Document.Title || metadata.KindTitle!=sparse.Document.KindTitle || metadata.KpPhase!=sparse.Document.KpPhase) return null;
            var nativeRows=new Dictionary<long,(SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Sale)>(values.Count);
            var document=EstimateReader.ReadSparseSqlAsync(conn,contract,sparse.Document,values.Select(v=>v.Target.Id).ToArray(),token,tx,null,
                identityReady: (row,sale)=>nativeRows.Add(row.Id,(row,sale))).GetAwaiter().GetResult();
            if (document is null || nativeRows.Count!=values.Count || !EstimateReader.SameFinancialReuseTerms(sparse.Document,document) ||
                values.Any(v=>!nativeRows.ContainsKey(v.Target.Id))) return null;
            // The plan/fact operand query was already required on full readback.
            // Reuse it here rather than reread the entire financial graph.
            SqlMaterialMarkupOriginal? plan=companyPlan
                ? SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,contract,[values[0].Target.Id],snapshotRead:true).SingleOrDefault() : null;
            token.ThrowIfCancellationRequested();
            if(companyPlan && plan is null) return null;
            var advanced=plan is not null ? before.AfterOwnCompanyPurchase(nonce,owner,nativeRows[plan.PositionId].Row,values[0],plan.Plan.Price) :
                values is [var saleValue] && saleValue.Target.Field=="price"
                ? before.AfterOwnCompanySale(nonce,owner,nativeRows[saleValue.Target.Id].Row,saleValue,nativeRows[saleValue.Target.Id].Sale)
                : before.AfterOwnCompanyQuantities(nonce,owner,values.Select(v=>(nativeRows[v.Target.Id].Row,v)).ToArray());
            if (advanced is null) return null;
            if (sparse.Writes is [(SqlFinancialGraphCommand command,var receipt)])
            {
                var financial=plan is not null
                    ? command.AfterOwnCompanyPlan(prior.Original,advanced,floor,page,receipt,session,plan,
                        ()=>SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,prior.Original.Graph,token))
                    : AdvanceOwnCompanyQuantity(conn,tx,command,receipt,prior.Original,advanced,floor,page,session,token,
                        nativeRows[values[0].Target.Id].Sale);
                if(financial is null)return null;
                // The verified legacy scalar changes no other root. Keep the
                // prepared native candidates on its new exact owner/cursor;
                // decline the optional reuse without weakening sparse readback.
                var retained=prior.FinancialRoots?.RetainAfterOwnScalar(prior.Original,financial,command,receipt,session,floor,page,cursor);
                return new(document,metadata,advanced,new ScopedFinancialBasis(cursor,financial){FinancialRoots=retained});
            }
            bool RootsCurrent(IReadOnlyList<long> ids)=>SqlFinancialGraphCommand.IndependentCompanyRowsCurrent(conn,tx,advanced.Owner,ids,token);
            bool TermsCurrent()=>SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,prior.Original.Graph,token);
            if (sparse.Writes.Length>1 && sparse.Writes.All(w=>w.Adapter is SqlFinancialGraphCommand))
            {
                var writes=sparse.Writes.Select(w=>((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray();
                var terminal=SqlFinancialGraphCommand.AfterOwnCompanyGraphQuantities(prior.Original,advanced,floor,page,writes,session,RootsCurrent,TermsCurrent);
                return terminal is null ? null : new(document,metadata,advanced,new(cursor,terminal),
                    writes.Select(w=>w.Receipt.OperationId).ToHashSet());
            }
            // Keep the separate estimate-cell owner admission (not the rename
            // owner check above), but read it once in this Snapshot. The sparse
            // read already decoded the full native postimage of each root.
            var nativeOwner=SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,contract,token);
            if(nativeOwner!=advanced.Owner) return null;
            // Every identity command still owns its durable generated-catalog
            // artifact. Read the ordered payloads together, without relaxing
            // each command's exact native postimage and receipt proof.
            if(sparse.Writes.Any(w=>w.Adapter is not SqlEstimateIdentityCommand)) return null;
            var identityWrites=sparse.Writes.Select(w=>((SqlEstimateIdentityCommand)w.Adapter,w.Receipt)).ToArray();
            if(SqlEstimateIdentityCommand.ReadCompanyQuantityReceipts(conn,tx,before,advanced,nativeOwner,identityWrites,session,token) is not { } verified)
                return null;
            var projected=SqlFinancialGraphCommand.AfterOwnIdentityCompanyQuantities(before,prior.Original,advanced,floor,page,verified,session,
                RootsCurrent,TermsCurrent);
            return projected is null ? null : new(document,metadata,advanced,new(cursor,projected),
                verified.Select(v=>v.Receipt.OperationId).ToHashSet(),verified.Count==1 ? verified[0].Verified : null);
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException) { return null; } // full fallback
    }

    // The #956 native/display route already checked the complete journal window,
    // the terminal row, structural identity and the displayed totals in this Snapshot.
    private static ScopedFinancialBasis? TryReadOwnCellFinancial(SqlConnection connection, SqlTransaction transaction,
        string nonce, int contract, SqlWriteFeedCursor cursor, CancellationToken token,
        (SqlWritePreparedCommand Command, SqlWriteReceipt Receipt, bool HistoryOwnerCurrent)? pending,
        ScopedFinancialBasis? displayed, SqlWriteFeedCursor? floor, SqlWriteFeedPage? page,
        SqlSectionIdentity? owner, SqlPurchasePriceOriginal? native, CellReadback? sparse, EstimateDocument document,
        SqlEstimateIdentityOriginal? readIdentity, LiteralSeriesNatives? pairNative, Guid session, ScopedCells? verifiedCells)
    {
        if (floor is null || page is null || displayed is null || !ReferenceEquals(displayed.Cursor, floor) ||
            !ReferenceEquals(page.Cursor, cursor) || !cursor.IsCompletedContinuationOf(floor) || sparse is not { Journal: null } ||
            displayed.Original is not { EstimateCells: true, SummaryLink: null } original ||
            original.FixtureNonce != nonce || original.Identity.ContractId != contract || original.Identity.ProtocolEpoch!=cursor.ProtocolEpoch ||
            original.Graph.OwnerId!=contract || document.ContractId != contract ||
            !EstimateReader.SameFinancialReuseTerms(sparse.Document,document) || document.Form != original.Identity.Form ||
            document.SmrMode is not ("sum" or "pos" or "percent" or "systems")) return null;
        bool systems=document.SmrMode=="systems";
        // Only a standalone leaf receipt. Company/system transfer and
        // linked graph writers have independent native proofs. The display
        // still uses the canonical system-mode totals in this Snapshot.
        if(systems && (original.Identity.CompanyId is not null || original.IndependentCompanyQuantities is not null ||
            page.HasSilentJournalEntries || sparse.Document.Totals.Smr!=document.Totals.Smr)) return null;
        token.ThrowIfCancellationRequested();
        bool TermsCurrent() => systems
            ? SqlLinkedFinancialGraph.LiteralSystemTermsCurrent(connection,transaction,original.Graph,token)
            : SqlLinkedFinancialGraph.LiteralTermsCurrent(connection, transaction, original.Graph, token);
        SqlLinkedFinancialGraph.Snapshot? graph;
        if (verifiedCells is not null && readIdentity is { EstimateCells: true } && readIdentity.Nonce == nonce &&
            readIdentity.Owner == original.Identity && sparse.Writes is [(SqlSchema32NoteCommand note, var ownNote)] &&
            note.Nonce == nonce && note.Intent.ProtocolEpoch == floor.ProtocolEpoch && note.Intent.ClientSessionId == session &&
            (pending is null || ReferenceEquals(pending.Value.Command.Adapter,note) && ReferenceEquals(pending.Value.Receipt,ownNote)) &&
            ownNote.Changes is [{ Target: { Entity: SqlWriteEntity.Position } target }])
        {
            // Only reuse a native original already reconciled by ReadCellOriginals;
            // a note-shaped receipt or an unchanged rounded display is not enough.
            var fresh = target.Field switch
            {
                "note" when verifiedCells.MatchesEstimateTextReceipt(note,ownNote) => verifiedCells.Notes.GetValueOrDefault(target.Id),
                "cost_note" when note.MatchesSingleMaterialNoteReadback(ownNote,verifiedCells.AdditionalText) =>
                    verifiedCells.AdditionalText.GetValueOrDefault((target.Id,target.Field)),
                _ => null
            };
            // The complete own-only note window leaves the previously proved
            // company quantity eligibility (including absence of procurement)
            // unchanged. The typed graph and native company owner still match.
            graph = fresh is null ? null : SqlLinkedFinancialGraph.AfterOwnNote(original.Graph,readIdentity.Owner,floor,page,fresh,ownNote,TermsCurrent);
        }
        else if (pending is null && readIdentity is not null && sparse.Writes is [(SqlFinancialGraphCommand company,var companyReceipt)])
        {
            // The full fallback identity also carries the actual quantity and
            // formula map; use the same point range and native terms proof.
            var confirmed = AdvanceOwnCompanyQuantity(connection,transaction,company,companyReceipt,original,readIdentity,floor,page,session,token);
            return confirmed is null ? null : new(cursor,confirmed);
        }
        else if (original.IndependentCompanyQuantities is null && native is not null && owner is not null &&
            original.Identity == owner && sparse.Structure is { } structure &&
            ReferenceEquals(structure.Cursor, floor) && structure.Identity.Owner == owner &&
            sparse.Writes is [(SqlPurchasePriceKeyCommand number, var own)] && number.FixtureNonce == nonce &&
            (pending is null || ReferenceEquals(pending.Value.Command.Adapter, number) && ReferenceEquals(pending.Value.Receipt, own)))
            graph = SqlLinkedFinancialGraph.AfterOwnLiteral(original.Graph, owner, floor, page, native, own, TermsCurrent);
        else if (original.IndependentCompanyQuantities is null && pending is null && pairNative is not null && ReferenceEquals(sparse, pairNative.Basis) &&
            pairNative.Count == 2 * sparse.Writes.Length && readIdentity is { EstimateCells: true } &&
            readIdentity.Nonce == nonce && readIdentity.Owner == original.Identity && sparse.Document.ContractId == contract &&
            !sparse.Document.Locked && !sparse.Document.MoneyFromStages && sparse.Document.Form == document.Form &&
            sparse.Document.RoundRows is bool rounding && document.RoundRows == rounding && sparse.Document.SmrMode == document.SmrMode)
        {
            // The common projection already decoded native price AND quantity for every
            // confirmed root. A missing, extra or duplicate counterpart means full fallback.
            var cells = new Dictionary<(long,SqlPositionNumericField), SqlPurchasePriceOriginal>(pairNative.Count);
            foreach (var cell in pairNative)
                if (!cells.TryAdd((cell.PositionId,cell.Field),cell)) return null;
            var edits = new (SqlPurchasePriceOriginal, SqlWriteReceipt)[sparse.Writes.Length];
            for (var i = 0; i < edits.Length; i++)
            {
                var (adapter, receipt) = sparse.Writes[i];
                var command = (SqlPurchasePriceKeyCommand)adapter;
                var intent = command.Intent;
                if (command.FixtureNonce != nonce || intent.ProtocolEpoch != floor.ProtocolEpoch ||
                    intent.ClientSessionId != session || receipt.ClientSessionId != session || receipt.OperationId != intent.OperationId ||
                    receipt.RequestFingerprint != intent.RequestFingerprint || command.ProjectLiteralEstimateNumber() is not { } expected ||
                    !readIdentity.Rows.TryGetValue(expected.PositionId, out var row) || readIdentity.HasChildren(row.Id) ||
                    row is not { Parent: null, StageSource: null, Outside: false } ||
                    !cells.TryGetValue((row.Id,command.Field),out var post) ||
                    !cells.TryGetValue((row.Id,command.Field == SqlPositionNumericField.Quantity ?
                        SqlPositionNumericField.SalePrice : SqlPositionNumericField.Quantity),out var other)) return null;
                var quantity = post.Field == SqlPositionNumericField.Quantity ? post : other;
                if (!post.Price.Equals(expected.Value) || !SqlPlainPositionRead.SameIdentity(expected.Identity, post.Identity) ||
                    !SqlPlainPositionRead.SameIdentity(post.Identity, other.Identity) || !post.Formulas.Equals(other.Formulas) ||
                    row.System != post.Identity.SystemId || !row.Name.Equals(post.Identity.Name) || !row.Unit.Equals(post.Identity.Unit) ||
                    !row.Catalog.Equals(post.Identity.CatalogId) || !row.Quantity.Equals(quantity.Price) || !row.Formulas.Equals(post.Formulas) ||
                    !original.Graph.Cells.TryGetValue(other.Target(SqlPositionNumericPolicy.Column(other.Field)), out var unchanged) ||
                    !unchanged.Equals(other.Price)) return null;
                edits[i] = (post, receipt);
            }
            graph = SqlLinkedFinancialGraph.AfterOwnLiterals(original.Graph, original.Identity, floor, page, edits, TermsCurrent);
        }
        else return null;
        return graph is not null ? new(cursor, original with { Graph = graph }) : null;
    }

    private static ScopedFinancialBasis? ReadScopedFinancialBasisForMarkupPublication(SqlConnection connection,
        SqlTransaction transaction, string nonce, int contract, SqlWriteFeedCursor cursor,
        IReadOnlySet<string> enabledKinds, CancellationToken token,
        (SqlWritePreparedCommand Command, SqlWriteReceipt Receipt, bool HistoryOwnerCurrent)? pending,
        Func<ScopedFinancialBasis?> tryOwnCell, Func<ScopedFinancialBasis?> tryOwnMarkup,
        Func<ScopedFinancialBasis?> tryOwnLinkedFull,LinkedStageClientMoney.ReadSource? linkedOpening=null,EstimateDocument? linkedDocument=null,
        LinkedStageClientMoney.ParentOrderRead? fullParentOrders=null,bool sealLinkedRead=false)
    {
        if(!cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            pending is {HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand {IsLinkedSystemWorkGroup:false}} &&
            tryOwnLinkedFull() is {} linkedFull)return linkedFull;
        if (!cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            pending is { HistoryOwnerCurrent:true,Command.Adapter:SqlFinancialGraphCommand {IsMaterialMarkupHistory:true} } &&
            tryOwnMarkup() is { } ownMarkup) return ownMarkup;
        if (!cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            (pending is null || pending.Value.Command.Adapter is SqlPurchasePriceKeyCommand or SqlSchema32NoteCommand))
            try
            {
                if (tryOwnCell() is { } own) return own;
            }
            catch (Exception ex) when (ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
            { /* a rejected optional proof must use the full native reader */ }
        if (pending is { Command.Adapter: SqlFinancialGraphCommand { Original.SummaryLink: not null } family })
        {
            if (cursor.IsPartial || !enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)) return null;
            try
            {
                var original = SqlFinancialGraphCommand.ReadSummaryPlanBasis(connection, transaction, nonce, contract,
                    cursor.ProtocolEpoch, null, token);
                return family.MatchesSummaryPlanClearReadback(connection, transaction, token, original)
                    ? new(cursor, original) : null;
            }
            catch (SqlWriteDependencyException) { return null; }
        }
        var basis = ReadScopedFinancialBasis(connection, transaction, nonce, contract, cursor, enabledKinds, token,
            allowNumberedMainPrice: true, estimateCells: true,linkedOpening:linkedOpening,linkedDocument:linkedDocument,fullParentOrders:fullParentOrders,sealLinkedRead:sealLinkedRead);
        if (basis is not null && pending is { Command.Adapter: SqlFinancialGraphCommand { IsMaterialMarkupHistory: true } markup } confirmed)
        {
            token.ThrowIfCancellationRequested();
            if (!markup.MatchesMaterialMarkupHistoryReadback(connection, transaction, basis.Original, confirmed.Receipt))
                return null;
        }
        if (basis is not null && pending is { Command.Adapter: SqlFinancialGraphCommand
                { MaterialsPlannedPurchasePositionId: long id } plan })
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var rows = SqlMaterialMarkupOriginal.ReadCurrent(connection, transaction, contract, [id], snapshotRead: true);
                token.ThrowIfCancellationRequested();
                if (rows.Count != 1 || !plan.MatchesMaterialsPlannedPurchaseFact(rows[0])) return null;
            }
            catch (SqlWriteDependencyException) { return null; }
        }
        if(basis is not null&&pending is {Command.Adapter:SqlFinancialGraphCommand {IsLinkedSystemWorkGroup:true} systemWork}&&
            !systemWork.MatchesLinkedSystemWorkReadback(connection,transaction,basis.Original,token))return null;
        if (basis is not null && pending is { Command.Adapter: SqlFinancialGraphCommand { RequiresSummaryClearFactProof: true } summary } &&
            !summary.MatchesSummaryPlanClearReadback(connection, transaction, token))
            return null;
        return basis;
    }

}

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
        var membership = data.Positions.Where(row => row.ParentId is null).Select(row => row.Id).Order().ToArray();
        if (membership.Length > SqlPurchasePriceKeyCommand.MaxOwnedPositions || !membership.SequenceEqual(markup.FullRootMembership)) return null;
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
            var fresh = markup.ReadMaterialMarkupHistoryBasis(conn, tx, nonce);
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

    // The #956 native/display route already checked the complete journal window,
    // the terminal row, structural identity and the displayed totals in this Snapshot.
    private static ScopedFinancialBasis? TryReadOwnLiteralFinancial(SqlConnection connection, SqlTransaction transaction,
        string nonce, int contract, SqlWriteFeedCursor cursor, CancellationToken token,
        (SqlWritePreparedCommand Command, SqlWriteReceipt Receipt, bool HistoryOwnerCurrent)? pending,
        ScopedFinancialBasis? displayed, SqlWriteFeedCursor? floor, SqlWriteFeedPage? page,
        SqlSectionIdentity? owner, SqlPurchasePriceOriginal? native, CellReadback? sparse, EstimateDocument document,
        SqlEstimateIdentityOriginal? readIdentity, List<SqlPurchasePriceOriginal>? pairNative, Guid session)
    {
        if (floor is null || page is null || displayed is null || !ReferenceEquals(displayed.Cursor, floor) ||
            !ReferenceEquals(page.Cursor, cursor) || sparse is not { Journal: null } ||
            displayed.Original is not { EstimateCells: true, SummaryLink: null, IndependentCompanyQuantities: null } original ||
            original.FixtureNonce != nonce || original.Identity.ContractId != contract || document.ContractId != contract ||
            document.Locked || document.MoneyFromStages || document.Form != original.Identity.Form ||
            document.SmrMode is not ("sum" or "pos" or "percent")) return null;
        token.ThrowIfCancellationRequested();
        bool TermsCurrent() => SqlLinkedFinancialGraph.LiteralTermsCurrent(connection, transaction, original.Graph, token);
        SqlLinkedFinancialGraph.Snapshot? graph;
        if (native is not null && owner is not null && original.Identity == owner && sparse.Structure is { } structure &&
            ReferenceEquals(structure.Cursor, floor) && structure.Identity.Owner == owner &&
            sparse.Writes is [(SqlPurchasePriceKeyCommand number, var own)] && number.FixtureNonce == nonce &&
            (pending is null || ReferenceEquals(pending.Value.Command.Adapter, number) && ReferenceEquals(pending.Value.Receipt, own)))
            graph = SqlLinkedFinancialGraph.AfterOwnLiteral(original.Graph, owner, floor, page, native, own, TermsCurrent);
        else if (pending is null && pairNative is { Count: 4 } && readIdentity is { EstimateCells: true } &&
            readIdentity.Nonce == nonce && readIdentity.Owner == original.Identity && sparse.Document.ContractId == contract &&
            !sparse.Document.Locked && !sparse.Document.MoneyFromStages && sparse.Document.Form == document.Form &&
            sparse.Document.RoundRows is bool rounding && document.RoundRows == rounding && sparse.Document.SmrMode == document.SmrMode &&
            sparse.Writes is [(SqlPurchasePriceKeyCommand first, _), (SqlPurchasePriceKeyCommand second, _)] &&
            first.Field != second.Field && first.AllowsIndependentRepeatOf(second))
        {
            // The common projection already read both raw price and qty for both roots,
            // not just the edited token. The unchanged companion must still match the
            // displayed graph, and both rows must match the fresh identity capture.
            var edits = new (SqlPurchasePriceOriginal, SqlWriteReceipt)[2];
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
                    pairNative.Where(n => n.PositionId == row.Id).ToArray() is not [var a, var b] ||
                    a.Field == b.Field || a.Field != first.Field && a.Field != second.Field ||
                    b.Field != first.Field && b.Field != second.Field) return null;
                var (post, other) = a.Field == command.Field ? (a, b) : (b, a);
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
        Func<ScopedFinancialBasis?> tryOwnLiteral)
    {
        if (!cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            (pending is null || pending.Value.Command.Adapter is SqlPurchasePriceKeyCommand) && tryOwnLiteral() is { } own) return own;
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
            allowNumberedMainPrice: true, estimateCells: true);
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
        if (basis is not null && pending is { Command.Adapter: SqlFinancialGraphCommand { RequiresSummaryClearFactProof: true } summary } &&
            !summary.MatchesSummaryPlanClearReadback(connection, transaction, token))
            return null;
        return basis;
    }

}

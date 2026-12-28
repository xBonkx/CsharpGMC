using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private readonly GridProjectionSlot _totalsProjection = new();
    private CellWriteBaseline? _totalsCellBaseline;
    private string _totalsCellBaselineRevision = "";

    private sealed record TotalsTransportInput(TotalsRow Row, DataGridColumn Column, SqlTotalsArticleOriginal Original,
        SqlTotalsArticle Article, bool Direct, bool Standalone, string Connection, string Nonce, Guid Session,
        SqlWriteFeedCursor? Parent, int Visit, int Load, object? Items, EstimateDocument? Document,
        Func<bool> Current, Func<bool> OwnerCurrent, Func<bool> ReadOwnerCurrent)
    {
        internal string? OpenInput { get; set; }
        internal string? HandedOffInput { get; set; }
        internal string? RecoveredInput { get; set; }
    }
    private TotalsTransportInput? _totalsTransportInput;
    private readonly GridEditInteraction.EditorOrigins<TotalsTransportInput> _totalsEditorOrigins = new();

    private bool TotalsEditorRecoveryOwner(TotalsTransportInput edit) => edit.Standalone &&
        edit.Original.ContractId == _contractId && edit.Nonce == _scopedReadNonce &&
        edit.Connection == _sqlConnectionString && edit.Session == _scopedSession &&
        edit.Original.ProtocolEpoch == _scopedCursor?.ProtocolEpoch &&
        edit.Original.LegalOwner?.CompanyId == _doc.CompanyId;

    private bool TotalsEditorSnapshotCurrent(TotalsTransportInput edit) => TotalsEditorRecoveryOwner(edit) &&
        edit.Visit == _totalsFeedVisit && edit.Load == _totalsLoadVersion &&
        ReferenceEquals(edit.Items, TotalsGrid?.ItemsSource) && ReferenceEquals(edit.Document, _estimate) &&
        ReferenceEquals(edit.Parent, _scopedCursor) && ReferenceEquals(edit.Original, _scopedTotalsGridOriginal);

    // An unsubmitted raw article belongs to its exact captured contract/field,
    // not to the next grid visit or a replacement totals snapshot.
    private bool ResolveRetiredTotalsEditor(TotalsTransportInput edit, string raw, string reason)
    {
        if (edit.HandedOffInput == raw) return true;
        if (!TotalsEditorRecoveryOwner(edit) || edit.OpenInput is null) return false;
        if (edit.HandedOffInput is null && edit.OpenInput == raw) return true;
        if (edit.RecoveredInput == raw) return true;
        var field = SqlTotalsArticlePolicy.Column(edit.Article);
        _cellRecovery.RecordFailure(_cellRecovery.BeginContract(_contractId, field, raw, "Итоги · " + edit.Row.Name), false, reason);
        edit.RecoveredInput = raw;
        AttachSaveCloseGuard();
        ScheduleCellRecoveryReport();
        SetStatus("Ввод не отправлен; значение сохранено в «Несохранённых правках».", true);
        return true;
    }

    private bool CompleteIdleTotalsArticleLane(TotalsTransportInput edit) =>
        TotalsEditorRecoveryOwner(edit) && _saveAwaitingReadback && !_scopedWritePending &&
        !_serverConflict && _saveError is null && _scopedUnresolved is null && _scopedQueue?.Blocked != true &&
        Volatile.Read(ref _pendingWrites) == 0 && ScopedQueuePending == 0 &&
        _scopedCellBurst is { Running: false } burst && burst.Pending.Count == 0 &&
        burst.Accepted.Count > 0 && burst.Next == burst.Accepted.Count && burst.Preparation.IsCompletedSuccessfully &&
        ReferenceEquals(burst.Document, _estimate) && ReferenceEquals(burst.Cursor, edit.Parent) &&
        ReferenceEquals(burst.Cursor, _scopedCursor) && burst.Nonce == edit.Nonce && burst.Connection == edit.Connection &&
        burst.Accepted.All(a => a.Command.Adapter is SqlTotalsArticleCommand article &&
            article.CanQueueArticle(a.Field) && article.MatchesReadbackOwner(edit.Original) &&
            a.ConfirmedReceipt is { } own && a.Completion.IsCompletedSuccessfully &&
            ReferenceEquals(own, a.Completion.Result.ScopedResult?.Receipt) &&
            SqlWriteReceipt.IsConfirmed(edit.Session, a.Command.Intent, a.Completion.Result.ScopedResult));

    // A pure equality proof for one Enter, never permission to write.
    // The existing transport owner fences visit/load/session/nonce/cursor.
    private sealed record TotalsArticleProof(TotalsTransportInput Transport, string Column,
        SqlServerCostTotals.OwnedTotals Read);

    private TotalsArticleProof? CaptureProvenTotalsArticle(TotalsTransportInput transport,string column) =>
        _totalsPublishedRead is {} read && ReferenceEquals(read.Totals,_costTotalsData) &&
        ReferenceEquals(read.Totals,_totalsShownData) && ReferenceEquals(read.Original,transport.Original) &&
        ReferenceEquals(read.Cursor,_totalsPublishedCursor) && transport.OwnerCurrent() &&
        PlainTotalsArticle(transport.Row,column)==transport.Article ? new(transport,column,read) : null;

    private bool CurrentOpeningProof(TotalsArticleProof? proof, CostTotalsData data, TotalsRow row, string column,
        SqlTotalsArticleOriginal original, SqlTotalsArticle article) =>
        proof is not null && ReferenceEquals(proof.Transport.Row,row) && proof.Column==column &&
        proof.Transport.Article==article && ReferenceEquals(proof.Transport.Original,original) &&
        ReferenceEquals(proof.Read,_totalsPublishedRead) && ReferenceEquals(proof.Read.Totals,data) &&
        ReferenceEquals(data,_costTotalsData) && ReferenceEquals(data,_totalsShownData) && ReferenceEquals(proof.Read.Cursor,_totalsPublishedCursor) &&
        proof.Transport.OwnerCurrent();

    private bool OpeningArticleMatches(CostTotalsData? data,TotalsRow row,string column,SqlTotalsArticleOriginal original,
        SqlTotalsArticle article,TotalsArticleProof? proof=null)
    {
        if (data is null) return false;
        if (CurrentOpeningProof(proof,data,row,column,original,article)) return true;
        using var phase=TotalsGrid is {} grid ? GridEditInteraction.MeasureInputPhase(grid,"totals_opening_article_match") : null;
        return data.MatchesShownArticle(row.Key,column,original.Value(article));
    }

    private (decimal Cost, decimal Sell) RestoreTileSubtotals(CostTotalsData data, TotalsTransportInput transport,
        string column, TotalsArticleProof? proof)
    {
        if (ReferenceEquals(proof?.Transport,transport) && CurrentOpeningProof(proof,data,transport.Row,column,transport.Original,transport.Article))
            return _totalsShownSubtotals;
        return data.ArticleSubtotals();
    }

    // This is a label, never a Totals input, SQL preimage or computed total.
    private sealed record TotalsPendingDisplay(TotalsRow Row)
    {
        internal PendingCellOutcome? Outcome { get; set; }
        internal Func<bool>? ExactFiguresCurrent { get; set; }
        internal Func<bool>? HiddenArticleFrameCurrent { get; set; }
        // Display-only image of the exact article prefix on this visit. A
        // new visit borrows its root/header snapshot instead of this cache.
        internal (int Visit,int Count,CostTotalsData Paint)? PreparedFigures { get; set; }
        internal TotalsFigureFrame Figures { get; } = new();
        internal Action? ClearFigures { get; set; }
        internal Action? RestoreTiles { get; set; }
        internal List<TotalsBatchCell>? Batch { get; init; }
        internal ScopedCellBurst? Writer { get; init; }
        internal int Visit { get; set; }
    }
    // Keep only the latest overlay installed by this display token on each
    // mounted row. Rollback must still clear older *untouched* article rows.
    private sealed class TotalsFigureFrame
    {
        private readonly Dictionary<TotalsRow,TotalsRow> _painted = new();
        internal bool StillInstalled => _painted.Count != 0 && _painted.All(pair => pair.Key.ShowsFigures(pair.Value));
        internal bool Covers(IReadOnlyCollection<TotalsRow> mounted) => _painted.Count == mounted.Count &&
            mounted.All(row => _painted.TryGetValue(row,out var figures) && row.ShowsFigures(figures));

        internal void Paint(TotalsRow row, TotalsRow next)
        {
            _painted[row] = next; // publish ownership before reentrant WPF notifications
            row.SetPendingFigures(next);
        }

        internal void Clear()
        {
            var owned = _painted.ToArray();
            _painted.Clear();
            foreach (var (row, next) in owned) row.ClearPendingFigures(next);
        }
    }

    private sealed record TotalsBatchCell(TotalsRow Row, string Column, decimal? Input)
    {
        // Only the optional tile forecast reads this; conversion can overflow for an extreme SQL FLOAT.
        internal decimal? NativeDisplay => Input is decimal n ? GmcSmeta.Core.Money.FromDouble((double)n) : null;
        internal string InputDisplay => Input is decimal n ? GmcSmeta.Core.Money.Format(n) : "—";
        internal PendingCellOutcome? Outcome { get; set; }
    }

    private TotalsPendingDisplay? _totalsPendingDisplay;

    // Presentation only; never use this to admit another writer, unlock Undo or claim a commit.
    private bool QuietTotalsPreview => !_serverConflict && _saveError is null && _scopedUnresolved is null &&
        !_totalsBindingIncomplete && (_totalsPendingDisplay is
            { Outcome: null or PendingCellOutcome.Confirmed, ExactFiguresCurrent: { } current } && current() ||
            _scopedCellBurst is {} burst && WarmTotalsInput(burst) is not null);

    private bool CanRetainTotalsDisplay(TotalsPendingDisplay pending) =>
        pending is { Writer: { TotalsBasis: { } read } burst, Batch: { } batch } && !_detached &&
        !_serverConflict && _scopedUnresolved is null && _saveError is null &&
        ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,_estimate) &&
        ReferenceEquals(burst.Cursor,_scopedCursor) && burst.Nonce == _scopedReadNonce && burst.Connection == _sqlConnectionString &&
        ReferenceEquals(read,_totalsPublishedRead) && read.Totals.SameTotals(_totalsShownData) &&
        (batch.Count == burst.Accepted.Count || ReferenceEquals(read,burst.MixedArticleRead) &&
            IsMixedArticleBatch(burst,batch)) && batch.All(c => c.Outcome is null or PendingCellOutcome.Confirmed);

    private bool OwnsMixedArticlePublication(ScopedCellBurst burst, SqlServerCostTotals.OwnedTotals read) =>
        ReferenceEquals(read,burst.TotalsBasis) && ReferenceEquals(read,_totalsPublishedRead) &&
        ReferenceEquals(read.Cursor,_totalsPublishedCursor) && ReferenceEquals(read.Original,_scopedTotalsGridOriginal) &&
        ReferenceEquals(read.Totals,_costTotalsData) && read.Totals.SameTotals(_totalsShownData) && !read.HistoryLost &&
        read.Cursor.Version==burst.Cursor.Version && read.Cursor.IsCompletedContinuationOf(burst.Cursor) &&
        _totalsFeedObserved is {} seen && seen.Version==read.Cursor.Version && seen.IsCompletedContinuationOf(read.Cursor) &&
        ReferenceEquals(burst.Cursor,_totalsFeedOwner) && _totalsRevision==_serverRevision &&
        _scopedFeedKinds is {} kinds && read.EnabledKinds.SetEquals(kinds) && read.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
        (burst.FooterMixed is {} footer ? OwnsFooterMixedPublication(burst,read,footer) :
        _totalsPendingDisplay is {Batch:{} batch} pending && ReferenceEquals(pending.Writer,burst) &&
        IsMixedArticleBatch(burst,batch) &&
        (pending.ExactFiguresCurrent?.Invoke()==true || pending.HiddenArticleFrameCurrent?.Invoke()==true) &&
        read.Original is {Locked.Value:false,StageGroup:false,LegalOwner:null} original && original.ObjectId==_objectId &&
        batch.Zip(burst.Accepted.Where(a=>a.Command.Adapter is SqlTotalsArticleCommand),(cell,entry)=>OwnsMixedArticleCell(burst,original,cell,entry))
            .All(owns=>owns));

    // The pending rows must be exactly the actual typed FIFO articles, in
    // order even when the sole literal root was entered between the headers.
    private static bool IsMixedArticleBatch(ScopedCellBurst burst,IReadOnlyList<TotalsBatchCell> batch)
    {
        var roots=burst.Accepted.Count(a=>a.Command.Adapter is SqlPurchasePriceKeyCommand);
        return burst.Accepted.Count(a=>a.Command.Adapter is SqlTotalsArticleCommand)==batch.Count &&
            burst.Accepted.Count==roots+batch.Count &&
            (roots==0 ? batch.Count is >=1 and <=SqlTotalsArticlePolicy.MaxMixedArticles :
                SqlTotalsArticlePolicy.FitsMixedRootSeries(roots,batch.Count) && burst.MixedArticleRead is not null &&
                (roots==1 || burst.ArticleAfterRoot?.Count==roots || burst.ArticlePrefix?.PriorRoot is not null)) &&
            batch.All(c=>(c.Outcome is null or PendingCellOutcome.Confirmed) &&
                SqlTotalsArticlePolicy.TryFindMixedRootArticle(TotalsField(c.Row.Key,c.Column),out var kind) &&
                (batch.Count==1 || kind!=SqlTotalsArticle.SmrPercent)) &&
            batch.Select(c=>TotalsField(c.Row.Key,c.Column)).Distinct().Count()==batch.Count;
    }

    private static bool OwnsMixedArticleCell(ScopedCellBurst burst,SqlTotalsArticleOriginal original,TotalsBatchCell cell,ScopedCellInput entry) =>
        entry.Command is {Adapter:SqlTotalsArticleCommand article} cmd &&
        ReferenceEquals(article.Intent,cmd.Intent) && cmd.Intent.Changes is [var c] &&
        SqlTotalsArticlePolicy.TryFindMixedRootArticle(c.Target.Field,out var kind) && article.IsIndependentArticle(c.Target.Field) &&
        AcceptedMoneyImage.MatchesMixedMode(burst.Document,original,kind) &&
        SqlTotalsArticlePolicy.IsMixedRootPostimage(kind,c.Desired) && !c.Expected.Equals(c.Desired) &&
        TotalsField(cell.Row.Key,cell.Column)==c.Target.Field &&
        original.Target(kind)==c.Target && original.Value(kind).Equals(c.Expected) &&
        // Compare the actual native input (including NULL), not the indistinguishable display of zero.
        SqlTotalsArticlePolicy.Prepare(cell.Input).Equals(c.Desired) &&
        (cell.Column=="cost" ? cell.Row.CostDisplay : cell.Row.SellDisplay)==cell.InputDisplay;

    private void ClearTotalsPendingDisplay(TotalsPendingDisplay? pending)
    {
        if (!ReferenceEquals(_totalsPendingDisplay, pending)) return;
        _totalsPendingDisplay = null;
        if (pending?.Batch is { } batch)
        {
            foreach (var item in batch)
                if (_totalsPendingDisplay is null) item.Row.SetPendingDisplay(null, "");
        }
        else pending?.Row.SetPendingDisplay(null, "");
        pending?.ClearFigures?.Invoke();
        pending?.RestoreTiles?.Invoke();
    }

    private async Task<bool> ShowTotalsPendingAsync(TotalsTransportInput transport, string column, decimal? value,
        Func<Func<bool>, Action<PendingCellOutcome>, Task> save)
    {
        if (!transport.Current() || _totalsPendingDisplay is not null) return false;
        var pending = new TotalsPendingDisplay(transport.Row);
        _totalsPendingDisplay = pending;
        var display = value is decimal amount ? GmcSmeta.Core.Money.Format(amount) : "—";
        bool IsOwned() => ReferenceEquals(_totalsPendingDisplay, pending);
        void Complete(PendingCellOutcome outcome)
        {
            if (!IsOwned()) return;
            pending.Outcome = outcome;
            if (outcome == PendingCellOutcome.Rejected) ClearTotalsPendingDisplay(pending);
            else if (outcome == PendingCellOutcome.Uncertain)
            {
                transport.Row.SetPendingDisplay(column, display + " ?");
                if (IsOwned()) pending.ClearFigures?.Invoke();
                if (IsOwned()) pending.RestoreTiles?.Invoke();
            }
        }
        try
        {
            // Value-only overlay. No calculation, native original or editors
            // use it. Binding callbacks can retire the visit before dispatch.
            transport.Row.SetPendingDisplay(column, display);
            if (!IsOwned() || !transport.Current()) return false;
            PreviewDirectTotalsTiles(transport, column, value, pending, IsOwned);
            if (!IsOwned() || !transport.Current()) return false;
            await save(IsOwned, Complete);
            return true;
        }
        finally
        {
            // Only a terminal callback or a fresh Totals publication may
            // replace this token. Never clear a newer visit's preview.
            if (pending.Outcome is null) ClearTotalsPendingDisplay(pending);
        }
    }

    // Extended repeats borrow only the retained native header of THIS
    // actual mounted article FIFO. The ordinary repeat route remains intact
    // when the complete raw client witness was not available at opening.
    private SqlServerCostTotals.OwnedTotals? ExactTotalsArticleHeader(SqlTotalsArticleOriginal original) =>
        _scopedCellBurst is {TotalsBasis:{} read, MixedArticleRead:null} burst &&
        OrdinaryEstimateMoneyOwner && _estimate is {} parent && original.SmrMode.MatchesNative(parent.SmrMode) &&
        original.LegalOwner?.CompanyId==_doc.CompanyId && ReferenceEquals(burst.Document,parent) &&
        ReferenceEquals(read,_totalsPublishedRead) && ReferenceEquals(original,read.Original) &&
        ReferenceEquals(read.Cursor,_totalsPublishedCursor) && ReferenceEquals(read.Totals,_costTotalsData) &&
        ReferenceEquals(burst.Cursor,_scopedCursor) && ReferenceEquals(burst.Cursor,_totalsFeedOwner) &&
        read.Cursor.Version==burst.Cursor.Version && read.Cursor.IsCompletedContinuationOf(burst.Cursor) &&
        _totalsFeedObserved?.Version==burst.Cursor.Version && _totalsFeedObserved.IsCompletedContinuationOf(burst.Cursor) &&
        (_scopedFeedCursor??burst.Cursor).Version==burst.Cursor.Version && (_scopedFeedCursor??burst.Cursor).IsCompletedContinuationOf(burst.Cursor) &&
        _totalsFeedKinds is {} kinds && read.EnabledKinds.SetEquals(kinds) && _totalsRevision==_serverRevision &&
        read.Document==parent.Totals && read.HasOwnHeaderBasis(burst.Nonce) &&
        _totalsPendingDisplay is {} pending && CanRetainTotalsDisplay(pending) ? read : null;

    // Company articles are legal-owner articles, not generic independent
    // cells. Only the same mounted Totals frame and its complete direct ACK
    // ledger may relinquish their in-flight parent read.
    private bool ExactOwnCompanyTotalsArticlePrefix(ScopedCellBurst burst) =>
        _visibleEstimateMode=="totals" && ReferenceEquals(burst,_scopedCellBurst) &&
        _scopedTotalsGridOriginal is {} original && SqlTotalsArticleCommand.CompanyClientReadback(original) &&
        ExactTotalsArticleHeader(original) is not null &&
        _totalsPendingDisplay is {} pending && ReferenceEquals(pending.Writer,burst) &&
        OwnExpenseReadback(pending) is {} own && ReferenceEquals(own.Before,original) &&
        CollectCellReadback() is {Expense:{} expense,ParentFifo:{} fifo} &&
        ReferenceEquals(own,expense) && fifo.Length==burst.Accepted.Count &&
        burst.Accepted.All(a=>OwnCellReceipt(burst,a));

    // Further distinct articles may follow while the first resumed write is
    // pending. The cancelled reader's complete ACK prefix must still belong
    // to the current native ledger; later pending cells are not readback proof.
    private bool OwnCompanyTotalsContinuationPrefix(ScopedCellBurst burst,InputReadback lease,SqlTotalsArticleOriginal original)
    {
        if (lease.Count==burst.Accepted.Count) return ExactOwnCompanyTotalsArticlePrefix(burst);
        if (lease.Count<1 || lease.Count>burst.Accepted.Count || ExactTotalsArticleHeader(original) is not {} read ||
            burst.TotalsEvidence is not {} own || !ReferenceEquals(own.Before,original) ||
            !ReferenceEquals(own.Published,read.Cursor) || !ReferenceEquals(own.Data,read.Totals) ||
            !ReferenceEquals(own.DerivedBasis,read.HeaderBasis) ||
            own.Session!=_scopedSession || own.Command.FixtureNonce!=burst.Nonce ||
            own.ReceiptCount<lease.Count || own.ReceiptCount>burst.Accepted.Count) return false;
        var confirmed=burst.Accepted.Take(own.ReceiptCount).ToArray();
        return confirmed.All(a=>OwnCellReceipt(burst,a)) &&
            own.CanRetainParent(burst.Document,burst.Cursor,burst.Nonce,
                confirmed.Select(a=>(a.Command.Adapter,a.ConfirmedReceipt!)).ToArray());
    }

    // The resumed editor can submit only a distinct exact native article.
    // Its actual prepared write must remain disjoint; no owner or field is rebased.
    private bool CanAppendOwnCompanyTotalsArticle(ScopedCellBurst burst,SqlWritePreparedCommand next) =>
        burst.SupersededOwnRead is {} lease && lease.Mode=="totals" && InputVisitCurrent(lease) &&
        _scopedTotalsGridOriginal is {} original && SqlTotalsArticleCommand.CompanyClientReadback(original) &&
        OwnCompanyTotalsContinuationPrefix(burst,lease,original) && next.Adapter is SqlTotalsArticleCommand article &&
        ReferenceEquals(article.Intent,next.Intent) && !article.RequiresParentSeriesProof &&
        next.Intent.Changes is [var change] && article.CanReadOwnArticle(change.Target.Field) &&
        article.MatchesOwnReadbackOwner(original) && SqlTotalsArticlePolicy.TryFind(change.Target.Field,out var kind) &&
        change.Target==original.Target(kind) && change.Expected.Equals(original.Value(kind)) &&
        burst.Accepted.All(a=>a.Field!=change.Target.Field && a.Command.Intent.OperationId!=next.Intent.OperationId &&
            PendingOrConfirmedPrice(a) && a.Command.Adapter is SqlTotalsArticleCommand prior &&
            ReferenceEquals(prior.Intent,a.Command.Intent) && !prior.RequiresParentSeriesProof &&
            prior.CanReadOwnArticle(a.Field) && prior.MatchesOwnReadbackOwner(original) &&
            !a.Command.DomainScope.ConflictsWith(next.DomainScope));

    // Repeat from the last input TO THIS CELL. Retain all intervening FIFO receipts;
    // only the previous input text is used to seed the next editor.
    private ScopedCellInput? PendingArticlePredecessor(TotalsRow row, string column)
    {
        if (PlainTotalsArticle(row,column) is not { } article || SqlTotalsArticlePolicy.RepeatLink(article) is null ||
            _scopedTotalsGridOriginal is not { } original ||
            _scopedCellBurst?.Accepted is not { Count: > 0 } inputs ||
            _totalsPendingDisplay is not { Batch:{ } visible } pending || visible.Count != inputs.Count ||
            !visible.All(i => ReferenceEquals(i.Row,row) && i.Column == column) &&
                (!CanRetainTotalsDisplay(pending) || !visible.Zip(inputs).All(p => p.Second.Id == original.ContractId &&
                    p.Second.Command.Adapter is SqlTotalsArticleCommand && p.Second.Field == TotalsField(p.First.Row.Key,p.First.Column))) ||
            (inputs.Count > 1 || article != SqlTotalsArticle.PnrAmount) && (!OrdinaryEstimateMoneyOwner || !SqlTotalsArticlePolicy.DirectFifoMode(_estimate?.SmrMode) ||
                !original.SmrMode.MatchesNative(_estimate!.SmrMode) || _doc.CompanyId is not null) && ExactTotalsArticleHeader(original) is null) return null;
        var index = inputs.FindLastIndex(i => i.Field == SqlTotalsArticlePolicy.Column(article));
        if (index < 0 || !ReferenceEquals(visible[index].Row,row) || visible[index].Column != column) return null;
        var last = inputs[index];
        return last.Command.Adapter is SqlTotalsArticleCommand command &&
            command.CanPrecedeArticle(article,original,_scopedSession,publication:ExactTotalsArticleHeader(original)) &&
            (!last.Completion.IsCompleted || last.Completion.IsCompletedSuccessfully &&
                command.DirectResult(last.Completion.Result,_scopedSession) is not null)
                ? last : null;
    }

    private bool TotalsArticleBurstField(TotalsRow row, string column,TotalsArticleProof? proof=null) => (column is "cost" or "sell") &&
        _doc is { Kind: "kp", IsStage: false } && !_inlineStagesOn &&
        _estimate is { Locked: false, MoneyFromStages: false } && _scopedTotalsGridOriginal is
            { StageGroup: false, Locked.Value: false } original &&
        PlainTotalsArticle(row, column) is { } article && ScopedArticleAvailable(original, article) &&
        OpeningArticleMatches(_costTotalsData,row,column,original,article,proof) &&
        _totalsFeedKinds?.Contains(SqlTotalsArticleCommand.FixtureKind) == true &&
        (_scopedCellBurst?.Accepted.Any(i => i.Field == TotalsField(row.Key, column)) != true || PendingArticlePredecessor(row,column) is not null);

    // The exact warm root run remains pending while the actual, distinct
    // direct article rows own their displayed values. Add another article
    // only within the same bounded series and native cut.
    private WarmTotalsRoot? PendingMixedArticleContinuation(ScopedCellBurst burst) =>
        burst is {Running:true,ArticleAfterRoot:{} root,FooterMixed:null} &&
        burst.Accepted.Count>root.Count+root.Image.MixedArticleCount &&
        SqlTotalsArticlePolicy.FitsMixedRootSeries(root.Count,burst.Accepted.Count-root.Count+1) &&
        root.Roots.Select(r=>r.Input).SequenceEqual(burst.Accepted.Where(a=>a.Command.Adapter is SqlPurchasePriceKeyCommand)) &&
        !burst.Accepted[0].Completion.IsCompleted && burst.Accepted.All(PendingOrConfirmedPrice) &&
        root.Basis() && ScopedCellBurstCurrent(burst,"totals") && OwnsMixedArticlePublication(burst,root.Read)
            ? root : null;

    private bool TotalsArticleBurstOpen => _scopedCellBurst is { } burst &&
        (WarmTotalsInput(burst) is not null || PendingMixedArticleContinuation(burst) is not null || _totalsPendingDisplay?.Batch is not null && burst.MixedArticleRead is null &&
        (burst.Running || _saveAwaitingReadback) && burst.Accepted.Count < SqlWriteQueueMode.MaxPendingCommands &&
        ScopedCellBurstCurrent(burst, "totals"));

    private bool TrySubmitTotalsArticle(TotalsTransportInput transport, string column, string field, decimal? value, string input,TotalsArticleProof? proof,
        Action onAccepted)
    {
        if (!transport.Direct || !TotalsArticleBurstField(transport.Row, column,proof) ||
            !ReferenceEquals(transport, _totalsTransportInput) || !transport.Current() ||
            _scopedReadNonce is not { } nonce || _scopedCursor is not { IsPartial: false } cursor ||
            _estimate is not { } document || TotalsGrid is not { } grid ||
            (_scopedCellBurst is null ? !ScopedEstimateReady(document) : !TotalsArticleBurstOpen)) return false;
        var previous = PendingArticlePredecessor(transport.Row,column);
        var command = PrepareFifoArticle(nonce,transport.Original,transport.Article,field,value,previous);
        // The exact native preimage is already owned, including a repeat's
        // previous value. Equal first inputs need no new SQL receipt either.
        if (command.Intent.Changes is [var change] && change.Expected.Equals(change.Desired))
        { onAccepted(); return true; }
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        if (!command.CanQueueArticle(field) || !ScopedQueueIntentCurrent(prepared, _sqlConnectionString, nonce, cursor.ProtocolEpoch))
            return false;
        // Capture the exact native pre-edit publication, not the visual overlay. The document
        // still needs every own receipt if its Totals grid is hidden before SQL acknowledges.
        var basis = _totalsPublishedRead is { } read && ReferenceEquals(read.Cursor,_totalsPublishedCursor) &&
            ReferenceEquals(read.Original,transport.Original) && ReferenceEquals(read.Totals,_costTotalsData) &&
            _totalsFeedKinds is { } kinds && read.EnabledKinds.SetEquals(kinds) ? read : null;
        // New company article peers require the same exact native client
        // header as their own receipt reader; otherwise keep the old single
        // write/readback route. Existing PNR/transport admission is unchanged.
        if (transport.Original.LegalOwner is not null &&
            transport.Article is not (SqlTotalsArticle.PnrAmount or SqlTotalsArticle.TransportAmount) &&
            (!SqlTotalsArticleCommand.CompanyClientReadback(transport.Original) ||
             basis is null || !basis.HasOwnHeaderBasis(nonce) || basis.Document!=document.Totals ||
             !basis.Cursor.IsSameCompletedCheckpoint(cursor) ||
             _totalsFeedObserved?.IsSameCompletedCheckpoint(cursor)!=true ||
             !(_scopedFeedCursor??cursor).IsSameCompletedCheckpoint(cursor))) return false;
        var burst = _scopedCellBurst ?? new ScopedCellBurst(document, cursor, nonce, _sqlConnectionString, null)
            { CostTabOwner = transport.OwnerCurrent, CostTabReadOwner = transport.ReadOwnerCurrent, ParentTotalsCells = _scopedCells, TotalsBasis = basis };
        var firstRoot=WarmTotalsInput(burst);
        var root=firstRoot ?? PendingMixedArticleContinuation(burst);
        if(root is null && burst.Accepted.Any(a=>a.Command.Adapter is not SqlTotalsArticleCommand)) return false;
        AcceptedMoneyImage? combined=null;
        if(root is not null)
        {
            var headers=burst.Accepted.Where(a=>a.Command.Adapter is SqlTotalsArticleCommand).Select(a=>a.Command).ToArray();
            var following=headers.Skip(root.Image.MixedArticleCount).Append(prepared).ToArray();
            if (!root.Image.OwnsMixedHeaderPrefix(headers) || !SqlTotalsArticlePolicy.TryFindMixedRootArticle(field,out var directKind) || transport.Article!=directKind ||
                !ReferenceEquals(root.Read,basis) || !root.Basis() ||
                !root.Paint.MatchesShownArticle(transport.Row.Key,column,transport.Original.Value(directKind)) ||
                burst.Accepted.Any(a=>a.Field==field) || previous is not null ||
                firstRoot is null && !ScopedInputLaneAllows(burst,prepared) ||
                (root.Image.HasArticles ? root.Image.WithFollowingMixedArticles(transport.Original,following) :
                    root.Image.WithMixedArticles(transport.Original,following)) is not {} image) return false;
            combined=image;
        }
        else if (!ReferenceEquals(burst.TotalsBasis,basis)) burst.TotalsBasis = null;
        // A repeat uses its prepared predecessor's native postimage, not the
        // opening article. Reuse only this mounted FIFO's completed paint.
        var priorFigures=firstRoot is null &&
            _totalsPendingDisplay is {Batch:{} batch,PreparedFigures:{} prior,ExactFiguresCurrent:{} exact} pending &&
            ReferenceEquals(pending.Writer,burst) && pending.Visit==_totalsFeedVisit && prior.Visit==_totalsFeedVisit && prior.Count==batch.Count &&
            exact() && CanRetainTotalsDisplay(pending) &&
            (root is null ? burst.MixedArticleRead is null && batch.Count==burst.Accepted.Count : IsMixedArticleBatch(burst,batch)) &&
            prior.Paint.MatchesShownArticle(transport.Row.Key,column,prepared.Intent.Changes[0].Expected)
                ? ((int Count,CostTotalsData Paint)?)(prior.Count,prior.Paint) : null;
        var connection = _sqlConnectionString; var session = _scopedSession;
        var source = grid.ItemsSource; var visit = _totalsFeedVisit; var load = _totalsLoadVersion;
        return EnqueueScopedBurstInput(burst, transport.Original.ContractId, field, input, "Итоги", prepared,
            () => BeginTotalsArticlePreview(transport, column, value, burst,root,combined,priorFigures,proof),
            CaptureCostGridIdleRow(grid, transport.Row, () => !_detached && IsLoaded && _visibleEstimateMode == "totals" &&
                grid.IsVisible && ReferenceEquals(grid, TotalsGrid) && _sqlConnectionString == connection &&
                _scopedReadNonce == nonce && _scopedSession == session && visit == _totalsFeedVisit && load == _totalsLoadVersion &&
                ReferenceEquals(_estimate, document) && ReferenceEquals(_scopedCursor, cursor) && ReferenceEquals(grid.ItemsSource, source)),
            totalsHandoff:firstRoot is null ? null : (firstRoot,transport.OwnerCurrent,transport.ReadOwnerCurrent), onAccepted: onAccepted);
    }

    private SqlTotalsArticleCommand PrepareFifoArticle(string nonce, SqlTotalsArticleOriginal original,
        SqlTotalsArticle article, string field, decimal? value, ScopedCellInput? previous) =>
        previous?.Command.Adapter is SqlTotalsArticleCommand first
            ? SqlTotalsArticleCommand.FollowingArticle(nonce,original,article,first,previous.Completion,Guid.NewGuid(),_scopedSession,value,
                mixedPrefix: _scopedCellBurst!.Accepted.Any(i => i.Field != field),
                intervening: _scopedCellBurst.Accepted.SkipWhile(i => !ReferenceEquals(i,previous)).Skip(1)
                    .Select(i => new SqlTotalsArticleCommand.FifoInput((SqlTotalsArticleCommand)i.Command.Adapter,i.Completion)).ToArray(),
                publication:ExactTotalsArticleHeader(original))
            : SqlTotalsArticleCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), _scopedSession,
                new Dictionary<SqlTotalsArticle, decimal?> { [article] = value });

    private Action<PendingCellOutcome> BeginTotalsArticlePreview(TotalsTransportInput transport, string column, decimal? amount,
        ScopedCellBurst burst,WarmTotalsRoot? root=null,AcceptedMoneyImage? combined=null,
        (int Count,CostTotalsData Paint)? priorFigures=null,TotalsArticleProof? proof=null)
    {
        var pending = _totalsPendingDisplay ??= new(transport.Row) { Batch = [], Writer = burst, Visit = _totalsFeedVisit };
        var batch = pending.Batch!;
        var item = new TotalsBatchCell(transport.Row, column, amount);
        batch.Add(item);
        pending.Outcome = null;
        bool Owned() => ReferenceEquals(pending, _totalsPendingDisplay);
        var display = item.InputDisplay;
        transport.Row.SetPendingDisplay(column, display);
        if (Owned() && transport.OwnerCurrent()) PreviewDirectTotalsTiles(transport, column, amount, pending, Owned,
            priorFigures?.Paint ?? root?.Paint,priorFigures?.Count ?? root?.Image.MixedArticleCount ?? 0,
            root is not null,priorFigures is not null,proof);
        if (root is not null && combined is not null && _acceptedCellTab is { } tab && ReferenceEquals(tab.Burst,burst) &&
            Owned() && root.Basis() && OwnsMixedArticlePublication(burst,root.Read))
        {
            tab.Image=combined.Document;
            tab.Delta=Task.FromResult<AcceptedMoneyImage?>(combined);
            tab.ImageCurrent=()=>root.Basis() && OwnsMixedArticlePublication(burst,root.Read);
        }
        return outcome =>
        {
            if (!Owned()) return;
            item.Outcome = outcome;
            pending.Outcome = batch.All(c => c.Outcome.HasValue) ? outcome : null;
            if (outcome == PendingCellOutcome.Confirmed) return;
            // The token still owns this actual row after a guarded sibling
            // switch. A hidden failure must not resurrect its accepted label on return.
            item.Row.SetPendingDisplay(column, outcome == PendingCellOutcome.Uncertain ? display + " ?" : null);
            // On refusal/unknown show only the confirmed totals until publication.
            pending.ExactFiguresCurrent = pending.HiddenArticleFrameCurrent = null;
            pending.PreparedFigures = null;
            if (Owned()) pending.ClearFigures?.Invoke();
            if (Owned()) pending.RestoreTiles?.Invoke();
        };
    }

    // Only the edited document is on this grid. Group writers change its selected
    // scalar as entered; shares and parent reconciliation belong to OTHER document IDs.
    // Never project those from this table, or change which writer/Undo is used.
    private CostTotalsData? ExactCompanyTotalsHeaderPreview(TotalsTransportInput transport,TotalsPendingDisplay pending,
        CostTotalsData preview)
    {
        if (pending is not {Writer:{TotalsBasis:{} read} writer,Batch:{} batch} ||
            !ReferenceEquals(read.Original,transport.Original) || !read.HasOwnHeaderBasis(transport.Nonce) ||
            writer.Accepted.Count!=batch.Count || !CanRetainTotalsDisplay(pending)) return null;
        try
        {
            var projected=transport.Original;
            foreach(var input in writer.Accepted)
            {
                if (!PendingOrConfirmedPrice(input) || input.Command.Adapter is not SqlTotalsArticleCommand article ||
                    !ReferenceEquals(article.Intent,input.Command.Intent) || !article.CanReadOwnArticle(input.Field) ||
                    !article.MatchesOwnReadbackOwner(transport.Original)) return null;
                projected=projected.ProjectExpected(input.Command.Intent);
            }
            if (read.HeaderBasis!.ProjectOwnHeader(projected)?.Document is not {} document) return null;
            return preview.WithClientLines(k=>k switch
            {
                "pnr" => document.Pnr, "trans" => document.Transport, "smr" => document.Smr, _=> null
            }) with { Vat=SqlServerCostTotals.DisplayVat(document,preview.VatTop),Total=document.Total };
        }
        catch(Exception ex) when(ex is OverflowException or InvalidOperationException or ArgumentException) { return null; }
    }

    private void PreviewDirectTotalsTiles(TotalsTransportInput transport, string column, decimal? amount,
        TotalsPendingDisplay pending, Func<bool> isOwned,CostTotalsData? prefix=null,int alreadyPainted=0,
        bool includesRoot=false,bool priorExactFrame=false,TotalsArticleProof? proof=null)
    {
        pending.ExactFiguresCurrent = pending.HiddenArticleFrameCurrent = null;
        pending.PreparedFigures=null;
        if (_costTotalsData is not { } data ||
            _totalsShownData is not { } shown || !shown.SameTotals(data) || TotalsView is not { } view) return;
        var source = view.TotalsGrid.ItemsSource;
        var contract = _contractId;
        bool SameDisplay() => ReferenceEquals(TotalsView, view) &&
            ReferenceEquals(view.TotalsGrid.ItemsSource, source) && _contractId == contract &&
            ReferenceEquals(_totalsShownData, shown);
        bool CurrentDisplay() => isOwned() && SameDisplay() && transport.OwnerCurrent();
        try
        {
            if (!transport.Direct && (transport.Original.LegalOwner is null ||
                PlainTotalsArticle(transport.Row.Key, column) != transport.Article ||
                !data.MatchesShownArticle(transport.Row.Key, column, transport.Original.Value(transport.Article)))) return;
            // If a newly admitted company article fell back to the single
            // protected writer, retain its entered label only. Its complete
            // dependent amounts need the exact native header or SQL readback.
            if (transport.Original.LegalOwner is not null &&
                transport.Article is not (SqlTotalsArticle.PnrAmount or SqlTotalsArticle.TransportAmount) &&
                pending.Writer?.TotalsBasis?.HasOwnHeaderBasis(transport.Nonce)!=true) return;
            // Round-trip the native SQL FLOAT using the same conversion as the reader.
            var value = amount is decimal input ? GmcSmeta.Core.Money.FromDouble((double)input) : (decimal?)null;
            var preview = prefix ?? data;
            bool exactCompany=transport.Direct && SqlTotalsArticleCommand.CompanyClientReadback(transport.Original) &&
                pending.Writer?.TotalsBasis?.HasOwnHeaderBasis(transport.Nonce)==true;
            if (pending.Batch is { } batch)
                for (var i = alreadyPainted; i < batch.Count; i++)
                {
                    var item = batch[i];
                    if (i + 1 < batch.Count && ReferenceEquals(batch[i+1].Row, item.Row) && batch[i+1].Column == item.Column) continue;
                    if (exactCompany && item.Column=="sell") continue;
                    preview = preview.PreviewLine(item.Row.Key, item.Column, item.NativeDisplay);
                }
            else preview = data.PreviewLine(transport.Row.Key, column, value);
            if (exactCompany)
            {
                if (ExactCompanyTotalsHeaderPreview(transport,pending,preview) is not {} exact)
                {
                    if (isOwned()) pending.ClearFigures?.Invoke();
                    if (isOwned()) pending.RestoreTiles?.Invoke();
                    return;
                }
                preview=exact;
            }
            var (cost, sell) = preview.ArticleSubtotals();
            // The input path needs only the new amounts. Defer rollback work and
            // never calculate or repaint the retired source after a rebind.
            pending.RestoreTiles = () =>
            {
                bool RestoreCurrent() => (_totalsPendingDisplay is null || isOwned()) && SameDisplay();
                if (!RestoreCurrent()) return;
                var (oldCost, oldSell) = RestoreTileSubtotals(data, transport, column, proof);
                RenderTotalsTiles(data, view, oldCost, oldSell, RestoreCurrent);
            };
            var rowsReady = false;
            if (source is ObservableCollection<TotalsRow> rows && rows.Contains(transport.Row))
            {
                // Reuse a completed ordinary prefix. For a mixed root, every
                // mounted row must still own the exact installed full frame:
                // the root can change even an article outside the pending list.
                // A missing/displaced overlay or first handoff keeps the full build.
                bool exactPrefix = pending.Batch is { } prefixCells && alreadyPainted > 0 &&
                    alreadyPainted == prefixCells.Count - 1 &&
                    (includesRoot ? priorExactFrame && pending.Figures.Covers(rows) : pending.Figures.StillInstalled);
                HashSet<TotalsRow>? touched = includesRoot && !exactPrefix ? null : [transport.Row];
                if (touched is not null && pending.Batch is { } cells && !exactPrefix)
                    foreach (var cell in cells) touched.Add(cell.Row);
                var projected = BuildTotalsRows(preview, cost, sell, rows, touched);
                if (rows.Select(r => r.Key).SequenceEqual(projected.Select(r => r.Key)))
                {
                    var changed = rows.Zip(projected).Where(pair => !ReferenceEquals(pair.First,pair.Second)).ToArray();
                    pending.ClearFigures = pending.Figures.Clear;
                    foreach (var (row, next) in changed)
                    {
                        if (!CurrentDisplay()) return;
                        pending.Figures.Paint(row, next);
                    }
                    rowsReady = true;
                }
            }
            if (RenderTotalsTiles(preview, view, cost, sell, CurrentDisplay) && rowsReady &&
                transport.Direct && OrdinaryEstimateMoneyOwner && _doc.CompanyId is null &&
                OpeningArticleMatches(data,transport.Row,column,transport.Original,transport.Article,proof))
            {
                var visit = _totalsFeedVisit; var owner = _scopedCursor; var nonce = _scopedReadNonce;
                bool SameFrame() => isOwned() && SameDisplay() && ReferenceEquals(owner,_scopedCursor) && nonce==_scopedReadNonce && !_detached;
                pending.ExactFiguresCurrent = () => SameFrame() && (pending.Writer is null ? visit : pending.Visit) == _totalsFeedVisit;
                if (pending.Batch is {} series && pending.Writer is {} writer)
                {
                    pending.PreparedFigures=(visit,series.Count,preview);
                    if (IsMixedArticleBatch(writer,series))
                        pending.HiddenArticleFrameCurrent = () => SameFrame() && !TotalsPanel.IsVisible && _visibleEstimateMode=="estimate" &&
                            pending.Visit+1==_totalsFeedVisit && ReferenceEquals(writer,_scopedCellBurst);
                }
            }
        }
        catch (OverflowException)
        {
            // Keep entered labels and receipt callbacks, not a stale partial forecast.
            if (isOwned()) pending.ClearFigures?.Invoke();
            if (isOwned()) pending.RestoreTiles?.Invoke();
        }
    }

    private SqlTotalsArticle? PlainTotalsArticle(string key, string column) => (key, column) switch
    {
        ("trans", "sell") => SqlTotalsArticle.TransportAmount,
        ("pnr", "sell") => SqlTotalsArticle.PnrAmount,
        ("smr", "sell") when _scopedTotalsGridOriginal?.SmrMode.Value is "sum" => SqlTotalsArticle.SmrAmount,
        ("pnr", "cost") => SqlTotalsArticle.PnrCost,
        ("trans", "cost") => SqlTotalsArticle.TransportCost,
        ("consumables", "cost") => SqlTotalsArticle.ConsumablesCost,
        ("other", "cost") => SqlTotalsArticle.OtherCost,
        ("reserve", "cost") => SqlTotalsArticle.ReserveCost,
        _ => null
    };

    private static (string Key, string Column)? PlainTotalsCell(string field) => field switch
    {
        "transport_amount" => ("trans", "sell"),
        "pnr_amount" => ("pnr", "sell"),
        "smr_amount" => ("smr", "sell"),
        "pnr_cost" => ("pnr", "cost"),
        "transport_cost" => ("trans", "cost"),
        "consumables_cost" => ("consumables", "cost"),
        "other_cost" => ("other", "cost"),
        "reserve_cost" => ("reserve", "cost"),
        _ => null
    };

    private SqlTotalsArticle? PlainTotalsArticle(TotalsRow row, string column) =>
        _scopedReadNonce is not null && _doc is { Kind: "kp", IsStage: false } &&
        _scopedTotalsGridOriginal is { StageGroup: false } owner && PlainTotalsArticle(row.Key,column) is { } article &&
        (owner.LegalOwner is null || SqlTotalsArticleCommand.CompanyArticle(owner,article)) ? article : null;

    private TotalsTransportInput? CaptureTotalsTransportInput(DataGrid grid, TotalsRow row, DataGridColumn column)
    {
        if (_scopedReadNonce is null || _scopedTotalsGridOriginal is not { } original ||
            !SqlTotalsArticlePolicy.TryFind(TotalsField(row.Key, column.SortMemberPath), out var article) ||
            !ScopedArticleAvailable(original, article) ||
            !ReferenceEquals(row, grid.CurrentCell.Item) || !ReferenceEquals(column, grid.CurrentCell.Column) ||
            VisualAncestor<DataGridCell>(column.GetCellContent(row)) is not { } cell) return null;
        var parentMoney = original.CanUseParentMoneyArticle(article);
        var groupMoney = parentMoney || original.CanUseStageMoneyArticle(article);
        bool KindCurrent() => groupMoney
            ? _totalsFeedKinds?.Contains(SqlStageTargetCommand.FixtureKind) == true &&
                (!parentMoney || _totalsFeedKinds?.Contains(SqlTotalsArticleCommand.FixtureKind) == true)
            : _totalsFeedKinds?.Contains(SqlTotalsArticleCommand.FixtureKind) == true;
        if (!KindCurrent()) return null;
        var source = grid.ItemsSource;
        var document = _estimate;
        var cursor = _scopedCursor;
        var nonce = _scopedReadNonce;
        var session = _scopedSession;
        var visit = _totalsFeedVisit;
        var load = _totalsLoadVersion;
        // Submit sets its own pending flag before calling the admission guard.
        bool ReadOwnerCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            TotalsPanel.IsVisible && _visibleEstimateMode == "totals" && !_totalsLoading && !_totalsBindingIncomplete && !_totalsProjection.IsPending &&
            !_serverConflict && (!_saveAwaitingReadback || _scopedCellBurst is { Running: false } && _totalsPendingDisplay?.Batch is not null) &&
            _saveError is null &&
            visit == _totalsFeedVisit && load == _totalsLoadVersion &&
            _totalsRevision.Length != 0 && _totalsRevision == _serverRevision && _publishedEstimateRevision == _serverRevision &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(cursor, _totalsFeedOwner) &&
            _totalsPublishedCursor is { } published && published.IsCompletedContinuationOf(cursor) &&
            _totalsFeedObserved?.IsCompletedContinuationOf(published) == true &&
            nonce == _scopedReadNonce && session == _scopedSession && original.ContractId == _contractId &&
            ReferenceEquals(original, _scopedTotalsGridOriginal) && KindCurrent() && ScopedArticleAvailable(original, article) &&
            ReferenceEquals(grid, TotalsGrid) && grid.Items.Contains(row) && ReferenceEquals(source, grid.ItemsSource);
        bool CurrentOwner() => !_refreshing && ReadOwnerCurrent();
        // WPF can select the destination before it raises CellEditEnding. The
        // background group capture may finish after this editor is gone.
        var standalone = !groupMoney && !original.StageGroup && _doc is { Kind: "kp", IsStage: false } &&
            (original.LegalOwner is null && _doc.CompanyId is null ||
             original.LegalOwner is { Kind: "kp", CompanyId: > 0, StageOf: null, AgreementId: null, BaseContractId: null } legal &&
                legal.CompanyId == _doc.CompanyId);
        return new(row, column, original, article, PlainTotalsArticle(row, column.SortMemberPath) == article,
            standalone, _sqlConnectionString, nonce!, session, cursor, visit, load, source, document,
            () => CurrentOwner() && cell.IsEditing && ReferenceEquals(cell.DataContext, row) &&
                ReferenceEquals(cell.Column, column) && ReferenceEquals(VisualAncestor<DataGrid>(cell), grid) &&
                cell.Content is System.Windows.FrameworkElement editor && _totalsTransportInput is { } input &&
                ReferenceEquals(editor.Tag, input), CurrentOwner, ReadOwnerCurrent);
    }

    private Task TotalsCommitAsync(string key, string column, string field, decimal? value, string input,
        TotalsTransportInput? transport, Action? displayAccepted = null)
    {
        if (!TotalsSnapshotReady || _costTotalsData is not { } data)
        {
            if (transport is { Standalone: true }) ResolveRetiredTotalsEditor(transport, input,
                "Правка не отправлена: исходная статья Итогов изменилась перед записью.");
            return Task.CompletedTask;
        }
        if (_scopedReadNonce is not null)
            return transport is not null ? SubmitTotalsPreviewAsync(transport, column, field, value, input, displayAccepted) : Task.CompletedTask;
        return QueueCostTabEdit("totals", "Итоги", _totalEdits, data,
            snapshot => snapshot.PreviewLine(key, column, value),
            (connection, contract, revision) => RequireCostTabSaved(
                SqlServerCostTotals.SaveTotalsField(connection, contract, field, value, revision)),
            _cellRecovery.BeginContract(_contractId, field, input, "Итоги"),
            PublishTotalsCellProjection, revision => _totalsRevision = revision,
            (conn, contract) => SqlServerCostTotals.SummaryAndTotals(conn, contract).Totals,
            (connection, contract, revision, baseline) => new CostTabScopedReceipt(
                SqlServerCostTotals.SaveTotalsField(connection, contract, field, value, revision, baseline)));
    }

    private async Task SubmitTotalsPreviewAsync(TotalsTransportInput transport, string column, string field,
        decimal? value, string input, Action? displayAccepted)
    {
        try
        {
            var grid = TotalsGrid!;
            var destination = grid.CurrentCell;
            var attempted = await ShowTotalsPendingAsync(transport, column, value, (isOwned, complete) =>
            {
                if (!transport.Direct)
                    return ApplyScopedArticleAsync(transport.Original, field, value, "Итоги", input,
                        ownerBeforeAdmission: () => isOwned() && transport.OwnerCurrent() &&
                            ReferenceEquals(transport, _totalsTransportInput), cellOutcome: complete,
                        displayAccepted: transport.Standalone ? displayAccepted : null);
                var command = SqlTotalsArticleCommand.CreateOwnedSchema32(_scopedReadNonce!, transport.Original,
                    Guid.NewGuid(), _scopedSession, new Dictionary<SqlTotalsArticle, decimal?> { [transport.Article] = value });
                return SubmitScopedCellAsync(SqlWriteExecutor.Prepare(command.Intent, command), [], "Итоги", field, input,
                    ownerBeforeAdmission: () => isOwned() && ReferenceEquals(transport, _totalsTransportInput) && transport.Current() &&
                        grid.CurrentCell.Equals(destination), cellOutcome: complete, displayAccepted: displayAccepted);
            });
            if (!attempted && transport.Standalone) ResolveRetiredTotalsEditor(transport, input,
                "Правка не отправлена: исходная статья Итогов изменилась перед записью.");
        }
        catch (Exception ex)
        {
            _cellRecovery.RecordFailure(_cellRecovery.BeginContract(_contractId, field, input, "Итоги"), false, ex.Message);
            SetStatus("Итоги: " + ex.Message, true);
            ScheduleCellRecoveryReport();
        }
    }

    private void PublishTotalsCellProjection(CostTotalsData data)
    {
        _costTotalsData = data;
        _totalsSourceSummary = null;
        _totalsProjection.Schedule(Dispatcher, () =>
        {
            if (!_detached) TotalsShow(preserveRows: true);
        });
    }

    private bool IsVisibleTotalsTransportHistory(SqlWritePreparedCommand command, bool includeFooterPercent = false) =>
        _visibleEstimateMode == "totals" && _doc is { Kind: "kp", IsStage: false } &&
        command.Adapter is SqlTotalsArticleCommand && command.Intent.AtomicGroupId is null &&
        command.Intent.Changes is [{ Target: { Entity: SqlWriteEntity.Contract } change }] &&
        (PlainTotalsCell(change.Field) is { } cell && PlainTotalsArticle(cell.Key, cell.Column) is not null ||
         includeFooterPercent && change.Field == SqlTotalsArticlePolicy.Column(SqlTotalsArticle.SmrPercent));

    // The parent ACK did not publish the Totals grid. Use the native article from the
    // completed bind, not a formatted row, the selection, or the parent's readback.
    private bool TotalsTransportHistoryPublished((SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step) =>
        // A percent belongs to the КП footer, never to the ruble SMR grid cell.
        // Include it only in this publication probe; keep the existing edit and history admission.
        IsVisibleTotalsTransportHistory(step.Command, includeFooterPercent: true) && !_detached && IsLoaded && IsVisible && IsEnabled &&
        TotalsPanel.IsVisible && !_totalsLoading && !_totalsBindingIncomplete && !_totalsProjection.IsPending &&
        !_serverConflict && !_saveAwaitingReadback && _saveError is null && !_refreshing &&
        !string.IsNullOrEmpty(_totalsRevision) && _totalsRevision == _serverRevision &&
        _costTotalsData is not null && _scopedTotalsGridOriginal is { } original && original.ContractId == _contractId &&
        ReferenceEquals(_totalsFeedOwner, _scopedCursor) && _totalsPublishedCursor is { } published &&
        published.IsCompletedContinuationOf(_scopedCursor) && _totalsFeedObserved?.IsCompletedContinuationOf(published) == true &&
        _totalsFeedKinds?.Contains(step.Command.Adapter.Kind) == true &&
        step.Command.Adapter is SqlTotalsArticleCommand article && article.MatchesReadbackOwner(original) &&
        step.Result.Receipt?.Changes is [var change] && change.Target.Id == original.ContractId &&
        SqlTotalsArticlePolicy.TryFind(change.Target.Field, out var changedArticle) &&
        SqlTotalsArticlePolicy.IsOwnReadbackArticle(changedArticle) &&
        (SqlTotalsArticlePolicy.RequiredMode(changedArticle) is not { } mode || original.SmrMode.MatchesNative(mode)) &&
        (original.Locked.Value is false || !SqlTotalsArticlePolicy.IsClient(changedArticle)) &&
        change.After.Equals(original.Value(changedArticle));

    // A visible Undo/Redo uses the single-command history path, not the forward input FIFO.
    // Pin its pre-edit publication before dispatch; never reconstruct it from amounts or a newer grid.
    private sealed record TotalsInverseInput(int Visit,int Load,EstimateDocument Parent,ScopedCells Cells,
        SqlWriteFeedCursor Floor,SqlServerCostTotals.OwnedTotals Publication,SqlWritePreparedCommand Command);
    private sealed record TotalsInverseAck(TotalsInverseInput Input,SqlWritePreparedCommand Command,SqlServerCostTotals.OwnExpense Evidence);

    private TotalsInverseInput? CaptureTotalsInverseInput((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,
        SqlWritePreparedCommand inverse)
    {
        if (!TotalsTransportHistoryPublished(step) || !OrdinaryEstimateMoneyOwner ||
            _estimate is not { } parent ||
            _scopedCursor is not {IsPartial:false} floor || _scopedCells is not { } cells ||
            _scopedCellBurst is not null || _totalsPendingDisplay is not null || _scopedConfirmedReadback is not null ||
            _totalsPublishedRead is not { HistoryLost:false,Original:{ } native,Document:not null } read ||
            native.LegalOwner?.CompanyId!=_doc.CompanyId ||
            (_doc.CompanyId is not null ? !SqlTotalsArticleCommand.CompanyClientReadback(native) || !read.HasOwnHeaderBasis(_scopedReadNonce) :
                !SqlTotalsArticlePolicy.DirectFifoMode(parent.SmrMode) && !read.HasDerivedHeaderBasis(_scopedReadNonce)) ||
            !native.SmrMode.MatchesNative(parent.SmrMode) ||
            !ReferenceEquals(read.Original,_scopedTotalsGridOriginal) || !ReferenceEquals(read.Cursor,_totalsPublishedCursor) ||
            !ReferenceEquals(read.Totals,_costTotalsData) || _totalsFeedKinds is not { } kinds || !read.EnabledKinds.SetEquals(kinds) ||
            read.Cursor.Version!=floor.Version || !read.Cursor.IsCompletedContinuationOf(floor) ||
            inverse.Adapter is not SqlTotalsArticleCommand article || step.Result.AlreadyRecorded ||
            !SqlWriteReceipt.IsConfirmed(_scopedSession,step.Command.Intent,step.Result) ||
            step.Result.Receipt!.Changes is not [var prior] || inverse.Intent.Changes is not [var next] ||
            // The inverse must reverse this exact terminal receipt, including the native percentage.
            prior.Target!=next.Target ||
            !prior.After.Equals(next.Expected) || !prior.Before.Equals(next.Desired) || next.Expected.Equals(next.Desired) ||
            !article.CanReadOwnArticle(next.Target.Field) || !article.MatchesOwnReadbackOwner(native) || native.ObjectId!=_doc.ObjectId) return null;
        return new(_totalsFeedVisit,_totalsLoadVersion,parent,cells,floor,read,inverse);
    }

    private bool TotalsInverseVisitCurrent(TotalsInverseInput input) =>
        input.Visit==_totalsFeedVisit && input.Load==_totalsLoadVersion && _visibleEstimateMode=="totals" && !_detached &&
        !_totalsLoading && !_totalsBindingIncomplete && !_totalsProjection.IsPending && _totalsPendingDisplay is null &&
        !HasGridEdit(TotalsGrid) && TotalsPanel.IsVisible && ReferenceEquals(input.Floor,_scopedCursor) &&
        ReferenceEquals(input.Parent,_estimate) && ReferenceEquals(input.Cells,_scopedCells) &&
        ReferenceEquals(input.Publication,_totalsPublishedRead) && ReferenceEquals(input.Publication.Original,_scopedTotalsGridOriginal);

    private TotalsInverseAck? ConfirmTotalsInverse(TotalsInverseInput input,SqlWritePreparedCommand command,SqlWriteExecutionResult result)
    {
        if (!ReferenceEquals(input.Command,command) || !TotalsInverseVisitCurrent(input) || _serverConflict ||
            result.AlreadyRecorded || !SqlWriteReceipt.IsConfirmed(_scopedSession,command.Intent,result) ||
            command.Adapter is not SqlTotalsArticleCommand article || article.FixtureNonce!=_scopedReadNonce) return null;
        var read=input.Publication;
        var own=new SqlServerCostTotals.OwnExpense(read.Totals,read.Original!,read.Cursor,read.EnabledKinds,article,result,_scopedSession)
            { Document=read.Document, DerivedBasis=read.HeaderBasis };
        return own.CanRetainParent(input.Parent,input.Floor,article.FixtureNonce!,[(article,result.Receipt!)]) ? new(input,command,own) : null;
    }

    private Func<bool> CaptureTotalsTransportHistoryOwner(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step)
    {
        var steps = undo ? _scopedUndo : _scopedRedo;
        var original = _scopedTotalsGridOriginal;
        var owner = _scopedCursor;
        var document = _estimate;
        var visit = _totalsFeedVisit;
        var load = _totalsLoadVersion;
        return () => TotalsTransportHistoryPublished(step) && visit == _totalsFeedVisit && load == _totalsLoadVersion &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor) &&
            ReferenceEquals(original, _scopedTotalsGridOriginal) && steps.Count != 0 &&
            ReferenceEquals(steps[^1].Command, step.Command) && ReferenceEquals(steps[^1].Result, step.Result) &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity;
    }

    public sealed partial class TotalsRow
    {
        private static readonly PropertyInfo[] PresentationProperties =
            typeof(TotalsRow).GetProperties();

        public event PropertyChangedEventHandler? PropertyChanged;

        private string? _pendingCost, _pendingSell;
        private TotalsRow? _pendingFigures;
        public string CostDisplay => _pendingCost ?? (_pendingFigures ?? this).CostText;
        public string SellDisplay => _pendingSell ?? (_pendingFigures ?? this).SellText;

        internal void SetPendingFigures(TotalsRow? figures)
        {
            // Always replace the owner, even when two visits paint identical values:
            // a late ClearPendingFigures from the first visit must not clear the second.
            var before = (CostDisplay, SellDisplay, MarginText, PctText, MarginNeg);
            _pendingFigures = figures;
            if (before.CostDisplay != CostDisplay) PropertyChanged?.Invoke(this, new(nameof(CostDisplay)));
            if (before.SellDisplay != SellDisplay) PropertyChanged?.Invoke(this, new(nameof(SellDisplay)));
            if (before.MarginText != MarginText) PropertyChanged?.Invoke(this, new(nameof(MarginText)));
            if (before.PctText != PctText) PropertyChanged?.Invoke(this, new(nameof(PctText)));
            if (before.MarginNeg != MarginNeg) PropertyChanged?.Invoke(this, new(nameof(MarginNeg)));
        }

        internal bool ShowsFigures(TotalsRow expected) => ReferenceEquals(_pendingFigures, expected);

        internal void ClearPendingFigures(TotalsRow expected)
        {
            // A rebind may have patched the confirmed row or installed a newer preview.
            if (ReferenceEquals(_pendingFigures, expected)) SetPendingFigures(null);
        }

        internal void SetPendingDisplay(string? column, string? display)
        {
            var before = (CostDisplay, SellDisplay);
            if (column is null) (_pendingCost, _pendingSell) = (null, null);
            else if (column == "cost") _pendingCost = display;
            else if (column == "sell") _pendingSell = display;
            if (before.CostDisplay != CostDisplay) PropertyChanged?.Invoke(this, new(nameof(CostDisplay)));
            if (before.SellDisplay != SellDisplay) PropertyChanged?.Invoke(this, new(nameof(SellDisplay)));
        }

        internal void ApplyPresentation(TotalsRow next)
        {
            GridPresentationPatch.Apply(this, next, PresentationProperties,
                property => PropertyChanged?.Invoke(this, new(property)));
        }
    }
}

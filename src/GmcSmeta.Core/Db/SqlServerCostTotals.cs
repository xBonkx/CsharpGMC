using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Строка «Итогов» себестоимости — статья и её цена нам/клиенту (cost_totals_view.LINES).</summary>
public sealed record CostTotalsLine(string Key, string Name, decimal? Cost, decimal? Sell,
    bool CostEditable, bool SellEditable);

/// <summary>Данные «Итогов» документа (cost_totals_view.totals).</summary>
public sealed record CostTotalsData(
    IReadOnlyList<CostTotalsLine> Lines, int NoCost, bool VatTop, decimal VatRate,
    decimal Vat, decimal Total, bool Locked, bool SmrEditable)
{
    public decimal DiscountPercent { get; init; }

    // Match CostSummaryAmounts: combine material and work with the already
    // accumulated non-position articles, whose order is CostArticleProjection
    // (PNR, consumables, other, reserve, transport). Never round a line before
    // the subtotal. Both UI owners and the pending preview use this one path.
    public (decimal Cost, decimal Sell) ArticleSubtotals()
    {
        decimal mc = 0m, ms = 0m, wc = 0m, ws = 0m, oc = 0m, os = 0m, tc = 0m, ts = 0m;
        foreach (var line in Lines)
        {
            var cost = line.Cost ?? 0m;
            var sell = line.Sell ?? 0m;
            switch (line.Key)
            {
                case "mat": mc += cost; ms += sell; break;
                case "smr": wc += cost; ws += sell; break;
                case "trans": tc += cost; ts += sell; break;
                default: oc += cost; os += sell; break;
            }
        }
        return (mc + wc + (oc + tc), ms + ws + (os + ts));
    }

    // Internal expenses affect only one cost line. Use the same NULL/zero
    // display rule as the full SQL projection for both preview and readback.
    internal CostTotalsData WithExpense(string key, decimal? value) => this with
    {
        Lines = Lines.Select(line => line.Key == key
            ? line with { Cost = CostArticleProjection.DisplayCost(value) } : line).ToArray()
    };

    internal CostTotalsData WithClientLines(Func<string, decimal?> changedSale) => this with
    {
        Lines = Lines.Select(line => changedSale(line.Key) is decimal sale ? line with { Sell = sale } : line).ToArray()
    };

    public CostTotalsData PreviewLine(string key, string column, decimal? value)
    {
        if (column == "cost") return WithExpense(key, value);
        var next = WithClientLines(k => k == key ? value ?? 0m : null);
        var net = next.ArticleSubtotals().Sell;
        var vat = VatTop ? Money.Round2(net * VatRate / 100m) : 0m;
        var gross = VatTop ? Money.Round2(net + vat) : net;
        return next with { Vat = vat, Total = DiscountPolicy.Payable(gross, DiscountPercent) };
    }

    // A linked document can reuse the local calculation only if replaying the
    // unchanged native article gives its exact displayed projection, including payable.
    internal bool MatchesShownArticle(string key, string column, SqlWriteValue native)
    {
        if (column is not ("cost" or "sell") || native.Value is not (null or double) ||
            Lines.Count(line => line.Key == key) != 1) return false;
        var before = native.Value is double n ? Money.FromDouble(n) : (decimal?)null;
        return SameTotals(PreviewLine(key, column, before));
    }

    // Record equality compares the line buffer by reference, and every SQL
    // read builds a new buffer. A repeated read matches by value instead.
    public bool SameTotals(CostTotalsData? other) =>
        other is not null && Lines.SequenceEqual(other.Lines) && NoCost == other.NoCost &&
        VatTop == other.VatTop && VatRate == other.VatRate && Vat == other.Vat && Total == other.Total &&
        Locked == other.Locked && SmrEditable == other.SmrEditable && DiscountPercent == other.DiscountPercent;
}

/// <summary>
/// «Себестоимость → Итоги» (cost_totals_view.totals): по статьям — что стоит нам и
/// что платит клиент; материалы и СМР считаются из «Сводной» (факт/план закупа +
/// работы), ПНР/транспорт/расходные/прочие/непредвиденные — реквизиты документа.
/// </summary>
public static class SqlServerCostTotals
{
    public static CostTotalsData Totals(string connectionString, int contractId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return SummaryAndTotals(conn, contractId).Totals;
    }

    // Both projections use one calculation of the contract totals and its tag rules.
    // The caller must fence the entire operation with the SQL revision.
    public static (CostSummaryData Summary, CostTotalsData Totals) SummaryAndTotals(
        SqlConnection conn, int contractId, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var summary = SqlServerCostSummary.Summary(conn, contractId, out var documentTotals, out var rules, token);
        return (summary, BuildTotals(conn, contractId, summary, documentTotals, rules, token));
    }

    // The visible totals table needs seven financial lines, not a financial
    // delta owner and its retained root/procurement/client-basis maps.
    // Always read the canonical projection, including protected documents.
    // The optional writer original is independently admitted in this Snapshot.
    internal sealed record ParentBasis(EstimateDocument Document, SqlWriteFeedCursor Floor, string Nonce,
        IReadOnlyList<(ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)> Writes);

    internal sealed record OwnedTotals(CostTotalsData Totals, SqlTotalsArticleOriginal? Original,
        SqlWriteFeedCursor Cursor, IReadOnlySet<string> EnabledKinds, bool HistoryLost)
    {
        internal long MinimumValidVersion { get; init; }
        internal ContractTotals? Document { get; init; }
        internal EstimateDocument? Parent { get; init; }
        internal SummaryOpening? Opening { get; init; }
        internal SqlFinancialArticleSnapshot? MixedFinancial { get; init; }
        // An own header ACK does not republish a native Summary opening or
        // authorize a mixed root writer, but may keep its exact client basis.
        internal SqlFinancialArticleSnapshot? RetainedHeader { get; init; }
        internal SqlFinancialArticleSnapshot? HeaderBasis => MixedFinancial ?? RetainedHeader;
        internal bool HasOwnHeaderBasis(string? nonce) => !HistoryLost &&
            HeaderBasis?.OwnsHeader(nonce,Original,Cursor,Totals,Document)==true;
        internal bool HasDerivedHeaderBasis(string? nonce) => (Original?.SmrMode.Value is "pos" or "systems") && HasOwnHeaderBasis(nonce);

        // This is the native root/supplier capture, not a reconstruction from the seven
        // displayed figures. Require the exact full journal position, even for an unrelated write.
        internal SummaryOpening? BorrowSummary(SqlConnection connection, string nonce, int contract, bool locked,
            SqlFeedSnapshot.OwnedProjectionCheckpoint current)
        {
            if(!(Opening is { } source && !HistoryLost && !current.HistoryLost && source.Nonce == nonce &&
            current.Cursor.IsCompletedContinuationOf(Cursor) && current.Cursor.Version == Cursor.Version &&
            EnabledKinds.SetEquals(current.EnabledKinds) && !locked && !Totals.Locked && Document?.Id == contract &&
            ReferenceEquals(source.Data.DocumentTotals, Document) && source.Data.Rows is SqlServerCostSummary.OpeningRows rows &&
            rows.IsOwner(source.Data) && CostSummaryOrigin.Matches(source.Data, connection, contract)))return null;
            if(source.OrdinarySales is null)return source;
            // The complete same-checkpoint native opening keeps its proof,
            // not the old cursor object owned by another publication.
            var sales=source.OrdinarySales.RebindSameCompletedCheckpoint(source.Data,current.Cursor,nonce);
            return sales is null?null:source with {OrdinarySales=sales};
        }
    }

    internal sealed record SummaryOpening(string Nonce, CostSummaryData Data, TagRules Rules,
        IReadOnlyDictionary<long, SqlServerCostSummary.SummarySupplierWitness>? Suppliers)
    {
        internal CostSummaryAmounts.Snapshot? Amounts { get; init; }
        internal OrdinarySalePublication<CostSummaryRow>? OrdinarySales { get; init; }
        internal CostSummaryAmounts.Snapshot? SameOpeningAmounts =>
            Amounts is { } held && ReferenceEquals(held.Data, Data) ? held : null;
    }

    // Native display metadata, not an article writer original. Its exact
    // immutable Summary image and completed publication own the scalar values.
    internal sealed record OwnedSummaryDisplay(CostSummaryData Data,SqlWriteFeedCursor Cursor,string Nonce,DisplayMetadata Metadata);

    internal sealed record OwnedSummarySource(CostSummaryAmounts.Snapshot Summary, TagRules Rules,
        SqlWriteFeedCursor Published, SqlWriteFeedCursor Observed, IReadOnlySet<string> EnabledKinds)
    {
        internal (string Nonce,GmcSmeta.Core.Domain.Totals.ClientBasis Basis)? HeaderClient { get; init; }
        internal OwnedSummaryDisplay? HeaderDisplay { get; init; }
        // A repeat loan may not replace the ordinary mixed-root writer
        // original with a header-only loan, nor a company FIFO with no native
        // client basis. The fresh article reader also verifies this company.
        internal long? RetiredCompanyId { get; init; }
        internal bool CoversRetiredTotals(string? nonce,SqlWriteFeedCursor owner,SqlWriteFeedCursor? observed,SqlWriteFeedCursor? published) =>
            RetiredCompanyId is >0 && nonce is not null && Summary.Exact && Summary.Data.DocumentTotals is {Kind:"kp"} document &&
            HeaderClient is {} held && held.Nonce==nonce && ReferenceEquals(held.Basis.Document,document) &&
            published is {IsPartial:false} && observed?.IsCompletedContinuationOf(published)==true && owner.IsCompletedContinuationOf(observed) &&
            Published.IsSameCompletedCheckpoint(owner) && Observed.IsSameCompletedCheckpoint(Published);

        internal DisplayMetadata? SameOpeningMetadata(string nonce,SqlFeedSnapshot.OwnedProjectionCheckpoint current) =>
            HeaderDisplay is {} held && held.Nonce==nonce && ReferenceEquals(held.Data,Summary.Data) &&
            ReferenceEquals(held.Cursor,Published) && Summary.Exact &&
            Summary.Data.DocumentTotals is {Kind:"kp"} && Summary.Data.Rows is SqlServerCostSummary.OpeningRows rows && rows.IsOwner(Summary.Data) &&
            held.Metadata is {Locked:false,StageOf:null,FromStages:false,Form:"" or "kp"} &&
            Observed.IsSameCompletedCheckpoint(Published) && current.Unchanged && current.MatchesDisplayFloor(Published,EnabledKinds) &&
            current.Window is {Notifications.Count:0,HasSilentJournalEntries:false,MoreInWindow:false,RequiresResync:false} page &&
            ReferenceEquals(page.Cursor,current.Cursor) && page.HasValidContinuationFrom(Observed)
                ? held.Metadata:null;
        internal bool Matches(SqlConnection connection, int contract, SqlWriteFeedCursor owner) =>
            Published.IsCompletedContinuationOf(owner) && Observed.IsCompletedContinuationOf(Published) &&
            Summary.Data.DocumentTotals?.Id == contract && CostSummaryOrigin.Matches(Summary.Data, connection, contract);
    }

    // Retain the completed, unfiltered Totals data from before a FIFO series of distinct direct articles.
    // No predicted cell/tile values cross the readback boundary.
    internal sealed record OwnExpense(CostTotalsData Data, SqlTotalsArticleOriginal Before,
        SqlWriteFeedCursor Published, IReadOnlySet<string> Kinds, SqlTotalsArticleCommand Command,
        SqlWriteExecutionResult Result, Guid Session)
    {
        internal ContractTotals? Document { get; init; }
        internal SqlFinancialArticleSnapshot? DerivedBasis { get; init; }
        // All verified direct articles use the same immutable client terms
        // and contributions, regardless of FIFO length or fixed/derived SMR.
        // Companies and derived modes require that exact native header rather
        // than rounded displayed amounts. The old plain ruble lane still works
        // when no such witness was retained.
        private bool CompanyClient => SqlTotalsArticleCommand.CompanyClientReadback(Before);
        private bool RequiresExactHeader => CompanyClient || !SqlTotalsArticlePolicy.DirectFifoMode(Before.SmrMode.Value);
        private bool RetainsDerivedHeader((SqlTotalsArticle Article,OwnExpense Step)[] reviewed) =>
            reviewed.Length!=0 && Before.SmrMode.Value is ("sum" or "percent" or "pos" or "systems") &&
            DerivedBasis?.OwnsHeader(Command.FixtureNonce,Before,Published,Data,Document)==true;

        private bool Supports(SqlTotalsArticle article) => SqlTotalsArticlePolicy.IsOwnReadbackArticle(article) &&
            (!SqlTotalsArticlePolicy.IsClient(article) || Document is not null) &&
            (article != SqlTotalsArticle.SmrAmount || Data.SmrEditable && Before.SmrMode.Value is "sum") &&
            (article != SqlTotalsArticle.SmrPercent || Before.SmrMode.Value is "percent");

        internal bool CanProbe(string nonce, int contract, SqlWriteFeedCursor? published, SqlWriteFeedCursor? observed) =>
            nonce == Command.FixtureNonce && contract == Before.ContractId && ReferenceEquals(Published, published) &&
            observed?.IsCompletedContinuationOf(Published) == true && Published.ProtocolEpoch == Command.Intent.ProtocolEpoch &&
            Before.ProtocolEpoch == Published.ProtocolEpoch && DirectReceipt;

        private bool DirectReceipt => !Result.AlreadyRecorded && SqlWriteReceipt.IsConfirmed(Session, Command.Intent, Result);

        private OwnExpense[] Tail { get; init; } = [];
        internal int ReceiptCount => 1 + Tail.Length;

        private SqlTotalsArticle? Article =>
            DirectReceipt && Result.Receipt!.Changes is [var delta] && Command.CanReadOwnArticle(delta.Target.Field) &&
            SqlTotalsArticlePolicy.TryFind(delta.Target.Field, out var a) && Supports(a) &&
            delta.Target == Before.Target(a) && (delta.Before.Equals(Before.Value(a)) || Command.RequiresParentSeriesProof) &&
            Command.MatchesOwnReadbackOwner(Before) && Before.Locked.Value is false ? a : null;

        private bool SharesPublication(OwnExpense next) =>
            ReferenceEquals(Data, next.Data) && ReferenceEquals(Before, next.Before) && ReferenceEquals(Published, next.Published) &&
            ReferenceEquals(Kinds, next.Kinds) && ReferenceEquals(Document, next.Document) && ReferenceEquals(DerivedBasis,next.DerivedBasis) && Session == next.Session &&
            Command.FixtureNonce == next.Command.FixtureNonce && Command.Intent.ProtocolEpoch == next.Command.Intent.ProtocolEpoch;

        // Both views must start at the same complete floor with the same FIFO.
        // These scalars never change a position. Any client money, including direct
        // sum-mode SMR, needs the exact verified native header.
        internal bool CanRetainParent(EstimateDocument parent, SqlWriteFeedCursor floor, string nonce,
            IReadOnlyList<(ISqlWriteAdapter Adapter, SqlWriteReceipt Receipt)> submitted)
        {
            if (submitted.Count != ReceiptCount || Data.Locked || nonce != Command.FixtureNonce ||
                Before.ProtocolEpoch != floor.ProtocolEpoch || Command.Intent.ProtocolEpoch != floor.ProtocolEpoch ||
                Published.Version != floor.Version || !Published.IsCompletedContinuationOf(floor) ||
                parent.ContractId != Before.ContractId || parent is not { Locked: false, MoneyFromStages: false, RoundRows: not null } ||
                !Before.SmrMode.MatchesNative(parent.SmrMode) || Before.Form.Value is not string form || parent.Form != form ||
                Document is not { Kind: "kp" } client || client.Id != parent.ContractId || client.Form != form ||
                parent.VatTop != Data.VatTop || parent.VatRate != client.VatRate || client != parent.Totals ||
                Reviewed() is not { } steps) return false;
            if (RequiresExactHeader && !RetainsDerivedHeader(steps)) return false;
            if ((parent.SmrMode is "pos" or "systems") && (Data.SmrEditable ||
                steps.Any(s=>s.Article is SqlTotalsArticle.SmrAmount or SqlTotalsArticle.SmrPercent) ||
                parent.Statistics.Materials!=client.Materials || parent.Statistics.Smr!=client.Smr)) return false;
            if (parent.SmrMode == "percent" && (steps.Any(s => s.Article == SqlTotalsArticle.SmrAmount ||
                s.Article == SqlTotalsArticle.SmrPercent && (!s.Step.Command.IsDirectOwnInverse || parent.Statistics != EstimateReader.Statistics(client))) ||
                !MatchesPublishedPercent(parent, client))) return false;
            if (steps.Any(s => SqlTotalsArticlePolicy.IsClient(s.Article)) &&
                (parent.Statistics.Materials != client.Materials || parent.Statistics.Smr != client.Smr)) return false;
            for (var i = 0; i < steps.Length; i++)
                if (!ReferenceEquals(steps[i].Step.Command, submitted[i].Adapter) ||
                    !ReferenceEquals(steps[i].Step.Result.Receipt, submitted[i].Receipt)) return false;
            return true;
        }

        // A percent-mode parent must agree with the unmodified native preimage. Its displayed input
        // is the reader's projection of native SQL FLOAT (NULL displays zero); the
        // terminal row check in Project still compares the original native value exactly.
        private bool MatchesPublishedPercent(EstimateDocument parent, ContractTotals client)
        {
            var raw = Before.Value(SqlTotalsArticle.SmrPercent).Value;
            if (raw is not (null or double) || raw is double number && !double.IsFinite(number) || Data.SmrEditable ||
                parent.Statistics.Materials != client.Materials || parent.Statistics.Smr != client.Smr) return false;
            try
            {
                return parent.SmrPercent == (raw is double n ? Money.FromDouble(n) : 0m) &&
                    client.Smr == GmcSmeta.Core.Domain.Totals.PercentSmr(client.Materials, parent.SmrPercent);
            }
            catch (OverflowException) { return false; }
        }

        // The domain limit is the distinct, explicitly supported native fields,
        // not an arbitrary number of successful acknowledgements.
        private (SqlTotalsArticle Article, OwnExpense Step)[]? Reviewed()
        {
            // Only already admitted direct receipts enter this ledger. A
            // compound/legal stage command still has no Article witness.
            if(ReceiptCount>SqlWriteQueueMode.MaxPendingCommands) return null;
            var last = new Dictionary<SqlTotalsArticle,int>();
            var operations = new HashSet<Guid>();
            var result = new (SqlTotalsArticle, OwnExpense)[ReceiptCount];
            for (var i = 0; i < result.Length; i++)
            {
                var step = i == 0 ? this : Tail[i - 1];
                if (step.Article is not { } a || !SqlTotalsArticlePolicy.IsOwnReadbackArticle(a, ReceiptCount) || !SharesPublication(step) ||
                    !operations.Add(step.Command.Intent.OperationId)) return null;
                if (step.Command.RequiresParentSeriesProof)
                {
                    if (!last.TryGetValue(a,out var j) || i-j != step.Command.PredecessorSpan ||
                        last.Count > 1 && !step.Command.BindsRepeatToMode || SqlTotalsArticlePolicy.RepeatLink(a) is null) return null;
                    for (int k=j; k<i; k++)
                        if (!step.Command.FollowsArticle(k-j,result[k].Item2.Command,result[k].Item2.Result.Receipt!)) return null;
                }
                else if (last.ContainsKey(a)) return null;
                last[a]=i;
                result[i] = (a, step);
            }
            return result;
        }

        // A worker's direct acknowledgement belongs to the submitted document, not its
        // visible tab. An unknown/recovered COMMIT or skipped prefix is never evidence.
        internal static OwnExpense? AppendDirectFifo(OwnedTotals publication, OwnExpense? prefix, int index, Guid session,
            SqlTotalsArticleCommand command, ContractCellSaveQueue.Receipt ack, SqlWriteReceipt own)
        {
            if (publication.Original is not { } native || (prefix?.ReceiptCount ?? 0) != index ||
                command.DirectResult(ack,session) is not { } result || !ReferenceEquals(result.Receipt,own))
                return null;
            var step = new OwnExpense(publication.Totals,native,publication.Cursor,publication.EnabledKinds,command,result,session)
                { Document = publication.Document, DerivedBasis=publication.HeaderBasis };
            if(step.CompanyClient && !publication.HasOwnHeaderBasis(command.FixtureNonce)) return null;
            return prefix is null ? (!command.RequiresParentSeriesProof && step.Article is not null ? step : null) : prefix.PairWith(step);
        }

        internal OwnExpense? PairWith(OwnExpense next)
        {
            if (next.Tail.Length != 0) return null;
            var combined = this with { Tail = [..Tail, next] };
            return combined.Reviewed() is not null ? combined : null;
        }

        internal string? ProvenField(SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint)
        {
            if (checkpoint.HistoryLost || !checkpoint.EnabledKinds.SetEquals(Kinds) ||
                !checkpoint.EnabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind) ||
                checkpoint.Window is not { } page || !ReferenceEquals(page.Cursor, checkpoint.Cursor) ||
                Reviewed() is not { } steps || CompanyClient && !RetainsDerivedHeader(steps)) return null;
            return page.ProvesCellWrites(Published, steps.Select(s => s.Step.Result.Receipt!).ToArray(),
                articles: steps.Select(s => s.Article).ToArray(), exactFifo:RetainsDerivedHeader(steps)) ? SqlTotalsArticlePolicy.Column(steps[0].Article) : null;
        }

        internal OwnedTotals? ProjectPublication(SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
            Func<SqlTotalsArticleOriginal> readNative, ParentBasis? basis = null)
        {
            if (basis is not null && !CanRetainParent(basis.Document, basis.Floor, basis.Nonce, basis.Writes) ||
                RequiresExactHeader && (Reviewed() is not {} reviewed || !RetainsDerivedHeader(reviewed)) ||
                ProvenField(checkpoint) is not { } field) return null;
            var fresh = readNative();
            if (Project(field, fresh, out var header, out var percent,out var rebased) is not { } totals) return null;
            var retained=rebased is null ? null : DerivedBasis!.RetainOwnHeader(fresh,checkpoint.Cursor,rebased,totals);
            if(rebased is not null && retained is null) return null;
            var parent = basis?.Document;
            // A direct SMR sum changes the work statistic too, never a position
            // or its stored work price. SourceCheck reads the new totals on demand.
            return new(totals, fresh, checkpoint.Cursor, checkpoint.EnabledKinds, false)
            {
                Document = header, MinimumValidVersion=checkpoint.MinimumValidVersion,
                RetainedHeader=retained,
                Parent = parent is null || header is null ? null :
                    ReferenceEquals(header, Document) ? parent : parent with { Totals = header, SmrPercent = percent ?? parent.SmrPercent,
                        Statistics = parent.Statistics.Smr == header.Smr ? parent.Statistics : parent.Statistics with { Smr = header.Smr } }
            };
        }

        internal CostTotalsData? Project(string field, SqlTotalsArticleOriginal fresh) => Project(field, fresh, out _);

        internal CostTotalsData? Project(string field, SqlTotalsArticleOriginal fresh, out ContractTotals? document) =>
            Project(field, fresh, out document, out _,out _);

        private CostTotalsData? Project(string field, SqlTotalsArticleOriginal fresh, out ContractTotals? document, out decimal? percent,
            out GmcSmeta.Core.Domain.Totals.ClientBasis? rebased)
        {
            document = Document;
            percent = null;
            rebased=null;
            if (Article is not { } selected || SqlTotalsArticlePolicy.Column(selected) != field || Data.Locked ||
                !Before.SameIdentity(fresh) || !Before.Locked.Equals(fresh.Locked) || !Before.SmrMode.Equals(fresh.SmrMode) ||
                Reviewed() is not { } steps || CompanyClient && (!Command.MatchesOwnReadbackOwner(fresh) || !RetainsDerivedHeader(steps)) ||
                steps.GroupBy(s => s.Article).Select(g => g.Last()).Any(s =>
                    !s.Step.Command.MatchesIndependentArticle(s.Step.Result.Receipt!, fresh))) return null;
            var fields = steps.Select(s => s.Article).ToHashSet();
            if (SqlTotalsArticlePolicy.Articles.Any(a => !fields.Contains(a) && !Before.Value(a).Equals(fresh.Value(a))))
                return null;
            if (RetainsDerivedHeader(steps) && (rebased=DerivedBasis!.ProjectOwnHeader(fresh)) is null) return null;

            decimal? Native(SqlTotalsArticle a) => fresh.Value(a).Value is double n ? Money.FromDouble(n) : null;
            CostTotalsData? ApplyExpense(CostTotalsData published, SqlTotalsArticle a) =>
                SqlTotalsArticlePolicy.ExpenseLine(a) is { } k && fresh.Value(a).Value is (null or double) && Data.MatchesShownArticle(k, "cost", Before.Value(a))
                    ? published.WithExpense(k, Native(a)) : null;
            // All costs use the published preimage; finish the client calculation
            // exactly once, after both of its native operands have been verified.
            var projected = Data;
            foreach (var a in fields.Where(a => !SqlTotalsArticlePolicy.IsClient(a)))
            {
                if (ApplyExpense(projected, a) is not { } updated) return null;
                projected = updated;
            }
            var transportChanged = fields.Contains(SqlTotalsArticle.TransportAmount);
            var pnrChanged = fields.Contains(SqlTotalsArticle.PnrAmount);
            var smrChanged = fields.Contains(SqlTotalsArticle.SmrAmount);
            var percentChanged = fields.Contains(SqlTotalsArticle.SmrPercent);
            if (!transportChanged && !pnrChanged && !smrChanged && !percentChanged) return projected;
            if (smrChanged && fresh.Value(SqlTotalsArticle.SmrAmount).Value is not (null or double) ||
                percentChanged && fresh.Value(SqlTotalsArticle.SmrPercent).Value is not (null or double) ||
                transportChanged && fresh.Value(SqlTotalsArticle.TransportAmount).Value is not (null or double) ||
                pnrChanged && fresh.Value(SqlTotalsArticle.PnrAmount).Value is not (null or double)) return null;

            // Both the stored scalar and the client subtotal have an exact native
            // witness. Direct SMR affects neither allocations nor position prices.
            decimal NativeBefore(SqlTotalsArticle a) => Before.Value(a).Value is double d ? Money.FromDouble(d) : 0m;
            if (document is not { Kind: "kp" } basis || basis.Id != Before.ContractId ||
                Before.Form.Value is not string form || basis.Form != form || basis.DiscountPercent != Data.DiscountPercent ||
                basis.VatRate != Data.VatRate || basis.Total != Data.Total || DisplayVat(basis, Data.VatTop) != Data.Vat ||
                Before.Value(SqlTotalsArticle.PnrAmount).Value is not (null or double) ||
                Before.Value(SqlTotalsArticle.TransportAmount).Value is not (null or double) ||
                basis.Pnr != NativeBefore(SqlTotalsArticle.PnrAmount) || basis.Transport != NativeBefore(SqlTotalsArticle.TransportAmount) ||
                Data.Lines is not [{ Key: "mat" } mat, { Key: "smr" } smr, { Key: "pnr" } pnr, { Key: "trans" } trans, ..] ||
                mat.Sell != basis.Materials || smr.Sell != basis.Smr || pnr.Sell != basis.Pnr || trans.Sell != basis.Transport ||
                GmcSmeta.Core.Domain.Totals.WithClientArticles(basis, Data.VatTop, basis.Transport, basis.Pnr) != basis)
                return null;
            if (smrChanged && (Before.Value(SqlTotalsArticle.SmrAmount).Value is not (null or double) ||
                basis.Smr != NativeBefore(SqlTotalsArticle.SmrAmount) || !smr.SellEditable)) return null;
            if (percentChanged && (Before.SmrMode.Value is not "percent" ||
                Before.Value(SqlTotalsArticle.SmrPercent).Value is not (null or double) ||
                basis.Smr != GmcSmeta.Core.Domain.Totals.PercentSmr(basis.Materials, NativeBefore(SqlTotalsArticle.SmrPercent)))) return null;
            if (percentChanged) percent = Native(SqlTotalsArticle.SmrPercent) ?? 0m;
            var clientBasis = smrChanged ? basis with { Smr = Native(SqlTotalsArticle.SmrAmount) ?? 0m } :
                percent is decimal rate ? basis with { Smr = GmcSmeta.Core.Domain.Totals.PercentSmr(basis.Materials, rate) } : basis;
            var header = rebased?.Document ?? GmcSmeta.Core.Domain.Totals.WithClientArticles(clientBasis, Data.VatTop,
                    transportChanged ? Native(SqlTotalsArticle.TransportAmount) ?? 0m : basis.Transport,
                    pnrChanged ? Native(SqlTotalsArticle.PnrAmount) ?? 0m : basis.Pnr);
            if (header.Materials!=basis.Materials || header.Smr!=clientBasis.Smr) return null;
            document=header;
            // All verified native sales enter the same VAT/discount calculation.
            var lines = projected.WithClientLines(k => k switch
            {
                "smr" when smrChanged || percentChanged => header.Smr,
                "trans" when transportChanged => header.Transport,
                "pnr" when pnrChanged => header.Pnr,
                _ => null
            });
            return lines with { Vat = DisplayVat(header, Data.VatTop), Total = header.Total };
        }
    }

    private static (SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint, OwnedTotals Data) ReadOwnExpense(
        SqlConnection conn, SqlTransaction tx, int contract, SqlWriteFeedCursor owner, SqlWriteFeedCursor observed,
        OwnExpense expense, CancellationToken ct, string nonce,bool ordinaryHint)
    {
        // Start at the exact grid publication, not a newer parent/idle cursor. Even an
        // unrelated event, truncated window or changed admission uses the canonical full read.
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,
            probeCursor: expense.Published, probeKinds: expense.Kinds,
            retainedDisplayed: owner.Version < expense.Published.Version ? owner : expense.Published);
        if (!checkpoint.Cursor.IsCompletedContinuationOf(owner) || !checkpoint.Cursor.IsCompletedContinuationOf(observed))
            throw new SqlWriteDependencyException("Изменилось поколение истории итогов S-01.");
        return (checkpoint, TryReadOwnArticle(conn, tx, contract, expense, checkpoint, ct)
            ?? ReadOwnedTotals(conn, tx, contract, checkpoint, ct, nonce,ordinaryHint:ordinaryHint));
    }

    // Shared Snapshot-local readback. A missing proof is not an edit or a
    // request to replay a write: both readers go back to their full projection.
    internal static OwnedTotals? TryReadOwnArticle(SqlConnection conn, SqlTransaction tx, int contract,
        OwnExpense expense, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint, CancellationToken ct, ParentBasis? basis = null)
    {
        if (expense.Before.ContractId != contract) return null;
        try
        {
            return expense.ProjectPublication(checkpoint,
                () => SqlTotalsArticleOriginal.Read(conn, tx, contract, ct, schema32Fixture: true, stageGroup: expense.Before.ExtendedOwner), basis);
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException or OverflowException) { return null; }
    }

    internal static Task<OwnedTotals> CaptureOwnedTotalsAsync(string connection, string nonce,
        int contractId, SqlWriteFeedCursor displayed, CancellationToken token = default,
        SqlWriteFeedCursor? observed = null, SqlWriteFeedCursor? published = null, OwnedSummarySource? summary = null, OwnExpense? expense = null,
        Action<CostTotalsData, SqlWriteFeedCursor>? displayReady = null,bool ordinaryHint=false,
        SqlFinancialGraphOriginal.UnchangedSummarySource? ordinaryOpeningSource=null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            bool OpeningHint(SqlFeedSnapshot.OwnedProjectionCheckpoint current)
            {
                if(ordinaryHint && ReferenceEquals(ordinaryOpeningSource?.Cursor,displayed) &&
                    SqlServerCostSummary.CanOmitOrdinarySaleOpening(ordinaryOpeningSource,nonce,contractId,current))
                {
                    StartupTrace.Mark("totals_ordinary_sale_opening_known_non_sum_skipped");
                    return false;
                }
                return ordinaryHint;
            }
            if (expense?.CanProbe(nonce,contractId,published,observed) == true)
                return ReadOwnExpense(conn,tx,contractId,displayed,observed!,expense,ct,nonce,ordinaryHint).Data;
            if (summary is { } cached && cached.Matches(conn, contractId, displayed))
            {
                var initial=observed is null && published is null;
                var retired=expense is null && cached.CoversRetiredTotals(nonce,displayed,observed,published);
                if(initial || retired)
                {
                    // Start at Summary's exact observation, retaining the
                    // oldest old Totals/parent display floor; history loss
                    // never becomes a borrowed projection or retained Undo.
                    var checkedSummary = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                        probeCursor: cached.Observed, probeKinds: cached.EnabledKinds,
                        retainedDisplayed:SqlFeedSnapshot.OldestDisplayed(displayed,published),sealLinkedRead:retired);
                    if (!checkedSummary.Cursor.IsCompletedContinuationOf(cached.Observed) ||
                        observed is not null && !checkedSummary.Cursor.IsCompletedContinuationOf(observed))
                        throw new SqlWriteDependencyException("Изменилось поколение истории итогов S-01.");
                    (OwnedTotals Loan,long CompanyId)? retiredArticle=null;
                    if(checkedSummary.Unchanged && !checkedSummary.HistoryLost)
                    {
                        var loan=ReadOwnedTotalsFromSummary(conn, tx, contractId, cached, checkedSummary, ct, nonce,
                            retired ? null : displayReady);
                        if(!retired)return loan;
                        // A fresh native article original and complete header
                        // witness must retain the existing company input lane.
                        if(loan.Original?.LegalOwner?.CompanyId==cached.RetiredCompanyId && loan.HasOwnHeaderBasis(nonce))
                        {
                            StartupTrace.Mark("totals_summary_retired_publication_reused");
                            displayReady?.Invoke(loan.Totals,loan.Cursor);
                            return loan;
                        }
                        StartupTrace.Mark("totals_summary_retired_header_refused");
                        // The loan's fresh positive direct article read belongs
                        // to THIS Snapshot, even if its header display cannot
                        // be borrowed. The full fallback still reads the
                        // canonical financial rows and native client header.
                        if(loan.Original is not null && cached.RetiredCompanyId is long company)
                            retiredArticle=(loan,company);
                    }
                    return ReadOwnedTotals(conn, tx, contractId, checkedSummary, ct, nonce, displayReady,ordinaryHint,
                        retiredArticle:retiredArticle);
                }
            }
            // The newer floor admits the snapshot, but either witness may
            // independently prove that local history must be retired.
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                displayed: displayed, probeCursor: observed, retainedDisplayed: published);
            if (observed is not null && !checkpoint.Cursor.IsCompletedContinuationOf(observed))
                throw new SqlWriteDependencyException("Изменилось поколение истории итогов S-01.");
            return ReadOwnedTotals(conn, tx, contractId, checkpoint, ct, nonce, displayReady,OpeningHint(checkpoint));
        }, token);

    internal static Task<(SqlFeedSnapshot.OwnedProjectionCheckpoint Checkpoint, OwnedTotals? Data)> PollOwnedTotalsAsync(
        string connection, string nonce, int contractId, SqlWriteFeedCursor owner,
        SqlWriteFeedCursor? observed, IReadOnlySet<string>? kinds, CancellationToken token,
        SqlWriteFeedCursor? published = null, OwnExpense? expense = null,bool ordinaryHint=false) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            if (expense?.CanProbe(nonce,contractId,published,observed) == true)
            {
                var read=ReadOwnExpense(conn,tx,contractId,owner,observed!,expense,ct,nonce,ordinaryHint);
                return (read.Checkpoint, (OwnedTotals?)read.Data);
            }
            var canProbe = kinds is not null && observed?.IsCompletedContinuationOf(owner) == true &&
                (published is null || observed.IsCompletedContinuationOf(published));
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                displayed: canProbe ? null : owner,
                probeCursor: observed,
                probeKinds: canProbe ? kinds : null, retainedDisplayed: canProbe ? SqlFeedSnapshot.OldestDisplayed(owner,published) : published ?? owner);
            var data = !checkpoint.Unchanged && checkpoint.Cursor.IsCompletedContinuationOf(owner) &&
                (observed is null || checkpoint.Cursor.IsCompletedContinuationOf(observed))
                ? ReadOwnedTotals(conn, tx, contractId, checkpoint, ct, nonce,ordinaryHint:ordinaryHint) : null;
            return (Checkpoint: checkpoint, Data: data);
        }, token);

    internal static (CostSummaryAmounts.Snapshot? Opening,CostSummaryAmounts.Snapshot? Indexed) PrepareOwnedTotalsAmounts(
        CostSummaryData summary,bool canRetainOpening,bool prepareFinancial,CancellationToken token)
    {
        if (!canRetainOpening || summary.Rows is not SqlServerCostSummary.OpeningRows rows || !rows.IsOwner(summary))
            return default;
        var opening=CostSummaryAmounts.PrepareSnapshot(summary,token);
        // TryPrepareIndexedSnapshot records the actual indexed copy against
        // this exact fold. Never create an unrelated duplicate, or index an
        // inexact sum as if it were eligible for sparse native reconciliation.
        return (opening,prepareFinancial ? CostSummaryAmounts.TryPrepareIndexedSnapshot(opening,token) : null);
    }

    internal static OwnedTotals ReadOwnedTotals(SqlConnection conn, SqlTransaction tx, int contractId,
        SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint, CancellationToken ct, string nonce,
        Action<CostTotalsData, SqlWriteFeedCursor>? displayReady = null,bool ordinaryHint=false,
        (OwnedTotals Loan,long CompanyId)? retiredArticle=null)
    {
        var capture = new DisplayMetadataCapture
        {
            Client = !checkpoint.HistoryLost && !checkpoint.Cursor.IsPartial &&
                checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                checkpoint.EnabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind) &&
                checkpoint.EnabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind) ? new(requireNative:true) : null
        };
        var suppliers = checkpoint.EnabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind)
            ? new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness>() : null;
        var openingSales=!checkpoint.HistoryLost && checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)
            ? SqlOrdinarySaleOpening.Begin(tx,contractId,nonce,checkpoint.Cursor,ordinaryHint):null;
        if(openingSales is not null)StartupTrace.Mark("totals_ordinary_sale_opening_sql");
        var summary = SqlServerCostSummary.Summary(conn, contractId, out var document, out var rules, ct,
            transaction: tx, rehearsalSchema: 32, totalsMetadata: capture, openingSummary: true, supplierWitnesses: suppliers,
            includeSupplierAbsences: checkpoint.EnabledKinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind),
            includeProcurementIdentity: checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind),
            openingSales:openingSales);
        if (document is null || document.Id != contractId || capture.Value is not { } metadata)
            throw new SqlWriteDependencyException("Документ итогов недоступен.");
        // One arithmetic fold owns the native opening. If the mixed/header
        // lane needs a private index, Summary may later borrow that very index
        // through its existing exact openingAmounts proof.
        var mayPrepareFinancial=capture.Client?.Basis is not null && metadata.StageOf is null && !metadata.FromStages;
        var (openingAmounts,prepared)=PrepareOwnedTotalsAmounts(summary,
            !checkpoint.HistoryLost && !checkpoint.Cursor.IsPartial && !metadata.Locked,mayPrepareFinancial,ct);
        var totals = BuildTotalsFromMetadata(summary, document, rules, metadata, ct, prepared ?? openingAmounts);
        if (mayPrepareFinancial && openingAmounts is not null && totals.Lines is List<CostTotalsLine> lines)
            totals = totals with { Lines = lines.AsReadOnly() };
        // Keep the existing guard fast path for stages; neither route reuses
        // a writer original from a different tab or older SQL Snapshot.
        var result = CompleteOwnedTotals(conn, tx, contractId, document, totals, checkpoint, ct,
            stageGroupHint: metadata.StageOf is not null || metadata.FromStages, displayReady: displayReady,
            retiredArticle:retiredArticle) with
        {
            Opening = checkpoint.HistoryLost || metadata.Locked ? null :
                new(nonce, summary, rules, suppliers) { Amounts = openingAmounts,
                    OrdinarySales=OrdinarySalePublication<CostSummaryRow>.OpeningPublicationFor(summary,checkpoint.Cursor) }
        };
        if(prepared is not {Exact:true} || capture.Client?.Basis is not { } basis) return result;
        // Header-only legal evidence cannot authorize the plain mixed root lane.
        if(result.Original is {} original && SqlTotalsArticleCommand.CompanyClientReadback(original))
            return result with { RetainedHeader=SqlFinancialArticleSnapshot.FromOpening(result,prepared,basis,nonce,ct,headerOnly:true) };
        return result with { MixedFinancial = SqlFinancialArticleSnapshot.FromOpening(result, prepared, basis, nonce, ct) };
    }

    // The calling mixed FIFO verifier has proved the exact root and article receipts (including their
    // before/after images) in THIS checkpoint's window. Never reuse this as write admission.
    internal static OwnedTotals? TryReadMixedRoot(SqlConnection conn, SqlTransaction tx, string nonce,
        OwnedTotals before, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,IReadOnlyList<(long Id,SqlPositionNumericField Field)> positions,IReadOnlyList<SqlTotalsArticle> articles,
        IReadOnlyDictionary<long,EstimateReader.LiteralDisplayRow> rows,CancellationToken token)
    {
        if (before.MixedFinancial is not { } source || before.Opening?.Nonce != nonce || !source.OwnsOpening(before.Opening) ||
            !ReferenceEquals(before.Original,source.Original) || !ReferenceEquals(before.Cursor,source.Cursor) ||
            !ReferenceEquals(before.Totals,source.Totals) || !ReferenceEquals(before.Document,source.Summary.DocumentTotals) ||
            before.HistoryLost || checkpoint.HistoryLost || !checkpoint.EnabledKinds.SetEquals(before.EnabledKinds) ||
            checkpoint.Window is not { } page || !ReferenceEquals(page.Cursor,checkpoint.Cursor) ||
            !CostSummaryOrigin.Matches(source.Summary,conn,checked((int)source.View.ContractId))) return null;
        var refresh = source.ReadMixedRootWindow(conn,tx,nonce,page,positions,articles,rows,token);
        if (refresh?.Next is not { } next || refresh.ClientCalculation != SqlClientCalculation.ExactDelta ||
            refresh.Readback.ArticleOriginal is not { } fresh || !ReferenceEquals(next.Cursor,checkpoint.Cursor)) return null;
        return new(next.Totals,fresh,checkpoint.Cursor,checkpoint.EnabledKinds,false) { Document = next.Summary.DocumentTotals };
    }

    // Pure owner/shape check; CompleteOwnedTotals additionally requires the
    // checkpoint's existing native read seal on the SAME SQL transaction.
    // A missing/negative reader result is never retained.
    internal static SqlTotalsArticleOriginal? MatchRetiredSummaryArticle(OwnedTotals loan,long companyId,int contractId,
        ContractTotals document,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,bool stageGroupHint) =>
        !stageGroupHint && companyId>0 && document.Id==contractId && document.Kind=="kp" &&
        checkpoint.Unchanged && !checkpoint.HistoryLost && !checkpoint.Cursor.IsPartial &&
        checkpoint.EnabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind) &&
        !loan.HistoryLost && ReferenceEquals(loan.Cursor,checkpoint.Cursor) &&
        loan.EnabledKinds.SetEquals(checkpoint.EnabledKinds) && Equals(loan.Document,document) &&
        loan.Original is {Schema32Fixture:true,StageGroup:false,LegalOwner:{Kind:"kp",CompanyId:long company}} original &&
        company==companyId && original.ContractId==contractId && original.ProtocolEpoch==checkpoint.Cursor.ProtocolEpoch &&
        string.Equals(original.Form.Value as string ?? "",document.Form,StringComparison.Ordinal) &&
        SqlTotalsArticleCommand.CompanyClientReadback(original) ? original:null;

    private static OwnedTotals CompleteOwnedTotals(SqlConnection conn, SqlTransaction tx, int contractId,
        ContractTotals document, CostTotalsData totals, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        CancellationToken ct, bool stageGroupHint = false, Action<CostTotalsData, SqlWriteFeedCursor>? displayReady = null,
        (OwnedTotals Loan,long CompanyId)? retiredArticle=null)
    {
        // The entire financial projection is complete. A cold read-only grid may
        // display these actual figures while writer originals and COMMIT are pending.
        // This is the same instance returned by the completed snapshot.
        ct.ThrowIfCancellationRequested();
        if (!checkpoint.HistoryLost && !checkpoint.Cursor.IsPartial) displayReady?.Invoke(totals, checkpoint.Cursor);
        SqlTotalsArticleOriginal? original = null;
        if (checkpoint.EnabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind))
        {
            if(retiredArticle is {} held && ReferenceEquals(conn,tx.Connection) && checkpoint.IsLinkedReadIn(tx))
                original=MatchRetiredSummaryArticle(held.Loan,held.CompanyId,contractId,document,checkpoint,stageGroupHint);
            if(original is not null) StartupTrace.Mark("totals_native_article_read_reused");
            else
                try
                {
                    StartupTrace.Mark("totals_native_article_read");
                    original = SqlTotalsArticleOriginal.ReadDirectOwned(conn, tx, contractId, document.Kind, ct,
                        stageGroupHint: stageGroupHint);
                }
                catch (SqlWriteDependencyException) { /* canonical read-only projection; no writer fallback */ }
        }
        ct.ThrowIfCancellationRequested();
        return new OwnedTotals(totals, original, checkpoint.Cursor, checkpoint.EnabledKinds, checkpoint.HistoryLost) { Document = document, MinimumValidVersion = checkpoint.MinimumValidVersion };
    }

    // Caller supplies the summary from the same revision-checked read.
    public static CostTotalsData Totals(SqlConnection conn, int contractId, CostSummaryData summary,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (contractId <= 0) throw new ArgumentException("Документ не найден.");
        if (!CostSummaryOrigin.Matches(summary, conn, contractId))
            throw new InvalidOperationException("Сводная относится к другому документу или подключению. Обновите данные.");
        var documentTotals = GmcSmeta.Core.Domain.Totals.ReadSqlBatch(
            conn, new ContractReadScope(new[] { contractId }), out var rules, token: token).SingleOrDefault();
        return BuildTotals(conn, contractId, summary, documentTotals, rules, token);
    }

    private static OwnedTotals ReadOwnedTotalsFromSummary(SqlConnection conn, SqlTransaction tx, int contractId,
        OwnedSummarySource source, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint, CancellationToken ct,string nonce,
        Action<CostTotalsData, SqlWriteFeedCursor>? displayReady = null)
    {
        var summary = source.Summary.Data;
        var document = summary.DocumentTotals!;
        // The same completed native Summary opening may also lend its exact
        // display metadata. Otherwise read the seven article inputs as before.
        // CompleteOwnedTotals independently reads the CURRENT writer authorisation.
        CostTotalsData totals;
        DisplayMetadata metadata;
        using (StartupTrace.Measure("cost_totals_projection_and_metadata"))
        {
            var borrowedMetadata=source.SameOpeningMetadata(nonce,checkpoint);
            metadata = borrowedMetadata ?? ReadTotalsMetadata(conn, contractId, ct, tx);
            if(borrowedMetadata is not null)StartupTrace.Mark("totals_summary_metadata_reused");
            totals = BuildTotalsFromMetadata(summary, document, source.Rules, metadata, ct, source.Summary);
        }
        var result=CompleteOwnedTotals(conn, tx, contractId, document, totals, checkpoint, ct,
            stageGroupHint: metadata.StageOf is not null || metadata.FromStages, displayReady: displayReady);
        return RetainSummaryHeader(result,source,checkpoint,nonce,ct);
    }

    // Same exact native Summary opening and its unchanged feed cut. Unlike a
    // cold full Totals read, this carries ZERO mixed-root writer authority.
    internal static OwnedTotals RetainSummaryHeader(OwnedTotals result,OwnedSummarySource source,
        SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,string nonce,CancellationToken token)
    {
        if(source.HeaderClient is not {} held || held.Nonce!=nonce || !source.Summary.Exact || result.HistoryLost || checkpoint.HistoryLost || !checkpoint.Unchanged ||
            !ReferenceEquals(result.Cursor,checkpoint.Cursor) || checkpoint.Window is not {Notifications.Count:0,HasSilentJournalEntries:false,MoreInWindow:false,RequiresResync:false} page ||
            !ReferenceEquals(page.Cursor,checkpoint.Cursor) || !page.HasValidContinuationFrom(source.Published) ||
            source.Observed.Version!=source.Published.Version || !source.Observed.IsCompletedContinuationOf(source.Published) ||
            !checkpoint.EnabledKinds.SetEquals(source.EnabledKinds) || !result.EnabledKinds.SetEquals(source.EnabledKinds) ||
            !ReferenceEquals(source.Summary.Data.DocumentTotals,held.Basis.Document)) return result;
        var opening=new SummaryOpening(nonce,source.Summary.Data,source.Rules,null);
        return result with {RetainedHeader=SqlFinancialArticleSnapshot.FromOpening(result with {Opening=opening},source.Summary,held.Basis,nonce,token,headerOnly:true)};
    }

    // Shared scalar projection for canonical full read and scoped readback.
    // The domain Totals algorithm owns client sums; this only projects them.
    internal static decimal DisplayVat(ContractTotals? totals, bool vatTop) =>
        vatTop ? Math.Round(totals?.Vat ?? 0m, 2) : 0m;

    internal static CostTotalsData ApplyFinancialAmounts(CostTotalsData before,
        CostSummaryAmounts amounts, ContractTotals document, int noCost) =>
        ApplyFinancialAmounts(before,amounts.MaterialCost,amounts.WorkCost,document,noCost);

    internal static CostTotalsData ApplyFinancialAmounts(CostTotalsData before,
        decimal materialCost, decimal workCost, ContractTotals document, int noCost)
    {
        if (before.Lines.Count != 7 || before.Lines[0].Key != "mat" || before.Lines[1].Key != "smr")
            throw new InvalidOperationException("Canonical financial lines required.");
        // Carry the same amounts as Summary through the subtotal. Rounding
        // each derived article here loses fractions before the UI adds them.
        // Article-only or metadata changes need no replacement line buffer.
        var mat = before.Lines[0];
        var smr = before.Lines[1];
        var matChanged = mat.Cost != materialCost || mat.Sell != document.Materials;
        var smrChanged = smr.Cost != workCost || smr.Sell != document.Smr;
        var lines = before.Lines;
        if (matChanged || smrChanged)
        {
            var changed = before.Lines.ToArray();
            if (matChanged) changed[0] = mat with { Cost = materialCost, Sell = document.Materials };
            if (smrChanged) changed[1] = smr with { Cost = workCost, Sell = document.Smr };
            lines = Array.AsReadOnly(changed);
        }
        var next = before with
        {
            Lines = lines,
            NoCost = noCost, VatRate = document.VatRate, Vat = DisplayVat(document, before.VatTop),
            Total = document.Total, DiscountPercent = document.DiscountPercent
        };
        return next == before ? before : next;
    }

    // Read the contract metadata and the existence of a real allocated stage
    // in the same statement. The write-side locked check is intentionally independent.
    private const string TotalsMetadataColumns =
        "c.locked, c.stage_of, c.smr_mode, c.form, c.pnr_cost, c.pnr_amount, c.transport_cost, " +
        "c.transport_amount, c.consumables_cost, c.other_cost, c.reserve_cost, " +
        "CONVERT(bigint, CASE WHEN EXISTS (SELECT 1 FROM dbo.contracts stage " +
        "WHERE stage.stage_of=c.id AND stage.stage_sum IS NOT NULL AND ISNULL(stage.stage_rest,0)=0) " +
        "THEN 1 ELSE 0 END)";
    private const string TotalsMetadataFrom = " FROM dbo.contracts c WHERE c.id=@id";
    internal const string TotalsMetadataReadSql = "SELECT " + TotalsMetadataColumns + TotalsMetadataFrom;
    // Legacy terms use unqualified contracts. Never assume that our dbo row supplies
    // them when another default schema (or an unresolved object) prevents exact identity.
    internal const string OpeningMetadataAndTermsSql = "SELECT " + TotalsMetadataColumns + ", " +
        GmcSmeta.Core.Domain.Totals.OpeningTermsColumns + TotalsMetadataFrom;

    internal static (DisplayMetadata Metadata, TotalsContract? Terms) ReadOpeningHeader(
        System.Data.Common.DbDataReader r, int contract, CancellationToken token)
    {
        if (r.FieldCount != 23) throw new InvalidDataException("Неверный состав реквизитов итогов.");
        var metadata = ReadDisplayMetadata(r, token);
        return (metadata, GmcSmeta.Core.Domain.Totals.ReadOpeningTerms(r, contract, 12));
    }

    // Display projection: preserve SQL NULL here because Summary distinguishes
    // a missing article from explicit zero. Totals converts to its prior UI
    // conventions only after reading the same exact values.
    internal sealed record DisplayMetadata(bool Locked,int? StageOf,string SmrMode,string Form,
        decimal? PnrCost,decimal? PnrAmount,decimal? TransportCost,decimal? TransportAmount,
        decimal? Consumables,decimal? Other,decimal? Reserve,bool FromStages);

    internal sealed class DisplayMetadataCapture
    {
        internal DisplayMetadata? Value { get; set; }
        internal GmcSmeta.Core.Domain.Totals.ClientCapture? Client { get; init; }
    }

    internal static DisplayMetadata ReadDisplayMetadata(IDataRecord r, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        decimal? Article(int index) => r.IsDBNull(index) ? null :
            Money.FromDouble(Convert.ToDouble(r.GetValue(index), CultureInfo.InvariantCulture));
        var fromStages = SqlFlag.Read(r, 11);
        return new(SqlFlag.Read(r, 0), r.IsDBNull(1) ? null : SqlInteger.ReadInt32(r, 1),
            r.IsDBNull(2) ? "sum" : r.GetString(2), r.IsDBNull(3) ? "" : r.GetString(3),
            Article(4), Article(5), Article(6), Article(7), Article(8), Article(9), Article(10), fromStages);
    }

    internal static CostTotalsData BuildTotals(SqlConnection conn, int contractId,
        CostSummaryData summary, ContractTotals? totals, TagRules rules, CancellationToken token,
        SqlTransaction? transaction = null, CostSummaryAmounts.Snapshot? prepared = null)
    {
        token.ThrowIfCancellationRequested();
        if (prepared is not null && !ReferenceEquals(prepared.Data, summary))
            throw new ArgumentException("Prepared amounts belong to another summary.", nameof(prepared));
        using var timing = StartupTrace.Measure("cost_totals_projection_and_metadata");
        var metadata = ReadTotalsMetadata(conn, contractId, token, transaction);
        return BuildTotalsFromMetadata(summary, totals, rules, metadata, token, prepared);
    }

    private static DisplayMetadata ReadTotalsMetadata(SqlConnection conn, int contractId, CancellationToken token,
        SqlTransaction? transaction)
    {
        StartupTrace.Mark("totals_metadata_sql");
        using (var read = new SqlCommand(TotalsMetadataReadSql, conn))
        {
            if (transaction is not null) read.Transaction = transaction;
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var cancellation = SqlReadCancellation.Register(read, token);
            using var r = SqlReadCancellation.ExecuteReader(read, token);
            var found = r.Read();
            token.ThrowIfCancellationRequested();
            if (!found) throw new ArgumentException("Документ не найден.");
            return ReadDisplayMetadata(r, token);
        }
    }

    internal static CostTotalsData BuildTotalsFromMetadata(CostSummaryData summary, ContractTotals? totals,
        TagRules rules, DisplayMetadata metadata, CancellationToken token, CostSummaryAmounts.Snapshot? prepared = null)
    {
        var noCost = prepared?.NoCost ?? 0;
        var amounts = prepared?.Amounts ?? CostSummaryAmounts.CalculateForTotals(summary, token, out noCost);
        var (locked,stageOf,smrMode,form,pnrCost,pnrAmount,transportCost,transportAmount,consumables,other,reserve,fromStages) = metadata;
        var smrEditable = !locked && smrMode == "sum" && (stageOf is not null || !fromStages);
        var vatTop = rules.Has(form, "vat_top");
        token.ThrowIfCancellationRequested();
        return ProjectTotals(amounts, totals, noCost, vatTop, locked, smrEditable,
            pnrCost ?? 0m, pnrAmount ?? 0m, transportCost ?? 0m, transportAmount ?? 0m,
            consumables ?? 0m, other ?? 0m, reserve ?? 0m);
    }

    // The full SQL reader and offline parity checks use this exact projection.
    // Keep the native-derived decimal amounts until the UI formats the subtotal.
    internal static CostTotalsData ProjectTotals(CostSummaryAmounts amounts, ContractTotals? totals,
        int noCost, bool vatTop, bool locked, bool smrEditable,
        decimal pnrCost, decimal pnrAmount, decimal transportCost, decimal transportAmount,
        decimal consumables, decimal other, decimal reserve)
    {
        var lines = new List<CostTotalsLine>
        {
            new("mat", "Материалы", amounts.MaterialCost, totals?.Materials ?? 0m, false, false),
            new("smr", "СМР (монтаж)", amounts.WorkCost, totals?.Smr ?? 0m, false, smrEditable),
            new("pnr", "ПНР (пусконаладка)", CostArticleProjection.DisplayCost(pnrCost), pnrAmount, true, !locked),
            new("trans", "Транспортные", CostArticleProjection.DisplayCost(transportCost), transportAmount, true, !locked),
            new("consumables", "Расходные материалы", CostArticleProjection.DisplayCost(consumables), null, true, false),
            new("other", "Прочие расходы", CostArticleProjection.DisplayCost(other), null, true, false),
            new("reserve", "Непредвиденные", CostArticleProjection.DisplayCost(reserve), null, true, false),
        };
        return new CostTotalsData(lines, noCost, vatTop, totals?.VatRate ?? 0m,
            DisplayVat(totals, vatTop), totals?.Total ?? 0m, locked, smrEditable)
        {
            DiscountPercent = totals?.DiscountPercent ?? 0m,
        };
    }

    /// <summary>
    /// Записать статью «Итогов» (cost_totals_view._changed → services.update_contract):
    /// подписанная смета блокирует суммы клиенту; smr_amount вводится как ИТОГ СМР —
    /// без вычитания цен материалов по названию строки.
    /// </summary>
    public static SqlServerDatabase.SaveResult SaveTotalsField(string connectionString, int contractId,
        string field, decimal? value, string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        var problem = ValidateTotalsField(field, ref value);
        if (problem is not null) return SqlServerDatabase.SaveResult.Fail(problem, expectedRevision);
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? documentBefore;
        try { documentBefore = SqlServerDatabase.RequireDocumentBaseline(conn, tx, contractId, expectedRevision, rev, documentBaseline); }
        catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
        var result = SaveTotalsFieldCore(conn, tx, contractId, field, value, rev);
        if (!result.Saved) return result;
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        var receipt = SqlServerDatabase.DocumentWriteReceipt(conn, tx, contractId, expectedRevision, rev, updated, documentBefore);
        tx.Commit();
        return receipt;
    }

    private static string? ValidateTotalsField(string field, ref decimal? value) =>
        SqlTotalsArticlePolicy.TryFind(field, out var article)
            ? SqlTotalsArticlePolicy.Validate(article, ref value)
            : "Эта статья не редактируется.";

    // The caller owns the transaction and revision; used by local Undo as well.
    internal static SqlServerDatabase.SaveResult SaveTotalsFieldCore(SqlConnection conn, SqlTransaction tx,
        int contractId, string field, decimal? value, string rev)
    {
        var problem = ValidateTotalsField(field, ref value);
        if (problem is not null) return SqlServerDatabase.SaveResult.Fail(problem, rev);
        bool locked, fromStages = false;
        string smrMode = "sum", form = "";
        int? stageOf;
        decimal old = 0m;
        using (var read = new SqlCommand(
            "SELECT locked, stage_of, smr_mode, form, pnr_cost, transport_cost, consumables_cost, " +
            "other_cost, reserve_cost, pnr_amount, transport_amount, smr_amount, smr_percent " +
            "FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE id=@id AND ISNULL(stage_rest,0)=0 " +
            "AND EXISTS (SELECT 1 FROM dbo.objects o WITH (HOLDLOCK) WHERE o.id=dbo.contracts.object_id AND ISNULL(o.archived,0)=0)", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var r = read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Документ не найден.", rev);
            locked = SqlFlag.Read(r, 0);
            stageOf = r.IsDBNull(1) ? null : SqlInteger.ReadInt32(r, 1);
            smrMode = r.IsDBNull(2) ? "sum" : r.GetString(2);
            form = r.IsDBNull(3) ? "" : r.GetString(3);
            var values = new Dictionary<string, decimal>();
            for (var i = 0; i < 9; i++)
            {
                var name = i switch
                {
                    0 => "pnr_cost", 1 => "transport_cost", 2 => "consumables_cost", 3 => "other_cost",
                    4 => "reserve_cost", 5 => "pnr_amount", 6 => "transport_amount",
                    7 => "smr_amount", _ => "smr_percent",
                };
                values[name] = r.IsDBNull(4 + i) ? 0m
                    : Money.FromDouble(Convert.ToDouble(r.GetValue(4 + i), CultureInfo.InvariantCulture));
            }
            old = values.GetValueOrDefault(field);
        }
        if ((field == "pnr_amount" || field == "transport_amount") && locked)
            return SqlServerDatabase.SaveResult.Fail("Смета подписана — сумму клиенту здесь не поменять", rev);
        if (field is "smr_amount" or "smr_percent")
        {
            using (var stages = new SqlCommand(
                "SELECT TOP(1) 1 FROM dbo.contracts WHERE stage_of=@id AND stage_sum IS NOT NULL " +
                "AND ISNULL(stage_rest,0)=0", conn, tx))
            {
                stages.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
                fromStages = stages.ExecuteScalar() is not null;
            }
            var requiredMode = field == "smr_percent" ? "percent" : "sum";
            var smrEditable = !locked && smrMode == requiredMode && (stageOf is not null || !fromStages);
            if (!smrEditable)
                return SqlServerDatabase.SaveResult.Fail("Этот итог СМР рассчитывается или заблокирован", rev);
        }
        // smr_amount is already the complete document amount. Position names
        // never contribute an implicit second amount.

        var details = $"{field}: «{(old == 0m ? "" : old.ToString(CultureInfo.InvariantCulture))}» → " +
                      $"«{(value is null or 0m ? "" : value.Value.ToString(CultureInfo.InvariantCulture))}»";
        using (var update = new SqlCommand(
            $"UPDATE dbo.contracts SET [{field}]=@v WHERE id=@id", conn, tx))
        {
            update.Parameters.Add("@v", SqlDbType.Float).Value =
                value is null ? DBNull.Value : (object)(double)value.Value;
            update.Parameters.AddWithValue("@id", contractId);
            if (update.ExecuteNonQuery() != 1)
                throw new DBConcurrencyException("Документ исчез при сохранении итога.");
        }
        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'contract',@id,N'update',@details,@contract,NULL)", conn, tx))
        {
            log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            log.Parameters.AddWithValue("@id", contractId);
            log.Parameters.AddWithValue("@details", details);
            log.Parameters.AddWithValue("@contract", contractId);
            log.ExecuteNonQuery();
        }
        return new SqlServerDatabase.SaveResult(true, null, rev);
    }
}

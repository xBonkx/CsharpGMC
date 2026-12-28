using System.Collections.ObjectModel;
using System.Collections.Frozen;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using DomainTotals = GmcSmeta.Core.Domain.Totals;

namespace GmcSmeta.Core.Db;

/// <summary>Candidate coherent full financial bootstrap for the same narrow
/// plain KP as the article writer. Explicit root/client projection modes
/// reuse canonical contract totals. No WPF admission or writer.</summary>
public sealed class SqlFinancialArticleSnapshot
{
    public SqlTotalsArticleOriginal Original { get; }
    public SqlNoteFeedView View { get; }
    public SqlWriteFeedCursor Cursor { get; }
    public CostSummaryData Summary => Amounts.Data;
    public CostTotalsData Totals { get; }
    public CostSummaryAmounts.Snapshot Amounts { get; }
    private readonly DomainTotals.ClientBasis? clientBasis;
    private readonly string? fixtureNonce;
    private readonly SqlServerCostTotals.SummaryOpening? mixedOpening;
    private const SqlPositionFeedFields OwnedFinancialAdmission = SqlPositionFeedFields.Numeric |
        SqlPositionFeedFields.ProcurementAll | SqlPositionFeedFields.ContractTotalsArticles;
    internal bool HasExactClientBasis => clientBasis is not null;
    internal bool OwnsOpening(SqlServerCostTotals.SummaryOpening? source) =>
        mixedOpening is not null && ReferenceEquals(mixedOpening,source);

    // A header-only receipt may retain derived SMR from the exact published
    // raw client basis. This is not a new edit/FIFO or graph publication.
    internal bool OwnsHeader(string? nonce,SqlTotalsArticleOriginal? original,SqlWriteFeedCursor floor,
        CostTotalsData totals,ContractTotals? document) =>
        fixtureNonce is not null && fixtureNonce==nonce && clientBasis is not null && !Cursor.IsPartial &&
        ReferenceEquals(Original,original) && ReferenceEquals(Cursor,floor) && ReferenceEquals(Totals,totals) &&
        ReferenceEquals(clientBasis.Document,document) && ReferenceEquals(Summary.DocumentTotals,document);

    // Loan the exact raw client calculator of this completed company opening.
    // The indexed amount snapshot is the prepared sibling of the native DTO,
    // never an equivalent-looking set of rows or a header from another visit.
    internal DomainTotals.ClientBasis? BorrowCompanyOpeningClient(SqlServerCostTotals.OwnedTotals read,
        SqlServerCostTotals.SummaryOpening opening,string nonce,(long ObjectId,long CompanyId) owner)
    {
        if (!ReferenceEquals(read.HeaderBasis,this) || !read.HasOwnHeaderBasis(nonce) ||
            !SqlTotalsArticleCommand.CompanyClientReadback(Original) ||
            Original.LegalOwner is not {} legal || legal.ObjectId!=owner.ObjectId || legal.CompanyId!=owner.CompanyId ||
            read.Opening is not {} native || !ReferenceEquals(native.Data,opening.Data) ||
            !ReferenceEquals(native.SameOpeningAmounts,opening.SameOpeningAmounts) ||
            native.Nonce!=nonce || opening.Nonce!=nonce ||
            opening.SameOpeningAmounts is not {Exact:true} fold ||
            !ReferenceEquals(CostSummaryAmounts.PreparedIndex(fold),Amounts)) return null;
        return clientBasis;
    }

    // Readback only: a fresh article original can consume the retained client
    // calculator only for the identical native company header. No writer loan.
    internal bool MatchesCompanyOpeningArticles(SqlTotalsArticleOriginal? fresh) =>
        fresh is not null && SqlTotalsArticleCommand.CompanyClientReadback(fresh) &&
        Original.SameIdentity(fresh) && Original.SmrMode.Equals(fresh.SmrMode) &&
        Original.Locked.Equals(fresh.Locked) && Original.SameStageEditability(fresh) &&
        SqlTotalsArticlePolicy.Articles.All(a=>Original.Value(a).Equals(fresh.Value(a)));

    // Caller has verified the complete own-only header window and all native
    // before/after article values. Reprice the same immutable root contributions.
    internal DomainTotals.ClientBasis? ProjectOwnHeader(SqlTotalsArticleOriginal fresh) =>
        clientBasis is {} basis && Original.SameIdentity(fresh) && Original.Locked.Equals(fresh.Locked) &&
        Original.SmrMode.Equals(fresh.SmrMode) && MatchesTerms(basis,Original)
            ? basis.TryReprice(Mode(fresh),Amount(fresh,SqlTotalsArticle.PnrAmount),Amount(fresh,SqlTotalsArticle.TransportAmount),
                Amount(fresh,SqlTotalsArticle.SmrAmount),Amount(fresh,SqlTotalsArticle.SmrPercent)) : null;

    // Keep an exact header-only continuation, not a new mixed opening. The
    // same root map/amount contributions remain immutable; only header/extra
    // values and their verified cursor advance. No SQL or row scan here.
    internal SqlFinancialArticleSnapshot? RetainOwnHeader(SqlTotalsArticleOriginal fresh,SqlWriteFeedCursor floor,
        DomainTotals.ClientBasis basis,CostTotalsData totals,CancellationToken token=default)
    {
        if (floor.IsPartial || !floor.IsCompletedContinuationOf(Cursor) || !MatchesTerms(basis,fresh) ||
            !TryProject(Summary,Totals,fresh,out var summary,out var grid)) return null;
        var document=basis.Document;
        summary=summary with { DocumentTotals=document,SmrContract=document.Smr };
        if (CostSummaryAmounts.TryUpdateSnapshot(Amounts,summary,token) is not {Exact:true} amounts ||
            !SqlServerCostTotals.ApplyFinancialAmounts(grid,amounts.Amounts,document,amounts.NoCost).SameTotals(totals)) return null;
        return new(fresh,View,floor,amounts,totals,basis,fixtureNonce);
    }

    // Display-only company Summary handoff. Its typed graph already owns the
    // raw maps and exact reservations; Totals independently checks its native
    // client operands and the same complete canonical cost publication. No
    // graph/receipt is changed and no new writer original is returned.
    internal bool MatchesCompanySummaryRootMoney(SqlFinancialGraphOriginal graph,
        CostSummaryAmounts.Snapshot source,IReadOnlyList<IReadOnlyList<SqlWriteChange>> roots,
        ContractTotals expected,CancellationToken token)
    {
        if(clientBasis is not {} basis || !SqlTotalsArticleCommand.CompanyClientReadback(Original) ||
            graph.Identity!=Original.LegalOwner || graph.FixtureNonce!=fixtureNonce ||
            !source.Exact || source.Amounts!=Amounts.Amounts || source.NoCost!=Amounts.NoCost ||
            source.Data.DocumentTotals!=basis.Document || roots.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            (!ReferenceEquals(source.Data,Summary) && SqlServerCostSummary.TryReuseEqualReadback(source.Data,Summary,token) is null))return false;
        return MatchesCompanySummaryRootOperands(basis,graph,source,roots,expected,token);
    }

    // The Summary native opening already captured this complete client basis
    // and the independent actual article original in the same Snapshot. No
    // synthetic OwnedTotals/header is created for the unvisited destination.
    internal static CostTotalsData? CompanySummaryColdBaseline(SqlTotalsArticleOriginal original,DomainTotals.ClientBasis basis,
        string nonce,TagRules rules,SqlFinancialGraphOriginal graph,CostSummaryAmounts.Snapshot source,
        IReadOnlyList<IReadOnlyList<SqlWriteChange>> roots,ContractTotals expected,CancellationToken token)
    {
        if(!SqlTotalsArticleCommand.CompanyClientReadback(original) || graph.Identity!=original.LegalOwner ||
            graph.FixtureNonce!=nonce || original.ProtocolEpoch!=graph.Identity.ProtocolEpoch ||
            roots.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || !MatchesSummaryColdBasis(original,basis,rules,source) ||
            !MatchesCompanySummaryRootOperands(basis,graph,source,roots,expected,token))return null;
        return BuildSummaryColdTotals(original,rules,source);
    }

    // Same native baseline as the company lane; this loan owns no legal or stage writer.
    internal static CostTotalsData? OrdinarySummaryColdBaseline(SqlTotalsArticleOriginal original,DomainTotals.ClientBasis basis,
        TagRules rules,CostSummaryAmounts.Snapshot source) =>
        original is {Schema32Fixture:true,LegalOwner:null,StageGroup:false,Locked.Value:false,LegalHasActs:false,
            StageGroupAllocated:false,StageHasTarget:false} && MatchesSummaryColdBasis(original,basis,rules,source)
            ? BuildSummaryColdTotals(original,rules,source) : null;

    internal bool MatchesOrdinarySummarySource(SqlTotalsArticleOriginal original,CostSummaryAmounts.Snapshot source,CancellationToken token) =>
        clientBasis is not null && Original is {Schema32Fixture:true,LegalOwner:null,StageGroup:false,Locked.Value:false} &&
        original.SameMixedHeader(Original) && source.Exact && source.Amounts==Amounts.Amounts && source.NoCost==Amounts.NoCost &&
        source.Data.DocumentTotals==clientBasis.Document &&
        (ReferenceEquals(source.Data,Summary) || SqlServerCostSummary.TryReuseEqualReadback(source.Data,Summary,token) is not null);

    private static bool MatchesSummaryColdBasis(SqlTotalsArticleOriginal original,DomainTotals.ClientBasis basis,
        TagRules rules,CostSummaryAmounts.Snapshot source) => !( !source.Exact ||
            source.Data.DocumentTotals is not {Kind:"kp"} document || !ReferenceEquals(document,basis.Document) ||
            original.ContractId!=document.Id || !original.Form.MatchesNative(document.Form) || !MatchesTerms(basis,original) ||
            source.Data.SmrContract!=document.Smr || SqlTotalsArticlePolicy.Articles.Any(a=>original.Value(a).Value is not (null or double)) ||
            !basis.MatchesDisplayed(source.Data.Rows) ||
            !basis.MatchesTerms(new TotalsContract(document.Id,document.Kind,document.Form,document.VatRate,Mode(original),
                Amount(original,SqlTotalsArticle.SmrAmount),Amount(original,SqlTotalsArticle.SmrPercent),
                Amount(original,SqlTotalsArticle.TransportAmount),Amount(original,SqlTotalsArticle.PnrAmount),document.DiscountPercent),rules) ||
            source.Data.RowRounding is {} rounding && rounding!=rules.RowRounding(document.Form));

    private static CostTotalsData? BuildSummaryColdTotals(SqlTotalsArticleOriginal original,TagRules rules,CostSummaryAmounts.Snapshot source)
    {
        var document=source.Data.DocumentTotals!;
        // These are the seven native articles, not reconstructed from the
        // Summary display strings. CompanyClientReadback excludes stages,
        // signed/linked and allocated owners. The canonical projector is shared.
        var before=SqlServerCostTotals.ProjectTotals(source.Amounts,document,source.NoCost,rules.Has(document.Form,"vat_top"),
            false,Mode(original)=="sum",Amount(original,SqlTotalsArticle.PnrCost),Amount(original,SqlTotalsArticle.PnrAmount),
            Amount(original,SqlTotalsArticle.TransportCost),Amount(original,SqlTotalsArticle.TransportAmount),
            Amount(original,SqlTotalsArticle.ConsumablesCost),Amount(original,SqlTotalsArticle.OtherCost),Amount(original,SqlTotalsArticle.ReserveCost));
        return TryProject(source.Data,before,original,out var summary,out var grid) &&
            ReferenceEquals(summary,source.Data) && ReferenceEquals(grid,before) ? before : null;
    }

    private static bool MatchesCompanySummaryRootOperands(DomainTotals.ClientBasis basis,SqlFinancialGraphOriginal graph,
        CostSummaryAmounts.Snapshot source,IReadOnlyList<IReadOnlyList<SqlWriteChange>> roots,
        ContractTotals expected,CancellationToken token)
    {
        var masks=new Dictionary<long,SqlPositionFeedFields>();
        var observed=new Dictionary<long,DomainTotals.ClientRow>();
        var ids=new HashSet<long>();
        foreach(var root in roots)
        {
            token.ThrowIfCancellationRequested();
            if(root.Count==0 || !ids.Add(root[0].Target.Id) ||
                !CostRowPreview.TryGetUniqueById(source.Data.Rows,root[0].Target.Id,SqlServerCostSummary.PreviewRowId,out var row) ||
                row is not {ProcurementIdentityKnown:true,Fact:false,FactPrice:null,Kids:false,Work:false})return false;
            var id=row.Id;
            SqlWriteValue? Raw(string field)=>graph.Graph.Cells.GetValueOrDefault(new(SqlWriteEntity.Position,id,field));
            if(Raw("system_id")?.MatchesNative(row.SystemId)!=true || Raw("qty") is not {} qty || Raw("price") is not {} price ||
                Raw("work_price") is not {} work || Raw("purchase_price") is not {} purchase ||
                DomainTotals.NativeClientValues.Read(qty.Value,price.Value,work.Value) is not {} native ||
                (qty.Value is double q?Money.FromDouble(q):0m)!=row.Qty ||
                (price.Value is double sale?Money.FromDouble(sale):0m)!=row.UPrice ||
                purchase.Value is not (null or double) || (purchase.Value is double p ? Money.FromDouble(p) : (decimal?)null)!=row.Plan)return false;
            // A missing procurement is an actual native range proof, not a
            // missing displayed supplier. Preserve NULL vs zero and do not
            // borrow even a read-only header when the two owners disagree.
            bool absent=graph.IndependentCompanyQuantities?.Contains(id)==true;
            if(row.NativeProcurementId is null
                ? !absent || row.Supplier.Length!=0 || row.NativeCostValues is not {SupplierKnown:true,SupplierId:null} costs ||
                    !costs.MatchesBefore("purchase_price",purchase) || !costs.MatchesBefore("cost_price",SqlWriteValue.From(null)) ||
                    row.NativeReadValues is not {} raw || !raw.MatchesSaleBefore("qty",qty) || !raw.MatchesSaleBefore("price",price)
                : absent || row.NativeProcurementId<=0)return false;
            var before=new DomainTotals.ClientRow(id,checked((int)row.SystemId),row.Qty,row.UPrice,
                work.Value is double w?Money.FromDouble(w):0m){Native=native};
            if(!basis.MatchesRow(before))return false;
            var after=before; var mask=(SqlPositionFeedFields)0;var fields=new HashSet<string>();
            foreach(var change in root)
            {
                if(change.Target.Entity!=SqlWriteEntity.Position || change.Target.Id!=id || !fields.Add(change.Target.Field) ||
                    Raw(change.Target.Field)?.Equals(change.Expected)!=true || change.Desired.Value is not double amount || !double.IsFinite(amount))return false;
                switch(change.Target.Field)
                {
                    case "qty": after=after with {Qty=Money.FromDouble(amount)};mask|=SqlPositionFeedFields.Quantity;break;
                    case "price": after=after with {Price=Money.FromDouble(amount)};mask|=SqlPositionFeedFields.SalePrice;break;
                    case "purchase_price": continue;
                    default:return false;
                }
                if(native.Apply(change,after) is not {} next)return false;
                native=next;
            }
            if(mask!=0){masks.Add(id,mask);observed.Add(id,after with {Native=native});}
        }
        return (masks.Count==0?basis:basis.TryAdvance(masks,observed,token))?.Document==expected;
    }

    internal bool MatchesCompanyArticleDisplay(ContractTotals expected,decimal transport,decimal pnr) =>
        SqlTotalsArticleCommand.CompanyClientReadback(Original) && clientBasis is {} basis &&
        basis.TryReprice(Mode(Original),pnr,transport,Amount(Original,SqlTotalsArticle.SmrAmount),Amount(Original,SqlTotalsArticle.SmrPercent))?.Document==expected;

    internal bool MatchesMixedRoot(EstimateRow row) =>
        !row.IsSystem && !row.IsSub && row.ParentPositionId is null && !row.OutOfKp && !row.IsAreaSummary &&
        View.FinancialRows?.Contains(row.Id) == true && View.FinancialProcurementsByRow is { } purchased &&
        !purchased.ContainsKey(row.Id) && clientBasis?.MatchesRow(new(row.Id,row.SystemId,row.Qty,row.Price,row.WorkPrice ?? 0m),displayOnly:true) == true;

    // Prove the existing one-root display against the exact, unrounded client basis.
    // Position work contributions cannot be inferred by adding to rounded displayed SMR.
    // System SMR also comes from this same frozen snapshot; no repeated database scan.
    internal bool MatchesRootImage(AcceptedMoneyImage image,EstimateDocument header,CancellationToken token)
    {
        if (clientBasis is not {} basis || Summary.DocumentTotals!=image.Basis.Totals || basis.Document!=image.Basis.Totals ||
            image.Basis.VatTop!=Totals.VatTop || image.Document.VatTop!=image.Basis.VatTop ||
            !Original.SmrMode.MatchesNative(image.Basis.SmrMode) || image.Document.SmrMode!=image.Basis.SmrMode ||
            image.Changes.Length is <1 or >2 || image.Positions.Count!=image.Changes.Length ||
            header.ContractId!=image.Basis.ContractId || header.SmrMode!=image.Document.SmrMode ||
            header.SmrPercent!=image.Document.SmrPercent || header.VatTop!=image.Document.VatTop ||
            image.Document.Totals.Transport!=header.Totals.Transport || image.Document.Totals.Pnr!=header.Totals.Pnr) return false;
        var masks=new Dictionary<long,SqlPositionFeedFields>();
        var observed=new Dictionary<long,DomainTotals.ClientRow>();
        foreach(var c in image.Changes)
        {
            var target=c.Target;
            if (target.Entity!=SqlWriteEntity.Position || target.Field is not ("qty" or "price") ||
                !image.Positions.TryGetValue(target.Id,out var row) || row.Before.Id!=target.Id || !MatchesMixedRoot(row.Before) ||
                row.After.Id!=target.Id || !masks.TryAdd(target.Id,SqlPositionFeedProjection.GroupFor(target.Field))) return false;
            if (!basis.TryProjectLiteral(c,new(row.After.Id,row.After.SystemId,row.After.Qty,row.After.Price,row.After.WorkPrice ?? 0m),out var projected)) return false;
            observed.Add(target.Id,projected);
        }
        var next=basis.TryAdvance(masks,observed,token);
        // Position/section, fixed and percentage SMR all use the same exact
        // client accumulator. Reprice the accepted header over that result;
        // never infer raw sale operands from the formatted row or total.
        var repriced=next?.TryReprice(header.SmrMode,header.Totals.Pnr,header.Totals.Transport,
            header.SmrMode=="sum" ? header.Totals.Smr : Amount(Original,SqlTotalsArticle.SmrAmount),
            header.SmrMode=="percent" ? header.SmrPercent : Amount(Original,SqlTotalsArticle.SmrPercent));
        return repriced?.Document==image.Document.Totals;
    }

    // The full native header/rows/terms were already read for this one cold Totals
    // publication. Reject unsupported provenance or precision; do not capture again.
    internal static SqlFinancialArticleSnapshot? FromOpening(SqlServerCostTotals.OwnedTotals read,
        CostSummaryAmounts.Snapshot amounts, DomainTotals.ClientBasis basis, string nonce, CancellationToken token,
        bool headerOnly=false)
    {
        var summary = amounts.Data;
        if (read.Opening is not { } opening || opening.Nonce != nonce || read.HistoryLost || read.Cursor.IsPartial ||
            read.Original is not { Schema32Fixture:true, StageGroup:false, Locked.Value:false } original ||
            (original.LegalOwner is not null && (!headerOnly || !SqlTotalsArticleCommand.CompanyClientReadback(original))) ||
            read.Document is not { Kind:"kp" } document || original.ContractId != document.Id ||
            original.ProtocolEpoch != read.Cursor.ProtocolEpoch || !original.Form.MatchesNative(document.Form) ||
            !ReferenceEquals(document,basis.Document) || !ReferenceEquals(document,summary.DocumentTotals) ||
            !ReferenceEquals(document,opening.Data.DocumentTotals) || !MatchesTerms(basis,original) ||
            !amounts.Exact || summary.Rows.Count != opening.Data.Rows.Count || summary.Rows.Count > SqlFeedSnapshot.MaxLargeRows ||
            !TryProject(summary,read.Totals,original,out var verified,out var tiles) ||
            !ReferenceEquals(summary,verified) || !ReferenceEquals(read.Totals,tiles)) return null;
        var procurements = new Dictionary<long,long>();
        for (var i=0; i<summary.Rows.Count; ++i)
        {
            token.ThrowIfCancellationRequested();
            var row=summary.Rows[i];
            if (!ReferenceEquals(row,opening.Data.Rows[i]) || !row.ProcurementIdentityKnown ||
                row.NativeProcurementId is { } key && (key <= 0 || !procurements.TryAdd(key,row.Id))) return null;
        }
        // This is a new View of precisely these opening rows. MatchesDisplayed
        // checks the complete distinct ID set and the native/display operands;
        // proving the same IDs a second time against the freshly built set adds
        // a full root pass. Refreshes of an independently retained View still
        // require their own membership check.
        if (!basis.MatchesDisplayed(summary.Rows)) return null;
        var view = SqlNoteFeedView.ForFinancialRows(original.ContractId,summary.Rows.Select(r=>r.Id),procurements,true);
        return new(original,view,read.Cursor,amounts,read.Totals,basis,nonce,headerOnly?null:opening);
    }

    internal SqlFinancialArticleRefresh? ReadMixedRootWindow(SqlConnection conn, SqlTransaction tx,
        string nonce, SqlWriteFeedPage page,IReadOnlyList<(long Id,SqlPositionNumericField Field)> positions,IReadOnlyList<SqlTotalsArticle> articles,
        IReadOnlyDictionary<long,EstimateReader.LiteralDisplayRow> literalRows,CancellationToken token)
    {
        if (!SqlTotalsArticlePolicy.FitsMixedRootSeries(positions.Count,articles.Count) ||
            positions.Select(p=>p.Id).Distinct().Count()!=positions.Count || articles.Distinct().Count()!=articles.Count ||
            articles.Any(a=>!SqlTotalsArticlePolicy.AllowsMixedRootMode(a,Original.SmrMode.Value) ||
                articles.Count+positions.Count>2 && a==SqlTotalsArticle.SmrPercent) ||
            fixtureNonce != nonce || clientBasis is null || page.RequiresResync || page.MoreInWindow ||
            View.FinancialProcurementsByRow is not { } purchased || positions.Any(p=>
                p.Field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice) ||
                View.FinancialRows?.Contains(p.Id)!=true || purchased.ContainsKey(p.Id)) || !page.HasValidContinuationFrom(Cursor)) return null;
        var rootFields=positions.ToDictionary(p=>p.Id,p=>SqlPositionFeedProjection.GroupFor(SqlPositionNumericPolicy.Column(p.Field)));
        if (literalRows.Count!=rootFields.Count) return null;
        var native=new Dictionary<long,(CostSummaryRow Summary,DomainTotals.ClientRow Client)>(rootFields.Count);
        foreach(var (id,fields) in rootFields)
        {
            token.ThrowIfCancellationRequested();
            if (!literalRows.TryGetValue(id,out var literal) || !literal.TryFinancialReadback(tx,Original.ContractId,
                Original.ObjectId,id,fields,out var summary,out var client)) return null;
            native.Add(id,(summary,client));
        }
        var articleFields=articles.Aggregate((SqlPositionFeedFields)0,(mask,a)=>mask | SqlTotalsArticleFeed.GroupFor(a));
        var ticket = new SqlNoteFeedReadTicket(View,Cursor,FrozenSet<(long,SqlPositionFeedFields)>.Empty);
        return ReadNextCore(conn,tx,ticket,token,SqlWriteNotificationFeed.MaxCompleteOperations,true,page,(rootFields,articleFields,native));
    }

    private SqlFinancialArticleSnapshot(SqlTotalsArticleOriginal original, SqlNoteFeedView view,
        SqlWriteFeedCursor cursor, CostSummaryAmounts.Snapshot amounts, CostTotalsData totals,
        DomainTotals.ClientBasis? clientBasis = null, string? fixtureNonce = null,
        SqlServerCostTotals.SummaryOpening? mixedOpening = null)
    {
        if (original.Schema32Fixture != (fixtureNonce is not null))
            throw new InvalidOperationException("Financial snapshot schema route mismatch.");
        Original = original; View = view; Cursor = cursor; Amounts = amounts; Totals = totals;
        this.clientBasis = clientBasis; this.fixtureNonce = fixtureNonce; this.mixedOpening = mixedOpening;
    }

    public static Task<SqlFinancialArticleSnapshot> CaptureAsync(string connectionString, int contractId,
        CancellationToken token = default, bool includePlanningRows = false, bool includeClientAmounts = false)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        if (includeClientAmounts && !includePlanningRows)
            throw new ArgumentException("Client amounts require an explicit financial root projection.", nameof(includeClientAmounts));
        return SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) =>
            Capture(conn, tx, contractId, ct, includePlanningRows, includeClientAmounts), token);
    }

    // Only the owned synthetic schema32 path, with full financial roots and
    // client terms. The ordinary route and restored database remain unchanged.
    internal static Task<SqlFinancialArticleSnapshot> CaptureOwnedSchema32Async(string connectionString,
        string nonce, int contractId, CancellationToken token = default)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce,
            (conn, tx, ct) => CaptureOwnedSchema32InSnapshot(conn, tx, nonce, contractId, ct), token);
    }

    // Call only inside the exact owned transport Snapshot. This allows
    // selected editable originals and financial membership to share its cursor.
    internal static SqlFinancialArticleSnapshot CaptureOwnedSchema32InSnapshot(SqlConnection conn,
        SqlTransaction tx, string nonce, int contractId, CancellationToken token)
    {
        if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, OwnedFinancialAdmission, token))
            throw new InvalidOperationException("Schema32 financial projection admission changed.");
        return CaptureCore(conn, tx, contractId, token, includePlanningRows: true,
            includeClientAmounts: true, fixtureNonce: nonce);
    }

    internal static SqlFinancialArticleSnapshot Capture(SqlConnection conn, SqlTransaction tx, int contractId,
        CancellationToken token, bool includePlanningRows = false, bool includeClientAmounts = false) =>
        CaptureCore(conn, tx, contractId, token, includePlanningRows, includeClientAmounts, null);

    private static SqlFinancialArticleSnapshot CaptureCore(SqlConnection conn, SqlTransaction tx, int contractId,
        CancellationToken token, bool includePlanningRows, bool includeClientAmounts, string? fixtureNonce)
    {
        if (includeClientAmounts && !includePlanningRows)
            throw new ArgumentException("Client amounts require financial root membership.", nameof(includeClientAmounts));
        var articles = fixtureNonce is null
            ? SqlTotalsArticleFeed.Capture(conn, tx, contractId, token: token, requireCompleteGuardCoverage: true)
            : SqlTotalsArticleFeed.CaptureOwnedSchema32(conn, tx, contractId,
                SqlPositionFeedFields.ContractTotalsArticles, token);
        // The narrow article original has already validated the schema and
        // agreement eligibility in this Snapshot. Use canonical financial readers.
        var procurements = includePlanningRows ? new Dictionary<long, long>() : null;
        var capture = includeClientAmounts ? new DomainTotals.ClientCapture(requireNative:true) : null;
        var summary = SqlServerCostSummary.Summary(conn, contractId, out var documentTotals, out var rules,
            token, transaction: tx, rehearsalSchema: fixtureNonce is null ? 28 : 32,
            financialProcurements: procurements, clientCapture: capture);
        if (documentTotals is null || documentTotals.Id != contractId)
            throw new SqlWriteDependencyException("Financial document totals missing.");
        // The freshly built lists are local to this bootstrap. Wrap instead of
        // copying all rows again, and do not expose mutable predecessors.
        var view = includePlanningRows ? SqlNoteFeedView.ForFinancialRows(contractId, summary.Rows.Select(row => row.Id), procurements, includeClientAmounts) : articles.View;
        summary = summary with
        {
            Rows = includePlanningRows ? SqlServerCostSummary.OwnFinancialRows(summary.Rows, token) : Freeze(summary.Rows), Systems = Freeze(summary.Systems),
            Extra = Freeze(summary.Extra), Notes = Freeze(summary.Notes),
            // Summary creates its own local dictionary; this bootstrap is its
            // sole owner before publication. No second parent map is required.
            SystemParents = new ReadOnlyDictionary<long, long>(summary.SystemParents is Dictionary<long, long> parents
                ? parents : summary.SystemParents.ToDictionary(p => p.Key, p => p.Value))
        };
        var amounts = CostSummaryAmounts.PrepareSnapshot(summary, token);
        var totals = SqlServerCostTotals.BuildTotals(conn, contractId, summary, documentTotals, rules, token, tx, amounts);
        totals = totals with { Lines = Freeze(totals.Lines) };
        if (!TryProject(summary, totals, articles.Original, out var verified, out var verifiedTotals) ||
            !summary.Extra.SequenceEqual(verified.Extra) || !summary.Notes.SequenceEqual(verified.Notes) ||
            !totals.Lines.SequenceEqual(verifiedTotals.Lines))
            throw new SqlWriteDependencyException("Article financial baseline differs from canonical full projection.");
        token.ThrowIfCancellationRequested();
        var basis = capture?.Basis;
        if (basis is not null && (view.FinancialRows is null || !basis.MatchesRoots(view.FinancialRows) ||
            !basis.MatchesDisplayed(summary.Rows) || !MatchesTerms(basis, articles.Original))) basis = null;
        return new(articles.Original, view, articles.Cursor, amounts, totals, basis, fixtureNonce);
    }

    private static IReadOnlyList<T> Freeze<T>(IReadOnlyList<T> source) =>
        source is List<T> list ? list.AsReadOnly() : Array.AsReadOnly(source.ToArray());

    /// <summary>Read on the existing worker. Owner must use the SAME gate/ticket,
    /// retire on any local editor or source change, publish Next atomically and
    /// only then ConfirmPublished(Readback). Null Next is never publishable.</summary>
    public Task<SqlFinancialArticleRefresh> ReadNextAsync(string connectionString, SqlNoteFeedReadTicket ticket,
        CancellationToken token = default, int pageSize = SqlWriteNotificationFeed.MaxCompleteOperations)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (fixtureNonce is not null)
            throw new InvalidOperationException("Use the exact owned financial refresh route.");
        return SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) => ReadNext(conn, tx, ticket, ct, pageSize), token);
    }

    internal Task<SqlFinancialArticleRefresh> ReadNextOwnedSchema32Async(string connectionString, string nonce,
        SqlNoteFeedReadTicket ticket, CancellationToken token = default, int pageSize = SqlWriteNotificationFeed.MaxCompleteOperations)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (fixtureNonce is null || !string.Equals(fixtureNonce, nonce, StringComparison.Ordinal))
            throw new InvalidOperationException("Exact owned financial snapshot nonce required.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce,
            (conn, tx, ct) => ReadNextOwnedSchema32InSnapshot(conn, tx, nonce, ticket, ct, pageSize), token);
    }

    // Same physical Snapshot for derived totals and selected direct field originals.
    internal SqlFinancialArticleRefresh ReadNextOwnedSchema32InSnapshot(SqlConnection conn,
        SqlTransaction tx, string nonce, SqlNoteFeedReadTicket ticket, CancellationToken token,
        int pageSize = SqlWriteNotificationFeed.MaxCompleteOperations)
    {
        if (fixtureNonce is null || !string.Equals(fixtureNonce, nonce, StringComparison.Ordinal))
            throw new InvalidOperationException("Exact owned financial snapshot nonce required.");
        return ReadNextCore(conn, tx, ticket, token, pageSize, schema32Fixture: true);
    }

    internal SqlFinancialArticleRefresh ReadNext(SqlConnection conn, SqlTransaction tx, SqlNoteFeedReadTicket ticket,
        CancellationToken token, int pageSize = SqlWriteNotificationFeed.MaxCompleteOperations)
    {
        if (fixtureNonce is not null)
            throw new InvalidOperationException("Use the exact owned financial refresh route.");
        return ReadNextCore(conn, tx, ticket, token, pageSize, schema32Fixture: false);
    }

    private SqlFinancialArticleRefresh ReadNextCore(SqlConnection conn, SqlTransaction tx, SqlNoteFeedReadTicket ticket,
        CancellationToken token, int pageSize, bool schema32Fixture, SqlWriteFeedPage? capturedPage = null, (IReadOnlyDictionary<long,SqlPositionFeedFields> Rows,SqlPositionFeedFields Article,
            IReadOnlyDictionary<long,(CostSummaryRow Summary,DomainTotals.ClientRow Client)> Native)? mixedRoot = null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (!ReferenceEquals(ticket.View, View) || !ReferenceEquals(ticket.Cursor, Cursor) ||
            !CostSummaryOrigin.Matches(Summary, conn, checked((int)View.ContractId)))
            throw new InvalidOperationException("Financial ticket is not from the exact published source.");
        if (pageSize is < 1 or > SqlWriteNotificationFeed.MaxCompleteOperations)
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        var page = schema32Fixture && !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, OwnedFinancialAdmission, token)
            ? new SqlWriteFeedPage(Cursor, [], reason: "Schema32FinancialAdmissionChanged")
            : capturedPage ?? SqlWriteNotificationFeed.ReadCompleteWindow(conn, tx, Cursor, pageSize, token);
        SqlFinancialArticleRefresh Resync(string reason) =>
            new(new(ticket, page, SqlNoteFeedRefreshState.RequiresResync, [], reason), null);

        // Prove the whole window BEFORE requesting any current article values.
        // No narrow readback or partial publication if unseen monetary events
        // remain, or a dependent target requires a full financial bootstrap.
        if (!TryPlanWindow(Cursor, page, View.FinancialRows, out var rows, token,
            View.FinancialProcurements, View.FinancialClientAmounts, View.ContractId))
            return Resync(page.Reason ?? "FinancialDependenciesChanged");
        if (mixedRoot is {} root && (rows.Count!=root.Rows.Count || root.Rows.Any(p=>rows.GetValueOrDefault(p.Key)!=p.Value)))
            return Resync("MixedRootScopeChanged");
        if (rows.Keys.Any(id => ticket.Pending.Contains((id, SqlPositionFeedFields.PurchasePrice)) ||
            ticket.Pending.Contains((id, SqlPositionFeedFields.WorkCost)) ||
            ticket.Pending.Contains((id, SqlPositionFeedFields.WorkSell)) ||
            ticket.Pending.Contains((id, SqlPositionFeedFields.FactCost)) ||
            ticket.Pending.Contains((id, SqlPositionFeedFields.Supplier)) ||
            ticket.Pending.Contains((id, SqlPositionFeedFields.Quantity)) ||
            ticket.Pending.Contains((id, SqlPositionFeedFields.SalePrice)) ||
            ticket.Pending.Contains((id, SqlPositionFeedFields.WorkPrice))))
            return new(new(ticket, page, SqlNoteFeedRefreshState.DeferredPendingInput, [], "PendingFinancialRow"), null);
        var readback = SqlNoteFeedReadback.ReadFromPage(conn, tx, ticket, page, token, schema32Fixture);
        if (readback.State != SqlNoteFeedRefreshState.Ready)
            return new(readback, null);
        if (mixedRoot is {} expected && readback.ArticleFields != expected.Article)
            return Resync("MixedArticleScopeChanged");
        if (readback.ArticleFields == 0 && rows.Count == 0)
            return new(readback, new(Original, View, page.Cursor, Amounts, Totals, clientBasis, fixtureNonce));

        var original = Original;
        var summary = Summary;
        var totals = Totals;
        if (readback.ArticleFields != 0)
        {
            var observed = readback.ArticleOriginal;
            if (observed is null || !Original.SameIdentity(observed) ||
                !Original.Locked.Equals(observed.Locked) || !Original.SmrMode.Equals(observed.SmrMode))
                return Resync("FinancialArticleIdentityChanged");
            foreach (var article in SqlTotalsArticlePolicy.Articles)
            {
                token.ThrowIfCancellationRequested();
                if ((readback.ArticleFields & SqlTotalsArticleFeed.GroupFor(article)) == 0 &&
                    !Original.Value(article).Equals(observed.Value(article)))
                    return Resync("UnexpectedArticleChange");
            }
            original = Original.MergeObserved(readback);
            if (!TryProject(Summary, Totals, original, out summary, out totals))
                return Resync("FinancialArticleProjectionChanged");
        }

        var missingCostDelta = 0;
        var basis = clientBasis;
        var clientCalculation = SqlClientCalculation.None;
        var clientRows = basis is not null && rows.Count != 0 ? new Dictionary<long, DomainTotals.ClientRow>(rows.Count) : null;
        if (rows.Count != 0)
        {
            try
            {
                IReadOnlyList<CostSummaryRow> observedRows;
                if (mixedRoot is { } exact)
                {
                    if (clientRows is null || exact.Native.Count!=rows.Count) return Resync("MixedNativeProjectionMissing");
                    var current=new List<CostSummaryRow>(rows.Count);
                    foreach(var id in rows.Keys.Order())
                    {
                        if (!exact.Native.TryGetValue(id,out var observed) || !clientRows.TryAdd(id,observed.Client))
                            return Resync("MixedNativeProjectionChanged");
                        current.Add(SqlServerCostSummary.FinalizeRow(observed.Summary,roundClientRows:summary.RoundClientRows));
                    }
                    observedRows=current;
                }
                else observedRows = SqlServerCostSummary.ReadFinancialRootRows(conn, tx, View,
                    rows.Keys.OrderBy(id => id), token, clientRows, summary.RoundClientRows);
                var patched = SqlServerCostSummary.TryPatchPlanningRows(summary, rows, observedRows,
                    out missingCostDelta, token);
                if (patched is null) return Resync("UnexpectedFinancialRowChange");
                summary = patched;
            }
            catch (SqlWriteDependencyException) { return Resync("FinancialRowScopeChanged"); }
        }
        var document = summary.DocumentTotals;
        if (document is null) return Resync("FinancialDocumentTotalsMissing");
        if (clientRows is not null && basis is not null)
        {
            // Unexpected numeric changes are a dependency violation, NOT a
            // precision fallback. Refuse publication even if a full sum works.
            if (!basis.MatchesChanges(rows, clientRows, token))
                return Resync("UnexpectedClientNumericChange");
        }
        var clientArticlesChanged = (readback.ArticleFields & SqlPositionFeedFields.ClientTotalsArticles) != 0;
        var clientRowsChanged = rows.Values.Any(fields => (fields & SqlNoteFeedView.FinancialClientFields) != 0);
        if (clientArticlesChanged || clientRowsChanged)
        {
            if (basis is not null && !MatchesTerms(basis, Original))
                return Resync("UnexpectedClientTerms");
            var nextBasis = clientRowsChanged
                ? basis is not null && clientRows is not null ? basis.TryAdvance(rows, clientRows, token) : null
                : basis;
            if (clientArticlesChanged && nextBasis is not null)
                nextBasis = nextBasis.TryReprice(Mode(original), Amount(original, SqlTotalsArticle.PnrAmount),
                    Amount(original, SqlTotalsArticle.TransportAmount), Amount(original, SqlTotalsArticle.SmrAmount),
                    Amount(original, SqlTotalsArticle.SmrPercent));
            ContractTotals? observed;
            if (nextBasis is not null)
            {
                observed = nextBasis.Document;
                clientCalculation = SqlClientCalculation.ExactDelta;
            }
            else
            {
                if (mixedRoot.HasValue) return Resync("MixedClientPrecisionChanged");
                // Out-of-proof values retain canonical ordered SQL calculation.
                // Rebuild evidence during that same scan; no extra query.
                clientCalculation = SqlClientCalculation.FullNumericRead;
                var capture = new DomainTotals.ClientCapture(requireNative:true);
                observed = DomainTotals.ReadSqlBatch(conn,
                    new ContractReadScope(new[] { checked((int)View.ContractId) }), out var rules,
                    rehearsalSchema: schema32Fixture ? 32 : 28, token: token, transaction: tx, clientCapture: capture).SingleOrDefault();
                if (observed is null || rules.Has(observed.Form, "vat_top") != totals.VatTop ||
                    summary.RowRounding is { } rounding && rounding!=rules.RowRounding(observed.Form))
                    return Resync("FinancialClientContextChanged");
                nextBasis = capture.Basis;
                if (nextBasis is not null && (View.FinancialRows is null || !nextBasis.MatchesRoots(View.FinancialRows) ||
                    !nextBasis.MatchesDisplayed(summary.Rows) || !MatchesTerms(nextBasis, original))) nextBasis = null;
            }
            if (observed is null || !SameClientContext(document, observed, original))
                return Resync("FinancialClientContextChanged");
            basis = nextBasis;
            if (observed != document)
            {
                document = observed;
                summary = summary with { DocumentTotals = document, SmrContract = document.Smr };
            }
        }
        var delta = CostSummaryAmounts.TryUpdateSnapshot(Amounts, summary, token);
        if (mixedRoot.HasValue && delta is null) return Resync("MixedAmountPrecisionChanged");
        var amounts = delta ?? CostSummaryAmounts.PrepareSnapshot(summary, token);
        // The row membership patch and the financial projection independently
        // witness the same count in their existing passes. Never publish a
        // partially applied or mismatched missing-cost count.
        var noCost = checked(totals.NoCost + missingCostDelta);
        if (noCost < 0 || noCost > summary.Rows.Count || noCost != amounts.NoCost)
            return Resync("InvalidMissingCostCount");
        if (rows.Count != 0 || clientArticlesChanged)
            totals = SqlServerCostTotals.ApplyFinancialAmounts(totals, amounts.Amounts, document, noCost);
        token.ThrowIfCancellationRequested();
        return new(readback, new(original, View, page.Cursor, amounts, totals, basis, fixtureNonce), clientCalculation);
    }

    internal static bool SameClientContext(ContractTotals before, ContractTotals after, SqlTotalsArticleOriginal? terms = null) =>
        before.Id == after.Id && before.Kind == after.Kind && before.Form == after.Form &&
        before.VatRate == after.VatRate && before.Positions == after.Positions &&
        (terms is null ? before.Transport : Amount(terms, SqlTotalsArticle.TransportAmount)) == after.Transport &&
        (terms is null ? before.Pnr : Amount(terms, SqlTotalsArticle.PnrAmount)) == after.Pnr &&
        before.DiscountPercent == after.DiscountPercent;

    private static string Mode(SqlTotalsArticleOriginal original) => original.SmrMode.Value as string ?? "";
    private static decimal? NullableAmount(SqlTotalsArticleOriginal original, SqlTotalsArticle article) =>
        original.Value(article).Value is double value ? Money.FromDouble(value) : null;
    private static decimal Amount(SqlTotalsArticleOriginal original, SqlTotalsArticle article) =>
        NullableAmount(original, article) ?? 0m;
    private static bool MatchesTerms(DomainTotals.ClientBasis basis, SqlTotalsArticleOriginal original) =>
        basis.MatchesTerms(Mode(original), Amount(original, SqlTotalsArticle.PnrAmount),
            Amount(original, SqlTotalsArticle.TransportAmount), Amount(original, SqlTotalsArticle.SmrAmount),
            Amount(original, SqlTotalsArticle.SmrPercent));

    internal static bool IsCompleteArticleWindow(SqlWriteFeedCursor cursor, SqlWriteFeedPage page,
        CancellationToken token = default) => TryPlanWindow(cursor, page, null, out _, token);

    internal static bool TryPlanWindow(SqlWriteFeedCursor cursor, SqlWriteFeedPage page,
        IReadOnlySet<long>? financialRows, out Dictionary<long, SqlPositionFeedFields> rows,
        CancellationToken token = default, IReadOnlyDictionary<long, long>? procurements = null,
        bool includeClientAmounts = false, long? contractId = null)
    {
        token.ThrowIfCancellationRequested();
        rows = new();
        if (cursor.IsPartial || page.MoreInWindow || !page.HasValidContinuationFrom(cursor))
            return false;
        foreach (var notification in page.Notifications)
        {
            token.ThrowIfCancellationRequested();
            if (!page.ContainsNotificationAfter(cursor, notification)) return false;
            foreach (var target in notification.Targets)
            {
                token.ThrowIfCancellationRequested();
                if (SqlTrashForgetCommand.IsTrashOnlyTarget(target)) continue;
                if (target.Entity == SqlWriteEntity.Contract)
                {
                    var group = SqlTotalsArticleFeed.GroupFor(target.Field);
                    if (group != 0 && ((contractId.HasValue && target.Id != contractId.Value) ||
                        (group & SqlPositionFeedFields.ClientTotalsArticles) == 0 || includeClientAmounts))
                        continue;
                    return false;
                }
                if ((target.Entity is SqlWriteEntity.Position or SqlWriteEntity.Procurement) && target.Field == "note") continue;
                // Only known roots from this exact bootstrap, never infer that
                // an unknown ID is unrelated (it may be a component/outside KP).
                long root;
                SqlPositionFeedFields field;
                if (target.Entity == SqlWriteEntity.Position)
                {
                    root = target.Id;
                    field = SqlPositionFeedProjection.GroupFor(target.Field);
                    var allowed = SqlNoteFeedView.FinancialRowFields |
                        (includeClientAmounts ? SqlNoteFeedView.FinancialClientFields : 0);
                    // Raw map evidence cannot identify the changed formula key.
                    if (target.Field == "formulas" || field == 0 || (field & ~allowed) != 0) return false;
                }
                else if (target.Entity == SqlWriteEntity.Procurement && procurements is not null &&
                    procurements.TryGetValue(target.Id, out root))
                {
                    // Source is a supplier/stage companion, not a financial input.
                    // Order, invoice, date and stage do not feed Summary or Totals.
                    field = target.Field switch
                    {
                        "cost_price" => SqlPositionFeedFields.FactCost,
                        "supplier_id" => SqlPositionFeedFields.Supplier,
                        _ => 0
                    };
                    if (field == 0 && target.Field is not ("source" or "order_ref" or "invoice_ref" or "due_date" or "stage"))
                        return false;
                }
                else return false;
                if (financialRows?.Contains(root) != true) return false;
                if (field == 0) continue;
                // Receipt notifications carry only changed targets. A logical
                // formula-key-only change cannot change these financial values.
                // Keep scope validation above even for formula-only evidence;
                // raw formula-map notifications still require rebootstrap.
                if (target.Entity == SqlWriteEntity.Position &&
                    target.Field is ("formula_purchase_price" or "formula_qty" or "formula_price" or "formula_work_price"))
                    continue;
                rows.TryGetValue(root, out var existing);
                rows[root] = existing | field;
                if (rows.Count > SqlNoteWriteBaseline.MaxRefreshPositions) return false;
            }
        }
        return true;
    }

    private static bool TryProject(CostSummaryData before, CostTotalsData totals,
        SqlTotalsArticleOriginal original, out CostSummaryData next, out CostTotalsData nextTotals)
    {
        next = before; nextTotals = totals;
        if (totals.Lines.Count != 7 ||
            !totals.Lines.Select(l => l.Key).SequenceEqual(new[] { "mat", "smr", "pnr", "trans", "consumables", "other", "reserve" }))
            return false;
        decimal? Cost(SqlTotalsArticle article) => NullableAmount(original, article);
        var pnr = Cost(SqlTotalsArticle.PnrCost);
        var trans = Cost(SqlTotalsArticle.TransportCost);
        var consumables = Cost(SqlTotalsArticle.ConsumablesCost);
        var other = Cost(SqlTotalsArticle.OtherCost);
        var reserve = Cost(SqlTotalsArticle.ReserveCost);
        // Preserve the separately computed expenses and outside-KP material
        // subtotal, and the exact customer-side inputs from the full snapshot.
        var extra = before.Extra.Where(e => e.Kind is "works" or "mat").ToList();
        var notes = new List<string>();
        var pnrSell = Amount(original, SqlTotalsArticle.PnrAmount);
        var transSell = Amount(original, SqlTotalsArticle.TransportAmount);
        CostArticleProjection.Append(extra, notes, pnr, pnrSell,
            trans, transSell, consumables, other, reserve);
        if (!before.Extra.SequenceEqual(extra) || !before.Notes.SequenceEqual(notes))
            next = before with { Extra = extra.AsReadOnly(), Notes = notes.AsReadOnly() };
        var costs = new[] { pnr, trans, consumables, other, reserve };
        var lines = totals.Lines.ToArray();
        var changed = lines[2].Sell != pnrSell || lines[3].Sell != transSell;
        if (changed)
        {
            lines[2] = lines[2] with { Sell = pnrSell };
            lines[3] = lines[3] with { Sell = transSell };
        }
        for (var i = 0; i < costs.Length; i++)
        {
            var cost = CostArticleProjection.DisplayCost(costs[i]);
            if (lines[i + 2].Cost == cost) continue;
            lines[i + 2] = lines[i + 2] with { Cost = cost };
            changed = true;
        }
        if (changed) nextTotals = totals with { Lines = Array.AsReadOnly(lines) };
        return true;
    }
}

internal enum SqlClientCalculation { None, ExactDelta, FullNumericRead }

public sealed class SqlFinancialArticleRefresh
{
    public SqlNoteFeedRefreshResult Readback { get; }
    public SqlFinancialArticleSnapshot? Next { get; }
    internal SqlClientCalculation ClientCalculation { get; }
    internal SqlFinancialArticleRefresh(SqlNoteFeedRefreshResult readback, SqlFinancialArticleSnapshot? next,
        SqlClientCalculation clientCalculation = SqlClientCalculation.None)
    { Readback = readback; Next = next; ClientCalculation = clientCalculation; }
}

using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial record SqlFinancialGraphOriginal(string FixtureNonce, SqlSectionIdentity Identity, SqlLinkedFinancialGraph.Snapshot Graph)
{
    // Only the exact original returned by the explicitly requested native
    // estimate Capture owns this seal. A retained or with-cloned original
    // cannot substitute identity or another graph even during the same read.
    private WeakReference<SqlFinancialGraphOriginal>? linkedReadBasis;
    internal bool IsLinkedReadIn(SqlTransaction tx) => linkedReadBasis is not null &&
        linkedReadBasis.TryGetTarget(out var captured) && ReferenceEquals(captured,this) && Graph.IsLinkedReadIn(tx);

    internal static readonly string IdentitySql="SELECT "+SqlSectionOrderOriginal.OwnedIdentityColumns+" "+
        SqlSectionOrderOriginal.OwnedIdentityFrom+" AND ("+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+");";
    internal static readonly string NumberedMainPriceIdentitySql="SELECT "+SqlSectionOrderOriginal.OwnedIdentityColumns+" "+
        SqlSectionOrderOriginal.NumberedMainPriceIdentityFrom+" AND ("+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+");";

    internal sealed record PlanLink(string? ParentNumber, string? ParentAnnex, string? BaseAnnex);
    internal PlanLink? SummaryLink { get; init; }

    internal static (SqlSectionIdentity Identity, PlanLink Link) ReadSummaryPlanIdentity(
        SqlConnection conn, SqlTransaction tx, long owner, CancellationToken token)
    {
        using var cmd = new SqlCommand(SqlSectionOrderOriginal.SummaryPlanIdentitySql, conn, tx);
        cmd.Parameters.Add("@id", System.Data.SqlDbType.BigInt).Value = owner;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var result = DecodeSummaryPlanOwner(reader,owner);
        if (reader.NextResult()) throw new SqlWriteDependencyException("Изменилось основание Сводной.");
        return result;
    }

    internal static (SqlSectionIdentity Identity, PlanLink Link) DecodeSummaryPlanOwner(
        System.Data.Common.DbDataReader reader, long owner)
    {
        if (!reader.Read()) throw new SqlWriteDependencyException("Недоступен документ Сводной.");
        return DecodeSummaryPlanOwnerRow(reader,owner);
    }

    private static (SqlSectionIdentity Identity, PlanLink Link) DecodeSummaryPlanOwnerRow(
        System.Data.Common.DbDataReader reader,long owner)
    {
        var identity = SqlSectionIdentity.ReadOwnedRow(reader, owner, 0);
        string? Value(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        var link = new PlanLink(Value(15), Value(16), Value(17));
        if (identity.Locked || reader.Read())
            throw new SqlWriteDependencyException("Изменилось основание Сводной.");
        return (identity, link);
    }

    internal bool EstimateCells { get; init; }
    internal static SqlSectionIdentity ReadEstimateCellIdentity(SqlConnection conn, SqlTransaction tx, long owner,
        CancellationToken token = default, bool ordinaryAddendumBase = false)
    {
        // The narrow Summary ДС route retains the already-guarded unnumbered
        // MAIN base shape; general estimate cells also admit a numbered base.
        using var cmd = new SqlCommand(ordinaryAddendumBase
            ? SqlSectionOrderOriginal.RenameOrderIdentitySql : SqlSectionOrderOriginal.EstimateCellIdentitySql, conn, tx);
        cmd.Parameters.Add("@id", System.Data.SqlDbType.BigInt).Value = owner;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        var identity = SqlSectionIdentity.ReadOwned(reader, owner, token);
        if (identity.Locked || reader.NextResult()) throw new SqlWriteDependencyException("Документ заблокирован.");
        return identity;
    }
    internal IReadOnlySet<long>? IndependentCompanyQuantities { get; init; }
    internal IReadOnlyDictionary<long,SqlFinancialGraphCommand.AddressedPurchase>? AddressedPurchases { get; init; }

    internal bool IsNumberedMain => Identity.Kind == "main" && Identity.AnnexNumber.Length != 0;

    internal static SqlSectionIdentity ReadIdentity(SqlConnection conn,SqlTransaction tx,long owner,
        bool allowNumberedMainPrice=false)
    {
        using var cmd=new SqlCommand(allowNumberedMainPrice ? NumberedMainPriceIdentitySql : IdentitySql,conn,tx);
        cmd.Parameters.Add("@id",System.Data.SqlDbType.BigInt).Value=owner;
        using var reader=cmd.ExecuteReader();
        var identity=SqlSectionIdentity.ReadOwned(reader,owner,default);
        if(reader.NextResult()) throw new InvalidDataException("Unexpected financial identity result.");
        return identity;
    }
    // The same identity statement and complete native graph travel together. Do not
    // fetch a graph for a missing/ambiguous identity, even on the server side.
    private static string WithSnapshotStatements(string identitySql,string statements) => identitySql +
        "\nIF @@ROWCOUNT <> 1 RETURN;\nDECLARE @owner bigint=@id;\n" + statements;
    private static string WithSnapshotGraph(string identitySql) => WithSnapshotStatements(identitySql,SqlLinkedFinancialGraph.Sql);
    internal static readonly string UnchangedCompanySummaryTermsSql=WithSnapshotStatements(IdentitySql,SqlLinkedFinancialGraph.LiteralTermsSql);
    private static readonly string SummaryPlanIdentityAtEpochSql=SqlSectionOrderOriginal.SummaryPlanIdentitySql.TrimEnd(';') + " AND pm.epoch=@epoch;";
    internal static readonly string UnchangedNumberedMainSummaryPlanTermsSql=WithSnapshotStatements(
        SummaryPlanIdentityAtEpochSql,SqlLinkedFinancialGraph.LiteralTermsSql);
    internal static readonly string UnchangedLegalSummaryTermsSql=WithSnapshotStatements(
        IdentitySql+"\nIF @@ROWCOUNT <> 1 RETURN;\n"+SummaryPlanIdentityAtEpochSql,SqlLinkedFinancialGraph.LiteralTermsSql);
    internal static readonly string SnapshotBasisSql = WithSnapshotGraph(IdentitySql);
    internal static readonly string EstimateCellSnapshotBasisSql = WithSnapshotStatements(SqlSectionOrderOriginal.EstimateCellIdentitySql,SqlLinkedFinancialGraph.EstimateCellSql);
    // Match the existing epoch check on the server as well: a stale cursor must not
    // cause the rest of the batch to read the graph. The linked SQL and fields stay intact.
    internal static readonly string SummaryPlanSnapshotBasisSql = WithSnapshotGraph(SummaryPlanIdentityAtEpochSql);

    internal static (SqlSectionIdentity Identity, SqlLinkedFinancialGraph.Snapshot Graph) DecodeSnapshotBasis(
        System.Data.Common.DbDataReader reader, long owner, SqlTransaction? transaction, CancellationToken token, bool estimateCells = false, bool sealLinkedRead=false)
    {
        var identity = SqlSectionIdentity.ReadOwned(reader,owner,token);
        if (estimateCells && identity.Locked) throw new SqlWriteDependencyException("Документ заблокирован.");
        return (identity,DecodeSnapshotGraph(reader,owner,transaction,token,sealLinkedRead && estimateCells));
    }

    internal static SqlLinkedFinancialGraph.Snapshot DecodeSnapshotGraph(System.Data.Common.DbDataReader reader,
        long owner, SqlTransaction? transaction, CancellationToken token, bool sealLinkedRead=false)
    {
        if (!reader.NextResult()) throw new InvalidDataException("Неполный финансовый снимок.");
        var graph = SqlLinkedFinancialGraph.Read(owner,reader,null,transaction,sealLinkedRead)
            ?? throw new SqlWriteDependencyException("Владелец финансового графа удалён.");
        if (reader.NextResult()) throw new InvalidDataException("Unexpected financial snapshot result.");
        token.ThrowIfCancellationRequested();
        return graph;
    }

    // A one-opening handoff of the already authoritative parent graph, not
    // a cache or a new transaction provenance. The native Summary authority,
    // terms and independent company/plan operands are still read here.
    internal sealed record UnchangedSummarySource(SqlFinancialGraphOriginal Original,SqlWriteFeedCursor Cursor,
        IReadOnlySet<string> EnabledKinds)
    {
        private bool MatchesOwner(string nonce,long contract,SqlFeedSnapshot.OwnedProjectionCheckpoint current) =>
            !current.HistoryLost && current.Cursor.IsCompletedContinuationOf(Cursor) && current.Cursor.Version==Cursor.Version &&
            EnabledKinds.SetEquals(current.EnabledKinds) && current.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            Original.EstimateCells && Original.SummaryLink is null && Original.FixtureNonce==nonce &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) &&
            Original.Identity.ContractId==contract && Original.Identity.ProtocolEpoch==Cursor.ProtocolEpoch &&
            Original.Graph.OwnerId==contract &&
            // The complete native decoder already visited every contract, act,
            // act line and stage link. Its negative seal proves the same two
            // membership traversals below, but not the object's archive flag.
            (Original.Graph is {HasCompleteNativeSnapshot:true,HasLinkedWarmTerms:false} graph
                ? graph.Cells.TryGetValue(new(SqlWriteEntity.Object,Original.Identity.ObjectId,"archived"),out var archived) &&
                    archived.MatchesNative(false)
                : SqlLinkedFinancialGraph.HasOwnLeafTermsBasis(Original.Graph,Original.Identity) &&
                    !Original.Graph.Cells.Any(p=>(p.Key.Entity,p.Key.Field) is (SqlWriteEntity.Position,"stage_src") or
                        (SqlWriteEntity.System,"stage_sys_src") && p.Value.Value is not null));

        internal bool Matches(string nonce,long contract,SqlFeedSnapshot.OwnedProjectionCheckpoint current) =>
            SqlFinancialGraphCommand.MaterialsPlanOwner(Original.Identity) && Original.Identity.Form is "" or "kp" &&
            Original.IndependentCompanyQuantities is not null && MatchesOwner(nonce,contract,current);

        internal bool MatchesNumberedMainPlan(string nonce,long contract,SqlFeedSnapshot.OwnedProjectionCheckpoint current) =>
            Original.IndependentCompanyQuantities is null && SqlFinancialGraphCommand.SupportsSummaryNumberedMainPlanClear(Original) &&
            MatchesOwner(nonce,contract,current);

        internal bool MatchesLegalPair(string nonce,long contract,SqlFeedSnapshot.OwnedProjectionCheckpoint current) =>
            Original.IndependentCompanyQuantities is null && SupportsWarmLegalPair(Original) &&
            MatchesOwner(nonce,contract,current);
    }

    internal static bool SupportsWarmLegalPair(SqlFinancialGraphOriginal original) => original.EstimateCells &&
        (SqlFinancialGraphCommand.SupportsSummaryLegalMainPriceClear(original) || SqlFinancialGraphCommand.SupportsSummaryLegalAddendumPlanClear(original));

    // Numbered MAIN is excluded by the general Summary financial identity.
    // Its existing plan-only admission has a separate native owner/link read.
    // Borrow only that route's graph, after the same terms check as ordinary KP.
    internal static SqlFinancialGraphOriginal? TryCaptureUnchangedNumberedMainSummaryPlan(SqlConnection conn,SqlTransaction tx,string nonce,
        long contract,SqlFeedSnapshot.OwnedProjectionCheckpoint current,UnchangedSummarySource source,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(!source.MatchesNumberedMainPlan(nonce,contract,current)) return null;
        using var cmd=new SqlCommand(UnchangedNumberedMainSummaryPlanTermsSql,conn,tx);
        cmd.Parameters.Add("@id",System.Data.SqlDbType.BigInt).Value=contract;
        cmd.Parameters.Add("@epoch",System.Data.SqlDbType.UniqueIdentifier).Value=current.Cursor.ProtocolEpoch;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        return DecodeUnchangedNumberedMainSummaryPlan(reader,source.Original,token);
    }

    internal static SqlFinancialGraphOriginal? DecodeUnchangedNumberedMainSummaryPlan(System.Data.Common.DbDataReader reader,
        SqlFinancialGraphOriginal retained,CancellationToken token) => DecodeUnchangedLegalSummaryPlan(reader,retained,baseAnnex:null,token);

    private static SqlFinancialGraphOriginal? DecodeUnchangedLegalSummaryPlan(System.Data.Common.DbDataReader reader,
        SqlFinancialGraphOriginal retained,string? baseAnnex,CancellationToken token)
    {
        var (identity,link)=DecodeSummaryPlanOwner(reader,retained.Identity.ContractId);
        if(identity!=retained.Identity || link.ParentNumber!=identity.Number || link.ParentAnnex!=identity.AnnexNumber ||
            link.BaseAnnex!=baseAnnex || !reader.NextResult() || !SqlLinkedFinancialGraph.DecodeLiteralTermsCurrent(reader,retained.Graph,token)) return null;
        // Same role as DecodeSummaryPlanBasis; never the general Summary
        // financial basis, and never a graph recertified to another transaction.
        return new(retained.FixtureNonce,identity,retained.Graph){EstimateCells=true,SummaryLink=link};
    }

    // Unlike numbered MAIN, ordinary legal MAIN and DS already admit both the
    // general Summary identity and independent plan/link original. Keep both
    // native reads in one Snapshot batch; only their authoritative graph is shared.
    internal static (SqlFinancialGraphOriginal Financial,SqlFinancialGraphOriginal Plan)? TryCaptureUnchangedLegalSummary(
        SqlConnection conn,SqlTransaction tx,string nonce,long contract,SqlFeedSnapshot.OwnedProjectionCheckpoint current,
        UnchangedSummarySource source,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(!source.MatchesLegalPair(nonce,contract,current)) return null;
        using var cmd=new SqlCommand(UnchangedLegalSummaryTermsSql,conn,tx);
        cmd.Parameters.Add("@id",System.Data.SqlDbType.BigInt).Value=contract;
        cmd.Parameters.Add("@epoch",System.Data.SqlDbType.UniqueIdentifier).Value=current.Cursor.ProtocolEpoch;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        return DecodeUnchangedLegalSummary(reader,source.Original,token);
    }

    internal static (SqlFinancialGraphOriginal Financial,SqlFinancialGraphOriginal Plan)? DecodeUnchangedLegalSummary(
        System.Data.Common.DbDataReader reader,SqlFinancialGraphOriginal retained,CancellationToken token)
    {
        if(!SupportsWarmLegalPair(retained)) return null;
        var identity=SqlSectionIdentity.ReadOwned(reader,retained.Identity.ContractId,token);
        // A MAIN has no base whatsoever; a DS admitted by the general reader
        // has an existing unnumbered base. SQL NULL and empty are distinct.
        if(identity!=retained.Identity || !reader.NextResult() ||
            DecodeUnchangedLegalSummaryPlan(reader,retained,baseAnnex:identity.Kind=="dop" ? "" : null,token) is not {} plan) return null;
        return (new(retained.FixtureNonce,identity,retained.Graph),plan);
    }

    internal static SqlFinancialGraphOriginal? TryCaptureUnchangedCompanySummary(SqlConnection conn,SqlTransaction tx,string nonce,
        long contract,SqlFeedSnapshot.OwnedProjectionCheckpoint current,UnchangedSummarySource source,
        SqlMaterialMarkupOriginal.SummarySelection? summaryPlans,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(!source.Matches(nonce,contract,current)) return null;
        var retained=source.Original;
        using(var cmd=new SqlCommand(UnchangedCompanySummaryTermsSql,conn,tx))
        {
            cmd.Parameters.Add("@id",System.Data.SqlDbType.BigInt).Value=contract;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            if(!MatchesUnchangedCompanySummaryNative(reader,retained,token)) return null;
        }
        var quantities=SqlFinancialGraphCommand.ReadIndependentCompanyQuantities(conn,tx,retained.Identity,summaryPlans,token);
        if(quantities is null || retained.IndependentCompanyQuantities?.SetEquals(quantities)!=true) return null;
        // Never set EstimateCells or change the graph's transaction provenance.
        return new(nonce,retained.Identity,retained.Graph) {IndependentCompanyQuantities=quantities};
    }

    internal static bool MatchesUnchangedCompanySummaryNative(System.Data.Common.DbDataReader reader,SqlFinancialGraphOriginal retained,
        CancellationToken token) =>
        SqlSectionIdentity.ReadOwned(reader,retained.Identity.ContractId,token)==retained.Identity &&
        reader.NextResult() && SqlLinkedFinancialGraph.DecodeLiteralTermsCurrent(reader,retained.Graph,token);

    // `graph` was already captured in the caller's Snapshot batch (SqlMaterialsSnapshotRead);
    // only the exact identity and the independent quantities are read here.
    internal static SqlFinancialGraphOriginal Capture(SqlConnection conn, SqlTransaction tx, long owner, string nonce, bool allowNumberedMainPrice=false, bool estimateCells=false, SqlLinkedFinancialGraph.Snapshot? graph=null,
        SqlMaterialMarkupOriginal.SummarySelection? summaryPlans=null, CancellationToken token=default, bool sealLinkedRead=false)
    {
        if(tx.IsolationLevel!=System.Data.IsolationLevel.Snapshot) throw new SqlWriteDependencyException("Финансовый оригинал требует Snapshot отображения.");
        if(!Guid.TryParseExact(nonce,"N",out _)) throw new ArgumentException("Fixture nonce required.");
        // Never seal a caller-supplied graph or a non-estimate capture.
        sealLinkedRead &= estimateCells && graph is null;
        SqlSectionIdentity identity;
        if (graph is null && (estimateCells || !allowNumberedMainPrice))
        {
            // Estimate cells retain their own legal/linked identity, including the native
            // parent/base and foreign act-line predicates, even for numbered MAIN.
            using var cmd = new SqlCommand(estimateCells ? EstimateCellSnapshotBasisSql : SnapshotBasisSql,conn,tx);
            cmd.Parameters.Add("@id",System.Data.SqlDbType.BigInt).Value=owner;
            using var cancel = SqlReadCancellation.Register(cmd,token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd,token);
            (identity,graph) = DecodeSnapshotBasis(reader,owner,tx,token,estimateCells,sealLinkedRead);
        }
        else
        {
            identity=estimateCells ? ReadEstimateCellIdentity(conn,tx,owner) : ReadIdentity(conn,tx,owner,allowNumberedMainPrice);
            graph ??= SqlLinkedFinancialGraph.Read(conn,tx,owner);
        }
        var original=new SqlFinancialGraphOriginal(nonce,identity,graph)
        { EstimateCells=estimateCells, IndependentCompanyQuantities=SqlFinancialGraphCommand.ReadIndependentCompanyQuantities(conn,tx,identity,summaryPlans,token) };
        var captured=original with { AddressedPurchases=SqlFinancialGraphCommand.AddressedPurchase.CaptureAll(conn,tx,original,token) };
        if(sealLinkedRead && captured.Graph.IsLinkedReadIn(tx))captured.linkedReadBasis=new(captured);
        return captured;
    }
}

internal sealed partial class SqlFinancialGraphCommand : ISqlWriteAdapter
{
    internal const string FixtureKind=SqlPurchasePriceKeyCommand.FixtureKind;
    internal string FixtureNonce=>original.FixtureNonce;
    public string Kind=>FixtureKind;
    public SqlWriteIntent Intent {get;}
    private readonly SqlFinancialGraphOriginal original;
    private readonly LinkedSalePostimage? linkedSale;
    private readonly SqlLinkedFinancialGraph.Snapshot expected;
    private readonly SqlWriteScopePlan scope;
    private readonly AddressedPurchase? addressedPurchase;
    private readonly AddressedLinkedSale? addressedLinkedSale;
    private readonly AddressedRestCopySale? restCopySale;
    private readonly AddressedRestCopyWork? restCopyWork;
    private readonly AddressedFinancialRoot? addressedFinancialRoot;
    private readonly HistoricalKpSale.Target? historical;
    private readonly Action<SqlConnection,SqlTransaction,List<SqlServerStages.StageMoneyRefresh>>? forward;
    private readonly SqlCostGroupOriginal? group;
    private readonly bool inverse;
    private readonly Action<SqlConnection,SqlTransaction>? externalGuard;
    private readonly SqlWriteExpectation[] extraDependencies;
    private readonly long? estimateRootQuantity;
    private readonly bool directCompanyQuantity;
    // The actual full-cell writer's selection. Stage/act effects are not selected parent rows.
    private (string Field,long[] Positions)? fullCellSelection { get; init; }
    private bool directCompanySale { get; init; } // ordinary single-cell editor and its own history
    private readonly bool numberedMainPrice;
    private readonly SqlMaterialMarkupOriginal? materialsPlannedPurchase;
    private readonly SummaryPlanClearTarget[]? summaryPlanClear;
    private readonly bool legalMixedExchange;
    private readonly DirectMixedTransport? mixedTransport;
    private readonly bool independentWorkbookGuard;
    internal bool IsSummaryWorkClear { get; }
    internal bool IsSummaryMainSaleClear { get; }
    internal IEnumerable<long> PositionIds=>Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position).Select(c=>c.Target.Id).Distinct();
    internal SqlLinkedFinancialGraph.Snapshot ExpectedGraph=>expected;
    internal SqlFinancialGraphOriginal Original=>original;

    private SqlFinancialGraphCommand(SqlFinancialGraphOriginal original, SqlLinkedFinancialGraph.Snapshot expected,
        Guid operation,Guid session,Action<SqlConnection,SqlTransaction,List<SqlServerStages.StageMoneyRefresh>>? forward,
        SqlCostGroupOriginal? group=null,bool inverse=false, Action<SqlConnection,SqlTransaction>? externalGuard=null,
        IEnumerable<SqlWriteExpectation>? extraDependencies=null,IReadOnlyList<SqlWriteChange>? witnesses=null,
        long? estimateRootQuantity=null,IReadOnlyCollection<long>? summaryMarkupActWrites=null,bool numberedMainPrice=false,
        SqlMaterialMarkupOriginal? materialsPlannedPurchase=null,bool directCompanyQuantity=false,
        SummaryPlanClearTarget[]? summaryPlanClear=null,bool summaryWorkClear=false,bool summaryMainSaleClear=false,bool catalogPurchase=false,
        bool independentWorkbookGuard=false, AddressedPurchase? addressedPurchase=null,AddressedLinkedSale? addressedLinkedSale=null,AddressedFinancialRoot? addressedFinancialRoot=null,HistoricalKpSale.Target? historical=null,
        LinkedSalePostimage? linkedSale=null,bool legalMixedExchange=false,DirectMixedTransport? mixedTransport=null,AddressedRestCopySale? restCopySale=null,
        AddressedRestCopyWork? restCopyWork=null,LinkedSystemWorkWrite? linkedSystemWork=null)
    {
        this.historical=historical;this.linkedSale=linkedSale;this.legalMixedExchange=legalMixedExchange;this.mixedTransport=mixedTransport;
        if((linkedSale?.Before.DirectTransportMasked==true)!=(mixedTransport is not null) ||
            mixedTransport is not null && (!legalMixedExchange || !mixedTransport.CanCompose(original,expected,operation,session)))
            throw InvalidRoot();
        if(legalMixedExchange && (linkedSale is null || summaryPlanClear is null ||
            (summaryPlanClear.All(t=>t.LinkedWorkbookLeaf) ?
                !ValidLinkedWorkbookPlanTargets(original,summaryPlanClear) :
                summaryPlanClear.Any(t=>t.LinkedWorkbookLeaf) || !SqlSummaryPriceExchange.OnlyLegalPlanWorkbookOwner(original) ||
                    !MatchesLinkedSummaryPlanSystems(original,summaryPlanClear)))) throw InvalidRoot();
        if((original.HistoricalSale is null)!=(historical is null) || historical is not null &&
            (addressedPurchase is not null || addressedLinkedSale is not null || addressedFinancialRoot is not null || restCopySale is not null ||
             group is not null || externalGuard is not null || extraDependencies is not null || estimateRootQuantity is not null ||
             numberedMainPrice || materialsPlannedPurchase is not null || summaryPlanClear is not null || catalogPurchase ||
             independentWorkbookGuard || directCompanyQuantity || summaryWorkClear || summaryMainSaleClear || summaryMarkupActWrites is not null || linkedSale is not null))
            throw InvalidRoot();
        if(linkedSale is not null && (addressedPurchase is not null || addressedLinkedSale is not null || addressedFinancialRoot is not null || restCopySale is not null ||
            group is not null || summaryPlanClear is not null && !legalMixedExchange || summaryWorkClear || summaryMainSaleClear || catalogPurchase ||
            estimateRootQuantity is not null || independentWorkbookGuard))
            throw InvalidRoot();
        this.catalogPurchase=catalogPurchase;
        this.addressedPurchase=addressedPurchase;
        this.addressedLinkedSale=addressedLinkedSale;
        this.restCopySale=restCopySale;
        this.restCopyWork=restCopyWork;
        this.linkedSystemWork=linkedSystemWork;
        this.addressedFinancialRoot=addressedFinancialRoot;
        this.materialsPlannedPurchase=materialsPlannedPurchase;
        this.summaryPlanClear=summaryPlanClear;
        this.independentWorkbookGuard=independentWorkbookGuard;
        IsSummaryWorkClear=summaryWorkClear;
        IsSummaryMainSaleClear=summaryMainSaleClear;
        if (original.IsNumberedMain && !numberedMainPrice && !original.EstimateCells)
            throw new SqlWriteDependencyException("Для приложения с номером доступна только цена одной строки.");
        this.numberedMainPrice=numberedMainPrice;
        this.original=original;this.expected=expected;this.forward=forward;this.group=group;this.inverse=inverse;this.externalGuard=externalGuard;this.extraDependencies=(extraDependencies??[]).Where(e=>linkedSale is null ||
            e.Target.Field!="linked_sale_legal").Where(e=>mixedTransport is null ||
                e.Target.Field is not ("legal_mixed_transport_header" or "legal_mixed_transport_intent" or "stage_parent_article_snapshot")).Concat(linkedSale is null?[]:
                new[]{new SqlWriteExpectation(new(SqlWriteEntity.Contract,original.Identity.ContractId,"linked_sale_legal"),
                    SqlWriteValue.From(linkedSale.Digest))}).Concat(mixedTransport?.Dependencies(original.Identity.ContractId)??[]).ToArray();
        this.estimateRootQuantity=estimateRootQuantity;
        this.directCompanyQuantity=directCompanyQuantity;
        var effectChanges=SqlLinkedFinancialGraph.Changes(original.Graph,expected);
        var effectTargets=effectChanges.Select(c=>c.Target).ToHashSet();
        var changes=effectChanges.Concat((witnesses??[]).Where(w=>!effectTargets.Contains(w.Target))).ToArray();
        if(linkedSystemWork is not null&&(historical is not null||addressedPurchase is not null||addressedLinkedSale is not null||
            addressedFinancialRoot is not null||restCopySale is not null||restCopyWork is not null||linkedSale is not null||
            mixedTransport is not null||legalMixedExchange||group is not null||externalGuard is not null||summaryMarkupActWrites is not null||
            estimateRootQuantity is not null||numberedMainPrice||materialsPlannedPurchase is not null||summaryPlanClear is not null||
            catalogPurchase||independentWorkbookGuard||summaryWorkClear||summaryMainSaleClear||directCompanyQuantity||inverse==(forward is not null)||
            !linkedSystemWork.MatchesCommand(original,expected,changes,inverse)))
            throw new SqlWriteDependencyException("Complete linked System Work command changed.");
        historical?.Validate(original,expected,changes);
        if(changes.Length==0) throw new ArgumentException("Финансовые значения не изменились.");
        if(addressedPurchase is not null && (addressedLinkedSale is not null || addressedFinancialRoot is not null || restCopySale is not null || !addressedPurchase.CanApply(original,expected,changes) || group is not null ||
            externalGuard is not null || this.extraDependencies.Length!=0 || summaryMarkupActWrites is not null ||
            estimateRootQuantity is not null || numberedMainPrice || materialsPlannedPurchase is not null || summaryPlanClear is not null ||
            catalogPurchase || independentWorkbookGuard || summaryWorkClear || summaryMainSaleClear))
            throw new SqlWriteDependencyException("Addressed purchase proof does not cover this operation.");
        if(addressedLinkedSale is not null && (addressedPurchase is not null || addressedFinancialRoot is not null || restCopySale is not null || !addressedLinkedSale.CanApply(original,expected,changes,inverse) ||
            group is not null || externalGuard is not null || this.extraDependencies.Length!=0 || summaryMarkupActWrites is not null ||
            estimateRootQuantity is not null || numberedMainPrice || materialsPlannedPurchase is not null || summaryPlanClear is not null ||
            catalogPurchase || independentWorkbookGuard || summaryWorkClear || summaryMainSaleClear))
            throw new SqlWriteDependencyException("Addressed linked sale proof does not cover this operation.");
        if(addressedFinancialRoot is not null && (addressedPurchase is not null || addressedLinkedSale is not null || restCopySale is not null || !addressedFinancialRoot.CanApply(original,expected,changes,inverse) ||
            group is not null || externalGuard is not null || this.extraDependencies.Length!=0 || summaryMarkupActWrites is not null ||
            estimateRootQuantity!=(addressedFinancialRoot.Field=="qty"?(long?)addressedFinancialRoot.Position:null) ||
            directCompanyQuantity || numberedMainPrice || materialsPlannedPurchase is not null || summaryPlanClear is not null ||
            catalogPurchase || independentWorkbookGuard || summaryWorkClear || summaryMainSaleClear))
            throw InvalidRoot();
        bool exactRestPlan=restCopySale is not null && materialsPlannedPurchase is {} plan &&
            restCopySale.MatchesCostPlan(plan) && externalGuard is not null &&
            this.extraDependencies.SequenceEqual(MaterialsPlannedPurchaseDependencies(plan));
        if(restCopySale is not null && (!restCopySale.CanApply(original,expected,changes,inverse) ||
            group is not null || !exactRestPlan && (externalGuard is not null || this.extraDependencies.Length!=0 || materialsPlannedPurchase is not null) || summaryMarkupActWrites is not null ||
            estimateRootQuantity is not null || numberedMainPrice || summaryPlanClear is not null ||
            catalogPurchase || independentWorkbookGuard || summaryWorkClear || summaryMainSaleClear || directCompanyQuantity))
            throw new SqlWriteDependencyException("Addressed rest-copy proof does not cover this operation.");
        if(restCopyWork is not null && (!restCopyWork.CanApply(original,expected,changes,inverse) ||
            addressedPurchase is not null || addressedLinkedSale is not null || addressedFinancialRoot is not null || restCopySale is not null || historical is not null || linkedSale is not null ||
            mixedTransport is not null || legalMixedExchange || group is not null || externalGuard is not null || this.extraDependencies.Length!=0 || summaryMarkupActWrites is not null ||
            estimateRootQuantity is not null || numberedMainPrice || materialsPlannedPurchase is not null || summaryPlanClear is not null || catalogPurchase ||
            independentWorkbookGuard || summaryWorkClear || summaryMainSaleClear || directCompanyQuantity || inverse==(forward is not null)))
            throw new SqlWriteDependencyException("Addressed linked planning work proof does not cover this operation.");
        var writes=changes.Select(c=>c.Target).ToHashSet();
        Intent=new(operation,session,FixtureKind,changes,
            (historical?.Dependencies(original.Identity) ?? addressedPurchase?.Dependencies(writes) ?? addressedLinkedSale?.Dependencies(writes) ?? addressedFinancialRoot?.Dependencies(writes) ?? restCopySale?.Dependencies(writes) ?? restCopyWork?.Dependencies(writes) ??
                (linkedSystemWork?.IsAddressed==true?Array.Empty<SqlWriteExpectation>():
                    new[]{new SqlWriteExpectation(new(SqlWriteEntity.Contract,original.Identity.ContractId,"financial_graph"),SqlWriteValue.From(SqlLinkedFinancialGraph.Digest(original.Graph)))}))
                .Concat(original.Identity.Dependencies()).Concat(this.extraDependencies),protocolEpoch:original.Identity.ProtocolEpoch);
        // SyncActWork physically updates these headers even when their
        // totals stay equal. Reserve the same exact field in that forward
        // route without fabricating a receipt change or an Undo write.
        if(summaryMarkupActWrites is not null)
            foreach(var act in summaryMarkupActWrites) writes.Add(new(SqlWriteEntity.Act,act,"smr_amount"));
        scope=historical?.Scope(original.Identity,writes) ?? addressedPurchase?.Scope(writes) ?? addressedLinkedSale?.Scope(writes) ?? addressedFinancialRoot?.Scope(writes) ?? restCopySale?.Scope(writes,this.extraDependencies) ?? restCopyWork?.Scope(writes) ?? linkedSystemWork?.AddressedScope(writes) ?? new(original.Graph.Cells.Select(e=>SqlPlainPositionRead.FieldScope(e.Key,writes.Contains(e.Key)?SqlWriteLockMode.Exclusive:SqlWriteLockMode.Shared))
            .Concat(this.extraDependencies.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Concat(this.extraDependencies.Select(e=>(e.Target.Entity,e.Target.Id)).Distinct().Select(k=>new SqlWriteScopeRequest(new(k.Entity,k.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)))
            .Concat(original.Graph.Cells.Keys.Select(k=>(k.Entity,k.Id)).Distinct().SelectMany(k=>new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure}
                .Select(role=>new SqlWriteScopeRequest(new(k.Entity,k.Id,role),SqlWriteLockMode.Shared))))
            .Concat(original.Identity.IdentityScopes(false))
            .Concat(linkedSale?.Before.LegalOwner.AgreementId is long legalAgreement ?
                new[]{new SqlWriteScopeRequest(new(SqlWriteEntity.Agreement,legalAgreement,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)} : [])
            .Concat(mixedTransport?.ScopeRequests??[])
            .Concat(group?.SummarySupplierScopes()??[]),estimateColorSelection:false,financialSelection:true);
    }

    internal static bool SupportsCell(SqlFinancialGraphOriginal o,long position,string field)=>
        position > 0 && (o.HistoricalSale is null || field=="price" && o.HistoricalSale.CanEdit(o,position)) && (!o.Identity.Locked || field == "purchase_price") && (!o.IsNumberedMain || o.EstimateCells || field=="price" && SupportsNumberedMainPrice(o,position)) &&
        (field == "qty" ? SupportsEstimateRootQuantity(o, position) :
            field is "price" or "purchase_price" or "work_price" &&
                o.Graph.Cells.ContainsKey(new(SqlWriteEntity.Position,position,field)));

    // A composed m² root owns its stored sale rate, not its derived quantity.
    // This is the existing full financial writer's display proof, NEVER an
    // independent leaf reservation or permission to recompute historical area.
    internal static bool SupportsMaterialsDerivedRootSale(SqlFinancialGraphOriginal basis,
        SqlEstimateIdentityOriginal identity,CostMaterialsPosition source,bool allowLegacyWithoutProcurement=false)
    {
        // Only the customer-sale editor opts in. The existing derived
        // purchase-plan path still requires its physical procurement row.
        var legacy=allowLegacyWithoutProcurement && source.NativeProcurementId is null &&
            source.NativeCostValues is {SupplierKnown:true,SupplierId:null} costs &&
            costs.MatchesBefore("cost_price",SqlWriteValue.From(null));
        if(!IsIndependentCompanyQuantityOwner(basis.Identity) || basis.SummaryLink is not null ||
            basis.Graph.HasOtherContract || basis.Graph.OwnerId!=basis.Identity.ContractId ||
            !identity.EstimateCells || identity.Owner!=basis.Identity || identity.Nonce!=basis.FixtureNonce ||
            source is not {Id:>0,ParentId:null,IsAreaSummary:true,Work:false,Fact:null} ||
            (!legacy && source.NativeProcurementId is not >0) ||
            !identity.HasChildren(source.Id) || !identity.Rows.TryGetValue(source.Id,out var root) ||
            root is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false} ||
            !(legacy ? IsLegacyAreaSummary(root.Extra.Value as string) : SqlEstimateIdentityOriginal.Summary(root)) || root.System!=source.SystemId ||
            !root.Name.MatchesNative(source.Name) || !root.Unit.MatchesNative(source.Unit) ||
            source.NativeReadValues is not {} raw || !raw.MatchesSaleDisplay(source.Qty,source.Price) ||
            !TryGetEditorEvidence(basis,source.Id,"price",out var price,out _) || !raw.MatchesSaleBefore("price",price))
            return false;
        bool Exact(string field,SqlWriteValue native)=>
            basis.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,source.Id,field),out var actual)&&actual.Equals(native);
        return Exact("qty",root.Quantity)&&raw.MatchesSaleBefore("qty",root.Quantity)&&
            Exact("formulas",root.Formulas)&&Exact("parent_id",SqlWriteValue.From(null))&&
            Exact("stage_src",SqlWriteValue.From(null))&&Exact("out_of_kp",SqlWriteValue.From(false))&&
            Exact("system_id",SqlWriteValue.From(root.System))&&Exact("name",root.Name)&&Exact("unit",root.Unit);
    }

    internal static bool IsLegacyAreaSummary(string? metadata)
    {
        if(string.IsNullOrWhiteSpace(metadata))return false;
        try
        {
            using var json=JsonDocument.Parse(metadata);
            if(json.RootElement.ValueKind!=JsonValueKind.Object)return false;
            var names=new HashSet<string>(StringComparer.Ordinal);
            var summary=false;
            foreach(var p in json.RootElement.EnumerateObject())
            {
                if(!names.Add(p.Name) || p.Name is "m2_source" or "m2_sys" or "m2_order")return false;
                if(p.Name=="m2")summary=p.Value.ValueKind==JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString());
            }
            return summary;
        }
        catch(JsonException){return false;}
    }

    private static bool SupportsNumberedMainPrice(SqlFinancialGraphOriginal o,long position) =>
        o.Identity is { Locked: false, StageOf: null, BaseContractId: null, AgreementId: > 0, Schema32Fixture: true } &&
        o.Graph.OwnerId == o.Identity.ContractId &&
        o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"parent_id"),out var parent) && parent.Value is null &&
        o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"stage_src"),out var source) && source.Value is null &&
        o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"out_of_kp"),out var excluded) && excluded.MatchesNative(false);

    private static bool SupportsEstimateRootQuantity(SqlFinancialGraphOriginal o, long position)
    {
        if (!(o.EstimateCells && o.Identity is { Kind: "main" or "dop", Locked: false, StageOf: null, Schema32Fixture: true } ||
            o.Identity is { Kind: "kp", Locked: false, StageOf: null, Schema32Fixture: true,
                AgreementId: null, BaseContractId: null, CompanyId: null }) || o.Graph.OwnerId != o.Identity.ContractId)
            return false;
        bool Is(string field, object? value) =>
            o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position, position, field), out var native) &&
            native.MatchesNative(value);
        return Is("parent_id", null) && Is("stage_src", null) && Is("out_of_kp", false) &&
            o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"system_id"),out var system) &&
            system.Value is long systemId && systemId > 0 &&
            o.Graph.Cells.TryGetValue(new(SqlWriteEntity.System,systemId,"contract_id"),out var owner) &&
            owner.MatchesNative(o.Identity.ContractId) &&
            (o.EstimateCells && o.Identity.Kind is "main" or "dop" ||
             o.Graph.Cells.Any(p=>p.Key.Entity==SqlWriteEntity.Contract && p.Key.Field=="stage_of" &&
                p.Value.MatchesNative(o.Identity.ContractId)));
    }

    // Editor evidence is not a plain numeric original and cannot enter that writer.
    internal static bool TryGetEditorEvidence(SqlFinancialGraphOriginal o,long position,string field,
        out SqlWriteValue native, out SqlWriteValue formula)
    {
        native = formula = SqlWriteValue.From(null);
        if (!SupportsCell(o,position,field) ||
            !o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"system_id"),out var system) ||
            system.Value is not long id || id <= 0 ||
            !o.Graph.Cells.TryGetValue(new(SqlWriteEntity.System,id,"contract_id"),out var owner) ||
            !owner.MatchesNative(o.Identity.ContractId) ||
            !o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,field),out var value) ||
            !o.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"formulas"),out var map))
            return false;
        try { formula = SqlFormulaKeyEvidence.Read(map,field); }
        catch (InvalidDataException) { return false; }
        native = value;
        return true;
    }

    private static void Own(SqlFinancialGraphOriginal o,long position)
    {
        object? V(SqlWriteEntity e,long id,string f)=>o.Graph.Cells.TryGetValue(new(e,id,f),out var v)?v.Value:null;
        if(V(SqlWriteEntity.Position,position,"system_id") is not long sy ||
            !Equals(V(SqlWriteEntity.System,sy,"contract_id"),o.Identity.ContractId))
            throw new SqlWriteDependencyException("Позиция не принадлежит финансовому владельцу.");
    }

    internal static SqlFinancialGraphCommand CreateInline(SqlFinancialGraphOriginal o,long position,string field,string input,Guid operation,Guid session)
    {
        if(field is not ("price" or "purchase_price" or "work_price")) throw new ArgumentOutOfRangeException(nameof(field));
        Own(o,position);
        if(o.Identity.Locked && field!="purchase_price") throw new SqlWriteDependencyException("Документ подписан.");
        var priceTarget=new SqlWriteTarget(SqlWriteEntity.Position,position,field);
        var formulaTarget=new SqlWriteTarget(SqlWriteEntity.Position,position,"formulas");
        var old=o.Graph.Cells[priceTarget];var oldFormula=o.Graph.Cells[formulaTarget];
        var next=SqlServerDatabase.PrepareScopedPurchasePrice(old,oldFormula,input,field);
        var direct=new[]{new SqlWriteChange(priceTarget,old,next.Price),new SqlWriteChange(formulaTarget,oldFormula,next.Formulas)};
        // SaveCellCore exits before touching acts on an exact cell/formula no-op.
        if(old.Equals(next.Price)&&oldFormula.Equals(next.Formulas))
            return new(o,o.Graph,operation,session,(_,_,_)=>{},witnesses:direct);
        var refresh=field=="price" && (old.Value is null?(decimal?)null:Convert.ToDecimal(old.Value,CultureInfo.InvariantCulture)) !=
            (next.Price.Value is null?(decimal?)null:Convert.ToDecimal(next.Price.Value,CultureInfo.InvariantCulture));
        var expected=SqlLinkedFinancialGraph.ProjectPlanned(o.Graph,direct,true,refresh);
        return new(o,expected,operation,session,(conn,tx,money)=>
        {
            var error=SqlServerDatabase.ValidateCellInput(field,input,out var numeric,out var trimmed,out var value);
            if(error is not null) throw new SqlWriteDependencyException(error);
            var linked=new List<long>();
            var saved=SqlServerDatabase.SaveCellCore(conn,tx,position,o.Identity.ContractId,field,input,numeric,trimmed,value,"",out _,linked);
            if(!saved.Saved) throw new SqlWriteDependencyException(saved.Error??"Финансовая запись отклонена.");
            if(linked.Count>0) SqlServerStages.RefreshLinkedPrices(conn,tx,o.Identity.ContractId,linked,money,scopedIds:true);
        }) {fullCellSelection=FullLinkedCellSelection(o,field,[position])};
    }

    internal static SqlFinancialGraphCommand CreateEstimateRootQuantity(SqlFinancialGraphOriginal o,long position,
        string input,Guid operation,Guid session)
    {
        if (!SupportsCell(o, position, "qty"))
            throw new SqlWriteDependencyException("Недоступно количество исходной строки полного КП.");
        return CreateGraphRootQuantity(o,position,input,operation,session);
    }

    private static SqlFinancialGraphCommand CreateGraphRootQuantity(SqlFinancialGraphOriginal o,long position,
        string input,Guid operation,Guid session,Action<SqlConnection,SqlTransaction>? independentGuard=null,
        AddressedFinancialRoot? addressedFinancialRoot=null)
    {
        var target=new SqlWriteTarget(SqlWriteEntity.Position,position,"qty");
        var formulas=new SqlWriteTarget(SqlWriteEntity.Position,position,"formulas");
        var old=o.Graph.Cells[target];
        var raw=o.Graph.Cells[formulas];
        var next=addressedFinancialRoot is null ? SqlServerDatabase.PrepareScopedPurchasePrice(old,raw,input,"qty"):
            AddressedFinancialRoot.PrepareQuantity(old,raw,input);
        var direct=new[]{new SqlWriteChange(target,old,next.Price),new SqlWriteChange(formulas,raw,next.Formulas)};
        var changed=!old.Equals(next.Price)||!raw.Equals(next.Formulas);
        // Legacy SaveCellCore only propagates linked prices/work rates;
        // qty refreshes an area parent only when parent_id is present.
        // For this exact root there is no secondary DML, and the unchanged
        // stage allocations, money and acts are covered by the same graph.
        var expected=!changed?o.Graph:addressedFinancialRoot is not null?o.Graph.ProjectCells(direct):
            SqlLinkedFinancialGraph.Project(o.Graph,direct,true,false,[]);
        void RequireOrdinaryRoot(SqlConnection conn,SqlTransaction tx)
        {
            using var cmd=new SqlCommand("""
                SELECT p.extra_json FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE p.id=@position AND sy.contract_id=@owner AND p.parent_id IS NULL
                    AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,1)=0;
                """,conn,tx);
            cmd.Parameters.Add("@position",System.Data.SqlDbType.BigInt).Value=position;
            cmd.Parameters.Add("@owner",System.Data.SqlDbType.BigInt).Value=o.Identity.ContractId;
            using var reader=cmd.ExecuteReader();
            if (!reader.Read() || !SqlPurchasePriceOriginal.IsPlainManualArea(reader,0,new SqlFeedProjectionBudget()) ||
                reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Исходная строка стала зависимой строкой площади.");
        }
        return new(o,expected,operation,session,(conn,tx,money)=>
        {
            if (!changed) return;
            var error=SqlServerDatabase.ValidateCellInput("qty",input,out var numeric,out var trimmed,out var value);
            if(error is not null) throw new SqlWriteDependencyException(error);
            var saved=SqlServerDatabase.SaveCellCore(conn,tx,position,o.Identity.ContractId,"qty",input,numeric,trimmed,value,"",out _,
                scopedQuantity:addressedFinancialRoot is null?null:(next.Price,SqlFormulaKeyEvidence.Read(next.Formulas,"qty")));
            if(!saved.Saved) throw new SqlWriteDependencyException(saved.Error??"Количество не сохранено.");
        },externalGuard:addressedFinancialRoot is null?(independentGuard ?? RequireOrdinaryRoot):null,
            extraDependencies:addressedFinancialRoot is not null?null:
        [
            new(new(SqlWriteEntity.Position,position,"area_summary"),SqlWriteValue.From(false)),
            new(new(SqlWriteEntity.Contract,o.Identity.ContractId,"locked"),SqlWriteValue.From(false))
        ],witnesses:direct,estimateRootQuantity:position,directCompanyQuantity:independentGuard is not null,
            addressedFinancialRoot:addressedFinancialRoot);
    }

    internal static SqlFinancialGraphCommand CreateCells(SqlFinancialGraphOriginal o,string field,IReadOnlyDictionary<long,string> inputs,
        Guid operation,Guid session,bool nullActPriceIsZero=true) =>
        CreateCellsCore(o,field,inputs,operation,session,nullActPriceIsZero);

    private static SqlFinancialGraphCommand CreateCellsCore(SqlFinancialGraphOriginal o,string field,
        IReadOnlyDictionary<long,string> inputs,Guid operation,Guid session,bool nullActPriceIsZero,
        SqlMaterialMarkupOriginal? materialsPlan=null, SummaryPlanClearTarget[]? summaryPlan=null, bool summaryMainSaleClear=false,
        long[]? companySaleRows=null,bool preserveLiteralFormulaMap=false,AddressedPurchase? addressedPurchase=null,AddressedLinkedSale? addressedLinkedSale=null,AddressedFinancialRoot? addressedFinancialRoot=null,HistoricalKpSale.Target? historical=null,
        LinkedSaleBasis? linkedSaleBasis=null,AddressedRestCopySale? restCopySale=null)
    {
        if(field is not ("price" or "purchase_price" or "work_price")) throw new ArgumentOutOfRangeException(nameof(field));
        if(o.Identity.Locked && field!="purchase_price") throw new SqlWriteDependencyException("Документ подписан.");
        if (o.IsNumberedMain && !o.EstimateCells && (inputs.Count != 1 || !nullActPriceIsZero || !SupportsCell(o,inputs.Keys.Single(),field)))
            throw new SqlWriteDependencyException("Для приложения с номером доступна только цена одной строки.");
        var (direct,witnesses)=PrepareFinancialCellBatch(o,field,inputs,preserveFormulaMap:companySaleRows is not null || preserveLiteralFormulaMap,
            exactRateKey:addressedFinancialRoot?.ExactRateKey==true);
        var linkedIds=direct.Where(c=>c.Target.Field=="price" &&
            (c.Expected.Value is null?(decimal?)null:Convert.ToDecimal(c.Expected.Value,CultureInfo.InvariantCulture)) !=
            (c.Desired.Value is null?(decimal?)null:Convert.ToDecimal(c.Desired.Value,CultureInfo.InvariantCulture))).Select(c=>c.Target.Id).ToHashSet();
        var refresh=!summaryMainSaleClear && linkedIds.Count!=0;
        // The addressed proof admits exactly one literal purchase and an unchanged
        // raw formula witness. Reuse the frozen graph through its structural overlay;
        // all other graph operations retain the old complete projection.
        var expected=historical is not null ? o.Graph.ProjectCell(direct.Single(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==historical.Id && c.Target.Field=="price")) : addressedPurchase is not null
            ? o.Graph.ProjectCell(direct.Single(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==addressedPurchase.Position && c.Target.Field=="purchase_price"))
            : addressedFinancialRoot is not null
                ? addressedFinancialRoot.ExactRateKey?o.Graph.ProjectCells(direct):
                    o.Graph.ProjectCell(direct.Single(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==addressedFinancialRoot.Position && c.Target.Field==addressedFinancialRoot.Field))
                : addressedLinkedSale is not null ? addressedLinkedSale.ProjectExpected(direct)
                : restCopySale is not null ? restCopySale.ProjectExpected(direct,nullActPriceIsZero,refresh,linkedIds)
                : SqlLinkedFinancialGraph.ProjectPlanned(o.Graph,direct,nullActPriceIsZero,refresh,linkedIds);
        // The worker verifies this whole graph after taking the owner's membership scope,
        // and verifies the whole postimage after its journal write. With no stage there is
        // nothing to sync: RefreshLinkedPrices would return an empty @stages result only.
        var probeStages = historical is null && addressedLinkedSale is null && addressedFinancialRoot is null && refresh && (restCopySale is not null || o.SummaryLink is not null ||
            companySaleRows is null && !SqlSummaryPriceExchange.OnlyOrdinaryOwner(o));
        var legalSale=linkedSaleBasis is null?null:new LinkedSalePostimage(linkedSaleBasis,ProjectLinkedSaleLegal(linkedSaleBasis,expected));
        return new(o,expected,operation,session,(conn,tx,money)=>
        {
            SqlServerDatabase.ApplyFinancialCellsCore(conn,tx,o.Identity.ContractId,o.Identity.ObjectId,field,direct,o.Graph,expected,
                nullActPriceIsZero, summaryMainSaleClear:summaryMainSaleClear);
            // The stage refresh is defined for full KP only; MAIN updates
            // selected positions and their own unsigned act lines.
            if(probeStages) SqlServerStages.RefreshLinkedPrices(conn,tx,o.Identity.ContractId,linkedIds,money,scopedIds:true);
        },externalGuard:companySaleRows is not null ? (conn,tx) => RequireCompanySaleExchangeRows(conn,tx,o.Identity,companySaleRows) :
                summaryPlan is not null ? (conn,tx) => RequireSummaryPlanClearFacts(conn,tx,summaryPlan) :
                materialsPlan is null ? null : (conn,tx) => RequireMaterialsPlannedPurchaseFact(conn,tx,materialsPlan),
            extraDependencies:companySaleRows is not null ? new[]{CompanySaleExchangeProof(o.Identity.ContractId,companySaleRows)} :
                summaryPlan is not null ? SummaryPlanClearDependencies(summaryPlan,
                unnumberedBase:o.SummaryLink is null && o.Identity.Kind == "dop" ? o.Identity.BaseContractId : null, linked:o) :
                materialsPlan is null ? null : MaterialsPlannedPurchaseDependencies(materialsPlan),
            witnesses:witnesses,numberedMainPrice:o.IsNumberedMain,materialsPlannedPurchase:materialsPlan,
            summaryPlanClear:summaryPlan,summaryMainSaleClear:summaryMainSaleClear,
            independentWorkbookGuard:companySaleRows is not null,addressedPurchase:addressedPurchase,addressedLinkedSale:addressedLinkedSale,addressedFinancialRoot:addressedFinancialRoot,historical:historical,linkedSale:legalSale,restCopySale:restCopySale)
            { fullCellSelection=companySaleRows is null && summaryPlan is null && materialsPlan is null &&
                !summaryMainSaleClear && addressedPurchase is null && addressedLinkedSale is null && addressedFinancialRoot is null && restCopySale is null &&
                historical is null && legalSale is null ? FullLinkedCellSelection(o,field,inputs.Keys) : null,
                directCompanySale=field=="price" && inputs.Count==1 && linkedSaleBasis is null && nullActPriceIsZero && summaryPlan is null &&
                materialsPlan is null && !summaryMainSaleClear && companySaleRows is null && o.Identity.CompanyId is >0 };
    }

    // Already prepared graph effects, not a second writer or new admission.
    // Validate the source's physical member against this captured graph. This
    // is also used for the rate-only frame where linked dependent sums are refused.
    internal static bool MatchesEstimateGroupPosition(SqlFinancialGraphOriginal basis,EstimateDocument source,EstimateRow row,SqlWriteChange change)
    {
        var cells=basis.Graph.Cells;
        bool Is(string field,object? value)=>cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,field),out var actual) && actual.MatchesNative(value);
        bool Text(string field,string shown)=>cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,field),out var actual) &&
            actual.Value is (null or string) && (actual.Value as string??"")==shown;
        if(source.ContractId!=basis.Identity.ContractId || basis.Graph.OwnerId!=source.ContractId || row.Id<=0 || row.IsSystem ||
            change.Target.Entity!=SqlWriteEntity.Position || change.Target.Id!=row.Id || !Is("system_id",(long)row.SystemId) ||
            !cells.TryGetValue(new(SqlWriteEntity.System,row.SystemId,"contract_id"),out var owner) || !owner.MatchesNative(basis.Identity.ContractId) ||
            !Text("name",row.Name) || !Text("unit",row.Unit) || !Is("parent_id",row.ParentPositionId is int parent ? (long?)parent : null) ||
            !cells.TryGetValue(change.Target,out var before) || !before.Equals(change.Expected) ||
            !row.MatchesNativeNumber(change.Target.Field,change.Expected))return false;
        decimal? shown=change.Target.Field switch {"qty"=>row.Qty,"price"=>row.Price,"work_price"=>row.WorkPrice,"purchase_price"=>row.PurchasePrice,_=>null};
        if(change.Expected.Value is null)return shown==(change.Target.Field is "qty" or "price" ? 0m : null);
        return change.Expected.Value is double old && double.IsFinite(old) && Math.Abs(old)<=(double)NumberText.MaxNumber && shown==Money.FromDouble(old);
    }

    internal sealed record EstimateGroupPreview(EstimateGroups.PreparedRateFrame Rates,EstimateEditPreview.Edit[]? Edits,SqlWriteChange[]? ProjectionChanges);

    internal EstimateGroupPreview? PreparedEstimateGroupPreview(SqlFinancialGraphOriginal basis,EstimateDocument source,
        IReadOnlyList<long> members,string field,string input)
    {
        if(inverse || !ReferenceEquals(basis,original) || members.Count<2 || field is not ("price" or "purchase_price" or "work_price") ||
            EstimateGroups.PreparedRates(members,field,Intent.Changes,financialGraph:true) is not {} rates)return null;
        var wanted=members.ToHashSet();
        var changes=Intent.Changes.ToDictionary(c=>c.Target);
        var edits=new List<EstimateEditPreview.Edit>(wanted.Count);
        var formulaWitnesses=new Dictionary<SqlWriteTarget,SqlWriteChange>();
        var membersSeen=new HashSet<long>();
        bool complete=true;
        foreach(var row in source.PositionsInOrder)
        {
            if(!wanted.Contains(row.Id))continue;
            var target=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,field);
            var mapTarget=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,"formulas");
            if(!membersSeen.Add(row.Id) || !changes.TryGetValue(target,out var scalar) || !MatchesEstimateGroupPosition(basis,source,row,scalar) ||
                !expected.Cells.TryGetValue(target,out var after) || !after.Equals(scalar.Desired))return null;
            // Both byte-exact physical maps belong to this actual command. Only
            // the selected logical key may differ; harmless JSON normalization
            // is not a second monetary effect. Do not lose other graph effects.
            if(!changes.TryGetValue(mapTarget,out var map) || !basis.Graph.Cells.TryGetValue(mapTarget,out var oldMap) ||
                !expected.Cells.TryGetValue(mapTarget,out var newMap) || !map.Expected.Equals(oldMap) || !map.Desired.Equals(newMap))return null;
            try
            {
                var oldFormula=SqlFormulaKeyEvidence.Read(oldMap,field);var newFormula=SqlFormulaKeyEvidence.Read(newMap,field);
                if(!SqlFormulaKeyEvidence.Read(SqlWriteValue.From(row.Formulas),field).Equals(oldFormula))return null;
                var patched=SqlFormulaKeyEvidence.Patch(oldMap,field,oldFormula,newFormula);
                if(!patched.Equals(newMap) && (newMap.Value is not string json || !SqlServerDatabase.JsonEquivalent(patched.Value as string,json)))
                {complete=false;continue;}
                var formula=new SqlWriteChange(new(SqlWriteEntity.Position,row.Id,"formula_"+field),oldFormula,newFormula);
                formulaWitnesses.Add(mapTarget,formula);
                edits.Add(new(row.Id,field,input){PreparedNumber=new(null,scalar,formula){Graph=basis}});
            }
            catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException or ArgumentException) { complete=false; }
        }
        if(!membersSeen.SetEquals(wanted))return null;
        if(Intent.Changes.Any(change=>!change.Expected.Equals(change.Desired) &&
            (change.Target.Entity!=SqlWriteEntity.Position || !wanted.Contains(change.Target.Id) ||
             change.Target.Field!=field && change.Target.Field!="formulas")))complete=false;
        if(!complete || edits.Count!=wanted.Count)return new(rates,null,null);
        return new(rates,edits.ToArray(),Intent.Changes.Select(change=>formulaWitnesses.GetValueOrDefault(change.Target)??change).ToArray());
    }

    // The existing scalar/group preparation is field-specific, not
    // transaction-specific. A reviewed mixed workbook can combine its
    // complete batches in one graph and journal without a second writer.
    private static (List<SqlWriteChange> Direct,List<SqlWriteChange> Witnesses) PrepareFinancialCellBatch(
        SqlFinancialGraphOriginal o,string field,IReadOnlyDictionary<long,string> inputs,bool preserveFormulaMap=false,bool exactRateKey=false)
    {
        var witnesses=new List<SqlWriteChange>();var direct=new List<SqlWriteChange>();
        foreach(var pair in inputs)
        {
            Own(o,pair.Key);
            var target=new SqlWriteTarget(SqlWriteEntity.Position,pair.Key,field);var ft=new SqlWriteTarget(SqlWriteEntity.Position,pair.Key,"formulas");
            var old=o.Graph.Cells[target];var raw=o.Graph.Cells[ft];
            var next=exactRateKey?AddressedFinancialRoot.PrepareEstimateRate(field,old,raw,pair.Value):
                SqlServerDatabase.PrepareScopedPurchasePrice(old,raw,pair.Value,field,
                preserveLiteralFormulaMap:preserveFormulaMap);
            witnesses.Add(new(target,old,next.Price));witnesses.Add(new(ft,raw,next.Formulas));
            if(old.Equals(next.Price)&&raw.Equals(next.Formulas)) continue;
            direct.Add(new(target,old,next.Price));direct.Add(new(ft,raw,next.Formulas));
        }
        return (direct,witnesses);
    }

    internal static SqlFinancialGraphCommand CreatePriceLike(SqlFinancialGraphOriginal o,PriceLikeBatchPlan.Plan plan,string field,
        Guid operation,Guid session,SqlCostGroupOriginal? group=null,long? sourceId=null)
    {
        if(field is not ("price" or "purchase_price") || plan.TargetIds.Count is <1 or >PriceLikeBatchPlan.MaxChanges ||
            plan.TargetIds.Distinct().Count()!=plan.TargetIds.Count) throw new ArgumentException("Недопустимый пакет одинаковых цен.");
        if(o.Identity.Locked) throw new SqlWriteDependencyException("Документ подписан.");
        if(sourceId is not long source) throw new ArgumentException("Исходная позиция обязательна для переноса одинаковых цен.");
        object? V(long id,string f)=>o.Graph.Cells[new(SqlWriteEntity.Position,id,f)].Value;
        var rows=o.Graph.Cells.Keys.Where(k=>k.Entity==SqlWriteEntity.Position && k.Field=="system_id")
            .Select(k=>k.Id).Where(id=>Equals(o.Graph.Cells[new(SqlWriteEntity.System,Convert.ToInt64(V(id,"system_id")),"contract_id")].Value,o.Identity.ContractId))
            .Select(id=>new PriceLikeBatchPlan.Position(id,V(id,"name") as string??"",V(id,"unit") as string??"",V(id,"parent_id") is null,
                Equals(V(id,"out_of_kp"),true),V(id,"price") is null?0m:Convert.ToDecimal(V(id,"price"),CultureInfo.InvariantCulture),
                V(id,"purchase_price") is null?null:Convert.ToDecimal(V(id,"purchase_price"),CultureInfo.InvariantCulture),V(id,"formulas") as string)).ToArray();
        if(!PriceLikeBatchPlan.Matches(plan,PriceLikeBatchPlan.Build(rows,source,field))) throw new SqlWriteDependencyException("Изменился состав одинаковых позиций.");
        var direct=new List<SqlWriteChange>();var formulas=new Dictionary<long,string?>();
        foreach(var id in plan.TargetIds)
        {
            Own(o,id);
            var target=new SqlWriteTarget(SqlWriteEntity.Position,id,field);var ft=new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas");
            var old=o.Graph.Cells[target];var raw=o.Graph.Cells[ft];
            var next=SqlServerDatabase.PrepareScopedPurchasePrice(old,raw,plan.Price?.ToString(CultureInfo.InvariantCulture)??"",field);
            direct.Add(new(target,old,SqlWriteValue.From(plan.Price is decimal p?(object)(double)p:null)));
            var map=string.IsNullOrWhiteSpace(raw.Value as string)?new System.Text.Json.Nodes.JsonObject():
                System.Text.Json.Nodes.JsonNode.Parse((string)raw.Value!) as System.Text.Json.Nodes.JsonObject ?? throw new InvalidDataException("Некорректные формулы.");
            map.Remove(field);
            var normalized=SqlWriteValue.From(map.ToJsonString(new System.Text.Json.JsonSerializerOptions {Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}));
            direct.Add(new(ft,raw,normalized));formulas.Add(id,(string)normalized.Value!);
        }
        var refresh=field=="price";
        var expected=SqlLinkedFinancialGraph.ProjectPlanned(o.Graph,direct,false,refresh);
        return new(o,expected,operation,session,(conn,tx,money)=>SqlServerPriceLike.ApplyPriceLikeCore(conn,tx,o.Identity.ContractId,
            o.Identity.ObjectId,"",field,plan,money,formulas),group)
            {fullCellSelection=group is null?FullLinkedCellSelection(o,field,plan.TargetIds):null};
    }

    internal static SqlFinancialGraphCommand CreateSummaryMarkup(SqlFinancialGraphOriginal o,IReadOnlyCollection<long> ids,decimal percent,
        Guid operation,Guid session,SqlCostGroupOriginal? group=null)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var selected=ids.Take(WorkPriceBatchPolicy.MaxBatchRows+1).ToArray();
        WorkPriceBatchPolicy.ValidateSelection(o.Identity.ContractId,selected,0m);
        if(o.Identity.Locked) throw new SqlWriteDependencyException("Документ подписан.");
        var updates=new List<(long Id,decimal Amount)>();var direct=new List<SqlWriteChange>();
        foreach(var id in selected)
        {
            Own(o,id);
            if(o.Graph.Cells[new(SqlWriteEntity.Position,id,"parent_id")].Value is not null ||
                !Equals(o.Graph.Cells[new(SqlWriteEntity.Position,id,"out_of_kp")].Value,false))
                throw new SqlWriteDependencyException("Наценка требует корневые строки сметы.");
            var target=new SqlWriteTarget(SqlWriteEntity.Position,id,"work_sell");
            var cost=o.Graph.Cells[new(SqlWriteEntity.Position,id,"work_cost")];var old=o.Graph.Cells[target];
            var value=SqlPositionNumericPolicy.PrepareMarkup(old,cost,percent);
            if(!old.Equals(value)) {direct.Add(new(target,old,value));updates.Add((id,Convert.ToDecimal(value.Value,CultureInfo.InvariantCulture)));}
        }
        var positional=o.Graph.Cells[new(SqlWriteEntity.Contract,o.Identity.ContractId,"smr_mode")].MatchesNative("pos");
        var projection=direct.Count==0 ? o.Graph : SqlLinkedFinancialGraph.Project(o.Graph,direct,true,false,[]);
        var (projected,actIds)=SqlLinkedFinancialGraph.ProjectMarkupActs(projection,updates.Select(p=>p.Id).ToArray());
        return new(o,projected,operation,session,(conn,tx,money)=>
        {
            var acts=new HashSet<long>();
            foreach(var chunk in updates.Chunk(500))
            {
                SqlServerCostSummary.ApplySmrMarkupBatch(conn,tx,checked((int)o.Identity.ContractId),chunk);
                if(positional)
                    acts.UnionWith(SqlServerDatabase.TouchedUnsignedActs(conn,tx,chunk.Select(p=>p.Id).ToArray(),o.Identity.ContractId));
            }
            // No aggregate DML outside the admitted act set. In other SMR
            // modes the original SyncActWork did not update any act header.
            if(!acts.SetEquals(actIds)) throw new SqlWriteDependencyException("Изменился состав актов для пересчёта СМР.");
            SqlServerDatabase.SyncActWork(conn,tx,acts);
            SqlServerCostSummary.WriteSmrMarkupAudit(conn,tx,checked((int)o.Identity.ContractId),updates.Count,percent);
        },group,witnesses:selected.Select(id=>
        {
            var t=new SqlWriteTarget(SqlWriteEntity.Position,id,"work_sell");
            return new SqlWriteChange(t,o.Graph.Cells[t],projected.Cells[t]);
        }).ToArray(),summaryMarkupActWrites:actIds);
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent){Require(intent);return scope;}
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>Require(intent);
    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>throw new InvalidOperationException("Financial graph requires terminal journal proof.");
    private SqlSectionIdentity ReadCurrentIdentity(SqlConnection conn, SqlTransaction tx) =>
        // An internal plan does not touch structural/financial rows outside its proven root.
        // Retain the same native legal/group header, signature and archive checks;
        // the addressed proof validates the exact native membership and absence ranges.
        addressedPurchase is not null ? SqlFinancialGraphOriginal.ReadIdentity(conn,tx,original.Identity.ContractId) :
        original.SummaryLink is not null ? RequirePlanIdentity(conn, tx, default) :
        original.EstimateCells
            ? SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn, tx, original.Identity.ContractId,
                ordinaryAddendumBase: IsSummaryAddendumPlanClear)
            : SqlFinancialGraphOriginal.ReadIdentity(conn, tx, original.Identity.ContractId, numberedMainPrice);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        Require(intent);
        // Acquire the exact root's range before validating its graph original,
        // so no intervening native quantity/role write can become our baseline.
        if (estimateRootQuantity is not null || catalogPurchase || independentWorkbookGuard) externalGuard?.Invoke(conn,tx);
        // AddressedFinancialRoot.RequireCurrent owns the same native identity
        // read in its proof packet, before its locked range and operand results.
        if((historical is null && addressedFinancialRoot is null && ReadCurrentIdentity(conn,tx)!=original.Identity) ||
            historical is null && addressedPurchase is null && addressedLinkedSale is null && addressedFinancialRoot is null && restCopySale is null && restCopyWork is null && linkedSystemWork?.IsAddressed!=true && !SqlLinkedFinancialGraph.Same(original.Graph,SqlLinkedFinancialGraph.Read(conn,tx,original.Identity.ContractId)))
            throw new SqlWriteDependencyException("Финансовый оригинал изменился.");
        historical?.RequireCurrent(conn,tx,original);
        addressedPurchase?.RequireCurrent(conn,tx);
        addressedLinkedSale?.RequireCurrent(conn,tx);
        restCopySale?.RequireCurrent(conn,tx);
        restCopyWork?.RequireCurrent(conn,tx);
        addressedFinancialRoot?.RequireCurrent(conn,tx);
        group?.RequireCurrent(conn,tx);
        if(linkedSystemWork is {} systemBefore&&!systemBefore.NativeCurrent(conn,tx,original.Graph,snapshot:false))
            throw new SqlWriteDependencyException("Native linked System Work opening changed.");
        linkedSale?.RequireBefore(conn,tx,original,mixedTransport?.Before.Articles);
        mixedTransport?.CheckBefore(conn,tx);
        if (estimateRootQuantity is null && !catalogPurchase && !independentWorkbookGuard) externalGuard?.Invoke(conn,tx);
        var money=new List<SqlServerStages.StageMoneyRefresh>();
        mixedTransport?.Apply(conn,tx,intent);
        if(inverse)
        {
            // The existing transport writer has already restored its amount
            // and audited all three fields. Never restore that graph cell twice.
            if(mixedTransport is not null)
            {
                mixedTransport.ApplyShares(conn,tx);
                var afterTransport=SqlLinkedFinancialGraph.ProjectPlanned(original.Graph,mixedTransport.GraphChanges.ToArray(),true,false);
                SqlLinkedFinancialGraph.Restore(conn,tx,expected,afterTransport,estimateRootQuantity);
            }
            else if(historical is null && addressedPurchase is null && addressedLinkedSale is null && addressedFinancialRoot is null && restCopySale is null && restCopyWork is null && linkedSystemWork?.IsAddressed!=true) SqlLinkedFinancialGraph.Restore(conn,tx,expected,original.Graph,estimateRootQuantity);
            else SqlLinkedFinancialGraph.RestoreChanges(conn,tx,expected,original.Graph,estimateRootQuantity);
            SqlServerDatabase.WriteFinancialRestoreAudit(conn,tx,original.Identity.ContractId,original.Identity.ObjectId,
                SqlLinkedFinancialGraph.Changes(original.Graph,expected).Where(c=>mixedTransport is null || !mixedTransport.GraphChanges.Any(g=>g.Target==c.Target)).ToArray());
        }
        else
        {
            forward!(conn,tx,money);
            mixedTransport?.ApplyShares(conn,tx);
        }
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        externalGuard?.Invoke(conn,tx);
        group?.RequireCurrent(conn,tx);
        if(linkedSystemWork is {} systemAfter&&!systemAfter.NativeCurrent(conn,tx,expected,snapshot:false,terminal:true))
            throw new SqlWriteDependencyException("Native linked System Work terminal changed.");
        if(money.Count>0) SqlServerStages.VerifyLinkedPriceMoney(conn,tx,original.Identity.ContractId,money);
        if((historical is null && addressedFinancialRoot is null && ReadCurrentIdentity(conn,tx)!=original.Identity) ||
            historical is null && addressedPurchase is null && addressedLinkedSale is null && addressedFinancialRoot is null && restCopySale is null && restCopyWork is null && linkedSystemWork?.IsAddressed!=true && !SqlLinkedFinancialGraph.Same(expected,SqlLinkedFinancialGraph.Read(conn,tx,original.Identity.ContractId)))
            throw new SqlWriteDependencyException("Не подтверждён окончательный финансовый граф.");
        historical?.Advance(expected).RequireCurrent(conn,tx,original);
        addressedPurchase?.Advance(expected).RequireCurrent(conn,tx);
        addressedLinkedSale?.Advance(expected).RequireCurrent(conn,tx,terminal:true);
        restCopySale?.Advance(expected).RequireCurrent(conn,tx,terminal:true);
        restCopyWork?.Advance(expected).RequireCurrent(conn,tx,terminal:true);
        addressedFinancialRoot?.Advance(expected).RequireCurrent(conn,tx);
        linkedSale?.RequireAfter(conn,tx,original,expected,mixedTransport?.After.Articles);
        mixedTransport?.CheckAfter(conn,tx);
        return receipt;
    }
    internal SqlFinancialGraphCommand CreateInverse(Guid ownerSession,SqlWriteExecutionResult result,Guid operation)
    {
        SqlWriteReceipt.RequireConfirmed(ownerSession,Intent,result);
        if (estimateRootQuantity is not null)
            _ = SqlWriteUndoStep.FromConfirmed(ownerSession,Intent,result);
        return new(original with {Graph=expected},original.Graph,operation,ownerSession,null,inverse:true,externalGuard:externalGuard,extraDependencies:historical is null?extraDependencies:null,
            witnesses:Intent.Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)).ToArray(),
            estimateRootQuantity:estimateRootQuantity,numberedMainPrice:numberedMainPrice,
            materialsPlannedPurchase:materialsPlannedPurchase,directCompanyQuantity:directCompanyQuantity,
            summaryPlanClear:summaryPlanClear,summaryWorkClear:IsSummaryWorkClear,summaryMainSaleClear:IsSummaryMainSaleClear,catalogPurchase:catalogPurchase,
            independentWorkbookGuard:independentWorkbookGuard,addressedPurchase:addressedPurchase?.Advance(expected),addressedLinkedSale:addressedLinkedSale?.Advance(expected),addressedFinancialRoot:addressedFinancialRoot?.Advance(expected),historical:historical?.Advance(expected),linkedSale:linkedSale?.Reverse(),legalMixedExchange:legalMixedExchange,mixedTransport:mixedTransport?.Reverse(ownerSession,result,operation),restCopySale:restCopySale?.Advance(expected),restCopyWork:restCopyWork?.Advance(expected),linkedSystemWork:linkedSystemWork)
            {PriceDiscountSmrMode=PriceDiscountSmrMode,directCompanySale=directCompanySale,fullCellSelection=fullCellSelection,derivedMaterialsPlan=derivedMaterialsPlan};
    }
    internal SqlFinancialGraphOriginal Advance(Guid ownerSession,SqlWriteExecutionResult result)
    {
        SqlWriteReceipt.RequireConfirmed(ownerSession,Intent,result);return original with {Graph=expected};
    }
    internal bool MatchesReadback(SqlFinancialGraphOriginal current)=>historical is not null ? current.Identity==original.Identity && current.FixtureNonce==FixtureNonce && historical.Advance(expected).Matches(current) : addressedPurchase is not null ? AddressedPurchasePublished(current) : current.Identity==original.Identity &&
        current.FixtureNonce==FixtureNonce && SqlLinkedFinancialGraph.Same(expected,current.Graph) &&
        (!directCompanyQuantity || estimateRootQuantity is long root && SupportsDirectCompanyQuantity(current,root));

    internal static SqlFinancialGraphCommand CreateMaterialMarkup(SqlFinancialGraphOriginal o,SqlPurchasePriceKeyCommand key)
    {
        if(!key.IsOwnedMaterialMarkup) throw new ArgumentException("Material markup intent required.");
        var direct=new List<SqlWriteChange>();
        var keyTargets=key.Intent.Changes.Select(c=>c.Target).ToHashSet();
        foreach(var c in key.Intent.Changes.Where(c=>!c.Target.Field.StartsWith("formula_",StringComparison.Ordinal)))
        {
            Own(o,c.Target.Id);
            if(!o.Graph.Cells[c.Target].Equals(c.Expected)) throw new SqlWriteDependencyException("Изменился исходный материал.");
            direct.Add(c);
        }
        foreach(var c in key.Intent.Changes.Where(c=>c.Target.Field.StartsWith("formula_",StringComparison.Ordinal)))
        {
            var target=new SqlWriteTarget(SqlWriteEntity.Position,c.Target.Id,"formulas");
            var raw=o.Graph.Cells[target];
            var desired=SqlFormulaKeyEvidence.Patch(raw,c.Target.Field[8..],c.Expected,c.Desired);
            direct.Add(new(target,raw,desired));
        }
        // Legacy material markup skips equal target cells entirely, including
        // historical unsigned act prices. Preserve those direct no-op witnesses.
        var effective=direct.Where(c=>!c.Expected.Equals(c.Desired)).ToArray();
        var refresh=false;
        var expected=SqlLinkedFinancialGraph.ProjectPlanned(o.Graph,effective,false,refresh);
        void Guard(SqlConnection conn,SqlTransaction tx)
        {
            key.RequireMaterialMarkupMembership(conn,tx);
            key.ReadCurrentMaterialMarkup(conn,tx);
        }
        return new(o,expected,key.Intent.OperationId,key.Intent.ClientSessionId,(conn,tx,money)=>
        {
            var column=key.Field==SqlPositionNumericField.SalePrice?"price":"purchase_price";
            SqlServerDatabase.ApplyFinancialCellsCore(conn,tx,o.Identity.ContractId,o.Identity.ObjectId,column,effective,o.Graph,expected,nullActPriceIsZero:false,materialMarkup:true);

        },externalGuard:Guard,extraDependencies:key.Intent.Expectations.Where(e=>
            e.Target.Entity==SqlWriteEntity.Procurement || e.Target.Field.StartsWith("material_markup_",StringComparison.Ordinal) ||
            e.Target.Entity==SqlWriteEntity.Position && e.Target.Field is "price" or "purchase_price" or "formula_price" or "formula_purchase_price" &&
            !keyTargets.Contains(e.Target)),witnesses:direct) { materialMarkup = key };
    }

    private void Require(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent)) throw new InvalidOperationException("Exact financial intent required.");
    }
}

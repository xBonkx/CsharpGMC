using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private int _summaryFeedVisit;
    private TagRules? _scopedSummaryTotalsRules;
    private (CostSummaryData Data,SqlWriteFeedCursor Cursor,string Nonce,GmcSmeta.Core.Domain.Totals.ClientBasis Basis)? _summaryClientHeader;
    private SqlServerCostTotals.OwnedSummaryDisplay? _summaryTotalsDisplay;
    private IReadOnlyDictionary<long, SqlMaterialMarkupOriginal>? _scopedSummaryPlans;
    private ScopedFinancialBasis? _scopedSummaryNumberedPlan;
    private (string Nonce, OrdinarySalePublication<CostSummaryRow> Publication)? _summaryOrdinarySales;

    // Not a calculation source: the early frame and pending overlays deliberately
    // retain their established arithmetic. Never borrow a tag from an older row or cursor.
    internal OrdinarySaleEvidence? ConfirmedSummarySale(CostSummaryRow row) =>
        _summaryOrdinarySales is { } held && held.Nonce==_scopedReadNonce && SummarySnapshotReady &&
        ReferenceEquals(_scopedSummaryCursor,_summaryFeedObserved) && _scopedUnresolved is null && _saveError is null
            ? held.Publication.For(_costSummaryData,_scopedSummaryCursor,row,
                pending:_scopedWritePending || _saveAwaitingReadback || _summaryCellWorkerActive ||
                    _summaryMoneyDrafts.Count!=0 || _summarySalePreviewOwner is not null || _scopedSummaryInlineEdit is not null)
            : null;

    private sealed record OwnedSummarySnapshot(CostSummaryData Data, ScopedCells? Numbers,
        SqlTotalsArticleOriginal? Articles, SqlSystemSmrTransferOriginal? Transfer, bool HistoryLost,
        IReadOnlyDictionary<long, SqlServerCostSummary.SummarySupplierWitness>? Suppliers, TagRules Rules)
    {
        internal CostSummaryAmounts.Snapshot? BorrowedAmounts { get; init; }
        internal GmcSmeta.Core.Domain.Totals.ClientBasis? ClientBasis { get; init; }
        internal SqlServerCostTotals.DisplayMetadata? TotalsMetadata { get; init; }
        internal long MinimumValidVersion { get; init; }
        internal ScopedFinancialBasis? Financial { get; init; }
        internal (string Nonce, OrdinarySalePublication<CostSummaryRow> Publication)? OrdinarySales { get; init; }
        internal ScopedFinancialBasis? NumberedPlan { get; init; }
        internal IReadOnlyDictionary<long, SqlMaterialMarkupOriginal>? Plans { get; init; }
        internal DeferredSummaryTransfer? DeferredTransfer { get; init; }
    }

    // Only the optional transfer command needs a new full source digest.
    // The own-only scalar ACK already proved that the native header/owner
    // stayed unchanged. Retain eligibility, never the outdated amount/intent.
    private sealed record DeferredSummaryTransfer(SqlTotalsArticleOriginal Identity,bool HasSources);

    private static (SqlSystemSmrTransferOriginal? Transfer,DeferredSummaryTransfer? Deferred) RetainSummaryTransfer(
        OwnedSummarySnapshot old,CostSummaryData projected,SqlSectionIdentity owner,IReadOnlySet<string> kinds,
        IEnumerable<SqlWriteAppliedChange> changes,CancellationToken token)
    {
        if(!kinds.Contains(SqlSystemSmrTransferCommand.FixtureKind))return (null,null);
        var affected=changes.Where(d=>d.Target.Field is "qty" or "work_sell" && !d.Before.Equals(d.After)).ToArray();
        if(affected.Length==0)return (old.Transfer,old.DeferredTransfer);
        var identity=old.Transfer?.Identity??old.DeferredTransfer?.Identity;
        if(identity is null || identity.LegalOwner!=owner || identity.ProtocolEpoch!=owner.ProtocolEpoch ||
            !SqlSystemSmrTransferOriginal.SupportsDirectOwner(owner))return (null,null);
        bool hasSources=old.Transfer?.Systems>0 || old.DeferredTransfer?.HasSources==true;
        if(affected.Any(d=>d.Target.Field=="work_sell" && d.After.Value is not null))hasSources=true;
        else if(affected.Any(d=>d.Target.Field=="work_sell" && d.After.Value is null))
        {
            // Summary.Rows is the unfiltered top-row input of the very same
            // SQL aggregate. Only clearing a rate can remove its last source.
            hasSources=projected.Rows.Any(r=>{token.ThrowIfCancellationRequested();return r.UWsell.HasValue;});
        }
        return (null,new(identity,hasSources));
    }

    // Display-only negative hint, deliberately separate from ordinary SALE
    // eligibility. The company's actual native identity is proved below.
    private static (long ObjectId,long CompanyId)? SummaryCompanyMetadataHint(DocRow? doc,int contract,bool moneyFromStages) =>
        !moneyFromStages && doc is {Kind:"kp",Locked:false,IsKpArchived:false,IsStage:false,StageRest:false,
            CompanyId:>0,ObjectId:>0,BaseContractId:null} && doc.Id==contract && contract>0 &&
        (doc.LegalIdentity is null || doc.LegalIdentity is {AgreementId:null,CompanyId:null,AnnexNumber:""})
            ? (doc.ObjectId,doc.CompanyId.Value):null;

    private static bool CompanyOpeningMetadataMatches((long ObjectId,long CompanyId)? owner,ScopedFinancialBasis financial,
        CostSummaryData summary,SqlServerCostTotals.DisplayMetadata metadata,string nonce)
    {
        var original=financial.Original;var identity=original.Identity;var graph=original.Graph;
        // The native decoder sets HasLinkedWarmTerms for ANY act, act line,
        // foreign document, or stage link. False on a complete native graph
        // is the exact negative witness, not a rescan of all position cells.
        if(owner is not {} company || !SqlNoteWriteBaseline.IsIndependentNumericOwner(identity) ||
            identity.ObjectId!=company.ObjectId || identity.CompanyId!=company.CompanyId || original.FixtureNonce!=nonce ||
            graph is not {HasCompleteNativeSnapshot:true,HasLinkedWarmTerms:false,HasOtherContract:false} || graph.OwnerId!=identity.ContractId ||
            !graph.Cells.TryGetValue(new(SqlWriteEntity.Object,identity.ObjectId,"archived"),out var archived) || !archived.MatchesNative(false) ||
            summary.DocumentTotals is not {Kind:"kp"} document || document.Id!=identity.ContractId || document.Form!=identity.Form ||
            document.Form!=metadata.Form || summary.Rows is not SqlServerCostSummary.OpeningRows rows || !rows.IsOwner(summary))return false;
        bool Term(string field,object? value)=>graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,identity.ContractId,field),out var native) && native.MatchesNative(value);
        bool Article(string field,decimal? value)=>graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,identity.ContractId,field),out var native) &&
            (native.Value is null ? value is null : native.Value is double raw && Money.FromDouble(raw)==value);
        return Term("object_id",identity.ObjectId) && Term("kind","kp") && Term("form",metadata.Form) &&
            Term("locked",false) && Term("stage_of",null) && Term("stage_rest",false) && Term("smr_mode",metadata.SmrMode) &&
            Article("transport_amount",metadata.TransportAmount) && Article("pnr_amount",metadata.PnrAmount) &&
            document.Transport==(metadata.TransportAmount??0m) && document.Pnr==(metadata.PnrAmount??0m);
    }

    private static OwnedSummarySnapshot ReadScopedSummarySnapshot(SqlConnection conn, SqlTransaction tx,
        string nonce, int contract, bool locked, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint, CancellationToken token,
        Action<CostSummaryData, CostSummaryAmounts.Snapshot?,SummaryRawProjection?>? displayReady = null, SqlServerCostTotals.OwnedTotals? retained = null,
        SqlFinancialGraphOriginal.UnchangedSummarySource? retainedFinancial = null,bool ordinaryHint=false,
        (long ObjectId,long CompanyId)? companyMetadataOwner=null)
    {
        using var nativeTotalTiming=StartupTrace.MeasureElapsed("summary_native_snapshot_total");
        var cursor = checkpoint.Cursor;
        var enabledKinds = checkpoint.EnabledKinds;
        var source = retained?.BorrowSummary(conn, nonce, contract, locked, checkpoint);
        SqlSystemSmrTransferOriginal? transfer=null;
        SqlTotalsArticleOriginal? articles=null;
        var headersRead=false;
        void ReadHeaders(string kind)
        {
            using var timing=StartupTrace.MeasureElapsed("summary_native_headers");
            headersRead=true;
            var articlesAdmitted = enabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind);
            if (!locked && enabledKinds.Contains(SqlSystemSmrTransferCommand.FixtureKind))
                try { transfer = SqlSystemSmrTransferOriginal.Read(conn, tx, contract, token,
                    schema32Fixture: true, includeTransportNote: articlesAdmitted); }
                catch (Exception ex) when (ex is SqlWriteDependencyException or FormatException or OverflowException)
                { /* unsafe transfer remains unavailable */ }
            // Both adapters use the same exact contract identity row. Reuse the
            // transfer capture when possible, rather than reading that row twice.
            articles = articlesAdmitted ? transfer?.Identity : null;
            if (articlesAdmitted && articles is null)
                try { articles = SqlTotalsArticleOriginal.ReadDirectOwned(conn, tx, contract, kind, token,
                    includeTransportNote: true); }
                catch (SqlWriteDependencyException) { /* unsupported document remains read-only */ }
            if (articles is not null && articles.ProtocolEpoch != cursor.ProtocolEpoch ||
                transfer is not null && transfer.ProtocolEpoch != cursor.ProtocolEpoch)
                throw new SqlWriteDependencyException("Summary financial originals belong to another protocol epoch.");
        }
        GmcSmeta.Core.Domain.Totals.ClientBasis? borrowedClient=null;
        if(source is not null && (companyMetadataOwner is not null || retained?.Original?.LegalOwner?.CompanyId is >0))
        {
            // A company display loan without its exact native client basis
            // would require a second fold or a client-less early paint. Fall
            // back to the existing full read before publishing anything.
            if(companyMetadataOwner is {} loanCompany && retained?.HeaderBasis is {} header &&
                header.BorrowCompanyOpeningClient(retained,source,nonce,loanCompany) is {} client &&
                source.Data.DocumentTotals is {Kind:"kp"})
            {
                // Capture the same articles/transfer as the regular Summary
                // opening, once, before the optional display is offered.
                ReadHeaders("kp");
                if(header.MatchesCompanyOpeningArticles(articles))borrowedClient=client;
            }
            if(borrowedClient is null)source=null;
        }
        if(source is not null)StartupTrace.Mark("summary_native_opening_borrowed");
        // Negative-only: this verified publication can rule out a plain root, but it
        // never lends raw values, a writer original or a transaction-bound proof.
        var borrowedNegatives = source is null ? null : new SqlServerCostSummary.PlainProbeExclusions();
        var plainProbe = source is null && !cursor.IsPartial && !checkpoint.HistoryLost &&
            enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) ? new SqlServerCostSummary.PlainProbeExclusions() : null;
        var capture = source is null && !locked && enabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind)
            ? new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness>() : null;
        var suppliers = source?.Suppliers ?? capture;
        var rules = source?.Rules;
        var document = source?.Data.DocumentTotals;
        // The normal Summary opening already walks the native client operands.
        // Request the same bounded ClientCapture as Totals; no second SQL scan.
        var clientCapture=source is null && !locked && !cursor.IsPartial && !checkpoint.HistoryLost &&
            enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) && enabledKinds.Contains(SqlTotalsArticleCommand.FixtureKind) &&
            enabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind) ? new GmcSmeta.Core.Domain.Totals.ClientCapture(requireNative:true) : null;
        // Replace the existing native header result set with its canonical
        // Totals metadata+terms equivalent. No second SELECT or client fold.
        var totalsMetadata=source is null && (ordinaryHint || companyMetadataOwner is not null) && !locked && !cursor.IsPartial && !checkpoint.HistoryLost
            ? new SqlServerCostTotals.DisplayMetadataCapture() : null;
        bool canReadOpeningSale=source is null && !locked && !cursor.IsPartial && !checkpoint.HistoryLost && plainProbe is not null;
        bool omitOpeningSale=canReadOpeningSale && ordinaryHint &&
            SqlServerCostSummary.CanOmitOrdinarySaleOpening(retainedFinancial,nonce,contract,checkpoint);
        if(omitOpeningSale)StartupTrace.Mark("summary_ordinary_sale_opening_known_non_sum_skipped");
        var openingSaleRead=canReadOpeningSale ? SqlOrdinarySaleOpening.Begin(tx,contract,nonce,cursor,ordinaryHint && !omitOpeningSale):null;
        if(openingSaleRead is not null)StartupTrace.Mark("summary_ordinary_sale_opening_sql");
        var summary = source?.Data ?? SqlServerCostSummary.Summary(conn, contract, out document, out rules, token,
            transaction: tx, rehearsalSchema: 32, supplierWitnesses: capture,
            includeSupplierAbsences: !cursor.IsPartial && enabledKinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind),
            includeProcurementIdentity: !locked && !cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind),
            openingSummary: true, plainProbe: plainProbe,clientCapture:clientCapture,totalsMetadata:totalsMetadata,
            openingSales:openingSaleRead);
        if (document is null || document.Id != contract || rules is null)
            throw new SqlWriteDependencyException("Документ сводной недоступен.");
        // The display projection is now complete and immutable. Edit witnesses below are
        // read-only consumers of it; they (and COMMIT) still gate the editable grid.
        var borrowedAmounts = source?.SameOpeningAmounts;
        if(borrowedAmounts is not null)StartupTrace.Mark("summary_native_opening_amounts_reused");
        var openingSales=source?.OrdinarySales ?? OrdinarySalePublication<CostSummaryRow>.OpeningPublicationFor(summary,cursor);
        var raw=openingSales is null?null:new SummaryRawProjection(summary,summary,cursor,openingSales);
        displayReady?.Invoke(summary,borrowedAmounts,raw);
        using var scalarTiming=StartupTrace.MeasureElapsed("summary_native_scalars_and_supplier_work");
        // Plan the same supplier groups first so a no-fact group can share
        // the ordinary large opening proof's single SQL round trip.
        var (keys,factKeys)=SqlServerCostSummary.SummarySupplierWorkTargets(summary,suppliers,contract,locked,enabledKinds);
        IReadOnlyList<SqlPurchasePriceOriginal>? openedSupplier=null;
        var supplierTargets=factKeys.Length==0 ? keys : keys.Concat(factKeys).ToArray();
        var supplierRaw=supplierTargets.Length!=0 && suppliers is not null
            ? plainProbe?.ForSupplierWork(conn,tx,contract,supplierTargets,suppliers,keys.Length) : null;
        // Only fields actually editable on this tab. The same Snapshot
        // supplies exact native values, including NULL, and the financial view.
        // Both plain root probes require c.company_id IS NULL. A complete unchanged
        // native company owner disproves them; keep the supplier path independent.
        var companyPlainImpossible = !locked && document.Kind=="kp" && supplierTargets.Length==0 &&
            companyMetadataOwner is {} companyHint && retainedFinancial is {Original:{Identity:var warmPlainOwner,
                Graph:{HasCompleteNativeSnapshot:true,HasOtherContract:false,HasLinkedWarmTerms:false}}} &&
            SqlNoteWriteBaseline.IsIndependentNumericOwner(warmPlainOwner) &&
            companyHint.ObjectId==warmPlainOwner.ObjectId && companyHint.CompanyId==warmPlainOwner.CompanyId &&
            SqlFinancialGraphOriginal.MatchesWarmNativeSummary(retainedFinancial,nonce,contract,checkpoint);
        var stagedNumbers = enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)
            ? ReadScopedSummaryNumbers(conn, tx, nonce, contract,
                summary.Rows.Where(row => !row.Fact && !row.Kids).Select(row => borrowedNegatives is null ? row.Id :
                    SqlServerCostSummary.PlainProbeExclusions.ObserveCandidate(row, borrowedNegatives)),
                locked, cursor.ProtocolEpoch, token, plainProbe ?? borrowedNegatives, document.Kind,
                supplierTargets, supplierRaw, keys.Length, out openedSupplier,nativePlainOwnerIneligible:companyPlainImpossible)
            : null;
        var workProjectionAdmitted=stagedNumbers is not null;
        if(supplierTargets.Length!=0)
        {
            var native=ReadSummarySupplierWorkOpening(conn,tx,keys,factKeys,token,openedSupplier);
            stagedNumbers ??= new();
            SqlServerCostSummary.AppendSupplierWorkNumbers(stagedNumbers,native,contract,cursor.ProtocolEpoch,token);
        }
        ScopedCells? numbers = stagedNumbers is null ? null : new(new Dictionary<long, SqlNoteWriteBaseline>(),
            stagedNumbers, new Dictionary<(long, string), SqlNoteWriteBaseline>());
        scalarTiming?.Dispose();
        if(!headersRead)ReadHeaders(document.Kind);
        using var graphTiming=StartupTrace.MeasureElapsed("summary_native_financial_graph");
        var planCandidates=SummaryPlanCandidates(summary,numbers,locked,document.Kind,cursor,enabledKinds);
        var sharedPlans = !checkpoint.HistoryLost && planCandidates.Length is > 0 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
            planCandidates.All(row => row.ProcurementIdentityKnown && row.NativeProcurementId is null or > 0) &&
            planCandidates.Select(row => row.Id).Distinct().Count() == planCandidates.Length
            ? new SqlMaterialMarkupOriginal.SummarySelection(tx, contract, planCandidates.Select(row => row.Id).ToArray(),
                planCandidates.Where(row => row.NativeProcurementId.HasValue)
                    .ToDictionary(row => row.Id, row => row.NativeProcurementId!.Value), includeQuantity: true,includeWork:true) : null;
        ScopedFinancialBasis? financial=null,numberedPlan=null;
        var warmPlanRead=false;
        if(!locked && retainedFinancial is not null)
            try
            {
                var warmGraph=retainedFinancial.Original;
                var planRequired=document.Kind is "main" or "dop" || warmGraph.Identity.StageOf is not null ||
                    summary.PlanComponents.Count>0 || summary.Rows.Count>SqlPurchasePriceKeyCommand.MaxOwnedPositions || warmGraph.Graph.HasOtherContract;
                if(SqlFinancialGraphOriginal.CanTryWarmNativeSummary(retainedFinancial,nonce,contract,checkpoint,planRequired))
                {
                    if(SqlFinancialGraphOriginal.TryCaptureUnchangedNativeSummary(conn,tx,nonce,contract,checkpoint,
                        retainedFinancial,planRequired,sharedPlans,token) is { } native)
                    {
                        financial=native.Financial is { } general ? new(cursor,general) : null;
                        numberedPlan=native.Plan is { } plan ? new(cursor,plan) : null;
                        warmPlanRead=native.PlanRead;
                    }
                    // A changed/missing native dependency goes straight to
                    // the original cold reader, never a weaker warm fallback.
                }
                else if(document.Kind=="kp" && SqlFinancialGraphOriginal.TryCaptureUnchangedCompanySummary(conn,tx,nonce,contract,checkpoint,retainedFinancial,sharedPlans,token) is { } reused)
                    financial=new(cursor,reused);
                else if(document.Kind=="main" && SqlFinancialGraphOriginal.TryCaptureUnchangedNumberedMainSummaryPlan(
                    conn,tx,nonce,contract,checkpoint,retainedFinancial,token) is { } reusedPlan)
                    numberedPlan=new(cursor,reusedPlan);
                else if(document.Kind is ("main" or "dop") && SqlFinancialGraphOriginal.TryCaptureUnchangedLegalSummary(
                    conn,tx,nonce,contract,checkpoint,retainedFinancial,token) is { } reusedLegal)
                {
                    financial=new(cursor,reusedLegal.Financial);
                    numberedPlan=new(cursor,reusedLegal.Plan);
                }
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException)
            { /* use the same complete current financial reader */ }
        // A freshly proved numbered MAIN is excluded by the general reader;
        // ordinary legal MAIN/DS already holds that reader's exact identity alongside
        // its distinct plan original. Never attach a plan-only role to financial.
        if(numberedPlan is null)
            financial ??= ReadScopedFinancialBasis(conn, tx, nonce, contract, cursor, enabledKinds, token, summaryPlans: sharedPlans);
        // A private menu basis can extend the legal proof without broadening
        // admission for other financial commands or rereading the same graph.
        if (numberedPlan is null && !warmPlanRead && !locked && !cursor.IsPartial && !checkpoint.HistoryLost &&
            enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            (document.Kind is "main" or "dop" || financial?.Original.Identity.StageOf is not null ||
             financial is null || summary.PlanComponents.Count > 0 ||
             summary.Rows.Count > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
             financial.Original.Graph.OwnerId != contract || financial.Original.Graph.HasOtherContract))
        {
            try
            {
                var plan = SqlFinancialGraphCommand.ReadSummaryPlanBasis(conn, tx, nonce, contract, cursor.ProtocolEpoch,
                    financial?.Original, token);
                numberedPlan = new(cursor, plan);
            }
            catch (SqlWriteDependencyException) { /* retain only independent admissions */ }
        }
        if (financial is { } candidate && numberedPlan is { } planBasis)
            financial = candidate with
            {
                LegalMainSummaryPriceProven = SqlFinancialGraphCommand.SupportsSummaryLegalMainPriceClear(candidate.Original),
                LegalAddendumSummaryPlanProven = planBasis.Original.SummaryLink?.BaseAnnex == "" &&
                    SqlFinancialGraphCommand.SupportsSummaryLegalAddendumPlanClear(planBasis.Original)
            };
        graphTiming?.Dispose();
        using var plansTiming=StartupTrace.MeasureElapsed("summary_native_plans_and_series");
        // The markup operands and financial graph were proved in this same
        // Snapshot. The ready literal-root lane uses them without another read.
        var plans = ReadScopedSummaryPlans(conn, tx, planCandidates, financial, sharedPlans, cursor, token);
        // This is a new, complete graph and native operand set; expired
        // *previous* history cannot disable its own fresh ordinary writer.
        financial = WithFinancialRootSeries(financial, plans, token);
        plansTiming?.Dispose();
        using var workTiming=StartupTrace.MeasureElapsed("summary_native_missing_work");
        // The missing-work readers have mutually exclusive native owner
        // predicates. Resolve the same Snapshot's actual owner before choosing
        // one; a NULL-company probe cannot return a current company root.
        // Plan candidates above depend only on purchase-price originals.
        if(financial is {Original.Identity:{CompanyId:not null} nativeOwner} company &&
            ReferenceEquals(company.Cursor,cursor) && nativeOwner.ContractId==contract && nativeOwner.ProtocolEpoch==cursor.ProtocolEpoch)
        {
            if(!locked && !cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
                SqlNoteWriteBaseline.IsIndependentNumericOwner(nativeOwner))
            {
                stagedNumbers??=new();
                AppendCompanySummaryWorkNumbers(conn,tx,nonce,summary,company,stagedNumbers,workProjectionAdmitted,token);
                numbers=new(new Dictionary<long,SqlNoteWriteBaseline>(),stagedNumbers,new Dictionary<(long,string),SqlNoteWriteBaseline>());
            }
        }
        else
            AppendIndependentSummaryWorkNumbers(conn,tx,summary,locked,document.Kind,stagedNumbers,contract,cursor.ProtocolEpoch,token);
        workTiming?.Dispose();
        using var groupTiming=StartupTrace.MeasureElapsed("summary_native_group_prices");
        if(!locked && !cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            financial is {} materialPrices && ReferenceEquals(materialPrices.Cursor,cursor) &&
            materialPrices.Original.Identity is {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,
                AgreementId:null,BaseContractId:null,Form:"" or "kp",AnnexNumber:"",CompanyId:null or >0})
        {
            stagedNumbers??=new();
            AppendSummaryGroupMaterialPrices(conn,tx,nonce,summary,materialPrices,stagedNumbers,workProjectionAdmitted,token);
            numbers=new(new Dictionary<long,SqlNoteWriteBaseline>(),stagedNumbers,new Dictionary<(long,string),SqlNoteWriteBaseline>());
        }
        groupTiming?.Dispose();
        // Native ordinary identity (not only the UI hint) and same completed
        // financial owner are mandatory for the first Totals display loan.
        var displayMetadata=totalsMetadata?.Value is {Locked:false,StageOf:null,FromStages:false,Form:"" or "kp"} metadata &&
            financial is {Original.Identity:{Kind:"kp",CompanyId:null or >0,AgreementId:null,BaseContractId:null,StageOf:null,Locked:false,AnnexNumber:""} identity} &&
            ReferenceEquals(financial.Cursor,cursor) && identity.ContractId==contract && identity.ProtocolEpoch==cursor.ProtocolEpoch &&
            financial.Original.Graph is {HasOtherContract:false,HasLinkedWarmTerms:false} &&
            (identity.CompanyId is null || CompanyOpeningMetadataMatches(companyMetadataOwner,financial,summary,metadata,nonce)) ? metadata:null;
        if(displayMetadata is not null)StartupTrace.Mark("summary_open_totals_metadata_captured");
        return new OwnedSummarySnapshot(summary, numbers, articles, transfer, checkpoint.HistoryLost, suppliers, rules)
        {
            MinimumValidVersion = checkpoint.MinimumValidVersion,
            BorrowedAmounts = borrowedAmounts,
            ClientBasis=clientCapture?.Basis ?? borrowedClient,
            TotalsMetadata=displayMetadata,
            Financial = financial,
            // Same native first-frame proof, not another late graph pair
            // and not the former cursor's cached DTO on a different cut.
            OrdinarySales=openingSales is null?null:(nonce,openingSales),
            NumberedPlan = numberedPlan,
            Plans = plans
        };
    }

    private static void AppendIndependentSummaryWorkNumbers(SqlConnection conn,SqlTransaction tx,CostSummaryData summary,
        bool locked,string documentKind,Dictionary<(long,string),SqlScopedNumericCell>? stagedNumbers,int contract,Guid epoch,CancellationToken token)
    {
        if (!locked && documentKind == "kp" && stagedNumbers is not null)
        {
            var missingWork = summary.Rows.Where(row => !row.Kids && row.ProcurementIdentityKnown && row.NativeProcurementId is > 0 &&
                !stagedNumbers.ContainsKey((row.Id,"work_cost")) && !stagedNumbers.ContainsKey((row.Id,"work_sell")))
                .Select(row => ((long)contract,row.Id)).Distinct().Take(SqlPurchasePriceKeyCommand.MaxOwnedPositions + 1).ToArray();
            if (missingWork.Length <= SqlPurchasePriceKeyCommand.MaxOwnedPositions)
            {
                var nativeBudget = new SqlFeedProjectionBudget();
                var additional = new Dictionary<(long,string),SqlScopedNumericCell>();
                try
                {
                    foreach (var chunk in missingWork.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                    {
                        var native = SqlPlainPositionRead.ReadSummarySupplierWork(conn, tx, chunk, token, nativeBudget,
                            allowIneligible:true, independentWork:true);
                        SqlServerCostSummary.AppendSupplierWorkNumbers(additional,native,contract,epoch,token);
                    }
                    foreach(var (key,cell) in additional) stagedNumbers.Add(key,cell);
                }
                catch (SqlWriteDependencyException) { /* Optional work-only evidence cannot retire the existing Summary snapshot. */ }
            }
        }
    }

    private static void AppendCompanySummaryWorkNumbers(SqlConnection conn,SqlTransaction tx,string nonce,CostSummaryData summary,
        ScopedFinancialBasis company,Dictionary<(long,string),SqlScopedNumericCell> numbers,bool workProjectionAdmitted,CancellationToken token)
    {
        var basis=company.Original;var owner=basis.Identity;
        if(!workProjectionAdmitted && !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,SqlPositionFeedFields.WorkCost|SqlPositionFeedFields.WorkSell,token))return;
        var candidates=summary.Rows.Where(row=>!row.Kids && !numbers.ContainsKey((row.Id,"work_cost")) &&
            !numbers.ContainsKey((row.Id,"work_sell"))).Take(SqlPurchasePriceKeyCommand.MaxOwnedPositions+1).ToArray();
        if(candidates.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions)return;
        if(!workProjectionAdmitted)SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce,token);
        var missing=new List<(long ContractId,long PositionId)>();
        var additional=new Dictionary<(long,string),SqlScopedNumericCell>();
        try
        {
            // Reuse the same Snapshot's existing addressed root proof where
            // it already owns both native planning values and independent shape.
            foreach(var row in candidates)
            {
                token.ThrowIfCancellationRequested();
                if(company.FinancialRoots is {} roots && roots.CanReserve(basis,row.Id,"work_cost") &&
                    roots.CanReserve(basis,row.Id,"work_sell") && roots.Operands.TryGetValue(row.Id,out var operand) &&
                    operand.WorkCost is {} cost && operand.WorkSell is {} sell && row.NativeCostValues is {} raw &&
                    raw.MatchesBefore("work_cost",cost) && raw.MatchesBefore("work_sell",sell))
                {
                    var identity=operand.Plan.Identity.WithNumericOwner(owner);
                    additional.Add((row.Id,"work_cost"),new(identity,SqlPositionNumericField.WorkCost,cost,SqlWriteValue.From(null)));
                    additional.Add((row.Id,"work_sell"),new(identity,SqlPositionNumericField.WorkSell,sell,SqlWriteValue.From(null)));
                }
                else missing.Add((owner.ContractId,row.Id));
            }
            var budget=new SqlFeedProjectionBudget();
            // Procurement/fact do not own these cells; only the independent
            // native owner and link/act/root predicates bound the remaining set.
            // The larger JSON parameter is transport only for the complete
            // uniquely addressed set. Keep the prior <=256 path otherwise.
            int packetSize=missing.Distinct().Count()==missing.Count ? SqlPlainPositionRead.EstimatePaletteLargePacket : SqlNoteWriteBaseline.MaxRefreshPositions;
            foreach(var chunk in missing.Chunk(packetSize))
            {
                var native=SqlPlainPositionRead.ReadCompanyMissingWork(conn,tx,chunk,budget,token,owner);
                SqlServerCostSummary.AppendCompanyMissingWorkNumbers(additional,native,chunk,owner,token);
                StartupTrace.Sample("company_summary_missing_work_pairs_admitted",native.Count/2,chunk.Length);
            }
            foreach(var pair in additional)numbers.Add(pair.Key,pair.Value);
        }
        catch(SqlWriteDependencyException) { /* Optional work evidence must not retire the existing Summary. */ }
    }

    private sealed record GroupPriceSource(long Id,long SystemId,string Name,string Unit,bool HasFact,
        bool ProcurementIdentityKnown,long? NativeProcurementId,Totals.NativeClientValues? NativeSaleValues,NativeCostInputs? NativeCostValues);

    // Keep existing plain/scalar openings unchanged. Extend only missing
    // material price originals in this already-owned Summary Snapshot.
    private static void AppendSummaryGroupMaterialPrices(SqlConnection conn,SqlTransaction tx,string nonce,CostSummaryData summary,
        ScopedFinancialBasis financial,Dictionary<(long,string),SqlScopedNumericCell> numbers,bool projectionAdmitted,CancellationToken token)
        // Summary displays the physical material prices even on rows named
        // as work. Use their exact native bits, not the ordinary raw-cents role.
        => AppendGroupMaterialPrices(conn,tx,nonce,summary.Rows.Where(r=>!r.Kids)
            .Select(r=>new GroupPriceSource(r.Id,r.SystemId,r.Name,r.Unit,r.Fact || r.FactPrice.HasValue,
                r.ProcurementIdentityKnown,r.NativeProcurementId,r.NativeReadValues,r.NativeCostValues)),
            financial,numbers,projectionAdmitted,token);

    private static void AppendGroupMaterialPrices(SqlConnection conn,SqlTransaction tx,string nonce,IEnumerable<GroupPriceSource> rows,
        ScopedFinancialBasis financial,Dictionary<(long,string),SqlScopedNumericCell> numbers,bool projectionAdmitted,CancellationToken token)
    {
        var basis=financial.Original;var owner=basis.Identity;
        var numericOwner=owner.CompanyId.HasValue?owner:null;
        var candidates=rows.Where(row=>row.NativeSaleValues is not null &&
            row.NativeCostValues is not null && (!numbers.ContainsKey((row.Id,"price")) ||
                !row.HasFact && !numbers.ContainsKey((row.Id,"purchase_price"))))
            .Take(SqlPurchasePriceKeyCommand.MaxOwnedPositions+1).ToArray();
        if(candidates.Length>SqlPurchasePriceKeyCommand.MaxOwnedPositions || candidates.Length==0 ||
            candidates.Select(row=>row.Id).Distinct().Count()!=candidates.Length)return;
        if(!projectionAdmitted && !SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn,tx,SqlPositionFeedFields.SalePrice|SqlPositionFeedFields.PurchasePrice,token))return;
        if(!projectionAdmitted)SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce,token);
        var additional=new Dictionary<(long,string),SqlScopedNumericCell>();
        var missing=new List<(long ContractId,long PositionId)>();
        var byId=candidates.ToDictionary(row=>row.Id);
        try
        {
            foreach(var row in candidates)
            {
                token.ThrowIfCancellationRequested();
                // Only the existing strict independent quantity set proves
                // the complete ordinary no-procurement root, not merely
                // equality of the projected cost or the graph's local edge set.
                if(numericOwner is not null && row.NativeProcurementId is null && row.ProcurementIdentityKnown &&
                    VacantCompanyGroupPrices(financial,row.Id) is {} owned)
                {
                    Add(row,owned.Sale);
                    Add(row,owned.Plan);
                }
                else missing.Add((owner.ContractId,row.Id));
            }
            var budget=new SqlFeedProjectionBudget();
            int packetSize=numericOwner is null ? SqlNoteWriteBaseline.MaxRefreshPositions : SqlPlainPositionRead.EstimatePaletteLargePacket;
            foreach(var chunk in missing.Chunk(packetSize))
                foreach(var native in SqlPlainPositionRead.ReadIndependentMaterialPrices(conn,tx,chunk,budget,token,numericOwner))
                    Add(byId[native.PositionId],native);
            foreach(var pair in additional)numbers.Add(pair.Key,pair.Value);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException)
        { /* optional group evidence cannot retire the existing Summary */ }

        void Add(GroupPriceSource row,SqlPurchasePriceOriginal native)
        {
            var field=SqlPositionNumericPolicy.Column(native.Field);
            if(numbers.ContainsKey((row.Id,field)))return;
            if(native.ContractId!=owner.ContractId || native.ProtocolEpoch!=owner.ProtocolEpoch ||
                native.Identity.ObjectId!=owner.ObjectId || native.Identity.SystemId!=row.SystemId ||
                native.Identity.PositionId!=row.Id ||
                (native.Identity.Name.Value as string??"")!=row.Name ||
                (native.Identity.Unit.Value as string??"")!=row.Unit ||
                row.NativeSaleValues is not {} sale || row.NativeCostValues is not {} cost ||
                !sale.MatchesSaleBefore(field,native.Price) || !cost.MatchesBefore(field,native.Price) ||
                native.Field==SqlPositionNumericField.PurchasePrice && (row.HasFact ||
                    !row.ProcurementIdentityKnown || !cost.MatchesBefore("cost_price",SqlWriteValue.From(null))))return;
            additional.Add((row.Id,field),new(native.Identity,native.Field,native.Price,native.FormulaEvidence)
                {GroupMaterialPriceOnly=true});
        }
    }

    private static IReadOnlyList<SqlPurchasePriceOriginal> ReadSummarySupplierWorkOpening(SqlConnection conn,SqlTransaction tx,
        (long ContractId,long PositionId)[] keys,(long ContractId,long PositionId)[] factKeys,CancellationToken token,
        IReadOnlyList<SqlPurchasePriceOriginal>? openedSupplier=null)
    {
        var supplierTargets=factKeys.Length==0?keys:keys.Concat(factKeys).ToArray();
        if(supplierTargets.Length==0)return [];
        IReadOnlyList<SqlPurchasePriceOriginal> native;
        try
        {
            native=openedSupplier ?? SqlPlainPositionRead.ReadSummarySupplierWork(conn, tx,
                supplierTargets, token,
                new SqlFeedProjectionBudget(), allowIneligible: true, allowProcurementFact: factKeys.Length != 0,
                strictOpeningPrefix: keys.Length != 0 && factKeys.Length != 0 ? keys.Length : null);
        }
        catch (SqlWriteDependencyException) when (factKeys.Length != 0)
        {
            // This remains the same Snapshot and the original
            // no-fact read. Never publish partial optional evidence.
            native = keys.Length == 0 ? [] : SqlPlainPositionRead.ReadSummarySupplierWork(
                conn, tx, keys, token, new SqlFeedProjectionBudget(), allowIneligible: true);
        }
        return native;
    }

    private static Dictionary<(long,string),SqlScopedNumericCell>? ReadScopedSummaryNumbers(SqlConnection conn, SqlTransaction tx, string nonce,
        int contract, IEnumerable<long> candidates, bool locked, Guid expectedEpoch, CancellationToken token,
        SqlServerCostSummary.PlainProbeExclusions? plainProbe, string documentKind,
        IReadOnlyList<(long ContractId,long PositionId)> supplierTargets,
        IReadOnlyDictionary<long,SqlServerCostSummary.SupplierWorkInput>? supplierRaw,int noFactCount,
        out IReadOnlyList<SqlPurchasePriceOriginal>? openedSupplier,bool nativePlainOwnerIneligible=false)
    {
        openedSupplier=null;
        var ids = candidates.Distinct().Take(EstimateDragPlan.MaxPositions + 1).ToArray();
        if (ids.Length > EstimateDragPlan.MaxPositions) return null;
        if (contract <= 0 || ids.Any(id => id <= 0))
            throw new ArgumentException("Summary numeric originals require exact position IDs.", nameof(candidates));
        var fields = locked ? SqlPositionFeedProjection.SummaryPrivateCostFields : SqlPositionFeedProjection.SummaryDraftFields;
        if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, token)) return null;

        var budget = new SqlFeedProjectionBudget();
        var numbers = new Dictionary<(long, string), SqlScopedNumericCell>();
        try
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce, token);
            if (ids.Length == 0 || nativePlainOwnerIneligible) return numbers; // no material-plain roots; independent work may still be present
            // Keep the original cap/ID validation, manifest and nonce checks above,
            // even when ALL native candidates were already proved ineligible.
            ids = plainProbe?.Remaining(ids, documentKind) ?? ids;
            void Copy(SqlPositionFeedProjection.Result projection)
            {
                if (projection.Numbers.Any(n => n.ProtocolEpoch != expectedEpoch))
                    throw new SqlWriteDependencyException("Недоступны точные исходные значения Сводной S-01.");
                foreach (var number in SqlScopedNumericCell.FromProjection(projection.Numbers, token))
                    numbers.Add((number.PositionId, SqlPositionNumericPolicy.Column(number.Field)), number);
            }
            if (!SqlPositionFeedProjection.TryReadOpeningNumbers(conn, tx, contract, fields, ids, plainProbe, token, Copy,
                supplierTargets,supplierRaw,expectedEpoch,noFactCount,out openedSupplier))
            {
                numbers.Clear(); // a mismatching large pass is never partially published
                foreach (var chunk in ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
                    Copy(SqlPositionFeedProjection.Read(conn, tx, contract,
                        chunk.Select(id => (id, fields)).ToArray(), token, budget,
                        schema32Fixture: true, ownedRoots: OwnedRootProjection.Summary));
            }
        }
        catch (SqlWriteDependencyException) { return null; } // no partial publication
        return numbers;
    }

    private static CostSummaryRow[] SummaryPlanCandidates(CostSummaryData summary,ScopedCells? numbers,bool locked,string kind,
        SqlWriteFeedCursor cursor,IReadOnlySet<string> enabledKinds)=>!locked && kind=="kp" && !cursor.IsPartial &&
        enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)
            ? summary.Rows.Where(row=>!row.Fact && !row.Kids && numbers?.Numbers.ContainsKey((row.Id,"purchase_price"))!=true)
                .Take(SqlPurchasePriceKeyCommand.MaxOwnedPositions+1).ToArray():[];

    private static decimal? SummaryPlanDisplay(SqlWriteValue price) => SqlMaterialMarkupOriginal.SummaryPlanDisplay(price);

    private static IReadOnlyDictionary<long, SqlMaterialMarkupOriginal>? ReadScopedSummaryPlans(
        SqlConnection conn, SqlTransaction tx, CostSummaryRow[] candidates, ScopedFinancialBasis? financial,
        SqlMaterialMarkupOriginal.SummarySelection? shared, SqlWriteFeedCursor cursor, CancellationToken token)
    {
        if (financial is not { Original.Identity: { } owner } || !ReferenceEquals(financial.Cursor,cursor) ||
            cursor.IsPartial || owner.ProtocolEpoch!=cursor.ProtocolEpoch || !SqlFinancialGraphCommand.MaterialsPlanOwner(owner)) return null;
        if (candidates.Length is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            candidates.Any(row=>row.Id<=0) || candidates.Select(row=>row.Id).Distinct().Count()!=candidates.Length) return null;
        token.ThrowIfCancellationRequested();
        try
        {
            if (shared?.ReadComplete(conn,tx,owner.ContractId,owner.ProtocolEpoch,candidates,token) is { } retained &&
                SqlMaterialMarkupOriginal.BindSummaryPlans(financial.Original,candidates,retained,token) is { } proven)
                return proven;
            // No old operands survive a mismatched selection, including an
            // unchanged display price backed by a different native invoice row.
            var rows=SqlMaterialMarkupOriginal.ReadCurrent(conn, tx, owner.ContractId,
                candidates.Select(row => row.Id).ToArray(), snapshotRead: true,token:token,includeQuantity:true,includeWork:true);
            token.ThrowIfCancellationRequested();
            return SqlMaterialMarkupOriginal.BindSummaryPlans(financial.Original,candidates,rows,token);
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException or OverflowException or FormatException or InvalidDataException)
        { return null; } // the unchanged Summary is still readable
    }

    private static SqlFeedSnapshot.OwnedProjectionCheckpoint CaptureSummaryRecoveryCheckpoint(
        SqlConnection conn, SqlTransaction tx, CancellationToken token, SqlWriteFeedCursor displayed,
        SqlWriteFeedCursor? summaryBasis, SqlWriteFeedCursor? observed)
    {
        // The estimate owner, the Summary's last full display (even after
        // revocation), and its later no-op observation must agree on the
        // generation. The newest proves the forward floor, never retention.
        var newestDisplay = SqlFeedSnapshot.RequireRecoveryBasis(displayed, summaryBasis);
        var newest = SqlFeedSnapshot.RequireRecoveryBasis(newestDisplay, observed);
        var oldestDisplay = SqlFeedSnapshot.OldestDisplayed(displayed,summaryBasis);
        // No cache kinds: recovery always reads the full projection and tests
        // the oldest displayed version against retention in that same Snapshot.
        return SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, token,
            displayed: oldestDisplay, probeCursor: newest);
    }

    private void PublishLoadedSummary(CostSummaryData data, PreparedSummaryProjection prepared, string revision,
        CellWriteBaseline? baseline, SqlWriteFeedCursor? cursor, SqlWriteFeedCursor? owner,
        OwnedSummarySnapshot? owned = null, IReadOnlySet<string>? kinds = null,
        CostTabIdentityPreview[]? identityReadback = null)
    {
        using var bind = StartupTrace.Measure("embedded_summary_bind");
        var salePreview = _summarySalePreviewOwner;
        var visit = _summaryFeedVisit;
        var load = _summaryLoadVersion;
        var view = SummaryView;
        var document = _estimate;
        var nonce = _scopedReadNonce;
        var basis = _summaryFeedBasis;
        var observed = _summaryFeedObserved;
        bool PublicationCurrent() => owner is null ||
            !_detached && _visibleEstimateMode == "summary" &&
            _summaryFeedVisit == visit && _summaryLoadVersion == load &&
            _serverRevision == revision && _scopedReadNonce == nonce &&
            ReferenceEquals(view, SummaryView) &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor) &&
            ReferenceEquals(basis, _summaryFeedBasis) &&
            ReferenceEquals(observed, _summaryFeedObserved) && ReferenceEquals(data, _costSummaryData);

        bool ContinuePublication(bool bindingCurrent = true)
        {
            if (!PublicationCurrent()) return false;
            if (owner is null || (bindingCurrent && !HasGridEdit(SummaryGrid) && _summaryDeferredRows is null)) return true;

            // Do not let CellEditEnding bind rows from an interrupted read.
            // Keep the accepted feed checkpoint for the next authoritative load.
            _summaryDeferredRows = null;
            _summaryPreparedProjection = null;
            _costSummaryData = null;
            ++_summaryViewRestoreGeneration;
            RevokeScopedSummaryRead();
            return false;
        }

        // Do not admit edits during synchronous row/selection notifications.
        _summaryRevision = "";
        _costSummaryData = data;
        _summaryPreparedProjection = prepared;
        _summaryMissingIndex = prepared.Missing;
        _summaryLabels = prepared.Input.Labels;
        _summarySearchIndex = prepared.Input.Index;
        _summaryIndexedData = data;
        try
        {
            if (SummaryExcelButton is not null) SummaryExcelButton.IsEnabled = !LinkedSummaryWorkPending && _summaryExcelCancellation is null;
            if (!ContinuePublication()) return;
            SummaryFillSystemFilter();
            if (!ContinuePublication()) return;
            SummaryRebuild(continuePublication: owner is null ? null : ContinuePublication);
            // WPF can synchronously switch or invalidate the view during binding.
            if (!ContinuePublication()) return;
            PublishSummaryEvidence(revision, baseline, cursor, owner, owned, kinds);
            basis = observed = cursor;
            _summaryRevision = revision;
            if (ContinuePublication()) ClearSummarySalePreview(salePreview);
            if (ContinuePublication()) ClearCostTabIdentityPreview(identityReadback);
            if (owner is not null) UpdateUndoButtons();
            SummaryUpdateTransferButton();
        }
        catch (Exception ex) when (owner is not null)
        {
            if (!PublicationCurrent()) return;
            RevokeScopedSummaryRead();
            SetStatus("Сводная: ошибка публикации данных — " + ex.Message, true);
            throw;
        }
    }

    private void PublishSummaryEvidence(string revision, CellWriteBaseline? baseline,
        SqlWriteFeedCursor? cursor, SqlWriteFeedCursor? owner, OwnedSummarySnapshot? owned,
        IReadOnlySet<string>? kinds)
    {
        if (owned?.HistoryLost == true) ClearScopedEstimateHistory();
        _summaryCellBaseline = baseline;
        _summaryCellBaselineRevision = owner is null ? revision : "";
        _scopedSummaryCursor = cursor;
        _scopedSummaryOwner = owner;
        _scopedSummaryTotalsRules = owned?.Rules;
        _summaryClientHeader=owned is {HistoryLost:false,ClientBasis:{} exact} && cursor is not null && _scopedReadNonce is {} nonce &&
            ReferenceEquals(owned.Data,_costSummaryData) && ReferenceEquals(exact.Document,owned.Data.DocumentTotals)
            ? (owned.Data,cursor,nonce,exact) : null;
        _summaryTotalsDisplay=owned is {HistoryLost:false,TotalsMetadata:{} metadata} && cursor is {IsPartial:false} &&
            _scopedReadNonce is {} displayNonce && ReferenceEquals(owned.Data,_costSummaryData)
            ? new(owned.Data,cursor,displayNonce,metadata):null;
        _scopedSummaryNumbers = owned?.Numbers;
        _scopedSummaryFinancial = owned?.Financial;
        _summaryOrdinarySales = owned is not null && ReferenceEquals(owned.Data,_costSummaryData) && owned.OrdinarySales is {} raw && raw.Nonce==_scopedReadNonce ? raw : null;
        _scopedSummaryNumberedPlan = owned?.NumberedPlan;
        _scopedSummaryPlans = owned?.Plans;
        _scopedSummarySuppliers = owned?.Suppliers;
        _scopedSummaryArticles = owned?.Articles;
        _scopedSummaryTransfer = owned?.Transfer;
        _scopedSummaryDeferredTransfer = owned?.DeferredTransfer;
        _summaryFeedBasis = _summaryFeedObserved = cursor;
        _summaryFeedKinds = kinds;
        if(owned is not null && cursor is not null)RequestExpiredParentReadback(owner,cursor,owned.MinimumValidVersion);
    }

    private bool IsVisibleSummaryPriceHistory(SqlWritePreparedCommand command) =>
        _visibleEstimateMode == "summary" &&
        (command.Adapter is SqlFinancialGraphCommand { MaterialsPlannedPurchasePositionId: not null } or
            SqlFinancialGraphCommand { IsSummaryPlanClear: true } or
            SqlFinancialGraphCommand { IsSummaryWorkClear: true } or
            SqlFinancialGraphCommand { IsSummaryMainSaleClear: true } or SqlFinancialGraphCommand { IsLinkedSystemWorkGroup:true } ||
         command.Adapter is SqlPurchasePriceKeyCommand
            { Field: SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.SalePrice or
                SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell } number &&
         (number.RequiresOwnedSummarySaleJournalProof || number.IsIndependentSummaryWork && number.HasMarkupCostDependency ||
          command.Intent.AtomicGroupId is null && !number.PositionIds.Skip(1).Any()));

    // The parent read confirms SQL, but does not publish the visibly retained
    // Summary rows. Do not query or replay to recover: both readers already exist.
    // This predicate also runs before FIFO admission, while our write is pending.
    private bool SummaryPriceHistoryPublished =>
        SummaryDisplayCurrent && IsLoaded && IsVisible && IsEnabled && SummaryPanel.IsVisible &&
        _visibleEstimateMode == "summary" && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending &&
        _summaryDeferredRows is null && _costSummaryData is not null &&
        (_scopedSummaryNumbers is not null || _scopedSummaryPlans is { Count: > 0 } ||
            _scopedSummaryFinancial is not null || _scopedSummaryNumberedPlan is not null) &&
        _scopedSummaryCursor is { } cursor && ReferenceEquals(cursor, _summaryFeedBasis) &&
        _summaryFeedObserved?.IsCompletedContinuationOf(cursor) == true &&
        _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) == true;

    private Func<bool> CaptureSummaryPriceHistoryOwner(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous)
    {
        var steps = undo ? _scopedUndo : _scopedRedo;
        var visit = _summaryFeedVisit;
        var displayed = _scopedSummaryCursor;
        var observed = _summaryFeedObserved;
        var owner = _scopedCursor;
        var data = _costSummaryData;
        var load = _summaryLoadVersion;
        var plans = _scopedSummaryPlans;
        var financial = _scopedSummaryFinancial;
        var numbered = _scopedSummaryNumberedPlan;
        bool PlanCurrent()
        {
            if(previous.Command.Adapter is SqlFinancialGraphCommand {IsLinkedSystemWorkGroup:true} systemWork)
                return ReferenceEquals(financial,_scopedSummaryFinancial)&&FinancialBasisCurrent(financial,displayed)&&
                    data is not null&&financial is not null&&systemWork.MatchesReadback(financial.Original)&&systemWork.MatchesLinkedSystemWorkSummary(data);
            if (previous.Command.Adapter is SqlFinancialGraphCommand { RequiresSummaryClearFactProof: true } group)
            {
                if (group.IsSummaryPlanClear && (group.Original.IsNumberedMain || group.Original.SummaryLink is not null))
                    return numbered is not null && ReferenceEquals(numbered, _scopedSummaryNumberedPlan) &&
                        FinancialBasisCurrent(numbered, displayed) && numbered.Original.Identity == group.Original.Identity &&
                        numbered.Original.SummaryLink == group.Original.SummaryLink &&
                        data is not null && group.MatchesSummaryPlanClearProjection(data);
                return ReferenceEquals(financial, _scopedSummaryFinancial) && FinancialBasisCurrent(financial, displayed) &&
                    (group.Original.Identity.Kind != "main" ||
                     financial is { LegalMainSummaryPriceProven: true } && financial.Original.Identity == group.Original.Identity) &&
                    (!group.IsSummaryAddendumPlanClear ||
                     financial is { LegalAddendumSummaryPlanProven: true } && financial.Original.Identity == group.Original.Identity) &&
                    data is not null && group.MatchesSummaryPlanClearProjection(data);
            }
            if (previous.Command.Adapter is SqlFinancialGraphCommand clear && (clear.IsSummaryMainSaleClear || clear.IsSummaryWorkClear))
                return ReferenceEquals(financial, _scopedSummaryFinancial) && FinancialBasisCurrent(financial, displayed) &&
                    (clear.Original.Identity.Kind != "main" ||
                     financial is { LegalMainSummaryPriceProven: true } && financial.Original.Identity == clear.Original.Identity);
            return previous.Command.Adapter is not SqlFinancialGraphCommand
                    { MaterialsPlannedPurchasePositionId: long position } plan ||
                ReferenceEquals(plans, _scopedSummaryPlans) && ReferenceEquals(financial, _scopedSummaryFinancial) &&
                FinancialBasisCurrent(financial, displayed) &&
                plans?.TryGetValue(position, out var operand) == true && plan.MatchesMaterialsPlannedPurchaseFact(operand);
        }
        // A new selection is not a new undo target. The step, publication and
        // visit must still be the ones the user saw before status callbacks.
        return () => SummaryPriceHistoryPublished && visit == _summaryFeedVisit && load == _summaryLoadVersion &&
            ReferenceEquals(displayed, _scopedSummaryCursor) && ReferenceEquals(observed, _summaryFeedObserved) &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(data, _costSummaryData) &&
            steps.Count != 0 && ReferenceEquals(steps[^1].Command, previous.Command) &&
            ReferenceEquals(steps[^1].Result, previous.Result) && !HasActiveEstimateEdit() && !HasNestedCacheActivity && PlanCurrent() &&
            // The refreshed Summary must still contain our exact receipt targets.
            // The writer rechecks the original full group, never the active filter.
            (previous.Command.Adapter is not SqlPurchasePriceKeyCommand number ||
             !(number.RequiresOwnedSummarySaleJournalProof || number.IsIndependentSummaryWork && number.HasMarkupCostDependency) ||
             previous.Result.Receipt is { } receipt && _scopedSummaryNumbers is { } numbers &&
             number.MatchesOwnedReadback(receipt, numbers.Numbers));
    }

    private void RevokeScopedSummaryRead()
    {
        _summaryRevision = "";
        _summaryOrdinarySales = null;
        _scopedSummaryCursor = _scopedSummaryOwner = null;
        _scopedSummaryTotalsRules = null;
        _summaryClientHeader=null;
        _summaryTotalsDisplay=null;
        _scopedSummaryNumbers = null;
        _scopedSummaryNumberedPlan = null;
        _scopedSummaryPlans = null;
        _scopedSummarySuppliers = null;
        _scopedSummaryArticles = null;
        _scopedSummaryTransfer = null;
        _scopedSummaryDeferredTransfer = null;
        // The last observed journal identity is retained for the next full read.
        SummaryUpdateTransferButton();
        UpdateUndoButtons();
    }

    private bool CanPollScopedSummary(bool foreground = false) =>
        _estimate is { } estimate && !_scopedWritePending && ScopedEstimateReady(estimate) && SummaryGrid is not null &&
        SummaryPanel.IsVisible && _visibleEstimateMode == "summary" &&
        Window.GetWindow(this) is { IsActive: true } && !_reloadAfterAttach &&
        !_reloadTimer.IsEnabled && CanReadSettledEstimate && ScopedPeerRecoveryReadReady() && _summarySearchDebounce?.IsEnabled != true &&
        _summaryExcelCancellation is null && !_summarySearchProjection.IsPending && !_summaryProjection.IsPending &&
        !_summarySupplierReadPending && !_summaryCellWorkerActive && _summaryDeferredRows is null && !HasGridEdit(SummaryGrid) &&
        !System.Windows.Interop.ComponentDispatcher.IsThreadModal && (foreground || Mouse.LeftButton == MouseButtonState.Released) &&
        (foreground || !(Keyboard.FocusedElement is TextBox input && IsInside(input, this)));

    private async Task PollScopedSummaryAsync(bool foreground = false)
    {
        if (!CanPollScopedSummary(foreground) || _scopedCursor is not { IsPartial: false } owner ||
            _scopedReadNonce is not { } nonce || _estimate is not { } document) return;
        var displayed = _scopedSummaryCursor;
        var basis = _summaryFeedBasis;
        var previous = _costSummaryData;
        var previousRaw=_summaryOrdinarySales;
        var canProbe = SummarySnapshotReady && previous is not null && ReferenceEquals(basis, displayed);
        using var cancellation = new CancellationTokenSource();
        BeginScopedEstimatePoll(SummaryPanel, cancellation);
        var token = cancellation.Token;
        var connection = _sqlConnectionString;
        var version = _summaryLoadVersion;
        var contract = _contractId;
        var locked = document.Locked;
        var ordinaryHint=SqlOrdinarySaleOpening.MayProbe(_doc,contract,document.MoneyFromStages);
        var companyMetadataOwner=SummaryCompanyMetadataHint(_doc,contract,document.MoneyFromStages);
        var visit = _summaryFeedVisit;
        var revision = _serverRevision;
        var initialRevision = _summaryRevision;
        var viewAtStart = (_summaryMode, _summarySort, _summaryTransportFilterVersion, _summaryViewRestoreGeneration);
        var published = canProbe && ReferenceEquals(_summaryIndexedData, previous) &&
            ReferenceEquals(_summaryPublishedAmounts?.Data, previous);
        var retained = _summaryFeedObserved;
        bool OwnerCurrent() => !token.IsCancellationRequested && CanPollScopedSummary(foreground) &&
            _contractId == contract && _sqlConnectionString == connection && _scopedReadNonce == nonce &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor);
        bool OriginalCurrent() => OwnerCurrent() && _summaryLoadVersion == version &&
            _summaryFeedVisit == visit && _serverRevision == revision && _summaryRevision == initialRevision &&
            ReferenceEquals(basis, _summaryFeedBasis) && ReferenceEquals(displayed, _scopedSummaryCursor) && ReferenceEquals(previous, _costSummaryData) &&
            ReferenceEquals(retained, _summaryFeedObserved) && ReferenceEquals(previousRaw?.Publication,_summaryOrdinarySales?.Publication);
        try
        {
            var observed = retained ?? displayed ?? owner;
            var kinds = _summaryFeedKinds;
            var identityReadback = CaptureCostTabIdentityReadback(materials: false);
            var result = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                // A failed read has no reusable display. Keep its old history floor
                // for the same full recovery as F5, without starting another reader.
                var checkpoint = canProbe
                    ? SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                        probeCursor: observed, probeKinds: kinds, retainedDisplayed: SqlFeedSnapshot.OldestDisplayed(owner,displayed))
                    : CaptureSummaryRecoveryCheckpoint(conn, tx, ct, owner, basis, retained);
                var snapshot = !checkpoint.Unchanged && checkpoint.Cursor.IsCompletedContinuationOf(owner) &&
                    checkpoint.Cursor.IsCompletedContinuationOf(observed)
                    ? ReadScopedSummarySnapshot(conn, tx, nonce, contract, locked, checkpoint, ct,ordinaryHint:ordinaryHint,companyMetadataOwner:companyMetadataOwner) : null;
                return (Checkpoint: checkpoint, Snapshot: snapshot);
            }, token);
            if (!OriginalCurrent()) return;
            if (!result.Checkpoint.Cursor.IsCompletedContinuationOf(owner) ||
                !result.Checkpoint.Cursor.IsCompletedContinuationOf(observed))
            {
                RevokeScopedSummaryRead();
                SetStatus("Изменилось поколение S-01. Повторно откройте документ для обновления сводной.", true);
                return;
            }
            if (result.Snapshot is { } snapshot)
            {
                // An unchanged journal needs only its checkpoint, not copies of view sets.
                // As in Materials, capture current view options only after the SQL read still owns the view.
                if (viewAtStart != (_summaryMode, _summarySort, _summaryTransportFilterVersion, _summaryViewRestoreGeneration)) return;
                var options = CaptureSummaryProjectionOptions();
                var cache = CaptureSummaryPreparationCache();
                var data = snapshot.Data;
                var raw=snapshot.OrdinarySales is {} sales
                    ? new SummaryRawProjection(data,data,result.Checkpoint.Cursor,sales.Publication):null;
                var prepared = await Task.Run(() =>
                    // Equal decimal DTOs do not prove the same displayed raw
                    // row or owner/cursor. A new complete native frame wins.
                    published && previous is not null && previousRaw is null && raw is null &&
                    SqlServerCostSummary.TryReuseEqualReadback(previous, data, token) is not null
                        ? null : PrepareSummaryProjection(data, options, token, cache,rawSales:raw), token);
                if (!OriginalCurrent() || !SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)) return;
                if (prepared is null)
                {
                    // The entire display, origin and totals match. Retain the
                    // settled grid but publish the actual new feed evidence.
                    PublishSummaryEvidence(revision, null, result.Checkpoint.Cursor, owner, snapshot, result.Checkpoint.EnabledKinds);
                    _summaryRevision = revision;
                    ClearCostTabIdentityPreview(identityReadback);
                    UpdateUndoButtons();
                    SummaryUpdateTransferButton();
                }
                else PublishLoadedSummary(data, prepared, revision, null, result.Checkpoint.Cursor, owner, snapshot,
                    result.Checkpoint.EnabledKinds, identityReadback);
                // The snapshot path either published its own complete evidence
                // or was superseded while binding. Never overwrite either here.
                return;
            }
            if (!result.Checkpoint.Unchanged) return;
            _summaryFeedBasis = _scopedSummaryCursor;
            _summaryFeedObserved = result.Checkpoint.Cursor;
            _summaryFeedKinds = result.Checkpoint.EnabledKinds;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!OriginalCurrent()) return;
            RevokeScopedSummaryRead();
            SetStatus("Сводная: не удалось проверить изменения. Обновите документ — " + ex.Message, true);
        }
        finally
        {
            EndScopedEstimatePoll(cancellation);
        }
    }
}

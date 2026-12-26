using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The workbook supplies suggestions, never a writer, a member list or a baseline.
// These originals all come from the displayed owned Snapshot. The writer compares
// the same originals again in its own transaction before it changes anything.
internal static partial class SqlSummaryPriceExchange
{
    // One finite native root envelope, independent of the smaller feed batch.
    // Each workbook column may change every original; the actual graph,
    // forward/inverse intent, scope and ZIP byte budgets still gate the whole write.
    internal const int MaxRows = EstimateDragPlan.MaxPositions;
    internal sealed record Row(long Id, long System, string Section, string Name, string Unit, decimal? Price)
    {
        // Only plan workbooks carry this native Snapshot identity; never read it from Excel.
        internal long? ProcurementId { get; init; }
        // Populated by a fact-protected workbook from the same supplier Snapshot.
        internal SqlServerCostSummary.SummarySupplierWitness? SupplierProof { get; init; }
        // A separate readonly invoice column; this is never the editable plan.
        internal decimal? DisplayedFact { get; init; }
        // Exact token of an existing local plan formula, only on legal plan books.
        internal string? PlanFormulaToken { get; init; }
        internal SqlFinancialGraphCommand.SummaryPlanClearTarget PlanProof =>
            new(new(Id,System,Name,Unit),ProcurementId) { SupplierProof=this.SupplierProof };
    }
    internal sealed record Source(long Contract, long Object, string Form, string Owner, string Graph, Row[] Rows)
    {
        internal SqlTotalsArticleOriginal? Transport { get; init; }
        internal TransportStageBasis? TransportGroup { get; init; }
        internal SqlFinancialGraphOriginal? PlanBasis { get; init; }
        internal SqlFinancialGraphOriginal? CompanySaleBasis { get; init; }
        internal SqlFinancialGraphCommand.LinkedSaleBasis? LinkedSale {get;init;}
        internal bool LinkedLeafPlan {get;init;}
        internal bool IsPlan => PlanBasis is not null;
        internal int ChangeLimit => Rows.Length;
        // Mixed books already use their own exact all-row native guard. A
        // large single-plan book also pins every original. Preserve the old
        // small plan-v1 scope; this is a proof switch, not an edit limit.
        internal bool ProtectWholePlan => IsPlan && (PlanBasis!.Identity.Kind is "main" or "dop" ||
            Rows.Length>SqlNoteWriteBaseline.MaxRefreshPositions && !Owner.StartsWith("mixed-plan:",StringComparison.Ordinal));
    }
    internal sealed record MixedSource(Source Sale,Source Plan)
    {
        internal Source? Transport {get;init;}
        internal SqlTotalsArticleCommand.StageTransportPostimage? TransportBefore {get;init;}
        internal int ChangeLimit => Sale.ChangeLimit+Plan.ChangeLimit+(Transport?.ChangeLimit??0);
    }

    // A mixed book is the intersection of the two exact native sources.
    // Company roots already have an independent range proof in this graph;
    // standalone roots retain the plain-root numeric Snapshot proof, or
    // the same published graph and exact existing no-fact supplier row.
    internal static MixedSource? CaptureMixed(Source? sale,Source? plan,
        IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? numbers,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? suppliers=null)
    {
        if (sale is null || plan?.PlanBasis is not { } basis || sale.IsPlan ||
            sale.Transport is not null || plan.Transport is not null ||
            sale.Contract!=plan.Contract || sale.Object!=plan.Object || sale.Form!=plan.Form ||
            sale.Graph!=plan.Graph || !MixedOwner(basis,sale)) return null;
        var company=basis.Identity.CompanyId is >0;
        var sell=sale.Rows.ToDictionary(r=>r.Id);
        var candidates=plan.Rows.Where(p=>sell.TryGetValue(p.Id,out var s) && SameMixedRow(s,p)).ToArray();
        var pairs=candidates.Select(p=>p.ProcurementId.HasValue ?
                p with {SupplierProof=suppliers?.GetValueOrDefault(p.Id)} : p)
            .Where(p=>MixedPlanFactMatches(basis,p) &&
                (p.SupplierProof is not null || (company ? basis.IndependentCompanyQuantities!.Contains(p.Id) :
                    numbers is not null && numbers.TryGetValue((p.Id,"price"),out var price) &&
                    numbers.TryGetValue((p.Id,"purchase_price"),out var purchase) &&
                    PlainCell(price,sell[p.Id],SqlPositionNumericField.SalePrice) &&
                    PlainCell(purchase,p,SqlPositionNumericField.PurchasePrice) &&
                    SqlPlainPositionRead.SameIdentity(price.Identity,purchase.Identity)))).ToArray();
        if (pairs.Length==0 || candidates.Length>SqlFeedSnapshot.MaxLargeRows && pairs.Length!=candidates.Length ||
            company && !SqlFinancialGraphCommand.SupportsMixedCompanyRows(basis,pairs))
            return null;
        var stamp=SqlActSignatureCommand.Digest(new {Sale=sale.Owner,Plan=plan.Owner,Ids=pairs.Select(r=>r.Id).ToArray()});
        stamp=PlanProcurementStamp(stamp,pairs);
        return new(sale with {Owner="mixed-sale:"+stamp,Rows=pairs.Select(r=>sell[r.Id]).ToArray()},
            plan with {Owner="mixed-plan:"+stamp,Rows=pairs});

        bool PlainCell(SqlScopedNumericCell cell,Row row,SqlPositionNumericField field) =>
            cell.Field==field && cell.Identity is { Schema32Fixture:true, EstimateScalarOnly:false, ParentId:null,
                ComponentNumeric:false, StageSourceId:null } && cell.Identity.ProtocolEpoch==basis.Identity.ProtocolEpoch &&
            cell.ContractId==basis.Identity.ContractId && cell.PositionId==row.Id &&
            cell.Identity.ObjectId==basis.Identity.ObjectId && cell.Identity.SystemId==row.System &&
            cell.Identity.Name.MatchesNative(row.Name) && cell.Identity.Unit.MatchesNative(row.Unit) &&
            cell.Identity.Form.MatchesNative(basis.Identity.Form) && cell.FormulaEvidence.Value is null &&
            cell.Value.MatchesNative(row.Price is decimal p ? (object)(double)p : null);
    }

    // Combining the two existing legal books is allowed only when their
    // COMPLETE physical sources are identical. Inherited copies and families
    // not covered by the old legal-plan whole-system proof are not intersected
    // away. The exact linked legal witness remains attached to the sale sheet.
    internal static MixedSource? CaptureLegalMixed(Source? sale,Source? plan)
    {
        if (sale is null || plan is null || sale.LinkedSale?.DirectTransportMasked==true || !LegalMixedSources(sale,plan)) return null;
        var stamp=SqlActSignatureCommand.Digest(new {Sale=sale.Owner,Plan=plan.Owner,Ids=sale.Rows.Select(r=>r.Id).ToArray()});
        return new(sale with {Owner="mixed-sale:"+stamp},plan with {Owner="mixed-plan:"+stamp});
    }

    internal static bool LegalMixedSources(Source sale,Source plan)
    {
        if (sale.LinkedSale is not {} linked || plan.PlanBasis is not {} basis || sale.IsPlan ||
            sale.Transport is not null || plan.Transport is not null || sale.CompanySaleBasis is not null ||
            plan.CompanySaleBasis is not null || plan.LinkedSale is not null || plan.LinkedLeafPlan ||
            !ReferenceEquals(linked.Original,basis) || linked.CompanyFamily is not null ||
            linked.LegalOwner!=basis.Identity || linked.Legal is not {Storage:not null} legal ||
            legal.LegalAgreementId!=basis.Identity.AgreementId || !OnlyLegalPlanWorkbookOwner(basis) ||
            sale.Contract!=basis.Identity.ContractId || sale.Object!=basis.Identity.ObjectId || sale.Form!=basis.Identity.Form ||
            plan.Contract!=sale.Contract || plan.Object!=sale.Object || plan.Form!=sale.Form || sale.Graph!=plan.Graph ||
            sale.Rows.Length is <1 or >MaxRows || sale.Rows.Length!=plan.Rows.Length ||
            !sale.Rows.Zip(plan.Rows).All(pair=>SameMixedRow(pair.First,pair.Second))) return false;
        return MatchesLinkedSaleRows(sale,basis,new Dictionary<long,string>(),allowEmptyInputs:true) &&
            SqlFinancialGraphCommand.MatchesLinkedSummaryPlanSystems(basis,plan.Rows.Select(r=>r.PlanProof).ToArray());
    }

    internal static string LegalFactPlanPrefix(string kind) => kind+"-fact-plan:";

    private static string PlanProcurementStamp(string stamp,IReadOnlyList<Row> rows)
    {
        if (rows.Any(p=>p.SupplierProof is not null))
            stamp=SqlActSignatureCommand.Digest(new {Previous=stamp,Procurements=rows.Where(p=>p.SupplierProof is not null)
                .Select(p=>new {p.Id,p.SupplierProof}).ToArray()});
        if (rows.Any(p=>p.DisplayedFact.HasValue))
            stamp=SqlActSignatureCommand.Digest(new {Previous=stamp,Facts=rows.Where(p=>p.DisplayedFact.HasValue)
                .Select(p=>new {p.Id,Bits=BitConverter.DoubleToInt64Bits(p.SupplierProof!.NativeInvoiceFact!.Value)}).ToArray()});
        return stamp;
    }

    internal static bool MixedOwner(SqlFinancialGraphOriginal basis,Source sale) =>
        OnlyOrdinaryOwner(basis) ? sale.CompanySaleBasis is null :
        OnlyIndependentCompanyOwner(basis) && ReferenceEquals(basis,sale.CompanySaleBasis);

    internal static bool SameMixedRow(Row sale,Row plan) =>
        sale.Id==plan.Id && sale.System==plan.System && sale.Name==plan.Name && sale.Unit==plan.Unit &&
        sale.Section==plan.Section && sale.ProcurementId is null && sale.SupplierProof is null && sale.DisplayedFact is null;

    internal static bool MixedPlanFactMatches(SqlFinancialGraphOriginal basis,Row plan) =>
        plan.ProcurementId is null ? plan.SupplierProof is null && plan.DisplayedFact is null :
        plan.SupplierProof is
            { ProcurementId:>0, SupplierId:not <=0 } supplier &&
        MatchesMixedFactPrice(supplier.NativeInvoiceFact,plan.DisplayedFact) &&
        supplier.ProcurementId==plan.ProcurementId && supplier.SystemId==plan.System &&
        supplier.ObjectId==basis.Identity.ObjectId && supplier.PositionName==plan.Name && supplier.Unit==plan.Unit &&
        supplier.Form==basis.Identity.Form && supplier.Source is not null &&
        (supplier.SupplierId is null)==(supplier.SupplierName is null);

    internal static bool MatchesMixedFactPrice(double? fact,decimal? displayed) =>
        fact is null ? displayed is null : double.IsFinite(fact.Value) && fact.Value>=0 &&
            fact.Value<=(double)NumberText.MaxNumber && displayed==Money.FromDouble(fact.Value);

    // Existing copy/order proof admits only local arithmetic with a native
    // value recomputed exactly by the editor's own grammar. Never repair a
    // stale formula or silently discard unknown/foreign references.
    internal static bool MatchesLocalPlanFormula(SqlFinancialGraphOriginal original,long position)
    {
        object? Native(string field)=>original.Graph.Cells.GetValueOrDefault(new(SqlWriteEntity.Position,position,field))?.Value;
        double? Numeric(string field)=>Native(field) is double value?value:null;
        return Native("formulas") is string raw && SqlSystemCopyCommand.CopyFormulaValuesMatch(raw,true,
            Numeric("qty"),Numeric("price"),Numeric("purchase_price"),Numeric("work_price"));
    }

    internal static string PriceText(decimal n) => n.ToString("0.######", CultureInfo.InvariantCulture);

    internal static Source? Capture(SqlFinancialGraphOriginal original, CostSummaryData data,
        SqlWriteFeedCursor cursor, string server, string database) => CapturePrices(original,data,cursor,server,database).Sale;

    // The full native graph covers the owner AND every contract with stage_of=owner.
    // No negative from a displayed/filtered position list can stand in for that membership.
    internal static bool OnlyOrdinaryOwner(SqlFinancialGraphOriginal original) =>
        original.Identity.CompanyId is null && OnlyIndependentKp(original);

    internal static bool OnlyIndependentCompanyOwner(SqlFinancialGraphOriginal original) =>
        original.Identity is { CompanyId:>0, AnnexNumber:"" } && OnlyIndependentKp(original) &&
        original.SummaryLink is null && original.IndependentCompanyQuantities is not null &&
        !original.Graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine);

    // Existing legal plan-clear routes share the exact owner and complete
    // system graph. DS pins its unnumbered MAIN base; legal MAIN has no
    // base document. Physical stages and acts do not enter either workbook.
    internal static bool OnlyLegalPlanWorkbookOwner(SqlFinancialGraphOriginal original)
    {
        var owner=original.Identity;
        if (original.SummaryLink is not { } link || original.Graph.HasOtherContract ||
            link.ParentNumber!=owner.Number || link.ParentAnnex!=owner.AnnexNumber ||
            original.Graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine)) return false;
        var addendum=SqlFinancialGraphCommand.SupportsSummaryLegalAddendumPlanClear(original) && link.BaseAnnex=="";
        var main=SqlFinancialGraphCommand.SupportsSummaryMainPlanWorkbook(original) &&
            link.BaseAnnex is null && owner.BaseNumber is null;
        if (!addendum && !main) return false;
        bool Header(string field,object? value)=>original.Graph.Cells.TryGetValue(
            new(SqlWriteEntity.Contract,owner.ContractId,field),out var cell) && cell.MatchesNative(value);
        return Header("object_id",owner.ObjectId) && Header("kind",owner.Kind) && Header("form",owner.Form) &&
            Header("locked",false) && Header("stage_of",null) && Header("stage_rest",false);
    }

    private static bool OnlyIndependentKp(SqlFinancialGraphOriginal original)
    {
        var owner=original.Identity;
        bool Header(string field,object value) => original.Graph.Cells.TryGetValue(
            new(SqlWriteEntity.Contract,owner.ContractId,field),out var cell) && cell.MatchesNative(value);
        return owner is { Kind:"kp", Locked:false, StageOf:null, BaseContractId:null,
                AgreementId:null, Schema32Fixture:true, Form:"" or "kp", ContractId:>0, ObjectId:>0 } &&
            original.Graph.OwnerId==owner.ContractId && !original.Graph.HasOtherContract &&
            Header("object_id",owner.ObjectId) && Header("form",owner.Form) && Header("locked",false);
    }

    internal static (Source? Sale, Source? Plan, MixedSource? Mixed) CapturePriceOffers(
        SqlFinancialGraphOriginal original,CostSummaryData data,SqlWriteFeedCursor cursor,string server,string database,
        IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? numbers,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? suppliers=null)
    {
        var (sale,plan,mixedSale,mixedPlan)=CapturePricesCore(original,data,cursor,server,database,includeMixed:true,suppliers:suppliers);
        // KP actual-backed plan originals (and company purchased sale/plan originals)
        // stay private to the reviewed mixed exchange. The legal complete-system
        // plan workbook is separate from the inline effective-cost editor.
        return (sale,original.Identity.CompanyId is null || original.Identity.Kind is "dop" or "main" ? plan : null,CaptureMixed(mixedSale,mixedPlan,numbers,suppliers));
    }

    internal static (Source? Sale, Source? Plan) CapturePrices(SqlFinancialGraphOriginal original, CostSummaryData data,
        SqlWriteFeedCursor cursor, string server, string database)
    {
        var (sale,plan,_,_)=CapturePricesCore(original,data,cursor,server,database,includeMixed:false);
        return (sale,plan);
    }

    private static (Source? Sale, Source? Plan, Source? MixedSale, Source? MixedPlan) CapturePricesCore(SqlFinancialGraphOriginal original,CostSummaryData data,
        SqlWriteFeedCursor cursor,string server,string database,bool includeMixed,
        IReadOnlyDictionary<long,SqlServerCostSummary.SummarySupplierWitness>? suppliers=null)
    {
        var owner=original.Identity;
        var ordinary=OnlyOrdinaryOwner(original);
        var company=OnlyIndependentCompanyOwner(original);
        var legalPlan=OnlyLegalPlanWorkbookOwner(original);
        if ((!ordinary && !company && !legalPlan) || cursor.IsPartial || cursor.ProtocolEpoch != owner.ProtocolEpoch ||
            data.Rows.Count is 0 or > MaxRows || server.Length == 0 || database.Length == 0) return default;
        var cells = original.Graph.Cells;
        if (cells.Keys.Any(k => k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine)) return default;
        bool Is(SqlWriteEntity entity, long id, string field, object? value) =>
            cells.TryGetValue(new(entity, id, field), out var x) && x.MatchesNative(value);
        var parents = cells.Where(p => p.Key.Entity == SqlWriteEntity.Position && p.Key.Field == "parent_id" &&
            p.Value.Value is long).Select(p => (long)p.Value.Value!).ToHashSet();
        var linked = cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"} && p.Value.Value is long)
            .Select(p=>(long)p.Value.Value!).ToHashSet();
        var rows = new List<Row>(); var plans = new List<Row>(); var purchasedSales = new List<Row>(); var factPlans = new List<Row>();
        var sameOrigin = data.Origin is { } published && published.ContractId==owner.ContractId &&
            string.Equals(published.Server,server,StringComparison.OrdinalIgnoreCase) &&
            string.Equals(published.Database,database,StringComparison.OrdinalIgnoreCase);
        var saleCurrent = !legalPlan && (!company || sameOrigin);
        var planCurrent = (ordinary || legalPlan || includeMixed && company) && sameOrigin;
        var purchasedCurrent = includeMixed && company && sameOrigin;
        var factPlanCurrent = includeMixed && !legalPlan && sameOrigin;
        var seen = new HashSet<long>();
        foreach (var r in data.Rows)
        {
            if (r.Id <= 0 || r.SystemId <= 0 || !seen.Add(r.Id) || r.Work != EstimateStatistics.IsWorkName(r.Name)) return default;
            if (r.Work || r.Kids || parents.Contains(r.Id) || string.IsNullOrWhiteSpace(r.Name)) continue;
            bool P(string field, object? v) => Is(SqlWriteEntity.Position, r.Id, field, v);
            if (!P("system_id", r.SystemId) || !P("name", r.Name) ||
                !(P("unit", r.Unit) || r.Unit.Length == 0 && P("unit", null))) return default;
            if (!P("parent_id", null) || !P("stage_src", null) || !P("out_of_kp", false) ||
                !cells.TryGetValue(new(SqlWriteEntity.System,r.SystemId,"name"), out var section) ||
                section.Value is not string label) continue;
            bool Add(ICollection<Row> target, string field, decimal? displayed, bool sale)
            {
                if (!SqlFinancialGraphCommand.TryGetEditorEvidence(original,r.Id,field,out var native,out var formula) ||
                    formula.Value is not null && !(legalPlan && !sale && MatchesLocalPlanFormula(original,r.Id))) return true;
                decimal? price = null;
                if (native.Value is not null)
                {
                    if (native.Value is not double amount || !double.IsFinite(amount) ||
                        amount < 0 || amount > (double)NumberText.MaxNumber) return true;
                    price = Money.FromDouble(amount);
                    if (BitConverter.DoubleToInt64Bits((double)price.Value) != BitConverter.DoubleToInt64Bits(amount))
                        return true; // never reconstruct an original from a rounded display
                }
                if ((sale ? price ?? 0m : price) != displayed) return false;
                target.Add(new(r.Id,r.SystemId,label,r.Name,r.Unit,price)
                    { ProcurementId=sale ? null : r.NativeProcurementId, DisplayedFact=sale ? null : r.FactPrice,
                        PlanFormulaToken=formula.Value as string });
                return true;
            }
            var independentCompany=company && original.IndependentCompanyQuantities!.Contains(r.Id);
            var clean=r is { ProcurementIdentityKnown:true, NativeProcurementId:not <=0, Fact:false, FactPrice:null, ComponentCost:0m };
            var actual=includeMixed && r is { ProcurementIdentityKnown:true, NativeProcurementId:>0,
                Fact:true, FactPrice:>=0m, ComponentCost:0m } && r.FactPrice<=NumberText.MaxNumber;
            var purchasedCompany=includeMixed && company && !independentCompany && !linked.Contains(r.Id) &&
                r.NativeProcurementId is >0 && (clean || actual);
            if (saleCurrent && (!company || independentCompany))
            {
                if (company && r is not { ProcurementIdentityKnown:true, NativeProcurementId:null, Fact:false,
                    FactPrice:null, ComponentCost:0m }) return default;
                saleCurrent &= Add(rows,"price",r.UPrice,true);
            }
            if (purchasedCompany && purchasedCurrent)
                purchasedCurrent &= Add(purchasedSales,"price",r.UPrice,true);
            var effective=actual?r.FactPrice:r.Plan;
            if ((clean && planCurrent || actual && (legalPlan?planCurrent:factPlanCurrent)) &&
                (!company || r.NativeProcurementId is null && independentCompany || purchasedCompany) &&
                !linked.Contains(r.Id) && effective==r.UCost && P("unit",r.Unit) && (legalPlan || owner.AnnexNumber.Length==0) &&
                cells.TryGetValue(new(SqlWriteEntity.Position,r.Id,"qty"),out var qty) &&
                (qty.Value is null ? r.Qty==0m : qty.Value is double q && double.IsFinite(q) && q>=0 &&
                    q<=(double)NumberText.MaxNumber && Money.FromDouble(q)==r.Qty) &&
                r.Qty>=0m && r.Qty<=NumberText.MaxNumber && r.Plan is null or >=0m && r.Plan is not >NumberText.MaxNumber &&
                decimal.Round(r.Qty*(effective??0m),2,MidpointRounding.ToEven)==r.MCost)
            {
                if (actual && !legalPlan) factPlanCurrent &= Add(factPlans,"purchase_price",r.Plan,false);
                else planCurrent &= Add(plans,"purchase_price",r.Plan,false);
            }
        }
        if (company && rows.Count!=0 && !SqlFinancialGraphCommand.SupportsDirectCompanyQuantities(original,rows.Select(r=>r.Id)))
            saleCurrent=false;
        if (plans.Where(r=>r.ProcurementId.HasValue).GroupBy(r=>r.ProcurementId).Any(g=>g.Count()>1)) planCurrent=false;
        if ((!saleCurrent || rows.Count==0) && (!planCurrent || plans.Count==0) &&
            (!factPlanCurrent || factPlans.Count==0)) return default;
        if (legalPlan)
        {
            if (!planCurrent || plans.Count!=data.Rows.Count ||
                !SqlFinancialGraphCommand.MatchesLinkedSummaryPlanSystems(original,plans.Select(r=>r.PlanProof).ToArray())) return default;
            if (plans.Any(r=>r.DisplayedFact.HasValue))
            {
                // The old dedicated plan column permits a value behind an
                // invoice. Freeze every existing procurement in this book,
                // not only the edited row or its rounded visible fact.
                plans=plans.Select(r=>r.ProcurementId.HasValue ? r with {SupplierProof=suppliers?.GetValueOrDefault(r.Id)} : r).ToList();
                var shownSuppliers=data.Rows.ToDictionary(r=>r.Id,r=>r.Supplier);
                if (!plans.All(r=>MixedPlanFactMatches(original,r) && (r.SupplierProof is not { } proof ||
                    shownSuppliers[r.Id]==(proof.SupplierName??"")))) return default;
            }
        }
        var dependencies=owner.Dependencies();
        if (legalPlan && owner.BaseContractId.HasValue) dependencies=dependencies.Append(new(new(SqlWriteEntity.Contract,owner.BaseContractId!.Value,"annex_number"),
            SqlWriteValue.From(original.SummaryLink!.BaseAnnex)));
        var digest=SqlLinkedFinancialGraph.Digest(original.Graph);
        Source Make(IEnumerable<Row> list,bool planned,bool mixedCompanySale=false,bool mixedFactPlan=false) => new(owner.ContractId,owner.ObjectId,owner.Form,
            OwnerStamp(planned ? legalPlan ? owner.Kind=="dop"?"s01-summary-dop-plan-system-1":"s01-summary-main-plan-systems-1" : mixedFactPlan ? "s01-summary-mixed-plan-fact-1" :
                company ? "s01-summary-company-mixed-plan-1" : "s01-summary-plan-1" :
                mixedCompanySale ? "s01-summary-company-mixed-sale-1" : company ? "s01-summary-company-price-1" : "s01-summary-price-1",
                server,database,original.FixtureNonce,cursor,dependencies, planned ? list : null),
            digest,list.OrderBy(r=>r.Id).ToArray())
            { PlanBasis=planned ? original : null, CompanySaleBasis=company && !planned ? original : null };
        var saleSource=saleCurrent && rows.Count!=0 ? Make(rows,false) : null;
        var mixedSale=saleCurrent && purchasedCurrent && purchasedSales.Count!=0 ?
            Make(rows.Concat(purchasedSales),false,mixedCompanySale:true) : saleSource;
        var planSource=planCurrent && plans.Count!=0 ? Make(plans,true) : null;
        if (legalPlan && planSource is not null && plans.Any(r=>r.DisplayedFact.HasValue))
            planSource=planSource with {Owner=LegalFactPlanPrefix(owner.Kind)+PlanProcurementStamp(planSource.Owner,planSource.Rows)};
        var allPlan=plans.Concat(factPlans);
        var mixedPlan=planCurrent && factPlanCurrent && factPlans.Count!=0 &&
            !allPlan.Where(r=>r.ProcurementId.HasValue).GroupBy(r=>r.ProcurementId).Any(g=>g.Count()>1) ?
            Make(allPlan,true,mixedFactPlan:true) : planSource;
        return (saleSource,planSource,mixedSale,mixedPlan);
    }

    internal static bool MatchesCompanySaleSource(Source source,SqlFinancialGraphOriginal fresh) =>
        source.CompanySaleBasis is { } original && fresh.Identity==original.Identity &&
        original.FixtureNonce==fresh.FixtureNonce && OnlyIndependentCompanyOwner(fresh) &&
        SqlFinancialGraphCommand.SupportsDirectCompanyQuantities(fresh, source.Rows.Select(r=>r.Id));

    internal static bool MatchesMixedCompanySource(MixedSource source,SqlFinancialGraphOriginal fresh) =>
        source.Sale.CompanySaleBasis is { } original && fresh.Identity==original.Identity &&
        original.FixtureNonce==fresh.FixtureNonce && OnlyIndependentCompanyOwner(fresh) &&
        SqlFinancialGraphCommand.SupportsMixedCompanyRows(fresh,source.Plan.Rows);

    private static string OwnerStamp(string family,string server,string database,string nonce,
        SqlWriteFeedCursor cursor,IEnumerable<SqlWriteExpectation> dependencies, IEnumerable<Row>? plans = null) =>
        SqlWriteFingerprint.ComputeEvidence(w =>
        {
            w.Write(family); w.Write(server); w.Write(database); w.Write(nonce);
            w.Write(cursor.ProtocolEpoch.ToString("N")); w.Write(cursor.TrackingStartVersion); w.Write(cursor.JournalTableObjectId);
            foreach (var d in dependencies) { SqlWriteBinaryCodec.Target(w,d.Target); SqlWriteBinaryCodec.Scalar(w,d.Expected); }
            // A re-created empty procurement must invalidate an old book, even if its price is unchanged.
            // No extension bytes for absent-only plan-v1 workbooks (backwards compatible).
            if (plans is not null)
                foreach (var r in plans.Where(r=>r.ProcurementId.HasValue).OrderBy(r=>r.Id))
                { w.Write(r.Id); w.Write(r.ProcurementId!.Value); }
        });

    private static readonly SqlTotalsArticle[] TransportFields = [SqlTotalsArticle.TransportCost, SqlTotalsArticle.TransportAmount];

    internal sealed record TransportStageBasis(SqlStageTargetCommand.Original? Stage,SqlStageTargetCommand.ParentArticleOriginal? Parent)
    {
        internal string Digest => Stage?.Digest ?? Parent?.Digest ?? throw new InvalidDataException("Нет исходных сумм этапов.");
    }

    internal static bool SupportsTransportExchangeOwner(SqlTotalsArticleOriginal original)
    {
        if (!original.Schema32Fixture || original.Locked.Value is not false ||
            original.Form.Value is not string form) return false;
        if (original.LegalOwner is not { } owner)
            return !original.StageGroup && form is "" or "kp";
        if(owner is not {Schema32Fixture:true,Locked:false} ||
            owner.ContractId!=original.ContractId || owner.ObjectId!=original.ObjectId ||
            owner.ProtocolEpoch!=original.ProtocolEpoch || !original.Form.MatchesNative(owner.Form)) return false;
        if(original.StageGroup)
            return original.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount) ||
                original.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount);
        if(owner.Kind is "main" or "dop")
            return owner.StageOf is null && owner.AgreementId is >0 && owner.AgreementVersion?.Length==16 &&
                (owner.Kind=="main" ? owner.BaseContractId is null : owner.BaseContractId>0);
        // Keep the existing independent company capability; no other linked
        // KP is inferred from a formatted workbook amount.
        return SqlTotalsArticleCommand.CompanyArticle(original,SqlTotalsArticle.TransportAmount) &&
            !original.LegalHasActs && !original.StageGroupAllocated && !original.StageHasTarget && owner.AnnexNumber=="";
    }

    internal static bool MatchesTransportSource(SqlTotalsArticleOriginal original,SqlTotalsArticleOriginal fresh) =>
        SupportsTransportExchangeOwner(original) && SupportsTransportExchangeOwner(fresh) && original.SameTransportEvidence(fresh) &&
        original.SameStageEditability(fresh) && (!original.StageGroup || original.SmrMode.Equals(fresh.SmrMode));

    internal static TransportStageBasis? ReadTransportGroup(SqlConnection conn,SqlTransaction tx,
        SqlTotalsArticleOriginal original,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(!original.StageGroup) return null;
        if(original.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount))
            return new(null,SqlStageTargetCommand.ReadParentArticleOriginal(conn,tx,original.ContractId,
                SqlTotalsArticle.TransportAmount,token,original));
        if(original.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount) &&
            original.LegalOwner?.StageOf is long full)
            return new(SqlStageTargetCommand.Read(conn,tx,full,original.ContractId,token,includeMoney:true,financialArticles:true),null);
        throw new SqlWriteDependencyException("Транспорт определяется денежным режимом этапов.");
    }

    internal sealed record TransportProof(SqlTotalsArticleOriginal Articles,TransportStageBasis? Group);
    internal static TransportProof ReadTransportProof(SqlConnection conn,SqlTransaction tx,SqlTotalsArticleOriginal displayed,
        CancellationToken token)
    {
        var current=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,displayed.ContractId,displayed.LegalOwner?.Kind??"kp",
            token,includeTransportNote:true,stageGroupHint:displayed.StageGroup);
        if(!MatchesTransportSource(displayed,current))
            throw new SqlWriteDependencyException("Изменились исходные транспортные суммы.");
        return new(current,ReadTransportGroup(conn,tx,current,token));
    }

    private static bool ValidTransportGroup(SqlTotalsArticleOriginal original,TransportStageBasis? group) =>
        original.StageGroup ? group is {Stage:{ } stage,Parent:null} ?
            original.CanUseStageMoneyArticle(SqlTotalsArticle.TransportAmount) &&
            stage.Identity.StageId==original.ContractId && stage.Identity.FullId==original.LegalOwner?.StageOf &&
            stage.Identity.Epoch==original.ProtocolEpoch && stage.Identity.ObjectId==original.ObjectId :
            group is {Stage:null,Parent:{ } parent} && original.CanUseParentMoneyArticle(SqlTotalsArticle.TransportAmount) &&
            original.SameTransportEvidence(parent.Articles) : group is null;

    internal static bool MatchesTransportGroup(TransportStageBasis? original,TransportStageBasis? fresh) =>
        original is null ? fresh is null : fresh is not null &&
            (original.Stage is null)==(fresh.Stage is null) && original.Digest==fresh.Digest;

    internal static Source? CaptureTransport(SqlTotalsArticleOriginal original,CostSummaryData data,
        SqlWriteFeedCursor cursor,string server,string database,string nonce,TransportStageBasis? group=null)
    {
        if (!SupportsTransportExchangeOwner(original) || !ValidTransportGroup(original,group) || original.TransportNote is not { } note ||
            note.Value is not (null or string) || note.Value is string text && text.Length > 8000 ||
            original.ProtocolEpoch != cursor.ProtocolEpoch || cursor.IsPartial ||
            !Guid.TryParseExact(nonce,"N",out _) || server.Length == 0 || database.Length == 0) return null;
        original.RequireEditable(original.StageGroup ? [SqlTotalsArticle.TransportCost] : TransportFields);
        var extra = data.Extra.Where(row => row.Kind=="trans").Take(2).ToArray();
        if (extra.Length != 1) return null;
        var rows = new List<Row>();
        foreach (var article in TransportFields)
        {
            // Column F of the ordinary exchange accepts finite, nonnegative six-place decimals.
            var raw = original.Value(article).Value;
            if (raw is not null && (raw is not double number || !double.IsFinite(number) || number<0 ||
                number>(double)NumberText.MaxNumber)) return null;
            decimal? price = raw is double d ? Money.FromDouble(d) : null;
            if (raw is double v && BitConverter.DoubleToInt64Bits((double)price!.Value)!=BitConverter.DoubleToInt64Bits(v)) return null;
            var shown = article==SqlTotalsArticle.TransportCost ? extra[0].Cost : extra[0].Sell;
            if (shown != (price ?? 0m)) return null;
            rows.Add(new((long)article,original.ContractId,"Транспорт",
                article==SqlTotalsArticle.TransportCost ? "Закуп" : "Клиенту","₽",price));
        }
        var owner=OwnerStamp("s01-summary-transport-1",server,database,nonce,cursor,original.Dependencies(TransportFields));
        var witness=SqlWriteFingerprint.ComputeEvidence(w =>
        {
            foreach (var article in TransportFields) SqlWriteBinaryCodec.Scalar(w,original.Value(article));
            SqlWriteBinaryCodec.Scalar(w,note);
            if(group is not null) SqlWriteBinaryCodec.Text(w,group.Digest);
        });
        return new(original.ContractId,original.ObjectId,(string)original.Form.Value,owner,witness,rows.ToArray())
            { Transport=original,TransportGroup=group };
    }

    private static (SqlTotalsArticleOriginal Original,decimal? Cost,decimal? Sale) TransportAmounts(Source s,
        IReadOnlyDictionary<long,string> changes)
    {
        if (s.Transport is not { } original || !SupportsTransportExchangeOwner(original) || !ValidTransportGroup(original,s.TransportGroup) ||
            original.ContractId!=s.Contract || original.ObjectId!=s.Object || !original.Form.MatchesNative(s.Form) ||
            changes.Count is <1 or >2 || changes.Keys.Any(key => !TransportFields.Any(field => (long)field==key)))
            throw new InvalidDataException("Состав изменённых транспортных сумм не подтверждён.");
        decimal? Desired(SqlTotalsArticle field) => changes.TryGetValue((long)field,out var input)
            ? field==SqlTotalsArticle.TransportCost && input.Length==0 ? null : decimal.Parse(input,CultureInfo.InvariantCulture)
            : s.Rows.Single(r=>r.Id==(long)field).Price;
        return (original,Desired(SqlTotalsArticle.TransportCost),Desired(SqlTotalsArticle.TransportAmount));
    }

    private static void RequireTransportChanges(SqlWriteIntent intent,SqlTotalsArticleOriginal original,decimal? cost,decimal? sale)
    {
        // In the calculator a displayed 0 can mean "keep SQL NULL". An explicit
        // edited cell must instead be representable exactly or the WHOLE book is refused.
        foreach (var (field,desired) in new[]{(SqlTotalsArticle.TransportCost,cost),(SqlTotalsArticle.TransportAmount,sale)})
        {
            var c=intent.Changes.Single(c=>c.Target==original.Target(field));
            if (!c.Expected.Equals(original.Value(field)) || !c.Desired.MatchesNative(desired is decimal n ? (object)(double)n : null))
                throw new SqlWriteDependencyException("Введённая сумма не соответствует нативному значению транспорта. Ничего не загружено.");
        }
    }

    internal static SqlTotalsArticleCommand TransportCommand(Source s,IReadOnlyDictionary<long,string> changes,
        string nonce,Guid session,Guid? operation=null,Guid? group=null)
    {
        var (original,cost,sale)=TransportAmounts(s,changes);
        var cmd=SqlTotalsArticleCommand.CreateOwnedTransport(nonce,original,operation??Guid.NewGuid(),session,cost,sale??0m,"",[],group??Guid.NewGuid(),
            preserveCalculationNote:!changes.ContainsKey((long)SqlTotalsArticle.TransportCost));
        RequireTransportChanges(cmd.Intent,original,cost,sale);
        return cmd;
    }

    internal static SqlSummaryWorkbookPart PrepareLegalTransportWorkbookPart(SqlConnection conn,SqlTransaction tx,
        Source source,SqlFinancialGraphOriginal basis,IReadOnlyDictionary<long,string> changes,string nonce,
        Guid operation,Guid session,Guid group,CancellationToken token)
    {
        if(source.TransportGroup is not null || source.Transport is not {} displayed || displayed.LegalHasActs ||
            source.IsPlan || source.LinkedSale is not null || source.Rows.Length!=TransportFields.Length ||
            TransportFields.Any(field=>source.Rows.Where(r=>r.Id==(long)field).Take(2).ToArray() is not [var row] ||
                !displayed.Value(field).MatchesNative(row.Price is decimal value?(object)(double)value:null)) ||
            !SqlTotalsArticleCommand.SupportsDirectLegalWorkbookTransport(displayed,basis) || basis.FixtureNonce!=nonce)
            throw new SqlWriteDependencyException("Не подтверждён независимый транспорт юридического документа.");
        var command=TransportCommand(source,changes,nonce,session,operation,group);
        var link=SqlSummaryWorkbookLegalTransportLink.Capture(conn,tx,command,displayed,basis,token);
        return command.AsLegalWorkbookTransportPart(link);
    }

    internal static SqlSummaryWorkbookPart PrepareTransportWorkbookPart(Source source,IReadOnlyDictionary<long,string> changes,
        string nonce,Guid operation,Guid session,Guid group)
    {
        if(source.TransportGroup is not null) throw new SqlWriteDependencyException("Stage transport requires its own existing group command.");
        return TransportCommand(source,changes,nonce,session,operation,group).AsWorkbookTransportPart();
    }

    internal static SqlWritePreparedCommand PrepareTransportCommand(Source s,IReadOnlyDictionary<long,string> changes,
        string nonce,Guid session)
    {
        var (original,cost,sale)=TransportAmounts(s,changes);
        if(s.TransportGroup is not { } group || original.Value(SqlTotalsArticle.TransportAmount).MatchesNative(sale is decimal n?(object)(double)n:null))
        {
            var direct=TransportCommand(s,changes,nonce,session);
            return SqlWriteExecutor.Prepare(direct.Intent,direct);
        }
        var operation=Guid.NewGuid();var atomicGroup=Guid.NewGuid();
        var preserve=!changes.ContainsKey((long)SqlTotalsArticle.TransportCost);
        // Both existing group adapters apply their transport sub-operation
        // inside ONE transaction/journal and own its exact inverse.
        var command=group.Parent is { } parent
            ? SqlStageTargetCommand.CreateParentTransportOwnedSchema32(nonce,parent,original,cost,sale??0m,"",[],operation,session,atomicGroup,preserve)
            : SqlStageTargetCommand.CreateTransportOwnedSchema32(nonce,group.Stage!,original,cost,sale??0m,"",[],operation,session,atomicGroup,preserve);
        RequireTransportChanges(command.Intent,original,cost,sale);
        SqlFinancialGraphCommand.RequireWorkbookUndoBudget(command.Intent);
        return SqlWriteExecutor.Prepare(command.Intent,command);
    }

}

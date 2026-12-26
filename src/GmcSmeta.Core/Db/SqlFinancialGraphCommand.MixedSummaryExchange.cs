using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    private static SqlFinancialGraphOriginal RequireMixedBasis(SqlSummaryPriceExchange.MixedSource source)
    {
        var sale=source.Sale;var plan=source.Plan;
        if(sale.LinkedSale is not null)
        {
            if(!(plan.LinkedLeafPlan?SqlSummaryPriceExchange.LinkedMixedSources(sale,plan):SqlSummaryPriceExchange.LegalMixedSources(sale,plan)) ||
                !sale.Owner.StartsWith("mixed-sale:",StringComparison.Ordinal) || sale.Owner.Length!=75 ||
                plan.Owner!="mixed-plan:"+sale.Owner["mixed-sale:".Length..] ||
                (sale.LinkedSale.DirectTransportMasked ? !SqlSummaryPriceExchange.LegalMixedTransportSource(source) :
                    source.Transport is not null || source.TransportBefore is not null)) throw InvalidMixed();
            return plan.PlanBasis!;
        }
        if (source.Transport is not null || source.TransportBefore is not null || plan.LinkedLeafPlan || plan.PlanBasis is not { } basis || !SqlSummaryPriceExchange.MixedOwner(basis,sale) ||
            basis.SummaryLink is not null || sale.IsPlan || sale.Transport is not null ||
            plan.Transport is not null || plan.CompanySaleBasis is not null || sale.Contract!=plan.Contract || sale.Object!=plan.Object ||
            sale.Form!=plan.Form || sale.Graph!=plan.Graph || sale.Contract!=basis.Identity.ContractId ||
            sale.Object!=basis.Identity.ObjectId || sale.Form!=basis.Identity.Form ||
            !sale.Owner.StartsWith("mixed-sale:",StringComparison.Ordinal) || sale.Owner.Length!=75 ||
            plan.Owner!="mixed-plan:"+sale.Owner["mixed-sale:".Length..] ||
            sale.Rows.Length is <1 or >SqlSummaryPriceExchange.MaxRows || sale.Rows.Length!=plan.Rows.Length ||
            !sale.Rows.Zip(plan.Rows).All(pair=>SqlSummaryPriceExchange.SameMixedRow(pair.First,pair.Second) &&
                SqlSummaryPriceExchange.MixedPlanFactMatches(basis,pair.Second)) ||
            basis.Identity.CompanyId is >0 && !SupportsMixedCompanyRows(basis,plan.Rows))
            throw InvalidMixed();
        return basis;
    }

    // The full file's missing procurement/act/link/area ranges are guarded
    // in native SQL, not inferred from a filtered display or sheet metadata.
    internal static void RequireMixedExchangeSources(SqlConnection conn,SqlTransaction tx,
        SqlSummaryPriceExchange.MixedSource source,CancellationToken token)
    {
        var basis=RequireMixedBasis(source);
        if(source.Sale.LinkedSale is not null)
        {
            if(source.Plan.LinkedLeafPlan)
                _=RequireLinkedWorkbookPlanTargets(source.Plan,new Dictionary<long,string>());
            else _=RequireSummaryPlanExchange(source.Plan,new Dictionary<long,string>(),includeAll:true,legalMixed:true);
            SqlTotalsArticleOriginal? mask=null;
            if(source.TransportBefore is {} before)
            {
                var current=SqlTotalsArticleCommand.CaptureLegalMixedTransportHeader(conn,tx,before.Articles,token);
                if(!SqlTotalsArticleCommand.SameLegalMixedTransportHeader(before,current))throw InvalidMixed();
                _=SqlSummaryPriceExchange.ReadMixedParentTransport(conn,tx,source.Transport!,current,basis,token);
                mask=current.Articles;
            }
            var fresh=SqlSummaryPriceExchange.ReadLinkedSaleSource(conn,tx,source.Sale,token,mask);
            if(!SqlSummaryPriceExchange.MatchesLinkedSaleSource(source.Sale,fresh)) throw InvalidMixed();
            RequireSummaryPlanExchangeSources(conn,tx,source.Plan,token);
            return;
        }
        var (_,targets)=RequireSummaryPlanExchange(source.Plan,new Dictionary<long,string>(),includeAll:true);
        RequireIndependentExchangeRows(conn,tx,basis.Identity,source.Plan.Rows.Select(r=>r.Id).ToArray(),
            standalone:basis.Identity.CompanyId is null,token,snapshot:true,
            planFacts:targets.Any(t=>t.SupplierProof is not null)?targets:null);
    }

    internal static SqlFinancialGraphCommand CreateSummaryMixedExchange(SqlSummaryPriceExchange.MixedSource source,
        IReadOnlyDictionary<long,string> sales,IReadOnlyDictionary<long,string> plans,Guid operation,Guid session)=>
        CreateSummaryMixedExchange(source,sales,plans,new Dictionary<long,string>(),operation,session);

    internal static SqlFinancialGraphCommand CreateSummaryMixedExchange(SqlSummaryPriceExchange.MixedSource source,
        IReadOnlyDictionary<long,string> sales,IReadOnlyDictionary<long,string> plans,IReadOnlyDictionary<long,string> transport,
        Guid operation,Guid session)
    {
        var count=(long)sales.Count+plans.Count+transport.Count;
        if(count<1 || count>source.ChangeLimit || source.Transport is null && transport.Count!=0) throw InvalidMixed();
        var basis=RequireMixedBasis(source);
        if(source.Sale.LinkedSale is not null)
            return CreateLegalMixedPriceExchange(source,basis,sales,plans,transport,operation,session);
        var (_,targets)=RequireSummaryPlanExchange(source.Plan,plans,includeAll:true);
        var rows=RequireSaleExchangeRows(source.Sale,basis,sales);
        var sale=PrepareFinancialCellBatch(basis,"price",sales,preserveFormulaMap:true);
        var plan=PrepareFinancialCellBatch(basis,"purchase_price",plans,preserveFormulaMap:true);
        // Both admitted formula keys are absent. When both prices change
        // on one root the formula witness refers to the same untouched raw
        // map; include that physical cell exactly once in the common receipt.
        var direct=sale.Direct.Concat(plan.Direct).DistinctBy(c=>c.Target).ToArray();
        var witnesses=sale.Witnesses.Concat(plan.Witnesses).DistinctBy(c=>c.Target).ToArray();
        var expected=SqlLinkedFinancialGraph.ProjectPlanned(basis.Graph,direct,true,false);
        var standalone=basis.Identity.CompanyId is null;
        var dependencies=SummaryPlanClearDependencies(targets);
        var planFacts=targets.Any(t=>t.SupplierProof is not null)?targets:null;
        if (!standalone) dependencies=dependencies.Append(CompanySaleExchangeProof(basis.Identity.ContractId,rows));
        var command=new SqlFinancialGraphCommand(basis,expected,operation,session,(conn,tx,_) =>
        {
            SqlServerDatabase.ApplyFinancialCellsCore(conn,tx,basis.Identity.ContractId,basis.Identity.ObjectId,
                "price",sale.Direct,basis.Graph,expected);
            SqlServerDatabase.ApplyFinancialCellsCore(conn,tx,basis.Identity.ContractId,basis.Identity.ObjectId,
                "purchase_price",plan.Direct,basis.Graph,expected);
        },externalGuard:(conn,tx)=>RequireIndependentExchangeRows(conn,tx,basis.Identity,rows,standalone,planFacts:planFacts),
            extraDependencies:dependencies,witnesses:witnesses,summaryPlanClear:targets,
            independentWorkbookGuard:true);
        // One original graph digest and one native absence proof, reused
        // unchanged by own inverse. A partial failure rolls back both DMLs.
        RequireExchangeGraph(command,source.Sale);
        return command;
    }

    private static SqlFinancialGraphCommand CreateLegalMixedPriceExchange(SqlSummaryPriceExchange.MixedSource source,
        SqlFinancialGraphOriginal basis,IReadOnlyDictionary<long,string> sales,IReadOnlyDictionary<long,string> plans,
        IReadOnlyDictionary<long,string> transport,Guid operation,Guid session)
    {
        if(!SqlSummaryPriceExchange.MatchesLinkedSaleRows(source.Sale,basis,sales,allowEmptyInputs:true))
            throw InvalidMixed();
        var targets=source.Plan.LinkedLeafPlan?RequireLinkedWorkbookPlanTargets(source.Plan,plans):
            RequireSummaryPlanExchange(source.Plan,plans,includeAll:true,legalMixed:true).Targets;
        var sale=PrepareFinancialCellBatch(basis,"price",sales,preserveFormulaMap:true);
        var plan=PrepareFinancialCellBatch(basis,"purchase_price",plans,preserveFormulaMap:true);
        // The literal sale has no original price formula. If the same row
        // changes its local plan formula, its actual removal wins over the
        // sale's unchanged map witness. Reject any conflicting double write.
        SqlWriteChange[] Combine(IEnumerable<SqlWriteChange> changes) => changes.GroupBy(c=>c.Target).Select(group=>
        {
            var first=group.First();
            if(group.Any(c=>!c.Expected.Equals(first.Expected))) throw InvalidMixed();
            var modified=group.Where(c=>!c.Expected.Equals(c.Desired)).Distinct().ToArray();
            if(modified.Length>1) throw InvalidMixed();
            return modified.Length==0?first:modified[0];
        }).ToArray();
        var direct=Combine(sale.Direct.Concat(plan.Direct));
        // The parent proportional source also needs the after-sale material
        // basis before any native share DML can be admitted.
        DirectMixedTransport? transportPart=null;
        // The independent legal book has no stages. The linked-leaf book
        // uses the exact same sale graph projection and stage refresh as the
        // protected sale-only writer. Purchase plans do not propagate prices.
        var linkedIds=sale.Direct.Where(c=>c.Target.Field=="price" &&
            (c.Expected.Value is null?(decimal?)null:Convert.ToDecimal(c.Expected.Value,System.Globalization.CultureInfo.InvariantCulture)) !=
            (c.Desired.Value is null?(decimal?)null:Convert.ToDecimal(c.Desired.Value,System.Globalization.CultureInfo.InvariantCulture))).Select(c=>c.Target.Id).ToHashSet();
        var refresh=source.Plan.LinkedLeafPlan && linkedIds.Count!=0;
        var expected=SqlLinkedFinancialGraph.ProjectPlanned(basis.Graph,direct,true,refresh,linkedIds);
        if(source.TransportBefore is {} before)
        {
            var transportCommand=SqlSummaryPriceExchange.LegalMixedTransportCommand(source,transport,operation,session);
            if(source.Transport?.TransportGroup?.Parent is {} parent)
            {
                var headerAfter=transportCommand.ProjectLegalMixedTransport(before).Articles;
                var projected=SqlStageTargetCommand.ProjectMixedParentTransport(parent,basis.Graph,expected,headerAfter);
                transportPart=new(transportCommand,before,parent,projected.Expected,projected.Shares);
                expected=SqlLinkedFinancialGraph.ProjectPlanned(expected,transportPart.GraphChanges.ToArray(),true,false);
            }
            else
            {
                transportPart=new(transportCommand,before);
                expected=expected.ProjectCell(transportPart.Amount);
            }
        }
        var witnesses=Combine(sale.Witnesses.Concat(plan.Witnesses).Concat(transportPart is null?
            Array.Empty<SqlWriteChange>():transportPart.Command.Intent.Changes.Concat(transportPart.Shares)));
        var linked=source.Sale.LinkedSale!;
        var legalProof=new LinkedSalePostimage(linked,ProjectLinkedSaleLegal(linked,expected));
        var command=new SqlFinancialGraphCommand(basis,expected,operation,session,(conn,tx,money)=>
        {
            SqlServerDatabase.ApplyFinancialCellsCore(conn,tx,basis.Identity.ContractId,basis.Identity.ObjectId,
                "price",sale.Direct,basis.Graph,expected);
            SqlServerDatabase.ApplyFinancialCellsCore(conn,tx,basis.Identity.ContractId,basis.Identity.ObjectId,
                "purchase_price",plan.Direct,basis.Graph,expected);
            if(refresh)SqlServerStages.RefreshLinkedPrices(conn,tx,basis.Identity.ContractId,linkedIds,money,scopedIds:true);
        },externalGuard:(conn,tx)=>RequireSummaryPlanClearFacts(conn,tx,targets),
            extraDependencies:SummaryPlanClearDependencies(targets,linked:basis),witnesses:witnesses,
            numberedMainPrice:basis.IsNumberedMain,summaryPlanClear:targets,linkedSale:legalProof,legalMixedExchange:true,mixedTransport:transportPart);
        RequireExchangeGraph(command,source.Sale);
        return command;
    }

    private static SqlWriteDependencyException InvalidMixed() =>
        new("Не подтверждена общая книга розничных и плановых цен КП. Ничего не изменено.");
}

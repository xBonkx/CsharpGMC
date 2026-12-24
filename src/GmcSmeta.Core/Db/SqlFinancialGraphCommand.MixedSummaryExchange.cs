using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    private static SqlFinancialGraphOriginal RequireMixedBasis(SqlSummaryPriceExchange.MixedSource source)
    {
        var sale=source.Sale;var plan=source.Plan;
        if (plan.PlanBasis is not { } basis || !SqlSummaryPriceExchange.MixedOwner(basis,sale) ||
            basis.SummaryLink is not null || sale.IsPlan || sale.Transport is not null ||
            plan.Transport is not null || plan.CompanySaleBasis is not null || sale.Contract!=plan.Contract || sale.Object!=plan.Object ||
            sale.Form!=plan.Form || sale.Graph!=plan.Graph || sale.Contract!=basis.Identity.ContractId ||
            sale.Object!=basis.Identity.ObjectId || sale.Form!=basis.Identity.Form ||
            !sale.Owner.StartsWith("mixed-sale:",StringComparison.Ordinal) || sale.Owner.Length!=75 ||
            plan.Owner!="mixed-plan:"+sale.Owner["mixed-sale:".Length..] ||
            sale.Rows.Length is <1 or >SqlSummaryPriceExchange.MaxRows || sale.Rows.Length!=plan.Rows.Length ||
            !sale.Rows.Zip(plan.Rows).All(pair=>SqlSummaryPriceExchange.SameMixedRow(pair.First,pair.Second) &&
                SqlSummaryPriceExchange.MixedPlanFactMatches(basis,pair.Second)) ||
            basis.Identity.CompanyId is >0 && !SupportsDirectCompanyQuantities(basis,sale.Rows.Select(r=>r.Id)))
            throw InvalidMixed();
        return basis;
    }

    // The full file's missing procurement/act/link/area ranges are guarded
    // in native SQL, not inferred from a filtered display or sheet metadata.
    internal static void RequireMixedExchangeSources(SqlConnection conn,SqlTransaction tx,
        SqlSummaryPriceExchange.MixedSource source,CancellationToken token)
    {
        var basis=RequireMixedBasis(source);
        var (_,targets)=RequireSummaryPlanExchange(source.Plan,new Dictionary<long,string>(),includeAll:true);
        RequireIndependentExchangeRows(conn,tx,basis.Identity,source.Plan.Rows.Select(r=>r.Id).ToArray(),
            standalone:basis.Identity.CompanyId is null,token,snapshot:true,
            planFacts:targets.Any(t=>t.SupplierProof is not null)?targets:null);
    }

    internal static SqlFinancialGraphCommand CreateSummaryMixedExchange(SqlSummaryPriceExchange.MixedSource source,
        IReadOnlyDictionary<long,string> sales,IReadOnlyDictionary<long,string> plans,Guid operation,Guid session)
    {
        if (sales.Count+plans.Count is <1 or >SqlSummaryPriceExchange.MaxChanges) throw InvalidMixed();
        var basis=RequireMixedBasis(source);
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

    private static SqlWriteDependencyException InvalidMixed() =>
        new("Не подтверждена общая книга розничных и плановых цен КП. Ничего не изменено.");
}

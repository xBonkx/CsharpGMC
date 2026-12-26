using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal static partial class SqlSummaryPriceExchange
{
    // The full linked sale workbook retains component roots and legal scope.
    // The plan sheet names only independently owned native material leaves; it
    // is not a fabricated aggregate of the components or an inherited copy.
    internal static MixedSource? CaptureLinkedMixed(Source? sale,CostSummaryData data)
    {
        if(sale?.LinkedSale is not {} linked || !LinkedLeafPlanOwner(linked.Original) ||
            linked.CompanyFamily is not null || linked.DirectTransportMasked || data.Origin?.ContractId!=sale.Contract ||
            data.Rows.Select(r=>r.Id).Distinct().Count()!=data.Rows.Count) return null;
        var basis=linked.Original;
        var shown=data.Rows.ToDictionary(r=>r.Id);
        var parents=LinkedPlanParents(basis);
        var rows=new List<Row>();
        foreach(var original in sale.Rows)
        {
            if(!shown.TryGetValue(original.Id,out var displayed) || displayed.Kids || displayed.Work ||
                !displayed.ProcurementIdentityKnown || displayed.NativeProcurementId is <=0 ||
                displayed.Fact || displayed.FactPrice is not null || displayed.ComponentCost!=0m ||
                displayed.Qty<0 || displayed.Qty>NumberText.MaxNumber || displayed.Plan is <0m or >NumberText.MaxNumber ||
                displayed.Plan!=displayed.UCost || displayed.MCost!=decimal.Round(displayed.Qty*(displayed.Plan??0m),2,MidpointRounding.ToEven) ||
                displayed.Name!=original.Name || displayed.Unit!=original.Unit || displayed.SystemId!=original.System ||
                (original.Price??0m)!=displayed.UPrice) continue;
            if(!basis.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,original.Id,"qty"),out var qty) ||
                !(qty.Value is null ? displayed.Qty==0m : qty.Value is double q && double.IsFinite(q) &&
                    q>=0 && q<=(double)NumberText.MaxNumber && Money.FromDouble(q)==displayed.Qty) ||
                !LinkedLeafPlanRow(basis,original,parents,out var native,out var formula))continue;
            decimal? plan=native.Value is double d?Money.FromDouble(d):null;
            if(displayed.Plan!=plan)continue;
            rows.Add(original with {Price=plan,ProcurementId=displayed.NativeProcurementId,PlanFormulaToken=formula.Value as string});
        }
        if(rows.Count==0)return null;
        var planSource=new Source(sale.Contract,sale.Object,sale.Form,"",sale.Graph,rows.ToArray())
            {PlanBasis=basis,LinkedLeafPlan=true};
        if(!LinkedMixedSources(sale,planSource))return null;
        var stamp=SqlActSignatureCommand.Digest(new{Sale=sale.Owner,Leaves=rows.Select(r=>new{r.Id,r.ProcurementId,r.PlanFormulaToken}).ToArray()});
        return new(sale with {Owner="mixed-sale:"+stamp},planSource with {Owner="mixed-plan:"+stamp});
    }

    internal static bool LinkedLeafPlanOwner(SqlFinancialGraphOriginal basis)
    {
        var owner=basis.Identity;
        bool Header(string field,object? value)=>basis.Graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,owner.ContractId,field),out var cell) &&
            cell.MatchesNative(value);
        return basis.EstimateCells && basis.SummaryLink is not null && basis.HistoricalSale is null &&
            owner is {Schema32Fixture:true,Locked:false,ContractId:>0,ObjectId:>0} &&
            (owner.Kind is "main" or "dop" && owner.StageOf is null ||
             owner.Kind=="kp" && (owner.StageOf is null || owner.StageOf>0 && owner.ParentKind is "kp" or "main" or "dop")) &&
            basis.Graph.OwnerId==owner.ContractId && Header("object_id",owner.ObjectId) && Header("kind",owner.Kind) &&
            Header("form",owner.Form) && Header("locked",false) && Header("stage_of",owner.StageOf) && Header("stage_rest",false);
    }

    internal static HashSet<long> LinkedPlanParents(SqlFinancialGraphOriginal basis)=>basis.Graph.Cells
        .Where(c=>c.Key is {Entity:SqlWriteEntity.Position,Field:"parent_id"} && c.Value.Value is long)
        .Select(c=>(long)c.Value.Value!).ToHashSet();

    internal static bool LinkedLeafPlanRow(SqlFinancialGraphOriginal basis,Row row,IReadOnlySet<long> parents,
        out SqlWriteValue native,out SqlWriteValue formula)
    {
        native=formula=SqlWriteValue.From(null);
        var cells=basis.Graph.Cells;
        bool P(string field,object? value)=>cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,field),out var actual) && actual.MatchesNative(value);
        return row.Id>0 && row.System>0 && !parents.Contains(row.Id) && row.ProcurementId is not <=0 &&
            row.SupplierProof is null && row.DisplayedFact is null && !string.IsNullOrWhiteSpace(row.Name) &&
            !EstimateStatistics.IsWorkName(row.Name) && P("parent_id",null) && P("stage_src",null) && P("out_of_kp",false) &&
            P("system_id",row.System) && P("name",row.Name) && (P("unit",row.Unit) || row.Unit.Length==0 && P("unit",null)) &&
            SqlFinancialGraphCommand.TryGetEditorEvidence(basis,row.Id,"purchase_price",out native,out formula) &&
            (native.Value is null || native.Value is double amount && double.IsFinite(amount) && amount>=0 &&
                amount<=(double)NumberText.MaxNumber && BitConverter.DoubleToInt64Bits((double)Money.FromDouble(amount))==BitConverter.DoubleToInt64Bits(amount)) &&
            (formula.Value is null || formula.Value is string && MatchesLocalPlanFormula(basis,row.Id));
    }

    private static bool LinkedLegalScopeOwner(SqlFinancialGraphCommand.LinkedSaleBasis linked,SqlFinancialGraphOriginal basis)
    {
        var owner=basis.Identity;
        var legal=linked.LegalOwner;
        if(owner.StageOf is long full && owner.ParentKind is "main" or "dop")
        {
            if(legal.ContractId!=full || legal.ObjectId!=owner.ObjectId || legal.ProtocolEpoch!=owner.ProtocolEpoch ||
                legal.Kind!=owner.ParentKind || legal.StageOf is not null || legal.Locked) return false;
        }
        else if(legal!=owner)return false;
        return legal.AgreementId is >0 ? linked.Legal is {Storage:not null} proof &&
            proof.LegalAgreementId==legal.AgreementId : linked.Legal is null;
    }

    internal static bool LinkedMixedSources(Source sale,Source plan)
    {
        if(sale.LinkedSale is not {} linked || plan.PlanBasis is not {} basis || !plan.LinkedLeafPlan ||
            !ReferenceEquals(linked.Original,basis) || linked.CompanyFamily is not null ||
            !LinkedLegalScopeOwner(linked,basis) ||
            !LinkedLeafPlanOwner(basis) || sale.IsPlan || sale.LinkedLeafPlan || plan.LinkedSale is not null ||
            sale.Transport is not null || plan.Transport is not null || sale.CompanySaleBasis is not null || plan.CompanySaleBasis is not null ||
            sale.Contract!=basis.Identity.ContractId || sale.Object!=basis.Identity.ObjectId || sale.Form!=basis.Identity.Form ||
            plan.Contract!=sale.Contract || plan.Object!=sale.Object || plan.Form!=sale.Form || sale.Graph!=plan.Graph ||
            plan.Rows.Length is <1 or >MaxRows || plan.Rows.Length>sale.Rows.Length ||
            !MatchesLinkedSaleRows(sale,basis,new Dictionary<long,string>(),allowEmptyInputs:true))return false;
        var sales=sale.Rows.ToDictionary(r=>r.Id);
        var parents=LinkedPlanParents(basis);var procurements=new HashSet<long>();long previous=0;
        foreach(var row in plan.Rows)
        {
            if(row.Id<=previous || row.ProcurementId is long pr && !procurements.Add(pr) ||
                !sales.TryGetValue(row.Id,out var comparable) || !SameMixedRow(comparable,row) ||
                !LinkedLeafPlanRow(basis,row,parents,out var native,out var formula) ||
                !native.MatchesNative(row.Price is decimal price?(object)(double)price:null) ||
                !formula.MatchesNative(row.PlanFormulaToken))return false;
            previous=row.Id;
        }
        return true;
    }
}

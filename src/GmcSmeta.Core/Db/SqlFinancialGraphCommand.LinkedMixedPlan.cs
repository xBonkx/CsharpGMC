using System.Globalization;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    private static bool ValidLinkedWorkbookPlanTargets(SqlFinancialGraphOriginal basis,IReadOnlyList<SummaryPlanClearTarget> targets)
    {
        if(!SqlSummaryPriceExchange.LinkedLeafPlanOwner(basis) ||
            targets.Count is <1 or >SqlSummaryPriceExchange.MaxRows ||
            targets.Select(t=>t.Row.Position).Distinct().Count()!=targets.Count) return false;
        var parents=SqlSummaryPriceExchange.LinkedPlanParents(basis);
        var procurement=new HashSet<long>();long previous=0;
        foreach(var target in targets)
        {
            var row=target.Row;
            if(row.Position<=previous || !target.LinkedWorkbookLeaf || target.IndependentRootOwner!=basis.Identity.ContractId ||
                target.Parent is not null || target.SupplierProof is not null ||
                target.OrdinaryKpIndependentRoot || target.IndependentMainAnnex is not null ||
                target.ProcurementId is long id && !procurement.Add(id) ||
                !SqlSummaryPriceExchange.LinkedLeafPlanRow(basis,new(row.Position,row.System,"",row.Name,row.Unit,null)
                    {ProcurementId=target.ProcurementId},parents,out _,out _))return false;
            previous=row.Position;
        }
        return true;
    }

    private static SummaryPlanClearTarget[] RequireLinkedWorkbookPlanTargets(SqlSummaryPriceExchange.Source source,
        IReadOnlyDictionary<long,string> inputs)
    {
        if(!source.LinkedLeafPlan || source.PlanBasis is not {} basis || inputs.Count>source.Rows.Length)
            throw InvalidMixed();
        var targets=source.Rows.Select(r=>WorkbookPlanProof(source,r)).ToArray();
        if(!ValidLinkedWorkbookPlanTargets(basis,targets))throw InvalidMixed();
        var parents=SqlSummaryPriceExchange.LinkedPlanParents(basis);var seen=0;
        foreach(var row in source.Rows)
        {
            if(!SqlSummaryPriceExchange.LinkedLeafPlanRow(basis,row,parents,out var native,out var formula) ||
                !native.MatchesNative(row.Price is decimal prior?(object)(double)prior:null) ||
                !formula.MatchesNative(row.PlanFormulaToken))throw InvalidMixed();
            if(!inputs.TryGetValue(row.Id,out var input))continue;
            if(input.Length==0 ? row.Price is null :
                !decimal.TryParse(input,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var amount) ||
                amount<0 || amount>NumberText.MaxNumber || decimal.Round(amount,6)!=amount || (decimal)(double)amount!=amount ||
                SqlSummaryPriceExchange.PriceText(amount)!=input || row.Price==amount)throw InvalidMixed();
            seen++;
        }
        if(seen!=inputs.Count)throw InvalidMixed();
        return targets;
    }
}

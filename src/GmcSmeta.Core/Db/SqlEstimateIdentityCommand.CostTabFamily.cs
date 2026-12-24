using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // The existing Excel replacement proof knows every native child and its
    // incoming ranges. Reuse it for root-only name/unit edits, not a bulk rewrite.
    private static Row[]? CostTabFamily(SqlEstimateIdentityOriginal original,long id,string field)
    {
        if(field is not ("name" or "unit") || original.Owner is not { CompanyId:null or >0, Form:"" or "kp" } ||
            !SupportsCostTabRootText(original,id,field)) return null;
        return ReplacementFamily(original,[id]) is { Length:>0 } children ? children : null;
    }

    internal static bool SupportsCostTabFamilyText(SqlEstimateIdentityOriginal original,CostSummaryData? data,long id,string field) =>
        CostTabFamily(original,id,field) is { } children && MatchesCostTabFamily(original,data,id,children,out _);

    private static bool MatchesCostTabFamily(SqlEstimateIdentityOriginal original,CostSummaryData? data,long id,IReadOnlyList<Row> children,
        out IReadOnlyDictionary<long,long>? retainedPlans)
    {
        retainedPlans=null;
        if(data is null ||
            data.DocumentTotals is not { Kind:"kp" } totals || totals.Id!=original.Owner.ContractId ||
            totals.Form!=original.Owner.Form || data.Origin?.ContractId!=totals.Id || totals.Smr!=data.SmrContract ||
            !CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var row) ||
            row is not { ProcurementIdentityKnown:true,NativeProcurementId:null,Fact:false,FactPrice:null,Supplier.Length:0 } ||
            row.SystemId!=original.Rows[id].System || row.Name!=(string?)original.Rows[id].Name.Value ||
            row.Unit!=((string?)original.Rows[id].Unit.Value??"") || row.Qty!=(original.Rows[id].Quantity.Value is double q?Money.FromDouble(q):0m)) return false;
        // The Summary opening already captured every in-KP component. Compare
        // the complete descendant tree from the shared native family proof,
        // including both endpoints of every edge, not just immediate children.
        var family=children.Select(child=>child.Id).ToHashSet();
        family.Add(id);
        var shown=data.PlanComponents.Where(c=>family.Contains(c.Parent) || family.Contains(c.Id))
            .Take(children.Count+1).OrderBy(c=>c.Id).ToArray();
        if(shown.Length!=children.Count || !shown.Zip(children).All(pair=>pair.First.Id==pair.Second.Id &&
            pair.First.Parent==pair.Second.Parent && pair.First.System==pair.Second.System &&
            pair.First.Procurement is (null or >0) && !pair.First.Fact)) return false;
        var plans=shown.Where(c=>c.Procurement.HasValue).ToDictionary(c=>c.Id,c=>c.Procurement!.Value);
        if(plans.Values.Distinct().Count()!=plans.Count) return false;
        retainedPlans=plans.Count==0?null:plans;
        return true;
    }

    internal static Task<SqlWritePreparedCommand> PrepareCostTabFamilyTextAsync(string connection,
        SqlEstimateIdentityOriginal original,CostSummaryData data,long id,string field,string input,SqlWriteFeedCursor shown,Guid session) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,original.Nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                !checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) || original.Owner.ProtocolEpoch!=shown.ProtocolEpoch ||
                !CostSummaryOrigin.Matches(data,conn,checked((int)original.Owner.ContractId)) ||
                CostTabFamily(original,id,field) is not { } children || !MatchesCostTabFamily(original,data,id,children,out var retainedPlans))
                throw new SqlWriteDependencyException("Изменился исходный снимок комплектующих КП.");
            var family=new ExcelReplacementFamily(Array.AsReadOnly(children),
                ReadExcelReplacementFamily(conn,tx,original.Owner,children,ct,pin:false,unlinked:true,retainedPlans:retainedPlans),retainedPlans);
            var command=CreateCore(original,field,[id],input,Guid.NewGuid(),session,null,costTabRootText:true,family:family);
            command.RequireCostTabFamilyRoot(conn,tx,ct,pin:false);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        },CancellationToken.None);

    private void RequireCostTabFamilyRoot(SqlConnection conn,SqlTransaction tx,
        CancellationToken token,bool pin)
    {
        // Preserve the admitted unlabelled ordinary family route. A KP-tagged
        // family (even without a company) gets the same strict owner/range
        // proof as the company-backed one.
        if(original.Owner.CompanyId is >0 || original.Owner.Form=="kp")
            SqlFinancialGraphCommand.RequireIndependentCompanyRow(conn,tx,original.Owner,selected.Single(),token,
                knownChildren:excelReplacementFamily!.Children.Select(child=>child.Id).ToArray());
        else _=ReadExcelReplacementLeafEvidence(conn,tx,token,pin);
    }

    internal bool MatchesCostTabFamilyRenamePreview(CostSummaryData data,long id) =>
        IsCostTabFamilyText && selected[0]==id && excelReplacementFamily is { } family &&
        MatchesCostTabFamily(original,data,id,family.Children,out var plans) &&
        (family.RetainedPlans is null ? plans is null : plans is not null &&
            plans.Count==family.RetainedPlans.Count && plans.All(pair=>family.RetainedPlans.TryGetValue(pair.Key,out var expected) && expected==pair.Value));
}

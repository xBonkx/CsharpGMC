using Microsoft.Data.SqlClient;
using RestWitness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal bool IsAddressedRestCopyPlanningWork=>restCopyWork is not null;

    // Only the exact native parent series and same completed Summary opening
    // may offer this optional route. The existing full Work writer remains
    // the fallback when the read-only capture cannot establish this proof.
    internal static SqlFinancialGraphCommand? TryPrepareAddressedRestCopyPlanningWork(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal parent,SqlWriteFeedCursor parentCursor,SqlFinancialGraphOriginal tab,SqlWriteFeedCursor tabCursor,
        RestWitness witness,SqlWriteChange selected,string input,Guid operation,Guid session,CancellationToken token)
    {
        if(selected.Target.Entity!=SqlWriteEntity.Position || selected.Target.Id!=witness.Root ||
            selected.Target.Field is not ("work_cost" or "work_sell") || input.Length>32 ||
            !witness.PlanningWorkOpeningMatches(parent,parentCursor,tab,tabCursor,witness.Root,selected.Target.Field) ||
            !tab.Graph.Cells.TryGetValue(selected.Target,out var before) || !before.Equals(selected.Expected))return null;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            var (trimmed,value,native)=PrepareSummaryWorkInput(input);
            if(value is null || !native.Equals(selected.Desired) || before.Equals(native))return null;
            var pair=AddressedRestCopySale.CapturePlanningWork(conn,tx,tab,witness,selected.Target.Field,token);
            if(pair is null || !pair.MatchesPlanningWorkChange(selected))return null;
            var proof=new AddressedRestCopyWork(tab,witness,pair,selected.Target.Field);
            var expected=tab.Graph.ProjectCell(selected);
            return new(tab,expected,operation,session,(connection,transaction,_)=>
            {
                if(!SqlServerCostSummary.WriteSummaryWorkCore(connection,transaction,checked((int)tab.Identity.ContractId),witness.Root,
                    selected.Target.Field,trimmed,value))throw new SqlWriteDependencyException("Addressed linked planning work not applied.");
            },witnesses:[selected],restCopyWork:proof);
        }
        catch(Exception ex) when(!token.IsCancellationRequested && ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    // Pure shape/overlay proof only; this deliberately cannot manufacture a
    // native parent witness or an admitted addressed command. Also used by
    // generic negative/forward/own-inverse shape tests.
    internal static bool IsExactAddressedPlanningWorkChange(SqlFinancialGraphOriginal original,SqlLinkedFinancialGraph.Snapshot expected,
        long root,string field,IReadOnlyList<SqlWriteChange> changes,bool inverse)
    {
        if(field is not ("work_cost" or "work_sell") || original.EstimateCells || original.SummaryLink is not null ||
            !SupportsSummaryWork(original,root,field) || changes is not [var change] ||
            change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,root,field) ||
            change.Expected.Value is not (null or double) || change.Desired.Value is not (null or double) ||
            !inverse && change.Desired.Value is not double || change.Expected.Value is double old && !double.IsFinite(old) ||
            change.Desired.Value is double next && !double.IsFinite(next))return false;
        return SqlLinkedFinancialGraph.IsExactCellChange(original.Graph,expected,change);
    }

    // This typed proof is deliberately separate from AddressedRestCopySale.
    // The pair is a shared native reader only: it does not expose sale/plan DML.
    // Preserve both its complete stage-range UPDLOCK/HOLDLOCK proof and the
    // parent quantity-series native signed/based/absence probe before/terminal.
    private sealed class AddressedRestCopyWork(SqlFinancialGraphOriginal basis,RestWitness parentWitness,
        AddressedRestCopySale pair,string workField)
    {
        private SqlWriteTarget Target=>new(SqlWriteEntity.Position,parentWitness.Root,workField);

        internal bool CanApply(SqlFinancialGraphOriginal original,SqlLinkedFinancialGraph.Snapshot expected,
            IReadOnlyList<SqlWriteChange> changes,bool inverse)
        {
            return ReferenceEquals(basis.Graph,original.Graph) && original.Identity==basis.Identity && original.FixtureNonce==basis.FixtureNonce &&
                pair.Root==parentWitness.Root && pair.Copy==parentWitness.Copy && pair.Field==workField &&
                changes is [var change] && pair.MatchesPlanningWorkChange(change) &&
                IsExactAddressedPlanningWorkChange(original,expected,parentWitness.Root,workField,changes,inverse);
        }

        internal IEnumerable<SqlWriteExpectation> Dependencies(IReadOnlySet<SqlWriteTarget> writes)
        {
            // Pair native operands and parent witness overlap. Deduplicate only
            // identical frozen native evidence, never drop a conflicting value.
            var all=new Dictionary<SqlWriteTarget,SqlWriteValue>();
            foreach(var value in pair.Dependencies(writes).Concat(parentWitness.PlanningWorkDependencies(workField)))
            {
                if(writes.Contains(value.Target))throw Invalid();
                if(all.TryGetValue(value.Target,out var old) && !old.Equals(value.Expected))throw Invalid();
                all[value.Target]=value.Expected;
            }
            return all.Select(kv=>new SqlWriteExpectation(kv.Key,kv.Value));
        }
        internal SqlWriteScopePlan Scope(IReadOnlySet<SqlWriteTarget> writes)
        {
            // Complete native dependencies, negative role fields and exact
            // membership/identity roles. Only the selected root Work scalar
            // is exclusive. No document-wide lock omission without this proof.
            if(writes.Count!=1 || !writes.Contains(Target))throw Invalid();
            var deps=Dependencies(writes).ToArray();
            return new(pair.Scope(writes,deps).Requests.Concat(parentWitness.SharedScopes()),
                estimateColorSelection:false,financialSelection:true);
        }
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx,bool terminal=false)
        {
            pair.RequireCurrent(conn,tx,terminal:terminal);
            if(!basis.Graph.Cells.TryGetValue(Target,out var value) ||
                !parentWitness.CheckNativePlanningWork(conn,tx,workField,value,default))throw Invalid();
        }
        internal AddressedRestCopyWork Advance(SqlLinkedFinancialGraph.Snapshot expected)=>
            new(basis with {Graph=expected},parentWitness,pair.Advance(expected),workField);
        private static SqlWriteDependencyException Invalid()=>new("Addressed linked planning work proof changed.");
    }
}

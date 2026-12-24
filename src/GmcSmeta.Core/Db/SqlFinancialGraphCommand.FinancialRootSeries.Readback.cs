using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal SqlWriteAppliedChange? OwnFinancialRootValue(SqlWriteReceipt receipt,Guid session)
    {
        if(addressedFinancialRoot is not { } proof || session==Guid.Empty ||
            receipt.ClientSessionId!=session || Intent.ClientSessionId!=session ||
            receipt.OperationId!=Intent.OperationId || receipt.RequestFingerprint!=Intent.RequestFingerprint ||
            receipt.GeneratedIdentity is not null || Intent.AtomicGroupId is not null ||
            receipt.Changes.Count!=2 || Intent.Changes.Count!=2)return null;
        for(int i=0;i<receipt.Changes.Count;i++)
        {
            var a=receipt.Changes[i];var w=Intent.Changes[i];
            if(a.Target!=w.Target || !a.Before.Equals(w.Expected) || !a.After.Equals(w.Desired))return null;
        }
        var target=new SqlWriteTarget(SqlWriteEntity.Position,proof.Position,proof.Field);
        var map=new SqlWriteTarget(SqlWriteEntity.Position,proof.Position,"formulas");
        var amount=receipt.Changes.SingleOrDefault(c=>c.Target==target);
        var formula=receipt.Changes.SingleOrDefault(c=>c.Target==map);
        return amount is not null && formula is not null &&
            (proof.Field=="qty" ? !amount.Before.Equals(amount.After) || !formula.Before.Equals(formula.After) :
                !amount.Before.Equals(amount.After) && formula.Before.Equals(formula.After)) ? amount:null;
    }

    private static bool ExactFinancialRootChain(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,Guid session,
        [NotNullWhen(true)] out SqlFinancialGraphCommand? last)
    {
        last=null;
        if(writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || session==Guid.Empty)return false;
        var first=writes[0].Command;
        if(first.financialRootSeries is not { } series || first.original.Identity!=displayed.Identity ||
            first.FixtureNonce!=displayed.FixtureNonce || !SqlLinkedFinancialGraph.Same(first.original.Graph,displayed.Graph))return false;
        var visited=ImmutableHashSet<long>.Empty;
        var graph=first.original.Graph;
        foreach(var (command,receipt) in writes)
        {
            if(command.inverse || !ReferenceEquals(command.financialRootSeries,series) ||
                command.financialRootRows is not { } roots || command.addressedFinancialRoot is not { } proof ||
                visited.Contains(proof.Position) || roots.Count!=visited.Count+1 || !visited.IsSubsetOf(roots) ||
                !roots.Contains(proof.Position) || command.original.Identity!=displayed.Identity ||
                command.FixtureNonce!=displayed.FixtureNonce || command.Intent.ProtocolEpoch!=displayed.Identity.ProtocolEpoch ||
                !ReferenceEquals(command.original.Graph,graph) || command.OwnFinancialRootValue(receipt,session) is null)return false;
            visited=roots;graph=command.expected;last=command;
        }
        return last is not null;
    }

    private static bool OwnPage(SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes)=>
        currentCursor.Version==page.Cursor.Version && currentCursor.IsCompletedContinuationOf(page.Cursor) &&
        page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true,
            ownedQtyMaps:writes.Where(w=>w.Command.addressedFinancialRoot?.Field=="qty")
                .Select(w=>new SqlWriteTarget(SqlWriteEntity.Position,w.Command.addressedFinancialRoot!.Position,"formulas")).ToHashSet());

    internal static SqlFinancialGraphOriginal? AfterOwnFinancialRootSeries(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> currentOperands,Guid session,SqlWriteFeedCursor floor,
        SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor,Func<bool> termsCurrent,
        Func<IReadOnlyList<(long Position,long Procurement)>,bool> currentRoots)
    {
        if(floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch || currentOperands.Count!=writes.Count ||
            !ExactFinancialRootChain(displayed,writes,session,out var last) ||
            !OwnPage(floor,page,currentCursor,writes))return null;
        var roots=new List<(long Position,long Procurement)>(writes.Count);
        foreach(var (command,receipt) in writes)
        {
            var proof=command.addressedFinancialRoot!;
            if(!currentOperands.TryGetValue(proof.Position,out var row) ||
                !proof.Advance(command.expected).MatchesNative(row) ||
                !AddressedFinancialRoot.MatchesGraph(last.Original with {Graph=last.ExpectedGraph},row))return null;
            roots.Add((proof.Position,proof.Row.ProcurementId!.Value));
        }
        if(!termsCurrent() || !currentRoots(roots))return null;
        // Exact full calculation is already owned by the command chain; the
        // display reader still owns actual rows and visible canonical totals.
        return displayed with {Graph=last.ExpectedGraph};
    }

    // Same native Snapshot as the single batched operand reader. Reuse the
    // existing batched retained-procurement independent-root guard (including
    // no stages/children/acts/shipments/movements, NULL fact and ordinary area).
    internal static SqlFinancialGraphOriginal? ReadOwnFinancialRootSeries(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> currentOperands,Guid session,SqlWriteFeedCursor floor,
        SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor,CancellationToken token=default)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            bool Roots(IReadOnlyList<(long Position,long Procurement)> roots)
            {
                var targets=roots.Select(r=>
                {
                    var id=currentOperands[r.Position].Sale.Identity;
                    return new SummaryPlanClearTarget(new(r.Position,id.SystemId,id.Name.Value as string??"",id.Unit.Value as string??""),r.Procurement);
                }).ToArray();
                RequireIndependentExchangeRows(conn,tx,displayed.Identity,roots.Select(r=>r.Position).ToArray(),
                    standalone:false,token:token,snapshot:true,planFacts:targets);
                return true;
            }
            return AfterOwnFinancialRootSeries(displayed,writes,currentOperands,session,floor,page,currentCursor,
                ()=>SqlLinkedFinancialGraph.LiteralTermsCurrent(conn,tx,displayed.Graph,token),Roots);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or ArgumentException or OverflowException)
        {return null;}
    }

    // Full native fallback after the same separately verified operands and
    // range/term proof. Never use an equal terminal graph alone as a receipt.
    internal static bool MatchesFinancialRootSeries(SqlFinancialGraphOriginal displayed,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,SqlFinancialGraphOriginal current,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor currentCursor)=>
        floor.ProtocolEpoch==displayed.Identity.ProtocolEpoch &&
        ExactFinancialRootChain(displayed,writes,session,out var last) && OwnPage(floor,page,currentCursor,writes) &&
        current.Identity==displayed.Identity && current.FixtureNonce==displayed.FixtureNonce &&
        SqlLinkedFinancialGraph.Same(last.ExpectedGraph,current.Graph);

    // One exact native readback for individual forward/inverse history. Caller
    // must supply the actual current operand from this Snapshot, not display.
    internal bool MatchesAddressedFinancialRootReceipt(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal current,SqlMaterialMarkupOriginal operand,SqlWriteReceipt receipt,Guid session,
        CancellationToken token=default)
    {
        if(addressedFinancialRoot is not { } proof || OwnFinancialRootValue(receipt,session) is null ||
            current.Identity!=original.Identity || current.FixtureNonce!=FixtureNonce ||
            !proof.Advance(expected).MatchesNative(operand) || !AddressedFinancialRoot.MatchesGraph(current,operand))return false;
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        try
        {
            RequireIndependentCompanyRow(conn,tx,current.Identity,proof.Position,token,retainedRootPlan:operand.ProcurementId);
            return true;
        }
        catch(SqlWriteDependencyException){return false;}
    }
}

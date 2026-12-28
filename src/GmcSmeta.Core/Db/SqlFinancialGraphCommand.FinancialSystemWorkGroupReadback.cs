using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // Existing complete System/Same Work commands or one real physical
    // markup receipt. Reuse exact native selection and work-range decoders
    // inside the same Snapshot. A serial group retains every actual receipt;
    // only its terminal postimage can be checked against native SQL now.
    internal static FinancialIdentityLabelsRead? ReadOwnFinancialSystemWorkGroups(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,FinancialRootSeries series,SqlEstimateIdentityOriginal source,
        IReadOnlyList<(SqlPurchasePriceKeyCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> actualRows,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CancellationToken token,
        SqlFinancialGraphOriginal parentOriginal,FinancialRootSeries parentSeries,Action<string>? refusal=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        return AfterOwnFinancialSystemWorkGroups(displayed,series,source,writes,actualRows,operands,
            session,floor,page,cursor,parentOriginal,parentSeries,graph=>CurrentFinancialRootTerms(conn,tx,graph,token),
            (command,receipt)=>command.MatchesSummaryWorkReadback(conn,tx,receipt,token,out _),refusal);
    }

    internal static FinancialIdentityLabelsRead? AfterOwnFinancialSystemWorkGroups(SqlFinancialGraphOriginal displayed,FinancialRootSeries series,
        SqlEstimateIdentityOriginal source,IReadOnlyList<(SqlPurchasePriceKeyCommand Command,SqlWriteReceipt Receipt)> writes,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> actualRows,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
        SqlFinancialGraphOriginal parentOriginal,FinancialRootSeries parentSeries,Func<SqlLinkedFinancialGraph.Snapshot,bool> termsCurrent,
        Func<SqlPurchasePriceKeyCommand,SqlWriteReceipt,bool> currentGroup,Action<string>? refusal=null)
    {
        FinancialIdentityLabelsRead? Refused(string stage){try{refusal?.Invoke(stage);}catch{/* Diagnostics cannot change readback. */}return null;}
        var phase="owner";
        if(displayed.EstimateCells || !parentOriginal.EstimateCells || !source.EstimateCells ||
            !IsIndependentCompanyQuantityOwner(displayed.Identity) || displayed.Identity!=source.Owner || displayed.Identity!=parentOriginal.Identity ||
            displayed.FixtureNonce!=source.Nonce || displayed.FixtureNonce!=parentOriginal.FixtureNonce || displayed.SummaryLink is not null ||
            parentOriginal.SummaryLink is not null || displayed.Graph.HasOtherContract || parentOriginal.Graph.HasOtherContract ||
            !SqlLinkedFinancialGraph.Same(parentOriginal.Graph,displayed.Graph) || floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch ||
            !cursor.IsSameCompletedCheckpoint(page.Cursor))return Refused(phase);
        try
        {
            phase="receipt";
            var commands=writes.Select(w=>w.Command).ToArray();
            if(SqlPurchasePriceKeyCommand.IndependentCompanySystemWorkSparseCohorts(commands) is not {} cohorts ||
                commands.Any(command=>command.IndependentGroupOwner!=displayed.Identity || command.FixtureNonce!=displayed.FixtureNonce ||
                    command.Intent.ProtocolEpoch!=floor.ProtocolEpoch || !command.MatchesCompanySystemWorkSparseSelector(source)) ||
                writes.Any(w=>!w.Command.MatchesCompanySystemWorkSparseReceipt(w.Receipt,session)))return Refused(phase);
            var terminals=cohorts.Select(c=>c[^1]).ToHashSet();
            var ids=commands.SelectMany(command=>command.PositionIds).ToHashSet();
            if(ids.Count!=terminals.Sum(c=>c.Intent.Changes.Count) || !ids.SetEquals(actualRows.Keys) ||
                !ids.SetEquals(operands.Keys))return Refused("members");
            phase="feed";
            if(!page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true))return Refused(phase);
            var graph=displayed.Graph;
            var effects=new Dictionary<long,(SqlWriteAppliedChange Rate,SqlWriteAppliedChange Map)>(ids.Count);
            var openingOnly=new Dictionary<long,SqlMaterialMarkupOriginal>();
            var native=new Dictionary<(long,string),SqlScopedNumericCell>(ids.Count);
            foreach(var (command,receipt) in writes)
            {
                var field=SqlPositionNumericPolicy.Column(command.Field);
                bool terminalCommand=terminals.Contains(command);
                foreach(var delta in receipt.Changes)
                {
                    phase="native_operand";
                    var id=delta.Target.Id;
                    if(delta.Target!=new SqlWriteTarget(SqlWriteEntity.Position,id,field) || !ids.Contains(id) ||
                        !source.Rows.TryGetValue(id,out var prior) || actualRows[id]!=prior || SqlEstimateIdentityOriginal.Summary(prior) ||
                        !graph.Cells.TryGetValue(delta.Target,out var old) || !old.Equals(delta.Before))return Refused(phase);
                    var actual=operands[id];var work=AddressedFinancialRoot.Operand(actual,field);
                    if(actual.PositionId!=id || actual.WorkCost is null || actual.WorkSell is null || actual.Quantity is null ||
                        !prior.Quantity.Equals(actual.Quantity) || !prior.Formulas.Equals(actual.Plan.Formulas) ||
                        work is null || terminalCommand && !work.Equals(delta.After))return Refused(phase);
                    // For a historical receipt substitute only its own
                    // confirmed Work field into the terminal native operand.
                    // Every other native price, opposite Work, fact and map
                    // must match both graph images unchanged.
                    var opening=field=="work_cost"?actual with{WorkCost=delta.Before}:actual with{WorkSell=delta.Before};
                    var after=terminalCommand?actual:field=="work_cost"?actual with{WorkCost=delta.After}:actual with{WorkSell=delta.After};
                    var next=graph.ProjectCell(new(delta.Target,delta.Before,delta.After));
                    if(!AddressedFinancialRoot.MatchesSystemWorkGroupGraph(displayed with{Graph=graph},opening,prior.Outside is null) ||
                        !AddressedFinancialRoot.MatchesSystemWorkGroupGraph(displayed with{Graph=next},after,prior.Outside is null))return Refused(phase);
                    var raw=actual.Plan.Formulas;
                    var map=new SqlWriteAppliedChange(new(SqlWriteEntity.Position,id,"formulas"),raw,raw);
                    if(effects.TryGetValue(id,out var previous))
                    {
                        // Only the validated same-field cohort may replace
                        // this local graph effect, never an actual receipt.
                        if(previous.Rate.Target!=delta.Target || !previous.Rate.After.Equals(delta.Before) ||
                            !previous.Map.After.Equals(raw))return Refused("members");
                        effects[id]=(new(delta.Target,previous.Rate.Before,delta.After),map);
                    }
                    else effects.Add(id,(delta,map));
                    if(terminalCommand)
                    {
                        var identity=actual.Sale.Identity.WithNumericOwner(source.Owner);
                        if(!native.TryAdd((id,field),new(identity,command.Field,work,SqlWriteValue.From(null))) ||
                            command.HasMarkupCostDependency && !native.TryAdd((id,"work_cost"),
                                new(identity,SqlPositionNumericField.WorkCost,actual.WorkCost,SqlWriteValue.From(null))))return Refused("members");
                    }
                    // If one root role was missing, retain exactly the
                    // opening operand from the first confirmed receipt.
                    if(!series.Operands.ContainsKey(id) || !parentSeries.Operands.ContainsKey(id))openingOnly.TryAdd(id,opening);
                    graph=next;
                }
                phase="current_group";
                if(terminalCommand && !command.MatchesOwnedReadback(receipt,native))return Refused(phase);
            }
            // Every actual receipt was checked against the exact own feed;
            // current native range belongs to the terminal selector only.
            if(writes.Any(w=>terminals.Contains(w.Command) && !currentGroup(w.Command,w.Receipt)) || !termsCurrent(graph))return Refused(phase);
            var terminal=displayed with{Graph=graph};var parentTerminal=parentOriginal with{Graph=graph};
            // Reuse the common exact group operand reducer. Absent scalar
            // roles stay absent; retained roles must match all prior and
            // terminal native operands, including an unchanged invoice fact.
            var groupOnly=openingOnly.Keys.ToHashSet();
            phase="writer_root";
            if(series.AdvanceOwnMaterialGroups(displayed,terminal,effects,operands,refusal,groupOnlyMissingRoles:groupOnly,systemWork:true) is not {} roots)return Refused(phase);
            phase="parent_root";
            if(parentSeries.AdvanceOwnMaterialGroups(parentOriginal,parentTerminal,effects,operands,refusal,groupOnlyMissingRoles:groupOnly,systemWork:true) is not {} parentRoots)return Refused(phase);
            return new(terminal,source,roots,writes.Select(w=>w.Receipt.OperationId).ToHashSet(),parentTerminal,parentRoots)
            {
                GroupOnlyOpening=openingOnly.Count==0?null:new System.Collections.ObjectModel.ReadOnlyDictionary<long,SqlMaterialMarkupOriginal>(openingOnly)
            };
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or InvalidOperationException or ArgumentException or OverflowException)
        {return Refused(phase+"_exception");}
    }
}

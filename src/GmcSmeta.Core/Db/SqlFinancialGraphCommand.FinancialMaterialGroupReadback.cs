using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // Same native group adapter and one exact terminal Snapshot for КП and
    // the cost tabs. The complete own feed proves that neither membership
    // nor unrelated rows changed; only the selected typed roots are reread.
    internal static FinancialIdentityLabelsRead? ReadOwnFinancialMaterialGroups(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal displayed,FinancialRootSeries series,SqlEstimateIdentityOriginal source,
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> actualRows,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CancellationToken token,
        SqlFinancialGraphOriginal? parentOriginal=null,FinancialRootSeries? parentSeries=null,bool allowNumbers=false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        return AfterOwnFinancialMaterialGroups(displayed,series,source,window,actualRows,operands,session,floor,page,cursor,
            graph=>CurrentFinancialRootTerms(conn,tx,graph,token),
            roots=>RequireCurrentFinancialRootRanges(conn,tx,displayed,operands,roots,token),parentOriginal,parentSeries,allowNumbers);
    }

    internal static FinancialIdentityLabelsRead? AfterOwnFinancialMaterialGroups(SqlFinancialGraphOriginal displayed,
        FinancialRootSeries series,SqlEstimateIdentityOriginal source,IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> actualRows,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
        Func<SqlLinkedFinancialGraph.Snapshot,bool> termsCurrent,Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots,
        SqlFinancialGraphOriginal? parentOriginal=null,FinancialRootSeries? parentSeries=null,bool allowNumbers=false)
    {
        if(session==Guid.Empty || window.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            actualRows.Count<(allowNumbers?1:2) || actualRows.Count>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers || operands.Count!=actualRows.Count ||
            displayed.Identity!=source.Owner || displayed.FixtureNonce!=source.Nonce || !source.EstimateCells ||
            !IsIndependentCompanyQuantityOwner(displayed.Identity) || displayed.SummaryLink is not null || displayed.Graph.HasOtherContract ||
            floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch || !cursor.IsSameCompletedCheckpoint(page.Cursor) ||
            (parentOriginal is null)!=(parentSeries is null))return null;
        try
        {
            var writes=new List<(SqlPurchasePriceKeyCommand Command,SqlWriteReceipt Receipt)>(window.Count);
            var numbers=new List<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>();
            var ids=new HashSet<long>();var operations=new HashSet<Guid>();var numericIds=new List<long>();
            foreach(var (adapter,receipt) in window)
            {
                if(!operations.Add(receipt.OperationId))return null;
                if(adapter is SqlPurchasePriceKeyCommand command && command.MatchesCompanyMaterialGroupSparseReceipt(receipt,session) &&
                    command.FixtureNonce==displayed.FixtureNonce && command.Intent.ProtocolEpoch==floor.ProtocolEpoch &&
                    command.MatchesCompanyMaterialGroupSparseSelector(source))
                {
                    if(command.PositionIds.Any(id=>!ids.Add(id)))return null;
                    writes.Add((command,receipt));
                }
                else if(allowNumbers && adapter is SqlFinancialGraphCommand number && ReferenceEquals(number.financialRootSeries,series) &&
                    number.OwnFinancialRootValue(receipt,session) is {} scalar && ids.Add(scalar.Target.Id))
                {numbers.Add((number,receipt));numericIds.Add(scalar.Target.Id);}
                else return null;
            }
            var commands=writes.Select(w=>w.Command).ToArray();
            if(writes.Count==0 && (!allowNumbers || numbers.Count==0) || ids.Count!=actualRows.Count ||
                !ids.SetEquals(actualRows.Keys) || !ids.SetEquals(operands.Keys) ||
                writes.Count!=0 && (displayed.EstimateCells ? !SqlPurchasePriceKeyCommand.IndependentEstimateGroupSeries(commands) ||
                    commands.Any(c=>!c.IsCompanyEstimateMaterialGroup) : commands.Any(c=>c.IsCompanyEstimateMaterialGroup) ||
                    SqlPurchasePriceKeyCommand.IndependentSummaryGroupCohorts(commands,includeOrderedMaterialPrices:true) is null) ||
                !OwnPage(floor,page,cursor,numbers,window.Select(w=>w.Receipt).ToArray(),materialGroups:writes.Count==0?null:writes))return null;
            if(numbers.Count!=0)
            {
                var groupScopes=commands.Select(c=>c.PrepareScope(c.Intent)).ToArray();
                if(numbers.Any(n=>groupScopes.Any(scope=>scope.ConflictsWith(n.Command.PrepareScope(n.Command.Intent)))))return null;
            }
            // Group and scalar roots are disjoint. Retain the actual numeric
            // command chain's graph (regardless of interleaving in the real
            // feed), then patch only the separately proved group members.
            var scalarOperands=numericIds.ToDictionary(id=>id,id=>operands[id]);
            var groupOperands=commands.SelectMany(c=>c.PositionIds).ToDictionary(id=>id,id=>operands[id]);
            var numericGraph=displayed.Graph;var numericIdentity=source;
            if(numbers.Count!=0)
            {
                if(!ExactFinancialRootChain(displayed,numbers,session,out var last) ||
                    !FinancialRootTerminalMatches(last,scalarOperands) ||
                    AdvanceIdentityRootNumbers(source,numbers,actualRows,scalarOperands,session) is not {} advanced)return null;
                numericGraph=last.ExpectedGraph;numericIdentity=advanced;
            }
            var graph=numericGraph;
            var effects=new Dictionary<long,(SqlWriteAppliedChange Rate,SqlWriteAppliedChange Map)>(ids.Count);
            var rates=new List<(SqlEstimateIdentityOriginal.Row Native,SqlWriteAppliedChange? Quantity,SqlMaterialMarkupOriginal Operand,
                IReadOnlyList<SqlWriteAppliedChange> Rates,SqlWriteAppliedChange Formulas)>(ids.Count);
            // Logical formula keys in the group receipt are projected with the
            // very same patch used by the physical writer; require exact raw
            // native JSON, never accept a rounded or partial terminal display.
            foreach(var (command,receipt) in writes)
            {
                var field=SqlPositionNumericPolicy.Column(command.Field);
                var native=new Dictionary<(long,string),SqlScopedNumericCell>();
                for(int i=0;i<receipt.Changes.Count;i+=2)
                {
                    var key=receipt.Changes[i];var rate=receipt.Changes[i+1];var id=rate.Target.Id;
                    if(!ids.Contains(id) || !actualRows.TryGetValue(id,out var row) || !operands.TryGetValue(id,out var actual) ||
                        rate.Target!=new SqlWriteTarget(SqlWriteEntity.Position,id,field) ||
                        key.Target!=new SqlWriteTarget(SqlWriteEntity.Position,id,SqlPositionNumericPolicy.FormulaTarget(command.Field)) ||
                        rate.After.Value is not double amount || !double.IsFinite(amount) ||
                        field=="purchase_price" && actual.Fact.Value is not null ||
                        row.Manual.Value is not null || SqlEstimateIdentityOriginal.Summary(row) ||
                        !row.Quantity.Equals(actual.Quantity) || !graph.Cells.TryGetValue(rate.Target,out var before) || !before.Equals(rate.Before))return null;
                    var rawTarget=new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas");
                    if(!graph.Cells.TryGetValue(rawTarget,out var raw))return null;
                    var next=SqlFormulaKeyEvidence.Patch(raw,field,key.Before,key.After);
                    if(!row.Formulas.Equals(next) || !actual.Plan.Formulas.Equals(next) || !actual.Sale.Formulas.Equals(next))return null;
                    var map=new SqlWriteAppliedChange(rawTarget,raw,next);
                    if(!effects.TryAdd(id,(rate,map)))return null;
                    graph=graph.ProjectCells([new(rate.Target,rate.Before,rate.After),new(map.Target,map.Before,map.After)]);
                    rates.Add((row,null,actual,[rate],map));
                    var operand=actual.Target(field=="price");
                    // The native row is bound to the exact current company
                    // range below. Keep this numeric owner private to the
                    // group receipt proof, never the public KP cell map.
                    var cell=new SqlScopedNumericCell(operand.Identity.WithNumericOwner(source.Owner),command.Field,
                        operand.Price,operand.FormulaEvidence){GroupMaterialPriceOnly=true};
                    if(!native.TryAdd((id,field),cell))return null;
                }
                if(!command.MatchesOwnedReadback(receipt,native))return null;
            }
            var identity=rates.Count==0?numericIdentity:numericIdentity.AfterOwnFinancialRootRates(source.Nonce,source.Owner,rates);
            if(identity is null || commands.Any(c=>!c.MatchesCompanyMaterialGroupSparseSelector(identity,terminal:true)))return null;
            FinancialRootSeries? Advance(FinancialRootSeries retained,SqlFinancialGraphOriginal original,SqlFinancialGraphOriginal terminal)
            {
                var beforeGroups=original;
                if(numbers.Count!=0)
                {
                    foreach(var (id,actual) in scalarOperands)
                        if(!retained.Operands.TryGetValue(id,out var prior) ||
                            prior.Quantity is not null && actual.Quantity is null || prior.WorkCost is not null && actual.WorkCost is null ||
                            prior.WorkSell is not null && actual.WorkSell is null || prior.WorkPrice is not null && actual.WorkPrice is null)return null;
                    beforeGroups=effects.Count==0?terminal:original with{Graph=numericGraph};
                    if(retained.AdvanceOwn(beforeGroups,numbers,scalarOperands,session) is not {} advanced)return null;
                    retained=advanced;
                }
                return effects.Count==0?retained:retained.AdvanceOwnMaterialGroups(beforeGroups,terminal,effects,groupOperands);
            }
            var terminal=displayed with {Graph=graph};
            if(Advance(series,displayed,terminal) is not {} roots)return null;
            var parentTerminal=terminal;var parentRoots=roots;
            if(parentOriginal is not null && (!ReferenceEquals(parentOriginal,displayed) || !ReferenceEquals(parentSeries,series)))
            {
                if(parentOriginal.Identity!=displayed.Identity || parentOriginal.FixtureNonce!=displayed.FixtureNonce ||
                    parentOriginal.SummaryLink is not null || parentOriginal.Graph.HasOtherContract ||
                    !SqlLinkedFinancialGraph.Same(parentOriginal.Graph,displayed.Graph))return null;
                parentTerminal=parentOriginal with {Graph=graph};
                if(Advance(parentSeries!,parentOriginal,parentTerminal) is not {} retained)return null;
                parentRoots=retained;
            }
            var selected=ids.Select(id=>(Position:id,Procurement:operands[id].ProcurementId)).ToArray();
            return termsCurrent(graph) && currentRoots(selected)?new(terminal,identity,roots,operations,parentTerminal,parentRoots):null;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or InvalidOperationException or ArgumentException or OverflowException)
        {return null;}
    }
}

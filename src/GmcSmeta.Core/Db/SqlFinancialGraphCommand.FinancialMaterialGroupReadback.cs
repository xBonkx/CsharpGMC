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
        SqlFinancialGraphOriginal? parentOriginal=null,FinancialRootSeries? parentSeries=null,bool allowNumbers=false,Action<string>? refusal=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        return AfterOwnFinancialMaterialGroups(displayed,series,source,window,actualRows,operands,session,floor,page,cursor,
            graph=>CurrentFinancialRootTerms(conn,tx,graph,token),
            roots=>RequireCurrentFinancialRootRanges(conn,tx,displayed,operands,roots,token),parentOriginal,parentSeries,allowNumbers,refusal,
            groupOnly=>RequireCurrentMaterialGroupOnlyRanges(conn,tx,displayed.Identity,operands,groupOnly,token));
    }

    // Reuse the exact existing independent material-group original reader,
    // not the stricter scalar CompanyQuantity range, for raw NULL membership.
    // It owns the terminal rate/key and verifies incoming edges, history,
    // schema, native owner and plan-fact exclusion in the same Snapshot.
    private static bool RequireCurrentMaterialGroupOnlyRanges(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,IReadOnlyList<(long Position,SqlPositionNumericField Field)> selected,
        CancellationToken token)
    {
        if(selected.Count is <1 or >SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers ||
            selected.Select(s=>s.Position).Distinct().Count()!=selected.Count)return false;
        var native=SqlPlainPositionRead.ReadIndependentMaterialPrices(conn,tx,selected.Select(s=>(owner.ContractId,s.Position)).ToArray(),
            new SqlFeedProjectionBudget(),token,owner).ToDictionary(r=>(r.PositionId,r.Field));
        foreach(var (id,field) in selected)
        {
            if(!operands.TryGetValue(id,out var actual) || !native.TryGetValue((id,field),out var fresh))return false;
            var retained=actual.Target(field==SqlPositionNumericField.SalePrice);
            if(!SqlPlainPositionRead.SameIdentity(retained.Identity.WithNumericOwner(owner),fresh.Identity) ||
                retained.Identity.ContractName!=fresh.Identity.ContractName || retained.Identity.SystemName!=fresh.Identity.SystemName ||
                !retained.Price.Equals(fresh.Price) || !retained.Formulas.Equals(fresh.Formulas))return false;
        }
        return true;
    }

    internal static FinancialIdentityLabelsRead? AfterOwnFinancialMaterialGroups(SqlFinancialGraphOriginal displayed,
        FinancialRootSeries series,SqlEstimateIdentityOriginal source,IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> window,
        IReadOnlyDictionary<long,SqlEstimateIdentityOriginal.Row> actualRows,IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> operands,
        Guid session,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,
        Func<SqlLinkedFinancialGraph.Snapshot,bool> termsCurrent,Func<IReadOnlyList<(long Position,long? Procurement)>,bool> currentRoots,
        SqlFinancialGraphOriginal? parentOriginal=null,FinancialRootSeries? parentSeries=null,bool allowNumbers=false,Action<string>? refusal=null,
        Func<IReadOnlyList<(long Position,SqlPositionNumericField Field)>,bool>? currentGroupOnlyRoots=null)
    {
        // Fixed classification only: never expose native IDs, text, values,
        // SQL, exception messages or other user data in the live audit.
        FinancialIdentityLabelsRead? Refused(string stage){try{refusal?.Invoke(stage);}catch{/* Diagnostics cannot change the readback. */}return null;}
        var phase="owner";
        if(session==Guid.Empty || window.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            actualRows.Count<(allowNumbers?1:2) || actualRows.Count>SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers || operands.Count!=actualRows.Count ||
            displayed.Identity!=source.Owner || displayed.FixtureNonce!=source.Nonce || !source.EstimateCells ||
            !IsIndependentCompanyQuantityOwner(displayed.Identity) || displayed.SummaryLink is not null || displayed.Graph.HasOtherContract ||
            floor.ProtocolEpoch!=displayed.Identity.ProtocolEpoch || !cursor.IsSameCompletedCheckpoint(page.Cursor) ||
            (parentOriginal is null)!=(parentSeries is null))return Refused("owner");
        try
        {
            var writes=new List<(SqlPurchasePriceKeyCommand Command,SqlWriteReceipt Receipt)>(window.Count);
            var numbers=new List<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)>();
            var ids=new HashSet<long>();var operations=new HashSet<Guid>();var numericIds=new List<long>();
            phase="receipt";
            foreach(var (adapter,receipt) in window)
            {
                phase="receipt";
                if(!operations.Add(receipt.OperationId))return Refused("duplicate_receipt");
                if(adapter is SqlPurchasePriceKeyCommand command)
                {
                    if(!command.MatchesCompanyMaterialGroupSparseReceipt(receipt,session))
                        return Refused(receipt.Changes.Count>0 && receipt.Changes.All(c=>c.Before.Equals(c.After))?"receipt_no_effect":"group_receipt");
                    if(command.FixtureNonce!=displayed.FixtureNonce || command.Intent.ProtocolEpoch!=floor.ProtocolEpoch)return Refused("group_owner");
                    writes.Add((command,receipt));
                }
                else if(allowNumbers && adapter is SqlFinancialGraphCommand number)
                {
                    if(!ReferenceEquals(number.financialRootSeries,series) || number.OwnFinancialRootValue(receipt,session) is not {} scalar)
                        return Refused("scalar_receipt");
                    if(!ids.Add(scalar.Target.Id))return Refused("overlap");
                    numbers.Add((number,receipt));numericIds.Add(scalar.Target.Id);
                }
                else return Refused("adapter");
            }
            var commands=writes.Select(w=>w.Command).ToArray();
            if(writes.Count==0 && (!allowNumbers || numbers.Count==0))return Refused("members");
            phase="cohort";
            var cohorts=writes.Count==0?Array.Empty<SqlPurchasePriceKeyCommand[]>():
                SqlPurchasePriceKeyCommand.IndependentCompanyMaterialGroupSparseCohorts(commands);
            if(cohorts is null || commands.Any(c=>c.IsCompanyEstimateMaterialGroup!=displayed.EstimateCells) ||
                !displayed.EstimateCells && numbers.Count!=0 && cohorts.Any(c=>c.Length>1))return Refused("cohort");
            var terminalCommands=cohorts.Select(c=>c[^1]).ToHashSet();
            phase="opening_selector";
            foreach(var cohort in cohorts)
            {
                if(!cohort[0].MatchesCompanyMaterialGroupSparseSelector(source))return Refused("opening_selector");
                if(cohort[0].PositionIds.Any(id=>!ids.Add(id)))return Refused("overlap");
            }
            if(ids.Count!=actualRows.Count || !ids.SetEquals(actualRows.Keys) || !ids.SetEquals(operands.Keys))return Refused("members");
            phase="feed";
            if(!OwnPage(floor,page,cursor,numbers,window.Select(w=>w.Receipt).ToArray(),materialGroups:writes.Count==0?null:writes))
                return Refused(page.HasSilentJournalEntries?"feed_silent":page.Notifications.Any(n=>n.ClientSessionId!=session)?"feed_peer":
                    page.Notifications.Count!=window.Count?"feed_count":"feed_order_shape");
            if(numbers.Count!=0)
            {
                phase="scope";
                var groupScopes=commands.Select(c=>c.PrepareScope(c.Intent)).ToArray();
                if(numbers.Any(n=>groupScopes.Any(scope=>scope.ConflictsWith(n.Command.PrepareScope(n.Command.Intent)))))return Refused("scope");
            }
            // Group and scalar roots are disjoint. Retain the actual numeric
            // command chain's graph (regardless of interleaving in the real
            // feed), then patch only the separately proved group members.
            var scalarOperands=numericIds.ToDictionary(id=>id,id=>operands[id]);
            var groupOperands=cohorts.SelectMany(c=>c[0].PositionIds).ToDictionary(id=>id,id=>operands[id]);
            var numericGraph=displayed.Graph;var numericIdentity=source;
            if(numbers.Count!=0)
            {
                phase="scalar_chain";
                if(!ExactFinancialRootChain(displayed,numbers,session,out var last))return Refused("scalar_chain");
                if(!FinancialRootTerminalMatches(last,scalarOperands))return Refused("scalar_terminal");
                if(AdvanceIdentityRootNumbers(source,numbers,actualRows,scalarOperands,session) is not {} advanced)return Refused("scalar_identity");
                numericGraph=last.ExpectedGraph;numericIdentity=advanced;
            }
            var graph=numericGraph;
            var effects=new Dictionary<long,(SqlWriteAppliedChange Rate,SqlWriteAppliedChange Map)>(ids.Count);
            var nullOutside=new Dictionary<long,SqlPositionNumericField>();
            var groupOnlyOpening=new Dictionary<long,SqlMaterialMarkupOriginal>();
            var parentFactSales=new HashSet<long>();
            var rates=new List<(SqlEstimateIdentityOriginal.Row Native,SqlWriteAppliedChange? Quantity,SqlMaterialMarkupOriginal Operand,
                IReadOnlyList<SqlWriteAppliedChange> Rates,SqlWriteAppliedChange Formulas)>(ids.Count);
            // Logical formula keys in the group receipt are projected with the
            // very same patch used by the physical writer; require exact raw
            // native JSON, never accept a rounded or partial terminal display.
            foreach(var (command,receipt) in writes)
            {
                var field=SqlPositionNumericPolicy.Column(command.Field);var terminalCommand=terminalCommands.Contains(command);
                var native=new Dictionary<(long,string),SqlScopedNumericCell>();
                for(int i=0;i<receipt.Changes.Count;i+=2)
                {
                    var key=receipt.Changes[i];var rate=receipt.Changes[i+1];var id=rate.Target.Id;
                    phase="rate_shape";
                    if(!ids.Contains(id) || !actualRows.TryGetValue(id,out var row) || !operands.TryGetValue(id,out var actual) ||
                        rate.Target!=new SqlWriteTarget(SqlWriteEntity.Position,id,field) ||
                        key.Target!=new SqlWriteTarget(SqlWriteEntity.Position,id,SqlPositionNumericPolicy.FormulaTarget(command.Field)) ||
                        !(rate.After.Value is double amount && double.IsFinite(amount) ||
                            rate.After.Value is null && key.After.Value is null &&
                            (field=="purchase_price" || command.IsCompanyEstimateMaterialGroup)))return Refused("rate_shape");
                    if(field=="purchase_price" && actual.Fact.Value is not null)return Refused("plan_fact");
                    if(SqlEstimateIdentityOriginal.Summary(row))return Refused("area_summary");
                    // A plain retained manual area is unrelated to a material
                    // price. The writer admits it, and its exact raw area and
                    // extras must be unchanged in the same native identity.
                    if(!source.Rows.TryGetValue(id,out var opening) || !row.Manual.Equals(opening.Manual) || !row.Extra.Equals(opening.Extra))
                        return Refused("area_changed");
                    if(!row.Quantity.Equals(actual.Quantity))return Refused("quantity");
                    if(!graph.Cells.TryGetValue(rate.Target,out var before) || !before.Equals(rate.Before))return Refused("opening_value");
                    var rawTarget=new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas");
                    phase="opening_map";
                    if(!graph.Cells.TryGetValue(rawTarget,out var raw))return Refused("opening_map");
                    var next=SqlFormulaKeyEvidence.Patch(raw,field,key.Before,key.After);
                    if(terminalCommand && (!row.Formulas.Equals(next) || !actual.Plan.Formulas.Equals(next) || !actual.Sale.Formulas.Equals(next)))return Refused("terminal_map");
                    var map=new SqlWriteAppliedChange(rawTarget,raw,next);
                    if(effects.TryGetValue(id,out var prior))
                    {
                        // The actual ordered cohort and receipt page already
                        // prove same selector/field. Retain the opening raw
                        // map and actual terminal rate; never invent a receipt.
                        if(prior.Rate.Target!=rate.Target || !prior.Rate.After.Equals(rate.Before) ||
                            !prior.Map.After.Equals(map.Before))return Refused("overlap");
                        effects[id]=(new(rate.Target,prior.Rate.Before,rate.After),new(map.Target,prior.Map.Before,map.After));
                    }
                    else effects.Add(id,(rate,map));
                    phase="graph_projection";
                    var nextGraph=graph.ProjectCells([new(rate.Target,rate.Before,rate.After),new(map.Target,map.Before,map.After)]);
                    if(opening.Outside!=row.Outside)return Refused("outside_changed");
                    if(row.Outside is null)
                    {
                        // The selected native cost-group rows may have raw
                        // NULL. Prove the old and new graph against the same
                        // other native operands, without minting a root role.
                        if(command.IsCompanyEstimateMaterialGroup || series.Operands.ContainsKey(id) ||
                            parentSeries?.Operands.ContainsKey(id)==true || actual.Quantity is null)return Refused("group_null_outside_role");
                        // Actual native operands belong to the terminal
                        // receipt, not any intermediate rate. The actual
                        // ordered receipt chain already folded the same raw
                        // key. Reconstruct once from its full opening/terminal
                        // values and prove both graphs; retain no scalar role.
                        if(terminalCommand)
                        {
                            phase="group_null_outside_graph";
                            var complete=effects[id];
                            var openingOperand=AddressedFinancialRoot.ProjectOperand(actual,
                                new(complete.Rate.Target,complete.Rate.After,complete.Rate.Before),complete.Map.Before,
                                priceFormulaKey:true,allowMaterialGroupNull:true);
                            if(!AddressedFinancialRoot.MatchesNullOutsideMaterialGroupGraph(displayed with{Graph=numericGraph},openingOperand,field=="price") ||
                                !AddressedFinancialRoot.MatchesNullOutsideMaterialGroupGraph(displayed with{Graph=nextGraph},actual,field=="price"))
                                return Refused("group_null_outside_graph");
                            nullOutside.Add(id,command.Field);groupOnlyOpening.Add(id,openingOperand);
                        }
                    }
                    else if(!series.Operands.ContainsKey(id) && !displayed.EstimateCells && field=="price" &&
                        AddressedFinancialRoot.HasRetainedFact(actual) && parentOriginal is {EstimateCells:true} &&
                        parentSeries?.Operands.ContainsKey(id)==true)
                    {
                        // Summary's scalar role may intentionally exclude a
                        // billed material. The unchanged exact parent role
                        // below still proves fact, quantity, all rates/map.
                        parentFactSales.Add(id);
                    }
                    graph=nextGraph;
                    if(!terminalCommand)continue; // actual final native operands belong only to the last receipt
                    var folded=effects[id];rates.Add((row,null,actual,[folded.Rate],folded.Map));
                    var operand=actual.Target(field=="price");
                    // The native row is bound to the exact current company
                    // range below. Keep this numeric owner private to the
                    // group receipt proof, never the public KP cell map.
                    phase="native_receipt";
                    var cell=new SqlScopedNumericCell(operand.Identity.WithNumericOwner(source.Owner),command.Field,
                        operand.Price,operand.FormulaEvidence){GroupMaterialPriceOnly=true};
                    if(!native.TryAdd((id,field),cell))return Refused("overlap");
                }
                if(terminalCommand && !command.MatchesOwnedReadback(receipt,native))return Refused("native_receipt");
            }
            phase="terminal_identity";
            var identity=rates.Count==0?numericIdentity:numericIdentity.AfterOwnFinancialRootRates(source.Nonce,source.Owner,rates,materialGroupRates:true);
            if(identity is null)return Refused("terminal_identity");
            phase="terminal_selector";
            if(terminalCommands.Any(c=>!c.MatchesCompanyMaterialGroupSparseSelector(identity,terminal:true)))return Refused("terminal_selector");
            var roleFailure="root_advance";
            var groupOnlyIds=nullOutside.Keys.ToHashSet();
            var writerGroupOnlyIds=groupOnlyIds.Concat(parentFactSales).ToHashSet();
            FinancialRootSeries? Advance(FinancialRootSeries retained,SqlFinancialGraphOriginal original,SqlFinancialGraphOriginal terminal,
                IReadOnlySet<long> groupOnlyMissingRoles)
            {
                var beforeGroups=original;
                if(numbers.Count!=0)
                {
                    foreach(var (id,actual) in scalarOperands)
                        if(!retained.Operands.TryGetValue(id,out var prior) ||
                            prior.Quantity is not null && actual.Quantity is null || prior.WorkCost is not null && actual.WorkCost is null ||
                            prior.WorkSell is not null && actual.WorkSell is null || prior.WorkPrice is not null && actual.WorkPrice is null)
                        {roleFailure="scalar_role_capture";return null;}
                    beforeGroups=effects.Count==0?terminal:original with{Graph=numericGraph};
                    if(retained.AdvanceOwn(beforeGroups,numbers,scalarOperands,session) is not {} advanced)
                    {roleFailure="scalar_role_advance";return null;}
                    retained=advanced;
                }
                return effects.Count==0?retained:retained.AdvanceOwnMaterialGroups(beforeGroups,terminal,effects,groupOperands,stage=>roleFailure=stage,groupOnlyMissingRoles:groupOnlyMissingRoles);
            }
            var terminal=displayed with {Graph=graph};
            phase="writer_root";
            if(Advance(series,displayed,terminal,writerGroupOnlyIds) is not {} roots)return Refused("writer_"+roleFailure);
            var parentTerminal=terminal;var parentRoots=roots;
            if(parentOriginal is not null && (!ReferenceEquals(parentOriginal,displayed) || !ReferenceEquals(parentSeries,series)))
            {
                phase="parent_owner_graph";
                if(parentOriginal.Identity!=displayed.Identity || parentOriginal.FixtureNonce!=displayed.FixtureNonce ||
                    parentOriginal.SummaryLink is not null || parentOriginal.Graph.HasOtherContract ||
                    !SqlLinkedFinancialGraph.Same(parentOriginal.Graph,displayed.Graph))return Refused("parent_owner_graph");
                phase="parent_root";roleFailure="root_advance";
                parentTerminal=parentOriginal with {Graph=graph};
                if(Advance(parentSeries!,parentOriginal,parentTerminal,groupOnlyIds) is not {} retained)return Refused("parent_"+roleFailure);
                parentRoots=retained;
            }
            var selected=ids.Where(id=>!groupOnlyIds.Contains(id)).Select(id=>(Position:id,Procurement:operands[id].ProcurementId)).ToArray();
            phase="terms";
            if(!termsCurrent(graph))return Refused("terms");
            phase="ranges";
            if(selected.Length!=0 && !currentRoots(selected))return Refused("ranges");
            phase="group_only_ranges";
            if(nullOutside.Count!=0 && (currentGroupOnlyRoots is null ||
                !currentGroupOnlyRoots(nullOutside.Select(p=>(p.Key,p.Value)).ToArray())))return Refused("group_only_ranges");
            return new(terminal,identity,roots,operations,parentTerminal,parentRoots)
            {
                GroupOnlyOpening=groupOnlyOpening.Count==0?null:new System.Collections.ObjectModel.ReadOnlyDictionary<long,SqlMaterialMarkupOriginal>(groupOnlyOpening)
            };
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or InvalidOperationException or ArgumentException or OverflowException)
        {return Refused(phase+"_exception");}
    }
}

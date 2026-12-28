using GmcSmeta.Core.Domain;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // Summary and KP intentionally have different grouping keys. The old
    // Summary editor writes exactly its visible members, not a catalog group.
    private bool MatchesIdentityGroup(string? name, string? unit) => summaryGroupKey is { } key
        ? MaterialsMerge.IdentityKey(name, unit) == key : EstimateGroups.Key(name, unit) == groupKey;

    // In Same mode a real displayed singleton has its own PositionId. A
    // filtered remnant of a larger normalized group is NOT that row.
    internal static bool SupportsSummarySameSingletonText(SqlEstimateIdentityOriginal original,CostSummaryData? data,
        long id,long system,string name,string unit,string field,long? procurement)
    {
        if(id<=0 || data is null || data.Origin?.ContractId!=original.Owner.ContractId ||
            original.Owner is not {CompanyId:>0,Form:"" or "kp"} || !original.EstimateCells ||
            !SupportsCostTabRootText(original,id,field) || original.HasChildren(id) ||
            original.Rows[id] is not {Outside:false,Manual.Value:null} source ||
            source.System!=system || !source.Name.MatchesNative(name) || !source.Unit.MatchesNative(unit) ||
            EstimateStatistics.IsWorkName(name) || Area.AutoArea(name,unit).Value is not null ||
            !OrdinarySummaryGroupMetadata(source.Extra.Value as string))return false;
        var key=MaterialsMerge.IdentityKey(name,unit);
        if(original.SummaryGroup(key) is not [var native] || native!=id)return false;
        using var rows=SummarySameMembers(data,key).GetEnumerator();
        if(!rows.MoveNext())return false;
        var r=rows.Current;
        return r.Id==id && r.SystemId==system && r.Name==name && r.Unit==unit &&
            r is {Work:false,Kids:false,ComponentCost:0m,Fact:false,FactPrice:null,ProcurementIdentityKnown:true,
                NativeProcurementId:null or >0} && r.NativeProcurementId==procurement && !rows.MoveNext();
    }

    private static IEnumerable<CostSummaryRow> SummarySameMembers(CostSummaryData data,(string Name,string Unit) key) =>
        CostViewGroups.SummarySame.Existing(data.Rows,key) ?? data.Rows.Where(r=>MaterialsMerge.IdentityKey(r.Name,r.Unit)==key);

    // This proves the Same DISPLAY shape, not independent SQL scopes. The
    // existing financial FIFO separately checks each command, actual native
    // procurement role, typed locks, receipts and full terminal readback.
    // Pending text only changes a physical label: never merge two groups or
    // use a spelling destined for another pending label under this old view.
    internal static bool KeepsSummarySameSingletonDestination(SqlEstimateIdentityOriginal source,CostSummaryData data,
        long id,string field,SqlEstimateIdentityCommand next,IEnumerable<SqlEstimateIdentityCommand> prior)
    {
        if(data.Origin?.ContractId!=source.Owner.ContractId || Result(next) is not {} target ||
            target.Id!=id || next.field!=field || !source.Rows.TryGetValue(id,out var raw) ||
            SummarySameMembers(data,target.Before).Take(2).ToArray() is not [var shown] || shown.Id!=id || shown.SystemId!=raw.System ||
            !raw.Name.MatchesNative(shown.Name) || !raw.Unit.MatchesNative(shown.Unit))return false;
        // Destination equal to the old normalized singleton is also safe:
        // the key has the same one physical member. All other destinations
        // must be unoccupied in BOTH full immutable sources.
        if(target.After!=target.Before && (source.SummaryGroup(target.After).Length!=0 ||
            SummarySameMembers(data,target.After).Any()))return false;
        var ids=new HashSet<long>{id};
        var keys=new HashSet<(string Name,string Unit)>{target.After};
        foreach(var label in prior)
            if(ids.Count>=SqlWriteQueueMode.MaxPendingCommands || label.Intent.ClientSessionId!=next.Intent.ClientSessionId ||
                Result(label) is not {} earlier || !ids.Add(earlier.Id) || !keys.Add(earlier.After))return false;
        return true;

        (long Id,(string Name,string Unit) Before,(string Name,string Unit) After)? Result(SqlEstimateIdentityCommand label)
        {
            if(!ReferenceEquals(label.original,source) || label.selected is not [var member] ||
                label.field is not ("name" or "unit") || !label.MatchesCompanyFinancialRootText(source,member,label.field) ||
                !source.Rows.TryGetValue(member,out var row) || row.Name.Value is not string name || row.Unit.Value is not string unit ||
                row is not {Outside:false,Manual.Value:null} || !OrdinarySummaryGroupMetadata(row.Extra.Value as string) ||
                source.SummaryGroup(MaterialsMerge.IdentityKey(name,unit)) is not [var only] || only!=member)return null;
            var after=label.after[member];
            if(EstimateStatistics.IsWorkName(after.Name.Value as string??"") || Area.AutoArea(after.Name.Value as string,after.Unit.Value as string).Value is not null)
                return null;
            return (member,MaterialsMerge.IdentityKey(name,unit),MaterialsMerge.IdentityKey(after.Name.Value as string,after.Unit.Value as string));
        }
    }
    private static bool ComplexSummaryGroupMember(SqlEstimateIdentityOriginal original,CostSummaryRow row,string field,string? input=null) =>
        original.HasChildren(row.Id) || row.Fact || row.Kids || RequiresCostTabFamilyProof(row,field,input) ||
        original.Owner.CompanyId is >0 && row.NativeProcurementId is >0;

    private static Row[]? SummaryGroupFamily(SqlEstimateIdentityOriginal original,CostSummaryData data,CostSummaryRow row,string field) =>
        CostTabFamily(original,row.Id,field) is {} children &&
        (children.Length!=0 || !row.Kids && row.ComponentCost==0m) &&
        MatchesCostTabFamily(original,data,row.Id,field,children,out _,out _,out _,summaryGroup:true) ? children : null;

    internal static bool SupportsSummaryGroupText(SqlEstimateIdentityOriginal original, CostSummaryData? data,
        IReadOnlyList<long> members, string name, string unit, string field,
        CostSummaryAmounts.Snapshot? completeDisplay=null,IReadOnlyList<long>? completeDisplayedMembers=null) =>
        SummaryGroupTextRows(original,data,members,name,unit,field,completeDisplay,completeDisplayedMembers) is not null;

    private static CostSummaryRow[]? SummaryGroupTextRows(SqlEstimateIdentityOriginal original,CostSummaryData? data,
        IReadOnlyList<long> members,string name,string unit,string field,
        CostSummaryAmounts.Snapshot? completeDisplay=null,IReadOnlyList<long>? completeDisplayedMembers=null)
    {
        if (field is not ("name" or "unit") || original.Owner is not
            { Kind: "kp", Locked: false, Schema32Fixture: true, Form: "" or "kp", CompanyId: null or >0,
                StageOf: null or >0, AgreementId: null, BaseContractId: null, AnnexNumber: "" } ||
            data?.Origin?.ContractId != original.Owner.ContractId || members.Count is < 2 or > EstimateDragPlan.MaxPositions)
            return null;
        var ids = members.Order().ToArray();
        if (ids.Distinct().Count() != ids.Length || ids.Any(id => !(original.Owner.StageOf is null?SupportsCostTabRootText(original,id,field):
                original.Supports(id,field) && original.Rows[id] is {Parent:null,Outside:false} root &&
                    (root.StageSource is null?root.SourceOwner is null:root.StageSource>0 && root.SourceOwner==original.Owner.StageOf) &&
                    !SqlEstimateIdentityOriginal.Summary(root)) ||
            !OrdinarySummaryGroupMetadata(original.Rows[id].Extra.Value as string))) return null;
        var key = MaterialsMerge.IdentityKey(name, unit);
        if (!original.SummaryGroup(key).SequenceEqual(ids)) return null;
        CostSummaryRow[] displayed;
        // Only the actual mounted, unfiltered Same projection may supply its
        // complete displayed membership. Its exact published amount snapshot
        // can lend an already-owned row index, never build a new one here.
        if(completeDisplay is not null || completeDisplayedMembers is not null)
        {
            if(completeDisplay is null || !ReferenceEquals(completeDisplay.Data,data) ||
                completeDisplayedMembers is null || !ReferenceEquals(completeDisplayedMembers,members) &&
                !completeDisplayedMembers.Order().SequenceEqual(ids))return null;
        }
        if(completeDisplay is {} published && CostSummaryAmounts.PreparedIndex(published) is {} indexed &&
            CostRowPreview.HasMatchingIndex(indexed.Data.Rows,SqlServerCostSummary.PreviewRowId))
        {
            displayed=new CostSummaryRow[ids.Length];
            for(int i=0;i<ids.Length;i++)
            {
                if(!CostRowPreview.TryGetUniqueById(indexed.Data.Rows,ids[i],SqlServerCostSummary.PreviewRowId,out var row) ||
                    row is null || MaterialsMerge.IdentityKey(row.Name,row.Unit)!=key)return null;
                displayed[i]=row;
            }
        }
        else
        {
            // Reuse the full unfiltered price index only for this exact list.
            // On a cold UI admission keep the streaming selector.
            var matches=CostViewGroups.SummarySame.Existing(data!.Rows,key) ??
                data!.Rows.Where(row=>MaterialsMerge.IdentityKey(row.Name,row.Unit)==key);
            displayed=matches.OrderBy(row=>row.Id).ToArray();
            if(!displayed.Select(row=>row.Id).SequenceEqual(ids))return null;
        }
        var complexSize=0;
        foreach(var row in displayed)
        {
            var native=original.Rows[row.Id];
            if(!row.ProcurementIdentityKnown || row.SystemId!=native.System || row.Name!=(native.Name.Value as string??"") ||
                row.Unit!=(native.Unit.Value as string??"") || row.Work!=EstimateStatistics.IsWorkName(row.Name))return null;
            if(ComplexSummaryGroupMember(original,row,field))
            {
                if(SummaryGroupFamily(original,data,row,field) is not {} children ||
                    (complexSize+=1+children.Length)>MaxProvenFamilyComponents)return null;
            }
            else if(row is not {Kids:false,ComponentCost:0m,Fact:false,FactPrice:null})return null;
        }
        return displayed;
    }

    private static bool SummaryGroupReclassification(SqlEstimateIdentityOriginal original,IReadOnlyList<long> members,string field,string input)
    {
        if(field!="name")return false;
        var work=EstimateStatistics.IsWorkName(input.Trim());
        return members.Any(id=>EstimateStatistics.IsWorkName(original.Rows[id].Name.Value as string??"")!=work);
    }

    // A selector by ID is separate from the full name/unit proof. Preserve
    // duplicates and source order even for inconsistent opening snapshots.
    private static IEnumerable<CostSummaryRow> SummaryGroupCandidates(CostSummaryData data,HashSet<long> ids) =>
        CostRowPreview.IndexedCandidatesOrAll(data.Rows,ids,SqlServerCostSummary.PreviewRowId)
            .Where(row=>ids.Contains(row.Id));

    internal static bool RequiresSummaryGroupNativeProof(SqlEstimateIdentityOriginal original,CostSummaryData data,
        IReadOnlyList<long> members,string field,string input,SqlLinkedFinancialGraph.Snapshot? shownGraph=null)
    {
        var ids=members.ToHashSet();
        return HasSummaryGroupStageScope(original,shownGraph,ids) || HasSummaryGroupDraftLines(shownGraph,ids) || original.Owner.CompanyId is >0 || SummaryGroupReclassification(original,members,field,input) ||
            SummaryGroupCandidates(data,ids).Any(row=>ComplexSummaryGroupMember(original,row,field,input));
    }

    // Same typed command and history, with the current singleton family proof
    // attached to each exact complex root. The bounded dependent family set
    // cannot degrade a large ordinary group to unbounded per-root SQL.
    internal static Task<SqlWritePreparedCommand> PrepareSummaryGroupTextAsync(string connection,SqlEstimateIdentityOriginal original,
        CostSummaryData data,IReadOnlyList<long> members,string name,string unit,string field,string input,SqlWriteFeedCursor shown,Guid session,SqlLinkedFinancialGraph.Snapshot? shownGraph=null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,original.Nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                original.Owner.ProtocolEpoch!=shown.ProtocolEpoch || !checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) ||
                !CostSummaryOrigin.Matches(data,conn,checked((int)original.Owner.ContractId)) ||
                !SupportsSummaryGroupText(original,data,members,name,unit,field))throw InvalidSummaryGroup();
            var ids=members.ToHashSet();var families=new Dictionary<long,ExcelReplacementFamily>();var size=0;
            var selectedRows=SummaryGroupCandidates(data,ids);
            SummaryGroupDraftWitness? draft=null;
            var linked=HasSummaryGroupStageScope(original,shownGraph,ids);
            if(linked || HasSummaryGroupDraftLines(shownGraph,ids))
            {
                if(shownGraph is not {HasCompleteNativeSnapshot:true} || shownGraph.OwnerId!=original.Owner.ContractId ||
                    SummaryGroupReclassification(original,members,field,input) || selectedRows.Any(row=>
                        (row.NativeProcurementId is not null || row.Supplier.Length!=0 || ComplexSummaryGroupMember(original,row,field,input))))throw InvalidSummaryGroup();
                draft=ReadSummaryGroupDraftWitness(conn,tx,original.Owner.ContractId,members,ct,linked?original:null);
                if((draft.Lines.Length!=0 || HasSummaryGroupDraftLines(shownGraph,ids)) && !MatchesSummaryGroupDraftGraph(shownGraph,ids,draft.Lines) ||
                    linked && !MatchesSummaryGroupStageGraph(original,shownGraph,ids,draft.Links))throw InvalidSummaryGroup();
            }
            foreach(var row in selectedRows.Where(row=>ComplexSummaryGroupMember(original,row,field,input)))
            {
                if(SummaryGroupFamily(original,data,row,field) is not {} children || (size+=1+children.Length)>MaxProvenFamilyComponents ||
                    !MatchesCostTabFamily(original,data,row.Id,field,children,out var plans,out var facts,out var rootFact,summaryGroup:true))
                    throw InvalidSummaryGroup();
                families.Add(row.Id,new(Array.AsReadOnly(children),ReadExcelReplacementFamily(conn,tx,original.Owner,children,ct,pin:false,
                    unlinked:true,retainedPlans:plans,retainedFacts:facts,retainedRootFact:rootFact),plans,facts,rootFact));
            }
            var command=CreatePreparedSummaryGroup(original,data,members,name,unit,field,input,session,families,draft);
            command.RequireGroup(conn,tx,terminal:false);
            command.RequireSummaryGroupProof(conn,tx,ct,writing:false,capturedHere:families);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        },CancellationToken.None);

    private static SqlEstimateIdentityCommand CreatePreparedSummaryGroup(SqlEstimateIdentityOriginal original,CostSummaryData data,
        IReadOnlyList<long> members,string name,string unit,string field,string input,Guid session,
        IReadOnlyDictionary<long,ExcelReplacementFamily> families,SummaryGroupDraftWitness? draft)
    {
        var command=CreateCore(original,field,members,input,Guid.NewGuid(),session,null,costTabRootText:false,
            summaryGroupKey:MaterialsMerge.IdentityKey(name,unit),summaryGroupFamilies:families,summaryGroupDraft:draft);
        if(command.SummaryGroupKindChange && !MatchesGroupReclassificationBasis(original,data))throw InvalidSummaryGroup();
        return command;
    }

    // The two actual published root series already own the complete independent
    // native ranges at this checkpoint, including absence of purchase, children,
    // incoming links and act lines. Avoid a second preliminary Snapshot only
    // for this exact simple group. The SAME writer still verifies owner, current
    // group membership and independent ranges before DML and after its journal.
    internal static SqlWritePreparedCommand? PrepareFinancialSummaryGroupText(SqlEstimateIdentityOriginal original,CostSummaryData data,
        IReadOnlyList<long> members,string name,string unit,string field,string input,string connection,SqlWriteFeedCursor shown,Guid session,
        SqlFinancialGraphOriginal writer,SqlFinancialGraphCommand.FinancialRootSeries writerRoots,SqlWriteFeedCursor writerCursor,
        SqlFinancialGraphOriginal parent,SqlFinancialGraphCommand.FinancialRootSeries parentRoots,SqlWriteFeedCursor parentCursor,
        CostSummaryAmounts.Snapshot? completeDisplay=null,IReadOnlyList<long>? completeDisplayedMembers=null)
    {
        if(session==Guid.Empty || shown.IsPartial || shown.ProtocolEpoch!=original.Owner.ProtocolEpoch ||
            !writerCursor.IsSameCompletedCheckpoint(shown) || !parentCursor.IsSameCompletedCheckpoint(shown) ||
            !original.EstimateCells || original.Owner.CompanyId is not >0 || original.Owner.StageOf is not null ||
            members.Count is <2 or >SqlPurchasePriceKeyCommand.MaxPreparedEstimateFifoMembers ||
            writer.EstimateCells || !parent.EstimateCells || writer.Identity!=original.Owner || parent.Identity!=original.Owner ||
            writer.FixtureNonce!=original.Nonce || parent.FixtureNonce!=original.Nonce ||
            writer.SummaryLink is not null || parent.SummaryLink is not null ||
            writer.Graph.HasOtherContract || parent.Graph.HasOtherContract || writer.Graph.OwnerId!=original.Owner.ContractId ||
            parent.Graph.OwnerId!=original.Owner.ContractId)return null;
        try
        {
            // This connection is never opened. If its literal transport
            // identity differs from the original native Summary origin, use
            // the existing checked preparation instead.
            using var origin=new SqlConnection(connection);
            if(!CostSummaryOrigin.Matches(data,origin,checked((int)original.Owner.ContractId)) ||
                SummaryGroupTextRows(original,data,members,name,unit,field,completeDisplay,completeDisplayedMembers) is not {} rows ||
                !SqlLinkedFinancialGraph.Same(writer.Graph,parent.Graph))return null;
            foreach(var row in rows)
            {
                var id=row.Id;
                if(ComplexSummaryGroupMember(original,row,field,input) || row.Supplier.Length!=0 ||
                    !SqlServerCostSummary.IsSingleWorkLeaf(row,id) ||
                    writer.IndependentCompanyQuantities?.Contains(id)!=true || parent.IndependentCompanyQuantities?.Contains(id)!=true ||
                    !writerRoots.MatchesIdentityOriginal(writer,original,id,field) || !parentRoots.MatchesIdentityOriginal(parent,original,id,field))return null;
                var actual=writerRoots.Operands[id];var retained=parentRoots.Operands[id];
                if(actual.ProcurementId is not null || retained.ProcurementId is not null || actual.Fact.Value is not null || retained.Fact.Value is not null ||
                    actual.Quantity is not {} quantity || actual.WorkCost is not {} workCost || actual.WorkSell is not {} workSell ||
                    !SqlFinancialGraphCommand.SameFinancialRootOperands(actual,retained,requireWorkPrice:false) ||
                    row.NativeSaleValues is not {} sale || !sale.MatchesSaleBefore("qty",quantity) || !sale.MatchesSaleBefore("price",actual.Sale.Price) ||
                    row.NativeCostValues is not {} cost || !cost.MatchesBefore("purchase_price",actual.Plan.Price) ||
                    !cost.MatchesBefore("work_cost",workCost) || !cost.MatchesBefore("work_sell",workSell) || !cost.MatchesBefore("cost_price",actual.Fact))return null;
            }
            var command=CreatePreparedSummaryGroup(original,data,members,name,unit,field,input,session,
                new Dictionary<long,ExcelReplacementFamily>(),null);
            // Same typed group marker as the bounded DML/ACK. No new target
            // merge, reclassification, area/family or fake unchanged receipt.
            return command.CompanyFinancialGroupLabelIds(original) is not null
                ?SqlWriteExecutor.Prepare(command.Intent,command):null;
        }
        catch(Exception ex) when(ex is ArgumentException or SqlWriteDependencyException or InvalidDataException or OverflowException or InvalidOperationException)
        {return null;}
    }

    private static bool MatchesGroupReclassificationBasis(SqlEstimateIdentityOriginal original,CostSummaryData data) =>
        data.DocumentTotals is {Kind:"kp"} totals && totals.Id==original.Owner.ContractId &&
        totals.Form==original.Owner.Form && totals.Smr==data.SmrContract;

    private static SqlWriteDependencyException InvalidSummaryGroup()=>new("Изменился исходный состав группы Сводной или зависимости позиции.");

    private void RequireSummaryGroupProof(SqlConnection conn,SqlTransaction tx,CancellationToken token,bool writing,
        IReadOnlyDictionary<long,ExcelReplacementFamily>? capturedHere=null)
    {
        if(summaryGroupDraft is {} draft)
        {
            var actual=ReadSummaryGroupDraftWitness(conn,tx,original.Owner.ContractId,selected,token,draft.Linked?original:null);
            if(summaryGroupFamilies?.Count>0 || SummaryGroupKindChange || actual.Digest!=draft.Digest || !actual.Acts.SequenceEqual(draft.Acts))throw InvalidSummaryGroup();
            return;
        }
        var simple=selected.Where(id=>summaryGroupFamilies?.ContainsKey(id)!=true).ToArray();
        if(simple.Length!=0)
        {
            if(original.Owner.CompanyId is >0 || SummaryGroupKindChange)
                SqlFinancialGraphCommand.RequireIndependentSummaryIdentityLeaves(conn,tx,original.Owner,simple,token);
            else RequireCostTabLeafReferences(conn,tx,writing,token,simple);
        }
        // Only preparation supplies the exact families just read in this snapshot.
        // RequireCurrent (including Undo and post-journal checks) always reads again.
        if(summaryGroupFamilies is null)return;
        var alreadyRead=!writing && ReferenceEquals(capturedHere,summaryGroupFamilies) &&
            tx.IsolationLevel==System.Data.IsolationLevel.Snapshot;
        foreach(var (root,family) in summaryGroupFamilies)
        {
            token.ThrowIfCancellationRequested();
            var plan=family.RetainedPlans?.GetValueOrDefault(root);
            SqlFinancialGraphCommand.RequireIndependentCompanyRow(conn,tx,original.Owner,root,token,
                knownChildren:family.Children.Select(c=>c.Id).ToArray(),retainedRootPlan:plan>0?plan:null);
            if(alreadyRead)continue;
            if(ReadExcelReplacementFamily(conn,tx,original.Owner,family.Children,token,pin:writing,unlinked:true,
                retainedPlans:family.RetainedPlans,retainedFacts:family.RetainedFacts,retainedRootFact:family.RetainedRootFact)!=family.Digest)
                throw InvalidSummaryGroup();
        }
    }

    // Existing leaf guard pins exact draft-act edges and native values;
    // other acts/rows do not get a new global lock or a synthetic write.
    internal sealed record SummaryGroupDraftLine(long Id,long Position,long Act,SqlWriteValue Qty,SqlWriteValue Price,SqlWriteValue Work);
    internal sealed record SummaryGroupStageLine(long Selected,long Peer,bool Outgoing,long PeerOwner,long PeerSystem,long? PeerSourceSystem,long? OwnSourceSystem);
    private sealed record SummaryGroupDraftWitness(string Digest,long[] Acts,SummaryGroupDraftLine[] Lines,bool Linked,SummaryGroupStageLine[] Links);

    private static bool HasSummaryGroupStageScope(SqlEstimateIdentityOriginal original,SqlLinkedFinancialGraph.Snapshot? graph,IReadOnlySet<long> ids) =>
        original.Owner.StageOf is >0 || graph is not null && graph.Cells.Any(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"} &&
            p.Value.Value is long id && ids.Contains(id));

    // Stage copies retain their own actual name/unit; legacy text edits never
    // refresh linked metadata. Only exact source-system/position edges may be
    // retained. Computed rest and hidden child trees are not guessed.
    internal static bool MatchesSummaryGroupStageGraph(SqlEstimateIdentityOriginal original,SqlLinkedFinancialGraph.Snapshot graph,
        IReadOnlySet<long> ids,IReadOnlyList<SummaryGroupStageLine> links)
    {
        if(graph.OwnerId!=original.Owner.ContractId)return false;
        SqlWriteValue? Field(SqlWriteEntity entity,long id,string field)=>graph.Cells.GetValueOrDefault(new(entity,id,field));
        if(original.Owner.StageOf is long full)
        {
            var expected=ids.Where(id=>original.Rows[id].StageSource is not null).Order().ToArray();
            return expected.SequenceEqual(links.Select(l=>l.Selected).Order()) && links.Select(l=>l.Peer).Distinct().Count()==links.Count &&
                links.All(l=>l.Outgoing && l.PeerOwner==full && original.Rows[l.Selected].StageSource==l.Peer &&
                    original.Rows[l.Selected].SourceOwner==full && l.PeerSourceSystem is null && l.OwnSourceSystem==l.PeerSystem &&
                    Field(SqlWriteEntity.Position,l.Selected,"stage_src")?.MatchesNative(l.Peer)==true &&
                    Field(SqlWriteEntity.System,original.Rows[l.Selected].System,"stage_sys_src")?.MatchesNative(l.PeerSystem)==true);
        }
        var incoming=graph.Cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"} &&
            p.Value.Value is long id && ids.Contains(id)).Select(p=>p.Key.Id).Order().ToArray();
        return incoming.SequenceEqual(links.Select(l=>l.Peer).Order()) && links.All(l=>!l.Outgoing && ids.Contains(l.Selected) &&
            l.PeerOwner!=original.Owner.ContractId && l.PeerSourceSystem==original.Rows[l.Selected].System && l.OwnSourceSystem is null &&
            Field(SqlWriteEntity.Position,l.Peer,"stage_src")?.MatchesNative(l.Selected)==true &&
            Field(SqlWriteEntity.Position,l.Peer,"system_id")?.MatchesNative(l.PeerSystem)==true &&
            Field(SqlWriteEntity.System,l.PeerSystem,"contract_id")?.MatchesNative(l.PeerOwner)==true &&
            Field(SqlWriteEntity.System,l.PeerSystem,"stage_sys_src")?.MatchesNative(l.PeerSourceSystem)==true &&
            Field(SqlWriteEntity.Contract,l.PeerOwner,"stage_of")?.MatchesNative(original.Owner.ContractId)==true);
    }

    private static bool HasSummaryGroupDraftLines(SqlLinkedFinancialGraph.Snapshot? graph,IReadOnlySet<long> ids) =>
        graph is not null && graph.Cells.Any(p=>p.Key is {Entity:SqlWriteEntity.ActLine,Field:"position_id"} &&
            p.Value.Value is long id && ids.Contains(id));

    internal static bool MatchesSummaryGroupDraftGraph(SqlLinkedFinancialGraph.Snapshot graph,IReadOnlySet<long> ids,
        IReadOnlyList<SummaryGroupDraftLine> lines)
    {
        var cells=graph.Cells;
        SqlWriteValue? Field(SqlWriteEntity entity,long id,string field)=>cells.GetValueOrDefault(new(entity,id,field));
        var expected=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.ActLine,Field:"position_id"} &&
            p.Value.Value is long id && ids.Contains(id)).Select(p=>p.Key.Id).Order().ToArray();
        return expected.Length>0 && expected.SequenceEqual(lines.Select(l=>l.Id).Order()) && lines.All(l=>
            ids.Contains(l.Position) && Field(SqlWriteEntity.ActLine,l.Id,"position_id")?.MatchesNative(l.Position)==true &&
            Field(SqlWriteEntity.ActLine,l.Id,"act_id")?.MatchesNative(l.Act)==true &&
            Field(SqlWriteEntity.Act,l.Act,"contract_id")?.MatchesNative(graph.OwnerId)==true &&
            Field(SqlWriteEntity.Act,l.Act,"signed")?.MatchesNative(false)==true &&
            l.Qty.Equals(Field(SqlWriteEntity.ActLine,l.Id,"qty")) && l.Price.Equals(Field(SqlWriteEntity.ActLine,l.Id,"price")) &&
            l.Work.Equals(Field(SqlWriteEntity.ActLine,l.Id,"work_price")));
    }

    private static SummaryGroupDraftWitness ReadSummaryGroupDraftWitness(SqlConnection conn,SqlTransaction tx,long owner,
        IReadOnlyList<long> selected,CancellationToken token,SqlEstimateIdentityOriginal? stageOriginal=null)
    {
        var lines=new List<SummaryGroupDraftLine>();var seen=new HashSet<long>();var links=new List<SummaryGroupStageLine>();
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            foreach(var chunk in selected.Order().Chunk(128))
            {
                using var cmd=new SqlCommand{Connection=conn,Transaction=tx};
                BindCostTabLeafReferenceProbe(cmd,chunk,tx.IsolationLevel==System.Data.IsolationLevel.ReadCommitted,owner,stageOriginal is not null);
                using var cancel=SqlReadCancellation.Register(cmd,token);
                using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
                if(!reader.Read() || SqlInteger.ReadInt32(reader,0)!=0 || reader.Read() || !reader.NextResult() || reader.FieldCount!=9)throw InvalidSummaryGroup();
                while(reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    var id=SqlInteger.ReadInt64(reader,0);var pos=SqlInteger.ReadInt64(reader,1);var act=SqlInteger.ReadInt64(reader,6);
                    if(!seen.Add(id) || lines.Count>=SqlActChargeOriginal.MaxNativeActLines || !chunk.Contains(pos) ||
                        SqlInteger.ReadInt64(reader,7)!=owner || SqlFlag.Read(reader,8))throw InvalidSummaryGroup();
                    SqlWriteValue Number(int i)=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i));
                    lines.Add(new(id,pos,act,Number(2),Number(4),Number(5)));
                    for(var column=0;column<reader.FieldCount;column++)SqlNativeValueWitness.WriteEvidence(writer,reader,column,token);
                }
                if(stageOriginal is not null)
                {
                    if(!reader.NextResult() || reader.FieldCount<=18)throw InvalidSummaryGroup();
                    var stageOwner=stageOriginal.Owner;
                    while(reader.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        long? Key(int i)=>reader.IsDBNull(i)?null:SqlInteger.ReadInt64(reader,i);
                        var chosen=SqlInteger.ReadInt64(reader,0);var outgoing=SqlFlag.Read(reader,1);
                        if(links.Count>=SqlWriteBinaryCodec.MaxItems || !chunk.Contains(chosen) ||
                            Key(2) is not long peer || Key(4) is not long peerSystem || Key(6) is not long peerOwner ||
                            Key(7)!=stageOwner.ObjectId || Key(8)!=stageOwner.CompanyId || Key(9)!=stageOwner.AgreementId ||
                            reader.IsDBNull(11) || SqlFlag.Read(reader,11) || reader.IsDBNull(12) || Key(13) is not null ||
                            reader.IsDBNull(14) || SqlFlag.Read(reader,14) || reader.GetString(16)!="kp" || SqlFlag.Read(reader,17))throw InvalidSummaryGroup();
                        var root=stageOriginal.Rows[chosen];
                        if(outgoing ? stageOwner.StageOf!=peerOwner || root.StageSource!=peer || root.SourceOwner!=peerOwner ||
                            Key(10) is not null || Key(3) is not null || Key(5) is not null || Key(15)!=peerSystem || SqlFlag.Read(reader,12) :
                            stageOwner.StageOf is not null || Key(10)!=owner || Key(3)!=chosen || Key(5)!=root.System || Key(15) is not null)
                            throw InvalidSummaryGroup();
                        links.Add(new(chosen,peer,outgoing,peerOwner,peerSystem,Key(5),Key(15)));
                        // Exact retained peer row (including native catalog,
                        // local label, formulas and all private metadata).
                        for(var column=0;column<reader.FieldCount;column++)SqlNativeValueWitness.WriteEvidence(writer,reader,column,token);
                    }
                }
                if(reader.NextResult())throw InvalidSummaryGroup();
            }
        });
        if(lines.Count==0 && stageOriginal is null)throw InvalidSummaryGroup();
        return new(digest,lines.Select(l=>l.Act).Distinct().Order().ToArray(),lines.ToArray(),stageOriginal is not null,links.ToArray());
    }

    // An ordinary root cannot carry collapsed-area origin metadata. A broken
    // or orphaned service field must not be interpreted as a proven leaf.
    private static bool OrdinarySummaryGroupMetadata(string? extra)
    {
        if (Area.EmptyExtra(extra)) return true;
        try
        {
            using var json=JsonDocument.Parse(extra!);
            var value=json.RootElement;
            return value.ValueKind==JsonValueKind.Object &&
                !value.TryGetProperty("m2",out _) && !value.TryGetProperty("m2_sys",out _) && !value.TryGetProperty("m2_order",out _);
        }
        catch(JsonException) { return false; }
    }

    internal static SqlEstimateIdentityCommand CreateSummaryGroupText(SqlEstimateIdentityOriginal original,
        CostSummaryData data, IReadOnlyList<long> members, string name, string unit, string field, string input,
        Guid operation, Guid session)
    {
        if (!SupportsSummaryGroupText(original,data,members,name,unit,field) ||
            RequiresSummaryGroupNativeProof(original,data,members,field,input))
            throw InvalidSummaryGroup();
        return CreateCore(original,field,members,input,operation,session,null,costTabRootText:false,
            summaryGroupKey:MaterialsMerge.IdentityKey(name,unit));
    }

    internal IReadOnlyDictionary<long,CostSummaryRow>? PreviewSummaryGroupText(CostSummaryData data,CancellationToken token)
    {
        if (summaryGroupKey is not { } key || !SupportsSummaryGroupText(original,data,selected,key.Name,key.Unit,field)) return null;
        if(SummaryGroupKindChange)
        {
            // Exactly the previous Summary name edit/finalizer, with typed
            // admitted physical IDs. Do not copy its rounding calculation.
            if(!MatchesGroupReclassificationBasis(original,data))return null;
            var next=SqlServerCostSummary.PreviewCell(data,selected,"name",after[selected[0]].Name.Value as string??"");
            return SqlServerCostSummary.SelectSummaryPreviewRows(next,before,(row,_)=>row,token);
        }
        return SqlServerCostSummary.SelectSummaryPreviewRows(data, before,
            (row, old) => row.Name == (old.Name.Value as string ?? "") && row.Unit == (old.Unit.Value as string ?? "")
                ? row with { Name = after[row.Id].Name.Value as string ?? "", Unit = after[row.Id].Unit.Value as string ?? "" }
                : null, token);
    }
}

// Reuse the existing batched strict independent owner/absence proof for a
// Summary identity group, not a second financial or catalog writer.
internal sealed partial class SqlFinancialGraphCommand
{
    internal static void RequireIndependentSummaryIdentityLeaves(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyList<long> ids,CancellationToken token)=>RequireIndependentExchangeRows(conn,tx,owner,ids,
            standalone:owner.CompanyId is null,token:token,snapshot:tx.IsolationLevel==System.Data.IsolationLevel.Snapshot);
}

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

    private static bool ComplexSummaryGroupMember(SqlEstimateIdentityOriginal original,CostSummaryRow row,string field,string? input=null) =>
        original.HasChildren(row.Id) || row.Fact || row.Kids || RequiresCostTabFamilyProof(row,field,input) ||
        original.Owner.CompanyId is >0 && row.NativeProcurementId is >0;

    private static Row[]? SummaryGroupFamily(SqlEstimateIdentityOriginal original,CostSummaryData data,CostSummaryRow row,string field) =>
        CostTabFamily(original,row.Id,field) is {} children &&
        (children.Length!=0 || !row.Kids && row.ComponentCost==0m) &&
        MatchesCostTabFamily(original,data,row.Id,field,children,out _,out _,out _,summaryGroup:true) ? children : null;

    internal static bool SupportsSummaryGroupText(SqlEstimateIdentityOriginal original, CostSummaryData? data,
        IReadOnlyList<long> members, string name, string unit, string field)
    {
        if (field is not ("name" or "unit") || original.Owner is not
            { Kind: "kp", Locked: false, Schema32Fixture: true, Form: "" or "kp", CompanyId: null or >0,
                StageOf: null, AgreementId: null, BaseContractId: null, AnnexNumber: "" } ||
            data?.Origin?.ContractId != original.Owner.ContractId || members.Count is < 2 or > EstimateDragPlan.MaxPositions)
            return false;
        var ids = members.Order().ToArray();
        if (ids.Distinct().Count() != ids.Length || ids.Any(id => !SupportsCostTabRootText(original,id,field) ||
            !OrdinarySummaryGroupMetadata(original.Rows[id].Extra.Value as string))) return false;
        var key = MaterialsMerge.IdentityKey(name, unit);
        if (!original.Rows.Values.Where(row => row.Parent is null && row.Outside != true &&
            MaterialsMerge.IdentityKey(row.Name.Value as string,row.Unit.Value as string) == key)
            .Select(row => row.Id).Order().SequenceEqual(ids)) return false;
        var displayed = data!.Rows.Where(row => MaterialsMerge.IdentityKey(row.Name,row.Unit) == key).OrderBy(row => row.Id).ToArray();
        if(!displayed.Select(row => row.Id).SequenceEqual(ids))return false;
        var complexSize=0;
        foreach(var row in displayed)
        {
            var native=original.Rows[row.Id];
            if(!row.ProcurementIdentityKnown || row.SystemId!=native.System || row.Name!=(native.Name.Value as string??"") ||
                row.Unit!=(native.Unit.Value as string??"") || row.Work!=EstimateStatistics.IsWorkName(row.Name))return false;
            if(ComplexSummaryGroupMember(original,row,field))
            {
                if(SummaryGroupFamily(original,data,row,field) is not {} children ||
                    (complexSize+=1+children.Length)>MaxProvenFamilyComponents)return false;
            }
            else if(row is not {Kids:false,ComponentCost:0m,Fact:false,FactPrice:null})return false;
        }
        return true;
    }

    private static bool SummaryGroupReclassification(SqlEstimateIdentityOriginal original,IReadOnlyList<long> members,string field,string input) =>
        field=="name" && members.Any(id=>EstimateStatistics.IsWorkName(original.Rows[id].Name.Value as string??"")!=EstimateStatistics.IsWorkName(input.Trim()));

    internal static bool RequiresSummaryGroupNativeProof(SqlEstimateIdentityOriginal original,CostSummaryData data,
        IReadOnlyList<long> members,string field,string input,SqlLinkedFinancialGraph.Snapshot? shownGraph=null)
    {
        var ids=members.ToHashSet();
        return HasSummaryGroupDraftLines(shownGraph,ids) || original.Owner.CompanyId is >0 || SummaryGroupReclassification(original,members,field,input) ||
            data.Rows.Any(row=>ids.Contains(row.Id) && ComplexSummaryGroupMember(original,row,field,input));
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
            SummaryGroupDraftWitness? draft=null;
            if(HasSummaryGroupDraftLines(shownGraph,ids))
            {
                if(shownGraph is not {HasCompleteNativeSnapshot:true} || shownGraph.OwnerId!=original.Owner.ContractId ||
                    SummaryGroupReclassification(original,members,field,input) || data.Rows.Any(row=>ids.Contains(row.Id) &&
                        (row.NativeProcurementId is not null || row.Supplier.Length!=0 || ComplexSummaryGroupMember(original,row,field,input))))throw InvalidSummaryGroup();
                draft=ReadSummaryGroupDraftWitness(conn,tx,original.Owner.ContractId,members,ct);
                if(!MatchesSummaryGroupDraftGraph(shownGraph,ids,draft.Lines))throw InvalidSummaryGroup();
            }
            foreach(var row in data.Rows.Where(row=>ids.Contains(row.Id) && ComplexSummaryGroupMember(original,row,field,input)))
            {
                if(SummaryGroupFamily(original,data,row,field) is not {} children || (size+=1+children.Length)>MaxProvenFamilyComponents ||
                    !MatchesCostTabFamily(original,data,row.Id,field,children,out var plans,out var facts,out var rootFact,summaryGroup:true))
                    throw InvalidSummaryGroup();
                families.Add(row.Id,new(Array.AsReadOnly(children),ReadExcelReplacementFamily(conn,tx,original.Owner,children,ct,pin:false,
                    unlinked:true,retainedPlans:plans,retainedFacts:facts,retainedRootFact:rootFact),plans,facts,rootFact));
            }
            var command=CreateCore(original,field,members,input,Guid.NewGuid(),session,null,costTabRootText:false,
                summaryGroupKey:MaterialsMerge.IdentityKey(name,unit),summaryGroupFamilies:families,summaryGroupDraft:draft);
            if(command.SummaryGroupKindChange && !MatchesGroupReclassificationBasis(original,data))throw InvalidSummaryGroup();
            command.RequireGroup(conn,tx,terminal:false);
            command.RequireSummaryGroupProof(conn,tx,ct,writing:false);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        },CancellationToken.None);

    private static bool MatchesGroupReclassificationBasis(SqlEstimateIdentityOriginal original,CostSummaryData data) =>
        data.DocumentTotals is {Kind:"kp"} totals && totals.Id==original.Owner.ContractId &&
        totals.Form==original.Owner.Form && totals.Smr==data.SmrContract;

    private static SqlWriteDependencyException InvalidSummaryGroup()=>new("Изменился исходный состав группы Сводной или зависимости позиции.");

    private void RequireSummaryGroupProof(SqlConnection conn,SqlTransaction tx,CancellationToken token,bool writing)
    {
        if(summaryGroupDraft is {} draft)
        {
            var actual=ReadSummaryGroupDraftWitness(conn,tx,original.Owner.ContractId,selected,token);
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
        foreach(var (root,family) in summaryGroupFamilies??new Dictionary<long,ExcelReplacementFamily>())
        {
            token.ThrowIfCancellationRequested();
            var plan=family.RetainedPlans?.GetValueOrDefault(root);
            SqlFinancialGraphCommand.RequireIndependentCompanyRow(conn,tx,original.Owner,root,token,
                knownChildren:family.Children.Select(c=>c.Id).ToArray(),retainedRootPlan:plan>0?plan:null);
            if(ReadExcelReplacementFamily(conn,tx,original.Owner,family.Children,token,pin:writing,unlinked:true,
                retainedPlans:family.RetainedPlans,retainedFacts:family.RetainedFacts,retainedRootFact:family.RetainedRootFact)!=family.Digest)
                throw InvalidSummaryGroup();
        }
    }

    // Existing leaf guard pins exact draft-act edges and native values;
    // other acts/rows do not get a new global lock or a synthetic write.
    internal sealed record SummaryGroupDraftLine(long Id,long Position,long Act,SqlWriteValue Qty,SqlWriteValue Price,SqlWriteValue Work);
    private sealed record SummaryGroupDraftWitness(string Digest,long[] Acts,SummaryGroupDraftLine[] Lines);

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
        IReadOnlyList<long> selected,CancellationToken token)
    {
        var lines=new List<SummaryGroupDraftLine>();var seen=new HashSet<long>();
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            foreach(var chunk in selected.Order().Chunk(128))
            {
                using var cmd=new SqlCommand{Connection=conn,Transaction=tx};
                BindCostTabLeafReferenceProbe(cmd,chunk,tx.IsolationLevel==System.Data.IsolationLevel.ReadCommitted,owner);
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
                if(reader.NextResult())throw InvalidSummaryGroup();
            }
        });
        if(lines.Count==0)throw InvalidSummaryGroup();
        return new(digest,lines.Select(l=>l.Act).Distinct().Order().ToArray(),lines.ToArray());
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

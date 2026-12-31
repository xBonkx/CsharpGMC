using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // Stable top-to-bottom order for the receipt; the native preimage owns each
    // procurement's actual parent and its original PK (a separate ID namespace).
    private sealed record PositionRemoval(long[] Ids,long[] ProcurementIds,long[] RetainedIds,int? RootSectionOrder);
    internal sealed record PositionRemovalSelection(HashSet<long> Physical,long[] Retained);
    // Admission on the dispatcher only needs the fully checked family and its
    // retained count. Do not sort the exact peer IDs merely to discard the plan.
    private sealed record PositionRemovalFamily(HashSet<long> Physical,IReadOnlyCollection<long> Retained)
    {
        internal PositionRemovalSelection Materialize()
        {
            // The assessment owns this array; no caller sees it before the
            // materialization boundary. A hash-set family needs its own array.
            var retained=Retained as long[] ?? Retained.ToArray();
            Array.Sort(retained);
            return new(Physical,retained);
        }
    }
    internal bool IsPositionRemoval => resize?.Removal is not null;

    internal static bool SupportsPositionRemoval(SqlEstimateIdentityOriginal identity,SqlFinancialGraphOriginal financial,
        IReadOnlyList<long> ids,EstimateDocument? displayed=null)
    {
        if(PositionRemovalMembers(identity,financial,ids) is null)return false;
        if(identity.Owner.Form!="kp")return true;
        try
        {
            var first=identity.Rows[ids[0]];
            if(first.Parent is null)_=RootRemovalSectionOrder(identity,displayed,first.System);
            else if(ids.Count==2 && first.System!=identity.Rows[ids[1]].System)
                _=IndependentRemovalSections(identity,displayed,[first.System,identity.Rows[ids[1]].System]);
            return true;
        }
        catch(SqlWriteDependencyException){return false;}
    }

    // Only the touched section is needed, including a one-section document.
    // ReadResize already reads and fingerprints this exact header in every phase.
    private static int RootRemovalSectionOrder(SqlEstimateIdentityOriginal owner,EstimateDocument? document,long section)
    {
        if(section is <1 or >int.MaxValue || document is null || document.ContractId!=owner.Owner.ContractId || document.Locked ||
            document.NativeSectionOrders is not {} orders || !orders.TryGetValue((int)section,out var value) || value is not int order ||
            document.NativeSectionSources is not {} sources || !sources.TryGetValue((int)section,out var source) || source.HasValue ||
            document.Rows.Where(r=>r.IsSystem && r.SystemId==section).Take(2).ToArray() is not [{ParentSystemId:null}])
            throw RemovalChanged();
        return order;
    }

    private static SqlSectionOrderOriginal IndependentRemovalSections(SqlEstimateIdentityOriginal owner,
        EstimateDocument? document,long[] systems)
    {
        if(document is null)throw RemovalChanged();
        var sections=SqlSectionOrderOriginal.FromDisplayed(owner.Owner,document);
        if(sections.Entries.Count(entry=>systems.Contains(entry.Id) && entry.ParentId is null && entry.StageSource is null)!=2)
            throw RemovalChanged();
        return sections;
    }

    // Named ordinary КП admits explicit direct components under at most two
    // surviving roots in one section, or one child each in two independent
    // root sections. The section witness is required for the latter.
    // Standalone roots bind the surviving standalone peers in their section
    // plus its native order. No peer belongs to the write/restore vector.
    internal static bool SupportsPositionRemovalOwner(SqlEstimateIdentityOriginal identity,IReadOnlyList<long> ids) =>
        identity.Owner is { Schema32Fixture:true,Kind:"kp",Form:"" or "kp",Locked:false,StageOf:null,AgreementId:null,
            BaseContractId:null,AnnexNumber:"" } && identity.EstimateCells &&
        (identity.Owner.Form=="" || identity.Owner.CompanyId is null && SupportsExcelReplacementOwner(identity) &&
            NamedRemovalSelection(identity,ids));

    private const int MaxNamedStandaloneRemoval=16;

    private static bool NamedRemovalSelection(SqlEstimateIdentityOriginal identity,IReadOnlyList<long> ids)
    {
        if(ids.Count is <1 or >EstimateDragPlan.MaxPositions || !identity.Rows.TryGetValue(ids[0],out var first))return false;
        if(first.Parent is not long firstParent)return ids.Count<=MaxNamedStandaloneRemoval && ids.All(id=>
            identity.Rows.TryGetValue(id,out var row) && row.Parent is null && row.System==first.System && !identity.HasChildren(id));
        long? second=null;
        foreach(var id in ids)
        {
            if(!identity.Rows.TryGetValue(id,out var row) || row.Parent is not long parent)return false;
            if(row.System!=first.System && (ids.Count!=2 || parent==firstParent))return false;
            if(parent!=firstParent && (second??=parent)!=parent)return false;
        }
        return true;
    }

    // Legacy Del owns an explicit selection and its direct children, never the
    // unselected parent of a selected child. Keep those live relatives in
    // the same native family witness, never in the write or restore IDs.
    private static PositionRemovalFamily? PositionRemovalMembers(SqlEstimateIdentityOriginal identity,SqlFinancialGraphOriginal financial,
        IReadOnlyList<long> ids)
    {
        if(ids.Count is <1 or >EstimateDragPlan.MaxPositions ||
            !SupportsPositionRemovalOwner(identity,ids) ||
            financial.HistoricalSale is not null || !financial.EstimateCells || identity.Owner!=financial.Identity ||
            identity.Nonce!=financial.FixtureNonce || financial.Graph.OwnerId!=identity.Owner.ContractId ||
            financial.Graph is not {HasCompleteNativeSnapshot:true,HasLinkedWarmTerms:false} && DependentReplacement(financial.Graph))return null;
        var plan=AssessPositionRemovalFamily(identity,financial.Graph.Cells,ids);
        // The pure family plan is not SQL admission. Surviving families must
        // still be bound to the complete, independent native graph.
        return plan is {Retained.Count:>0} &&
            (financial.Graph is not {HasCompleteNativeSnapshot:true,HasLinkedWarmTerms:false} ||
                DependentReplacement(financial.Graph) || financial.SummaryLink is not null) ? null : plan;
    }

    internal static PositionRemovalSelection? PlanPositionRemovalFamily(SqlEstimateIdentityOriginal identity,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> cells,IReadOnlyList<long> ids) =>
        AssessPositionRemovalFamily(identity,cells,ids)?.Materialize();

    private static PositionRemovalFamily? AssessPositionRemovalFamily(SqlEstimateIdentityOriginal identity,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> cells,IReadOnlyList<long> ids)
    {
        static bool Ordinary(SqlEstimateIdentityOriginal.Row row) => row is
            {Id:>0,System:>0,SourceOwner:null,StageSource:null,Outside:false} &&
            row.Extra.Value is (null or string) && OrdinarySummaryGroupMetadata(row.Extra.Value as string);
        var chosen=ids.ToHashSet();
        if(chosen.Count!=ids.Count)return null;
        var retainedRoots=new HashSet<long>();
        foreach(var id in ids)
        {
            if(!identity.Rows.TryGetValue(id,out var row) || !Ordinary(row))return null;
            if(row.Parent is not long parent)continue;
            if(!identity.Rows.TryGetValue(parent,out var root) || !Ordinary(root) ||
                root.Parent.HasValue || root.System!=row.System || identity.HasChildren(id))return null;
            if(!chosen.Contains(parent))retainedRoots.Add(parent);
        }
        // On an ordinary physical row, manual area is a per-unit display
        // operand, not the quantity of its parent. Ordinary excludes both
        // the summary and its collapsed originals (m2_sys/m2_order).
        bool LocalFamily(SqlEstimateIdentityOriginal.Row row)
        {
            if(!Ordinary(row) || !(row.Manual.Value is null ||
                row.Manual.Value is double area && area>=0d && area<=(double)NumberText.MaxNumber))return false;
            if(row.Formulas.Value is null or "" or "{}")return true;
            // КП freezes temporary cell picks into arithmetic on save. Reuse
            // the order/copy grammar, with native FLOATs from this very graph;
            // it rejects stale results, reference tokens and child sale/СМР.
            bool Float(string field,out double? number)
            {
                number=null;
                if(!cells.TryGetValue(Target(row.Id,field),out var value) || value.Value is not (null or double))return false;
                number=(double?)value.Value;
                return true;
            }
            return row.Formulas.Value is string map && cells.TryGetValue(Target(row.Id,"formulas"),out var raw) &&
                raw.Equals(row.Formulas) && Float("qty",out var qty) && row.Quantity.MatchesNative(qty) &&
                Float("price",out var sale) && Float("purchase_price",out var plan) && Float("work_price",out var work) &&
                new SqlPositionOrderOriginal.ColorFormulaNative(row.Id,row.Parent.HasValue,map,qty,sale,plan,work).IsLocal;
        }
        if(retainedRoots.Count==0 && !ids.Any(identity.HasChildren))
        {
            if(identity.Owner.Form!="kp")return new(chosen,Array.Empty<long>());
            if(ids.Count is <1 or >MaxNamedStandaloneRemoval)return null;
            var section=identity.Rows[ids[0]].System;
            if(ids.Any(id=>identity.Rows[id].System!=section || identity.Rows[id].Parent.HasValue ||
                !LocalFamily(identity.Rows[id])))return null;
            // Validate and collect exact peer IDs in one enumeration of the
            // immutable identity map. Abort on the first invalid local peer;
            // the truncated sequence is never returned as a valid assessment.
            bool valid=true;
            var peers=identity.Rows.Values.Where(row=>row.System==section && row.Parent is null &&
                !chosen.Contains(row.Id) && !identity.HasChildren(row.Id))
                .TakeWhile(row=>valid=LocalFamily(row)).Select(row=>row.Id).ToArray();
            return valid && peers.Length!=0?new(chosen,peers):null;
        }
        var physical=new HashSet<long>(chosen);
        var retained=new HashSet<long>(retainedRoots);
        if(retainedRoots.Any(id=>!LocalFamily(identity.Rows[id])))return null;
        foreach(var row in identity.Rows.Values)
            if(row.Parent is long parent && (chosen.Contains(parent) || retainedRoots.Contains(parent)))
            {
                if(identity.Rows[parent].Parent.HasValue || identity.Rows[parent].System!=row.System ||
                    !Ordinary(row) || identity.HasChildren(row.Id))return null;
                if(retainedRoots.Contains(parent))
                {
                    if(!LocalFamily(row))return null;
                    if(!chosen.Contains(row.Id))retained.Add(row.Id);
                }
                else physical.Add(row.Id);
            }
        return physical.Count+retained.Count<=EstimateDragPlan.MaxPositions?
            new(physical,retained):null;
    }

    internal static Task<SqlWritePreparedCommand> PreparePositionRemovalAsync(string connection,SqlEstimateIdentityOriginal owner,
        SqlFinancialGraphOriginal financial,EstimateDocument document,EstimateRow[] displayed,SqlWriteFeedCursor shown,Guid session) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,owner.Nonce,(conn,tx,ct)=>
        {
            var selected=displayed.OrderBy(row=>row.SortKey).ToArray();
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(shown) || checkpoint.Cursor.Version!=shown.Version ||
                !checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) || owner.Owner.ProtocolEpoch!=shown.ProtocolEpoch ||
                PositionRemovalMembers(owner,financial,selected.Select(row=>(long)row.Id).ToArray()) is not {} family ||
                document.ContractId!=owner.Owner.ContractId || document.Locked ||
                document.MoneyFromStages || document.NativePositionOrders is not {} orders || orders.Count!=document.Positions ||
                selected.Any(row=>row.SortKey<0 || row.SortKey>=document.Rows.Count || !ReferenceEquals(document.Rows[row.SortKey],row)))
                throw RemovalChanged();
            var selection=family.Materialize();
            var members=selection.Physical;
            bool MatchesShown(EstimateRow row) => row.SortKey>=0 && row.SortKey<document.Rows.Count &&
                ReferenceEquals(document.Rows[row.SortKey],row) && !row.IsSystem && !row.IsAreaSummary && !row.OutOfKp &&
                row.IsSub==row.ParentPositionId.HasValue && owner.Rows.TryGetValue(row.Id,out var native) &&
                native.Parent==row.ParentPositionId && native.System==row.SystemId && native.Manual.MatchesNative(row.AreaManual) &&
                row.Formulas==(native.Formulas.Value as string??"");
            var physical=selected;
            if(members.Count!=selected.Length || selection.Retained.Length!=0)
            {
                var retained=selection.Retained.ToDictionary(id=>id,_=>false);
                var ordered=new List<EstimateRow>(members.Count);
                foreach(var row in document.PositionsInOrder)
                {
                    if(members.Contains(row.Id))ordered.Add(row);
                    else if(retained.TryGetValue(row.Id,out var seen))
                    {
                        if(seen || !MatchesShown(row))throw RemovalChanged();
                        retained[row.Id]=true;
                    }
                }
                if(retained.ContainsValue(false))throw RemovalChanged();
                physical=ordered.ToArray();
            }
            var ids=physical.Select(row=>(long)row.Id).ToArray();
            if(ids.Length!=members.Count || !members.SetEquals(ids) || physical.Any(row=>!MatchesShown(row)))throw RemovalChanged();
            var systems=ids.Select(id=>owner.Rows[id].System).Distinct().ToArray();
            var sections=owner.Owner.Form=="kp" && systems.Length>1?IndependentRemovalSections(owner,document,systems):null;
            var touched=systems.ToHashSet();
            int? rootOrder=owner.Owner.Form=="kp" && physical.All(row=>!row.IsSub)?
                RootRemovalSectionOrder(owner,document,systems[0]):null;
            var source=ReadResize(conn,tx,owner,systems,ids,[],ct,retainedIds:selection.Retained,rootSectionOrder:rootOrder);
            var peers=orders.Where(e=>touched.Contains(e.Value.SystemId)).ToArray();
            if(peers.Length!=source.Orders.Count || peers.Any(e=>!source.Orders.TryGetValue(e.Key,out var order) ||
                e.Value.SystemId!=source.Sections[e.Key] || e.Value.Order!=order || e.Value.ParentId!=source.Parents[e.Key] ||
                source.Parents[e.Key] is long parent && (!source.Parents.TryGetValue(parent,out var grandParent) || grandParent.HasValue ||
                    source.Sections[parent]!=e.Value.SystemId)) ||
                source.Tables[1].Select(q=>Number(q,"position_id")).Distinct().Count()!=source.Tables[1].Count ||
                source.Tables[2].Count!=0 || source.Tables[3].Count!=0) throw RemovalChanged();
            var requireWorkPrices=rootOrder.HasValue || physical.Any(row=>row.IsSub);
            foreach(var native in source.Tables[0].Concat(source.RetainedRows))
            {
                var id=Number(native);
                bool ShownPrice(string field)=>native.TryGetValue(field,out var scalar) &&
                    financial.Graph.Cells.TryGetValue(Target(id,field),out var shownPrice) && shownPrice.MatchesNative(scalar);
                if(!MatchesResizeDisplayed(owner.Rows[id],native) || !ShownPrice("price") || !ShownPrice("purchase_price") ||
                    requireWorkPrices && (!ShownPrice("work_price") || !ShownPrice("work_sell") || !ShownPrice("work_cost")))
                    throw RemovalChanged();
            }
            var procurementIds=source.Tables[1].Select(q=>Number(q)).ToArray();
            if(procurementIds.Any(id=>id<=0) || procurementIds.Distinct().Count()!=procurementIds.Length)throw RemovalChanged();
            var removal=new PositionRemoval(ids,procurementIds,selection.Retained,rootOrder);
            RequirePositionRemovalBoundary(conn,tx,owner.Owner,removal,false,ct);
            // The common replacement proof compares all retained graph peers
            // and raw monetary terms. For this independent KP the only graph
            // delta is the physically removed IDs; no act/stage writer is used.
            ExcelReplacementTerms? terms=null;
            if(selection.Retained.Length!=0)
            {
                var retained=RetainReplacementPeers(financial.Graph,members);
                terms=new(retained,ReadDependentReplacementTerms(conn,tx,owner.Owner,retained,members,ct,
                    exactActChanges:[]),true);
            }
            var cmd=new SqlEstimateIdentityCommand(owner,new ResizePlan(systems,source,[],null,[],removal),
                Guid.NewGuid(),session,null,sections,terms);
            cmd.RequireExcelReplacementSections(conn,tx,ct);
            return SqlWriteExecutor.Prepare(cmd.Intent,cmd);
        },CancellationToken.None);

    private static SqlWriteDependencyException RemovalChanged() =>
        new("Удаление недоступно: позиция, порядок строк или связи КП изменились.");

    // In addition to ReadResize's exact native family and order, pin the independent
    // document ranges even when restoring into an empty section. Do not cascade
    // through another table's FK to procurement, or adopt a rehomed procurement ID.
    private static void RequirePositionRemovalBoundary(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        PositionRemoval removal,bool absent,CancellationToken ct)
    {
        var hold=tx.IsolationLevel==IsolationLevel.Snapshot?"":" WITH(HOLDLOCK)";
        using var cmd=new SqlCommand($"""
            SELECT 1 WHERE EXISTS(SELECT 1 FROM dbo.contracts d{hold} WHERE d.stage_of=@contract)
                OR EXISTS(SELECT 1 FROM dbo.contracts d{hold} WHERE d.base_contract_id=@contract)
                OR EXISTS(SELECT 1 FROM dbo.acts a{hold} WHERE a.contract_id=@contract)
                OR EXISTS(SELECT 1 FROM dbo.agreement_migration_links l{hold} WHERE l.document_id=@contract)
                OR OBJECTPROPERTY(OBJECT_ID(N'dbo.positions'),N'TableHasIdentity')<>1
                OR EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.positions') AND is_computed=1)
                OR (@hasProcurement=1 AND (
                    OBJECTPROPERTY(OBJECT_ID(N'dbo.procurement'),N'TableHasIdentity')<>1
                    OR EXISTS(SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.procurement') AND is_computed=1)
                    OR EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.procurement'))
                    OR (@absent=1 AND EXISTS(SELECT 1 FROM OPENJSON(@historic) WITH(id bigint '$') k
                        JOIN dbo.procurement q{hold} ON q.id=k.id))));
            SELECT tr.parent_id,CASE WHEN tr.type=N'TR' AND tr.parent_class=1 AND tr.is_instead_of_trigger=0
                    AND tr.is_not_for_replication=0 AND tr.name=N'gmc_v2_guard_'+CONVERT(nvarchar(16),tr.parent_id)
                    AND m.trigger_object_id=tr.object_id
                    AND m.definition_hash=HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(tr.object_id)))
                THEN OBJECT_DEFINITION(tr.object_id) END
            FROM sys.triggers tr LEFT JOIN dbo.gmc_write_guard_manifest m ON m.table_object_id=tr.parent_id
            WHERE @hasProcurement=1 AND tr.parent_id=OBJECT_ID(N'dbo.procurement') AND tr.is_disabled=0;
            """,conn,tx);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=owner.ContractId;
        var procurement=removal.ProcurementIds.Length!=0;
        cmd.Parameters.Add("@hasProcurement",SqlDbType.Bit).Value=procurement;
        cmd.Parameters.Add("@historic",SqlDbType.NVarChar,-1).Value=absent?JsonSerializer.Serialize(removal.ProcurementIds):"[]";
        cmd.Parameters.Add("@absent",SqlDbType.Bit).Value=absent;
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
        if(reader.Read() || !reader.NextResult())throw RemovalChanged();
        // Both normal installers use GuardDdl. Neither a matching name nor a
        // locally altered manifest is proof that a trigger only checks admission.
        if(procurement && (!reader.Read() || reader.IsDBNull(1) ||
            reader.GetString(1).Replace("\r\n","\n",StringComparison.Ordinal)!=
                SqlWriteProtocolSchema.GuardDdl("procurement",reader.GetInt32(0)).Replace("\r\n","\n",StringComparison.Ordinal)))
            throw RemovalChanged();
        if(reader.Read() || reader.NextResult())throw RemovalChanged();
    }

    private byte[] ResizeArtifact(ResizeState state)
    {
        if(resize!.Removal is not {} removal)return EncodeResizeProof(Intent,Nonce,state.Ids,state.Digest);
        // Bind the non-empty historic ID vector to its actual (possibly empty) state.
        return EncodeResizeProof(Intent,Nonce,removal.Ids,state.Digest)
            .Append(PositionRemovalState(state,removal)).ToArray();
    }

    private static byte PositionRemovalState(ResizeState state,PositionRemoval removal) =>
        state.Ids.Length==0?(byte)0:state.Ids.SequenceEqual(removal.Ids)?(byte)1:throw RemovalChanged();

    private void RequirePositionRemovalArtifact(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity request,
        ResizeState state,PositionRemoval removal,CancellationToken ct)
    {
        var bytes=SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,request,SqlWriteGeneratedIds.PayloadBytes(removal.Ids.Length)+33,ct);
        if(bytes is null || bytes[^1]!=PositionRemovalState(state,removal))throw RemovalChanged();
        VerifyResizeProof(bytes[..^1],request,Nonce,removal.Ids,state.Digest);
    }
}

using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Complete bounded existing position tree in one admitted section.
/// Same-system order only; all native source links, outside flags, and related
/// documents remain unchanged. Uses the structural-only identity and guards.</summary>
internal sealed class SqlPositionOrderOriginal
{
    internal const int MaxPositions = EstimateDragPlan.MaxPositions;
    internal SqlSectionIdentity Identity { get; }
    internal long SystemId { get; }
    internal long? SystemParent { get; }
    internal long? SystemStageSource { get; }
    internal IReadOnlyList<SqlSectionOrderOriginal.Entry> Entries { get; }
    // Transaction-local proof only. It is not a newer writer original and
    // must not be used to overwrite a colleague's independent numeric edit.
    internal string? ColorFormulaDigest { get; private init; }
    internal string? StageAllocationDigest { get; private init; }
    internal long ContractId=>Identity.ContractId;
    internal Guid ProtocolEpoch=>Identity.ProtocolEpoch;

    private SqlPositionOrderOriginal(SqlSectionIdentity identity,long systemId,long? systemParent,long? systemStageSource,
        IEnumerable<SqlSectionOrderOriginal.Entry> entries, int minEntries = 2)
    {
        Identity=identity; SystemId=systemId; SystemParent=systemParent; SystemStageSource=systemStageSource;
        Entries=SqlSectionOrderOriginal.CaptureBoundedTree(entries,MaxPositions,minEntries);
    }

    // The full native tree is taken from the same authoritative Snapshot as
    // the visible positions and contract identity. Never adopt later SQL order
    // values just because their displayed sibling order happens to match.
    internal static SqlPositionOrderOriginal FromDisplayed(SqlSectionIdentity identity,
        EstimateDocument document, int systemId, int minEntries = 2)
    {
        if (!identity.Schema32Fixture || identity.ContractId != document.ContractId ||
            identity.Locked || document.Locked ||
            document.NativePositionOrders is not { } native ||
            document.NativeSectionSources is not { } sources ||
            !sources.TryGetValue(systemId, out var source))
            throw new SqlWriteDependencyException("Exact displayed position tree is unavailable.");
        var section = document.Rows.SingleOrDefault(r => r.IsSystem && r.SystemId == systemId)
            ?? throw new SqlWriteDependencyException("Displayed section is unavailable.");
        var displayed = document.Rows.Where(r => !r.IsSystem && r.SystemId == systemId);
        var entries = native.Where(p => p.Value.SystemId == systemId)
            .Select(p => p.Value.Order is int order
                ? new SqlSectionOrderOriginal.Entry(p.Key, p.Value.ParentId, order, p.Value.StageSource, p.Value.Outside)
                : throw new SqlWriteDependencyException("Exact native position order is unavailable."));
        var original = new SqlPositionOrderOriginal(identity, systemId, section.ParentSystemId, source, entries, minEntries);
        if (!SqlSectionOrderOriginal.MatchesDisplayedTree(original.Entries,
            displayed.Select(r => ((long)r.Id, (long?)r.ParentPositionId)), MaxPositions, minEntries))
            throw new SqlWriteDependencyException("Displayed position membership or order is incomplete.");
        return original;
    }

    internal static Task<SqlPositionOrderOriginal> CaptureOwnedSchema32Async(string cs,string nonce,long contractId,
        long systemId,CancellationToken token=default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>Read(conn,tx,contractId,systemId,ct),token);

    internal static bool SupportsPlainColorOwner(SqlSectionIdentity owner) =>
        // A company on an ordinary non-legal KP is not a linked financial
        // parent. Its exact native ID already participates in the structural
        // identity, contract field dependency and both transaction readbacks.
        owner is { Kind:"kp", Schema32Fixture:true, Locked:false, StageOf:null, CompanyId:null or >0,
            AgreementId:null, BaseContractId:null, AnnexNumber:"", Form:"" or "kp" };

    internal static bool SupportsMaterialsOrderOwner(SqlSectionIdentity owner) =>
        owner is { Kind:"kp", Locked:false, AgreementId:null, BaseContractId:null, AnnexNumber:"",
            Schema32Fixture:true } &&
        (owner.StageOf is null || owner.StageOf > 0 && owner.StageOf != owner.ContractId &&
            owner.ParentKind=="kp" && owner.ParentBaseId is null);

    // Flat visible Materials only. A linked stage section can also contain
    // local independent rows (native NULL stage_src, not an allocation).
    // Only positive distinct references may own an allocation. The physical
    // section, complete membership and each original NULL/ID remain pinned.
    internal bool MatchesMaterialsOrder(IReadOnlyList<long> shown,bool stageMaterialFamilies=false) =>
        SupportsMaterialsOrderOwner(Identity) &&
        (stageMaterialFamilies ? Identity.StageOf.HasValue && Entries.Any(e=>e.ParentId.HasValue) &&
            Entries.All(e=>e.Outside==false) : Entries.All(e=>e.ParentId is null && e.Outside!=true)) &&
        (SystemStageSource is null ? Entries.All(e=>e.StageSource is null) : HasExactStageSources()) &&
        SqlSectionOrderOriginal.InDisplayOrder(Entries).Select(e=>e.Id).SequenceEqual(shown);

    private bool HasExactStageSources()
    {
        if (!Identity.StageOf.HasValue || SystemStageSource is not > 0) return false;
        var sources=new HashSet<long>();
        return Entries.All(e=>e.Outside==false &&
            (e.StageSource is null || e.StageSource is long source && source>0 && sources.Add(source)));
    }

    // Saving a displayed sorted order is structural; unlike a temporary sort it
    // must not change the meaning of a formula, area summary or linked record.
    // Reuse the same native plain root eligibility as the scalar writer; no
    // new business DML or alternative order mechanism.
    private static readonly string ColorOrderEligibilitySql = SqlPlainPositionRead.PlainComponentFamilyReceiptEligibility + " " + """
        AND p.out_of_kp=0 AND p.area_manual IS NULL
        AND (p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR
            CONVERT(varbinary(max),p.extra_json)=CONVERT(varbinary(max),N'{}'))
        """;
    internal static readonly string PlainColorOrderFilterSql = ColorOrderEligibilitySql + " " + """
        AND (p.formulas IS NULL OR DATALENGTH(p.formulas)=0 OR
            CONVERT(varbinary(max),p.formulas)=CONVERT(varbinary(max),N'{}'))
        """;

    // A material family reorder must not normalize an invalid stage-source
    // relationship or operate on a position with an unproved procurement.
    // The existing complete membership read fails if even one row is absent.
    internal static readonly string StageMaterialFamilyFilterSql = """
        AND p.out_of_kp=0 AND p.area_manual IS NULL
        AND (p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR
            CONVERT(varbinary(max),p.extra_json)=CONVERT(varbinary(max),N'{}'))
        AND (p.stage_src IS NULL OR EXISTS(
            SELECT 1 FROM dbo.positions src LEFT JOIN dbo.positions root ON root.id=p.parent_id
            WHERE src.id=p.stage_src AND src.stage_src IS NULL AND src.out_of_kp=0
              AND ((p.parent_id IS NULL AND src.parent_id IS NULL) OR
                   (p.parent_id IS NOT NULL AND root.stage_src IS NOT NULL AND src.parent_id=root.stage_src))))
        """ + " " + SqlPlainPositionRead.MaterialPlanMarkupProcurementAbsent;

    internal readonly record struct ColorFormulaNative(long Id,bool Component,string? Map,
        double? Quantity,double? Sale,double? Plan,double? Work)
    {
        internal bool IsLocal =>
            (Quantity is not double q || double.IsFinite(q)) && (Sale is not double sale || double.IsFinite(sale)) &&
            (Plan is not double plan || double.IsFinite(plan)) && (Work is not double work || double.IsFinite(work)) &&
            (!Component || (Sale is null or 0d) && Work is null) &&
            // The common copy/editor parser admits only local arithmetic with
            // exactly matching native FLOATs. A child can own qty/plan only.
            SqlSystemCopyCommand.CopyFormulaValuesMatch(Map,true,Quantity,Component ? null : Sale,
                Plan,Component ? null : Work);
    }

    internal static string ColorFormulaEvidence(IReadOnlyList<ColorFormulaNative> values) =>
        SqlWriteFingerprint.ComputeEvidence(w=>
        {
            w.Write(values.Count);
            foreach (var v in values)
            {
                if (!v.IsLocal) throw new SqlWriteDependencyException("Недоступна точная локальная арифметика позиции.");
                w.Write(v.Id); w.Write(v.Component);
                SqlWriteBinaryCodec.Scalar(w,SqlWriteValue.From(v.Map));
                SqlWriteBinaryCodec.Scalar(w,SqlWriteValue.From(v.Quantity));
                SqlWriteBinaryCodec.Scalar(w,SqlWriteValue.From(v.Sale));
                SqlWriteBinaryCodec.Scalar(w,SqlWriteValue.From(v.Plan));
                SqlWriteBinaryCodec.Scalar(w,SqlWriteValue.From(v.Work));
            }
        });

    internal static SqlPositionOrderOriginal Read(SqlConnection conn,SqlTransaction tx,long contractId,long systemId,
        CancellationToken token=default,bool plainColorOrder=false,bool colorFormulaOrder=false,
        SqlSectionIdentity? stageAllocationOwner=null,bool stageMaterialFamilies=false)
    {
        if (colorFormulaOrder && !plainColorOrder) throw new ArgumentException("Local arithmetic requires the saved color order.");
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        if(systemId<=0) throw new ArgumentOutOfRangeException(nameof(systemId));
        var join=plainColorOrder ?
            "JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id" : "";
        var filter=plainColorOrder ? colorFormulaOrder ? ColorOrderEligibilitySql : PlainColorOrderFilterSql :
            stageMaterialFamilies ? StageMaterialFamilyFilterSql : "";
        var formulaColumns=colorFormulaOrder ? ",p.formulas,p.qty,p.price,p.purchase_price,p.work_price" : "";
        using var cmd=new SqlCommand(SqlSectionOrderOriginal.OwnedIdentitySql + "\n" + $"""
            SELECT sy.parent_id,sy.stage_sys_src FROM dbo.systems sy WHERE sy.id=@system AND sy.contract_id=@id
              AND (sy.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.systems root
                  WHERE root.id=sy.parent_id AND root.contract_id=@id AND root.parent_id IS NULL));
            SELECT TOP(@limit) p.id,p.parent_id,p.[order],p.stage_src,p.out_of_kp{formulaColumns} FROM dbo.positions p {join}
            WHERE p.system_id=@system
              AND NOT EXISTS(SELECT 1 FROM dbo.positions parent JOIN dbo.positions child ON child.parent_id=parent.id
                  WHERE parent.system_id=@system AND child.system_id<>@system)
              {filter}
            ORDER BY p.id;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=systemId;
        cmd.Parameters.Add("@limit",SqlDbType.Int).Value=MaxPositions+1;
        if (stageAllocationOwner is not null)
        {
            if (stageAllocationOwner.ContractId!=contractId)
                throw new SqlWriteDependencyException("Stage allocation owner changed.");
            SqlSystemCopyCommand.AppendAllocationsRead(cmd,stageAllocationOwner,selectedStageOnly:true);
        }
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var identity=SqlSectionIdentity.ReadOwned(reader,contractId,token);
        if(identity.Locked || plainColorOrder && !SupportsPlainColorOwner(identity) ||
            stageMaterialFamilies && (!SupportsMaterialsOrderOwner(identity) || identity.StageOf is null) ||
            !reader.NextResult() || !reader.Read())
            throw new SqlWriteDependencyException("Signed or ineligible section for position order.");
        var parent=reader.IsDBNull(0)?(long?)null:SqlInteger.ReadInt64(reader,0);
        var source=reader.IsDBNull(1)?(long?)null:SqlInteger.ReadInt64(reader,1);
        if(plainColorOrder && source.HasValue || reader.Read() || !reader.NextResult())
            throw new SqlWriteDependencyException("Ambiguous or linked section.");
        var formulas=colorFormulaOrder ? new List<ColorFormulaNative>() : null;
        var entries=ReadMembers(reader,token,formulas);
        string? allocations=null;
        if(stageAllocationOwner is not null)
        {
            if(identity!=stageAllocationOwner || !reader.NextResult())
                throw new SqlWriteDependencyException("Stage allocation owner changed.");
            allocations=SqlStageCreationCommand.ReadRestDigestResults(reader,token);
        }
        else if(reader.NextResult()) throw new InvalidDataException("Unexpected position order result.");
        token.ThrowIfCancellationRequested();
        return new(identity,systemId,parent,source,entries)
            { ColorFormulaDigest=formulas is null ? null : ColorFormulaEvidence(formulas), StageAllocationDigest=allocations };
    }

    internal static IReadOnlyList<SqlSectionOrderOriginal.Entry> ReadMembers(SqlDataReader reader, CancellationToken token,
        List<ColorFormulaNative>? formulas=null)
    {
        var entries=new List<SqlSectionOrderOriginal.Entry>(Math.Min(256,MaxPositions));
        var budget=formulas is null ? null : new SqlFeedProjectionBudget();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(reader.IsDBNull(2)) throw new SqlWriteDependencyException("Exact native position order is unavailable.");
            entries.Add(new(SqlInteger.ReadInt64(reader,0),reader.IsDBNull(1)?null:SqlInteger.ReadInt64(reader,1),
                SqlInteger.ReadInt32(reader,2),reader.IsDBNull(3)?null:SqlInteger.ReadInt64(reader,3),
                reader.IsDBNull(4)?null:SqlFlag.Read(reader,4)));
            if(entries.Count>MaxPositions) throw new SqlWriteDependencyException("Position order exceeds bounded scope.");
            if (formulas is not null)
            {
                budget!.Charge(reader,5);
                double? Native(int ordinal)=>reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal);
                formulas.Add(new(entries[^1].Id,entries[^1].ParentId.HasValue,
                    reader.IsDBNull(5)?null:reader.GetString(5),Native(6),Native(7),Native(8),Native(9)));
            }
        }
        return entries;
    }

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach(var dependency in Identity.Dependencies()) yield return dependency;
        yield return new(new(SqlWriteEntity.Contract,ContractId,"locked"),SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.System,SystemId,"contract_id"),SqlWriteValue.From(ContractId));
        yield return new(new(SqlWriteEntity.System,SystemId,"parent_id"),SqlWriteValue.From(SystemParent));
        yield return new(new(SqlWriteEntity.System,SystemId,"stage_sys_src"),SqlWriteValue.From(SystemStageSource));
        foreach(var entry in Entries)
        {
            yield return new(new(SqlWriteEntity.Position,entry.Id,"system_id"),SqlWriteValue.From(SystemId));
            yield return new(new(SqlWriteEntity.Position,entry.Id,"parent_id"),SqlWriteValue.From(entry.ParentId));
            yield return new(new(SqlWriteEntity.Position,entry.Id,"stage_src"),SqlWriteValue.From(entry.StageSource));
            yield return new(new(SqlWriteEntity.Position,entry.Id,"out_of_kp"),SqlWriteValue.From(entry.Outside));
        }
    }

    internal bool SameScope(SqlPositionOrderOriginal other)=>Identity==other.Identity &&
        SystemId==other.SystemId && SystemParent==other.SystemParent && SystemStageSource==other.SystemStageSource &&
        Entries.SequenceEqual(other.Entries);

    // Receipt comparison owns the changed order values. Compare the complete
    // remaining native structure, including the one intended parent change.
    internal bool MatchesReadbackScope(SqlPositionOrderOriginal current, SqlWriteChange? parentChange = null)
    {
        if(current.Identity!=Identity || current.SystemId!=SystemId ||
            current.SystemParent!=SystemParent || current.SystemStageSource!=SystemStageSource ||
            current.Entries.Count!=Entries.Count) return false;
        for(var i=0;i<Entries.Count;i++)
        {
            var before=Entries[i];
            var after=current.Entries[i];
            var parent=parentChange is not null && parentChange.Target.Id==before.Id
                ? (long?)parentChange.Desired.Value : before.ParentId;
            if(after.Id!=before.Id || after.ParentId!=parent ||
                after.StageSource!=before.StageSource || after.Outside!=before.Outside) return false;
        }
        return true;
    }

    internal SqlPositionOrderOriginal Advance(SqlWriteReceipt receipt)
    {
        var orders=receipt.Changes.ToDictionary(c=>c.Target.Id,c=>Convert.ToInt32(c.After.Value));
        return new(Identity,SystemId,SystemParent,SystemStageSource,Entries.Select(e=>e with { Order=orders[e.Id] }));
    }
    internal SqlPositionOrderOriginal AdvanceHierarchy(SqlWriteReceipt receipt)
    {
        var parent=receipt.Changes.Single(c=>c.Target.Field=="parent_id");
        var orders=receipt.Changes.Where(c=>c.Target.Field=="order")
            .ToDictionary(c=>c.Target.Id,c=>Convert.ToInt32(c.After.Value));
        var parentId=parent.After.Value switch
        {
            null => (long?)null,
            long value when value>0 => value,
            _ => throw new InvalidDataException("Invalid confirmed native parent.")
        };
        return new(Identity,SystemId,SystemParent,SystemStageSource,Entries.Select(e=>e with
            { Order=orders[e.Id],ParentId=e.Id==parent.Target.Id?parentId:e.ParentId }));
    }
}

internal sealed class SqlPositionOrderCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_position_order";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    private readonly SqlPositionOrderOriginal original;
    private readonly SqlWriteScopePlan scope;

    internal bool IsPlainColorOrder { get; }
    internal bool HasColorFormulaProof { get; }
    internal bool HasStageMaterialFamilyProof { get; }
    internal bool RequiresTerminalJournalProof => IsPlainColorOrder || original.Identity.StageOf.HasValue;
    internal bool RequiresColorOrderNativeProof => IsPlainColorOrder &&
        RequiresColorOrderNativeProofFor(original.Identity,HasColorFormulaProof,original.Entries.Any(e=>e.ParentId.HasValue));

    internal static bool RequiresColorOrderNativeProofFor(SqlSectionIdentity owner,bool formulas,bool family) =>
        owner.CompanyId.HasValue || formulas || family;


    private SqlPositionOrderCommand(string nonce,SqlPositionOrderOriginal original,SqlWriteIntent intent,
        bool plainColorOrder=false,bool colorFormulaOrder=false,bool stageMaterialFamilies=false)
    {
        FixtureNonce=nonce; this.original=original; Intent=intent;
        IsPlainColorOrder=plainColorOrder; HasColorFormulaProof=colorFormulaOrder;
        HasStageMaterialFamilyProof=stageMaterialFamilies;
        // The admitted plain row writers all take the system Structure fence
        // shared; contract/stage/act structural writers use the common parent
        // fence. Exact membership, parent and native order are proved again in
        // Apply under these locks. Do not acquire thousands of redundant row
        // locks, or broaden this operation to an exclusive whole-contract lock.
        // Future membership writers must use the same parent/system barrier.
        // Legal/stage-local operations use the existing exclusive document
        // fence shared with act signatures and lifecycle. Ordinary parent KP
        // remains section-local: stage creation/allocation takes its State
        // exclusively, and admitted child-local acts do not read parent order.
        var exclusiveContract=original.Identity.Kind!="kp" || original.Identity.StageOf is not null ||
            original.Identity.AgreementId is not null;
        scope=new(original.Identity.IdentityScopes(exclusiveContract).Concat([
                new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)])
            .Concat(intent.Expectations.Where(e=>e.Target.Entity!=SqlWriteEntity.Position)
                .Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared))));
        if(scope.Requests.Count+2>SqlWriteScopeLocks.MaxRequests)
            throw new SqlWriteDependencyException("Complete reorder exceeds the transaction scope budget.");
    }

    // The preview owns only this section. Consume the projected rows once to collect
    // requested IDs and compare every unaffected position with its confirmed order.
    internal static SqlPositionOrderCommand FromDisplayedPlacement(string nonce,SqlSectionIdentity identity,
        EstimateDocument snapshot,EstimateDocument preview,int system,Guid session)
    {
        if(preview.ContractId!=identity.ContractId || preview.Locked || snapshot.Positions!=preview.Positions)
            throw new SqlWriteDependencyException("Изменилась смета перестановки.");
        var original=SqlPositionOrderOriginal.FromDisplayed(identity,snapshot,system); // proves the complete native/displayed tree
        using var stationary=snapshot.Rows.Where(r=>!r.IsSystem && r.SystemId!=system).GetEnumerator();
        var requested=new List<long>(original.Entries.Count);
        foreach(var row in preview.Rows)
        {
            if(row.IsSystem) continue;
            if(row.SystemId==system)
            {
                if(requested.Count==original.Entries.Count ||
                    !snapshot.NativePositionOrders!.TryGetValue(row.Id,out var prior) || prior.SystemId!=system ||
                    prior.ParentId!=row.ParentPositionId || row.IsSub!=row.ParentPositionId.HasValue)
                    throw new SqlWriteDependencyException("Изменился состав раздела.");
                requested.Add(row.Id);
            }
            else if(!stationary.MoveNext() || stationary.Current.Id!=row.Id || stationary.Current.SystemId!=row.SystemId ||
                stationary.Current.ParentPositionId!=row.ParentPositionId)
                throw new SqlWriteDependencyException("Перенос между системами пока недоступен в S-01.");
        }
        if(stationary.MoveNext()) throw new SqlWriteDependencyException("Изменился состав других разделов.");
        return CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,Guid.NewGuid(),requested);
    }

    // Explicit, frozen section-local sort. A temporary view sort still never
    // writes. The user saves the current displayed ordering, not a future live
    // rule which could silently re-sort as colleagues change their color.
    internal static bool SupportsPlainColorDisplay(EstimateRow row) =>
        !row.IsSystem && row.IsSub==row.ParentPositionId.HasValue && !row.IsAreaSummary &&
        !row.OutOfKp && !row.AreaManual.HasValue && row.Formulas.Length<=SqlWriteBinaryCodec.MaxTextLength;

    internal static bool NeedsColorFormulaProof(EstimateRow row) => row.Formulas is not ("" or "{}");

    internal static (SqlPositionOrderCommand Command, EstimateDocument Preview)? PlanColorOrder(
        string nonce,SqlSectionIdentity identity,EstimateDocument snapshot,int system,Guid session)
    {
        var rows=snapshot.Rows.Where(r=>!r.IsSystem && r.SystemId==system)
            .Take(SqlPositionOrderOriginal.MaxPositions+1).ToArray();
        if (!SqlPositionOrderOriginal.SupportsPlainColorOwner(identity) || snapshot.MoneyFromStages ||
            rows.Length is <2 or >SqlPositionOrderOriginal.MaxPositions ||
            rows.Any(r=>!SupportsPlainColorDisplay(r))) return null;
        var colorFormulaOrder=rows.Any(NeedsColorFormulaProof);
        if (colorFormulaOrder && rows.Any(r=>!new SqlPositionOrderOriginal.ColorFormulaNative(r.Id,r.IsSub,
            r.Formulas,(double)r.Qty,(double)r.Price,(double?)r.PurchasePrice,(double?)r.WorkPrice).IsLocal)) return null;
        var original=SqlPositionOrderOriginal.FromDisplayed(identity,snapshot,system);
        if (original.SystemStageSource.HasValue || original.Entries.Any(e=>e.StageSource.HasValue || e.Outside!=false)) return null;
        var sorted=EstimateViewProjection.Apply(snapshot.Rows,sort:EstimateViewProjection.ByColor)
            .Where(r=>!r.IsSystem && r.SystemId==system).Select(r=>(long)r.Id).ToArray();
        if (sorted.SequenceEqual(SqlSectionOrderOriginal.InDisplayOrder(original.Entries).Select(e=>e.Id))) return null;
        var preview=EstimateMovePreview.TryCreatePositionOrder(snapshot,system,sorted);
        return preview is null ? null : (CreateCore(nonce,original,Guid.NewGuid(),session,Guid.NewGuid(),sorted,plainColorOrder:true,colorFormulaOrder:colorFormulaOrder),preview);
    }

    // Company-owned KP, formula and family menus need this early read.
    // The ordinary scalar opening does not prove company roots, complete
    // families or every native formula operand.
    // The command retains the displayed orders, never a later SQL rebase.
    internal Task<bool> ProveDisplayedColorOrderAsync(string connection,SqlWriteFeedCursor displayed) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,FixtureNonce,(conn,tx,ct)=>
        {
            if (!RequiresColorOrderNativeProof || displayed.IsPartial ||
                displayed.ProtocolEpoch!=original.ProtocolEpoch) return false;
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:displayed);
            return !checkpoint.HistoryLost && checkpoint.Cursor.IsCompletedContinuationOf(displayed) &&
                checkpoint.EnabledKinds.Contains(FixtureKind) &&
                original.SameScope(SqlPositionOrderOriginal.Read(conn,tx,original.ContractId,original.SystemId,ct,plainColorOrder:true,
                    colorFormulaOrder:HasColorFormulaProof));
        },CancellationToken.None);

    internal static SqlPositionOrderCommand CreateOwnedSchema32(string nonce,SqlPositionOrderOriginal original,
        Guid operation,Guid session,Guid group,IEnumerable<long> requested,bool stageMaterialFamilies=false) =>
        CreateCore(nonce,original,operation,session,group,requested,stageMaterialFamilies:stageMaterialFamilies);

    private static SqlPositionOrderCommand CreateCore(string nonce,SqlPositionOrderOriginal original,
        Guid operation,Guid session,Guid group,IEnumerable<long> requested,bool plainColorOrder=false,bool colorFormulaOrder=false,
        bool stageMaterialFamilies=false)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(!Guid.TryParseExact(nonce,"N",out _) || group==Guid.Empty || !original.Identity.Schema32Fixture)
            throw new InvalidOperationException("Exact owned reorder and group required.");
        var ids=SqlSectionOrderOriginal.RequirePermutation(original.Entries,requested,SqlPositionOrderOriginal.MaxPositions);
        // RequirePermutation already enforces that every direct child follows its own root.
        var orders=ids.Select((id,index)=>(id,index)).ToDictionary(x=>x.id,x=>x.index);
        var dependencies=original.Dependencies();
        if(stageMaterialFamilies)
        {
            var shown=SqlSectionOrderOriginal.InDisplayOrder(original.Entries).Select(e=>e.Id).ToArray();
            if(!original.MatchesMaterialsOrder(shown,stageMaterialFamilies:true))
                throw new SqlWriteDependencyException("Complete stage material family required.");
            var children=original.Entries.Where(e=>e.ParentId.HasValue).ToDictionary(e=>e.Id);
            var requestedChildren=ids.Where(children.ContainsKey).ToLookup(id=>children[id].ParentId);
            if(children.Values.GroupBy(e=>e.ParentId).Any(g=>!g.OrderBy(e=>e.Order).ThenBy(e=>e.Id)
                .Select(e=>e.Id).SequenceEqual(requestedChildren[g.Key])))
                throw new SqlWriteDependencyException("Stage material reorder cannot change child sibling order.");
            dependencies=dependencies.Append(new(new(SqlWriteEntity.System,original.SystemId,"stage_material_family_order"),
                SqlWriteValue.From(true)));
        }
        if (plainColorOrder) dependencies=dependencies.Append(new(
            new(SqlWriteEntity.System,original.SystemId,"plain_color_order"),SqlWriteValue.From(true)));
        if (colorFormulaOrder) dependencies=dependencies.Append(new(
            new(SqlWriteEntity.System,original.SystemId,"plain_color_order_formulas"),SqlWriteValue.From(true)));
        return new(nonce,original,new(operation,session,FixtureKind,
            original.Entries.Select(e=>new SqlWriteChange(new(SqlWriteEntity.Position,e.Id,"order"),
                SqlWriteValue.From(e.Order),SqlWriteValue.From(orders[e.Id]))),
            dependencies,group,original.ProtocolEpoch),plainColorOrder,colorFormulaOrder,stageMaterialFamilies);
    }

    // Outside rows use the same parent topology as included rows.
    internal static void RequireComponentOrder(IReadOnlyList<SqlSectionOrderOriginal.Entry> entries,
        IReadOnlyList<long> permutation)
    {
        var parents=entries.ToDictionary(e=>e.Id,e=>e.ParentId);
        long? currentRoot=null;
        foreach(var id in permutation)
        {
            if(parents[id] is not long parent) currentRoot=id;
            else if(currentRoot!=parent)
                throw new SqlWriteDependencyException("Position order splits a root/component group.");
        }
    }

    internal SqlPositionOrderCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return new(FixtureNonce,original.Advance(receipt),
            SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind),IsPlainColorOrder,HasColorFormulaProof,HasStageMaterialFamilyProof);
    }

    // Display only. The owner and every native order/parent must match this
    // prepared inverse before projecting its desired order over the live rows.
    internal EstimateDocument? PreviewOrder(EstimateDocument document, SqlSectionIdentity identity)
    {
        if (identity != original.Identity || original.SystemId is <= 0 or > int.MaxValue) return null;
        var system = (int)original.SystemId;
        try
        {
            if (!original.SameScope(SqlPositionOrderOriginal.FromDisplayed(identity, document, system))) return null;
            var order = Intent.Changes.OrderBy(c => (int)c.Desired.Value!).ThenBy(c => c.Target.Id)
                .Select(c => c.Target.Id).ToArray();
            // Old native ranks can be sparse or tied. When their flat sort
            // would split a parent from a child, keep the normal SQL/readback.
            RequireComponentOrder(original.Entries, order);
            return EstimateMovePreview.TryCreatePositionOrder(document, system, order);
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    // Readback reuses the already loaded complete native tree. The receipt
    // comparison proves every order; this proves all non-order dependencies,
    // including membership added or removed after our confirmed COMMIT.
    internal bool MatchesReadbackScope(SqlPositionOrderOriginal current) =>
        original.MatchesReadbackScope(current);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact position order intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if (RequiresTerminalJournalProof) throw new InvalidOperationException("Position order requires terminal journal proof.");
        return ApplyCore(conn,tx,intent,record:false);
    }

    internal SqlWriteReceipt ApplyAndRecordOwned(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        if (!RequiresTerminalJournalProof) throw new InvalidOperationException("Expected terminal position order.");
        return ApplyCore(conn,tx,intent,record:true);
    }

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool record)
    {
        RequireIntent(intent);
        SqlPositionOrderOriginal ReadCurrent()=>SqlPositionOrderOriginal.Read(conn,tx,original.ContractId,original.SystemId,
            plainColorOrder:IsPlainColorOrder,colorFormulaOrder:HasColorFormulaProof,
            stageAllocationOwner:original.Identity.StageOf.HasValue ? original.Identity : null,
            stageMaterialFamilies:HasStageMaterialFamilyProof);
        var before=ReadCurrent();
        if(!original.SameScope(before))
            throw new SqlWriteDependencyException("Position membership, parent or order changed.");
        var receipt=SqlScopedOrderWrite.Apply(conn,tx,intent,SqlWriteEntity.Position,original.SystemId,
            original.ContractId,original.Identity.ObjectId);
        // The extra proof belongs after the journal insert. Keep one native
        // before and one terminal read, not a third duplicate graph read.
        if (record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(record || receipt.Changes.Any(c=>!c.Before.Equals(c.After)))
        {
            var terminal=ReadCurrent();
            if (!original.Advance(receipt).SameScope(terminal) ||
                HasColorFormulaProof && (before.ColorFormulaDigest is null || before.ColorFormulaDigest!=terminal.ColorFormulaDigest) ||
                original.Identity.StageOf.HasValue &&
                    (before.StageAllocationDigest is null || before.StageAllocationDigest!=terminal.StageAllocationDigest))
                throw new SqlWriteDependencyException("Exact position order or unchanged formula/allocation readback failed.");
        }
        return receipt;
    }

}

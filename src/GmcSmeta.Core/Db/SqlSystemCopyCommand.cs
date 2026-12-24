using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Db;

// One reviewed system with its direct subsections, or one subsection in its own KP.
internal sealed partial class SqlSystemCopyCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_system_copy";
    internal const string CopyField = "system_copy_operation";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Basis original;
    private readonly string name;
    private readonly Inverse? inverse;

    internal readonly record struct Position(long Id, long? ParentId, int Order, long SystemId = 0, long? StageSource = null);
    // Displayed selection, not inferred from a later DB read. A different
    // object is never admitted through the original same-object route.
    internal readonly record struct ReviewedOwners(long FromContract,long FromObject,long ToContract,long ToObject)
    {
        internal bool Matches(SqlSectionIdentity from,SqlSectionIdentity to) =>
            FromContract > 0 && ToContract > 0 && FromObject > 0 && ToObject > 0 && FromObject != ToObject && FromContract != ToContract &&
            from.ContractId == FromContract && from.ObjectId == FromObject && to.ContractId == ToContract && to.ObjectId == ToObject;
    }
    internal sealed record Basis(SqlSectionIdentity Owner, long Source, IReadOnlyList<Entry> Order,
        IReadOnlyList<Position> Positions, string NativeDigest)
    {
        internal SqlSectionCreateCommand.Original? Destination { get; init; }
        internal ReviewedOwners? CrossObjects { get; init; }
        internal string? Allocations { get; init; }
    }
    internal long? OtherContract => original.Destination?.Identity.ContractId;
    internal ReviewedOwners? CrossObjects => original.CrossObjects;
    internal bool OwnsHistoryDestination(long source,long sourceObject,long target,long targetObject) =>
        original.Owner.ContractId == source && original.Owner.ObjectId == sourceObject && OtherContract == target &&
        DestinationOwner.ObjectId == targetObject;
    private SqlSectionIdentity DestinationOwner => original.Destination?.Identity ?? original.Owner;
    private sealed record Inverse(SqlWriteIntent Forward, SqlKpCopyReceiptMap Map, byte[] Payload);
    internal bool IsUndo => inverse is not null;

    internal bool RemovesCopyWithId(long id) => inverse?.Map.TargetId == id;

    internal sealed record Removal(EstimateDocument Snapshot, int Root, IReadOnlySet<int> Sections);

    // Display only the native destinations from our checked inverse. No provisional IDs.
    internal Removal? DisplayedRemoval(EstimateDocument snapshot)
    {
        if (OtherContract is not null || inverse is not { Map: var map } ||
            snapshot.ContractId != original.Owner.ContractId || !SupportsPlainSystem(snapshot, map.TargetId)) return null;
        try
        {
            var shown = CaptureDisplayed(snapshot, map.TargetId);
            var added = MappedSections(map);
            if (!shown.Order.SequenceEqual(OrderWithCopy(original.Order,added)) ||
                !shown.Positions.SequenceEqual(RemapPositions(original.Positions,map))) return null;
            var ids = added.Select(e => checked((int)e.Id)).ToHashSet();
            return snapshot.Rows.Any(r => ids.Contains(r.SystemId) && r.IsAreaSummary)
                ? null : new(snapshot,(int)map.TargetId,ids);
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    // Display only, after our own confirmed removal. Use today's displayed source
    // values, never the removed destination or its SQL IDs. CreateHistory and
    // ApplyAndRecord still prove the removal, native digest and current order.
    internal (int Source, string Name, DisplayedShape Shape)? DisplayedRedo(EstimateDocument snapshot, Guid session,
        SqlWriteExecutionResult result)
    {
        if (OtherContract is not null || !IsUndo || snapshot.ContractId != original.Owner.ContractId || original.Source is <= 0 or > int.MaxValue ||
            !SupportsPlainSystem(snapshot, original.Source) ||
            !SqlWriteReceipt.IsConfirmed(session, Intent, result)) return null;
        try
        {
            var shape=CaptureDisplayed(snapshot,original.Source);
            return shape.Matches(original) ? ((int)original.Source,name,shape) : null;
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    internal sealed record CopyMoney(EstimateDocument Money, int? Parent, decimal? ParentAmount, decimal RootAmount);

    // Preview the exact copied branch or its receipt-bound inverse. A systems-mode
    // rate is not present in the displayed roots; leave that total to authoritative readback.
    internal static CopyMoney? PreviewCopyMoney(EstimateDocument source, int system, bool remove, DisplayedShape? shown=null, Removal? removal=null)
    {
        if (source.RoundRows is not bool round || source.Locked || source.MoneyFromStages ||
            source.Totals.Id != source.ContractId || source.Totals.Kind != "kp" ||
            source.SmrMode is not ("" or "sum" or "pos" or "percent") ||
            source.NativePositionOrders is not { } native || native.Count != source.Positions ||
            source.Totals.Positions != source.Positions ||
            source.NativeSectionOrders is not { } sections || sections.Count != source.Systems ||
            system <= 0 || !SupportsPlainSystem(source,system) || remove && (removal is null
                ? !SupportsLeafPreview(source,system) : removal.Root!=system || !ReferenceEquals(removal.Snapshot,source))) return null;
        var positions = source.Rows.Where(r => !r.IsSystem).ToArray();
        var headers = source.Rows.Where(r => r.IsSystem).ToArray();
        if (positions.Length != native.Count || !positions.SequenceEqual(source.PositionsInOrder) ||
            positions.Select(r => r.Id).Distinct().Count() != native.Count ||
            !sections.Keys.ToHashSet().SetEquals(headers.Select(r => r.SystemId)) || headers.Length != sections.Count ||
            headers.Any(r => r.SystemId <= 0) ||
            positions.Any(r => r.Id <= 0 || !native.TryGetValue(r.Id, out var n) ||
                n.SystemId != r.SystemId || n.ParentId != r.ParentPositionId || n.StageSource is not null ||
                !sections.ContainsKey(r.SystemId) || r.IsSub != n.ParentId.HasValue || r.OutOfKp != (n.Outside == true) ||
                r.IsAreaSummary || !string.IsNullOrWhiteSpace(r.Formulas) && r.Formulas.Trim() != "{}")) return null;
        var members = positions.Where(r => r.SystemId == system).ToArray();
        if (!IsDirectPositionGraph(members.Select(r => new Position(r.Id, r.ParentPositionId, 0)).ToArray()))
            return null;
        try
        {
            var before = EstimateDeletePreview.Calculate(source, source.Rows, round);
            if (source.Totals != before.Totals || source.Statistics != before.Statistics ||
                !headers.Select(r => r.Amount).SequenceEqual(before.Rows.Where(r => r.IsSystem).Select(r => r.Amount)))
                return null;
            var header = headers.Single(r => r.SystemId == system);
            int systemDelta=-1;
            IReadOnlyList<EstimateRow> after;
            if (remove)
            {
                after = source.Rows.Where(r => !(removal?.Sections.Contains(r.SystemId) ?? (r.SystemId == system))).ToArray();
                systemDelta = -(removal?.Sections.Count ?? 1);
            }
            else
            {
                var shape=shown??CaptureDisplayed(source,system);
                if(shape.Source!=system || LocalCopyRows(source.Rows,shape,header.Name,-1,false) is not { } block) return null;
                after=[..source.Rows,..block.Rows];
                systemDelta=block.Rows.Count(r=>r.IsSystem);
            }
            var projected = EstimateDeletePreview.Calculate(source, after, round);
            var parentId = header.ParentSystemId;
            var parentAmount = parentId is int id
                ? projected.Rows.SingleOrDefault(r => r.IsSystem && r.SystemId == id)?.Amount : null;
            if (parentId is not null && parentAmount is null) return null;
            // Never hand the display model a native layout belonging to its preimage.
            return new(projected with { Systems = source.Systems + systemDelta,
                NativeSectionOrders = null, NativeSectionSources = null, NativePositionOrders = null },
                parentId, parentAmount, header.Amount);
        }
        catch (SqlWriteDependencyException) { return null; }
        catch (OverflowException) { return null; }
    }

    internal bool MatchesOwnCreatedCopy(long id, Guid session, SqlWriteExecutionResult result)
    {
        if (OtherContract is not null || IsUndo || !SqlWriteReceipt.IsConfirmed(session, Intent, result) ||
            result.Receipt?.GeneratedIdentity is not { } payload) return false;
        try { return ReadMap(payload, Intent).TargetId == id; }
        catch (InvalidDataException) { return false; }
        catch (SqlWriteDependencyException) { return false; }
    }

    internal static bool Supports(SqlSectionIdentity owner) => SqlSectionCreateCommand.Supports(owner) ||
        owner is { StageOf: > 0, ParentKind: "kp", ParentBaseId: null } &&
        owner.StageOf != owner.ContractId && SqlSectionCreateCommand.Supports(owner with { StageOf = null });

    private static Entry[] DisplayedOrder(EstimateDocument snapshot)
    {
        if (snapshot.NativeSectionOrders is not { } native || snapshot.NativeSectionSources is not { } sources ||
            native.Count != sources.Count)
            throw Changed();
        var result = snapshot.Rows.Where(r => r.IsSystem).Select(r =>
            native.TryGetValue(r.SystemId, out var order) && order is int rank &&
            sources.TryGetValue(r.SystemId, out var stage) ? new Entry(r.SystemId, r.ParentSystemId, rank, stage) : throw Changed())
            .OrderBy(x => x.Order).ThenBy(x => x.Id).ToArray();
        if (result.Length != native.Count) throw Changed();
        return result;
    }

    internal static bool SupportsPlainSystem(EstimateDocument snapshot, long source)
    {
        if (snapshot.Locked ||
            snapshot.NativeSectionOrders is not { Count: > 0 and <= SqlKpCopySourceSnapshot.MaxSystems } ||
            snapshot.NativePositionOrders is null) return false;
        var selected = snapshot.Rows.FirstOrDefault(r => r.IsSystem && r.SystemId == source);
        if (selected is null || selected.ParentSystemId is int parent && !snapshot.Rows.Any(r =>
            r.IsSystem && r.SystemId == parent && r.ParentSystemId is null)) return false;
        var members = snapshot.Rows.Where(r => r.IsSystem && (r.SystemId == source || r.ParentSystemId == source))
            .Select(r => r.SystemId).ToHashSet();
        return !snapshot.Rows.Any(r => !r.IsSystem && members.Contains(r.SystemId) && r.OutOfKp);
    }

    internal static bool SupportsLeafPreview(EstimateDocument snapshot, long source) =>
        SupportsPlainSystem(snapshot, source) && !snapshot.Rows.Any(r =>
            r.IsSystem ? r.ParentSystemId == source : r.SystemId == source && r.IsAreaSummary);

    internal sealed record DisplayedShape(long Source, IReadOnlyList<Entry> Order, IReadOnlyList<Position> Positions)
    {
        internal bool Matches(Basis basis) => Source == basis.Source &&
            Order.SequenceEqual(basis.Order) && Positions.SequenceEqual(basis.Positions);
    }

    // One immutable shape for the provisional rows and the existing SQL proof.
    internal static DisplayedShape CaptureDisplayed(EstimateDocument snapshot, long source, bool stage = false)
    {
        if (!SupportsPlainSystem(snapshot, source)) throw Changed();
        var order = DisplayedOrder(snapshot);
        RequireOriginalOrder(order, source, stage);
        var members = Subtree(order, source).Select(e => e.Id).ToHashSet();
        var rows = snapshot.NativePositionOrders!.Where(p => members.Contains(p.Value.SystemId))
            .Take(SqlKpCopySourceSnapshot.MaxPositions + 1).OrderBy(p => p.Key).ToArray();
        if (rows.Length > SqlKpCopySourceSnapshot.MaxPositions ||
            rows.Any(p => p.Value.Order is null || !stage && p.Value.StageSource is not null || p.Value.Outside == true) ||
            !rows.Select(p => (p.Key, p.Value.SystemId, p.Value.ParentId)).SequenceEqual(snapshot.Rows
                .Where(r => !r.IsSystem && members.Contains(r.SystemId)).OrderBy(r => r.Id)
                .Select(r => (r.Id, r.SystemId, r.ParentPositionId)))) throw Changed();
        var positions = rows.Select(p => new Position(p.Key, p.Value.ParentId, p.Value.Order!.Value, p.Value.SystemId, p.Value.StageSource)).ToArray();
        if (!IsDirectPositionGraph(positions)) throw Changed();
        return new(source, Array.AsReadOnly(order), Array.AsReadOnly(positions));
    }

    // Display only. The same dense two-level source shape is used for subsequent SQL proof.
    // Preserve native names of subsections and keep both kinds of local parent IDs private.
    internal static (List<EstimateRow> Rows,int Next,int LastSystem)? LocalCopyRows(
        IReadOnlyList<EstimateRow> rows,DisplayedShape shape,string name,int next,bool hideParts)
    {
        if(next>=0 || name.Length is <1 or >255) return null;
        var tree=Subtree(shape.Order,shape.Source);
        if(tree.Length==0 || tree[0].Id!=shape.Source) return null;
        var ids=tree.Select(e=>e.Id).ToHashSet();
        var roots=new Dictionary<(int Section,int Id),int>();
        var draft=new List<EstimateRow>();
        var rootId=next;
        var seen=0;
        var active=0;
        var section=0;
        foreach(var row in rows)
        {
            if(!ids.Contains(row.SystemId)) continue;
            if(next==int.MinValue || row.OutOfKp || row.IsAreaSummary) return null;
            int? parent=null;
            if(row.IsSystem)
            {
                if(seen>=tree.Length || tree[seen].Id!=row.SystemId || tree[seen].ParentId!=row.ParentSystemId) return null;
                seen++; active=row.SystemId; section=next;
            }
            else if(row.SystemId!=active || row.Id<=0) return null;
            else if(row.ParentPositionId is int oldParent)
            {
                if(!row.IsSub || !roots.TryGetValue((active,oldParent),out var mapped)) return null;
                if(hideParts) continue;
                parent=mapped;
            }
            else if(row.IsSub || !roots.TryAdd((active,row.Id),next)) return null;
            draft.Add(row with {Id=next--,SystemId=section,ParentPositionId=parent,
                ParentSystemId=row.IsSystem && active!=shape.Source ? rootId : row.ParentSystemId,
                Name=row.IsSystem && active==shape.Source ? name : row.Name,Num=""});
        }
        return seen==tree.Length ? (draft,next,active) : null;
    }

    internal static Task<Basis> CaptureAsync(string connection, string nonce, SqlSectionIdentity owner,
        DisplayedShape shown, SqlWriteFeedCursor displayed, CancellationToken token = default, DocRow? destination = null, ReviewedOwners? reviewed = null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            if (!cursor.IsCompletedContinuationOf(displayed) || cursor.Version != displayed.Version ||
                cursor.ProtocolEpoch != owner.ProtocolEpoch || !Supports(owner) ||
                SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, owner.ContractId, ct) != owner ||
                !SqlKpCopyUndoSql.IsSystemSchemaEligible(conn, tx, ct)) throw Changed();
            RequireOrder(conn, tx, owner.ContractId, shown.Order, ct);
            if (reviewed is not null && destination is null) throw Changed();
            if (destination is not null) RequirePlainCrossSource(conn,tx,shown,ct,reviewed is not null);
            var basis = new Basis(owner, shown.Source, shown.Order, shown.Positions,
                ReadNative(conn, tx, owner, Subtree(shown.Order, shown.Source), shown.Positions, ct, standalone: destination is not null))
                { Allocations = ReadAllocations(conn, tx, owner, destination?.Id, ct) };
            if (destination is null) return basis;
            var targetOwner = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, destination.Id, ct);
            if (Workspace.ReadDocumentMetadata(conn,destination.Id,ct,tx) is not { } native ||
                !SqlServerRateTransfer.IsOwnedOrdinaryRateKp(native) || native != (destination with { Materials=0, Smr=0, Total=0, Positions=0 }))
                throw Changed();
            var target = SqlSectionCreateCommand.Read(conn,tx,destination.Id,ct,targetOwner, systemCopy: true);
            var both = basis with { Destination = target,CrossObjects = reviewed };
            RequireDestination(both,target);
            return both;
        }, token);

    internal static SqlSystemCopyCommand Create(string nonce, Basis basis, string name, Guid operation, Guid session) =>
        new(nonce, basis, name.Trim(), operation, session, null);

    private SqlSystemCopyCommand(string nonce, Basis basis, string name, Guid operation, Guid session, Inverse? inverse)
    {
        if (!Supports(basis.Owner) || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            name.Length is < 1 or > 255 || !IsDirectPositionGraph(basis.Positions)) throw Changed();
        RequireOriginalOrder(basis.Order, basis.Source, basis.Owner.StageOf.HasValue);
        if (basis.Owner.StageOf is long full && (basis.Destination is null || basis.Allocations is null ||
            basis.Destination.Identity.ContractId == full && basis.Destination.Identity.ObjectId != basis.Owner.ObjectId) ||
            basis.Owner.StageOf is null && basis.Positions.Any(p => p.StageSource is not null)) throw Changed();
        FixtureNonce = nonce;
        var members = Subtree(basis.Order, basis.Source).Select(e => e.Id).ToHashSet();
        if ((basis.Destination?.Sections.Count ?? basis.Order.Count) + members.Count > SqlKpCopySourceSnapshot.MaxSystems ||
            basis.Positions.Any(p => !(members.Count == 1 && p.SystemId == 0) && !members.Contains(p.SystemId)) ||
            !basis.Positions.Select(p => p.Id).SequenceEqual(basis.Positions.Select(p => p.Id).Order())) throw Changed();
        original = basis with { Order = Array.AsReadOnly(basis.Order.ToArray()),
            Positions = Array.AsReadOnly(basis.Positions.Select(p => p.SystemId == 0 ? p with { SystemId = basis.Source } : p).ToArray()),
            Destination = basis.Destination is { } dest ? dest with { Sections = Array.AsReadOnly(dest.Sections.ToArray()) } : null };
        if (original.Destination is { } destination) RequireDestination(original,destination);
        else if (original.CrossObjects is not null) throw Changed();
        this.name = name;
        this.inverse = inverse;
        var target = new SqlWriteTarget(SqlWriteEntity.Contract, DestinationOwner.ContractId, CopyField);
        var value = SqlWriteValue.From((inverse?.Forward.OperationId ?? operation).ToString("N"));
        var empty = SqlWriteValue.From(null);
        var dependencies = basis.Owner.Dependencies().Concat(new[]
        {
            new SqlWriteExpectation(new(SqlWriteEntity.Contract, basis.Owner.ContractId, "copy_stage_allocations"), SqlWriteValue.From(basis.Allocations)),
            new SqlWriteExpectation(new(SqlWriteEntity.System, basis.Source, "copy_source_native"), SqlWriteValue.From(basis.NativeDigest)),
            new SqlWriteExpectation(new(SqlWriteEntity.System, basis.Source, "copy_position_shape"),
                SqlWriteValue.From(SqlWriteFingerprint.ComputeEvidence(w =>
                {
                    w.Write(original.Positions.Count);
                    foreach (var p in original.Positions)
                    {
                        w.Write(p.Id); w.Write(p.SystemId); w.Write(p.StageSource ?? 0L); w.Write(p.ParentId ?? 0L); w.Write(p.Order);
                    }
                }))),
            new SqlWriteExpectation(new(SqlWriteEntity.System, basis.Source, "copy_name"), SqlWriteValue.From(name)),
            new SqlWriteExpectation(new(SqlWriteEntity.Contract, basis.Owner.ContractId, "copy_source_operation"),
                SqlWriteValue.From(inverse?.Forward.RequestFingerprint)),
            new SqlWriteExpectation(new(SqlWriteEntity.Contract, basis.Owner.ContractId, "copy_destination_native"),
                SqlWriteValue.From(inverse?.Map.DestinationDigest))
        }).Concat(basis.Order.Select(entry => new SqlWriteExpectation(
            new(SqlWriteEntity.System, entry.Id, "copy_original_order"), SqlWriteValue.From(entry.Order))));
        // Peer memberships matter when a copy is inserted inside the existing group.
        dependencies = dependencies.Concat(basis.Order.Select(entry => new SqlWriteExpectation(
                new(SqlWriteEntity.System, entry.Id, "copy_original_parent"), SqlWriteValue.From(entry.ParentId))));
        if (original.Destination is { } other)
            dependencies = dependencies.Concat(other.Identity.Dependencies()).Append(new(new(SqlWriteEntity.Contract,
                other.Identity.ContractId,"system_copy_destination"),SqlWriteValue.From(DestinationEvidence(other))));
        Intent = new(operation, session, Kind,
            [new(target, inverse is null ? empty : value, inverse is null ? value : empty)],
            dependencies, atomicGroupId: operation, protocolEpoch: basis.Owner.ProtocolEpoch);
    }

    internal bool OwnsCopy(long sourceContract, long sourceSystem, long targetContract, string requestedName) =>
        inverse is null && original.Owner.ContractId == sourceContract && DestinationOwner.ContractId == targetContract &&
        original.Source == sourceSystem && name == requestedName;

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        Exact(intent);
        var scopes = original.Owner.IdentityScopes().Append(new(
            new(SqlWriteEntity.Contract, original.Owner.ContractId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive));
        if (original.Destination is { } dest)
            scopes = scopes.Concat(dest.Identity.IdentityScopes()).Append(new(
                new(SqlWriteEntity.Contract,dest.Identity.ContractId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive));
        if (original.Owner.StageOf is long parent)
            scopes = scopes.Concat(new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Structure,
                SqlWriteScopeRole.Membership, SqlWriteScopeRole.Aggregate }.Select(role =>
                    new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, parent, role), SqlWriteLockMode.Exclusive)));
        return new(scopes);
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => Exact(intent);
    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("System copy requires atomic journal and terminal proof.");

    private void Exact(SqlWriteIntent intent)
    {
        if (!ReferenceEquals(Intent, intent)) throw Changed();
    }

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        Exact(intent);
        var owner = original.Owner;
        var contract = DestinationOwner.ContractId;
        if (tx.IsolationLevel != IsolationLevel.ReadCommitted ||
            SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, owner.ContractId) != owner ||
            !SqlKpCopyUndoSql.IsSystemSchemaEligible(conn, tx, default)) throw Changed();
        RequireAllocations(conn, tx, default);
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)]);
        if (inverse is { } undo)
        {
            if (original.Destination is not null) RequireSourceState(conn, tx, default);
            var sections = MappedSections(undo.Map);
            RequireDestinationState(conn, tx, undo.Map, default);
            var positions = RemapPositions(original.Positions, undo.Map);
            if (!undo.Payload.AsSpan().SequenceEqual(SqlKpCopyReceiptMap.ReadSystemUndo(conn, tx, undo.Forward)) ||
                ReadNative(conn, tx, DestinationOwner, sections, positions, default) != undo.Map.DestinationDigest)
                throw Changed();
            SqlKpCopyUndoSql.RequireSystemEdgesUnoccupied(conn, tx, undo.Map, positions, sections, contract, removed: false);
            var shifted = original.Destination is null ? original.Order.Count - sections[0].Order : 0;
            SqlKpCopyUndoSql.RemoveOnlySystemCopy(conn, tx, undo.Map, positions, sections, contract, shifted);
            var audit = SqlServerWorkspace.LogOwnSystemCopyUndo(conn, tx, DestinationOwner, undo.Map.TargetId, intent.OperationId, undo.Forward.OperationId);
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            if (!SqlKpCopyUndoSql.IsSystemSchemaEligible(conn, tx, default)) throw Changed();
            SqlKpCopyUndoSql.RequireSystemEdgesUnoccupied(conn, tx, undo.Map, positions, sections, contract, removed: true);
            RequireDestinationState(conn,tx,null,default);
            using var auditRead = new SqlCommand("""
                SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                FROM dbo.change_log WHERE id=@id AND ts=@ts;
                """, conn, tx);
            auditRead.Parameters.Add("@id", SqlDbType.BigInt).Value = audit.AuditId;
            auditRead.Parameters.Add("@ts", SqlDbType.DateTime2).Value = audit.Timestamp;
            using var reader = auditRead.ExecuteReader();
            SqlServerWorkspace.RequireExactWorkspaceAudit(reader, audit);
        }
        else
        {
            RequireSourceState(conn, tx, default);
            if (original.Destination is not null) RequireDestinationState(conn,tx,null,default);
            var graph = SqlServerSystemCopy.CopyGraphInTransaction(conn, tx, owner.ContractId, original.Source, contract, name, out var refusal, this)
                ?? throw new SqlWriteDependencyException(refusal ?? "Не удалось скопировать систему.");
            var map = SqlKpCopyReceiptMap.Capture(conn, tx, original.Source, graph.RootId);
            RequireMap(map);
            var sections = MappedSections(map);
            var positions = RemapPositions(original.Positions, map);
            var digest = ReadNative(conn, tx, DestinationOwner, sections, positions, default);
            var terminal = new SqlWriteReceipt(intent, receipt.Changes)
                { GeneratedIdentity = map.WithDestinationProof(digest).Encode(intent, FixtureNonce) };
            SqlWriteReceiptStore.Record(conn, tx, intent, terminal);
            SqlPositionCopy.VerifySectionMap(conn, tx, owner.ContractId, contract, owner.ObjectId, positions.Length, this);
            RequireDestinationState(conn, tx, map, default);
            SqlKpCopyUndoSql.RequireSystemEdgesUnoccupied(conn, tx, map, positions, sections, contract, removed: false);
            if (ReadNative(conn, tx, DestinationOwner, sections, positions, default) != digest) throw Changed();
            if (OtherContract is null && SourceDigest(conn, tx, default) != original.NativeDigest) throw Changed();
            receipt = terminal;
        }
        if (original.Destination is not null) RequireSourceState(conn, tx, default);
        if (SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, owner.ContractId) != owner) throw Changed();
        RequireAllocations(conn, tx, default);
        return receipt;
    }

    internal SqlSystemCopyCommand CreateHistory(SqlConnection conn, SqlTransaction tx, Guid session,
        SqlWriteExecutionResult result, Guid operation, CancellationToken token)
    {
        _ = SqlWriteReceipt.RequireConfirmed(session, Intent, result);
        RequireAllocations(conn, tx, token);
        if (inverse is not null)
        {
            RequireDestinationState(conn,tx,null,token);
            RequireRemoved(conn, tx, inverse.Map, token);
            RequireSourceState(conn, tx, token);
            return Create(FixtureNonce, original, name, operation, session);
        }
        var payload = SqlKpCopyReceiptMap.ReadStored(conn, tx, Intent, token);
        return InvertStoredCopy(session,result,operation,payload);
    }

    // The writer re-reads this exact forward journal artifact under the write fence.
    internal SqlSystemCopyCommand InvertStoredCopy(Guid session, SqlWriteExecutionResult result, Guid operation, byte[] payload)
    {
        var confirmed = SqlWriteReceipt.RequireConfirmed(session,Intent,result);
        if (IsUndo || confirmed.GeneratedIdentity is { } supplied && !supplied.AsSpan().SequenceEqual(payload)) throw Changed();
        var stored = payload.ToArray();
        var map = ReadMap(stored,Intent);
        return new(FixtureNonce,original,name,operation,session,new(Intent,map,stored));
    }

    // Negative or contradictory terminal evidence cannot produce a visible
    // success or hand an unverified generated identity to the local history.
    internal long ReadConfirmed(SqlConnection conn, SqlTransaction tx, int contract, Guid epoch, SqlWriteReceipt receipt,
        CancellationToken token)
    {
        RequireAllocations(conn, tx, token);
        if (contract != original.Owner.ContractId || epoch != Intent.ProtocolEpoch ||
            receipt.OperationId != Intent.OperationId || receipt.ClientSessionId != Intent.ClientSessionId ||
            receipt.RequestFingerprint != Intent.RequestFingerprint ||
            SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, contract, token) != original.Owner) throw Changed();
        if (inverse is { } undo)
        {
            RequireDestinationState(conn,tx,null,token);
            RequireRemoved(conn, tx, undo.Map, token);
            return 0;
        }
        var map = ReadMap(SqlKpCopyReceiptMap.ReadStored(conn, tx, Intent, token), Intent);
        RequireDestinationState(conn,tx,map,token);
        if (ReadNative(conn, tx, DestinationOwner, MappedSections(map), RemapPositions(original.Positions, map), token) != map.DestinationDigest)
            throw Changed();
        // Nonzero means a created system must ALSO appear in this source editor.
        // A remote ID was fully proved above but must never focus a phantom local row.
        return OtherContract is null ? map.TargetId : 0;
    }

    // Only the existing literal-arithmetic editor grammar: no cell, catalog or
    // external references. Do not repair/recalculate a stale native value or
    // normalize the stored map. The copy writer preserves the original bytes.
    internal static bool CopyFormulaValuesMatch(string? raw,bool allowArithmetic,double? qty,double? price,double? purchase, double? work = null)
    {
        if (raw is null or "" or "{}" or "[]") return true;
        if (raw.Length > SqlWriteBinaryCodec.MaxTextLength) return false;
        try
        {
            using var json=JsonDocument.Parse(raw);
            var map=json.RootElement;
            if (map.ValueKind==JsonValueKind.Array) return map.GetArrayLength()==0; // existing empty map
            if (map.ValueKind!=JsonValueKind.Object) return false;
            var seen=0;
            foreach (var entry in map.EnumerateObject())
            {
                var (bit,native)=entry.Name switch { "qty" => (1,qty),"price" => (2,price),
                    "purchase_price" => (4,purchase),"work_price" => (8,work),_ => (0,(double?)null) };
                if (!allowArithmetic || bit==0 || (seen & bit)!=0 || native is null ||
                    entry.Value.ValueKind!=JsonValueKind.String || entry.Value.GetString() is not { } expression ||
                    NumberText.FormulaText(expression)!=expression ||
                    SqlServerDatabase.ValidateCellInput(entry.Name,expression,out _,out _,out var evaluated) is not null ||
                    evaluated is not decimal value || !SqlWriteValue.From((double)value).MatchesNative(native.Value)) return false;
                seen |= bit;
            }
            return true;
        }
        catch (Exception ex) when (ex is JsonException or OverflowException) { return false; }
    }

    private static void RequireDestination(Basis source, SqlSectionCreateCommand.Original target)
    {
        if (!SqlSectionCreateCommand.Supports(target.Identity) || target.Identity.ContractId == source.Owner.ContractId ||
            !(source.CrossObjects?.Matches(source.Owner,target.Identity) ?? (target.Identity.ObjectId == source.Owner.ObjectId)) ||
            target.Identity.ProtocolEpoch != source.Owner.ProtocolEpoch ||
            source.Order.Single(e => e.Id == source.Source).ParentId is not null &&
                (source.Owner.StageOf is not null || source.CrossObjects is not null) ||
            target.Sections.Count + Subtree(source.Order, source.Source).Length > SqlKpCopySourceSnapshot.MaxSystems ||
            target.Sections.Any(e => e.Native is not { StageSource: null }) ||
            source.Order.Select(e => e.Id).Intersect(target.Sections.Select(e => e.Id)).Any()) throw Changed();
        if (target.Sections.Count != 0) RequireOriginalOrder(target.Sections.Select(e =>
            new Entry(e.Id, e.ParentId, e.Order)).ToArray(), target.Sections[0].Id);
    }

    private static string DestinationEvidence(SqlSectionCreateCommand.Original dest) => SqlWriteFingerprint.ComputeEvidence(w =>
    {
        void Value(object? value) => SqlWriteBinaryCodec.Scalar(w,SqlWriteValue.From(value));
        Value(dest.Title.Kind); Value(dest.Title.Number); Value(dest.Title.Date); Value(dest.Title.Name);
        w.Write(dest.Sections.Count);
        foreach (var e in dest.Sections)
        {
            w.Write(e.Id); w.Write(e.Order); Value(e.ParentId); Value(e.Native!.Name); Value(e.Native.Heading);
            Value(e.Native.SourceNumber); Value(e.Native.SmrBits); Value(e.Native.StageSource);
        }
    });

    internal static bool MatchesDestination(SqlSectionCreateCommand.Original original, SqlSectionCreateCommand.Original observed,
        long? created)
    {
        if (created is null) return SqlSectionCreateCommand.SameSections(observed,original);
        return created > 0 && original.Identity == observed.Identity && original.Title == observed.Title &&
            observed.Sections.Count == original.Sections.Count + 1 &&
            observed.Sections[^1] is { ParentId: null, Native.StageSource: null } end && end.Id == created &&
            end.Order == original.Sections.Count && observed.Sections.Take(original.Sections.Count).SequenceEqual(original.Sections);
    }

    internal static bool IsDirectPositionGraph(IReadOnlyCollection<Position> positions)
    {
        if (positions.Count > SqlKpCopySourceSnapshot.MaxPositions ||
            positions.Any(p => p.Id is <= 0 or > int.MaxValue) ||
            positions.Select(p => p.Id).Distinct().Count() != positions.Count) return false;
        var roots = positions.Where(p => p.ParentId is null).Select(p => (p.Id, p.SystemId)).ToHashSet();
        return positions.All(p => p.ParentId is not long parent || roots.Contains((parent, p.SystemId)));
    }

    internal static Position[] RemapPositions(IReadOnlyList<Position> original, SqlKpCopyReceiptMap map)
    {
        if (!IsDirectPositionGraph(original) ||
            !map.Positions.Select(p => p.Source).SequenceEqual(original.Select(p => p.Id).Order()) ||
            map.Positions.Any(p => p.Target > int.MaxValue)) throw Changed();
        var ids = map.Positions.ToDictionary(p => p.Source, p => p.Target);
        var systems = map.Sections.ToDictionary(s => s.Source, s => s.Target);
        if (original.Any(p => !(p.SystemId == 0 && systems.Count == 1) && !systems.ContainsKey(p.SystemId))) throw Changed();
        // Equal native ranks are legal; the UI then sorts brothers by ID.
        // A mapping reversing that order must not become a successful copy.
        if (original.GroupBy(p => (p.SystemId, p.ParentId, p.Order)).Any(group =>
            !group.OrderBy(p => p.Id).Select(p => ids[p.Id]).SequenceEqual(group.Select(p => ids[p.Id]).Order())))
            throw Changed();
        return original.Select(p => new Position(ids[p.Id], p.ParentId is long parent ? ids[parent] : null, p.Order,
                p.SystemId == 0 ? 0 : systems[p.SystemId]))
            .OrderBy(p => p.Id).ToArray();
    }

    internal const string PositionShapeSql = """
        DECLARE @expectedPositions TABLE(id bigint PRIMARY KEY,parent_id bigint NULL,ord int NOT NULL,system_id bigint NOT NULL,stage_src bigint NULL);
        INSERT @expectedPositions SELECT id,parent_id,ord,system_id,stage_src FROM OPENJSON(@positionShape)
            WITH(id bigint '$.Id',parent_id bigint '$.ParentId',ord int '$.Order',system_id bigint '$.SystemId',stage_src bigint '$.StageSource');
        """;

    internal static void BindPositionShape(SqlCommand cmd, IReadOnlyList<Position> positions) =>
        cmd.Parameters.Add("@positionShape", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(positions);



    internal static void RequireOriginalOrder(IReadOnlyList<Entry> basis, long source, bool stage = false)
    {
        SqlSectionOrderOriginal.RequireTree(basis, SqlKpCopySourceSnapshot.MaxSystems, minEntries: 1);
        if (basis.Any(e => e.Id > int.MaxValue || !stage && e.StageSource is not null || e.Outside is not null) ||
            !basis.Select(e => e.Order).SequenceEqual(Enumerable.Range(0, basis.Count)) ||
            !basis.Any(e => e.Id == source) || !SqlSectionOrderOriginal.InDisplayOrder(basis).SequenceEqual(basis)) throw Changed();
    }

    private static void RequireOrder(SqlConnection conn, SqlTransaction tx, long contract, IReadOnlyList<Entry> expected,
        CancellationToken token)
    {
        using var cmd = new SqlCommand("""
            SELECT TOP(@limit) id,parent_id,[order],stage_sys_src FROM dbo.systems
            """ + (tx.IsolationLevel == IsolationLevel.Snapshot ? " WITH (FORCESEEK)" : " WITH (ROWLOCK,HOLDLOCK,FORCESEEK)") +
            " WHERE contract_id=@doc ORDER BY [order],id;", conn, tx);
        cmd.Parameters.Add("@doc", SqlDbType.BigInt).Value = contract;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = expected.Count + 1;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        foreach (var e in expected)
            if (!r.Read() || SqlInteger.ReadInt64(r, 0) != e.Id || SqlInteger.ReadInt32(r, 2) != e.Order ||
                (r.IsDBNull(1) ? (long?)null : SqlInteger.ReadInt64(r, 1)) != e.ParentId || (r.IsDBNull(3) ? (long?)null : SqlInteger.ReadInt64(r, 3)) != e.StageSource) throw Changed();
        if (r.Read() || r.NextResult()) throw Changed();
    }

    private static void RequireRemoved(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap map, CancellationToken token)
    {
        using var cmd = new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM OPENJSON(@systems) WITH(id bigint '$') x
                    JOIN dbo.systems sy WITH(FORCESEEK) ON sy.id=x.id)
               AND NOT EXISTS(SELECT 1 FROM OPENJSON(@positions) WITH(id bigint '$') x
                    JOIN dbo.positions p WITH(FORCESEEK) ON p.id=x.id) THEN 1 ELSE 0 END);
            """, conn, tx);
        cmd.Parameters.Add("@systems", SqlDbType.NVarChar, -1).Value =
            JsonSerializer.Serialize(map.Sections.Select(s => s.Target));
        cmd.Parameters.Add("@positions", SqlDbType.NVarChar, -1).Value =
            JsonSerializer.Serialize(map.Positions.Select(p => p.Target));
        using var cancel = SqlReadCancellation.Register(cmd, token);
        if (!SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token))) throw Changed();
    }

    internal static SqlWriteDependencyException Changed() =>
        new("Не подтверждена обычная система, её точная копия или отсутствие чужих связей. Ничего не изменено.");
}

public static partial class SqlServerWorkspace
{
    internal static WorkspaceAuditEvidence LogOwnSystemCopyUndo(SqlConnection conn, SqlTransaction tx,
        SqlSectionIdentity owner, long id, Guid operation, Guid forward) =>
        Log(conn, tx, "system", id, "undo_system_copy", operation.ToString("N") + ":" + forward.ToString("N"),
            owner.ContractId, owner.ObjectId, captureExact: true) ?? throw SqlSystemCopyCommand.Changed();
}

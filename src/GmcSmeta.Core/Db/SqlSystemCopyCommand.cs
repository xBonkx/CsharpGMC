using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Db;

// A leaf inside its own standalone KP, or an ordinary root appended to another KP
// after verifying both document owners. The physical copy, journal and generated-ID inverse are shared.
internal sealed class SqlSystemCopyCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_system_copy";
    internal const string CopyField = "system_copy_operation";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Basis original;
    private readonly string name;
    private readonly long? sourceParent;
    private readonly Inverse? inverse;

    internal readonly record struct Position(long Id, long? ParentId, int Order);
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

    // DisplayOnly: hide exactly the destination rows identified by this checked inverse.
    internal int? DisplayedRemoval(EstimateDocument snapshot)
    {
        if (OtherContract is not null || inverse is not { Map: var map } || map.TargetId is <= 0 or > int.MaxValue) return null;
        try
        {
            var shown = CaptureDisplayed(snapshot, map.TargetId);
            return shown.Order.SequenceEqual(CopiedOrder(original.Order, original.Source, map.TargetId)) &&
                shown.Positions.SequenceEqual(RemapPositions(original.Positions, map)) ? (int)map.TargetId : null;
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    // Display only, after our own confirmed removal. Use today's displayed source
    // values, never the removed destination or its SQL IDs. CreateHistory and
    // ApplyAndRecord still prove the removal, native digest and current order.
    internal (int Source, string Name)? DisplayedRedo(EstimateDocument snapshot, Guid session,
        SqlWriteExecutionResult result)
    {
        if (OtherContract is not null || !IsUndo || snapshot.ContractId != original.Owner.ContractId || original.Source is <= 0 or > int.MaxValue ||
            !SqlWriteReceipt.IsConfirmed(session, Intent, result)) return null;
        try
        {
            return CaptureDisplayed(snapshot, original.Source).Matches(original)
                ? ((int)original.Source, name) : null;
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    internal sealed record LeafMoney(EstimateDocument Money, int? Parent, decimal? ParentAmount, decimal LeafAmount);

    // Display only. The caller has already proved which leaf the copy/inverse owns.
    // The full confirmed document must reproduce the native totals. A copy duplicates
    // exactly the leaf's positions, not other children under its parent. In systems
    // SMR mode a copied native system rate is needed too: leave that to SQL.
    internal static LeafMoney? PreviewLeafMoney(EstimateDocument source, int system, bool remove)
    {
        if (source.RoundRows is not bool round || source.Locked || source.MoneyFromStages ||
            source.Totals.Id != source.ContractId || source.Totals.Kind != "kp" ||
            source.SmrMode is not ("" or "sum" or "pos" or "percent") ||
            source.NativePositionOrders is not { } native || native.Count != source.Positions ||
            source.Totals.Positions != source.Positions ||
            source.NativeSectionOrders is not { } sections || sections.Count != source.Systems ||
            system <= 0 || !SupportsPlainSystem(source, system)) return null;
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
            IReadOnlyList<EstimateRow> after;
            if (remove)
                after = source.Rows.Where(r => r.SystemId != system).ToArray();
            else
            {
                // SQL copies native money unchanged. Local identities are private to
                // this calculation, including the component -> copied root linkage.
                var local = members.Select((r,i) => (r.Id, draft: -2-i)).ToDictionary(x => x.Id, x => x.draft);
                var rows = new List<EstimateRow>(source.Rows.Count + members.Length + 1);
                rows.AddRange(source.Rows);
                rows.Add(header with { Id = -1, SystemId = -1 });
                rows.AddRange(members.Select(r => r with { Id = local[r.Id], SystemId = -1,
                    ParentPositionId = r.ParentPositionId is int parent ? local[parent] : null }));
                after = rows;
            }
            var projected = EstimateDeletePreview.Calculate(source, after, round);
            var parentId = header.ParentSystemId;
            var parentAmount = parentId is int id
                ? projected.Rows.SingleOrDefault(r => r.IsSystem && r.SystemId == id)?.Amount : null;
            if (parentId is not null && parentAmount is null) return null;
            // Never hand the display model a native layout belonging to its preimage.
            return new(projected with { Systems = source.Systems + (remove ? -1 : 1),
                NativeSectionOrders = null, NativeSectionSources = null, NativePositionOrders = null },
                parentId, parentAmount, header.Amount);
        }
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

    internal static bool Supports(SqlSectionIdentity owner) => SqlSectionCreateCommand.Supports(owner);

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
        if (snapshot.Locked || snapshot.MoneyFromStages ||
            snapshot.NativeSectionOrders is not { Count: > 0 and < SqlKpCopySourceSnapshot.MaxSystems } ||
            snapshot.NativePositionOrders is null) return false;
        var selected = snapshot.Rows.FirstOrDefault(r => r.IsSystem && r.SystemId == source);
        return selected is not null &&
            (selected.ParentSystemId is not int parent || snapshot.Rows.Any(r =>
                r.IsSystem && r.SystemId == parent && r.ParentSystemId is null)) &&
            !snapshot.Rows.Any(r => r.IsSystem ? r.ParentSystemId == source :
                r.SystemId == source && (r.OutOfKp || r.IsAreaSummary));
    }

    internal sealed record DisplayedShape(long Source, IReadOnlyList<Entry> Order, IReadOnlyList<Position> Positions)
    {
        internal bool Matches(Basis basis) => Source == basis.Source &&
            Order.SequenceEqual(basis.Order) && Positions.SequenceEqual(basis.Positions);
    }

    // One immutable shape for the provisional rows and the existing SQL proof.
    internal static DisplayedShape CaptureDisplayed(EstimateDocument snapshot, long source)
    {
        if (!SupportsPlainSystem(snapshot, source)) throw Changed();
        var order = DisplayedOrder(snapshot);
        var rows = snapshot.NativePositionOrders!.Where(p => p.Value.SystemId == source).OrderBy(p => p.Key).ToArray();
        if (rows.Length > SqlKpCopySourceSnapshot.MaxPositions ||
            rows.Any(p => p.Value.Order is null || p.Value.StageSource is not null || p.Value.Outside == true) ||
            !rows.Select(p => (p.Key, p.Value.ParentId)).SequenceEqual(snapshot.Rows
                .Where(r => !r.IsSystem && r.SystemId == source).OrderBy(r => r.Id)
                .Select(r => (r.Id, r.ParentPositionId)))) throw Changed();
        var positions = rows.Select(p => new Position(p.Key, p.Value.ParentId, p.Value.Order!.Value)).ToArray();
        if (!IsDirectPositionGraph(positions)) throw Changed();
        RequireOriginalOrder(order, source);
        return new(source, Array.AsReadOnly(order), Array.AsReadOnly(positions));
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
                ReadNative(conn, tx, owner, shown.Source, shown.Order.Single(e => e.Id == shown.Source).ParentId, shown.Positions,ct,standalone: destination is not null));
            if (destination is null) return basis;
            var targetOwner = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, destination.Id, ct);
            if (Workspace.ReadDocumentMetadata(conn,destination.Id,ct,tx) is not { } native ||
                !SqlServerRateTransfer.IsOwnedOrdinaryRateKp(native) || native != (destination with { Materials=0, Smr=0, Total=0, Positions=0 }))
                throw Changed();
            var target = SqlSectionCreateCommand.Read(conn,tx,destination.Id,ct,targetOwner);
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
        RequireOriginalOrder(basis.Order, basis.Source);
        FixtureNonce = nonce;
        original = basis with { Order = Array.AsReadOnly(basis.Order.ToArray()), Positions = Array.AsReadOnly(basis.Positions.ToArray()),
            Destination = basis.Destination is { } dest ? dest with { Sections = Array.AsReadOnly(dest.Sections.ToArray()) } : null };
        if (original.Destination is { } destination) RequireDestination(original,destination);
        else if (original.CrossObjects is not null) throw Changed();
        this.name = name;
        sourceParent = basis.Order.Single(e => e.Id == basis.Source).ParentId;
        this.inverse = inverse;
        var target = new SqlWriteTarget(SqlWriteEntity.Contract, DestinationOwner.ContractId, CopyField);
        var value = SqlWriteValue.From((inverse?.Forward.OperationId ?? operation).ToString("N"));
        var empty = SqlWriteValue.From(null);
        var dependencies = basis.Owner.Dependencies().Concat(new[]
        {
            new SqlWriteExpectation(new(SqlWriteEntity.System, basis.Source, "copy_source_native"), SqlWriteValue.From(basis.NativeDigest)),
            new SqlWriteExpectation(new(SqlWriteEntity.System, basis.Source, "copy_name"), SqlWriteValue.From(name)),
            new SqlWriteExpectation(new(SqlWriteEntity.Contract, basis.Owner.ContractId, "copy_source_operation"),
                SqlWriteValue.From(inverse?.Forward.RequestFingerprint)),
            new SqlWriteExpectation(new(SqlWriteEntity.Contract, basis.Owner.ContractId, "copy_destination_native"),
                SqlWriteValue.From(inverse?.Map.DestinationDigest))
        }).Concat(basis.Order.Select(entry => new SqlWriteExpectation(
            new(SqlWriteEntity.System, entry.Id, "copy_original_order"), SqlWriteValue.From(entry.Order))));
        // Peer memberships matter when a copy is inserted inside the existing group.
        if (sourceParent is not null || original.Destination is not null)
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
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)]);
        if (inverse is { } undo)
        {
            if (original.Destination is not null)
            {
                RequireOrder(conn,tx,owner.ContractId,original.Order,default);
                if (ReadNative(conn,tx,owner,original.Source,sourceParent,original.Positions,default,standalone:true) != original.NativeDigest) throw Changed();
            }
            var expected = original.Destination is { } dest ? dest.Sections.Count : CopiedOrder(original.Order, original.Source, undo.Map.TargetId)
                .Single(e => e.Id == undo.Map.TargetId).Order;
            RequireDestinationState(conn,tx,undo.Map.TargetId,default);
            var positions = RemapPositions(original.Positions, undo.Map);
            if (!undo.Payload.AsSpan().SequenceEqual(SqlKpCopyReceiptMap.ReadSystemUndo(conn, tx, undo.Forward)) ||
                !StringComparer.Ordinal.Equals(undo.Map.DestinationDigest, ReadNative(conn, tx, DestinationOwner, undo.Map.TargetId, sourceParent, positions, default)))
                throw Changed();
            SqlKpCopyUndoSql.RequireSystemEdgesUnoccupied(conn, tx, undo.Map, positions, removed: false);
            var shifted = original.Destination is null ? original.Order.Count - expected : 0;
            SqlKpCopyUndoSql.RemoveOnlySystemCopy(conn, tx, undo.Map, positions, contract, sourceParent, expected, shifted);
            var audit = SqlServerWorkspace.LogOwnSystemCopyUndo(conn, tx, DestinationOwner, undo.Map.TargetId, intent.OperationId, undo.Forward.OperationId);
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            if (!SqlKpCopyUndoSql.IsSystemSchemaEligible(conn, tx, default)) throw Changed();
            SqlKpCopyUndoSql.RequireSystemEdgesUnoccupied(conn, tx, undo.Map, positions, removed: true);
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
            RequireOrder(conn, tx, owner.ContractId, original.Order, default);
            if (original.Destination is not null) RequireDestinationState(conn,tx,null,default);
            if (ReadNative(conn, tx, owner, original.Source, sourceParent, original.Positions, default,standalone: OtherContract is not null) != original.NativeDigest) throw Changed();
            var graph = SqlServerSystemCopy.CopyGraphInTransaction(conn, tx, owner.ContractId, original.Source, contract, name, out var refusal, this)
                ?? throw new SqlWriteDependencyException(refusal ?? "Не удалось скопировать систему.");
            var map = SqlKpCopyReceiptMap.Capture(conn, tx, original.Source, graph.RootId);
            if (map.Sections.Count != 1 || map.Sections[0] != new SqlKpCopyReceiptMap.Edge(original.Source, graph.RootId))
                throw Changed();
            var positions = RemapPositions(original.Positions, map);
            var digest = ReadNative(conn, tx, DestinationOwner, graph.RootId, sourceParent, positions, default);
            var terminal = new SqlWriteReceipt(intent, receipt.Changes)
                { GeneratedIdentity = map.WithDestinationProof(digest).Encode(intent, FixtureNonce) };
            SqlWriteReceiptStore.Record(conn, tx, intent, terminal);
            SqlPositionCopy.VerifySectionMap(conn, tx, owner.ContractId, contract, owner.ObjectId, positions.Length, this);
            if (sourceParent is not null || original.Destination is not null)
                RequireDestinationState(conn,tx,graph.RootId,default);
            SqlKpCopyUndoSql.RequireSystemEdgesUnoccupied(conn, tx, map, positions, removed: false);
            if (ReadNative(conn, tx, DestinationOwner, graph.RootId, sourceParent, positions, default) != digest) throw Changed();
            receipt = terminal;
        }
        if (original.Destination is not null)
        {
            RequireOrder(conn, tx, owner.ContractId, original.Order, default);
            if (ReadNative(conn,tx,owner,original.Source,sourceParent,original.Positions,default,standalone:true) != original.NativeDigest) throw Changed();
        }
        if (SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, owner.ContractId) != owner) throw Changed();
        return receipt;
    }

    internal SqlSystemCopyCommand CreateHistory(SqlConnection conn, SqlTransaction tx, Guid session,
        SqlWriteExecutionResult result, Guid operation, CancellationToken token)
    {
        _ = SqlWriteReceipt.RequireConfirmed(session, Intent, result);
        if (inverse is not null)
        {
            RequireDestinationState(conn,tx,null,token);
            RequireRemoved(conn, tx, inverse.Map, token);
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
        RequireDestinationState(conn,tx,map.TargetId,token);
        if (ReadNative(conn, tx, DestinationOwner, map.TargetId, sourceParent, RemapPositions(original.Positions, map), token) != map.DestinationDigest)
            throw Changed();
        // Nonzero means a created system must ALSO appear in this source editor.
        // A remote ID was fully proved above but must never focus a phantom local row.
        return OtherContract is null ? map.TargetId : 0;
    }

    // Only the chosen source leaf, once in the same Snapshot as NativeDigest. A
    // change to any of these fields is then caught by the existing writer digest.
    private static void RequirePlainCrossSource(SqlConnection conn, SqlTransaction tx, DisplayedShape shown, CancellationToken ct,bool acrossObjects)
    {
        using var cmd = new SqlCommand("""
            SELECT TOP(@limit) p.id,p.name,p.unit,p.formulas,p.qty,p.price,p.purchase_price FROM dbo.positions p WITH (FORCESEEK)
            WHERE p.system_id=@sys AND p.area_manual IS NULL
                AND (@across=0 OR (p.catalog_item_id IS NULL AND p.source_row IS NULL AND
                    (p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR ISJSON(p.extra_json)=1 AND
                     NOT EXISTS(SELECT 1 FROM OPENJSON(CASE WHEN ISJSON(p.extra_json)=1 THEN p.extra_json ELSE N'{}' END)))))
                AND (p.formulas IS NULL OR DATALENGTH(p.formulas)=0 OR
                    (DATALENGTH(p.formulas)<=@mapBytes AND ISJSON(p.formulas)=1 AND (@across=0 OR
                     NOT EXISTS(SELECT 1 FROM OPENJSON(CASE WHEN ISJSON(p.formulas)=1 THEN p.formulas ELSE N'{}' END)))))
            ORDER BY p.id;
            """,conn,tx);
        cmd.Parameters.Add("@mapBytes",SqlDbType.Int).Value=2*SqlWriteBinaryCodec.MaxTextLength;
        cmd.Parameters.Add("@across",SqlDbType.Bit).Value=acrossObjects;
        cmd.Parameters.Add("@sys",SqlDbType.BigInt).Value=shown.Source;
        cmd.Parameters.Add("@limit",SqlDbType.Int).Value=shown.Positions.Count+1;
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var rows=SqlReadCancellation.ExecuteReader(cmd,ct);
        var budget=new SqlFeedProjectionBudget();
        var parents=shown.Positions.Where(p => p.ParentId.HasValue).Select(p => p.ParentId!.Value).ToHashSet();
        foreach (var e in shown.Positions)
        {
            ct.ThrowIfCancellationRequested();
            if (!rows.Read() || SqlInteger.ReadInt64(rows,0)!=e.Id) throw Changed();
            budget.Charge(rows,1); budget.Charge(rows,2);
            budget.Charge(rows,3);
            double? Number(int i) => rows.IsDBNull(i) ? null : rows.GetDouble(i);
            if (!rows.IsDBNull(3) && !CopyFormulaValuesMatch(rows.GetString(3),
                !acrossObjects && e.ParentId is null && !parents.Contains(e.Id),Number(4),Number(5),Number(6)))
                throw new SqlWriteDependencyException("Формула позиции не подтверждена исходным значением или зависит от неподдерживаемой строки.");
            if (Area.AutoArea(rows.IsDBNull(1)?null:rows.GetString(1),rows.IsDBNull(2)?null:rows.GetString(2)).Value.HasValue)
                throw Changed();
        }
        if (rows.Read() || rows.NextResult()) throw Changed();
    }

    // Only the existing literal-arithmetic editor grammar: no cell, catalog or
    // external references. Do not repair/recalculate a stale native value or
    // normalize the stored map. The copy writer preserves the original bytes.
    internal static bool CopyFormulaValuesMatch(string? raw,bool ordinarySameObjectLeaf,double? qty,double? price,double? purchase)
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
                    "purchase_price" => (4,purchase),_ => (0,(double?)null) };
                if (!ordinarySameObjectLeaf || bit==0 || (seen & bit)!=0 || native is null ||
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
        if (!Supports(target.Identity) || target.Identity.ContractId == source.Owner.ContractId ||
            !(source.CrossObjects?.Matches(source.Owner,target.Identity) ?? (target.Identity.ObjectId == source.Owner.ObjectId)) ||
            target.Identity.ProtocolEpoch != source.Owner.ProtocolEpoch ||
            source.Order.Single(e => e.Id == source.Source).ParentId is not null ||
            target.Sections.Count >= SqlKpCopySourceSnapshot.MaxSystems ||
            target.Sections.Any(e => e.Id <= 0 || e.ParentId is not null || e.Native is not { StageSource: null }) ||
            !target.Sections.Select(e => e.Order).SequenceEqual(Enumerable.Range(0,target.Sections.Count)) ||
            target.Sections.Select(e => e.Id).Distinct().Count() != target.Sections.Count ||
            source.Order.Select(e => e.Id).Intersect(target.Sections.Select(e => e.Id)).Any()) throw Changed();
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

    private void RequireDestinationState(SqlConnection conn, SqlTransaction tx, long? created, CancellationToken ct)
    {
        if (original.Destination is not { } target)
        {
            RequireOrder(conn,tx,original.Owner.ContractId,created is long id
                ? CopiedOrder(original.Order,original.Source,id) : original.Order,ct);
            return;
        }
        var snapshotOwner = tx.IsolationLevel == IsolationLevel.Snapshot
            ? SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,target.Identity.ContractId,ct) : null;
        var observed = SqlSectionCreateCommand.Read(conn,tx,target.Identity.ContractId,ct,snapshotOwner);
        if (!MatchesDestination(target,observed,created)) throw Changed();
    }

    private SqlKpCopyReceiptMap ReadMap(byte[] payload, SqlWriteIntent intent)
    {
        var map = SqlKpCopyReceiptMap.Decode(payload, intent, FixtureNonce, original.Source);
        if (map.DestinationDigest is null || map.Sections.Count != 1 ||
            map.Sections[0] != new SqlKpCopyReceiptMap.Edge(original.Source, map.TargetId) ||
            !map.Positions.Select(p => p.Source).SequenceEqual(original.Positions.Select(p => p.Id)) ||
            original.Destination is { } other && (other.Sections.Any(e => e.Id == map.TargetId) ||
                original.Order.Any(e => e.Id == map.TargetId))) throw Changed();
        return map;
    }

    internal static bool IsDirectPositionGraph(IReadOnlyCollection<Position> positions)
    {
        if (positions.Count > SqlKpCopySourceSnapshot.MaxPositions ||
            positions.Any(p => p.Id is <= 0 or > int.MaxValue) ||
            positions.Select(p => p.Id).Distinct().Count() != positions.Count) return false;
        var roots = positions.Where(p => p.ParentId is null).Select(p => p.Id).ToHashSet();
        return positions.All(p => p.ParentId is not long parent || roots.Contains(parent));
    }

    internal static Position[] RemapPositions(IReadOnlyList<Position> original, SqlKpCopyReceiptMap map)
    {
        if (!IsDirectPositionGraph(original) ||
            !map.Positions.Select(p => p.Source).SequenceEqual(original.Select(p => p.Id).Order()) ||
            map.Positions.Any(p => p.Target > int.MaxValue)) throw Changed();
        var ids = map.Positions.ToDictionary(p => p.Source, p => p.Target);
        // Equal native ranks are legal; the UI then sorts brothers by ID.
        // A mapping reversing that order must not become a successful copy.
        if (original.GroupBy(p => (p.ParentId, p.Order)).Any(group =>
            !group.OrderBy(p => p.Id).Select(p => ids[p.Id]).SequenceEqual(group.Select(p => ids[p.Id]).Order())))
            throw Changed();
        return original.Select(p => new Position(ids[p.Id], p.ParentId is long parent ? ids[parent] : null, p.Order))
            .OrderBy(p => p.Id).ToArray();
    }

    internal const string PositionShapeSql = """
        DECLARE @expectedPositions TABLE(id bigint PRIMARY KEY,parent_id bigint NULL,ord int NOT NULL);
        INSERT @expectedPositions SELECT id,parent_id,ord FROM OPENJSON(@positionShape)
            WITH(id bigint '$.Id',parent_id bigint '$.ParentId',ord int '$.Order');
        """;

    internal static void BindPositionShape(SqlCommand cmd, IReadOnlyList<Position> positions) =>
        cmd.Parameters.Add("@positionShape", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(positions);

    internal static Entry[] CopiedOrder(IReadOnlyList<Entry> basis, long source, long copy)
    {
        var byId = basis.ToDictionary(e => e.Id);
        var parent = byId[source].ParentId;
        return SystemCopySource.InsertCopyOrder(basis.Select(e => new SystemCopySource.Section(e.Id, e.ParentId)).ToArray(),
                source, copy, [], subsection: parent is not null)
            .Select((id, rank) => id == copy ? new Entry(id, parent, rank) : byId[id] with { Order = rank }).ToArray();
    }

    internal static void RequireOriginalOrder(IReadOnlyList<Entry> basis, long source)
    {
        if (basis.Count is < 1 or >= SqlKpCopySourceSnapshot.MaxSystems ||
            basis.Any(e => e.Id <= 0 || e.StageSource is not null || e.Outside is not null) ||
            !basis.Select(e => e.Order).SequenceEqual(Enumerable.Range(0, basis.Count)) ||
            !basis.Any(e => e.Id == source) || basis.Any(e => e.ParentId == source) ||
            !CopiedOrder(basis, source, long.MaxValue).Where(e => e.Id != long.MaxValue).Select(e => e.Id)
                .SequenceEqual(basis.Select(e => e.Id))) throw Changed();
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
                (r.IsDBNull(1) ? (long?)null : SqlInteger.ReadInt64(r, 1)) != e.ParentId || !r.IsDBNull(3)) throw Changed();
        if (r.Read() || r.NextResult()) throw Changed();
    }

    private static string ReadNative(SqlConnection conn, SqlTransaction tx, SqlSectionIdentity owner,
        long system, long? parent, IReadOnlyList<Position> positions, CancellationToken token,bool standalone = false)
    {
        var hint = tx.IsolationLevel == IsolationLevel.Snapshot ? " WITH (FORCESEEK) " : " WITH (ROWLOCK,HOLDLOCK,FORCESEEK) ";
        using var cmd = new SqlCommand(PositionShapeSql + """
            IF EXISTS (SELECT 1 FROM @expectedPositions e JOIN dbo.positions d
            """ + hint + """
                ON d.parent_id=e.id WHERE NOT EXISTS (SELECT 1 FROM @expectedPositions child
                    WHERE child.id=d.id AND child.parent_id=e.id AND d.system_id=@system))
                THROW 51007,N'Позиция системы связана с чужой строкой',1;
            SELECT c.id AS witness_id,c.object_id FROM dbo.contracts c
            """ + hint + """
            WHERE c.id=@doc AND c.object_id=@owner AND (@standalone=0 OR NOT EXISTS(
                SELECT 1 FROM dbo.contracts linked
            """ + (standalone && tx.IsolationLevel != IsolationLevel.Snapshot ? " WITH (HOLDLOCK) " : "") + """
                WHERE linked.stage_of=c.id OR linked.base_contract_id=c.id));
            SELECT sy.id AS witness_id,sy.* FROM dbo.systems sy
            """ + hint + """
            WHERE sy.id=@system AND sy.contract_id=@doc AND sy.stage_sys_src IS NULL
                AND (sy.parent_id=@parent OR (sy.parent_id IS NULL AND @parent IS NULL))
                AND NOT EXISTS (SELECT 1 FROM dbo.systems child
            """ + hint + """
                    WHERE child.parent_id=sy.id);
            SELECT TOP(@limit) p.id AS witness_id,p.* FROM dbo.positions p
            """ + hint + """
            JOIN @expectedPositions e ON e.id=p.id
            WHERE p.system_id=@system AND p.stage_src IS NULL AND p.[order]=e.ord AND ISNULL(p.out_of_kp,0)=0
                AND (p.parent_id=e.parent_id OR (p.parent_id IS NULL AND e.parent_id IS NULL))
                AND (p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR ISJSON(p.extra_json)=1)
                AND NOT EXISTS(SELECT 1 FROM OPENJSON(CASE WHEN ISJSON(p.extra_json)=1 THEN p.extra_json ELSE N'{}' END) j
                    WHERE LOWER(j.[key]) IN(N'm2',N'm2_sys',N'm2_order'))
            ORDER BY p.id;
            SELECT COUNT_BIG(*) FROM dbo.positions p
            """ + hint + """
            WHERE p.system_id=@system;
            """, conn, tx);
        cmd.Parameters.Add("@doc", SqlDbType.BigInt).Value = owner.ContractId;
        cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner.ObjectId;
        cmd.Parameters.Add("@standalone",SqlDbType.Bit).Value=standalone;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
        cmd.Parameters.Add("@parent", SqlDbType.BigInt).Value = (object?)parent ?? DBNull.Value;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = positions.Count + 1;
        BindPositionShape(cmd, positions);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token, CommandBehavior.SequentialAccess);
        return SqlKpCopyDestinationProof.ReadNativeGraph(reader, owner.ContractId, [system], positions.Select(p => p.Id).ToArray(), token,
            verifyPhysicalCount: true);
    }

    private static void RequireRemoved(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap map, CancellationToken token)
    {
        using var cmd = new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.systems WHERE id=@system)
               AND NOT EXISTS(SELECT 1 FROM OPENJSON(@positions) WITH(id bigint '$') x
                    JOIN dbo.positions p WITH(FORCESEEK) ON p.id=x.id) THEN 1 ELSE 0 END);
            """, conn, tx);
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = map.TargetId;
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

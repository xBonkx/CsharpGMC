using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Entry = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;

namespace GmcSmeta.Core.Db;

// One ordinary system or leaf subsection inside its own standalone KP. The previous
// physical copy remains shared; this owns original, journal and exact inverse.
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
    internal sealed record Basis(SqlSectionIdentity Owner, long Source, IReadOnlyList<Entry> Order,
        IReadOnlyList<Position> Positions, string NativeDigest);
    private sealed record Inverse(SqlWriteIntent Forward, SqlKpCopyReceiptMap Map, byte[] Payload);
    internal bool IsUndo => inverse is not null;

    internal bool RemovesCopyWithId(long id) => inverse?.Map.TargetId == id;

    // DisplayOnly: hide exactly the destination rows identified by this checked inverse.
    internal int? DisplayedRemoval(EstimateDocument snapshot)
    {
        if (inverse is not { Map: var map } || map.TargetId is <= 0 or > int.MaxValue) return null;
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
        if (!IsUndo || snapshot.ContractId != original.Owner.ContractId || original.Source is <= 0 or > int.MaxValue ||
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
        if (IsUndo || !SqlWriteReceipt.IsConfirmed(session, Intent, result) ||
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
        DisplayedShape shown, SqlWriteFeedCursor displayed, CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            if (!cursor.IsCompletedContinuationOf(displayed) || cursor.Version != displayed.Version ||
                cursor.ProtocolEpoch != owner.ProtocolEpoch || !Supports(owner) ||
                SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, owner.ContractId, ct) != owner ||
                !SqlKpCopyUndoSql.IsSystemSchemaEligible(conn, tx, ct)) throw Changed();
            RequireOrder(conn, tx, owner.ContractId, shown.Order, ct);
            return new Basis(owner, shown.Source, shown.Order, shown.Positions,
                ReadNative(conn, tx, owner, shown.Source, shown.Order.Single(e => e.Id == shown.Source).ParentId, shown.Positions, ct));
        }, token);

    internal static SqlSystemCopyCommand Create(string nonce, Basis basis, string name, Guid operation, Guid session) =>
        new(nonce, basis, name.Trim(), operation, session, null);

    private SqlSystemCopyCommand(string nonce, Basis basis, string name, Guid operation, Guid session, Inverse? inverse)
    {
        if (!Supports(basis.Owner) || !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            name.Length is < 1 or > 255 || !IsDirectPositionGraph(basis.Positions)) throw Changed();
        RequireOriginalOrder(basis.Order, basis.Source);
        FixtureNonce = nonce;
        original = basis;
        this.name = name;
        sourceParent = basis.Order.Single(e => e.Id == basis.Source).ParentId;
        this.inverse = inverse;
        var target = new SqlWriteTarget(SqlWriteEntity.Contract, basis.Owner.ContractId, CopyField);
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
        if (sourceParent is not null)
            dependencies = dependencies.Concat(basis.Order.Select(entry => new SqlWriteExpectation(
                new(SqlWriteEntity.System, entry.Id, "copy_original_parent"), SqlWriteValue.From(entry.ParentId))));
        Intent = new(operation, session, Kind,
            [new(target, inverse is null ? empty : value, inverse is null ? value : empty)],
            dependencies, atomicGroupId: operation, protocolEpoch: basis.Owner.ProtocolEpoch);
    }

    internal bool OwnsCopy(long sourceContract, long sourceSystem, long targetContract, string requestedName) =>
        inverse is null && original.Owner.ContractId == sourceContract && sourceContract == targetContract &&
        original.Source == sourceSystem && name == requestedName;

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        Exact(intent);
        return new(original.Owner.IdentityScopes().Append(new(
            new(SqlWriteEntity.Contract, original.Owner.ContractId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive)));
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
        var contract = owner.ContractId;
        if (tx.IsolationLevel != IsolationLevel.ReadCommitted ||
            SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, contract) != owner ||
            !SqlKpCopyUndoSql.IsSystemSchemaEligible(conn, tx, default)) throw Changed();
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)]);
        if (inverse is { } undo)
        {
            var expected = CopiedOrder(original.Order, original.Source, undo.Map.TargetId);
            RequireOrder(conn, tx, contract, expected, default);
            var positions = RemapPositions(original.Positions, undo.Map);
            if (!undo.Payload.AsSpan().SequenceEqual(SqlKpCopyReceiptMap.ReadSystemUndo(conn, tx, undo.Forward)) ||
                !StringComparer.Ordinal.Equals(undo.Map.DestinationDigest, ReadNative(conn, tx, owner, undo.Map.TargetId, sourceParent, positions, default)))
                throw Changed();
            SqlKpCopyUndoSql.RequireSystemEdgesUnoccupied(conn, tx, undo.Map, positions, removed: false);
            var rank = expected.Single(s => s.Id == undo.Map.TargetId).Order;
            SqlKpCopyUndoSql.RemoveOnlySystemCopy(conn, tx, undo.Map, positions, contract, sourceParent, rank, expected.Length - rank - 1);
            var audit = SqlServerWorkspace.LogOwnSystemCopyUndo(conn, tx, owner, undo.Map.TargetId, intent.OperationId, undo.Forward.OperationId);
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            if (!SqlKpCopyUndoSql.IsSystemSchemaEligible(conn, tx, default)) throw Changed();
            SqlKpCopyUndoSql.RequireSystemEdgesUnoccupied(conn, tx, undo.Map, positions, removed: true);
            RequireOrder(conn, tx, contract, original.Order, default);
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
            RequireOrder(conn, tx, contract, original.Order, default);
            if (ReadNative(conn, tx, owner, original.Source, sourceParent, original.Positions, default) != original.NativeDigest) throw Changed();
            var graph = SqlServerSystemCopy.CopyGraphInTransaction(conn, tx, contract, original.Source, contract, name, out var refusal, this)
                ?? throw new SqlWriteDependencyException(refusal ?? "Не удалось скопировать систему.");
            var map = SqlKpCopyReceiptMap.Capture(conn, tx, original.Source, graph.RootId);
            if (map.Sections.Count != 1 || map.Sections[0] != new SqlKpCopyReceiptMap.Edge(original.Source, graph.RootId))
                throw Changed();
            var positions = RemapPositions(original.Positions, map);
            var digest = ReadNative(conn, tx, owner, graph.RootId, sourceParent, positions, default);
            var terminal = new SqlWriteReceipt(intent, receipt.Changes)
                { GeneratedIdentity = map.WithDestinationProof(digest).Encode(intent, FixtureNonce) };
            SqlWriteReceiptStore.Record(conn, tx, intent, terminal);
            SqlPositionCopy.VerifySectionMap(conn, tx, contract, contract, owner.ObjectId, positions.Length);
            if (sourceParent is not null)
                RequireOrder(conn, tx, contract, CopiedOrder(original.Order, original.Source, graph.RootId), default);
            SqlKpCopyUndoSql.RequireSystemEdgesUnoccupied(conn, tx, map, positions, removed: false);
            if (ReadNative(conn, tx, owner, graph.RootId, sourceParent, positions, default) != digest) throw Changed();
            receipt = terminal;
        }
        if (SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, contract) != owner) throw Changed();
        return receipt;
    }

    internal SqlSystemCopyCommand CreateHistory(SqlConnection conn, SqlTransaction tx, Guid session,
        SqlWriteExecutionResult result, Guid operation, CancellationToken token)
    {
        _ = SqlWriteReceipt.RequireConfirmed(session, Intent, result);
        if (inverse is not null)
        {
            RequireOrder(conn, tx, original.Owner.ContractId, original.Order, token);
            RequireRemoved(conn, tx, inverse.Map, token);
            return Create(FixtureNonce, original, name, operation, session);
        }
        var payload = SqlKpCopyReceiptMap.ReadStored(conn, tx, Intent, token);
        var map = ReadMap(payload, Intent);
        return new(FixtureNonce, original, name, operation, session, new(Intent, map, payload));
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
            RequireOrder(conn, tx, contract, original.Order, token);
            RequireRemoved(conn, tx, undo.Map, token);
            return 0;
        }
        var map = ReadMap(SqlKpCopyReceiptMap.ReadStored(conn, tx, Intent, token), Intent);
        RequireOrder(conn, tx, contract, CopiedOrder(original.Order, original.Source, map.TargetId), token);
        if (ReadNative(conn, tx, original.Owner, map.TargetId, sourceParent, RemapPositions(original.Positions, map), token) != map.DestinationDigest)
            throw Changed();
        return map.TargetId;
    }

    private SqlKpCopyReceiptMap ReadMap(byte[] payload, SqlWriteIntent intent)
    {
        var map = SqlKpCopyReceiptMap.Decode(payload, intent, FixtureNonce, original.Source);
        if (map.DestinationDigest is null || map.Sections.Count != 1 ||
            map.Sections[0] != new SqlKpCopyReceiptMap.Edge(original.Source, map.TargetId) ||
            !map.Positions.Select(p => p.Source).SequenceEqual(original.Positions.Select(p => p.Id))) throw Changed();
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
        long system, long? parent, IReadOnlyList<Position> positions, CancellationToken token)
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
            WHERE c.id=@doc AND c.object_id=@owner;
            SELECT sy.id AS witness_id,sy.* FROM dbo.systems sy
            """ + hint + """
            WHERE sy.id=@system AND sy.contract_id=@doc
                AND (sy.parent_id=@parent OR (sy.parent_id IS NULL AND @parent IS NULL))
                AND NOT EXISTS (SELECT 1 FROM dbo.systems child
            """ + hint + """
                    WHERE child.parent_id=sy.id);
            SELECT TOP(@limit) p.id AS witness_id,p.* FROM dbo.positions p
            """ + hint + """
            JOIN @expectedPositions e ON e.id=p.id
            WHERE p.system_id=@system AND p.[order]=e.ord AND ISNULL(p.out_of_kp,0)=0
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

using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact selected allocation roots and direct components, without a
/// document revision. A single cell and a batch use the same transaction,
/// existing domain mutation, derived refresh and journal. Deletion of
/// auxiliary user data is not admitted until its structural receipt exists.</summary>
internal sealed class SqlStageAllocationCommand : ISqlWriteAdapter
{
    // The SQL projection has already bounded each MAX value; charge the
    // retained native formula, not the transient copy-digest metadata.
    internal static SqlWriteValue ReadAllocationFormula(IDataRecord reader, SqlFeedProjectionBudget budget)
    {
        if (reader.IsDBNull(8)) return SqlWriteValue.From(null);
        var formula = reader.GetString(8);
        budget.Charge(formula.Length);
        return SqlWriteValue.From(formula);
    }

    internal const string FixtureKind = "fixture32_stage_allocation";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal sealed record Node(long Id, long? ParentId, long? SourceId, long SystemId, long? SourceSystem,
        SqlWriteValue Quantity, SqlWriteValue Formulas, string CopyDigest, long? SourceRow)
    {
        internal bool HasSourceRow => SourceRow is not null;
        internal decimal DisplayQuantity => Quantity.Value is double q ? Money.FromDouble(q) : 0m;
        internal string? RawFormulas => Formulas.Value as string;
    }
    internal sealed record Allocation(long Stage, long Id, SqlWriteValue Quantity);
    internal sealed record Row(long Id, IReadOnlyList<Node> Source,
        IReadOnlyDictionary<long, IReadOnlyList<Node>> Destinations, IReadOnlyList<Allocation> Allocations)
    {
        internal IReadOnlyList<Node> Destination(long stage) =>
            Destinations.TryGetValue(stage, out var nodes) ? nodes : Array.Empty<Node>();
    }
    internal sealed record Section(long Id, long? ParentId, string Digest)
    {
        // Native metadata without derived section money; keep the existing
        // serialized three-field witness for ordinary allocation requests.
        internal string? MetadataDigest { get; init; }
        internal string? CopyDigest { get; init; }
        internal bool EmptySourceNumber { get; init; }
        internal double? Smr { get; init; }
    }
    internal sealed record OwnedSectionRemoval(long StageId, long SourceSystem, Section Section, int Depth);
    internal sealed record Original(SqlStageCreationCommand.Original Group,
        IReadOnlyList<long> TargetStages, IReadOnlyList<Row> Rows, bool WholeDocument,
        IReadOnlyDictionary<(long Contract, long Source), Section> Sections)
    {
        internal IReadOnlyList<SqlStageTargetCommand.TagWitness> MaterialTags { get; init; } =
            Array.Empty<SqlStageTargetCommand.TagWitness>();
        // Signed contractual groups keep independent stage articles. The
        // canonical parent still depends on every member's contribution.
        internal SqlStageTargetCommand.NativeMoney? IndependentMoney { get; init; }
        internal IEnumerable<SqlStageTargetCommand.TagWitness> TagsFor(IEnumerable<Input> edits)
        {
            if(Group.Members.Any(m=>!m.Rest && m.HasTarget))return MaterialTags;
            var affected = edits.Select(x => x.StageId).ToHashSet();
            return MaterialTags.Where(t => t.ContractId == Group.FullId || affected.Contains(t.ContractId) ||
                Group.Members.Any(m => m.Rest && m.Id == t.ContractId));
        }
        internal Section? SectionFor(long stage, long sourceSystem) =>
            Sections.GetValueOrDefault((stage, sourceSystem));
    }
    internal sealed record NativeCell(SqlWriteValue Quantity, SqlWriteValue Formulas)
    {
        internal double? NativeQuantity => (double?)Quantity.Value;
        internal string? NativeFormulas => (string?)Formulas.Value;
    }
    internal sealed record Input(long StageId, long SourceId, decimal Quantity, string? Formula = null, bool Inline = true)
    {
        // Only a private confirmed bulk-history command can supply these values.
        internal IReadOnlyDictionary<long, NativeCell>? NativeHistory { get; init; }
    }
    internal sealed record Edit(Row Current, Input Input);
    private readonly Original original;
    private readonly Input[] inputs;
    private readonly SqlWriteScopePlan scope;
    private readonly long[] removedPhysicalIds;
    private readonly HashSet<SqlWriteTarget> presenceTargets = [];
    private readonly OwnedSectionRemoval[] pruneSections;
    private readonly bool preserveClearMembership;
    private readonly bool stageTransfer;
    private Original? confirmedReadback;
    private long[]? confirmedRemovedSections;

    private SqlStageAllocationCommand(string nonce, Original original, IEnumerable<Input> requested,
        Guid operation, Guid session, IReadOnlyList<OwnedSectionRemoval>? prune = null,
        bool preserveClearMembership = false, bool confirmedHistory = false,bool stageTransfer=false)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new ArgumentException("Exact owned fixture nonce required.", nameof(nonce));
        FixtureNonce = nonce;
        this.stageTransfer=stageTransfer;
        this.original = original;
        var g = original.Group;
        // Every admitted input emits at least one pair of exact targets.
        inputs = requested.Take(SqlWriteBinaryCodec.MaxItems/2+1).OrderBy(x => x.SourceId).ThenBy(x => x.StageId).ToArray();
        var rows = original.Rows.ToDictionary(r => r.Id);
        if (prune is { Count: > SqlWriteBinaryCodec.MaxItems })
            throw new SqlWriteDependencyException("Не подтверждён собственный состав удаляемых разделов.");
        pruneSections = prune?.OrderByDescending(s => s.Depth).ThenBy(s => s.Section.Id).ToArray() ?? [];
        if (pruneSections.Select(s => s.Section.Id).Distinct().Count() != pruneSections.Length ||
            pruneSections.Any(s => s.Depth is < 0 or >= 128 ||
                !original.TargetStages.Contains(s.StageId) ||
                original.SectionFor(s.StageId, s.SourceSystem) != s.Section ||
                !CanonicalCopy(original, s.StageId, s.SourceSystem)))
            throw new SqlWriteDependencyException("Не подтверждён собственный состав удаляемых разделов.");
        if (inputs.Length == 0 || inputs.Select(x => (x.StageId, x.SourceId)).Distinct().Count() != inputs.Length ||
            inputs.Any(x => !rows.ContainsKey(x.SourceId) || !original.TargetStages.Contains(x.StageId)))
            throw new ArgumentException("Exact selected allocation originals required.");
        this.preserveClearMembership = preserveClearMembership ||
            original.WholeDocument && original.TargetStages.Count == 1 &&
            pruneSections.Length == 0 && inputs.All(x => !x.Inline && Removes(x));
        if (this.preserveClearMembership && (original.TargetStages.Count != 1 || pruneSections.Length != 0))
            throw new SqlWriteDependencyException("Изменился состав этапа для точной отмены очистки.");
        // Intent counts all changes and separate row/group dependencies
        // together. Reject impossible receipts before materializing formulas.
        var targets=0;
        var dependenciesCount=checked(original.Rows.Count+1);
        foreach(var input in inputs)
            targets=AddAllocationTargets(targets,rows[input.SourceId].Source.Count,dependenciesCount);
        var changes = new List<SqlWriteChange>(targets);
        var dependencies = new List<SqlWriteExpectation>();
        for (var i = 0; i < inputs.Length; i++)
        {
            var input = inputs[i];
            var row = rows[input.SourceId];
            var member = g.Members.Single(m => m.Id == input.StageId);
            if (member.Rest || member.Locked || member.HasTarget)
                throw new SqlWriteDependencyException("Подписанный этап или остаток нельзя редактировать.");
            var native = input.NativeHistory;
            if (native is null)
            {
                var prepared = StageAllocationCommandPolicy.PrepareQuantity(input.StageId, input.SourceId,
                    input.Quantity, input.Formula);
                if (prepared.Error is { } problem) throw new ArgumentException(problem);
                input = inputs[i] = input with { Quantity = prepared.Quantity };
                if (!input.Inline && !string.IsNullOrEmpty(input.Formula))
                    throw new ArgumentException("Bulk allocation cannot assign a quantity formula.");
            }
            else if (!confirmedHistory || g.AgreementId is not null || input.Inline || input.Formula is not null ||
                native.Count != row.Source.Count || row.Source.Any(n => !native.TryGetValue(n.Id, out var cell) ||
                    cell.Quantity.Value is not (null or double) || cell.NativeQuantity is < 0 ||
                    cell.Formulas.Value is not (null or string)))
                throw new SqlWriteDependencyException("Требуется полное собственное исходное распределение для отмены.");
            var remove = Removes(input);
            var oldBySource = row.Destination(input.StageId).ToDictionary(n => n.SourceId!.Value);
            foreach (var node in row.Source)
            {
                oldBySource.TryGetValue(node.Id, out var old);
                var oldQty = old?.Quantity ?? SqlWriteValue.From(null);
                var oldFormula = old?.Formulas ?? SqlWriteValue.From(null);
                SqlWriteValue wantedQty, wantedFormula;
                if (native is not null)
                {
                    wantedQty = native[node.Id].Quantity;
                    wantedFormula = native[node.Id].Formulas;
                }
                else
                {
                    var root = node.Id == row.Id;
                    var qty = root ? (double)input.Quantity : StageAllocationCommandPolicy.ScaleChild(
                        node.Quantity.Value is double q ? q : 0d, row.Source[0].DisplayQuantity, input.Quantity);
                    if (!root && old is null)
                        qty = (double)Convert.ToDecimal(qty, CultureInfo.InvariantCulture);
                    wantedQty = SqlWriteValue.From(remove ? null : (object)qty);
                    wantedFormula = SqlWriteValue.From(remove ? null : SqlServerStages.StageQtyFormulas(
                        old is null ? node.RawFormulas : old.RawFormulas, root ? input.Formula : null));
                }
                changes.Add(new(Target(input.StageId, node.Id, "qty"), oldQty, wantedQty));
                changes.Add(new(Target(input.StageId, node.Id, "formulas"), oldFormula, wantedFormula));
                // Nullable native values alone cannot distinguish an existing
                // all-NULL row from no row. Retain the presence bit in the own
                // receipt only for that ambiguous structural transition.
                if (g.AgreementId is null && (old is not null) != !remove &&
                    oldQty.Value is null && oldFormula.Value is null &&
                    wantedQty.Value is null && wantedFormula.Value is null)
                {
                    if (presenceTargets.Count >= SqlWriteBinaryCodec.MaxItems - dependenciesCount - targets)
                        throw new SqlWriteDependencyException("Complete stage allocation exceeds the exact receipt target budget.");
                    var presence = Target(input.StageId, node.Id, "present");
                    presenceTargets.Add(presence);
                    changes.Add(new(presence, SqlWriteValue.From(old is not null), SqlWriteValue.From(!remove)));
                }
            }
        }
        // Bind the physical identity of every deleted allocation/component
        // to the already frozen original graph; no later source-ID lookup.
        removedPhysicalIds = inputs.Where(Removes)
            .SelectMany(x => rows[x.SourceId].Destination(x.StageId).Select(n => n.Id))
            .OrderBy(id => id).ToArray();
        if (removedPhysicalIds.Any(id => id <= 0) ||
            removedPhysicalIds.Distinct().Count() != removedPhysicalIds.Length)
            throw new SqlWriteDependencyException("Некорректный состав удаляемого распределения.");
        var perSource = inputs.ToLookup(x => x.SourceId);
        var pathDigests = new Dictionary<(long Stage, long Source), string>();
        foreach (var row in original.Rows)
            dependencies.Add(new(new(SqlWriteEntity.Position, row.Id, "stage_allocation_original"),
                SqlWriteValue.From(Evidence(original, row, perSource[row.Id], pathDigests))));
        var groupEvidence = GroupEvidence(original, pruneSections);
        if(stageTransfer) groupEvidence=SqlActSignatureCommand.Digest(new {groupEvidence,StageTransfer=true});
        var materialTags = original.TagsFor(inputs).ToArray();
        if (materialTags.Length != 0)
            groupEvidence = SqlActSignatureCommand.Digest(new { Group = groupEvidence, Tags = materialTags });
        dependencies.Add(new(new(SqlWriteEntity.Contract, g.FullId, "stage_group"),
            SqlWriteValue.From(this.preserveClearMembership && !original.WholeDocument
                ? SqlActSignatureCommand.Digest(new { groupEvidence, ClearReplay = true }) : groupEvidence)));
        Intent = new(operation, session, FixtureKind, changes, dependencies, protocolEpoch: g.Epoch);
        // All edits of one group share the derived money/rest fence. Other
        // full KPs never take it; unrelated selected rows can confirm
        // sequentially because originals compare only their own allocation.
        var requests = new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Object, g.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, g.ObjectId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, g.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, g.FullId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, g.FullId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, g.FullId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, g.FullId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive)
        };
        if (g.AgreementId is long agreement)
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
                requests.Add(new(new(SqlWriteEntity.Agreement, agreement, role), SqlWriteLockMode.Shared));
        foreach (var id in g.Members.Select(m => m.Id).Append(g.FullId))
            requests.Add(new(new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive));
        requests.AddRange(SqlStageTargetCommand.MaterialTagScopes(materialTags));
        scope = new(requests);
    }

    internal static int AddAllocationTargets(int already, int nativeNodes, int dependencies)
    {
        if (already < 0 || nativeNodes < 1 || dependencies < 1 ||
            dependencies > SqlWriteBinaryCodec.MaxItems ||
            already > SqlWriteBinaryCodec.MaxItems-dependencies ||
            nativeNodes > (SqlWriteBinaryCodec.MaxItems-dependencies-already)/2)
            throw new SqlWriteDependencyException("Complete stage allocation exceeds the exact receipt target budget.");
        return already+2*nativeNodes;
    }

    internal static bool Removes(Input x) => x.NativeHistory is null &&
        x.Quantity <= (x.Inline ? 0.000001m : 0m);
    private static SqlWriteTarget Target(long stage, long source, string field) =>
        new(SqlWriteEntity.Position, source, "stage_" + stage.ToString(CultureInfo.InvariantCulture) + "_" + field);

    // Quantity edits can legitimately refresh derived section money. Fence
    // the physical section and parent edges without comparing derived values.
    private static (long? SourceSection, long? SourceParent, long? TargetSection, long? TargetParent)
        InPlaceSectionEvidence(Original snapshot, Row row, Input input)
    {
        var system = row.Source[0].SystemId;
        var source = snapshot.SectionFor(snapshot.Group.FullId, system);
        var target = snapshot.SectionFor(input.StageId, system);
        return (source?.Id, source?.ParentId, target?.Id, target?.ParentId);
    }

    // Existing section identities must survive a bulk transfer or clear.
    // Inline removal alone may prune its now-empty canonical target. A new
    // target may be created; Read proves its parent and physical identity.
    internal static bool PreservesSectionEdges(
        (long? SourceSection, long? SourceParent, long? TargetSection, long? TargetParent) before,
        (long? SourceSection, long? SourceParent, long? TargetSection, long? TargetParent) after,
        bool removes, bool inline) =>
        before.SourceSection is not null && before.SourceSection == after.SourceSection &&
        before.SourceParent == after.SourceParent &&
        (before.TargetSection is null
            ? removes || after.TargetSection is not null
            : removes && inline && after.TargetSection is null ||
              before.TargetSection == after.TargetSection && before.TargetParent == after.TargetParent);

    private static string Evidence(Original snapshot, Row row, IEnumerable<Input> requested,
        Dictionary<(long Stage, long Source), string> pathDigests)
    {
        var inputs = requested.ToArray();
        var removal = inputs.Where(Removes).Select(x => x.StageId).ToHashSet();
        var sourceSystem = row.Source[0].SystemId;
        var existing = new
        {
            row.Source,
            Destinations = row.Destinations.OrderBy(p => p.Key).Select(p => new
            {
                Stage = p.Key,
                Nodes = removal.Contains(p.Key) ? p.Value : p.Value.Select(n => n with { CopyDigest = "" }).ToArray()
            }),
            row.Allocations,
            Sections = inputs.Where(x => Removes(x) || row.Destination(x.StageId).Count == 0)
                .Select(x => new
                {
                    x.StageId,
                    Source = snapshot.SectionFor(snapshot.Group.FullId, sourceSystem),
                    Target = snapshot.SectionFor(x.StageId, sourceSystem),
                    Path = SectionPathEvidence(snapshot, x.StageId, sourceSystem, pathDigests)
                })
        };
        var inPlaceSections = inputs.Where(x => !Removes(x) && row.Destination(x.StageId).Count != 0)
            .Select(x =>
            {
                var path = InPlaceSectionEvidence(snapshot, row, x);
                return new { x.StageId, path.SourceSection, path.SourceParent, path.TargetSection, path.TargetParent };
            }).ToArray();
        // Only structural requests add the complete path digest. Existing
        // in-place requests keep their narrow section-edge witness.
        return inPlaceSections.Length == 0 ? SqlActSignatureCommand.Digest(existing) :
            SqlActSignatureCommand.Digest(new { Existing = existing, InPlaceSections = inPlaceSections });
    }

    private static string GroupEvidence(Original x, IReadOnlyList<OwnedSectionRemoval>? prune = null)
    {
        var group = new
        {
            x.Group.Epoch, x.Group.FullId, x.Group.ObjectId, x.Group.AgreementId, x.Group.HeaderDigest,
            Members = x.Group.Members.Select(m => new { m.Id, m.Number, m.Rest, m.HasTarget,
                Locked = x.TargetStages.Contains(m.Id) && m.Locked }),
            x.TargetStages, x.WholeDocument
        };
        // Bind the exact post-COMMIT physical section witness to the inverse
        // intent; normal quantity writes retain their existing group digest.
        return prune is null || prune.Count == 0 ? SqlActSignatureCommand.Digest(group) :
            SqlActSignatureCommand.Digest(new { Group = group, Prune = prune.Select(s => new
            {
                s.StageId, s.SourceSystem, s.Depth, Current = x.SectionFor(s.StageId, s.SourceSystem)
            }) });
    }

    private static bool CanonicalCopy(Original graph, long stage, long sourceSystem) =>
        graph.SectionFor(graph.Group.FullId, sourceSystem) is { CopyDigest: not null } source &&
        graph.SectionFor(stage, sourceSystem) is { EmptySourceNumber: true } target &&
        source.CopyDigest == target.CopyDigest;

    private static bool SameSectionStructure(Section before, Section after) =>
        before.Id == after.Id && before.ParentId == after.ParentId &&
        before.MetadataDigest == after.MetadataDigest;

    // Source paths are bounded and deduplicated by the existing SQL read.
    // Tests using an isolated synthetic section may omit its parent witness;
    // real captures always contain the complete path and reject broken edges.
    private static IEnumerable<long> SourcePath(Original graph, long sourceSystem)
    {
        var visited = new HashSet<long>();
        long? id = sourceSystem;
        while (id is long system && graph.SectionFor(graph.Group.FullId, system) is { } source)
        {
            if (visited.Count >= 128 || !visited.Add(system))
                throw new SqlWriteDependencyException("Некорректная иерархия разделов полного КП.");
            yield return system;
            id = source.ParentId;
        }
    }

    private static string SectionPathEvidence(Original graph, long stage, long sourceSystem,
        Dictionary<(long Stage, long Source), string> cache)
    {
        if (cache.TryGetValue((stage, sourceSystem), out var digest)) return digest;
        digest = SqlActSignatureCommand.Digest(SourcePath(graph, sourceSystem).Select(id =>
        {
            var source = graph.SectionFor(graph.Group.FullId, id)!;
            var target = graph.SectionFor(stage, id);
            // Ancestor identity and source clone metadata are dependencies;
            // unrelated derived money on existing ancestors is not. An
            // explicitly owned prune still fences the full native digest.
            return new { source.Id, source.ParentId, source.MetadataDigest,
                TargetId = target?.Id, TargetParent = target?.ParentId };
        }).ToArray());
        cache.Add((stage, sourceSystem), digest);
        return digest;
    }

    // A created path can be reversed only from its own confirmed post-image.
    // Existing parent/peer sections must never become part of the prune set.
    internal static IReadOnlyList<OwnedSectionRemoval> PlanOwnedSectionUndo(
        Original before, Original after, IEnumerable<Input> requested)
    {
        var rows = before.Rows.ToDictionary(r => r.Id);
        var result = new Dictionary<(long Stage, long Source), OwnedSectionRemoval>();
        var seen = new HashSet<(long Stage, long Source)>();
        foreach (var input in requested)
        {
            var row = rows[input.SourceId];
            if (!seen.Add((input.StageId, row.Source[0].SystemId))) continue;
            var path = SourcePath(before, row.Source[0].SystemId).ToArray();
            for (var i = 0; i < path.Length; i++)
            {
                var system = path[i];
                var old = before.SectionFor(input.StageId, system);
                var saved = after.SectionFor(input.StageId, system);
                if (old is not null && saved is not null)
                {
                    if (!SameSectionStructure(old, saved))
                        throw new InvalidOperationException("Структура раздела изменена.");
                    continue;
                }
                if (old is null && saved is null) continue;
                // The original command either created a canonical section or
                // pruned a canonical empty one via the ordinary inline path.
                var graph = old is null ? after : before;
                if (!CanonicalCopy(graph, input.StageId, system))
                    throw new InvalidOperationException("Нельзя восстановить изменённые реквизиты раздела.");
                if (old is null)
                    result.TryAdd((input.StageId, system),
                        new(input.StageId, system, saved!, path.Length - i - 1));
            }
        }
        return result.Values.OrderByDescending(s => s.Depth).ThenBy(s => s.Section.Id).ToArray();
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce, long fullId, long stageId,
        IEnumerable<long> sourceIds, CancellationToken token = default, SqlWriteFeedCursor? displayed = null) =>
        CaptureOwnedSelectionAsync(cs, nonce, fullId, [stageId], sourceIds, token, displayed);

    // Empty target list means all normal stages; null selected IDs means
    // the whole parent. Both memberships are captured in the same Snapshot.
    internal static Task<Original> CaptureOwnedSelectionAsync(string cs, string nonce, long fullId,
        IEnumerable<long> targetStages, IEnumerable<long>? sourceIds, CancellationToken token = default,
        SqlWriteFeedCursor? displayed = null)
    {
        var stages = targetStages.Take(201).OrderBy(id => id).ToArray();
        if (stages.Length > 200 || stages.Any(id => id <= 0) || stages.Distinct().Count() != stages.Length)
            throw new ArgumentException("Недопустимый состав этапов.");
        var ids = sourceIds?.Take(StageBatchPlanner.MaxPositions + 1).OrderBy(id => id).ToArray();
        if (ids is not null && (ids.Length is < 1 or > StageBatchPlanner.MaxPositions ||
            ids[0] <= 0 || ids.Distinct().Count() != ids.Length))
            throw new ArgumentException("Недопустимый состав выделенных позиций.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            _ = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            return Read(conn, tx, fullId, stages, ids, ct);
        }, token);
    }

    internal static SqlStageAllocationCommand CreateOwnedSchema32(string nonce, Original original,
        IEnumerable<Input> inputs, Guid operation, Guid session) => new(nonce, original, inputs, operation, session);

    // Shared planner used by the normal inline bulk preview. No separate
    // arithmetic or per-stage writer: all proposed changes become one intent.
    internal static SqlStageAllocationCommand? CreateBatchOwnedSchema32(string nonce, Original original,
        StageBatchPlanner.Action action, long? targetStage, Guid operation, Guid session)
    {
        var stages = original.Group.Members.Where(m => !m.Rest).OrderBy(m => m.Number)
            .ThenBy(m => m.Id).Select(m => m.Id).ToArray();
        if (action == StageBatchPlanner.Action.PutRemaining &&
            (targetStage is not long target || !original.TargetStages.Contains(target)) ||
            action == StageBatchPlanner.Action.ReturnSelected && targetStage is not null)
            throw new ArgumentException("Неверная цель массового распределения.");
        var snapshots = original.Rows.Select(r =>
        {
            var allocations = r.Allocations.ToDictionary(q => q.Stage,
                q => q.Quantity.Value is double value ? Money.FromDouble(value) : 0m);
            var values = stages.Select(id => allocations.GetValueOrDefault(id)).ToArray();
            return new StageBatchPlanner.Snapshot(r.Id, r.Source[0].DisplayQuantity,
                r.Source[0].DisplayQuantity - values.Sum(), values);
        }).ToArray();
        if (snapshots.Length == 0) return null;
        // Reuse the exact receipt item accounting during planning, not after
        // allocating an unbounded list of stage changes. The constructor
        // repeats the same guard for every input route, including Undo.
        var nativeNodeCounts = original.Rows.ToDictionary(r => r.Id, r => r.Source.Count);
        var dependencyCount = checked(original.Rows.Count+1);
        var targetCount = 0;
        var changes = StageBatchPlanner.Plan(snapshots, snapshots.Select(r => r.PositionId).ToArray(),
            stages.Length, action, targetStage is long stage ? Array.IndexOf(stages, stage) : -1,
            id => { targetCount = AddAllocationTargets(targetCount,nativeNodeCounts[id],dependencyCount); });
        if (changes.Count == 0) return null;
        return new(nonce, original, changes.Select(c =>
            new Input(stages[c.StageIndex], c.PositionId, c.After, Inline: false)), operation, session);
    }

    // Move the entire selected allocated quantity between two normal
    // stages of the SAME full estimate. This is the existing return/put
    // quantity operation in one intent, never a physical reparenting.
    internal static SqlStageAllocationCommand? CreateTransferOwnedSchema32(string nonce,Original original,
        long from,long to,Guid operation,Guid session)
    {
        if(from<=0 || to<=0 || from==to || original.Group.AgreementId.HasValue ||
            original.TargetStages.Count!=2 || !original.TargetStages.Contains(from) || !original.TargetStages.Contains(to) ||
            original.Group.Members.Count(m=>(m.Id==from || m.Id==to) && !m.Rest && !m.Locked && !m.HasTarget)!=2)
            throw TransferChanged();
        var edits=new List<Input>();
        foreach(var row in original.Rows)
        {
            var source=row.Destination(from);
            var target=row.Destination(to);
            if(source.Count==0) continue;
            var fromQty=ExactTransferQuantity(source[0]);
            if(fromQty==0) continue;
            var toQty=target.Count==0?0m:ExactTransferQuantity(target[0]);
            var amount=checked(fromQty+toQty);
            if(amount>NumberText.MaxNumber || decimal.Round(amount,6)!=amount || Money.FromDouble((double)amount)!=amount ||
                row.Source.Count==0) throw TransferChanged();
            var roots=row.Source.ToDictionary(n=>n.Id);
            // Deleting an altered physical copy would make the existing
            // structural inverse impossible. Preserve all unrelated target
            // metadata; the quantity key cannot be silently discarded.
            RequireTransferFamily(row,source,roots,from,requireCanonicalCopy:true);
            if(target.Count!=0) RequireTransferFamily(row,target,roots,to,requireCanonicalCopy:false);
            var srcById=source.ToDictionary(n=>n.SourceId!.Value);
            var destById=target.ToDictionary(n=>n.SourceId!.Value);
            // Stage components are scaled by the canonical legacy 3-decimal
            // rule. A customised amount or an otherwise lossy merge is not a
            // move of the original quantities, so refuse instead of rounding it away.
            foreach(var child in row.Source.Skip(1))
            {
                var fullQty=child.Quantity.Value is double q?q:0d;
                double Scale(decimal qty)=>StageAllocationCommandPolicy.ScaleChild(fullQty,row.Source[0].DisplayQuantity,qty);
                if(!srcById[child.Id].Quantity.MatchesNative(Scale(fromQty)) ||
                    (target.Count!=0 && !destById[child.Id].Quantity.MatchesNative(Scale(toQty))) ||
                    Money.FromDouble(Scale(fromQty))+(target.Count==0?0m:Money.FromDouble(Scale(toQty)))!=Money.FromDouble(Scale(amount)))
                    throw TransferChanged();
            }
            edits.Add(new(from,row.Id,0m,Inline:false));
            edits.Add(new(to,row.Id,amount,Inline:false));
        }
        return edits.Count==0?null:new(nonce,original,edits,operation,session,stageTransfer:true);
    }

    private static SqlWriteDependencyException TransferChanged() =>
        new("Перенос между этапами требует точных обычных объёмов, полных комплектующих и неизменённых исходных реквизитов.");

    private static decimal ExactTransferQuantity(Node node)
    {
        var qty=node.DisplayQuantity;
        if(qty<0 || qty>NumberText.MaxNumber || !node.Quantity.MatchesNative((double)qty))
            throw TransferChanged();
        return qty;
    }

    private static void RequireTransferFamily(Row row,IReadOnlyList<Node> nodes,Dictionary<long,Node> source,
        long stage,bool requireCanonicalCopy)
    {
        if(nodes.Count!=source.Count || nodes[0].SourceId!=row.Id || nodes[0].ParentId is not null ||
            !row.Allocations.Any(a=>a.Stage==stage && a.Id==nodes[0].Id && a.Quantity.Equals(nodes[0].Quantity)) ||
            nodes.Select(n=>n.SourceId).Distinct().Count()!=nodes.Count) throw TransferChanged();
        foreach(var node in nodes)
        {
            if(node.SourceId is not long id || !source.TryGetValue(id,out var origin) ||
                node.SourceSystem!=row.Source[0].SystemId || node.SystemId!=nodes[0].SystemId ||
                (id==row.Id?node.ParentId is not null:node.ParentId!=nodes[0].Id) ||
                SqlFormulaKeyEvidence.Read(node.Formulas,"qty").Value is not null ||
                requireCanonicalCopy && (node.HasSourceRow || node.CopyDigest!=origin.CopyDigest ||
                    SqlServerStages.StageQtyFormulas(node.RawFormulas,null)!=SqlServerStages.StageQtyFormulas(origin.RawFormulas,null)))
                throw TransferChanged();
        }
    }

    internal int TransferPositionCount => stageTransfer?inputs.Select(x=>x.SourceId).Distinct().Count():0;

    // Legacy ClearStage removes existing linked allocations, including tiny
    // and zero quantities. Independent stage-only rows are not allocations.
    internal static SqlStageAllocationCommand? CreateClearOwnedSchema32(string nonce, Original original,
        long stageId, Guid operation, Guid session)
    {
        if (!original.WholeDocument || original.TargetStages.Count != 1 || original.TargetStages[0] != stageId)
            throw new ArgumentException("Для очистки нужен полный снимок выбранного этапа.");
        var edits = original.Rows.Where(r => r.Destination(stageId).Count != 0)
            .Select(r => new Input(stageId, r.Id, 0m, Inline: false)).ToArray();
        return edits.Length == 0 ? null : new(nonce, original, edits, operation, session);
    }

    internal static Original Read(SqlConnection conn, SqlTransaction tx, long fullId,
        IReadOnlyList<long> requestedStages, IReadOnlyList<long>? selected, CancellationToken token = default,
        ICollection<SqlStageTargetCommand.StageMoney>? allocationMoney = null)
    {
        var group = SqlStageCreationCommand.Read(conn, tx, fullId, false, token, validateCreation: false,
            allocationMoney: allocationMoney);
        var allowed = group.Members.Where(m => !m.Rest).Select(m => m.Id).ToHashSet();
        var targets = requestedStages.Count == 0 ? allowed.OrderBy(id => id).ToArray() : requestedStages.ToArray();
        if (targets.Length == 0 || targets.Any(id => !allowed.Contains(id)))
            throw new SqlWriteDependencyException("Этап изменил принадлежность.");
        var whole = selected is null;
        IReadOnlyList<long> ids = selected ?? ReadSourceIds(conn, tx, fullId, token);
        var result = new List<Row>(ids.Count);
        var sections = new Dictionary<(long Contract, long Source), Section>();
        // A 10,000-root group with one component and an existing target
        // has 40,000 native nodes plus 10,000 allocation witnesses. Use the
        // shared protocol item budget for capture, not the old 40k cap.
        // Intent construction still checks exact target and byte budgets.
        var totalNodes = 0;
        var formulaBudget = new SqlFeedProjectionBudget();
        foreach (var batch in ids.Chunk(200))
        {
            var source = batch.ToDictionary(id => id, _ => new List<Node>());
            var destination = batch.ToDictionary(id => id, _ => new Dictionary<long, List<Node>>());
            var allocations = batch.ToDictionary(id => id, _ => new List<Allocation>());
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            cmd.Parameters.Add("@textBytes", SqlDbType.Int).Value = 2 * SqlWriteBinaryCodec.MaxTextLength;
            cmd.Parameters.Add("@rowLimit", SqlDbType.Int).Value = SqlWriteBinaryCodec.MaxItems - totalNodes - sections.Count + 1;
            // Sections may repeat across chunks; do not truncate previously seen keys.
            cmd.Parameters.Add("@sectionLimit", SqlDbType.Int).Value = SqlWriteBinaryCodec.MaxItems + 1;
            var targetNames = targets.Select((id, i) =>
            {
                var name = "@s" + i.ToString(CultureInfo.InvariantCulture);
                cmd.Parameters.Add(name, SqlDbType.BigInt).Value = id;
                return "(" + name + ")";
            });
            var names = batch.Select((id, i) =>
            {
                var name = "@p" + i.ToString(CultureInfo.InvariantCulture);
                cmd.Parameters.Add(name, SqlDbType.BigInt).Value = id;
                return "(" + name + ")";
            });
            cmd.CommandText = "SET NOCOUNT ON; DECLARE @selected TABLE(id bigint PRIMARY KEY); INSERT @selected VALUES " +
                string.Join(",", names) + "; DECLARE @targets TABLE(id bigint PRIMARY KEY); INSERT @targets VALUES " +
                string.Join(",", targetNames) + ";" + """
                WITH roots AS (
                    SELECT p.id,p.id AS src,sy.contract_id
                    FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN @selected q ON q.id=p.id
                    WHERE sy.contract_id=@full AND p.parent_id IS NULL AND p.out_of_kp=0
                    UNION ALL
                    SELECT p.id,p.stage_src,sy.contract_id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    JOIN @selected q ON q.id=p.stage_src JOIN @targets t ON t.id=sy.contract_id
                    WHERE p.parent_id IS NULL AND p.out_of_kp=0
                ), nodes AS (
                    SELECT r.src,r.contract_id,r.id AS node FROM roots r
                    UNION ALL
                    SELECT r.src,r.contract_id,p.id FROM roots r JOIN dbo.positions p ON p.parent_id=r.id
                    WHERE r.contract_id<>@full OR p.out_of_kp=0
                )
                SELECT TOP (@rowLimit) n.src,n.contract_id,p.id,p.parent_id,p.stage_src,p.system_id,sy.stage_sys_src,
                    p.qty,CASE WHEN DATALENGTH(p.formulas)<=@textBytes THEN p.formulas END,
                    CASE WHEN sy.contract_id=n.contract_id AND p.out_of_kp=0
                      AND (p.parent_id IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.positions c WHERE c.parent_id=p.id))
                      AND ISNULL(DATALENGTH(p.formulas),0)<=@textBytes
                      AND ISNULL(DATALENGTH(p.name),0)<=@textBytes
                      AND ISNULL(DATALENGTH(p.note),0)<=@textBytes
                      AND ISNULL(DATALENGTH(p.extra_json),0)<=@textBytes
                      AND ISNULL(DATALENGTH(p.cost_note),0)<=@textBytes
                      THEN 1 ELSE 0 END,p.source_row,
                    p.catalog_item_id,p.num,p.basis,
                    CASE WHEN DATALENGTH(p.name)<=@textBytes THEN p.name END,
                    p.unit,p.price,p.purchase_price,
                    CASE WHEN DATALENGTH(p.note)<=@textBytes THEN p.note END,
                    CASE WHEN DATALENGTH(p.extra_json)<=@textBytes THEN p.extra_json END,
                    p.[order],p.area_manual,p.work_price,
                    CASE WHEN DATALENGTH(p.cost_note)<=@textBytes THEN p.cost_note END,
                    p.cost_color,p.work_sell,p.work_cost
                FROM nodes n JOIN dbo.positions p ON p.id=n.node JOIN dbo.systems sy ON sy.id=p.system_id
                ORDER BY n.src,n.contract_id,CASE WHEN p.parent_id IS NULL THEN 0 ELSE 1 END,p.id;
                SELECT TOP (@rowLimit) p.stage_src,sy.contract_id,p.id,p.qty
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id
                JOIN @selected q ON q.id=p.stage_src
                WHERE c.stage_of=@full AND c.stage_rest=0 AND p.parent_id IS NULL AND p.out_of_kp=0
                ORDER BY p.stage_src,sy.contract_id,p.id;
                WITH selectedSystems AS (
                    SELECT DISTINCT p.system_id FROM dbo.positions p JOIN @selected q ON q.id=p.id
                    JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@full
                ), sourcePaths AS (
                    SELECT sy.id,sy.parent_id FROM dbo.systems sy
                    JOIN selectedSystems q ON q.system_id=sy.id WHERE sy.contract_id=@full
                    UNION ALL
                    SELECT sy.id,sy.parent_id FROM dbo.systems sy
                    JOIN sourcePaths child ON child.parent_id=sy.id WHERE sy.contract_id=@full
                ), pathSystems AS (SELECT DISTINCT id FROM sourcePaths)
                SELECT TOP (@sectionLimit) sy.contract_id,CASE WHEN sy.contract_id=@full THEN sy.id ELSE sy.stage_sys_src END,
                    sy.id,sy.parent_id,sy.name,sy.[order],sy.heading,sy.source_num,sy.smr_amount,
                    CASE WHEN src.contract_id=@full AND
                        (src.parent_id IS NULL AND sy.parent_id IS NULL OR
                         src.parent_id IS NOT NULL AND sp.contract_id=@full AND
                         dp.contract_id=sy.contract_id AND
                         (sy.contract_id=@full AND dp.id=sp.id OR
                          sy.contract_id<>@full AND dp.stage_sys_src=sp.id))
                        THEN 1 ELSE 0 END
                FROM dbo.systems sy
                JOIN dbo.systems src ON src.id=CASE WHEN sy.contract_id=@full THEN sy.id ELSE sy.stage_sys_src END
                LEFT JOIN dbo.systems sp ON sp.id=src.parent_id
                LEFT JOIN dbo.systems dp ON dp.id=sy.parent_id
                WHERE (sy.contract_id=@full AND sy.id IN(SELECT id FROM pathSystems))
                    OR (sy.contract_id IN(SELECT id FROM @targets)
                        AND sy.stage_sys_src IN(SELECT id FROM pathSystems))
                ORDER BY sy.contract_id,sy.id OPTION(MAXRECURSION 128);
                """;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            long? Id(int i) => r.IsDBNull(i) ? null : SqlInteger.ReadInt64(r, i);
            SqlWriteValue Number(int i) => SqlWriteValue.From(r.IsDBNull(i) ? null : (object)r.GetDouble(i));
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++totalNodes > SqlWriteBinaryCodec.MaxItems - sections.Count || r.GetInt32(9) != 1)
                    throw new SqlWriteDependencyException("Неоднозначный или слишком большой состав комплектующих/текста.");
                // SQL suppresses over-limit MAX values and the guard above rejects the row;
                // accepted formulas are retained across every source batch.
                var formulas = ReadAllocationFormula(r, formulaBudget);
                var src = SqlInteger.ReadInt64(r, 0);
                var contract = SqlInteger.ReadInt64(r, 1);
                var copy = new object?[r.FieldCount - 11];
                for (var i = 11; i < r.FieldCount; i++) copy[i - 11] = r.IsDBNull(i) ? null : r.GetValue(i);
                var nodes = source[src];
                if (contract != fullId)
                {
                    if (!destination[src].TryGetValue(contract, out var destinationNodes))
                        destination[src].Add(contract, destinationNodes = new());
                    nodes = destinationNodes;
                }
                nodes.Add(new(
                    SqlInteger.ReadInt64(r, 2), Id(3), Id(4), SqlInteger.ReadInt64(r, 5), Id(6),
                    Number(7), formulas,
                    SqlActSignatureCommand.Digest(copy), Id(10)));
            }
            if (!r.NextResult()) throw new InvalidDataException("Нет состава распределения.");
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++totalNodes > SqlWriteBinaryCodec.MaxItems - sections.Count || !allowed.Contains(SqlInteger.ReadInt64(r, 1)))
                    throw new SqlWriteDependencyException("Позиция вне проверенного состава этапов.");
                allocations[SqlInteger.ReadInt64(r, 0)].Add(new(SqlInteger.ReadInt64(r, 1),
                    SqlInteger.ReadInt64(r, 2), Number(3)));
            }
            if (!r.NextResult()) throw new InvalidDataException("Нет состава разделов распределения.");
            var seenSections = new HashSet<(long Contract, long Source)>();
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                var key = (SqlInteger.ReadInt64(r, 0), SqlInteger.ReadInt64(r, 1));
                // Keep the existing native digest; the extra column proves
                // the source/destination parent mapping, not editable metadata.
                if (r.GetInt32(r.FieldCount - 1) != 1)
                    throw new SqlWriteDependencyException("Раздел этапа привязан к неверному родителю.");
                var fields = new object?[r.FieldCount - 5];
                for (var i = 4; i < r.FieldCount - 1; i++) fields[i - 4] = r.IsDBNull(i) ? null : r.GetValue(i);
                var sectionId = SqlInteger.ReadInt64(r, 2);
                var parentId = Id(3);
                var digest = SqlActSignatureCommand.Digest(fields);
                if (!seenSections.Add(key))
                    throw new SqlWriteDependencyException("Неоднозначная связь раздела этапа.");
                if (sections.TryGetValue(key, out var previous))
                {
                    if (previous.Id != sectionId || previous.ParentId != parentId || previous.Digest != digest)
                        throw new SqlWriteDependencyException("Неоднозначная связь раздела этапа.");
                    continue;
                }
                sections.Add(key, new Section(sectionId, parentId, digest)
                {
                    MetadataDigest = SqlActSignatureCommand.Digest(fields.Take(4).ToArray()),
                    CopyDigest = SqlActSignatureCommand.Digest(fields.Take(3).ToArray()),
                    EmptySourceNumber = fields[3] is string number && number.Length == 0,
                    Smr = fields[4] is double amount ? amount : null
                });
                if (sections.Count > SqlWriteBinaryCodec.MaxItems - totalNodes)
                    throw new SqlWriteDependencyException("Состав разделов превышает допустимый пакет.");
            }
            if (r.NextResult()) throw new InvalidDataException("Unexpected allocation result.");
            foreach (var id in batch)
            {
                var a = source[id]; var graphs = destination[id]; var quantities = allocations[id];
                if (a.Count == 0 || a[0].Id != id || a[0].ParentId is not null ||
                    a.Any(n => n.SourceId is not null || n.SystemId != a[0].SystemId) ||
                    a.Skip(1).Any(n => n.ParentId != id) ||
                    quantities.Select(q => q.Stage).Distinct().Count() != quantities.Count)
                    throw new SqlWriteDependencyException("Неоднозначная исходная позиция или распределение.");
                if (!sections.TryGetValue((fullId, a[0].SystemId), out var sourceSection) ||
                    sourceSection.Id != a[0].SystemId)
                    throw new SqlWriteDependencyException("Не подтверждён исходный раздел распределения.");
                var children = a.Skip(1).Select(n => n.Id).ToHashSet();
                var byStage = quantities.ToDictionary(q => q.Stage);
                foreach (var stage in targets)
                {
                    graphs.TryGetValue(stage, out var d);
                    var target = byStage.GetValueOrDefault(stage);
                    if ((d is null) != (target is null) ||
                        d is not null && (target!.Id != d[0].Id || !target.Quantity.Equals(d[0].Quantity) ||
                            !sections.TryGetValue((stage, a[0].SystemId), out var destinationSection) ||
                            destinationSection.Id != d[0].SystemId ||
                            d[0].ParentId is not null || d[0].SourceId != id ||
                            d.Any(n => n.SourceId is null || n.SystemId != d[0].SystemId ||
                                n.SourceSystem != a[0].SystemId) ||
                            d.Select(n => n.SourceId).Distinct().Count() != d.Count ||
                            d.Skip(1).Any(n => n.ParentId != d[0].Id || !children.Contains(n.SourceId!.Value))))
                        throw new SqlWriteDependencyException("Неоднозначная связь строки или комплектующего этапа.");
                }
                result.Add(new(id, a.AsReadOnly(), graphs.ToDictionary(p => p.Key,
                    p => (IReadOnlyList<Node>)p.Value.AsReadOnly()), quantities.AsReadOnly()));
            }
        }
        // Sections are shared across source batches; count their unique
        // identities with the actual retained graph, including late batches.
        if (sections.Count > SqlWriteBinaryCodec.MaxItems - totalNodes)
            throw new SqlWriteDependencyException("Состав распределения превышает допустимый пакет.");
        var independent=group.Members.Any(m=>!m.Rest && m.HasTarget)
            ? SqlStageTargetCommand.ReadNative(conn,tx,fullId,targets[0],token,captureMaterialTags:true):null;
        if(independent is not null)
        {
            // Same native group under the same caller transaction. Reuse its
            // established percent-tag reader, not guessed form names.
            if(!independent.Stages.Select(s=>(s.Id,s.Rest,s.Locked,s.Target.Value is not null))
                .SequenceEqual(group.Members.Select(m=>(m.Id,m.Rest,m.Locked,m.HasTarget))))
                throw new SqlWriteDependencyException("Изменился расчётный состав этапов.");
            if(allocationMoney is not null)
            {
                var parent=allocationMoney.Single(s=>s.Id==fullId);
                if(!independent.Mode.Equals(parent.Mode) || !independent.Smr.Equals(parent.Smr) ||
                    !independent.Transport.Equals(parent.Transport) || !independent.ParentPnr.Equals(parent.Pnr) ||
                    !independent.ParentPercent.Equals(parent.Percent) ||
                    !independent.Stages.SequenceEqual(allocationMoney.Where(s=>s.Id!=fullId)))
                    throw new SqlWriteDependencyException("Изменились исходные суммы группы этапов.");
            }
        }
        var tags=independent?.MaterialTags ?? SqlStageTargetCommand.ReadContractMaterialTags(conn, tx, group.Members
            .Where(m => !m.HasTarget && (m.Rest || !m.Locked && targets.Contains(m.Id)))
            .Select(m => m.Id).Append(fullId), token);
        return new(group, Array.AsReadOnly(targets), result.AsReadOnly(), whole, sections)
            { MaterialTags = tags, IndependentMoney=independent };
    }

    private static long[] ReadSourceIds(SqlConnection conn, SqlTransaction tx, long fullId, CancellationToken token)
    {
        using var cmd = new SqlCommand("""
            SELECT TOP (@limit) p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@full AND p.parent_id IS NULL AND p.out_of_kp=0 ORDER BY p.id
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = StageBatchPlanner.MaxPositions + 1;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (reader.FieldCount != 1 || reader.GetName(0) != "id" ||
            (reader.GetFieldType(0) != typeof(long) && reader.GetFieldType(0) != typeof(int)))
            throw new InvalidDataException("Unexpected full-stage membership result.");
        var ids = new List<long>();
        long previous = 0;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (ids.Count >= StageBatchPlanner.MaxPositions)
                throw new SqlWriteDependencyException("Состав полного КП превышает допустимый пакет.");
            var id = SqlInteger.ReadInt64(reader, 0);
            if (id <= previous)
                throw new SqlWriteDependencyException("Неоднозначный состав полного КП.");
            ids.Add(id);
            previous = id;
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected full-stage membership result.");
        token.ThrowIfCancellationRequested();
        return ids.ToArray();
    }

    // Whole-stage clear removes only the linked allocations. Independent
    // positions and even empty/unmapped sections must survive the transaction.
    // Keep a narrow identity projection, not a second full estimate snapshot.
    internal readonly record struct ClearAmounts(long? Price, long? PurchasePrice, long? WorkPrice,
        long? WorkSell, long? WorkCost, long? AreaManual);

    internal readonly record struct ClearPosition(long Id, long System, long? Parent, long? Source, bool? OutOfKp,
        long? ProcurementId = null, int Order = 0, long? QuantityBits = null)
    {
        internal ClearAmounts Amounts { get; init; }
        internal string? ProcurementBasis { get; init; }
    }

    internal static ClearPosition ReadClearPosition(IDataRecord reader)
    {
        long? OptionalId(int ordinal) => reader.IsDBNull(ordinal) ? null : SqlInteger.ReadInt64(reader, ordinal);
        long? Bits(int ordinal) => reader.IsDBNull(ordinal) ? null : BitConverter.DoubleToInt64Bits(reader.GetDouble(ordinal));
        var procurement = OptionalId(5);
        var basis = procurement is null ? null : SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            // Fixed schema32 scalar fields, no MAX transfer or retained user text.
            // Use exact type/null markers, UTF-16 and FLOAT bits rather than displayed values.
            for (var ordinal = 14; ordinal < 24; ordinal++)
                SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal)));
        });
        return new(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1), OptionalId(2), OptionalId(3),
            reader.IsDBNull(4) ? null : SqlFlag.Read(reader, 4), procurement, SqlInteger.ReadInt32(reader, 6), Bits(7))
        {
            Amounts = new(Bits(8), Bits(9), Bits(10), Bits(11), Bits(12), Bits(13)),
            ProcurementBasis = basis
        };
    }
    internal readonly record struct ClearSection(long Id, long? Parent, long? Source, int Order = 0);
    // Kind 5 targets a section, not a position. Their physical IDs can overlap.
    internal readonly record struct ClearAuxLink(int Kind, long Id, long Position, long? Owner)
    {
        internal bool TargetsPosition => Kind != 5;
    }
    internal sealed record ClearMembership(IReadOnlyList<ClearPosition> Positions, IReadOnlyList<ClearSection> Sections)
    {
        internal IReadOnlyList<ClearAuxLink> Auxiliary { get; init; } = [];
    }

    internal static bool MatchesClearMembership(ClearMembership before, ClearMembership after,
        IReadOnlyCollection<long> removed, IReadOnlyCollection<long>? restored = null)
    {
        var gone = removed.ToHashSet();
        var added = restored?.ToHashSet() ?? [];
        if (gone.Count != removed.Count || added.Count != (restored?.Count ?? 0) || gone.Overlaps(added) ||
            before.Positions.Count - gone.Count != after.Positions.Count - added.Count ||
            before.Positions.Count(p => gone.Contains(p.Id)) != gone.Count ||
            after.Positions.Count(p => added.Contains(p.Id)) != added.Count ||
            before.Positions.Any(p => added.Contains(p.Id) || gone.Contains(p.Id) && p.ProcurementId is not null) ||
            after.Positions.Any(p => gone.Contains(p.Id) || added.Contains(p.Id) && p.ProcurementId is not null))
            return false;
        return before.Positions.Where(p => !gone.Contains(p.Id))
                .SequenceEqual(after.Positions.Where(p => !added.Contains(p.Id))) &&
            before.Sections.SequenceEqual(after.Sections) &&
            before.Auxiliary.SequenceEqual(after.Auxiliary) &&
            !after.Auxiliary.Any(link => link.TargetsPosition &&
                (gone.Contains(link.Position) || added.Contains(link.Position)));
    }

    internal static void RequireCreatedIdentity(Dictionary<(long Stage, long Source), long> created,
        long stage, long source, long readbackId, bool section = false)
    {
        if (!created.Remove((stage, source), out var expected) || expected != readbackId)
            throw new SqlWriteDependencyException(section ? "Не подтверждён собственный ID созданного раздела этапа." :
                "Не подтверждён собственный ID восстановленной строки этапа.");
    }

    private static ClearMembership ReadClearMembership(SqlConnection conn, SqlTransaction tx, long stage)
    {
        // The owned schema gate requires an unfiltered unique procurement
        // position_id key. This lookup cannot expand the stage position set.
        using var cmd = new SqlCommand("""
            SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,pr.id AS procurement_id,p.[order],p.qty,
                p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,p.area_manual,
                pr.supplier_id,pr.cost_price,pr.stage,pr.source,pr.order_ref,pr.invoice_ref,
                pr.paid_date,pr.due_date,pr.updated_at,pr.updated_by
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            LEFT JOIN dbo.procurement pr ON pr.position_id=p.id
            WHERE sy.contract_id=@stage ORDER BY p.id;
            SELECT id,parent_id,stage_sys_src,[order] FROM dbo.systems
            WHERE contract_id=@stage ORDER BY id;
            WITH stage_rows AS (
                SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@stage)
            SELECT TOP (@limit) kind,id,position_id,owner_id FROM (
                SELECT 1 AS kind,m.id,m.position_id,m.shipment_id AS owner_id
                FROM dbo.movements m JOIN stage_rows p ON p.id=m.position_id
                UNION ALL
                SELECT 2,l.id,l.position_id,l.shipment_id
                FROM dbo.shipment_lines l JOIN stage_rows p ON p.id=l.position_id
                UNION ALL
                SELECT 3,l.id,l.position_id,l.act_id
                FROM dbo.act_lines l JOIN stage_rows p ON p.id=l.position_id
                UNION ALL
                SELECT 4,linked.id,p.id,linked.system_id
                FROM dbo.positions linked JOIN stage_rows p ON p.id=linked.stage_src
                UNION ALL
                SELECT 5,linked.id,target.id,linked.contract_id
                FROM dbo.systems linked
                JOIN dbo.systems target ON target.id=linked.stage_sys_src
                WHERE target.contract_id=@stage
            ) links
            ORDER BY kind,id;
            """, conn, tx);
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stage;
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = SqlWriteBinaryCodec.MaxItems + 1;
        using var reader = cmd.ExecuteReader();
        long? OptionalId(int ordinal) => reader.IsDBNull(ordinal) ? null : SqlInteger.ReadInt64(reader, ordinal);
        var positions = new List<ClearPosition>();
        var sections = new List<ClearSection>();
        long previous = 0;
        if (reader.FieldCount != 24 || reader.GetName(0) != "id" || reader.GetName(4) != "out_of_kp" ||
            reader.GetName(5) != "procurement_id" || reader.GetName(6) != "order" || reader.GetName(7) != "qty" ||
            reader.GetName(8) != "price" || reader.GetName(13) != "area_manual" ||
            reader.GetName(14) != "supplier_id" || reader.GetName(23) != "updated_by")
            throw new InvalidDataException("Unexpected stage clear position result.");
        while (reader.Read())
        {
            var id = SqlInteger.ReadInt64(reader, 0);
            if (id <= previous || positions.Count >= SqlWriteBinaryCodec.MaxItems)
                throw new SqlWriteDependencyException("Некорректный или слишком большой состав этапа.");
            positions.Add(ReadClearPosition(reader));
            previous = id;
        }
        if (!reader.NextResult() || reader.FieldCount != 4 || reader.GetName(0) != "id" ||
            reader.GetName(2) != "stage_sys_src" || reader.GetName(3) != "order")
            throw new InvalidDataException("Unexpected stage clear section result.");
        previous = 0;
        while (reader.Read())
        {
            var id = SqlInteger.ReadInt64(reader, 0);
            if (id <= previous || sections.Count >= SqlWriteBinaryCodec.MaxItems - positions.Count)
                throw new SqlWriteDependencyException("Некорректный или слишком большой состав разделов этапа.");
            sections.Add(new(id, OptionalId(1), OptionalId(2), SqlInteger.ReadInt32(reader, 3)));
            previous = id;
        }
        if (!reader.NextResult() || reader.FieldCount != 4 || reader.GetName(0) != "kind" ||
            reader.GetName(1) != "id" || reader.GetName(2) != "position_id" || reader.GetName(3) != "owner_id")
            throw new InvalidDataException("Unexpected stage clear auxiliary result.");
        var auxiliary = new List<ClearAuxLink>();
        var previousKind = 0;
        previous = 0;
        while (reader.Read())
        {
            var kind = SqlInteger.ReadInt32(reader, 0);
            var id = SqlInteger.ReadInt64(reader, 1);
            var position = SqlInteger.ReadInt64(reader, 2);
            var owner = OptionalId(3);
            if (kind is < 1 or > 5 || kind < previousKind || id <= 0 ||
                kind == previousKind && id <= previous || position <= 0 || owner is <= 0 ||
                (kind != 1 && owner is null) ||
                auxiliary.Count >= SqlWriteBinaryCodec.MaxItems - positions.Count - sections.Count)
                throw new SqlWriteDependencyException("Некорректный или слишком большой состав связанных строк этапа.");
            auxiliary.Add(new(kind, id, position, owner));
            previousKind = kind;
            previous = id;
        }
        if (reader.NextResult())
            throw new InvalidDataException("Unexpected stage clear membership result.");
        return new(positions, sections) { Auxiliary = auxiliary };
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact allocation intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordBeforeTerminalProof: false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordBeforeTerminalProof: true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        bool recordBeforeTerminalProof)
    {
        RequireIntent(intent);
        var g = original.Group;
        var ids = original.Rows.Select(r => r.Id).ToArray();
        var beforeMoney = new List<SqlStageTargetCommand.StageMoney>();
        var current = Read(conn, tx, g.FullId, original.TargetStages, original.WholeDocument ? null : ids,
            allocationMoney: beforeMoney);
        if (GroupEvidence(current, pruneSections) != GroupEvidence(original, pruneSections) ||
            !current.TagsFor(inputs).SequenceEqual(original.TagsFor(inputs)) ||
            pruneSections.Any(s => current.SectionFor(s.StageId, s.SourceSystem) != s.Section ||
                !CanonicalCopy(current, s.StageId, s.SourceSystem)) ||
            !current.Rows.Select(r => r.Id).SequenceEqual(ids))
            throw new SqlWriteDependencyException("Состав этапов или полного КП изменился.");
        var perSource = inputs.ToLookup(x => x.SourceId);
        var currentRows = current.Rows.ToDictionary(r => r.Id);
        var currentPaths = new Dictionary<(long Stage, long Source), string>();
        var originalPaths = new Dictionary<(long Stage, long Source), string>();
        for (var i = 0; i < original.Rows.Count; i++)
            if (Evidence(current, current.Rows[i], perSource[ids[i]], currentPaths) !=
                Evidence(original, original.Rows[i], perSource[ids[i]], originalPaths))
                throw new SqlWriteDependencyException("Распределение выбранной позиции или комплектующие изменились.");
        // Signed groups use the canonical sum of stage contributions. Keep
        // the existing allocation policy (no parent-money DML here), but do
        // not confirm a stale stored parent when a calculated stage changes it.
        var beforeParts=current.IndependentMoney is {} independent
            ? SqlStageTargetCommand.ReadCanonicalParentMoneyParts(conn,tx,g.FullId,independent,default):null;
        // Transaction-local proof for a whole-stage removal only. Unrelated
        // position edits made before this transaction are not compared to
        // the display baseline; they must merely survive our own DML.
        var clearBefore = preserveClearMembership ? ReadClearMembership(conn, tx, original.TargetStages[0]) : null;
        var restoredPhysicalIds = clearBefore is null ? null : new List<long>();
        var createdPhysicalIds = new Dictionary<(long Stage, long Source), long>();
        var createdSections = new Dictionary<(long Stage, long Source), long>();
        // The journal is provisional until the exact native receipt and graph
        // are proved. Record after all business DML but before *all* terminal
        // proofs, including rest, money, whole clear and inverse.
        var recorded = false;
        Func<bool>? recordReceipt = recordBeforeTerminalProof ? () =>
        {
            if (recorded) throw new InvalidOperationException("Allocation receipt already recorded.");
            SqlWriteReceiptStore.Record(conn, tx, intent, new SqlWriteReceipt(intent,
                intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
            recorded = true;
            return true;
        } : null;
        var retiredSections=pruneSections.Select(s=>s.Section.Id).ToArray();
        if(stageTransfer && removedPhysicalIds.Length+retiredSections.Length!=0)
            SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,g.FullId,removedPhysicalIds,retiredSections,
                allowOwnedAreaOrigins:false,requireSchema:true,default);
        var moneyPlans = SqlServerStages.ApplyScopedAllocations(conn, tx, g.FullId,
            inputs.Select(x => new Edit(currentRows[x.SourceId], x)).ToArray(), pruneSections,
            onCreated: (stage, source, physical) =>
            {
                if (!createdPhysicalIds.TryAdd((stage, source), physical))
                    throw new SqlWriteDependencyException("Неоднозначный ID восстановленной строки этапа.");
            },
            afterFinalWrite: recordReceipt,
            onCreatedSection: (stage, source, physical) =>
            {
                if (!createdSections.TryAdd((stage, source), physical))
                    throw new SqlWriteDependencyException("Неоднозначный ID созданного раздела этапа.");
            },batchTransferRemovals:stageTransfer);
        if (recordBeforeTerminalProof && !recorded)
            throw new InvalidOperationException("Allocation receipt was not recorded before terminal proof.");
        var afterMoney = new List<SqlStageTargetCommand.StageMoney>();
        var after = Read(conn, tx, g.FullId, original.TargetStages, original.WholeDocument ? null : ids,
            allocationMoney: afterMoney);
        var touchedStages=inputs.Select(x=>x.StageId).ToHashSet();
        SqlServerStages.RequireAllocationMoney(g.FullId,touchedStages,beforeMoney,afterMoney,moneyPlans);
        if (GroupEvidence(after) != GroupEvidence(current) || !after.Rows.Select(r => r.Id).SequenceEqual(ids) ||
            !after.TagsFor(inputs).SequenceEqual(current.TagsFor(inputs)))
            throw new InvalidDataException("Принадлежность этапа изменилась при записи.");
        if(beforeParts is not null)
        {
            var finance=after.IndependentMoney??throw new InvalidDataException("Изменился денежный режим группы этапов.");
            var afterParts=SqlStageTargetCommand.ReadCanonicalParentMoneyParts(conn,tx,g.FullId,finance,default);
            foreach(var rest in finance.Stages.Where(s=>s.Rest))touchedStages.Add(rest.Id);
            SqlStageTargetCommand.RequireProjectedParentParts(afterParts.Where(p=>!touchedStages.Contains(p.Id)),
                beforeParts.Where(p=>!touchedStages.Contains(p.Id)));
        }
        var applied = new List<SqlWriteAppliedChange>();
        var prunedKeys = pruneSections.Select(s => (s.StageId, s.SourceSystem)).ToHashSet();
        for (var i = 0; i < ids.Length; i++)
        {
            var before = current.Rows[i]; var saved = after.Rows[i];
            var requested = perSource[ids[i]].ToArray();
            var touched = requested.Select(x => x.StageId).ToHashSet();
            if (!before.Source.SequenceEqual(saved.Source) ||
                !before.Allocations.Where(q => !touched.Contains(q.Stage)).SequenceEqual(saved.Allocations.Where(q => !touched.Contains(q.Stage))) ||
                original.TargetStages.Where(stage => !touched.Contains(stage))
                    .Any(stage => !before.Destination(stage).SequenceEqual(saved.Destination(stage))))
                throw new InvalidDataException("Изменены чужие распределения.");
            foreach (var input in requested)
            {
                var destination = saved.Destination(input.StageId);
                var pruned = prunedKeys.Contains((input.StageId, before.Source[0].SystemId));
                if (!PreservesSectionEdges(InPlaceSectionEvidence(current, before, input),
                    InPlaceSectionEvidence(after, saved, input), Removes(input), input.Inline || pruned))
                    throw new InvalidDataException("Не подтверждён исходный или целевой раздел распределения.");
                if (Removes(input) ? destination.Count != 0 : destination.Count != before.Source.Count)
                    throw new InvalidDataException("Не подтверждён состав распределения.");
                var old = before.Destination(input.StageId).ToDictionary(n => n.SourceId!.Value);
                var actual = destination.ToDictionary(n => n.SourceId!.Value);
                foreach (var node in before.Source)
                {
                    old.TryGetValue(node.Id, out var previous);
                    actual.TryGetValue(node.Id, out var next);
                    if (next is not null && (previous is null
                        ? next.CopyDigest != node.CopyDigest || next.HasSourceRow
                        : next.Id != previous.Id || next.CopyDigest != previous.CopyDigest ||
                          next.SourceRow != previous.SourceRow))
                        throw new InvalidDataException("Не подтверждена точная копия позиции или сохранение её полей.");
                    if (previous is null && next is not null)
                    {
                        RequireCreatedIdentity(createdPhysicalIds, input.StageId, node.Id, next.Id);
                        restoredPhysicalIds?.Add(next.Id);
                    }
                    applied.Add(new(Target(input.StageId, node.Id, "qty"), previous?.Quantity ?? SqlWriteValue.From(null),
                        next?.Quantity ?? SqlWriteValue.From(null)));
                    applied.Add(new(Target(input.StageId, node.Id, "formulas"), previous?.Formulas ?? SqlWriteValue.From(null),
                        next?.Formulas ?? SqlWriteValue.From(null)));
                    if (presenceTargets.Count != 0)
                    {
                        var presence = Target(input.StageId, node.Id, "present");
                        if (presenceTargets.Contains(presence))
                            applied.Add(new(presence, SqlWriteValue.From(previous is not null), SqlWriteValue.From(next is not null)));
                    }
                }
            }
        }
        var removedSections = VerifySectionTransitions(current, after, inputs, pruneSections, createdSections);
        SqlServerStages.VerifyScopedRemovedAllocationRows(conn, tx, removedPhysicalIds);
        SqlServerStages.VerifyScopedRemovedAllocationSections(conn, tx, removedSections);
        if(stageTransfer && removedPhysicalIds.Length+removedSections.Length!=0)
            SqlKpCopyUndoSql.RequireSemanticDeletionEdges(conn,tx,g.FullId,removedPhysicalIds,removedSections,
                allowOwnedAreaOrigins:false,requireSchema:true,default,verifyRetiredPositions:true);
        if (createdPhysicalIds.Count != 0 || createdSections.Count != 0)
            throw new SqlWriteDependencyException("Не подтверждён полный состав созданных строк и разделов этапа.");
        if (clearBefore is not null &&
            !MatchesClearMembership(clearBefore, ReadClearMembership(conn, tx, original.TargetStages[0]),
                removedPhysicalIds, restoredPhysicalIds))
            throw new InvalidDataException("Очистка изменила посторонние строки или разделы этапа.");
        // Validate that every witnessed native Before/After matches the
        // provisional receipt's intent; a mismatch rolls back both writes.
        var receipt = new SqlWriteReceipt(intent, applied);
        // A private post-DML original becomes usable only with the exact
        // confirmed receipt. Never substitute a later database snapshot.
        confirmedReadback = after;
        confirmedRemovedSections = removedSections;
        return receipt;
    }

    private static long[] VerifySectionTransitions(Original before, Original after,
        IReadOnlyList<Input> requested, IReadOnlyList<OwnedSectionRemoval> prune,
        Dictionary<(long Stage, long Source), long> createdSections)
    {
        var rows = before.Rows.ToDictionary(r => r.Id);
        var explicitlyRemoved = prune.Select(s => (s.StageId, s.SourceSystem)).ToHashSet();
        var removed = new List<long>();
        var mayCreate = new HashSet<(long, long)>();
        var mayInlineRemove = new HashSet<(long, long)>();
        var required = new HashSet<(long, long)>();
        var seenPositive = new HashSet<(long, long)>();
        foreach (var input in requested)
        {
            var sourceSystem = rows[input.SourceId].Source[0].SystemId;
            if (!Removes(input) && seenPositive.Add((input.StageId, sourceSystem)))
                foreach (var id in SourcePath(before, sourceSystem))
                {
                    var key = (input.StageId, id);
                    mayCreate.Add(key); required.Add(key);
                }
            if (Removes(input) && input.Inline)
                mayInlineRemove.Add((input.StageId, sourceSystem));
        }
        foreach (var key in before.Sections.Keys.Concat(after.Sections.Keys).Distinct())
        {
            var old = before.SectionFor(key.Contract, key.Source);
            var saved = after.SectionFor(key.Contract, key.Source);
            if (key.Contract == before.Group.FullId)
            {
                if (old != saved) throw new InvalidDataException("Исходный раздел изменился при распределении.");
                continue;
            }
            if (explicitlyRemoved.Contains(key))
            {
                if (old is null || saved is not null)
                    throw new InvalidDataException("Собственный раздел не удалён при отмене.");
                removed.Add(old.Id);
            }
            else if (old is not null && saved is not null)
            {
                if (!SameSectionStructure(old, saved))
                    throw new InvalidDataException("Изменены реквизиты или принадлежность чужого раздела.");
            }
            else if (old is null && saved is not null)
            {
                if (!mayCreate.Contains(key) || !CanonicalCopy(after, key.Contract, key.Source))
                    throw new InvalidDataException("Создан неожиданный раздел этапа.");
                RequireCreatedIdentity(createdSections, key.Contract, key.Source, saved.Id, section: true);
            }
            else if (old is not null)
            {
                if (!mayInlineRemove.Contains(key) || required.Contains(key) ||
                    old.Smr is not null || !CanonicalCopy(before, key.Contract, key.Source))
                    throw new InvalidDataException("Удалён неожиданный раздел этапа.");
                removed.Add(old.Id);
            }
        }
        if (required.Any(key => after.SectionFor(key.Item1, key.Item2) is null))
            throw new InvalidDataException("Не подтверждён полный путь раздела этапа.");
        return removed.OrderBy(id => id).ToArray();
    }

    internal sealed record ReadbackSection(long Contract, long Source, long Id, long? ParentId);

    private static IReadOnlyList<ReadbackSection> DescribeSectionEdges(Original graph, long stage, long sourceSystem,
        bool includeTarget)
    {
        var result = new List<ReadbackSection>();
        foreach (var id in SourcePath(graph, sourceSystem))
        {
            var source = graph.SectionFor(graph.Group.FullId, id)!;
            result.Add(new(graph.Group.FullId, id, source.Id, source.ParentId));
            // For a journal-only creation, no new physical identity is
            // invented. Existing ancestors still remain exact witnesses.
            if (includeTarget && graph.SectionFor(stage, id) is { } target)
                result.Add(new(stage, id, target.Id, target.ParentId));
        }
        return result;
    }

    private static bool MatchesReadbackSectionEdges(Original graph, IReadOnlyList<ReadbackSection> edges) =>
        edges.All(e => graph.SectionFor(e.Contract, e.Source) is { } section &&
            section.Id == e.Id && section.ParentId == e.ParentId);

    private static (Guid Epoch, long FullId, long ObjectId, long? AgreementId) ReadbackOwner(Original graph) =>
        (graph.Group.Epoch, graph.Group.FullId, graph.Group.ObjectId, graph.Group.AgreementId);

    // The full transaction receipt includes native root and component values.
    // Read the same selected graph after publication, not formatted grid text.
    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        var current = Read(conn, tx, original.Group.FullId, original.TargetStages,
            original.WholeDocument ? null : original.Rows.Select(r => r.Id).ToArray(), token);
        if (ReadbackOwner(current) != ReadbackOwner(original))
            throw new SqlWriteDependencyException("Принадлежность этапов изменилась после записи.");
        if(current.IndependentMoney is {} independent)
            SqlStageTargetCommand.RequireCanonicalParentMoney(conn,tx,current.Group.FullId,independent,token);
        var rows = current.Rows.ToDictionary(r => r.Id);
        var before = original.Rows.ToDictionary(r => r.Id);
        var committed = confirmedReadback?.Rows.ToDictionary(r => r.Id);
        SqlServerStages.VerifyScopedRemovedAllocationRows(conn, tx, removedPhysicalIds, token);
        SqlServerStages.VerifyScopedRemovedAllocationSections(conn, tx,
            confirmedRemovedSections ?? pruneSections.Select(s => s.Section.Id).ToArray(), token);
        if (pruneSections.Any(s => current.SectionFor(s.StageId, s.SourceSystem) is not null))
            throw new SqlWriteDependencyException("Связь собственного удалённого раздела уже изменилась.");
        var values = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        var missing = SqlWriteValue.From(null);
        var checkedPaths = new HashSet<(long Stage, long Source, bool Positive)>();
        foreach (var input in inputs)
        {
            if (!rows.TryGetValue(input.SourceId, out var row))
                throw new SqlWriteDependencyException("Исходная позиция больше не существует.");
            var sourceSystem = before[input.SourceId].Source[0].SystemId;
            if (row.Source[0].SystemId != sourceSystem ||
                checkedPaths.Add((input.StageId, sourceSystem, !Removes(input))) &&
                !MatchesReadbackSectionEdges(current, DescribeSectionEdges(confirmedReadback ?? original,
                    input.StageId, sourceSystem, !Removes(input))))
                throw new SqlWriteDependencyException("Принадлежность раздела изменилась после записи.");
            var saved = row.Destination(input.StageId).ToDictionary(n => n.SourceId!.Value);
            var sourceIds = row.Source.Select(n => n.Id).ToHashSet();
            if (!row.Source.Select(n => n.Id).SequenceEqual(before[input.SourceId].Source.Select(n => n.Id)) ||
                saved.Keys.Any(id => !sourceIds.Contains(id)) ||
                !MatchesReceiptIdentity(before[input.SourceId], row, input,
                    committed?.GetValueOrDefault(input.SourceId)))
                throw new SqlWriteDependencyException("Состав или принадлежность комплектующих изменились после записи.");
            foreach (var node in before[input.SourceId].Source)
            {
                saved.TryGetValue(node.Id, out var actual);
                values.Add(Target(input.StageId, node.Id, "qty"), actual?.Quantity ?? missing);
                values.Add(Target(input.StageId, node.Id, "formulas"), actual?.Formulas ?? missing);
                if (presenceTargets.Count != 0)
                {
                    var presence = Target(input.StageId, node.Id, "present");
                    if (presenceTargets.Contains(presence)) values.Add(presence, SqlWriteValue.From(actual is not null));
                }
            }
        }
        return values;
    }

    // Normal ACK has the exact physical post-DML graph. On journal-only
    // reconciliation preserve known pre-existing identities, but do not
    // claim to know the newly created SQL IDs. A removal must stay absent.
    internal static bool MatchesReceiptIdentity(Row before, Row current, Input input, Row? committed)
    {
        if (before.Id != input.SourceId || current.Id != input.SourceId ||
            committed is not null && committed.Id != input.SourceId) return false;
        var saved = current.Destination(input.StageId);
        if (Removes(input)) return saved.Count == 0;
        var expected = (committed ?? before).Destination(input.StageId);
        if (committed is not null && saved.Count != expected.Count) return false;
        var bySource = saved.ToDictionary(n => n.SourceId!.Value);
        return expected.All(n => n.SourceId is long id &&
            bySource.TryGetValue(id, out var actual) && n.Id == actual.Id &&
            n.ParentId == actual.ParentId && n.SystemId == actual.SystemId &&
            n.SourceSystem == actual.SourceSystem);
    }

    internal sealed record ReadbackCell(long StageId, long SourceId, long SourceSystem, IReadOnlyList<long> NativeSourceIds,
        IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> Expected,
        IReadOnlyDictionary<long, long> DestinationIds,
        IReadOnlyList<long> RemovedPhysicalIds,
        IReadOnlyList<long> RemovedPhysicalSectionIds,
        IReadOnlyList<ReadbackSection> SectionEdges,
        (Guid Epoch, long FullId, long ObjectId, long? AgreementId) Owner,
        bool HasCompleteDestinationIdentity, bool Removed)
    {
        internal bool Matches(Original current, bool requireNativeIdentity = false)
        {
            if (ReadbackOwner(current) != Owner || !current.TargetStages.Contains(StageId)) return false;
            var row = current.Rows.SingleOrDefault(r => r.Id == SourceId);
            if (row is null || row.Source.Count == 0 || row.Source[0].SystemId != SourceSystem ||
                !row.Source.Select(n => n.Id).SequenceEqual(NativeSourceIds) ||
                !MatchesReadbackSectionEdges(current, SectionEdges)) return false;
            var saved = row.Destination(StageId).ToDictionary(n => n.SourceId!.Value);
            if (saved.Keys.Any(id => !NativeSourceIds.Contains(id)) ||
                (Removed && saved.Count != 0) ||
                (requireNativeIdentity && !HasCompleteDestinationIdentity) ||
                (HasCompleteDestinationIdentity && DestinationIds.Count != saved.Count) ||
                DestinationIds.Any(p => !saved.TryGetValue(p.Key, out var node) || node.Id != p.Value)) return false;
            var missing = SqlWriteValue.From(null);
            var hasPresence = Expected.Count > 2 * NativeSourceIds.Count;
            foreach (var id in NativeSourceIds)
            {
                saved.TryGetValue(id, out var actual);
                if (!Expected[Target(StageId, id, "qty")].Equals(actual?.Quantity ?? missing) ||
                    !Expected[Target(StageId, id, "formulas")].Equals(actual?.Formulas ?? missing) ||
                    (hasPresence && Expected.TryGetValue(Target(StageId, id, "present"), out var present) &&
                        !present.MatchesNative(actual is not null))) return false;
            }
            return true;
        }
    }

    internal ReadbackCell DescribeSingleCellReadback(SqlWriteReceipt receipt)
    {
        if (inputs.Length != 1 || receipt.OperationId != Intent.OperationId ||
            receipt.ClientSessionId != Intent.ClientSessionId || receipt.RequestFingerprint != Intent.RequestFingerprint ||
            receipt.Changes.Count != Intent.Changes.Count)
            throw new InvalidOperationException("Требуется точная квитанция одной ячейки этапа.");
        var input = inputs[0];
        // Normal COMMIT also retains the native post-DML identities. A
        // journal-only receipt without that image can confirm the logical
        // values, but cannot authorize a repeated edit against a new row ID.
        // Even journal-only recovery knows the IDs that existed before an
        // in-place edit. Retain them; do not adopt a peer's replacement row.
        var removed = Removes(input);
        var destinationIds = removed ? new Dictionary<long, long>() :
            (confirmedReadback ?? original).Rows.Single(r => r.Id == input.SourceId)
                .Destination(input.StageId).ToDictionary(n => n.SourceId!.Value, n => n.Id);
        var source = original.Rows.Single(r => r.Id == input.SourceId).Source;
        return new(input.StageId, input.SourceId, source[0].SystemId,
            source.Select(n => n.Id).ToArray(),
            receipt.Changes.ToDictionary(c => c.Target, c => c.After), destinationIds,
            removedPhysicalIds, confirmedRemovedSections ?? pruneSections.Select(s => s.Section.Id).ToArray(),
            DescribeSectionEdges(confirmedReadback ?? original, input.StageId, source[0].SystemId, !removed),
            ReadbackOwner(original), confirmedReadback is not null, removed);
    }

    internal static bool VerifyReadbackCells(SqlConnection conn, SqlTransaction tx, long fullId,
        IReadOnlyList<ReadbackCell> cells, CancellationToken token)
    {
        // Each group reads only the exact stage set touched by those roots.
        // Repeated cells have already been replaced with their own latest
        // receipt by the caller; all unrelated receipts remain in the proof.
        if (cells.Count > SqlWriteQueueMode.MaxPendingCommands) return false;
        foreach (var group in cells.GroupBy(c => c.SourceId)
            .Select(g => g.OrderBy(c => c.StageId).ToArray())
            .GroupBy(g => string.Join(",", g.Select(c => c.StageId))))
        {
            var stages = group.First().Select(c => c.StageId).ToArray();
            var roots = new List<long>();
            var batch = new List<ReadbackCell>();
            long budget = 0;
            bool VerifyBatch()
            {
                token.ThrowIfCancellationRequested();
                var current = Read(conn, tx, fullId, stages, roots.OrderBy(id => id).ToArray(), token);
                SqlServerStages.VerifyScopedRemovedAllocationRows(conn, tx,
                    batch.SelectMany(cell => cell.RemovedPhysicalIds).Distinct().ToArray(), token);
                SqlServerStages.VerifyScopedRemovedAllocationSections(conn, tx,
                    batch.SelectMany(cell => cell.RemovedPhysicalSectionIds).Distinct().ToArray(), token);
                return batch.All(cell => cell.Matches(current));
            }
            foreach (var row in group)
            {
                // Source + selected destination graph upper bound, plus all
                // normal stage allocations (the group is bounded at 200).
                // Typical 128-root input remains one read; unusually large
                // graphs retain the smaller 40000-node readback chunk budget
                // (read-only verification, not a split write).
                var size = (long)row[0].NativeSourceIds.Count * (stages.Length + 1) + 200;
                if (roots.Count > 0 && budget + size > 40000)
                {
                    if (!VerifyBatch()) return false;
                    roots.Clear(); batch.Clear(); budget = 0;
                }
                roots.Add(row[0].SourceId);
                batch.AddRange(row);
                budget += size;
            }
            if (roots.Count > 0 && !VerifyBatch()) return false;
        }
        return true;
    }

    internal SqlStageAllocationCommand CreateInverse(Guid owner, SqlWriteExecutionResult result, Guid operation)
    {
        var inverse = SqlWriteUndoStep.FromConfirmed(owner, Intent, result).CreateInverse(operation, FixtureKind);
        var after = confirmedReadback ?? throw new InvalidOperationException("Нет собственного подтверждённого снимка распределения.");
        var beforeRows = original.Rows.ToDictionary(r => r.Id);
        var afterRows = after.Rows.ToDictionary(r => r.Id);
        var request = new List<Input>();
        var prune = PlanOwnedSectionUndo(original, after, inputs);
        foreach (var input in inputs)
        {
            var before = beforeRows[input.SourceId].Destination(input.StageId);
            var saved = afterRows[input.SourceId].Destination(input.StageId);
            if (before.Count == 0 && saved.Count == 0) continue;
            if (before.Count == 0 || saved.Count == 0)
            {
                // Recreate only ordinary copies; created sections are
                // reversed separately from their exact post-image above.
                // Physical IDs are never resurrected.
                var row = beforeRows[input.SourceId];
                var graph = before.Count == 0 ? saved : before;
                var source = row.Source.ToDictionary(n => n.Id);
                if (graph.Count != source.Count || graph.Any(n => n.HasSourceRow || n.SourceId is not long id ||
                    !source.TryGetValue(id, out var origin) || n.CopyDigest != origin.CopyDigest))
                    throw new InvalidOperationException("Структурная отмена не может восстановить изменённые реквизиты.");
                if (before.Count == 0)
                {
                    // Undo creation; the explicit owned prune plan handles
                    // only sections that did not exist before this command.
                    request.Add(new(input.StageId, input.SourceId, 0m, Inline: false));
                    continue;
                }
            }
            else if (!before.Select(n => n.Id).SequenceEqual(saved.Select(n => n.Id)))
                throw new InvalidOperationException("Изменение состава комплектующих нельзя отменять как ячейку.");
            // An ordinary inline inverse restores the confirmed native image
            // just like a batch inverse, including an already-proved canonical
            // removal above. Never reconstruct SQL values from display text.
            if (original.Group.AgreementId is null)
            {
                var native = before.ToDictionary(n => n.SourceId!.Value, n => new NativeCell(n.Quantity, n.Formulas));
                request.Add(new(input.StageId, input.SourceId, before[0].DisplayQuantity, Inline: false)
                {
                    NativeHistory = new System.Collections.ObjectModel.ReadOnlyDictionary<long, NativeCell>(native)
                });
            }
            else
            {
                var formula = EstimateCellFormula.Read(before[0].RawFormulas ?? "", "qty");
                request.Add(new(input.StageId, input.SourceId, before[0].DisplayQuantity,
                    formula, Inline: before[0].DisplayQuantity > 0.000001m || formula.Length != 0));
            }
        }
        var touchedRows = request.Select(x => x.SourceId).ToHashSet();
        var command = new SqlStageAllocationCommand(FixtureNonce,
            after with { Rows = after.Rows.Where(r => touchedRows.Contains(r.Id)).ToArray(), WholeDocument = false },
            request, operation, owner, prune, preserveClearMembership: preserveClearMembership, confirmedHistory: true,
            stageTransfer:stageTransfer);
        if (!command.Intent.Changes.SequenceEqual(inverse.Changes))
            throw new InvalidOperationException("Точное обратное распределение не подтверждено.");
        return command;
    }
}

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
    internal const string FixtureKind = "fixture32_stage_allocation";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal sealed record Node(long Id, long? ParentId, long? SourceId, long SystemId, long? SourceSystem,
        SqlWriteValue Quantity, SqlWriteValue Formulas, string CopyDigest, bool HasSourceRow)
    {
        internal decimal DisplayQuantity => Quantity.Value is double q ? Money.FromDouble(q) : 0m;
        internal string? RawFormulas => Formulas.Value as string;
    }
    internal sealed record Allocation(long Stage, long Id, SqlWriteValue Quantity);
    internal sealed record Row(long Id, IReadOnlyList<Node> Source, IReadOnlyList<Node> Destination,
        IReadOnlyList<Allocation> Allocations);
    internal sealed record Original(SqlStageRenameCommand.Original Identity,
        SqlStageCreationCommand.Original Group, IReadOnlyList<Row> Rows);
    internal sealed record Input(long SourceId, decimal Quantity, string? Formula = null, bool Inline = true);
    internal sealed record Edit(Row Current, decimal Quantity, string? Formula, bool Inline);
    private readonly Original original;
    private readonly Input[] inputs;
    private readonly SqlWriteScopePlan scope;
    private Original? confirmedReadback;

    private SqlStageAllocationCommand(string nonce, Original original, IEnumerable<Input> requested,
        Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new ArgumentException("Exact owned fixture nonce required.", nameof(nonce));
        FixtureNonce = nonce;
        this.original = original;
        var h = original.Identity;
        inputs = requested.OrderBy(x => x.SourceId).ToArray();
        if (!inputs.Select(x => x.SourceId).SequenceEqual(original.Rows.Select(x => x.Id)))
            throw new ArgumentException("Exact selected allocation originals required.");
        var changes = new List<SqlWriteChange>();
        var dependencies = new List<SqlWriteExpectation>();
        for (var i = 0; i < inputs.Length; i++)
        {
            var input = inputs[i];
            var row = original.Rows[i];
            var prepared = StageAllocationCommandPolicy.PrepareQuantity(h.StageId, input.SourceId,
                input.Quantity, input.Formula);
            if (prepared.Error is { } problem) throw new ArgumentException(problem);
            // Bulk planners already supply six-decimal quantities. Preserve
            // the old inline epsilon versus exact-zero bulk distinction.
            input = inputs[i] = input with { Quantity = prepared.Quantity };
            if (!input.Inline && !string.IsNullOrEmpty(input.Formula))
                throw new ArgumentException("Bulk allocation cannot assign a quantity formula.");
            var remove = Removes(input);
            var oldBySource = row.Destination.ToDictionary(n => n.SourceId!.Value);
            foreach (var node in row.Source)
            {
                oldBySource.TryGetValue(node.Id, out var old);
                var root = node.Id == row.Id;
                var qty = root ? (double)input.Quantity : StageAllocationCommandPolicy.ScaleChild(
                    node.Quantity.Value is double q ? q : 0d, row.Source[0].DisplayQuantity, input.Quantity);
                if (!root && old is null)
                    qty = (double)Convert.ToDecimal(qty, CultureInfo.InvariantCulture);
                var wantedQty = SqlWriteValue.From(remove ? null : (object)qty);
                var wantedFormula = SqlWriteValue.From(remove ? null : SqlServerStages.StageQtyFormulas(
                    old is null ? node.RawFormulas : old.RawFormulas, root ? input.Formula : null));
                changes.Add(new(Target(h.StageId, node.Id, "qty"), old?.Quantity ?? SqlWriteValue.From(null), wantedQty));
                changes.Add(new(Target(h.StageId, node.Id, "formulas"), old?.Formulas ?? SqlWriteValue.From(null), wantedFormula));
            }
            dependencies.Add(new(Target(h.StageId, row.Id, "allocation_original"),
                SqlWriteValue.From(Evidence(row, remove))));
        }
        dependencies.Add(new(new(SqlWriteEntity.Contract, h.FullId, "stage_group"),
            SqlWriteValue.From(GroupEvidence(original))));
        Intent = new(operation, session, FixtureKind, changes, dependencies, protocolEpoch: h.Epoch);
        // All edits of one group share the derived money/rest fence. Other
        // full KPs never take it; unrelated selected rows can still confirm
        // sequentially because originals compare only their own allocation.
        var requests = SqlStageRenameCommand.IdentityScopes(h).ToList();
        foreach (var id in original.Group.Members.Select(m => m.Id).Append(h.FullId))
            requests.Add(new(new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive));
        requests.Add(new(new(SqlWriteEntity.Contract, h.FullId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive));
        scope = new(requests);
    }

    private static bool Removes(Input x) => x.Quantity <= (x.Inline ? 0.000001m : 0m);
    private static SqlWriteTarget Target(long stage, long source, string field) =>
        new(SqlWriteEntity.Position, source, "stage_" + stage.ToString(CultureInfo.InvariantCulture) + "_" + field);

    private static string Evidence(Row row, bool removal) => SqlActSignatureCommand.Digest(new
    {
        row.Source,
        Destination = removal ? row.Destination : row.Destination.Select(n => n with { CopyDigest = "" }).ToArray(),
        row.Allocations
    });

    private static string GroupEvidence(Original x) => SqlActSignatureCommand.Digest(new
    {
        x.Identity, x.Group.HeaderDigest,
        Members = x.Group.Members.Select(m => new { m.Id, m.Number, m.Rest })
    });

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce, long fullId, long stageId,
        IEnumerable<long> sourceIds, CancellationToken token = default)
    {
        var ids = sourceIds.Take(StageBatchPlanner.MaxPositions + 1).OrderBy(id => id).ToArray();
        if (ids.Length is < 1 or > StageBatchPlanner.MaxPositions || ids[0] <= 0 ||
            ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Недопустимый состав выделенных позиций.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            _ = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct);
            return Read(conn, tx, fullId, stageId, ids, ct);
        }, token);
    }

    internal static SqlStageAllocationCommand CreateOwnedSchema32(string nonce, Original original,
        IEnumerable<Input> inputs, Guid operation, Guid session) => new(nonce, original, inputs, operation, session);

    private static Original Read(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        IReadOnlyList<long> ids, CancellationToken token = default)
    {
        var identity = SqlStageRenameCommand.Read(conn, tx, fullId, stageId, token);
        var group = SqlStageCreationCommand.Read(conn, tx, fullId, false, token, validateCreation: false);
        var allowed = group.Members.Where(m => !m.Rest).Select(m => m.Id).ToHashSet();
        if (!allowed.Contains(stageId) || identity.Epoch != group.Epoch)
            throw new SqlWriteDependencyException("Этап изменил принадлежность.");
        var result = new List<Row>(ids.Count);
        var totalNodes = 0;
        foreach (var batch in ids.Chunk(200))
        {
            var source = batch.ToDictionary(id => id, _ => new List<Node>());
            var destination = batch.ToDictionary(id => id, _ => new List<Node>());
            var allocations = batch.ToDictionary(id => id, _ => new List<Allocation>());
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
            cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = stageId;
            var names = batch.Select((id, i) =>
            {
                var name = "@p" + i.ToString(CultureInfo.InvariantCulture);
                cmd.Parameters.Add(name, SqlDbType.BigInt).Value = id;
                return "(" + name + ")";
            });
            cmd.CommandText = "SET NOCOUNT ON; DECLARE @selected TABLE(id bigint PRIMARY KEY); INSERT @selected VALUES " +
                string.Join(",", names) + ";" + """
                WITH roots AS (
                    SELECT p.id,p.id AS src,sy.contract_id
                    FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN @selected q ON q.id=p.id
                    WHERE sy.contract_id=@full AND p.parent_id IS NULL AND p.out_of_kp=0
                    UNION ALL
                    SELECT p.id,p.stage_src,sy.contract_id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    JOIN @selected q ON q.id=p.stage_src WHERE sy.contract_id=@stage AND p.parent_id IS NULL AND p.out_of_kp=0
                ), nodes AS (
                    SELECT r.src,r.contract_id,r.id AS node FROM roots r
                    UNION ALL
                    SELECT r.src,r.contract_id,p.id FROM roots r JOIN dbo.positions p ON p.parent_id=r.id
                    WHERE r.contract_id=@stage OR p.out_of_kp=0
                )
                SELECT n.src,n.contract_id,p.id,p.parent_id,p.stage_src,p.system_id,sy.stage_sys_src,
                    p.qty,p.formulas,CASE WHEN sy.contract_id=n.contract_id AND p.out_of_kp=0
                      AND (p.parent_id IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.positions c WHERE c.parent_id=p.id))
                      THEN 1 ELSE 0 END,p.source_row,
                    p.catalog_item_id,p.num,p.basis,p.name,p.unit,p.price,p.purchase_price,p.note,p.extra_json,
                    p.[order],p.area_manual,p.work_price,p.cost_note,p.cost_color,p.work_sell,p.work_cost
                FROM nodes n JOIN dbo.positions p ON p.id=n.node JOIN dbo.systems sy ON sy.id=p.system_id
                ORDER BY n.src,n.contract_id,CASE WHEN p.parent_id IS NULL THEN 0 ELSE 1 END,p.id;
                SELECT p.stage_src,sy.contract_id,p.id,p.qty
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id
                JOIN @selected q ON q.id=p.stage_src
                WHERE c.stage_of=@full AND c.stage_rest=0 AND p.parent_id IS NULL AND p.out_of_kp=0
                ORDER BY p.stage_src,sy.contract_id,p.id;
                """;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var r = SqlReadCancellation.ExecuteReader(cmd, token);
            long? Id(int i) => r.IsDBNull(i) ? null : SqlInteger.ReadInt64(r, i);
            SqlWriteValue Number(int i) => SqlWriteValue.From(r.IsDBNull(i) ? null : (object)r.GetDouble(i));
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++totalNodes > 40000 || r.GetInt32(9) != 1)
                    throw new SqlWriteDependencyException("Неоднозначный или слишком большой состав комплектующих.");
                var src = SqlInteger.ReadInt64(r, 0);
                var contract = SqlInteger.ReadInt64(r, 1);
                var copy = new object?[r.FieldCount - 11];
                for (var i = 11; i < r.FieldCount; i++) copy[i - 11] = r.IsDBNull(i) ? null : r.GetValue(i);
                (contract == fullId ? source : destination)[src].Add(new(
                    SqlInteger.ReadInt64(r, 2), Id(3), Id(4), SqlInteger.ReadInt64(r, 5), Id(6),
                    Number(7), SqlWriteValue.From(r.IsDBNull(8) ? null : r.GetString(8)),
                    SqlActSignatureCommand.Digest(copy), !r.IsDBNull(10)));
            }
            if (!r.NextResult()) throw new InvalidDataException("Нет состава распределения.");
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++totalNodes > 40000 || !allowed.Contains(SqlInteger.ReadInt64(r, 1)))
                    throw new SqlWriteDependencyException("Позиция вне проверенного состава этапов.");
                allocations[SqlInteger.ReadInt64(r, 0)].Add(new(SqlInteger.ReadInt64(r, 1),
                    SqlInteger.ReadInt64(r, 2), Number(3)));
            }
            if (r.NextResult()) throw new InvalidDataException("Unexpected allocation result.");
            foreach (var id in batch)
            {
                var a = source[id]; var d = destination[id]; var quantities = allocations[id];
                if (a.Count == 0 || a[0].Id != id || a[0].ParentId is not null ||
                    a.Any(n => n.SourceId is not null || n.SystemId != a[0].SystemId) ||
                    a.Skip(1).Any(n => n.ParentId != id) ||
                    quantities.Select(q => q.Stage).Distinct().Count() != quantities.Count ||
                    d.Count != 0 && (d[0].ParentId is not null || d[0].SourceId != id ||
                        d.Any(n => n.SourceId is null || n.SystemId != d[0].SystemId ||
                            n.SourceSystem != a[0].SystemId) ||
                        d.Select(n => n.SourceId).Distinct().Count() != d.Count ||
                        d.Skip(1).Any(n => n.ParentId != d[0].Id ||
                            !a.Skip(1).Any(s => s.Id == n.SourceId))))
                    throw new SqlWriteDependencyException("Неоднозначная связь строки или комплектующего этапа.");
                var target = quantities.SingleOrDefault(q => q.Stage == stageId);
                if ((d.Count == 0) != (target is null) ||
                    target is not null && (target.Id != d[0].Id || !target.Quantity.Equals(d[0].Quantity)))
                    throw new SqlWriteDependencyException("Исходное количество этапа не согласовано.");
                result.Add(new(id, a.AsReadOnly(), d.AsReadOnly(), quantities.AsReadOnly()));
            }
        }
        return new(identity, group, result.AsReadOnly());
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact allocation intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var h = original.Identity;
        var ids = inputs.Select(x => x.SourceId).ToArray();
        var current = Read(conn, tx, h.FullId, h.StageId, ids);
        if (GroupEvidence(current) != GroupEvidence(original))
            throw new SqlWriteDependencyException("Состав этапов изменился.");
        for (var i = 0; i < inputs.Length; i++)
            if (Evidence(current.Rows[i], Removes(inputs[i])) != Evidence(original.Rows[i], Removes(inputs[i])))
                throw new SqlWriteDependencyException("Распределение выбранной позиции или комплектующие изменились.");
        SqlServerStages.ApplyScopedAllocations(conn, tx, h.FullId, h.StageId,
            inputs.Select((x, i) => new Edit(current.Rows[i], x.Quantity, x.Formula, x.Inline)).ToArray());
        var after = Read(conn, tx, h.FullId, h.StageId, ids);
        if (GroupEvidence(after) != GroupEvidence(current))
            throw new InvalidDataException("Принадлежность этапа изменилась при записи.");
        var applied = new List<SqlWriteAppliedChange>();
        for (var i = 0; i < inputs.Length; i++)
        {
            var before = current.Rows[i]; var saved = after.Rows[i];
            if (!before.Source.SequenceEqual(saved.Source) ||
                !before.Allocations.Where(q => q.Stage != h.StageId).SequenceEqual(saved.Allocations.Where(q => q.Stage != h.StageId)))
                throw new InvalidDataException("Изменены чужие распределения.");
            if (Removes(inputs[i]) ? saved.Destination.Count != 0 : saved.Destination.Count != before.Source.Count)
                throw new InvalidDataException("Не подтверждён состав распределения.");
            var old = before.Destination.ToDictionary(n => n.SourceId!.Value);
            var actual = saved.Destination.ToDictionary(n => n.SourceId!.Value);
            foreach (var node in before.Source)
            {
                old.TryGetValue(node.Id, out var previous);
                actual.TryGetValue(node.Id, out var next);
                if (next is not null && (previous is null
                    ? next.CopyDigest != node.CopyDigest || next.HasSourceRow
                    : next.Id != previous.Id || next.CopyDigest != previous.CopyDigest ||
                      next.HasSourceRow != previous.HasSourceRow))
                    throw new InvalidDataException("Не подтверждена точная копия позиции или сохранение её полей.");
                applied.Add(new(Target(h.StageId, node.Id, "qty"), previous?.Quantity ?? SqlWriteValue.From(null),
                    next?.Quantity ?? SqlWriteValue.From(null)));
                applied.Add(new(Target(h.StageId, node.Id, "formulas"), previous?.Formulas ?? SqlWriteValue.From(null),
                    next?.Formulas ?? SqlWriteValue.From(null)));
            }
        }
        var receipt = new SqlWriteReceipt(intent, applied);
        // A private post-DML original becomes usable only with the exact
        // confirmed receipt. Never substitute a later database snapshot.
        confirmedReadback = after;
        return receipt;
    }

    internal SqlStageAllocationCommand CreateInverse(Guid owner, SqlWriteExecutionResult result, Guid operation)
    {
        var inverse = SqlWriteUndoStep.FromConfirmed(owner, Intent, result).CreateInverse(operation, FixtureKind);
        var after = confirmedReadback ?? throw new InvalidOperationException("Нет собственного подтверждённого снимка распределения.");
        if (original.Rows.Where((r, i) => r.Destination.Count == 0 ||
            !r.Destination.Select(n => n.Id).SequenceEqual(after.Rows[i].Destination.Select(n => n.Id))).Any())
            throw new InvalidOperationException("Структурное распределение нельзя отменять как ячейку.");
        var request = original.Rows.Select(r => new Input(r.Id, r.Destination[0].DisplayQuantity,
            EstimateCellFormula.Read(r.Destination[0].RawFormulas ?? "", "qty")));
        var command = new SqlStageAllocationCommand(FixtureNonce, after, request, operation, owner);
        if (!command.Intent.Changes.SequenceEqual(inverse.Changes))
            throw new InvalidOperationException("Точное обратное распределение не подтверждено.");
        return command;
    }
}

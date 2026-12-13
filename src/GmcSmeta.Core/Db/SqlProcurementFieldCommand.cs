using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One field of an existing procurement row, or an explicitly atomic
/// group of up to32 rows. Order edits own the derived stage transition as well.
/// Same executor, FIFO, journal, exact receipt and local history as numeric edits.</summary>
public sealed class SqlProcurementFieldCommand : ISqlWriteAdapter
{
    public const int MaxPositions = SqlNoteWriteBatchAdapter.MaxPositions;
    public SqlWriteIntent Intent { get; }
    public string Kind => Intent.Kind;
    public SqlProcurementField Field { get; }
    private readonly SqlProcurementFieldOriginal[] originals;
    private readonly SqlWriteScopePlan scope;

    private SqlProcurementFieldCommand(SqlProcurementFieldOriginal[] originals, SqlWriteIntent intent)
    {
        this.originals = originals; Intent = intent; Field = originals[0].Field;
        scope = new(originals.SelectMany(o => SqlPlainPositionRead.IdentityScopes(o.Identity))
            .Concat(originals.Select(o => new SqlWriteScopeRequest(
                new(SqlWriteEntity.Procurement, o.ProcurementId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared)))
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    public static SqlProcurementFieldCommand Create(SqlProcurementFieldOriginal original,
        Guid operationId, Guid clientSessionId, string input, DateTime inputDay)
    {
        ArgumentNullException.ThrowIfNull(original);
        return CreateCore([original], operationId, clientSessionId,
            new Dictionary<long, string> { [original.PositionId] = input }, inputDay, null);
    }

    public static SqlProcurementFieldCommand CreateGroup(IEnumerable<SqlProcurementFieldOriginal> originals,
        Guid operationId, Guid clientSessionId, IReadOnlyDictionary<long, string> inputs, DateTime inputDay, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(originals);
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Explicit group identity required.", nameof(atomicGroupId));
        return CreateCore(originals.Take(MaxPositions + 1).ToArray(), operationId, clientSessionId, inputs, inputDay, atomicGroupId);
    }

    private static SqlProcurementFieldCommand CreateCore(SqlProcurementFieldOriginal[] rows,
        Guid operationId, Guid clientSessionId, IReadOnlyDictionary<long, string> inputs, DateTime day, Guid? group)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (rows.Length is < 1 or > MaxPositions || rows.Any(o => o is null) ||
            rows.Select(o => o.PositionId).Distinct().Count() != rows.Length ||
            rows.Select(o => o.ProcurementId).Distinct().Count() != rows.Length ||
            rows.Select(o => o.ProtocolEpoch).Distinct().Count() != 1 ||
            rows.Select(o => o.ContractId).Distinct().Count() != 1 ||
            rows.Select(o => o.Field).Distinct().Count() != 1 ||
            inputs.Count != rows.Length || rows.Any(o => !inputs.ContainsKey(o.PositionId)))
            throw new ArgumentException("Exact bounded group of existing procurement originals required.");
        Array.Sort(rows, (a, b) => a.ProcurementId.CompareTo(b.ProcurementId));
        var field = rows[0].Field;
        var hasStage = SqlProcurementFieldPolicy.HasStage(field);
        var stride = hasStage ? 2 : 1;
        var changes = new SqlWriteChange[rows.Length * stride];
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var desired = SqlProcurementFieldPolicy.Prepare(field, inputs[row.PositionId], day);
            changes[i * stride] = new(row.Target(SqlProcurementFieldPolicy.Column(field)), row.Value, desired);
            if (hasStage)
                changes[i * stride + 1] = new(row.Target("stage"), row.Stage!,
                    SqlProcurementFieldPolicy.DesiredStage(row.Stage!, desired));
        }
        var intent = new SqlWriteIntent(operationId, clientSessionId, SqlProcurementFieldPolicy.Kind(field), changes,
            rows.SelectMany(o => o.Dependencies()), group, rows[0].ProtocolEpoch);
        return new(rows, intent);
    }

    internal static (SqlWriteChange Value, SqlWriteChange? Stage) Changes(SqlWriteIntent intent,
        SqlProcurementFieldOriginal original, int index)
    {
        var hasStage = SqlProcurementFieldPolicy.HasStage(original.Field);
        var value = intent.Changes[index * (hasStage ? 2 : 1)];
        var stage = hasStage ? intent.Changes[index * 2 + 1] : null;
        if (value.Target != original.Target(SqlProcurementFieldPolicy.Column(original.Field)) ||
            stage is not null && stage.Target != original.Target("stage"))
            throw new InvalidOperationException("Procurement target order mismatch.");
        return (value, stage);
    }

    public SqlProcurementFieldCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
    {
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result);
        var advanced = new SqlProcurementFieldOriginal[originals.Length];
        var hasStage = SqlProcurementFieldPolicy.HasStage(Field);
        for (var i = 0; i < advanced.Length; i++)
        {
            var (value, stage) = Changes(Intent, originals[i], i);
            var actual = result.Receipt!.Changes[i * (hasStage ? 2 : 1)];
            var actualStage = hasStage ? result.Receipt.Changes[i * 2 + 1] : null;
            if (actual.Target != value.Target || !actual.Before.Equals(value.Expected) || !actual.After.Equals(value.Desired) ||
                stage is not null && (actualStage!.Target != stage.Target ||
                    !actualStage.Before.Equals(stage.Expected) || !actualStage.After.Equals(stage.Desired)))
                throw new InvalidOperationException("Procurement receipt original mismatch.");
            advanced[i] = originals[i].WithConfirmed(actual.After, actualStage?.After);
        }
        return new(advanced, step.CreateInverse(operationId, SqlProcurementFieldPolicy.Kind(Field, history: true)));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (!ReferenceEquals(Intent, intent) && intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact prepared procurement intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current = SqlProcurementFieldOriginal.ReadCurrent(connection, transaction,
            originals.Select(o => (o.ContractId, o.PositionId)).ToArray(), Field);
        // All dependencies must be proved before any isolated scalar conflict.
        for (var i = 0; i < originals.Length; i++)
        {
            var before = originals[i];
            var now = current[i];
            if (before.ProcurementId != now.ProcurementId ||
                !SqlPlainPositionRead.SameIdentity(before.Identity, now.Identity))
                throw new SqlWriteDependencyException("Procurement identity or ownership changed.");
            if (before.Stage is not null && !before.Stage.Equals(now.Stage))
                throw new SqlWriteDependencyException("Order stage changed after display.");
        }
        SqlWriteConflict? first = null;
        var conflicts = 0;
        for (var i = 0; i < originals.Length; i++)
        {
            if (originals[i].Value.Equals(current[i].Value)) continue;
            var (change, _) = Changes(Intent, originals[i], i);
            first ??= new(change.Target, change.Expected, current[i].Value, change.Desired, Isolated: false);
            conflicts++;
        }
        if (first is not null) throw new SqlWriteConflictException(first with { Isolated = conflicts == 1 });
    }

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return SqlProcurementFieldSql.Apply(connection, transaction, intent, originals);
    }
}

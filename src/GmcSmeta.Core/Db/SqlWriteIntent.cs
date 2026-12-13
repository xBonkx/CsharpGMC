using System.Collections.ObjectModel;

namespace GmcSmeta.Core.Db;

/// <summary>Addresses data, not SQL identifiers. Domain adapters must still whitelist their columns.</summary>
public enum SqlWriteEntity
{
    Object, Contract, System, Position, Act, ActLine, Procurement, Supplier, CatalogItem, Agreement, Attachment
}

public sealed record SqlWriteTarget
{
    public SqlWriteEntity Entity { get; }
    public long Id { get; }
    public string Field { get; }

    public SqlWriteTarget(SqlWriteEntity entity, long id, string field)
    {
        if (!Enum.IsDefined(entity)) throw new ArgumentOutOfRangeException(nameof(entity));
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        Entity = entity;
        Id = id;
        Field = Identifier(field);
    }

    internal static string Identifier(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length is < 1 or > 64 || !char.IsAsciiLetter(value[0]) ||
            value.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            throw new ArgumentException("Expected a code identifier, not SQL text.", nameof(value));
        return value.ToLowerInvariant();
    }
}

public sealed record SqlWriteChange(SqlWriteTarget Target, SqlWriteValue Expected, SqlWriteValue Desired);
public sealed record SqlWriteExpectation(SqlWriteTarget Target, SqlWriteValue Expected);

/// <summary>
/// Immutable submitted intent: originals survive later readback and cannot be replaced by a global revision.
/// This object alone grants no permission, lock, retry or database access.
/// </summary>
public sealed class SqlWriteIntent
{
    public Guid OperationId { get; }
    public Guid? AtomicGroupId { get; }
    public string Kind { get; }
    public ReadOnlyCollection<SqlWriteChange> Changes { get; }
    public ReadOnlyCollection<SqlWriteExpectation> Expectations { get; }

    public SqlWriteIntent(Guid operationId, string kind, IEnumerable<SqlWriteChange> changes,
        IEnumerable<SqlWriteExpectation>? dependencies = null, Guid? atomicGroupId = null)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("Operation identity required.", nameof(operationId));
        if (atomicGroupId == Guid.Empty) throw new ArgumentException("Empty atomic group identity.", nameof(atomicGroupId));
        ArgumentNullException.ThrowIfNull(changes);
        OperationId = operationId;
        AtomicGroupId = atomicGroupId;
        Kind = SqlWriteTarget.Identifier(kind);
        var submitted = changes.ToArray();
        if (submitted.Length == 0) throw new ArgumentException("At least one exact target required.", nameof(changes));
        var originals = new Dictionary<SqlWriteTarget, SqlWriteValue>();
        foreach (var change in submitted)
        {
            if (change is null || change.Target is null || change.Expected is null || change.Desired is null)
                throw new ArgumentException("Incomplete field change.", nameof(changes));
            if (!originals.TryAdd(change.Target, change.Expected))
                throw new ArgumentException("Duplicate write target; preserve sequential commands separately.", nameof(changes));
        }
        foreach (var dependency in dependencies ?? [])
        {
            if (dependency is null || dependency.Target is null || dependency.Expected is null)
                throw new ArgumentException("Incomplete dependency.", nameof(dependencies));
            if (originals.TryGetValue(dependency.Target, out var original) && !original.Equals(dependency.Expected))
                throw new ArgumentException("Contradictory original values for one target.", nameof(dependencies));
            originals[dependency.Target] = dependency.Expected;
        }
        Changes = Array.AsReadOnly(submitted.OrderBy(c => c.Target.Entity).ThenBy(c => c.Target.Id)
            .ThenBy(c => c.Target.Field, StringComparer.Ordinal).ToArray());
        Expectations = Array.AsReadOnly(originals.OrderBy(p => p.Key.Entity).ThenBy(p => p.Key.Id)
            .ThenBy(p => p.Key.Field, StringComparer.Ordinal).Select(p => new SqlWriteExpectation(p.Key, p.Value)).ToArray());
    }
}

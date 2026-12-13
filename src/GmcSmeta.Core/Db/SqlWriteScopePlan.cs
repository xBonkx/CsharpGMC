using System.Collections.ObjectModel;

namespace GmcSmeta.Core.Db;

public enum SqlWriteScopeRole { State, Structure, Membership, Identity, Field, Aggregate, CatalogKey, Operation }
public enum SqlWriteLockMode { Shared, Exclusive }

/// <summary>Stable logical address; never incorporates a connection string or an arbitrary SQL fragment.</summary>
public sealed record SqlWriteScopeKey
{
    public string Resource { get; }
    private SqlWriteScopeKey(string resource) => Resource = resource;
    public static SqlWriteScopeKey ForProtocol() => new("GMC.SqlWrite.v2/01Protocol");

    public static SqlWriteScopeKey ForOperation(Guid operationId)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("Operation identity required.", nameof(operationId));
        return new SqlWriteScopeKey("GMC.SqlWrite.v2/00Operation/" + operationId.ToString("N"));
    }

    public SqlWriteScopeKey(SqlWriteEntity entity, long id, SqlWriteScopeRole role, string? partition = null)
    {
        if (!Enum.IsDefined(entity)) throw new ArgumentOutOfRangeException(nameof(entity));
        if (!Enum.IsDefined(role)) throw new ArgumentOutOfRangeException(nameof(role));
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        if (role == SqlWriteScopeRole.Field && partition is null)
            throw new ArgumentException("Field scope requires an exact field.", nameof(partition));
        var suffix = partition is null ? "" : "/" + SqlWriteTarget.Identifier(partition);
        Resource = "GMC.SqlWrite.v2/" + entity + "/" + id.ToString("D20", System.Globalization.CultureInfo.InvariantCulture) + "/" + role + suffix;
    }
}

public sealed record SqlWriteScopeRequest(SqlWriteScopeKey Key, SqlWriteLockMode Mode);

/// <summary>
/// Resolves duplicate modes before any lock is taken and imposes one order for every consumer.
/// Domain adapters must prove scope completeness; this plan does not infer dependencies or acquire SQL locks.
/// </summary>
public sealed class SqlWriteScopePlan
{
    public ReadOnlyCollection<SqlWriteScopeRequest> Requests { get; }

    public SqlWriteScopePlan(IEnumerable<SqlWriteScopeRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var normalized = new Dictionary<string, SqlWriteScopeRequest>(StringComparer.Ordinal);
        foreach (var request in requests)
        {
            if (request is null || request.Key is null || !Enum.IsDefined(request.Mode))
                throw new ArgumentException("Invalid scope request.", nameof(requests));
            if (!normalized.TryGetValue(request.Key.Resource, out var existing) || request.Mode == SqlWriteLockMode.Exclusive)
                normalized[request.Key.Resource] = request;
        }
        if (normalized.Count == 0) throw new ArgumentException("An explicit scope plan is required.", nameof(requests));
        Requests = Array.AsReadOnly(normalized.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToArray());
    }

    public bool ConflictsWith(SqlWriteScopePlan other)
    {
        ArgumentNullException.ThrowIfNull(other);
        var mine = Requests.ToDictionary(r => r.Key.Resource, r => r.Mode, StringComparer.Ordinal);
        return other.Requests.Any(r => mine.TryGetValue(r.Key.Resource, out var mode) &&
            (mode == SqlWriteLockMode.Exclusive || r.Mode == SqlWriteLockMode.Exclusive));
    }
}

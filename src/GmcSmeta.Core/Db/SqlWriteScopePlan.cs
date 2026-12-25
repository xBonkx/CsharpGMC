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
        : this(entity, NumericIdentity(entity,id), role, partition) { }

    public SqlWriteScopeKey(SqlWriteEntity entity, Guid id, SqlWriteScopeRole role, string? partition = null)
        : this(entity, GuidIdentity(entity,id), role, partition) { }

    public static SqlWriteScopeKey ForField(SqlWriteTarget target) =>
        target.GuidId is Guid id ? new(target.Entity,id,SqlWriteScopeRole.Field,target.Field) :
            new(target.Entity,target.Id,SqlWriteScopeRole.Field,target.Field);

    private static string NumericIdentity(SqlWriteEntity entity,long id)
    {
        SqlWriteTarget.RequireLongIdentity(entity,id);
        return id.ToString("D20",System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string GuidIdentity(SqlWriteEntity entity,Guid id)
    {
        SqlWriteTarget.RequireGuidIdentity(entity,id);
        return id.ToString("N");
    }

    private SqlWriteScopeKey(SqlWriteEntity entity,string id,SqlWriteScopeRole role,string? partition)
    {
        if (!Enum.IsDefined(role)) throw new ArgumentOutOfRangeException(nameof(role));
        if (role == SqlWriteScopeRole.Field && partition is null)
            throw new ArgumentException("Field scope requires an exact field.", nameof(partition));
        var suffix = partition is null ? "" : "/" + SqlWriteTarget.Identifier(partition);
        Resource = "GMC.SqlWrite.v2/" + entity + "/" + id + "/" + role + suffix;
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
    internal bool IsEstimateColorSelection { get; }
    internal bool IsFinancialSelection { get; }
    internal int RequestLimit => IsEstimateColorSelection
        ? SqlWriteScopeLocks.MaxEstimateColorRequests : IsFinancialSelection
        ? SqlWriteScopeLocks.MaxFinancialRequests : SqlWriteScopeLocks.MaxRequests;

    public SqlWriteScopePlan(IEnumerable<SqlWriteScopeRequest> requests) : this(requests, false) { }

    // Only the exact owned estimate palette may request this larger compact
    // plan. Executor admission checks the concrete adapter again; the public
    // constructor and all other writers retain their original budget.
    internal SqlWriteScopePlan(IEnumerable<SqlWriteScopeRequest> requests, bool estimateColorSelection,
        bool financialSelection = false)
    {
        ArgumentNullException.ThrowIfNull(requests);
        IsEstimateColorSelection = estimateColorSelection;
        IsFinancialSelection = financialSelection;
        if (estimateColorSelection && financialSelection) throw new ArgumentException("One reviewed scope family required.");
        var normalized = new Dictionary<string, SqlWriteScopeRequest>(StringComparer.Ordinal);
        foreach (var request in requests)
        {
            if (request is null || request.Key is null || !Enum.IsDefined(request.Mode))
                throw new ArgumentException("Invalid scope request.", nameof(requests));
            if (!normalized.TryGetValue(request.Key.Resource, out var existing))
            {
                // A new unique resource cannot be removed by later deduplication.
                // Reject the first excess key before retaining or sorting it.
                if (normalized.Count == RequestLimit)
                    throw new SqlWriteDependencyException("Complete atomic operation exceeds the transaction scope budget.");
                normalized.Add(request.Key.Resource, request);
            }
            else if (existing.Mode == SqlWriteLockMode.Shared && request.Mode == SqlWriteLockMode.Exclusive)
                normalized[request.Key.Resource] = request;
        }
        if (normalized.Count == 0) throw new ArgumentException("An explicit scope plan is required.", nameof(requests));
        Requests = Array.AsReadOnly(normalized.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToArray());
    }

    // The domain plan is already canonical. Both reserved resources sort
    // strictly before every domain key. Copy references into the exact
    // execution array rather than rebuilding a dictionary and sorting all
    // (potentially tens of thousands of) keys a second time.
    internal SqlWriteScopePlan WithExecutorPrefix(Guid operationId)
    {
        var protocol = SqlWriteScopeKey.ForProtocol();
        if (StringComparer.Ordinal.Compare(Requests[0].Key.Resource, protocol.Resource) <= 0)
            throw new ArgumentException("Domain adapters cannot replace reserved operation/protocol scopes.");
        if (Requests.Count > RequestLimit - SqlWriteScopeLocks.ReservedExecutorRequests)
            throw new SqlWriteDependencyException("Complete atomic operation exceeds the transaction scope budget.");
        var canonical = new SqlWriteScopeRequest[Requests.Count + SqlWriteScopeLocks.ReservedExecutorRequests];
        canonical[0] = new(SqlWriteScopeKey.ForOperation(operationId), SqlWriteLockMode.Exclusive);
        canonical[1] = new(protocol, SqlWriteLockMode.Shared);
        Requests.CopyTo(canonical, SqlWriteScopeLocks.ReservedExecutorRequests);
        return new(IsEstimateColorSelection, IsFinancialSelection, canonical);
    }

    private SqlWriteScopePlan(bool estimateColorSelection, bool financialSelection, SqlWriteScopeRequest[] canonical)
    {
        IsEstimateColorSelection = estimateColorSelection;
        IsFinancialSelection = financialSelection;
        Requests = Array.AsReadOnly(canonical);
    }

    // The plan is already sorted by the canonical ordinal resource key.
    // Avoid a full scan for every expected/written field of a batch.
    internal bool TryGetMode(SqlWriteScopeKey key, out SqlWriteLockMode mode)
    {
        ArgumentNullException.ThrowIfNull(key);
        var low = 0;
        var high = Requests.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var request = Requests[middle];
            var order = StringComparer.Ordinal.Compare(request.Key.Resource, key.Resource);
            if (order == 0)
            {
                mode = request.Mode;
                return true;
            }
            if (order < 0) low = middle + 1;
            else high = middle - 1;
        }
        mode = default;
        return false;
    }

    public bool ConflictsWith(SqlWriteScopePlan other)
    {
        ArgumentNullException.ThrowIfNull(other);
        // A single-key check against a large atomic selection needs only a binary lookup.
        if (Requests.Count == 1)
            return other.TryGetMode(Requests[0].Key, out var mode) &&
                (Requests[0].Mode == SqlWriteLockMode.Exclusive || mode == SqlWriteLockMode.Exclusive);
        if (other.Requests.Count == 1) return other.ConflictsWith(this);
        // Both immutable plans are already normalized and sorted by the same ordinal key.
        var left = 0;
        var right = 0;
        while (left < Requests.Count && right < other.Requests.Count)
        {
            var a = Requests[left];
            var b = other.Requests[right];
            var order = StringComparer.Ordinal.Compare(a.Key.Resource, b.Key.Resource);
            if (order < 0) { left++; continue; }
            if (order > 0) { right++; continue; }
            if (a.Mode == SqlWriteLockMode.Exclusive || b.Mode == SqlWriteLockMode.Exclusive) return true;
            left++;
            right++;
        }
        return false;
    }
}

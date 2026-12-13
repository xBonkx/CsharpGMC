using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Scope metadata is kept in memory only, never persisted to estimate or
// export data. Database/server labels and SQL login are not credentials.
internal sealed record CostSummaryOrigin(int ContractId, string Server, string Database,
    string UserId, bool IntegratedSecurity)
{
    internal static CostSummaryOrigin From(SqlConnection conn, int contractId)
    {
        var settings = new SqlConnectionStringBuilder(conn.ConnectionString);
        return new(contractId, conn.DataSource, conn.Database, settings.UserID, settings.IntegratedSecurity);
    }

    internal static bool Matches(CostSummaryData? summary, SqlConnection conn, int contractId) =>
        contractId > 0 && summary?.Origin is { } origin && origin == From(conn, contractId);
}

/// <summary>Revision-fenced cost totals, with optional summary reuse from the
/// same contract and connection context. Never pass a write receipt as a
/// published revision. A stale cache is ignored, not patched.</summary>
public sealed record CostFinancialSnapshot(CostSummaryData Summary, CostTotalsData Totals, string Revision)
{
    public static bool CanReuse(CostSummaryData? cachedSummary, string cachedRevision, string? observedRevision) =>
        cachedSummary is not null && !string.IsNullOrWhiteSpace(cachedRevision) &&
        string.Equals(cachedRevision, observedRevision, StringComparison.Ordinal);

    // The revision-only overload is for an already document-bound view.
    // Generic SQL read APIs must also validate the snapshot's origin.
    public static bool CanReuse(SqlConnection conn, int contractId, CostSummaryData? cachedSummary,
        string cachedRevision, string? observedRevision) =>
        CanReuse(cachedSummary, cachedRevision, observedRevision) &&
        CostSummaryOrigin.Matches(cachedSummary, conn, contractId);

    public static CostFinancialSnapshot ReadTotals(string connectionString, int contractId,
        CostSummaryData? cachedSummary = null, string cachedRevision = "")
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return ReadTotals(conn, contractId, cachedSummary, cachedRevision);
    }

    public static CostFinancialSnapshot ReadTotals(SqlConnection conn, int contractId,
        CostSummaryData? cachedSummary = null, string cachedRevision = "")
    {
        var before = SqlServerDatabase.Revision(conn);
        var projection = ReadProjection(conn, contractId, cachedSummary, cachedRevision, before, default);
        return Confirm(projection, before, SqlServerDatabase.Revision(conn), default);
    }

    /// <summary>Cancellable read on a worker; connection ownership remains here.</summary>
    public static async Task<CostFinancialSnapshot> ReadTotalsAsync(string connectionString, int contractId,
        CostSummaryData? cachedSummary, string cachedRevision, CancellationToken token)
    {
        using var conn = await SqlServerDatabase.OpenAsync(connectionString, token).ConfigureAwait(false);
        return await ReadTotalsAsync(conn, contractId, cachedSummary, cachedRevision, token).ConfigureAwait(false);
    }

    /// <summary>The caller owns the guarded connection. Both revision reads and
    /// either financial projection observe the same cancellation token.</summary>
    public static async Task<CostFinancialSnapshot> ReadTotalsAsync(SqlConnection conn, int contractId,
        CostSummaryData? cachedSummary, string cachedRevision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var before = await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false);
        var projection = ReadProjection(conn, contractId, cachedSummary, cachedRevision, before, token);
        var after = await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false);
        return Confirm(projection, before, after, token);
    }

    /// <summary>Embedded totals already read the opening revision on this same
    /// connection to check the cache. Fence the financial data AND the write
    /// baseline together, instead of nesting a second pair of revision reads.
    /// The supplied baseline must be the settled published image at that revision.</summary>
    public static async Task<(CostFinancialSnapshot Snapshot, CellWriteBaseline Baseline)> ReadTotalsWithBaselineAsync(
        SqlConnection conn, int contractId, CostSummaryData? cachedSummary, string cachedRevision,
        string observedRevision, CellWriteBaseline? publishedBaseline, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var projection = ReadProjection(conn, contractId, cachedSummary, cachedRevision, observedRevision, token);
        var baseline = publishedBaseline is not null && publishedBaseline.ContractId == contractId &&
            publishedBaseline.Snapshot.IsSqlReadback ? publishedBaseline :
            SqlServerDatabase.ReadCellWriteBaseline(conn, null, contractId, token);
        if (baseline is null) throw new InvalidOperationException("Не подтверждён снимок итогов.");
        var after = await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false);
        return (Confirm(projection, observedRevision, after, token), baseline);
    }

    private static (CostSummaryData Summary, CostTotalsData Totals) ReadProjection(
        SqlConnection conn, int contractId, CostSummaryData? cachedSummary, string cachedRevision,
        string before, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(before))
            throw new InvalidOperationException("Отсутствует ревизия SQL Server.");
        return CanReuse(conn, contractId, cachedSummary, cachedRevision, before)
            ? (cachedSummary!, SqlServerCostTotals.Totals(conn, contractId, cachedSummary!, token))
            : SqlServerCostTotals.SummaryAndTotals(conn, contractId, token);
    }

    private static CostFinancialSnapshot Confirm((CostSummaryData Summary, CostTotalsData Totals) projection,
        string before, string after, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (after != before)
            throw new InvalidOperationException("Данные изменились во время чтения итогов. Повтори обновление.");
        return new CostFinancialSnapshot(projection.Summary, projection.Totals, before);
    }
}

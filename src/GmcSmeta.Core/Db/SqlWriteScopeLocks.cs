using System.Data;
using System.Data.Common;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed class SqlWriteScopeLockException : InvalidOperationException
{
    public int ReturnCode { get; }
    public int FailedIndex { get; }

    internal SqlWriteScopeLockException(int returnCode, int failedIndex)
        : base($"SQL write scope acquisition failed (code {returnCode}, index {failedIndex}); rollback required.")
    {
        ReturnCode = returnCode;
        FailedIndex = failedIndex;
    }
}

/// <summary>
/// Acquires an already proven plan inside the caller's existing transaction, in one command.
/// Does not start a writer, transaction or retry, and does not change application protocol admission.
/// Call only on a SQL worker; any failure requires caller-owned rollback before another attempt.
/// </summary>
public static class SqlWriteScopeLocks
{
    internal const int MaxRequests = 1000;
    // Explicit fixture-only limit derived from the existing displayed row
    // bound: <=8 field + 3 position + 2 system + 2 parent scopes per
    // target, plus shared document/owner and executor prefix. Leave one
    // spare scope per target; the actual exact canonical count is checked.
    // Ordinary writers remain at 1000, with no coarse-lock fallback.
    // This is a correctness bound, NOT a measured server capacity.
    internal const int MaxEstimateColorRequests = 16 * SqlNoteWriteBatchAdapter.MaxEstimateColorPositions + 64;
    // Same exact resources and canonical lock transport. A price-like operation
    // can include the source plus 10,000 targets; never split its transaction.
    // This bounds correctness/transport, not measured SQL server capacity.
    internal const int MaxFinancialRequests = 32 * SqlPurchasePriceKeyCommand.MaxOwnedPositions + 64;
    internal const int CompactTransportThreshold = 128;
    internal const int ReservedExecutorRequests = 2; // operation + protocol
    internal const int MaxDomainRequests = MaxRequests - ReservedExecutorRequests;

    // Enforce the existing SQL batch budget at preparation, before a FIFO
    // reservation or connection is opened. Do not split an atomic intent.
    internal static void RequireDomainBudget(SqlWriteScopePlan domain, bool estimateColorSelection = false,
        bool financialSelection = false)
    {
        ArgumentNullException.ThrowIfNull(domain);
        if (domain.IsEstimateColorSelection != estimateColorSelection || domain.IsFinancialSelection != financialSelection ||
            domain.Requests.Count > domain.RequestLimit - ReservedExecutorRequests)
            throw new SqlWriteDependencyException("Complete atomic operation exceeds the transaction scope budget.");
    }
    public static void Acquire(SqlConnection connection, SqlTransaction transaction,
        SqlWriteScopePlan plan, int lockTimeoutMs = 15000)
    {
        if (plan.IsEstimateColorSelection || plan.IsFinancialSelection)
            throw new ArgumentException("Expanded palette scope requires exact executor admission.", nameof(plan));
        using var command = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        AppendAcquisition(command, plan, lockTimeoutMs);
        using var reader = command.ExecuteReader();
        ReadAcquisition(reader, 0, plan.Requests.Count);
        if (reader.NextResult()) throw new InvalidDataException("Unexpected trailing scope acquisition result.");
    }

    // Administrative installation/upgrade is not an ordinary application
    // writer. Only the exact reviewed admin target may acquire this SINGLE
    // protocol barrier; reuse the standard lock SQL and result decoder and
    // never relax RequireScopedPilot for any normal read or write.
    internal static void AcquireAdministrativeProtocol(SqlConnection connection,SqlTransaction transaction,
        SqlRuntimeInstallTarget target)
    {
        RequireAdministrativeTransaction(connection,transaction);
        target.RequireIdentity(connection,transaction);
        SqlRuntimeInstaller.RequireIdle(connection,transaction);
        AcquireAdministrativeProtocolCore(connection,transaction);
    }

    // A separately approved existing office access-role repair proves the
    // exact admin identity without yielding a capability to install anything.
    internal static void AcquireApprovedOfficeAccessProtocol(SqlConnection connection,SqlTransaction transaction,
        string server,string database,Guid databaseGuid)
    {
        RequireAdministrativeTransaction(connection,transaction);
        SqlRuntimeInstallTarget.RequireApprovedOfficeAccessIdentity(connection,transaction,server,database,databaseGuid);
        AcquireAdministrativeProtocolCore(connection,transaction);
    }

    private static void RequireAdministrativeTransaction(SqlConnection connection,SqlTransaction transaction)
    {
        if(connection.State!=ConnectionState.Open || !ReferenceEquals(transaction.Connection,connection) ||
            transaction.IsolationLevel!=IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Exact administrative transaction required.");
    }

    private static void AcquireAdministrativeProtocolCore(SqlConnection connection,SqlTransaction transaction)
    {
        var plan=new SqlWriteScopePlan([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]);
        using var command=new SqlCommand { Connection=connection,Transaction=transaction,CommandTimeout=30 };
        BindAcquisition(command,plan,0);
        using var reader=command.ExecuteReader();
        ReadAcquisition(reader,0,plan.Requests.Count);
        if(reader.NextResult())throw new InvalidDataException("Unexpected trailing administrative protocol lock result.");
    }

    internal static void AppendAcquisition(SqlCommand command, SqlWriteScopePlan plan, int lockTimeoutMs = 15000,
        int? prefixCount = null, SqlKpCopyCommand? kpCopy = null)
    {
        var connection = command.Connection;
        var transaction = command.Transaction;
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(plan);
        if (lockTimeoutMs is < 0 or > 15000) throw new ArgumentOutOfRangeException(nameof(lockTimeoutMs));
        if (plan.Requests.Count > plan.RequestLimit) throw new ArgumentException("Scope plan exceeds the bounded SQL parameter budget.", nameof(plan));
        if (!ReferenceEquals(transaction.Connection, connection))
            throw new InvalidOperationException("Scope locks require the caller's active transaction on this connection.");
        if (transaction.IsolationLevel != IsolationLevel.ReadCommitted &&
            (kpCopy is null || transaction.IsolationLevel != IsolationLevel.Serializable ||
                prefixCount != ReservedExecutorRequests || !kpCopy.OwnsExecutionPlan(plan)))
            throw new InvalidOperationException("Scope locks require READ COMMITTED; Serializable is reserved for the exact KP copy.");
        SqlWriteClientAdmission.RequireScopedPilot(connection);

        BindAcquisition(command, plan, lockTimeoutMs, prefixCount);
    }

    // Closed enum -> constant SQL literal. Resource names remain typed parameters.
    // Avoid allocating/transmitting a redundant mode parameter for every scope.
    internal static void BindAcquisition(SqlCommand command, SqlWriteScopePlan plan, int lockTimeoutMs,
        int? prefixCount = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(plan);
        if (lockTimeoutMs is < 0 or > 15000) throw new ArgumentOutOfRangeException(nameof(lockTimeoutMs));
        if (plan.Requests.Count > plan.RequestLimit) throw new ArgumentException("Scope plan exceeds the bounded SQL parameter budget.", nameof(plan));
        var count = prefixCount ?? plan.Requests.Count;
        if (count < 1 || count > plan.Requests.Count ||
            (plan.IsEstimateColorSelection || plan.IsFinancialSelection) && prefixCount is not null && count != ReservedExecutorRequests)
            throw new ArgumentOutOfRangeException(nameof(prefixCount));
        // A caller may append non-scope parameters, but it must not bind
        // another acquisition over an existing timeout/resource namespace.
        foreach (SqlParameter parameter in command.Parameters)
            if (IsTimeoutParameter(parameter.ParameterName) || IsResourceParameter(parameter.ParameterName))
                throw new ArgumentException("Scope acquisition parameters already bound.", nameof(command));
        command.Parameters.Add("@timeout", SqlDbType.Int).Value = lockTimeoutMs;
        // The journal prefix remains individually bound and independently verifiable.
        command.CommandText = "DECLARE @result int;\n" +
            (prefixCount is null && count >= CompactTransportThreshold
                ? SqlWriteScopeBatch.Bind(command, plan, 0, count)
                : BindRange(command, plan, 0, count));
    }

    // Only the existing preparation batch uses this continuation, after the
    // reserved prefix and journal lookup. Reuse the same lock SQL and indices.
    internal static void AppendRemainingAcquisition(SqlCommand command, SqlWriteScopePlan plan, int prefixCount)
    {
        if (prefixCount < 1 || prefixCount >= plan.Requests.Count || plan.Requests.Count > plan.RequestLimit ||
            !command.Parameters.Contains("@timeout"))
            throw new ArgumentException("An exact initial scope prefix is required.");
        // A continuation must extend the same exact resource/mode prefix that
        // was bound before journal lookup. A different/rebound prefix can
        // bypass a lock or violate the global acquisition order.
        var expectedPrefix = "DECLARE @result int;\n" + BindRange(null, plan, 0, prefixCount);
        if (!command.CommandText.StartsWith(expectedPrefix, StringComparison.Ordinal))
            throw new ArgumentException("Scope continuation does not match the bound lock modes.", nameof(plan));
        var boundResourceCount = 0;
        var boundTimeoutCount = 0;
        foreach (SqlParameter parameter in command.Parameters)
        {
            if (IsResourceParameter(parameter.ParameterName)) boundResourceCount++;
            if (!IsTimeoutParameter(parameter.ParameterName)) continue;
            boundTimeoutCount++;
            if (parameter.ParameterName != "@timeout" ||
                parameter.SqlDbType != SqlDbType.Int || parameter.Direction != ParameterDirection.Input ||
                parameter.Value is not int timeout || timeout is < 0 or > 15000)
                throw new ArgumentException("Scope continuation has an invalid timeout parameter.", nameof(command));
        }
        if (boundResourceCount != prefixCount || boundTimeoutCount != 1)
            throw new ArgumentException("Scope continuation was already bound or its prefix is incomplete.", nameof(command));
        for (var index = 0; index < prefixCount; index++)
        {
            var parameterName = ResourceParameter(index);
            if (!command.Parameters.Contains(parameterName) || command.Parameters[parameterName] is not
                { SqlDbType: SqlDbType.NVarChar, Size: 255, Direction: ParameterDirection.Input, Value: string actual } ||
                command.Parameters[parameterName].ParameterName != parameterName ||
                !StringComparer.Ordinal.Equals(actual, plan.Requests[index].Key.Resource))
                throw new ArgumentException("Scope continuation does not match the bound resource keys.", nameof(plan));
        }
        // The approved runtime already requires SQL compatibility >=130.
        // Large financial full-graph plans only: same lock keys, validation,
        // order/modes and transaction, use cheaper JSON row transport. All
        // legacy, small and palette plans retain their reviewed XML/range path.
        int remaining=plan.Requests.Count-prefixCount;
        if(SqlRuntimeAdmission.Active && plan.IsFinancialSelection && remaining>=10000)
        {
            StartupTrace.LiveMark("s01_sql_prep_financial_scope_json");
            StartupTrace.Sample("financial_scope_json_count",remaining);
            command.CommandText+=SqlWriteScopeBatch.BindJson(command,plan,prefixCount,plan.Requests.Count);
        }
        else command.CommandText += remaining >= CompactTransportThreshold
            ? SqlWriteScopeBatch.Bind(command, plan, prefixCount, plan.Requests.Count)
            : BindRange(command, plan, prefixCount, plan.Requests.Count);
    }

    // SqlClient accepts parameter names with or without the leading '@'.
    // Reserve both spellings and case variants so an alias cannot shadow
    // the canonical SQL binding.
    private static bool IsResourceParameter(string name) =>
        (name.StartsWith('@') ? name.AsSpan(1) : name.AsSpan()).StartsWith("resource", StringComparison.OrdinalIgnoreCase);

    private static bool IsTimeoutParameter(string name) =>
        (name.StartsWith('@') ? name.AsSpan(1) : name.AsSpan()).Equals("timeout", StringComparison.OrdinalIgnoreCase);

    private static string ResourceParameter(int index) => "@resource" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string BindRange(SqlCommand? command, SqlWriteScopePlan plan, int start, int end)
    {
        var sql = new StringBuilder();
        for (var index = start; index < end; index++)
        {
            var request = plan.Requests[index];
            var suffix = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (command is not null)
                command.Parameters.Add(ResourceParameter(index), SqlDbType.NVarChar, 255).Value = request.Key.Resource;
            var mode = request.Mode switch
            {
                SqlWriteLockMode.Shared => "N'Shared'",
                SqlWriteLockMode.Exclusive => "N'Exclusive'",
                _ => throw new ArgumentException("Invalid scope mode.", nameof(plan))
            };
            sql.Append("EXEC @result=sys.sp_getapplock @Resource=@resource").Append(suffix)
                .Append(",@LockMode=").Append(mode)
                .Append(",@LockOwner=N'Transaction',@LockTimeout=@timeout;\n")
                .Append("IF @result<0 BEGIN SELECT @result AS gmc_scope_code,").Append(suffix)
                .Append(" AS gmc_scope_index; RETURN; END;\n");
        }
        sql.Append("SELECT 0 AS gmc_scope_code,-1 AS gmc_scope_index;");
        return sql.ToString();
    }

    internal static void ReadAcquisition(DbDataReader reader, int start, int count, int requestLimit = MaxRequests)
    {
        if (requestLimit is not (MaxRequests or MaxEstimateColorRequests or MaxFinancialRequests) ||
            start < 0 || count < 1 || start > requestLimit - count)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (reader.FieldCount != 2 || reader.GetName(0) != "gmc_scope_code" ||
            reader.GetName(1) != "gmc_scope_index" || reader.GetFieldType(0) != typeof(int) ||
            reader.GetFieldType(1) != typeof(int) || !reader.Read() || reader.IsDBNull(0))
            throw new InvalidDataException("Invalid scope acquisition result.");
        var code = reader.GetInt32(0);
        if (reader.IsDBNull(1)) throw new InvalidDataException("Missing scope acquisition index.");
        var failedIndex = reader.GetInt32(1);
        if (reader.Read()) throw new InvalidDataException("Duplicate scope acquisition result.");
        if (code < 0 && failedIndex >= start && failedIndex < start + count)
            throw new SqlWriteScopeLockException(code, failedIndex);
        if (code != 0 || failedIndex != -1)
            throw new InvalidDataException("Invalid scope acquisition completion.");
    }
}

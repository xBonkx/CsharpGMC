using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Domain code must not commit, use another connection, or bypass its prepared exact scope.</summary>
public interface ISqlWriteAdapter
{
    string Kind { get; }
    SqlWriteScopePlan PrepareScope(SqlWriteIntent intent);
    void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent);
    SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent);
}

public enum SqlWriteExecutionState { ConfirmedApplied, ConfirmedFenced, Rejected, Unconfirmed }
public sealed record SqlWriteExecutionResult
{
    public SqlWriteExecutionState State { get; }
    public SqlWriteReceipt? Receipt { get; }
    public bool AlreadyRecorded { get; }
    public string? ErrorType { get; }
    public int? SqlErrorNumber { get; }
    public SqlWriteConflict? Conflict { get; }
    internal SqlWriteExecutionResult(SqlWriteExecutionState state, SqlWriteReceipt? receipt = null,
        bool alreadyRecorded = false, string? errorType = null, int? sqlErrorNumber = null, SqlWriteConflict? conflict = null)
    { State = state; Receipt = receipt; AlreadyRecorded = alreadyRecorded; ErrorType = errorType; SqlErrorNumber = sqlErrorNumber; Conflict = conflict; }
}

/// <summary>
/// One shared transaction lifecycle, not another queue. Call from the existing ordered SQL worker.
/// Existing application writers are not switched to this executor until their domain/migration admission is proven.
/// </summary>
public static class SqlWriteExecutor
{
    public static SqlWriteExecutionResult Execute(string connectionString, SqlWriteIntent intent, ISqlWriteAdapter adapter) =>
        ExecutePrepared(connectionString, Prepare(intent, adapter));

    // The existing FIFO owner can prepare once, inspect exact domain scopes, and dispatch
    // the same immutable intent. This is not a second queue or a permission grant.
    internal static SqlWritePreparedCommand Prepare(SqlWriteIntent intent, ISqlWriteAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(adapter);
        if (intent.ProtocolEpoch is null) throw new ArgumentException("An epoch-bound intent is required.", nameof(intent));
        if (adapter.Kind != intent.Kind) throw new ArgumentException("Domain adapter does not match the submitted command.", nameof(adapter));
        if (intent.Kind == SqlSchema32NoteCommand.CommandKind && adapter is not SqlSchema32NoteCommand)
            throw new ArgumentException("Schema32 fixture note kind requires its exact adapter.", nameof(adapter));
        if (intent.Kind == SqlPurchasePriceKeyCommand.FixtureKind &&
            adapter is not SqlPurchasePriceKeyCommand { FixtureNonce: not null })
            throw new ArgumentException("Schema32 numeric kind requires its exact owned adapter.", nameof(adapter));
        if (intent.Kind == SqlProcurementFieldCommand.FixtureKind &&
            adapter is not SqlProcurementFieldCommand { FixtureNonce: not null })
            throw new ArgumentException("Schema32 procurement kind requires its exact owned adapter.", nameof(adapter));
        if (intent.Kind == SqlTotalsArticleCommand.FixtureKind &&
            adapter is not SqlTotalsArticleCommand { FixtureNonce: not null })
            throw new ArgumentException("Schema32 article kind requires its exact owned adapter.", nameof(adapter));
        if (intent.Kind == SqlSmrModeCommand.FixtureKind &&
            adapter is not SqlSmrModeCommand { FixtureNonce: not null })
            throw new ArgumentException("Schema32 SMR mode kind requires its exact owned adapter.", nameof(adapter));
        if (intent.Kind == SqlSystemSmrTransferCommand.FixtureKind &&
            adapter is not SqlSystemSmrTransferCommand { FixtureNonce: not null })
            throw new ArgumentException("Schema32 SMR transfer kind requires its exact owned adapter.", nameof(adapter));
        if (intent.Kind == SqlSectionRenameCommand.FixtureKind &&
            adapter is not SqlSectionRenameCommand { FixtureNonce: not null })
            throw new ArgumentException("Schema32 section rename kind requires its exact owned adapter.", nameof(adapter));
        if (intent.Kind == SqlActChargeCommand.FixtureKind &&
            adapter is not SqlActChargeCommand)
            throw new ArgumentException("Schema32 act charge kind requires its exact owned adapter.", nameof(adapter));
        if (intent.Kind == SqlPositionOrderCommand.FixtureKind && adapter is not SqlPositionOrderCommand)
            throw new ArgumentException("Schema32 position order kind requires its exact owned adapter.", nameof(adapter));
        if (intent.Kind == SqlSectionOrderCommand.FixtureKind &&
            adapter is not SqlSectionOrderCommand)
            throw new ArgumentException("Schema32 section order kind requires its exact owned adapter.", nameof(adapter));
        if (intent.Kind == SqlMixedCellWriteCommand.FixtureKind &&
            adapter is not SqlMixedCellWriteCommand { FixtureNonce: not null })
            throw new ArgumentException("Schema32 mixed kind requires its exact owned adapter.", nameof(adapter));
        if ((intent.Kind is SqlMixedCellWriteCommand.CommandKind or SqlMixedCellWriteCommand.HistoryKind) &&
            adapter is not SqlMixedCellWriteCommand)
            throw new ArgumentException("Mixed-cell kinds require the exact composite adapter.", nameof(adapter));
        if ((intent.Kind is SqlTotalsArticleCommand.CommandKind or SqlTotalsArticleCommand.HistoryKind or
            SqlTotalsArticleCommand.ClientKind or SqlTotalsArticleCommand.ClientHistoryKind) &&
            adapter is not SqlTotalsArticleCommand)
            throw new ArgumentException("Totals article kinds require the exact article adapter.", nameof(adapter));
        if ((intent.Kind is SqlSmrModeCommand.CommandKind or SqlSmrModeCommand.HistoryKind) &&
            adapter is not SqlSmrModeCommand)
            throw new ArgumentException("Safe SMR mode kinds require the exact mode adapter.", nameof(adapter));
        if ((intent.Kind is SqlSystemSmrTransferCommand.CommandKind or SqlSystemSmrTransferCommand.HistoryKind) &&
            adapter is not SqlSystemSmrTransferCommand)
            throw new ArgumentException("System SMR transfer kinds require the exact transfer adapter.", nameof(adapter));
        if ((intent.Kind is SqlSectionRenameCommand.CommandKind or SqlSectionRenameCommand.HistoryKind) &&
            adapter is not SqlSectionRenameCommand)
            throw new ArgumentException("Section rename kinds require the exact section adapter.", nameof(adapter));
        var domain = adapter.PrepareScope(intent);
        if (domain.Requests.Any(r => r.Key == SqlWriteScopeKey.ForProtocol() ||
            r.Key.Resource.StartsWith("GMC.SqlWrite.v2/00Operation/", StringComparison.Ordinal)))
            throw new ArgumentException("Domain adapters cannot replace reserved operation/protocol scopes.", nameof(adapter));
        var plan = new SqlWriteScopePlan(domain.Requests.Concat([
            new(SqlWriteScopeKey.ForOperation(intent.OperationId), SqlWriteLockMode.Exclusive),
            new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared)]));
        return new(intent, adapter, domain, plan);
    }

    internal static SqlWriteExecutionResult ExecutePrepared(string connectionString, SqlWritePreparedCommand prepared)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        var intent = prepared.Intent;
        var adapter = prepared.Adapter;
        return Run(connectionString, intent, prepared.ExecutionScope, (conn, tx, prior) =>
        {
            if (prior.State != SqlWriteJournalState.NotRecorded)
                return (prior, prior.State == SqlWriteJournalState.Recorded);
            adapter.Validate(conn, tx, intent);
            var receipt = adapter.Apply(conn, tx, intent);
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            return (SqlWriteJournalResult.Recorded(receipt), false);
        }, reconciling: false, requiredKinds: (adapter as SqlMixedCellWriteCommand)?.RequiredKinds,
            schema32FixtureNonce: (adapter as SqlSchema32NoteCommand)?.Nonce ??
                (adapter as SqlPurchasePriceKeyCommand)?.FixtureNonce ??
                (adapter as SqlProcurementFieldCommand)?.FixtureNonce ??
                (adapter as SqlTotalsArticleCommand)?.FixtureNonce ??
                (adapter as SqlSmrModeCommand)?.FixtureNonce ??
                (adapter as SqlSystemSmrTransferCommand)?.FixtureNonce ??
                (adapter as SqlSectionRenameCommand)?.FixtureNonce ??
                (adapter as SqlMixedCellWriteCommand)?.FixtureNonce ??
                 (adapter as SqlSectionOrderCommand)?.FixtureNonce ??
                 (adapter as SqlPositionOrderCommand)?.FixtureNonce ??
                 (adapter as SqlActChargeCommand)?.FixtureNonce);
    }

    public static SqlWriteExecutionResult Reconcile(string connectionString, SqlWriteIntent intent) =>
        ReconcileCore(connectionString, intent, null);

    internal static SqlWriteExecutionResult ReconcileOwnedSchema32(string connectionString, string nonce, SqlWriteIntent intent) =>
        ReconcileCore(connectionString, intent, nonce);

    private static SqlWriteExecutionResult ReconcileCore(string connectionString, SqlWriteIntent intent, string? schema32FixtureNonce)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (SqlWriteProtocolAdmission.IsFixture32Kind(intent.Kind) != (schema32FixtureNonce is not null))
            throw new InvalidOperationException("Schema32 fixture reconciliation requires exact owned route.");
        if (intent.ProtocolEpoch is null) throw new ArgumentException("An epoch-bound intent is required.", nameof(intent));
        var plan = new SqlWriteScopePlan([
            new(SqlWriteScopeKey.ForOperation(intent.OperationId), SqlWriteLockMode.Exclusive),
            new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared)]);
        return Run(connectionString, intent, plan, (conn, tx, found) =>
        {
            if (found.State != SqlWriteJournalState.NotRecorded)
                return (found, found.State == SqlWriteJournalState.Recorded);
            // Preparation already checked epoch and absence under the same exclusive operation lock.
            // An old epoch plus missing history never reaches the fence.
            return (SqlWriteReceiptStore.FenceKnownMissing(conn, tx, intent), false);
        }, reconciling: true, schema32FixtureNonce: schema32FixtureNonce);
    }

    private static SqlWriteExecutionResult Run(string connectionString, SqlWriteIntent intent, SqlWriteScopePlan plan,
        Func<SqlConnection, SqlTransaction, SqlWriteJournalResult, (SqlWriteJournalResult Journal, bool AlreadyRecorded)> work, bool reconciling, IReadOnlyList<string>? requiredKinds = null, string? schema32FixtureNonce = null)
    {
        SqlWriteClientAdmission.RequireScopedPilot(connectionString);
        if (schema32FixtureNonce is not null)
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, schema32FixtureNonce);

        SqlConnection? conn = null;
        SqlTransaction? tx = null;
        var commitStarted = false;
        try
        {
            conn = schema32FixtureNonce is null ? SqlServerDatabase.Open(connectionString) :
                SqlWriteClientAdmission.OpenOwnedFixtureTransport(connectionString, schema32FixtureNonce);
            tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            if (schema32FixtureNonce is not null)
                SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, schema32FixtureNonce);
            var prior = SqlWritePreparation.Read(conn, tx, plan, intent, admitMissing: !reconciling,
                requiredKinds: requiredKinds, schema32FixtureNonce: schema32FixtureNonce);
            var outcome = work(conn, tx, prior);
            if (outcome.Journal.State == SqlWriteJournalState.NotRecorded)
                throw new InvalidOperationException("Transaction work did not produce a recorded or fenced outcome.");
            commitStarted = true;
            tx.Commit();
            return outcome.Journal.State == SqlWriteJournalState.Recorded
                ? new(SqlWriteExecutionState.ConfirmedApplied, outcome.Journal.Receipt, outcome.AlreadyRecorded)
                : new(SqlWriteExecutionState.ConfirmedFenced);
        }
        catch (Exception ex)
        {
            var rollbackConfirmed = tx is null;
            if (!commitStarted && tx is not null)
                try { tx.Rollback(); rollbackConfirmed = true; }
                catch { rollbackConfirmed = false; }
            var state = reconciling || commitStarted || !rollbackConfirmed ? SqlWriteExecutionState.Unconfirmed : SqlWriteExecutionState.Rejected;
            return new(state, errorType: ex.GetType().Name, sqlErrorNumber: ex is SqlException sql ? sql.Number : null,
                conflict: state == SqlWriteExecutionState.Rejected && ex is SqlWriteConflictException conflict ? conflict.Conflict : null);
        }
        finally
        {
            // Cleanup cannot turn a received COMMIT ACK into an apparent failed mutation.
            try { tx?.Dispose(); } catch { Trace.TraceError("SQL write transaction cleanup incomplete."); }
            if (conn?.State == ConnectionState.Open)
                try { SqlWriteProtocolAdmission.Clear(conn); }
                catch
                {
                    Trace.TraceError("SQL write protocol context cleanup incomplete; retiring pooled connection.");
                    try { SqlConnection.ClearPool(conn); }
                    catch { Trace.TraceError("SQL write connection pool retirement incomplete."); }
                }
            try { conn?.Dispose(); } catch { Trace.TraceError("SQL write connection cleanup incomplete."); }
        }
    }
}

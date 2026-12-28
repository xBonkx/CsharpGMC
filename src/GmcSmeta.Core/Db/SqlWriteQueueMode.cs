namespace GmcSmeta.Core.Db;

/// <summary>
/// Scoped mode for the existing ContractCellSaveQueue. No additional worker.
/// The caller binds the delegate to one admitted database, and retains each
/// returned immutable input for recovery. No fallback to a legacy writer.
/// </summary>
internal sealed class SqlWriteQueueMode
{
    internal const int MaxPendingCommands = 128;
    private readonly Guid _session;
    private readonly Guid _epoch;
    private readonly Func<SqlWritePreparedCommand, Task<SqlWriteExecutionResult>> _execute;

    internal SqlWriteQueueMode(Guid session, Guid epoch, Func<SqlWritePreparedCommand, Task<SqlWriteExecutionResult>> execute)
    {
        if (session == Guid.Empty || epoch == Guid.Empty) throw new ArgumentException("Session and epoch required.");
        _session = session;
        _epoch = epoch;
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
    }

    internal bool Owns(SqlWriteIntent intent) => intent.ClientSessionId == _session && intent.ProtocolEpoch == _epoch;
    internal SqlWriteBurstPolicy CreateBurst() => new(_session, _epoch);

    internal async Task<ContractCellSaveQueue.Receipt> DispatchAsync(SqlWriteBurstPolicy policy,
        SqlWritePreparedCommand command, OrderedWriteGate.Ticket reservation)
    {
        using var diagnostic = StartupTrace.LiveOperation();
        using var dispatchTiming = StartupTrace.LiveMeasure("s01_queue_dispatch");
        SqlWriteBurstDecision decision;
        using (StartupTrace.LiveMeasure("s01_queue_policy")) decision = policy.BeforeNext(command, reservation);
        if (decision != SqlWriteBurstDecision.Dispatch)
        {
            StartupTrace.LiveMark(decision == SqlWriteBurstDecision.PreserveOverlappingInput
                ? "s01_queue_preserved_overlap" : "s01_queue_stopped_for_reconcile");
            return ContractCellSaveQueue.Receipt.Reject("Правка не отправлена: сохранён исходный ввод для сверки.") with
            { ScopedIntent = command.Intent, IsolatedConflict = decision == SqlWriteBurstDecision.PreserveOverlappingInput };
        }

        // A reservation is claimed only on the physical dispatch path.
        try
        {
            using (StartupTrace.LiveMeasure("s01_queue_reservation_wait"))
                await reservation.WaitQueuedAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // No SQL dispatch has occurred; never call this a lost COMMIT.
            StartupTrace.LiveMark("s01_queue_reservation_unavailable");
            var rejected = new SqlWriteExecutionResult(SqlWriteExecutionState.Rejected, errorType: "ReservationUnavailable");
            policy.Observe(command, rejected);
            return ContractCellSaveQueue.Receipt.Reject("Правка не отправлена: резерв очереди недоступен.") with
            { ScopedIntent = command.Intent };
        }
        SqlWriteExecutionResult result;
        using (StartupTrace.LiveMeasure("s01_queue_execute"))
            result = await _execute(command).ConfigureAwait(false);
        // One new transaction under the SAME FIFO reservation and immutable
        // intent, only after the executor proved no application and rollback.
        // Re-run the native CAS/owner/journal checks; never refresh originals
        // or retry a possible COMMIT, timeout, conflict or structural writer.
        if (CanRetryDeadlock(command, result))
        {
            StartupTrace.LiveMark("s01_queue_known_rollback_retry");
            using (StartupTrace.LiveMeasure("s01_queue_execute_retry"))
                result = await _execute(command).ConfigureAwait(false);
        }
        // Only a coherent terminal result can leave the dispatch boundary.
        // Never expose a foreign or incomplete receipt as a confirmed outcome
        // alongside an unknown-COMMIT flag, even to a caller inspecting only Result.
        if (result is null || !result.HasConsistentEvidence ||
            result.Conflict is { } conflict && !conflict.MatchesIntent(command.Intent))
            result = new(SqlWriteExecutionState.Unconfirmed, errorType: "InvalidExecutionResult");
        using (StartupTrace.LiveMeasure("s01_queue_observe")) policy.Observe(command, result);
        if (result.State == SqlWriteExecutionState.ConfirmedApplied)
        {
            if (!policy.Stopped)
            {
                StartupTrace.LiveMark("s01_queue_confirmed");
                return ContractCellSaveQueue.Receipt.Success("") with
                { ScopedIntent = command.Intent, ScopedResult = result };
            }
            result = new(SqlWriteExecutionState.Unconfirmed, errorType: "InvalidConfirmedReceipt");
        }
        var unknown = result.State == SqlWriteExecutionState.Unconfirmed;
        StartupTrace.LiveMark(unknown ? "s01_queue_unknown" : result.State == SqlWriteExecutionState.ConfirmedFenced
            ? "s01_queue_fenced" : "s01_queue_rejected");
        return ContractCellSaveQueue.Receipt.Reject(
            unknown ? "Исход SQL COMMIT требует сверки." :
                result.State == SqlWriteExecutionState.Rejected && result.ErrorType == nameof(SqlNoteWriteBatchAdapter.NoteSeekPlanUnavailable)
                    ? SqlNoteWriteBatchAdapter.NoteSeekPlanUnavailable.Explanation :
                result.State == SqlWriteExecutionState.Rejected && result.SqlErrorNumber == 1205
                    ? "SQL Server отменил операцию из-за взаимоблокировки. Обновите данные и повторите ввод."
                    : "SQL Server отклонил операцию.",
            unknownCommit: unknown) with
        {
            ScopedIntent = command.Intent,
            ScopedResult = result,
            IsolatedConflict = !unknown && policy.CanDrainAfterConflict
        };
    }

    private static bool CanRetryDeadlock(SqlWritePreparedCommand command, SqlWriteExecutionResult? result) =>
        result is { State: SqlWriteExecutionState.Rejected, HasConsistentEvidence: true,
            ErrorType: nameof(Microsoft.Data.SqlClient.SqlException), SqlErrorNumber: 1205, Conflict: null } &&
        command.Adapter is (SqlPurchasePriceKeyCommand { IsOrdinaryInputLiteral: true } or
            SqlPurchasePriceKeyCommand { IsIndependentSummaryNumericGroup: true } or
            SqlSchema32NoteCommand { IsDirectEstimateTextReadback: true } or
            SqlSchema32NoteCommand { IsSingleMaterialNote: true } or
            SqlFinancialGraphCommand { IsAddressedFinancialRoot: true } or
            SqlFinancialGraphCommand { IsAddressedPurchase: true });
}

namespace GmcSmeta.Core.Db;

internal enum SqlWriteBurstDecision { Dispatch, PreserveOverlappingInput, StopForReconciliation }

/// <summary>
/// Decision state for an EXISTING ordered FIFO consumer, not a queue or a writer.
/// One instance per admitted database/session/epoch burst. Only already-queued
/// contiguous reservations may continue after an isolated rollback. The caller
/// retains all rejected/skipped immutable intents for recovery, rejects new
/// submissions, and performs authoritative readback before creating a new burst.
/// </summary>
internal sealed class SqlWriteBurstPolicy
{
    private const int MaxBlockedScopes = 4096;
    private readonly Guid _session;
    private readonly Guid _epoch;
    private readonly Dictionary<string, BlockedScope> _blocked = new(StringComparer.Ordinal);
    private readonly record struct BlockedScope(SqlWriteLockMode Mode, bool SerializationOnly);
    private bool _isolating;
    private bool _stopped;
    private OrderedWriteGate.Ticket? _previous;
    private SqlWritePreparedCommand? _inFlight;
    internal bool AcceptNewSubmissions => !_isolating && !_stopped;
    internal bool CanDrainAfterConflict => _isolating && !_stopped;
    internal bool Stopped => _stopped;

    internal SqlWriteBurstPolicy(Guid session, Guid epoch)
    {
        if (session == Guid.Empty || epoch == Guid.Empty) throw new ArgumentException("Session and epoch required.");
        _session = session;
        _epoch = epoch;
    }

    // Only the existing ordered consumer calls this. The policy does not claim
    // or dispose reservations; it verifies their real FIFO relationship.
    internal SqlWriteBurstDecision BeforeNext(SqlWritePreparedCommand command, OrderedWriteGate.Ticket reservation)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reservation);
        if (_stopped || _inFlight is not null || !Owns(command.Intent) || ReferenceEquals(_previous, reservation))
            return Stop();
        var contiguous = _previous is not null && reservation.ImmediatelyFollows(_previous);
        _previous = reservation;
        if (!_isolating) return Dispatch(command);
        if (!contiguous || !HasExactFieldScopes(command)) return Stop();
        foreach (var request in command.DomainScope.Requests)
        {
            if (_blocked.TryGetValue(request.Key.Resource, out var blocked) &&
                (blocked.Mode == SqlWriteLockMode.Exclusive || request.Mode == SqlWriteLockMode.Exclusive) &&
                !(blocked.SerializationOnly && IsSerializationOnly(command, request)))
            {
                // A skipped operation can itself be a dependency of later queued
                // input. Track its ENTIRE scope, never just the conflicting cell.
                return Track(command)
                    ? SqlWriteBurstDecision.PreserveOverlappingInput : Stop();
            }
        }
        return Dispatch(command);
    }

    private SqlWriteBurstDecision Dispatch(SqlWritePreparedCommand command)
    {
        _inFlight = command;
        return SqlWriteBurstDecision.Dispatch;
    }

    internal void Observe(SqlWritePreparedCommand command, SqlWriteExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(result);
        if (_stopped) return;
        if (!Owns(command.Intent) || !ReferenceEquals(_inFlight, command)) { Stop(); return; }
        _inFlight = null;
        if (result.State == SqlWriteExecutionState.ConfirmedApplied)
        {
            if (result.Receipt is not { } receipt || receipt.OperationId != command.Intent.OperationId ||
                receipt.ClientSessionId != _session || receipt.RequestFingerprint != command.Intent.RequestFingerprint)
                Stop();
            return;
        }

        // Unknown COMMIT, fenced, dependency failure or unproven conflict stops
        // the entire burst. Nothing is replayed here, including an isolated edit.
        if (result.State != SqlWriteExecutionState.Rejected ||
            result.Conflict is not { Isolated: true } conflict ||
            !HasExactFieldScopes(command) ||
            !command.Intent.Changes.Any(c => c.Target == conflict.Target &&
                c.Expected.Equals(conflict.Expected) && c.Desired.Equals(conflict.Entered) &&
                conflict.Current is not null && !c.Expected.Equals(conflict.Current)))
        { Stop(); return; }

        _isolating = true;
        if (!Track(command)) Stop();
    }

    private bool Owns(SqlWriteIntent intent) => intent.ClientSessionId == _session && intent.ProtocolEpoch == _epoch;

    // Domain adapters must also prove ALL structural/aggregate/ownership scopes;
    // exact field coverage is a necessary sanity check, not that proof.
    // Only the narrow note and numeric candidates have explicit coverage here.
    private static bool HasExactFieldScopes(SqlWritePreparedCommand command)
    {
        if (command.Adapter is not (SqlNoteWriteAdapter or SqlNoteWriteBatchAdapter or SqlNoteWriteHistoryCommand or SqlPurchasePriceWriteCommand or SqlPurchasePriceKeyCommand or SqlProcurementFieldCommand or SqlTotalsArticleCommand))
            return false;
        foreach (var expectation in command.Intent.Expectations)
        {
            var target = expectation.Target;
            var key = new SqlWriteScopeKey(target.Entity, target.Id, SqlWriteScopeRole.Field, target.Field);
            if (!command.DomainScope.Requests.Any(r => r.Key == key)) return false;
        }
        foreach (var change in command.Intent.Changes)
        {
            var target = change.Target;
            var key = new SqlWriteScopeKey(target.Entity, target.Id, SqlWriteScopeRole.Field, target.Field);
            if (!command.DomainScope.Requests.Any(r => r.Key == key && r.Mode == SqlWriteLockMode.Exclusive))
                return false;
        }
        return true;
    }

    // Only a known logical-key command treats the physical JSON scope as a
    // short serialization lock rather than a business dependency. Raw-map,
    // structural and all other scopes remain conservative. SQL lock plans are
    // never relaxed; this distinction applies only after a confirmed rollback.
    private static bool IsSerializationOnly(SqlWritePreparedCommand command, SqlWriteScopeRequest request) =>
        command.Adapter is SqlPurchasePriceKeyCommand numeric &&
        SqlPositionNumericPolicy.HasFormula(numeric.Field) &&
        request.Key.Resource.StartsWith("GMC.SqlWrite.v2/Position/", StringComparison.Ordinal) &&
        request.Key.Resource.EndsWith("/Field/formulas", StringComparison.Ordinal);

    private bool Track(SqlWritePreparedCommand command)
    {
        foreach (var request in command.DomainScope.Requests)
        {
            var serializationOnly = IsSerializationOnly(command, request);
            if (_blocked.TryGetValue(request.Key.Resource, out var prior))
            {
                var mode = prior.Mode == SqlWriteLockMode.Exclusive || request.Mode == SqlWriteLockMode.Exclusive
                    ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared;
                _blocked[request.Key.Resource] = new(mode, prior.SerializationOnly && serializationOnly);
            }
            else
            {
                if (_blocked.Count == MaxBlockedScopes) return false;
                _blocked.Add(request.Key.Resource, new(request.Mode, serializationOnly));
            }
        }
        return true;
    }

    private SqlWriteBurstDecision Stop()
    {
        _stopped = true;
        _inFlight = null;
        _previous = null;
        _blocked.Clear();
        return SqlWriteBurstDecision.StopForReconciliation;
    }
}

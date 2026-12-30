using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Shared bounded selection and worker lifetime for read-only scoped feed snapshots.</summary>
internal static class SqlFeedSnapshot
{
    internal const int MaxLargeRows = 2500;

    internal static int RowsPerBatch(SqlPositionFeedFields fields) =>
        SqlNoteWriteBaseline.MaxRefreshPositions / System.Numerics.BitOperations.PopCount((uint)fields);

    internal static IEnumerable<ArraySegment<long>> Batches(long[] ids, SqlPositionFeedFields fields)
    {
        var size = RowsPerBatch(fields);
        for (var start = 0; start < ids.Length; start += size)
            yield return new ArraySegment<long>(ids, start, Math.Min(size, ids.Length - start));
    }

    internal static long[] ValidateSelection(long contractId, IEnumerable<long> positions,
        SqlPositionFeedFields fields, SqlPositionFeedFields allowed, bool large = false)
    {
        ArgumentNullException.ThrowIfNull(positions);
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        if (fields == 0 || (fields & ~allowed) != 0)
            throw new ArgumentOutOfRangeException(nameof(fields));
        var maxRows = large ? MaxLargeRows : RowsPerBatch(fields);
        var ids = positions.Take(maxRows + 1).ToArray();
        if (ids.Length > maxRows || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Exact bounded feed projection required.", nameof(positions));
        return ids;
    }

    internal static void RequireSnapshot(SqlConnection conn, SqlTransaction tx)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(tx);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Feed requires active Snapshot.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
    }

    // Only read-only operations may use this worker. Cancellation is cooperative
    // around synchronous SQL stages; the caller must retain its physical slot.
    internal static Task<T> RunAsync<T>(string connectionString,
        Func<SqlConnection, SqlTransaction, CancellationToken, T> read, CancellationToken token)
        => Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            SqlWriteClientAdmission.RequireScopedPilot(connectionString);
            using var conn = await SqlServerDatabase.OpenAsync(connectionString, token).ConfigureAwait(false);
            using var tx = (SqlTransaction)await conn.BeginTransactionAsync(IsolationLevel.Snapshot, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var result = read(conn, tx, token);
            token.ThrowIfCancellationRequested();
            await tx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }, token);

    // Explicit, separate synthetic schema32 transport. No ordinary database
    // opener, no restored-copy/production admission. One physical read worker.
    internal static Task<T> RunOwnedSchema32Async<T>(string connectionString, string nonce,
        Func<SqlConnection, SqlTransaction, CancellationToken, T> read, CancellationToken token)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, nonce);
        return Task.Run(() => RunOwnedSchema32OnWorker(connectionString, nonce, read, token), token);
    }

    // Existing export workers can reuse the same snapshot lifecycle without
    // occupying a second worker just to wait for synchronous SQL.
    internal static T RunOwnedSchema32OnWorker<T>(string connectionString, string nonce,
        Func<SqlConnection, SqlTransaction, CancellationToken, T> read, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(connectionString, nonce);
        token.ThrowIfCancellationRequested();
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce, token);
        var result = read(conn, tx, token);
        token.ThrowIfCancellationRequested();
        tx.Commit();
        token.ThrowIfCancellationRequested();
        return result;
    }


    internal sealed record OwnedProjectionCheckpoint(SqlWriteFeedCursor Cursor,
        IReadOnlySet<string> EnabledKinds, bool Unchanged, bool HistoryLost)
    {
        internal SqlWriteFeedPage? Window { get; init; }
        // Same Snapshot/metadata read as Cursor. Consumers can distinguish
        // an expired parent publication from a cost tab's older history.
        internal long MinimumValidVersion { get; init; }

        internal bool MatchesDisplayFloor(SqlWriteFeedCursor floor, IReadOnlySet<string>? kinds) =>
            !HistoryLost && MinimumValidVersion <= floor.Version && Cursor.IsSameCompletedCheckpoint(floor) &&
            kinds is not null && EnabledKinds.SetEquals(kinds);
        private sealed class LinkedReadSeal(SqlTransaction tx,OwnedProjectionCheckpoint captured)
        {
            private readonly WeakReference<SqlTransaction> transaction=new(tx);
            private readonly WeakReference<OwnedProjectionCheckpoint> basis=new(captured);
            private readonly SqlWriteFeedCursor floor=captured.Cursor;
            internal bool Matches(SqlTransaction tx,OwnedProjectionCheckpoint current) =>
                transaction.TryGetTarget(out var read)&&ReferenceEquals(read,tx)&&tx.Connection is not null&&
                basis.TryGetTarget(out var checkpoint)&&ReferenceEquals(checkpoint,current)&&ReferenceEquals(floor,current.Cursor);
        }
        private LinkedReadSeal? linkedRead;
        internal bool IsLinkedReadIn(SqlTransaction tx) => linkedRead is not null&&linkedRead.Matches(tx,this)&&
            !HistoryLost&&!Cursor.IsPartial;

        internal static OwnedProjectionCheckpoint Capture(SqlConnection conn,SqlTransaction tx,CancellationToken token,
            SqlWriteFeedCursor? displayed,SqlWriteFeedCursor? probeCursor,IReadOnlySet<string>? probeKinds,
            SqlWriteFeedCursor? retainedDisplayed,Func<SqlWriteFeedPage,bool>? canReuseWindow,bool sealLinkedRead)
        {
            OwnedProjectionCheckpoint Finish(OwnedProjectionCheckpoint checkpoint)
            {
                // This factory alone reads the actual guarded checkpoint. No
                // extra cursor or metadata query; the ordinary path allocates no seal.
                if(sealLinkedRead && !checkpoint.HistoryLost && !checkpoint.Cursor.IsPartial &&
                    ReferenceEquals(conn,tx.Connection) && tx.IsolationLevel==IsolationLevel.Snapshot)
                    checkpoint.linkedRead=new(tx,checkpoint);
                return checkpoint;
            }
            var recoveryBasis = RequireRecoveryBasis(displayed, probeCursor);
            recoveryBasis = RequireRecoveryBasis(retainedDisplayed, recoveryBasis);
            var historyLost = false;
            if (displayed is null && probeCursor is not null && probeKinds is not null &&
                ReferenceEquals(recoveryBasis, probeCursor))
            {
                var page = SqlWriteNotificationFeed.ReadCompleteWindow(conn, tx, probeCursor, out var probeMinimum, token: token);
                historyLost = page.RequiresResync && page.Reason != "CompleteWindowBudgetExceeded";
                if (!page.RequiresResync && !page.MoreInWindow && page.Cursor.IsCompletedContinuationOf(probeCursor) &&
                    ReadAdmittedSchema32Kinds(conn, tx, token) is { } enabled)
                {
                    historyLost |= CannotRetainHistory(page.Cursor, retainedDisplayed, probeMinimum);
                    return Finish(new(page.Cursor, enabled, !historyLost && enabled.SetEquals(probeKinds) &&
                        (SqlWriteNotificationFeed.CanReuseUnchangedProjection(probeCursor, page, SqlTrashForgetCommand.IsTrashOnlyTarget) ||
                            canReuseWindow?.Invoke(page) == true),
                        historyLost) { Window = page, MinimumValidVersion = probeMinimum });
                }
            }
            var (cursor, kinds, minimum) = CaptureSchema32ReadCursorAndKinds(conn, tx, token, recoveryBasis);
            historyLost |= CannotRetainHistory(cursor, displayed, minimum) ||
                CannotRetainHistory(cursor, probeCursor, minimum) ||
                CannotRetainHistory(cursor, retainedDisplayed, minimum);
            return Finish(new(cursor, kinds, false, historyLost) { MinimumValidVersion = minimum });
        }
    }

    // Reuse the same coherent bootstrap for owners which can prove that an
    // entire feed window leaves their displayed projection unchanged. Never
    // use a no-change shortcut for a strict dependent read (displayed).
    // Both cursors are accepted observations of this owner; probeKinds only
    // enables cached projection reuse, never relaxes the journal floor.
    // retainedDisplayed is the last full projection/history basis when the
    // owner also has a later no-op observation. Keep its retention proof separate.
    internal static OwnedProjectionCheckpoint CaptureOwnedProjectionCheckpoint(SqlConnection conn,
        SqlTransaction tx, CancellationToken token, SqlWriteFeedCursor? displayed = null,
        SqlWriteFeedCursor? probeCursor = null, IReadOnlySet<string>? probeKinds = null,
        SqlWriteFeedCursor? retainedDisplayed = null, Func<SqlWriteFeedPage, bool>? canReuseWindow = null, bool sealLinkedRead=false) =>
        OwnedProjectionCheckpoint.Capture(conn,tx,token,displayed,probeCursor,probeKinds,retainedDisplayed,canReuseWindow,sealLinkedRead);

    private const string EnabledSchema32KindsSql =
        "SELECT kind FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1";

    // Caller has already captured the fully guarded schema32 cursor in this
    // Snapshot. Read the small registered capability set once, independently
    // of native data readback needed to verify a previously confirmed COMMIT.
    internal static IReadOnlySet<string> ReadEnabledSchema32Kinds(SqlConnection conn, SqlTransaction tx,
        CancellationToken token)
    {
        RequireSnapshot(conn, tx);
        using var cmd = new SqlCommand(EnabledSchema32KindsSql, conn, tx);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        return DecodeEnabledSchema32Kinds(reader, token);
    }

    // One command in the caller's Snapshot: first the unchanged admission guard,
    // then (only on admission) the exact enabled set. No cached permissions.
    private static IReadOnlySet<string>? ReadAdmittedSchema32Kinds(SqlConnection conn, SqlTransaction tx,
        CancellationToken token)
    {
        RequireSnapshot(conn, tx);
        using var command = new SqlCommand { Connection = conn, Transaction = tx, CommandTimeout = 5 };
        command.CommandText = BindSchema32ReadAdmissionPacket(command);
        using var cancel = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        return DecodeSchema32AdmissionKinds(reader, token);
    }

    internal static string BindSchema32ReadAdmissionPacket(SqlCommand command) =>
        "DECLARE @readAdmission int = " + BindSchema32AdmissionExpression(command, 0, false) +
        "; SELECT @readAdmission; IF @readAdmission=1 BEGIN " + EnabledSchema32KindsSql + "; END;";

    internal static IReadOnlySet<string>? DecodeSchema32AdmissionKinds(DbDataReader reader, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var admitted = reader.Read() && reader.GetValue(0) is int flags && flags == 1;
        token.ThrowIfCancellationRequested();
        if (reader.Read() || reader.NextResult() != admitted)
            throw new InvalidDataException("Unexpected schema32 admission result.");
        token.ThrowIfCancellationRequested();
        return admitted ? DecodeEnabledSchema32Kinds(reader, token) : null;
    }

    private static IReadOnlySet<string> DecodeEnabledSchema32Kinds(DbDataReader reader, CancellationToken token)
    {
        var enabled = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (!enabled.Add(reader.GetString(0)))
                throw new InvalidDataException("Duplicate enabled adapter kind.");
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected enabled adapter result.");
        token.ThrowIfCancellationRequested();
        return enabled;
    }

    // Require each projected field's reviewed kind. Unknown enabled kinds
    // invalidate this narrow fixture view, even on an empty feed page.
    internal static bool IsSchema32ProjectionAdmitted(SqlConnection conn, SqlTransaction tx,
        SqlPositionFeedFields fields, CancellationToken token)
    {
        if (fields == 0 || (fields & ~(SqlPositionFeedFields.All | SqlPositionFeedFields.ProcurementAll |
            SqlPositionFeedFields.ContractTotalsArticles)) != 0)
            throw new ArgumentOutOfRangeException(nameof(fields));
        return CheckSchema32Admission(conn, tx, fields, token);
    }

    // Full read-only projections need the same manifest and closed writer set,
    // but do not require one particular editable position field.
    internal static bool IsSchema32ReadAdmitted(SqlConnection conn, SqlTransaction tx, CancellationToken token) =>
        CheckSchema32Admission(conn, tx, 0, token);

    // Common guard for full read-only views. The displayed cursor identifies
    // the protocol/tracking generation, not a global lock on later commits.
    internal static SqlWriteFeedCursor CaptureSchema32ReadCursor(SqlConnection conn,SqlTransaction tx,
        CancellationToken token,SqlWriteFeedCursor? displayed=null)
    {
        return CaptureSchema32ReadCursor(conn, tx, token, displayed, out _);
    }

    internal static SqlWriteFeedCursor CaptureSchema32ReadCursor(SqlConnection conn, SqlTransaction tx,
        CancellationToken token, SqlWriteFeedCursor? displayed, out long minimum, SqlPositionFeedFields requiredFields = 0)
    {
        var current = CaptureSchema32Continuation(conn, tx, token, displayed, out minimum);
        // A field projection checks the same schema/runtime manifest AND its required adapters
        // in one statement. Do not query the unqualified manifest first in the same Snapshot.
        if (!(requiredFields == 0 ? IsSchema32ReadAdmitted(conn,tx,token) :
                IsSchema32ProjectionAdmitted(conn,tx,requiredFields,token)))
            throw new InvalidOperationException(Schema32ReadUnavailableMessage);
        return current;
    }

    // Strict fresh read, without the recovery/no-change path of the checkpoint.
    internal static (SqlWriteFeedCursor Cursor, IReadOnlySet<string> Kinds, long Minimum)
        CaptureSchema32ReadCursorAndKinds(SqlConnection conn, SqlTransaction tx, CancellationToken token,
            SqlWriteFeedCursor? displayed)
    {
        var cursor = CaptureSchema32Continuation(conn, tx, token, displayed, out var minimum);
        var kinds = ReadAdmittedSchema32Kinds(conn, tx, token) ??
            throw new InvalidOperationException(Schema32ReadUnavailableMessage);
        return (cursor, kinds, minimum);
    }

    private const string Schema32ReadUnavailableMessage = "S-01: недоступен согласованный снимок. Обновите данные.";

    private static SqlWriteFeedCursor CaptureSchema32Continuation(SqlConnection conn, SqlTransaction tx,
        CancellationToken token, SqlWriteFeedCursor? displayed, out long minimum)
    {
        var current = SqlWriteNotificationFeed.CaptureCursor(conn, tx, out minimum, token,
            requireCompleteGuardCoverage: true);
        if (displayed is not null && !current.IsCompletedContinuationOf(displayed))
            throw new InvalidOperationException(Schema32ReadUnavailableMessage);
        return current;
    }

    // Select the latest already accepted complete observation, never a cursor
    // from another generation or an unfinished feed window.
    internal static SqlWriteFeedCursor? RequireRecoveryBasis(SqlWriteFeedCursor? displayed, SqlWriteFeedCursor? observed)
    {
        if (displayed?.IsPartial == true || observed?.IsPartial == true)
            throw new SqlWriteDependencyException("Неполный курсор истории S-01.");
        if (displayed is null || observed?.IsCompletedContinuationOf(displayed) == true) return observed;
        if (observed is null || displayed.IsCompletedContinuationOf(observed)) return displayed;
        throw new SqlWriteDependencyException("Изменилось поколение истории S-01.");
    }

    // A cost tab can advance independently of its estimate parent. Neither
    // its newer display nor no-op observation retires the parent's history.
    internal static SqlWriteFeedCursor OldestDisplayed(SqlWriteFeedCursor parent,SqlWriteFeedCursor? cost)
    {
        _ = RequireRecoveryBasis(parent,cost); // preserve generation/partial refusal
        return cost is not null && cost.Version<parent.Version?cost:parent;
    }

    internal static bool IsExpiredDisplayedHistory(SqlWriteFeedCursor current,SqlWriteFeedCursor? displayed,long minimum) =>
        displayed is not null && current.IsCompletedContinuationOf(displayed) && displayed.Version<minimum;

    // A strict displayed cursor can still authorize a full read after retention
    // cleanup. It cannot authorize carrying the old local history forward.
    internal static bool CannotRetainHistory(SqlWriteFeedCursor current, SqlWriteFeedCursor? previous, long minimum) =>
        previous is not null && (!current.IsCompletedContinuationOf(previous) || previous.Version < minimum);

    // Procurement already checks projection admission during both a full Snapshot and a
    // complete feed refresh. Carry the optional registration out of that same SELECT.
    internal static bool ReadSchema32BuyAdmission(SqlConnection conn, SqlTransaction tx, CancellationToken token,
        out bool firstReceiptRegistered, out bool nextReceiptRegistered, out bool thirdReceiptRegistered)
    {
        var flags = ReadSchema32AdmissionFlags(conn, tx, SqlPositionFeedFields.ProcurementAll, token, includeFirstReceipt: true);
        firstReceiptRegistered = (flags & 3) == 3;
        nextReceiptRegistered = (flags & 7) == 7;
        thirdReceiptRegistered = (flags & 15) == 15;
        return (flags & 1) != 0;
    }

    private static bool CheckSchema32Admission(SqlConnection conn, SqlTransaction tx,
        SqlPositionFeedFields fields, CancellationToken token) =>
        ReadSchema32AdmissionFlags(conn, tx, fields, token) == 1;

    private static int ReadSchema32AdmissionFlags(SqlConnection conn, SqlTransaction tx,
        SqlPositionFeedFields fields, CancellationToken token, bool includeFirstReceipt = false)
    {
        RequireSnapshot(conn, tx);
        using var command = new SqlCommand { Connection = conn, Transaction = tx, CommandTimeout = 5 };
        command.CommandText = "SELECT " + BindSchema32AdmissionExpression(command, fields, includeFirstReceipt) + ";";
        using var cancellation = SqlReadCancellation.Register(command, token);
        return SqlReadCancellation.Scalar(command, token) is int flags ? flags : 0;
    }

    private static string BindSchema32AdmissionExpression(SqlCommand command, SqlPositionFeedFields fields,
        bool includeFirstReceipt)
    {
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command);
        var expression = "CASE WHEN (" + SqlWriteProtocolAdmission.Fixture32SchemaPredicate +
            ") AND (@needNote=0 OR EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@note AND protocol_version=2 AND enabled=1))" +
            " AND (@needNumeric=0 OR EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@numeric AND protocol_version=2 AND enabled=1))" +
            " AND (@needProcurement=0 OR EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@procurement AND protocol_version=2 AND enabled=1))" +
            " AND (@needArticles=0 OR EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@articles AND protocol_version=2 AND enabled=1))" +
            " AND " + manifest + " THEN 1 ELSE 0 END";
        if (includeFirstReceipt)
            expression += " + CASE WHEN " + SqlServerProcurement.OwnedFirstReceipt.BindEnabledPredicate(command) +
                " THEN 2 ELSE 0 END + CASE WHEN " + SqlServerProcurement.OwnedFirstReceipt.BindNextEnabledPredicate(command) +
                " THEN 4 ELSE 0 END + CASE WHEN " + SqlServerProcurement.OwnedFirstReceipt.BindThirdEnabledPredicate(command) +
                " THEN 8 ELSE 0 END";
        command.Parameters.Add("@note", SqlDbType.NVarChar, 64).Value = SqlSchema32NoteCommand.CommandKind;
        command.Parameters.Add("@numeric", SqlDbType.NVarChar, 64).Value = SqlPurchasePriceKeyCommand.FixtureKind;
        command.Parameters.Add("@needNote", SqlDbType.Bit).Value = (fields & SqlPositionFeedFields.Note) != 0;
        command.Parameters.Add("@needNumeric", SqlDbType.Bit).Value = (fields & SqlPositionFeedFields.Numeric) != 0;
        command.Parameters.Add("@procurement", SqlDbType.NVarChar, 64).Value = SqlProcurementFieldCommand.FixtureKind;
        command.Parameters.Add("@articles", SqlDbType.NVarChar, 64).Value = SqlTotalsArticleCommand.FixtureKind;
        command.Parameters.Add("@needProcurement", SqlDbType.Bit).Value = (fields & SqlPositionFeedFields.ProcurementAll) != 0;
        command.Parameters.Add("@needArticles", SqlDbType.Bit).Value = (fields & SqlPositionFeedFields.ContractTotalsArticles) != 0;
        return expression;
    }
}

/// <summary>Exact initial note/numeric originals and notification watermark from one
/// caller-owned read-only Snapshot. Not a complete document or financial projection.
/// Publish only after successful transaction completion.</summary>
public sealed class SqlPositionFeedBootstrap
{
    public SqlNoteFeedView View { get; }
    public SqlWriteFeedCursor Cursor { get; }
    public IReadOnlyList<SqlNoteWriteBaseline> Notes { get; }
    public IReadOnlyList<SqlPurchasePriceOriginal> NumericOriginals { get; }

    private SqlPositionFeedBootstrap(SqlNoteFeedView view, SqlWriteFeedCursor cursor,
        IReadOnlyList<SqlNoteWriteBaseline> notes, IReadOnlyList<SqlPurchasePriceOriginal> numbers)
    { View = view; Cursor = cursor; Notes = notes; NumericOriginals = numbers; }

    internal static long[] ValidateSelection(long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => SqlFeedSnapshot.ValidateSelection(contractId, positions, fields, SqlPositionFeedFields.All);

    public static SqlPositionFeedBootstrap Capture(SqlConnection conn, SqlTransaction tx,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => CaptureCore(conn, tx, contractId, ValidateSelection(contractId, positions, fields), fields, default);

    private static SqlPositionFeedBootstrap CaptureCore(SqlConnection conn, SqlTransaction tx,
        long contractId, long[] ids, SqlPositionFeedFields fields, CancellationToken token,
        bool requireCompleteGuardCoverage = false, bool schema32Fixture = false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        token.ThrowIfCancellationRequested();
        // Capture cursor FIRST, never combine a fresh watermark with a stale display.
        var cursor = SqlWriteNotificationFeed.CaptureCursor(conn, tx, token, requireCompleteGuardCoverage);
        token.ThrowIfCancellationRequested();
        if (ids.Length == 0)
            return new(new SqlNoteFeedView(contractId, ids, fields), cursor, [], []);
        var notes = new List<SqlNoteWriteBaseline>();
        var numbers = new List<SqlPurchasePriceOriginal>();
        var budget = new SqlFeedProjectionBudget();
        var numericGroups = System.Numerics.BitOperations.PopCount((uint)(fields & SqlPositionFeedFields.Numeric));
        foreach (var batch in SqlFeedSnapshot.Batches(ids, fields))
        {
            token.ThrowIfCancellationRequested();
            var result = SqlPositionFeedProjection.Read(conn, tx, contractId,
                batch.Select(id => (id, fields)).ToArray(), token, budget, schema32Fixture);
            var noteCount = (fields & SqlPositionFeedFields.Note) != 0 ? batch.Count : 0;
            if (result.Notes.Count != noteCount || result.Numbers.Count != batch.Count * numericGroups ||
                result.Notes.Any(o => o.ProtocolEpoch != cursor.ProtocolEpoch) ||
                result.Numbers.Any(o => o.ProtocolEpoch != cursor.ProtocolEpoch))
                throw new SqlWriteDependencyException("Position bootstrap projection or epoch changed.");
            notes.AddRange(result.Notes);
            numbers.AddRange(result.Numbers);
        }
        token.ThrowIfCancellationRequested();
        return new(new SqlNoteFeedView(contractId, ids, fields), cursor, notes.AsReadOnly(), numbers.AsReadOnly());
    }

    // The isolated WPF owner binds provenance, adapter admission, originals
    // and complete guard coverage to the SAME Snapshot before accepting input.
    internal static Task<SqlPositionFeedBootstrap> CaptureOwnedNotesAsync(string connectionString,
        string nonce, long contractId, IEnumerable<long> positions, CancellationToken token)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, nonce);
        var ids = ValidateLargeSelection(contractId, positions, SqlPositionFeedFields.Note);
        if (ids.Length == 0) throw new ArgumentException("Select displayed notes.", nameof(positions));
        return SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) =>
        {
            using var cmd = new SqlCommand("SELECT CASE WHEN " + SqlWriteClientAdmission.ScopedIdentityPredicate +
                " AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=N'position_note' " +
                "AND protocol_version=2 AND enabled=1) THEN 1 ELSE 0 END;", conn, tx) { CommandTimeout = 5 };
            cmd.Parameters.Add("@nonce", SqlDbType.NVarChar, 40).Value = nonce;
            using var cancellation = SqlReadCancellation.Register(cmd, ct);
            if (!Equals(cmd.ExecuteScalar(), 1))
                throw new InvalidOperationException("Owned fixture or note adapter admission mismatch.");
            ct.ThrowIfCancellationRequested();
            return CaptureCore(conn, tx, contractId, ids, SqlPositionFeedFields.Note, ct,
                requireCompleteGuardCoverage: true);
        }, token);
    }

    // Both owned fixture views reuse the same projection, text budget and
    // cursor capture as the ordinary reader; no separate notification loop.
    internal static Task<SqlPositionFeedBootstrap> CaptureOwnedSchema32NotesAsync(string connectionString,
        string nonce, long contractId, IEnumerable<long> positions, CancellationToken token = default) =>
        CaptureOwnedSchema32Async(connectionString, nonce, contractId, positions, SqlPositionFeedFields.Note, token);

    internal static Task<SqlPositionFeedBootstrap> CaptureOwnedSchema32Async(string connectionString,
        string nonce, long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields, CancellationToken token = default)
    {
        var ids = ValidateLargeSelection(contractId, positions, fields);
        if (ids.Length == 0) throw new ArgumentException("Select displayed positions.", nameof(positions));
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            if (!SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, fields, ct))
                throw new InvalidOperationException("Schema32 position fixture admission changed.");
            return CaptureCore(conn, tx, contractId, ids, fields, ct,
                requireCompleteGuardCoverage: true, schema32Fixture: true);
        }, token);
    }

    /// <summary>Explicit large narrow projection, at most 2500 selected rows.
    /// All batches share one Snapshot, cursor and cumulative text budget.
    /// No intermediate publication or independent per-batch cursor is allowed.</summary>
    public static SqlPositionFeedBootstrap CaptureLarge(SqlConnection conn, SqlTransaction tx,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => CaptureCore(conn, tx, contractId, ValidateLargeSelection(contractId, positions, fields), fields, default);

    internal static long[] ValidateLargeSelection(long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields)
        => SqlFeedSnapshot.ValidateSelection(contractId, positions, fields, SqlPositionFeedFields.All, large: true);

    public static Task<SqlPositionFeedBootstrap> CaptureLargeAsync(string connectionString,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields, CancellationToken token = default)
    {
        var ids = ValidateLargeSelection(contractId, positions, fields);
        return SqlFeedSnapshot.RunAsync(connectionString,
            (conn, tx, ct) => CaptureCore(conn, tx, contractId, ids, fields, ct), token);
    }

    public static Task<SqlPositionFeedBootstrap> CaptureAsync(string connectionString,
        long contractId, IEnumerable<long> positions, SqlPositionFeedFields fields, CancellationToken token = default)
    {
        var ids = ValidateSelection(contractId, positions, fields);
        return SqlFeedSnapshot.RunAsync(connectionString,
            (conn, tx, ct) => CaptureCore(conn, tx, contractId, ids, fields, ct), token);
    }
}

using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Transactional observations, never a COMMIT ACK. Values also match the journal's outcome markers.
public enum SqlWriteJournalState { NotRecorded = 0, Recorded = 1, Fenced = 2 }
public sealed record SqlWriteJournalResult
{
    public SqlWriteJournalState State { get; }
    public SqlWriteReceipt? Receipt { get; }
    private SqlWriteJournalResult(SqlWriteJournalState state, SqlWriteReceipt? receipt) { State = state; Receipt = receipt; }
    internal static SqlWriteJournalResult Missing() => new(SqlWriteJournalState.NotRecorded, null);
    internal static SqlWriteJournalResult Fenced() => new(SqlWriteJournalState.Fenced, null);
    internal static SqlWriteJournalResult Recorded(SqlWriteReceipt receipt) => new(SqlWriteJournalState.Recorded, receipt);
}

/// <summary>
/// Stores a receipt inside the caller's mutation transaction. Does not create/migrate its table or publish success.
/// Absence never permits a blind retry: fence an unrecorded operation and confirm that fence's COMMIT first.
/// Every writer must check the same operation journal under its lock before mutating data.
/// No receipt cleanup, transaction orchestration or automatic retry is provided.
/// </summary>
public static class SqlWriteReceiptStore
{
    private const string RequireOperationLock = "IF ISNULL(APPLOCK_MODE(N'public',@journalOperationResource,N'Transaction'),N'NoLock')<>N'Exclusive' " +
        "THROW 51002,'Exclusive operation lock required',1; ";

    public static SqlWriteJournalResult Lookup(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        using var command = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        AppendLookup(command, intent);
        SqlRuntimeAdmission.PrependJournalIdentity(command);
        using var reader = command.ExecuteReader(CommandBehavior.SequentialAccess);
        var result = ReadLookup(reader, intent);
        if (reader.NextResult()) throw new InvalidDataException("Unexpected journal lookup result.");
        return result;
    }

    private const string LookupProjection = RequireOperationLock +
        "SELECT client_session_id,request_hash,receipt_version,outcome,DATALENGTH(receipt) AS receipt_length," +
        // Retain the native length for strict validation, but never transfer an oversized LOB.
        "CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND @maxReceiptBytes THEN receipt END AS receipt_payload," +
        // Only a bounded digest crosses the connection, and only for an existing row.
        "DATALENGTH(notification) AS notification_length," +
        "CASE WHEN DATALENGTH(notification) BETWEEN 1 AND @maxReceiptBytes " +
        "THEN HASHBYTES('SHA2_256',notification) END AS notification_hash ";

    internal static string LookupSql => LookupProjection +
        "FROM dbo.gmc_write_operations WHERE operation_id=@operation; ";

    // An ordinary forward KP copy uses Serializable for its native business
    // graph. Its prior terminal lookup is already under the exact exclusive
    // operation and shared protocol locks. A missing GUID must not hold a
    // journal index gap while acquisition of an unrelated business lock waits.
    // READCOMMITTEDLOCK is only this SELECT, never the business transaction.
    // Immutable terminal rows, unique PK, exact lock and decoder stay intact.
    internal static string LookupSqlForExactCopy(SqlKpCopyCommand copy, SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(copy);
        if (!copy.OwnsIntent(intent)) throw new ArgumentException("Exact KP copy journal intent required.", nameof(intent));
        return copy.IsOrdinaryIndependentReceiptCopy ? LookupProjection +
            "FROM dbo.gmc_write_operations WITH (READCOMMITTEDLOCK) WHERE operation_id=@operation; " : LookupSql;
    }

    internal static void AppendLookup(SqlCommand command, SqlWriteIntent intent, SqlKpCopyCommand? kpCopy = null)
    {
        Validate(command.Connection!, command.Transaction!, intent, kpCopy);
        if (kpCopy is null) BindLookup(command, intent);
        else BindLookupCore(command, intent, LookupSqlForExactCopy(kpCopy, intent));
    }

    // Same exact binding used by the standalone and combined lookup.
    // Keep @resourceN exclusively for ordered scope keys.
    internal static void BindLookup(SqlCommand command, SqlWriteIntent intent) =>
        BindLookupCore(command, intent, LookupSql);

    private static void BindLookupCore(SqlCommand command, SqlWriteIntent intent, string lookupSql)
    {
        AddOperationParameters(command, intent);
        command.Parameters.Add("@maxReceiptBytes", SqlDbType.Int).Value = SqlWriteReceiptCodec.MaxPayloadBytes;
        command.CommandText += lookupSql;
    }

    internal static SqlWriteJournalResult ReadLookup(System.Data.Common.DbDataReader reader, SqlWriteIntent intent,
        Action? noMatchingTerminalObserved = null)
    {
        // An empty unrelated/malformed result is not proof of journal absence.
        // Validate the fixed SELECT shape before trusting Read=false.
        if (reader.FieldCount != 8 || reader.GetName(0) != "client_session_id" ||
            reader.GetName(1) != "request_hash" || reader.GetName(2) != "receipt_version" ||
            reader.GetName(3) != "outcome" || reader.GetName(4) != "receipt_length" ||
            reader.GetName(5) != "receipt_payload" || reader.GetName(6) != "notification_length" ||
            reader.GetName(7) != "notification_hash" || reader.GetFieldType(0) != typeof(Guid) ||
            reader.GetFieldType(1) != typeof(byte[]) || reader.GetFieldType(2) != typeof(int) ||
            reader.GetFieldType(3) != typeof(byte) || reader.GetFieldType(4) != typeof(long) ||
            reader.GetFieldType(5) != typeof(byte[]) || reader.GetFieldType(6) != typeof(long) ||
            reader.GetFieldType(7) != typeof(byte[]))
            throw new InvalidDataException("Invalid operation journal result shape.");
        if (!reader.Read())
        {
            noMatchingTerminalObserved?.Invoke();
            return SqlWriteJournalResult.Missing();
        }
        // Read both identity fields successfully before certifying a foreign
        // operation. A malformed or interrupted read leaves the outcome unknown.
        var session = reader.GetGuid(0);
        var hash = (byte[])reader.GetValue(1);
        if (session == Guid.Empty || hash.Length != 32)
            throw new InvalidDataException("Invalid journal request identity.");
        if (session != intent.ClientSessionId ||
            !hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)))
        {
            // A foreign first row is only conclusive when the unique-key
            // result actually ends. Never certify rejection on a duplicate
            // or an interrupted read of a possibly matching terminal row.
            if (reader.Read()) throw new InvalidDataException("Duplicate terminal operation evidence.");
            noMatchingTerminalObserved?.Invoke();
            throw new InvalidDataException("Operation ID belongs to another request/session or receipt version.");
        }
        // A matching terminal row leaves the prior outcome unknown until its
        // evidence is decoded and the caller confirms its transaction.
        if (reader.GetInt32(2) != SqlWriteReceiptCodec.Version)
            throw new InvalidDataException("Operation ID belongs to another request/session or receipt version.");
        var outcome = reader.GetByte(3);
        if (outcome == 2)
        {
            if (!reader.IsDBNull(4) || !reader.IsDBNull(5) || !reader.IsDBNull(6) || !reader.IsDBNull(7))
                throw new InvalidDataException("Invalid aborted-operation payload.");
            if (reader.Read()) throw new InvalidDataException("Duplicate terminal operation evidence.");
            return SqlWriteJournalResult.Fenced();
        }
        if (outcome != 1 || reader.IsDBNull(4)) throw new InvalidDataException("Unknown operation outcome.");
        var length = reader.GetInt64(4);
        if (length is < 1 or > SqlWriteReceiptCodec.MaxPayloadBytes) throw new InvalidDataException("Invalid receipt payload length.");
        if (reader.IsDBNull(5)) throw new InvalidDataException("Missing receipt payload.");
        var payload = new byte[checked((int)length)];
        if (reader.GetBytes(5, 0, payload, 0, payload.Length) != length) throw new EndOfStreamException("Truncated SQL receipt.");
        if (reader.IsDBNull(6)) throw new InvalidDataException("Missing terminal notification length.");
        var notificationLength = reader.GetInt64(6);
        if (notificationLength is < 1 or > SqlWriteReceiptCodec.MaxPayloadBytes || reader.IsDBNull(7))
            throw new InvalidDataException("Invalid terminal notification budget.");
        var notificationHash = (byte[])reader.GetValue(7);
        if (notificationHash.Length != 32)
            throw new InvalidDataException("Invalid terminal notification hash.");
        if (reader.Read()) throw new InvalidDataException("Duplicate terminal operation evidence.");
        var receipt = SqlWriteReceiptCodec.Decode(payload, intent);
        // Verify the canonical invalidation of this exact receipt and epoch.
        // No repair/replay of a matching terminal row on evidence failure.
        var expectedHash = SqlWriteNotificationCodec.Digest(receipt, intent.ProtocolEpoch, out var expectedLength);
        if (notificationLength != expectedLength ||
            !CryptographicOperations.FixedTimeEquals(notificationHash, expectedHash))
            throw new InvalidDataException("Terminal notification differs from the recorded receipt.");
        return SqlWriteJournalResult.Recorded(receipt);
    }

    public static void Record(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent, SqlWriteReceipt receipt)
    {
        Validate(connection, transaction, intent);
        RecordExact(connection, transaction, intent, receipt);
    }

    internal static void RecordKpCopy(SqlConnection connection, SqlTransaction transaction, SqlKpCopyCommand kpCopy,
        SqlWriteReceipt receipt)
    {
        if (transaction.IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("The exact KP copy transaction is required.");
        Validate(connection, transaction, kpCopy.Intent, kpCopy);
        RecordExact(connection, transaction, kpCopy.Intent, receipt);
    }

    private static void RecordExact(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent,
        SqlWriteReceipt receipt)
    {
        using var timing = StartupTrace.LiveMeasure("s01_sql_journal_record");
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.OperationId != intent.OperationId || receipt.ClientSessionId != intent.ClientSessionId ||
            receipt.RequestFingerprint != intent.RequestFingerprint)
            throw new InvalidOperationException("Receipt does not belong to this submitted intent.");
        var generatedIdentity = receipt.GeneratedIdentity;
        if (generatedIdentity is not null) SqlWriteGeneratedIds.RequirePayloadSize(generatedIdentity.Length);
        InsertTerminal(connection, transaction, intent, SqlWriteReceiptCodec.Encode(receipt),
            SqlWriteNotificationCodec.Encode(receipt, intent.ProtocolEpoch), generatedIdentity);
    }

    /// <summary>
    /// Fences a never-recorded operation against any delayed writer that obeys Lookup-before-mutation.
    /// Result remains transactional; caller must receive COMMIT ACK/reconcile before publishing Aborted.
    /// A committed receipt is returned unchanged. Repeating this method is safe under the operation lock.
    /// </summary>
    public static SqlWriteJournalResult FenceIfUnrecorded(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        var found = Lookup(connection, transaction, intent);
        if (found.State != SqlWriteJournalState.NotRecorded) return found;
        return FenceKnownMissing(connection, transaction, intent);
    }

    // Only after absence was read under this same transaction's exclusive operation lock.
    // The insert still checks the lock and the primary key; an existing row cannot be overwritten.
    internal static SqlWriteJournalResult FenceKnownMissing(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        Validate(connection, transaction, intent);
        InsertTerminal(connection, transaction, intent, null, null);
        return SqlWriteJournalResult.Fenced();
    }

    // Require exact bytes after the INSERT, not only the affected-row count
    // (an INSTEAD OF/AFTER trigger could change the persisted evidence).
    // Compare on SQL Server using the already bound payloads: no LOB readback,
    // extra provider command, or new transaction.
    private const string VerifyTerminal = """
        IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_operations
            WHERE operation_id=@operation AND client_session_id=@session
              AND request_hash=@hash AND receipt_version=@version AND outcome=@outcome
              AND ((receipt IS NULL AND @receipt IS NULL) OR
                   (DATALENGTH(receipt)=DATALENGTH(@receipt) AND receipt=@receipt))
              AND ((notification IS NULL AND @notification IS NULL) OR
                   (DATALENGTH(notification)=DATALENGTH(@notification) AND notification=@notification)))
            THROW 51009,'Persisted operation evidence differs from the submitted terminal result',1;
        """;

    // One terminal INSERT for both confirmed business evidence and fences.
    // No update, retry or commit; verify the exact persisted journal row
    // under the operation lock, independent of session NOCOUNT.
    private static void InsertTerminal(SqlConnection connection, SqlTransaction transaction,
        SqlWriteIntent intent, byte[]? receipt, byte[]? notification, byte[]? generatedIdentity = null)
    {
        using var timing = StartupTrace.LiveMeasure("s01_sql_journal_insert_verify");
        if ((receipt is null) != (notification is null))
            throw new InvalidOperationException("Receipt and notification must both be present or both absent.");
        // Older fixtures and v1-only operations never reference the optional column.
        if (generatedIdentity is not null && receipt is null)
            throw new InvalidOperationException("Generated identity requires an applied receipt.");
        using var command = Command(connection, transaction, intent);
        var artifactColumn = generatedIdentity is null ? "" : ",generated_identity";
        var artifactValue = generatedIdentity is null ? "" : ",@generatedIdentity";
        command.CommandText = RequireOperationLock +
            (generatedIdentity is null ? "" : SqlWriteGeneratedIds.RequireFixtureColumnSql) + "INSERT dbo.gmc_write_operations " +
            "(operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification" + artifactColumn + ") " +
            "VALUES(@operation,@session,@hash,@version,@outcome,@receipt,@notification" + artifactValue + ")";
        BindTerminal(command,intent,receipt,notification);
        var verification = VerifyTerminal;
        if (generatedIdentity is not null)
        {
            command.Parameters.Add("@generatedIdentity", SqlDbType.VarBinary, -1).Value = generatedIdentity;
            verification += """
                IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_operations WHERE operation_id=@operation
                    AND DATALENGTH(generated_identity)=DATALENGTH(@generatedIdentity)
                    AND generated_identity=@generatedIdentity)
                    THROW 51009,'Persisted generated identity differs from the submitted terminal result',1;
                """;
        }
        SqlRuntimeAdmission.PrependJournalIdentity(command);
        if (SqlDmlCount.Execute(command, verification) != 1)
            throw new DBConcurrencyException("Terminal SQL journal insert did not persist exactly one row.");
    }

    // Assertion on an already acknowledged immutable operation, not a lookup
    // of an unknown outcome. Never returns evidence, inserts a fence, or takes
    // a previous operation's lock out of the executor's canonical order.
    internal static void RequireAcknowledgedArticle(SqlConnection connection, SqlTransaction transaction, SqlTotalsArticle article,
        SqlTotalsArticleCommand first, SqlWriteReceipt ack,bool companyHeaderProof=false)
    {
        var intent = first.Intent;
        if (SqlTotalsArticlePolicy.RepeatLink(article) is null ||
            !first.IsIndependentArticle(SqlTotalsArticlePolicy.Column(article)) &&
            (!companyHeaderProof || !first.CanReadOwnArticle(SqlTotalsArticlePolicy.Column(article))) ||
            first.RequiresParentSeriesProof && first.DirectArticleAcknowledgement() is null ||
            ack.OperationId != intent.OperationId || ack.ClientSessionId != intent.ClientSessionId ||
            ack.RequestFingerprint != intent.RequestFingerprint || ack.GeneratedIdentity is not null)
            throw new SqlWriteDependencyException("Нет точной квитанции предыдущего ввода статьи.");
        Validate(connection,transaction,intent);
        using var command = Command(connection,transaction,intent);
        BindTerminal(command,intent,SqlWriteReceiptCodec.Encode(ack),SqlWriteNotificationCodec.Encode(ack,intent.ProtocolEpoch));
        command.CommandText = VerifyTerminal;
        SqlRuntimeAdmission.PrependJournalIdentity(command);
        command.ExecuteNonQuery();
    }

    private static void BindTerminal(SqlCommand command, SqlWriteIntent intent, byte[]? receipt, byte[]? notification)
    {
        command.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = intent.ClientSessionId;
        command.Parameters.Add("@hash", SqlDbType.Binary, 32).Value = Convert.FromHexString(intent.RequestFingerprint);
        command.Parameters.Add("@version", SqlDbType.Int).Value = SqlWriteReceiptCodec.Version;
        command.Parameters.Add("@outcome", SqlDbType.TinyInt).Value = (byte)(receipt is null ? 2 : 1);
        command.Parameters.Add("@receipt", SqlDbType.VarBinary, -1).Value = (object?)receipt ?? DBNull.Value;
        command.Parameters.Add("@notification", SqlDbType.VarBinary, -1).Value = (object?)notification ?? DBNull.Value;
    }

    private static SqlCommand Command(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        var command = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        AddOperationParameters(command, intent);
        return command;
    }

    private static void AddOperationParameters(SqlCommand command, SqlWriteIntent intent)
    {
        command.Parameters.Add("@journalOperationResource", SqlDbType.NVarChar, 255).Value = SqlWriteScopeKey.ForOperation(intent.OperationId).Resource;
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = intent.OperationId;
    }

    private static void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent,
        SqlKpCopyCommand? kpCopy = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(intent);
        intent.RequireDurableTargets();
        if (!ReferenceEquals(transaction.Connection, connection)) throw new InvalidOperationException("Active caller transaction required.");
        if (transaction.IsolationLevel != IsolationLevel.ReadCommitted &&
            (kpCopy is null || transaction.IsolationLevel != IsolationLevel.Serializable || !kpCopy.OwnsIntent(intent)))
            throw new InvalidOperationException("Journal reconciliation requires READ COMMITTED, never a stale Snapshot transaction.");
        SqlWriteClientAdmission.RequireScopedPilot(connection);
    }
}

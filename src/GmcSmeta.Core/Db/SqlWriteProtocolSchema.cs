namespace GmcSmeta.Core.Db;

/// <summary>
/// Reviewable protocol schema/guard templates. Nothing here executes DDL or authorizes migration.
/// Fixtures use their original installer; existing schema32 test databases have a separately authorized
/// GUID-pinned SqlRuntimeInstaller. Production rollout still requires its own approved migration/runbook.
/// </summary>
public static class SqlWriteProtocolSchema
{
    public const int Version = 2;
    internal const string BusinessGuardGeneration = "GMC_SQL_WRITE_GUARD_V2_BARRIER1";
    public const string BusinessTablePredicate = "t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id)=N'dbo' " +
        "AND t.name NOT IN (N'gmc_write_protocol',N'gmc_write_guard_manifest',N'gmc_write_adapters',N'gmc_write_operations',N'__pilot_provenance',N'gmc_write_runtime',N'gmc_write_runtime_principals')";

    public const string MetadataDdl = """
        CREATE TABLE dbo.gmc_write_protocol(
          id int NOT NULL PRIMARY KEY CHECK(id=1), protocol_version int NOT NULL, epoch uniqueidentifier NOT NULL,
          journal_table_object_id int NOT NULL,journal_tracking_begin_version bigint NOT NULL);
        CREATE TABLE dbo.gmc_write_guard_manifest(
          table_object_id int NOT NULL PRIMARY KEY, trigger_object_id int NOT NULL, definition_hash binary(32) NOT NULL);
        CREATE TABLE dbo.gmc_write_adapters(
          kind nvarchar(64) NOT NULL PRIMARY KEY, protocol_version int NOT NULL, enabled bit NOT NULL);
        """;

    // Same minimum as the reviewed schema installer. Recheck inside the
    // existing admission batch: a restored fixture or changed compatibility
    // level must not inherit the previous client's admission.
    internal const string RuntimeEnvironmentPredicate =
        "ISNULL(TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')),0)>=13 AND " +
        "EXISTS(SELECT 1 FROM sys.databases d WHERE d.database_id=DB_ID() " +
        "AND d.compatibility_level>=130 AND d.snapshot_isolation_state=1 AND d.is_read_only=0)";

    public const string ActiveTrackingPredicate = "(" + RuntimeEnvironmentPredicate +
        " AND EXISTS(SELECT 1 FROM dbo.gmc_write_protocol tracking_p " +
        "JOIN sys.change_tracking_tables tracking_ct ON tracking_ct.object_id=tracking_p.journal_table_object_id " +
        "AND tracking_ct.begin_version=tracking_p.journal_tracking_begin_version " +
        "WHERE tracking_p.id=1 AND tracking_p.protocol_version=2 " +
        "AND tracking_p.epoch<>CONVERT(uniqueidentifier,N'00000000-0000-0000-0000-000000000000') " +
        "AND tracking_p.journal_table_object_id=OBJECT_ID(N'dbo.gmc_write_operations')))";

    public const string ProtectedTablePredicate = "(" + BusinessTablePredicate +
        " OR (t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id)=N'dbo' AND t.name=N'gmc_write_operations'))";

    public const string JournalDdl = """
        CREATE TABLE dbo.gmc_write_operations(
          operation_id uniqueidentifier NOT NULL PRIMARY KEY,client_session_id uniqueidentifier NOT NULL,
          request_hash binary(32) NOT NULL,receipt_version int NOT NULL,outcome tinyint NOT NULL,
          receipt varbinary(max) NULL,notification varbinary(max) NULL,
          created_at datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
          CHECK ((outcome=1 AND receipt IS NOT NULL AND notification IS NOT NULL) OR
                 (outcome=2 AND receipt IS NULL AND notification IS NULL)));
        """;

    public static string JournalGuardDdl(int tableObjectId) =>
        "CREATE TRIGGER dbo.[" + TriggerName(tableObjectId) + "] ON dbo.gmc_write_operations AFTER UPDATE,DELETE AS " +
        "BEGIN SET NOCOUNT ON; THROW 51008,'Operation evidence is immutable within its epoch',1; END;";

    public static string TriggerName(int tableObjectId)
    {
        if (tableObjectId <= 0) throw new ArgumentOutOfRangeException(nameof(tableObjectId));
        return "gmc_v2_guard_" + tableObjectId.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string GuardDdl(string tableName, int tableObjectId)
    {
        if (string.IsNullOrEmpty(tableName) || tableName.Length > 128) throw new ArgumentException("Invalid table name.", nameof(tableName));
        var trigger = TriggerName(tableObjectId);
        return "CREATE TRIGGER dbo.[" + trigger + "] ON dbo.[" + tableName.Replace("]", "]]") + "] AFTER INSERT,UPDATE,DELETE AS\n" +
            $"""
            BEGIN
              SET NOCOUNT ON;
              -- {BusinessGuardGeneration}: no permission claim is inferred from this client protocol context.
              DECLARE @op uniqueidentifier=TRY_CONVERT(uniqueidentifier,SESSION_CONTEXT(N'GMC.SqlWrite.Operation')),
                @epoch uniqueidentifier=TRY_CONVERT(uniqueidentifier,SESSION_CONTEXT(N'GMC.SqlWrite.Epoch')),
                @session uniqueidentifier=TRY_CONVERT(uniqueidentifier,SESSION_CONTEXT(N'GMC.SqlWrite.Session')),
                @kind nvarchar(64)=TRY_CONVERT(nvarchar(64),SESSION_CONTEXT(N'GMC.SqlWrite.Kind'));
              IF ISNULL(TRY_CONVERT(int,SESSION_CONTEXT(N'GMC.SqlWrite.Protocol')),0)<>2
                OR @op IS NULL OR @session IS NULL OR @kind IS NULL
                OR NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND protocol_version=2 AND epoch=@epoch)
                THROW 51005,'SQL write protocol upgrade required',1;
              -- The exclusive freeze barrier must cover every business DML, not merely executor entry.
              IF ISNULL(APPLOCK_MODE(N'public',N'{SqlWriteScopeKey.ForProtocol().Resource}',N'Transaction'),N'NoLock')<>N'Shared'
                OR NOT EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1)
                THROW 51005,'Missing shared protocol admission or disabled adapter',1;
              DECLARE @resource nvarchar(255)=N'GMC.SqlWrite.v2/00Operation/'+LOWER(REPLACE(CONVERT(nvarchar(36),@op),N'-',N''));
              IF ISNULL(APPLOCK_MODE(N'public',@resource,N'Transaction'),N'NoLock')<>N'Exclusive'
                OR EXISTS(SELECT 1 FROM dbo.gmc_write_operations WHERE operation_id=@op)
                THROW 51005,'Missing operation ownership or terminal operation',1;
            END;
            """;
    }
}

namespace GmcSmeta.Core.Db;

/// <summary>
/// Reviewable protocol schema/guard templates. Nothing here executes DDL or authorizes migration.
/// Current installation is test-fixture-only; production rollout requires its own approved migration/runbook.
/// </summary>
public static class SqlWriteProtocolSchema
{
    public const int Version = 2;
    public const string BusinessTablePredicate = "t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id)=N'dbo' " +
        "AND t.name NOT IN (N'gmc_write_protocol',N'gmc_write_guard_manifest',N'gmc_write_adapters',N'gmc_write_operations',N'__pilot_provenance')";

    public const string MetadataDdl = """
        CREATE TABLE dbo.gmc_write_protocol(
          id int NOT NULL PRIMARY KEY CHECK(id=1), protocol_version int NOT NULL, epoch uniqueidentifier NOT NULL);
        CREATE TABLE dbo.gmc_write_guard_manifest(
          table_object_id int NOT NULL PRIMARY KEY, trigger_object_id int NOT NULL, definition_hash binary(32) NOT NULL);
        CREATE TABLE dbo.gmc_write_adapters(
          kind nvarchar(64) NOT NULL PRIMARY KEY, protocol_version int NOT NULL, enabled bit NOT NULL);
        """;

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
            """
            BEGIN
              SET NOCOUNT ON;
              -- GMC_SQL_WRITE_GUARD_V2: no permission claim is inferred from this client protocol context.
              DECLARE @op uniqueidentifier=TRY_CONVERT(uniqueidentifier,SESSION_CONTEXT(N'GMC.SqlWrite.Operation')),
                @epoch uniqueidentifier=TRY_CONVERT(uniqueidentifier,SESSION_CONTEXT(N'GMC.SqlWrite.Epoch')),
                @session uniqueidentifier=TRY_CONVERT(uniqueidentifier,SESSION_CONTEXT(N'GMC.SqlWrite.Session'));
              IF ISNULL(TRY_CONVERT(int,SESSION_CONTEXT(N'GMC.SqlWrite.Protocol')),0)<>2
                OR @op IS NULL OR @session IS NULL
                OR NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND protocol_version=2 AND epoch=@epoch)
                THROW 51005,'SQL write protocol upgrade required',1;
              DECLARE @resource nvarchar(255)=N'GMC.SqlWrite.v2/00Operation/'+LOWER(REPLACE(CONVERT(nvarchar(36),@op),N'-',N''));
              IF ISNULL(APPLOCK_MODE(N'public',@resource,N'Transaction'),N'NoLock')<>N'Exclusive'
                OR EXISTS(SELECT 1 FROM dbo.gmc_write_operations WHERE operation_id=@op)
                THROW 51005,'Missing operation ownership or terminal operation',1;
            END;
            """;
    }
}

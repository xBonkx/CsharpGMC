using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static class SqlWriteProtocolAdmission
{
    internal static void RequireEpoch(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        if (intent.ProtocolEpoch is not Guid epoch) throw new InvalidOperationException("Epoch-bound write intent required.");
        using var command = new SqlCommand("IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND protocol_version=2 AND epoch=@epoch) " +
            "THROW 51006,'Write protocol epoch mismatch',1", conn, tx);
        command.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
        command.ExecuteNonQuery();
    }

    internal static void Enter(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        if (intent.ProtocolEpoch is not Guid epoch) throw new InvalidOperationException("Epoch-bound write intent required.");
        using var command = new SqlCommand("""
            IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND protocol_version=2 AND epoch=@epoch)
              THROW 51006,'Write protocol epoch mismatch',1;
            IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1)
              THROW 51006,'Write adapter is not admitted',1;
            """ +
            "IF EXISTS(SELECT 1 FROM sys.tables t LEFT JOIN dbo.gmc_write_guard_manifest m ON m.table_object_id=t.object_id " +
            "LEFT JOIN sys.triggers tr ON tr.object_id=m.trigger_object_id AND tr.parent_id=t.object_id " +
            "WHERE " + SqlWriteProtocolSchema.BusinessTablePredicate +
            " AND (tr.object_id IS NULL OR tr.is_disabled=1 OR " +
            "ISNULL(HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(tr.object_id))),0x)<>m.definition_hash)) " +
            "THROW 51006,'Write guard coverage changed',1; " +
            """
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Protocol',@value=2;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Operation',@value=@operation;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Session',@value=@session;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Epoch',@value=@epoch;
            """, conn, tx);
        command.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
        command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = intent.OperationId;
        command.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = intent.ClientSessionId;
        command.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = intent.Kind;
        command.ExecuteNonQuery();
    }

    internal static void Clear(SqlConnection conn)
    {
        using var command = new SqlCommand("""
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Protocol',@value=NULL;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Operation',@value=NULL;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Session',@value=NULL;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Epoch',@value=NULL;
            """, conn) { CommandTimeout = 5 };
        command.ExecuteNonQuery();
    }
}

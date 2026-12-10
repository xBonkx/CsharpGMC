using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Mutation scope checked inside the caller's revision-locked transaction.</summary>
internal static class EstimateMutationScope
{
    internal static void RequireDocument(SqlConnection conn, SqlTransaction tx, long contractId, bool allowLocked)
    {
        using var cmd = new SqlCommand(
            "SELECT c.locked FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE c.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0 AND NOT " +
            SqlServerWorkspace.KpArchiveExistsForContractSql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        var locked = cmd.ExecuteScalar();
        if (locked is null or DBNull || (!allowLocked && Convert.ToBoolean(locked)))
            throw new DBConcurrencyException("Документ не найден, архивирован, подписан или является расчётным остатком.");
    }

    internal static bool SystemBelongs(SqlConnection conn, SqlTransaction tx, long contractId, long systemId)
    {
        using var cmd = new SqlCommand(
            "SELECT 1 FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE id=@id AND contract_id=@contract", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = systemId;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        return cmd.ExecuteScalar() is not null;
    }
}

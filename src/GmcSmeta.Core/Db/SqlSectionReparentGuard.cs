using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Reparenting changes financial grouping even when position.system_id stays put.
// Both protocols use this predicate inside their existing caller-owned transaction.
internal static class SqlSectionReparentGuard
{
    internal static bool HasProtectedLinks(SqlConnection conn, SqlTransaction tx, long contractId, long sectionId)
    {
        using var guard = new SqlCommand("""
            SELECT CASE WHEN
              EXISTS(SELECT 1 FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE stage_of=@contract)
              OR EXISTS(SELECT 1 FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE stage_sys_src=@section)
              OR EXISTS(SELECT 1 FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) WHERE p.system_id=@section AND (
                p.stage_src IS NOT NULL OR
                EXISTS(SELECT 1 FROM dbo.positions src WITH (HOLDLOCK) WHERE src.stage_src=p.id) OR
                EXISTS(SELECT 1 FROM dbo.act_lines a WITH (HOLDLOCK) WHERE a.position_id=p.id) OR
                EXISTS(SELECT 1 FROM dbo.procurement q WITH (HOLDLOCK) WHERE q.position_id=p.id) OR
                EXISTS(SELECT 1 FROM dbo.movements m WITH (HOLDLOCK) WHERE m.position_id=p.id) OR
                EXISTS(SELECT 1 FROM dbo.shipment_lines s WITH (HOLDLOCK) WHERE s.position_id=p.id)))
              THEN 1 ELSE 0 END;
            """, conn, tx);
        guard.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        guard.Parameters.Add("@section", SqlDbType.BigInt).Value = sectionId;
        return guard.ExecuteScalar() switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("Section dependency proof is missing.")
        };
    }
}

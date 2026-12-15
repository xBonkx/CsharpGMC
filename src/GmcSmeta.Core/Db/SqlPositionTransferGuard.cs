using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static class SqlPositionTransferGuard
{
    // Both staging shapes retain old_system, so the proof remains meaningful
    // after DML and audit triggers. A same-system reorder keeps its existing policy.
    private const string ScopedPredicate = """
        EXISTS(SELECT 1 FROM #scoped_transfer_input WHERE old_system<>next_system) AND (
          EXISTS(SELECT 1 FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE stage_of=@contract)
          OR EXISTS(SELECT 1 FROM dbo.positions child WITH (UPDLOCK,HOLDLOCK)
            JOIN #scoped_transfer_input owner ON child.parent_id=owner.id
            LEFT JOIN #scoped_transfer_input member ON member.id=child.id WHERE member.id IS NULL)
          OR EXISTS(SELECT 1 FROM #scoped_transfer_input v WHERE v.old_system<>v.next_system AND (
            EXISTS(SELECT 1 FROM dbo.positions src WITH (HOLDLOCK) WHERE src.stage_src=v.id) OR
            EXISTS(SELECT 1 FROM dbo.act_lines a WITH (HOLDLOCK) WHERE a.position_id=v.id) OR
            EXISTS(SELECT 1 FROM dbo.procurement q WITH (HOLDLOCK) WHERE q.position_id=v.id) OR
            EXISTS(SELECT 1 FROM dbo.movements m WITH (HOLDLOCK) WHERE m.position_id=v.id) OR
            EXISTS(SELECT 1 FROM dbo.shipment_lines s WITH (HOLDLOCK) WHERE s.position_id=v.id))))
        """;

    internal const string ScopedFailureSql = "IF (" + ScopedPredicate +
        ") THROW 51006, 'Linked positions cannot change financial grouping', 1;\n";

    internal static bool LegacyHasProtectedLinks(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        // Only these two internal staging shapes are supported; no caller SQL identifiers.
        var predicate = ScopedPredicate.Replace("#scoped_transfer_input", "#drag_positions", StringComparison.Ordinal)
            .Replace("next_system", "sy", StringComparison.Ordinal);
        using var guard = new SqlCommand("SELECT CASE WHEN (" + predicate + ") THEN 1 ELSE 0 END;", conn, tx);
        guard.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        return guard.ExecuteScalar() switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("Position transfer dependency proof is missing.")
        };
    }
}

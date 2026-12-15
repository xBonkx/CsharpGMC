using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerShipments
{
    // Full-list operations use the original membership as well as each
    // displayed row. A scope for only some rows is never a full-list scope.
    private static bool MatchesWholeShipmentScope(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long? expectedObjectId, RowWriteScope scope)
    {
        if (scope.ObjectId <= 0 || scope.ObjectId != expectedObjectId ||
            scope.Shipment.Id != shipmentId || scope.Rows.Count != scope.Shipment.Lines ||
            scope.Rows.Any(row => row.Line is null ||
                row.Line.ShipmentId != shipmentId || row.Line.PositionId != row.Candidate.PositionId))
            return false;
        var current = ShipmentsOf(conn, scope.ObjectId, shipmentId, transaction: tx).SingleOrDefault();
        if (current != scope.Shipment) return false;
        // The raw line count is in ShipmentInfo; together with exact distinct
        // line IDs and quantities this excludes unseen added/removed rows.
        return scope.Rows.Count == 0 || MatchesRowWriteScope(conn, tx, shipmentId,
            expectedObjectId, scope.Rows.Select(row => row.Candidate.PositionId).ToArray(), scope);
    }

    private static bool MatchesDraftHeaderScope(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long? expectedObjectId, RowWriteScope scope)
    {
        if (scope.ObjectId <= 0 || scope.ObjectId != expectedObjectId ||
            scope.Shipment.Id != shipmentId || scope.Shipment.Fixed || scope.Rows.Count != 0)
            return false;
        var current = ShipmentsOf(conn, scope.ObjectId, shipmentId, transaction: tx).SingleOrDefault();
        // Draft header edits do not change positions or movements.
        return current is not null && (current with { Lines = 0 }) == (scope.Shipment with { Lines = 0 });
    }
    // Affected-row counts do not prove the final ledger: the audit and
    // other statements may run triggers. Read the full owned shipment once
    // within the existing serializable transaction, after all writes.
    private static void RequireFixedShipmentTerminal(SqlConnection conn, SqlTransaction tx,
        long shipmentId, long objectId, IReadOnlyDictionary<long, (long Line, long Movement)> expected)
    {
        using var cmd = new SqlCommand("""
            SELECT object_id,fixed FROM dbo.shipments WHERE id=@id;
            SELECT sl.position_id,sl.qty,
                CASE WHEN c.object_id=@object AND c.kind IN (N'main',N'dop') THEN 1 ELSE 0 END
            FROM dbo.shipment_lines sl
            LEFT JOIN dbo.positions p ON p.id=sl.position_id
            LEFT JOIN dbo.systems sy ON sy.id=p.system_id
            LEFT JOIN dbo.contracts c ON c.id=sy.contract_id
            WHERE sl.shipment_id=@id;
            SELECT position_id,kind,qty FROM dbo.movements WHERE shipment_id=@id;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = shipmentId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        using var reader = cmd.ExecuteReader();
        RequireFixedShipmentTerminal(reader, objectId, expected);
    }

    internal static void RequireFixedShipmentTerminal(DbDataReader reader, long objectId,
        IReadOnlyDictionary<long, (long Line, long Movement)> expected)
    {
        const string mismatch = "Ведомость или её движения изменились при проведении. Проведение отменено.";
        if (expected.Count == 0 || reader.FieldCount != 2 || !reader.Read() ||
            SqlInteger.ReadInt64(reader, 0) != objectId || !SqlFlag.Read(reader, 1) ||
            reader.Read() || !reader.NextResult())
            throw new DBConcurrencyException(mismatch);

        var seen = new HashSet<long>();
        void ReadLedger(bool movements)
        {
            if (reader.FieldCount != 3) throw new DBConcurrencyException(mismatch);
            var qty = movements ? 2 : 1;
            while (reader.Read())
            {
                var id = SqlInteger.ReadInt64(reader, 0);
                if (!expected.TryGetValue(id, out var native) || !seen.Add(id) ||
                    (movements ? reader.IsDBNull(1) || reader.GetString(1) != "out" : !SqlFlag.Read(reader, 2)) ||
                    reader.IsDBNull(qty) ||
                    BitConverter.DoubleToInt64Bits(reader.GetDouble(qty)) != (movements ? native.Movement : native.Line))
                    throw new DBConcurrencyException(mismatch);
            }
            if (seen.Count != expected.Count) throw new DBConcurrencyException(mismatch);
            seen.Clear();
        }
        ReadLedger(movements: false);
        if (!reader.NextResult()) throw new DBConcurrencyException(mismatch);
        ReadLedger(movements: true);
        if (reader.NextResult()) throw new DBConcurrencyException(mismatch);
    }
}

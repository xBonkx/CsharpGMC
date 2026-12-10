using System.Data;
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
}

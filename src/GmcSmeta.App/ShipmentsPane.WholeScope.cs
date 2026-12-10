using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ShipmentsPane
{
    private SqlServerShipments.RowWriteScope? CaptureWholeShipmentScope(SqlServerShipments.ShipmentInfo current)
    {
        var rows = _rows.Where(row => row.InShipment).ToArray();
        // Historical rows without candidate evidence retain the original strict
        // revision guard. Never send an incomplete scope as a complete one.
        if (rows.Length != current.Lines || rows.Any(row => row.WriteEvidence?.Line is null))
            return null;
        return CaptureShipmentRowScope(current, rows);
    }
}

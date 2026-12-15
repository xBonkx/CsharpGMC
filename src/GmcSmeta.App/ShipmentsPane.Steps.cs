using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ShipmentsPane
{
    // Python _printed: per shipment, in this view's session only, not an SQL flag.
    private readonly HashSet<long> _exportedShipments = new();

    private void MarkShipmentExported(long shipmentId)
    {
        _exportedShipments.Add(shipmentId);
        // An export can finish after navigating to a different shipment.
        if (CanStartRead &&
            Current is { } current && current.Id == shipmentId && current.Id == _shipmentId)
            UpdateShipmentSteps(current);
    }

    private void UpdateShipmentSteps(SqlServerShipments.ShipmentInfo? current, Func<bool>? scopedBindCurrent = null)
    {
        bool CurrentBind() => scopedBindCurrent?.Invoke() ?? true;
        ShipmentStepsBar.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
        if (!CurrentBind()) return;
        if (current is null)
        {
            ExportExcelButton.Tag = ExportPdfButton.Tag = "";
            return;
        }

        var step = ShipmentStepPolicy.Current(current.Fixed, current.Lines,
            current.Recipient, _exportedShipments.Contains(current.Id));
        ExportExcelButton.Tag = ExportPdfButton.Tag = step == 2 ? "now" : "";
        if (!CurrentBind()) return;
        SetShipmentStep(ShipmentStepPositions, 0, step, "Отметьте, что выдаёте");
        if (!CurrentBind()) return;
        SetShipmentStep(ShipmentStepRecipient, 1, step, "Укажите, кому");
        if (!CurrentBind()) return;
        SetShipmentStep(ShipmentStepExport, 2, step, "Распечатайте");
        if (!CurrentBind()) return;
        SetShipmentStep(ShipmentStepIssue, 3, step, "Выдайте на объект");
    }

    private static void SetShipmentStep(ContentControl control, int index, int current, string caption)
    {
        control.Tag = index < current ? "done" : index == current ? "now" : "";
        control.Content = (index < current ? "✓ " : $"{index + 1}  ") + caption;
    }
}

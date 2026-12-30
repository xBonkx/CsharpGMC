using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class ShipmentsPane
{
    private sealed record ScopedDraftQuantityEdit(ShipmentPreviewRow Row,SqlServerShipments.ShipmentInfo Shipment,
        ObjectSnapshot Basis,SqlWriteFeedCursor Cursor,IReadOnlyList<SqlServerShipmentPrintData.NativeLine> Lines,
        long Attachment,long Generation,long Selection);
    private ScopedDraftQuantityEdit? _scopedQuantityEdit;

    private static bool ScopedCanEditDraftQuantity(SqlServerShipments.ShipmentInfo current,ObjectSnapshot obj)=>
        !current.Fixed && current.Lines is >0 and <=SqlServerShipments.MaxOwnedDraftRemovalLines &&
        obj.DraftQuantityRangesReady && ScopedKindEnabled(obj,SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind);

    private void BeginScopedDraftQuantityEdit(DataGridBeginningEditEventArgs e)
    {
        _scopedQuantityEdit=null;
        if(!CanStartScopedWrite || !ReadAdmissionCurrent || !RequireSavedHeader() ||
            !ReferenceEquals(e.Column,QtyColumn) || e.Row.Item is not ShipmentPreviewRow { CanEditDraftQuantity:true,InShipment:true } row ||
            !CurrentShipmentRow(row) || Current is not {} current || _objectSnapshot is not { Cursor:{IsPartial:false} cursor } basis ||
            !ScopedCanEditDraftQuantity(current,basis) || !ReferenceEquals(cursor,_scopedShipmentCursor) ||
            _scopedPublishedPrintLines is not {} lines || lines.Count!=current.Lines || HeaderDirty())
        {e.Cancel=true;return;}
        _shipmentSnapshotMayReuse=false;
        _scopedQuantityEdit=new(row,current,basis,cursor,lines,_attachmentGeneration,_loadGeneration,_shipmentSelectionGeneration);
    }

    private bool ScopedQuantityTargetCurrent(ScopedDraftQuantityEdit edit)=>
        edit.Attachment==_attachmentGeneration && edit.Generation==_loadGeneration && edit.Selection==_shipmentSelectionGeneration &&
        Equals(Current,edit.Shipment) && ReferenceEquals(edit.Basis,_objectSnapshot) &&
        ReferenceEquals(edit.Cursor,_scopedShipmentCursor) && ReferenceEquals(edit.Lines,_scopedPublishedPrintLines) &&
        !HeaderDirty() && CurrentShipmentSourceRow(edit.Row);

    private async Task EndScopedDraftQuantityEditAsync(DataGridCellEditEndingEventArgs e)
    {
        if(!CanStartScopedWrite || !ReadAdmissionCurrent || !RequireSavedHeader() || _scopedNonce is not {} nonce ||
            _scopedQuantityEdit is not {} edit || !ReferenceEquals(e.Row.Item,edit.Row) || !ReferenceEquals(e.Column,QtyColumn) ||
            e.EditingElement is not TextBox editor || !CurrentShipmentRow(edit.Row) || !ScopedQuantityTargetCurrent(edit) ||
            edit.Row.WriteEvidence is not {Line:not null} evidence)
        {e.Cancel=true;SetStatus("Редактирование устарело. Отмените ввод и обновите ведомость.");return;}
        if(!ShipmentQuantityPolicy.TryParseEdit(editor.Text.Trim(),out var quantity) || quantity<=0.000001m ||
            ShipmentQuantityPolicy.ExceedsRemaining(edit.Row.Remaining,quantity))
        {e.Cancel=true;SetStatus("Введите положительное количество в пределах остатка; для удаления — «Убрать из ведомости».");return;}
        _scopedQuantityEdit=null;
        if(quantity==edit.Row.RecordedQty)return;
        // Keep the published committed value until the existing receipt/readback
        // path publishes the new one. The WPF row transaction completes first.
        editor.Text=Num(edit.Row.RecordedQty);
        edit.Row.Qty=editor.Text;
        var operation=Guid.NewGuid();
        await RunScopedShipmentPrepareAsync(async()=>
        {
            var command=await SqlServerShipments.PrepareOwnedShipmentDraftQuantityAsync(_connectionString,nonce,
                _objectId,edit.Cursor,edit.Shipment,edit.Lines,evidence,quantity,operation,_scopedShipmentSession);
            return SqlWriteExecutor.Prepare(command.Intent,command);
        },edit.Shipment.Id,"Количество сохранено.",()=>ScopedQuantityTargetCurrent(edit),deferGridEdit:true);
    }
}

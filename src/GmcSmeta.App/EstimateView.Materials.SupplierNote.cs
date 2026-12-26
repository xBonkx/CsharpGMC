using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One unchanged physical leaf on the warm KP table. The wrapper identifies the
    // displayed cell only; Materials and its cost-tab identity writer own the native original.
    private sealed record SupplierNotePrefix(AcceptedCellTab Tab, ScopedCellInput Prefix, ContractCellSaveQueue Queue,
        SqlProcurementFieldOriginal Supplier) : StandaloneMaterialTail(Tab,Prefix,Queue)
    {
        internal MaterialsRow? Painted;
        internal MaterialsSalePreview? NotePaint;
        internal bool Refused => Prefix.Completion.IsCompleted && !(Prefix.Completion.IsCompletedSuccessfully &&
            Prefix.Completion.Result is {Saved:true} ack &&
            !ack.RequiresScopedReconciliation(Prefix.Command.Intent.ClientSessionId,Prefix.Command.Intent));
    }
    private sealed record SupplierNoteInput(SupplierNotePrefix Prefix,SupplierDisplayRow Visual,
        SqlNoteWriteBaseline Original,Func<bool> Owner);

    private ScopedMaterialsEditor? OpenSupplierNote(SupplierDisplayRow visual,DataGridColumn column)
    {
        var field=ScopedMaterialsField(column.Header?.ToString()??"");
        if(field is not ("cost_note" or "unit" or "name") ||
            ActiveSupplierMaterialDisplay is not {Note:{} offer,Active:{} frame} display ||
            !ReferenceEquals(offer.Tab,NavigableCellTab) || !offer.Tab.Navigated || offer.Prefix.Completion.IsCompleted ||
            _scopedMaterialsCursor is not {} cursor || _scopedMaterialsCells is not {} cells ||
            _materialsData is not {Locked:false} data || _materialsMode!="kp" || _materialsSort!="kp" ||
            MaterialsGrid is not {ItemsSource:SupplierDisplayTree items} grid ||
            !frame.Index.ContainsReference(visual.Display) ||
            visual.Display is not {IsGroup:false,IsSystemHeader:false,IsSub:false,HasChildren:false,
                Source:{ParentId:null,Work:false,IsAreaSummary:false} source} shown ||
            source.Id!=shown.PositionId || source.Id==offer.Supplier.PositionId || source.NativeProcurementId==offer.Supplier.ProcurementId ||
            !ReferenceEquals(source,_materialsById.GetValueOrDefault(source.Id)) ||
            (_materialsKpRowIndex?.Matches(_materialsBuilt)==true ? _materialsKpRowIndex.Position(source.Id):
                _materialsBuilt.FirstOrDefault(r=>r.PositionId==source.Id && !r.IsGroup && !r.IsSystemHeader)) is not
                {IsGroup:false,IsSystemHeader:false,IsSub:false,HasChildren:false} native ||
            !ReferenceEquals(native.Source,source) || native.NoteText!=source.CostNote || shown.NoteText!=native.NoteText ||
            cells.AdditionalText.GetValueOrDefault((source.Id,"cost_note")) is not {Schema32Fixture:true,Field:"cost_note",
                ComponentNumeric:false,StageSourceId:null,ParentId:null,NoteOwner:null,Form.Value:"" or "kp"} original ||
            original.PositionId!=source.Id || original.SystemId!=source.SystemId || original.ObjectId!=offer.Supplier.Identity.ObjectId ||
            original.ContractId!=_contractId || original.ProtocolEpoch!=cursor.ProtocolEpoch ||
            (original.OriginalNote.Value as string??"")!=source.CostNote ||
            (original.Name.Value as string??"")!=source.Name || (original.Unit.Value as string??"")!=source.Unit)return null;
        var lead=offer.Tab.Burst;var seen=_materialsFeedObserved;var built=_materialsBuilt;var visit=_materialsFeedVisit;
        var order=_materialsOrderVersion;var load=_materialsLoadVersion;var filter=CaptureMaterialsFilter();
        var revision=_serverRevision;var roles=_scopedFeedKinds;var supplierBasis=_scopedMaterialsSupplier;
        var textField=field is "unit" or "name";
        var identity=textField?MaterialsCostTabIdentity(native,field,cursor):null;
        if(textField && (source is not {NativeProcurementId:null,Fact:null} || native.HasFact || shown.HasFact ||
            source.Name!=shown.Name || source.Unit!=shown.Unit || !string.IsNullOrWhiteSpace(filter.Query) ||
            filter.NoCost || filter.NoPrice || filter.SystemId is not null ||
            identity is not {EstimateCells:true,Owner.CompanyId:null} ||
            identity.Rows.GetValueOrDefault(source.Id) is not {Manual.Value:null,Outside:not true} root ||
            !root.Name.Equals(original.Name) || !root.Unit.Equals(original.Unit) || !root.Catalog.Equals(original.CatalogId) ||
            EstimateStatistics.IsWorkName(source.Name) || Area.AutoArea(source.Name,source.Unit).Value is not null ||
            field=="name" && (root.Catalog.Value is not long catalog || catalog<=0 ||
                source.NativeSaleValues is not {} sale || !sale.MatchesSaleBefore("qty",root.Quantity) ||
                !sale.MatchesSaleDisplay(source.Qty,source.Price) || source.NativeCostValues is not {SupplierKnown:true,SupplierId:null} costs ||
                !costs.MatchesBefore("cost_price",SqlWriteValue.From(null)))))return null;
        bool IdentityCurrent()=>!textField || _costTabPreviews.Count==0 && ReferenceEquals(identity,MaterialsCostTabIdentity(native,field,cursor)) &&
            !identity!.HasChildren(source.Id) && native.PreviewIdentityUnit==source.Unit && shown.PreviewIdentityUnit==source.Unit &&
            native.PreviewIdentityName==source.Name && shown.PreviewIdentityName==source.Name;
        bool Owner()=>!_detached && IsLoaded && IsVisible && IsEnabled && OrdinaryEstimateMoneyOwner &&
            _visibleEstimateMode=="materials" && MaterialsPanel.IsVisible && _materialsMode=="kp" && _materialsSort=="kp" &&
            !_refreshing && !_materialsLoading && !_materialsBusy && !_materialsSearchDirty && !_materialsFilterDeferred &&
            !_materialsProjection.IsPending && !_materialsSearchProjection.IsPending && !_materialsViewProjection.IsPending &&
            _scopedCellBurst is null && _scopedUnresolved is null && _saveError is null && !_serverConflict &&
            _reloadCancellation is null && !_estimateReadbackPublicationPending && offer.Tail is null && _submittedMaterialTail is null &&
            ReferenceEquals(offer.Queue,_scopedQueue) && !offer.Queue.Blocked && PendingOrConfirmedPrice(offer.Prefix) &&
            lead.Connection==_sqlConnectionString && lead.Nonce==_scopedReadNonce && offer.Tab.DisplaySession==_scopedSession &&
            ReferenceEquals(lead.Document,_estimate) && ReferenceEquals(lead.Cursor,_scopedCursor) &&
            cursor.IsSameCompletedCheckpoint(lead.Cursor) && ReferenceEquals(cursor,_scopedMaterialsCursor) &&
            ReferenceEquals(cursor,_materialsFeedBasis) && ReferenceEquals(seen,_materialsFeedObserved) && seen?.IsSameCompletedCheckpoint(cursor)==true &&
            (_scopedFeedCursor??lead.Cursor).IsSameCompletedCheckpoint(cursor) && ReferenceEquals(cells,_scopedMaterialsCells) &&
            _materialsFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true && _scopedFeedKinds?.Contains(SqlSchema32NoteCommand.CommandKind)==true &&
            ReferenceEquals(supplierBasis,_scopedMaterialsSupplier) && roles is not null && _scopedFeedKinds?.SetEquals(roles)==true &&
            _materialsFeedKinds?.SetEquals(roles)==true && _materialsSalePreviews.Count==0 && visit==_materialsFeedVisit && order==_materialsOrderVersion && load==_materialsLoadVersion &&
            filter==CaptureMaterialsFilter() && revision==_serverRevision && revision==_materialsRevision && revision==_publishedEstimateRevision &&
            ReferenceEquals(data,_materialsData) && MaterialsRowsPublished(data) && ReferenceEquals(built,_materialsBuilt) &&
            ReferenceEquals(source,native.Source) && ReferenceEquals(source,shown.Source) && ReferenceEquals(source,_materialsById.GetValueOrDefault(source.Id)) &&
            ReferenceEquals(original,cells.AdditionalText.GetValueOrDefault((source.Id,"cost_note"))) &&
            native.PendingNoteText==source.CostNote && IdentityCurrent() && ReferenceEquals(grid,MaterialsGrid) && ReferenceEquals(items,grid.ItemsSource) &&
            ReferenceEquals(visual,grid.CurrentCell.Item) && ReferenceEquals(column,grid.CurrentCell.Column) && GridSelectionScope.IsCurrentRow(grid,visual) &&
            (_scopedWritePending && Volatile.Read(ref _pendingWrites)==1 && !_saveAwaitingReadback &&
                (_scopedConfirmedReadback is null && (ReferenceEquals(display,ActiveSupplierMaterialDisplay) ||
                    offer.Prefix.Completion.IsCompletedSuccessfully && (ReferenceEquals(_withdrawSupplierRows,display) ||
                        ReferenceEquals(_acceptedCellTab?.SupplierDisplay,display)))) ||
             !_scopedWritePending && Volatile.Read(ref _pendingWrites)==0 && _saveAwaitingReadback && _scopedConfirmedReadback is {} ack &&
                ReferenceEquals(ack.Command,offer.Prefix.Command) && offer.Prefix.Completion.IsCompletedSuccessfully &&
                ReferenceEquals(ack.Receipt,offer.Prefix.Completion.Result.ScopedResult?.Receipt) && ReferenceEquals(_withdrawSupplierRows,display));
        return !Owner()?null:new(native,column,field,cells,cursor,lead.Nonce,_contractId,[source.Id],ScopedMaterialsInput(native,field),
            _scopedMaterialsSupplier,_scopedMaterialsInvoiceFact,visit,data,null,null,identity)
            {SupplierNote=new(offer,visual,original,Owner)};
    }

    private bool RecoverSupplierNote(ScopedMaterialsEditor editor,string input,
        string reason="Правка не отправлена: исходная строка или подтверждение поставщика изменились.")=>
        input==editor.Input || PreserveComplexCostDraft(editor.Ids,editor.Field,input,editor.Row.Name,editor.RecoveredDraft,
            raw=>editor.RecoveredDraft=raw,reason);

    private bool SubmitSupplierNote(ScopedMaterialsEditor editor,SupplierNoteInput opened,string input)
    {
        if(input==editor.Input)return true;
        if(!opened.Owner())return RecoverSupplierNote(editor,input);
        try
        {
            SqlWritePreparedCommand next;
            var textField=editor.Field is "unit" or "name";
            if(textField && editor.CostTabIdentity is {} identity)
            {
                var writer=SqlEstimateIdentityCommand.CreateCostTabRootText(identity,editor.Row.PositionId,editor.Field,input,Guid.NewGuid(),_scopedSession,retainCatalog:editor.Field=="name");
                next=SqlWriteExecutor.Prepare(writer.Intent,writer);
            }
            else if(editor.Field=="cost_note")
            {
                var writer=SqlSchema32NoteCommand.Create(editor.Nonce,opened.Original,Guid.NewGuid(),_scopedSession,input);
                next=SqlWriteExecutor.Prepare(writer.Intent,writer);
            }
            else return RecoverSupplierNote(editor,input);
            if(!ScopedQueueIntentCurrent(next,opened.Prefix.Tab.Burst.Connection,editor.Nonce,editor.Cursor.ProtocolEpoch) ||
                next.Intent.Changes is not [{Target:{Entity:SqlWriteEntity.Position} target,Expected:{} expected,Desired:{} desired}] ||
                target.Id!=editor.Row.PositionId || target.Field!=editor.Field || !expected.Equals(editor.Field switch {"name"=>opened.Original.Name,"unit"=>opened.Original.Unit,_=>opened.Original.OriginalNote}))
                return RecoverSupplierNote(editor,input);
            if(expected.Equals(desired))return true;
            if(editor.Field=="unit" && Area.AutoArea(editor.Row.Name,desired.Value as string).Value is not null)
                return RecoverSupplierNote(editor,input,"Единица меняет расчёт площади. Ввод сохранён; примените его после обновления Материалов.");
            return EnqueueStandaloneMaterialTail(opened.Prefix,editor,input,next,(entry,_)=>
            {
                opened.Prefix.Painted=editor.Row;
                var text=desired.Value as string??"";
                Action<PendingCellOutcome>? settle;
                if(textField)settle=BeginCostTabIdentityPreview(editor.Row,editor.Field,text);
                else
                {
                    settle=PaintMaterialsCell(editor.Row,text,MaterialDisplayCell.Note,new(editor.Visit,editor.Contract,editor.Nonce,editor.Snapshot));
                    opened.Prefix.NotePaint=_materialsSalePreviews.GetValueOrDefault((editor.Row,null));
                }
                // A provisional value is never evidence of an unknown COMMIT.
                entry.PricePreview=outcome=>settle?.Invoke(outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
            });
        }
        catch(ArgumentException ex){SetStatus(ex.Message,true);return false;}
        catch(SqlWriteDependencyException ex){return RecoverSupplierNote(editor,input,ex.Message);}
        catch(InvalidOperationException){return RecoverSupplierNote(editor,input);}
    }
}

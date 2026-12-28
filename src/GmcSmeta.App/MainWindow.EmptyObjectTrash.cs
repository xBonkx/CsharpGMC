using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using FolderCommand=GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyObjectTrashCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    internal const string EmptyObjectTrashCaption="Перенести пустую папку в корзину…";

    // Capture only when a plausible empty candidate menu is actually opened.
    // The disabled item stays disabled until shape, restore adapter and native
    // references have all been verified. Reuse this very snapshot on click.
    private void AddEmptyObjectTrashMenu(ContextMenu menu,ObjectRow obj,Func<bool> ownsTarget)
    {
        var item=ContextMenuIcons.Create(EmptyObjectTrashCaption,"Trash",false,danger:true);
        menu.Items.Add(item);
        var page=PageHost.Content;
        var mode=CurrentMode;
        var visit=_estimateOpenGeneration;
        var generation=_navigationDataGeneration;
        var connection=_sqlConnectionString;
        var nonce=ScopedShellNonce;
        var server=_serverConn;
        var cursor=ScopedShellCursor;
        bool Current()=>!_startupClosed && SqlRuntimeAdmission.Active && nonce is not null && connection is not null &&
            server is not null && ReferenceEquals(server,_serverConn) && nonce==ScopedShellNonce && connection==_sqlConnectionString &&
            cursor is {IsPartial:false} && ReferenceEquals(cursor,ScopedShellCursor) && ReferenceEquals(page,PageHost.Content) &&
            visit==_estimateOpenGeneration && generation==_navigationDataGeneration && mode==CurrentMode &&
            mode!=NavigationMode.Archive && ownsTarget() && !obj.Archived && _objects.Any(o=>Equals(obj,o)) &&
            !_docs.Any(d=>d.ObjectId==obj.Id) && !_objectHeaderBusy && _objectHeaderPending is null &&
            !_objectCardTransitionPending && _ownedPageRenameDraft is null && !_workspaceDeletionBusy && !_workspaceDeletionUncertain &&
            !ArchiveSharesBusyShell() && !_objectArchiveBusy && _objectArchivePending is null &&
            !_kpArchiveBusy && _kpArchivePending is null && !HasKpApplicationToSettle && !HasLegalTransferToSettle;
        if(!Current() || _emptyKpTrashBusy || _emptyKpTrashPending is not null) return;
        FolderCommand? review=null;
        async void Probe(object? sender,RoutedEventArgs e)
        {
            menu.Opened-=Probe;
            if(!Current()) return;
            using var cancel=new CancellationTokenSource();
            void Closed(object? _,RoutedEventArgs ev)=>cancel.Cancel();
            menu.Closed+=Closed;
            try
            {
                var basis=await FolderCommand.CaptureAsync(connection!,nonce!,cursor!,obj.Id,cancel.Token);
                if(cancel.IsCancellationRequested || !menu.IsOpen || !Current() || basis.Name!=obj.Name ||
                    _emptyKpTrashBusy || _emptyKpTrashPending is not null) return;
                review=new(nonce!,basis,Guid.NewGuid(),_emptyKpTrashSession);
                item.IsEnabled=true;
            }
            catch(OperationCanceledException) when(cancel.IsCancellationRequested) { }
            catch(SqlWriteDependencyException ex){item.ToolTip=ex.Message;}
            catch(Exception ex){if(!cancel.IsCancellationRequested)LogError(ex);}
            finally {menu.Closed-=Closed;}
        }
        menu.Opened+=Probe;
        item.Click+=async (_,_) =>
        {
            var command=review;
            review=null;
            item.IsEnabled=false;
            if(command is null || _emptyKpTrashBusy || _emptyKpTrashPending is not null || !Current() || !CanLeaveScopedEstimate()) return;
            _emptyKpTrashBusy=true;
            InstallEmptyKpTrashCloseGuard();
            try
            {
                bool SameReview()=>Current() && command.Source.Cursor.IsCompletedContinuationOf(ScopedShellCursor) && CanLeaveScopedEstimate();
                var label=WorkspaceDeletePresentation.TargetLabel(command.Source.Name,obj.Id);
                if(!WorkspaceDeletionDialog.Confirm(this,"Удаление папки",$"Перенести пустую папку «{label}» в корзину? Её можно будет восстановить.")) return;
                if(!SameReview()) throw new SqlWriteDependencyException("Папка изменилась. Откройте меню снова.");
                if(new ConfirmDeleteDialog(label,Array.Empty<string>(),"площадка"){Owner=this}.ShowDialog()!=true)return;
                if(!SameReview()) throw new SqlWriteDependencyException("Папка изменилась. Откройте меню снова.");
                var forward=new ForwardTrash(command,command.Intent,command.Source.Cursor,obj.Id,obj.Id,
                    command.Source.Name,command.Source.Name,"Папка",command.ReadConfirmedEntry);
                await SubmitForwardTrashAsync(connection!,nonce!,server!,forward,
                    SqlWriteExecutor.Prepare(command.Intent,command),SameReview);
            }
            catch(Exception ex){ReportEmptyKpTrashFailure(ex);}
            finally{_emptyKpTrashBusy=false;}
        };
    }
}

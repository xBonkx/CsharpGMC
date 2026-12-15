using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using HeaderCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private void AppendEmptyFolderMove(ItemsControl menu, ObjectRow obj, Action<Action<ObjectRow>> run)
    {
        if (obj.Archived || _docs.Any(d => d.ObjectId == obj.Id)) return;
        var nonce=ScopedShellNonce;
        var destination = obj.EmptyMode == NavigationMode.Kp ? NavigationMode.Contracts : NavigationMode.Kp;
        var item = new MenuItem
        {
            Header = destination == NavigationMode.Contracts ? "Перенести пустую папку в договоры" : "Перенести пустую папку в КП",
            IsEnabled = nonce is null ? SqlWritesEnabled : obj.EmptyModeOriginalKnown && !_objectHeaderBusy && CurrentMode!=NavigationMode.Archive
        };
        item.Click += (_, _) => run(current =>
        {
            if(nonce!=ScopedShellNonce) return;
            if(nonce is null) MoveEmptyFolder(current,destination);
            else _=MoveOwnedEmptyFolderAsync(current,destination,nonce);
        });
        menu.Items.Add(item);
    }

    private async Task MoveOwnedEmptyFolderAsync(ObjectRow obj,NavigationMode destination,string nonce)
    {
        if(_objectHeaderBusy || _startupClosed) return;
        if(_objectHeaderPending is not null)
        {
            await OpenOwnedObjectHeaderAsync(obj.Id,nonce);
            return;
        }
        if(_ownedPageRenameDraft is not null || _docs.Any(d=>d.ObjectId==obj.Id) ||
            CaptureOwnedObjectHeaderContext(obj,nonce,page:false) is not { } context ||
            context.Route.Cursor is not { } cursor) return;
        _objectHeaderBusy=true;
        try
        {
            var command=HeaderCommand.CreateEmptyMode(nonce,cursor,obj,destination,Guid.NewGuid(),_objectHeaderSession);
            await SubmitOwnedObjectHeaderAsync(context,cursor,command);
        }
        catch(Exception ex) { ReportOwnedObjectHeaderError(ex); }
        finally { _objectHeaderBusy=false; }
    }

    private void MoveEmptyFolder(ObjectRow obj, NavigationMode destination)
    {
        if (ScopedShellNonce is not null) return;
        if (CaptureObjectMutation(obj) is not { } target || !ObjectMutationCurrent(obj, target)) return;
        try
        {
            SqlServerWorkspace.SetEmptyObjectMode(target.Connection, obj.Id, destination, target.Revision);
            ReloadAndSelect(obj.Id);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Перенос пустой папки", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}

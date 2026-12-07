using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private void AppendEmptyFolderMove(ItemsControl menu, ObjectRow obj, Action<Action<ObjectRow>> run)
    {
        if (obj.Archived || _docs.Any(d => d.ObjectId == obj.Id)) return;
        var destination = obj.EmptyMode == NavigationMode.Kp ? NavigationMode.Contracts : NavigationMode.Kp;
        var item = new MenuItem
        {
            Header = destination == NavigationMode.Contracts ? "Перенести пустую папку в договоры" : "Перенести пустую папку в КП",
            IsEnabled = SqlWritesEnabled
        };
        item.Click += (_, _) => run(current => MoveEmptyFolder(current, destination));
        menu.Items.Add(item);
    }

    private void MoveEmptyFolder(ObjectRow obj, NavigationMode destination)
    {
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

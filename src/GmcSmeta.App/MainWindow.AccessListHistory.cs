using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    // Existing «Допуск» action. In S-01 it shows the issued composition, not a new export.
    private void OpenAccessListHistory(ObjectRow obj, Func<bool> sourceCurrent, bool showOrders = false)
    {
        if (_sqlConnectionString is not { } connection || ScopedShellNonce is not { } nonce ||
            ScopedShellCursor is not { IsPartial: false } displayed || obj.Archived || CurrentMode != NavigationMode.Contracts) return;
        var generation = _navigationDataGeneration;
        var visit = _estimateOpenGeneration;
        var page = PageHost.Content;
        bool Current() => !_startupClosed && !_objectCardTransitionPending && sourceCurrent() &&
            generation == _navigationDataGeneration && _objects.Contains(obj) && CurrentMode == NavigationMode.Contracts &&
            _sqlConnectionString == connection && nonce == ScopedShellNonce && ScopedShellCursor is { IsPartial: false } &&
            (!showOrders || visit == _estimateOpenGeneration && ReferenceEquals(page, PageHost.Content));
        if (!Current()) return;
        var window = new Window { Owner = this, Title = (showOrders ? "Выданные приказы · " : "Списки допуска · ") + obj.Name, Width = 760, Height = 450,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        WorkspaceWindowUi.ApplyChrome(window);
        var root = new DockPanel { Margin = WorkspaceWindowUi.Pad };
        var status = WorkspaceWindowUi.Hint("Читаю историю выдачи…");
        var picker = new ComboBox { DisplayMemberPath = "Caption", IsEnabled = false };
        DockPanel.SetDock(status,Dock.Top); root.Children.Add(status);
        var grid = WorkspaceWindowUi.Table();
        if (showOrders)
            grid.Columns.Add(WorkspaceWindowUi.Column("Запись · дата и время · автор", "Caption", 0));
        else
        {
            DockPanel.SetDock(picker,Dock.Top); root.Children.Add(picker);
            grid.Columns.Add(WorkspaceWindowUi.Column("Вид", "Kind", 115));
            grid.Columns.Add(WorkspaceWindowUi.Column("ФИО / модель", "Name", 0));
            grid.Columns.Add(WorkspaceWindowUi.Column("Должность / госномер", "Detail", 0));
            TableColumnMenu.SetProtect(grid, "ФИО / модель");
        }
        TableColumnMenu.SetKey(grid, showOrders ? "issued-orders-history" : "access-list-history");
        root.Children.Add(grid); window.Content = root;
        var cancellation = new CancellationTokenSource();
        var pending = false;
        var closed = false;
        var more = false;
        async Task Read(Func<Task> action)
        {
            if (pending || closed) return;
            picker.IsEnabled = false; pending = true;
            try
            {
                if (!Current()) throw new SqlWriteDependencyException("Объект изменился. Откройте списки заново.");
                await action();
            }
            catch (OperationCanceledException) when (closed) { }
            catch (Exception ex)
            {
                if (!closed) status.Text = ex is InvalidDataException or SqlWriteDependencyException ? ex.Message : "Не удалось прочитать список. Откройте историю заново.";
            }
            finally
            {
                pending = false;
                if (closed) cancellation.Dispose();
                else picker.IsEnabled = Current() && picker.Items.Count != 0;
            }
        }
        void RequireCurrent(SqlWriteFeedCursor cursor)
        {
            if (closed) throw new OperationCanceledException();
            if (!Current() || !cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Объект или снимок изменился. Откройте списки заново.");
        }
        picker.SelectionChanged += async (_,_) =>
        {
            grid.ItemsSource = null;
            if (showOrders || picker.SelectedItem is not SqlServerPeopleAccess.Issue issue) return;
            await Read(async () =>
            {
                status.Text = "Читаю состав выданного списка…";
                var detail = await SqlServerPeopleAccess.IssuedListRowsAsync(connection,nonce,displayed,obj.Id,issue,cancellation.Token);
                RequireCurrent(detail.Cursor);
                if (!Equals(picker.SelectedItem,issue)) return;
                grid.ItemsSource = detail.Rows;
                status.Text = $"Состав на дату выдачи, записей: {detail.Rows.Count}." + (more ? " В истории доступны 200 последних выдач." : "");
            });
        };
        window.Loaded += async (_,_) => await Read(async () =>
        {
            var history = showOrders
                ? await SqlServerPeopleAccess.IssuedOrdersAsync(connection,nonce,displayed,obj.Id,cancellation.Token)
                : await SqlServerPeopleAccess.IssuedListsAsync(connection,nonce,displayed,obj.Id,cancellation.Token);
            RequireCurrent(history.Cursor);
            if (showOrders)
            {
                grid.ItemsSource = history.Items;
                try { RequireCurrent(history.Cursor); }
                catch { grid.ItemsSource = null; throw; }
                status.Text = history.Items.Count == 0 ? "У этого объекта нет выданных приказов." :
                    history.More ? "Показаны 200 последних выдач. Только просмотр истории." : "Только просмотр истории. Новые приказы не формируются.";
                return;
            }
            displayed = history.Cursor;
            more = history.More;
            picker.ItemsSource = history.Items;
            status.Text = history.Items.Count == 0 ? "У этого объекта нет выданных списков." :
                more ? "Выберите одну из 200 последних выдач. Новый список не формируется." : "Выберите ранее выданный список. Новый список не формируется.";
        });
        window.Closed += (_,_) => { closed = true; cancellation.Cancel(); if (!pending) cancellation.Dispose(); };
        window.ShowDialog();
    }
}

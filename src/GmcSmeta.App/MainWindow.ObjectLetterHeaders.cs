using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private bool IsScopedLetterDocument(DocRow doc) =>
        doc is { Kind: "main" or "dop", IsStage: false, StageRest: false } &&
        _objects.Any(o => o.Id == doc.ObjectId && !o.Archived) && _docs.Contains(doc);

    private void OpenScopedDocumentLetterHeaders(DocRow doc)
    {
        if (_sqlConnectionString is not { } connection ||
            CaptureDocumentFileRoute(connection) is not { Nonce: { } nonce, Cursor: { IsPartial: false } displayed } route) return;
        var mode = CurrentMode;
        var generation = _navigationDataGeneration;
        bool Current() => !_objectCardTransitionPending && mode == CurrentMode && generation == _navigationDataGeneration &&
            DocumentFileRouteCurrent(route) && IsScopedLetterDocument(doc);
        ShowScopedLetterHeaders("Письма документа · " + doc.Title, showObject: false, current: Current,
            read: token => SqlServerLetters.ObjectHeadersAsync(connection, nonce, displayed, doc.ObjectId, token, doc.Id));
    }

    private void OpenScopedObjectLetterHeaders(string nonce)
    {
        if (_sqlConnectionString is not { } connection || _selectedObject is not { Archived: false } obj ||
            ScopedShellCursor is not { } displayed) return;
        var generation = _navigationDataGeneration;
        bool Current() => !_startupClosed && !_objectCardTransitionPending && ReferenceEquals(PageHost.Content, ObjectPage) &&
            CurrentMode == NavigationMode.Contracts && Equals(_selectedObject, obj) && _objects.Contains(obj) &&
            generation == _navigationDataGeneration && connection == _sqlConnectionString && nonce == ScopedShellNonce;
        if (!Current()) return;
        ShowScopedObjectLetterHeaders(obj, connection, nonce, displayed, Current);
    }

    private void ShowScopedObjectLetterHeaders(ObjectRow obj, string connection, string nonce,
        SqlWriteFeedCursor displayed, Func<bool> current) =>
        ShowScopedLetterHeaders("Письма объекта · " + obj.Name, showObject: false, current: current,
            read: token => SqlServerLetters.ObjectHeadersAsync(connection, nonce, displayed, obj.Id, token));

    private void ShowScopedLetterHeaders(string title, bool showObject, Func<bool> current,
        Func<CancellationToken, Task<(List<SqlServerLetters.ObjectLetterHeader> Headers, bool More, SqlWriteFeedCursor Cursor)>> read)
    {
        if (!current()) return;
        var window = new Window { Owner = this, Title = title, Width = showObject ? 1030 : 850, Height = 470,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        WorkspaceWindowUi.ApplyChrome(window);
        var panel = new DockPanel { Margin = WorkspaceWindowUi.Pad };
        var status = WorkspaceWindowUi.Hint("Загружаю список писем…");
        DockPanel.SetDock(status, Dock.Top);
        panel.Children.Add(status);
        var grid = WorkspaceWindowUi.Table();
        if (showObject) grid.Columns.Add(WorkspaceWindowUi.Column("Объект", "ObjectName", 180));
        foreach (var (columnTitle, field, width) in new[] { ("Исходящий №", "Number", 115), ("Дата", "Date", 105),
                     ("Тема", "Subject", 0), ("Кому", "Recipient", 0), ("Статус", "Status", 120) })
            grid.Columns.Add(WorkspaceWindowUi.Column(columnTitle, field, width));
        panel.Children.Add(grid);
        window.Content = panel;
        var cancellation = new CancellationTokenSource();
        var ended = false;
        var loading = false;
        window.Closed += (_, _) =>
        {
            ended = true;
            cancellation.Cancel();
            if (!loading) cancellation.Dispose();
        };
        async void Load(object sender, RoutedEventArgs args)
        {
            window.Loaded -= Load;
            loading = true;
            try
            {
                if (!current())
                {
                    status.Text = "Карточка изменилась. Откройте письма заново.";
                    return;
                }
                var snapshot = await read(cancellation.Token);
                if (ended) return;
                if (!current() || !snapshot.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                {
                    status.Text = "Карточка изменилась. Откройте письма заново.";
                    return;
                }
                grid.ItemsSource = snapshot.Headers;
                status.Text = snapshot.More ? "Показаны 200 последних писем. Только просмотр списка." :
                    snapshot.Headers.Count == 0
                        ? showObject ? "На доступных объектах нет писем." : "Писем нет." :
                    $"Писем: {snapshot.Headers.Count}. Только просмотр списка.";
            }
            catch (OperationCanceledException) when (ended) { }
            catch (Exception ex)
            {
                if (!ended) status.Text = ex is SqlException { Number: 208 }
                    ? "Таблица архива писем не найдена или недоступна. База не изменялась."
                     : ex is SqlException { Number: 229 }
                        ? "У текущего подключения нет доступа к списку писем. Права не изменялись."
                        : "Не удалось прочитать список писем. Закройте окно и откройте его снова.";
            }
            finally
            {
                loading = false;
                if (ended) cancellation.Dispose();
            }
        }
        window.Loaded += Load;
        window.ShowDialog();
    }
}

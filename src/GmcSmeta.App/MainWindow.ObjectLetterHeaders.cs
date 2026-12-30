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
        SqlServerLetters.DraftCreateOwner? offered=null;
        ShowScopedLetterHeaders("Письма документа · " + doc.Title, showObject: false, current: Current,
            read: token => SqlServerLetters.ObjectHeadersAsync(connection, nonce, displayed, doc.ObjectId, token, doc.Id, value=>offered=value),
            creation:new(doc.ObjectId,doc.Id,()=>offered));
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
        Func<CancellationToken, Task<(List<SqlServerLetters.ObjectLetterHeader> Headers, bool More, SqlWriteFeedCursor Cursor)>> read, LetterCreationOffer? creation = null)
    {
        if (!current() || _sqlConnectionString is not { } connection || ScopedShellNonce is not { } nonce) return;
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
        TableColumnMenu.SetProtect(grid, "Тема");
        TableColumnMenu.SetKey(grid, showObject ? "letters-all-objects" : "letters-in-object");
        var open = new Button { Content = "Просмотреть письмо…", IsEnabled = false };
        WorkspaceWindowUi.StyleButton(open);
        DockPanel.SetDock(open, Dock.Bottom);
        panel.Children.Add(open);
        var create = new Button { Content = "Новое письмо", Visibility = Visibility.Collapsed, IsEnabled = false };
        if (creation is not null)
        {
            WorkspaceWindowUi.StyleButton(create);
            DockPanel.SetDock(create,Dock.Bottom);
            panel.Children.Add(create);
        }
        panel.Children.Add(grid);
        window.Content = panel;
        var cancellation = new CancellationTokenSource();
        var ended = false;
        var loading = false;
        SqlWriteFeedCursor? listCursor = null;
        void EnableOpen()
        {
            var ready=!ended && !loading && listCursor is not null && current();
            open.IsEnabled=ready && grid.SelectedItem is SqlServerLetters.ObjectLetterHeader { Key: not null };
            if(creation is null)return;
            bool pending=IsPendingLetterCreation(connection,nonce,creation);
            bool available=pending || creation.Owner() is not null && _pendingLetterCreation is null;
            create.Visibility=available?Visibility.Visible:Visibility.Collapsed;
            create.Content=pending?"Сверить создание":"Новое письмо";
            create.IsEnabled=ready && available && !_readingOrSavingLetterCreation;
        }
        create.Click+=async (_,_) =>
        {
            if(ended || loading || _readingOrSavingLetterCreation || creation is null || !current() || listCursor is not {} floor)return;
            _readingOrSavingLetterCreation=true;loading=true;EnableOpen();
            try
            {
                bool OwnerCurrent()=>!ended && current();
                var outcome=await CreateScopedLetterAsync(window,connection,nonce,floor,creation,OwnerCurrent,cancellation.Token);
                if(!OwnerCurrent())return;
                status.Text=outcome.Message;
                if(outcome.Draft is not {} basis || !basis.Cursor.IsCompletedContinuationOf(ScopedShellCursor))return;
                var editor=LetterEditorWindow.EditScopedDraft(basis,"",connection,_shellTrashOrder,OwnerCurrent);
                editor.Owner=window;editor.ShowDialog();
                if(!OwnerCurrent())return;
                var refreshed=await read(cancellation.Token);
                if(!OwnerCurrent() || !refreshed.Cursor.IsCompletedContinuationOf(ScopedShellCursor))return;
                listCursor=refreshed.Cursor;grid.ItemsSource=refreshed.Headers;
                grid.SelectedItem=refreshed.Headers.FirstOrDefault(h=>h.Key?.LetterId==basis.Key.LetterId);
            }
            catch(OperationCanceledException) when(ended){}
            catch(Exception)
            {
                if(!ended)status.Text=_pendingLetterCreation is null?"Не удалось подтвердить создание. Откройте список заново.":
                    "Не удалось сверить исход. Сверьте создание без повторной записи.";
            }
            finally { _readingOrSavingLetterCreation=false;loading=false;if(ended)cancellation.Dispose();else EnableOpen(); }
        };
        grid.SelectionChanged += (_, _) => EnableOpen();
        open.Click += async (_, _) => await OpenCard();
        async Task OpenCard()
        {
            if (ended || loading || !current() || listCursor is not { } floor ||
                grid.SelectedItem is not SqlServerLetters.ObjectLetterHeader { Key: not null } row) return;
            loading = true;
            EnableOpen();
            status.Text = "Загружаю выбранное письмо…";
            try
            {
                var card = await SqlServerLetters.ObjectLetterCardAsync(connection, nonce, floor, row, cancellation.Token);
                var plain = await Task.Run(() => LettersPdf.SnapshotBodyText(card.Letter.Body), cancellation.Token);
                if (ended) return;
                if (!ReferenceEquals(grid.SelectedItem, row) || !current() ||
                    !card.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                {
                    status.Text = "Выбор или источник изменился. Откройте список заново.";
                    return;
                }
                bool DetailCurrent()=>!ended && current() && ReferenceEquals(grid.SelectedItem,row);
                var detail=card.Draft is {} draft?LetterEditorWindow.EditScopedDraft(draft,plain,connection,_shellTrashOrder,DetailCurrent):
                    card.History is {} history?LetterEditorWindow.ViewHistorySnapshot(card.Letter,plain,connection,history,DetailCurrent):
                    LetterEditorWindow.ViewSnapshot(card.Letter,plain);
                detail.Owner=window;
                status.Text=card.Draft is null?"Письма · только просмотр.":"Правка подтверждённого черновика.";
                detail.ShowDialog();
                if(card.Draft is not null && !ended && current())
                {
                    var refreshed=await read(cancellation.Token);
                    if(!ended && current() && refreshed.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                    {
                        listCursor=refreshed.Cursor;grid.ItemsSource=refreshed.Headers;
                        status.Text=$"Писем: {refreshed.Headers.Count}. Выберите письмо.";
                    }
                }
            }
            catch (OperationCanceledException) when (ended) { }
            catch (Exception)
            {
                if (!ended) status.Text = "Версия письма или состав недоступны. Откройте список заново.";
            }
            finally
            {
                loading = false;
                if (ended) cancellation.Dispose();
                else EnableOpen();
            }
        }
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
                listCursor = snapshot.Cursor;
                grid.ItemsSource = snapshot.Headers;
                status.Text = snapshot.More ? "Показаны 200 последних писем. Выберите письмо для просмотра." :
                    snapshot.Headers.Count == 0
                        ? showObject ? "На доступных объектах нет писем." : "Писем нет." :
                    $"Писем: {snapshot.Headers.Count}. Выберите письмо для просмотра.";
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
                else EnableOpen();
            }
        }
        window.Loaded += Load;
        window.ShowDialog();
    }
}

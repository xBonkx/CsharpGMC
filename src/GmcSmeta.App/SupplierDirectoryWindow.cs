using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

// Separate directory, not the existing procurement assignment picker.
internal sealed class SupplierDirectoryWindow : Window
{
    private sealed record Entry(SqlSupplierChoice Choice)
    {
        public string Caption => $"#{Choice.Id}  •  {Choice.Name}";
    }
    private sealed record Attempt(SqlSupplierDirectoryCreateCommand Command,SqlWriteExecutionResult? Ack=null);
    private readonly string _connection,_nonce;
    private readonly Func<SqlWriteFeedCursor?> _current;
    private readonly Guid _session=Guid.NewGuid();
    private readonly OrderedWriteGate _order=new();
    private readonly ReferenceWindowOperation _operation=new();
    private readonly TextBox _search=new() { MaxLength=SqlServerSuppliers.NameLimit,MinHeight=32 };
    private readonly TextBox _name=new() { MaxLength=SqlServerSuppliers.NameLimit,MinHeight=32 };
    private readonly ListBox _list=new() { DisplayMemberPath=nameof(Entry.Caption),MinHeight=220 };
    private readonly TextBlock _hint=WorkspaceWindowUi.Hint("");
    private readonly Button _find,_next,_add,_save,_cancel,_refresh,_close;
    private SqlWriteFeedCursor _cursor;
    private SqlSupplierDirectoryCreateCommand.DirectorySnapshot? _snapshot;
    private Attempt? _pending;
    private CancellationTokenSource? _readCancellation;
    private bool _closed,_creating,_publishing;
    private long _after;
    private string _displaySearch="";

    internal SupplierDirectoryWindow(string connection,string nonce,SqlWriteFeedCursor displayed,Func<SqlWriteFeedCursor?> current)
    {
        _connection=connection; _nonce=nonce; _cursor=displayed; _current=current;
        Title="Справочник поставщиков"; Width=620; Height=490;
        MinWidth=590; MinHeight=380; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        ShowInTaskbar=false;
        WorkspaceWindowUi.ApplyChrome(this);
        AutomationProperties.SetName(_search,"Поиск поставщика");
        AutomationProperties.SetName(_name,"Наименование нового поставщика");
        AutomationProperties.SetName(_list,"Справочник поставщиков");
        _find=WorkspaceWindowUi.Button("Найти",async (_,_)=>await RefreshAsync(0));
        _next=WorkspaceWindowUi.Button("Далее",async (_,_)=>{ if (_snapshot?.Page.NextAfterId is long next) await RefreshAsync(next); });
        _add=WorkspaceWindowUi.Button("Добавить",(_,_)=>BeginCreation());
        _save=WorkspaceWindowUi.Button("Сохранить",async (_,_)=>await SaveAsync());
        WorkspaceWindowUi.StyleButton(_save,primary:true);
        _cancel=WorkspaceWindowUi.Button("Отмена",(_,_)=>CancelCreation());
        _refresh=WorkspaceWindowUi.Button("Обновить",async (_,_)=>await RefreshAsync(_after));
        _close=WorkspaceWindowUi.Button("Закрыть",(_,_)=>Close());

        var root=new DockPanel { Margin=LayoutSpacing.Get("LayoutFormDialogMargin") };
        var header=WorkspaceWindowUi.Heading(Title);
        DockPanel.SetDock(header,Dock.Top); root.Children.Add(header);
        var find=new DockPanel { Margin=LayoutSpacing.Get("LayoutFormFooterGap") };
        var paging=WorkspaceWindowUi.Buttons(_find,_next);
        DockPanel.SetDock(paging,Dock.Right); find.Children.Add(paging);
        find.Children.Add(ReferenceWindowUi.Search(_search,"Имя поставщика"));
        DockPanel.SetDock(find,Dock.Top); root.Children.Add(find);

        var editor=new StackPanel { Margin=LayoutSpacing.Get("LayoutFormFooterGap") };
        editor.Children.Add(_hint);
        editor.Children.Add(new TextBlock { Text="Наименование нового поставщика" });
        editor.Children.Add(_name);
        editor.Children.Add(WorkspaceWindowUi.Buttons(_add,_save,_cancel,_refresh,_close));
        DockPanel.SetDock(editor,Dock.Bottom); root.Children.Add(editor);
        root.Children.Add(_list);
        Content=root;
        _search.TextChanged+=(_,_) =>
        {
            if (_publishing) return;
            _after=0;
            _list.ItemsSource=null;
            _hint.Text="Нажмите «Найти», чтобы обновить список.";
            UpdateActions();
        };
        _name.TextChanged+=(_,_)=>UpdateActions();
        Closing+=(_,e)=>{ if (_pending is not null) e.Cancel=true; };
        Closed+=(_,_)=>{ _closed=true; _readCancellation?.Cancel(); };
        ReferenceWindowOperation.ProtectOwnerCloseWhile(this,()=>_pending is not null);
        Loaded+=async (_,_)=>await RefreshAsync(0);
        UpdateActions();
    }

    private SqlWriteFeedCursor RequireFloor(SqlWriteFeedCursor? retained=null)
    {
        if (_closed || _current() is not { } live)
            throw new SqlWriteDependencyException("Изменился владелец справочника поставщиков.");
        return SqlFeedSnapshot.RequireRecoveryBasis(retained??_cursor,live)!;
    }

    private bool ContextCurrent()
    {
        if (_closed || _current() is not { } live) return false;
        return live.IsCompletedContinuationOf(_cursor) || _cursor.IsCompletedContinuationOf(live);
    }

    private void UpdateActions()
    {
        bool available=ContextCurrent() && _pending is null;
        bool editable=available && _snapshot?.CreateReady==true;
        _find.IsEnabled=available && !_creating;
        _next.IsEnabled=available && !_creating && _search.Text==_displaySearch && _snapshot?.Page.NextAfterId is not null;
        _search.IsEnabled=available && !_creating;
        _name.IsEnabled=editable && _creating;
        _add.IsEnabled=editable && !_creating;
        _save.IsEnabled=editable && _creating && !string.IsNullOrWhiteSpace(_name.Text);
        _cancel.IsEnabled=available && _creating;
        _refresh.IsEnabled=ContextCurrent() && !_creating || _pending is not null;
        _refresh.Content=_pending is null?"Обновить":"Сверить запись";
        _close.IsEnabled=_pending is null;
    }

    private void BeginCreation()
    {
        if (!ContextCurrent() || _pending is not null || _snapshot?.CreateReady!=true || _creating) return;
        _creating=true;
        _hint.Text="Новый поставщик не привязывается к закупке.";
        _name.Clear(); UpdateActions(); _name.Focus();
    }

    private void CancelCreation()
    {
        if (_pending is not null) return;
        _creating=false; _name.Clear(); UpdateActions();
        _hint.Text="Создание отменено.";
    }

    private async Task RefreshAsync(long after)
    {
        if (_closed) return;
        using var operation=_operation.TryEnter(this);
        if (operation is null) return;
        using var cancellation=new CancellationTokenSource();
        _readCancellation=cancellation;
        try
        {
            if (_pending is { } pending) await ResolveAsync(pending,cancellation.Token);
            else await ReadPageAsync(after,cancellation.Token);
        }
        catch (Exception ex)
        {
            if (!_closed && !cancellation.IsCancellationRequested)
            {
                if (_pending is null) Invalidate();
                WorkspaceWindowUi.Error(this,ex,Title);
            }
        }
        finally { _readCancellation=null; UpdateActions(); }
    }

    private async Task ReadPageAsync(long after,CancellationToken token)
    {
        var floor=RequireFloor();
        var search=_search.Text;
        // A different search starts at the beginning of the physical ID page.
        if (search!=_displaySearch) after=0;
        var snapshot=await SqlSupplierDirectoryCreateCommand.ReadDirectoryAsync(_connection,_nonce,floor,search,after,token);
        RequirePublication(snapshot,floor,token);
        Publish(snapshot,search,after);
    }

    private void RequirePublication(SqlSupplierDirectoryCreateCommand.DirectorySnapshot snapshot,SqlWriteFeedCursor floor,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!snapshot.Cursor.IsCompletedContinuationOf(RequireFloor(floor)))
            throw new SqlWriteDependencyException("Справочник изменился. Нажмите «Обновить».");
    }

    private void Publish(SqlSupplierDirectoryCreateCommand.DirectorySnapshot snapshot,string search,long after)
    {
        _cursor=snapshot.Cursor; _snapshot=snapshot; _after=after; _displaySearch=search;
        _creating=false; _publishing=true;
        try
        {
            _search.Text=search;
            _name.Clear();
            var entries=snapshot.Page.Choices.Select(choice=>new Entry(choice)).ToArray();
            _list.ItemsSource=entries;
            if (snapshot.CreatedId is long created)
                _list.SelectedItem=entries.FirstOrDefault(e=>e.Choice.Id==created);
        }
        finally { _publishing=false; }
        _hint.Text=snapshot.CreateReady
            ? "Справочник загружен. Вы можете добавить поставщика."
            : "Только просмотр: защищённое создание недоступно.";
        if (snapshot.Page.NextAfterId.HasValue) _hint.Text+=" Для следующей страницы нажмите «Далее».";
        UpdateActions();
    }

    private void Invalidate()
    {
        _snapshot=null; _list.ItemsSource=null; _creating=false; _name.Clear();
        _hint.Text="Нужен новый подтверждённый снимок справочника.";
    }

    private async Task SaveAsync()
    {
        if (_closed || !_creating || _pending is not null || _snapshot?.CreateReady!=true || !ContextCurrent()) return;
        using var operation=_operation.TryEnter(this);
        if (operation is null) return;
        try
        {
            var floor=RequireFloor();
            var command=new SqlSupplierDirectoryCreateCommand(_nonce,floor,_name.Text,Guid.NewGuid(),_session);
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(_session,floor.ProtocolEpoch,
                c=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connection,c))));
            var ticket=_order.Reserve();
            var attempt=new Attempt(command);
            _pending=attempt;
            string? refusal=null;
            UpdateActions();
            try
            {
                if (!ContextCurrent()) throw new SqlWriteDependencyException("Изменился владелец справочника.");
                var result=await queue.EnqueueScoped(prepared,ticket);
                if (!ReferenceEquals(_pending,attempt)) return;
                if (!result.RequiresScopedReconciliation(_session,command.Intent))
                {
                    if (!result.Saved) { _pending=null; refusal=result.Error??"Создание отклонено."; }
                    else _pending=attempt with { Ack=result.ScopedResult };
                }
            }
            catch
            {
                ticket.DiscardIfUnused();
                if (!ticket.HasQueueAdmission) _pending=null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            if (refusal is not null)
            {
                await ReadPageAsync(0,default);
                WorkspaceWindowUi.Error(this,new SqlWriteDependencyException(refusal),Title);
                return;
            }
            if (_pending is { } pending) await ResolveAsync(pending,default);
        }
        catch (Exception ex)
        {
            if (_pending is null) Invalidate();
            if (!_closed) WorkspaceWindowUi.Error(this,ex,Title);
        }
        finally
        {
            if (_pending is not null) _hint.Text="Результат ещё не подтверждён. Нажмите «Сверить запись». Повторной записи не будет.";
            UpdateActions();
        }
    }

    private async Task ResolveAsync(Attempt pending,CancellationToken token)
    {
        if (!ReferenceEquals(_pending,pending)) throw new SqlWriteDependencyException("Изменилась собственная операция.");
        var floor=RequireFloor(pending.Command.Cursor);
        var ack=pending.Ack??await Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(_connection,_nonce,pending.Command.Intent));
        if (!ReferenceEquals(_pending,pending)) return;
        if (SqlWriteReceipt.IsConfirmedNonApplication(_session,pending.Command.Intent,ack,journalOnly:true))
        {
            _pending=null;
            await ReadPageAsync(0,token);
            WorkspaceWindowUi.Error(this,new SqlWriteDependencyException("Создание не выполнено. Можно создать новую запись."),Title);
            return;
        }

        var receipt=SqlWriteReceipt.RequireConfirmed(_session,pending.Command.Intent,ack);
        _pending=pending=pending with { Ack=ack };
        var result=await SqlSupplierDirectoryCreateCommand.ReadDirectoryAsync(_connection,_nonce,floor,"",0,token,pending.Command,receipt);
        RequirePublication(result,floor,token);
        if (!ReferenceEquals(_pending,pending) || result.CreatedId is not long id)
            throw new SqlWriteDependencyException("Не подтверждён ID нового поставщика.");
        Publish(result,"",id-1);
        _pending=null;
        if (!result.CreatedMatches || result.Page.Choices.All(c=>c.Id!=id || c.Name!=pending.Command.Name))
        {
            WorkspaceWindowUi.Error(this,new SqlWriteDependencyException("SQL подтвердил создание, но строка уже изменилась."),Title);
            return;
        }
        _hint.Text=$"Поставщик создан: #{id}.";
    }
}

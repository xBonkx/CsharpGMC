using SqlEmptyDopTrashRestoreCommand = GmcSmeta.Core.Db.SqlServerTrash.SqlEmptyDopTrashRestoreCommand;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>
/// «Корзина» (trash_dialog.py): удалённые объекты и документы, хранятся 30 дней.
/// «Вернуть» восстанавливает выделенную запись (двойной щелчок — тоже), «Удалить
/// навсегда» стирает снимок. После успешного возврата окно закрывается и главное
/// окно показывает восстановленное.
/// </summary>
public partial class TrashWindow : Window
{
    private readonly string _connectionString;
    private readonly bool _canWrite;
    private readonly Func<bool>? _legacyAdmission;
    private bool LegacyAdmissionCurrent => _scopedNonce is null &&
        (_legacyAdmission?.Invoke() ?? MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString));
    private readonly string? _scopedNonce;
    private readonly long _scopedFullId;
    private readonly Guid _scopedEpoch;
    private readonly Func<bool>? _scopedReadCurrent;
    private readonly SqlWriteFeedCursor? _scopedReadFloor;
    private SqlWriteFeedCursor? _scopedDisplayedCursor;
    private bool ScopedReadCurrent => _scopedReadCurrent?.Invoke() ?? true;
    internal SqlStageRestoreCommand.Original? ScopedSelection { get; private set; }
    internal SqlStageRestoreCommand.BatchOriginal? ScopedRestoreBatch { get; private set; }
    internal SqlTrashForgetCommand.Original? ScopedForgetSelection { get; private set; }
    internal IReadOnlyList<SqlTrashForgetCommand.Original>? ScopedForgetBatch { get; private set; }
    internal SqlStandaloneTrashRestoreCommand.Original? ScopedStandaloneSelection { get; private set; }
    internal SqlEmptyDopTrashRestoreCommand.Original? ScopedEmptyDopSelection { get; private set; }
    private string _revision = "";
    private bool _commitUncertain;
    private bool _mutationBusy;
    private CancellationTokenSource? _loadCancellation;

    /// <summary>("object" | "contract", новый id) для главного окна, как TrashDialog.restored.</summary>
    public SqlServerTrash.RestoredItem? Restored { get; private set; }

    public TrashWindow(string connectionString, Func<bool>? legacyAdmission = null)
        : this(connectionString, null, 0, Guid.Empty, legacyAdmission) { }

    // Scoped mode is a selector only. The existing estimate owner executes
    // the confirmed command after this dialog closes, through its own FIFO.
    internal TrashWindow(string connectionString, string? scopedNonce, long fullId, Guid epoch,
        Func<bool>? legacyAdmission = null, Func<bool>? scopedReadCurrent = null,
        SqlWriteFeedCursor? scopedReadFloor = null)
    {
        _connectionString = connectionString;
        _legacyAdmission = legacyAdmission;
        _scopedNonce = scopedNonce;
        _scopedFullId = fullId;
        _scopedEpoch = epoch;
        _scopedReadCurrent = scopedReadCurrent;
        _scopedReadFloor = scopedReadFloor;
        if (scopedNonce is not null)
        {
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, scopedNonce);
            if (fullId < 0 || epoch == Guid.Empty) throw new ArgumentException("Exact scoped trash context required.");
        }
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString);
        _canWrite = scopedNonce is not null || SqlSchemaCompatibility.IsWritablePilot(builder.InitialCatalog, builder.DataSource);
        InitializeComponent();
        if (scopedNonce is not null)
        {
            DocumentEntryNumberColumn.Visibility = Visibility.Visible;
            if(fullId==0)
                TrashGrid.SelectionMode=System.Windows.Controls.DataGridSelectionMode.Extended;
            System.Windows.Controls.ToolTipService.SetShowOnDisabled(ForgetButton,true);
            Title = fullId == 0 ? "Корзина" : "Корзина — этапы открытого КП и отдельные записи";
            System.Windows.Controls.ToolTipService.SetShowOnDisabled(RestoreButton, true);
        }
        TrashGrid.SelectionChanged += (_, _) => RefreshSelectionButtons();
        RestoreButton.IsEnabled = ForgetButton.IsEnabled = false;
        EmptyText.Text = "Загрузка корзины…";
        EmptyText.Visibility = Visibility.Visible;
        Loaded += async (_, _) => await SafeReloadAsync();
        Closed += (_, _) => _loadCancellation?.Cancel();
    }

    private async Task SafeReloadAsync()
    {
        if (_loadCancellation is not null || !ScopedReadCurrent || (_scopedNonce is null && !LegacyAdmissionCurrent)) return;
        _revision = "";
        RestoreButton.IsEnabled = ForgetButton.IsEnabled = false;
        TrashGrid.ItemsSource = null;
        EmptyText.Text = "Загрузка корзины…";
        EmptyText.Visibility = Visibility.Visible;
        using var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            var floor = _scopedDisplayedCursor ?? _scopedReadFloor;
            var snapshot = await Task.Run(async () =>
            {
                IReadOnlyList<SqlServerTrash.TrashEntry> entries;
                var revision = "";
                SqlWriteFeedCursor? cursor = null;
                if (_scopedNonce is { } nonce)
                    (entries, cursor) = await SqlServerTrash.ReadOwnedStageListAsync(_connectionString, nonce,
                        _scopedFullId, _scopedEpoch, token, includeStandalone: true, displayed: floor).ConfigureAwait(false);
                else
                    (entries, revision) = SqlServerTrash.ReadSnapshot(_connectionString, token);
                var rows = new List<Row>(entries.Count);
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    rows.Add(new Row(entry));
                }
                return (Rows: rows, Revision: revision, Cursor: cursor);
            }, token);
            if (token.IsCancellationRequested || !IsLoaded) return;
            if (_scopedNonce is null && !LegacyAdmissionCurrent) return;
            if (!ScopedReadCurrent) return;
            TrashGrid.ItemsSource = snapshot.Rows;
            var hasData = snapshot.Rows.Count > 0;
            EmptyText.Text = "Корзина пуста — ничего не удаляли.";
            EmptyText.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;
            if (hasData) TrashGrid.SelectedIndex = 0;
            if (!ScopedReadCurrent)
            {
                TrashGrid.ItemsSource = null;
                EmptyText.Text = "Контекст корзины изменился. Откройте её повторно.";
                EmptyText.Visibility = Visibility.Visible;
                return;
            }
            if (!_commitUncertain && _canWrite && (_scopedNonce is not null || LegacyAdmissionCurrent))
            {
                _scopedDisplayedCursor = snapshot.Cursor;
                _revision = snapshot.Revision;
            }
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || !IsLoaded) return;
            var ticket = new ErrorLog().Record(ErrorCategory.SqlFailure, ex);
            EmptyText.Text = "Невозможно перечитать корзину. " + ticket.Notification;
            EmptyText.Visibility = Visibility.Visible;
            MessageBox.Show(this, EmptyText.Text, "Корзина", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _loadCancellation = null;
            RefreshSelectionButtons();
        }
    }

    private void RefreshSelectionButtons()
    {
        var ready = _canWrite && IsLoaded && ScopedReadCurrent && _loadCancellation is null && !_mutationBusy &&
            !_commitUncertain;
        ApplySelectionButtons(ready);
    }

    private void ApplySelectionButtons(bool ready)
    {
        if (_scopedNonce is null)
        {
            RestoreButton.IsEnabled = ForgetButton.IsEnabled = ready && LegacyAdmissionCurrent &&
                !string.IsNullOrWhiteSpace(_revision) && TrashGrid.SelectedItems.Count == 1 &&
                TrashGrid.SelectedItem is Row;
            return;
        }
        // The scoped click routes already require a complete displayed cursor.
        ready = ready && _scopedDisplayedCursor is { IsPartial: false };
        PresentScopedSelection(ready);
    }

    private void PresentScopedSelection(bool ready)
    {
        var items = TrashGrid.SelectedItems;
        var row = ready && items.Count == 1 ? TrashGrid.SelectedItem as Row : null;
        Row[] selected = [];
        var multiple = false;
        var hasProtected = items.Count == 1 && items[0] is Row only && IsProtected(only);
        if (items.Count > 1)
        {
            var rows = items.OfType<Row>();
            var limit = Math.Max(SqlTrashForgetCommand.OrdinaryBatchLimit,
                Math.Max(SqlServerTrash.StageForgetChainLimit, SqlStageRestoreCommand.RestoreBatchLimit));
            // An over-limit prefix must never enable a batch. Keep OfType semantics
            // for placeholders and check the whole selection for a protected tooltip.
            var canCheckBatch = ready && _scopedFullId == 0 &&
                (items.Count <= limit || !rows.Skip(limit).Any());
            if (canCheckBatch) selected = rows.ToArray();
            multiple = canCheckBatch ? selected.Length > 1 : rows.Skip(1).Any();
            hasProtected = canCheckBatch ? selected.Any(IsProtected) : rows.Any(IsProtected);
        }
        RestoreButton.IsEnabled = ready && (row is not null && CanSelectScoped(row, forget: false) || CanSelectRestoreBatch(selected));
        ForgetButton.IsEnabled = ready && (row is not null && CanSelectScoped(row, forget: true) || CanSelectBatch(selected));
        ForgetButton.ToolTip = hasProtected
            ? "Окончательное удаление этого снимка пока недоступно. Запись остаётся в корзине."
            : multiple
            ?$"Обычные независимые записи (до {SqlTrashForgetCommand.OrdinaryBatchLimit}) или непрерывная цепочка удалённых этапов одного КП. ДС проверяются отдельно." : null;
        RestoreButton.ToolTip=multiple
            ?$"Восстановление группы доступно только для этапов одного КП (до {SqlStageRestoreCommand.RestoreBatchLimit})."
            : row?.Entry is { IsPairedEmptyDop: true, PairedEmptyDopRestoreAvailable: false }
            ? "Восстановление допсоглашения пока не допущено на этом подключении. Запись остаётся в корзине."
            : row?.Entry is { IsProtectedEmptyFolder: true, EmptyFolderRestoreAvailable:false }
            ? "Восстановление этой папки недоступно на текущем подключении. Запись остаётся в корзине."
            : row is { ProtectedKpSnapshot: true, ProtectedKpRestoreAvailable: false }
            ? "Восстановление этого КП пока не допущено на данном подключении. Запись остаётся в корзине." : null;
        static bool IsProtected(Row candidate) => candidate.ProtectedKpSnapshot || candidate.Entry.IsProtectedEmptyFolder;
    }

    private bool CanSelectBatch(IReadOnlyCollection<Row> rows) =>
        _scopedFullId==0&&rows.Count>=2&&!rows.Any(row=>row.ProtectedKpSnapshot)&&!rows.Any(row=>row.Entry.IsProtectedEmptyFolder)&&(
            rows.Count<=SqlTrashForgetCommand.OrdinaryBatchLimit&&
            rows.All(row=>!row.Entry.IsPairedEmptyDop&&row.Entry.StageOf is null&&row.Entry.Kind is "object" or "contract")||
            rows.Count<=SqlServerTrash.StageForgetChainLimit&&rows.First().Entry.StageOf is long full&&full>0&&
            rows.All(row=>row.Entry.Kind=="contract"&&!row.Entry.IsPairedEmptyDop&&row.Entry.StageOf==full&&row.Entry.StageForgetCandidate&&row.Entry.Rows>0));

    private bool CanSelectRestoreBatch(IReadOnlyCollection<Row> rows) =>
        _scopedFullId==0 && rows.Count is >=2 and <=SqlStageRestoreCommand.RestoreBatchLimit &&
        rows.First().Entry.StageOf is long full && rows.All(row=>row.Entry.Kind=="contract"&&!row.Entry.IsPairedEmptyDop&&
            !row.Entry.IsEmptyRestSnapshot&&!row.ProtectedKpSnapshot&&row.Entry.StageOf==full);

    private bool CanSelectScoped(Row row, bool forget)
    {
        if (row.Entry.IsEmptyRestSnapshot && forget) return false;
        if (row.Entry.IsProtectedEmptyFolder)
            return !forget && row.Entry.EmptyFolderRestoreAvailable && row.Entry.StageOf is null;
        if (row.ProtectedKpSnapshot)
            return !forget && row.ProtectedKpRestoreAvailable && row.Entry.StageOf is null;
        if (row.Entry.IsPairedEmptyDop)
            return row.Entry.PairedEmptyDopRestoreAvailable && row.Entry.StageOf is null && (forget || row.Entry.DaysLeft > 0);
        return (row.Entry.StageOf is not long parent || _scopedFullId == 0 || parent == _scopedFullId) &&
            (!forget || row.Entry.StageOf is null || row.Entry.StageForgetCandidate);
    }

    private long? CurrentId() => TrashGrid.SelectedItem is Row row ? row.Id : null;

    // Do not let a close/cancel or a second action abandon an outstanding
    // mutation acknowledgement. Read-only initial loading remains cancellable.
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_mutationBusy) e.Cancel = true;
    }

    private void BeginMutation()
    {
        _mutationBusy = true;
        _revision = "";
        TrashGrid.IsEnabled = false;
        RestoreButton.IsEnabled = ForgetButton.IsEnabled = false;
        EmptyText.Text = "Операция в SQL Server…";
        EmptyText.Visibility = Visibility.Visible;
    }

    private void EndMutation()
    {
        _mutationBusy = false;
        TrashGrid.IsEnabled = true;
        RefreshSelectionButtons();
    }

    private async void Restore_Click(object sender, RoutedEventArgs e) => await RestoreAsync();

    private async void Forget_Click(object sender, RoutedEventArgs e) => await ForgetAsync();

    private async Task RestoreAsync()
    {
        if (_scopedNonce is { } nonce)
        {
            if(TrashGrid.SelectedItems.Count>1) await SelectScopedBatchAsync(nonce,forget:false);
            else await SelectScopedStageAsync(nonce);
            return;
        }
        if (!LegacyAdmissionCurrent || !_canWrite || !IsLoaded || _loadCancellation is not null || _mutationBusy || _commitUncertain ||
            string.IsNullOrWhiteSpace(_revision) || TrashGrid.SelectedItems.Count != 1 ||
            TrashGrid.SelectedItem is not Row row) return;
        var id = row.Id;
        var revision = _revision;
        if (MessageBox.Show(this, $"Восстановить «{row.Title}»?\nКарточка: {row.ObjectName}. Позиций: {row.RowsText}.\n" +
                "Записи получат новые ID. Связанные архивы, движения и файлы проверяются на сервере. " +
                "При обнаружении защищённых зависимостей операция будет отменена.",
                "Восстановление из корзины", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!LegacyAdmissionCurrent || !_canWrite || !IsLoaded || _loadCancellation is not null || _mutationBusy || _commitUncertain ||
            _revision != revision || TrashGrid.SelectedItems.Count != 1 ||
            !ReferenceEquals(TrashGrid.SelectedItem, row)) return;
        BeginMutation();
        try
        {
            if (!LegacyAdmissionCurrent) return;
            Restored = await Task.Run(() => SqlServerTrash.Restore(_connectionString, id, revision));
        }
        catch (Exception ex)
        {
            var ticket = new ErrorLog().Record(
                ex is TrashCommitUnknownException ? ErrorCategory.SqlCommitUnknown : ErrorCategory.TrashRejected,
                ex);
            if (ex is TrashCommitUnknownException) BlockUncertainCommit();
            MessageBox.Show(this, ticket.Notification + (_commitUncertain ?
                "\nНе повторяйте восстановление до проверки объекта на сервере." : ""),
                "Корзина", MessageBoxButton.OK, MessageBoxImage.Warning);
            await SafeReloadAsync();
        }
        finally { EndMutation(); }
        if (Restored is not null) DialogResult = true; // main window opens the restored item
    }

    private async Task SelectScopedStageAsync(string nonce, bool forget = false)
    {
        if (!_canWrite || !IsLoaded || !ScopedReadCurrent || _loadCancellation is not null || _mutationBusy || _commitUncertain ||
            _scopedDisplayedCursor is not { IsPartial: false } shown ||
            TrashGrid.SelectedItems.Count != 1 || TrashGrid.SelectedItem is not Row row ||
            !CanSelectScoped(row, forget)) return;
        using var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        var token = cancellation.Token;
        RestoreButton.IsEnabled = ForgetButton.IsEnabled = false;
        TrashGrid.IsEnabled = false;
        EmptyText.Text = forget || row.Entry.StageOf is null ? "Проверка снимка корзины…" : "Проверка этапа и распределения…";
        EmptyText.Visibility = Visibility.Visible;
        bool SameSelection() => !token.IsCancellationRequested && IsLoaded && ScopedReadCurrent &&
            ReferenceEquals(TrashGrid.SelectedItem, row) && ReferenceEquals(_scopedDisplayedCursor, shown);
        var reload = false;
        var accepted = false;
        SqlStageRestoreCommand.Original? original = null;
        SqlTrashForgetCommand.Original? discard = null;
        SqlStandaloneTrashRestoreCommand.Original? standalone = null;
        SqlEmptyDopTrashRestoreCommand.Original? paired = null;
        try
        {
            if (forget)
                discard = await SqlTrashForgetCommand.CaptureOwnedEntryAsync(_connectionString, nonce,
                    row.Entry, _scopedEpoch, token, shown);
            else if (row.Entry.IsPairedEmptyDop)
                paired = await SqlEmptyDopTrashRestoreCommand.CaptureOwnedEntryAsync(_connectionString, nonce,
                    row.Entry, shown, token);
            else if (row.Entry.StageOf is null)
                standalone = await SqlStandaloneTrashRestoreCommand.CaptureOwnedEntryAsync(_connectionString, nonce,
                    row.Entry, _scopedEpoch, token, shown);
            else
                original = await SqlStageRestoreCommand.CaptureOwnedEntryAsync(_connectionString, nonce,
                    row.Entry, row.Entry.StageOf!.Value, _scopedEpoch, token, shown);
            if (!SameSelection()) return;
            var caption = forget ? "Удалить навсегда" : paired is not null ? "Восстановление допсоглашения" :
                standalone is not null ? "Восстановление из корзины" : original?.RestDeletion is not null ?
                    "Восстановление пустого остатка" : "Восстановление этапа";
            var details = forget
                ? (discard?.Stage is not null ? "Неподписанный этап уже удалён. Исходное КП и его этапы не изменятся. " : "")+
                    "Снимок будет удалён без возможности возврата. Связанные архивы и файлы проверяются на сервере."
                : paired is not null
                    ? "Допсоглашение вернётся в исходный договор и получит новый ID. Другая карточка не создаётся."
                : standalone is not null
                    ? "Записи получат новые ID. Связи и защищённые данные проверяются на сервере." +
                        (standalone.Entry.Kind == "contract" && !standalone.DestinationExists
                            ? " Исходная карточка отсутствует, будет создана новая." : "")
                    : original?.RestDeletion is not null
                        ? "Пустой автоматический остаток вернётся в исходное КП с новым ID. Распределение и суммы не изменятся."
                        : "Этап получит новый ID, распределение и остаток будут пересчитаны.";
            if (!forget && standalone is { ProcurementCount: > 0 } withProcurement)
                details += $" Закупочных записей: {withProcurement.ProcurementCount}. Плановые и фактические цены, поставщики и реквизиты сохранятся.";
            if (!forget && standalone is { HasLegacyArea: true })
                details += " Свёртка м² и исходные строки будут восстановлены вместе с КП.";
            if(!forget && paired?.Family.RetainedActs?.SelectedContribution is { } contribution)
                details+=$" Сумма ДС {GmcSmeta.Core.Money.Format(contribution.Totals.Total)} ₽ вернётся в договор. Итоги остальных документов не изменятся.";
            var entryLabel = !forget && (standalone is not null || paired is not null) && row.DocumentEntryNumber.Length > 0
                ? $"Запись №{row.DocumentEntryNumber}. " : "";
            if (MessageBox.Show(this,
                $"{(forget ? "Удалить навсегда" : "Восстановить")} «{row.Title}»?\nКарточка: {row.ObjectName}. Позиций: {row.RowsText}.\n" +
                entryLabel + details + " При изменении исходных данных операция будет отклонена.",
                caption, MessageBoxButton.YesNo, forget ? MessageBoxImage.Warning : MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;
            accepted = SameSelection();
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || !IsLoaded) return;
            reload = true;
            var ticket = new ErrorLog().Record(ErrorCategory.TrashRejected, ex);
            MessageBox.Show(this, ex is SqlWriteDependencyException ? ex.Message : ticket.Notification,
                "Корзина", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _loadCancellation = null;
            if (IsLoaded && !token.IsCancellationRequested)
            {
                TrashGrid.IsEnabled = true;
                RefreshSelectionButtons();
                EmptyText.Visibility = Visibility.Collapsed;
            }
        }
        if (accepted && SameSelection())
        {
            ScopedSelection = original;
            ScopedForgetSelection = discard;
            ScopedStandaloneSelection = standalone;
            ScopedEmptyDopSelection = paired;
            DialogResult = true;
        }
        else if (reload && IsLoaded) await SafeReloadAsync();
    }

    private async Task SelectScopedBatchAsync(string nonce,bool forget)
    {
        if(!_canWrite || !IsLoaded || !ScopedReadCurrent || _loadCancellation is not null || _mutationBusy || _commitUncertain ||
            _scopedDisplayedCursor is not { IsPartial:false } shown) return;
        var batchLimit = forget
            ? Math.Max(SqlTrashForgetCommand.OrdinaryBatchLimit, SqlServerTrash.StageForgetChainLimit)
            : SqlStageRestoreCommand.RestoreBatchLimit;
        // Count only typed rows (the selection can contain placeholders). Reject an
        // over-limit prefix before sorting or materializing; both checks run on the UI thread.
        bool FitsBatchLimit(int maxRows) => TrashGrid.SelectedItems.Count <= maxRows ||
            !TrashGrid.SelectedItems.OfType<Row>().Skip(maxRows).Any();
        if (!FitsBatchLimit(batchLimit)) return;
        var selected=TrashGrid.SelectedItems.OfType<Row>().OrderBy(row=>row.Id).ToArray();
        if(forget?!CanSelectBatch(selected):!CanSelectRestoreBatch(selected)) return;
        using var cancellation=new CancellationTokenSource();
        _loadCancellation=cancellation;
        var token=cancellation.Token;
        RestoreButton.IsEnabled=ForgetButton.IsEnabled=false;
        TrashGrid.IsEnabled=false;
        EmptyText.Text=forget?"Проверка выбранных снимков корзины…":"Проверка этапов и общего распределения…";
        EmptyText.Visibility=Visibility.Visible;
        bool SameSelection()=>!token.IsCancellationRequested && IsLoaded && ScopedReadCurrent &&
            ReferenceEquals(_scopedDisplayedCursor,shown) &&
            FitsBatchLimit(selected.Length) &&
            selected.SequenceEqual(TrashGrid.SelectedItems.OfType<Row>().OrderBy(row=>row.Id));
        IReadOnlyList<SqlTrashForgetCommand.Original>? batch=null;
        SqlStageRestoreCommand.BatchOriginal? group=null;
        bool accepted=false,reload=false;
        try
        {
            var entries=selected.Select(row=>row.Entry).ToArray();
            if(forget) batch=await SqlTrashForgetCommand.CaptureOwnedEntriesAsync(_connectionString,nonce,entries,_scopedEpoch,token,shown);
            else group=await SqlStageRestoreCommand.CaptureOwnedEntriesAsync(_connectionString,nonce,entries,_scopedEpoch,token,shown);
            if(!SameSelection()) return;
            var details=string.Join("\n",selected.Take(16).Select(row=>$"№{row.Id}: {row.ObjectName} — {row.Title} (позиций: {row.RowsText})"));
            if(selected.Length>16) details+=$"\nЕщё {selected.Length-16} выделенных этапов того же КП.";
            var action=forget?"Удалить навсегда":"Восстановить";
            var warning=forget?"Снимки будут удалены без возможности возврата. Действующие КП и оставшиеся этапы не изменятся.":
                "Все этапы получат новые ID. Общее распределение и остаток будут пересчитаны один раз.";
            accepted=MessageBox.Show(this,$"{action} все {selected.Length} записей?\n{details}\n"+
                warning+" При изменении или защите хотя бы одной записи все останутся в корзине.",
                action,MessageBoxButton.YesNo,forget?MessageBoxImage.Warning:MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes && SameSelection();
        }
        catch(Exception ex)
        {
            if(token.IsCancellationRequested || !IsLoaded) return;
            reload=true;
            var ticket=new ErrorLog().Record(ErrorCategory.TrashRejected,ex);
            MessageBox.Show(this,ex is SqlWriteDependencyException?ex.Message:ticket.Notification,
                "Корзина",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally
        {
            _loadCancellation=null;
            if(IsLoaded && !token.IsCancellationRequested)
            {
                TrashGrid.IsEnabled=true;
                RefreshSelectionButtons();
                EmptyText.Visibility=Visibility.Collapsed;
            }
        }
        if(accepted && (batch is not null||group is not null) && SameSelection())
        {
            ScopedForgetBatch=batch;
            ScopedRestoreBatch=group;
            DialogResult=true;
        }
        else if(reload && IsLoaded) await SafeReloadAsync();
    }

    private async Task ForgetAsync()
    {
        if (_scopedNonce is { } nonce)
        {
            if(TrashGrid.SelectedItems.Count>1) await SelectScopedBatchAsync(nonce,forget:true);
            else await SelectScopedStageAsync(nonce, forget: true);
            return; // no legacy fallback in scoped selector
        }
        if (!LegacyAdmissionCurrent || !_canWrite || !IsLoaded || _loadCancellation is not null || _mutationBusy || _commitUncertain ||
            string.IsNullOrWhiteSpace(_revision) || TrashGrid.SelectedItems.Count != 1 ||
            TrashGrid.SelectedItem is not Row row) return;
        var id = row.Id;
        var revision = _revision;
        if (MessageBox.Show(this, $"Удалить навсегда «{row.Title}»?\nКарточка: {row.ObjectName}. Позиций: {row.RowsText}.\n" +
                "Снимок будет удалён без возможности возврата. Связанные архивы и файлы проверяются на сервере.",
                "Удалить навсегда", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!LegacyAdmissionCurrent || !_canWrite || !IsLoaded || _loadCancellation is not null || _mutationBusy ||
            _revision != revision || TrashGrid.SelectedItems.Count != 1 ||
            !ReferenceEquals(TrashGrid.SelectedItem, row) || _commitUncertain) return;
        BeginMutation();
        try
        {
            if (!LegacyAdmissionCurrent) return;
            if (!await Task.Run(() => SqlServerTrash.Forget(_connectionString, id, revision)))
                throw new InvalidOperationException("Запись корзины уже отсутствует. Обновите список.");
        }
        catch (Exception ex)
        {
            if (ex is TrashCommitUnknownException) BlockUncertainCommit();
            var ticket = new ErrorLog().Record(
                ex is TrashCommitUnknownException ? ErrorCategory.SqlCommitUnknown : ErrorCategory.TrashRejected, ex);
            MessageBox.Show(this, ticket.Notification + (_commitUncertain ?
                "\nНе повторяйте удаление до проверки состояния сервера." : ""),
                "Корзина", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            try { await SafeReloadAsync(); }
            finally { EndMutation(); }
        }
    }

    private void BlockUncertainCommit()
    {
        _commitUncertain = true;
        _revision = "";
        RestoreButton.IsEnabled = false;
        ForgetButton.IsEnabled = false;
    }

    private async void TrashGrid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            System.Windows.Controls.ItemsControl.ContainerFromElement(TrashGrid, source)
                is System.Windows.Controls.DataGridRow row &&
            row.Item is Row entry && entry.Id == CurrentId())
            await RestoreAsync();
    }

    /// <summary>Строка таблицы с отображением как в Python (дата · пользователь, «N дн.»).</summary>
    private sealed record Row(SqlServerTrash.TrashEntry Entry)
    {
        public long Id => Entry.Id;
        public bool ProtectedKpSnapshot => Entry.IsProcurementKpSnapshot || Entry.IsLegacyAreaKpSnapshot;
        public bool ProtectedKpRestoreAvailable =>
            Entry.IsProcurementKpSnapshot && Entry.ProcurementSnapshotRestoreAvailable ||
            Entry.IsLegacyAreaKpSnapshot && Entry.LegacyAreaSnapshotRestoreAvailable;
        public string DocumentEntryNumber => Entry is { Kind: "contract", StageOf: null } || Entry.IsProtectedEmptyFolder
            ? Entry.Id.ToString(CultureInfo.InvariantCulture) : "";
        public string KindText => Entry.IsPairedEmptyDop ? "Допсоглашение" : Entry.Kind == "object" ? "Карточка" : "Документ";
        public string Title => Entry.Title;
        public string ObjectName => Entry.ObjectName;
        public string RowsText => Entry.Rows.ToString(CultureInfo.InvariantCulture);
        public string DeletedText => Entry.DeletedAt is DateTime at
            ? $"{at:dd.MM.yyyy HH:mm} · {Entry.DeletedBy}" : "";
        public string DaysLeftText => $"{Entry.DaysLeft} дн.";
    }
}

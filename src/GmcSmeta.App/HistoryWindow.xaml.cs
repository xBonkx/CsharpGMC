using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// «История изменений» (history_dialog.py): только чтение dbo.change_log. Для
/// документа — его строки и строки его объекта (ведомости, выдача, сам объект),
/// для null — последние 3000 записей всей базы. Поиск идёт по уже загруженным
/// строкам, без повторного запроса в SQL.
/// </summary>
public partial class HistoryWindow : Window
{
    private static readonly Brush DeleteTint = Frozen(0xFE, 0xEC, 0xEC);
    private static readonly Brush UndoTint = Frozen(0xFF, 0xF7, 0xE6);
    private static readonly Brush CreateTint = Frozen(0xEC, 0xFD, 0xF3);

    private IReadOnlyList<Row> _all = Array.Empty<Row>();
    private readonly GridSearchDebounce _searchTimer;
    private string _summaryText = "";
    private bool _historyLoaded;
    private bool _closed;
    private bool _contextRevoked;
    private long _filterGeneration;
    private Func<bool>? _initialPublicationCurrent;
    // Last complete cursor actually published, even if a refresh clears the projection.
    private SqlWriteFeedCursor? _acceptedHistoryCursor;
    private readonly Func<Task>? _refreshOwnedHistory;
    private readonly bool _globalHistory;
    private bool _historyNeedsRefresh;
    private CancellationTokenSource? _loadCancellation;
    private readonly Func<bool>? _scopedContextCurrent;
    private readonly Func<SqlWriteFeedCursor?>? _scopedCursor;

    public HistoryWindow(string connectionString, long? contractId = null)
        : this(connectionString, contractId, null, null, null, null, null) { }

    internal HistoryWindow(string connectionString, long? contractId, long? expectedObjectId, string? nonce,
        SqlWriteFeedCursor? displayed, Func<bool>? scopedContextCurrent, Func<SqlWriteFeedCursor?>? scopedCursor)
    {
        if (nonce is not null)
        {
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, nonce);
            ArgumentNullException.ThrowIfNull(scopedContextCurrent);
            ArgumentNullException.ThrowIfNull(scopedCursor);
            if (displayed is not { IsPartial: false }) throw new ArgumentException("Exact history cursor required.", nameof(displayed));
        }
        _globalHistory = !contractId.HasValue;
        _scopedContextCurrent = scopedContextCurrent;
        _scopedCursor = scopedCursor;
        _searchTimer = GridSearchDebounce.Create(ApplyFilter, () => _historyLoaded && IsLoaded);
        InitializeComponent();

        TitleText.Text = Title;
        SubtitleText.Text = "Загрузка истории…";
        Loaded += async (_, _) => await LoadHistoryAsync(connectionString, contractId,
            expectedObjectId, nonce, displayed);
        _refreshOwnedHistory = nonce is not null
            ? () => LoadHistoryAsync(connectionString, contractId, expectedObjectId, nonce, displayed)
            : null;
        Activated += async (_, _) =>
        {
            if (_historyLoaded) CheckHistoryContext();
            if (_historyNeedsRefresh && !_contextRevoked && _refreshOwnedHistory is { } refresh)
                await refresh();
        };
        Closed += (_, _) => { _closed = true; _loadCancellation?.Cancel(); _searchTimer.Stop(); };
    }

    private async Task LoadHistoryAsync(string connectionString, long? contractId,
        long? expectedObjectId, string? nonce, SqlWriteFeedCursor? displayed)
    {
        if (_loadCancellation is not null || (_historyLoaded && _refreshOwnedHistory is null) ||
            !CheckHistoryOwner()) return;
        if (nonce is not null)
        {
            var live = _scopedCursor?.Invoke();
            if (live?.IsCompletedContinuationOf(displayed) != true)
            {
                RevokeHistoryContext();
                return;
            }
            if (_acceptedHistoryCursor is { } accepted && !accepted.IsCompletedContinuationOf(live) &&
                !live.IsCompletedContinuationOf(accepted))
            {
                RevokeHistoryContext();
                return;
            }
            displayed = SqlFeedSnapshot.RequireRecoveryBasis(live, _acceptedHistoryCursor);
        }
        using var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        _historyNeedsRefresh = false;
        var token = cancellation.Token;
        bool RequestCurrent() => !_closed && IsLoaded && !token.IsCancellationRequested &&
            ReferenceEquals(_loadCancellation, cancellation);
        try
        {
            if (_refreshOwnedHistory is not null)
            {
                ClearHistoryRows();
                if (!RequestCurrent() || !CheckHistoryOwner()) return;
                SubtitleText.Text = "Загрузка истории…";
                if (!RequestCurrent() || !CheckHistoryOwner()) return;
                EmptyText.Visibility = Visibility.Collapsed;
            }
            if (!RequestCurrent() || !CheckHistoryOwner()) return;
            var snapshot = await Task.Run(() =>
            {
                var (data, cursor) = nonce is not null
                    ? SqlServerHistory.ReadOwnedSchema32OnWorker(connectionString, nonce, contractId, expectedObjectId, displayed, token: token)
                    : (SqlServerHistory.ReadSnapshot(connectionString, contractId, token: token), (SqlWriteFeedCursor?)null);
                var scope = data.Scope;
                if (contractId.HasValue && scope is null)
                    return (Scope: scope, Rows: Array.Empty<Row>(), Cursor: cursor);
                var prefixes = scope is null ? Array.Empty<string>() : new[]
                {
                    $"{scope.Title} / ",
                    $"{scope.Title}: ",
                    $"{scope.ObjectName} / {scope.Title} / ",
                };
                var entries = data.Entries;
                var rows = new Row[entries.Count];
                for (var i = 0; i < entries.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    rows[i] = new Row(entries[i], prefixes);
                }
                return (Scope: scope, Rows: rows, Cursor: cursor);
            }, token);
            bool PublicationCurrent()
            {
                if (!RequestCurrent() || !CheckHistoryOwner()) return false;
                if (nonce is null) return true;
                if (snapshot.Cursor?.IsCompletedContinuationOf(displayed) != true) return RevokeHistoryContext();
                var liveFloor = _scopedCursor?.Invoke();
                if (!snapshot.Cursor.IsCompletedContinuationOf(liveFloor))
                    return RejectStaleHistory(snapshot.Cursor, liveFloor);
                return true;
            }
            if (!PublicationCurrent()) return;
            _initialPublicationCurrent = PublicationCurrent;
            var scope = snapshot.Scope;
            if (contractId.HasValue && scope is null)
            {
                Title = "История документа";
                if (!PublicationCurrent()) return;
                TitleText.Text = Title;
                if (!PublicationCurrent()) return;
                SubtitleText.Text = "Документ не найден.";
                if (!PublicationCurrent()) return;
                EmptyText.Text = "Документ не найден или уже удалён.";
                if (PublicationCurrent())
                {
                    if (nonce is not null)
                    {
                        // This exact Snapshot did not find the requested document under
                        // its pinned object. Reopening must capture a new owner.
                        _contextRevoked = true;
                        _acceptedHistoryCursor = null;
                    }
                    EmptyText.Visibility = Visibility.Visible;
                }
                return;
            }
            if (scope is not null) Title = $"История: {scope.Title}";
            if (!PublicationCurrent()) return;
            TitleText.Text = Title;
            if (!PublicationCurrent()) return;
            _all = snapshot.Rows;
            _summaryText = scope is null
                ? $"Все действия в базе — последние {SqlServerHistory.Limit}"
                : $"{scope.ObjectName} · всё, что меняли в этом документе (и ведомости объекта), свежее сверху";
            if (_refreshOwnedHistory is not null) _summaryText += " · F5 — обновить";
            _historyLoaded = true;
            // Search may change while the initial exact snapshot is being
            // displayed. Reuse that same checked snapshot for the new query.
            bool applied;
            string query;
            do
            {
                query = SearchBox.Text;
                applied = await TryApplyFilterAsync();
            } while (!applied && PublicationCurrent() && ReferenceEquals(_all, snapshot.Rows) && SearchBox.Text != query);
            if (applied && PublicationCurrent())
                _acceptedHistoryCursor = snapshot.Cursor;
            else if (RequestCurrent() && CheckHistoryOwner() && ReferenceEquals(_all, snapshot.Rows))
            {
                ClearHistoryRows();
                if (RequestCurrent() && CheckHistoryOwner()) _historyNeedsRefresh = true;
            }
        }
        catch (Exception ex)
        {
            // SQL cancellation may surface as SqlException rather than OperationCanceledException.
            if (!RequestCurrent() || !CheckHistoryOwner()) return;
            ClearHistoryRows();
            if (!RequestCurrent() || !CheckHistoryOwner()) return;
            SubtitleText.Text = _refreshOwnedHistory is null
                ? "Не удалось загрузить историю." : "Не удалось загрузить историю. F5 — повторить.";
            if (!RequestCurrent() || !CheckHistoryOwner()) return;
            EmptyText.Text = ex.Message;
            if (RequestCurrent() && CheckHistoryOwner()) EmptyText.Visibility = Visibility.Visible;
        }
        finally
        {
            _initialPublicationCurrent = null;
            if (ReferenceEquals(_loadCancellation, cancellation)) _loadCancellation = null;
        }
    }

    private bool CheckHistoryOwner()
    {
        if (_closed || !IsLoaded || _contextRevoked) return false;
        if (_scopedContextCurrent?.Invoke() == false) return RevokeHistoryContext();
        return true;
    }

    private bool CheckHistoryContext()
    {
        // While binding a candidate, the old retained cursor is not its proof.
        if (_initialPublicationCurrent is { } candidate) return candidate();
        if (!CheckHistoryOwner()) return false;
        if (_acceptedHistoryCursor is not { } accepted) return true;
        var live = _scopedCursor?.Invoke();
        return accepted.IsCompletedContinuationOf(live) || RejectStaleHistory(accepted, live);
    }

    private bool RejectStaleHistory(SqlWriteFeedCursor accepted, SqlWriteFeedCursor? live)
    {
        if (live?.IsCompletedContinuationOf(accepted) != true) return RevokeHistoryContext();
        var load = _loadCancellation;
        ClearHistoryRows();
        if (!ReferenceEquals(_loadCancellation, load) || !CheckHistoryOwner()) return false;
        _historyNeedsRefresh = true;
        EmptyText.Visibility = Visibility.Collapsed;
        if (ReferenceEquals(_loadCancellation, load) && CheckHistoryOwner())
            SubtitleText.Text = "Снимок журнала устарел. F5 — обновить.";
        return false;
    }

    private bool RevokeHistoryContext()
    {
        if (_closed || _contextRevoked) return false;
        _contextRevoked = true;
        _historyNeedsRefresh = false;
        _acceptedHistoryCursor = null;
        ClearHistoryRows();
        if (_closed) return false;
        EmptyText.Visibility = Visibility.Collapsed;
        if (!_closed) SubtitleText.Text = _globalHistory
            ? "Контекст журнала изменился. Откройте историю повторно."
            : "Контекст документа изменился. Откройте историю повторно.";
        return false;
    }

    private void ClearHistoryRows()
    {
        _historyLoaded = false;
        _all = Array.Empty<Row>();
        _searchTimer.Stop();
        HistoryGrid.ItemsSource = null;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_historyLoaded || !CheckHistoryContext()) return;
        _searchTimer.Schedule(SearchBox.Text);
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        GridSearchDebounce.ClearAndFocus(SearchBox);
    }

    private async void ApplyFilter()
    {
        // Initial publication owns its authoritative cursor and will retry the
        // current query itself; a timer cannot publish a competing candidate.
        if (_initialPublicationCurrent is not null) return;
        var generation = _filterGeneration + 1;
        try { await TryApplyFilterAsync(); }
        catch (Exception ex)
        {
            if (generation == _filterGeneration && CheckHistoryContext())
                SubtitleText.Text = "Не удалось показать историю: " + ex.Message;
        }
    }

    private async Task<bool> TryApplyFilterAsync()
    {
        // Если договор не найден, не затираем сообщение о причине пустой истории.
        if (!_historyLoaded || !CheckHistoryContext()) return false;

        var generation = ++_filterGeneration;
        var rows = _all;
        var query = SearchBox.Text;
        bool Current() => generation == _filterGeneration && _historyLoaded && SearchBox.Text == query &&
            ReferenceEquals(rows, _all) && CheckHistoryContext();
        _searchTimer.Stop();
        var words = HistoryPresentation.SearchWords(query);
        IReadOnlyList<Row> shown = words.Length == 0 ? rows : await Task.Run(() => rows
            .Where(row => HistoryPresentation.MatchesSearchWords(words, row.SearchLine))
            .ToArray());
        if (!Current()) return false;
        HistoryGrid.ItemsSource = null;
        if (!Current()) return false;
        var visible = await OpeningGridRows.BindReadOnly(HistoryGrid, shown, Current, ActualHeight);
        if (visible is null || !Current()) return false;
        SubtitleText.Text = $"{_summaryText}. Показано: {shown.Count} из {rows.Count}";
        if (!Current()) return false;
        EmptyText.Text = rows.Count == 0
            ? "Пока изменений нет. Всё, что поменяют в документе, появится здесь."
            : "По запросу ничего не найдено.";
        if (Current()) EmptyText.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        return Current() && ReferenceEquals(HistoryGrid.ItemsSource, visible);
    }

    private async void HistoryWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None && _refreshOwnedHistory is { } refresh)
        {
            e.Handled = true;
            if (!e.IsRepeat) await refresh();
            return;
        }
        if (e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control) return;
        SearchBox.Focus();
        SearchBox.SelectAll();
        e.Handled = true;
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>Строка таблицы: пять видимых колонок, цвет по action и склеенный поиск.</summary>
    private sealed class Row
    {
        public Row(SqlServerHistory.HistoryEntry entry, IReadOnlyList<string> prefixes)
        {
            When = HistoryPresentation.FormatTimestamp(entry.Ts);
            Who = entry.User;
            What = HistoryPresentation.EntityLabel(entry.Entity);
            Action = HistoryPresentation.ActionLabel(entry.Action);
            Details = HistoryPresentation.ShortDetails(entry.Details, prefixes);
            SearchLine = string.Join(" ", When, Who, What, Action, Details);
            RowBrush = HistoryPresentation.TintKey(entry.Action) switch
            {
                "delete" => DeleteTint,
                "undo" => UndoTint,
                "create" => CreateTint,
                _ => Brushes.White,
            };
        }

        public string When { get; }
        public string Who { get; }
        public string What { get; }
        public string Action { get; }
        public string Details { get; }
        public Brush RowBrush { get; }

        /// <summary>history_dialog.apply склеивает ровно пять показанных колонок.</summary>
        public string SearchLine { get; }
    }
}

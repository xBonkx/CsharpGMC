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
    private SqlWriteFeedCursor? _globalHistoryCursor;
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
        _scopedContextCurrent = scopedContextCurrent;
        _scopedCursor = scopedCursor;
        _searchTimer = GridSearchDebounce.Create(ApplyFilter, () => _historyLoaded && IsLoaded);
        InitializeComponent();

        TitleText.Text = Title;
        SubtitleText.Text = "Загрузка истории…";
        Loaded += async (_, _) => await LoadHistoryAsync(connectionString, contractId,
            expectedObjectId, nonce, displayed);
        Activated += (_, _) => { if (_historyLoaded) CheckHistoryContext(); };
        Closed += (_, _) => { _closed = true; _loadCancellation?.Cancel(); _searchTimer.Stop(); };
    }

    private async Task LoadHistoryAsync(string connectionString, long? contractId,
        long? expectedObjectId, string? nonce, SqlWriteFeedCursor? displayed)
    {
        if (_closed || !IsLoaded || _historyLoaded || _loadCancellation is not null || !CheckHistoryContext()) return;
        if (nonce is not null)
        {
            var live = _scopedCursor?.Invoke();
            if (live?.IsCompletedContinuationOf(displayed) != true)
            {
                RevokeHistoryContext();
                return;
            }
            displayed = live;
        }
        using var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        var token = cancellation.Token;
        bool RequestCurrent() => !_closed && IsLoaded && !token.IsCancellationRequested &&
            ReferenceEquals(_loadCancellation, cancellation);
        try
        {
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
                if (!RequestCurrent() || !CheckHistoryContext()) return false;
                if (nonce is not null && (snapshot.Cursor?.IsCompletedContinuationOf(displayed) != true ||
                    !snapshot.Cursor.IsCompletedContinuationOf(_scopedCursor?.Invoke())))
                    return RevokeHistoryContext();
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
                if (PublicationCurrent()) EmptyText.Visibility = Visibility.Visible;
                return;
            }
            if (scope is not null) Title = $"История: {scope.Title}";
            if (!PublicationCurrent()) return;
            TitleText.Text = Title;
            if (!PublicationCurrent()) return;
            // The global log covers all documents. Keep the actual bound Snapshot
            // floor after the initial bind, not just the shell cursor at dialog open.
            _globalHistoryCursor = !contractId.HasValue ? snapshot.Cursor : null;
            _all = snapshot.Rows;
            _summaryText = scope is null
                ? $"Все действия в базе — последние {SqlServerHistory.Limit}"
                : $"{scope.ObjectName} · всё, что меняли в этом документе (и ведомости объекта), свежее сверху";
            _historyLoaded = true;
            ApplyFilter();
            PublicationCurrent();
        }
        catch (Exception ex)
        {
            // SQL cancellation may surface as SqlException rather than OperationCanceledException.
            if (!RequestCurrent() || !CheckHistoryContext()) return;
            _historyLoaded = false;
            _globalHistoryCursor = null;
            _all = Array.Empty<Row>();
            HistoryGrid.ItemsSource = null;
            if (!RequestCurrent() || !CheckHistoryContext()) return;
            SubtitleText.Text = "Не удалось загрузить историю.";
            if (!RequestCurrent() || !CheckHistoryContext()) return;
            EmptyText.Text = ex.Message;
            if (RequestCurrent() && CheckHistoryContext()) EmptyText.Visibility = Visibility.Visible;
        }
        finally
        {
            _initialPublicationCurrent = null;
            if (ReferenceEquals(_loadCancellation, cancellation)) _loadCancellation = null;
        }
    }

    private bool CheckHistoryContext()
    {
        if (_closed || !IsLoaded || _contextRevoked) return false;
        if (_scopedContextCurrent?.Invoke() == false) return RevokeHistoryContext();
        if (_globalHistoryCursor is { } accepted &&
            !accepted.IsCompletedContinuationOf(_scopedCursor?.Invoke()))
            return RevokeHistoryContext();
        return true;
    }

    private bool RevokeHistoryContext()
    {
        if (_closed || _contextRevoked) return false;
        _contextRevoked = true; // never resurrect a superseded modal snapshot
        var globalHistoryInvalidated = _globalHistoryCursor is not null;
        _globalHistoryCursor = null;
        _historyLoaded = false;
        _all = Array.Empty<Row>();
        _searchTimer.Stop();
        HistoryGrid.ItemsSource = null;
        if (_closed) return false;
        EmptyText.Visibility = Visibility.Collapsed;
        if (!_closed) SubtitleText.Text = globalHistoryInvalidated
            ? "Снимок журнала устарел. Откройте историю повторно."
            : "Контекст документа изменился. Откройте историю повторно.";
        return false;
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

    private void ApplyFilter()
    {
        // Если договор не найден, не затираем сообщение о причине пустой истории.
        if (!_historyLoaded || !CheckHistoryContext()) return;

        var generation = ++_filterGeneration;
        var rows = _all;
        var initial = _initialPublicationCurrent;
        bool Current() => generation == _filterGeneration && _historyLoaded &&
            ReferenceEquals(rows, _all) && CheckHistoryContext() && (initial?.Invoke() ?? true);
        _searchTimer.Stop();
        var words = HistoryPresentation.SearchWords(SearchBox.Text);
        IReadOnlyList<Row> shown = words.Length == 0 ? rows : rows
            .Where(row => HistoryPresentation.MatchesSearchWords(words, row.SearchLine))
            .ToList();
        if (!Current()) return;
        HistoryGrid.ItemsSource = shown;
        if (!Current()) return;
        SubtitleText.Text = $"{_summaryText}. Показано: {shown.Count} из {rows.Count}";
        if (!Current()) return;
        EmptyText.Text = rows.Count == 0
            ? "Пока изменений нет. Всё, что поменяют в документе, появится здесь."
            : "По запросу ничего не найдено.";
        if (Current()) EmptyText.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HistoryWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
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

using System.Globalization;
using System.Threading;
using ClosedXML.Excel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Строка сводки руководителя — отображение (director_view.refresh).</summary>
public sealed class DirectorPreviewRow
{
    public long ObjectId { get; init; }
    public string Object { get; init; } = "";
    public string Total { get; init; } = "";
    public string Closed { get; init; } = "";
    public string Margin { get; init; } = "";
    public string Coverage { get; init; } = "";
    public string SmrMargin { get; init; } = "";
    public string OutCost { get; init; } = "";
    public string Earned { get; init; } = "";
    public string Progress { get; init; } = "";
    public string Late { get; init; } = "";
    // Raw values are for numeric sorting and progress; export strings stay unchanged.
    public string DisplayObject { get; init; } = "";
    public string WarningTip { get; init; } = "";
    public bool Incomplete { get; init; }
    public bool IncompleteCoverage { get; init; }
    public decimal TotalValue { get; init; }
    public decimal ClosedValue { get; init; }
    public decimal? MarginValue { get; init; }
    public decimal? CoverageValue { get; init; }
    public decimal? SmrMarginValue { get; init; }
    public decimal OutCostValue { get; init; }
    public decimal EarnedValue { get; init; }
    public decimal? ProgressValue { get; init; }
    public int LateValue { get; init; }
    public decimal? ClosedPercent { get; init; }
    public bool HasExtra => OutCostValue != 0m;
    public bool NegativeEarned => EarnedValue < 0m;
    public bool HasLate => LateValue > 0;
    public bool HasClosedProgress => ClosedPercent.HasValue;
    public bool HasIssuedProgress => ProgressValue.HasValue;
    public double ClosedBarValue => (double)Math.Clamp(ClosedPercent ?? 0m, 0m, 100m);
    public double IssuedBarValue => (double)Math.Clamp(ProgressValue ?? 0m, 0m, 100m);
    public bool ClosedComplete => ClosedPercent >= 99.5m;
    public bool IssuedComplete => ProgressValue >= 99.5m;
    public bool KpOnly { get; init; }
}

/// <summary>
/// Главная страница руководителя (director_view.py): деньги по объектам — договор,
/// сдано по КС, маржа материалов (с покрытием закупа), маржа монтажа, докуплено
/// вне сметы, заработано; строки с неполными данными помечены. Двойной щелчок —
/// открыть объект. Экспорт — CSV (Excel открывает напрямую).
/// </summary>
public partial class DirectorView : UserControl
{
    private readonly string _connectionString;
    internal string? OwnedNonce { get; }
    private SqlWriteFeedCursor? _ownedCursor;
    private readonly Func<SqlWriteFeedCursor?>? _currentOwnerCursor;
    private readonly System.Threading.SemaphoreSlim _readGate = new(1, 1);
    private long _loadGeneration;
    private bool _snapshotReady;
    private readonly Dictionary<string, DirectorSnapshot> _snapshots = new();
    private CancellationTokenSource? _readCancellation;
    private CancellationTokenSource? _exportCancellation;
    private DispatcherTimer? _ownedPollTimer;
    private sealed record DeferredOwnedRefresh(string Mode, long Generation, SqlWriteFeedCursor Floor);
    private DeferredOwnedRefresh? _deferredOwnedRefresh;
    public event Action<int>? ObjectOpenRequested;

    public DirectorView(string connectionString) : this(connectionString, null, null, null) { }

    internal DirectorView(string connectionString, string? ownedNonce, SqlWriteFeedCursor? displayed,
        Func<SqlWriteFeedCursor?>? currentOwnerCursor)
    {
        _connectionString = connectionString;
        OwnedNonce = ownedNonce;
        _ownedCursor = displayed;
        _currentOwnerCursor = currentOwnerCursor;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _ = ReloadAsync(reattach: true);
            if (OwnedNonce is not null)
            {
                if (_ownedPollTimer is null)
                {
                    _ownedPollTimer = new DispatcherTimer(DispatcherPriority.Background)
                    { Interval = TimeSpan.FromSeconds(10) };
                    _ownedPollTimer.Tick += async (_, _) => await TickOwnedDirectorAsync();
                }
                _ownedPollTimer.Start();
            }
        };
        Unloaded += (_, _) =>
        {
            _ownedPollTimer?.Stop();
            _deferredOwnedRefresh = null;
            ++_loadGeneration;
            _snapshotReady = false;
            _readCancellation?.Cancel();
            _exportCancellation?.Cancel();
        };
    }

    internal void RequestRefresh()
    {
        if (OwnedNonce is null) _snapshots.Clear();
        if (IsLoaded) _ = ReloadAsync();
    }

    private void DirectorTiles_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) UpdateDirectorTileColumns();
    }

    private void UpdateDirectorTileColumns()
    {
        if (DirectorTiles is null || TileClosed is null) return;
        var count = TileClosed.Visibility == Visibility.Collapsed ? 2 : 4;
        var width = DirectorTiles.ActualWidth;
        // A narrow viewport must not squeeze four monetary cards into one row.
        // On wide screens retain the original one-row Python layout.
        var columns = width > 0 && width < 460 ? 1
            : count == 4 && width > 0 && width < 920 ? 2 : count;
        if (DirectorTiles.Columns != columns) DirectorTiles.Columns = columns;
    }

    private bool CanStartOwnedIdleRead() =>
        OwnedNonce is not null && IsLoaded && IsVisible && IsEnabled &&
        Window.GetWindow(this) is { IsActive: true } && _exportCancellation is null &&
        !System.Windows.Interop.ComponentDispatcher.IsThreadModal &&
        Mouse.LeftButton == MouseButtonState.Released;

    private bool CanPublishOwnedPoll() => _snapshotReady && CanStartOwnedIdleRead();

    private string SelectedDirectorMode() =>
        (ModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "contracts";

    private async Task TickOwnedDirectorAsync()
    {
        if (_readCancellation is not null || !CanStartOwnedIdleRead()) return;
        if (_deferredOwnedRefresh is not { } recovery)
        {
            if (_readCancellation is null && CanPublishOwnedPoll())
                await ReloadAsync(poll: true);
            return;
        }
        var live = _currentOwnerCursor?.Invoke();
        if (!ReferenceEquals(recovery, _deferredOwnedRefresh) || _readCancellation is not null ||
            !CanStartOwnedIdleRead()) return;
        if (recovery.Generation != _loadGeneration || recovery.Mode != SelectedDirectorMode())
        {
            _deferredOwnedRefresh = null;
            return;
        }
        if (live is not { IsPartial: false }) return;
        if (!live.IsCompletedContinuationOf(recovery.Floor))
        {
            // A reconnect may not yet have caught up to the deferred floor.
            // Only a foreign generation invalidates this exact pending recovery.
            if (!recovery.Floor.IsCompletedContinuationOf(live)) _deferredOwnedRefresh = null;
            return;
        }
        // Read this complete floor via the existing gate, at most once per attained floor.
        await ReloadAsync(recovery: recovery);
    }

    private SqlWriteFeedCursor RequireCurrentOwnerCursor() =>
        _currentOwnerCursor?.Invoke() is { IsPartial: false } current ? current :
            throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");

    private bool OwnsCurrentProjection(SqlWriteFeedCursor? projection) =>
        OwnedNonce is null || (_currentOwnerCursor?.Invoke() is { IsPartial: false } current &&
            projection?.IsCompletedContinuationOf(current) == true);

    private (long? Selected, long? Current, DataGridColumn? Column) CaptureSelection(string mode)
    {
        if (OwnedNonce is null || !_snapshotReady || !IsVisible ||
            _snapshots.GetValueOrDefault(mode) is not { } shown ||
            !ReferenceEquals(DirectorGrid.ItemsSource, shown.Rows))
            return default;

        var cell = DirectorGrid.CurrentCell;
        return ((DirectorGrid.SelectedItem as DirectorPreviewRow)?.ObjectId,
            (cell.Item as DirectorPreviewRow)?.ObjectId, cell.Column);
    }

    private async Task ReloadAsync(bool poll = false, DeferredOwnedRefresh? recovery = null, bool reattach = false)
    {
        if (poll && (_readCancellation is not null || !CanPublishOwnedPoll())) return;
        if (recovery is not null && (!ReferenceEquals(recovery, _deferredOwnedRefresh) ||
            recovery.Generation != _loadGeneration || recovery.Mode != SelectedDirectorMode() ||
            _readCancellation is not null || !CanStartOwnedIdleRead())) return;
        _deferredOwnedRefresh = null;
        var generation = ++_loadGeneration;
        _readCancellation?.Cancel();
        if (!poll) _exportCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _readCancellation = cancellation;
        var token = cancellation.Token;
        var mode = (ModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "contracts";
        var selection = poll ? default : CaptureSelection(mode);
        var kp = mode == "kp";
        var entered = false;
        var keepBound = false;
        SqlWriteFeedCursor? rejectedProjection = null, recoveryReadFloor = null;
        bool OwnsProspectiveProjection(SqlWriteFeedCursor? candidate)
        {
            if (OwnsCurrentProjection(candidate)) return true;
            rejectedProjection = candidate;
            return false;
        }
        try
        {
            if (!poll)
            {
                _snapshotReady = false;
                ExportButton.IsEnabled = false;
                if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
                // Keep only an already displayed projection from this view's current
                // owner. Open/export stay disabled until the background read confirms it.
                keepBound = reattach && OwnedNonce is not null && _snapshots.GetValueOrDefault(mode) is { } shown &&
                    shown.Day == DateTime.Today && ReferenceEquals(DirectorGrid.ItemsSource, shown.Rows) &&
                    OwnsCurrentProjection(shown.Cursor);
                if (!keepBound)
                {
                    DirectorGrid.ItemsSource = null;
                    if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
                    RetryButton.Visibility = Visibility.Collapsed;
                    LoadStatus.Text = "Загрузка сводки из SQL Server…";
                    LoadStatusPanel.Visibility = Visibility.Visible;
                    TileTotalValue.Text = TileClosedValue.Text = TileExtraValue.Text = TileEarnedValue.Text = "—";
                }
            }
            if (!poll && !keepBound)
            {
                HeadingText.Text = kp ? "КП — предварительные просчёты" : "Договоры и группы — в работе";
                TileTotalCaption.Text = kp ? "КП всего, с НДС" : "Договоры всего, с НДС";
                TileEarnedCaption.Text = kp ? "Расчётная прибыль" : "Заработано (материалы + монтаж)";
                TileClosed.Visibility = kp ? Visibility.Collapsed : Visibility.Visible;
                TileExtra.Visibility = kp ? Visibility.Collapsed : Visibility.Visible;
                ClosedColumn.Visibility = TileClosed.Visibility;
                ExtraColumn.Visibility = TileExtra.Visibility;
                IssuedColumn.Visibility = TileClosed.Visibility;
                LateColumn.Visibility = TileClosed.Visibility;
                // Python keeps purchase coverage visible in KP mode.
                CoverageColumn.Visibility = Visibility.Visible;
                UpdateDirectorTileColumns();
                if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
                TotalColumn.Header = kp ? "КП, ₽" : "Итого,\n₽";
                EarnedColumn.Header = kp ? "Расчётная\nприбыль" : "Заработано";
            }

            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            await _readGate.WaitAsync(token);
            entered = true;
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            StartupTrace.Mark("director_load_begin");
            var cached = _snapshots.GetValueOrDefault(mode);
            // The retained Director may have been detached while another owner
            // advanced the shell. Its own observed cursor is an independent floor.
            var displayed = OwnedNonce is null ? null :
                SqlFeedSnapshot.RequireRecoveryBasis(_ownedCursor, RequireCurrentOwnerCursor());
            if (recovery is not null)
            {
                if (displayed?.IsCompletedContinuationOf(recovery.Floor) != true || !CanStartOwnedIdleRead())
                    throw new SqlWriteDependencyException("Восстановление сводки прервано. Обновите сводку.");
                recoveryReadFloor = displayed;
            }
            var data = await Task.Run(() => BuildSnapshot(_connectionString, mode, cached, token,
                OwnedNonce, displayed), token);
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            if (poll && !CanPublishOwnedPoll()) return;
            if (recovery is not null && !CanStartOwnedIdleRead())
                throw new SqlWriteDependencyException("Восстановление сводки прервано. Обновите сводку.");
            if (!OwnsProspectiveProjection(data.Cursor))
                throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
            if (data.Day != DateTime.Today)
                throw new InvalidOperationException("Дата изменилась во время загрузки. Обновите сводку.");
            bool SameBoundProjection() => ReferenceEquals(DirectorGrid.ItemsSource, data.Rows) &&
                (OwnedNonce is null || mode == ((ModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "contracts")) &&
                (recovery is null || CanStartOwnedIdleRead()) &&
                OwnsProspectiveProjection(data.Cursor);
            // An unchanged feed only advances the checkpoint of the rows still bound.
            if (poll && ReferenceEquals(cached?.Rows, data.Rows))
            {
                if (!SameBoundProjection())
                    throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
                if (OwnedNonce is not null) _ownedCursor = data.Cursor;
                _snapshots[mode] = data;
                StartupTrace.Mark("director_load_end");
                return;
            }
            if (keepBound && ReferenceEquals(cached?.Rows, data.Rows))
            {
                if (!SameBoundProjection())
                    throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
                ExportButton.IsEnabled = _exportCancellation is null;
                if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
                if (!SameBoundProjection())
                    throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
                _ownedCursor = data.Cursor;
                _snapshots[mode] = data;
                _snapshotReady = true;
                StartupTrace.Mark("director_reattach_reused_projection");
                StartupTrace.Mark("director_load_end");
                return;
            }
            if (poll) selection = CaptureSelection(mode);
            // WPF binding and selection changes can synchronously re-enter navigation.
            // Do not admit exports/open actions or publish a stale generation mid-rebind.
            _snapshotReady = false;
            ExportButton.IsEnabled = false;
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            if (!OwnsProspectiveProjection(data.Cursor))
                throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
            DirectorGrid.ItemsSource = data.Rows;
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            if (!SameBoundProjection())
                throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
            // WPF can retain CurrentCell across an ItemsSource reset. Keep a
            // fresh cell chosen by a binding callback, never a retired row.
            if (OwnedNonce is not null && DirectorGrid.CurrentCell is { IsValid: true } cell &&
                (cell.Column.Visibility != Visibility.Visible || !DirectorGrid.Columns.Contains(cell.Column) ||
                 !data.Rows.Any(row => ReferenceEquals(row, cell.Item))))
            {
                DirectorGrid.CurrentCell = default;
                if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
                if (!SameBoundProjection())
                    throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
            }
            if (IsVisible && data.Cursor?.IsCompletedContinuationOf(cached?.Cursor) == true)
            {
                var selectedRow = selection.Selected is long selectedId
                    ? data.Rows.FirstOrDefault(row => row.ObjectId == selectedId) : null;
                if (selection.Selected is not null)
                    DirectorGrid.SelectedItem = selectedRow;
                if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
                if (!SameBoundProjection())
                    throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
                if (IsVisible && selection.Current is long currentId &&
                    selection.Column is { Visibility: Visibility.Visible } column &&
                    DirectorGrid.Columns.Contains(column) &&
                    ReferenceEquals(DirectorGrid.SelectedItem, selectedRow) &&
                    data.Rows.FirstOrDefault(row => row.ObjectId == currentId) is { } currentRow)
                    DirectorGrid.CurrentCell = new DataGridCellInfo(currentRow, column);
            }
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            if (!SameBoundProjection())
                throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
            TileTotalValue.Text = Money.Format(data.Total);
            TileClosedValue.Text = $"{Money.Format(data.Closed)}  ·  {Pct(data.Total != 0m ? data.Closed / data.Total * 100m : null)}";
            TileExtraValue.Text = data.Out != 0m ? Money.Format(data.Out) : "нет";
            TileEarnedValue.Text = Money.Format(data.Earned);
            LoadStatus.Text = "";
            LoadStatusPanel.Visibility = Visibility.Collapsed;
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            ExportButton.IsEnabled = _exportCancellation is null;
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            if (OwnedNonce is not null && !SameBoundProjection())
                throw new SqlWriteDependencyException("Изменилась история журнала сводки S-01.");
            // A failed or superseded bind never advances the accepted recovery floor.
            if (OwnedNonce is not null) _ownedCursor = data.Cursor;
            _snapshots[mode] = data;
            _snapshotReady = true;
            StartupTrace.Mark("director_load_end");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            // During a failed rebind readiness is already false; still revoke
            // the projection rather than silently ignoring a publication failure.
            if (poll && _snapshotReady && !CanPublishOwnedPoll()) return;
            _snapshots.Remove(mode);
            _snapshotReady = false;
            ExportButton.IsEnabled = false;
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            DirectorGrid.ItemsSource = null;
            if (token.IsCancellationRequested || generation != _loadGeneration || !IsLoaded) return;
            TileTotalValue.Text = TileClosedValue.Text = TileExtraValue.Text = TileEarnedValue.Text = "—";
            LoadStatus.Text = "Не удалось загрузить сводку: " + ex.Message;
            LoadStatusPanel.Visibility = Visibility.Visible;
            RetryButton.Visibility = Visibility.Visible;
            if (rejectedProjection is not null && OwnedNonce is not null)
            {
                var live = _currentOwnerCursor?.Invoke();
                // A failed deferred attempt can move on only after really reaching its
                // issued floor and observing a strictly newer, compatible live cursor.
                if (SqlServerDirector.RequireDeferredViewFloor(rejectedProjection, live) is { } floor &&
                    (recovery is null || rejectedProjection.IsCompletedContinuationOf(recoveryReadFloor)) &&
                    !token.IsCancellationRequested && generation == _loadGeneration && IsLoaded &&
                    mode == SelectedDirectorMode())
                    _deferredOwnedRefresh = new(mode, generation, floor);
            }
            StartupTrace.Mark("director_load_failed");
        }
        finally
        {
            if (entered) _readGate.Release();
            if (ReferenceEquals(_readCancellation, cancellation)) _readCancellation = null;
        }
    }

    private static string Pct(decimal? v) => v is null ? "—" : $"{v.Value:0}%";

    // ru-RU N2 separates digit groups with NBSP. A single NBSP-joined amount
    // cannot wrap, so a narrow money column would clip it instead of growing.
    // Regular spaces keep the same visual grouping and let the cell wrap.
    private static string DisplayText(string value) =>
        value.Replace('\u00A0', ' ').Replace('\u202F', ' ');
    private sealed record DirectorSnapshot(List<DirectorPreviewRow> Rows, IReadOnlyList<DirectorRow> NativeRows,
        decimal Total, decimal Closed, decimal Out, decimal Earned, string Revision, DateTime Day,
        SqlWriteFeedCursor? Cursor, IReadOnlySet<string>? EnabledKinds);

    private static DirectorSnapshot BuildSnapshot(string connectionString, string mode,
        DirectorSnapshot? cached, CancellationToken token, string? nonce, SqlWriteFeedCursor? displayed)
    {
        var snapshot = nonce is null
            ? SqlServerDirector.ReadIfChanged(connectionString, mode, cached?.Revision ?? "", cached?.Day, token)
            : SqlServerDirector.ReadOwned(connectionString, nonce, mode, displayed, token,
                cached?.Cursor, cached?.EnabledKinds, cached?.Day);
        if (snapshot is null) return cached ?? throw new InvalidOperationException("Нет снимка сводки.");
        if (snapshot.ReusePublished)
            return (cached ?? throw new InvalidOperationException("Нет исходного снимка сводки.")) with
            { Cursor = snapshot.Cursor, EnabledKinds = snapshot.EnabledKinds };
        var rows = snapshot.Rows;
        var items = new List<DirectorPreviewRow>(rows.Count);
        decimal sumTotal = 0m, sumClosed = 0m, sumOut = 0m, sumEarned = 0m;
        foreach (var d in rows)
        {
            token.ThrowIfCancellationRequested();
            var incompleteCoverage = d.Coverage is { } cov && cov < 95m;
            var missingSmr = d.Smr != 0m && (d.SmrCost ?? 0m) == 0m;
            var incomplete = incompleteCoverage || missingSmr || d.LegalScope?.HasWarning == true;
            var displayObject = d.Object + (d.KpOnly ? "   (КП)" : d.LegalScope?.LabelSuffix ?? "");
            var tips = new List<string>();
            if (incompleteCoverage)
                tips.Add($"Закупочная цена известна только для {d.Coverage:0}% суммы материалов — маржа посчитана по этой части.");
            if (missingSmr) tips.Add("Затраты на монтаж не внесены — маржа на монтаже не посчитана.");
            if (d.KpOnly) tips.Add("Показаны цифры последнего КП.");
            if (d.LegalScope is { } scope) tips.Add(scope.Explanation);
            var mat = d.MarginPct is null ? "—" : $"{Money.Format(d.Margin)}  ·  {d.MarginPct:0}%";
            var smr = d.SmrMargin is null ? (d.Smr != 0m ? "не внесено" : "—") : Money.Format(d.SmrMargin.Value);
            items.Add(new DirectorPreviewRow
            {
                ObjectId = d.ObjectId,
                Object = (incomplete ? "⚠ " : "") + displayObject,
                Total = DisplayText(Money.Format(d.Total)),
                Closed = DisplayText($"{Money.Format(d.Closed)}  ·  {Pct(d.ClosedPct)}"),
                Margin = DisplayText(mat),
                Coverage = Pct(d.Coverage),
                SmrMargin = DisplayText(smr),
                OutCost = d.OutCost != 0m ? DisplayText(Money.Format(d.OutCost)) : "—",
                Earned = DisplayText(Money.Format(d.Earned)),
                Progress = Pct(d.Progress),
                Late = d.Late > 0 ? d.Late.ToString() : "—",
                DisplayObject = displayObject,
                WarningTip = string.Join("\n", tips),
                Incomplete = incomplete,
                IncompleteCoverage = incompleteCoverage,
                TotalValue = d.Total,
                ClosedValue = d.Closed,
                ClosedPercent = d.Total != 0m ? d.ClosedPct : null,
                MarginValue = d.MarginPct.HasValue ? d.Margin : null,
                CoverageValue = d.Coverage,
                SmrMarginValue = d.SmrMargin,
                OutCostValue = d.OutCost,
                EarnedValue = d.Earned,
                ProgressValue = d.Progress,
                LateValue = d.Late,
                KpOnly = d.KpOnly,
            });
            sumTotal += d.Total;
            sumClosed += d.Closed;
            sumOut += d.OutCost;
            sumEarned += d.Earned;
        }
        return new DirectorSnapshot(items, rows, sumTotal, sumClosed, sumOut, sumEarned, snapshot.Revision, snapshot.Day, snapshot.Cursor, snapshot.EnabledKinds);
    }

    private void Mode_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Первый SelectionChanged приходит из InitializeComponent, когда именованные
        // элементы ещё не созданы; начальные данные загружает Loaded.
        if (!IsLoaded) return;
        _ = ReloadAsync();
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => RequestRefresh();

    private void Grid_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Like Python cellDoubleClicked: only the row actually clicked may open.
        // Header, scrollbar and empty background must not open an old selection.
        if (!_snapshotReady || !OwnsCurrentProjection(_ownedCursor) || e.ChangedButton != MouseButton.Left ||
            e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(DirectorGrid, source) is not DataGridRow container ||
            container.Item is not DirectorPreviewRow row)
            return;
        ObjectOpenRequested?.Invoke((int)row.ObjectId);
    }

    /// <summary>Экспорт сводки — xlsx, из зафиксированного порядка строк.</summary>
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!_snapshotReady || _exportCancellation is not null || !OwnsCurrentProjection(_ownedCursor)) return;
        var generation = _loadGeneration;
        var displayed = _ownedCursor;
        var source = DirectorGrid.ItemsSource;
        var mode = (ModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "contracts";
        var basis = _snapshots.GetValueOrDefault(mode);
        if (OwnedNonce is not null)
        {
            if (basis is null || !ReferenceEquals(basis.Rows, source) ||
                displayed is not { IsPartial: false } || !ReferenceEquals(basis.Cursor, displayed) ||
                basis.EnabledKinds is null) return;
            if (basis.Day != DateTime.Today)
            {
                RequestRefresh();
                return;
            }
        }
        var rows = DirectorGrid.Items.OfType<DirectorPreviewRow>().ToArray();
        var sort = DirectorGrid.Items.SortDescriptions.ToArray();
        var title = HeadingText.Text;
        using var cancellation = new CancellationTokenSource();
        _exportCancellation = cancellation;
        var token = cancellation.Token;
        SqlWriteFeedCursor? validatedCursor = null;
        async Task RequireFresh(CancellationToken ct) =>
            validatedCursor = await SqlServerDirector.RequireOwnedExportCurrentAsync(_connectionString, OwnedNonce!,
                mode, basis?.Cursor, basis?.EnabledKinds, basis!.NativeRows, basis.Day, ct);
        bool CursorCurrent()
        {
            if (_currentOwnerCursor?.Invoke() is not { IsPartial: false } live) return false;
            if (validatedCursor is not null) return validatedCursor.IsCompletedContinuationOf(live);
            // The same-generation shell may advance while the file is staged.
            // Only the final proved cursor can authorize publication.
            return displayed?.IsCompletedContinuationOf(live) == true || live.IsCompletedContinuationOf(displayed);
        }
        bool CurrentExport() => !token.IsCancellationRequested && IsLoaded && IsVisible &&
            _snapshotReady && generation == _loadGeneration &&
            ReferenceEquals(source, DirectorGrid.ItemsSource) &&
            DirectorGrid.Items.SortDescriptions.SequenceEqual(sort) &&
            displayed is { IsPartial: false } && ReferenceEquals(displayed, _ownedCursor) &&
            ReferenceEquals(basis, _snapshots.GetValueOrDefault(mode)) &&
            basis?.Day == DateTime.Today &&
            mode == ((ModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "contracts") &&
            CursorCurrent();
        try
        {
            ExportButton.IsEnabled = false;
            await ContractDocumentSave.XlsxAsync(Window.GetWindow(this), title,
                () => CreateWorkbook(rows, token), token, OwnedNonce is null ? null : CurrentExport,
                requireFresh: OwnedNonce is null ? null : RequireFresh);
        }
        finally
        {
            if (ReferenceEquals(_exportCancellation, cancellation))
            {
                _exportCancellation = null;
                if (IsLoaded) ExportButton.IsEnabled = _snapshotReady;
            }
        }
    }

    private static XLWorkbook CreateWorkbook(IReadOnlyList<DirectorPreviewRow> rows, CancellationToken token)
    {
        var book = new XLWorkbook();
        try
        {
            var sheet = book.Worksheets.Add("Лист1");
            XlsxExport.Header(sheet, 1, new[] { "Объект", "Договор, ₽", "Сдано по КС", "Маржа: материалы",
                "Закуп известен", "Маржа: монтаж", "Докуплено вне сметы", "Заработано",
                "Выдано на объект", "Просрочено поставок", "Примечания к данным" });
            var row = 2;
            foreach (var rowItem in rows)
            {
                token.ThrowIfCancellationRequested();
                sheet.Cell(row, 1).Value = rowItem.Object;
                sheet.Cell(row, 2).Value = rowItem.Total;
                sheet.Cell(row, 3).Value = rowItem.Closed;
                sheet.Cell(row, 4).Value = rowItem.Margin;
                sheet.Cell(row, 5).Value = rowItem.Coverage;
                sheet.Cell(row, 6).Value = rowItem.SmrMargin;
                sheet.Cell(row, 7).Value = rowItem.OutCost;
                sheet.Cell(row, 8).Value = rowItem.Earned;
                sheet.Cell(row, 9).Value = rowItem.Progress;
                sheet.Cell(row, 10).Value = rowItem.Late;
                // The exact warning/context from the captured director row is
                // also available outside the UI tooltip. Do not recalculate it.
                sheet.Cell(row, 11).Value = rowItem.WarningTip;
                row++;
            }
            sheet.SheetView.FreezeRows(1);
            token.ThrowIfCancellationRequested();
            sheet.Columns().AdjustToContents(1, Math.Min(sheet.LastRowUsed()?.RowNumber() ?? 1, 200));
            sheet.Column(11).Width = 70;
            sheet.Column(11).Style.Alignment.WrapText = true;
            return book;
        }
        catch
        {
            book.Dispose();
            throw;
        }
    }
}

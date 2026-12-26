using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Python ui/stage_mode.py: one estimate grid, additional stage/remaining
/// columns, cards and segmented filters. Stage numbers are read from their
/// own SQL Server documents. Full-KP rows are never overwritten.
/// </summary>
public partial class EstimateView
{
    private sealed record InlineStagesSnapshot(
        List<SqlServerStages.StageInfo> Stages,
        Dictionary<int, SqlServerStages.StageTableRow> Rows,
        SqlServerStages.StageInfo? Rest,
        Dictionary<long, decimal> DocumentTotals, string Revision,
        ILookup<long, long> SourcesBySystem, StageAllocationPresentation.Metrics Metrics,
        string? FullMutationProblem, IReadOnlyList<decimal> AllocationAmounts,
        CellWriteBaseline? WriteBaseline = null, SqlWriteFeedCursor? ScopedCursor = null,
        bool FeedHistoryLost = false);

    private bool _inlineStagesOn;
    private bool _requestInlineStages;
    private bool _revealInlineStageColumns;
    private bool _inlineStageCommandBusy;
    private bool _inlineStagesLoading;
    private int _inlineStagesVersion;
    private CancellationTokenSource? _inlineStagesReadCancellation;
    private readonly SemaphoreSlim _inlineStagesReadGate = new(1, 1);
    private InlineStagesSnapshot? _inlineStagesData;
    // This owner is bound to one document. Retain the last accepted stage
    // journal observation even when its visible projection is invalidated.
    private SqlWriteFeedCursor? _scopedStageObservedCursor;
    private string _inlineStagesFilter = StageAllocationPresentation.All;
    private readonly List<DataGridColumn> _inlineStageColumns = new();
    private sealed record StageGroupDisplay(InlineStagesSnapshot Owner, int Version,
        StageEditSession? Session, int Accepted, StageQuantityPreview.GroupProjection Projection);
    // Exact current group rows only. Replaced on every projection/filter.
    private readonly Dictionary<EditableEstimateRow, StageGroupDisplay> _inlineStageGroupDisplays =
        new(ReferenceEqualityComparer.Instance);
    // Display-only preferences for this activation, keyed by stable stage ID
    // (zero denotes the computed remainder, not a document).
    private readonly HashSet<long> _hiddenInlineStageIds = new();
    private readonly Dictionary<DataGridColumn, long> _inlineStageIds = new();
    private readonly Dictionary<DataGridColumn, double> _inlineStageDefaultWidths = new();
    private readonly Dictionary<long, double> _inlineStageManualWidths = new();

    private bool SetInlineStageColumnVisibility(DataGridColumn column, bool visible)
    {
        if (!_inlineStageIds.TryGetValue(column, out var id)) return false;
        if (visible) _hiddenInlineStageIds.Remove(id);
        else _hiddenInlineStageIds.Add(id);
        column.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        RequestEstimateColumnFit();
        return true;
    }
    private readonly record struct StageColumnKey(long Id, string Title, bool Locked);
    private StageColumnKey[] _inlineStageColumnKeys = Array.Empty<StageColumnKey>();
    private IReadOnlyList<string> _blankStageLabels = Array.Empty<string>();

    private void ToggleInlineStages_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedCellBurst is not null || _stageReadbackRequired || _inlineStageCommandBusy ||
            (_deletePreview is not null || _moveReadbackPending || _bulkInsertPreview is not null)) return;
        if (_inlineStagesOn) { DisableInlineStages(); return; }
        RequestInlineStages();
    }

    internal void RequestInlineStages()
    {
        if (!_isKp || _detached || _scopedCellBurst is not null) return;
        _requestInlineStages = true;
        _revealInlineStageColumns = true;
        if (_estimate is not null) ApplyRequestedInlineStages();
    }

    private void ApplyRequestedInlineStages()
    {
        if (!_isKp || _estimate is null || _detached || (_deletePreview is not null || _moveReadbackPending || _bulkInsertPreview is not null)) return;
        var requested = _requestInlineStages;
        var remembered = (_uiSettings.StageModeKp ?? new List<int>()).Contains(_contractId);
        if (!requested && !remembered) return;
        _requestInlineStages = false;
        if (requested) EstimateModeTab.IsChecked = true;
        if (!_inlineStagesOn) _ = EnableInlineStagesAsync();
        else if (requested && _inlineStagesData is { } snapshot)
            RevealInlineStageColumns(snapshot);
    }

    private async Task EnableInlineStagesAsync()
    {
        if (!_isKp || _inlineStagesOn || _estimate is null || _detached || _scopedCellBurst is not null) return;
        if (ReferenceEquals(_scopedEstimatePollOwner, EstimateTablePanel))
            _scopedEstimatePollCancellation?.Cancel();
        _inlineStagesOn = true;
        InlineStagesBar.Visibility = Visibility.Visible;
        // A superseded or failed read must not turn off a newer mode request.
        // Leave the visible error and allow F5 or an explicit off/on retry.
        var stored = _uiSettings.StageModeKp ?? new List<int>();
        if (!stored.Contains(_contractId)) stored.Add(_contractId);
        _uiSettings.StageModeKp = stored;
        SaveEstimateUiSettings();
        await RefreshInlineStagesAsync();
    }

    private void CloseInlineStages_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedCellBurst is null && !_stageReadbackRequired && !_inlineStageCommandBusy &&
            (_deletePreview is null && !_moveReadbackPending && _bulkInsertPreview is null)) DisableInlineStages();
    }

    private void DisableInlineStages()
    {
        if (ReferenceEquals(_scopedEstimatePollOwner, EstimateTablePanel))
            _scopedEstimatePollCancellation?.Cancel();
        _inlineStagesOn = false;
        _requestInlineStages = false;
        _revealInlineStageColumns = false;
        _inlineStagesLoading = false;
        _inlineStagesVersion++; // discard any read finishing after exit
        _inlineStagesReadCancellation?.Cancel();
        _inlineStagesData = null;
        _inlineStageGroupDisplays.Clear();
        _inlineStagesFilter = StageAllocationPresentation.All;
        if (InlineStagesFilter is not null) InlineStagesFilter.SelectedIndex = 0;
        if (InlineStagesBar is not null) InlineStagesBar.Visibility = Visibility.Collapsed;
        foreach (var column in _inlineStageColumns)
            EstimateGrid.Columns.Remove(column);
        _inlineStageColumns.Clear();
        _inlineStageIds.Clear();
        _inlineStageDefaultWidths.Clear();
        _inlineStageManualWidths.Clear();
        _estimateMeasuredMinimums = null;
        _hiddenInlineStageIds.Clear();
        _inlineStageColumnKeys = Array.Empty<StageColumnKey>();
        _blankStageLabels = Array.Empty<string>();
        RestoreEstimateOrder();
        RefreshInlineStagesSelectionButtons();
        InlineStagesCards.Children.Clear();
        _inlineStageCardText.Clear();
        foreach (var row in _rows)
        {
            row.StageDisplay = Array.Empty<string>();
            row.StageOverrun = false;
        }
        if (_estimate is not null) ApplyFilter();
        var stored = _uiSettings.StageModeKp ?? new List<int>();
        stored.Remove(_contractId);
        _uiSettings.StageModeKp = stored;
        SaveEstimateUiSettings();
        if (_scopedReadNonce is not null) UpdateUndoButtons();
    }

    private async Task<bool> RefreshInlineStagesAsync()
    {
        // A cell burst may own the displayed stage context. Only the common
        // authoritative reload, after the FIFO has drained, may replace it.
        if (_scopedCellBurst is { Running: true } || (_scopedCellBurst is not null && !_refreshing) ||
            _stageEditSession is not null || !_inlineStagesOn || _estimate is not { } estimate || _detached ||
            (_deletePreview is not null || _moveReadbackPending || _bulkInsertPreview is not null)) return false;
        var version = ++_inlineStagesVersion;
        _inlineStagesReadCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _inlineStagesReadCancellation = cancellation;
        var token = cancellation.Token;
        var nonce = _scopedReadNonce;
        bool ReadOwnerCurrent() => _inlineStagesOn && !_detached &&
            !token.IsCancellationRequested && version == _inlineStagesVersion &&
            ReferenceEquals(estimate, _estimate) && nonce == _scopedReadNonce;
        InlineStagesSnapshot? published = null;
        _inlineStagesLoading = true;
        _inlineStagesData = null; // No stale allocation may remain writable after a failed read.
        _inlineStageGroupDisplays.Clear();
        RefreshInlineStagesSelectionButtons();
        if (_scopedReadNonce is not null) UpdateUndoButtons();
        InlineStagesSummary.Text = "Читаю распределение из SQL Server…";
        try
        {
            if (!ReadOwnerCurrent()) return false;
            var data = nonce is { } readNonce
                ? await ReadScopedInlineStagesAsync(readNonce, token)
                : await Task.Run(async () =>
            {
                await _inlineStagesReadGate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    using var conn = await SqlServerDatabase.OpenAsync(_sqlConnectionString, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    var revisionBefore = await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false);
                    var full = await SqlServerStages.FullOfAsync(conn, _contractId, token).ConfigureAwait(false);
                    if (full != _contractId)
                        throw new InvalidOperationException("Это КП этапа. Режим распределения открывается в полном КП.");
                    token.ThrowIfCancellationRequested();
                    var (stages, rows, rest) = SqlServerStages.ReadStageDistribution(conn, full, token);
                    var fullMutationProblem = SqlServerStages.ReadFullStageMutationProblem(conn, full, token);
                    token.ThrowIfCancellationRequested();

                    // Scope the shared totals calculation to this KP's stage documents.
                    // The enclosing revision fence covers every bounded batch.
                    var stageIds = stages.Select(s => checked((int)s.Id));
                    if (rest is not null) stageIds = stageIds.Append(checked((int)rest.Id));
                    var allTotals = Totals.ReadSelected(conn, stageIds, token)
                        .ToDictionary(t => (long)t.Id, t => t.Total);
                    var totals = new Dictionary<long, decimal>();
                    foreach (var stage in stages)
                        totals[stage.Id] = allTotals.GetValueOrDefault(stage.Id);
                    if (rest is not null)
                        totals[rest.Id] = allTotals.GetValueOrDefault(rest.Id);

                    var baseline = fullMutationProblem is null
                        ? SqlServerDatabase.ReadCellWriteBaseline(conn, null, checked((int)full), token) : null;
                    if (fullMutationProblem is null && baseline is null)
                        throw new InvalidOperationException("Не прочитан исходный снимок полного КП.");
                    if (string.IsNullOrWhiteSpace(revisionBefore) || revisionBefore != await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false))
                        throw new InvalidOperationException(
                            "Распределение изменилось во время чтения. Обнови смету.");
                    token.ThrowIfCancellationRequested();
                    var index = StageAllocationPresentation.IndexSourcesBySystem(rows.Select(r => (r.SystemId, r.SrcId)));
                    var metrics = StageAllocationPresentation.Summarize(stages.Count,
                        rows.Select(r => (r.Price, r.Rest, (IReadOnlyList<decimal>)r.PerStage)), out var allocationAmounts);
                    token.ThrowIfCancellationRequested();
                    return new InlineStagesSnapshot(stages,
                        rows.ToDictionary(r => checked((int)r.SrcId)),
                        rest, totals, revisionBefore, index, metrics, fullMutationProblem,
                        allocationAmounts, baseline);
                }
                finally { _inlineStagesReadGate.Release(); }
            }, token);
            if (!ReadOwnerCurrent()) return false;
            if (data.Revision != _serverRevision)
            {
                InlineStagesSummary.Text = "Смета изменилась, обновляем распределение…";
                RequestRefresh();
                return false;
            }
            if (_scopedReadNonce is not null)
            {
                if (data.ScopedCursor is not { IsPartial:false } next ||
                    _scopedCursor is not { IsPartial:false } parent ||
                    !next.IsCompletedContinuationOf(parent) ||
                    _scopedStageObservedCursor is not null && !next.IsCompletedContinuationOf(_scopedStageObservedCursor) ||
                    _scopedFeedCursor is not null && !next.IsCompletedContinuationOf(_scopedFeedCursor))
                    throw new SqlWriteDependencyException("Изменилось поколение журнала этапов.");
                // The accepted observation survives even if subsequent WPF binding fails.
                // Discard the old history before advancing beyond a proven retention gap.
                if (data.FeedHistoryLost) ClearScopedEstimateHistory();
                _scopedStageObservedCursor = next;
            }
            if (!ReadOwnerCurrent()) return false;
            published = _inlineStagesData = data;
            _blankStageLabels = Array.AsReadOnly(
                Enumerable.Repeat("", data.Stages.Count + 1).ToArray());
            // WPF column/selection events can synchronously exit the mode.
            bool Current() => ReadOwnerCurrent() && data.Revision == _serverRevision &&
                ReferenceEquals(data, _inlineStagesData);
            RebuildInlineStageColumns();
            if (!Current()) return false;
            DrawInlineStageCards();
            if (!Current()) return false;
            ApplyFilter();
            if (!Current()) return false;
            if (_revealInlineStageColumns) RevealInlineStageColumns(data);
            return Current();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            if (ReadOwnerCurrent())
            {
                // UI publication may have failed after the native read.
                // Keep its observation but never authorize the partial display.
                _inlineStagesData = null;
                SetStatus("Этапы: " + ex.Message, true);
                InlineStagesSummary.Text = "Ошибка чтения этапов: " + ex.Message;
            }
            return false;
        }
        finally
        {
            if (ReferenceEquals(_inlineStagesReadCancellation, cancellation)) _inlineStagesReadCancellation = null;
            if (version == _inlineStagesVersion)
            {
                // Invalidate only our own partially bound payload, never a successor's.
                if (published is not null && ReferenceEquals(published, _inlineStagesData) &&
                    (!ReadOwnerCurrent() || published.Revision != _serverRevision))
                    _inlineStagesData = null;
                _inlineStagesLoading = false;
                if (!_detached)
                {
                    RefreshInlineStagesSelectionButtons();
                    if (_scopedReadNonce is not null) UpdateUndoButtons();
                }
            }
        }
    }

    private static readonly string[] StageTints =
    [ "#E8F0FF", "#EAF7EE", "#F4ECFF", "#FFF4E0", "#E6F6F8", "#FBEAF0" ];
    private static readonly string[] StageInk =
    [ "#1D4ED8", "#15803D", "#7E22CE", "#B45309", "#0E7490", "#BE185D" ];

    // The palette is shared by headers, cell styles and selection/card buttons.
    // Freezing makes the cached brush safe to reuse without per-element
    // change notifications; color and per-control state remain unchanged.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Brush> StageBrushes =
        new(StringComparer.Ordinal);

    private static Brush StageBrush(string hex) => StageBrushes.GetOrAdd(hex, CellRenderBrushes.FromHex);

    private static string ShortStageName(string name)
    {
        var index = name.IndexOf(" — ", StringComparison.Ordinal);
        return index >= 0 ? name[(index + 3)..] : name;
    }

    private void RebuildInlineStageColumns()
    {
        var data = _inlineStagesData;
        if (data is null) return;
        var keys = data.Stages.Select(s => new StageColumnKey(s.Id, ShortStageName(s.Name),
            !InlineStageParentEditable(data) || s.Rest || s.Locked || s.StageSum is not null)).ToArray();
        if (_inlineStageColumnKeys.SequenceEqual(keys) &&
            _inlineStageColumns.Count == keys.Length + 1 &&
            _inlineStageColumns.All(EstimateGrid.Columns.Contains))
            return;
        foreach (var col in _inlineStageColumns) EstimateGrid.Columns.Remove(col);
        _inlineStageColumns.Clear();
        _inlineStageIds.Clear();
        _inlineStageDefaultWidths.Clear();
        _estimateMeasuredMinimums = null;
        var currentIds = keys.Select(k => k.Id).Append(0L).ToHashSet();
        _hiddenInlineStageIds.RemoveWhere(id => !currentIds.Contains(id));
        foreach (var removed in _inlineStageManualWidths.Keys.Where(id => !currentIds.Contains(id)).ToArray())
            _inlineStageManualWidths.Remove(removed);
        _inlineStageColumnKeys = keys;
        for (var i = 0; i <= data.Stages.Count; i++)
        {
            var rest = i == data.Stages.Count;
            var id = rest ? 0L : data.Stages[i].Id;
            var title = rest ? "Остаток" : ShortStageName(data.Stages[i].Name);
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            style.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
            style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
            style.Setters.Add(new Setter(TextBlock.MarginProperty, LayoutSpacing.Get("LayoutNoInset")));
            style.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            style.Setters.Add(new Setter(TextBlock.ForegroundProperty,
                StageBrush(rest ? "#334155" : StageInk[i % StageInk.Length])));
            if (rest)
            {
                var warning = new DataTrigger { Binding = new Binding(nameof(EditableEstimateRow.StageOverrun)),
                    Value = true };
                warning.Setters.Add(new Setter(TextBlock.ForegroundProperty, StageBrush("#DC2626")));
                style.Triggers.Add(warning);
            }
            // Selection wins over stage tint and overrun text; the focused
            // cell retains the common overlay without changing its geometry.
            var selected = new DataTrigger
            {
                Binding = new Binding(nameof(DataGridCell.IsSelected))
                {
                    RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGridCell), 1)
                },
                Value = true
            };
            selected.Setters.Add(new Setter(TextBlock.ForegroundProperty, FindResource("GridSelectionTextBrush")));
            style.Triggers.Add(selected);
            // DataGridBoundColumn coerces any OneWay binding to read-only,
            // even when IsReadOnly=false. A template column keeps the snapshot
            // immutable while the existing CellEditEnding reads the editor text.
            var display = new FrameworkElementFactory(typeof(TextBlock));
            display.SetValue(FrameworkElement.StyleProperty, style);
            display.SetBinding(TextBlock.TextProperty,
                new Binding($"StageDisplay[{i}]") { Mode = BindingMode.OneWay });
            var editor = new FrameworkElementFactory(typeof(TextBox));
            editor.SetValue(FrameworkElement.StyleProperty, (Style)FindResource("EstimateStageEditor"));
            editor.SetBinding(TextBox.TextProperty,
                new Binding($"StageDisplay[{i}]") { Mode = BindingMode.OneWay });
            var column = new DataGridTemplateColumn
            {
                Header = title,
                Visibility = Visibility.Visible,
                CellTemplate = new DataTemplate { VisualTree = display },
                CellEditingTemplate = new DataTemplate { VisualTree = editor },
                Width = new DataGridLength(Math.Clamp(90 + title.Length * 5, 90, 170)),
                IsReadOnly = rest || keys[i].Locked,
                CanUserSort = false,
                CanUserReorder = true,
                HeaderStyle = CreateInlineStageHeaderStyle(i, rest),
                HeaderTemplate = CreateInlineStageHeaderTemplate()
            };
            _inlineStageColumns.Add(column);
            _inlineStageIds.Add(column, id);
            _inlineStageDefaultWidths[column] = column.Width.Value;
            if (_inlineStageManualWidths.TryGetValue(id, out var manualWidth))
                TableColumnMenu.ApplySavedWidth(column, manualWidth);
            if (_hiddenInlineStageIds.Contains(id))
                column.Visibility = Visibility.Collapsed;
            EstimateGrid.Columns.Add(column);
            column.DisplayIndex = EstimateGrid.Columns.Count - 1;
        }
        RestoreEstimateOrder();
        RequestEstimateColumnFit();
    }

    private void RevealInlineStageColumns(InlineStagesSnapshot snapshot)
    {
        // Do not change selection, current cell or the vertical scroll position.
        // Bring the first stage just inside the right edge, even with no rows.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_inlineStagesOn || _detached || !ReferenceEquals(snapshot, _inlineStagesData) ||
                !EstimateGrid.IsVisible || _inlineStageColumns.Count == 0 ||
                EstimateScrollViewer() is not { } scroll || scroll.ViewportWidth <= 0) return;
            var first = _inlineStageColumns.FirstOrDefault(c => c.Visibility == Visibility.Visible);
            if (first is null) { _revealInlineStageColumns = false; return; }
            var right = EstimateGrid.Columns
                .Where(c => c.Visibility == Visibility.Visible && c.DisplayIndex <= first.DisplayIndex)
                .Sum(c => c.ActualWidth);
            if (right > scroll.HorizontalOffset + scroll.ViewportWidth)
                scroll.ScrollToHorizontalOffset(Math.Max(0, right - scroll.ViewportWidth + 4));
            _revealInlineStageColumns = false;
        }), System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void DrawInlineStageCards()
    {
        InlineStagesCards.Children.Clear();
        _inlineStageCardText.Clear();
        var data = _inlineStagesData;
        if (data is null) return;
        InlineStagesCards.IsEnabled = (_deletePreview is null && !_moveReadbackPending && _bulkInsertPreview is null && !_cellMoneyPreviewActive && _stageEditSession is null);
        if (data.Stages.Count == 0)
        {
            InlineStagesCards.Children.Add(new TextBlock
            {
                Text = "Этапов пока нет — нажмите «+ Этап»",
                Foreground = (Brush)FindResource("UiMutedTextBrush"), Margin = LayoutSpacing.Get("LayoutStageEmptyHintInset")
            });
        }
        var metrics = data.Metrics;
        for (var i = 0; i < data.Stages.Count; i++)
        {
            var stage = data.Stages[i];
            var total = data.DocumentTotals.GetValueOrDefault(stage.Id);
            var count = metrics.AssignedCounts[i];
            var hasDifference = stage.StageSum is decimal goal && Math.Abs(total - goal) >= 1m;
            var status = stage.StageSum is null ? (stage.Locked ? "Подписан" : "В работе") :
                hasDifference ? $"Разница {N2(total - stage.StageSum.Value)} ₽" :
                stage.Locked ? "Подписан · сумма совпадает" : "Сумма совпадает";
            AddCard(stage.Id, ShortStageName(stage.Name), $"{N2(total)} ₽",
                $"{count} поз. · {status}", StageTints[i % StageTints.Length],
                StageInk[i % StageInk.Length], hasDifference);
        }
        if (data.Rest is { } rest)
        {
            var total = data.DocumentTotals.GetValueOrDefault(rest.Id);
            AddCard(rest.Id, "Остаток", $"{N2(total)} ₽",
                "Рассчитывается автоматически", "#F1F4F9", "#64748B", false);
        }

        InlineStagesSummary.Text =
            $"Не распределено строк: {metrics.UnassignedCount} · на {N2(metrics.RemainingAmount)} ₽" +
            (metrics.OverrunCount > 0 ? $" · Перебор: {metrics.OverrunCount}" : "");
    }

    private void InlineStageHeader_Click(object sender, RoutedEventArgs e)
    {
        if ((_deletePreview is not null || _moveReadbackPending || _bulkInsertPreview is not null) || sender is not DataGridColumnHeader header || _inlineStagesData is not { } data) return;
        var index = _inlineStageColumns.IndexOf(header.Column);
        if (index < 0 || index > data.Stages.Count) return;
        var stage = index == data.Stages.Count ? data.Rest : data.Stages[index];
        if (stage is null) return;
        e.Handled = true;
        ShowInlineStageMenu(header, stage, data);
    }

    private void ShowInlineStageMenu(FrameworkElement anchor, SqlServerStages.StageInfo stage,
        InlineStagesSnapshot snapshot)
    {
        if (_detached || _inlineStagesLoading || !ReferenceEquals(snapshot, _inlineStagesData)) return;
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var name = stage.Rest ? "Остаток" : ShortStageName(stage.Name);
        bool Writable() => BulkStageAllowed && ReferenceEquals(snapshot, _inlineStagesData) &&
            !stage.Rest && !stage.Locked && stage.StageSum is null;
        bool CanOpen() => IsEnabled && _inlineStagesOn && !_detached && !_serverConflict &&
            (_scopedReadNonce is null || snapshot.ScopedCursor is { } stageCursor &&
                stageCursor.IsCompletedContinuationOf(_scopedCursor) &&
                _estimate is { } estimate && ScopedEstimateReady(estimate)) &&
            !_inlineStagesLoading && !_inlineStageCommandBusy &&
            ReferenceEquals(snapshot, _inlineStagesData) && snapshot.Revision == _serverRevision &&
            !string.IsNullOrWhiteSpace(snapshot.Revision) &&
            !HasUnsettledCacheWrites && !HasActiveEstimateEdit() && stage.Id is > 0 and <= int.MaxValue &&
            (stage.Rest ? ReferenceEquals(snapshot.Rest, stage) :
                snapshot.Stages.Any(item => ReferenceEquals(item, stage)));
        var open = ContextMenuIcons.Create($"Открыть КП «{name}»", "File", CanOpen());
        open.Click += (_, _) =>
        {
            if (CanOpen() && Window.GetWindow(this) is MainWindow main)
                main.NavigateToStageEstimate(this, checked((int)stage.Id), _objectId,
                    _contractId, stage.Rest, snapshot.Revision, snapshot.ScopedCursor, CanOpen);
        };
        menu.Items.Add(open);
        void Add(string label, string glyph, string action, bool danger = false)
        {
            bool Allowed() => action == "delete" && _scopedReadNonce is not null
                ? CanDeleteScopedInlineStage(snapshot, stage) : Writable();
            var item = ContextMenuIcons.Create(label, glyph, Allowed(), danger: danger);
            item.Click += async (_, _) =>
            {
                if (!Allowed()) return;
                if (action == "delete" && _scopedReadNonce is not null)
                    await InvokeScopedStageActionAsync(stage, action, snapshot);
                else await InvokeInlineStageActionAsync(stage.Id, action, snapshot);
            };
            menu.Items.Add(item);
        }
        if (stage.Rest)
        {
            menu.Items.Add(new Separator());
            var info = new MenuItem { Header = "Остаток рассчитывается автоматически", IsEnabled = false };
            menu.Items.Add(info);
            if (_scopedReadNonce is not null && stage.EmptyAutomaticRestCandidate)
                Add("Переместить пустой остаток в корзину…", "Trash", "delete", danger: true);
        }
        else
        {
            Add("СМР по системам…", "List", "systems");
            Add("Название…", "Edit", "rename");
            Add("СМР, транспорт и сумма по договору…", "List", "money");
            menu.Items.Add(new Separator());
            Add($"Весь остаток — в «{name}»", "Download", "put");
            Add($"Очистить «{name}»", "X", "clear");
            Add($"Удалить «{name}»…", "Trash", "delete", danger: true);
        }
        menu.IsOpen = true;
    }

    /// <summary>True only for individual rows of an editable, unsigned stage.</summary>
    private bool CanEditInlineStage(EditableEstimateRow row, DataGridColumn column,
        out int stageIndex)
    {
        stageIndex = _inlineStageColumns.IndexOf(column);
        var data = _inlineStagesData;
        return StageCellInputAllowed && data is not null &&
            stageIndex >= 0 && stageIndex < data.Stages.Count &&
            !data.Stages[stageIndex].Rest && !data.Stages[stageIndex].Locked &&
            data.Stages[stageIndex].StageSum is null &&
            !row.IsSystem && !row.IsSub && !row.IsVirtual &&
            ReferenceEquals(RowViewIndex.ByPositionId.GetValueOrDefault(row.Id), row) &&
            data.Rows.ContainsKey(row.Id);
    }

    /// <summary>
    /// Python StageMode.save: validate source row, require confirmation
    /// for exceeding the available remainder, then apply the stage/rest
    /// changes inside a SINGLE serializable SQL transaction.
    /// </summary>
    private bool SaveInlineStageCell(EditableEstimateRow row, DataGridColumn column, string input)
    {
        using var operation = StartupTrace.BeginOperation();
        using var trace = StartupTrace.MeasureElapsed("stage_inline_save_cell");
        using var admitTrace = StartupTrace.MeasureElapsed("stage_inline_admit_prepare");
        if (!CanEditInlineStage(row, column, out var index) ||
            _inlineStagesData is not { } snapshot ||
            !TryGetInlineStageDisplayRow(row.Id, out var source))
            return false;

        if (!StageAllocationPresentation.TryParseNonnegative(input, out var qty))
        {
            SetStatus("Некорректное количество этапа. Введи число или формулу.", true);
            return false;
        }
        var stage = snapshot.Stages[index];
        var formula = NumberText.FormulaText(input);
        var change = StageQuantityPreview.TryApply(source, index, stage.Id, qty, formula);
        if (change is null)
        {
            SetStatus("Некорректное количество или формула этапа; для удаления введите 0.", true);
            return false;
        }
        var previousFormula = source.StageFormulas.ElementAtOrDefault(index) ?? "";
        // Scoped input already uses the exact six-decimal projection. A
        // change by one displayed unit (or explicit tiny-to-zero deletion)
        // is not a no-op; retain the historic tolerance only for legacy.
        var sameQuantity = _scopedReadNonce is not null
            ? change.PreviousQuantity == change.Row.PerStage[index]
            : Math.Abs(change.PreviousQuantity - change.Row.PerStage[index]) <= StageAllocationPresentation.Epsilon;
        if (sameQuantity && previousFormula == (formula ?? "")) return true;

        // A modal confirmation pumps the Dispatcher. Retain the source graph
        // from the original displayed document, not a later projection.
        var inputDocument = _estimate;
        var inputNonce = _scopedReadNonce;
        var graph = inputNonce is null ? null : FreezeStageSourceGraph(row);
        if (inputNonce is not null && graph is null)
        {
            SetStatus("Исходная позиция изменилась. Обновите распределение.", true);
            return false;
        }

        if (StageAllocationPresentation.NeedsOverrunConfirmation(
            source.Qty, source.PerStage, index, change.Row.PerStage[index]))
        {
            var available = source.Qty -
                source.PerStage.Where((_, i) => i != index).Sum();
            var availableText = Math.Max(0m, available).ToString(
                "0.######", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"));
            var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _stageCellConfirmation = confirmation;
            MessageBoxResult response;
            try
            {
                response = MessageBox.Show(Window.GetWindow(this),
                    $"Осталось {availableText} {source.Unit}. Записать {StageAllocationPresentation.Qty(change.Quantity)} " +
                    $"в «{ShortStageName(stage.Name)}» — больше остатка?",
                    "Больше остатка", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No);
            }
            finally
            {
                _stageCellConfirmation = null;
                confirmation.TrySetResult(true);
            }
            if (response != MessageBoxResult.Yes)
            {
                SetStatus("Изменение этапа отменено.", false);
                return true;
            }
        }

        // Recheck the exact allocation projection after the modal. Own
        // earlier receipts can advance the revision but not change this row.
        if (!ReferenceEquals(snapshot, _inlineStagesData) || inputNonce != _scopedReadNonce ||
            (inputNonce is not null && !ReferenceEquals(inputDocument, _estimate)) ||
            !CanEditInlineStage(row, column, out var currentIndex) || currentIndex != index ||
            !TryGetInlineStageDisplayRow(row.Id, out var current) || !ReferenceEquals(source, current))
        {
            SetStatus("Распределение изменилось. Повтори ввод после обновления.", true);
            return false;
        }

        admitTrace?.Dispose();
        return AcceptStageCell(snapshot, row, index, source, change, input, graph);
    }

    private void InlineStagesFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_inlineStagesOn || _inlineStagesData is null ||
            InlineStagesFilter.SelectedItem is not ComboBoxItem item)
            return;
        var filter = item.Tag as string ?? StageAllocationPresentation.All;
        if (_inlineStagesFilter == filter) return;
        _inlineStagesFilter = filter;
        ApplyFilter();
    }

    /// <summary>Computes the stage read-only cells for original or equal-group rows.</summary>
    private void FillInlineStageCells(EditableEstimateRow row)
    {
        var data = _inlineStagesData;
        if (!_inlineStagesOn || data is null ||
            row.HasStagePresentation(_inlineStagesVersion) &&
                (!row.IsGroup || _inlineStageGroupDisplays.ContainsKey(row))) return;
        PublishInlineStageRow(row);
    }

    private void PublishInlineStageRow(EditableEstimateRow row)
    {
        if (_inlineStagesData is not { } data) return;
        if (row.IsSystem || row.IsSub || row.IsTypeHeader)
        {
            row.PublishStagePresentation(_inlineStagesVersion, _blankStageLabels, false);
            return;
        }

        // Real positions already contain all the authoritative allocation
        // values. Only synthetic equal-position groups need aggregation.
        if (!row.IsGroup)
        {
            if (TryGetInlineStageDisplayRow(row.Id, out var source))
                row.PublishStagePresentation(_inlineStagesVersion,
                    StageAllocationPresentation.CellLabels(source.PerStage, source.Rest),
                    source.Rest < -StageAllocationPresentation.Epsilon);
            else
                row.PublishStagePresentation(_inlineStagesVersion, _blankStageLabels, false);
            return;
        }

        // Keep the numeric aggregate from the same ordered member traversal.
        // Never reconstruct quantities from the displayed labels.
        var projection = new StageQuantityPreview.GroupProjection(data.Stages.Count);
        foreach (var id in row.GroupMemberIds)
        {
            if (!TryGetInlineStageDisplayRow(checked((int)id), out var found)) continue;
            projection.Add(found);
        }
        _inlineStageGroupDisplays[row] = new(data, _inlineStagesVersion,
            _stageEditSession, _stageEditSession?.Accepted ?? 0, projection);
        row.PublishStagePresentation(_inlineStagesVersion,
            projection.HasMember ? projection.Labels() : _blankStageLabels, projection.Overrun);
    }

    private void PublishAcceptedStageGroup(EditableEstimateRow group, StageEditSession session,
        int index, StageQuantityPreview.Change change)
    {
        if (_inlineStageGroupDisplays.TryGetValue(group, out var cached) &&
            ReferenceEquals(cached.Owner, session.Snapshot) &&
            cached.Version == _inlineStagesVersion &&
            (cached.Session is null || ReferenceEquals(cached.Session, session)) &&
            group.HasStagePresentation(_inlineStagesVersion))
        {
            // A synchronous binding callback may have rebuilt this group
            // against the already-published session.Rows. Do not apply twice.
            if (cached.Accepted == session.Accepted && ReferenceEquals(cached.Session, session)) return;
            // Only the immediate predecessor is proved. A group skipped
            // during any accepted edit may have been hidden; recompute it.
            if (cached.Accepted == session.Accepted - 1 && cached.Projection.TryAdvance(index, change))
            {
                using var trace = StartupTrace.MeasureElapsed("stage_inline_group_delta");
                _inlineStageGroupDisplays[group] = cached with { Session = session, Accepted = session.Accepted };
                group.PublishStagePresentation(_inlineStagesVersion,
                    cached.Projection.Labels(index, group.StageDisplay), cached.Projection.Overrun);
                return;
            }
        }
        // Unknown mount/version or decimal range: preserve the old full
        // ordered calculation on the current accepted overlay.
        using (StartupTrace.MeasureElapsed("stage_inline_group_full"))
            PublishInlineStageRow(group);
    }

    /// <summary>
    /// Search, "Вид" and stage filter compose: keep matching real rows
    /// and their tree headers without changing SQL position order.
    /// </summary>
    private List<EditableEstimateRow> ApplyInlineStagesFilter(List<EditableEstimateRow> rows)
    {
        _inlineStageGroupDisplays.Clear();
        if (!_inlineStagesOn || _inlineStagesData is null) return rows;
        if (_inlineStagesFilter == StageAllocationPresentation.All)
        {
            foreach (var row in rows) FillInlineStageCells(row);
            return rows;
        }

        var keep = StageFilterAncestors.Mark(rows.Count,
            i => rows[i].DisplayIndentLevel,
            i => rows[i].IsSystem || rows[i].IsGroup || rows[i].IsTypeHeader,
            i =>
            {
                var row = rows[i];
                if (row.IsSystem || row.IsSub || row.IsTypeHeader) return false;
                bool Matches(long id) => TryGetInlineStageDisplayRow(checked((int)id),
                    out var source) && StageAllocationPresentation.Matches(
                        source.Rest, source.PerStage, _inlineStagesFilter);
                return row.IsGroup ? row.GroupMemberIds.Any(Matches) : Matches(row.Id);
            });
        var visible = new List<EditableEstimateRow>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (!keep[i]) continue;
            FillInlineStageCells(rows[i]);
            visible.Add(rows[i]);
        }
        return visible;
    }

}

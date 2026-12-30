using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

/// <summary>
/// Python stage_mode.picked() / put_rest() / take_out_all():
/// group and section selections resolve to real source position IDs;
/// no virtual IDs reach the SQL Server bulk writer.
/// </summary>
public partial class EstimateView
{
    private bool? _inlineStagePilotTarget;

    private bool IsInlineStagePilotTarget()
    {
        // The EstimateView connection string is readonly. Cache only this
        // local classification, never the mutable document's write authority.
        if (_inlineStagePilotTarget is bool known) return known;
        var result = new SqlConnectionStringBuilder(_sqlConnectionString).InitialCatalog
            .StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase);
        _inlineStagePilotTarget = result;
        return result;
    }

    private bool InlineStageParentEditable(InlineStagesSnapshot snapshot) =>
        snapshot.FullMutationProblem is null && _estimate is { Locked: false } && !_doc.StageRest &&
        IsInlineStagePilotTarget();

    // The writer gate is entered after dispatch has reserved its own pending
    // write. Recheck the same context without rejecting that reservation.
    private bool InlineStageWriteContextCurrent(InlineStagesSnapshot snapshot) =>
        ActiveEstimateWriter() && _visibleEstimateMode == "estimate" && _inlineStagesOn &&
        !_inlineStagesLoading && ReferenceEquals(snapshot, _inlineStagesData) &&
        !string.IsNullOrWhiteSpace(snapshot.Revision) && snapshot.Revision == _serverRevision &&
        !_serverConflict && !_cellSaveQueue.Blocked && !_saveAwaitingReadback &&
        _saveError is null && InlineStageParentEditable(snapshot);

    private bool BulkStageAllowed =>
        _inlineStagesData is { } snapshot && !_inlineStageCommandBusy &&
        !HasUnsettledCacheWrites && (_scopedReadNonce is null
            ? InlineStageWriteContextCurrent(snapshot) : ScopedStageReady(snapshot));

    private InlineStagesSnapshot? _selectionButtonsSnapshot;

    private IReadOnlyList<long> SelectedStageSourceIds() =>
        SelectedStageSourceSet().OrderBy(id => id).ToArray();

    private HashSet<long> SelectedStageSourceSet()
    {
        using var trace = StartupTrace.MeasureElapsed("stage_inline_selection_sources");
        var ids = new HashSet<long>();
        if (_inlineStagesData is not { } data || EstimateGrid is null)
            return ids;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (selection.Length != EstimateGrid.SelectedItems.Count) return ids;
        // Avoid constructing a full-view set for a single selected row.
        if (selection.Length <= 32)
        {
            if (selection.Any(row => !EstimateGrid.Items.Contains(row))) return ids;
        }
        else
        {
            var visible = EstimateGrid.Items.OfType<EditableEstimateRow>()
                .ToHashSet(ReferenceEqualityComparer.Instance);
            if (!selection.All(visible.Contains)) return ids;
        }
        foreach (var row in selection)
        {
            if (row.IsTypeHeader) continue; // type headings are not positions

            if (row.IsGroup)
            {
                if (row.GroupMemberIds.Any(id => id is <= 0 or > int.MaxValue ||
                    !data.Rows.ContainsKey((int)id))) return new HashSet<long>();
                foreach (var id in row.GroupMemberIds) ids.Add(id);
            }
            else if (row.IsSystem)
            {
                // Python picked(): selecting a system means all its real
                // top-level positions (not virtual headings or child rows).
                ids.UnionWith(data.SourcesBySystem[row.Source.SystemId]);
            }
            else if (row.IsSub && row.Source.ParentPositionId is int parent)
            {
                if (data.Rows.ContainsKey(parent)) ids.Add(parent);
            }
            else if (!row.IsVirtual && data.Rows.ContainsKey(row.Id))
            {
                ids.Add(row.Id);
            }
        }
        return ids;
    }

    // Selection can change without loading or writing any allocation. Keep
    // the existing stage buttons/guards in sync from the actual row event;
    // no new owner, SQL read or button rebuild on the same snapshot.
    private void EstimateGrid_InlineStageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, EstimateGrid) || !ReferenceEquals(e.OriginalSource, EstimateGrid) ||
            e.AddedItems.Count == 0 && e.RemovedItems.Count == 0 || _detached ||
            !_inlineStagesOn || _visibleEstimateMode != "estimate" || _inlineStagesData is null) return;
        RefreshInlineStagesSelectionButtons();
    }

    private void RefreshInlineStagesSelectionButtons()
    {
        using var trace = StartupTrace.MeasureElapsed("stage_inline_selection_buttons");
        RefreshInlineStageCommandButtons();
        if (InlineStagesSelectionButtons is null || InlineStagesSelectionInfo is null)
            return;
        var data = _inlineStagesData;
        if (!_inlineStagesOn || data is null)
        {
            ClearInlineSelectionButtons();
            InlineStagesSelectionInfo.Text = "";
            return;
        }

        var ids = SelectedStageSourceSet();
        var editable = BulkStageAllowed;
        InlineStagesSelectionInfo.Text = !IsInlineStagePilotTarget()
            ? "Массовое распределение пока доступно только на тестовой БД."
            : ids.Count > 0 ? $"Выделено: {ids.Count} позиций →"
                            : "Выдели позиции, группу или систему →";

        // No inactive button wall before selection; signed stages remain
        // visible in the cards and grid but are not allocation targets.
        if (ids.Count == 0)
        {
            ClearInlineSelectionButtons();
            return;
        }
        // Buttons capture only a stage ID; the command resolves current selection
        // and checks the current authoritative snapshot again on every click.
        if (ReferenceEquals(_selectionButtonsSnapshot, data))
        {
            foreach (var child in InlineStagesSelectionButtons.Children.OfType<Button>())
                child.IsEnabled = editable;
            return;
        }
        ClearInlineSelectionButtons();
        _selectionButtonsSnapshot = data;
        for (var i = 0; i < data.Stages.Count; i++)
        {
            var stage = data.Stages[i];
            if (stage.Locked || stage.Rest || stage.StageSum is not null) continue;
            var sourceId = stage.Id;
            var btn = new Button
            {
                Content = $"→ {ShortStageName(stage.Name)}",
                IsEnabled = editable && ids.Count > 0 && !stage.Locked,
                Style = (Style)FindResource("PythonToolbarButton"),
                MinHeight = 28, Margin = LayoutSpacing.Get("LayoutStageBatchActionGap"),
                Padding = LayoutSpacing.Get("LayoutStageBatchActionPadding"),
                Background = StageBrush(StageTints[i % StageTints.Length]),
                BorderBrush = StageBrush("#D0D7E2"),
                ToolTip = stage.Locked
                    ? "Подписанный этап нельзя изменять"
                    : "Весь положительный остаток выделенных позиций → этап, одной SQL-транзакцией"
            };
            btn.Click += async (_, _) => await RunSelectedStageBatchAsync(
                StageBatchPlanner.Action.PutRemaining, sourceId);
            InlineStagesSelectionButtons.Children.Add(btn);
        }

        if(_scopedReadNonce is not null && _scopedFeedKinds?.Contains(SqlStageAllocationCommand.FixtureKind)==true &&
            data.Stages.Count(s=>!s.Locked && !s.Rest && s.StageSum is null)>=2)
        {
            var transfer=new Button
            {
                Content="Между этапами…",IsEnabled=editable,
                Style=(Style)FindResource("PythonToolbarButton"),
                MinHeight=28,Margin=LayoutSpacing.Get("LayoutStageBatchActionGap"),
                Padding=LayoutSpacing.Get("LayoutStageBatchActionPadding"),
                ToolTip="Перенести весь объём выделенных позиций из одного этапа в другой"
            };
            transfer.Click+=async (_,_)=>await TransferScopedStageSelectionAsync();
            InlineStagesSelectionButtons.Children.Add(transfer);
        }

        var remove = new Button
        {
            Content = "Убрать из этапов",
            // stage_mode.py:382 button("Убрать из этапов", "x"): the same vector glyph, not a text sign
            ContentTemplate = (DataTemplate)FindResource("IconLabelX"),
            Style = (Style)FindResource("PythonToolbarButton"),
            MinHeight = 28, Margin = LayoutSpacing.Get("LayoutStageBatchActionGap"),
            Padding = LayoutSpacing.Get("LayoutStageBatchActionPadding"),
            IsEnabled = editable && ids.Count > 0,
            ToolTip = "Убрать выбранные позиции из всех НЕподписанных этапов и вернуть в остаток"
        };
        remove.Click += async (_, _) => await RunSelectedStageBatchAsync(
            StageBatchPlanner.Action.ReturnSelected, null);
        InlineStagesSelectionButtons.Children.Add(remove);
    }

    private void ClearInlineSelectionButtons()
    {
        _selectionButtonsSnapshot = null;
        InlineStagesSelectionButtons.Children.Clear();
    }

    private async Task RunSelectedStageBatchAsync(StageBatchPlanner.Action action,
        long? stageId)
    {
        if (!BulkStageAllowed || _inlineStagesData is not { } data)
        {
            SetStatus("Массовые изменения доступны после проверки на тестовой GmcSmetaPilot_*.", true);
            return;
        }
        var selected = SelectedStageSourceIds();
        if (selected.Count == 0)
        {
            SetStatus("Сначала выбери реальные позиции или разделы.", true);
            return;
        }
        var expected = selected.Select(id =>
        {
            var row = data.Rows[checked((int)id)];
            return new StageBatchPlanner.Snapshot(
                row.SrcId, row.Qty, row.Rest, row.PerStage.ToArray());
        }).ToArray();
        var stageIds = data.Stages.Select(x => x.Id).ToArray();
        var index = action == StageBatchPlanner.Action.PutRemaining
            ? Array.IndexOf(stageIds, stageId ?? 0L) : -1;

        IReadOnlyList<StageBatchPlanner.Change> preview;
        try
        {
            preview = StageBatchPlanner.Plan(expected, selected, stageIds.Length,
                action, index);
        }
        catch (Exception ex)
        {
            SetStatus("Выделение этапов: " + ex.Message, true);
            return;
        }
        if (preview.Count == 0)
        {
            SetStatus(action == StageBatchPlanner.Action.PutRemaining
                ? "В выделенных строках нет положительного остатка для переноса."
                : "Выделенные строки не распределены по этапам.", false);
            // A no-op is only a displayed preview, never a SQL receipt.
            // Refresh the still-owned list through the normal coalesced reader.
            if (_scopedReadNonce is not null && ScopedStageReady(data) &&
                ReferenceEquals(data, _inlineStagesData) && SelectedStageSourceIds().SequenceEqual(selected))
                RequestRefresh();
            return;
        }
        if (preview.Any(x => data.Stages[x.StageIndex] is { } stage &&
            (stage.Locked || stage.Rest || stage.StageSum is not null)))
        {
            SetStatus("Выделенные позиции используются в подписанном этапе. Операция отменена.", true);
            return;
        }

        var affected = preview.Select(x => x.PositionId).Distinct().Count();
        var destination = action == StageBatchPlanner.Action.PutRemaining
            ? $"«{ShortStageName(data.Stages[index].Name)}»" : "остаток";
        var text = action == StageBatchPlanner.Action.PutRemaining
            ? $"Перенести положительный остаток {affected} позиций в {destination}?"
            : $"Убрать {affected} выделенных позиций из этапов? " +
              "Само полное КП не изменится.";
        text += $"\nБудет изменено ячеек: {preview.Count}. " +
            "\nДействие выполняется одной транзакцией SQL Server " +
            "и при ошибке отменяется целиком.";
        bool Confirm() => MessageBox.Show(Window.GetWindow(this), text, "Распределение этапов",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

        // Freeze the native graph before opening the modal in the owned route.
        // Changes while it is open must conflict with that original, not be recaptured.
        if (_scopedReadNonce is not null)
        {
            await RunScopedStageBatchAsync(data, action, stageId, selected, Confirm);
            return;
        }
        if (!Confirm()) return;

        // Freeze the preview exactly as shown; recheck the selection after
        // the modal confirmation, and pass the displayed revision to SQL.
        if (!BulkStageAllowed || !ReferenceEquals(data, _inlineStagesData) ||
            !SelectedStageSourceIds().SequenceEqual(selected))
        {
            SetStatus("Распределение или выделение изменилось. Повтори команду.", true);
            return;
        }
        // A protocol change during the legacy modal must not dispatch its writer.
        if (_scopedReadNonce is not null) return;
        var rev = data.Revision;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        System.Threading.Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        RefreshInlineStagesSelectionButtons();
        SetStatus($"Сохранение этапов: {affected} позиций…", false);
        await _writeLock.WaitAsync();
        try
        {
            if (!InlineStageWriteContextCurrent(data) || rev != _serverRevision ||
                !SelectedStageSourceIds().SequenceEqual(selected))
                throw new InvalidOperationException("Распределение или выделение изменилось до записи.");
            var result = await Task.Run(() => SqlServerStages.ChangeSelected(
                _sqlConnectionString, _contractId, stageId, action,
                selected, stageIds, expected, rev));
            if (!result.Saved)
            {
                _saveError = "Распределение не сохранено: " + result.Error;
                _serverConflict = true;
                return;
            }
            _serverRevision = result.Revision;
            _saveAwaitingReadback = true;
        }
        catch (Exception ex)
        {
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Массовое распределение не подтверждено: " + ex.Message;
        }
        finally
        {
            _writeLock.Release();
            if (System.Threading.Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError ?? "Распределение записано, выполняется сверка…", _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
            RefreshInlineStagesSelectionButtons();
        }
    }
}

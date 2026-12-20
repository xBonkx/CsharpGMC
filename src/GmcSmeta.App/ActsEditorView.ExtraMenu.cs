using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private HashSet<long> _sharedExtraIds = new();
    private bool _scopedExtraMovePreparing;

    // Read once per confirmed act snapshot, not once per context-menu opening.
    private static HashSet<long> ReadSharedExtras(SqlConnection conn, long actId, CancellationToken token = default,
        SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        var ids = new HashSet<long>();
        if (actId == 0) return ids;
        using var cmd = new SqlCommand(
            "SELECT DISTINCT p.id FROM dbo.act_lines al " +
            "JOIN dbo.positions p ON p.id=al.position_id " +
            "WHERE al.act_id=@act AND p.out_of_kp=1 AND p.parent_id IS NULL " +
            "AND EXISTS(SELECT 1 FROM dbo.act_lines other " +
            "WHERE other.position_id=p.id AND other.act_id<>@act)", conn, transaction);
        cmd.Parameters.Add("@act", System.Data.SqlDbType.BigInt).Value = actId;
        using var reader = token.CanBeCanceled
            ? cmd.ExecuteReaderAsync(token).GetAwaiter().GetResult() : cmd.ExecuteReader();
        while (token.CanBeCanceled ? reader.ReadAsync(token).GetAwaiter().GetResult() : reader.Read())
            ids.Add(SqlInteger.ReadInt64(reader, 0));
        token.ThrowIfCancellationRequested();
        return ids;
    }

    private bool CanMoveExtra(KsRowVm row, long actId, string revision) =>
        !_building && !_loadingAct && !_loadFailed && !ActWritePending &&
        !_signed && !_contractLocked && _actId == actId &&
        (_scopedReadNonce is null ? !string.IsNullOrWhiteSpace(revision) && _revision == revision :
            ScopedExtraEditRowAvailable(row)) &&
        _rows?.Contains(row) == true && !row.IsSection && row.OutOfKp &&
        row.InAct && !_sharedExtraIds.Contains(row.PositionId);

    private void AddExtraMoveCommands(ContextMenu menu, KsRowVm row, long actId, string revision, Func<bool> menuCurrent)
    {
        if (_scopedExtraMovePreparing || !CanMoveExtra(row, actId, revision) || _rows is null) return;
        var peers = _rows.Where(r => !r.IsSection && r.SystemId == row.SystemId &&
            (!r.OutOfKp || r.InAct)).ToArray();
        var index = Array.IndexOf(peers, row);
        if (index < 0 || peers.Length < 2) return;

        void Add(string label, int direction, bool enabled = true)
        {
            // Python ks_view._row_menu leaves these three movement actions icon-free.
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += async (_, _) => await MoveExtraFromMenuAsync(row, actId, revision, direction, menuCurrent);
            menu.Items.Add(item);
        }
        Add("Выше", -1, index > 0);
        Add("Ниже", 1, index < peers.Length - 1);
        Add("Переместить после позиции…", 0);
    }

    private async Task MoveExtraFromMenuAsync(KsRowVm row, long actId, string revision, int direction, Func<bool> menuCurrent)
    {
        if (_scopedExtraMovePreparing || !menuCurrent() || !CanMoveExtra(row, actId, revision)) return;
        var scoped=_scopedReadNonce is not null;
        var scopedTarget=CaptureScopedReadTarget();
        var displayed=_sheet;
        if (scoped && (scopedTarget is null || displayed is null)) return;
        long? anchorId = null;
        if (direction == 0)
        {
            var choices = _rows!.Where(r => !r.IsSection && r.SystemId == row.SystemId &&
                    r.PositionId != row.PositionId && (!r.OutOfKp || r.InAct))
                .Select(r => new ExtraAnchor(r.PositionId, $"{r.Num}  {r.Name}".Trim())).ToArray();
            if (choices.Length == 0) return;
            var picker = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(ExtraAnchor.Label),
                SelectedIndex = 0, MinWidth = 300, Margin = LayoutSpacing.Get("LayoutActExtraPickerGap") };
            var dialog = new Window
            {
                Title = "Переместить после позиции", Width = 560,
                SizeToContent = SizeToContent.Height, Owner = Window.GetWindow(this),
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
            };
            var panel = new StackPanel { Margin = LayoutSpacing.Get("LayoutDialogMargin") };
            panel.Children.Add(new TextBlock { Text = "Выберите позицию в этой системе:", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(picker);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = new Button { Content = "Переместить", Style = (Style)FindResource("PythonToolbarPrimary") };
            var cancel = new Button { Content = "Отмена", IsCancel = true,
                Style = (Style)FindResource("PythonToolbarButton"), Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap") };
            ok.Click += (_, _) => { if (picker.SelectedItem is ExtraAnchor) dialog.DialogResult = true; };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            ModalFormKeyboard.Configure(dialog, picker, cancel, picker, ok, cancel);
            if (dialog.ShowDialog() != true || picker.SelectedItem is not ExtraAnchor anchor) return;
            anchorId = anchor.Id;
        }

        if (_scopedExtraMovePreparing || !menuCurrent() || !CanMoveExtra(row, actId, revision) ||
            !GridEditInteraction.TryCommitEditor(ActGrid) ||
            !menuCurrent() || !CanMoveExtra(row, actId, revision))
        {
            SetStatus("Данные изменились. Повторите команду после обновления КС.", true);
            return;
        }

        // A modal picker can pump a reload or switch the admitted context.
        // Never submit an old selection, or fall through to the legacy writer.
        if(scoped!=(_scopedReadNonce is not null) || !ReferenceEquals(displayed,_sheet))
        {
            SetStatus("Контекст перемещения изменился. Откройте команду снова.",true);
            return;
        }
        if(scoped)
        {
            if (scopedTarget is null || displayed is null || _rows is not { } rows ||
                Window.GetWindow(this) is not { IsLoaded: true } owner) return;
            bool DisplayCurrent() => _actId == scopedTarget.ActId && _contractId == scopedTarget.ContractId &&
                _connectionString == scopedTarget.ConnectionString && _scopedReadNonce == scopedTarget.ScopedNonce &&
                ReferenceEquals(_sheet, displayed) && ReferenceEquals(_rows, rows) &&
                ReferenceEquals(ActGrid.ItemsSource, rows);
            bool WindowCurrent() => owner.IsLoaded && ReferenceEquals(owner, Window.GetWindow(this)) && DisplayCurrent();
            bool CurrentMove() => WindowCurrent() && IsCurrentReadCommand(scopedTarget) &&
                menuCurrent() && CanMoveExtra(row, actId, revision);
            if (!CurrentMove()) return;
            Action? restore = null;
            _scopedExtraMovePreparing = true;
            try
            {
                restore = ShowScopedExtraMovePreview(rows, displayed, row, direction, anchorId, DisplayCurrent);
                if (!CurrentMove()) return;
                var basis=await ReadScopedExtraAsync(scopedTarget,displayed,row.SystemId,protectedEditTarget:row.PositionId);
                if (!CurrentMove())
                {
                    if (WindowCurrent()) SetStatus("Данные изменились. Повторите команду после обновления КС.", true);
                    return;
                }
                await SubmitScopedExtraAsync(SqlActExtraCommand.Move(scopedTarget.ScopedNonce!,basis,row.PositionId,
                    direction,anchorId,false,Guid.NewGuid(),_scopedSession),"Перемещение доппозиции: "+row.Name);
            }
            catch(Exception ex) { if (WindowCurrent()) SetStatus("Доппозиция: "+ex.Message,true); }
            finally
            {
                // ACK/recovery can replace the grid. Restore only our own provisional move in the old projection.
                try { restore?.Invoke(); }
                finally { _scopedExtraMovePreparing = false; }
            }
            return;
        }
        var connectionString = _connectionString;
        var contractId = _contractId;
        var positionId = row.PositionId;
        var baseline = ActBaselineAt(revision);
        try
        {
            var saved = await RunActWriteAsync(() => SqlServerActs.MoveExtraLine(
                connectionString, actId, positionId, direction, revision, anchorId,
                expectedContractId: contractId, documentBaseline: baseline));
            if (_actId != actId || _contractId != contractId || _connectionString != connectionString) return;
            SetStatus(saved.Saved ? "Порядок позиций сохранён." : "Перемещение отменено: " + saved.Error, !saved.Saved);
            await ReloadAsync(actId, reuseList: false);
            if (_actId == actId && _rows?.FirstOrDefault(r => !r.IsSection && r.PositionId == positionId) is { } restored)
            {
                GridSelectionScope.SelectRows(ActGrid, new[] { restored });
                ActGrid.ScrollIntoView(restored);
            }
        }
        catch (Exception ex)
        {
            if (_actId != actId || _contractId != contractId || _connectionString != connectionString) return;
            _revision = "";
            SetStatus("Результат перемещения не подтверждён: " + ex.Message +
                ". Обновите КС перед повтором.", true);
            await ReloadAsync(actId, reuseList: false);
        }
    }

    private Action? ShowScopedExtraMovePreview(ObservableCollection<KsRowVm> rows,
        SqlServerActs.ActSheetData displayed, KsRowVm row, int direction, long? anchorId, Func<bool> displayCurrent)
    {
        // Moving through a sorted or multi-row cell selection can change the visible order
        // of the selection. Keep the existing guarded write in those cases, without a preview.
        if (!displayCurrent() || ActGrid.Items.SortDescriptions.Count != 0 ||
            CollectionViewSource.GetDefaultView(rows) is ListCollectionView { CustomSort: not null } ||
            !GridSelectionScope.MatchesRows(ActGrid, new[] { row })) return null;

        var roots = displayed.Positions.Where(p => p.SystemId == row.SystemId)
            .Select(p => new KsExtraOrdering.Row(p.PositionId, p.OutOfKp, p.LineId is not null)).ToArray();
        var offset = Array.FindIndex(roots, p => p.Id == row.PositionId);
        var from = rows.IndexOf(row);
        var first = from - offset;
        if (offset < 0 || from < 0 || first < 0 || first + roots.Length > rows.Count) return null;
        for (var i = 0; i < roots.Length; i++)
        {
            var peer = rows[first + i];
            if (peer.IsSection || peer.SystemId != row.SystemId || peer.PositionId != roots[i].Id) return null;
        }

        var order = KsExtraOrdering.Plan(roots, row.PositionId, direction, anchorId);
        var to = first + Array.IndexOf(order.ToArray(), row.PositionId);
        if (to < first || to == from) return null;
        void Restore()
        {
            if (displayCurrent() && from < rows.Count && to < rows.Count && ReferenceEquals(rows[to], row))
                rows.Move(to, from);
        }
        rows.Move(from, to);
        return Restore;
    }

    private sealed record ExtraAnchor(long Id, string Label);
}

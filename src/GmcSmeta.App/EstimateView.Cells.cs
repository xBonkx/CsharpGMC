using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
namespace GmcSmeta.App;

/// <summary>Правка ячеек таблицы: разрешение колонок, постановка сохранений в очередь, цена работы.</summary>
public partial class EstimateView
{
    private void EstimateGrid_BeginningEdit(object sender, DataGridBeginningEditEventArgs e)
    {
        if (e.Row.Item is not EditableEstimateRow row) { e.Cancel = true; return; }
        if (row.IsPendingInsert)
        {
            e.Cancel = !CanEditPendingInsert(row, Field(e.Column));
            return;
        }
        if (_inlineStageColumns.Contains(e.Column))
        {
            e.Cancel = !CanEditInlineStage(row, e.Column, out _);
            return;
        }
        e.Cancel = !CanEditEstimateCell(row, Field(e.Column));
    }

    private bool CanEditEstimateCell(EditableEstimateRow row, string? field)
    {
        if (!ActiveEstimateWriter() || _visibleEstimateMode != "estimate" ||
            !(row.IsGroup ? EstimateGrid.Items.Contains(row) : _rows.Contains(row)) ||
            _cellSaveQueue.Blocked || _saveError is not null)
            return false;
        if (!EstimateEditorPolicy.CellAllowed(field, row.IsVirtual, row.IsSystem, row.IsSub,
                row.IsGroup, row.IsAreaSummary, _estimate?.Locked == true, _estimate?.SmrMode == "pos",
                _estimate?.BasisAllowed == true, _serverConflict, Volatile.Read(ref _pendingWrites)))
            return false;
        if (field is "basis" or "area_manual" &&
            !new SqlConnectionStringBuilder(_sqlConnectionString).InitialCatalog
                .StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("Новые поля м²/Обоснование пока редактируются только в GmcSmetaPilot_*.", true);
            return false;
        }
        return true;
    }

    private void EstimateGrid_PreparingCellForEdit(object sender,
        DataGridPreparingCellForEditEventArgs e)
    {
        // Even a cancelled edit can leave transient TwoWay binding values.
        // Require a full reconciliation before taking the tab cache shortcut.
        // Owned virtual drafts already require a full structural readback.
        // Invalidating the frozen revision here would reject their own insert.
        if (e.Row.Item is not EditableEstimateRow { IsPendingInsert: true })
            _publishedEstimateRevision = "";
        // Every editable cell, including the Name/Price template columns,
        // must focus the actual TextBox on the first edit activation.
        GridEditInteraction.FocusTextEditor(EstimateGrid, e);
        BeginEstimateFormulaEdit(e);
    }

    private void EstimateGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit)
        {
            EndEstimateFormulaEdit();
            return;
        }
        if (e.Row.Item is not EditableEstimateRow row || row.IsSystem) return;
        if (!ResolveEstimateFormulaEdit(e)) { e.Cancel = true; return; }
        if (_inlineStageColumns.Contains(e.Column))
        {
            if (FindTextBox(e.EditingElement) is not { } stageEditor ||
                !SaveInlineStageCell(row, e.Column, stageEditor.Text)) e.Cancel = true;
            return;
        }
        var field = Field(e.Column);
        var editor = FindTextBox(e.EditingElement);
        if (field is null || editor is null) return;
        if (row.IsTypeHeader) return;

        // CellEditEnding fires BEFORE WPF writes its binding. Capture the editor's exact text,
        // including an unfinished formula, rather than reading the previous model value.
        var input = editor.Text;
        if (row.IsPendingInsert)
        {
            if (!CommitPendingInsertCell(row, field, input)) e.Cancel = true;
            return;
        }
        // A refresh, signature or conflict may arrive between begin and commit.
        if (!CanEditEstimateCell(row, field))
        {
            e.Cancel = true;
            return;
        }
        if (field == "area_manual" &&
            !AreaCellPresentation.TryParseManual(input, out _))
        {
            e.Cancel = true;
            SetStatus("Недопустимая площадь. Введи положительное число, формулу или очисти поле.", true);
            return;
        }
        // Opening and closing a mixed-price group is not a request to
        // overwrite all member prices with the display word «разные».
        if (EstimateEditorPolicy.IsMixedPricePlaceholder(row.IsGroup, field, input)) return;
        if (row.IsGroup) QueueGroupSave(row, field, input);
        else QueueSave(row.Id, field, input);
    }

    private static string? Field(DataGridColumn column) => column.Header?.ToString() switch
    {
        "Наименование" => "name",
        "Ед." => "unit",
        "Кол-во" => "qty",
        "Цена" => "price",
        "Закупка" => "purchase_price",
        "Работа за ед." => "work_price",
        "Примечание" => "note",
        "м² за ед." => "area_manual",
        "Обоснование" or "Код работ" => "basis",
        _ => null
    };

    /// <summary>Одна цена работы для всех выделенных верхних строк (set_work_selected эталона).</summary>
    private async void SetWork_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate?.Locked == true) return;
        if (_serverConflict)
        {
            SetStatus("Сначала обнови смету: данные на сервере изменились.", true);
            return;
        }
        if (_estimate is null || _estimate.SmrMode != "pos")
        {
            SetStatus("Сначала включите СМР «по поз.» в итогах внизу", true);
            return;
        }
        var snapshot = _estimate;
        var revision = _serverRevision;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        bool Current() => CanChangeHeader(snapshot, revision, false) && !_doc.IsStage &&
            EstimateGrid.SelectedItems.OfType<EditableEstimateRow>()
                .SequenceEqual(selection, ReferenceEqualityComparer.Instance) &&
            selection.All(r => _rows.Contains(r) && !r.IsVirtual);
        if (!Current()) return;
        var ids = selection.Where(r => !r.IsSystem && r.Id > 0 && r.Source.ParentPositionId is null)
            .Select(r => (long)r.Id).Distinct().ToList();
        if (ids.Count == 0)
        {
            SetStatus("Выделите строки, которым поставить цену работы", true);
            return;
        }
        var dialog = new PromptDialog("Цена работы",
            $"Работа за 1 ед. — для {ids.Count} строк:", "") { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || dialog.Value.Trim().Length == 0) return;
        if (NumberText.Parse(dialog.Value.Trim()) is not { } value)
        {
            SetStatus("Недопустимое число: " + dialog.Value, true);
            return;
        }

        if (!Current()) return;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var count = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Сохранение… ({count})", false);
        await _writeLock.WaitAsync();
        try
        {
            if (!CommandWriteCurrent(snapshot, revision) || !CommandSelectionCurrent(selection))
                throw new DBConcurrencyException("Смета или выделение изменились.");
            var saved = await Task.Run(() => SqlServerDatabase.SetWorkPrice(
                _sqlConnectionString, _contractId, ids, value, revision));
            _serverRevision = saved.Revision;
            _saveAwaitingReadback = true;
            SetStatus($"Цена работы поставлена: {saved.Updated} поз.", false);
        }
        catch (DBConcurrencyException ex)
        {
            _serverConflict = true;
            _saveError = ex.Message;
        }
        catch (Exception ex)
        {
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = ex.Message;
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? "Сохранено ✓" : "Ошибка записи: " + _saveError,
                    _saveError is not null);
                _reloadTimer.Start();          // СМР/итоги пересчитываются на сервере
            }
        }
    }



    /// <summary>Скидка на всю смету (apply_discount): процент, СМР вместе, целые рубли.</summary>
    private async void Discount_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate is not {Locked:false} estimate) return;
        if (_doc.IsStage || !CanChangeHeader(estimate, _serverRevision, false))
        { SetStatus("Сначала завершите сохранение и обновите смету.",true); return; }
        var totals=estimate.Totals;
        var baselineRevision=_serverRevision;
        var targetConnection=_sqlConnectionString;
        var targetContract=_contractId;
        bool SameTarget() => _sqlConnectionString==targetConnection && _contractId==targetContract;
        var dialog=new EstimateDiscountDialog(new(
            totals.Total+totals.DiscountAmount,totals.Total,totals.Materials,totals.Smr,
            estimate.SmrMode=="percent",totals.DiscountPercent,
            SqlSchemaCompatibility.Schema31WritesAllowed(_sqlConnectionString)&&estimate.SupportsFinalDiscount&&!_doc.IsStage))
            {Owner=Window.GetWindow(this)};
        if(dialog.ShowDialog()!=true||dialog.Result is not {Changed:true} result)return;
        if(!SameTarget() || !CanChangeHeader(estimate, baselineRevision, false))
        { SetStatus("Смета изменилась. Откройте окно скидки заново.",true);return; }
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Сохранение… ({pending})", false);
        await _writeLock.WaitAsync();
        try
        {
            if (!SameTarget() || _serverConflict || _detached || baselineRevision != _serverRevision ||
                !ReferenceEquals(estimate, _estimate))
                throw new DBConcurrencyException("Смета изменилась после подтверждения скидки.");
            var saved=await Task.Run(()=>result.OnTotal
                ? SqlServerActs.SaveContractDiscount(targetConnection,targetContract,result.Percent,baselineRevision)
                : SqlServerEditorOps.ApplyDiscount(targetConnection,targetContract,result.Percent,result.Smr,
                    result.WholeRubles,baselineRevision));
            if (!SameTarget()) return;
            if (!saved.Saved) { _saveError = saved.Error ?? "Скидка не применена"; _serverConflict = true; }
            else
            {
                _serverRevision = saved.Revision;
                _saveAwaitingReadback = true;
                SetStatus($"Скидка применена", false);
            }
        }
        catch (Exception ex) { _serverConflict = true; _saveAwaitingReadback = true; _saveError = ex.Message; }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? "Готово ✓" : "Ошибка: " + _saveError, _saveError is not null);
                _reloadTimer.Start();
            }
        }
    }

    /// <summary>Сортировка строк выбранной системы с сохранением комплектующих.</summary>
    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate?.Locked != false) return;
        if (_serverConflict)
        {
            SetStatus("Сначала обнови смету: данные изменились.", true);
            return;
        }
        if (EstimateGrid.SelectedItem is not EditableEstimateRow row || row.IsVirtual)
        {
            SetStatus("Выберите реальный раздел или его позицию.", true);
            return;
        }
        var systemId = row.Source.SystemId;
        var snapshot = _estimate!;
        var displayedRevision = _serverRevision;
        bool Current() => !_doc.IsStage && CanChangeHeader(snapshot, displayedRevision, false) &&
            ReferenceEquals(row, EstimateGrid.SelectedItem) && _rows.Contains(row);
        if (!Current()) return;
        var menu = new ContextMenu();
        MenuItem Add(string header, string how)
        {
            var item = new MenuItem { Header = header };
            item.Click += async (_, _) =>
            {
                if (!Current()) return;
                await RunEstimateMutationAsync("Сортировка…", revision => revision != displayedRevision
                    ? SqlServerDatabase.SaveResult.Fail("Смета изменилась. Повторите сортировку.", revision)
                    : SqlServerEditorOps.SortPositions(_sqlConnectionString, _contractId, systemId, how, displayedRevision),
                    "Сортировка выполнена ✓", () =>
                        ReferenceEquals(row, EstimateGrid.SelectedItem) && _rows.Contains(row) && !_doc.IsStage);
            };
            return item;
        }
        menu.Items.Add(Add("По названию (А→Я)", "name"));
        menu.Items.Add(Add("По сумме (дорогие вперёд)", "sum"));
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>Выделенные верхние позиции → новые разделы.</summary>
    private async void ToSections_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate?.Locked != false) return;
        if (_serverConflict)
        {
            SetStatus("Сначала обнови смету: данные изменились.", true);
            return;
        }
        if (!EstimateGrid.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !EstimateGrid.CommitEdit(DataGridEditingUnit.Row, true)) return;
        var revision = _serverRevision;
        if (!CanAppendImport(revision) || HasUnsettledCacheWrites) return;
        var rows = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (rows.Length == 0 || rows.Any(r => r.IsSystem || r.IsVirtual || r.IsAreaSummary ||
            r.Id <= 0 || r.Source.ParentPositionId is not null || r.Source.OutOfKp || !_rows.Contains(r)) ||
            rows.Select(r => r.Source.SystemId).Distinct().Count() != 1)
        {
            SetStatus("Выделите верхние строки сметы.", true);
            return;
        }
        var selected = rows.Select(r => (long)r.Id).Distinct().ToArray();
        var systemId = rows[0].Source.SystemId;
        await RunEstimateMutationAsync("Преобразование в разделы…",
            currentRevision => currentRevision != revision
                ? SqlServerDatabase.SaveResult.Fail("Смета изменилась. Повторите преобразование.", currentRevision)
                : SqlServerEditorOps.PositionsToSections(
                    _sqlConnectionString, _contractId, systemId, selected, revision),
            $"Разделов создано: {selected.Length} ✓", () => CommandSelectionCurrent(rows));
    }

    // Resolve by the owning system ID, never by row order or the displayed name.
    private EditableEstimateRow? CopySourceSystem(EditableEstimateRow? selected)
    {
        if (selected is null || selected.IsVirtual || !_rows.Contains(selected)) return null;
        var id = SystemCopySource.Resolve(selected.Source, _rows
            .Where(r => r.IsSystem && !r.IsVirtual).Select(r => r.Source));
        return id is int systemId
            ? _rows.FirstOrDefault(r => r.IsSystem && !r.IsVirtual && r.Source.SystemId == systemId)
            : null;
    }

    private bool CanStartPriceLike() => ActiveEstimateWriter() && PriceLikeBatchPlan.CanStart(
        _estimate?.Locked, _serverConflict, HasUnsettledCacheWrites, _detached, _serverRevision);

    private async Task SavePriceLikeAsync(long sourceId, string field,
        PriceLikeBatchPlan.Plan expectedPlan, Func<bool> selectionCurrent)
    {
        // Preserve the exact revision and source the user saw, not a later queue revision.
        if (!CanStartPriceLike() || sourceId <= 0 || field is not ("price" or "purchase_price") ||
            !selectionCurrent() || HasActiveEstimateEdit() || !PriceLikeBatchPlan.PositivePrice(expectedPlan.Price)) return;
        var revision = _serverRevision;
        var snapshot = _estimate;
        if (snapshot is null || !snapshot.PositionsInOrder.Any(row => row.Id == sourceId && !row.IsSystem)) return;
        var connection = _sqlConnectionString;
        var contractId = _contractId;
        // One operation on the same queue as ordinary cell writes: no stale
        // revision and no interleaving of a bulk edit with single-cell edits.
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Перенос цены… ({pending} операций)", false);
        await _writeLock.WaitAsync();
        try
        {
            if (!CommandWriteCurrent(snapshot, revision) || _saveAwaitingReadback ||
                connection != _sqlConnectionString || contractId != _contractId ||
                !selectionCurrent() || HasActiveEstimateEdit())
            {
                _saveError ??= "Смета или выбор изменились во время ожидания. Повторите перенос цены после обновления.";
                return;
            }
            var result = await Task.Run(() => SqlServerPriceLike.SetPriceLike(
                connection, contractId, sourceId, field, revision, expectedPlan));
            if (!result.Saved)
            {
                _saveError = result.Error ?? "Не удалось перенести цену.";
                if (result.Revision != revision) _serverConflict = true;
                return;
            }
            _serverRevision = result.Revision;
            _saveAwaitingReadback = true;
            SetStatus($"Перенесена цена у {result.Changed} одинаковых позиций ✓", false);
        }
        catch (Exception ex)
        {
            // Connection may have failed after commit acknowledgement was lost;
            // require authoritative reload before attempting another batch.
            _serverConflict = true;
            _saveError = ex.Message;
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? "Цены сохранены ✓" :
                    "Ошибка переноса: " + _saveError, _saveError is not null);
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }

    private static TextBox? FindTextBox(DependencyObject? root)
    {
        if (root is TextBox box) return box;
        if (root is null) return null;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var result = FindTextBox(VisualTreeHelper.GetChild(root, i));
            if (result is not null) return result;
        }
        return null;
    }

}

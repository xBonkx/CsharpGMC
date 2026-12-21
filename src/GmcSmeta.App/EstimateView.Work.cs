using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>
/// Част редактора «Работа» (СМР «по поз.»): колонка «Работа за ед.» уже в гриде,
/// здесь — вставка столбца чисел из Excel в текущую колонку от текущей строки
/// вниз (kp_clipboard._paste_numbers).
/// </summary>
public partial class EstimateView
{
    /// <summary>Весь буфер — один столбец неотрицательных чисел (paste.parse numbers_only).</summary>
    internal static bool TryParseNumberColumn(string? text, out List<decimal> values) =>
        GmcSmeta.Core.Domain.EstimateClipboardPolicy.TryParseNumberColumn(text, out values);

    internal static bool NumericColumnHasGaps(string? text) =>
        GmcSmeta.Core.Domain.EstimateClipboardPolicy.NumericColumnHasGaps(text);

    /// <summary>Pure selection plan, independent of SQL and UI events.</summary>
    internal static IReadOnlyList<EditableEstimateRow> PlanNumericPasteTargets(
        IReadOnlyList<EditableEstimateRow> visible, int startIndex, string field, int requested)
    {
        var targets = new List<EditableEstimateRow>();
        if (startIndex < 0 || startIndex >= visible.Count || requested <= 0 ||
            field is not ("qty" or "price" or "purchase_price" or "work_price"))
            return targets;
        for (var i = startIndex; i < visible.Count && targets.Count < requested; i++)
        {
            var row = visible[i];
            if (row.IsSystem || row.IsVirtual) continue;
            if (field != "qty" && row.Source.ParentPositionId is not null) continue;
            targets.Add(row);
        }
        return targets;
    }

    /// <summary>
    /// Excel numeric-column paste: ONE SQL transaction for all affected rows.
    /// Never claim a commit until the server replies; never retry an ambiguous COMMIT.
    /// </summary>
    private async void PasteNumbers(IReadOnlyList<decimal> values)
    {
        if (_estimate?.Locked != false)
        {
            SetStatus("Документ закрыт или подписан — вставка недоступна.", true);
            return;
        }
        var revision = _publishedEstimateRevision;
        var scopedNonce = _scopedReadNonce;
        var scoped = scopedNonce is not null;
        var financialBasis = _scopedEstimateFinancial;
        var metadata = _doc;
        var visit = _scopedEstimateVisit;
        var stageVisit = _inlineStagesVersion;
        var window = Window.GetWindow(this);
        var scopedCursor = _scopedCursor;
        var scopedOriginals = _scopedCells;
        var contractId = _contractId;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var mode = _visibleEstimateMode;
        var inlineStages = _inlineStagesOn;
        // A modal confirmation pumps the dispatcher. Do not send the old
        // range through a different document/owner or through a new editor.
        bool OwnerCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            contractId == _contractId && connection == _sqlConnectionString &&
            session == _scopedSession && mode == _visibleEstimateMode &&
            inlineStages == _inlineStagesOn && !HasActiveEstimateEdit();
        if (_estimate is not { } snapshot || !(scoped ? ScopedEstimateReady(snapshot) : CanAppendImport(revision)))
        {
            SetStatus("Дождитесь завершения сохранения или обновите смету после ошибки SQL.", true);
            return;
        }
        var field = Field(EstimateGrid.CurrentColumn);
        if (field is not ("qty" or "price" or "purchase_price" or "work_price"))
        {
            SetStatus("Для числовой вставки выберите столбец количества, цены, закупки или работы.", true);
            return;
        }
        if (field == "work_price" && _estimate.SmrMode != "pos")
        {
            SetStatus("Цена работы доступна только при СМР «по позициям».", true);
            return;
        }
        if (EstimateGrid.CurrentItem is not EditableEstimateRow current ||
            current.IsSystem || current.IsVirtual || current.Id <= 0 || !_rows.Contains(current))
        {
            SetStatus("Выберите реальную строку сметы, с которой начинать вставку.", true);
            return;
        }

        var limit = SqlServerDatabase.MaxAtomicNumericPasteRows;
        if (values.Count > limit)
        {
            SetStatus($"За раз можно вставить не более {limit} чисел. Весь пакет отклонён.", true);
            return;
        }
        var visible = (EstimateGrid.ItemsSource as IEnumerable<EditableEstimateRow>)?.ToList() ?? _rows;
        var targets = PlanNumericPasteTargets(visible, visible.IndexOf(current), field, values.Count);
        if (targets.Count != values.Count)
        {
            SetStatus($"В буфере {values.Count} чисел, а от выбранной строки доступно только " +
                $"{targets.Count} подходящих позиций. Ничего не записано: выберите другую строку " +
                "или скопируйте меньше чисел.", true);
            return;
        }
        if (scoped && targets.Any(row => !CanPasteScopedNumber(row, field)))
        {
            SetStatus("Не все ячейки диапазона доступны в S-01. Весь пакет отклонён.", true);
            return;
        }
        var anchor = EstimateGrid.CurrentCell;
        bool TargetsCurrent()
        {
            if (!anchor.IsValid || !EstimateGrid.CurrentCell.Equals(anchor) ||
                !ReferenceEquals(EstimateGrid.CurrentItem, current) ||
                Field(EstimateGrid.CurrentColumn) != field) return false;
            var rows = (EstimateGrid.ItemsSource as IEnumerable<EditableEstimateRow>)?.ToList() ?? _rows;
            return PlanNumericPasteTargets(rows, rows.IndexOf(current), field, values.Count)
                .SequenceEqual(targets, ReferenceEqualityComparer.Instance);
        }
        var edits = targets.Select((row, index) =>
            new NumericPasteEdit(row.Id, values[index])).ToArray();
        if (SqlServerDatabase.ValidateNumericPaste(contractId, field, edits) is { } invalid)
        {
            SetStatus(invalid, true);
            return;
        }
        if (targets.Count > 1)
        {
            var column = EstimateGrid.CurrentColumn.Header?.ToString() ?? field;
            var confirm = MessageBox.Show(window,
                $"Атомарно вставить {targets.Count} чисел в столбец «{column}»?\n" +
                $"Первая строка: {targets[0].Name}\n" +
                $"Последняя строка: {targets[^1].Name}\n\n" +
                "SQL Server сохранит весь пакет одной транзакцией. " +
                "При отклонении транзакции данные останутся без изменений.",
                "ГМЦ-Смета — массовая вставка",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
        }
        if (scopedNonce != _scopedReadNonce || !OwnerCurrent() ||
            !ReferenceEquals(snapshot, _estimate) || !TargetsCurrent() ||
            !(scoped ? ReferenceEquals(scopedCursor, _scopedCursor) &&
                ReferenceEquals(scopedOriginals, _scopedCells) && ReferenceEquals(financialBasis, _scopedEstimateFinancial) &&
                ScopedEstimateReady(snapshot) &&
                targets.All(row => CanPasteScopedNumber(row, field)) : CanAppendImport(revision)))
        {
            SetStatus("Смета или диапазон вставки изменились. Повтори вставку.", true);
            return;
        }

        if (scoped)
        {
            try
            {
                var inputs = edits.ToDictionary(edit => edit.PositionId,
                    edit => edit.Value.ToString(CultureInfo.InvariantCulture));
                var financial = NeedsFinancialGraph(inputs.Keys, field);
                var clipboardPrice = !financial && field == "price" && edits.Length >= 2 && !_inlineStagesOn &&
                    mode == "estimate" && !snapshot.MoneyFromStages &&
                    metadata is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false };
                var prepared = financial
                    ? await Task.Run(() =>
                    {
                        var command = SqlFinancialGraphCommand.CreateCells(financialBasis!.Original, field, inputs,
                            Guid.NewGuid(), session, nullActPriceIsZero: false);
                        return SqlWriteExecutor.Prepare(command.Intent, command);
                    })
                    : await Task.Run(() => clipboardPrice
                        ? PrepareScopedClipboardPrices(edits, scopedOriginals!, scopedNonce!, session)
                        : PrepareScopedNumeric(field, inputs, scopedOriginals!, scopedNonce!, session));
                // The shared handoff changes status before taking its FIFO ticket.
                // Recheck the approved range there, without requiring an idle writer.
                bool RangeCurrent() => OwnerCurrent() && TargetsCurrent() && visit == _scopedEstimateVisit &&
                    stageVisit == _inlineStagesVersion && EstimateTablePanel.IsVisible && ReferenceEquals(window, Window.GetWindow(this)) &&
                    scopedNonce == _scopedReadNonce && ReferenceEquals(snapshot, _estimate) &&
                    (!clipboardPrice || ReferenceEquals(metadata, _doc)) &&
                    ReferenceEquals(scopedCursor, _scopedCursor) && ReferenceEquals(scopedOriginals, _scopedCells) &&
                    ReferenceEquals(financialBasis, _scopedEstimateFinancial);
                if (!RangeCurrent())
                    throw new SqlWriteDependencyException("Диапазон или данные изменились во время подготовки вставки.");
                var recovery = string.Join("\n", edits.Select(edit => $"{edit.PositionId}: {inputs[edit.PositionId]}"));
                await SubmitScopedCellAsync(prepared, edits.Select(edit => edit.PositionId).ToArray(),
                    "Массовая вставка", field, recovery, ownerBeforeAdmission: RangeCurrent);
            }
            catch (Exception ex) { SetStatus("Вставка не отправлена: " + ex.Message, true); }
            return;
        }

        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var count = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Массовое сохранение: {edits.Length} чисел ({count} операций)…", false);
        var tookLock = false;
        try
        {
            await _writeLock.WaitWithoutBaselineAsync();
            tookLock = true;
            if (!OwnerCurrent() || !CommandWriteCurrent(snapshot, revision) || !TargetsCurrent())
            {
                _saveError = "Данные или диапазон изменились во время ожидания. Обнови смету.";
                _serverConflict = true;
                return;
            }

            var baseline = _cellWriteBaselineRevision == revision &&
                _cellWriteBaseline?.ContractId == contractId ? _cellWriteBaseline : null;
            if (baseline is null)
                throw new DBConcurrencyException("Не подтверждён исходный снимок вставки. Обновите смету.");
            var result = await Task.Run(() => SqlServerDatabase.SaveNumericPasteAtomic(
                connection, contractId, field, edits, revision, baseline));
            if (!result.Saved)
            {
                _serverConflict = true;
                _saveAwaitingReadback = false;
                _saveError = result.Error ?? "Вся массовая вставка отклонена SQL Server.";
            }
            else
            {
                if (result.WriteReceipt is { } receipt)
                    AcceptMoveReceipt(receipt);
                _serverRevision = result.Revision;
                _saveAwaitingReadback = true;
                SetStatus($"SQL Server подтвердил транзакцию: {result.Changed} изменённых " +
                    $"из {result.Requested} строк. Выполняется сверка итогов…", false);
            }
        }
        catch (Exception ex)
        {
            // The connection might drop AFTER SQL committed: reconciliation only.
            MainWindow.Undo?.Forget(contractId);
            _serverConflict = true;
            _saveAwaitingReadback = false;
            _saveError = "Исход COMMIT неизвестен: " + ex.Message +
                ". Не повторяйте вставку до сверки с сервером.";
        }
        finally
        {
            if (tookLock) _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                if (_saveError is not null)
                    SetStatus("Массовая вставка не подтверждена: " + _saveError, true);
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }

    /// <summary>СМР: сумма ↔ по поз. (_save_smr_mode эталона; процент/системы не перенесены).</summary>
    private async void SmrMode_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate?.Locked != false) return;
        if (_serverConflict) { SetStatus("Сначала обнови смету: данные на сервере изменились.", true); return; }
        if (_estimate is not { } snapshot || snapshot.SmrMode is not ("sum" or "pos")) return;
        var mode = snapshot.SmrMode == "pos" ? "sum" : "pos";
        var expected = _serverRevision;
        if (!CanAppendImport(expected)) { SetStatus("Заверши сохранение и обнови смету.", true); return; }

        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Сохранение… ({pending})", false);
        string? successText = null;
        await _writeLock.WaitAsync();
        try
        {
            if (!CommandWriteCurrent(snapshot, expected))
                throw new DBConcurrencyException("Смета изменилась до переключения режима СМР.");
            var saved = await Task.Run(() => SqlServerSmrMode.SetSmrMode(
                _sqlConnectionString, _contractId, mode, expected));
            if (!saved.Saved)
            {
                _saveError = saved.Error ?? "Режим СМР не изменён";
                _serverConflict = true;
            }
            else
            {
                _serverRevision = saved.Revision;
                _saveAwaitingReadback = true;
                successText = mode == "pos"
                    ? "СМР «по позициям»: цены работ перенесены из сводной"
                    : "СМР «сумма»: работы сохранены как введённая сумма";
            }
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
                SetStatus(_saveError is null ? successText ?? "Сохранено ✓" : "Ошибка записи: " + _saveError,
                    _saveError is not null);
                _reloadTimer.Start();
            }
        }
    }
    /// <summary>Цены работ из справочника — только там, где не заполнены (fill_work_from_catalog).</summary>
    private async void FillWork_Click(object sender, RoutedEventArgs e)
    {
        if (_estimate is not { Locked: false } snapshot) return;
        if (_scopedReadNonce is not null)
        {
            await FillScopedWorkAsync(snapshot);
            return;
        }
        if (!CanAppendImport(_serverRevision)) { SetStatus("Заверши сохранение и обнови смету.", true); return; }
        var revision = _serverRevision;
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        var pending = Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        SetStatus($"Заполнение… ({pending})", false);
        string? successText = null;
        await _writeLock.WaitWithoutBaselineAsync();
        try
        {
            if (!CommandWriteCurrent(snapshot, revision))
                throw new InvalidOperationException("Смета изменилась до заполнения цен.");
            var result = await Task.Run(() => SqlServerCatalog.FillWorkFromCatalogWithReceipt(
                _sqlConnectionString, _contractId, onlyEmpty: true, revision));
            if (result.WriteReceipt is { } receipt)
                AcceptMoveReceipt(receipt);
            _serverRevision = result.Revision;
            _saveAwaitingReadback = true;
            successText = $"Цены работ: изменено {result.Changed}, обработано {result.Processed}. Выполняется сверка…";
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
            MainWindow.Undo?.Forget(_contractId);
            _saveError = "Заполнение цен не подтверждено: " + ex.Message;
        }
        finally
        {
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                SetStatus(_saveError is null ? successText ?? "Готово ✓" : "Ошибка записи: " + _saveError,
                    _saveError is not null);
                _reloadTimer.Start();
            }
        }
    }

}

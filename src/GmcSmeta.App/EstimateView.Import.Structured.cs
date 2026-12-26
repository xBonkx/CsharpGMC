using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Non-destructive, full-structure Excel append from the already-open KP.</summary>
public partial class EstimateView
{
    private CancellationTokenSource? _excelAppendProbeCancellation;

    // This is a read-only request to prove capability, not write admission.
    // Unknown Excel eligibility must not delay an unrelated document opening.
    private bool CanRequestScopedExcelAppend(EstimateDocument snapshot, bool forMenuNavigation = false) =>
        _excelAppendProbeCancellation is null && _scopedReadNonce is not null &&
        _scopedCursor is { IsPartial:false } cursor &&
        _scopedFeedKinds?.Contains(SqlExcelAppendCommand.FixtureKind)==true &&
        _scopedStructureIdentity is {Kind:"kp",StageOf:null,AgreementId:null,BaseContractId:null,Locked:false} identity &&
        identity.ProtocolEpoch==cursor.ProtocolEpoch && ScopedStructureContextReady(snapshot, forMenuNavigation: forMenuNavigation) && ScopedOrderViewReady;

    private bool CanStartScopedExcelAppend(EstimateDocument snapshot) =>
        CanRequestScopedExcelAppend(snapshot) && _scopedExcelAppendOriginal is {} original &&
        original.Identity==_scopedStructureIdentity;

    private async Task<SqlExcelAppendCommand.Original?> ReadExcelAppendCapabilityAsync(EstimateDocument snapshot,Func<bool> current)
    {
        if(!CanRequestScopedExcelAppend(snapshot) || !current() || _scopedReadNonce is not {} nonce ||
            _scopedCursor is not {} floor || _scopedStructureIdentity is not {} owner)return null;
        var connection=_sqlConnectionString; var contract=_contractId;
        using var request=new CancellationTokenSource();
        _excelAppendProbeCancellation=request;
        try
        {
            SetStatus("Проверяется возможность импорта Excel в текущее КП…",false);
            var original=await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:floor);
                if(checkpoint.HistoryLost || !checkpoint.Cursor.IsCompletedContinuationOf(floor) ||
                    checkpoint.Cursor.Version!=floor.Version || !checkpoint.EnabledKinds.Contains(SqlExcelAppendCommand.FixtureKind))
                    throw new SqlWriteDependencyException("Смета изменилась. Обновите КП и повторите импорт.");
                return SqlExcelAppendCommand.ReadOriginal(conn,tx,contract,ct);
            },request.Token);
            if(!request.IsCancellationRequested && current() && ReferenceEquals(floor,_scopedCursor) &&
                owner==_scopedStructureIdentity && original.Identity==owner)return original;
            return null;
        }
        catch(OperationCanceledException) {return null;}
        catch(Exception ex)
        {
            if(current())SetStatus(ex.Message,true);
            return null;
        }
        finally
        {
            if(ReferenceEquals(request,_excelAppendProbeCancellation))_excelAppendProbeCancellation=null;
        }
    }

    private string ScopedExcelAppendUnavailableReason(EstimateDocument snapshot)
    {
        if (snapshot.Locked) return "КП заблокировано: добавлять строки Excel нельзя.";
        if (_inlineStagesOn) return "Выключите режим этапов, чтобы добавить разделы Excel в КП.";
        if (_scopedCursor is not { IsPartial: false } ||
            _scopedFeedKinds?.Contains(SqlExcelAppendCommand.FixtureKind) != true)
            return "Для этого сеанса добавление Excel не допущено. Обновите КП; если не поможет, проверьте настройки S-01.";
        if (!ScopedOrderViewReady)
            return "Очистите поиск и фильтры, отключите группировку и верните порядок документа. Затем откройте «Действия» снова.";
        if (_scopedStructureIdentity is not { Kind: "kp", StageOf: null, AgreementId: null, BaseContractId: null, Locked: false })
            return "Для добавления Excel нужен подтверждённый самостоятельный черновик КП.";
        return "Завершите редактирование и дождитесь сверки КП, затем повторите импорт.";
    }

    private sealed record ScopedExcelAppendInput(FileStream Workbook, SqlWritePreparedCommand Command) : IDisposable
    {
        public void Dispose() => Workbook.Dispose();
    }

    private static ScopedExcelAppendInput PrepareScopedExcelAppend(string nonce,
        SqlExcelAppendCommand.Original original, string sourcePath, string parsedFingerprint,
        IReadOnlyList<ExcelImportBlock> blocks, Guid owner)
    {
        // Use the very file whose selected blocks were previewed. Preserve the
        // read-only handle through the synchronous FIFO handoff, not through COMMIT.
        var workbook = File.Open(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (SqlServerExcelExistingUpdate.FileFingerprint(workbook, CancellationToken.None) != parsedFingerprint)
                throw new SqlWriteDependencyException("Файл Excel изменился после предпросмотра.");
            var command = SqlExcelAppendCommand.CreateOwnedSchema32(nonce, original, sourcePath,
                blocks, Guid.NewGuid(), owner);
            return new(workbook, SqlWriteExecutor.Prepare(command.Intent, command));
        }
        catch
        {
            workbook.Dispose();
            throw;
        }
    }

    private async Task ImportStructuredExcelFile(string sourcePath, string revision, CellWriteBaseline? baseline,
        Func<bool> routeIdentityCurrent)
    {
        if (!routeIdentityCurrent() || _estimate is not { } snapshot)
        { SetStatus("Обнови КП перед импортом.", true); return; }
        var nonce = _scopedReadNonce;
        var cursor = _scopedCursor;
        var original = _scopedExcelAppendOriginal;
        var owner = _scopedSession;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        bool Current() => routeIdentityCurrent() && ReferenceEquals(snapshot, _estimate) && revision == _serverRevision &&
            (nonce is null ? _scopedReadNonce is null && CanAppendImport(revision) :
                _scopedReadNonce == nonce && ReferenceEquals(cursor, _scopedCursor) &&
                ReferenceEquals(original, _scopedExcelAppendOriginal) && _scopedSession == owner &&
                CanStartScopedExcelAppend(snapshot));
        if (!Current()) { SetStatus("Обнови КП перед импортом.", true); return; }
        if (nonce is null && (baseline is null || baseline.ContractId != contract))
        { SetStatus("Дождись сверки сметы с SQL Server.", true); return; }
        ExcelImportResult parsed;
        string parsedFingerprint;
        try
        {
            SetStatus("Чтение структуры книги Excel…", false);
            (parsedFingerprint, parsed) = await Task.Run(
                () => ExcelWorkbookReader.ReadWithFingerprint(sourcePath, CancellationToken.None));
        }
        catch (Exception ex)
        {
            SetStatus("Не удалось прочитать Excel: " + ex.Message, true);
            return;
        }
        if (!Current()) { SetStatus("КП изменилось во время чтения файла.", true); return; }
        if (parsed.Blocks.Count == 0)
        {
            MessageBox.Show(Window.GetWindow(this),
                "Не найдены таблицы для структурного импорта.\n" + string.Join("\n", parsed.Notes),
                "Импорт Excel", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dialog = new ExcelAppendPreviewDialog(Window.GetWindow(this)!, parsed, scoped: nonce is not null);
        if (dialog.ShowDialog() != true) return;
        var blocks = dialog.SelectedBlocks;
        if (blocks.Count == 0) return;
        if (!Current())
        {
            SetStatus("Данные или состояние окна изменились. Повтори импорт после обновления КП.", true);
            return;
        }
        if (_estimate?.Locked != false)
        {
            SetStatus("Подписанное КП нельзя изменять.", true);
            return;
        }
        if (blocks.Any(b => b.HasWork) && _estimate.SmrMode != "pos" &&
            MessageBox.Show(Window.GetWindow(this),
                "В выбранном Excel есть цены работ, но текущее КП использует другой режим расчёта СМР.\n" +
                "Цены работ будут записаны в строки, однако пока не войдут в итоги КП.\n" +
                "Режим СМР автоматически не меняется. Продолжить?",
                "СМР при импорте", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;

        if (!Current())
        {
            SetStatus("КП изменилось после подтверждения. Повтори импорт.", true);
            return;
        }
        if (nonce is not null)
        {
            try
            {
                SetStatus("Проверка выбранного файла Excel…", false);
                Task submit;
                using (var input = await Task.Run(() =>
                    PrepareScopedExcelAppend(nonce, original!, sourcePath, parsedFingerprint, blocks, owner)))
                {
                    if (!Current())
                        throw new SqlWriteDependencyException("Исходная смета изменилась до записи Excel.");
                    // The shared writer increments pending before the final
                    // callback; requiring the idle UI gate there rejects itself.
                    bool HandoffCurrent() => routeIdentityCurrent() && ReferenceEquals(snapshot, _estimate) &&
                        ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(original, _scopedExcelAppendOriginal) &&
                        owner == _scopedSession && nonce == _scopedReadNonce &&
                        revision == _serverRevision && revision == _publishedEstimateRevision &&
                        original!.Identity == _scopedStructureIdentity && !snapshot.Locked &&
                        _scopedFeedKinds?.Contains(SqlExcelAppendCommand.FixtureKind) == true &&
                        _visibleEstimateMode == "estimate" && !_inlineStagesOn && !HasActiveEstimateEdit() &&
                        EstimateWriteStateCurrent() && ScopedOrderViewReady && ScopedIdentityHandoffReady();
                    // SubmitScopedEstimateAsync takes its FIFO ticket before
                    // the first asynchronous wait. SQL receives detached data.
                    submit = SubmitScopedEstimateAsync(input.Command,
                        "Добавление Excel", "excel_append_operation", Path.GetFileName(sourcePath),
                        ownerBeforeAdmission: HandoffCurrent);
                }
                await submit;
            }
            catch (Exception ex) { SetStatus(ex.Message, true); }
            return;
        }
        _reloadTimer.Stop();
        AttachSaveCloseGuard();
        Interlocked.Increment(ref _pendingWrites);
        InvalidateSparseReadback(); // структурная правка: только полный reload
        await _writeLock.WaitAsync();
        using var cancelWrite = new CancellationTokenSource();
        var progress = new Window
        {
            Owner = Window.GetWindow(this), Title = "Импорт Excel", Width = 430, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false
        };
        DynamicFormLayout.Apply(progress);
        var content = new StackPanel();
        content.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormDialogMargin");
        content.Children.Add(new TextBlock { Text = "Запись новых разделов и позиций в SQL Server…",
            TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutDialogIntroGap") });
        content.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 8 });
        var cancelButton = new Button { Content = "Отмена", Width = 95,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = LayoutSpacing.Get("LayoutFormFooterGap") };
        cancelButton.SetResourceReference(FrameworkElement.StyleProperty, "PythonToolbarButton");
        cancelButton.Click += (_, _) => { cancelWrite.Cancel(); cancelButton.IsEnabled = false; };
        content.Children.Add(cancelButton);
        progress.Content = content;
        progress.Closing += (_, _) => cancelWrite.Cancel();
        progress.Show();
        var dispatched = false;
        var receiptReceived = false;
        try
        {
            var currentFingerprint = await Task.Run(
                () => SqlServerExcelExistingUpdate.FileFingerprint(sourcePath, cancelWrite.Token), cancelWrite.Token);
            if (currentFingerprint != parsedFingerprint)
            {
                SetStatus("Файл Excel изменился после предпросмотра. Импорт отменён.", true);
                return;
            }
            if (!routeIdentityCurrent() || !CommandWriteCurrent(snapshot, revision))
                throw new InvalidOperationException("КП изменилось до записи импорта.");
            SetStatus($"Импорт {blocks.Sum(b => b.PositionCount)} строк Excel в новые разделы…", false);
            dispatched = true;
            var saved = await Task.Run(() => SqlServerExcelAppend.Append(
                connection, contract, sourcePath, blocks, revision, cancelWrite.Token, baseline));
            receiptReceived = true;
            if (!saved.Saved)
            {
                _saveError = saved.Error ?? "Импорт не выполнен";
                _serverConflict = true;
            }
            else
            {
                AcceptMoveReceipt(saved);
                _saveAwaitingReadback = true;
                SetStatus($"Записано {blocks.Sum(b => b.PositionCount)} строк " +
                    $"в {blocks.Sum(b => b.Sections.Count)} разделов. Выполняется сверка…", false);
            }
        }
        catch (OperationCanceledException)
        {
            _saveError = dispatched ? "Импорт отменён пользователем. Транзакция SQL откатилась."
                : "Импорт отменён до отправки в SQL Server.";
            SetStatus(_saveError, false);
        }
        catch (Exception ex)
        {
            if (dispatched && !receiptReceived) ForgetAmbiguousDraftHistory();
            _serverConflict = true;
            _saveAwaitingReadback = true;
            _saveError = "Импорт не подтверждён: " + ex.Message;
            SetStatus(_saveError, true);
        }
        finally
        {
            progress.Close();
            _writeLock.Release();
            if (Interlocked.Decrement(ref _pendingWrites) == 0)
            {
                _reloadTimer.Stop();
                _reloadTimer.Start();
            }
        }
    }
}

/// <summary>
/// Small WPF selection dialog for append-only import into an existing estimate.
/// Original financial metadata is deliberately NOT applied to the target document.
/// </summary>
internal sealed class ExcelAppendPreviewDialog : Window
{
    private readonly List<(CheckBox Check, ExcelImportBlock Block)> _items = new();

    public IReadOnlyList<ExcelImportBlock> SelectedBlocks =>
        _items.Where(x => x.Check.IsChecked == true).Select(x => x.Block).ToList();

    public ExcelAppendPreviewDialog(Window owner, ExcelImportResult result, bool scoped = false)
    {
        Owner = owner;
        Title = "Добавить разделы из Excel — " + Path.GetFileName(result.FileName);
        Width = 960; Height = 640; MinWidth = 420; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.White;

        DynamicFormLayout.Apply(this);
        var layout = new DockPanel();
        layout.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormDialogMargin");
        var intro = new TextBlock
        {
            Text = "Отметь блоки Excel. Они будут добавлены в текущий КП отдельными разделами, " +
                "с сохранением порядка, закупочных цен, СМР по позициям и комплектующих. " +
                "Существующие позиции, суммы договора, НДС и транспорт не перезаписываются.",
            TextWrapping = TextWrapping.Wrap
        };
        intro.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogIntroGap");
        DockPanel.SetDock(intro, Dock.Top); layout.Children.Add(intro);

        var bar = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        bar.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFooterGap");
        var cancel = new Button { Content = "Отмена", MinWidth = 105, MinHeight = 32, IsCancel = true };
        cancel.Click += (_, _) => DialogResult = false;
        bar.Children.Add(cancel);
        var accept = new Button { Content = "Добавить разделы", MinWidth = 155, MinHeight = 32,
            Margin = LayoutSpacing.Get("LayoutPreviewControlGap") };
        accept.Click += (_, _) =>
        {
            var selected = SelectedBlocks;
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "Отметь хотя бы один блок Excel.", "Импорт",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var bad = selected.Count(b => !b.Ok);
            var warning = "Будут добавлены новые разделы и позиции, без замены существующих.\n" +
                "Суммы СМР, транспорта и параметры НДС текущего КП останутся прежними.\n" +
                "Отдельные позиции работ сохранят свои цены.\n";
            if (scoped) warning += "\nВ S-01 добавление разделов Excel не отменяется клавишами Ctrl+Z.\n";
            if (bad > 0) warning += $"\nВ {bad} блоках суммы не сходятся либо нет итогов.\n";
            if (MessageBox.Show(this, warning + "\nПродолжить?", "Подтверждение импорта",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            DialogResult = true;
        };
        DynamicFormLayout.StyleActions(accept, cancel);
        bar.Children.Add(accept);
        DockPanel.SetDock(bar, Dock.Bottom);
        layout.Children.Add(bar);

        var list = new StackPanel();
        foreach (var b in result.Blocks)
        {
            var wrap = new Border { BorderThickness = new Thickness(0, 0, 0, 1),
                BorderBrush = Brushes.LightGray, Padding = LayoutSpacing.Get("LayoutStructuredBlockPadding") };
            var body = new StackPanel();
            var label = b.Title.Length > 0 ? b.Title : b.Sheet;
            var check = new CheckBox
            {
                IsChecked = b.Ok && (b.VolumesOnly || b.MaterialSum > 0), TabIndex = _items.Count,
                Content = $"{label} · лист {b.Sheet}, строки {b.FirstRow}–{b.LastRow} " +
                    $"· {b.PositionCount} поз. · {b.Sections.Count} разделов",
                FontWeight = FontWeights.SemiBold, Margin = LayoutSpacing.Get("LayoutStructuredBlockTitleGap")
            };
            DynamicFormLayout.WrapCaption(check);
            _items.Add((check, b));
            body.Children.Add(check);
            body.Children.Add(new TextBlock
            {
                Text = $"Материалы {b.MaterialSum:N2} ₽ · СМР {b.Smr ?? 0m:N2} ₽ · " +
                    $"Итого {b.DeclaredTotal ?? b.CalculatedTotal:N2} ₽ · " +
                    (b.Ok ? "✓ суммы сходятся" : "⚠ требуется сверка"),
                Foreground = b.Ok ? Brushes.DarkGreen : Brushes.DarkRed,
                TextWrapping = TextWrapping.Wrap,
                Margin = LayoutSpacing.Get("LayoutStructuredBlockDetailGap")
            });
            foreach (var s in b.Sections.Take(12))
                body.Children.Add(DynamicFormLayout.Secondary(
                    $"{s.Name}: {s.Positions.Sum(p => 1 + p.Children.Count)} поз.", "LayoutDialogDetailInset"));
            if (b.Sections.Count > 12)
                body.Children.Add(DynamicFormLayout.Secondary(
                    $"… ещё {b.Sections.Count - 12} разделов.", "LayoutDialogDetailInset"));
            foreach (var warning in b.Warnings.Take(6))
                body.Children.Add(new TextBlock { Text = "⚠ " + warning,
                    TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutStructuredBlockWarningGap"),
                    Foreground = new SolidColorBrush(Color.FromRgb(0x92, 0x40, 0x0E)) });
            foreach (var checkResult in b.Checks.Where(c => !c.Passed).Take(4))
                body.Children.Add(new TextBlock { Text = "✗ " + checkResult.Description,
                    TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutStructuredBlockWarningGap"),
                    Foreground = Brushes.DarkRed });
            wrap.Child = body;
            list.Children.Add(wrap);
        }
        var scroller = new ScrollViewer { Content = list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        layout.Children.Add(scroller);
        Content = layout;
        accept.TabIndex = _items.Count;
        cancel.TabIndex = _items.Count + 1;
        Loaded += (_, _) =>
        {
            if (_items.Count > 0) _items[0].Check.Focus();
            else cancel.Focus();
        };
    }
}

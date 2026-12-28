using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using ClosedXML.Excel;
using GmcSmeta.Core.Db;
using Microsoft.Win32;

namespace GmcSmeta.App;

public partial class ProcurementPane
{
    /// <summary>Python import_sheet: bounded spreadsheet intake, preview and explicit confirmation.</summary>
    private async void ProcurementImportSheet_Click(object sender, RoutedEventArgs e)
    {
        if (_scopedBuyNonce is { } nonce)
        {
            await PreviewOwnedProcurementSheetAsync(nonce);
            return;
        }
        using var operation = TryBeginOperation();
        if (operation is null) return;

        try
        {
            var input = await ChooseProcurementSheetAsync(operation.IsCurrent, scoped: false);
            if (input is null) return;
            var (chosenSheet, rows) = input.Value;
            var preview = await Task.Run(() => SqlServerProcurement.PreviewSheet(
                _connectionString, _contractId, rows));
            if (!await CheckPreviewRevisionAsync(operation, preview.Revision)) return;
            var errors = string.Join("\n", preview.Decisions.Where(x => x.State == "BLOCKED")
                .Take(12).Select(x => $"Строка {x.WorkbookRow(rows)}: {x.Reason}"));
            var summary = $"Лист: {chosenSheet}\n" +
                $"Готово к заполнению: {preview.Ready}\n" +
                $"Без изменений: {preview.Unchanged}\n" +
                $"Заблокировано: {preview.Blocked}\n\n" +
                "Ни позиции сметы, ни количества, ни движения, ни подписанные акты " +
                "не изменяются. Существующие значения не перезаписываются.";
            if (preview.Blocked > 0)
            {
                MessageBox.Show(Window.GetWindow(this),
                    summary + "\n\n" + errors +
                    (preview.Blocked > 12 ? "\n… остальные ошибки не показаны." : "") +
                    "\n\nИмпорт всего листа отменён. Уточните ID позиций или исправьте файл.",
                    "Импорт: блокирующий предпросмотр", MessageBoxButton.OK, MessageBoxImage.Warning);
                SetStatus($"Импорт отменён: {preview.Blocked} конфликтов, SQL не изменён.");
                return;
            }
            if (preview.Ready == 0)
            {
                MessageBox.Show(Window.GetWindow(this), summary, "Импорт: изменений нет");
                SetStatus("Импорт: нечего изменять.");
                return;
            }
            if (MessageBox.Show(Window.GetWindow(this),
                    summary + "\n\nПрименить подтверждённые изменения одной SQL-транзакцией?",
                    "Импорт: предпросмотр / dry-run",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                SetStatus("Dry-run завершён без записи.");
                return;
            }
            SetStatus($"Применение {preview.Ready} строк (Serializable)…");
            var revision = operation.BeginWrite();
            var saved = await Task.Run(() => SqlServerProcurement.ApplySheet(
                _connectionString, _contractId, rows, revision));
            if (!saved.Saved)
            {
                SetStatus("Импорт не выполнен: " + saved.Error);
                await TryReloadAsync(preserveStatus: true);
                return;
            }

            await RequireCommittedBuySnapshotAsync();
            SetStatus($"Импорт выполнен: {preview.Ready} строк заполнено.");
        }
        catch (Exception ex)
        {
            // A client-side timeout may happen after SQL COMMIT: never retry here.
            _revision = "";
            SetStatus("Операция не подтверждена: " + ex.Message +
                ". Проверьте SQL-данные и ревизию перед повторением.");
            await TryReloadAsync(preserveStatus: true);
        }

    }

    private bool _ownedSheetPreviewBusy;

    private async Task<(string Sheet, List<SqlServerProcurement.SheetRow> Rows)?> ChooseProcurementSheetAsync(
        Func<bool> isCurrent, bool scoped)
    {
        if (!isCurrent()) return null;
        var chooser = new OpenFileDialog
        {
            Title = "Предпросмотр контроля оборудования из Excel",
            Filter = "Excel (*.xlsx;*.xlsm)|*.xlsx;*.xlsm"
        };
        if (chooser.ShowDialog(Window.GetWindow(this)) != true || !isCurrent()) return null;
        var path = chooser.FileName;
        var sheets = await Task.Run(() =>
        {
            using var book = new XLWorkbook(path);
            return book.Worksheets.Select(s => s.Name).ToArray();
        });
        if (!isCurrent()) return null;
        if (sheets.Length == 0) throw new InvalidOperationException("В Excel нет листов.");
        var sheet = sheets.Length == 1 ? sheets[0] : PickSheet(sheets);
        if (sheet is null || !isCurrent()) return null;
        SetStatus("Предварительная проверка Excel без записи в SQL…");
        var rows = await Task.Run(() => ParseSheet(path, sheet, scoped));
        if (!isCurrent()) return null;
        if (rows.Count == 0) throw new InvalidOperationException("Не найдены строки закупок.");
        if (rows.Count > SqlServerProcurement.MaxOwnedSheetRows)
            throw new InvalidOperationException($"За один импорт допускается не более {SqlServerProcurement.MaxOwnedSheetRows} строк.");
        return (sheet, rows);
    }

    private async Task PreviewOwnedProcurementSheetAsync(string nonce)
    {
        if (_ownedSheetPreviewBusy) return;
        if (!ScopedBuyReportReady)
        {
            SetStatus("Сначала завершите ввод и обновите закупки.");
            return;
        }
        var basis = _scopedBuySnapshot!;
        var observed = _scopedBuyHistoryCursor!;
        var visit = _controlExportVisibilityGeneration;
        var attachment = _attachmentGeneration;
        var generation = _reloadGeneration;
        var contract = _contractId;
        bool IsCurrent() => ScopedBuyReportReady && visit == _controlExportVisibilityGeneration &&
            attachment == _attachmentGeneration && generation == _reloadGeneration &&
            contract == _contractId && ReferenceEquals(basis, _scopedBuySnapshot) &&
            ReferenceEquals(observed, _scopedBuyHistoryCursor);
        _ownedSheetPreviewBusy = true;
        try
        {
            var input = await ChooseProcurementSheetAsync(IsCurrent, scoped: true);
            if (input is null || !IsCurrent()) return;
            var (sheet, rows) = input.Value;
            var preview = await SqlServerProcurement.PreviewOwnedSheetAsync(
                _connectionString, nonce, contract, rows, observed, default);
            if (!IsCurrent() || !preview.Cursor.IsCompletedContinuationOf(observed)) return;
            var blocked = preview.Decisions.Count(d => d.State == "BLOCKED");
            var ready = preview.Decisions.Count(d => d.State == "READY");
            var details = string.Join("\n",preview.Decisions.Where(d => d.State == "BLOCKED").Take(12)
                .Select(d => $"Строка {d.WorkbookRow(rows)}: {d.Reason}"));
            var summary = $"Лист: {sheet}\nГотово: {ready}\nЗаблокировано: {blocked}";
            SqlServerProcurement.OwnedSheetInvoiceWrite? command = null;
            string? why = null;
            try
            {
                command = await SqlServerProcurement.PrepareOwnedSheetInvoicesAsync(
                    _connectionString, nonce, preview, Guid.NewGuid(), _scopedBuySession, Guid.NewGuid());
            }
            catch (SqlWriteDependencyException ex) { why = ex.Message; }
            if (!IsCurrent()) return;
            if (command is null)
            {
                MessageBox.Show(Window.GetWindow(this),
                    summary + "\n\nТолько предпросмотр. " + why +
                    (details.Length == 0 ? "" : "\n\n" + details) +
                    (blocked > 12 ? "\n… остальные причины не показаны." : ""),
                    "Предпросмотр импорта закупок", MessageBoxButton.OK, MessageBoxImage.Information);
                if (IsCurrent()) SetStatus("Предпросмотр завершён. SQL не изменён.");
                return;
            }
            if (!ConfirmOwnedInvoiceApply(sheet, preview, command.Field, command.HasPairedInvoice) || !IsCurrent()) return;
            if (!SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis))
                SetStatus("Контекст закупок изменился. Импорт не отправлен.");
        }
        catch (Exception ex)
        {
            if (IsCurrent()) SetStatus("Предпросмотр импорта не выполнен: " + ex.Message);
        }
        finally { _ownedSheetPreviewBusy = false; }
    }

    private bool ConfirmOwnedInvoiceApply(string sheet, SqlServerProcurement.OwnedSheetPlan preview, SqlProcurementField field, bool pairedInvoice)
    {
        var (title,emptyValues,applyText)=field switch
        {
            SqlProcurementField.OrderRef when pairedInvoice => ("Импорт заказов и счетов","пустые номера заказов и счетов","Заполнить номера"),
            SqlProcurementField.OrderRef => ("Импорт номеров заявок / заказов","пустые номера заявок / заказов","Заполнить номера"),
            SqlProcurementField.Stage when pairedInvoice => ("Импорт статусов и счетов","пустые статусы закупки и номера счетов","Заполнить реквизиты"),
            SqlProcurementField.Stage => ("Импорт статусов закупки","пустые статусы закупки","Заполнить статусы"),
            SqlProcurementField.Supplier => ("Импорт поставщика","пустые поля «Поставщик»","Назначить поставщика"),
            SqlProcurementField.DueDate when pairedInvoice => ("Импорт сроков поставки и счетов","пустые сроки поставки и номера счетов","Заполнить реквизиты"),
            SqlProcurementField.DueDate => ("Импорт сроков поставки","пустые сроки поставки","Заполнить сроки"),
            SqlProcurementField.Replacement when pairedInvoice => ("Импорт замен и счетов","пустые поля «Замена» и номера счетов","Заполнить реквизиты"),
            SqlProcurementField.Replacement => ("Импорт замен","пустые поля «Замена»","Заполнить замены"),
            SqlProcurementField.Note when pairedInvoice => ("Импорт примечаний и счетов","пустые примечания и номера счетов","Заполнить реквизиты"),
            SqlProcurementField.Note => ("Импорт примечаний","пустые примечания","Заполнить примечания"),
            SqlProcurementField.FactCost when pairedInvoice => ("Импорт закупочных цен и счетов","пустые закупочные цены и номера счетов","Заполнить реквизиты"),
            SqlProcurementField.FactCost => ("Импорт закупочных цен","пустые закупочные цены","Заполнить цены"),
            _ => ("Импорт номеров счетов","пустые номера счетов","Заполнить счета")
        };
        var owner=Window.GetWindow(this);
        var dialog=new Window
        {
            Title=title,
            Width=660, Height=440, MinWidth=420, MinHeight=280,
            WindowStartupLocation=owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ShowInTaskbar=false
        };
        if(owner is not null) dialog.Owner=owner;
        var panel=new DockPanel { Margin=LayoutSpacing.Get("LayoutCompactDialogInset") };
        var intro=new TextBlock
        {
            Text=$"Лист: {sheet}. Заполнить только {emptyValues} одним пакетом? " +
                (field switch
                {
                    SqlProcurementField.Stage => "Для цехового статуса источник поставки станет «Цех». Движения не создаются.",
                    SqlProcurementField.Supplier => "Используется существующий поставщик; источник сохраняет правила прежнего импорта. Статус не меняется.",
                    _ => "Другие поля не меняются."
                }),
            TextWrapping=TextWrapping.Wrap, Margin=LayoutSpacing.Get("LayoutCompactSectionGap")
        };
        DockPanel.SetDock(intro,Dock.Top);
        panel.Children.Add(intro);
        var cancel=ModalFormKeyboard.Cancel();
        var apply=new Button { Content=applyText };
        apply.SetResourceReference(StyleProperty,"PythonToolbarPrimary");
        apply.Click+=(_,_)=>dialog.DialogResult=true;
        var footer=ModalFormKeyboard.Footer(apply,cancel);
        DockPanel.SetDock(footer,Dock.Bottom);
        panel.Children.Add(footer);
        var review=new TextBox
        {
            Text=FormatOwnedInvoiceReview(preview, field, pairedInvoice), IsReadOnly=true, TextWrapping=TextWrapping.Wrap,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto
        };
        panel.Children.Add(review);
        dialog.Content=panel;
        DynamicFormLayout.Apply(dialog);
        ModalFormKeyboard.Configure(dialog,cancel,cancel,review,apply);
        return dialog.ShowDialog()==true;
    }

    internal static string FormatOwnedInvoiceReview(SqlServerProcurement.OwnedSheetPlan preview,
        SqlProcurementField field=SqlProcurementField.InvoiceRef, bool pairedInvoice=false)
    {
        var pair=pairedInvoice ? SqlServerProcurement.ReviewPairedInvoice(preview,field) : null;
        var inputs=pair?.Primary ?? SqlServerProcurement.RequireOwnedSheetFillInputs(preview,field);
        // Keep each workbook row on its own review line; show embedded
        // controls and bidi markers explicitly rather than hiding/reordering text.
        static string Visible(string value)=>string.Concat(value.Select(ch=>ch switch
        {
            '\\' => "\\\\",
            '"' => "\\\"",
            _ when char.IsControl(ch) || char.GetUnicodeCategory(ch) is UnicodeCategory.Format or
                UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator =>
                "\\u"+((int)ch).ToString("X4",CultureInfo.InvariantCulture),
            _=>ch.ToString()
        }));
        var targets=preview.Targets.ToDictionary(row=>row.Id);
        string Existing(long id) => field switch
        {
            SqlProcurementField.DueDate => targets[id].DueDate?.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture) ?? "",
            SqlProcurementField.OrderRef => targets[id].OrderRef,
            SqlProcurementField.Stage => targets[id].Stage,
            SqlProcurementField.Supplier => targets[id].Supplier,
            SqlProcurementField.Note => targets[id].Note,
            SqlProcurementField.Replacement => targets[id].Replacement,
            SqlProcurementField.FactCost => targets[id].CostPrice?.ToString(CultureInfo.InvariantCulture) ?? "",
            _ => targets[id].InvoiceRef
        };
        return string.Join(Environment.NewLine,preview.Decisions.Select(d=>
        {
            var id=d.PositionId!.Value;
            var prefix=$"Строка {d.WorkbookRow(preview.Rows)}, ID {id}: ";
            var hasFill=inputs.TryGetValue(id,out var fill);
            if(pair is { } refs)
            {
                var primaryLabel=field switch
                {
                    SqlProcurementField.DueDate => "срок поставки",
                    SqlProcurementField.Stage => "статус",
                    SqlProcurementField.Note => "примечание",
                    SqlProcurementField.FactCost => "закупочная цена",
                    SqlProcurementField.Replacement => "замена",
                    _ => "заказ"
                };
                var primary=hasFill ? $"{primaryLabel} \"{Visible(field==SqlProcurementField.Stage ? SqlServerProcurement.StatusLabel(fill!) : fill!)}\"" : "";
                var invoice=refs.Invoices.TryGetValue(id,out var number) ? $"счёт \"{Visible(number)}\"" : "";
                if(primary.Length!=0 || invoice.Length!=0)
                    return prefix+primary+(primary.Length!=0 && invoice.Length!=0 ? ", " : "")+invoice;
            }
            return prefix+(hasFill
                ? $"\"{Visible(field==SqlProcurementField.Stage ? SqlServerProcurement.StatusLabel(fill!) : fill!)}\""
                : $"без изменений (\"{Visible(Existing(id))}\")");
        }));
    }

    private static string? PickSheet(IReadOnlyList<string> sheets)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        var dialog = new Window
        {
            Title = "Выберите лист для импорта",
            Width = 410, Height = 170, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner, ShowInTaskbar = false
        };
        var panel = new StackPanel { Margin = LayoutSpacing.Get("LayoutCompactDialogInset") };
        panel.Children.Add(new TextBlock { Text = "Лист контрольной таблицы:", Margin = LayoutSpacing.Get("LayoutCompactSectionGap") });
        var combo = new ComboBox { ItemsSource = sheets, SelectedIndex = 0, MinHeight = 28 };
        panel.Children.Add(combo);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = LayoutSpacing.Get("LayoutPreviewSectionGap") };
        var ok = new Button { Content = "Выбрать", MinWidth = 90, Margin = LayoutSpacing.Get("LayoutDialogActionGap") };
        ok.Click += (_, _) => { dialog.DialogResult = true; };
        var cancel = ModalFormKeyboard.Cancel();
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        ModalFormKeyboard.Configure(dialog, combo, cancel, combo, ok, cancel);
        return dialog.ShowDialog() == true ? combo.SelectedItem as string : null;
    }

    private static List<SqlServerProcurement.SheetRow> ParseSheet(string path, string sheetName, bool scoped)
    {
        using var workbook = new XLWorkbook(path);
        return ParseProcurementSheet(workbook.Worksheet(sheetName), scoped);
    }

    internal static List<SqlServerProcurement.SheetRow> ParseProcurementSheet(IXLWorksheet sheet, bool scoped = false)
    {
        var range = sheet.RangeUsed() ?? throw new FormatException("Пустой лист.");
        var columns = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var cell in range.Row(1).Cells())
        {
            var header = cell.GetString().Trim().ToLowerInvariant();
            var hasRussianInvoice = header.Contains("счёт") || header.Contains("счет");
            var hasRequest = header.Contains("заявка") || header.Contains("заявки");
            // A report may combine both references and the delivery date.
            // Never send that display text to either field's import writer.
            if (scoped && (hasRussianInvoice || header.Contains("invoice_ref")) &&
                (hasRequest || header.Contains("заказ") || header.Contains("order_ref")))
                throw new FormatException("Номер заявки / заказа и номер счёта должны быть в отдельных колонках.");
            var key = header switch
            {
                "position_id" or "id позиции" or "id закупочной позиции" => "id",
                "system" or "система" or "система/раздел" => "system",
                "name" or "наименование" or "наименование оборудования" => "name",
                "unit" or "ед." or "ед. изм." or "единица измерения" => "unit",
                "qty" or "кол-во" or "количество" => "qty",
                _ when header.Contains("поставщик") => "supplier",
                _ when header.Contains("статус") || header == "этап" => "stage",
                _ when hasRequest && hasRussianInvoice =>
                    throw new FormatException("Номер заявки и номер счёта должны быть в отдельных колонках."),
                "order_ref" or "номер заявки" or "№ заявки" => "order",
                "номер заказа" or "№ заказа" when scoped => "order",
                _ when header.Contains("заявка") => "order",
                "invoice_ref" when scoped => "invoice",
                _ when hasRussianInvoice => "invoice",
                _ when header.Contains("закупочная цена") || header.Contains("цена закупки") => "cost",
                _ when header.Contains("срок поставки") || header == "дата поставки" => "due",
                _ when header.Contains("замена") => "replacement",
                _ when header.Contains("примечание") || header.Contains("комментарий") => "note",
                _ => ""
            };
            if (key.Length > 0 && !columns.TryAdd(key, cell.Address.ColumnNumber))
                throw new FormatException($"Повтор колонки «{key}».");
        }
        foreach (var required in new[] { "system", "name", "unit", "qty" })
            if (!columns.ContainsKey(required))
                throw new FormatException($"Нет обязательной колонки «{required}».");
        // Header columns are worksheet-absolute. IXLRangeRow.Cell indexes
        // from the start of RangeUsed, which can be to the right of column A.
        string Get(int row, string key) =>
            columns.TryGetValue(key, out var col) ? sheet.Cell(row, col).GetString().Trim() : "";
        decimal ParseMoney(string text, string label, int rowNumber)
        {
            var clean = text.Replace(" ", "").Replace("\u00a0", "").Replace(',', '.');
            if (!decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                throw new FormatException($"Строка {rowNumber}: некорректное значение {label}.");
            return value;
        }
        var result = new List<SqlServerProcurement.SheetRow>();
        foreach (var row in range.Rows().Skip(1))
        {
            var nr = row.FirstCell().Address.RowNumber;
            var name = Get(nr, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                // A gap is harmless; a partly populated input row is not.
                // Never drop a position ID or invoice from a reviewed sheet.
                if (columns.Values.Any(col =>
                    sheet.Cell(nr, col).HasFormula ||
                    !string.IsNullOrWhiteSpace(sheet.Cell(nr, col).GetString())))
                    throw new FormatException($"Строка {nr}: отсутствует наименование позиции.");
                continue;
            }
            // Reject the whole sheet before allocating or decoding an excess record.
            // Blank gaps do not count as data rows; never return a truncated plan.
            if (result.Count >= SqlServerProcurement.MaxOwnedSheetRows)
                throw new FormatException($"Строка {nr}: за один импорт допускается не более {SqlServerProcurement.MaxOwnedSheetRows} строк.");
            var id = columns.TryGetValue("id", out var idColumn)
                ? ReadProcurementSheetPositionId(sheet.Cell(nr,idColumn),nr) : null;
            var qty = ParseMoney(Get(nr, "qty"), "количество", nr);
            decimal? cost = null;
            if (Get(nr, "cost") is var rawCost && rawCost.Length > 0)
                cost = ParseMoney(rawCost, "цена", nr);
            DateTime? due = null;
            var dateText = Get(nr, "due");
            if (dateText.Length > 0)
            {
                if (!DateTime.TryParse(dateText, CultureInfo.GetCultureInfo("ru-RU"),
                    DateTimeStyles.None, out var parsed))
                    throw new FormatException($"Строка {nr}: неверная дата поставки.");
                due = parsed.Date;
            }
            result.Add(new SqlServerProcurement.SheetRow(
                id, Get(nr, "system"), name, Get(nr, "unit"), qty,
                Get(nr, "supplier"), Get(nr, "stage"), Get(nr, "order"),
                Get(nr, "invoice"), cost, due, Get(nr, "replacement"), Get(nr, "note")) { SourceRow = nr });
        }
        return result;
    }
    // Excel preserves only fifteen decimal digits for numeric cells. An
    // adjacent large Int64 ID may already have rounded to this value before
    // ClosedXML sees it; exact larger native IDs must be entered as text.
    private static long? ReadProcurementSheetPositionId(IXLCell cell,int worksheetRow)
    {
        if(cell.HasFormula)
            throw new FormatException($"Строка {worksheetRow}: ID позиции не может быть формулой.");
        if(cell.DataType==XLDataType.Blank) return null;
        if(cell.DataType==XLDataType.Number)
        {
            var number=cell.GetDouble();
            if(double.IsFinite(number) && number>=1d && number<=999_999_999_999_999d &&
                number==Math.Truncate(number))
                return (long)number;
            throw new FormatException($"Строка {worksheetRow}: введите точный ID целым числом до 15 цифр или текстом.");
        }
        if(cell.DataType==XLDataType.Text)
        {
            var text=cell.GetString().Trim();
            if(text.Length==0) return null;
            if(long.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var id) && id>0)
                return id;
        }
        throw new FormatException($"Строка {worksheetRow}: неверный ID позиции.");
    }

}

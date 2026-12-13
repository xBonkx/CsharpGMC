using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class CostTabToolbarChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(EstimateView page, SqlConnection sql, int document, long position, bool summarySortOnly)
    {
        object? Field(string name) => typeof(EstimateView).GetField(name, Private)!.GetValue(page);
        bool Ready(string property) => (int)Field("_pendingWrites")! == 0 &&
            (bool)typeof(EstimateView).GetProperty(property, Private)!.GetValue(page)!;
        var gate = Field("_writeLock")!;
        void WhileSqlBlocked(Action run)
        {
            ((Task)gate.GetType().GetMethod("WaitWithoutBaselineAsync")!.Invoke(gate, null)!).GetAwaiter().GetResult();
            try { run(); }
            finally { gate.GetType().GetMethod("Release")!.Invoke(gate, null); }
        }
        void Tab(string name) => Named<RadioButton>(page, name + "ModeTab").IsChecked = true;
        void Undo(string ready, Action verify)
        {
            Click(Named<Button>(page, "UndoButton"));
            Wait(() => Ready(ready) && Named<Button>(page, "RedoButton").IsEnabled, "undo " + ready);
            verify();
        }

        const string summaryReady = "SummarySnapshotReady";
        EstimateSummaryPanel EnterSummaryAndCheckSorting()
        {
            Tab("Summary");
            Wait(() => Ready(summaryReady), "summary ready");
            var summary = (EstimateSummaryPanel)Named<Border>(page, "SummaryPanel").Child;
            var summaryGrid = Named<DataGrid>(summary, "SummaryGrid");
            var columnsMenu = new ContextMenu();
            TableColumnMenu.AppendDynamicMenu(summaryGrid, columnsMenu);
            var columns = columnsMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Столбцы"));
            var showSupplier = columns.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Поставщик"));
            showSupplier.IsChecked = true;
            showSupplier.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var sumButton = (string name) => Named<Button>(summary, "Summary" + name + "Button");
            EstimateView.SummaryRow Summary() => summaryGrid.Items.OfType<EstimateView.SummaryRow>().Single(r => r.PositionId == position);
            var summaryRow = Summary();
            var summarySource = summaryGrid.ItemsSource;
            string? ReadSupplier() => SqlServerCostSummary.MaterialsData(sql, document).Positions.Single(r => r.Id == position).Supplier;
            var supplierBefore = ReadSupplier();
            SelectCell(summaryGrid, summaryRow);
            WhileSqlBlocked(() =>
            {
                MaterialUndoAcceptanceChecks.EditCell(summaryGrid, summaryRow, col => col.SortMemberPath == "supplier", "Склад В");
                Wait(() => summaryRow.SupplierText == "Склад В", "summary supplier visible before SQL");
                Require(ReferenceEquals(summarySource, summaryGrid.ItemsSource) && ReadSupplier() == supplierBefore,
                    "Summary supplier preserves table and is shown before SQL");
                Choose(sumButton("Sort"), "По рознице");
                Require((string?)Field("_summarySort") == "sell" && summaryGrid.CurrentCell.Item is EstimateView.SummaryRow { PositionId: var id } && id == position,
                    "Summary sorts while supplier is saving and keeps the current position");
            });
            Wait(() => Ready(summaryReady), "summary supplier saved");
            Require(ReadSupplier() == "Склад В", "Supplier persists after releasing the SQL writer");
            CheckSummarySortAndViewport(summaryGrid, sumButton("Sort"), () => Ready(summaryReady));
            foreach (var (sort, key) in new[]
            {
                ("По названию", "name"), ("По рознице", "sell"), ("По закупу", "cost"),
                ("По марже —", "margin"), ("По марже, %", "pct"), ("Как в КП", "kp")
            })
            {
                Choose(sumButton("Sort"), sort);
                Wait(() => Ready(summaryReady) && Equals(Field("_summarySort"), key), "Summary sort command: " + sort);
            }
            foreach (var (grouping, key) in new[] { ("Одинаковые вместе", "same"), ("По поставщику", "sup"), ("Как в КП", "kp") })
            {
                Choose(sumButton("Group"), grouping);
                Wait(() => Ready(summaryReady) && Equals(Field("_summaryMode"), key), "Summary grouping command: " + grouping);
            }
            Choose(sumButton("Sort"), "По названию");
            Click(sumButton("ResetView"));
            Wait(() => Ready(summaryReady) && Equals(Field("_summarySort"), "kp") && Equals(Field("_summaryMode"), "kp"),
                "Summary reset restores document order");
            Console.WriteLine("PASS Summary sort: all six orders, three grouping modes, reset, active edit, pending SQL, selection and viewport.");
            return summary;
        }
        if (summarySortOnly)
        {
            EnterSummaryAndCheckSorting();
            return;
        }

        Tab("Materials");
        const string materialsReady = "MaterialsSnapshotReady";
        Wait(() => Ready(materialsReady), "materials ready");
        var materials = (EstimateMaterialsPanel)Named<Border>(page, "MaterialsPanel").Child;
        var matGrid = Named<DataGrid>(materials, "MaterialsGrid");
        var materialButton = (string name) => Named<Button>(materials, "Materials" + name + "Button");
        EstimateView.MaterialsRow Material() => matGrid.Items.OfType<EstimateView.MaterialsRow>().Single(r => r.PositionId == position);
        CostMaterialsPosition MaterialSql() => SqlServerCostSummary.MaterialsData(sql, document).Positions.Single(r => r.Id == position);
        var materialRow = Material();
        var materialSource = matGrid.ItemsSource;
        SelectCell(matGrid, materialRow);
        WhileSqlBlocked(() =>
        {
            Choose(materialButton("Color"), "Жёлтый");
            Wait(() => materialRow.RowBackground == "#FFF1A8", "color visible while SQL is blocked");
            Require(ReferenceEquals(materialSource, matGrid.ItemsSource) && MaterialSql().CostColor.Length == 0,
                "Color preview preserves the live grid and precedes SQL");
            Choose(materialButton("Color"), "Зелёный");
            Wait(() => materialRow.RowBackground == "#D4F0C8", "second color visible while SQL is blocked");
            Choose(materialButton("Sorting"), "По цвету");
            Require((string?)Field("_materialsSort") == "color" && ReferenceEquals(matGrid.CurrentCell.Item, materialRow),
                "Material sorting works during color save and keeps selection");
        });
        Wait(() => Ready(materialsReady), "material colors saved");
        Require(MaterialSql().CostColor == "#D4F0C8", "Both color choices saved in order");
        materialSource = matGrid.ItemsSource;
        Undo(materialsReady, () => Require(Material().RowBackground == "#FFF1A8" &&
            ReferenceEquals(materialSource, matGrid.ItemsSource), "Undo repaints the existing Materials table"));
        Click(Named<Button>(page, "RedoButton"));
        Wait(() => Ready(materialsReady) && Material().RowBackground == "#D4F0C8", "redo material color");
        Click(materialButton("ResetView"));
        Wait(() => Ready(materialsReady) && (string?)Field("_materialsSort") == "kp", "background materials reset");
        materialRow = Material();
        materialSource = matGrid.ItemsSource;
        WhileSqlBlocked(() =>
        {
            MaterialUndoAcceptanceChecks.EditCell(matGrid, materialRow, col => Equals(col.Header, "Ед."), "м²");
            MaterialUndoAcceptanceChecks.EditCell(matGrid, materialRow, col => Equals(col.Header, "Кол-во"), "2+1,5");
            Wait(() => materialRow.Unit == "м²" && NumberText.Parse(materialRow.QtyRaw) == 3.5m &&
                NumberText.Parse(materialRow.AmountText) == 700m && NumberText.Parse(materialRow.CostSumText) == 350m,
                "Material units, quantity, retail and purchase sums update before SQL");
            Require(ReferenceEquals(materialSource, matGrid.ItemsSource) && MaterialSql() is { Unit: "шт", Qty: 1m },
                "Both edits use the same grid and wait on the SQL gate");
        });
        Wait(() => Ready(materialsReady), "save material units and quantity");
        Require(MaterialSql() is { Unit: "м²", Qty: 3.5m }, "SQL stores both edits in the original estimate position");
        Undo(materialsReady, () => Require(MaterialSql().Qty == 1m, "Undo material quantity"));
        Undo(materialsReady, () => Require(MaterialSql().Unit == "шт", "Undo material unit"));
        foreach (var (sort, key) in new[] { ("По названию", "name"), ("По закупу — дешёвые", "cost_up"),
            ("По закупу — дорогие", "cost_down"), ("По сумме закупа", "costsum"),
            ("По наценке", "markup"), ("По цвету", "color"), ("Как в КП", "kp") })
        {
            Choose(materialButton("Sorting"), sort);
            Wait(() => Ready(materialsReady) && (string?)Field("_materialsSort") == key, "background material sort " + key);
        }
        foreach (var (mode, key) in new[] { ("Одинаковые вместе", "same"), ("По поставщику", "sup"),
            ("По поставщику, одинаковые", "sup_same"), ("Как в КП", "kp") })
        {
            Choose(materialButton("Grouping"), mode);
            Wait(() => Ready(materialsReady) && (string?)Field("_materialsMode") == key, "background material grouping " + key);
        }
        Choose(materialButton("Grouping"), "Свернуть все вложенные");
        Wait(() => Ready(materialsReady) && !matGrid.Items.OfType<EstimateView.MaterialsRow>().Any(row => row.IsSub), "Materials collapse hides components");
        Choose(materialButton("Grouping"), "Развернуть всё");
        Wait(() => Ready(materialsReady) && matGrid.Items.OfType<EstimateView.MaterialsRow>().Any(row => row.IsSub), "Materials expand shows components again");
        var matSystem = Named<ComboBox>(materials, "MaterialsSystemFilter");
        SelectDifferentSystem(matSystem, matGrid, () => Ready(materialsReady));
        foreach (var name in new[] { "MaterialsNoCostToggle", "MaterialsNoPriceToggle" })
            ToggleFilter(Named<ToggleButton>(materials, name), matGrid, () => Ready(materialsReady));
        SearchAndClear(materials, Named<TextBox>(materials, "MaterialsSearch"), matGrid, "Каталожная ставка");
        materialRow = Material();
        SelectCell(matGrid, materialRow);
        WhileSqlBlocked(() =>
        {
            OpenModal<MaterialsMarkupDialog>(() => Click(materialButton("Markup")), dialog => Click(ButtonBy(dialog, "Применить")));
            Wait(() => materialRow.Price == 144m, "material markup visible while SQL is blocked");
            Require(MaterialSql().Price == 200m, "Markup waits for the SQL gate");
        });
        Wait(() => Ready(materialsReady), "material markup saved");
        Require(MaterialSql().Price == 144m, "Markup is confirmed");
        MaterialUndoAcceptanceChecks.EditCell(matGrid, Material(), col => Equals(col.Header, "Поставщик"), "123 Поставка");
        Wait(() => Ready(materialsReady) && Material().Supplier == "123 Поставка", "supplier saved");
        var component = matGrid.Items.OfType<EstimateView.MaterialsRow>().Single(r => r.Name == "Тестовый компонент");
        MaterialUndoAcceptanceChecks.EditCell(matGrid, component, col => Equals(col.Header, "Поставщик"), "Склад В");
        MaterialUndoAcceptanceChecks.EditCell(matGrid, component, col => Equals(col.Header, "Пометки"), "Приёмка");
        SelectCell(matGrid, component);
        Choose(materialButton("Color"), "Жёлтый");
        Wait(() => Ready(materialsReady), "component edits and color saved");
        Require(SqlServerCostSummary.MaterialsData(sql, document).Positions.Single(r => r.Id == component.PositionId)
            is { Supplier: "Склад В", CostNote: "Приёмка", CostColor: "#FFF1A8" }, "Components support their advertised edits");
        SelectCell(matGrid, Material());
        materialSource = matGrid.ItemsSource;
        Click(materialButton("Catalog"));
        Wait(() => Ready(materialsReady) && matGrid.Items.OfType<EstimateView.MaterialsRow>()
            .Any(r => r.Name == "Каталожная ставка (пустая строка)" && r.Plan == 37m), "catalog price applied");
        Require(ReferenceEquals(materialSource, matGrid.ItemsSource), "Catalog patches the existing grid");
        OpenModal<ProcurementRequestDialog>(() => Click(materialButton("Request")), dialog =>
        {
            Require(Walk<DataGrid>(dialog).Single().Items.Count > 0, "Request renders the supplier preview");
            dialog.DialogResult = false;
        });
        Wait(() => Ready(materialsReady), "close supplier request");
        void OpenTransport(Action<CostTransportDialog> check) =>
            OpenModal(() => Click(Named<Button>(materials, "MatTileTrans")), check);
        TextBox TransportField(CostTransportDialog dialog, string name) =>
            (TextBox)typeof(CostTransportDialog).GetField(name, Private)!.GetValue(dialog)!;
        var totalsBeforeTransport = SqlServerCostTotals.SummaryAndTotals(sql, document).Totals;
        OpenTransport(dialog =>
        {
            var calculate = ButtonBy(dialog, "Вписать в «Нам»");
            Require(!calculate.IsEnabled, "Transport calculation starts disabled without suppliers or percent");
            foreach (var supplier in Walk<CheckBox>(dialog).Where(box =>
                (box.Content as TextBlock)?.Text is "123 Поставка" or "Склад В" ||
                box.Content is "123 Поставка" or "Склад В"))
                supplier.IsChecked = true;
            TransportField(dialog, "_customer").Text = "=2400+100";
            TransportField(dialog, "_percent").Text = "5+5";
            Click(calculate);
            Require(NumberText.Parse(TransportField(dialog, "_cost").Text) == 11.50m,
                "Transport uses both supplier totals and evaluates the percent formula");
            Click(ButtonBy(dialog, "Сохранить"));
        });
        Wait(() => Ready(materialsReady), "save materials transport");
        var savedTransport = SqlServerCostSummary.MaterialsData(sql, document);
        Require(savedTransport is { TransportCost: 11.50m, TransportAmount: 2500m } &&
            savedTransport.TransportNoteJson.Length > 0 &&
            ReferenceEquals(materialSource, matGrid.ItemsSource), "Transport updates without resetting Materials");
        var transportTotals = SqlServerCostTotals.SummaryAndTotals(sql, document).Totals;
        Require(transportTotals.Lines.Single(r => r.Key == "trans") is { Cost: 11.50m, Sell: 2500m },
            "Transport flows to exactly one totals article");
        Require(transportTotals.Total - totalsBeforeTransport.Total == 2500m &&
            transportTotals.Lines.Sum(r => r.Cost ?? 0m) - totalsBeforeTransport.Lines.Sum(r => r.Cost ?? 0m) == 11.50m,
            "Transport increments customer and supplier totals exactly once");
        var transportRevision = page.ServerRevision;
        OpenTransport(dialog =>
        {
            Require(NumberText.Parse(TransportField(dialog, "_percent").Text) == 10m &&
                ButtonBy(dialog, "Вписать в «Нам»").IsEnabled, "Transport restores saved supplier selection and percent");
            Click(ButtonBy(dialog, "Сохранить"));
        });
        Wait(() => Ready(materialsReady), "verify reopened transport");
        Require(page.ServerRevision == transportRevision &&
            SqlServerCostSummary.MaterialsData(sql, document).TransportNoteJson == savedTransport.TransportNoteJson,
            "Saving reopened transport preserves calculation and revision");
        OpenTransport(dialog =>
        {
            TransportField(dialog, "_cost").Text = "90";
            Click(ButtonBy(dialog, "Отмена"));
        });
        Wait(() => Ready(materialsReady), "cancel transport");
        Require(page.ServerRevision == transportRevision, "Canceled transport does not write");
        CancelFilePicker(() => Click(materialButton("Export")));
        Console.WriteLine("PASS Materials: palette, sorting, grouping, reset, filters, search, markup, supplier, catalog, request, transport, export picker, undo/redo.");

        var summary = EnterSummaryAndCheckSorting();
        var summaryGrid = Named<DataGrid>(summary, "SummaryGrid");
        var sumButton = (string name) => Named<Button>(summary, "Summary" + name + "Button");
        var summarySource = summaryGrid.ItemsSource;
        ToggleFilter(Named<ToggleButton>(summary, "SummaryMissingToggle"), summaryGrid, () => Ready(summaryReady));
        var missing = Walk<Button>(summary).Single(b => Equals(b.ToolTip, "Какие пропуски цен искать"));
        var missingMenu = OpenMenu(missing, () => Click(missing), Named<Border>(summary, "SummaryMissingChrome"));
        Require(missingMenu.Items.OfType<MenuItem>().Count() == 4,
            "Four missing-price filter choices");
        var rowCount = summaryGrid.Items.Count;
        foreach (var option in missingMenu.Items.OfType<MenuItem>())
        {
            var wasChecked = option.IsChecked;
            option.IsChecked = !wasChecked;
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            option.IsChecked = wasChecked;
            option.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        Require(summaryGrid.Items.Count == rowCount, "Missing options update without changing unfiltered rows");
        missingMenu.IsOpen = false;
        SearchAndClear(summary, Named<TextBox>(summary, "SummarySearch"), summaryGrid, "Каталожная ставка");
        Click(Named<Button>(summary, "SummarySystemFilter"));
        var systemDone = PopupElements<Button>().Single(b => Equals(b.Content, "Готово"));
        var systemChoice = PopupElements<CheckBox>().Single(b => Equals(b.ToolTip, "Другая система"));
        systemChoice.IsChecked = true;
        Click(systemChoice);
        Wait(() => Ready(summaryReady) && summaryGrid.Items.OfType<EstimateView.SummaryRow>().Count(r => r.Kind == "pos") == 1, "Summary system filter changes visible rows");
        Click(PopupElements<Button>().Single(b => Equals(b.Content, "Все системы")));
        Click(systemDone);
        Wait(() => Ready(summaryReady) && summaryGrid.Items.Count == rowCount, "Summary all systems restored");
        var systemRow = summaryGrid.Items.OfType<EstimateView.SummaryRow>().First(r => r.CanCollapseSystem);
        Button SummaryDisclosure()
        {
            summaryGrid.ScrollIntoView(systemRow);
            summaryGrid.UpdateLayout();
            return Walk<Button>(summaryGrid).Single(b => ReferenceEquals(b.DataContext, systemRow) &&
                System.Windows.Automation.AutomationProperties.GetName(b) == "Свернуть или развернуть систему");
        }
        Click(SummaryDisclosure());
        Wait(() => Ready(summaryReady) && summaryGrid.Items.Count < rowCount, "Summary collapses a selected system");
        systemRow = summaryGrid.Items.OfType<EstimateView.SummaryRow>().First(r => r.CanCollapseSystem);
        Click(SummaryDisclosure());
        Wait(() => Ready(summaryReady) && summaryGrid.Items.Count == rowCount, "Summary expands the same system");
        var excel = OpenMenu(sumButton("Excel"), () => Click(sumButton("Excel")));
        Require(excel.Items.OfType<MenuItem>().Count(item => item.IsEnabled) == 3, "All three Summary Excel commands are available");
        excel.IsOpen = false;
        foreach (var command in new[] { "Выгрузить сводную", "Загрузить изменения", "Выгрузить текущий вид" })
            CancelFilePicker(() => Choose(sumButton("Excel"), command));
        summarySource = summaryGrid.ItemsSource;
        WhileSqlBlocked(() =>
        {
            OpenModal<SummaryMarkupDialog>(() => Click(sumButton("MarkupAll")), dialog => Click(ButtonBy(dialog, "Применить")));
            Wait(() => ((CostSummaryData)Field("_costSummaryData")!).Rows.Single(r => r.Id == position).UWsell != 60m,
                "Summary markup visible while SQL is blocked");
            Require(ReferenceEquals(summarySource, summaryGrid.ItemsSource), "Summary markup does not replace the table");
        });
        Wait(() => Ready(summaryReady), "summary markup saved");
        Named<TextBox>(summary, "SummarySearch").Text = "Клапан";
        Wait(() => Ready(summaryReady) && summaryGrid.Items.OfType<EstimateView.SummaryRow>().Count(r => r.Kind == "pos") == 1,
            "hide another system before confirming SMR");
        var beforeTransfer = SqlServerUndo.Snapshot(sql, null, document)!;
        var beforeTransferRevision = page.ServerRevision;
        var transfer = Named<Button>(summary, "SummaryTransferSmrButton");
        OpenModal<SummaryTransferConfirmDialog>(() => Click(transfer), dialog => Click(ButtonBy(dialog, "Отмена")));
        Require(page.ServerRevision == beforeTransferRevision && beforeTransfer.Equals(SqlServerUndo.Snapshot(sql, null, document)),
            "Cancel SMR leaves SQL unchanged");
        summarySource = summaryGrid.ItemsSource;
        OpenModal<SummaryTransferConfirmDialog>(() => Click(transfer),
            dialog => Click(ButtonBy(dialog, "Продолжить")));
        Wait(() => Ready(summaryReady), "summary transfer saved");
        Require(!beforeTransfer.Equals(SqlServerUndo.Snapshot(sql, null, document)) &&
            ReferenceEquals(summarySource, summaryGrid.ItemsSource), "Transfer writes without replacing Summary");
        using (var read = new SqlCommand("SELECT sy.name,sy.smr_amount,c.smr_mode FROM dbo.systems sy " +
            "JOIN dbo.contracts c ON c.id=sy.contract_id WHERE c.id=@doc AND sy.name IN (N'Другая система',N'Система без цен СМР')", sql))
        {
            read.Parameters.AddWithValue("@doc", document);
            using var rows = read.ExecuteReader();
            var checkedSystems = 0;
            while (rows.Read())
            {
                var expected = rows.GetString(0) == "Другая система" ? 24.68 : 77;
                Require(Math.Abs(rows.GetDouble(1) - expected) < .001 && rows.GetString(2) == "systems",
                    "Transfer includes the hidden system and preserves a system without SMR prices");
                checkedSystems++;
            }
            Require(checkedSystems == 2, "Both SMR systems have been checked");
        }
        var afterTransferRevision = page.ServerRevision;
        OpenModal<SummaryTransferConfirmDialog>(() => Click(transfer), dialog => Click(ButtonBy(dialog, "Продолжить")));
        Wait(() => Ready(summaryReady), "repeat SMR transfer");
        Require(page.ServerRevision == afterTransferRevision, "Repeating the same SMR transfer does not create another write");
        Require((string?)Field("_publishedEstimateRevision") != afterTransferRevision, "Export tested before returning to Estimate");
        var customerExport = Named<Button>(page, "ExportButton");
        var customerMenu = OpenMenu(customerExport, () => Click(customerExport));
        Require(!customerMenu.Items.OfType<MenuItem>().Single(item => item.Header is string title &&
            title.StartsWith("Excel — по позициям", StringComparison.Ordinal)).IsEnabled, "Transferred systems disable positional export");
        customerMenu.IsOpen = false;
        var exportWindow = Window.GetWindow(page);
        bool ExportFinished() => !(bool)typeof(MainWindow).GetField("_kpExportInProgress", Private)!.GetValue(exportWindow)!;
        var exportPath = Path.Combine(Path.GetTempPath(), $"gmc-transfer-{Guid.NewGuid():N}.xlsx");
        try
        {
            SaveThroughFilePicker(() => Choose(customerExport, "Excel — КП для заказчика"), exportPath);
            Wait(ExportFinished, "customer Excel export finished");
            Require(File.Exists(exportPath), "Customer Excel file exists after transfer");
            using var workbook = new XLWorkbook(exportPath);
            var sheet = workbook.Worksheet("КП");
            var labels = sheet.Column(2).CellsUsed().ToDictionary(cell => cell.Address.RowNumber, cell => cell.GetString());
            var root = labels.Single(pair => pair.Value == "Система без цен СМР").Key;
            Require(labels[root + 1] == "СМР:" && sheet.Cell(root + 1, 6).GetDouble() == 77 &&
                labels[root + 2] != "ИТОГО:" && !labels.ContainsValue("Вне КП в родительском разделе"),
                "The parent section keeps its own SMR before its nested system and omits excluded positions");
            var materialSubtotals = labels.Where(pair => pair.Value == "МАТЕРИАЛ:").Select(pair => pair.Key).ToArray();
            Require(materialSubtotals.Length == 2, "Both systems have a printed material subtotal");
            foreach (var row in materialSubtotals)
            {
                Require(labels[row + 1] == "СМР:" && labels[row + 2] == "ИТОГО:" &&
                    sheet.Cell(row + 2, 6).FormulaA1 == $"F{row}+F{row + 1}",
                    "Each system prints material, SMR and the combined subtotal");
            }
            var total = labels.Single(pair => pair.Value == "ИТОГО СМР:").Key;
            Require(Math.Abs(sheet.Cell(total, 6).GetDouble() - 176.68) < .001,
                "Customer Excel sums the transferred figures, including hidden and retained systems");
        }
        finally { File.Delete(exportPath); }
        var pdfPath = Path.ChangeExtension(exportPath, ".pdf");
        try
        {
            SaveThroughFilePicker(() => Choose(customerExport, "PDF — КП для заказчика"), pdfPath);
            Wait(ExportFinished, "customer PDF export finished");
            Require(File.ReadAllBytes(pdfPath).AsSpan().StartsWith("%PDF-"u8),
                "Customer PDF file exists after transfer");
        }
        finally { File.Delete(pdfPath); }
        Require(ReferenceEquals(summarySource, summaryGrid.ItemsSource) &&
            (string?)Field("_publishedEstimateRevision") != afterTransferRevision, "Export opens directly without refreshing Summary or Estimate");
        Undo(summaryReady, () => Require(beforeTransfer.Equals(SqlServerUndo.Snapshot(sql, null, document)),
            "Undo reverses the confirmed transfer"));
        Console.WriteLine("PASS Summary: supplier, all sort/group options, reset, missing/system filters, search, all three Excel pickers, markup, SMR transfer and undo.");

        Tab("Totals");
        const string totalsReady = "TotalsSnapshotReady";
        Wait(() => Ready(totalsReady), "totals ready");
        var totals = (EstimateTotalsPanel)Named<Border>(page, "TotalsPanel").Child;
        var totalsGrid = Named<DataGrid>(totals, "TotalsGrid");
        var totalsSource = totalsGrid.ItemsSource;
        var editable = totalsGrid.Items.OfType<EstimateView.TotalsRow>()
            .SelectMany(row => new[] { "cost", "sell" }.Where(row.CanEdit).Select(column => (row, column))).ToArray();
        var value = 410;
        WhileSqlBlocked(() =>
        {
            foreach (var (row, column) in editable)
            {
                var text = (++value).ToString();
                MaterialUndoAcceptanceChecks.EditCell(totalsGrid, row, col => col.SortMemberPath == column, text);
                Wait(() => (column == "cost" ? row.CostRaw : row.SellRaw) == text, "totals preview " + row.Key + " " + column);
            }
        });
        Wait(() => Ready(totalsReady), "save all editable totals");
        Require(ReferenceEquals(totalsSource, totalsGrid.ItemsSource), "Totals queue leaves the table bound");
        Undo(totalsReady, () => Require(ReferenceEquals(totalsSource, totalsGrid.ItemsSource), "Undo never empties or replaces Totals"));
        Click(Named<Button>(page, "RedoButton"));
        Wait(() => Ready(totalsReady) && ReferenceEquals(totalsSource, totalsGrid.ItemsSource), "redo totals");
        Console.WriteLine($"PASS Totals: {editable.Length} editable cells, immediate rows/cards, background writes and undo/redo with the same ItemsSource.");

        var connection = sql.ConnectionString;
        var actualTransport = SqlServerCostOperations.ReadTransport(connection, document);
        Require(SqlServerWorkspace.SetContractLocked(connection, document, true, SqlServerDatabase.Revision(sql)),
            "Sign the isolated estimate for the transport guard check");
        var lockedRevision = SqlServerDatabase.Revision(sql);
        var rejected = SqlServerCostOperations.SaveTransport(connection, document, null, actualTransport.Customer + 1m, "", lockedRevision);
        Require(!rejected.Saved && SqlServerDatabase.Revision(sql) == lockedRevision, "Signed transport amount for the customer cannot change");
        var expense = SqlServerCostOperations.SaveTransport(connection, document, null, actualTransport.Customer, "", lockedRevision);
        Require(expense.Saved && SqlServerCostOperations.ReadTransport(connection, document) == (null, actualTransport.Customer, ""),
            "Signed estimate allows clearing the internal transport expense");
        var lockedTransfer = SqlServerCostSummary.TransferSmrToSystemsWithOutcome(connection, document, expense.Revision);
        Require(!lockedTransfer.Changed && SqlServerDatabase.Revision(sql) == expense.Revision, "Signed SMR transfer does not write");
        Console.WriteLine("PASS Signed estimate: customer transport and SMR are protected, internal transport can be cleared.");
    }

    private static void SelectDifferentSystem(ComboBox combo, DataGrid grid, Func<bool> ready)
    {
        var before = grid.Items.Count;
        combo.SelectedItem = combo.Items.Cast<object>().Single(o => o.ToString() == "Другая система");
        Wait(() => ready() && grid.Items.Count < before, "Materials system filter changes visible rows");
        combo.SelectedIndex = 0;
        Wait(() => ready() && grid.Items.Count == before, "All systems restores the grid");
    }

    private static void SearchAndClear(FrameworkElement panel, TextBox search, DataGrid grid, string query)
    {
        var before = grid.Items.Count;
        search.Text = query;
        Wait(() => grid.Items.Count < before, "search");
        Click(Walk<Button>(panel).Single(b => b.IsVisible && Equals(b.ToolTip, "Очистить поиск")));
        Wait(() => grid.Items.Count == before, "clear search");
    }

    private static void ToggleFilter(ToggleButton button, DataGrid grid, Func<bool> ready)
    {
        var before = grid.Items.Count;
        button.IsChecked = true;
        Wait(() => ready() && grid.Items.Count < before, "Missing price filter narrows the rows");
        button.IsChecked = false;
        Wait(() => ready() && grid.Items.Count == before, "Clearing missing price filter restores the rows");
    }

    private static void CheckSummarySortAndViewport(DataGrid grid, Button sortButton, Func<bool> ready)
    {
        var positions = grid.Items.OfType<EstimateView.SummaryRow>().Where(row => row.Kind == "pos").ToArray();
        Require(positions.Length >= 2500, "Large Summary loaded in the actual grid");
        var row = positions[1300];
        var other = positions[1301];
        var scroll = (ScrollViewer)grid.Template.FindName("DG_ScrollViewer", grid);
        var viewport = (ScrollContentPresenter)scroll.Template.FindName("PART_ScrollContentPresenter", scroll);
        double RowY(object item) => ((DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(item))
            .TranslatePoint(new Point(0, 0), viewport).Y;
        grid.ScrollIntoView(row);
        grid.UpdateLayout();
        SelectCell(grid, row);
        var column = grid.CurrentCell.Column;
        grid.SelectedCells.Add(new DataGridCellInfo(other, column));
        grid.UpdateLayout();
        var beforeY = RowY(row);
        var beforeIndex = grid.Items.IndexOf(row);
        Require(scroll.VerticalOffset > 0 && beforeY >= 0 && beforeY < viewport.ActualHeight, "Visible Summary scroll anchor");
        Choose(sortButton, "По названию");
        Wait(ready, "background Summary sort published");
        var sorted = grid.Items.OfType<EstimateView.SummaryRow>().Single(r => r.PositionId == row.PositionId);
        Wait(() => grid.ItemContainerGenerator.ContainerFromItem(sorted) is DataGridRow &&
            Math.Abs(RowY(sorted) - beforeY) <= 2, "restore scrolled Summary anchor");
        Require(grid.Items.IndexOf(sorted) != beforeIndex && ReferenceEquals(grid.CurrentCell.Item, sorted) &&
            grid.SelectedCells.Count == 2 && grid.SelectedCells.All(cell => cell.Column == column) &&
            grid.SelectedCells.Select(cell => ((EstimateView.SummaryRow)cell.Item).PositionId)
                .ToHashSet().SetEquals([row.PositionId, other.PositionId]),
            "Summary sort preserves both selected cells and the current cell across a reorder");
        Console.WriteLine($"PASS Summary anchor: {positions.Length} positions, index {beforeIndex} -> {grid.Items.IndexOf(sorted)}, viewport Y {beforeY:F1} -> {RowY(sorted):F1}.");

        var menu = OpenMenu(sortButton, () => Click(sortButton));
        var lateSort = menu.Items.OfType<MenuItem>().Single(item =>
            item.Header is string header && header.StartsWith("По закупу", StringComparison.Ordinal));
        menu.IsOpen = false;
        var supplier = grid.Columns.Single(c => c.SortMemberPath == "supplier");
        grid.ScrollIntoView(sorted, supplier);
        grid.UpdateLayout();
        grid.CurrentCell = new DataGridCellInfo(sorted, supplier);
        var source = grid.ItemsSource;
        Require(grid.BeginEdit(), "Summary supplier editor started");
        try
        {
            lateSort.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Require(ReferenceEquals(grid.ItemsSource, source) &&
                grid.Items is System.ComponentModel.IEditableCollectionView { IsEditingItem: true },
                "Summary must keep the active editor when a previously opened sort command fires");
        }
        finally
        {
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);
        }
    }

    private static void SelectCell(DataGrid grid, object item)
    {
        grid.CurrentCell = new DataGridCellInfo(item, grid.Columns.First(col => col.Visibility == Visibility.Visible));
        grid.SelectedCells.Clear();
        grid.SelectedCells.Add(grid.CurrentCell);
    }

    internal static void OpenModal<T>(Action open, Action<T> act) where T : Window
    {
        var handled = false;
        var previous = Application.Current.Windows.Cast<Window>().ToHashSet();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<T>().FirstOrDefault(w => w.IsVisible && !previous.Contains(w));
            if (dialog is null) return;
            timer.Stop();
            handled = true;
            act(dialog);
        };
        timer.Start();
        try { open(); Wait(() => handled, "open " + typeof(T).Name); }
        finally { timer.Stop(); }
    }

    internal static void CancelFilePicker(Action open) =>
        UseFilePicker(open, window => PostMessage(window, 0x0111, 2, 0));

    private static void SaveThroughFilePicker(Action open, string path) =>
        UseFilePicker(open, window =>
        {
            nint input = 0;
            EnumChildWindows(window, (child, _) =>
            {
                var name = new StringBuilder(16);
                GetClassName(child, name, name.Capacity);
                if (GetDlgCtrlID(child) != 1001 || name.ToString() != "Edit") return true;
                input = child;
                return false;
            }, 0);
            if (input != 0 && SetWindowText(input, path) && PostMessage(window, 0x0111, 1, 0))
                return true; // WM_COMMAND, IDOK
            PostMessage(window, 0x0111, 2, 0);
            return false;
        });

    private static void UseFilePicker(Action open, Func<nint, bool> submit)
    {
        var handled = false;
        var thread = GetCurrentThreadId();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        timer.Tick += (_, _) => EnumThreadWindows(thread, (window, _) =>
        {
            var className = new StringBuilder(32);
            if (!IsWindowVisible(window) || GetClassName(window, className, className.Capacity) == 0 ||
                className.ToString() != "#32770") return true;
            handled = submit(window);
            timer.Stop();
            return false;
        }, 0);
        timer.Start();
        try { open(); Require(handled, "The Windows file picker accepted the test action"); }
        finally { timer.Stop(); }
    }

    private delegate bool WindowVisitor(nint window, nint state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowVisitor visit, nint state);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window, WindowVisitor visit, nint state);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowText(nint window, string text);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder buffer, int capacity);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    internal static void Choose(Button button, string prefix)
    {
        var menu = OpenMenu(button, () => Click(button));
        var choice = menu.Items.OfType<MenuItem>().First(item => item.IsEnabled && item.Header is string header &&
            header.StartsWith(prefix, StringComparison.Ordinal));
        menu.IsOpen = false;
        choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    internal static ContextMenu OpenMenu(Button button, Action open, FrameworkElement? anchor = null)
    {
        open();
        anchor ??= button;
        Wait(() => ActiveMenu(anchor) is not null, "open menu of " + button.Name);
        return ActiveMenu(anchor)!;
    }

    private static ContextMenu? ActiveMenu(FrameworkElement anchor) =>
        anchor.ContextMenu is { IsOpen: true } menu ? menu :
            PopupElements<ContextMenu>().FirstOrDefault(m => m.IsOpen && ReferenceEquals(m.PlacementTarget, anchor));

    private static IEnumerable<T> PopupElements<T>() where T : FrameworkElement =>
        PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(s => s.RootVisual is not Window and not null).SelectMany(s => Walk<T>(s.RootVisual));

    internal static IEnumerable<T> Walk<T>(DependencyObject root) where T : FrameworkElement
    {
        if (root is T value) yield return value;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Walk<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    internal static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        (T)(root.FindName(name) ?? throw new Exception("Missing " + name));

    private static Button ButtonBy(Window window, string content) =>
        Walk<Button>(window).Single(button => Equals(button.Content, content));

    internal static void Click(ButtonBase button)
    {
        Require(button.IsEnabled && button.IsVisible, "Button available: " + button.Name + " " + button.Content);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    internal static void Wait(Func<bool> ready, string action)
    {
        var time = System.Diagnostics.Stopwatch.StartNew();
        Program.PumpUntil(() => ready() || time.Elapsed > TimeSpan.FromSeconds(8), action);
        Require(ready(), action);
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}

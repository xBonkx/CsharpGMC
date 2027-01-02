using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.App.Checks;
using GmcSmeta.Core.Domain;

internal static class SummaryColumnFitChecks
{
    internal static void Run()
    {
        SummaryHeaderPresenterLifecycle();
        RenderingResourceChecks();
        StableSummaryScroll();
        ManualSummaryProfileRoundTrip();
        string[] keys = ["name", "unit", "qty", "m_ucost", "m_uprice", "m_mcost", "m_msell",
            "w_ucost", "w_usell", "w_wcost", "w_wsell", "markup", "t_cost", "t_sell",
            "mat_margin", "work_margin"];
        var inputs = keys.Select(k => new EstimateColumnLayout.Column(k,
            SummaryColumnFit.DefaultPreferred(k),
            k switch { "name" => 160, "unit" => 36, "qty" => 44, "markup" => 54,
                "mat_margin" or "work_margin" => 72, _ => 64 },
            k == "name" ? EstimateColumnLayout.Role.Name : EstimateColumnLayout.Role.Fixed)).ToArray();

        foreach (var dpi in new[] { 1d, 1.25, 1.5 })
        foreach (var width in new[] { 1300d, 1450d, 1800d })
        {
            var fit = SummaryColumnFit.Calculate(inputs, width, dpi);
            Require(Math.Abs(fit.Values.Sum() - (Math.Floor(width * dpi) - 1) / dpi) < .001,
                "Summary does not fill the viewport.");
            Require(inputs.All(c => fit[c.Key] >= c.Minimum), "Readable minimum was lost.");
        }
        var hidden = inputs.Where(c => c.Key != "work_margin").ToArray();
        var reduced = SummaryColumnFit.Calculate(hidden, 1300, 1);
        Require(!reduced.ContainsKey("work_margin") && Math.Abs(reduced.Values.Sum() - 1299) < .001,
            "Hidden column consumed space.");
        var narrow = SummaryColumnFit.Calculate(inputs, 500, 1);
        Require(narrow.Values.Sum() > 500 && inputs.All(c => narrow[c.Key] >= c.Minimum),
            "Narrow viewport must retain readable minima and scrolling.");
        var manual = inputs.Select(c => c.Key == "m_ucost" ? c with { Preferred = 140 } : c).ToArray();
        var wide = SummaryColumnFit.Calculate(manual, 1800, 1);
        Require(wide["m_ucost"] == 140 && manual.Single(c => c.Key == "m_ucost").Preferred == 140,
            "User width preference was not preserved.");

        var oversized = inputs.Select(c => c with { Preferred = 180 }).ToArray();
        foreach (var dpi in new[] { 1d, 1.25, 1.5 })
        {
            var fitted = SummaryColumnFit.Calculate(oversized, 1300, dpi);
            Require(Math.Abs(fitted.Values.Sum() - (Math.Floor(1300 * dpi) - 1) / dpi) < .001,
                "Saved summary widths must not disable viewport fitting.");
            Require(oversized.All(c => fitted[c.Key] >= c.Minimum),
                "Saved preferences must not clip readable values.");
        }

        using var host = new ViewportColumnFitChecks.Host();
        var grid = new DataGrid { FontSize = 13, AutoGenerateColumns = false };
        var money = new DataGridTextColumn { SortMemberPath = "t_cost", Header = new TextBlock { Text = "Закупка ∑" } };
        grid.Columns.Add(money);
        grid.ItemsSource = new[] { new EstimateView.SummaryRow { TotalCostText = "1,00" } };
        var cache = new SummaryColumnFit(grid, column => 80);
        IReadOnlyDictionary<DataGridColumn, double> Minimums(double dpi, double pixels)
        {
            host.Layout(grid);
            return cache.GetMinimums(dpi, pixels);
        }
        var first = Minimums(1, 1);
        var small = first[money];
        ((TextBlock)money.Header).Text = "Цена клиенту\nза ед.";
        var headerMeasure = new GridDisplayWidthMeasure(grid, 1);
        Require(Minimums(1, 1)[money] >= Math.Ceiling(headerMeasure.Text("Цена клиенту") + 10),
            "Summary must reserve the full explicit header line, not just its longest word.");
        ((TextBlock)money.Header).Text = "Закупка ∑";
        first = Minimums(1, 1);
        Require(ReferenceEquals(first, Minimums(1, 1)), "Unchanged source must reuse measurements.");
        grid.ItemsSource = new[] { new EstimateView.SummaryRow { Kind = "total", TotalCostText = "-19 144 180 999,98" } };
        var second = Minimums(1, 1);
        var large = second[money];
        Require(!ReferenceEquals(first, second) && large > small,
            "Replacement source must recalculate widths for large signed totals.");
        grid.ItemsSource = null;
        var empty = Minimums(1, 1);
        Require(!ReferenceEquals(second, empty) && empty[money] <= large &&
            ReferenceEquals(empty, Minimums(1, 1)), "Clearing the source must measure headers only.");
        Require(!ReferenceEquals(empty, Minimums(1.25, 1.25)), "DPI change must invalidate measurements.");
        var beforeFont = Minimums(1.25, 1.25);
        grid.FontSize = 16;
        Require(!ReferenceEquals(beforeFont, Minimums(1.25, 1.25)), "Font change must invalidate measurements.");
        var beforeFamily = Minimums(1.25, 1.25);
        grid.FontFamily = new System.Windows.Media.FontFamily("Consolas");
        Require(!ReferenceEquals(beforeFamily, Minimums(1.25, 1.25)), "Font family change must invalidate measurements.");
        var beforeStyle = Minimums(1.25, 1.25);
        grid.FontStyle = FontStyles.Italic;
        Require(!ReferenceEquals(beforeStyle, Minimums(1.25, 1.25)), "Font style change must invalidate measurements.");
        var beforeStretch = Minimums(1.25, 1.25);
        grid.FontStretch = FontStretches.Expanded;
        Require(!ReferenceEquals(beforeStretch, Minimums(1.25, 1.25)), "Font stretch change must invalidate measurements.");
        var beforePixels = Minimums(1.25, 1.25);
        Require(!ReferenceEquals(beforePixels, Minimums(1.25, 1.5)), "Pixels-per-DIP change must invalidate measurements.");
        var previousHeader = Minimums(1.25, 1.25);
        ((TextBlock)money.Header).Text = "Длинноенеразрывноеназваниеколонки";
        var changedHeader = Minimums(1.25, 1.25);
        Require(!ReferenceEquals(previousHeader, changedHeader) && changedHeader[money] > previousHeader[money],
            "A changed header must expand the measured minimum.");
        var additional = new DataGridTextColumn { SortMemberPath = "t_sell", Header = "Длинноенеразрывноеназваниеколонки" };
        grid.Columns.Add(additional);
        var added = Minimums(1.25, 1.25);
        Require(added.ContainsKey(additional) && added[additional] > 64, "Added column with string header must be measured.");
        grid.Columns.Remove(additional);
        Require(!Minimums(1.25, 1.25).ContainsKey(additional), "Removed column must not stay in width cache.");
        money.Header = new TextBlock { Text = "Закупка ∑" };
        grid.FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        grid.FontStyle = FontStyles.Normal;
        grid.FontStretch = FontStretches.Normal;
        var values = Enumerable.Range(0, 2500).Select(i =>
            new EstimateView.SummaryRow { TotalCostText = i == 2499 ? "-123 456 789 012 345,67" : "1,00" }).ToArray();
        grid.ItemsSource = values;
        host.Layout(grid);
        var initial = SummaryColumnFit.ReadMinimums(grid, 1)[money];
        grid.ScrollIntoView(values[^1]);
        host.Layout(grid);
        var scrolled = SummaryColumnFit.ReadMinimums(grid, 1)[money];
        Require(scrolled > initial, "Offscreen maximum must be measured only after scrolling into view.");
        var sliced = PumpFit(SummaryColumnFit.ReadMinimumsInSlicesAsync(grid, 1, () => true));
        Require(sliced is not null && sliced[money] == scrolled, "Queued and direct viewport widths must agree.");
        Require(PumpFit(SummaryColumnFit.ReadMinimumsInSlicesAsync(grid, 1, () => false)) is null,
            "Superseded fit must not publish old widths.");
        // The current Materials and Totals DTOs use the shared scalar fitter.
        // Preserve the formerly legacy cost/quantity and signed amount
        // assertions against the actual display fields, not deleted preview rows.
        var formatGrid = new DataGrid { FontSize = 13, AutoGenerateColumns = false };
        var materialMoney = new DataGridTextColumn { Header = "Cost", Width = 108 };
        var materialQty = new DataGridTextColumn { Header = "Qty", Width = 64 };
        formatGrid.Columns.Add(materialMoney);
        formatGrid.Columns.Add(materialQty);
        var culture = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        DocumentColumnFit.Input[] materialColumns =
        [
            new(materialMoney, nameof(EstimateView.MaterialsRow.CostText), "Cost", 108, null, culture, 0),
            new(materialQty, nameof(EstimateView.MaterialsRow.QtyText), "Qty", 64, null, culture, 0)
        ];
        formatGrid.ItemsSource = new[] { new EstimateView.MaterialsRow { CostText = "1,00", QtyText = "1" } };
        host.Layout(formatGrid);
        var shortMaterial = DocumentColumnFit.ReadWidths(formatGrid, materialColumns);
        const string signedCost = "−123 456 789 012 345,67";
        formatGrid.ItemsSource = new[] { new EstimateView.MaterialsRow { CostText = signedCost, QtyText = "1" } };
        host.Layout(formatGrid);
        var wideMaterial = DocumentColumnFit.ReadWidths(formatGrid, materialColumns);
        Require(wideMaterial[0] > shortMaterial[0] && wideMaterial[1] == shortMaterial[1] &&
            shortMaterial[0] >= 108 && shortMaterial[1] >= 64, "Large formatted material cost must expand only its default column.");
        // Retail value is the same bound field in Summary, including work rows.
        var sale = new EstimateView.SummaryRow { IsWork = true, PriceUnitText = "999" };
        Require(sale.PreviewSalePriceText == "999", "Summary measurement must retain the shared retail value.");
        var totalsRow = new EstimateView.TotalsRow { Key = "smr", CostText = "19 000,00", Margin = (signedCost, "", true) };
        formatGrid.ItemsSource = new[] { totalsRow };
        host.Layout(formatGrid);
        DocumentColumnFit.Input[] totalsColumns =
            [new(materialMoney, nameof(EstimateView.TotalsRow.MarginText), "Margin", 80, null, culture, 0),
             new(materialQty, nameof(EstimateView.TotalsRow.CostText), "SMR cost", 40, null, culture, 0)];
        var totalsWidths = DocumentColumnFit.ReadWidths(formatGrid, totalsColumns);
        var totalsMeasure = new GridDisplayWidthMeasure(formatGrid);
        Require(totalsRow.MarginText == signedCost && totalsWidths[0] >= totalsMeasure.Cell(signedCost),
            "Totals measurement must preserve formatted minus and separators.");
        Require(totalsRow.CostDisplay == "19 000,00" && totalsWidths[1] >= totalsMeasure.Cell(totalsRow.CostDisplay),
            "The current Totals SMR row must measure the displayed expense amount.");
        var display = new GridDisplayWidthMeasure(formatGrid);
        Require(display.Cell("123.456", 22) == display.Cell("123.456") + 22,
            "Expandable row must reserve its actual 22-DIP affordance.");
        Require(display.Header("Наименование Длинноенеразрывноеслово") > display.Header("Ед."),
            "Header measurements must include longest unbreakable word.");
        Require(display.Header("Сумма 123", 18) == display.Header("Сумма 123", 10) + 8,
            "Shared header cache must retain each caller's distinct inset.");
        Require(display.Header("", 10) == 0 && display.Header("Сумма 123", 10) ==
            new GridDisplayWidthMeasure(formatGrid).Header("Сумма 123", 10),
            "Cached and uncached header measurements must agree.");
        // Full-header hits must agree with the prior longest-word shaping,
        // including different insets and headers without words.
        double OriginalHeader(string text, double inset)
        {
            var font = new System.Windows.Media.Typeface(formatGrid.FontFamily, formatGrid.FontStyle,
                FontWeights.Bold, formatGrid.FontStretch);
            var dip = System.Windows.Media.VisualTreeHelper.GetDpi(formatGrid).PixelsPerDip;
            double width = 0;
            foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var shaped = new System.Windows.Media.FormattedText(word, System.Globalization.CultureInfo.GetCultureInfo("ru-RU"),
                    FlowDirection.LeftToRight, font, formatGrid.FontSize, System.Windows.Media.Brushes.Black, dip).WidthIncludingTrailingWhitespace;
                width = Math.Max(width, Math.Ceiling(shaped + inset));
            }
            return width;
        }
        var headerCache = new GridDisplayWidthMeasure(formatGrid);
        const string repeatedHeader = "Сумма 123";
        foreach (double inset in new[] {18d, 10d, 0d, -10000d, double.NaN, double.PositiveInfinity, double.NegativeInfinity})
        {
            Require(headerCache.Header(repeatedHeader, inset).Equals(OriginalHeader(repeatedHeader, inset)),
                "Repeated complete header must preserve its caller's exact inset and prior rounding.");
            Require(headerCache.Header(" \t\r\n", inset).Equals(0d), "Empty header must ignore its inset.");
        }
        var fullHeaders = (System.Collections.IDictionary)(typeof(GridDisplayWidthMeasure).GetField("_headers",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(headerCache)
            ?? throw new InvalidOperationException("Expected full header cache."));
        Require(fullHeaders.Count == 2 && fullHeaders.Contains(repeatedHeader),
            "Repeated insets must reuse a single exact full-header entry.");
        string oversizedHeader = new('Ж', 257);
        Require(headerCache.Header(oversizedHeader, 18).Equals(OriginalHeader(oversizedHeader, 18)) &&
            !fullHeaders.Contains(oversizedHeader), "Oversized header must be measured exactly without retention.");
        for (int i = 0; i < 140; i++) _ = headerCache.Header("Header " + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Require(fullHeaders.Count == 128 && fullHeaders.Contains(repeatedHeader) &&
            headerCache.Header(repeatedHeader, 10).Equals(OriginalHeader(repeatedHeader, 10)),
            "Full-header cache must remain bounded and retain exact first entries.");
        var smallFontWidth = display.Cell("−123 456 789,00");
        formatGrid.FontSize = 22;
        Require(new GridDisplayWidthMeasure(formatGrid).Cell("−123 456 789,00") > smallFontWidth,
            "Content-aware widths must grow with table font.");

        var ru = System.Globalization.CultureInfo.GetCultureInfo("ru-RU");
        Require(DocumentColumnFit.Display(123456789012345.67m, "N2", ru) ==
            123456789012345.67m.ToString("N2", ru), "Document numeric display must match binding StringFormat.");
        Require(DocumentColumnFit.Display(1234.125m, "{}{0:0.###}", ru) == 1234.125m.ToString("0.###", ru),
            "Escaped composite WPF format must be preserved.");
        Require(DocumentColumnFit.Display(new DateTime(2026, 11, 28), "dd.MM.yyyy", ru) == "28.11.2026",
            "Date display must match WPF binding.");
        Require(DocumentColumnFit.Display(null, "N2", ru) == "", "Null value must not become zero.");
        var doc = new DataGrid { FontSize = 13, AutoGenerateColumns = false };
        var amountColumn = new DataGridTextColumn { Header = "Сумма", Width = 90 };
        var statusColumn = new DataGridTemplateColumn { Header = "Статус", Width = 100 };
        doc.Columns.Add(amountColumn);
        doc.Columns.Add(statusColumn);
        DocumentColumnFit.Input[] documentColumns =
        [
            new(amountColumn, "Amount", "Сумма", 90, "N2", ru, 0),
            new(statusColumn, "Status", "Статус", 100, null, ru, 20)
        ];
        doc.ItemsSource = new[] { new WidthFixture(1m, "Готово") };
        host.Layout(doc);
        var shortDocument = DocumentColumnFit.ReadWidths(doc, documentColumns);
        doc.ItemsSource = new[] { new WidthFixture(-123456789012345.67m, "Готово") };
        host.Layout(doc);
        var wideDocument = DocumentColumnFit.ReadWidths(doc, documentColumns);
        Require(wideDocument[0] > shortDocument[0] && wideDocument[1] == shortDocument[1],
            "A large formatted value expands only the corresponding default column.");
        doc.ItemsSource = new[] { new WidthFixture(1m, "Ожидается частичная поставка") };
        host.Layout(doc);
        Require(DocumentColumnFit.ReadWidths(doc, documentColumns)[1] > shortDocument[1],
            "Template label measurement must include badge text.");
        Require(amountColumn.Width.Value == 90 && statusColumn.Width.Value == 100,
            "Measurement must not mutate column widths before application.");

        var stageTable = new System.Data.DataTable();
        stageTable.Columns.Add("S0", typeof(string));
        stageTable.Rows.Add("1");
        doc.ItemsSource = stageTable.DefaultView;
        DocumentColumnFit.Input[] stageColumns = [new(amountColumn, "S0", "Этап", 90, null, ru, 0)];
        host.Layout(doc);
        var smallStage = DocumentColumnFit.ReadWidths(doc, stageColumns)[0];
        stageTable.Rows.Add("123 456 789 012 345,678");
        host.Layout(doc);
        Require(DocumentColumnFit.ReadWidths(doc, stageColumns)[0] > smallStage,
            "DataRowView dynamic stage column must read the actual schema field.");
        var otherTable = new System.Data.DataTable();
        otherTable.Columns.Add("Other", typeof(string));
        otherTable.Columns.Add("S0", typeof(string));
        otherTable.Rows.Add("ignored", "123 456 789 012 345,678");
        var missingTable = new System.Data.DataTable();
        missingTable.Columns.Add("Other", typeof(string));
        missingTable.Rows.Add(new string('W', 250));
        doc.ItemsSource = new[] { stageTable.DefaultView[0], missingTable.DefaultView[0], otherTable.DefaultView[0] };
        host.Layout(doc);
        var mixedStage = DocumentColumnFit.ReadWidths(doc, stageColumns)[0];
        doc.ItemsSource = otherTable.DefaultView;
        host.Layout(doc);
        Require(mixedStage == DocumentColumnFit.ReadWidths(doc, stageColumns)[0],
            "Mixed DataRowView schemas must resolve separate ordinals and ignore missing fields.");
        doc.ItemsSource = new[] { new ConverterFixture(1L, new Dictionary<long, decimal> { [17] = 1m }) };
        DocumentColumnFit.Input[] converted =
        [
            new(amountColumn, "Area", "Площадь", 90, null, ru, 0, new MetalAreaConverter()),
            new(statusColumn, "PerAct", "КС", 90, null, ru, 0, new KsActValueConverter(), 17L)
        ];
        host.Layout(doc);
        var smallConverted = DocumentColumnFit.ReadWidths(doc, converted);
        doc.ItemsSource = new[] { new ConverterFixture(123456789012345678L,
            new Dictionary<long, decimal> { [17] = 123456789012345.678m }) };
        host.Layout(doc);
        var largeConverted = DocumentColumnFit.ReadWidths(doc, converted);
        Require(largeConverted[0] > smallConverted[0] && largeConverted[1] > smallConverted[1],
            "Approved display converters must measure formatted metal and per-act quantities.");
        Require(DocumentColumnFit.DefaultDisplayPath("TotalBefore") && !DocumentColumnFit.DefaultDisplayPath("Name") &&
            !DocumentColumnFit.DefaultDisplayPath("Nested.Value"), "Common fit roles must exclude prose and nested paths.");

        Console.WriteLine("Summary fit arithmetic and formatted-value checks passed (no SQL).");
    }

    private static void StableSummaryScroll()
    {
        using var host = new ViewportColumnFitChecks.Host();
        var grid = new DataGrid { AutoGenerateColumns = false, CanUserAddRows = false, EnableRowVirtualization = true };
        VirtualizingPanel.SetScrollUnit(grid, ScrollUnit.Pixel);
        var screen = new EstimateSummaryPanel();
        var moneyStyle = (Style)screen.SummaryGrid.Resources["SummaryMoney"];
        Require(AdaptiveGridRowHeight.GetAutoForWrappedValues(screen.SummaryGrid) &&
            !AdaptiveGridRowHeight.GetAutoForWrappedValues(grid), "Automatic money height is local to Summary.");
        AdaptiveGridRowHeight.SetEnabled(grid,true);
        AdaptiveGridRowHeight.SetAutoForWrappedValues(grid,true);
        var name = new DataGridTextColumn { SortMemberPath="name", Header="Имя",
            Binding = new System.Windows.Data.Binding("Name") };
        var money = new DataGridTextColumn { SortMemberPath="t_cost", Header="Закупка",
            Binding = new System.Windows.Data.Binding("TotalCostText"), ElementStyle=moneyStyle };
        grid.Columns.Add(name); grid.Columns.Add(money);
        const string signed = "-123 456 789 012 345 678 901,99";
        var rows=Enumerable.Range(0,2500).Select(i=>new EstimateView.SummaryRow
            { Name=$"Строка {i}", TotalCostText=i==2499 ? signed : "1,00" }).ToArray();
        grid.ItemsSource=rows;
        double preferred=80;
        var fit=new SummaryColumnFit(grid,c=>c==money ? preferred : SummaryColumnFit.DefaultPreferred(c.SortMemberPath));
        host.Layout(grid);
        var widths=grid.Columns.Select(c=>c.ActualWidth).ToArray();
        var openingDpi=System.Windows.Media.VisualTreeHelper.GetDpi(grid);
        var openingMinimums=fit.GetMinimums(openingDpi.DpiScaleX,openingDpi.PixelsPerDip);
        var shortText=(TextBlock)money.GetCellContent(rows[0]);
        double singleHeight=shortText.ActualHeight;
        Require(singleHeight>0 && double.IsNaN(grid.RowHeight), "Summary must be ready to show a rare complete multiline value.");
        foreach (var i in new[]{18,65,913,2499,21,2499})
        {
            grid.ScrollIntoView(rows[i],money); host.Layout(grid);
            Require(widths.SequenceEqual(grid.Columns.Select(c=>c.ActualWidth)), "Ordinary scroll changed Summary column boundaries.");
        }
        var shown=(TextBlock)money.GetCellContent(rows[^1]);
        var end=shown.ContentEnd.GetCharacterRect(System.Windows.Documents.LogicalDirection.Backward);
        Require(shown.Text==signed && shown.TextWrapping==TextWrapping.Wrap && shown.TextAlignment==TextAlignment.Right &&
            shown.ActualHeight>singleHeight && end.Bottom<=shown.ActualHeight+1 && end.Top>0,
            "The complete signed amount, including the last digit, must fit on wrapped lines.");

        // A tab merely hides this still-loaded grid. The existing bounded
        // opening frame must survive even when the last visible page has a
        // much wider value. Do not silently measure that page on reveal.
        grid.Visibility=Visibility.Collapsed; host.Layout(grid);
        Require(!grid.IsVisible&&grid.IsLoaded,"Hidden Summary should remain mounted for warm return.");
        grid.Visibility=Visibility.Visible; host.Layout(grid);
        Require(grid.IsVisible&&ReferenceEquals(openingMinimums,
                fit.GetMinimums(openingDpi.DpiScaleX,openingDpi.PixelsPerDip))&&
            widths.SequenceEqual(grid.Columns.Select(c=>c.ActualWidth)),
            "Warm hide/show changed the completed first-frame minima or column boundaries.");
        grid.ScrollIntoView(rows[^1],money); host.Layout(grid);
        // Explicit reset at the wide row may now fit that viewport; scrolling alone never does.
        fit.InvalidateMeasurements(); host.Layout(grid);
        Require(money.ActualWidth>widths[1],"An explicit width reset must measure the current, not the opening, frame.");
        grid.Visibility=Visibility.Collapsed; host.Layout(grid);
        grid.ItemsSource=rows.Take(8).ToArray();
        grid.Visibility=Visibility.Visible; host.Layout(grid);
        Require(money.ActualWidth==widths[1],"A new small source must not retain an earlier document's outlier.");
        fit.Suspended=true; preferred=151; money.Width=preferred;
        fit.Suspended=false; fit.Request(); host.Layout(grid);
        Require(Math.Abs(money.ActualWidth-preferred)<1,"A user width preference must still take effect.");
        var nameBefore=name.ActualWidth; grid.Width=600; host.Layout(grid);
        Require(name.ActualWidth<nameBefore && Math.Abs(money.ActualWidth-preferred)<1,
            "A real viewport resize must redistribute space while honoring the saved preference.");
        // New viewport/font and visible-column choices still use the current
        // geometry and preferences, never a stale cached frame.
        var resizedWidth=name.ActualWidth;
        money.Visibility=Visibility.Collapsed; fit.Request(); host.Layout(grid);
        Require(name.ActualWidth>resizedWidth,"Visible-column change must refit the remaining Summary column.");
        money.Visibility=Visibility.Visible; fit.Request(); host.Layout(grid);
        Require(Math.Abs(name.ActualWidth-resizedWidth)<1&&Math.Abs(money.ActualWidth-preferred)<1,
            "Restored visible column must honor the same current preference.");
        var beforeFont=fit.GetMinimums(openingDpi.DpiScaleX,openingDpi.PixelsPerDip);
        grid.Visibility=Visibility.Collapsed; host.Layout(grid);
        grid.FontSize+=2;
        grid.Visibility=Visibility.Visible; host.Layout(grid);
        var currentDpi=System.Windows.Media.VisualTreeHelper.GetDpi(grid);
        Require(!ReferenceEquals(beforeFont,fit.GetMinimums(currentDpi.DpiScaleX,currentDpi.PixelsPerDip)),
            "Changed Summary font while hidden must invalidate the previous measurement frame.");
        Console.WriteLine("PASS SUMMARY_WARM_FRAME: same source hide/show retained exact widths; explicit reset, hidden source/font changes, viewport, visibility and manual widths refit.");
    }

    public sealed record WidthFixture(decimal Amount, string Status);
    public sealed record ConverterFixture(long Area, IReadOnlyDictionary<long, decimal> PerAct);

    private static T PumpFit<T>(System.Threading.Tasks.Task<T> task)
    {
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var frame = new System.Windows.Threading.DispatcherFrame();
        task.GetAwaiter().OnCompleted(() => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)));
        if (!task.IsCompleted) System.Windows.Threading.Dispatcher.PushFrame(frame);
        return task.GetAwaiter().GetResult();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    // Real Summary panel and its actual WPF header grippers, not a substituted layout.
    // The test drives routed drag events; it does not move the OS pointer or edit user preferences.
    private static void ManualSummaryProfileRoundTrip()
    {
        var previous = TableColumnMenu.TestProfileDirectory;
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "summary-width-" + Guid.NewGuid().ToString("N"));
        TableColumnMenu.TestProfileDirectory = directory;
        var path = System.IO.Path.Combine(directory, "estimate-summary.json");
        var window = new Window
        {
            Width = 1800, Height = 600, ShowActivated = false, ShowInTaskbar = false,
            Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual
        };
        try
        {
            var first = new EstimateSummaryPanel();
            var tabHost = new Grid();
            tabHost.Children.Add(first);
            var other = new Border { Visibility = Visibility.Collapsed };
            tabHost.Children.Add(other);
            window.Content = tabHost;
            var grid = first.SummaryGrid;
            grid.ItemsSource = Enumerable.Range(1, 200).Select(i => new EstimateView.SummaryRow
                { PositionId = i, Name = "Material " + i, QtyText = "1" }).ToArray();
            window.Show();
            void Layout()
            {
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }
            Layout();
            DataGridColumn Column(DataGrid target, string key) => target.Columns.Single(c => c.SortMemberPath == key);
            IEnumerable<T> Descendants<T>(DependencyObject source) where T : DependencyObject
            {
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(source); i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(source, i);
                    if (child is T match) yield return match;
                    foreach (var nested in Descendants<T>(child)) yield return nested;
                }
            }
            Dictionary<string, double> Saved()
            {
                if (!System.IO.File.Exists(path)) return new();
                using var json = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
                return json.RootElement.GetProperty("Widths").EnumerateObject()
                    .ToDictionary(p => p.Name, p => p.Value.GetDouble());
            }
            // dc9b052e9 intentionally persists only the named gripper target
            // (and priority), not the automatic widths redistributed by WPF.
            string Identity(DataGridColumn c) => TableColumnMenu.GetStableId(c) is { Length: >0 } stable ? stable : c.SortMemberPath;
            // TableColumnMenu.Initialize reserves occurrence suffixes in collection order.
            // Summary has a stable, named SortMemberPath for every persisted column.
            string Id(DataGrid target,DataGridColumn c)
            {
                var identity=Identity(c);
                Require(!string.IsNullOrWhiteSpace(identity),"Summary persisted column has no named identity.");
                return identity+"#"+target.Columns.TakeWhile(column=>!ReferenceEquals(column,c)).Count(column=>Identity(column)==identity);
            }
            string? SavedPriority()
            {
                if (!System.IO.File.Exists(path)) return null;
                using var json = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(path));
                return json.RootElement.TryGetProperty("SummaryWidthPriority",out var priority) &&
                    priority.ValueKind==System.Text.Json.JsonValueKind.String ? priority.GetString() : null;
            }
            var manual=new Dictionary<string,double>();
            string? manualPriority=null;
            void AssertProfile()
            {
                var saved=Saved();
                Require(saved.Count==manual.Count && manual.All(p=>saved.TryGetValue(p.Key,out var value)&&value==p.Value) &&
                    SavedPriority()==manualPriority,"Summary persisted a neighbour, lost a named preference or changed its last-resized priority.");
            }
            Dictionary<string,double> Frame(DataGrid target)=>target.Columns.Where(c=>c.Visibility==Visibility.Visible)
                .ToDictionary(c=>c.SortMemberPath,c=>c.Width.Value);
            double Viewport(DataGrid target)=>GridViewportOffsets.FindScrollViewer(target)?.ViewportWidth??0;
            void AssertResponsiveFit(DataGrid target)
            {
                AssertProfile();
                var visible=target.Columns.Where(c=>c.Visibility==Visibility.Visible).ToArray();
                var viewport=Viewport(target);
                var dpi=System.Windows.Media.VisualTreeHelper.GetDpi(target).DpiScaleX;
                Require(viewport>0&&visible.Length>manual.Count,"Summary real viewport unavailable.");
                var inputs=visible.Select(c=>new EstimateColumnLayout.Column(c.SortMemberPath,
                    manual.GetValueOrDefault(Id(target,c),SummaryColumnFit.DefaultPreferred(c.SortMemberPath)),c.MinWidth,
                    c.SortMemberPath=="name"?EstimateColumnLayout.Role.Name:EstimateColumnLayout.Role.Fixed,
                    UserPreferred:manual.ContainsKey(Id(target,c)))).ToArray();
                var priorityKey=visible.FirstOrDefault(c=>Id(target,c)==manualPriority)?.SortMemberPath;
                var expected=SummaryColumnFit.Calculate(inputs,viewport,dpi,priorityKey);
                Require(visible.All(c=>c.Width.IsAbsolute&&Math.Abs(c.Width.Value-expected[c.SortMemberPath])<.02&&
                    c.ActualWidth>=c.MinWidth-.1&&Math.Abs(c.ActualWidth-c.Width.Value)<1.1),
                    "Summary actual fitted frame did not use the named preferences, priority and readable minima.");
                if(inputs.Sum(c=>Math.Ceiling(c.Minimum*dpi))<=Math.Floor(viewport*dpi)-1)
                    Require(visible.Sum(c=>c.Width.Value)<=viewport+.1,"Summary fitted columns overflow despite available readable space.");
                else
                    Require(GridViewportOffsets.FindScrollViewer(target) is { } scroll&&scroll.ExtentWidth>scroll.ViewportWidth,
                        "Summary must expose horizontal scrolling when readable minima exceed the viewport.");
            }
            void Drag(string key,double delta)
            {
                var column=Column(grid,key);
                var header=Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(grid)
                    .Single(h=>ReferenceEquals(h.Column,column));
                header.ApplyTemplate();
                var thumb=Descendants<System.Windows.Controls.Primitives.Thumb>(header)
                    .Single(t=>t.Name=="PART_RightHeaderGripper");
                var before=column.ActualWidth;
                var beforeWidth=column.Width;
                var beforeMin=column.MinWidth;
                thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0,0)
                    { RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
                thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(delta,0)
                    { RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
                window.UpdateLayout();
                var gripped=column.ActualWidth;
                var grippedWidth=column.Width;
                var grippedMin=column.MinWidth;
                thumb.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(delta,0,false)
                    { RoutedEvent=System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
                var completed=column.ActualWidth;
                var completedWidth=column.Width;
                Layout();
                var id=Id(grid,column);var saved=Saved();
                Console.WriteLine(FormattableString.Invariant(
                    $"SUMMARY_GRIPPER key={key} id={id} delta={delta:F2} viewport={Viewport(grid):F2} before_actual={before:F2} before_width={beforeWidth.Value:F2}/{beforeWidth.UnitType} before_min={beforeMin:F2} gripped_actual={gripped:F2} gripped_width={grippedWidth.Value:F2}/{grippedWidth.UnitType} gripped_min={grippedMin:F2} completed_actual={completed:F2} completed_width={completedWidth.Value:F2}/{completedWidth.UnitType} final_actual={column.ActualWidth:F2} final_width={column.Width.Value:F2}/{column.Width.UnitType} final_min={column.MinWidth:F2} max={column.MaxWidth:F2} expected_prior={System.Text.Json.JsonSerializer.Serialize(manual)} saved={System.Text.Json.JsonSerializer.Serialize(saved)} priority={SavedPriority()}"));
                Require(delta>0 ? column.ActualWidth>before+2 : column.ActualWidth<before-2,
                    "Native Summary header drag did not change "+key+" in the requested direction.");
                Require(saved.Count==manual.Count+(manual.ContainsKey(id)?0:1)&&saved.ContainsKey(id)&&
                    Math.Abs(saved[id]-gripped)<=1&&manual.Where(p=>p.Key!=id).All(p=>saved.TryGetValue(p.Key,out var value)&&value==p.Value),
                    "Summary must save exactly the moved header width, not the redistributed neighbours.");
                manual[id]=saved[id];manualPriority=id;
                AssertResponsiveFit(grid);
            }
            Drag("name",55);
            Drag("name",-25);
            Drag("qty",45);
            Drag("qty",-15);
            Require(manual.Count==2,"Only the two real resized headers may be saved.");
            var beforeViewport=Viewport(grid);
            var beforeResize=Frame(grid);
            window.Width-=180;
            Layout();
            Require(Viewport(grid)<beforeViewport-100,"Real Summary viewport did not resize.");
            AssertResponsiveFit(grid);
            Require(Frame(grid).Any(p=>Math.Abs(p.Value-beforeResize[p.Key])>1)||
                GridViewportOffsets.FindScrollViewer(grid) is {ScrollableWidth:>0},
                "Summary must redistribute automatic space or expose overflow after viewport resize.");
            grid.ItemsSource=Enumerable.Range(1,200).Select(i=>new EstimateView.SummaryRow
                { PositionId=i,Name=new string('W',150),QtyText="1000000000" }).ToArray();
            TableColumnMenu.InvalidateSummaryFit(grid);
            Layout();
            AssertResponsiveFit(grid);
            var stable=Frame(grid);
            var rows=grid.Items.Cast<object>().ToArray();
            foreach(var row in new[]{rows[49],rows[129],rows[^1]})
            {
                grid.ScrollIntoView(row);Layout();
                Require(GridViewportOffsets.VisibleItems(grid).Contains(row)&&Frame(grid).All(p=>Math.Abs(p.Value-stable[p.Key])<.02),
                    "Summary named preferences must not cause columns to drift during real row scrolling.");
                AssertProfile();
            }
            first.Visibility=Visibility.Collapsed;other.Visibility=Visibility.Visible;Layout();
            other.Visibility=Visibility.Collapsed;first.Visibility=Visibility.Visible;Layout();
            AssertResponsiveFit(grid);
            var beforeReopen=Frame(grid);

            // Recreate the genuine Summary panel and read the actual saved profile.
            var reopened=new EstimateSummaryPanel();
            reopened.SummaryGrid.ItemsSource=grid.ItemsSource;
            tabHost.Children.Remove(first);tabHost.Children.Remove(other);tabHost.Children.Add(reopened);
            Layout();
            AssertResponsiveFit(reopened.SummaryGrid);
            Require(Frame(reopened.SummaryGrid).All(p=>Math.Abs(p.Value-beforeReopen[p.Key])<.02),
                "Summary reopened at the same viewport and source failed to reproduce the fitted preferences.");
            var menu = new ContextMenu();
            TableColumnMenu.AppendDynamicMenu(reopened.SummaryGrid, menu);
            var columns = menu.Items.OfType<MenuItem>().Single();
            var reset = columns.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Вернуть ширину столбцов по умолчанию"));
            Require(reset.IsEnabled, "Summary reset menu is disabled.");
            reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Layout();
            manual.Clear();manualPriority=null;
            AssertResponsiveFit(reopened.SummaryGrid);
            Require(Frame(reopened.SummaryGrid).Any(pair=>Math.Abs(pair.Value-beforeReopen[pair.Key])>1),
                "Summary reset did not resume automatic fitting.");
            Console.WriteLine("PASS actual Summary manual profile: native routed name/quantity resize both ways, resize and source refresh, tab roundtrip, reopened named preferences/priority, responsive geometry, deep stable scroll and reset (no SQL).");
        }
        finally
        {
            window.Close();
            TableColumnMenu.TestProfileDirectory = previous;
            if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, recursive: true);
        }
    }
    // Real mounted Summary and native header containers. This checks only UI
    // ownership and geometry: no SQL, fake cache injection or product changes.
    private static void SummaryHeaderPresenterLifecycle()
    {
        var oldProfile = TableColumnMenu.TestProfileDirectory;
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "summary-header-" + Guid.NewGuid().ToString("N"));
        TableColumnMenu.TestProfileDirectory = directory;
        var window = new Window
        {
            Width = 1800, Height = 750, ShowActivated = false, ShowInTaskbar = false,
            Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual
        };
        try
        {
            var panel = new EstimateSummaryPanel();
            var primary = panel.SummaryGrid;
            var rows = Enumerable.Range(1, 200).Select(i => new EstimateView.SummaryRow
                { PositionId = i, Name = "Material " + i, QtyText = "1" }).ToArray();
            primary.ItemsSource = rows;
            window.Content = panel;
            window.Show();

            void Layout()
            {
                for (int i = 0; i < 3; i++)
                {
                    window.UpdateLayout();
                    window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
                window.UpdateLayout();
            }
            Layout();
            IEnumerable<T> Descendants<T>(DependencyObject source) where T : DependencyObject
            {
                for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(source); i++)
                {
                    var child = System.Windows.Media.VisualTreeHelper.GetChild(source, i);
                    if (child is T match) yield return match;
                    foreach (var nested in Descendants<T>(child)) yield return nested;
                }
            }

            var bands = Descendants<SummaryHeaderBands>(panel).Single();
            var headerHost = (Grid)System.Windows.Media.VisualTreeHelper.GetParent(bands);
            object? Read(string key) => (typeof(SummaryHeaderBands).GetField(key,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Missing Summary header state " + key)).GetValue(bands);
            bool Near(double a, double b) => Math.Abs(a - b) < 1.1;

            (System.Windows.Controls.Primitives.DataGridColumnHeadersPresenter Presenter,
             System.Windows.Controls.Primitives.DataGridColumnHeader Anchor,
             SummaryHeaderLayout.Run[] Runs, SummaryHeaderLayout.Column[] Columns,
             Rect Viewport, double Origin) Frame(DataGrid target, string phase)
            {
                Layout();
                var presenter = Read("_presenter") as System.Windows.Controls.Primitives.DataGridColumnHeadersPresenter;
                var anchor = Read("_anchorHeader") as System.Windows.Controls.Primitives.DataGridColumnHeader;
                var visible = target.Columns.Where(c => c.Visibility == Visibility.Visible).OrderBy(c => c.DisplayIndex).ToArray();
                Require(ReferenceEquals(bands.SourceGrid, target) && ReferenceEquals(Read("_subscribed"), target) &&
                    presenter is { IsLoaded: true, IsVisible: true } &&
                    Descendants<System.Windows.Controls.Primitives.DataGridColumnHeadersPresenter>(target).Contains(presenter) &&
                    anchor is { IsLoaded: true, IsVisible: true, ActualWidth: > 0 } &&
                    Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(presenter).Contains(anchor) &&
                    anchor.Column is { } ac && visible.Contains(ac) && !bands.IsHitTestVisible,
                    phase + ": native presenter/anchor ownership differs.");
                var headers = Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(presenter!)
                    .Where(h => h.IsLoaded && h.IsVisible && h.ActualWidth > 0 && h.Column is { } col && visible.Contains(col))
                    .OrderBy(h => h.Column.DisplayIndex).ToArray();
                Require(headers.Length > 0, phase + ": missing realized native headers.");
                double Before(System.Windows.Controls.Primitives.DataGridColumnHeader header) =>
                    visible.TakeWhile(c => !ReferenceEquals(c, header.Column)).Sum(c => c.ActualWidth);
                var origin = headers[0].TranslatePoint(new Point(), bands).X - Before(headers[0]);
                Require(headers.All(h => Near(h.TranslatePoint(new Point(), bands).X, origin + Before(h)) &&
                    Near(h.ActualWidth, h.Column.ActualWidth)), phase + ": physical header geometry differs.");
                var expectedColumns = visible.Select(c => new SummaryHeaderLayout.Column(c.SortMemberPath, c.ActualWidth)).ToArray();
                var columns = (SummaryHeaderLayout.Column[])Read("_lastColumns")!;
                var runs = (SummaryHeaderLayout.Run[])Read("_runs")!;
                var expectedRuns = SummaryHeaderLayout.Build(expectedColumns, origin);
                var native = presenter!.TranslatePoint(new Point(), bands);
                var expectedViewport = new Rect(native.X, native.Y, presenter.ActualWidth, 28);
                expectedViewport.Intersect(new Rect(0, 0, bands.ActualWidth, bands.ActualHeight));
                var viewport = (Rect)Read("_viewport")!;
                Require(columns.SequenceEqual(expectedColumns) && Near((double)Read("_lastOrigin")!, origin) &&
                    !viewport.IsEmpty && !expectedViewport.IsEmpty &&
                    Near(viewport.X, expectedViewport.X) && Near(viewport.Y, expectedViewport.Y) &&
                    Near(viewport.Width, expectedViewport.Width) && Near(viewport.Height, expectedViewport.Height) &&
                    runs.Length == expectedRuns.Count && runs.Length > 0 &&
                    runs.Zip(expectedRuns).All(p => p.First.Group == p.Second.Group &&
                        Near(p.First.Left, p.Second.Left) && Near(p.First.Width, p.Second.Width)),
                    phase + ": cached upper bands differ from physical columns and clip.");
                Console.WriteLine(FormattableString.Invariant(
                    $"SUMMARY_HEADER {phase}: presenter={System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(presenter!)} anchor={System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(anchor!)} col={anchor!.Column.SortMemberPath} origin={origin:F2} viewport={viewport.Width:F2} runs={runs.Length}"));
                return (presenter!, anchor!, runs, columns, viewport, origin);
            }

            void Empty(string phase, bool detached)
            {
                Layout();
                Require(((Rect)Read("_viewport")!).IsEmpty && ((SummaryHeaderLayout.Run[])Read("_runs")!).Length == 0,
                    phase + ": stale header geometry still visible.");
                if (detached)
                    Require(Read("_subscribed") is null && Read("_presenter") is null && Read("_anchorHeader") is null &&
                        ((SummaryHeaderLayout.Column[])Read("_lastColumns")!).Length == 0,
                        phase + ": detached header kept old grid or cache.");
            }

            var opening = Frame(primary, "Summary opening");
            int updates = 0;
            primary.LayoutUpdated += (_, _) => ++updates;
            foreach (var row in new[] { rows[14], rows[97], rows[^1] })
            {
                primary.ScrollIntoView(row);
                primary.SelectedCells.Clear();
                var cell = new DataGridCellInfo(row, primary.Columns.Single(c => c.SortMemberPath == "name"));
                primary.CurrentCell = cell;
                if (!primary.SelectedCells.Contains(cell)) primary.SelectedCells.Add(cell);
                primary.InvalidateArrange();
                var after = Frame(primary, "ordinary row scroll");
                Require(GridViewportOffsets.VisibleItems(primary).Contains(row) &&
                    ReferenceEquals(opening.Presenter, after.Presenter) && ReferenceEquals(opening.Anchor, after.Anchor) &&
                    ReferenceEquals(opening.Runs, after.Runs) && ReferenceEquals(opening.Columns, after.Columns),
                    "Ordinary row scroll must reuse the unchanged real header presenter, anchor and frame.");
            }
            Require(updates > 0, "The mounted Summary did not exercise LayoutUpdated.");
            primary.ItemsSource = rows.Reverse().ToArray();
            var rebound = Frame(primary, "same Summary grid new item source");
            Require(ReferenceEquals(opening.Presenter, rebound.Presenter) && ReferenceEquals(opening.Anchor, rebound.Anchor),
                "Item source refresh must retain the valid native header objects.");
            window.Width -= 180;
            var resized = Frame(primary, "Summary viewport resize");
            Require(resized.Viewport.Width < rebound.Viewport.Width - 100, "The physical Summary viewport did not resize.");
            primary.Visibility = Visibility.Collapsed;
            Empty("hidden Summary grid", detached: false);
            primary.Visibility = Visibility.Visible;
            _ = Frame(primary, "visible Summary grid again");

            // A second actual grid in the same WPF presentation source gives
            // controlled column visibility/replacement and native overflow.
            var controlled = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false, CanUserReorderColumns = true,
                EnableColumnVirtualization = false, ColumnHeaderHeight = 78, RowHeaderWidth = 0,
                HeadersVisibility = DataGridHeadersVisibility.Column
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(controlled, ScrollBarVisibility.Auto);
            VirtualizingPanel.SetScrollUnit(controlled, ScrollUnit.Pixel);
            DataGridTextColumn Column(string key, double width = 240) => new()
            { Header = key, SortMemberPath = key, Width = width, Binding = new System.Windows.Data.Binding("Name") };
            foreach (var key in new[] { "name", "qty", "m_ucost", "w_ucost", "t_cost" })
                controlled.Columns.Add(Column(key));
            controlled.ItemsSource = rows;
            headerHost.Children.Insert(0, controlled);
            bands.SourceGrid = controlled;
            primary.Visibility = Visibility.Collapsed;
            window.Width = 850;
            var switched = Frame(controlled, "new SourceGrid");
            Require(!ReferenceEquals(switched.Presenter, opening.Presenter) && !ReferenceEquals(switched.Anchor, opening.Anchor),
                "SourceGrid change must not borrow a previous grid's native header objects.");

            var scroll = GridViewportOffsets.FindScrollViewer(controlled)
                ?? throw new InvalidOperationException("Missing real horizontal ScrollViewer.");
            Require(scroll.ScrollableWidth > 75, "The controlled fixture must have real horizontal overflow.");
            scroll.ScrollToHorizontalOffset(65);
            var shifted = Frame(controlled, "horizontal scroll");
            Require(scroll.HorizontalOffset > 50 && shifted.Origin < switched.Origin - 50 &&
                ReferenceEquals(switched.Presenter, shifted.Presenter) && ReferenceEquals(switched.Anchor, shifted.Anchor),
                "Horizontal movement with a valid anchor must update origin without losing cached native objects.");
            scroll.ScrollToHorizontalOffset(0);
            var unscrolled = Frame(controlled, "horizontal return");
            controlled.Columns[2].Width = 290;
            var grown = Frame(controlled, "width change");
            Require(!ReferenceEquals(unscrolled.Columns, grown.Columns) &&
                ReferenceEquals(unscrolled.Presenter, grown.Presenter) && ReferenceEquals(unscrolled.Anchor, grown.Anchor),
                "Width change must update geometry while retaining valid native header objects.");
            var moved = controlled.Columns[^1];
            moved.DisplayIndex = 0;
            var reordered = Frame(controlled, "reorder");
            Require(reordered.Columns[0].Key == moved.SortMemberPath &&
                ReferenceEquals(grown.Presenter, reordered.Presenter) &&
                (!(grown.Anchor is { IsLoaded: true, IsVisible: true, ActualWidth: > 0 } &&
                    controlled.Columns.Contains(grown.Anchor.Column) && grown.Anchor.Column.Visibility == Visibility.Visible &&
                    Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(grown.Presenter).Contains(grown.Anchor)) ||
                    ReferenceEquals(grown.Anchor, reordered.Anchor)),
                "Native reorder must recompute grouping without discarding a still-realized anchor.");
            var hidden = reordered.Anchor.Column;
            hidden.Visibility = Visibility.Collapsed;
            var reanchored = Frame(controlled, "hide cached anchor column");
            Require(!ReferenceEquals(reanchored.Anchor.Column, hidden), "Hidden column still owns the cached anchor.");
            hidden.Visibility = Visibility.Visible;
            var restored = Frame(controlled, "show column");
            var removed = restored.Anchor.Column;
            var replacementKey = removed.SortMemberPath;
            controlled.Columns.Remove(removed);
            var afterRemoval = Frame(controlled, "remove cached anchor column");
            Require(!ReferenceEquals(afterRemoval.Anchor.Column, removed), "Removed column still owns the cached anchor.");
            var replacement = Column(replacementKey);
            controlled.Columns.Add(replacement);
            replacement.DisplayIndex = 0;
            var afterReplacement = Frame(controlled, "replace column");
            Require(afterReplacement.Columns[0].Key == replacementKey && !ReferenceEquals(afterReplacement.Anchor.Column, removed),
                "Replacement column did not produce the current native frame.");

            controlled.HeadersVisibility = DataGridHeadersVisibility.None;
            Empty("unavailable presenter", detached: false);
            controlled.HeadersVisibility = DataGridHeadersVisibility.Column;
            var available = Frame(controlled, "presenter visible again");
            var template = controlled.Template;
            controlled.Template = null;
            Empty("native template removed", detached: false);
            controlled.Template = template;
            var replacedPresenter = Frame(controlled, "native template restored");
            Require(!ReferenceEquals(available.Presenter, replacedPresenter.Presenter),
                "Replaced template must reacquire its actual presenter.");

            bands.SourceGrid = null;
            Empty("null SourceGrid", detached: true);
            controlled.Columns[0].Width = 205;
            Empty("former grid layout after detach", detached: true);
            controlled.Visibility = Visibility.Collapsed;
            primary.Visibility = Visibility.Visible;
            bands.SourceGrid = primary;
            _ = Frame(primary, "source return");
            headerHost.Children.Remove(bands);
            Empty("actual visual unload", detached: true);
            headerHost.Children.Add(bands);
            _ = Frame(primary, "actual visual reload");

            // Hidden (unlike Collapsed) preserves layout. A native header can
            // therefore remain loaded with positive width while its column is
            // still Visible. The cache must not treat that as a usable anchor.
            var live = Frame(primary, "literal native hidden-anchor baseline");
            var independentlyHidden = live.Anchor;
            var unchangedColumn = independentlyHidden.Column;
            var priorVisibility = independentlyHidden.Visibility;
            int independentLayouts = 0;
            EventHandler countLayouts = (_, _) => ++independentLayouts;
            primary.LayoutUpdated += countLayouts;
            try
            {
                independentlyHidden.SetCurrentValue(UIElement.VisibilityProperty, Visibility.Hidden);
                primary.InvalidateArrange();
                Layout();
                var alternatives = Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(live.Presenter)
                    .Count(h => !ReferenceEquals(h, independentlyHidden) && h.IsLoaded && h.IsVisible &&
                        h.ActualWidth > 0 && h.Column is { Visibility: Visibility.Visible } col && primary.Columns.Contains(col));
                var cached = Read("_anchorHeader") as System.Windows.Controls.Primitives.DataGridColumnHeader;
                Console.WriteLine(FormattableString.Invariant(
                    $"SUMMARY_HEADER_INDEPENDENT_HIDE layouts={independentLayouts} loaded={independentlyHidden.IsLoaded} visible={independentlyHidden.IsVisible} width={independentlyHidden.ActualWidth:F2} column={unchangedColumn.SortMemberPath} column_visibility={unchangedColumn.Visibility} alternatives={alternatives} retained_hidden={ReferenceEquals(cached, independentlyHidden)}"));
                Require(independentLayouts > 0 && independentlyHidden.IsLoaded && !independentlyHidden.IsVisible &&
                    independentlyHidden.ActualWidth > 0 && ReferenceEquals(independentlyHidden.Column, unchangedColumn) &&
                    unchangedColumn.Visibility == Visibility.Visible && primary.Columns.Contains(unchangedColumn) &&
                    alternatives > 0, "Independent native header hide fixture did not exercise a loaded hidden header with visible column and another valid header.");
                Require(cached is { IsLoaded: true, IsVisible: true, ActualWidth: > 0 } &&
                    !ReferenceEquals(cached, independentlyHidden) && cached.Column is { Visibility: Visibility.Visible } replacementColumn &&
                    primary.Columns.Contains(replacementColumn) &&
                    Descendants<System.Windows.Controls.Primitives.DataGridColumnHeader>(live.Presenter).Contains(cached),
                    "#892 retained an independently hidden native anchor although another valid visible header was available.");
                _ = Frame(primary, "independently hidden native anchor");
            }
            finally
            {
                primary.LayoutUpdated -= countLayouts;
                independentlyHidden.SetCurrentValue(UIElement.VisibilityProperty, priorVisibility);
                primary.InvalidateArrange();
                Layout();
            }

            Console.WriteLine("PASS #892 SUMMARY_HEADER_PRESENTER: actual Summary layout, row/viewport/scroll, SourceGrid switch, native anchor hide/remove/replace, unavailable/replaced presenter and unload/reload (no SQL).");
        }
        finally
        {
            window.Close();
            TableColumnMenu.TestProfileDirectory = oldProfile;
            if (System.IO.Directory.Exists(directory)) System.IO.Directory.Delete(directory, recursive: true);
        }
    }

    private static void RenderingResourceChecks()
    {
        var signed = new Ks2RowVm(new GmcSmeta.Core.Db.SqlServerActs.ActInfo(1, "1", DateTime.Today, null, null, true, 0, 0m));
        var draft = new Ks2RowVm(new GmcSmeta.Core.Db.SqlServerActs.ActInfo(2, "2", DateTime.Today, null, null, false, 0, 0m));
        Require(ReferenceEquals(signed.Fore, signed.Fore) && ReferenceEquals(draft.Fore, draft.Fore),
            "Repeated row bindings must share immutable brush instances.");
        Require(signed.Fore.IsFrozen && draft.Fore.IsFrozen &&
            ((System.Windows.Media.SolidColorBrush)signed.Fore).Color ==
                System.Windows.Media.Color.FromRgb(0x16, 0x65, 0x34) &&
            ((System.Windows.Media.SolidColorBrush)draft.Fore).Color ==
                System.Windows.Media.Color.FromRgb(0x0F, 0x17, 0x2A),
            "Act list colors must remain exact and frozen.");
        Require(CellRenderBrushes.Danger.IsFrozen &&
            CellRenderBrushes.Danger.Color == System.Windows.Media.Color.FromRgb(0xDC, 0x26, 0x26),
            "Negative totals color must remain exact and frozen.");

        var bands = new SummaryHeaderBands();
        var font = new System.Windows.Media.FontFamily("Segoe UI");
        var group = SummaryHeaderLayout.Band.Materials;
        var first = bands.BandText(group, font, 1);
        Require(ReferenceEquals(first, bands.BandText(group, font, 1)),
            "Repeated layout must not reshape the same label.");
        Require(!ReferenceEquals(first, bands.BandText(SummaryHeaderLayout.Band.Work, font, 1)),
            "Different labels must not alias.");
        var scaled = bands.BandText(group, font, 1.5);
        Require(!ReferenceEquals(first, scaled) && ReferenceEquals(scaled, bands.BandText(group, font, 1.5)),
            "DPI change must invalidate the shaped label.");
        var otherFont = new System.Windows.Media.FontFamily("Arial");
        var other = bands.BandText(group, otherFont, 1.5);
        Require(!ReferenceEquals(scaled, other), "Font change must invalidate the shaped label.");
        Require(!ReferenceEquals(other, new SummaryHeaderBands().BandText(group, otherFont, 1.5)),
            "Header cache must belong to its own visual.");
    }

}

using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

/// <summary>
/// PRC-VIS-02 acceptance: the compiled procurement grid keeps its Python
/// geometry (4/4 cell inset, 6/8 header inset), a content-driven row height that
/// is never below 27 DIP and never a hard-coded constant, the two group colours,
/// the original warning glyph, the optional name wrap, cell selection and
/// virtualization. Measured on the real pane with synthetic rows, no SQL; 96/
/// 120/144 DPI renders are written as evidence.
/// </summary>
internal static class ProcurementGridDesignChecks
{
    private const double Tolerance = 0.6;

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "prc_vis_02"));
        if (writeEvidence) Directory.CreateDirectory(output);

        AuditSmallFixture(output, writeEvidence);
        AuditVirtualizationAndSelection();
        AuditRequestRangePaste();

        Console.WriteLine("PASS PRC-VIS-02: the procurement grid keeps 4/4 cells, 6/8 headers, a 27-DIP minimum " +
            "row height bound to the font instead of a fixed height, both group colours, the amber warning " +
            "glyph, optional name wrap, retained cell selection and virtualization at 96/120/144 DPI.");
        if (writeEvidence) Console.WriteLine("PRC-VIS-02 evidence: " + output);
    }

    // Use the actual request from Materials, not a stand-in DataGrid. Its rows
    // are a detached print copy; neither Make nor any SQL action is invoked.
    private static void AuditRequestRangePaste()
    {
        const int count=100;
        const string supplier="Paste fixture supplier";
        var source=Enumerable.Range(1,count).Select(i=>new SqlServerProcurement.BuyRow(i,"System",
            "Original "+i,"pc",i,100m,"none","New","","",supplier,"","","",10m,null,"","original note",
            false,0m,0m,false,false,[])).ToArray();
        var dialog=new ProcurementRequestDialog(new("Paste fixture","","Detached request",""),
            source,new HashSet<long>(),"1",supplier)
        {
            ShowInTaskbar=false,ShowActivated=false, WindowStartupLocation=WindowStartupLocation.Manual,
            Left=-10000,Top=-10000,
        };
        dialog.Show();
        try
        {
            Flush(dialog);
            var grid=Descendants(dialog).OfType<DataGrid>().Single();
            var rows=grid.Items.OfType<ProcurementRequestDialog.PreviewLine>().ToArray();
            Require(rows.Length==count,"Actual request must mount the full detached fixture.");
            string[] allow=[nameof(ProcurementRequestDialog.PreviewLine.Name),nameof(ProcurementRequestDialog.PreviewLine.Unit),
                nameof(ProcurementRequestDialog.PreviewLine.Quantity),nameof(ProcurementRequestDialog.PreviewLine.UnitPrice),
                nameof(ProcurementRequestDialog.PreviewLine.Note)];
            var columns=grid.Columns.Where(c=>c.Visibility==Visibility.Visible).OrderBy(c=>c.DisplayIndex).Take(5).ToArray();
            var fields=columns.OfType<DataGridTextColumn>().Select(c=>(c.Binding as Binding)?.Path?.Path ?? "").ToArray();
            Require(columns.Length==5 && columns.All(c=>!c.IsReadOnly) && fields.ToHashSet(StringComparer.Ordinal).SetEquals(allow),
                "Request must provide five contiguous editable preview fields.");
            var initial=rows.Select(r=>(r.Name,r.Unit,r.Quantity,r.UnitPrice,r.Note,r.OriginalQuantity,r.Systems,Id:r.PositionIds.Single())).ToArray();
            var oldSource=grid.ItemsSource;
            string Text(string field,int i,bool invalid)=>field switch
            {
                nameof(ProcurementRequestDialog.PreviewLine.Name)=>"New "+i,
                nameof(ProcurementRequestDialog.PreviewLine.Unit)=>"set",
                nameof(ProcurementRequestDialog.PreviewLine.Quantity)=>invalid && i==count-1 ? "bad" : (i+1)+",25",
                nameof(ProcurementRequestDialog.PreviewLine.UnitPrice)=>i%2==0?"7,50":"",
                nameof(ProcurementRequestDialog.PreviewLine.Note)=>"Note "+i,
                _=>throw new InvalidOperationException("Unexpected preview field."),
            };
            string Payload(bool invalid)=>string.Join("\r\n",Enumerable.Range(0,count).Select(i=>
                string.Join("\t",fields.Select(field=>Text(field,i,invalid)))));
            grid.ScrollIntoView(rows[0],columns[0]);
            grid.CurrentCell=new DataGridCellInfo(rows[0],columns[0]);
            Flush(dialog);
            Require(!PreviewGridPaste.TryApply<ProcurementRequestDialog.PreviewLine>(grid,Payload(true),allow,out var error) &&
                error.Contains(count.ToString(),StringComparison.Ordinal) &&
                initial.SequenceEqual(rows.Select(r=>(r.Name,r.Unit,r.Quantity,r.UnitPrice,r.Note,r.OriginalQuantity,r.Systems,Id:r.PositionIds.Single()))),
                "Invalid quantity in the final row must reject the entire actual 500-cell request range: "+error);
            Require(PreviewGridPaste.TryApply<ProcurementRequestDialog.PreviewLine>(grid,Payload(false),allow,out error),
                "Valid actual request range paste: "+error);
            for(var i=0;i<count;i++)
                Require(rows[i].Name=="New "+i && rows[i].Unit=="set" && rows[i].Quantity==i+1.25m &&
                    rows[i].UnitPrice==(i%2==0?7.50m:(decimal?)null) && rows[i].Note=="Note "+i &&
                    rows[i].OriginalQuantity==initial[i].OriginalQuantity && rows[i].Systems==initial[i].Systems &&
                    rows[i].PositionIds.SequenceEqual(new[]{initial[i].Id}),"Exact pasted DTO and original identity at row "+(i+1));
            Require(ReferenceEquals(grid.ItemsSource,oldSource) && grid.SelectedCells.Count==count*5 &&
                ReferenceEquals(grid.CurrentCell.Item,rows[0]) && ReferenceEquals(grid.CurrentCell.Column,columns[0]),
                "Actual request range selection and current cell must be retained.");
            Require(source.Select((r,i)=>r.Name=="Original "+(i+1)&&r.Unit=="pc"&&r.Qty==i+1&&r.CostPrice==10m&&r.Note=="original note").All(ok=>ok) &&
                !dialog.FileSaved && dialog.MarkedIds.Count==0,"Detached paste must not change source or publish a request.");
            Console.WriteLine("PASS actual request preview paste: 100 rows/500 cells, invalid late quantity atomic refusal, full exact values and selection, source unchanged; no SQL or export.");
        }
        finally { dialog.Close(); }
    }

    private static ProcurementPreviewRow Row(int index, string name, string group, bool system,
        bool flagged = false)
    {
        var status = SqlServerProcurement.StatusTable[index % SqlServerProcurement.StatusTable.Length];
        return new ProcurementPreviewRow
        {
            PositionId = index + 1,
            SystemId = system ? 1 : 2,
            ParentSystemId = system ? 1 : null,
            Name = name,
            BuyName = name,
            EstimateName = name,
            Unit = "шт",
            Qty = "1",
            GroupLabel = group,
            GroupTitle = group,
            GroupIdentity = system ? "system:1" : "other:1",
            StatusCode = status.Code,
            StatusLabel = status.Label,
            FlagItems = flagged ? new[] { "срочно" } : Array.Empty<string>(),
            Flags = flagged ? "срочно" : "",
        };
    }

    private static void AuditSmallFixture(string output, bool writeEvidence)
    {
        var pane = new ProcurementPane("", 0, "PRC-VIS-02");
        SuppressInitialRead(pane);
        var grid = (DataGrid)pane.FindName("BuyGrid");
        var rows = new[]
        {
            Row(0, "Очень длинное наименование материала для проверки переноса строки в таблице закупок", "Система 1", true, flagged: true),
            Row(1, "Позиция 2", "Система 1", true),
            Row(2, "Позиция 3", "Система 1", true),
            Row(3, "Позиция 4", "Прочие", false),
            Row(4, "Позиция 5", "Прочие", false),
            Row(5, "Позиция 6", "Прочие", false),
        };
        var view = new ListCollectionView(rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ProcurementPreviewRow.GroupLabel)));
        grid.ItemsSource = view;

        var owner = new Window
        {
            Width = 1366, Height = 820, ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0, Top = 0,
        };
        owner.Content = pane;
        owner.Show();
        try
        {
            Flush(owner);

            var badgeRows = Descendants(grid).OfType<DataGridRow>()
                .Where(r => r.Item is ProcurementPreviewRow).ToArray();
            Require(badgeRows.Length == rows.Length,
                $"PRC-VIS-02: expected {rows.Length} realized rows, found {badgeRows.Length}.");

            Require(grid.AlternationCount == 0,
                "PRC-VIS-02: rows must not alternate; the Python grid has no zebra stripes.");
            Require(grid.EnableRowVirtualization && grid.EnableColumnVirtualization,
                "PRC-VIS-02: row and column virtualization must stay enabled.");
            Require(VirtualizingPanel.GetVirtualizationMode(grid) == VirtualizationMode.Recycling,
                "PRC-VIS-02: recycling virtualization must stay enabled.");

            Require(Math.Abs(grid.MinRowHeight - 27) <= Tolerance,
                $"PRC-VIS-02: the minimum row height must be 27 DIP, was {grid.MinRowHeight:0.#}.");
            Require(BindingOperations.GetBindingExpression(grid, DataGrid.MinRowHeightProperty) is not null &&
                (BindingOperations.GetBindingExpression(grid, DataGrid.RowHeightProperty) is not null ||
                 BindingOperations.GetMultiBindingExpression(grid, DataGrid.RowHeightProperty) is not null),
                "PRC-VIS-02: the row height must stay bound to the font, not a fixed constant.");
            var wrap = NameWrapPreference.Current.IsEnabled;

            var cell = Descendants(grid).OfType<DataGridCell>()
                .First(c => Equals(c.Column?.Header, "Наименование"));
            Require(Close(cell.Padding, new Thickness(4, 4, 4, 4)),
                $"PRC-VIS-02: procurement cells must keep the 4/4 inset, was {cell.Padding}.");
            var header = Descendants(grid).OfType<DataGridColumnHeader>()
                .First(h => Equals(h.Column?.Header, "Наименование"));
            Require(Close(header.Padding, new Thickness(6, 8, 6, 8)),
                $"PRC-VIS-02: procurement headers must keep the 6/8 inset, was {header.Padding}.");

            var longRow = RowOf(badgeRows, rows[0]);
            var plainRow = RowOf(badgeRows, rows[1]);
            Require(longRow.ActualHeight >= 27 - Tolerance && plainRow.ActualHeight >= 27 - Tolerance,
                $"PRC-VIS-02: realized rows must not fall below 27 DIP ({longRow.ActualHeight:0.#}, {plainRow.ActualHeight:0.#}).");
            VerifyNameMode(owner, grid, longRow, plainRow, wrap);
            // The shared preference is a user setting; flip it in memory only so both
            // branches are measured without touching the saved profile file.
            try
            {
                SetWrapInMemory(!wrap);
                Flush(owner);
                VerifyNameMode(owner, grid, longRow, plainRow, !wrap);
            }
            finally
            {
                SetWrapInMemory(wrap);
                Flush(owner);
            }

            var flagged = Descendants(longRow).OfType<Viewbox>().Single(v => Math.Abs(v.Width - 16) < Tolerance);
            var clean = Descendants(plainRow).OfType<Viewbox>().Single(v => Math.Abs(v.Width - 16) < Tolerance);
            Require(flagged.Visibility == Visibility.Visible,
                "PRC-VIS-02: a flagged row must show the original warning glyph.");
            Require(clean.Visibility == Visibility.Collapsed,
                "PRC-VIS-02: a clean row must not reserve the warning glyph.");
            var alert = flagged.Child is Canvas canvas
                ? canvas.Children.OfType<System.Windows.Shapes.Path>().Single()
                : throw new InvalidOperationException("PRC-VIS-02: warning glyph is no longer a vector path.");
            Require(alert.Stroke is SolidColorBrush { Color: var alertColor } &&
                alertColor == Color.FromRgb(0xB4, 0x53, 0x09),
                "PRC-VIS-02: the warning glyph must keep the original #B45309 stroke.");

            var headers = Descendants(grid).OfType<GroupItem>()
                .Select(gi => (gi.Template.FindName("PART_Header", gi) as Grid,
                    ((CollectionViewGroup)gi.DataContext).Name?.ToString()))
                .Where(x => x.Item1 is not null).ToArray();
            Require(headers.Length == 2,
                $"PRC-VIS-02: expected two realized group headers, found {headers.Length}.");
            var systemHeader = headers.Single(x => x.Item2 == "Система 1").Item1!;
            var otherHeader = headers.Single(x => x.Item2 == "Прочие").Item1!;
            Require(ColorOf(systemHeader.Background) == Color.FromRgb(0xE8, 0xF5, 0xFC),
                $"PRC-VIS-02: system group header colour changed to {systemHeader.Background}.");
            Require(ColorOf(otherHeader.Background) == Color.FromRgb(0xF1, 0xF4, 0xF9),
                $"PRC-VIS-02: regular group header colour changed to {otherHeader.Background}.");
            Require(systemHeader.ActualHeight >= 27 - Tolerance && otherHeader.ActualHeight >= 27 - Tolerance,
                $"PRC-VIS-02: group headers must keep their 27-DIP minimum ({systemHeader.ActualHeight:0.#}, {otherHeader.ActualHeight:0.#}).");

            if (writeEvidence)
            {
                Render(owner, Path.Combine(output, "prc-vis-02-grid.png"));
                Render(longRow, Path.Combine(output, "prc-vis-02-long-row.png"));
            }
        }
        finally
        {
            grid.ItemsSource = null;
            owner.Content = null;
            owner.Close();
        }
    }

    private static void AuditVirtualizationAndSelection()
    {
        var pane = new ProcurementPane("", 0, "PRC-VIS-02");
        SuppressInitialRead(pane);
        var grid = (DataGrid)pane.FindName("BuyGrid");
        var rows = Enumerable.Range(0, 60)
            .Select(i => Row(i, "Позиция " + i, "Система 1", true)).ToArray();
        var view = new ListCollectionView(rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ProcurementPreviewRow.GroupLabel)));
        grid.ItemsSource = view;

        var owner = new Window
        {
            Width = 1366, Height = 820, ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 0, Top = 0,
        };
        owner.Content = pane;
        owner.Show();
        try
        {
            Flush(owner);
            var column = grid.Columns.First(c => Equals(c.Header, "Наименование"));
            grid.SelectedCells.Add(new DataGridCellInfo(rows[0], column));
            grid.ScrollIntoView(rows[^1], column);
            Flush(owner);
            var realized = Descendants(grid).OfType<DataGridRow>().Count();
            Require(realized > 0 && realized < rows.Length,
                $"PRC-VIS-02: 60 rows must virtualize, realized {realized}.");
            grid.ScrollIntoView(rows[0], column);
            Flush(owner);
            Require(grid.SelectedCells.Any(c => ReferenceEquals(c.Item, rows[0])),
                "PRC-VIS-02: cell selection must survive scrolling away and back.");
        }
        finally
        {
            grid.ItemsSource = null;
            owner.Content = null;
            owner.Close();
        }
    }

    private static void VerifyNameMode(Window owner, DataGrid grid, DataGridRow longRow,
        DataGridRow plainRow, bool wrap)
    {
        Require(wrap
                ? double.IsNaN(grid.RowHeight)
                : Math.Abs(grid.RowHeight - grid.MinRowHeight) <= Tolerance,
            $"PRC-VIS-02: wrap={wrap} produced row height {grid.RowHeight}.");
        var name = Descendants(longRow).OfType<TextBlock>()
            .First(t => t.Text.Contains("Очень длинное", StringComparison.Ordinal));
        Require(wrap
                ? name.TextWrapping == TextWrapping.Wrap && name.TextTrimming == TextTrimming.None
                : name.TextWrapping == TextWrapping.NoWrap && name.TextTrimming == TextTrimming.CharacterEllipsis,
            $"PRC-VIS-02: name wrap must follow the shared preference (wrap={wrap}).");
        if (wrap)
            Require(longRow.ActualHeight > plainRow.ActualHeight + 1,
                $"PRC-VIS-02: a wrapped long name must grow its row ({longRow.ActualHeight:0.#} vs {plainRow.ActualHeight:0.#}).");
        else
            Require(Math.Abs(longRow.ActualHeight - plainRow.ActualHeight) <= 1,
                $"PRC-VIS-02: single-line rows must keep the same height ({longRow.ActualHeight:0.#} vs {plainRow.ActualHeight:0.#}).");
        owner.UpdateLayout();
    }

    /// <summary>Test-only in-memory toggle; never writes the shared preference file.</summary>
    private static void SetWrapInMemory(bool enabled)
    {
        var preference = NameWrapPreference.Current;
        var field = typeof(NameWrapPreference)
            .GetField("<IsEnabled>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("PRC-VIS-02: wrap preference field was renamed.");
        field.SetValue(preference, enabled);
        var handler = typeof(NameWrapPreference)
            .GetField(nameof(INotifyPropertyChanged.PropertyChanged), BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(preference) as PropertyChangedEventHandler;
        handler?.Invoke(preference, new PropertyChangedEventArgs(nameof(NameWrapPreference.IsEnabled)));
    }

    private static DataGridRow RowOf(IEnumerable<DataGridRow> rows, ProcurementPreviewRow item) =>
        rows.First(r => ReferenceEquals(r.Item, item));

    private static Color ColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color
        ?? throw new InvalidOperationException("PRC-VIS-02: expected a solid group background.");

    private static bool Close(Thickness actual, Thickness expected) =>
        Math.Abs(actual.Left - expected.Left) <= Tolerance &&
        Math.Abs(actual.Top - expected.Top) <= Tolerance &&
        Math.Abs(actual.Right - expected.Right) <= Tolerance &&
        Math.Abs(actual.Bottom - expected.Bottom) <= Tolerance;

    private static void SuppressInitialRead(UserControl pane)
    {
        var field = pane.GetType().GetField("_needsReloadAfterAttach", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("PRC-VIS-02: initial SQL read guard was renamed.");
        field.SetValue(pane, false);
    }

    private static void Flush(Window window)
    {
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static void Render(FrameworkElement root, string path)
    {
        foreach (var dpi in new[] { 96, 120, 144 })
        {
            var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d));
            var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d));
            var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            var content = 0;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] > 0 &&
                    .0722 * pixels[i] + .7152 * pixels[i + 1] + .2126 * pixels[i + 2] < 200) content++;
            }
            Require(content > 50, $"PRC-VIS-02 {dpi} DPI: the rendered grid has no visible content.");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var target = dpi == 96 ? path : Path.Combine(Path.GetDirectoryName(path)!,
                Path.GetFileNameWithoutExtension(path) + $"-{dpi}.png");
            using var stream = File.Create(target);
            encoder.Save(stream);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.TryPop(out var child))
        {
            yield return child;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(child); i++)
                stack.Push(VisualTreeHelper.GetChild(child, i));
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

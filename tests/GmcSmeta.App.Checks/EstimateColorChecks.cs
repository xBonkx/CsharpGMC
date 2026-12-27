using System.Data;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class EstimateColorChecks
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1")
            throw new InvalidOperationException("Separate desktop required");
        Check(false);
        Check(true);
        Check(false,replaceView:true);
    }

    private static void Check(bool clear, bool replaceView=false)
    {
        const string old = "#FFF1A8";
        const int count = 2501;
        var rows = Enumerable.Range(1,count).Select(id => new EstimateRow(RowKind.Position,1,id,id,false,
            id.ToString(),"Узел "+id,"шт",2,10,20,5,false,""){ SystemId=7, CostColor=old }).ToArray();
        var doc = new EstimateDocument(41,"КП","КП","","","",0,false,false,"",1,count,rows,rows,
            new(41,"kp","",0,50020,0,50020,50020,0,count));
        using var h = new ScopedEnterHarness(doc);
        try { CheckPalette(h, doc, rows, old, clear, replaceView); }
        finally { h.FinishLinkedQuantityFixture(); }
    }

    private static void CheckPalette(ScopedEnterHarness h, EstimateDocument doc, EstimateRow[] rows,
        string old, bool clear, bool replaceView)
    {
        var count = rows.Length;
        var grid = (DataGrid)h.Page.FindName("EstimateGrid");
        var selected = grid.Items.OfType<EditableEstimateRow>().Take(2).ToArray();
        var other = (EditableEstimateRow)grid.Items[2];
        var owner = new SqlSectionIdentity(41,14,h.Cursor.ProtocolEpoch,"","kp",null,null,null,"",null,"001",null,false,true);
        using var table = new DataTable();
        foreach (var type in new[] {typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),
            typeof(long),typeof(string),typeof(string),typeof(string),typeof(string),typeof(long)})
            table.Columns.Add(null,type);
        foreach (var row in selected)
            table.Rows.Add(h.Cursor.ProtocolEpoch,7L,14L,row.Source.Name,"шт",DBNull.Value,old,"КП","В1","",DBNull.Value);
        using var reader = table.CreateDataReader();
        var colors = new Dictionary<(long,string),SqlNoteWriteBaseline>();
        foreach (var row in selected)
        {
            reader.Read();
            colors.Add((row.Id,"cost_color"),new(reader,41,row.Id,schema32Fixture:true,field:"cost_color",
                parentOrdinal:10,estimateScalarOnly:true,noteOwner:owner));
        }
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var cells = typeof(EstimateView).GetNestedType("ScopedCells",BindingFlags.NonPublic)!
            .GetConstructors(flags|BindingFlags.Public).Single(c=>c.GetParameters().Length==3)
            .Invoke([new Dictionary<long,SqlNoteWriteBaseline>(),new Dictionary<(long,string),SqlScopedNumericCell>(),colors]);
        h.Set("_scopedCells",cells);
        grid.UnselectAll();
        foreach (var row in selected) grid.SelectedItems.Add(row);
        h.Window.UpdateLayout();
        var menu = new ContextMenu();
        Func<bool> current = () => grid.SelectedItems.Cast<EditableEstimateRow>().SequenceEqual(selected);
        if (typeof(EstimateView).GetMethod("FillEstimateColorItems",flags)!.Invoke(h.Page,
            [menu.Items,doc,"enter-test",selected,new long[]{1,2},current]) is not true)
            throw new Exception("Palette unavailable");
        var item = clear ? menu.Items.OfType<MenuItem>().Last() : (MenuItem)menu.Items[1];
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var expected = clear ? "" : RowColorPalette.Colors[1].Hex;
        if (selected.Any(r=>r.RowColor!=expected || r.Source.CostColor!=old) || other.RowColor!=old)
            throw new Exception("Click did not paint the exact rows synchronously");
        h.Window.UpdateLayout();
        var container = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(selected[0]);
        var cell = EstimateGridDesignChecks.Cell(grid,selected[0],grid.Columns.Single(c=>c.SortMemberPath=="name"));
        var brush = clear ? (SolidColorBrush)grid.FindResource("GridSelectionBrush") :
            new SolidColorBrush((Color)ColorConverter.ConvertFromString(expected));
        if (!container.IsSelected || !cell.IsSelected || ((SolidColorBrush)container.Background).Color!=brush.Color ||
            ((SolidColorBrush)cell.Background).Color!=brush.Color)
            throw new Exception("Selection hid the row color");
        var number = EstimateGridDesignChecks.Cell(grid, selected[0], grid.Columns.Single(c => c.SortMemberPath == "number"));
        if (cell.Template.FindName("CurrentCellFrame", cell) is not System.Windows.Shapes.Rectangle || cell.BorderThickness != new Thickness(0) ||
            ((SolidColorBrush)number.Background).Color != ((SolidColorBrush)grid.FindResource("GridSelectionBrush")).Color)
            throw new Exception("Colored selection must keep the shared cell frame and selected number");
        if (replaceView)
        {
            grid.ItemsSource=rows.Select(r=>new EditableEstimateRow(r)).ToList();
            ScopedEnterHarness.Wait(()=>h.Get("_scopedWritePending") is false,"stale paint withdrawal");
            if (h.Submitted.Length!=0 || selected.Any(r=>r.RowColor!=old))
                throw new Exception("Retired view retained or submitted a stale color");
            Console.WriteLine("PASS estimate color: replacement cancels preparation and restores original rows");
            return;
        }
        grid.SelectedItem=other;
        ScopedEnterHarness.Wait(()=>h.Submitted.Length==1 || h.Get("_saveError") is not null,"color admission");
        if (!h.Submitted.Single().Intent.Changes.Select(c=>c.Target.Id).SequenceEqual(new long[]{1,2}) ||
            selected.Any(r=>r.RowColor!=expected) || other.RowColor!=old)
            throw new Exception("Moving selection retargeted the pending fill");
        h.RejectNext();
        ScopedEnterHarness.Wait(()=>selected.All(r=>r.RowColor==old),"restore rejected color");
        Console.WriteLine($"PASS estimate color: clear={clear}, rows={count}, immediate paint, frozen targets and rejection");
    }
}

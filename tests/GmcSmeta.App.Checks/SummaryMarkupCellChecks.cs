using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

/// <summary>Real compiled percentage editor and its permissions, with no SQL connection.</summary>
internal static class SummaryMarkupCellChecks
{
    internal static void Run()
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Separate desktop");
        CheckUniqueMarkupMembers();
        var panel = new EstimateSummaryPanel();
        var grid = (DataGrid)panel.FindName("SummaryGrid");
        var column = grid.Columns.Single(column => column.SortMemberPath == "markup");
        Require(!column.IsReadOnly && column is DataGridTemplateColumn, "Compiled percentage column is editable");
        foreach (var other in grid.Columns.Where(other => other != column)) other.Visibility = Visibility.Collapsed;
        column.Width = 150;
        var row = new EstimateView.SummaryRow { Kind = "pos", PositionId = 1, MemberIds = [1], MarkupText = "50,00" };
        grid.ItemsSource = new ObservableCollection<EstimateView.SummaryRow> { row };
        var locked = false;
        string? exact = null;
        grid.BeginningEdit += (_, e) =>
        {
            var target = (EstimateView.SummaryRow)e.Row.Item;
            e.Cancel = !SummaryCommandPolicy.CanEdit(target.Kind, "markup", false, false,
                target.MemberIds.Length, target.PositionId, locked);
        };
        grid.CellEditEnding += (_, e) =>
        {
            if (e.EditAction == DataGridEditAction.Commit)
            {
                exact = Editor(e.EditingElement)!.Text;
                e.Cancel = SummaryMarkupInput.Parse(exact) is null;
            }
        };
        var host = new Window { Content = panel, Width = 900, Height = 500, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show(); host.UpdateLayout();
            grid.SelectedCells.Add(new DataGridCellInfo(row, column));
            grid.CurrentCell = new DataGridCellInfo(row, column);
            grid.ScrollIntoView(row, column); grid.UpdateLayout();
            grid.Focus();
            Require(grid.BeginEdit(), "Begin direct percentage edit");
            grid.UpdateLayout();
            var editor = Editor(column.GetCellContent(row)) ?? throw new Exception("Percentage TextBox not created");
            Require(!editor.IsReadOnly, "Actual percentage TextBox accepts input");
            Require(BindingOperations.GetBinding(editor, TextBox.TextProperty)?.Mode == BindingMode.OneWay,
                "Typing cannot silently update the confirmed model before a receipt");
            editor.Text = "35,5 %";
            Require(GridEditInteraction.EditingCellContent(grid) is not null &&
                !GridEditInteraction.FinishIdleRowEdit(grid),
                "A live percentage editor must never be treated as an idle row");
            Require(grid.CommitEdit(DataGridEditingUnit.Cell, true), "Commit percentage input");
            Require(GridEditInteraction.FinishIdleRowEdit(grid),
                "Committed percentage must release its row transaction");
            Require(grid.Items is System.ComponentModel.IEditableCollectionView { IsEditingItem: false },
                "Committed percentage cannot leave a row blocking document readback");
            Require(exact == "35,5 %" && row.MarkupText == "50,00", "Exact input captured; confirmed model unchanged");

            Require(grid.BeginEdit(), "Begin second percentage edit");
            grid.UpdateLayout();
            editor = Editor(column.GetCellContent(row)) ?? throw new Exception("Percentage TextBox not created");
            editor.Text = "not a percentage";
            Require(!grid.CommitEdit(DataGridEditingUnit.Cell, true), "Invalid input must remain editable");
            Require(!GridEditInteraction.FinishIdleRowEdit(grid) && editor.Text == "not a percentage",
                "Idle row completion must not discard invalid input");
            Require(grid.CancelEdit(DataGridEditingUnit.Cell), "Cancel invalid cell explicitly");
            grid.IsEnabled = false;
            Require(GridEditInteraction.FinishIdleRowEdit(grid),
                "A disabled cached grid must release an idle row without replaying a write");
            grid.IsEnabled = true;
            locked = true;
            Require(!grid.BeginEdit(), "Signed estimate cannot open customer markup editor");
            Console.WriteLine("PASS direct Summary markup: compiled editable cell, exact comma/% input, OneWay receipt boundary, signed guard; no SQL.");
        }
        finally { grid.CancelEdit(); host.Close(); }
    }

    // Count actual enumerator visits in the old expression and the production
    // single-pass loop, without pretending these are live SQL/UI timings.
    private static void CheckUniqueMarkupMembers()
    {
        foreach(var count in new[]{1,32,128,2500})
        {
            var ids=Enumerable.Range(1,count).Select(i=>(long)i).ToArray();
            var oldVisits=0; var newVisits=0; var oldChecks=0; var newChecks=0;
            IEnumerable<long> Count(Action visit)
            {
                foreach(var id in ids){visit();yield return id;}
            }
            var old=Count(()=>oldVisits++).Distinct().Count()==ids.Length && Count(()=>oldVisits++).All(id=>{oldChecks++;return id>0;});
            var next=EstimateView.UniqueSummaryMarkupMembers(Count(()=>newVisits++),ids.Length,id=>{newChecks++;return id>0;});
            Require(old && next && oldVisits==2*count && newVisits==count && oldChecks==count && newChecks==count,
                $"Unique markup membership {count}: visits {oldVisits}->{newVisits}, native checks {oldChecks}->{newChecks}");
            Require(EstimateView.SummaryMarkupPairsAll(ids,id=>id>0) &&
                EstimateView.SummaryMarkupPairsAll(ids.ToList(),id=>id>0),"Actual array/list dispatch retains all native members");
            Console.WriteLine($"PASS Summary markup membership visits {count}: {oldVisits}->{newVisits}; native checks {oldChecks}->{newChecks}.");
        }
        foreach(var ids in new long[][]{[],[1],[1,2,3],[1,2,1],[1,1],[1,2,4]})
        {
            bool Pair(long id)=>id!=4;
            var expected=ids.Distinct().Count()==ids.Length && ids.All(Pair);
            Require(EstimateView.SummaryMarkupPairsAll(ids,Pair)==expected &&
                EstimateView.SummaryMarkupPairsAll(ids.ToList(),Pair)==expected,"Missing/duplicate/native predicate result parity");
        }
        Require(!EstimateView.UniqueSummaryMarkupMembers([1,2],3,_=>true) &&
            !EstimateView.UniqueSummaryMarkupMembers([1,2],1,_=>true),"Unexpected member count must fail closed in single-pass loop");
        var oldCollection=new CustomMarkupMembers([1,1,2],2);
        var nextCollection=new CustomMarkupMembers([1,1,2],2);
        var expectedCustom=oldCollection.Distinct().Count()==oldCollection.Count && oldCollection.All(_=>true);
        Require(EstimateView.SummaryMarkupPairsAll(nextCollection,_=>true)==expectedCustom &&
            oldCollection.Visits==nextCollection.Visits,"Unknown collection retains legacy count/enumerator semantics");
    }

    private sealed class CustomMarkupMembers(long[] ids,int count):IReadOnlyCollection<long>
    {
        public int Count=>count;
        public int Visits{get;private set;}
        public IEnumerator<long> GetEnumerator()
        {
            foreach(var id in ids){Visits++;yield return id;}
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }

    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }

    private static TextBox? Editor(DependencyObject root)
    {
        if (root is TextBox editor) return editor;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Editor(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
}

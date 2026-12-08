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

    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }

    private static TextBox? Editor(DependencyObject root)
    {
        if (root is TextBox editor) return editor;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (Editor(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }
}

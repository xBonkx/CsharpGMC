using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using static CostTabToolbarChecks;

internal static class EstimateToolbarChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run(EstimateView page, SqlConnection sql, int document, long position)
    {
        var grid = Named<DataGrid>(page, "EstimateGrid");
        Button Tool(string name) => Named<Button>(page, name);
        object? Field(string field) => typeof(EstimateView).GetField(field, Private)!.GetValue(page);
        bool Ready() => (int)Field("_pendingWrites")! == 0 && !(bool)Field("_refreshing")! &&
            !(bool)Field("_saveAwaitingReadback")! && page.ServerRevision == (string?)Field("_publishedEstimateRevision");
        void Settle(string action) => Wait(Ready, action);
        EditableEstimateRow Row() => grid.Items.OfType<EditableEstimateRow>().Single(r => !r.IsSystem && r.Id == position);
        void Select(EditableEstimateRow row, DataGridColumn? column = null)
        {
            grid.SelectedItems.Clear();
            grid.SelectedItem = row;
            grid.CurrentCell = new DataGridCellInfo(row, column ?? grid.Columns.Single(c => c.SortMemberPath == "name"));
        }
        UndoSnapshot Snapshot() => SqlServerUndo.Snapshot(sql, null, document)!;
        var gate = Field("_writeLock")!;
        void DelaySql(Action action)
        {
            ((Task)gate.GetType().GetMethod("WaitWithoutBaselineAsync")!.Invoke(gate, null)!).GetAwaiter().GetResult();
            try { action(); }
            finally { gate.GetType().GetMethod("Release")!.Invoke(gate, null); }
        }

        Settle("open estimate toolbar");
        Require(grid.Items.Count > 2500, "Large estimate fixture is visible");
        var initial = Snapshot();
        EstimateToolbarDesignChecks.Run(page);
        void CheckViewInk(string button, string glyph, bool active)
        {
            var control = Tool(button);
            control.UpdateLayout();
            EstimateToolbarDesignChecks.CheckGlyph(control, glyph);
            Require(control.Foreground.ToString() == (active ? "#FF1E40AF" : "#FF0F172A") &&
                control.Background.ToString() == (active ? "#FFE8F0FE" : "#FFFFFFFF") &&
                control.IsTabStop && control.FocusVisualStyle is not null && control.ToolTip is string,
                "View button colors, focus or tooltip: " + button);
        }
        CheckViewInk("GroupButton", "Layers", false);
        CheckViewInk("SortButton", "Sort", false);
        var scroll = Walk<ScrollViewer>(grid).First();
        grid.UpdateLayout();
        Select(Row());
        var sourceBeforeSort = grid.ItemsSource;
        scroll.ScrollToVerticalOffset(700);
        grid.UpdateLayout();
        var offset = scroll.VerticalOffset;
        Require(offset > 0, "Scroll fixture is away from the top");
        Choose(Tool("SortButton"), "По цене");
        CheckViewInk("SortButton", "Sort", true);
        grid.UpdateLayout();
        Require(ReferenceEquals(grid.SelectedItem, Row()), "Toolbar sort preserves the selected position");
        var priced = grid.Items.OfType<EditableEstimateRow>().Where(r => !r.IsSystem && !r.IsSub).First();
        Require(priced.Id == position, "Price toolbar applies numeric order within the system");
        var keptScroll = Math.Abs(scroll.VerticalOffset - offset) <= 8 && ReferenceEquals(grid.ItemsSource, sourceBeforeSort);
        Console.WriteLine($"Toolbar sort scroll: {offset:F0} -> {scroll.VerticalOffset:F0}");
        foreach (var (prefix, sort) in new[]
        {
            ("По номеру", EstimateViewProjection.ByNumber), ("По названию", EstimateViewProjection.ByName),
            ("По сумме", EstimateViewProjection.ByAmount), ("По количеству", EstimateViewProjection.ByQuantity)
        })
        {
            Choose(Tool("SortButton"), prefix);
            Require(EstimateViewProjection.SortField((string)Field("_temporarySort")!) == sort, "Sort command " + prefix);
        }
        Choose(Tool("SortButton"), "Сбросить сортировку");
        CheckViewInk("SortButton", "Sort", false);
        var priceColumn = grid.Columns.Single(c => c.SortMemberPath == "price");
        for (var i = 0; i < 3; i++)
        {
            var args = new DataGridSortingEventArgs(priceColumn);
            typeof(DataGrid).GetMethod("OnSorting", Private)!.Invoke(grid, new object[] { args });
            Require(args.Handled, "Estimate handles header sorting without WPF sorting formatted text");
        }
        Require(priceColumn.SortDirection is null, "Third header click restores document order");
        foreach (var mode in new[] { "Одинаковые позиции вместе", "По типу изделия", "Одним списком", "По системам" })
        {
            Choose(Tool("GroupButton"), mode);
            CheckViewInk("GroupButton", "Layers", mode != "По системам");
        }
        Choose(Tool("GroupButton"), "Свернуть все вложенные");
        Require(!grid.Items.OfType<EditableEstimateRow>().Any(r => r.IsSub), "Collapse hides components");
        Choose(Tool("GroupButton"), "Развернуть всё");
        Require(grid.Items.OfType<EditableEstimateRow>().Any(r => r.IsSub), "Expand shows components");
        var shown = grid.Items.Count;
        Click(Tool("NoPriceFilterButton"));
        Require(grid.Items.Count < shown && grid.Items.OfType<EditableEstimateRow>().Any(r => r.Name == "Каталожная ставка (пустая строка)"),
            "Missing-price filter works");
        Click(Tool("ResetViewButton"));
        Require(grid.Items.Count == shown, "Reset restores visible rows");
        var search = Named<TextBox>(page, "EstimateSearch");
        search.Text = "Каталожная ставка";
        Wait(() => grid.Items.Count < shown, "debounced estimate search");
        page.UpdateLayout();
        EstimateToolbarDesignChecks.CheckSearch(page, filled: true);
        Click(Walk<Button>(page).Single(b => b.IsVisible && Equals(b.ToolTip, "Очистить поиск по смете")));
        Require(grid.Items.Count == shown, "Search clear restores the table immediately");
        var purchase = Named<CheckBox>(page, "PurchaseToggle");
        var wasPurchase = purchase.IsChecked;
        purchase.IsChecked = wasPurchase != true;
        Require((grid.Columns.Single(c => c.SortMemberPath == "purchase").Visibility == Visibility.Visible) == (purchase.IsChecked == true),
            "Purchase toggle updates column visibility");
        EstimateToolbarDesignChecks.CheckGlyph(purchase, "Calculator");
        purchase.IsChecked = wasPurchase;
        Require((grid.Columns.Single(c => c.SortMemberPath == "purchase").Visibility == Visibility.Visible) == (wasPurchase == true),
            "Purchase toggle restores the original column visibility");
        EstimateToolbarDesignChecks.CheckGlyph(purchase, "Calculator");
        var columns = OpenMenu(Tool("EstimateColumnsButton"), () => Click(Tool("EstimateColumnsButton")));
        Require(columns.Items.OfType<MenuItem>().Any(item => item.IsEnabled), "Columns menu available");
        columns.IsOpen = false;
        var footer = Named<FrameworkElement>(page, "TotalsCards");
        var footerVisibility = footer.Visibility;
        Click(Tool("ToggleTotalsButton"));
        Require(footer.Visibility != footerVisibility, "Totals footer toggles");
        Click(Tool("ToggleTotalsButton"));
        Require(footer.Visibility == footerVisibility, "Totals footer toggles back");
        Require(initial.Equals(Snapshot()), "View controls do not write estimate SQL");
        Console.WriteLine("PASS Estimate views: sorting, grouping, filters, search, columns, purchase and totals.");

        Select(Row());
        var actions = OpenMenu(Tool("MoreActionsButton"), () => Click(Tool("MoreActionsButton")));
        Require(actions.Items.OfType<MenuItem>().Count(item => item.IsEnabled) > 3, "Document actions menu populated");
        actions.IsOpen = false;
        var arrow = Tool("AddOptionsButton");
        var add = OpenMenu(arrow, () =>
            ((IInvokeProvider)new ButtonAutomationPeer(arrow).GetPattern(PatternInterface.Invoke)!).Invoke());
        Require(add.Items.OfType<MenuItem>().Count(item => item.IsEnabled) >= 6, "Add menu populated");
        add.IsOpen = false;
        Require(initial.Equals(Snapshot()) && !grid.Items.OfType<EditableEstimateRow>().Any(r => r.IsPendingInsert),
            "Opening the split menu must not add a position");
        Console.WriteLine("Estimate dialog: catalog.");
        OpenModal<CatalogPickerWindow>(() => Click(Tool("CatalogAddButton")), dialog => dialog.DialogResult = false);
        var phase = OpenMenu(Tool("PhaseButton"), () => Click(Tool("PhaseButton")));
        Require(phase.Items.OfType<MenuItem>().Count(item => item.IsEnabled) == 6, "Preparation phase menu populated");
        phase.IsOpen = false;
        Console.WriteLine("Estimate dialog: properties.");
        OpenModal<ContractDialog>(() => Click(Tool("EditTitleButton")), dialog => dialog.DialogResult = false);
        var export = OpenMenu(Tool("ExportButton"), () => Click(Tool("ExportButton")));
        Require(export.Items.OfType<MenuItem>().Count(item => item.IsEnabled) >= 3, "Export formats enabled");
        export.IsOpen = false;
        Console.WriteLine("Estimate dialog: Excel and PDF.");
        CancelFilePicker(() => Choose(Tool("ExportButton"), "Excel — КП для заказчика"));
        CancelFilePicker(() => Choose(Tool("ExportButton"), "PDF — КП для заказчика"));
        Console.WriteLine("PASS Estimate dialogs: actions, add, catalog, stage, properties and two export pickers.");

        var beforeEdit = Snapshot();
        var row = Row();
        var source = grid.ItemsSource;
        Select(row, priceColumn);
        DelaySql(() =>
        {
            MaterialUndoAcceptanceChecks.EditCell(grid, row, c => c.SortMemberPath == "price", "680");
            Require(NumberText.Parse(Row().DisplayPriceText) == 680m && NumberText.Parse(Row().DisplayAmountText) == 680m,
                "Edited price and sum are visible before SQL");
            MaterialUndoAcceptanceChecks.EditCell(grid, Row(), c => c.SortMemberPath == "qty", "3");
            Require(NumberText.Parse(Row().DisplayAmountText) == 2040m && ReferenceEquals(grid.ItemsSource, source),
                "Second edit is visible on the same grid while the first write waits");
            Choose(Tool("SortButton"), "По цене");
            Require(ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(grid.SelectedItem, Row()),
                "Sorting remains available while edits wait for SQL");
            Choose(Tool("SortButton"), "Сбросить сортировку");
            Require(beforeEdit.Equals(Snapshot()), "Edits stay queued until writer gate opens");
        });
        Settle("save price and quantity");
        Require(Row().Source is { Price: 680m, Qty: 3m } && ReferenceEquals(source, grid.ItemsSource), "Confirmed edits keep ItemsSource");
        var edited = Snapshot();
        Click(Tool("UndoButton"));
        Wait(() => Ready() && Tool("RedoButton").IsEnabled, "undo edit");
        Require(!edited.Equals(Snapshot()) && ReferenceEquals(source, grid.ItemsSource), "Undo applies without emptying or replacing the grid");
        Click(Tool("RedoButton"));
        Wait(() => Ready() && edited.Equals(Snapshot()), "redo edit");

        Choose(Tool("GroupButton"), "Одинаковые позиции вместе");
        var group = grid.Items.OfType<EditableEstimateRow>().Single(r => r.IsGroup && r.Name == "Тестовая группа");
        DelaySql(() =>
        {
            MaterialUndoAcceptanceChecks.EditCell(grid, group, c => c.SortMemberPath == "price", "140");
            Wait(() => NumberText.Parse(group.DisplayAmountText) == 700m, "group amount is recalculated before SQL");
            Require(edited.Equals(Snapshot()), "Group edit has not entered SQL while the gate is held");
        });
        Settle("save grouped price");
        Require(grid.Items.OfType<EditableEstimateRow>().Any(r => r.IsGroup && r.Name == "Тестовая группа" &&
            NumberText.Parse(r.DisplayAmountText) == 700m), "Group amount matches the SQL readback");
        Click(Tool("UndoButton"));
        Wait(() => Ready() && edited.Equals(Snapshot()), "undo grouped price");
        Click(Tool("ResetViewButton"));

        Select(Row());
        DelaySql(() =>
        {
            Click(Tool("AddRowButton"));
            var draft = grid.Items.OfType<EditableEstimateRow>().Single(r => r.IsPendingInsert);
            Require(edited.Equals(Snapshot()), "Draft is visible before SQL");
            var nameColumn = grid.Columns.Single(c => c.SortMemberPath == "name");
            TextBox? Editor() => nameColumn.GetCellContent(draft) is { } content
                ? GridEditInteraction.FindTextEditor(content) : null;
            Wait(() => Editor() is not null, "draft opens its name editor");
            Editor()!.Text = "Позиция до ответа SQL";
            Require(grid.CommitEdit(DataGridEditingUnit.Cell, true) && grid.CommitEdit(DataGridEditingUnit.Row, true),
                "Draft accepts a name before SQL");
        });
        Wait(() => Ready() && !grid.Items.OfType<EditableEstimateRow>().Any(r => r.IsPendingInsert), "confirm added row");
        grid.CancelEdit(DataGridEditingUnit.Cell);
        grid.CancelEdit(DataGridEditingUnit.Row);
        Require(!edited.Equals(Snapshot()) && grid.Items.OfType<EditableEstimateRow>().Any(r => r.Name == "Позиция до ответа SQL"),
            "Added row and pre-commit name exist in SQL");
        Click(Tool("UndoButton"));
        Wait(() => Ready() && edited.Equals(Snapshot()), "undo added row");

        var toDelete = grid.Items.OfType<EditableEstimateRow>().Single(r => r.Name == "Другая позиция");
        Select(toDelete);
        DelaySql(() =>
        {
            OpenModal<DeletePositionsDialog>(() => typeof(EstimateView)
                .GetMethod("DeletePosition_Click", Private)!.Invoke(page, new object[] { grid, new RoutedEventArgs() }),
                dialog => Click(Named<Button>(dialog, "DeleteButton")));
            Require(!grid.Items.OfType<EditableEstimateRow>().Any(r => !r.IsSystem && r.Id == toDelete.Id),
                "Confirmed delete hides the selected position before SQL");
            Require(edited.Equals(Snapshot()), "Delete remains queued at the SQL gate");
        });
        Settle("save removal");
        Require(!edited.Equals(Snapshot()), "Deletion is confirmed");
        Click(Tool("UndoButton"));
        Wait(() => Ready() && edited.Equals(Snapshot()), "undo confirmed deletion");
        Console.WriteLine("PASS Estimate edits: price, amount, quantity, group edit, quick add with draft name, delete, undo and redo.");
        Require(keptScroll, "Toolbar sorting must not jump to the beginning");
    }

}

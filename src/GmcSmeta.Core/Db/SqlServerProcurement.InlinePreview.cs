namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    public sealed record InlineChange(long PositionId, string Field, string Input,
        decimal? Cost, DateTime? Due, string? Stage)
    {
        public static InlineChange Create(long id, string field, string input,
            decimal? cost, DateTime? due, string originalStage)
        {
            if (field is not ("supplier" or "stage" or "order_ref" or "cost_price" or "due_date" or "note"))
                throw new ArgumentOutOfRangeException(nameof(field));
            var stage = field == "stage" ? (input == "none" ? "" : input) :
                field == "order_ref" && input.Length > 0 && (originalStage is "" or "skip" or "plan") ? "ordered" : null;
            return new(id, field, input, cost, due?.Date, stage);
        }
        public string? Supplier => Field == "supplier" ? Input : null;
        public string? Order => Field == "order_ref" ? Input : null;
        public string? Note => Field == "note" ? Input : null;
        public bool ClearCost => Field == "cost_price" && Input.Length == 0;
        public bool ClearDue => Field == "due_date" && Input.Length == 0;
    }

    public static SqlServerDatabase.SaveResult SaveInlineChange(string connection, int contract,
        InlineChange edit, string revision, CellWriteBaseline? documentBaseline = null) =>
        SetProc(connection, contract, new[] { edit.PositionId }, edit.Supplier, edit.Stage,
            edit.Order, null, edit.Field == "cost_price" ? edit.Cost : null,
            edit.Field == "due_date" ? edit.Due : null, null, edit.Note, null, revision,
            clearCostPrice: edit.ClearCost, clearDueDate: edit.ClearDue, documentBaseline: documentBaseline);

    // Provisional row only, never a SQL receipt. Same status/flag rules as MapBuyRow.
    public static BuyRow PreviewInlineChange(BuyRow old, InlineChange edit, DateTime day)
    {
        if (old.PositionId != edit.PositionId || old.Work)
            throw new InvalidOperationException("Правка относится к другой позиции закупки.");
        var supplier = edit.Supplier ?? old.Supplier;
        var stage = edit.Stage ?? old.Stage;
        var source = edit.Stage is "shop_queued" or "shop_work" ? "shop" :
            !string.IsNullOrWhiteSpace(edit.Supplier)
                ? (edit.Supplier.Trim().StartsWith("цех", StringComparison.OrdinalIgnoreCase) ? "shop" : "buy")
                : old.Source;
        var cost = CostPriceForUpdate(old.CostPrice,
            edit.Field == "cost_price" && edit.Cost is decimal value ? Money.FromDouble((double)value) : null,
            edit.ClearCost);
        var due = DueDateForUpdate(old.DueDate, edit.Field == "due_date" ? edit.Due : null, edit.ClearDue);
        var status = StatusOf(old.Qty, old.Received, old.Issued, stage);
        var meta = StatusTable.First(s => s.Code == status);
        return old with
        {
            Supplier = supplier, Stage = stage, Source = source,
            CostPrice = cost, DueDate = due, OrderRef = edit.Order ?? old.OrderRef,
            Note = edit.Note ?? old.Note, Status = status, StatusLabel = meta.Label,
            StatusBg = meta.Bg, StatusFg = meta.Fg,
            Flags = FlagsOf(old.Qty, old.Received, old.Issued, old.Replacement,
                due, DueStateOf(status, due, day), old.OutOfKp)
        };
    }
}

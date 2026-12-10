using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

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
                field == "order_ref" ? StageForOrder(input, originalStage) : null;
            return new(id, field, input, cost, due?.Date, stage);
        }
        internal static string? StageForOrder(string input, string originalStage) =>
            input.Length > 0 && originalStage is "" or "skip" or "plan" ? "ordered" : null;

        public string? Supplier => Field == "supplier" ? Input : null;
        public string? Order => Field == "order_ref" ? Input : null;
        public string? Note => Field == "note" ? Input : null;
        public bool ClearCost => Field == "cost_price" && Input.Length == 0;
        public bool ClearDue => Field == "due_date" && Input.Length == 0;
    }

    public static SqlServerDatabase.SaveResult SaveInlineChange(string connection, int contract,
        InlineChange edit, string revision, CellWriteBaseline? documentBaseline = null,
        bool afterIsolatedConflict = false)
    {
        if (documentBaseline?.ContractId == contract &&
            documentBaseline.CanCompareProcurementInline(edit.PositionId, edit.Field))
            return SaveExistingInlineField(connection, contract, edit, revision, documentBaseline);
        if (afterIsolatedConflict)
            return SqlServerDatabase.SaveResult.Fail("Правка требует сверки закупок.", revision);
        return SetProc(connection, contract, new[] { edit.PositionId }, edit.Supplier, edit.Stage,
            edit.Order, null, edit.Field == "cost_price" ? edit.Cost : null,
            edit.Field == "due_date" ? edit.Due : null, null, edit.Note, null, revision,
            clearCostPrice: edit.ClearCost, clearDueDate: edit.ClearDue, documentBaseline: documentBaseline);
    }

    // Narrow existing-row route: unlike the general SetProc update, never
    // rewrite the other procurement fields (including rounded monetary values).
    private static SqlServerDatabase.SaveResult SaveExistingInlineField(string connection, int contract,
        InlineChange edit, string expectedRevision, CellWriteBaseline baseline)
    {
        RequirePilotWrite(connection);
        if (contract <= 0 || edit.PositionId <= 0 ||
            !CellWriteBaseline.SupportsProcurementInline(edit.Field) ||
            (edit.Field is not ("stage" or "order_ref") && edit.Stage is not null) ||
            (edit.Field == "order_ref" && (edit.Input.Length > 128 ||
                edit.Stage != baseline.ProcurementOrderStage(edit.PositionId, edit.Input))) ||
            (edit.Field == "stage" && edit.Stage is not ("" or "plan" or "ordered" or "shop_queued" or
                "shop_work" or "invoice" or "paid" or "fact" or "skip")) ||
            (edit.Field == "due_date" && !edit.ClearDue && edit.Due is null) ||
            (edit.Field == "cost_price" && !edit.ClearCost && edit.Cost is null))
            return SqlServerDatabase.SaveResult.Fail("Некорректная ячейка закупки.", expectedRevision);

        using var conn = SqlServerDatabase.Open(connection);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var revision = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrEmpty(revision))
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        try { EstimateMutationScope.RequireDocument(conn, tx, contract, allowLocked: false); }
        catch (DBConcurrencyException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, revision); }
        if (SqlServerWorkspace.IsKpArchived(conn, tx, contract))
            return SqlServerDatabase.SaveResult.Fail("КП архивировано.", revision);
        var before = SqlServerDatabase.ReadCellWriteBaseline(conn, tx, contract);
        if (before is null) return SqlServerDatabase.SaveResult.Fail("Документ удалён.", revision);
        var error = baseline.ProcurementInlineConflict(before, edit.PositionId, edit.Field, edit.Input, out var isolated);

        // A nonstandard schema could modify another row or document. Fail
        // closed rather than authorizing isolated continuation on that schema.
        using (var guard = new SqlCommand("""
            SELECT CASE WHEN
                OBJECTPROPERTY(OBJECT_ID(N'dbo.procurement'), 'TableHasUpdateTrigger')=0
                AND OBJECTPROPERTY(OBJECT_ID(N'dbo.meta'), 'TableHasUpdateTrigger')=0
                AND OBJECTPROPERTY(OBJECT_ID(N'dbo.change_log'), 'TableHasInsertTrigger')=0
                AND NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE
                    referenced_object_id IN (OBJECT_ID(N'dbo.procurement'), OBJECT_ID(N'dbo.meta'))
                    AND update_referential_action<>0)
                AND NOT EXISTS (SELECT 1 FROM sys.computed_columns)
            THEN 1 ELSE 0 END
            """, conn, tx))
            if (guard.ExecuteScalar() is not int allowed || allowed != 1)
                return SqlServerDatabase.SaveResult.Fail("Схема закупок требует полной сверки.", revision);
        if (error is not null)
            return SqlServerDatabase.SaveResult.Fail(error, revision) with { IsolatedCellConflict = isolated };

        object? value = edit.Field switch
        {
            "note" => edit.Input,
            "due_date" => edit.ClearDue ? null : edit.Due?.Date,
            "cost_price" => edit.ClearCost ? null : (double?)edit.Cost,
            "stage" => edit.Stage,
            "order_ref" => edit.Input,
            _ => throw new InvalidOperationException("Неизвестное поле закупки.")
        };
        var expected = before.WithProcurementInline(edit.PositionId, edit.Field, value);
        var changed = !expected.MatchesDocument(before);
        if (changed)
        {
            // Preserve legacy shop-source semantics without rewriting any
            // unrelated column (especially the invoice's exact raw price).
            var sourceUpdate = edit.Field == "stage"
                ? ",source=CASE WHEN @value IN (N'shop_queued',N'shop_work') THEN N'shop' ELSE pr.source END"
                : edit.Field == "order_ref" && edit.Stage is not null ? ",stage=@orderStage" : "";
            using var update = new SqlCommand(
                $"UPDATE pr SET [{edit.Field}]=@value{sourceUpdate},updated_at=SYSDATETIME(),updated_by=@user " +
                "FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id " +
                "JOIN dbo.systems sy ON sy.id=p.system_id " +
                "WHERE pr.position_id=@position AND sy.contract_id=@contract", conn, tx);
            var param = edit.Field switch
            {
                "note" => update.Parameters.Add("@value", SqlDbType.NVarChar, -1),
                "stage" => update.Parameters.Add("@value", SqlDbType.NVarChar, 16),
                "order_ref" => update.Parameters.Add("@value", SqlDbType.NVarChar, 128),
                "cost_price" => update.Parameters.Add("@value", SqlDbType.Float),
                _ => update.Parameters.Add("@value", SqlDbType.Date)
            };
            param.Value = value ?? DBNull.Value;
            if (edit.Field == "order_ref" && edit.Stage is not null)
                update.Parameters.Add("@orderStage", SqlDbType.NVarChar, 16).Value = edit.Stage;
            update.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = ChangeLog.CurrentUser;
            update.Parameters.Add("@position", SqlDbType.BigInt).Value = edit.PositionId;
            update.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract;
            if (update.ExecuteNonQuery() != 1)
                throw new DBConcurrencyException("Запись закупки изменилась во время сохранения.");
            using var log = new SqlCommand(
                "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details) " +
                "VALUES (@ts,@user,N'procurement',@id,N'update',@details)", conn, tx);
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", edit.PositionId);
            log.Parameters.AddWithValue("@details", $"{edit.Field}: {edit.Input}");
            log.ExecuteNonQuery();
        }
        var committedRevision = changed ? SqlServerDatabase.BumpPositionRevision(conn, tx) : revision;
        var after = changed ? SqlServerDatabase.ReadCellWriteBaseline(conn, tx, contract) : before;
        if (!expected.MatchesDocument(after))
            throw new DBConcurrencyException("Фактические изменения закупки не совпали с ожидаемыми.");
        var receipt = new SqlServerDatabase.SaveResult(true, null, committedRevision)
        {
            CellBefore = before.Snapshot, CellAfter = after!.Snapshot,
            CellBaseline = baseline.WithProcurementInline(edit.PositionId, edit.Field, value),
            CommittedDocumentBaseline = after,
            MergedConcurrentChanges = revision != expectedRevision || !baseline.MatchesDocument(before)
        };
        tx.Commit();
        return receipt;
    }

    // Do not turn creation of a procurement row, or an unexpected side
    // effect of a legacy writer, into an unscoped document Undo step.
    public static bool IsExistingInlineReceipt(InlineChange edit, UndoSnapshot before, UndoSnapshot after)
    {
        if (UndoCellPatch.TryCreate(before, after) is not { } patch ||
            UndoCellPatch.TryCreate(after, before) is null ||
            patch.ProcurementEdits.Count == 0) return false;
        return patch.ProcurementEdits.All(delta => delta.PositionId == edit.PositionId &&
            (delta.Field == edit.Field ||
             edit.Field == "supplier" && delta.Field is "supplier_id" or "source" ||
             edit.Field == "stage" && delta.Field == "source" ||
             edit.Field == "order_ref" && delta.Field == "stage"));
    }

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

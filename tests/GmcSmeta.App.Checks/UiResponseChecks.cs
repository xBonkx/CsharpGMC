using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

internal static class UiResponseChecks
{
    internal static void Run()
    {
        var source = new EstimateRow(RowKind.Position, 1, 0, 1, false, "1", "Труба", "м", 2m, 3m, 6m, 1m, false, "") { WorkPrice = 4m };
        var row = new EditableEstimateRow(source);
        foreach (var field in new[] { "qty", "price", "purchase_price", "work_price" })
        {
            var complete = row.BeginNumericPreview(field, "123,00");
            string Display() => field switch { "qty" => row.PreviewQtyText, "price" => row.PreviewPriceText,
                "purchase_price" => row.PreviewPurchaseText, _ => row.PreviewWorkText };
            Require(Display() == "123,00", field + " did not display immediately");
            Require(ReferenceEquals(source, row.Source) && row.Source.Qty == 2m && row.DisplayAmount == 6m,
                "Preview changed confirmed numeric inputs");
            complete(PendingCellOutcome.Uncertain);
            Require(Display() == "123,00", "Unknown commit lost input");
            complete(PendingCellOutcome.Rejected);
            Require(Display() != "123,00", "Rejected value remained displayed");
        }
        var ks = new KsRowVm { Now = "2", NowValue = 2m, NowRaw = "=1+1", Amount = "20,00" };
        var old = ks.BeginQuantityPreview("3", "30,00");
        var current = ks.BeginQuantityPreview("4", "40,00");
        ks.CompleteQuantityPreview(old, PendingCellOutcome.Rejected);
        Require(ks.DisplayNow == "4" && ks.Now == "2" && ks.NowValue == 2m && ks.NowRaw == "=1+1" && ks.DisplayAmount == "40,00" && ks.Amount == "20,00", "KS preview changed its basis or accepted late rollback");
        ks.CompleteQuantityPreview(current, PendingCellOutcome.Uncertain);
        Require(ks.DisplayAmount == "40,00" && ks.Amount == "20,00", "Unknown commit published a confirmed amount");
        ks.Now = "4";
        ks.Amount = "40,01";
        Require(ks.DisplayNow == "4" && ks.DisplayAmount == "40,01", "Authoritative KS publication failed");
        var refused = ks.BeginQuantityPreview("", "");
        Require(ks.DisplayAmount == "" && ks.Amount == "40,01", "Pending removal cleared the original");
        ks.CompleteQuantityPreview(refused, PendingCellOutcome.Rejected);
        Require(ks.DisplayAmount == "40,01", "Rejected clear lost the confirmed amount");
        var summary = new EstimateView.SummaryRow { PriceUnitText = "1", CostUnitText = "2", WorkCostText = "3", WorkSellText = "4" };
        var reject = summary.BeginSalePricePreview("99", "w_ucost");
        Require(summary.PreviewWorkCostText == "99" && summary.PreviewSalePriceText == "1" && summary.WorkCostText == "3", "SMR cost preview targeted another cell");
        reject(PendingCellOutcome.Rejected);
        Require(summary.PreviewWorkCostText == "3", "SMR cost rollback failed");
        summary.SupplierRaw = "Старый";
        var firstSupplier = summary.BeginSalePricePreview("Новый", "supplier");
        var secondSupplier = summary.BeginSalePricePreview("Другой", "supplier");
        firstSupplier(PendingCellOutcome.Rejected);
        secondSupplier(PendingCellOutcome.Uncertain);
        Require(summary.PreviewSupplierText == "Другой" && summary.SupplierRaw == "Старый",
            "Late supplier rejection or uncertain outcome changed the edit or its source");
        secondSupplier(PendingCellOutcome.Rejected);
        Require(summary.PreviewSupplierText == summary.SupplierText, "Unsubmitted supplier name remained displayed");
        summary.TotalCostText = "5"; summary.TotalSellText = "7";
        var transport = summary.BeginSalePricePreview("", "t_cost");
        Require(summary.PreviewTotalCostText == "" && summary.PreviewTotalSellText == "7" && summary.TotalCostText == "5",
            "Transport clear changed a different column or the authoritative row");
        transport(PendingCellOutcome.Confirmed);
        summary.ClearSalePricePreview();
        Require(summary.PreviewTotalCostText == "5", "Transport readback did not replace pending amount");
        CheckPreparedSummaryClear();
        CheckOrder();
        Console.WriteLine("PASS UI response: numeric/KS/SMR display, unchanged originals, late rollback and one-row Move/rollback without Reset");
    }

    private static void CheckPreparedSummaryClear()
    {
        EstimateView.SummaryRow Row(long id) => new() { PositionId = id, MemberIds = [id] };
        SqlWriteChange Change(SqlWriteEntity entity, long id, string field, object? to) =>
            new(new(entity, id, field), SqlWriteValue.From(5d), SqlWriteValue.From(to));
        var selected = new[] { Row(1), Row(2), Row(3), Row(4), Row(5),
            new EstimateView.SummaryRow { Kind = "system", PositionId = 3, MemberIds = [3] } };
        SqlWriteChange[] changes = [Change(SqlWriteEntity.Position, 3, "work_cost", null),
            Change(SqlWriteEntity.Position, 1, "work_cost", 0d), Change(SqlWriteEntity.Act, 2, "work_cost", null),
            Change(SqlWriteEntity.Position, 4, "price", 0d), Change(SqlWriteEntity.Position, 5, "work_sell", null),
            Change(SqlWriteEntity.Position, 900, "work_cost", null)];
        Require(EstimateView.SummaryNativeClearRows(selected, "work_cost", changes) is [var work] && ReferenceEquals(work, selected[2]),
            "Work clear preview included unselected rows, a heading, explicit zero or another entity");
        Require(EstimateView.SummaryNativeClearRows(selected, "price", changes) is [var price] && ReferenceEquals(price, selected[3]),
            "Customer price cleared to native zero did not display as empty");
        var notifications = new List<string?>();
        selected[0].PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        var receipt = selected[0].BeginSalePricePreview("Поставщик", "supplier");
        receipt(PendingCellOutcome.Uncertain);
        receipt(PendingCellOutcome.Rejected);
        Require(notifications.SequenceEqual(new[] { "PreviewSupplierText", "PreviewSupplierText" }),
            "Supplier preview invalidated unrelated columns or repainted on unknown outcome");
    }

    private static void CheckOrder()
    {
        var rows = new ObservableCollection<EstimateView.MaterialsRow>(Enumerable.Range(1, 1000)
            .Select(i => new EstimateView.MaterialsRow { PositionId = i, Num = i.ToString() }));
        var before = rows.ToArray();
        var grid = new DataGrid { ItemsSource = rows };
        var owner = typeof(EstimateView);
        var basisType = owner.GetNestedType("MaterialsOrderBasis", BindingFlags.NonPublic)!;
        var previewType = owner.GetNestedType("MaterialsOrderPreview", BindingFlags.NonPublic)!;
        var basis = Activator.CreateInstance(basisType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [null!, null!, grid, rows, before, before[0], new Func<bool>(() => true), new Func<bool>(() => true)], null)!;
        var preview = Activator.CreateInstance(previewType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [basis, rows, null!, null!, before[0], 0], null)!;
        var apply = owner.GetMethod("ApplyMaterialsOrder", BindingFlags.Static | BindingFlags.NonPublic)!;
        var moves = 0;
        rows.CollectionChanged += (_, e) => { Require(e.Action == NotifyCollectionChangedAction.Move, "Whole-table notification during a single-row move"); moves++; };
        var requested = before.Skip(1).Append(before[0]).Select(r => r.PositionId).ToArray();
        apply.Invoke(null, [preview, requested]);
        Require(moves == 1 && ReferenceEquals(grid.ItemsSource, rows) && ReferenceEquals(rows[^1], before[0]), "Move recreated the table or moved extra rows");
        apply.Invoke(null, [preview, before.Select(r => r.PositionId).ToArray()]);
        Require(moves == 2 && rows.SequenceEqual(before) && rows.Select(r => r.Num).SequenceEqual(Enumerable.Range(1, 1000).Select(i => i.ToString())), "Rollback lost references/order/numbering");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}

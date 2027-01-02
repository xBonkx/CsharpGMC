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
        if (Environment.GetEnvironmentVariable("GMC_A1343_EDITOR_FENCES") is { } editorFences)
        {
            if (editorFences != "1")
                throw new InvalidOperationException("A1343 requires its exact private editor-fence selector.");
            A1343EditorFenceChecks.Run();
            return;
        }
        SummaryFirstSupplierPreviewChecks.Run();
        SummaryTypedSupplierPreviewChecks.Run();
        SummarySelectedFirstSupplierChecks.Run();
        SummarySelectedTypedSupplierChecks.Run();
        SummaryVacantAddendumClearChecks.Run();
        SummaryPriceExchangeChecks.Run();
        SummaryTransportExchangeChecks.Run();
        SummaryWorkRenamePreviewChecks.Run();
        SummaryMaterialRenamePreviewChecks.Run();
        SummaryFoldedFilterOwnerChecks.Run();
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
        var summary = new EstimateView.SummaryRow { PriceUnitText = "1", CostUnitText = "2", WorkCostText = "3", WorkSellText = "4", TotalSellText = "5,00" };
        var cost = summary.BeginSalePricePreview("3,01", "m_ucost");
        var customer = summary.BeginSalePricePreview("4,21", "m_uprice");
        var costToken=summary.DisplayedPrice(false);var customerToken=summary.DisplayedPrice(true);
        summary.SetBurstPriceMoney(new() { CostUnitText = "3,01", PriceUnitText = "4,21", TotalSellText = "12,63" });
        Require(summary.PreviewCostText == "3,01" && summary.PreviewSalePriceText == "4,21" &&
            summary.PreviewTotalSellText == "12,63", "Both admitted prices must paint their exact joint forecast before ACK.");
        customer(PendingCellOutcome.Uncertain);
        Require(summary.PreviewCostText == "3,01" && summary.PreviewSalePriceText == "1" &&
            summary.PreviewTotalSellText == "5,00" && summary.PriceUnitText == "1" && summary.CostUnitText == "2" &&
            ReferenceEquals(summary.ShownMoney.Value,summary) && costToken?.Text=="3,01" && customerToken?.Text=="4,21" &&
            ReferenceEquals(summary.DisplayedPrice(false),costToken) && ReferenceEquals(summary.DisplayedPrice(true),customerToken),
            "Unknown receipt must hide its forecast and derived money without losing either exact input token or original.");
        summary.SetBurstPriceMoney(null);
        cost(PendingCellOutcome.Rejected);
        Require(summary.PreviewCostText == "2" && summary.PreviewSalePriceText == "1" && summary.DisplayedPrice(false) is null &&
            ReferenceEquals(summary.DisplayedPrice(true),customerToken),
            "Rejecting the purchase must retain the customer's unknown input for reconciliation, not its forecast.");
        customer(PendingCellOutcome.Rejected);
        Require(summary.DisplayedPrice(true) is null && summary.PreviewTotalSellText=="5,00", "Definite refusal restores the original and clears only its token.");
        var reject = summary.BeginSalePricePreview("99", "w_ucost");
        Require(summary.PreviewWorkCostText == "99" && summary.PreviewSalePriceText == "1" && summary.WorkCostText == "3", "SMR cost preview targeted another cell");
        reject(PendingCellOutcome.Rejected);
        Require(summary.PreviewWorkCostText == "3", "SMR cost rollback failed");
        summary.SupplierRaw = "Старый";
        var firstSupplier = summary.BeginSalePricePreview("Новый", "supplier");
        var secondSupplier = summary.BeginSalePricePreview("Другой", "supplier");
        var supplierState = SummaryPreviewState(summary, "supplier");
        var supplierToken = supplierState?.Current;
        firstSupplier(PendingCellOutcome.Rejected);
        Require(summary.PreviewSupplierText == "Другой" && summary.SupplierRaw == "Старый" &&
            ReferenceEquals(supplierState?.Current, supplierToken), "Late supplier rejection removed a newer edit or changed its source");
        secondSupplier(PendingCellOutcome.Uncertain);
        Require(summary.PreviewSupplierText == "Старый" && summary.SupplierRaw == "Старый",
            "Unknown supplier must not look like a confirmed assignment");
        RequireUncertain(SummaryPreviewState(summary, "supplier"), supplierToken, "Другой");
        secondSupplier(PendingCellOutcome.Rejected);
        Require(summary.PreviewSupplierText == summary.SupplierText && SummaryPreviewState(summary, "supplier") is null,
            "Unsubmitted supplier name or token remained after definite refusal");
        summary.TotalCostText = "5"; summary.TotalSellText = "7";
        var transport = summary.BeginSalePricePreview("", "t_cost");
        Require(summary.PreviewTotalCostText == "" && summary.PreviewTotalSellText == "7" && summary.TotalCostText == "5",
            "Transport clear changed a different column or the authoritative row");
        transport(PendingCellOutcome.Confirmed);
        summary.ClearSalePricePreview();
        Require(summary.PreviewTotalCostText == "5", "Transport readback did not replace pending amount");
        var markup = new EstimateView.SummaryRow { MarkupUnitCost = 0.03m, WorkSellText = "0,03", MarkupText = "0,00" };
        // Input can be 20%; price rounds to 0.04, so the actual displayed increase is 33.33%, not 20%.
        var result = EstimateView.SummaryMarkupText(markup.MarkupUnitCost, 0.04m);
        var receipt = markup.BeginSalePricePreview("0,04", "w_usell", result);
        Require(markup.PreviewMarkupText == "33,33" && markup.PreviewWorkSellText == "0,04" &&
                markup.WorkSellText == "0,03" && markup.MarkupText == "0,00", "Markup must reflect the prepared rounded retail");
        var markupToken = SummaryPreviewState(markup, "w_usell")?.Current;
        receipt(PendingCellOutcome.Uncertain);
        Require(markup.PreviewMarkupText == "0,00" && markup.PreviewWorkSellText == "0,03" &&
            markup.WorkSellText == "0,03" && markup.MarkupText == "0,00",
            "Unknown markup exposed derived rate or percentage before reconciliation");
        RequireUncertain(SummaryPreviewState(markup, "w_usell"), markupToken, "0,04");
        receipt(PendingCellOutcome.Rejected);
        Require(markup.PreviewWorkSellText == "0,03" && markup.PreviewMarkupText == "0,00",
            "Rejected markup left a fictitious pending percentage or rate");
        Require(EstimateView.SummaryMarkupText(0m, 4m) == "", "Undefined markup must stay blank");
        CheckPreparedSummaryClear();
        CheckPreparedSummaryGroupDisplay();
        CheckPreparedSummarySingleNativeRate();
        CheckMaterialsBulkMarkup();
        CheckMaterialsGroupAndTiles();
        CheckMaterialsExactAggregateSuffix();
        CheckMaterialsIndependentPrices();
        CheckMaterialsSupplierTree();
        CheckFilteredSummaryClearAndTransport();
        CheckPreparedSummaryDependentAmounts();
        var material = new EstimateView.MaterialsRow { PriceText = "1", MarkupText = "5", Supplier = "старый" };
        var projection = new EstimateView.MaterialsRow { PriceText = "14", MarkupText = "350", MarkupWarn = true };
        var mark = material.BeginSalePreview(projection.MarkupText, EstimateView.MaterialDisplayCell.Markup, projection);
        Require(material.PendingSaleText == "14" && material.PendingMarkupText == "350" && material.PendingMarkupWarn &&
            material.PriceText == "1" && material.MarkupText == "5", "Markup didn't paint the prepared retail and effective percent");
        material.CompleteSalePreview(mark, PendingCellOutcome.Uncertain);
        Require(material.PendingSaleText == "1" && material.PendingMarkupText == "5" && !material.PendingMarkupWarn &&
            material.PriceText == "1" && material.MarkupText == "5", "Unknown material markup retained hypothetical money");
        RequireUncertain(MaterialPreviewState(material), mark, "350");
        material.CompleteSalePreview(mark, PendingCellOutcome.Rejected);
        Require(material.PendingSaleText == "1" && material.PendingMarkupText == "5" && !material.PendingMarkupWarn, "Markup rejection lost original display");
        var supplier = material.BeginSalePreview("новый", EstimateView.MaterialDisplayCell.Supplier);
        material.CompleteSalePreview(mark, PendingCellOutcome.Rejected);
        Require(material.PendingSupplier == "новый" && material.Supplier == "старый", "Stale markup reply cleared new supplier");
        material.CompleteSalePreview(supplier, PendingCellOutcome.Rejected);
        Require(material.PendingSupplier == "старый", "Supplier rollback failed");
        var selected = new EstimateView.MaterialsRow { RowBackground = "#E8F0FE", NoteText = "ещё здесь" };
        var notifications = new List<string?>();
        selected.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        var color = selected.BeginSalePreview("#D4F0C8", EstimateView.MaterialDisplayCell.Color);
        selected.NotifySalePreview();
        Require(selected.RowBackground == "#D4F0C8" && !notifications.Contains(nameof(selected.PendingSaleText)),
            "Changing a menu color delayed paint or invalidated unrelated prices");
        selected.CompleteSalePreview(color, PendingCellOutcome.Uncertain);
        Require(selected.RowBackground == "#E8F0FE", "Unknown color looked like a confirmed new swatch");
        RequireUncertain(MaterialPreviewState(selected), color, "#D4F0C8");
        selected.CompleteSalePreview(color, PendingCellOutcome.Rejected);
        Require(selected.RowBackground == "#E8F0FE", "Rejected color lost original group fill");
        // A confirmed readback may arrive while the exact color is already
        // visible through its preview. Retiring that token must reveal the
        // new canonical backing, not the pre-command white row.
        var colorSource = new CostMaterialsPosition(7, 2, null, "Material", "unit", 1, 2, null, null, "", "", "", false);
        var liveColor = new EstimateView.MaterialsRow { PositionId = 7, SystemId = 2, Source = colorSource, RowBackground = "White" };
        var paintToken = liveColor.BeginSalePreview("#FFF1A8", EstimateView.MaterialDisplayCell.Color);
        liveColor.CompleteSalePreview(paintToken, PendingCellOutcome.Confirmed);
        Require(liveColor.RowBackground == "#FFF1A8", "Confirmed color must retain its provisional paint before readback");
        var colorAfter = colorSource with { CostColor = "#FFF1A8" };
        int colorNotifications = 0;
        liveColor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(liveColor.RowBackground)) colorNotifications++; };
        liveColor.ApplyPresentation(new EstimateView.MaterialsRow { PositionId = 7, SystemId = 2, Source = colorAfter,
            RowBackground = RowColorPalette.Background(colorAfter.CostColor) });
        Require(ReferenceEquals(liveColor.Source, colorAfter) && colorNotifications == 0 && liveColor.RowBackground == "#FFF1A8",
            "Canonical color readback repainted the already visible exact swatch or lost source ownership");
        liveColor.CompleteSalePreview(paintToken, PendingCellOutcome.Rejected); // existing native-readback preview retirement
        Require(liveColor.RowBackground == "#FFF1A8" && colorNotifications == 1,
            "Retiring the confirmed color preview exposed the obsolete canonical background");
        colorNotifications = 0;
        var originalColor = colorAfter with { CostColor = "" };
        liveColor.ApplyPresentation(new EstimateView.MaterialsRow { PositionId = 7, SystemId = 2, Source = originalColor,
            RowBackground = RowColorPalette.Background(originalColor.CostColor) });
        Require(liveColor.RowBackground == "White" && colorNotifications == 1 && ReferenceEquals(liveColor.Source, originalColor),
            "Unmasked canonical color change must notify once and retain the new owner");
        var clear = selected.BeginSalePreview("", EstimateView.MaterialDisplayCell.Note);
        selected.CompleteSalePreview(color, PendingCellOutcome.Rejected);
        Require(selected.PendingNoteText == "" && selected.NoteText == "ещё здесь", "Old menu reply erased the pending note clear");
        selected.CompleteSalePreview(clear, PendingCellOutcome.Rejected);
        Require(selected.PendingNoteText == "ещё здесь", "Rejected menu clear lost its original");
        var priced=new EstimateView.MaterialsRow {PriceText="123,45",AmountText="370,35",NoteText="старая"};
        priced.LinkMoney(new EstimateView.MaterialsRow {PriceText="111",AmountText="333"});
        var annotation=priced.BeginSalePreview("заказать",EstimateView.MaterialDisplayCell.Note);
        Require(priced.PendingSaleText=="111" && priced.PendingAmountText=="333" && priced.PendingNoteText=="заказать" &&
            priced.PriceText=="123,45" && priced.NoteText=="старая","A same-row note displaced the admitted graph price or its source");
        priced.LinkMoney(null);
        Require(priced.PendingSaleText=="123,45" && priced.PendingAmountText=="370,35" && priced.PendingNoteText=="заказать",
            "Withdrawing the graph discarded the independently accepted note");
        priced.CompleteSalePreview(annotation,PendingCellOutcome.Uncertain);
        Require(priced.PendingNoteText==priced.NoteText && priced.NoteText=="старая" &&
            priced.PendingSaleText=="123,45" && priced.PendingAmountText=="370,35",
            "Unknown note replayed the graph or exposed an unconfirmed annotation");
        RequireUncertain(MaterialPreviewState(priced), annotation, "заказать");
        priced.CompleteSalePreview(annotation,PendingCellOutcome.Rejected);
        Require(priced.PendingNoteText=="старая" && priced.PendingSaleText=="123,45","Independent note refusal lost either original");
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
        var token = SummaryPreviewState(selected[0], "supplier")?.Current;
        Require(notifications.SequenceEqual(new[] { "PreviewSupplierText" }), "Supplier admission repainted unrelated columns");
        notifications.Clear();
        receipt(PendingCellOutcome.Uncertain);
        Require(notifications.SequenceEqual(new[] { "PreviewSupplierText", "PreviewCostMark", "PreviewCostText",
            "PreviewPriceMark", "PreviewSalePriceText", "PreviewWorkCostMark", "PreviewMarkupText", "PreviewWorkCostText",
            "PreviewWorkSellMark", "PreviewMarkupText", "PreviewWorkSellText", "ShownMoney",
            "PreviewTotalCostText", "PreviewTotalSellText" }) && selected[0].PreviewSupplierText == selected[0].SupplierText,
            "Unknown supplier did not withdraw all potentially affected forecasts, or repainted identity columns");
        RequireUncertain(SummaryPreviewState(selected[0], "supplier"), token, "Поставщик");
        notifications.Clear();
        receipt(PendingCellOutcome.Rejected);
        Require(notifications.SequenceEqual(new[] { "PreviewSupplierText" }) && SummaryPreviewState(selected[0], "supplier") is null,
            "Definite supplier rejection failed to retire only its token");
    }

    private static void CheckMaterialsSupplierTree()
    {
        var a = new CostMaterialsPosition(1, 8, null, "A", "м", 1m, 4m, 2m, null, "Старый", "", "", false);
        var b = a with { Id = 2, Supplier = "Другой" };
        var hidden = b with { Id = 3, ParentId = 2 };
        var snapshot = new CostMaterialsData([(8, "S", false, null)], [a, b, hidden], 0m, null, false);
        var target = new HashSet<long> { 1 };
        var (rows, index) = EstimateView.BuildSupplierDisplayTree(snapshot, target, "Другой", 2, "sup_same", "name", new());
        var header = rows.Single(r => r.IsSystemHeader);
        Require(header.SupplierBranch == "Другой" && header.MemberIds.SequenceEqual(new long[] { 1, 2 }) &&
            rows.Count == 4 && rows.Count(r => r.IsGroup && !r.IsSystemHeader) == 1 &&
            snapshot.Positions[0].Supplier == "Старый", "Supplier draft split the wrong groups or mutated originals.");
        var moved = rows.Single(r => r.PositionId == 1);
        Require(moved.Parent is { IsGroup: true } merged && ReferenceEquals(merged.Parent, header),
            "Merged supplier preview did not restore both tree levels.");
        Require(index.FilterCurrent("Несуществующее", false, false, null).Count == 0 &&
            index.FilterCurrent("", false, false, 8).Count == 2, "Supplier projection lost search or nested disclosure.");
        var (cleared, _) = EstimateView.BuildSupplierDisplayTree(snapshot, target, "", 2, "sup", "kp", new());
        Require(cleared.Where(r => r.IsSystemHeader).Select(r => r.SupplierBranch).SequenceEqual(new[] { "Другой", "" }) &&
            cleared.All(r => r.PositionId != 3), "Clearing must put only moved roots in the final unspecified group.");
        object displayOnly = new EstimateView.SupplierDisplayRow(moved);
        var cell = new TextBlock();
        cell.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("PendingSupplier") { Source = displayOnly });
        Require(displayOnly is not EstimateView.MaterialsRow && cell.Text == "Другой",
            "Detached rows must support the real WPF binding without being accepted by editors.");
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var first = new SqlMaterialSupplierAbsence(2, 1, epoch, 8, 4, null, "A", "м", false, null, null) { OrdinaryRootForm = "kp" };
        var second = first with { PositionId = 2 };
        var choice = new SqlSupplierChoice(55, "Другой", epoch);
        string? Known(SqlMaterialSupplierCreateCommand cmd, HashSet<long> ids, Func<long, bool> vacant) =>
            EstimateView.KnownFirstSupplierTreeName(SqlWriteExecutor.Prepare(cmd.Intent, cmd), ids, vacant);
        var single = SqlMaterialSupplierCreateCommand.Create(nonce, first, choice, Guid.NewGuid(), Guid.NewGuid());
        var batch = SqlMaterialSupplierCreateCommand.CreateBatch(nonce, [first, second], choice, Guid.NewGuid(), Guid.NewGuid());
        var free = SqlMaterialSupplierCreateCommand.CreateByName(nonce, first, "ДРУГОЙ", Guid.NewGuid(), Guid.NewGuid());
        Require(Known(single, [1], _ => true) == choice.Name && Known(batch, [2, 1], _ => true) == choice.Name,
            "The first purchase and batch must use the exact supplier directory witness.");
        Require(Known(batch, [1], _ => true) is null && Known(batch, [1, 2], id => id == 1) is null &&
            Known(single, [2], _ => true) is null && Known(free, [1], _ => true) is null,
            "A partial cohort, stale absence, wrong ID or free text was treated as a confirmed destination.");
        var column = new DataGridTextColumn();
        var original = new EstimateView.SupplierSelection([("p1", column)], ("p1", column), new(10, 0));
        var projected = new EstimateView.SupplierSelection([], null, new(10, 0));
        var late = new EstimateView.SupplierSelection([("p2", column)], ("p2", column), new(25, 0));
        var unchanged = original.AfterRefusal(projected, projected with { Scroll = late.Scroll });
        Require(unchanged.Current == original.Current && unchanged.Scroll == late.Scroll &&
            ReferenceEquals(original.AfterRefusal(projected, late), late) && ReferenceEquals(original.AfterRefusal(late, projected), projected),
            "Refusal must keep a later selection, deselection or scroll, restoring the old hidden anchor only if untouched.");
        var row = new EstimateView.MaterialsRow { Supplier = "Старый" };
        var edit = row.BeginSalePreview("Ввод", EstimateView.MaterialDisplayCell.SupplierRequest);
        Require(row.PendingSupplier == "Ввод …" && row.Supplier == "Старый", "Unconfirmed supplier text resembled a canonical name.");
        row.CompleteSalePreview(edit, PendingCellOutcome.Uncertain);
        Require(row.PendingSupplier == "Старый" && row.Supplier == "Старый" && row.PendingSaleMarker == "?",
            "Unknown supplier request must withdraw the unconfirmed label and retain its ambiguity.");
        RequireUncertain(MaterialPreviewState(row), edit, "Ввод");
        row.CompleteSalePreview(edit, PendingCellOutcome.Rejected);
        Require(row.PendingSupplier == "Старый", "Rejected free-form supplier did not restore the previous name.");
    }

    private static void CheckMaterialsIndependentPrices()
    {
        var p = new CostMaterialsPosition(9, 2, null, "A", "м", 2m, 5m, 3m, null, "", "", "", false);
        var row = new EstimateView.MaterialsRow { PositionId = p.Id, PriceText = "5,00", CostText = "3,00", Source = p };
        var data = new CostMaterialsData([(2, "S", false, null)], [p], 0m, null, false);
        var totals = MaterialsTileTotals.CountBySystem(data.Positions);
        var sale = Cell("price", 5, 8, EstimateView.MaterialDisplayCell.Sale);
        var cost = Cell("purchase_price", 3, 2.5, EstimateView.MaterialDisplayCell.Cost);
        EstimateView.MaterialsRow Cell(string field, double expected, double desired, EstimateView.MaterialDisplayCell cell)
        {
            var change = new SqlWriteChange(new(SqlWriteEntity.Position, p.Id, field), SqlWriteValue.From(expected), SqlWriteValue.From(desired));
            var rendered = EstimateView.ProjectMaterialsMoney([change], field, new Dictionary<long, CostMaterialsPosition> { [p.Id] = p }, [row])[row];
            rendered.PreparedMoneyBatch!.Scalar = cell;
            return rendered;
        }
        var combined = row.ComposeScalarPrice(sale.PreparedMoneyBatch!, cost.PreparedMoneyBatch!);
        Require(combined is not null && row.ComposeScalarPrice(sale.PreparedMoneyBatch!,sale.PreparedMoneyBatch!) is null,
            "The pair must be two literal prices from one native source.");
        var a = row.BeginScalarPrice(sale.PriceText, EstimateView.MaterialDisplayCell.Sale, sale);
        var b = row.BeginScalarPrice(cost.CostText, EstimateView.MaterialDisplayCell.Cost, cost, combined);
        Require(row.PendingSaleText == "8,00" && row.PendingCostText == "2,50" && row.PendingAmountText == "16,00" &&
            row.PendingMarginText == "11,00" && row.PendingPurchaseAmount == "5,00", "A later purchase input lost the pending sale or used the old margin.");
        var posted = EstimateView.ProjectMaterialsAggregate(data, "kp", [], [cost.PreparedMoneyBatch!, sale.PreparedMoneyBatch!], totals, null, default);
        Require(posted?.Tiles.Cost == 5m && posted.Tiles.Rev == 16m && p.Price == 5m && p.Plan == 3m,
            "Reverse-order scalar contributions double-counted one shared root or changed the source.");
        row.CompleteSalePreview(a, PendingCellOutcome.Confirmed);
        Require(row.PendingMarginText == combined!.MarginText, "Earlier ACK replaced the accepted joint total.");
        row.CompleteSalePreview(b, PendingCellOutcome.Uncertain);
        Require(row.PendingMarginText == row.MarginText && row.PendingSaleStatus == "Исход неизвестен",
            "An uncertain receipt left a combined margin on screen.");
        row.CompleteSalePreview(a, PendingCellOutcome.Rejected);
        Require(row.PendingSaleText == "5,00" && row.PendingCostText == "3,00" && row.PendingMarginText == row.MarginText &&
            row.PendingSaleStatus == "Исход неизвестен", "Rejecting the sale exposed hypothetical money from a different, uncertain purchase.");
        RequireUncertain(MaterialScalarState(row, EstimateView.MaterialDisplayCell.Cost), b, "2,50");
        var another = row.BeginScalarPrice(sale.PriceText, EstimateView.MaterialDisplayCell.Sale, sale);
        row.CompleteSalePreview(a, PendingCellOutcome.Rejected);
        row.CompleteSalePreview(b, PendingCellOutcome.Rejected);
        Require(row.PendingSaleText == "8,00" && row.PendingCostText == "3,00" && row.PendingMarginText == "10,00",
            "A displaced old token or a purchase rejection removed the newer sale.");
        row.CompleteSalePreview(another, PendingCellOutcome.Rejected);
        Require(row.PendingSaleText == row.PriceText && row.PendingCostText == row.CostText &&
            EstimateView.ProjectMaterialsAggregate(data, "kp", [], [sale.PreparedMoneyBatch!, sale.PreparedMoneyBatch!], totals, null, default) is null,
            "Identical write columns must not compose.");
    }

    private static void CheckMaterialsGroupAndTiles()
    {
        var a = new CostMaterialsPosition(1, 8, null, "A", "м", 1.5m, 2m, 1m, null, "П", "", "", false);
        var b = a with { Id = 2, Qty = 2m, Price = 3m, Fact = 0m };
        var hidden = a with { Id = 3, ParentId = a.Id, Qty = 2m, Plan = 1.25m };
        var d = a with { Id = 4, SystemId = 9, Qty = 1m, Price = 5m, Plan = 2m, Name = "D" };
        var data = new CostMaterialsData([(8, "S", false, null), (9, "T", false, null)], [a,b,hidden,d], 10m, 4m, false);
        EstimateView.MaterialMoneyBatch Draft(CostMaterialsPosition original, CostMaterialsPosition next) =>
            new(new Dictionary<long, CostMaterialsPosition> { [original.Id] = original }, new Dictionary<long, CostMaterialsPosition> { [original.Id] = next });
        var first = Draft(a, a with { Qty = 2m, Price = 4m }); var second = Draft(b, b with { Price = 1m });
        var header = new EstimateView.MaterialsRow { IsSystemHeader = true, SystemId = 8 };
        var grouped = MaterialsTileTotals.CountBySystem(data.Positions);
        var together = EstimateView.ProjectMaterialsAggregate(data, "kp", [header], [first, second], grouped, null, default)!;
        var tiles = MaterialsTileTotals.IncludeTransport(together.Tiles, data.TransportAmount, data.TransportCost);
        Require(tiles == (25m, 10.5m, 25m) && together.Headers[header].AmountText == "10,00" &&
            together.Headers[header].CostSumText == "4,50", "Independent edits must compose; hidden components and transport must not disappear.");
        var laterOnly = EstimateView.ProjectMaterialsAggregate(data, "kp", [header], [second], grouped, null, default)!;
        Require(laterOnly.Tiles.Rev == 10m && laterOnly.Headers[header].AmountText == "5,00", "Rejecting one draft must not remove another.");
        var (tree, _) = EstimateView.BuildSupplierDisplayTree(data, new HashSet<long>(), "", 2, "sup_same", "name", new());
        var partial = EstimateView.ProjectMaterialsAggregate(data, "sup_same", tree, [first], null, MaterialsTileTotals.CountSnapshot(data.Positions), default)!;
        var group = tree.Single(r => !r.IsSystemHeader && r.IsGroup && r.MemberIds.Contains(a.Id));
        var supplier = tree.Single(r => r.IsSystemHeader);
        Require(partial.Headers[group].AmountText == "14,00" && partial.Headers[group].MarginText == "12,00" &&
            partial.Headers[supplier].CostSumText == "4,00" && a.Price == 2m && a.Qty == 1.5m,
            "The complete groups, including the untouched sibling and the destination supplier header, use native rounding.");
        Require(EstimateView.ProjectMaterialsAggregate(data, "kp", [header], [first, Draft(a, a with { Price = 9m })], grouped, null, default) is null &&
            EstimateView.ProjectMaterialsAggregate(data, "kp", [header], [Draft(a with { Name = "Old view" }, a)], grouped, null, default) is null,
            "Overlapping or stale drafts cannot produce a total.");
    }

    internal static void CheckMaterialsExactAggregateSuffix()
    {
        MaterialsFlatAggregateChecks.Run();
        var rows=Enumerable.Range(1,2501).Select(i=>new CostMaterialsPosition(i,i==2501?9:8,null,
            "A","m",2m,3m,1m,null,"","","",false)).ToArray();
        var data=new CostMaterialsData([(8,"S",false,null),(9,"T",false,null)],rows,0m,null,false);
        var h8=new EstimateView.MaterialsRow {IsSystemHeader=true,SystemId=8};
        var h9=new EstimateView.MaterialsRow {IsSystemHeader=true,SystemId=9};
        EstimateView.MaterialMoneyBatch Draft(CostMaterialsPosition original,CostMaterialsPosition next)=>new(
            new Dictionary<long,CostMaterialsPosition>{{original.Id,original}},new Dictionary<long,CostMaterialsPosition>{{original.Id,next}});
        var first=Draft(rows[0],rows[0] with {Qty=4m});
        var counts=MaterialsTileTotals.CountBySystem(data.Positions);
        var prefix=EstimateView.ProjectMaterialsAggregate(data,"kp",[h8],[first],counts,null,default,exactOnly:true)!;
        Require(prefix.ProjectedData is not null && prefix.KpCounts?.ExactDeltaSafe==true &&
            ReferenceEquals(prefix.KpCounts.Source,prefix.ProjectedData.Positions),"Retain the exact A display snapshot and counts.");
        foreach(var (i,header) in new[]{(1,h8),(2500,h9)})
        {
            var second=Draft(rows[i],rows[i] with {Plan=2m});
            var both=EstimateView.ProjectMaterialsAggregate(data,"kp",[h8,h9],[first,second],counts,null,default,exactOnly:true)!;
            var next=EstimateView.ExtendExactMaterialsAggregate(prefix,header,second,default);
            Require(next is not null && next.Tiles==both.Tiles && next.Headers.Count==both.Headers.Count &&
                next.Headers.All(p=>p.Value.AmountText==both.Headers[p.Key].AmountText && p.Value.CostSumText==both.Headers[p.Key].CostSumText),
                "A then B must exactly match canonical two-root amounts for same or different headers.");
            Require(ReferenceEquals(prefix.ProjectedData!.Positions[0],next!.ProjectedData!.Positions[0]) &&
                CostRowPreview.TryGetChangedIndices(prefix.ProjectedData.Positions,next.ProjectedData.Positions)?.SequenceEqual([i])==true &&
                ReferenceEquals(data.Positions[2],next.ProjectedData.Positions[2]),"The suffix replaces only B; A and every unrelated native reference remain owned.");
            if(i==2500)Require(ReferenceEquals(prefix.Headers[h8],next.Headers[h8]),"Distinct system keeps exact first header label.");
        }
        Require(EstimateView.ExtendExactMaterialsAggregate(prefix,h8,Draft(rows[0],rows[0] with {Price=9m}),default) is null &&
            EstimateView.ExtendExactMaterialsAggregate(prefix,h9,Draft(rows[1],rows[1] with {Price=9m}),default) is null &&
            EstimateView.ExtendExactMaterialsAggregate(prefix with {ProjectedData=data},h8,Draft(rows[1],rows[1] with {Price=9m}),default) is null,
            "A stale row, wrong system or unrelated snapshot/counts cannot acquire the display delta.");
    }

    private static void CheckMaterialsBulkMarkup()
    {
        var a = new CostMaterialsPosition(1, 8, null, "A", "м", 1m, 4m, 2m, null, "", "", "", false);
        var b = a with { Id = 2, Fact = 0m };
        var detail = new EstimateView.MaterialsRow { PositionId = 1, PriceText = "4,00", CostText = "2,00" };
        var other = new EstimateView.MaterialsRow { PositionId = 2 };
        var group = new EstimateView.MaterialsRow { IsGroup = true, MemberIds = [1, 2] };
        var partial = new EstimateView.MaterialsRow { IsGroup = true, MemberIds = [1, 3] };
        var header = new EstimateView.MaterialsRow { IsSystemHeader = true, IsGroup = true, MemberIds = [1, 2] };
        var sources = new Dictionary<long, CostMaterialsPosition> { [1] = a, [2] = b };
        EstimateView.MaterialsRow[] shown = [detail, other, group, partial, header];
        SqlWriteChange Change(long id, string field, double expected, double desired) =>
            new(new(SqlWriteEntity.Position, id, field), SqlWriteValue.From(expected), SqlWriteValue.From(desired));
        var sale = EstimateView.ProjectMaterialsMoney(
            [Change(1, "price", 4, 6), Change(2, "price", 4, 4)], "price", sources, shown);
        Require(sale.Count == 2 && sale[detail].PriceText == "6,00" && sale[detail].MarkupText == "200" &&
            sale[group].PriceText == "разные", "Bulk markup lost differing prices, or painted skipped, partial or header rows.");
        var plan = EstimateView.ProjectMaterialsMoney(
            [Change(1, "purchase_price", 2, 1), Change(2, "purchase_price", 2, 1)], "purchase_price", sources, shown);
        Require(plan[other].CostText == "0,00" && plan[group].CostText == "разные",
            "A planned price overrode an actual zero or hid a mixed group.");
        var projected = plan[detail];
        var token = detail.BeginSalePreview(projected.MarkupText, EstimateView.MaterialDisplayCell.Markup, projected);
        Require(detail.PendingCostText == "1,00" && detail.PendingMarkupText == "300" && detail.CostText == "2,00",
            "Reverse markup changed authoritative data or did not paint the purchase price.");
        detail.CompleteSalePreview(token, PendingCellOutcome.Uncertain);
        Require(detail.PendingCostText == "2,00" && detail.PendingMarkupText == detail.MarkupText,
            "Unknown reverse markup exposed a projected purchase price or percent.");
        RequireUncertain(MaterialPreviewState(detail), token, projected.MarkupText);
        detail.CompleteSalePreview(token, PendingCellOutcome.Rejected);
        Require(detail.PendingCostText == "2,00", "Rejected bulk markup did not restore the prior purchase price.");
        Require(plan[detail].AmountText == "4,00" && plan[group].CostSumText == "1,00" && plan[group].MarginText == "7,00",
            "A zero invoice or merged margin diverged from the Materials renderer.");
        var quantity = EstimateView.ProjectMaterialsMoney([Change(1, "qty", 1, 3), Change(1, "price", 4, 1)],
            "qty", new Dictionary<long, CostMaterialsPosition> { [1] = a }, [detail])[detail];
        var edit = detail.BeginSalePreview(quantity.MarkupText, EstimateView.MaterialDisplayCell.Markup, quantity);
        Require(detail.PendingAmountText == "3,00" && detail.PendingPurchaseAmount == "6,00" && detail.PendingMarginText == "-3,00" &&
            detail.PendingMarginNegative && detail.AmountText == "", "Compound qty+price lost the margin sign or changed the native amount.");
        detail.CompleteSalePreview(edit, PendingCellOutcome.Uncertain);
        Require(detail.PendingMarginText == detail.MarginText && detail.PendingMarginNegative == detail.MarginNegative &&
            detail.PendingAmountText == detail.AmountText && detail.PendingPurchaseAmount == detail.CostSumText,
            "Unknown compound quantity/price exposed a provisional amount or margin.");
        RequireUncertain(MaterialPreviewState(detail), edit, quantity.MarkupText);
        detail.CompleteSalePreview(edit, PendingCellOutcome.Rejected);
        Require(detail.PendingMarginText == detail.MarginText && !detail.PendingMarginNegative, "Refusal did not restore original margin.");
        var fact = a with { NativeProcurementId = 52, Fact = 0m };
        var invoice = new SqlWriteChange(new(SqlWriteEntity.Procurement, 52, "cost_price"), SqlWriteValue.From(0d), SqlWriteValue.From(null));
        var factSources = new Dictionary<long, CostMaterialsPosition> { [1] = fact };
        Require(EstimateView.ProjectMaterialsMoney([invoice], "cost_price", factSources, [detail])[detail].CostSumText == "2,00" &&
            EstimateView.ProjectMaterialsMoney([invoice with { Target = new(SqlWriteEntity.Procurement, 1, "cost_price") }], "cost_price", factSources, [detail]).Count == 0 &&
            EstimateView.ProjectMaterialsMoney([Change(1, "qty", 7, 3)], "qty", factSources, [detail]).Count == 0,
            "An absent invoice must fall back to plan; an incorrect purchase ID or stale quantity cannot produce a money preview.");
        Require(EstimateView.ProjectMaterialsMoney([Change(1, "price", 4, 6)], "price", sources, shown).Count == 0,
            "Incomplete money witnesses must not paint.");
    }

    private static void CheckPreparedSummaryGroupDisplay()
    {
        var group = new EstimateView.SummaryRow { Kind = "system", MemberIds = [1, 2] };
        var detail = new EstimateView.SummaryRow { PositionId = 1, MemberIds = [1], MarkupUnitCost = .03m, CostUnitText = "8,00" };
        var prices = new Dictionary<long, decimal?> { [1] = .04m };
        Require(EstimateView.PreparedSummaryMarkupLabel(group, prices) is null, "Partial markup must not change a group");
        Require(EstimateView.PreparedSummaryMarkupLabel(detail, prices) == ("0,04", "33,33"), "Detail must use the final rounded price");
        prices[2] = .04m;
        Require(EstimateView.PreparedSummaryMarkupLabel(group, prices)?.Sell == "0,04", "Full group must show a uniform rate");
        prices[2] = .05m;
        Require(EstimateView.PreparedSummaryMarkupLabel(group, prices)?.Sell == "", "A mixed group has no single rate");

        var marks = new Dictionary<long, bool> { [1] = true };
        Require(EstimateView.PreparedSummaryPlanClearLabel(group, marks) is null, "Partial plan must not clear group");
        var missing = EstimateView.PreparedSummaryPlanClearLabel(detail, marks);
        Require(missing is { Marked: true, Text: "—" }, "A missing planned cost with retail must show a dash");
        var receipt = detail.BeginSalePricePreview(missing!.Value.Text, "m_ucost", marked: missing.Value.Marked);
        var planToken = SummaryPreviewState(detail, "m_ucost")?.Current;
        Require(detail.PreviewCostMark && detail.PreviewCostText == "—" && detail.CostUnitText == "8,00",
            "Pending plan clear changed the confirmed row");
        receipt(PendingCellOutcome.Uncertain);
        Require(!detail.PreviewCostMark && detail.PreviewCostText == "8,00" && detail.CostUnitText == "8,00",
            "Unknown plan clear left the hypothetical mark or missing price on screen");
        RequireUncertain(SummaryPreviewState(detail, "m_ucost"), planToken, "—");
        receipt(PendingCellOutcome.Rejected);
        Require(!detail.PreviewCostMark && detail.PreviewCostText == "8,00", "Rejected plan clear must restore label and color");
        marks[2] = false;
        Require(EstimateView.PreparedSummaryPlanClearLabel(group, marks) is { Marked: false, Text: "" },
            "Headers with all plan values cleared stay blank, not missing");
        Require(EstimateView.PreparedSummaryPlanClearLabel(detail with { IsFact = true }, marks) is null,
            "An invoice fact must never be shown as cleared");
    }

    private static void CheckPreparedSummarySingleNativeRate()
    {
        var mounted=new EstimateView.SummaryRow{Kind="pos",PositionId=1,MemberIds=[1],SystemId=2,Name="QA",Unit="м"};
        const double raw=2.67499951d;
        var original=SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(1,2,"QA","м",1d,1d,
            4d,3d,5d,null,"","","",true,null));
        var data=new CostSummaryData([], [original], [], [], 0m);
        foreach(var (column,field,before) in new[]{("m_uprice","price",1d),("m_ucost","purchase_price",4d),
            ("w_ucost","work_cost",3d),("w_usell","work_sell",5d)})
        {
            var change=new SqlWriteChange(new(SqlWriteEntity.Position,1,field),SqlWriteValue.From(before),SqlWriteValue.From(raw));
            var rates=EstimateGroups.PreparedRates([1L],field,[change]);
            var money=SqlServerCostSummary.PreparedMoneyRows(data,[1L],[change]);
            Require(EstimateView.PreparedSummarySingleRateText(mounted,[1L],column,rates,money)==GmcSmeta.Core.Money.Format(GmcSmeta.Core.Money.FromDouble(raw)),
                "A standalone rate must use the native reader postimage rather than the typed decimal.");
            var stale=change with {Expected=SqlWriteValue.From(Math.BitIncrement(before))};
            var rejected=SqlServerCostSummary.PreparedMoneyRows(data,[1L],[stale]);
            Require(EstimateView.PreparedSummarySingleRateText(mounted,[1L],column,rates,rejected) is null,
                "A rounded-equal stale native source must not retain tentative text.");
            Require(EstimateView.PreparedSummarySingleRateText(mounted,[1L],column,null,money) is null,
                "A missing rate witness must not retain tentative text.");
        }
    }

    private static void CheckPreparedSummaryDependentAmounts()
    {
        var native = new CostSummaryRow(1, 2, "X", "м", 2m, "", 0m, 2.51m, 5m, 0m,
            true, false, false, true, null, 1.255m, 2.5m, null, false, null, false, false);
        var row = new EstimateView.SummaryRow { PositionId = 1, MemberIds = [1], TotalSellText = "1,23" };
        var rows = new Dictionary<long, CostSummaryRow> { [1] = native, [2] = native with { Id = 2 } };
        var complete = row.BeginSalePricePreview("1,26", money: new(() => EstimateView.PreparedSummaryMoneyLabel(row, rows)));
        Require(row.ShownMoney.Value.MatMarginText == "—" && row.ShownMoney.Value.WorkMarginNeg &&
            row.ShownMoney.Value.TotalLegacyMarginText == "-2,49" &&
            row.PreviewTotalSellText == "2,51" && row.TotalSellText == "1,23", "Financial label overwrote raw values or rounded from visible unit price");
        var moneyToken = row.DisplayedPrice(true);
        complete(PendingCellOutcome.Uncertain);
        Require(ReferenceEquals(row.ShownMoney.Value, row) && row.PreviewTotalSellText == "1,23" && row.TotalSellText == "1,23",
            "Unknown monetary total remained exposed instead of the authoritative row");
        RequireUncertain(SummaryPreviewState(row, "m_uprice"), moneyToken, "1,26");
        complete(PendingCellOutcome.Rejected);
        Require(ReferenceEquals(row.ShownMoney.Value, row) && row.PreviewTotalSellText == "1,23", "Refused preview should show confirmed totals again");
        var group = new EstimateView.SummaryRow { Kind = "system", MemberIds = [1, 2] };
        Require(EstimateView.PreparedSummaryMoneyLabel(group, rows)?.TotalSellText == "5,02", "Group must sum rounded position values");
        rows.Remove(2);
        Require(EstimateView.PreparedSummaryMoneyLabel(group, rows) is null, "Do not replace an incomplete group");
    }

    private static void CheckFilteredSummaryClearAndTransport()
    {
        var mask = new HashSet<string> { "nowcost", "noprice" };
        var row = new EstimateView.SummaryRow { WorkCostText = "8,00", MarkupText = "25,00" };
        foreach (var (field, marked) in new[] { ("work_cost", true), ("price", true), ("work_sell", false) })
        {
            var display = EstimateView.PreparedSummaryClearCell(field, mask)!.Value;
            Require(display.Cell.Marked == marked && display.Cell.Text == (marked ? "—" : ""), field + " wrong filtered label");
        }
        var cost = EstimateView.PreparedSummaryClearCell("work_cost", mask)!.Value;
        var receipt = row.BeginSalePricePreview(cost.Cell.Text, cost.Column, "", cost.Cell.Marked);
        var clearToken = SummaryPreviewState(row, cost.Column)?.Current;
        Require(row.PreviewWorkCostText == "—" && row.PreviewWorkCostMark && row.PreviewMarkupText == "" &&
            row.WorkCostText == "8,00" && !row.WorkCostMark, "Pending clear rewrote the confirmed basis");
        receipt(PendingCellOutcome.Uncertain);
        Require(row.PreviewWorkCostText == "8,00" && !row.PreviewWorkCostMark && row.PreviewMarkupText == "25,00" &&
            row.WorkCostText == "8,00" && !row.WorkCostMark, "Unknown clear still exposed hypothetical color or markup");
        RequireUncertain(SummaryPreviewState(row, cost.Column), clearToken, cost.Cell.Text);
        receipt(PendingCellOutcome.Rejected);
        Require(row.PreviewWorkCostText == "8,00" && !row.PreviewWorkCostMark && row.PreviewMarkupText == "25,00",
            "Rejected clear lost the confirmed color or markup");

        var transport = new EstimateView.SummaryRow { Kind = "extra", Name = "Транспорт", IsTransport = true,
            TotalCostText = "", TotalSellText = "12,00" };
        var extras = new[] { (transport.Name, 0m, 12m, "trans") };
        SqlWriteChange Move(object? before, object? after, bool cost = false) => new(new(SqlWriteEntity.Contract, 12, cost ? "transport_cost" : "transport_amount"),
            SqlWriteValue.From(before), SqlWriteValue.From(after));
        Require(EstimateView.PreparedSummaryTransportText(transport, extras, false, Move(12d, 15.15d)) == "15,15",
            "Special transport must paint the admitted customer amount, not the cost");
        Require(EstimateView.PreparedSummaryTransportText(transport, extras, true, Move(null, 0d, cost: true)) == "",
            "Zero and cleared cost must use the normal transport presentation");
        Require(EstimateView.PreparedSummaryTransportText(transport, extras, false, Move(13d, 99d)) is null &&
            EstimateView.PreparedSummaryTransportText(transport, [extras[0], extras[0]], false, Move(12d, 99d)) is null &&
            EstimateView.PreparedSummaryTransportText(transport with { TotalSellText = "" }, extras, false, Move(12d, 99d)) is null,
            "Ambiguous/mismatched transport must wait for readback");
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
        // Pure visible-order preview, not native admission: no fabricated Estimate or SqlSectionIdentity.
        var selected = new[] { before[0] };
        var ownerCurrent = false;
        var basis = Activator.CreateInstance(basisType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [null!, null!, grid, rows, before, before, selected, selected, false,
                new Func<bool>(() => ownerCurrent), new Func<bool>(() => true), new Func<bool>(() => true)], null)!;
        var preview = Activator.CreateInstance(previewType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [basis, rows, null!, Array.Empty<DataGridCellInfo>(), null!, 0], null)!;
        var apply = owner.GetMethod("ApplyMaterialsOrder", BindingFlags.Static | BindingFlags.NonPublic)!;
        var moves = 0;
        rows.CollectionChanged += (_, e) => { Require(e.Action == NotifyCollectionChangedAction.Move, "Whole-table notification during a single-row move"); moves++; };
        var requested = before.Skip(1).Append(before[0]).Select(r => r.PositionId).ToArray();
        apply.Invoke(null, [preview, requested]);
        Require(moves == 0 && ReferenceEquals(grid.ItemsSource, rows) && rows.SequenceEqual(before) &&
            rows.Select(r => r.Num).SequenceEqual(Enumerable.Range(1, 1000).Select(i => i.ToString())),
            "A retired owner displaced the original rows or numbering");
        ownerCurrent = true;
        apply.Invoke(null, [preview, requested]);
        Require(moves == 1 && ReferenceEquals(grid.ItemsSource, rows) && ReferenceEquals(rows[^1], before[0]), "Move recreated the table or moved extra rows");
        apply.Invoke(null, [preview, before.Select(r => r.PositionId).ToArray()]);
        Require(moves == 2 && rows.SequenceEqual(before) && rows.Select(r => r.Num).SequenceEqual(Enumerable.Range(1, 1000).Select(i => i.ToString())), "Rollback lost references/order/numbering");
    }

    private static PendingCellDisplay? SummaryPreviewState(EstimateView.SummaryRow row, string field)
    {
        var slots = typeof(EstimateView.SummaryRow).GetProperty("Prices", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.GetValue(row) as System.Collections.IDictionary;
        var entry = slots?[field];
        return entry?.GetType().GetProperty("Display")?.GetValue(entry) as PendingCellDisplay;
    }

    private static PendingCellDisplay? MaterialPreviewState(EstimateView.MaterialsRow row) =>
        typeof(EstimateView.MaterialsRow).GetField("_salePreview", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.GetValue(row) as PendingCellDisplay;

    private static PendingCellDisplay? MaterialScalarState(EstimateView.MaterialsRow row, EstimateView.MaterialDisplayCell cell)
    {
        var slots = typeof(EstimateView.MaterialsRow).GetField("_scalarSlots", BindingFlags.NonPublic | BindingFlags.Instance)
            ?.GetValue(row) as System.Collections.IDictionary;
        var entry = slots?[cell];
        return entry?.GetType().GetProperty("State")?.GetValue(entry) as PendingCellDisplay;
    }

    private static void RequireUncertain(PendingCellDisplay? state, PendingCellDisplay.Edit? token, string exact)
    {
        Require(state is not null && token is not null && ReferenceEquals(state.Current, token) && token.Text == exact &&
            state.Text == exact && state.ForecastText is null && !state.HasForecast && state.Status == "Исход неизвестен",
            "Unknown outcome lost its exact owned input token or exposed a forecast");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}

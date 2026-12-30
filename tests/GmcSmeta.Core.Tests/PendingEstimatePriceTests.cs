using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class PendingEstimatePriceTests
{
    [Theory]
    [InlineData((int)PendingCellOutcome.Rejected)]
    [InlineData((int)PendingCellOutcome.Uncertain)]
    public void SharedPurchaseReadsOnlyItsSourceTicketNeverChangesEditorOrKpMoney(int refused)
    {
        var native = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт",
            2m, 3m, 6m, 1m, false, "") { WorkPrice = 4m };
        var row = new EditableEstimateRow(native);
        var source = new PendingCellDisplay();
        var ticket = source.Begin("8,25");
        bool valid = true;
        var retire = row.ShareCostPrice(ticket, () => valid && ReferenceEquals(source.Current, ticket));
        Assert.Equal("8,25", row.PreviewPurchaseText);
        Assert.Equal(EstimateVisualPolicy.Money(1m), row.PurchaseText);
        Assert.Equal(6m, row.DisplayAmount);
        Assert.Same(native, row.Source);
        Assert.True(source.Complete(ticket, (PendingCellOutcome)refused));
        valid = false; // unknown retains the source token, but may not masquerade as confirmed.
        Assert.Equal(row.PurchaseText, row.PreviewPurchaseText);

        var next = source.Begin("9,50");
        row.ShareCostPrice(next, () => ReferenceEquals(next, source.Current));
        retire(); // stale owner must not clear a newer publication
        Assert.Equal("9,50", row.PreviewPurchaseText);
        Assert.True(source.Complete(next, PendingCellOutcome.Confirmed));
        Assert.Equal("9,50", row.PreviewPurchaseText);
        row.ClearPricePreview(); // real publication, not a second local commit
        Assert.Equal(row.PurchaseText, row.PreviewPurchaseText);
    }

    [Fact]
    public void EstimateColorPreviewDoesNotChangeSourceAndRestoresOnUncertainty()
    {
        var source = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт", 1, 1, 1, 1, false, "")
            { CostColor = "#FFF1A8" };
        var row = new EditableEstimateRow(source);
        var first = row.BeginColorPreview("#d4f0c8");
        Assert.Equal("#D4F0C8", row.RowColor);
        Assert.Equal("#FFF1A8", row.Source.CostColor);
        var clear = row.BeginColorPreview("");
        first(PendingCellOutcome.Rejected);
        Assert.False(row.HasRowColor);
        clear(PendingCellOutcome.Uncertain);
        Assert.Equal("#FFF1A8", row.RowColor);
        row.BeginColorPreview("#D4F0C8")(PendingCellOutcome.Confirmed);
        Assert.True(row.TryReuseAuthoritative(source));
        Assert.Equal("#FFF1A8", row.RowColor);
    }

    [Fact]
    public void ImmediatelyShowsValueThenRestoresConfirmedOnRefusal()
    {
        var state = new PendingCellDisplay();
        var ticket = state.Begin("56,00");
        Assert.Equal("56,00", state.Text);
        Assert.Equal("Сохраняется", state.Status);
        Assert.True(state.Complete(ticket, PendingCellOutcome.Rejected));
        Assert.Null(state.Text);
        Assert.Equal("", state.Status);
    }

    [Theory]
    [InlineData((int)PendingCellOutcome.Confirmed, "Записано: сверка")]
    [InlineData((int)PendingCellOutcome.Uncertain, "Исход неизвестен")]
    public void OnlyAuthoritativePublicationClearsRetainedValue(int outcome, string status)
    {
        var state = new PendingCellDisplay();
        var ticket = state.Begin("—");
        Assert.True(state.Complete(ticket, (PendingCellOutcome)outcome));
        Assert.Equal("—", state.Text);
        Assert.Equal(status, state.Status);
        Assert.True(state.Clear());
        Assert.Null(state.Text);
        Assert.False(state.Complete(ticket, PendingCellOutcome.Confirmed));
    }

    [Fact]
    public void LateRefusalCannotEraseANewerEditOfTheSameValue()
    {
        var state = new PendingCellDisplay();
        var first = state.Begin("42");
        var second = state.Begin("42");
        Assert.False(state.Complete(first, PendingCellOutcome.Rejected));
        Assert.Equal("Сохраняется", state.Status);
        Assert.True(state.Complete(second, PendingCellOutcome.Confirmed));
    }

    [Theory]
    [InlineData(0, 120)]
    [InlineData(120, 0)]
    public void PhysicalWorkPriceMarkerUsesExactAcceptedForecastUntilReadback(int before, int next)
    {
        var source = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт",
            2m, 3m, 6m, null, false, "") { WorkPrice = before };
        var row = new EditableEstimateRow(source);
        int notifications = 0;
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EditableEstimateRow.HasNoWorkPrice)) notifications++; };

        Assert.Equal(before == 0, row.HasNoWorkPrice);
        var settle = row.BeginNumericPreview("work_price", next == 0 ? "—" : $"{next},00", next);
        Assert.True(row.HasNoWorkPrice == (next == 0) && notifications == 1,
            $"forecast marker={row.HasNoWorkPrice}, notifications={notifications}");
        Assert.Same(source, row.Source);
        settle(PendingCellOutcome.Confirmed);
        Assert.Equal(next == 0, row.HasNoWorkPrice);
        Assert.Equal(2, notifications);
        row.ClearPricePreview();
        Assert.Equal(before == 0, row.HasNoWorkPrice);
        Assert.Equal(3, notifications);
        Assert.Equal((decimal)before, row.Source.WorkPrice);
    }

    [Theory]
    [InlineData(0, 120, (int)PendingCellOutcome.Rejected)]
    [InlineData(120, 0, (int)PendingCellOutcome.Rejected)]
    [InlineData(0, 120, (int)PendingCellOutcome.Uncertain)]
    [InlineData(120, 0, (int)PendingCellOutcome.Uncertain)]
    public void PhysicalWorkPriceMarkerRefusalOrUnknownRestoresAuthoritativeState(int before, int next, int outcome)
    {
        var source = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт",
            2m, 3m, 6m, null, false, "") { WorkPrice = before };
        var row = new EditableEstimateRow(source);
        int changes = 0;
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EditableEstimateRow.HasNoWorkPrice)) changes++; };

        var settle = row.BeginNumericPreview("work_price", next == 0 ? "—" : $"{next},00", next);
        Assert.Equal(next == 0, row.HasNoWorkPrice);
        settle((PendingCellOutcome)outcome);
        Assert.Equal(before == 0, row.HasNoWorkPrice);
        Assert.Equal(2, changes);
        Assert.Same(source, row.Source);
    }

    [Fact]
    public void PhysicalWorkPriceMarkerIgnoresStaleAndUnrelatedTokens()
    {
        var source = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт",
            2m, 3m, 6m, null, false, "") { WorkPrice = 120m };
        var row = new EditableEstimateRow(source);
        int changes = 0;
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EditableEstimateRow.HasNoWorkPrice)) changes++; };

        var old = row.BeginNumericPreview("work_price", "—", 0m);
        var current = row.BeginNumericPreview("work_price", "—", 0m);
        Assert.True(row.HasNoWorkPrice);
        old(PendingCellOutcome.Rejected);
        Assert.True(row.HasNoWorkPrice);
        Assert.Equal(2, changes);
        var qty = row.BeginNumericPreview("qty", "3", 3m);
        qty(PendingCellOutcome.Confirmed);
        Assert.Equal(2, changes);
        current(PendingCellOutcome.Uncertain);
        Assert.False(row.HasNoWorkPrice);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void WorkPriceMarkerDoesNotBroadenExcludedOrUnprovedRows()
    {
        var source = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт",
            2m, 3m, 6m, null, false, "") { WorkPrice = 0m };
        var unproved = new EditableEstimateRow(source);
        unproved.BeginNumericPreview("work_price", "120,00");
        Assert.True(unproved.HasNoWorkPrice);
        var group = new EditableEstimateRow(source) { GroupMemberIds = [1L, 2L] };
        group.BeginNumericPreview("work_price", "120,00", 120m);
        Assert.True(group.HasNoWorkPrice);

        var excluded = new[]
        {
            new EditableEstimateRow(source with { OutOfKp = true }),
            new EditableEstimateRow(source with { IsSub = true }),
            new EditableEstimateRow(source with { Kind = RowKind.System }),
            new EditableEstimateRow(source) { IsTypeHeader = true },
            new EditableEstimateRow(source) { IsPendingInsert = true }
        };
        foreach (var row in excluded)
        {
            int changes = 0;
            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EditableEstimateRow.HasNoWorkPrice)) changes++; };
            row.BeginNumericPreview("work_price", "—", 0m)(PendingCellOutcome.Confirmed);
            Assert.False(row.HasNoWorkPrice);
            Assert.Equal(0, changes);
        }
    }

    [Theory]
    [InlineData(0, 120)]
    [InlineData(120, 0)]
    public void OwnPhysicalSalePriceMarkerTakesPriorityOverBorrowedForecast(int borrowed, int own)
    {
        var source = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт",
            2m, 60m, 120m, null, false, "");
        var row = new EditableEstimateRow(source);
        int notifications = 0;
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EditableEstimateRow.HasNoPrice)) notifications++; };

        var release = row.ShareCostPrice(null, () => true, source with { Price = borrowed, Amount = 2m * borrowed });
        Assert.Equal(borrowed == 0, row.HasNoPrice);
        Assert.Equal(1, notifications);
        var text = own == 0 ? "—" : $"{own},00";
        var settle = row.BeginPricePreview(text, own);
        Assert.Equal(text, row.PreviewPriceText);
        Assert.True(row.HasNoPrice == (own == 0) && notifications == 2,
            $"forecast marker={row.HasNoPrice}, notifications={notifications}");
        Assert.Same(source, row.Source);
        settle(PendingCellOutcome.Confirmed);
        Assert.Equal(own == 0, row.HasNoPrice);
        Assert.Equal(3, notifications);
        settle(PendingCellOutcome.Uncertain);
        Assert.Equal(borrowed == 0, row.HasNoPrice);
        Assert.Equal(4, notifications);
        settle(PendingCellOutcome.Rejected);
        Assert.Equal(borrowed == 0, row.HasNoPrice);
        Assert.Equal(5, notifications);
        release();
        Assert.False(row.HasNoPrice);
        Assert.Equal(6, notifications);
        Assert.Same(source, row.Source);
    }

    [Fact]
    public void OwnPhysicalSalePriceMarkerIgnoresStaleAndUnprovedTokens()
    {
        var source = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт",
            2m, 120m, 240m, null, false, "");
        var row = new EditableEstimateRow(source);
        int notifications = 0;
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EditableEstimateRow.HasNoPrice)) notifications++; };

        var unproved = row.BeginPricePreview("—");
        Assert.False(row.HasNoPrice); // a label is not an admitted numeric value
        var old = row.BeginPricePreview("—", 0m);
        var current = row.BeginPricePreview("—", 0m);
        Assert.True(row.HasNoPrice);
        unproved(PendingCellOutcome.Rejected);
        old(PendingCellOutcome.Rejected);
        Assert.Equal(3, notifications);
        Assert.True(row.HasNoPrice);
        row.ClearPricePreview();
        Assert.False(row.HasNoPrice);
        Assert.Equal(4, notifications);
        current(PendingCellOutcome.Confirmed);
        Assert.Equal(4, notifications);
    }

    [Fact]
    public void OwnSalePriceMarkerDoesNotBroadenExcludedRows()
    {
        var source = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт",
            2m, 0m, 0m, null, false, "");
        var excluded = new[]
        {
            new EditableEstimateRow(source) { GroupMemberIds = [1L, 2L], GroupHasNoPrice = true },
            new EditableEstimateRow(source with { IsAreaSummary = true }),
            new EditableEstimateRow(source with { OutOfKp = true }),
            new EditableEstimateRow(source with { IsSub = true, ParentPositionId = 2 }),
            new EditableEstimateRow(source with { Kind = RowKind.System }),
            new EditableEstimateRow(source) { IsPendingInsert = true }
        };
        foreach (var row in excluded)
        {
            var original = row.HasNoPrice;
            int notifications = 0;
            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EditableEstimateRow.HasNoPrice)) notifications++; };
            row.BeginPricePreview("120,00", 120m)(PendingCellOutcome.Confirmed);
            Assert.Equal(original, row.HasNoPrice);
            Assert.Equal(0, notifications);
            var release = row.ShareCostPrice(null, () => true, row.Source);
            Assert.Equal(1, notifications); // preserve pre-existing borrowed display notification
            release();
            Assert.Equal(2, notifications);
        }
    }

    [Fact]
    public void ExactIndependentPendingAmountsComposeAndRollbackOnlyTheirOwnField()
    {
        var source = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "шт",
            2m, 3m, 6m, null, false, "") { WorkPrice = 4m };
        var row = new EditableEstimateRow(source);
        var qty = row.BeginNumericPreview("qty", "2,123", 2.12345m);
        var price = row.BeginNumericPreview("price", "5,01", 5.005m);
        var work = row.BeginNumericPreview("work_price", "1,23", 1.234m);
        Assert.Equal(Money.Round2(2.12345m * 5.005m), row.DisplayAmount);
        Assert.Equal(2.12345m * 1.234m, row.DisplayWorkAmount);
        Assert.Same(source, row.Source);
        Assert.Equal(6m, row.Source.Amount);
        price(PendingCellOutcome.Rejected);
        Assert.Equal(Money.Round2(2.12345m * 3m), row.DisplayAmount);
        Assert.Equal(2.12345m * 1.234m, row.DisplayWorkAmount);
        qty(PendingCellOutcome.Uncertain);
        work(PendingCellOutcome.Confirmed);
        Assert.True(row.TryReuseAuthoritative(source));
        Assert.Equal(6m, row.DisplayAmount);
        Assert.Equal(8m, row.DisplayWorkAmount);
    }

    [Theory]
    [InlineData("qty")]
    [InlineData("price")]
    public void ReturningSharedPairUsesThePreparedCanonicalAmountAlongsideItsOriginalKpToken(string first)
    {
        var native=new EstimateRow(RowKind.Position,1,1,1,false,"1","x","шт",2m,10m,20m,null,false,"");
        var row=new EditableEstimateRow(native);
        var original=first=="qty"?row.BeginNumericPreview("qty","3",3.00001m):row.BeginNumericPreview("price","12",12.00001m);
        var firstAmount=first=="qty"?30m:24m;
        Assert.Equal(firstAmount,row.DisplayAmount);
        // Same immutable calculated row, including its rounding decision.
        var joint=native with {Qty=first=="qty"?3.00001m:3m,Price=first=="price"?12.00001m:12m,Amount=36.00012m};
        var own=true; var retire=row.ShareCostPrice(null,()=>own,joint);
        Assert.Equal(joint.Amount,row.DisplayAmount); // use prepared amount rather than round again
        original(PendingCellOutcome.Confirmed);
        Assert.Equal(joint.Amount,row.DisplayAmount);
        own=false; Assert.Equal(firstAmount,row.DisplayAmount); // source owner gone
        retire(); Assert.Equal(firstAmount,row.DisplayAmount);
        Assert.Equal(2m,row.Source.Qty); Assert.Equal(10m,row.Source.Price);
    }

    [Theory]
    [InlineData("qty")]
    [InlineData("price")]
    public void MixedTotalsReturnRequiresExactRetainedRootAndSectionPreview(string field)
    {
        var native=new EstimateRow(RowKind.Position,1,1,1,false,"1","x","шт",2m,3m,6m,null,false,"");
        var root=new EditableEstimateRow(native);
        var section=new EditableEstimateRow(new(RowKind.System,0,0,0,false,"","Раздел","",0,0,6m,null,false,""));
        var edit=root.BeginNumericPreview(field,"4,00",4.000001m);
        Assert.True(root.OwnsRootNumberPreview(field,4.000001m));
        Assert.False(root.OwnsRootNumberPreview(field,4m)); // identical displayed text is not exact paint
        edit(PendingCellOutcome.Confirmed);
        Assert.True(root.OwnsRootNumberPreview(field,4.000001m));
        edit(PendingCellOutcome.Uncertain);
        Assert.False(root.OwnsRootNumberPreview(field,4.000001m));
        root.ClearPricePreview();
        Assert.False(root.OwnsRootNumberPreview(field,4.000001m));

        section.SetEditAmountPreview(false,8.000001m);
        Assert.Equal(6m,section.DisplayAmount); // acknowledged Source, not visible section postimage
        Assert.True(section.OwnsSectionAmountPreview(8.000001m));
        Assert.False(section.OwnsSectionAmountPreview(8m));
        section.SetEditAmountPreview(true);
        Assert.False(section.OwnsSectionAmountPreview(8.000001m));
        section.SetEditAmountPreview(false);
        Assert.False(section.OwnsSectionAmountPreview(8.000001m));
    }

    [Fact]
    public void WpfPriceEditorCannotApplyAnUnconfirmedBindingToFinancialModel()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App"))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var xaml = File.ReadAllText(Path.Combine(app, "EstimateView.xaml"));
        Assert.Contains("Binding PriceText, Mode=TwoWay, UpdateSourceTrigger=Explicit", xaml);
        Assert.Contains("Binding PreviewPriceText", xaml);
        Assert.Contains("Binding PreviewPriceStatus", xaml);
        var view = File.ReadAllText(Path.Combine(app, "EstimateView.PricePreview.cs"));
        Assert.DoesNotContain("PriceText =", view);
    }

    [Fact]
    public void ScopedGroupPriceUsesExactProjectedOwnerAndShowsOnlyAfterAdmission()
    {
        var app = AppResourceSource.AppDirectory();
        var preview = File.ReadAllText(Path.Combine(app, "EstimateView.PricePreview.cs"));
        Assert.Contains("row.IsVirtual && !row.IsGroup", preview);
        Assert.Contains("EstimateGrid.Items.Contains(row)", preview);
        Assert.Contains("row.GroupMemberIds.SequenceEqual(ids)", preview);
        Assert.Contains("ScopedIdentityHandoffReady()", preview);
        Assert.Contains("displayAccepted:", preview);
        Assert.Contains("if(group is not null && !groups.Contains(group,ReferenceEqualityComparer.Instance))ClearGroup(group)",preview);
        Assert.Contains("foreach(var header in groups) ClearGroup(header)",preview);
        Assert.Contains("header.ClearPricePreview()",preview);

        var cells = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedCells.cs"));
        var graph = File.ReadAllText(Path.Combine(app, "EstimateView.FinancialGraph.cs"));
        Assert.Contains("SubmitScopedGroupedPriceAsync(prepared, row, ids, field, input, HandoffCurrent, groupAmount, groupRates, groupMoney,linkedMoney,preparedRecovery)", graph);
        var groupDisplay = preview.Split("private Task SubmitScopedGroupedPriceAsync(")[1]
            .Split("private Action<PendingCellOutcome> BeginScopedColorPreview(")[0];
        Assert.Contains("ReferenceEquals(document, _estimate) && ReferenceEquals(metadata, _doc)",groupDisplay);
        Assert.Contains("SourceCurrent() && EstimateGrid.Items.Contains(row) && row.GroupKey == key && row.GroupMemberIds.SequenceEqual(ids)",groupDisplay);
        Assert.Contains("ownerBeforeAdmission: () => (ownerBeforeAdmission?.Invoke() ?? true) && OwnerCurrent() && ScopedIdentityHandoffReady()",groupDisplay);
        Assert.Contains("AcceptPreparedGroupPrice(row,members,field,input,nonce!", graph);
        Assert.Contains("displayAccepted: displayAccepted", cells);
        var row = File.ReadAllText(Path.Combine(app, "EditableEstimateRow.cs"));
        Assert.Contains("PreviewPriceStatus => IsGroup ? \"\"", row);
    }
    [Fact]
    public void ScopedGroupedWorkPriceUsesAcceptedPreviewWithoutEditingConfirmedText()
    {
        var app = AppResourceSource.AppDirectory();
        var xaml = File.ReadAllText(Path.Combine(app, "EstimateView.xaml"));
        Assert.Contains("Binding WorkText, Mode=TwoWay, UpdateSourceTrigger=Explicit", xaml);
        Assert.Contains("Binding PreviewWorkText", xaml);
        var preview = File.ReadAllText(Path.Combine(app, "EstimateView.PricePreview.cs"));
        Assert.Contains("field is \"price\" or \"purchase_price\" or \"work_price\";", preview);
        Assert.DoesNotContain("WorkText =", preview);
        var commit = File.ReadAllText(Path.Combine(app, "EstimateView.Cells.cs"));
        Assert.Equal(2, commit.Split("field is (\"price\" or \"qty\" or \"purchase_price\" or \"work_price\")",
            StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void TheTwoIdentityQuantityRoutesPaintTheActualAdmittedIntentAndNotAPreparedTextCopy()
    {
        var app=AppResourceSource.AppDirectory();
        var identity=File.ReadAllText(Path.Combine(app,"EstimateView.IdentityCells.cs"));
        var company=File.ReadAllText(Path.Combine(app,"EstimateView.CompanyQuantityQueue.cs"));
        var cells=File.ReadAllText(Path.Combine(app,"EstimateView.ScopedCells.cs"));
        Assert.Contains("command.PreparedEstimateQuantity(original,document,source)",identity);
        Assert.Contains("""BeginScopedPricePreview(row,"qty",input,nativeChange:quantity)""",identity);
        Assert.Contains("""displayAccepted:field!="qty" ? null""",identity);
        Assert.Contains("BeginAdmittedIdentityQuantityPreview(kp,doc,identityRow,identity,prepared,input,tentative",company);
        Assert.Contains("prepared,BeginAdmitted,",company);
        Assert.Contains("identityVisit==_scopedEstimateVisit",company);
        var reserve=cells.IndexOf("queue.EnqueueScoped(prepared, reservation)",StringComparison.Ordinal);
        var add=cells.IndexOf("burst.Accepted.Add(accepted)",reserve,StringComparison.Ordinal);
        var paint=cells.IndexOf("else accepted.PricePreview = beginPreview();",add,StringComparison.Ordinal);
        Assert.True(reserve>=0 && add>reserve && paint>add);
        Assert.Contains("outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome",identity);
    }

    [Fact]
    public void LinkedGroupedWorkPriceWaitsForAdmissionNotForSql()
    {
        var app = AppResourceSource.AppDirectory();
        var financial = File.ReadAllText(Path.Combine(app, "EstimateView.FinancialGraph.cs"));
        var price = financial.Split("private async Task SubmitFinancialInputAsync(", StringSplitOptions.None)[1]
            .Split("private async Task SubmitFinancialSummaryMarkupInputAsync(", StringSplitOptions.None)[0];
        Assert.Contains("var groupWork = row.IsGroup;", price);
        Assert.Contains("financial.PreparedEstimateGroupPreview(basis.Original,document,ids,field,input)",price);
        Assert.Contains("command.Adapter is SqlFinancialGraphCommand ? graph?.Edits",price);
        Assert.Contains("command.Adapter is SqlFinancialGraphCommand ? graph?.ProjectionChanges",price);
        var groupDisplay=File.ReadAllText(Path.Combine(app,"EstimateView.PricePreview.cs")).Split("private Task SubmitScopedGroupedPriceAsync(")[1];
        Assert.Contains("return SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input,",groupDisplay);
        Assert.Contains("displayAccepted: () =>",groupDisplay);
        Assert.Contains("if (!groupWork)", price);
        Assert.Contains("await SubmitScopedGroupedPriceAsync(prepared, row, ids, field, input, HandoffCurrent, groupAmount, groupRates, groupMoney,linkedMoney,preparedRecovery);", price);
        Assert.Contains("linked.PreviewLinkedClientMoney(document,CancellationToken.None,ids) is {} client",price);
        Assert.Contains("linkedMoney=client.Parent;",price);
        var accepted = groupDisplay.IndexOf("displayAccepted: () =>",StringComparison.Ordinal);
        var checkOwner = groupDisplay.IndexOf("if (!OwnerCurrent()) return;",accepted + 1,StringComparison.Ordinal);
        var checkLinked = groupDisplay.IndexOf("else if(linkedGroupMoney is {} linked && document is {MoneyFromStages:false})",accepted + 1,StringComparison.Ordinal);
        var paintLinked = groupDisplay.IndexOf("moneyPreview=BeginAdmittedFinancialFooterPreview(document,linked,SourceCurrent);",accepted + 1,StringComparison.Ordinal);
        Assert.True(accepted >= 0 && checkOwner > accepted && checkLinked > checkOwner && paintLinked > checkLinked);
        var queue = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedDiscount.cs"));
        var admitted = queue.IndexOf("completion = queue.EnqueueScoped(prepared, reservation);", StringComparison.Ordinal);
        var show = queue.IndexOf("displayAccepted?.Invoke();", admitted + 1, StringComparison.Ordinal);
        var ack = queue.IndexOf("var receipt = await completion;", admitted + 1, StringComparison.Ordinal);
        Assert.True(admitted >= 0 && show > admitted && ack > show);
    }

}

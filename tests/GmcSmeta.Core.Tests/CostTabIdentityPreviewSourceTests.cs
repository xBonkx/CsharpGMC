using GmcSmeta.App;

namespace GmcSmeta.Core.Tests;

public sealed class CostTabIdentityPreviewSourceTests
{
    [Theory]
    [InlineData("EstimateMaterialsPanel.xaml", "OneTime")]
    [InlineData("EstimateSummaryPanel.xaml", "OneWay")]
    public void TextPreviewIsOneWayDisplayOnly(string panel, string editorMode)
    {
        var grid = AppResourceSource.ReadSource(panel);
        Assert.Contains("Path=\"PreviewIdentityName\"", grid);
        Assert.Contains("Text=\"{Binding PreviewIdentityUnit}\"", grid);
        Assert.Contains("Text=\"{Binding PreviewQtyText}\"", grid);
        Assert.Contains("ClipboardContentBinding=\"{Binding QtyText}\"", grid);
        Assert.Contains("Text=\"{Binding QtyRaw, Mode=" + editorMode + "}\"", grid);
        Assert.Contains("ClipboardContentBinding=\"{Binding Name}\"", grid);
        Assert.Contains("ClipboardContentBinding=\"{Binding Unit}\"", grid);
        Assert.Contains("Text=\"{Binding Name, Mode=" + editorMode + "}\"", grid);
        Assert.Contains("Text=\"{Binding Unit, Mode=" + editorMode + "}\"", grid);
    }

    [Fact]
    public void ValidatedTextIsShownBeforeWorkerAndUsesTheExistingOutcome()
    {
        var source = AppResourceSource.ReadSource("EstimateView.CostTabIdentity.cs");
        var validation = source.IndexOf("ValidateCellInput(field, input,", StringComparison.Ordinal);
        var display = source.IndexOf("BeginCostTabIdentityPreview(row, field, trimmed)", StringComparison.Ordinal);
        var worker = source.IndexOf("await Task.Run(", StringComparison.Ordinal);
        Assert.True(validation >= 0 && validation < display && display < worker);
        Assert.Contains("ownerBeforeAdmission: () => Current() && ScopedIdentityHandoffReady(), cellOutcome: preview", source);
        Assert.Contains("NotifyPendingCellOutcome(preview, PendingCellOutcome.Rejected);", source);
    }

    [Fact]
    public void QuantityUsesTheDisplaySlotNotTheNativeEvidenceAcrossBothWriteRoutes()
    {
        var route = AppResourceSource.ReadSource("EstimateView.CostCompanyQuantity.cs");
        AssertOrdered(route, "preview=BeginCostTabQuantityPreview(row,value)", "await Task.Run");
        Assert.Contains("ownerBeforeAdmission:Current,cellOutcome:preview", route);
        Assert.Contains("NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected)", route);
        Assert.Contains("displayAccepted: () => { if (current()) preview = BeginPreparedCostTabQuantityPreview(row, ids, prepared); }", route);
        Assert.Contains("SubmitScalarCostTabQuantityAsync(prepared, ids", AppResourceSource.ReadSource("EstimateView.CostSummary.cs"));
        Assert.Contains("SubmitScalarCostTabQuantityAsync(prepared, ids", AppResourceSource.ReadSource("EstimateView.Materials.cs"));
    }

    [Fact]
    public void CompanyQuantitySettlesTheAcceptedProjectionInTheSameRowSlot()
    {
        var route = AppResourceSource.ReadSource("EstimateView.CostCompanyQuantity.cs");
        AssertOrdered(route,"var settle = preview;", "preview = outcome => settle(outcome);");
        AssertOrdered(route,"ownerBeforeAdmission:Current,cellOutcome:preview",
            "settle = BeginPreparedCostTabQuantityPreview(row, ids, prepared) ?? settle");
        Assert.Contains("WithSummaryAggregate(BeginCostTabIdentityPreview",route);
        Assert.Contains("return outcome => { quantity(outcome); moneyPreview(outcome); }",route);
        var slots = AppResourceSource.ReadSource("EstimateView.CostTabIdentity.Preview.cs");
        Assert.Contains("_costTabPreviews[display] = new(row, property, display, display.Begin(text))",slots);
        Assert.Contains("!ReferenceEquals(current, pending)) return;",slots);

        var display = new PendingCellDisplay();
        var input = display.Begin("0,125");
        var accepted = display.Begin("0,125");
        foreach (var old in new[]{PendingCellOutcome.Confirmed,PendingCellOutcome.Rejected,PendingCellOutcome.Uncertain})
            Assert.False(display.Complete(input,old));
        Assert.Same(accepted,display.Current);
        Assert.True(display.Complete(accepted,PendingCellOutcome.Uncertain));
        Assert.True(display.Complete(accepted,PendingCellOutcome.Rejected));
        Assert.Null(display.Current);
        var next = display.Begin("2");
        Assert.False(display.Complete(accepted,PendingCellOutcome.Rejected));
        Assert.Same(next,display.Current);
    }

    [Fact]
    public void OrdinaryNamesCanSupersedeOnlyTheirOwnUnpublishedReadbackOnEveryNativeGrid()
    {
        var common=AppResourceSource.ReadSource("EstimateView.ScopedCells.cs");
        Assert.Contains("OrdinaryIdentityTextPrefix(burst) && burst.Accepted.All(a=>OwnCellReceipt(burst,a))",common);
        Assert.Contains("SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(a.Command,next)",common);
        Assert.Contains("ids.Add(a.Id) && a.Id!=nextId && PendingOrConfirmedPrice(a)",common);
        Assert.Contains("ReferenceEquals(_scopedIdentityCursor,burst.Cursor)",common);
        var identity=AppResourceSource.ReadSource("EstimateView.CostTabIdentity.cs");
        Assert.Contains("readingOwn:resumingRead",identity);
        Assert.Contains("OrdinaryIdentityTextPrefix(burst,id)",identity);
        Assert.Contains("IdentityBurstReady(SummaryCostTabIdentity(row, column), row.PositionId, column, \"summary\",resumingRead)",
            AppResourceSource.ReadSource("EstimateView.CostSummary.cs"));
        Assert.Contains("IdentityBurstReady(MaterialsCostTabIdentity(row, field, visible), row.PositionId, field, \"materials\",probeReadback)",
            AppResourceSource.ReadSource("EstimateView.Materials.cs"));
        Assert.Contains("IdentityBurstReady(_scopedEstimateIdentity,row.Id,field,\"estimate\",resumingRead:true)",
            AppResourceSource.ReadSource("EstimateView.Cells.cs"));
    }

    [Fact]
    public void BothAuthoritativeReadersCaptureTheExactSettledPreviewBeforeRead()
    {
        var summary = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        var materials = AppResourceSource.ReadSource("EstimateView.Materials.cs");
        // The viewport can now consume a read-only prefix while the same
        // authoritative task completes. Capture the settled edits before
        // launching that task, not merely before awaiting it.
        AssertOrdered(summary, "CaptureCostTabIdentityReadback(materials: false)", "var read = Task.Run(async");
        AssertOrdered(summary, "var snapshot = await read;", "if (!ReadCurrent()) return;");
        AssertOrdered(summary, "if (!ScopedReadCurrent(snapshot.Cursor)) return;", "snapshot.Kinds, identityReadback);");
        AssertOrdered(materials, "CaptureCostTabIdentityReadback(materials: true)", "var read = SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct)");
        AssertOrdered(materials, "scoped = await read;", "if (ScopedLoadInvalid()) return;");
        AssertOrdered(materials, "if (ScopedLoadInvalid()) return;", "pricePreviewReadback, prewarm, identityReadback);");
        var summaryFeed = AppResourceSource.ReadSource("EstimateView.ScopedSummaryFeed.cs");
        var materialsFeed = AppResourceSource.ReadSource("EstimateView.ScopedMaterialsFeed.cs");
        AssertOrdered(summaryFeed, "_summaryRevision = revision;", "ClearCostTabIdentityPreview(identityReadback);");
        AssertOrdered(materialsFeed, "_materialsRevision = localRevision;", "ClearCostTabIdentityPreview(identityReadback);");
        Assert.Contains("ClearCostTabIdentityPreviewForTab(materials: false)", AppResourceSource.ReadSource("EstimateView.ScopedFeed.cs"));
        Assert.Contains("ClearCostTabIdentityPreviewForTab(materials: true)", AppResourceSource.ReadSource("EstimateView.ScopedFeed.cs"));
    }

    [Fact]
    public void ClearingAnEmptyUnitOrReceivingAnOldRefusalPreservesTheCurrentPreview()
    {
        var display = new PendingCellDisplay();
        var old = display.Begin("кг");
        var current = display.Begin("");
        Assert.False(display.Complete(old, PendingCellOutcome.Rejected));
        Assert.Equal("", display.Text);
        Assert.True(display.Complete(current, PendingCellOutcome.Uncertain));
        Assert.Equal("", display.Text);
        Assert.True(display.Complete(current, PendingCellOutcome.Rejected));
        Assert.Null(display.Text);
    }

    private static void AssertOrdered(string source, string first, string second)
    {
        var firstAt = source.IndexOf(first, StringComparison.Ordinal);
        Assert.True(firstAt >= 0 && source.IndexOf(second, firstAt, StringComparison.Ordinal) > firstAt);
    }
}

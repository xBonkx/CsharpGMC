using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class RejectedNumericBindingTests
{
    [Fact]
    public void RejectedPriceRestoresNativePrecisionAndDoesNotClearAnotherPreview()
    {
        var native = new EstimateRow(RowKind.Position, 1, 1, 1, false, "1", "x", "m",
            2.123456m, 12.345678m, Money.Round2(2.123456m * 12.345678m), 1m, false, "");
        var row = new EditableEstimateRow(native);
        var originalText = row.PriceText;
        var qty = row.BeginNumericPreview("qty", "3,25", 3.250001m);
        var previewAmount = row.DisplayAmount;
        row.PriceText = "x"; // WPF's BindingGroup wrote the rejected raw text.
        row.RestoreRejectedNumericText("price", "x");
        Assert.Equal(originalText, row.PriceText);
        Assert.Equal(originalText, row.PreviewPriceText);
        Assert.Equal(previewAmount, row.DisplayAmount);
        Assert.True(row.OwnsRootNumberPreview("qty", 3.250001m));
        qty(PendingCellOutcome.Rejected);
        Assert.Equal(native.Amount, row.DisplayAmount);
        Assert.Same(native, row.Source);
        row.PriceText = "77";
        row.RestoreRejectedNumericText("price", "x");
        Assert.Equal("77", row.PriceText); // late rejection cannot replace a newer raw field.
    }
}

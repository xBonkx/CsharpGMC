namespace GmcSmeta.Core.Tests;

public sealed class CatalogPickerQuantitySourceTests
{
    [Fact]
    public void CatalogQuantityUsesSharedNumberTextWithOriginalPositiveAndOwnershipGates()
    {
        var source = AppResourceSource.ReadSource("CatalogPickerWindow.cs");
        var accept = source.IndexOf("private void Accept()", StringComparison.Ordinal);
        var owner = source.IndexOf("!OwnerCurrent() || !CommitPageEdit() || !OwnerCurrent()", accept, StringComparison.Ordinal);
        var qty = source.IndexOf("if (!TryQty(row.Qty, out var qty) || qty <= 0)", owner, StringComparison.Ordinal);
        var offer = source.IndexOf("row.ScopedOffer is not {EstimateOffer:not null}", qty, StringComparison.Ordinal);
        var recheck = source.IndexOf("if(!OwnerCurrent()) return;", offer, StringComparison.Ordinal);
        var result = source.IndexOf("DialogResult = true;", recheck, StringComparison.Ordinal);
        var parser = source.IndexOf("private static bool TryQty(string text, out decimal qty)", result, StringComparison.Ordinal);
        Assert.True(accept >= 0 && owner > accept && qty > owner && offer > qty &&
            recheck > offer && result > recheck && parser > result);
        Assert.Contains("var parsed = GmcSmeta.Core.NumberText.Parse(text);", source[parser..]);
        Assert.Contains("qty = parsed.GetValueOrDefault();", source[parser..]);
        Assert.Contains("return parsed.HasValue;", source[parser..]);
        Assert.DoesNotContain("decimal.TryParse", source[parser..]);
    }
}

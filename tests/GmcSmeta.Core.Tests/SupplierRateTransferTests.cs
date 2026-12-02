using System.Collections.Immutable;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SupplierRateTransferTests
{
    private static RateRow Row(int id, decimal? purchase, string supplier) => new(id, id, "Клапан", "1", "шт",
        ImmutableArray.Create("Вентиляция"), "", null, "", null, 1,
        ImmutableArray.Create<decimal?>(10, 20, purchase, 200), "") { Supplier = supplier, SupplierId = 7 };
    private static TransferRow Preview(decimal? current = null, string target = "", string source = "ВентСнаб", bool overwrite = false,
        int[]? fields = null, bool excluded = false)
    {
        var data = new TransferData(new RateDocument(1, "Source", 1, (false, 0), 0, [Row(1, 100, source)]),
            new RateDocument(2, "Target", 2, (false, 0), 0, [Row(2, current, target)]), ImmutableHashSet<int>.Empty);
        return Assert.Single(RateTransfer.MakePreview(data, fields ?? RateFields.Material, overwrite,
            excluded: excluded ? ImmutableHashSet.Create(1) : null));
    }
    [Fact] public void PurchaseAndSupplierTransferTogether() { var r = Preview(); Assert.Equal("ВентСнаб", r.SupplierChange); Assert.True(r.HasChanges); }
    [Fact] public void EqualPriceCanFillSupplierOnly() { var r = Preview(100); Assert.Empty(r.Changes); Assert.Equal("ВентСнаб", r.SupplierChange); Assert.True(r.HasChanges); }
    [Fact] public void DifferentRetainedPurchaseDoesNotAcquireSupplier() => Assert.Null(Preview(50).SupplierChange);
    [Fact] public void ExistingSupplierRequiresOverwrite() { Assert.Null(Preview(target: "Другой").SupplierChange); Assert.Equal("ВентСнаб", Preview(50, "Другой", overwrite: true).SupplierChange); }
    [Theory] [InlineData("")] [InlineData("   ")] public void BlankSourceNeverErasesSupplier(string source) => Assert.Null(Preview(50, "Другой", source, true).SupplierChange);
    [Fact] public void WorkModeDoesNotTransferSupplier() => Assert.Null(Preview(fields: RateFields.Work).SupplierChange);
    [Fact] public void ExcludedRowDoesNotTransferSupplier() => Assert.Null(Preview(excluded: true).SupplierChange);
    [Fact] public void SupplierChangesInvalidatePreview()
    {
        var a = new RateDocument(1, "Source", 1, (false, 0), 0, [Row(1, 100, "Один")]);
        var b = a with { Rows = [Row(1, 100, "Два")] };
        Assert.NotEqual(new TransferData(a, a, ImmutableHashSet<int>.Empty), new TransferData(b, a, ImmutableHashSet<int>.Empty));
    }
}

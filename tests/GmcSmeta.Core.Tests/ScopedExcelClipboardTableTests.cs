namespace GmcSmeta.Core.Tests;

public sealed class ScopedExcelClipboardTableTests
{
    [Fact]
    public void CompleteExternalRowsKeepDecimalsNotesAndMissingPurchasePrices()
    {
        const string text = "Наименование\tЕд.\tКоличество\tЦена\tЗакупка\tПримечание\r\n" +
            "Хомут\tшт\t2,5\t10,25\t\t\"склад\tстрока\r\nпродолжение\"\r\n" +
            "Труба\tм\t3\t0\t0\tуточнить";
        var parsed = GmcSmeta.Core.Db.PastedPositions.Parse(text);
        var copied = GmcSmeta.Core.Db.PastedPositions.AsOrdinaryCopyRows(parsed);
        Assert.Equal(2, copied.Length);
        Assert.Equal(2.5m, copied[0].Qty);
        Assert.Equal(10.25m, copied[0].Price);
        Assert.Null(copied[0].PurchasePrice);
        Assert.Contains("склад\tстрока", copied[0].Note);
        Assert.Contains("продолжение", copied[0].Note);
        Assert.Equal(0m, copied[1].PurchasePrice);
        Assert.All(copied, row =>
        {
            Assert.Null(row.Children);
            Assert.Null(row.WorkPrice);
            Assert.Equal("", row.Formulas);
        });
    }

    [Fact]
    public void ScopedExternalTableDoesNotEnterLegacyPasteOrNumericWrite()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var code = File.ReadAllText(Path.Combine(app, "EstimateView.Clipboard.cs"));
        var numeric = code.IndexOf("PasteNumbers(values)", StringComparison.Ordinal);
        var scoped = code.IndexOf("await PasteScopedExcelTableAsync(", numeric, StringComparison.Ordinal);
        var legacy = code.IndexOf("await PasteExcelAsync(text)", numeric, StringComparison.Ordinal);
        Assert.True(numeric >= 0 && scoped > numeric && legacy > scoped);
        var route = File.ReadAllText(Path.Combine(app, "EstimateView.ExcelClipboard.cs"));
        Assert.Contains("expectedSequence == ClipboardMenuMetadata.Sequence", route);
        var preview = route.IndexOf("ConfirmExcelPaste(", StringComparison.Ordinal);
        var recheck = route.IndexOf("!Current()", preview, StringComparison.Ordinal);
        var insert = route.IndexOf("await InsertScopedClipboardRootAsync(", recheck, StringComparison.Ordinal);
        Assert.True(preview >= 0 && recheck > preview && insert > recheck);
        Assert.Contains("duplicateSelectionCurrent: Current", route);
        Assert.DoesNotContain("SqlServerDatabase.PastePositions(", route);
    }
}

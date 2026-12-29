namespace GmcSmeta.Core.Tests;

public sealed class MaterialsPendingInvoiceFactSourceTests
{
    [Fact]
    public void OrdinaryInvoiceFactPreviewsTheExactPreparedValueOnlyInItsOwnCell()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string App(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));

        var preview = App("EstimateView.Materials.PricePreview.cs");
        Assert.Contains("public string PendingFactText", preview);
        Assert.Contains("IsMaterialInvoiceFact: true", preview);
        Assert.Contains("SqlWriteEntity.Procurement, procurement, \"cost_price\"", preview);
        Assert.Contains("prepared.Intent.Changes[0].Desired.Value", preview);
        Assert.Contains("null => \"\"", preview);
        Assert.Contains("MatMoney(Money.FromDouble(native))", preview);
        Assert.Contains("row.IsGroup || row.IsSub || row.IsSystemHeader", preview);
        Assert.Contains("BeginMaterialsPricePreview(editor, text, fact: true)", preview);
        Assert.Contains("preview.SettledAfter <= readback", preview);

        var route = App("EstimateView.Materials.cs");
        var fact = route.IndexOf("BeginMaterialsInvoiceFactPreview(editor, prepared)", StringComparison.Ordinal);
        Assert.True(fact >= 0);
        Assert.Contains("ownerBeforeAdmission: InlineOwnerCurrent", route[fact..]);
        Assert.Contains("cellOutcome: acceptedText ? outcome=>pricePreview?.Invoke(outcome) : pricePreview", route[fact..]);
        Assert.Contains("var acceptedText = field is \"cost_note\" or \"unit\";",route[..fact]);
        Assert.Contains("field == \"cost_price\" && !row.IsGroup && !row.IsSub",route[..fact]);
        var xaml = App("EstimateMaterialsPanel.xaml");
        Assert.Contains("Text=\"{Binding PendingFactText}\"", xaml);
        Assert.Contains("ClipboardContentBinding=\"{Binding FactText}\"", xaml);
        Assert.Contains("Text=\"{Binding FactRaw, Mode=OneTime}\"", xaml);
    }
}

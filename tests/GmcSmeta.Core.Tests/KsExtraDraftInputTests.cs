namespace GmcSmeta.Core.Tests;

public sealed class KsExtraDraftInputTests
{
    [Fact]
    public void AddExtraDialogUsesOneNumberParserAndExactNativeQuantityLimitForPreviewAndDraft()
    {
        var source = AppResourceSource.ReadSource("ActsEditorView.MoreCommands.cs");
        var parser = source[source.IndexOf("internal static (decimal? Quantity, decimal? Price) ReadExtraDraftAmounts(", StringComparison.Ordinal)..
            source.IndexOf("private async void AddExtra_Click(", StringComparison.Ordinal)];
        Assert.Contains("NumberText.Parse(quantityText)", parser);
        Assert.Contains("NumberText.Parse(priceText)", parser);
        Assert.Contains("quantity is > 0.000001m ? quantity : null", parser);
        Assert.Contains("price is >= 0m ? price : null", parser);
        var preview = source[source.IndexOf("void UpdateSum()", StringComparison.Ordinal)..
            source.IndexOf("qtyBox.TextChanged", StringComparison.Ordinal)];
        Assert.Contains("var (q, p) = ReadExtraDraftAmounts(qtyBox.Text, priceBox.Text);", preview);
        Assert.Contains("q is not null && p is not null", preview);
        Assert.Contains("Money.Format(decimal.Round(q.Value * p.Value, 2))", preview);
        var click = source[source.IndexOf("ok.Click +=", StringComparison.Ordinal)..
            source.IndexOf("if (dialog.ShowDialog() != true || draft", StringComparison.Ordinal)];
        Assert.Contains("var (q, p) = ReadExtraDraftAmounts(qtyBox.Text, priceBox.Text);", click);
        Assert.Contains("if (q is null)", click);
        Assert.Contains("if (p is null)", click);
        Assert.Contains("Впишите количество больше 0,000001", click);
        Assert.Contains("draft = (system.Id, name, unit, q.Value, p.Value);", click);
        Assert.Contains("SubmitScopedExtraAsync(SqlActExtraCommand.Add", source);
        Assert.Contains("SqlServerActs.AddExtraLine(", source);
        Assert.Contains("!CanAddHere()", source);
        Assert.DoesNotContain("decimal.TryParse(qtyBox.Text", source);
        Assert.DoesNotContain("decimal.TryParse(priceBox.Text", source);
        var legacy = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerActs.cs");
        Assert.Contains("private const decimal Eps = 0.000001m;", legacy);
        Assert.Contains("if (qty <= Eps) throw new InvalidOperationException", legacy);
        Assert.Contains("if (price < 0) throw new InvalidOperationException", legacy);
        var scoped = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("action==Action.Add && (qty<=0.000001m || qty>NumberText.MaxNumber)", scoped);
        Assert.Contains("price is <0m or >NumberText.MaxNumber", scoped);
    }
}
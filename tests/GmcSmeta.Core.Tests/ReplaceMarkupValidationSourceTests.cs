namespace GmcSmeta.Core.Tests;

public sealed class ReplaceMarkupValidationSourceTests
{
    [Theory]
    [InlineData("1.2345")]
    [InlineData("0.50001")]
    [InlineData("9.99999")]
    [InlineData("1.44")]
    public void RememberedExactMarkupSurvivesReopeningWithoutDisplayRounding(string stored)
    {
        var value = decimal.Parse(stored, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(value, NumberText.Parse(Money.EditorText(value)));
        var source = AppResourceSource.ReadSource("ReplaceDialog.xaml.cs");
        Assert.Contains("MarkupBox.Text = Money.EditorText(LastMarkup);", source);
        Assert.Contains("if (markup is decimal remembered) LastMarkup = remembered;", source);
        Assert.DoesNotContain("MarkupBox.Text = LastMarkup.ToString(", source);
    }
    [Fact]
    public void OneActiveMarkupValidationDrivesPreviewAcceptAndWriterChoices()
    {
        var source = AppResourceSource.ReadSource("ReplaceDialog.xaml.cs");
        var compute = source[source.IndexOf("internal IReadOnlyList<ReplaceField> ComputeResult()", StringComparison.Ordinal)..
            source.IndexOf("private const string InvalidMarkupMessage", StringComparison.Ordinal)];
        Assert.Contains("if (!TryMarkupForResult(out var markup))", compute);
        Assert.Contains("throw new InvalidOperationException(InvalidMarkupMessage);", compute);
        Assert.Contains("return ComputeResult(markup);", compute);
        Assert.Contains("decimal.Round(v * markup!.Value, 2, MidpointRounding.AwayFromZero)", compute);
        Assert.DoesNotContain("LastMarkup", compute);
        var parser = source[source.IndexOf("private bool TryMarkupForResult(", StringComparison.Ordinal)..
            source.IndexOf("private void Refresh()", StringComparison.Ordinal)];
        Assert.Contains("NumberText.Parse(MarkupBox.Text)", parser);
        Assert.Contains("parsed is >= 0.5m and <= 10m ? parsed : null", parser);
        Assert.Contains("markup.HasValue || ModeMarkup.IsChecked != true || !_new.Any(n => n.HasPrice)", parser);
        Assert.DoesNotContain("LastMarkup", parser);
        Assert.Equal(1, source.Split("NumberText.Parse(MarkupBox.Text)", StringSplitOptions.None).Length - 1);
        var preview = source[source.IndexOf("private void Refresh()", StringComparison.Ordinal)..
            source.IndexOf("private void Accept_Click(", StringComparison.Ordinal)];
        var invalid = preview.IndexOf("if (!TryMarkupForResult(out var markup))", StringComparison.Ordinal);
        var disabled = preview.IndexOf("AcceptButton.IsEnabled = false;", invalid, StringComparison.Ordinal);
        var clear = preview.IndexOf("PreviewGrid.ItemsSource = null;", disabled, StringComparison.Ordinal);
        var message = preview.IndexOf("TotalText.Text = InvalidMarkupMessage;", clear, StringComparison.Ordinal);
        var refuse = preview.IndexOf("return;", message, StringComparison.Ordinal);
        var enabled = preview.IndexOf("AcceptButton.IsEnabled = true;", refuse, StringComparison.Ordinal);
        var recalc = preview.IndexOf("var res = ComputeResult(markup);", enabled, StringComparison.Ordinal);
        Assert.True(invalid >= 0 && disabled > invalid && clear > disabled && message > clear && refuse > message &&
            enabled > refuse && recalc > enabled);
        var accept = source[source.IndexOf("private void Accept_Click(", StringComparison.Ordinal)..];
        var validate = accept.IndexOf("if (!TryMarkupForResult(out var markup))", StringComparison.Ordinal);
        var focus = accept.IndexOf("MarkupBox.Focus();", validate, StringComparison.Ordinal);
        var stop = accept.IndexOf("return;", focus, StringComparison.Ordinal);
        var remember = accept.IndexOf("if (markup is decimal remembered) LastMarkup = remembered;", stop, StringComparison.Ordinal);
        var close = accept.IndexOf("DialogResult = true;", remember, StringComparison.Ordinal);
        Assert.True(validate >= 0 && focus > validate && stop > focus && remember > stop && close > remember);
    }
}
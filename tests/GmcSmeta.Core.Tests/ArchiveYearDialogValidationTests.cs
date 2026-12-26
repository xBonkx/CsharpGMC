namespace GmcSmeta.Core.Tests;

public sealed class ArchiveYearDialogValidationTests
{
    [Fact]
    public void ArchiveYearUsesOneValidationForInputChipsAndExplicitMove()
    {
        var code = AppResourceSource.ReadSource("ArchiveYearDialog.xaml.cs");
        var xaml = AppResourceSource.ReadSource("ArchiveYearDialog.xaml");
        var pick = code.IndexOf("private void Pick(int year)", StringComparison.Ordinal);
        var edit = code.IndexOf("private void YearBox_TextChanged", pick, StringComparison.Ordinal);
        var refresh = code.IndexOf("private bool RefreshYearFromText()", edit, StringComparison.Ordinal);
        var move = code.IndexOf("private void Move_Click", refresh, StringComparison.Ordinal);
        Assert.True(pick >= 0 && edit > pick && refresh > edit && move > refresh);
        Assert.Contains("RefreshYearFromText();", code[pick..edit]);
        Assert.Contains("RefreshYearFromText();", code[edit..refresh]);
        Assert.Contains("if (RefreshYearFromText()) DialogResult = true;", code[move..]);
        var validation = code[refresh..move];
        Assert.Contains("year is >= 2000 and <= 2100", validation);
        Assert.Contains("if (valid) Year = year;", validation);
        Assert.Contains("MoveButton.IsEnabled = valid;", validation);
        Assert.Contains("YearValidationMessage.Text = valid ? \"\" :", validation);
        Assert.Contains("chip.IsChecked = valid && (int)chip.Tag == year;", validation);
        Assert.Equal(1, code.Split("int.TryParse(", StringSplitOptions.None).Length - 1);
        Assert.Contains("x:Name=\"YearValidationMessage\"", xaml);
        Assert.DoesNotContain("IsDefault=\"True\"", xaml);
        Assert.Contains("IsCancel=\"True\"", xaml);
    }
}

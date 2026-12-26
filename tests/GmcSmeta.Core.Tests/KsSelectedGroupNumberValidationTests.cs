using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class KsSelectedGroupNumberValidationTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData(" 9 ", false)]
    [InlineData("1.2", false)]
    [InlineData("№9", false)]
    [InlineData("9", true)]
    [InlineData("A-2", true)]
    [InlineData("Без номера", true)] // Preserve the historical merge-only lexical rule.
    public void CommonPredicateRetainsExactMergeNumberGrammar(string? number, bool valid) =>
        Assert.Equal(valid, KsSelectedGroupPreview.IsValidGroupNumber(number));

    [Fact]
    public void ExactNumberLengthLimitIsPreserved()
    {
        Assert.True(KsSelectedGroupPreview.IsValidGroupNumber(new string('X', 40)));
        Assert.False(KsSelectedGroupPreview.IsValidGroupNumber(new string('X', 41)));
    }

    [Fact]
    public void MergeDialogReusesExistingNumberGuardForLiveAvailabilityAndExplicitAccept()
    {
        var dialog = AppResourceSource.ReadSource("KsSelectedGroupDialog.cs");
        Assert.Contains("GroupNumber => _number.Text.Trim();", dialog);
        Assert.Contains("_number.TextChanged += (_, _) => RefreshGroupNumber(ok, validation);", dialog);
        Assert.Contains("ok.Click += (_, _) => { if (RefreshGroupNumber(ok, validation)) DialogResult = true; else _number.Focus(); };", dialog);
        Assert.Contains("var valid = GmcSmeta.Core.Domain.KsSelectedGroupPreview.IsValidGroupNumber(GroupNumber);", dialog);
        Assert.Contains("ok.IsEnabled = valid;", dialog);
        Assert.Contains("validation.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;", dialog);
        Assert.Contains("IsDefault = false, IsEnabled = false", dialog);
        Assert.Contains("IsCancel = true", dialog);
        var source = AppResourceSource.ReadSource("../GmcSmeta.Core/Domain/KsSelectedGroupPreview.cs");
        Assert.Contains("!IsValidGroupNumber(number))", source);
        var caller = AppResourceSource.ReadSource("AllContractActsWindow.xaml.cs");
        var modal = caller.IndexOf("var dialog = new KsSelectedGroupDialog(selected)", StringComparison.Ordinal);
        var current = caller.IndexOf("!MarkedActs().Select(r => r.Id).ToHashSet().SetEquals(ids)", modal, StringComparison.Ordinal);
        var preflight = caller.IndexOf("scope.ExplicitGroups.Merge(scope, ids, groupNumber)", current, StringComparison.Ordinal);
        var write = caller.IndexOf("await RunGroupWriteAsync(scope", preflight, StringComparison.Ordinal);
        Assert.True(modal >= 0 && current > modal && preflight > current && write > preflight);
    }
}
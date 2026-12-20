namespace GmcSmeta.Core.Tests;

public sealed class ScopedKs3MemberKeyboardSourceTests
{
    [Fact]
    public void EnterOpensOnlyTheFocusedSelectedMemberViaTheExistingReadOnlyRoute()
    {
        var source = AppResourceSource.ReadSource("KsGroupReportWindow.xaml.cs");
        var key = source.Split("private void ActGrid_PreviewKeyDown(", StringSplitOptions.None)[1]
            .Split("private void OpenReportMember(", StringSplitOptions.None)[0];
        Assert.Contains("!IsScopedReadOnly || !IsEmbeddedInstalled || !IsLoaded || !IsVisible", key);
        Assert.Contains("e.Key != Key.Enter || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None", key);
        Assert.Contains("GridEditInteraction.IsEditorInput(source)", key);
        Assert.Contains("!ReferenceEquals(ActGrid.CurrentCell.Item, focused)", key);
        Assert.Contains("OpenReportMember(focused, e);", key);
        var shared = source.Split("private void OpenReportMember(", StringSplitOptions.None)[1]
            .Split("private void GroupActions_Click(", StringSplitOptions.None)[0];
        Assert.Contains("!IsSavedGroup || _package is not { } package", shared);
        Assert.Contains("act.Id != clicked.Id || act.ContractId != clicked.ContractId", shared);
        Assert.Contains("OpenOwnedReadOnlyAct?.Invoke(act, package.LinesFor(act.Id), printCursor)", shared);
    }
}

namespace GmcSmeta.Core.Tests;

public sealed class OwnedKs2TreeDeletionSourceTests
{
    [Fact]
    public void OwnedTreeDeletePinsTheDisplayedAgreementAndKeepsTheExistingConfirmationAndWriter()
    {
        var menu = Source("AllContractActsWindow.ActCommands.cs");
        Assert.Contains("target.Act.ContractId == _contractId", menu);
        Assert.Contains("!target.Act.Signed", menu);
        Assert.Contains("ReferenceEquals(target.Cursor, _scopedCursor)", menu);
        var workspace = Source("ContractActsWorkspace.Commands.cs");
        var bind = workspace.IndexOf("await EmbeddedEditor.BindOwnedSchema32EditableAsync", StringComparison.Ordinal);
        var recheck = workspace.IndexOf("if (!CurrentHost()) return;", bind + 1, StringComparison.Ordinal);
        var use = workspace.IndexOf("await EmbeddedEditor.DeleteOwnedTreeActAsync", StringComparison.Ordinal);
        Assert.True(bind >= 0 && recheck > bind && use > recheck);
        Assert.Contains("target.AgreementId", workspace[bind..recheck]);
        var write = Source("ActsEditorView.CreateAct.cs");
        Assert.Contains("workspaceCurrent?.Invoke() != false", write);
        var confirm = write.IndexOf("StyledMessageBox.ConfirmDelete", StringComparison.Ordinal);
        var apply = write.IndexOf("SqlActLifecycleCommand.DeleteOwnedSchema32", StringComparison.Ordinal);
        Assert.True(confirm >= 0 && apply > confirm);
        Assert.Contains("if(!CurrentTarget()) return;", write[confirm..apply]);
        Assert.Contains("await BeginScopedActWrite", write[apply..]);
    }

    [Fact]
    public void OwnedTreePropertiesBindTheSameUnsignedActAndUseTheExistingScopedPropertiesWriter()
    {
        var menu = Source("AllContractActsWindow.ActCommands.cs");
        var owned = menu[..menu.IndexOf("private void ShowActActionsMenu(", StringComparison.Ordinal)];
        Assert.Contains("Add(ActAction.Properties, \"Свойства акта…\"", owned);
        Assert.Contains("SqlActPropertiesCommand.FixtureKind", owned);
        Assert.Contains("command.Scope.Documents.Any(d => d.Id == target.Act.ContractId)", owned);
        Assert.DoesNotContain("d.Form.Length == 0", owned);
        Assert.Contains("target.Act.ContractId == _contractId && !target.Act.Signed", owned);
        Assert.Contains("ReferenceEquals(target.Cursor, _scopedCursor)", owned);
        var workspace = Source("ContractActsWorkspace.Commands.cs");
        var bind = workspace.IndexOf("await EmbeddedEditor.BindOwnedSchema32EditableAsync", StringComparison.Ordinal);
        var recheck = workspace.IndexOf("if (!CurrentHost()) return;", bind + 1, StringComparison.Ordinal);
        var use = workspace.IndexOf("await EmbeddedEditor.EditOwnedTreeActAsync", StringComparison.Ordinal);
        Assert.True(bind >= 0 && recheck > bind && use > recheck);
        Assert.Contains("target.AgreementId", workspace[bind..recheck]);
        var route = Source("ActsEditorView.TreeCommands.cs");
        Assert.Contains("EditOwnedTreeActAsync(target, source.Form, CurrentHost)", workspace);
        Assert.Contains("MatchesOwnedTreeActTarget(target)", route);
        Assert.Contains("_sheet?.Form != expectedForm", route);
        Assert.Contains("native.Identity.Form != expectedForm", route);
        Assert.Contains("!ScopedPropertiesCanSubmit", route);
        Assert.Contains("OpenScopedPropertiesAsync(workspaceCurrent)", route);
        var editor = Source("ActsEditorView.xaml.cs");
        var properties = editor.Split("private async Task OpenScopedPropertiesAsync(", StringSplitOptions.None)[1]
            .Split("private async Task SavePropsAsync(", StringSplitOptions.None)[0];
        Assert.Contains("workspaceCurrent?.Invoke() != false", properties);
        var dialog = properties.IndexOf("KsActPropertiesDialog.Show", StringComparison.Ordinal);
        var fifo = properties.IndexOf("await BeginScopedActWrite", StringComparison.Ordinal);
        Assert.True(dialog >= 0 && fifo > dialog);
        Assert.Contains("!StillCurrent()", properties[dialog..fifo]);
        Assert.DoesNotContain("SavePropsAsync", properties);
    }

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), file));
}

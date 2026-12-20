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

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), file));
}

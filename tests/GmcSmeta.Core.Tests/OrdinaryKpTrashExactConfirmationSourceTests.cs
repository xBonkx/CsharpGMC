using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class OrdinaryKpTrashExactConfirmationSourceTests
{
    [Fact]
    public void SameNamesDoNotCollideAcrossDocumentsOrObjects()
    {
        var first=WorkspaceDeletePresentation.TargetLabel("KP",21);
        var other=WorkspaceDeletePresentation.TargetLabel("KP",210);
        var folder=WorkspaceDeletePresentation.TargetLabel("Object",51);
        var otherFolder=WorkspaceDeletePresentation.TargetLabel("Object",510);
        Assert.Equal("KP (ID 21)",first);
        Assert.Equal("Object (ID 51)",folder);
        Assert.DoesNotContain(first,other);
        Assert.DoesNotContain(folder,otherFolder);
    }

    [Fact]
    public void EmptyOrdinaryKpSinglePromptUsesCapturedDocumentAndObjectIdsBeforeAdmission()
    {
        var source=AppResourceSource.ReadSource("MainWindow.EmptyKpTrash.cs");
        var route=source[source.IndexOf("private async Task RunOwnedEmptyTrashAsync",StringComparison.Ordinal)..
            source.IndexOf("private void InstallEmptyKpTrashCloseGuard",StringComparison.Ordinal)];
        var capture=route.IndexOf("command=review?.Command??await CaptureEmptyTrashAsync(connection,nonce,shown,doc,dop);",StringComparison.Ordinal);
        var document=route.IndexOf("var documentLabel = dop ? command.Title : WorkspaceDeletePresentation.TargetLabel(command.Title, command.Id);",StringComparison.Ordinal);
        var folder=route.IndexOf("var objectLabel = dop ? command.ObjectName : WorkspaceDeletePresentation.TargetLabel(command.ObjectName, command.ObjectId);",StringComparison.Ordinal);
        var question=route.IndexOf("var question =",document,StringComparison.Ordinal);
        var confirm=route.IndexOf("MessageBoxResult.No) == MessageBoxResult.Yes",question,StringComparison.Ordinal);
        var check=route.IndexOf("if (!ReviewCurrent())",confirm,StringComparison.Ordinal);
        var prepare=route.IndexOf("var prepared = SqlWriteExecutor.Prepare(command.Intent, command.Adapter);",StringComparison.Ordinal);
        var queue=route.IndexOf("queue.EnqueueScoped(prepared, ticket)",StringComparison.Ordinal);
        Assert.True(capture>=0 && capture<document && document<folder && folder<question && question<confirm && confirm<check && check<prepare && prepare<queue);
        Assert.Contains("{documentLabel}",route[question..confirm]);
        Assert.Contains("{objectLabel}",route[question..confirm]);
        Assert.DoesNotContain("{command.Title}",route[question..confirm]);
        Assert.DoesNotContain("{command.ObjectName}",route[question..confirm]);
        Assert.Contains("if (!confirmed) return;",route[confirm..prepare]);
        Assert.Contains("if(populated && new ConfirmDeleteDialog(",route[confirm..prepare]);
        Assert.Contains("if (!ReviewCurrent()) throw new SqlWriteDependencyException",route[prepare..queue]);
    }
}

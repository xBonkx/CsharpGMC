using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class KsWorkspaceReturnReadbackSourceTests
{
    private static string Read(string file)=>AppResourceSource.ReadSource(file);

    [Fact]
    public void SameOwnerCanAdvanceParentReadFloorWhileReceiptWaitsForItsAttachment()
    {
        var host=Read("ContractActsWorkspace.OwnedKs2.cs");
        var admit=host[host.IndexOf("internal void AdmitOwnedWorkspaceLaunch(",StringComparison.Ordinal)..];
        var pending=admit.IndexOf("if (ActWritePending || _scopedPending is not null || _actLoadRequired)",StringComparison.Ordinal);
        var merge=admit.IndexOf("SqlFeedSnapshot.RequireRecoveryBasis(launchCursor,basis)",StringComparison.Ordinal);
        var advance=admit.IndexOf("_scopedActLaunchCursor=launchCursor;",StringComparison.Ordinal);
        var existingRebind=admit.IndexOf("if (!TryCommitWorkspaceNavigation())",StringComparison.Ordinal);
        Assert.True(pending>=0 && pending<merge && merge<advance && advance<existingRebind);
        Assert.Contains("SqlFeedSnapshot.RequireRecoveryBasis(_scopedPending?.Cursor,basis)",admit[pending..existingRebind]);
        Assert.DoesNotContain("BindOwnedSchema32EditableAsync",admit[pending..existingRebind]);
        Assert.DoesNotContain("_scopedPending=",admit[pending..existingRebind]);
        Assert.Contains("_connectionString != connection || _contractId != contractId || _ownedLinkedAct is not null",admit[..pending]);
        var hostBind=host.IndexOf("EmbeddedEditor.AdmitOwnedWorkspaceLaunch(connection, nonce, contractId, title, launchCursor)",StringComparison.Ordinal);
        Assert.True(hostBind>=0 && host.IndexOf("_ownedKs2LaunchCursor = launchCursor;",hostBind,StringComparison.Ordinal)>hostBind);
    }

    [Fact]
    public void RetainedReadbackReusesNativeSnapshotOnlyAtNewestCompatibleFloor()
    {
        var load=Read("ActsEditorView.Loading.cs");
        Assert.Contains("!live.IsCompletedContinuationOf(launchCursor)",load);
        Assert.Contains("if (prefetched is not null && !CoversLaunch(prefetched)) prefetched=null;",load);
        Assert.Contains("if (requiredReadback && RetryAdvancedWorkspaceFloor(loaded)) continue;",load);
        Assert.Contains("own.Pending.Cursor.IsCompletedContinuationOf(publishedCursor)",load);
        Assert.Contains("await _readActCellSnapshot(confirmedReadback!.Pending,confirmedReadback!,token)",load);
        Assert.Contains("snapshot.ScopedCursor?.IsCompletedContinuationOf(launchCursor)==true",load);
        var apply=load.IndexOf("ApplyScopedInputAccess();",load.IndexOf("acceptedCursor = loaded.ScopedCursor;",StringComparison.Ordinal),StringComparison.Ordinal);
        Assert.Contains("if (RetryAdvancedWorkspaceFloor(loaded)) goto ReadAttached;",load[apply..]);
        Assert.DoesNotContain("EnqueueScoped",load);
        Assert.Contains("b.Entries[0].Pending.Cursor.IsCompletedContinuationOf(_scopedActLaunchCursor)",Read("ActsEditorView.ScopedCells.cs"));
        Assert.Contains("cursor.IsCompletedContinuationOf(_scopedActLaunchCursor)",Read("ActsEditorView.ScopedWrites.cs"));
    }

    [Fact]
    public void LinkedReadOnlyHostMayDetachButUnexpectedPendingOutcomeCannotBeDisposed()
    {
        var editor=Read("ActsEditorView.Loading.cs");
        var linked=editor[editor.IndexOf("internal Task BindOwnedLinkedSchema32ReadOnlyAsync",StringComparison.Ordinal)..];
        Assert.Contains("exactAct: true, scopedReadNonce: nonce);",linked);
        Assert.DoesNotContain("scopedEditable: true",linked[..linked.IndexOf("internal sealed record ActReadContext",StringComparison.Ordinal)]);
        var host=Read("ContractActsWorkspace.GroupReport.cs");
        var close=host.IndexOf("if (content is ActsEditorView { HasActTabWriteBarrier:true }) return;",StringComparison.Ordinal);
        var dispose=host.IndexOf("(content as IDisposable)?.Dispose();",StringComparison.Ordinal);
        Assert.True(close>=0 && close<dispose);
        Assert.Contains("EditorGroupHost.Content is ActsEditorView { HasPendingOwnedKs2Outcome:true }",Read("ContractActsWorkspace.OwnedKs2.cs"));
    }
}

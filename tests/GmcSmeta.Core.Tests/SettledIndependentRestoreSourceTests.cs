namespace GmcSmeta.Core.Tests;

public sealed class SettledIndependentRestoreSourceTests
{
    private static string Source(string file)
    {
        for(var dir=new DirectoryInfo(AppContext.BaseDirectory);dir is not null;dir=dir.Parent)
        {
            var path=Path.Combine(dir.FullName,"src","GmcSmeta.App",file);
            if(File.Exists(path))return File.ReadAllText(path);
        }
        throw new FileNotFoundException(file);
    }

    [Fact]
    public void HandoffIsOnlyForSettledOrdinaryDistinctStandaloneRestoreAfterTheExistingSelection()
    {
        var route=Source("EstimateView.ScopedStages.cs").Split("if (dialog.ScopedStandaloneSelection is { } standalone)",2)[1]
            .Split("var batch=dialog.ScopedRestoreBatch",2)[0];
        Assert.Contains("CaptureSettledRestoreOwner(standalone)",route);
        Assert.True(route.IndexOf("TryRunSettledIndependentRestoreAsync",StringComparison.Ordinal)<
            route.IndexOf("SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32",StringComparison.Ordinal));
        var owner=Source("EstimateView.IndependentRestore.cs");
        Assert.Contains("!ScopedEstimateReady(estimate) || !CanTransferDocument",owner);
        Assert.Contains("original.ObjectId==_objectId || original.RootId==_contractId",owner);
        Assert.Contains("original.Contracts is not [var root] || root!=original.RootId",owner);
        Assert.Contains("original.Agreements.Length!=0 || original.LinkedContracts.Length!=0",owner);
        Assert.Contains("original.ProcurementCount!=0 || original.HasLegacyArea || original.HasProtectedEmptyObject",owner);
        Assert.Contains("ReferenceEquals(estimate,_estimate) && ReferenceEquals(cursor,_scopedCursor)",owner);
        Assert.Contains("SameHistory(_scopedUndo,undo) && SameHistory(_scopedRedo,redo)",owner);
        Assert.DoesNotContain("ClearScopedEstimateHistory",owner);
    }

    [Fact]
    public void ShellUsesActualReceiptAndNativeNavigationWithoutAdvancingMountedFinancialHistory()
    {
        var shell=Source("MainWindow.Trash.cs");
        Assert.Contains("if(selectedRestore is null)",shell);
        Assert.Contains("accepted.Original,operation,_shellTrashSession",shell);
        Assert.Contains("new ShellTrashPending(connection, nonce, cursor, prepared);",shell);
        var bindHandoff=shell.IndexOf("submitted=submitted with {Handoff=handoff}",StringComparison.Ordinal);
        var pending=shell.IndexOf("_shellTrashPending = submitted;",StringComparison.Ordinal);
        Assert.True(bindHandoff>=0&&pending>bindHandoff);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(_shellTrashSession, pending.Command.Intent, confirmed)",shell);
        Assert.Contains("SqlServerTrash.ReadScopedLifecycleReceipt",shell);
        Assert.Contains("values.Count!=receipt.Changes.Count",shell);
        Assert.Contains("native.ObjectId!=exact.Original.ObjectId || native.ObjectId==exact.ObjectId",shell);
        Assert.Contains("restored.Cursor.IsCompletedContinuationOf(ScopedShellCursor)",shell);
        Assert.Contains("independent.Owner.RequireScopedRefreshOnAttach(restored.Cursor)",shell);
        Assert.Contains("if(!ReferenceEquals(PageHost.Content,independent.Owner))return",shell);
        Assert.Contains("await independent.Owner.RefreshAfterIndependentRestoreFailureAsync",shell);
        Assert.Contains("(ownCommitted || _shellTrashPending is not null)",shell);
        Assert.Contains("readFloor=cursor;",shell);
        Assert.Contains("keepRecoveryGate:_shellTrashPending is not null",shell);
        Assert.Contains("Откройте корзину повторно.",shell);
        var owner=Source("EstimateView.IndependentRestore.cs");
        Assert.Contains("_publishedEstimateRevision=\"\";",owner);
        Assert.Contains("RetainScopedEstimateReadFloor(floor)",owner);
        Assert.Contains("await ReloadDocumentAsync()",owner);
        Assert.Contains("!MeetsScopedEstimateReadFloor(_scopedCursor)",owner);
        Assert.Contains("_independentRestoreRecoveryGate=true",owner);
        Assert.Contains("SetCurrentValue(IsEnabledProperty,false)",owner);
        Assert.Contains("if(keepRecoveryGate)",owner);
        Assert.Contains("_independentRestoreRecoveryGate=false",owner);
        Assert.Contains("if(!_serverConflict)SetCurrentValue(IsEnabledProperty,true);",owner);
        Assert.DoesNotContain("_scopedCursor=",owner);
        Assert.DoesNotContain("_scopedUndo.Clear",owner);
        Assert.DoesNotContain("_scopedRedo.Clear",owner);
    }
}
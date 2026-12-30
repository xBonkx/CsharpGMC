namespace GmcSmeta.Core.Tests;

public sealed class TrashPairSourceTests
{
    [Fact]
    public void OnlyOneExactDisjointOrdinarySuccessorUsesIndependentNativeTicket()
    {
        var pair=AppResourceSource.ReadSource("MainWindow.TrashPair.cs").ReplaceLineEndings("\n");
        var first=AppResourceSource.ReadSource("MainWindow.ReverseOrdinaryShell.cs");
        Assert.Contains("_closedOrdinaryTrashPair is null && _pairedTrashRecovery is null",pair);
        Assert.Contains("LayoutActive:true, NativePending:true",pair);
        Assert.Contains("ReferenceEquals(pending.Command.Adapter,first.Prepared.Adapter)",pair);
        Assert.Contains("doc.Id!=first.Source.Id && doc.ObjectId!=first.Source.ObjectId && doc.Positions>0",pair);
        Assert.Contains("IsKpTrashCandidate(doc) && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc)",pair);
        Assert.Contains("ReferenceEquals(own.Tag,doc)",pair);
        Assert.Contains("_closedOrdinaryTrashPair=pair;",pair);
        Assert.Contains("_closedOrdinaryShellCopy is null && _closedOrdinaryTrashPair is null",first);
        var capture=pair.IndexOf("TrashCommand.CaptureOfferedAsync",StringComparison.Ordinal);
        var firstPrompt=pair.IndexOf("WorkspaceDeletionDialog.Confirm",StringComparison.Ordinal);
        var details=pair.IndexOf("new ConfirmDeleteDialog",StringComparison.Ordinal);
        var admission=pair.IndexOf("ticket=_shellTrashOrder.Reserve(prepared.DomainScope);",StringComparison.Ordinal);
        Assert.True(capture>=0&&capture<firstPrompt&&firstPrompt<details&&details<admission);
        Assert.Contains("NeedPairCurrent();",pair[firstPrompt..details]);
        Assert.Contains("NeedPairCurrent();",pair[details..admission]);
        Assert.Contains("adapter.Kind!=TrashCommand.PopulatedFixtureKind",pair);
        Assert.Contains("basis.HasProcurement||basis.HasLegacyArea",pair);
        Assert.Contains("pair.First.Prepared.DomainScope.ConflictsWith(prepared.DomainScope)",pair);
        Assert.Contains("new SqlWriteQueueMode(pair.Session,command.Cursor.ProtocolEpoch",pair);
        Assert.Contains("queue.EnqueueScoped(prepared,ticket)",pair);
        Assert.DoesNotContain("_shellTrashOrder.Reserve()",pair);
        Assert.DoesNotContain("RootLayout.IsEnabled=",pair);
        Assert.DoesNotContain("OpenEstimate(",pair);
    }

    [Fact]
    public void IndependentPublicationFencesEachExactSourceAndRetainsOtherSlotForRecovery()
    {
        var pair=AppResourceSource.ReadSource("MainWindow.TrashPair.cs").ReplaceLineEndings("\n");
        var primary=AppResourceSource.ReadSource("MainWindow.EmptyKpTrash.cs").ReplaceLineEndings("\n");
        var finish=primary[primary.IndexOf("private async Task FinishEmptyKpTrashAsync",StringComparison.Ordinal)..];
        Assert.Contains("var session=pending.Session;",finish);
        Assert.Contains("if(second is null)_emptyKpTrashPending=next;",finish);
        Assert.Contains("else second.Pending=next;",finish);
        Assert.Contains("var pair=ActiveTrashPair(command);",finish);
        Assert.Contains("await EnterTrashPairPublicationAsync()",finish);
        Assert.Contains("TrashPairPublicationCurrent(pair,command)",finish);
        Assert.Contains("AdvanceTrashPairPublication(pair)",finish);
        Assert.True(finish.IndexOf("ReadConfirmedEntry",StringComparison.Ordinal)<finish.IndexOf("PublishScopedObjectRows",StringComparison.Ordinal));
        Assert.Contains("if(overlap is not null||pair is not null)return;",finish);
        Assert.Contains("pair.Generation==_navigationDataGeneration",pair);
        Assert.Contains("_navigationDataGeneration==pair.Generation+1",pair);
        Assert.Contains("pair.ProjectionInvalid=true",pair);
        Assert.Equal(2,finish.Split("if(pair is not null)pair.ProjectionInvalid=true;",StringSplitOptions.None).Length-1);
        Assert.True(finish.IndexOf("SetPending(null); // own commit proven",StringComparison.Ordinal)<
            finish.IndexOf("if(pair is not null)pair.ProjectionInvalid=true;",StringComparison.Ordinal));
        var ownerRefused=finish.IndexOf("!loaded.Cursor.IsCompletedContinuationOf(ScopedShellCursor)",StringComparison.Ordinal);
        Assert.True(ownerRefused>=0&&finish.IndexOf("if(pair is not null)pair.ProjectionInvalid=true;",ownerRefused,StringComparison.Ordinal)>ownerRefused);
        Assert.Contains("source.Id==command.Id && source.ObjectId==command.ObjectId && DocumentLocallyCurrent(source)",pair);
        Assert.Contains("pair.First.Selection==_treeSelectionVersion",pair);
        var guard=pair.Split("private bool TrashPairNeutralCurrent",2)[1].Split("private async Task<IDisposable>",2)[0];
        Assert.DoesNotContain("ReverseFirstTrashCurrent",guard);
        Assert.Contains("pair.Pending=pending with {Confirmed=ack.ScopedResult};",pair);
        Assert.Contains("ack.RequiresScopedReconciliation(pair.Session,command.Intent)",pair);
        Assert.Contains("_pairedTrashRecovery=pending;",pair);
        Assert.Contains("if(_emptyKpTrashPending is not null||_pairedTrashRecovery is null)return;",pair);
        Assert.Contains("_emptyKpTrashPending=_pairedTrashRecovery;",pair);
        Assert.Contains("PromotePairedTrashRecoveryIfReady(); _emptyKpTrashBusy = false;",primary);
        Assert.Contains("TrashPendingAffects(_closedOrdinaryTrashPair?.Pending,documentId)",primary);
        Assert.Contains("TrashPendingAffects(_pairedTrashRecovery,documentId)",primary);
        Assert.DoesNotContain("ExecutePrepared",finish);
        Assert.DoesNotContain("EnqueueScoped",finish);
        var join=primary.IndexOf("await JoinTrashPairBeforeReleaseAsync(first);",StringComparison.Ordinal);
        var release=primary.IndexOf("restricted?.Dispose();",StringComparison.Ordinal);
        Assert.True(join>=0&&join<release);
        Assert.Contains("await pair.Finished.Task;",pair);
    }
}

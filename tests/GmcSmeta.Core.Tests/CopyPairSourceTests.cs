namespace GmcSmeta.Core.Tests;

public sealed class CopyPairSourceTests
{
    [Fact]
    public void OneExactNeutralOrdinaryPeerUsesIndependentSessionAndDomainReservation()
    {
        var pair=AppResourceSource.ReadSource("MainWindow.CopyPair.cs").ReplaceLineEndings("\n");
        var copy=AppResourceSource.ReadSource("MainWindow.KpCopy.cs").ReplaceLineEndings("\n");
        var shell=AppResourceSource.ReadSource("MainWindow.IndependentOrdinaryShell.cs");
        var restrict=AppResourceSource.ReadSource("MainWindow.ReverseOrdinaryShell.cs");
        Assert.Contains("_closedOrdinaryCopyPair is null && _closedOrdinaryShellCopy is {NativePending:true,Overlapped:false,ReverseFirst:null}",pair);
        Assert.Contains("ReferenceEquals(pending.Command,first.Copy.Adapter)",pair);
        Assert.Contains("first.Origin.TreeAdmission is {RetainedOwner:null}",pair);
        Assert.Contains("target.Id!=first.Origin.Source.Id && target.ObjectId!=first.Origin.Source.ObjectId",pair);
        Assert.Contains("!HasForwardTrashToSettle && _reverseFirstTrash is null && _closedOrdinaryTrashPair is null",pair);
        Assert.Contains("target.Positions>0 && IsKpTrashCandidate(target) && OrdinaryCopyKp(target)",pair);
        Assert.Contains("CanJoinClosedOrdinaryCopyPair(doc) ||",copy);
        Assert.Contains("_=TryStartClosedOrdinaryCopyPair(doc,targetCurrent);",copy);
        Assert.Contains("_closedOrdinaryCopyPair=pair; // reserve before any modal/async reentry",pair);
        Assert.Contains("_closedOrdinaryCopyPair is null && _closedOrdinaryShellCopy is",shell);
        Assert.Contains("|| CopyPairLayoutActive",restrict);
        Assert.Contains("if(CopyPairLayoutActive)return BuildClosedOrdinaryCopyPairMenu();",restrict);
        Assert.Contains("SidebarHeaderControls.IsEnabled=false",pair);
        Assert.DoesNotContain("RootLayout.IsEnabled=",pair);
        var capture=pair.IndexOf("SqlKpCopyCommand.CaptureAsync",StringComparison.Ordinal);
        var form=pair.IndexOf("new ContractDialog(",StringComparison.Ordinal);
        var confirm=pair.IndexOf("if(dialog.ShowDialog()!=true)",StringComparison.Ordinal);
        var scope=pair.IndexOf("pair.First.Copy.DomainScope.ConflictsWith(prepared.DomainScope)",StringComparison.Ordinal);
        var ticket=pair.IndexOf("ticket=_shellTrashOrder.Reserve(prepared.DomainScope);",StringComparison.Ordinal);
        Assert.True(capture>=0&&capture<form&&form<confirm&&confirm<scope&&scope<ticket);
        Assert.Contains("NeedCurrent();",pair[confirm..scope]);
        Assert.Contains("pending.Session!=pair.Session||command.Intent.ClientSessionId!=pair.Session",pair);
        Assert.Contains("new SqlWriteQueueMode(pair.Session,command.Intent.ProtocolEpoch!.Value",pair);
        Assert.Contains("queue.EnqueueScoped(prepared,ticket)",pair);
        Assert.DoesNotContain("_shellTrashOrder.Reserve()",pair);
    }

    [Fact]
    public void EachNativeReceiptUsesItsOwnSlotAndOneSerializedValidProjection()
    {
        var pair=AppResourceSource.ReadSource("MainWindow.CopyPair.cs").ReplaceLineEndings("\n");
        var copy=AppResourceSource.ReadSource("MainWindow.KpCopy.cs").ReplaceLineEndings("\n");
        var finish=copy.Split("private async Task FinishOwnedKpCopyAsync(",2)[1]
            .Split("private async Task<bool?> ReadOwnedKpCopyUndoEligibilityAsync(",2)[0];
        Assert.Contains("var session=pending.Session;",finish);
        Assert.Contains("session!=pending.Command.Intent.ClientSessionId",finish);
        Assert.Contains("ReferenceEquals(secondSlot is null?_kpCopyPending:secondSlot.SecondPending,pending)",finish);
        Assert.Contains("ReferenceEquals(current.Command,pending.Command)||current.Session!=session",finish);
        Assert.Contains("if(secondSlot is null)_kpCopyPending=next;",finish);
        Assert.Contains("else secondSlot.SecondPending=next;",finish);
        Assert.Contains("SqlWriteReceipt.RequireConfirmed(session, intent, result)",finish);
        Assert.Contains("ReadConfirmedAsync(route.Connection,session,result)",finish);
        Assert.Contains("await EnterCopyPairPublicationAsync()",finish);
        Assert.Contains("CopyPairPublicationCurrent(pair,pending)",finish);
        Assert.Equal(2,finish.Split("pair.ProjectionInvalid=true;",StringSplitOptions.None).Length-1);
        Assert.Contains("AdvanceCopyPairPublication(pair);",finish);
        Assert.Contains("RecordCopyPairApplied(pair,pending,result,read.Cursor,read.Id,fresh.Object,target);",finish);
        Assert.Contains("return; // exact copy pair never opens either target while its peer is pending",finish);
        var proof=pair.Split("private bool CopyPairNeutralCurrent",2)[1].Split("private async Task<IDisposable>",2)[0];
        Assert.Contains("pair.Generation==_navigationDataGeneration",proof);
        Assert.Contains("!pair.ProjectionInvalid",proof);
        Assert.Contains("pair.First.Selection==_treeSelectionVersion",proof);
        Assert.Contains("pending.Session==(first?_kpCopySession:pair.Session)",proof);
        Assert.Contains("DocumentLocallyCurrent(source)",proof);
        Assert.Contains("_navigationDataGeneration!=pair.Generation+1",pair);
        Assert.DoesNotContain("ExecutePrepared",finish);
        Assert.DoesNotContain("EnqueueScoped",finish);
    }

    [Fact]
    public void FinalSingleUndoUsesLastSuccessfulUserAdmissionAndUnknownCannotOpenOrReplay()
    {
        var pair=AppResourceSource.ReadSource("MainWindow.CopyPair.cs").ReplaceLineEndings("\n");
        var copy=AppResourceSource.ReadSource("MainWindow.KpCopy.cs").ReplaceLineEndings("\n");
        Assert.Contains("await pair.Finished.Task;",pair);
        Assert.Contains("_kpCopyPending=saved;pair.SecondPending=null;",pair);
        Assert.Contains("if(_kpCopyPending is not null||pair.SecondPending is not null)",pair);
        Assert.Contains("pair.SecondOutcome==CopyPairOutcome.Applied?pair.SecondPublished:",pair);
        Assert.Contains("(pair.SecondOutcome is CopyPairOutcome.NotSubmitted or CopyPairOutcome.NonApplied) && pair.FirstOutcome==CopyPairOutcome.Applied?",pair);
        Assert.Contains("pair.SecondOutcome!=CopyPairOutcome.Pending",pair);
        Assert.Contains("known&&chosen is not null&&CopyPairNeutralCurrent(pair)",pair);
        Assert.Contains("chosen.Session==chosen.Command.Intent.ClientSessionId",pair);
        var present=pair.Split("private void FinishCopyPairPresentation",2)[1];
        Assert.Contains("OpenEstimate(own.Target.Id);",present);
        Assert.Contains("IsCurrentEstimatePage(own.Target.Id,own.Folder.Id,editor)",present);
        Assert.Contains("new OwnKpCopyUndo(own.Origin,own.Target.Id,own.Command,own.Result,own.Session,",present);
        Assert.Contains("ReadOwnedKpCopyUndoEligibilityAsync(own.Command,own.Origin.Route.Connection,own.Session,own.Result,own.Cursor)",present);
        Assert.Contains("own.Command.PrepareOwnUndoAsync(connection, own.Session,",copy);
        Assert.Contains("SubmitOwnedKpCopyAsync(new(origin, undo, own.Session,IsUndo: true))",copy);
        Assert.Contains("new SqlWriteQueueMode(session, command.Intent.ProtocolEpoch!.Value,",copy);
        Assert.Contains("command.ReadUndoSchemaEligibilityAsync(connection, session, result, confirmed)",copy);
        Assert.Contains("own.Session==own.Command.Intent.ClientSessionId",copy);
        Assert.Contains("if(pair is not null)FinishCopyPairPresentation(pair);",copy);
        Assert.Contains("pair=await DrainCopyPairBeforeUnlockAsync();",copy);
        Assert.DoesNotContain("ExecutePrepared",present);
        Assert.DoesNotContain("EnqueueScoped",present);
    }
}

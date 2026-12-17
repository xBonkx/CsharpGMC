using GmcSmeta.Core.Db;
using Archive = GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectArchiveCommand;

namespace GmcSmeta.Core.Tests;

public sealed class SqlObjectHeaderModalSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App",file))) root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.App",file));
    }

    [Fact]
    public void HeaderAndTrashReserveFromTheSameWindowInstance()
    {
        var header=Source("MainWindow.OwnedObjectHeader.cs");
        var trash=Source("MainWindow.Trash.cs");
        Assert.Contains("private readonly OrderedWriteGate _shellTrashOrder = new();",trash);
        Assert.Contains("reservation = _shellTrashOrder.Reserve();",trash);
        Assert.Contains("ticket = _shellTrashOrder.Reserve();",Source("MainWindow.ObjectArchive.cs"));
        Assert.Contains("reservation=_shellTrashOrder.Reserve();",header);
        Assert.DoesNotContain("_objectHeaderOrder",header);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EarlierHeaderPrecedesArchiveOrTrashWithSeparateConsumersAndDiscardedGap(bool sameObjectArchive)
    {
        var nonce=Guid.NewGuid().ToString("N");
        var epoch=Guid.NewGuid();
        var headerSession=Guid.NewGuid();
        var nextSession=Guid.NewGuid();
        var cursor=new SqlWriteFeedCursor(epoch,10,2,123);
        var header=SqlServerWorkspace.SqlObjectHeaderCommand.CreateRename(nonce,
            new(cursor,42,"old"),"new",Guid.NewGuid(),headerSession);
        var archive=new Archive(nonce,new(cursor,new(42,"old",false,null,"fields"),"members",[],new(2026,12,18)),
            Archive.Action.Archive,null,Guid.NewGuid(),nextSession);
        var trash=SqlTrashForgetCommand.CreateOwnedSchema32(nonce,
            new(new(17,"contract","КП","Объект",0,null,"user"),"snapshot",epoch),Guid.NewGuid(),nextSession);
        var next=sameObjectArchive?SqlWriteExecutor.Prepare(archive.Intent,archive):SqlWriteExecutor.Prepare(trash.Intent,trash);
        var order=new OrderedWriteGate();
        using var first=order.Reserve();
        var unused=order.Reserve();
        using var second=order.Reserve();
        unused.DiscardIfUnused();
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts=new System.Collections.Concurrent.ConcurrentQueue<Guid>();
        static SqlWriteExecutionResult Confirm(SqlWritePreparedCommand cmd) =>
            new(SqlWriteExecutionState.ConfirmedApplied,new(cmd.Intent,
                cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var headerQueue=new ContractCellSaveQueue(new SqlWriteQueueMode(headerSession,epoch,async cmd=>
        {
            attempts.Enqueue(cmd.Intent.OperationId);
            started.SetResult();
            await release.Task;
            return Confirm(cmd);
        }));
        var nextQueue=new ContractCellSaveQueue(new SqlWriteQueueMode(nextSession,epoch,cmd=>
        {
            attempts.Enqueue(cmd.Intent.OperationId);
            return Task.FromResult(Confirm(cmd));
        }));

        // Even if the later action reaches its worker first, dropping the gap cannot let it past the header.
        var b=nextQueue.EnqueueScoped(next,second);
        var a=headerQueue.EnqueueScoped(SqlWriteExecutor.Prepare(header.Intent,header),first);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(unused.Completion.IsCompleted);
            Assert.False(b.IsCompleted);
            Assert.Equal(new[]{header.Intent.OperationId},attempts.ToArray());
        }
        finally { release.TrySetResult(); }
        var receipts=await Task.WhenAll(a,b).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(new[]{header.Intent.OperationId,next.Intent.OperationId},attempts.ToArray());
        Assert.True(SqlWriteReceipt.IsConfirmed(headerSession,header.Intent,receipts[0].ScopedResult));
        Assert.True(SqlWriteReceipt.IsConfirmed(nextSession,next.Intent,receipts[1].ScopedResult));
    }

    [Fact]
    public void OwnedObjectPropertiesNeverFallsThroughAndUsesPreModalBaseline()
    {
        var shell=Source("MainWindow.xaml.cs");
        Assert.Contains("Closing += GuardOwnedObjectHeaderClose;",shell);
        var entry=shell.IndexOf("private void EditObjectProperties(int? id)",StringComparison.Ordinal);
        var branch=shell.IndexOf("OpenOwnedObjectHeaderAsync(objectId,nonce)",entry,StringComparison.Ordinal);
        var legacy=shell.IndexOf("EditSqlServerObjectProperties(id)",entry,StringComparison.Ordinal);
        Assert.True(entry>=0 && branch>entry && legacy>branch);
        Assert.Contains("return;",shell[branch..legacy]);
        var file=Source("MainWindow.OwnedObjectHeader.cs");
        var captured=file.IndexOf("CaptureDialogAsync",StringComparison.Ordinal);
        var shown=file.IndexOf("dialog.ShowDialog()",StringComparison.Ordinal);
        var save=file.IndexOf("basis.SelectForm(values.Form)",StringComparison.Ordinal);
        Assert.True(captured>=0 && shown>captured && save>shown);
        Assert.Contains("!IsCurrent()",file[shown..save]);
        Assert.Contains("SubmitOwnedObjectHeaderAsync(context,basis.Cursor,command)",file);
    }

    [Fact]
    public void ConfirmedReadbackChecksSelectedFormEvidenceInTheSameSnapshot()
    {
        var file=Source("../GmcSmeta.Core/Db/SqlServerWorkspace.ObjectHeaderCommand.cs");
        var start=file.IndexOf("internal Task<bool> IsConfirmedCurrentAsync",StringComparison.Ordinal);
        var end=file.IndexOf("internal static SqlObjectHeaderCommand Create(",start,StringComparison.Ordinal);
        var readback=file[start..end];
        Assert.Contains("ReadTag(conn,tx,original.NewTag.Key,false)",readback);
        Assert.Contains("==original.NewTag",readback);
    }

    [Fact]
    public void AmbiguousObjectOperationIsRetainedAcrossNavigationAndOnlyReconciled()
    {
        var file=Source("MainWindow.OwnedObjectHeader.cs");
        var retained=file.IndexOf("_objectHeaderPending=pending;",StringComparison.Ordinal);
        var queued=file.IndexOf("queue.EnqueueScoped",StringComparison.Ordinal);
        var recover=file.IndexOf("private async Task ResolveOwnedObjectHeaderAsync",StringComparison.Ordinal);
        Assert.True(retained>=0 && queued>retained && recover>queued);
        Assert.Contains("reservation?.DiscardIfUnused()",file[queued..recover]);
        Assert.Contains("if(reservation is null || !reservation.HasQueueAdmission) _objectHeaderPending=null;",file[queued..recover]);
        var terminal=file[recover..];
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection,pending.Nonce,command.Intent)",terminal);
        Assert.Contains("if(!samePage)",terminal);
        Assert.DoesNotContain("ExecutePrepared",terminal);
        Assert.DoesNotContain("EnqueueScoped",terminal);
        Assert.DoesNotContain("ReloadAndSelect(",terminal);
        var receipt=terminal.IndexOf("_objectHeaderPending=pending with {Confirmed=result};",StringComparison.Ordinal);
        var read=terminal.IndexOf("var proof=await SqlFeedSnapshot.RunOwnedSchema32Async",StringComparison.Ordinal);
        var proof=terminal.IndexOf("command.IsConfirmedCurrent(conn,tx,pending.Cursor,cursor",StringComparison.Ordinal);
        var card=terminal.IndexOf("Workspace.ReadScopedObjectNavigation(conn,tx,pending.ObjectId,null,cursor",StringComparison.Ordinal);
        var continuation=terminal.IndexOf("!read.Cursor.IsCompletedContinuationOf(ScopedShellCursor)",StringComparison.Ordinal);
        var publication=terminal.IndexOf("PublishScopedObjectRows(fresh)",StringComparison.Ordinal);
        Assert.True(receipt>=0 && proof>receipt && card>proof && continuation>card && publication>continuation && read>publication);
        Assert.Contains("var navigation=matches ? Workspace.ReadScopedObjectNavigation",terminal);
        Assert.Contains("result??=pending.Confirmed;",terminal);
        Assert.Contains("SqlWriteReceipt.IsConfirmedNonApplication(_objectHeaderSession,command.Intent,result,journalOnly:queriedJournal)",terminal);
        Assert.Contains("!SqlWriteReceipt.IsConfirmedNonApplication(_objectHeaderSession,command.Intent,result,journalOnly:false)",terminal);
        Assert.Contains("ack.RequiresScopedReconciliation(_objectHeaderSession,command.Intent)",file);
        Assert.Contains("PublishScopedObjectRows(fresh)",terminal);
        Assert.Contains("ShowObject(fresh.Object,fresh)",terminal);
        Assert.Contains("await ReloadNavigationDataAsync(SameShell)",terminal);
        Assert.DoesNotContain("ReloadNavigationAfterWriteAsync",terminal);
        Assert.Contains("if(SamePage()) ShowObject(fresh.Object,fresh)",terminal);
        Assert.Contains("else ShowEmptyPage();",terminal);
    }

    [Fact]
    public void ConfirmedEmptyFolderMoveKeepsNewEstimateEditAndOwnHistory()
    {
        var file=Source("MainWindow.OwnedObjectHeader.cs");
        var publication=file.IndexOf("PublishScopedObjectRows(fresh);",StringComparison.Ordinal);
        var history=file.IndexOf("SettleOwnedObjectHeaderHistory(pending,result,read.Cursor,current);",publication,StringComparison.Ordinal);
        var settled=file.IndexOf("_objectHeaderPending=null;",history,StringComparison.Ordinal);
        var select=file.IndexOf("if(SameMoveTarget()) SelectObjectFromNavigation(fresh.Object,scopedNavigation:fresh);",settled,StringComparison.Ordinal);
        Assert.True(publication>=0 && history>publication && settled>history && select>settled);
        var guarded=file[settled..select];
        var busy=guarded.IndexOf("if(command.IsEmptyMode && PageHost.Content is EstimateView { CanTransferDocument:false })",StringComparison.Ordinal);
        var refresh=guarded.IndexOf("RefreshNavigation();",StringComparison.Ordinal);
        var stop=guarded.IndexOf("return;",StringComparison.Ordinal);
        Assert.True(busy>=0 && refresh>busy && stop>refresh);
        Assert.DoesNotContain("await ",guarded);
        Assert.DoesNotContain("SelectObjectFromNavigation(",guarded);
        Assert.DoesNotContain("ShowObject(",guarded);
    }

    [Fact]
    public void ObjectHeaderHistoryUsesConfirmedOwnInverseAndSameQueue()
    {
        var shell=Source("MainWindow.xaml.cs");
        var file=Source("MainWindow.OwnedObjectHeader.cs");
        Assert.Contains("GetOwnedObjectHeaderHistory(selected,historyNonce,undo:true)",shell);
        Assert.Contains("GetOwnedObjectHeaderHistory(selected,historyNonce,undo:false)",shell);
        Assert.Contains("entry.Connection==connection && entry.Nonce==nonce && entry.ObjectId==id",file);
        Assert.Contains("context.Route.Cursor?.IsCompletedContinuationOf(entry.Cursor)==true",file);
        Assert.Contains("!ReferenceEquals(GetOwnedObjectHeaderHistory(target,nonce,undo),source)",file);
        Assert.Contains("source.Command.CreateInverse(_objectHeaderSession,source.Result,Guid.NewGuid())",file);
        Assert.Contains("await SubmitOwnedObjectHeaderAsync(context,cursor,inverse,undo ? -1 : 1,source)",file);
        Assert.Contains("Direction:direction,HistorySource:historySource",file);
        Assert.Contains("!ReferenceEquals(source[index],pending.HistorySource)",file);
        Assert.Contains("if (target.Count>100) target.RemoveAt(0);",file);
        Assert.Contains("command.IsRejectedHistoryEvidence(result)",file);
        Assert.Contains("SettleOwnedObjectHeaderHistory(pending,result,read.Cursor,current)",file);
        Assert.Contains("SettleOwnedObjectHeaderHistory(pending,result,proofCursor,current)",file);
        var reload=file.IndexOf("await ReloadNavigationDataAsync(SameShell)",StringComparison.Ordinal);
        var proof=file.IndexOf("var proof=await SqlFeedSnapshot.RunOwnedSchema32Async",reload,StringComparison.Ordinal);
        var proofCursor=file.IndexOf("proofCursor=proof.Cursor;",proof,StringComparison.Ordinal);
        var history=file.IndexOf("SettleOwnedObjectHeaderHistory(pending,result,proofCursor,current)",proofCursor,StringComparison.Ordinal);
        Assert.True(reload>=0 && proof>reload && proofCursor>proof && history>proofCursor);
        Assert.Contains("SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed)",file[proof..proofCursor]);
        Assert.Contains("command.IsConfirmedCurrent(conn,tx,pending.Cursor,cursor,_objectHeaderSession,result,ct)",file[proof..proofCursor]);
        Assert.Contains("ScopedShellCursor?.IsCompletedContinuationOf(displayed)!=true",file[proof..proofCursor]);
        Assert.DoesNotContain("SettleOwnedObjectHeaderHistory(pending,result,ScopedShellCursor,current)",file);
        var settle=file.IndexOf("private void SettleOwnedObjectHeaderHistory",StringComparison.Ordinal);
        var close=file.IndexOf("private void GuardOwnedObjectHeaderClose",settle,StringComparison.Ordinal);
        Assert.True(settle>=0 && close>settle);
        var settlement=file[settle..close];
        Assert.Contains("SqlWriteReceipt.RequireConfirmed",settlement);
        Assert.Contains("!cursor.IsCompletedContinuationOf(pending.Cursor)",settlement);
        Assert.Contains("ClearOwnedObjectHeaderHistory(pending)",settlement);
        Assert.DoesNotContain("ExecutePrepared",settlement);
        Assert.DoesNotContain("EnqueueScoped",settlement);
        Assert.Equal(1,file.Split("new ContractCellSaveQueue").Length-1);
        var core=Source("../GmcSmeta.Core/Db/SqlServerWorkspace.ObjectHeaderCommand.cs");
        Assert.Contains("new SqlWriteConflictException(new(change.Target,change.Expected,before,change.Desired,Isolated:false))",core);
    }

    [Fact]
    public void OnlyDirectRejectedOwnedInverseCanInvalidateItsHeaderHistory()
    {
        var file=Source("MainWindow.OwnedObjectHeader.cs");
        var start=file.IndexOf("private async Task ResolveOwnedObjectHeaderAsync(",StringComparison.Ordinal);
        Assert.True(start>=0);
        var settled=file[start..];
        var direct=settled.IndexOf("SqlWriteReceipt.IsConfirmedNonApplication(_objectHeaderSession,command.Intent,result,journalOnly:queriedJournal)",StringComparison.Ordinal);
        var proof=settled.IndexOf("command.IsRejectedHistoryEvidence(result)",StringComparison.Ordinal);
        var clear=settled.IndexOf("ClearOwnedObjectHeaderHistory(pending);",StringComparison.Ordinal);
        var confirm=settled.IndexOf("_objectHeaderPending=pending with {Confirmed=result};",StringComparison.Ordinal);
        Assert.True(direct>=0 && proof>direct && clear>proof && confirm>clear);
        Assert.Contains("!ReferenceEquals(_objectHeaderPending,pending)",settled[..direct]);
        Assert.Contains("HeaderHistoryOwner(history,pending.Connection,pending.Nonce,pending.ObjectId)",settled[direct..proof]);
        Assert.Contains("pending.Cursor.IsCompletedContinuationOf(history.Cursor)",settled[direct..proof]);
    }

    [Fact]
    public void OwnedRenameUsesExistingInlineAndTreeInputAndSharedReceiptOwner()
    {
        var shell=Source("MainWindow.xaml.cs");
        Assert.Contains("RenameOwnedObjectAsync(obj,nonce,page:true)",shell);
        Assert.Contains("RenameOwnedObjectAsync(target,nonce,page:false)",shell);
        Assert.Contains("SaveOwnedPageRenameAsync(owned,name)",shell);
        Assert.Contains("_ownedPageRenameDraft = null;",shell);
        Assert.Contains("ownedHeader:true",shell);
        var file=Source("MainWindow.OwnedObjectHeader.cs");
        var capture=file.IndexOf("HeaderCommand.CaptureRenameAsync",StringComparison.Ordinal);
        var inline=file.IndexOf("ShowPageRenameEditor(basis.Name)",capture,StringComparison.Ordinal);
        var prompt=file.IndexOf("new PromptDialog",capture,StringComparison.Ordinal);
        Assert.True(capture>=0 && inline>capture && prompt>inline);
        Assert.Contains("StringComparer.Ordinal.Equals(basis.Name,target.Name)",file);
        Assert.Contains("context.DataGeneration==_navigationDataGeneration",file);
        Assert.Contains("HeaderCommand.CreateRename(draft.Context.Route.Nonce!",file);
        Assert.Contains("SubmitOwnedObjectHeaderAsync(draft.Context,draft.Basis.Cursor,command)",file);
        Assert.Equal(1,file.Split("new ContractCellSaveQueue").Length-1);
        Assert.DoesNotContain("SaveSqlServerObjectRename",file);
        Assert.DoesNotContain("SqlServerDatabase.Revision",file);
    }
}

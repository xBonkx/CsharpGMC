using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A1809's controlled no-copy linked parent fixture with the *existing* root
// identity FIFO. Only the SQL delegate is held/simulated; no live SQL claim.
internal static class ScopedLinkedTextHeldChecks
{
    internal static void Check(ScopedEnterHarness h,DataGrid grid,EstimateDocument doc,
        SqlEstimateIdentityOriginal tree,bool? unknown)
    {
        static void Need(bool b,string detail){if(!b)throw new InvalidOperationException("LINKED_TEXT_HELD "+detail);}
        const BindingFlags members=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance;
        const string nameInput="Material 31 revised",unitInput="kg";
        var a=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==31);
        var b=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==42);
        var name=grid.Columns.Single(c=>c.SortMemberPath=="name");
        var unit=grid.Columns.Single(c=>c.SortMemberPath=="unit");
        SqlWritePreparedCommand[] Accepted()
        {
            var burst=h.Get("_scopedCellBurst");
            if(burst is null)return [];
            var entries=(System.Collections.IEnumerable)(burst.GetType().GetProperty("Accepted",members)?.GetValue(burst)
                ??throw new InvalidOperationException("Missing actual text FIFO entries."));
            return entries.Cast<object>().Select(e=>(SqlWritePreparedCommand)
                (e.GetType().GetProperty("Command",members)?.GetValue(e)??e.GetType().GetField("Command",members)!.GetValue(e)!)).ToArray();
        }
        void Exact(SqlWritePreparedCommand command,long id,string field,string value)
        {
            Need(command.Adapter is SqlEstimateIdentityCommand writer &&
                writer.MatchesOrdinaryTextQueueOriginal(tree,id,field) && command.Intent.AtomicGroupId is null &&
                command.Intent.ClientSessionId==h.Session &&
                command.Intent.Changes is [var change] &&
                change.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field) &&
                change.Expected.Equals(field=="name"?tree.Rows[id].Name:tree.Rows[id].Unit) &&
                change.Desired.Equals(SqlWriteValue.From(value)), "wrong native text target or original");
        }
        TextBox Edit(EditableEstimateRow row,DataGridColumn column)=>ScopedEnterHarness.Begin(grid,row,column)
            ??throw new InvalidOperationException("Missing linked text editor "+row.Id+"/"+column.SortMemberPath);
        void Wait(Func<bool> done,string operation)
        {
            var timer=System.Diagnostics.Stopwatch.StartNew();
            ScopedEnterHarness.Wait(()=>done()||timer.ElapsedMilliseconds>8000,operation);
            Need(done(),operation);
        }
        h.Window.Activate();
        Edit(a,name).Text=nameInput;
        ScopedEnterHarness.Enter(grid);
        var first=Accepted();
        // Crucially no pump/wait between Enter and the reservation assertion:
        // the safe root must not fall through to a pending asynchronous prepare.
        Need(first.Length==1 && a.Name==nameInput,"first Enter did not reserve and display synchronously");
        Exact(first[0],31,"name",nameInput);
        Wait(()=>h.Submitted.Length==1,"first actual text command held in the existing FIFO");
        Need(ReferenceEquals(first[0],h.Submitted[0]),"a separate preparation/SQL lane stole A");
        Need(ScopedEnterHarness.Begin(grid,a,unit) is null,"same-row second identity editor bypassed exclusion");
        h.Set("_serverConflict",true);
        Need(ScopedEnterHarness.Begin(grid,b,unit) is null,"peer conflict admitted B");
        h.Set("_serverConflict",false);
        h.Set("_estimate",doc with{Locked=true});
        Need(ScopedEnterHarness.Begin(grid,b,unit) is null,"signed replacement admitted B");
        h.Set("_estimate",doc);
        Edit(b,unit).Text=unitInput;
        ScopedEnterHarness.Enter(grid);
        var pair=Accepted();
        Need(pair.Length==2 && h.Submitted.Length==1 && ReferenceEquals(pair[0],first[0]) &&
            a.Name==nameInput && b.Unit==unitInput,"second Enter waited for A's SQL or lost its native input");
        Exact(pair[1],42,"unit",unitInput);
        Need(SqlEstimateIdentityCommand.CanFollowOrdinaryTextQueue(pair[0],pair[1]) &&
            pair[0].DomainScope.ConflictsWith(pair[1].DomainScope),"real SQL membership scope was lost");
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
        Need(history.Count==0,"pending text received premature history");
        if(unknown.HasValue)
        {
            h.RejectNext(unknown.Value);
            Wait(()=>h.Get("_scopedWritePending") is false,"text refusal collected");
            var ledger=(CellEditRecoveryLedger)h.Get("_cellRecovery")!;
            Need(h.Submitted.Length==1 && h.Get("_serverConflict") is true && history.Count==0 &&
                ledger.Snapshot().Any(e=>!e.UnknownCommit && e.Edit.Field=="unit" &&
                    e.Edit.Input==unitInput && e.Edit.PositionIds.SequenceEqual([42L])),
                "tail was sent, input lost, or invented Undo after rejection/unknown");
            Console.WriteLine($"LINKED_TEXT_HELD_OFFLINE {(unknown.Value?"unknown":"rejected")} tail_not_sent=true input_retained=true no_undo=true SQL=controlled");
            return;
        }
        h.AckIdentityText(tree,31,"name",19,101);
        Wait(()=>h.Submitted.Length==2 || h.Get("_serverConflict") is true,"second exact FIFO dispatch");
        Need(h.Submitted.Length==2 && ReferenceEquals(h.Submitted[1],pair[1]),"B refused or replaced after A ACK");
        h.AckIdentityText(tree,42,"unit",19,102);
        ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
        Need(history.Count==2 && history.Select(x=>x.Command).SequenceEqual(pair) &&
            h.Get("_scopedCellReadbacks") is System.Collections.IDictionary {Count:2},"missing own ordered receipt history");
        for(var i=0;i<2;i++)
        {
            var (command,result)=history[i];
            var writer=(SqlEstimateIdentityCommand)command.Adapter;
            var receipt=result.Receipt!;
            var delta=command.Intent.Changes.Single();
            Need(SqlWriteReceipt.IsConfirmed(h.Session,command.Intent,result) &&
                receipt.GeneratedIdentity is {} artifact &&
                writer.DecodeProof(artifact,new SqlWriteGeneratedIds.RequestIdentity(command.Intent))[delta.Target.Id]
                    ==new SqlEstimateIdentityCommand.CatalogDelta(19,101+i),"missing exact own native catalog artifact");
            var inverse=writer.CreateInverse(h.Session,result,Guid.NewGuid());
            Need(inverse.Intent.Changes.SequenceEqual([new SqlWriteChange(delta.Target,delta.Desired,delta.Expected)]),
                "own inverse changed an unrelated position");
        }
        Console.WriteLine("LINKED_TEXT_HELD_OFFLINE independent=2 before_first_ACK=true receipts=2 own_inverses=2 SQL=controlled");
    }
}

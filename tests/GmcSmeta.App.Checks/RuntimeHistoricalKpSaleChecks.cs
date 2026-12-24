using System.Data;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The restore and runtime database identity were already checked by RuntimeInputBurstChecks.
// Drive the real document which normal identity correctly denies. Never use the user's visible Fresh DB.
internal static class RuntimeHistoricalKpSaleChecks
{
    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" || document!=24 ||
            !new SqlConnectionStringBuilder(cs).InitialCatalog.EndsWith("ReplayPristine",StringComparison.Ordinal) ||
            !Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var epoch))
            throw new InvalidOperationException("Historical sale requires reviewed KP24 on separate disposable replay");
        const long first=11410,second=11411;
        object? Field(string name)=>typeof(EstimateView).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(page);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Field("_scopedUndo")!).ToArray();
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        void Require(bool pass,string text){if(!pass)throw new InvalidOperationException(text);}
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var col=grid.Columns.Single(c=>c.SortMemberPath=="price" && c.Visibility==Visibility.Visible && !c.IsReadOnly);
        SqlWriteTarget Price(long id)=>new(SqlWriteEntity.Position,id,"price");
        SqlFinancialGraphOriginal Native()
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            var original=SqlFinancialGraphCommand.HistoricalKpSale.Capture(c,tx,document,nonce,epoch,default)
                ??throw new InvalidOperationException("Exact historical KP owner/roots missing");
            tx.Commit();return original;
        }
        SqlLinkedFinancialGraph.Snapshot Child()
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            var result=SqlLinkedFinancialGraph.Read(c,tx,1);tx.Commit();return result;
        }
        var original=Native();var child=Child();var expected=original.Graph;
        Require(Field("_scopedEstimateFinancial") is null && Field("_historicalKpSale") is not null,
            "Historical price accidentally became general financial authority");
        Require(original.HistoricalSale!.CanEdit(original,first) && original.HistoricalSale.CanEdit(original,second) &&
            !SqlFinancialGraphCommand.SupportsCell(original,first,"qty") && !SqlFinancialGraphCommand.SupportsCell(original,second,"purchase_price"),
            "Historical role is not restricted to the two reviewed sale candidates");
        int start=History().Length;
        void CheckNative(string where)
        {
            Require(SqlLinkedFinancialGraph.Same(expected,Native().Graph) && SqlLinkedFinancialGraph.Same(child,Child()),where+" full native graph changed");
            Require(Field("_serverConflict") is not true && Field("_saveError") is null && Field("_scopedUnresolved") is null,where+" editor conflict");
        }
        string Input(long id,double plus)=>((double?)original.Graph.Cells[Price(id)].Value+plus??plus).ToString("R",CultureInfo.InvariantCulture);
        var posts=new List<SqlLinkedFinancialGraph.Snapshot>();
        void Enter(long id,string input)
        {
            var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem);
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col);
            if(cell is null){grid.ScrollIntoView(row,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,col);}
            Require(cell is not null,"Target not realized");
            GridEditingChecks.Click(cell!,1);var typed=GridEditingChecks.TypeAtCell(cell!,input[..1]);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            Require(typed.Handled && editor is {IsKeyboardFocusWithin:true,IsReadOnly:false} && editor.Text==input[..1] &&
                ReferenceEquals(grid.CurrentCell.Item,row) && ReferenceEquals(grid.CurrentCell.Column,col),"Physical first symbol refused: "+id);
            if(input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
            Require(NumberText.Parse(editor!.Text)==decimal.Parse(input,CultureInfo.InvariantCulture),"Native editor rejected number");
            ScopedEnterHarness.Enter(grid);
        }
        void CheckReceipt(long id,string input,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) last)
        {
            var logged=last.Command.Intent;
            Require(last.Command.Adapter is SqlFinancialGraphCommand && logged.Changes.Count==2 &&
                SqlWriteReceipt.IsConfirmed(logged.ClientSessionId,logged,last.Result) &&
                logged.Changes.Any(x=>x.Target==Price(id) && x.Expected.Equals(expected.Cells[Price(id)]) &&
                    x.Desired.MatchesNative(double.Parse(input,CultureInfo.InvariantCulture))) &&
                logged.Changes.Any(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas") && x.Expected.Equals(x.Desired)),
                "Missing exact price+raw receipt");
            expected=expected.ProjectCell(logged.Changes.Single(x=>x.Target==Price(id)));posts.Add(expected);
        }
        var values=new[]{(Id:first,Input:Input(first,12.5)),(Id:second,Input:Input(second,13.25))};
        if(Environment.GetEnvironmentVariable("GMC_INPUT_HISTORICAL_SALE_READBACK")=="1")
        {
            // Hold the real ACK snapshot before SQL opens, after A's actual
            // durable receipt. B must cancel only this obsolete reader, enter
            // the same FIFO, and retain every own history ticket.
            Enter(first,values[0].Input);
            var (read,reload)=ScopedEnterHarness.HoldConfirmedReadback(page);
            var fifo=Field("_scopedCellBurst");var queue=Field("_scopedQueue");
            Require(History().Length==start+1 && fifo is not null && queue is not null,"Expected actual first own ACK");
            Enter(second,values[1].Input);
            Require(read.IsCancellationRequested && !ReferenceEquals(read,Field("_reloadCancellation")) &&
                ReferenceEquals(fifo,Field("_scopedCellBurst")) && ReferenceEquals(queue,Field("_scopedQueue")) &&
                fifo!.GetType().GetField("CompanyRows",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(fifo) is HashSet<long> roots &&
                roots.SetEquals([first,second]),"Independent B did not supersede only the held A reader");
            Program.PumpUntil(()=>reload.IsCompleted,"obsolete historical read relinquished its worker");
            reload.GetAwaiter().GetResult();
            Program.PumpUntil(()=>Idle()&&History().Length==start+2,"historical exact sparse continuation");
            for(int i=0;i<values.Length;i++)CheckReceipt(values[i].Id,values[i].Input,History()[start+i]);
            var published=Field("_historicalKpSale");
            var privateOriginal=published?.GetType().GetProperty("Original")?.GetValue(published) as SqlFinancialGraphOriginal;
            Require(Field("_scopedEstimateFinancial") is null && Field("_scopedEstimateIdentity") is null &&
                privateOriginal is not null && ReferenceEquals(privateOriginal.Graph,((SqlFinancialGraphCommand)History()[^1].Command.Adapter).ExpectedGraph),
                "Readback did not retain the exact typed terminal graph, or granted broad identity");
            CheckNative("held historical ACK reader");
        }
        else if(Environment.GetEnvironmentVariable("GMC_INPUT_HISTORICAL_SALE_BURST")=="1")
        {
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) "+
                    "JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx);
                hold.Parameters.AddWithValue("@id",first);hold.Parameters.AddWithValue("@doc",document);hold.CommandTimeout=5;
                Require(Convert.ToInt64(hold.ExecuteScalar())==first,"Cannot hold exact first fixture root");
                Enter(first,values[0].Input);
                var fifo=Field("_scopedCellBurst");var queue=Field("_scopedQueue");
                Enter(second,values[1].Input);
                Require(fifo is not null && queue is not null && ReferenceEquals(fifo,Field("_scopedCellBurst")) &&
                    ReferenceEquals(queue,Field("_scopedQueue")) && History().Length==start &&
                    fifo.GetType().GetField("CompanyRows",BindingFlags.Instance|BindingFlags.NonPublic)?.GetValue(fifo) is HashSet<long> roots &&
                    roots.SetEquals([first,second]),"Second reservation did not enter same FIFO before A's ACK");
                foreach(var (id,input) in values)
                {
                    var r=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem);
                    Require(r.DisplayAmount==Money.Amount(r.Source.Qty,Money.FromDouble(double.Parse(input,CultureInfo.InvariantCulture))),
                        "Displayed line amount is not exact before SQL: "+id);
                }
                tx.Rollback();
            }
            Program.PumpUntil(()=>Idle()&&History().Length==start+2,"historical FIFO native readback");
            for(int i=0;i<values.Length;i++)CheckReceipt(values[i].Id,values[i].Input,History()[start+i]);
            CheckNative("held historical burst");
        }
        else foreach(var (id,input) in values)
        {
            int before=History().Length;Enter(id,input);
            Program.PumpUntil(()=>Idle() && History().Length==before+1,"historical sale real confirmation");
            CheckReceipt(id,input,History()[^1]);CheckNative("forward "+id);
        }
        void HistoryButton(bool undo,SqlLinkedFinancialGraph.Snapshot next)
        {
            var name=undo?"UndoButton":"RedoButton";int count=History().Length;
            Require(page.FindName(name) is Button {IsEnabled:true},"Missing history button "+name);
            ((Button)page.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Idle()&&History().Length==count+(undo?-1:1),name);
            expected=next;CheckNative(name);
        }
        HistoryButton(true,posts[0]);HistoryButton(false,posts[1]);HistoryButton(true,posts[0]);HistoryButton(true,original.Graph);
        Require(History().Length==start,"History did not return to native baseline");
        Console.WriteLine("HISTORICAL_HISTORY 2 native editors, 4 own history operations; baseline restored");

        // Two separate actual SQL writers prepare from the SAME original. No scope conflict;
        // the second independent receipt must not overwrite the first. Same-root stale fails.
        original=Native();var sa=Guid.NewGuid();var sb=Guid.NewGuid();
        SqlFinancialGraphCommand Make(long id,double delta,Guid session)=>
            original.HistoricalSale!.Prepare(original,id,Input(id,delta),Guid.NewGuid(),session);
        var a=Make(first,2.5,sa);var b=Make(second,3.5,sb);var stale=Make(first,8.5,sb);
        Require(!a.PrepareScope(a.Intent).ConflictsWith(b.PrepareScope(b.Intent)),"Independent cells conflict");
        var pa=SqlWriteExecutor.Prepare(a.Intent,a);var pb=SqlWriteExecutor.Prepare(b.Intent,b);
        SqlWriteExecutionResult Confirm(SqlFinancialGraphCommand cmd,SqlWriteExecutionResult result)
        {
            if(result.State==SqlWriteExecutionState.Unconfirmed)
                result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,cmd.Intent); // never execute again
            Require(SqlWriteReceipt.IsConfirmed(cmd.Intent.ClientSessionId,cmd.Intent,result),
                $"No confirmed receipt: {result.State}/{result.ErrorType}/{result.SqlErrorNumber}");
            return result;
        }
        using var go=new ManualResetEventSlim(false);
        var raTask=Task.Run(()=>{go.Wait();return SqlWriteExecutor.ExecutePrepared(cs,pa);});
        var rbTask=Task.Run(()=>{go.Wait();return SqlWriteExecutor.ExecutePrepared(cs,pb);});
        go.Set();Task.WaitAll(raTask,rbTask);
        var ra=Confirm(a,raTask.Result);var rb=Confirm(b,rbTask.Result);
        expected=original.Graph.ProjectCell(a.Intent.Changes.Single(x=>x.Target==Price(first)))
            .ProjectCell(b.Intent.Changes.Single(x=>x.Target==Price(second)));
        Require(SqlLinkedFinancialGraph.Same(expected,Native().Graph),"Peer write lost");
        var rejected=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(stale.Intent,stale));
        if(rejected.State==SqlWriteExecutionState.Unconfirmed)
            rejected=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent);
        Require(SqlWriteReceipt.IsConfirmedNonApplication(sb,stale.Intent,rejected,journalOnly:false),"Stale same-cell write not rejected");
        bool foreignDenied=false;try{_=a.CreateInverse(sb,ra,Guid.NewGuid());}catch(InvalidOperationException){foreignDenied=true;}
        Require(foreignDenied,"Foreign inverse allowed");
        bool unknownDenied=false;try{_=a.CreateInverse(sa,new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid());}
        catch(InvalidOperationException){unknownDenied=true;}
        Require(unknownDenied,"Unconfirmed result acquired inverse");
        var recovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,a.Intent);
        Require(SqlWriteReceipt.IsConfirmed(sa,a.Intent,recovered) && recovered.Receipt!.Changes.SequenceEqual(ra.Receipt!.Changes),
            "Lost ACK did not resolve to the original receipt");
        var undoA=a.CreateInverse(sa,recovered,Guid.NewGuid());
        Confirm(undoA,SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(undoA.Intent,undoA)));
        expected=original.Graph.ProjectCell(b.Intent.Changes.Single(x=>x.Target==Price(second)));
        Require(SqlLinkedFinancialGraph.Same(expected,Native().Graph),"Own undo damaged peer");
        var undoB=b.CreateInverse(sb,rb,Guid.NewGuid());
        Confirm(undoB,SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(undoB.Intent,undoB)));
        Require(SqlLinkedFinancialGraph.Same(original.Graph,Native().Graph)&&SqlLinkedFinancialGraph.Same(child,Child()),"Native baseline not restored");
        Console.WriteLine("PASS historical KP independent two-client + stale/foreign denial + own inverse; full parent and DOP unchanged");
        return 0;
    }
}
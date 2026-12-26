using System.Data;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeLinkedHeldInputChecks
{
    internal static int RunQuantities(EstimateView page,string connection,string nonce,int document)
    {
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_LINKED_QTY_HELD_ONLY")=="1" && document==Document &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==Database &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid) && guid==DatabaseGuid &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment &&
            Environment.GetEnvironmentVariable("GMC_COST_EPOCH")==Epoch.ToString("D") &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only the pinned, separately restored test database");
        object? S(string name)=>Get(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Failed()=>S("_serverConflict") is true || S("_saveError") is not null || S("_scopedUnresolved") is not null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)S("_scopedUndo")!).ToArray();
        void Until(Func<bool> done,string name){Program.PumpUntil(()=>done()||Failed(),name);Need(!Failed(),name+" conflict/unknown; do not retry");}
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;Until(Idle,"real linked KP ready");
        var before=Read(connection,nonce);var basis=S("_scopedEstimateFinancial");
        var graph=Get(basis,"Original") as SqlFinancialGraphOriginal;var series=Get(basis,"LinkedQuantities") as SqlEstimateIdentityCommand.LinkedQuantitySeries;
        var tree=S("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;var shown=S("_estimate") as EstimateDocument;
        var cursor=S("_scopedCursor") as SqlWriteFeedCursor;var session=(Guid)S("_scopedSession")!;
        Need(series is not null && graph is not null && tree is not null && shown is {MoneyFromStages:true} &&
            cursor is not null && cursor.IsSameCompletedCheckpoint(before.Cursor) && ReferenceEquals(Get(basis,"Cursor"),cursor) &&
            SqlLinkedFinancialGraph.Same(graph.Graph,before.Graph) && History().Length==0,"no verified independent roots on exact native snapshot");
        var grid=(DataGrid)page.FindName("EstimateGrid");var col=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&!c.IsReadOnly&&c.Visibility==Visibility.Visible);
        var candidates=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsVirtual&&!r.IsSub&&!r.IsGroup && r.Source.Price>0 &&
            series!.CanReserve(tree!,graph!,shown!,cursor!,r.Source)).Take(2).ToArray();
        Need(candidates.Length==2&&candidates.All(r=>r.Id is not (4485 or 4486)),"requires two approved no-incoming-copy roots; no fixture seeding");
        var expected=new List<SqlWriteChange>();
        foreach(var r in candidates)
        {
            string input=(r.Source.Qty+1m).ToString("0.################",CultureInfo.InvariantCulture);
            Need(series!.TryLiteral(tree!,graph!,shown!,cursor!,r.Source,input,out var delta),"candidate literal refused");
            expected.Add(delta!);
        }
        Exception? gestures=null;bool groupsAndFooter=false,held=false,addresses=false;
        var seen=new HashSet<Guid>();
        try
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc",conn,tx);
                hold.Parameters.AddWithValue("@id",candidates[0].Id);hold.Parameters.AddWithValue("@doc",Document);hold.CommandTimeout=5;
                Need(Convert.ToInt32(hold.ExecuteScalar(),CultureInfo.InvariantCulture)==candidates[0].Id,"missing held root");
                for(int i=0;i<2;i++)
                {
                    var r=candidates[i];var qty=Money.FromDouble((double)expected[i].Desired.Value!);
                    var text=qty.ToString("0.################",CultureInfo.InvariantCulture);
                    var cell=ScopedEnterHarness.VisibleCell(grid,r,col);
                    if(cell is null){grid.ScrollIntoView(r,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,r,col);}
                    Need(cell is not null,"physical cell missing");
                    GridEditingChecks.Click(cell!,1);var input=GridEditingChecks.TypeAtCell(cell!,text[..1]);
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    Need(input.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true} && editor.Text==text[..1],"no actual first-key editor");
                    if(text.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,text[1..]));
                    ScopedEnterHarness.Enter(grid);
                    Need(r.PreviewQtyText==EstimateVisualPolicy.Quantity(qty) && r.DisplayAmount==Money.Amount(qty,r.Source.Price),"immediate quantity or root amount missing");
                    if(i==0){Until(()=>S("_scopedQueue") is ContractCellSaveQueue {PendingCount:>0},"first real pending ACK");held=History().Length==0;}
                }
                Until(()=>Get(S("_rootSaleMoney"),"Applied") is 2 && S("_rootSalePublished") is 2,"both canonical parent projections before ACK");
                var predicted=Get(S("_rootSaleMoney"),"Document") as EstimateDocument;
                groupsAndFooter=predicted is not null && ((TextBlock)page.FindName("TotalText")).Text==N2(predicted.Totals.Total) &&
                    candidates.All(r=>
                    {
                        var section=grid.Items.OfType<EditableEstimateRow>().Single(h=>h.IsSystem&&h.Source.SystemId==r.Source.SystemId);
                        var expectedAmount=predicted.Rows.Single(h=>h.IsSystem&&h.SystemId==r.Source.SystemId).Amount;
                        return section.DisplayAmountText==N2(expectedAmount)&&section.OwnsSectionAmountPreview(expectedAmount);
                    });
            }
            finally{tx.Rollback();}
        }
        catch(Exception ex){gestures=ex;}
        Until(Idle,"confirmed real journal and terminal snapshot");
        var history=History();var terminal=Read(connection,nonce);var image=before.Graph;
        for(int i=0;i<history.Length;i++)
        {
            var (cmd,res)=history[i];
            Need(i<2 && cmd.Adapter is SqlEstimateIdentityCommand writer && res.Receipt is {} own && seen.Add(own.OperationId) &&
                series!.OwnReceipt(writer,own,session,tree!) is {} delta && delta.Target==expected[i].Target &&
                delta.Before.Equals(expected[i].Expected) && delta.After.Equals(expected[i].Desired),"unrecognised receipt; do not guess an inverse");
            image=image.ProjectCell(expected[i]);
        }
        Need(SqlLinkedFinancialGraph.Same(terminal.Graph,image) && terminal.StageDto.Totals==before.StageDto.Totals &&
            terminal.Journal-before.Journal==history.Length,"actual change extends beyond exact receipts; do not guess an inverse");
        addresses=Get(S("_scopedEstimateFinancial"),"LinkedQuantities") is SqlEstimateIdentityCommand.LinkedQuantitySeries {FromOwnReadback:true} &&
            S("_estimate") is EstimateDocument published && published.Totals==terminal.Parent.Totals;
        for(int i=history.Length-1;i>=0;i--)
        {
            var undo=(Button)page.FindName("UndoButton");Need(undo.IsEnabled,"real own Undo unavailable");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));int remaining=i;
            Until(()=>Idle()&&History().Length==remaining,"known own inverse");
        }
        var restored=Read(connection,nonce);
        Need(SqlLinkedFinancialGraph.Same(restored.Graph,before.Graph)&&restored.Parent.Totals==before.Parent.Totals &&
            restored.StageDto.Totals==before.StageDto.Totals && restored.Journal-before.Journal==history.Length*2,"real Undo restore not proven");
        if(gestures is not null)throw new InvalidOperationException("Held WPF quantity input failed; known receipts restored",gestures);
        Need(history.Length==2&&seen.Count==2&&held&&groupsAndFooter&&addresses,"incomplete held WPF / targeted SQL criterion");
        Console.WriteLine($"LINKED_QTY_HELD_NATIVE roots={string.Join(",",candidates.Select(r=>r.Id))} receipts=2 own_undo=2 exact_stage=true targeted=true restored=true");return 0;
    }
}

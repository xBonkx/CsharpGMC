using System.Data;
using System.Diagnostics;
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

// The live startup admission, real window, SQL session and exact disposable-copy
// GUID have already been checked by RuntimeInputBurstChecks. No direct writes,
// synthetic results, changed admission state, or input retries in this test.
internal static class RuntimeSummaryPlanningReadChecks
{
    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        if(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" || document!=30072 ||
            new SqlConnectionStringBuilder(connection).InitialCatalog!="GmcSmetaPilot_TxMeasure_20261224ReplayPristine")
            throw new InvalidOperationException("Reviewed ReplayPristine document required");
        object? State(string name)=>typeof(EstimateView).GetField(name,BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(page);
        static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("SUMMARY_WORK_READ: "+why);}
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Idle() && State("_costSummaryData") is CostSummaryData && Equals(State("_visibleEstimateMode"),"summary"),"native Summary");
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=(DataGrid)panel.FindName("SummaryGrid");
        grid.UpdateLayout();
        var session=(Guid)(State("_scopedSession")??throw new InvalidOperationException("Missing session"));
        foreach(var (id,first,second) in new[]{(71126L,"work_cost","work_sell"),(71127L,"work_sell","price")})
        {
            Need(!Unsafe() && Idle(),"uncertain admission before real gesture");
            var warm=(CostSummaryData)(State("_costSummaryData")??throw new InvalidOperationException("Missing warm basis"));
            var parent=(EstimateDocument)(State("_estimate")??throw new InvalidOperationException("Missing parent"));
            EstimateView.SummaryRow Row()=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow && r.PositionId==id);
            var row=Row();
            Need(row.MemberIds is [var physical] && physical==id && !row.IsFact && !row.IsWork && !row.HasKids && !row.IsTransport,"not an ordinary exact leaf");
            var source=grid.ItemsSource;
            var before=ReadNative();
            double a=before[first]==7?8:7,b=before[second]==12?13:12;
            var after=new Dictionary<string,double?>(before){[first]=a,[second]=b};
            var inputA=a.ToString(CultureInfo.InvariantCulture);var inputB=b.ToString(CultureInfo.InvariantCulture);
            SqlWriteChange Change(string key,double n)=>new(new(SqlWriteEntity.Position,id,key),SqlWriteValue.From(before[key]),SqlWriteValue.From(n));
            var post=SqlServerCostSummary.PreparedMoneyRows(warm,[id],[Change(first,a),Change(second,b)])[id];
            var rows=warm.Rows.Select(r=>r.Id==id?post:r).ToArray();
            var projected=warm with{Rows=rows};
            if(second=="price")
            {
                var preview=EstimateEditPreview.TryCreate(parent,[new(checked((int)id),"price",inputB)])??throw new InvalidOperationException("No canonical parent sale preview");
                projected=projected with{DocumentTotals=preview.Totals,SmrContract=preview.Totals.Smr};
            }
            var amounts=CostSummaryAmounts.Calculate(projected);var group=rows.Where(r=>r.SystemId==row.SystemId).ToArray();
            static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
            static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
                [Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
            static string[] Paint(EstimateView.SummaryRow r)=>
                [r.ShownMoney.Value.MCostText,r.ShownMoney.Value.MSellText,r.ShownMoney.Value.WCostText,r.ShownMoney.Value.WSellText,r.PreviewTotalCostText,r.PreviewTotalSellText];
            var eRow=Values(post.MCost,post.MSell,post.WCost,post.WSell);
            var eGroup=Values(group.Sum(r=>r.MCost),group.Sum(r=>r.MSell),group.Sum(r=>r.WCost),group.Sum(r=>r.WSell));
            var eTotal=Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell);
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),
                ("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            bool ExactPaint()
            {
                var current=grid.Items.OfType<EstimateView.SummaryRow>().ToArray();
                return current.SingleOrDefault(r=>r.IsPositionRow&&r.PositionId==id) is {} p && Paint(p).SequenceEqual(eRow) &&
                    current.SingleOrDefault(r=>r.IsSystemHeader&&r.SystemId==row.SystemId) is {} g && Paint(g).SequenceEqual(eGroup) &&
                    current.SingleOrDefault(r=>r.IsTotalRow) is {} t && Paint(t).SequenceEqual(eTotal) &&
                    tiles.All(v=>panel.FindName(v.Item1) is TextBlock value && value.Text==Money.Format(v.Item2));
            }
            var n=History("_scopedUndo").Length;
            Gesture(first,inputA);
            var burst=State("_scopedCellBurst");var queue=State("_scopedQueue");
            Program.PumpUntil(()=>State("_inputReadback") is not null || Idle() || Unsafe(),"actual confirmed work readback");
            var lease=State("_inputReadback");
            Need(lease is not null && burst is not null && queue is not null && !Unsafe(),"no confirmed unpublished reader; not retrying");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
            {
                try
                {
                    using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx);
                    hold.Parameters.AddWithValue("@id",id);hold.Parameters.AddWithValue("@doc",document);hold.CommandTimeout=5;
                    Need(Convert.ToInt64(hold.ExecuteScalar())==id,"could not pin reviewed row");
                    Gesture(second,inputB);
                    var current=State("_scopedCellBurst");
                    var superseded=current?.GetType().GetProperty("SupersededOwnRead",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(current);
                    Need(ReferenceEquals(current,burst)&&ReferenceEquals(queue,State("_scopedQueue"))&&ReferenceEquals(lease,superseded)&&ReferenceEquals(grid.ItemsSource,source),
                        "gesture did not consume exact read owner in original FIFO");
                    var clock=Stopwatch.StartNew();
                    Program.PumpUntil(()=>ExactPaint() || Unsafe() || clock.Elapsed>TimeSpan.FromSeconds(3),"pending canonical row/group/total/tiles");
                    Need(!Unsafe()&&ExactPaint(),"canonical dependent money missing before SQL release");
                    Console.WriteLine($"SUMMARY_WORK_READ_PENDING row={id} fields={first}->{second} first_attempt=true actual_ack_read=true one_fifo=true row_group_total_six_tiles=true render_ms={clock.Elapsed.TotalMilliseconds:F1}");
                }
                finally{tx.Rollback();}
            }
            Program.PumpUntil(()=>Idle()||Unsafe(),"actual SQL settle");
            var h=History("_scopedUndo");Need(!Unsafe() && h.Length==n+2 && h[^2].Command.Intent.OperationId!=h[^1].Command.Intent.OperationId,"two individual undo steps not retained");
            VerifyReceipt(h[^2],first,a);VerifyReceipt(h[^1],second,b);
            Confirm(after);Need(ExactPaint(),"final canonical display changed");
            foreach(bool undo in new[]{true,false})
            {
                string key=undo?"_scopedUndo":"_scopedRedo", name=undo?"UndoButton":"RedoButton";int count=History(key).Length;
                var button=(Button)page.FindName(name);Need(button.IsEnabled&&count>0,"own "+name+" not available");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Program.PumpUntil(()=>Unsafe() || Idle() && History(key).Length==count-1,"actual "+name);
                var expected=new Dictionary<string,double?>(after);if(undo)expected[second]=before[second];
                Need(!Unsafe(),name+" left uncertain state");Confirm(expected);
            }
            Need(ExactPaint(),"redo changed exact presentation");
            Console.WriteLine($"SUMMARY_WORK_READ_RESULT row={id} fields={first}->{second} exact_native=true journal_receipts=2 own_undo_redo=true pass=true");

            void Gesture(string field,string input)
            {
                var col=grid.Columns.Single(c=>RuntimeInputBurstChecks.NativeField("Summary",c.SortMemberPath)==field);
                Need(col.Visibility==Visibility.Visible,"column not visible: "+field);
                grid.ScrollIntoView(row,col);grid.UpdateLayout();
                var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("Missing real cell: "+field);
                var clock=Stopwatch.StartNew();
                GridEditingChecks.Click(cell,1);
                Need(cell.IsKeyboardFocusWithin && !cell.IsEditing && ReferenceEquals(grid.CurrentCell.Item,row) && ReferenceEquals(grid.CurrentCell.Column,col),"click missed "+field);
                var typed=GridEditingChecks.TypeAtCell(cell,input[..1]);var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                Need(typed.Handled && editor is {IsKeyboardFocusWithin:true,IsReadOnly:false} && editor.Text==input[..1],"first key refused "+field);
                var readyMs=clock.Elapsed.TotalMilliseconds;
                if(input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,input[1..]));
                Need(editor!.Text==input&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col),"editor lost keystrokes");
                int commits=0;bool canceled=false;
                void End(object? _,DataGridCellEditEndingEventArgs e)
                {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col)&&e.EditAction==DataGridEditAction.Commit){commits++;canceled|=e.Cancel;}}
                grid.CellEditEnding+=End;
                clock.Restart();try{ScopedEnterHarness.Enter(grid);}finally{grid.CellEditEnding-=End;}
                Need(commits==1&&!canceled&&!cell.IsEditing,"Enter did not commit exactly once: "+field);
                Console.WriteLine($"SUMMARY_WORK_READ_INPUT row={id} field={field} first_editor_ms={readyMs:F1} enter_return_ms={clock.Elapsed.TotalMilliseconds:F1}");
            }
            Dictionary<string,double?> ReadNative()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var sql=new SqlCommand("SELECT p.price,p.work_cost,p.work_sell,p.qty FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id)",conn);
                sql.Parameters.AddWithValue("@id",id);sql.Parameters.AddWithValue("@doc",document);
                using var r=sql.ExecuteReader();Need(r.Read(),"fixture no longer an ordinary leaf");var result=new Dictionary<string,double?>();
                foreach(string f in new[]{"price","work_cost","work_sell","qty"})result[f]=r[f] is DBNull?null:Convert.ToDouble(r[f],CultureInfo.InvariantCulture);
                return result;
            }
            void Confirm(Dictionary<string,double?> expected)
            {var actual=ReadNative();Need(expected.All(p=>actual[p.Key]==p.Value),"native postimage mismatch");}
            void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,string field,double value)
            {
                var cmd=step.Command;var receipt=step.Result.Receipt;
                Need(SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is not null &&
                    receipt.Changes.Count(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==id&&c.Target.Field==field&&
                        Equals(c.Before.Value,before[field]) && Equals(c.After.Value,value))==1,"native ACK mismatch: "+field);
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
                sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
                using var r=sql.ExecuteReader();
                Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&
                    r.GetByte(2)==1&&!r.IsDBNull(3)&&SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes),"journal mismatch: "+field);
            }
        }
        return 0;
    }
}

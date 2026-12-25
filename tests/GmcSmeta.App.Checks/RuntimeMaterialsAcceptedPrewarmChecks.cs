using System.Collections;
using System.Data;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real completed hidden native read, actual pending routed quantity, first
// visible Materials loan. Dispatcher priority is test orchestration only.
internal static class RuntimeMaterialsAcceptedPrewarmChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private const string Database="GmcSmetaPilot_Test_Dot_PosPairH_20261225",Deployment="55322ef524514b8da7967e7ca7d01530";
    private static readonly Guid DatabaseGuid=Guid.Parse("6e97a58e-b1b1-4c9d-baa8-d21c1f905c11"),Epoch=Guid.Parse("f96bc048-09f9-4a1c-8889-a37e31835620");
    private const int Document=30072,A=71133,B=71134;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)
        ??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("ACCEPTED_PREWARM: "+why);}
    private static bool Same(object? before,object? after)=>SqlWriteValue.From(before).MatchesNative(after);
    private static Dictionary<(long,string),object?> ReadNative(string connection,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        using var cmd=new SqlCommand("SELECT p.id,p.qty,p.price,p.purchase_price,p.work_price,p.work_cost,p.work_sell,p.formulas,p.name,p.unit "+
            "FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id IN (@a,@b) "+
            "AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.area_manual IS NULL AND ISNULL(p.out_of_kp,0)=0 ORDER BY p.id",conn);
        cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@a",A);cmd.Parameters.AddWithValue("@b",B);
        using var reader=cmd.ExecuteReader();var result=new Dictionary<(long,string),object?>();
        while(reader.Read())for(int i=1;i<reader.FieldCount;i++)
            result.Add((reader.GetInt64(0),reader.GetName(i)),reader.IsDBNull(i)?null:reader.GetValue(i));
        Need(result.Count==18,"exact two native roots missing");
        return result;
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES" &&
            Environment.GetEnvironmentVariable("GMC_INPUT_MATERIALS_ACCEPTED_PREWARM")=="1" &&
            new SqlConnectionStringBuilder(connection).InitialCatalog==Database && document==Document &&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid) && guid==DatabaseGuid &&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==Deployment &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && StartupTrace.Enabled,"exact reviewed disposable PosPairH and trace directory only");
        object? State(string name)=>Member(page,name);
        bool Unsafe()=>State("_scopedUnresolved") is not null || State("_saveError") is not null || State("_serverConflict") is true;
        bool Idle()=>!page.CacheReadOrWriteInProgress && !page.HasUnsettledCacheWrites && !page.NestedCacheAsyncInProgress;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            State(name) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        Need(floor is {IsPartial:false} && floor.ProtocolEpoch==Epoch && History("_scopedUndo").Length==0 && !Unsafe(),"fresh actual owner/history required");
        var session=(Guid)State("_scopedSession")!;
        var doc=(EstimateDocument)State("_estimate")!;
        var baseline=ReadNative(connection,nonce);
        Need(Same(baseline[(A,"qty")],2d)&&Same(baseline[(A,"price")],11d)&&Same(baseline[(B,"qty")],2d)&&Same(baseline[(B,"price")],0d),"fixture baseline already changed; no retry");
        var desired=new Dictionary<(long,string),object?>(baseline){[(A,"qty")]=3d};
        bool NativeExact(Dictionary<(long,string),object?> expected)
        {var read=ReadNative(connection,nonce);return expected.All(p=>read.TryGetValue(p.Key,out var value)&&Same(p.Value,value));}
        var post=EstimateEditPreview.TryCreate(doc,[new(A,"qty","3")])??throw new InvalidOperationException("Exact KP quantity oracle unavailable");
        var kp=(DataGrid)page.FindName("EstimateGrid");
        var row=kp.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==A&&!r.IsSystem&&!r.IsSub);
        var col=kp.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)=="qty");
        kp.ScrollIntoView(row,col);kp.UpdateLayout();
        var cell=ScopedEnterHarness.VisibleCell(kp,row,col);
        Need(cell is not null,"actual physical quantity cell not visible");
        Program.PumpUntil(()=>Unsafe()||State("_materialsAcceptedPrewarm") is not null||State("_materialsData") is not null,"actual hidden prewarm read started");
        var prewarm=State("_materialsAcceptedPrewarm");
        Need(prewarm is not null && State("_materialsData") is null && Member(prewarm,"Read") is Task,"hidden native prewarm already published or not started; scenario not exercised");
        var nativeTask=(Task)Member(prewarm,"Read")!;
        Guid operation=Guid.Empty;bool held=false,done=false;Exception? failure=null;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.Serializable))
        {
            using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK) JOIN dbo.systems s ON s.id=p.system_id "+
                "WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",conn,tx);
            hold.Parameters.AddWithValue("@id",A);hold.Parameters.AddWithValue("@doc",Document);hold.CommandTimeout=5;
            Need(Convert.ToInt64(hold.ExecuteScalar())==A,"exact A hold refused");
            // Queue a real UI input at Send when the actual native transaction
            // has completed, ahead of the normal hidden ApplicationIdle bind.
            _=nativeTask.ContinueWith(_=>page.Dispatcher.InvokeAsync(()=>
            {
                try
                {
                    Need(nativeTask.IsCompletedSuccessfully && ReferenceEquals(prewarm,State("_materialsAcceptedPrewarm")) &&
                        State("_materialsData") is null && ReferenceEquals(floor,Member(prewarm,"Owner")),"prewarm retired/replaced before actual input");
                    var checkpoint=(Member(prewarm,"Checkpoint") as Func<SqlFeedSnapshot.OwnedProjectionCheckpoint?>)?.Invoke();
                    var native=Member(Member(nativeTask,"Result"),"Data") as CostMaterialsData;
                    Need(checkpoint is not null && checkpoint.MatchesDisplayFloor(floor!,State("_scopedFeedKinds") as IReadOnlySet<string>) && native is not null,"completed packet is not the exact old checkpoint");
                    var oldA=native!.Positions.Single(p=>p.Id==A);var oldB=native.Positions.Single(p=>p.Id==B);
                    Need(oldA.Qty==2m&&oldA.Price==11m&&oldB.Qty==2m&&oldB.Price==0m,"prewarm native before-image mismatch");
                    GridEditingChecks.Click(cell!,1);Need(!cell!.IsEditing,"single click opened editor");
                    var typed=GridEditingChecks.TypeAtCell(cell,"3");
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(kp));
                    Need(typed.Handled && editor is {IsKeyboardFocusWithin:true,Text:"3" },"real first digit refused");
                    ScopedEnterHarness.Enter(kp);
                    var accept=(Member(State("_scopedCellBurst"),"Accepted") as IEnumerable)?.Cast<object>().ToArray();
                    Need(accept is [var input] && Member(input,"Completion") is Task {IsCompleted:false} &&
                        Member(input,"Command") is SqlWritePreparedCommand,"actual accepted pending qty missing");
                    var command=(SqlWritePreparedCommand)Member(accept![0],"Command")!;operation=command.Intent.OperationId;
                    var target=new SqlWriteTarget(SqlWriteEntity.Position,A,"qty");
                    Need(command.Intent.ClientSessionId==session && command.Intent.Changes.Any(c=>c.Target==target&&Same(c.Expected.Value,2d)&&Same(c.Desired.Value,3d)),"accepted native target differs");
                    ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
                    EstimateMaterialsPanel? panel()=>((Border)page.FindName("MaterialsPanel")).Child as EstimateMaterialsPanel;
                    EstimateView.MaterialsRow? Mat(long id)=>panel()?.MaterialsGrid.Items.OfType<EstimateView.MaterialsRow>().SingleOrDefault(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsSub);
                    var tiles=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(native.Positions.Select(p=>p.Id==A?p with {Qty=3m}:p)),native.TransportAmount,native.TransportCost);
                    bool Paint()=>panel() is {} view && view.MaterialsGrid.IsVisible && Mat(A) is {Source:{Qty:3m,Price:11m}} a &&
                        a.PendingAmountText==Money.Format(33m) && Mat(B) is {Source:{Qty:2m,Price:0m}} &&
                        view.MatTileRevValue.Text==Money.Format(tiles.Rev) && (tiles.Cost==0m||view.MatTileCostValue.Text==Money.Format(tiles.Cost));
                    Program.PumpUntil(()=>Unsafe()||Paint(),"first actual accepted Materials frame");
                    var tab=State("_acceptedCellTab");var coldRead=Member(tab,"ColdMaterialsRead");
                    var traces=System.IO.Directory.GetFiles(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!,$"startup-{Environment.ProcessId}-*.csv")
                        .SelectMany(System.IO.File.ReadLines).Count(line=>line.Contains(",accepted_materials_prewarm_native_reused,",StringComparison.Ordinal));
                    held=!Unsafe()&&Paint()&&ReferenceEquals(native,Member(tab,"ColdMaterials"))&&ReferenceEquals(checkpoint,Member(coldRead,"Item1"))&&
                        State("_materialsData") is null&&Member(accept[0],"Completion") is Task {IsCompleted:false}&&History("_scopedUndo").Length==0&&traces==1;
                    Console.WriteLine($"ACCEPTED_PREWARM_HELD exact_frame={Paint()} same_native_ref={ReferenceEquals(native,Member(tab,"ColdMaterials"))} same_checkpoint_ref={ReferenceEquals(checkpoint,Member(coldRead,"Item1"))} reused={traces} pass={held}");
                }
                catch(Exception ex){failure=ex;}
                finally{done=true;}
            },DispatcherPriority.Send),TaskContinuationOptions.ExecuteSynchronously);
            try{Program.PumpUntil(()=>done,"actual prewarm completed and accepted visit");}
            finally{tx.Rollback();}
        }
        Program.PumpUntil(()=>Unsafe()||Idle(),"actual quantity receipt");
        Need(!Unsafe()&&Idle(),"unknown actual quantity completion; no retry");
        var history=History("_scopedUndo");
        if(history.Length==0){Need(NativeExact(baseline),"unconfirmed native difference");throw new InvalidOperationException("Prewarm test not exercised",failure);}
        Need(history.Length==1 && history[0].Command.Intent.OperationId==operation &&
            SqlWriteReceipt.IsConfirmed(session,history[0].Command.Intent,history[0].Result) && NativeExact(desired),"wrong own receipt/native state; no inverse");
        ((RadioButton)page.FindName("EstimateModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||Idle(),"actual KP own history");
        var footer=(TextBlock)page.FindName("TotalText");
        bool footerExact=footer.Text==post.Totals.Total.ToString("N2",CultureInfo.GetCultureInfo("ru-RU"));
        Need(!Unsafe()&&page.FindName("UndoButton") is Button {IsEnabled:true},"own undo route unavailable");
        ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==0,"actual own inverse");
        var redo=History("_scopedRedo");
        bool restore=!Unsafe()&&redo.Length==1&&SqlWriteReceipt.IsConfirmed(session,redo[0].Command.Intent,redo[0].Result)&&NativeExact(baseline);
        Console.WriteLine($"ACCEPTED_PREWARM_RESULT held={held} own_receipt=true footer={footerExact} exact_restore={restore} pass={held&&footerExact&&restore&&failure is null}");
        if(failure is not null)Console.WriteLine(failure);
        return held&&footerExact&&restore&&failure is null?0:1;
    }
}
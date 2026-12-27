using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// One reviewed, disposable physical Materials invoice-fact gesture and its own Undo.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string TwinFactFlag="GMC_INPUT_TWIN_MATERIALS_FACT";
    private const string FactDatabase="GmcSmetaPilot_TxMeasure_20261228Fact1",FactDeployment="b015aa0ad5bf490ead7511f90f255488";
    private static readonly Guid FactDatabaseGuid=new("ed47c3ea-15a4-4cf6-ba8f-5d9febaf4093"),FactEpoch=new("71abdf7e-d3c6-49f7-b557-b9bf30554243");
    private const int FactDocument=20066,FactObject=10016,FactPositions=1248,FactSystem=32559;
    private const long FactA=58123,FactB=81191,FactProcA=4231,FactProcB=4618;
    private const decimal FactDesired=777m;
    private static string FactMarker=>Path.Combine(Path.GetTempPath(),"GmcSmeta-Twin-Materials-Fact-"+FactDatabaseGuid.ToString("N")+".once");
    internal static bool TwinFactRequested=>Environment.GetEnvironmentVariable(TwinFactFlag)=="1";
    internal static void RequireTwinFactTarget(SqlConnectionStringBuilder target,Guid guid,string deployment,Guid epoch,int document)
    {
        string? Env(string key)=>Environment.GetEnvironmentVariable(key);
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",TwinFactFlag};
        if(!TwinFactRequested||Env("GMC_INPUT_DISPOSABLE_COPY")!="YES"||Env("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1"||
            target.InitialCatalog!=FactDatabase||target.DataSource!="localhost"||!target.IntegratedSecurity||target.TrustServerCertificate||
            guid!=FactDatabaseGuid||deployment!=FactDeployment||epoch!=FactEpoch||document!=FactDocument||File.Exists(FactMarker)||
            Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&!string.IsNullOrEmpty(Env(k))))
            throw new InvalidOperationException("TWIN_MATERIALS_FACT refused: exact fresh isolated Fact1 target required; never replay.");
    }

    private sealed record FactProcurement(long Id,long Supplier,SqlWriteValue Fact,SqlWriteValue Source,object? TouchAt,object? TouchBy);
    private sealed record FactImage(RuntimeKpPhaseMenuChecks.Native Header,string Collateral,int Procurements,FactProcurement A,FactProcurement B);
    private static FactImage ReadTwinFact(string cs,string nonce)
    {
        var header=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,FactDatabase,FactDatabaseGuid,FactEpoch,document:FactDocument,objectId:FactObject,positions:FactPositions);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var floor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        if(!floor.IsSameCompletedCheckpoint(header.Cursor))throw new InvalidOperationException("TWIN_MATERIALS_FACT native image checkpoint changed");
        using var cmd=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc;
            SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY pr.position_id,pr.id;
            SELECT v.* FROM dbo.suppliers v ORDER BY v.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);cmd.Parameters.AddWithValue("@doc",FactDocument);using var r=cmd.ExecuteReader();
        var selected=new Dictionary<long,FactProcurement>();int procurements=0;
        var digest=SqlWriteFingerprint.ComputeEvidence(w=>
        {
            for(int set=0;set<5;set++)
            {
                int count=0;w.Write(r.FieldCount);
                while(r.Read())
                {
                    count++;w.Write(true);bool target=false;
                    if(set==3)
                    {
                        long pos=SqlInteger.ReadInt64(r,r.GetOrdinal("position_id"));target=pos==FactA;
                        if(pos is FactA or FactB)
                        {
                            object? Raw(string key){int i=r.GetOrdinal(key);return r.IsDBNull(i)?null:r.GetValue(i);}
                            selected.Add(pos,new(SqlInteger.ReadInt64(r,r.GetOrdinal("id")),SqlInteger.ReadInt64(r,r.GetOrdinal("supplier_id")),
                                SqlWriteValue.From(Raw("cost_price")),SqlWriteValue.From(Raw("source")),Raw("updated_at"),Raw("updated_by")));
                        }
                    }
                    for(int i=0;i<r.FieldCount;i++)
                    {
                        string field=r.GetName(i);w.Write(field);
                        // Only the exact A invoice fact and its writer-owned touch metadata may change.
                        if(!target||field is not ("cost_price" or "updated_at" or "updated_by"))SqlNativeValueWitness.WriteEvidence(w,r,i);
                    }
                }
                w.Write(false);if(set==3)procurements=count;
                if(!(set switch{0=>count==1,1=>count==90,2=>count==FactPositions,3=>count==430,4=>count==58,_=>false})||!r.NextResult())
                    throw new InvalidOperationException("TWIN_MATERIALS_FACT exact native row count differs set="+set+" count="+count);
            }
        });
        if(selected.Count!=2||selected[FactA].Id!=FactProcA||selected[FactB].Id!=FactProcB||!r.Read()||r.GetInt64(0)!=header.Journal||r.Read()||r.NextResult())
            throw new InvalidOperationException("TWIN_MATERIALS_FACT exact procurement or journal missing");
        r.Close();tx.Commit();return new(header,digest,procurements,selected[FactA],selected[FactB]);
    }

    internal static int RunTwinFact(EstimateView page,string cs,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        RequireTwinFactTarget(new SqlConnectionStringBuilder(cs),Guid.Parse(Env("GMC_INPUT_DATABASE_GUID")),Env("GMC_COST_DEPLOYMENT"),Guid.Parse(Env("GMC_COST_EPOCH")),document);
        void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("TWIN_MATERIALS_FACT "+why+" no_replay=true");}
        Need(SqlRuntimeAdmission.Active&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"owned runtime admission missing");
        var before=ReadTwinFact(cs,nonce);var graph=before.Header.Graph;
        SqlWriteValue Raw(long id,string field)=>graph.Cells[new(SqlWriteEntity.Position,id,field)];
        Need(before.Header.Journal==0&&before.A is {Id:FactProcA,Supplier:43,Fact.Value:null}&&before.B is {Id:FactProcB,Supplier:30,Fact.Value:null}&&
            graph.Cells.Count==16599&&Raw(FactA,"qty").MatchesNative(2d)&&Raw(FactB,"qty").MatchesNative(1d)&&
            new[]{FactA,FactB}.All(id=>Raw(id,"system_id").MatchesNative((long)FactSystem)&&Raw(id,"parent_id").Value is null&&Raw(id,"stage_src").Value is null&&
                Raw(id,"out_of_kp").MatchesNative(false)&&Raw(id,"formulas").MatchesNative("{}")&&
                !graph.Cells.Any(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field is ("parent_id" or "stage_src")&&p.Value.MatchesNative(id))),
            "exact pristine independent roots missing");
        object? S(string key)=>Member(page,key);
        bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
            Equals(S("_visibleEstimateMode"),"materials")&&S("_scopedCursor") is SqlWriteFeedCursor floor&&
            S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&material.IsCompletedContinuationOf(floor);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        string Status()=> $"failed={Failed()} ready={Ready()} pending={S("_scopedWritePending")} awaiting={S("_saveAwaitingReadback")} undo={History().Length}";
        void Wait(string phase,Func<bool> current){Program.PumpUntil(()=>Failed()||current(),phase);Need(!Failed()&&current(),phase+" "+Status());}
        var session=(Guid)S("_scopedSession")!;
        Need(session!=Guid.Empty&&!Failed()&&History().Length==0&&History(false).Length==0,"fresh mounted history expected");
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;Wait("open current actual Materials",Ready);
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;var grid=(DataGrid)panel.FindName("MaterialsGrid");
        var initial=(CostMaterialsData)S("_materialsData")!;
        Need(Equals(S("_materialsMode"),"kp")&&initial.Positions.Count(p=>p.ParentId is null)==431&&
            initial.Positions.Single(p=>p.Id==FactA) is {ParentId:null,Work:false,IsAreaSummary:false,NativeProcurementId:FactProcA,Fact:null} a&&
            initial.Positions.Single(p=>p.Id==FactB) is {ParentId:null,Work:false,IsAreaSummary:false,NativeProcurementId:FactProcB,Fact:null}&&a.UnitCost!=FactDesired&&
            S("_scopedCursor") is SqlWriteFeedCursor cursor&&cursor.IsSameCompletedCheckpoint(before.Header.Cursor),"mounted no-group fact target differs");
        var expected=MaterialsProjection.PreviewRows(initial,new HashSet<long>{FactA},p=>p with {Fact=FactDesired});
        EstimateView.MaterialsRow Row(long id)=>grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsSub&&r.Source?.ParentId is null);
        var column=grid.Columns.Single(c=>TableColumnMenu.GetFitDisplayPath(c)=="FactText");
        string Tile(string n)=>((TextBlock)panel.FindName(n)).Text;
        string F(decimal? n)=>n is decimal d?Money.Format(d):"";
        bool Frame(bool applied,bool terminal)
        {
            var data=applied?expected:initial;var raw=data.Positions.Single(p=>p.Id==FactA);var values=MaterialsProjection.Position(raw);
            var row=Row(FactA);var control=Row(FactB);var peer=data.Positions.Single(p=>p.Id==FactB);
            var ru=CultureInfo.GetCultureInfo("ru-RU");
            var (rev,cost,cov)=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(data.Positions),data.TransportAmount,data.TransportCost);
            var margin=cov-cost;
            string markup=values.Markup is decimal m?Math.Round(m,0,MidpointRounding.ToEven).ToString("0",ru):"";
            bool cells=row.PendingFactText==F(raw.Fact)&&row.PendingCostText==F(values.UnitCost)&&row.PendingPurchaseAmount==F(values.CostSum)&&
                row.PendingMarginText==F(values.Margin)&&row.PendingMarkupText==markup&&row.PendingSaleText==Money.Format(raw.Price)&&
                row.PendingAmountText==Money.Format(values.Amount)&&control.PendingFactText==F(peer.Fact)&&control.PendingCostText==F(peer.UnitCost);
            bool tiles=Tile("MatTileRevValue")==Money.Format(rev)&&Tile("MatTileCostValue")== (cost!=0m?Money.Format(cost):"не внесена")&&
                Tile("MatTileMarginValue")== (cov!=0m?$"{Money.Format(margin)}  ·  {(margin/cov*100m).ToString("0.0",ru)}%":"—");
            var current=(CostMaterialsData)S("_materialsData")!;var currentA=current.Positions.Single(p=>p.Id==FactA);var currentB=current.Positions.Single(p=>p.Id==FactB);
            bool backing=!terminal||(currentA.Fact==raw.Fact&&currentA.Plan==raw.Plan&&currentA.Price==raw.Price&&currentB==peer&&
                ReferenceEquals(row.Source,currentA)&&ReferenceEquals(control.Source,currentB)&&row.FactText==F(raw.Fact));
            Console.WriteLine($"TWIN_FACT_FRAME applied={applied} terminal={terminal} cells_exact={cells} tiles_exact={tiles} backing_exact={backing} {Status()}");
            return cells&&tiles&&backing;
        }
        void NativeImage(SqlWriteValue fact,long journal)
        {
            var now=ReadTwinFact(cs,nonce);
            Need(now.Header.Journal==journal&&now.Collateral==before.Collateral&&now.Procurements==before.Procurements&&
                now.A.Fact.Equals(fact)&&now.A.Id==before.A.Id&&now.A.Supplier==before.A.Supplier&&now.A.Source.Equals(before.A.Source)&&now.B==before.B&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(now.Header.Cursor),"native fact, plan, control, collateral or cursor differs");
            Console.WriteLine($"TWIN_FACT_NATIVE journal={journal} original_plan_exact=true all_positions_exact={FactPositions} peer_procurement_exact={now.Procurements-1} original_supplier_source_exact=true raw_null={fact.Value is null}");
        }
        var changed=SqlWriteValue.From((double)FactDesired);var cleared=SqlWriteValue.From(null);var target=new SqlWriteTarget(SqlWriteEntity.Procurement,FactProcA,"cost_price");
        var ops=new HashSet<Guid>();
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool forward)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;var old=forward?cleared:changed;var next=forward?changed:cleared;
            Need(cmd.Adapter is SqlProcurementFieldCommand {IsMaterialInvoiceFact:true,Field:SqlProcurementField.FactCost} writer&&writer.PositionIds.SequenceEqual([FactA])&&
                cmd.Intent.Changes.Count==1&&cmd.Intent.Changes[0] is {} change&&change.Target==target&&change.Expected.Equals(old)&&change.Desired.Equals(next)&&
                SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&receipt is {Changes.Count:1}&&ops.Add(cmd.Intent.OperationId)&&
                receipt.Changes[0].Target==target&&receipt.Changes[0].Before.Equals(old)&&receipt.Changes[0].After.Equals(next),"exact own invoice fact receipt missing");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var q=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            q.Parameters.AddWithValue("@op",cmd.Intent.OperationId);q.Parameters.AddWithValue("@session",session);using var r=q.ExecuteReader();
            Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"durable own invoice fact receipt differs");
        }
        Need(Frame(false,true),"initial exact UI projection differs");
        using(var marker=new FileStream(FactMarker,FileMode.CreateNew,FileAccess.Write))System.Text.Json.JsonSerializer.Serialize(marker,new{FactDatabase,FactDatabaseGuid,FactDeployment,FactEpoch,FactDocument,FactA,FactB,StartedUtc=DateTime.UtcNow});
        var row=Row(FactA);Window.GetWindow(page)!.Activate();grid.ScrollIntoView(row,column);grid.UpdateLayout();
        var cell=ScopedEnterHarness.VisibleCell(grid,row,column)??throw new InvalidOperationException("TWIN_MATERIALS_FACT cell not realized");
        Need(column.Visibility==Visibility.Visible&&!column.IsReadOnly,"invoice fact column unavailable");
        GridEditingChecks.Click(cell,1);
        Need(ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column)&&cell.IsKeyboardFocusWithin&&!cell.IsEditing,"physical click selection/focus refused");
        DataGridBeginningEditEventArgs? begun=null;
        void Capture(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column))begun=e;}
        grid.BeginningEdit+=Capture;var firstClock=Stopwatch.StartNew();TextCompositionEventArgs first;
        try{first=GridEditingChecks.TypeAtCell(cell,"7");}finally{grid.BeginningEdit-=Capture;firstClock.Stop();}
        var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
        bool admitted=first.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text=="7"&&ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column);
        Console.WriteLine($"TWIN_FACT_EDITOR admitted={admitted} first_ms={firstClock.Elapsed.TotalMilliseconds:F2} beginning_seen={begun is not null} canceled={begun?.Cancel} {Status()}");
        if(!admitted)
        {
            grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
            Wait("actual editor refused, no replay",Ready);NativeImage(cleared,0);Need(History().Length==0&&History(false).Length==0,"refused editor altered history");return 1;
        }
        TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,"77"));Need(editor!.Text=="777","actual fact input text differs");
        var enterClock=Stopwatch.StartNew();ScopedEnterHarness.Enter(grid);enterClock.Stop();
        bool immediate=Frame(true,false);Console.WriteLine($"TWIN_FACT_ENTER enter_ms={enterClock.Elapsed.TotalMilliseconds:F2} immediate={immediate} pending={page.HasUnsettledCacheWrites}");
        Wait("confirmed actual invoice fact",()=>Ready()&&History().Length==1&&History(false).Length==0);
        Receipt(History().Single(),true);NativeImage(changed,1);bool forward=Frame(true,true);
        // Restore only the known confirmed own receipt, even if its display was red.
        CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));Wait("actual own fact Undo",()=>Ready()&&History().Length==0&&History(false).Length==1);
        Receipt(History(false).Single(),false);NativeImage(cleared,2);bool restored=Frame(false,true);
        Console.WriteLine($"TWIN_FACT_TERMINAL receipts={ops.Count} forward_exact={forward} restored_exact={restored} immediate={immediate} native_restore=true no_replay=true");
        return forward&&restored&&ops.Count==2?0:1;
    }
}
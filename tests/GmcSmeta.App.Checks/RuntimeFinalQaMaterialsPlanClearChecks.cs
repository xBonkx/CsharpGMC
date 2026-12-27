using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Physical Materials multi-cell selection, real clear menu and owned No/Yes.
// Single use on the pinned fresh supplied-backup fixture only.
internal static class RuntimeFinalQaMaterialsPlanClearChecks
{
    internal const string Flag="GMC_INPUT_FINALQA_MATERIALS_PLAN_CLEAR_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_MaterialsPlanClear_20261229A",Deployment="c16d1c06d24748c6bda9e0cb2e02c42a";
    private static readonly Guid DatabaseGuid=Guid.Parse("47b3fec6-46b4-42e1-aedb-05bd97bd5f2c"),Epoch=Guid.Parse("a2c522ef-86dc-4b7c-b528-0304b3760658");
    private const int Document=27,ObjectId=2,Positions=2323,Roots=848,FilterSystem=1194;
    private const long A=11822,B=11823,ProcA=1416,ProcB=1450,PlanBitsA=0x4089000000000000,PlanBitsB=0x40C6A80000000000;
    private static readonly long? SupplierA=43,SupplierB=9;
    private const long QtyBits=0x3FF0000000000000,SaleBitsA=0x4094B40000000000,SaleBitsB=0x40D2C28000000000;
    private static readonly HashSet<long> Selected=[A,B];
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalQAMaterialsPlanClearA-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_MATERIALS_PLAN_CLEAR: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            DatabaseGuid!=Guid.Empty&&Epoch!=Guid.Empty&&Deployment.Length==32&&ProcA>0&&ProcB>0&&
            PlanBitsA!=0&&PlanBitsB!=0&&catalog==Database&&guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&
            document==Document&&!File.Exists(AttemptPath),"exact fresh reviewed supplied-backup fixture required; never replay");
    }
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private sealed record Root(long Id,long SystemId, bool Work,bool AreaSummary);
    private sealed record Purchase(long ProcurementId,long? SupplierId,SqlWriteValue Fact);
    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Header,Dictionary<long,SqlWriteValue> Plans,
        Dictionary<long,SqlWriteValue> Maps,Dictionary<long,Root> RootRows,Dictionary<long,Purchase> SelectedPurchases,string OtherPositionFields,string ProcurementFields,
        string SupplierDirectory,int ProcurementCount);

    private static Native Read(string cs,string nonce)
    {
        var baseline=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,
            document:Document,objectId:ObjectId,positions:Positions);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.IsSameCompletedCheckpoint(baseline.Cursor),"raw position/procurement and financial graph must share completed checkpoint");
        using var cmd=new SqlCommand("""
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY pr.position_id,pr.id;
            SELECT v.* FROM dbo.suppliers v ORDER BY v.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",Document);using var r=cmd.ExecuteReader();
        var plans=new Dictionary<long,SqlWriteValue>();var maps=new Dictionary<long,SqlWriteValue>();var roots=new Dictionary<long,Root>();
        int id=r.GetOrdinal("id"),plan=r.GetOrdinal("purchase_price"),map=r.GetOrdinal("formulas"),parent=r.GetOrdinal("parent_id"),system=r.GetOrdinal("system_id"),
            name=r.GetOrdinal("name"),extra=r.GetOrdinal("extra_json");
        var positionDigest=SqlWriteFingerprint.ComputeEvidence(w=>
        {
            w.Write(r.FieldCount);while(r.Read())
            {
                long row=SqlInteger.ReadInt64(r,id);plans.Add(row,SqlWriteValue.From(r.IsDBNull(plan)?null:r.GetValue(plan)));
                maps.Add(row,SqlWriteValue.From(r.IsDBNull(map)?null:r.GetValue(map)));
                if(r.IsDBNull(parent)) roots.Add(row,new(row,SqlInteger.ReadInt64(r,system),
                    EstimateStatistics.IsWorkName(r.IsDBNull(name)?"":r.GetString(name)),Area.IsSummary(r.IsDBNull(extra)?null:r.GetString(extra))));
                w.Write(true);
                for(int i=0;i<r.FieldCount;i++)
                {
                    w.Write(r.GetName(i));if((i==plan||i==map)&&Selected.Contains(row))continue;
                    SqlNativeValueWitness.WriteEvidence(w,r,i);
                }
            }w.Write(false);
        });
        Need(plans.Count==Positions&&maps.Count==Positions&&roots.Count==Roots&&plans.Values.All(v=>v.Value is null or double)&&maps.Values.All(v=>v.Value is null or string)&&r.NextResult(),"raw position membership differs");
        var purchases=new Dictionary<long,Purchase>();int count=0;
        int prid=r.GetOrdinal("id"),prpos=r.GetOrdinal("position_id"),supplier=r.GetOrdinal("supplier_id"),fact=r.GetOrdinal("cost_price");
        var procurementDigest=SqlWriteFingerprint.ComputeEvidence(w=>
        {
            w.Write(r.FieldCount);while(r.Read())
            {
                long row=SqlInteger.ReadInt64(r,prpos);count++;w.Write(true);
                if(Selected.Contains(row))purchases.Add(row,new(SqlInteger.ReadInt64(r,prid),r.IsDBNull(supplier)?null:SqlInteger.ReadInt64(r,supplier),
                    SqlWriteValue.From(r.IsDBNull(fact)?null:r.GetValue(fact))));
                for(int i=0;i<r.FieldCount;i++){w.Write(r.GetName(i));SqlNativeValueWitness.WriteEvidence(w,r,i);}
            }w.Write(false);
        });
        Need(count==847&&purchases.Count==2&&purchases[A] is {ProcurementId:ProcA,Fact.Value:null}&&purchases[A].SupplierId==SupplierA&&
            purchases[B] is {ProcurementId:ProcB,Fact.Value:null}&&purchases[B].SupplierId==SupplierB&&r.NextResult(),
            "exact selected existing procurement/NULL fact witness differs");
        var directoryDigest=SqlWriteFingerprint.ComputeEvidence(w=>
        {
            w.Write(r.FieldCount);while(r.Read()){w.Write(true);for(int i=0;i<r.FieldCount;i++){w.Write(r.GetName(i));SqlNativeValueWitness.WriteEvidence(w,r,i);}}w.Write(false);
        });
        Need(r.NextResult()&&r.Read()&&r.GetInt64(0)==baseline.Journal&&!r.Read()&&!r.NextResult(),"exact journal differs");
        r.Close();tx.Commit();return new(baseline,plans,maps,roots,purchases,positionDigest,procurementDigest,directoryDigest,count);
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var before=Read(cs,nonce);var graph=before.Header.Graph;
        SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Position,id,field);
        SqlWriteValue Original(long id,string field)=>graph.Cells[Target(id,field)];
        var empty=SqlWriteValue.From(null);
        // Exact original non-NULL empty string maps normalize to {} on a changed
        // literal clear; the owned inverse restores the original zero bytes.
        var originalMap=SqlWriteValue.From("");var clearedMap=SqlWriteValue.From("{}");
        Need(before.Header.Journal==0&&graph.Cells.Count==30830&&graph.HasCompleteNativeSnapshot&&
            before.Plans[A].MatchesNative(BitConverter.Int64BitsToDouble(PlanBitsA))&&before.Plans[B].MatchesNative(BitConverter.Int64BitsToDouble(PlanBitsB))&&
            Selected.All(id=>before.Plans[id].Value is double v&&double.IsFinite(v)&&v>0d&&Original(id,"purchase_price").Equals(before.Plans[id])&&
                Original(id,"qty").MatchesNative(BitConverter.Int64BitsToDouble(QtyBits))&&
                Original(id,"price").MatchesNative(BitConverter.Int64BitsToDouble(id==A?SaleBitsA:SaleBitsB))&&
                before.Maps[id].Equals(originalMap)&&Original(id,"formulas").Equals(originalMap)&&
                SqlServerDatabase.PrepareScopedPurchasePrice(before.Plans[id],before.Maps[id],"").Price.Equals(empty)&&
                SqlServerDatabase.PrepareScopedPurchasePrice(before.Plans[id],before.Maps[id],"").Formulas.Equals(clearedMap)&&Original(id,"parent_id").Value is null&&Original(id,"stage_src").Value is null&&
                Original(id,"system_id").MatchesNative((long)FilterSystem)&&Original(id,"out_of_kp").MatchesNative(false)&&
                !graph.Cells.Any(p=>p.Key.Entity==SqlWriteEntity.Position&&(p.Key.Field is "parent_id" or "stage_src")&&p.Value.MatchesNative(id))),
            "exact pristine independent positive raw plan roots required");
        var expectedNative=before.RootRows.Values.Where(v=>v.SystemId==FilterSystem).OrderBy(v=>v.Id).ToArray();
        Need(expectedNative.Select(v=>v.Id).SequenceEqual(Enumerable.Range(11822,7).Select(id=>(long)id))&&
            expectedNative.All(v=>!v.Work&&v.AreaSummary==(v.Id==11828)&&
                graph.Cells.Count(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field=="parent_id"&&p.Value.MatchesNative(v.Id))==(v.Id==11828?4:0)),
            "exact filtered root/area component membership differs");
        object? S(string name)=>M(page,name);
        bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Ready()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
            Equals(S("_visibleEstimateMode"),"materials")&&S("ScopedMaterialsRequestReady") is true&&
            S("_scopedCursor") is SqlWriteFeedCursor floor&&S("_scopedMaterialsCursor") is SqlWriteFeedCursor mat&&mat.IsCompletedContinuationOf(floor);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        string State()=> $"failed={Failed()} ready={Ready()} pending={S("_scopedWritePending")} awaiting={S("_saveAwaitingReadback")} undo={History().Length}";
        void Wait(string phase,Func<bool> current){Program.PumpUntil(()=>Failed()||current(),phase);Need(!Failed()&&current(),phase+" "+State()+" no replay");}
        var session=(Guid)S("_scopedSession")!;
        Need(!Failed()&&History().Length==0&&History(false).Length==0,"fresh mounted history required");
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;Wait("open current actual Materials",Ready);
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;var grid=(DataGrid)panel.FindName("MaterialsGrid");
        var filter=(ComboBox)panel.FindName("MaterialsSystemFilter");
        var initial=(CostMaterialsData)S("_materialsData")!;
        // Same exact native membership as MaterialsPositionsSql: ISNULL(out_of_kp,0)=0.
        var expectedDtoIds=graph.Cells.Where(p=>p.Key.Entity==SqlWriteEntity.Position&&p.Key.Field=="out_of_kp"&&
            (p.Value.Value is null||p.Value.MatchesNative(false))).Select(p=>p.Key.Id).ToHashSet();
        Need(expectedDtoIds.Count>0&&initial.Positions.Count==expectedDtoIds.Count&&expectedDtoIds.SetEquals(initial.Positions.Select(p=>p.Id))&&
            Selected.All(id=>initial.Positions.Single(p=>p.Id==id) is {ParentId:null,Work:false,IsAreaSummary:false,Fact:null} dto&&
                dto.NativeProcurementId==before.SelectedPurchases[id].ProcurementId&&dto.Plan==Money.FromDouble((double)before.Plans[id].Value!)&&
                dto.UnitCost==dto.Plan&&dto.Qty==Money.FromDouble((double)Original(id,"qty").Value!)&&dto.Price==Money.FromDouble((double)Original(id,"price").Value!)),
            "published Materials original raw owner or price differs");
        var expected=MaterialsProjection.PreviewRows(initial,Selected,p=>p with {Plan=null});
        var expectedRoots=expectedNative.Select(n=>n.Id).ToArray();
        filter.SelectedItem=filter.Items.Cast<object>().Single(o=>Equals(M(o,"Id"),(long)FilterSystem));Wait("actual filtered Materials",Ready);
        var costColumn=grid.Columns.Single(c=>Equals(c.Header,"\u0417\u0430\u043a\u0443\u043f \u0437\u0430 \u0435\u0434."));
        EstimateView.MaterialsRow[] Rows()=>grid.Items.OfType<EstimateView.MaterialsRow>().ToArray();
        EstimateView.MaterialsRow Row(long id)=>Rows().Single(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsSub&&r.Source?.ParentId is null);
        string Tile(string name)=>((TextBlock)panel.FindName(name)).Text;
        bool FilterExact()=>Equals(S("_materialsMode"),"kp")&&Equals(S("_materialsSort"),"kp")&&Equals(M(filter.SelectedItem,"Id"),(long)FilterSystem)&&
            ((TextBox)panel.FindName("MaterialsSearch")).Text.Length==0&&((ToggleButton)panel.FindName("MaterialsNoCostToggle")).IsChecked!=true&&
            ((ToggleButton)panel.FindName("MaterialsNoPriceToggle")).IsChecked!=true;
        void Frame(bool applied)
        {
            Need(Ready()&&FilterExact(),"material view/filter changed");
            var data=applied?expected:initial;var counts=MaterialsTileTotals.CountBySystem(data.Positions);
            var current=(CostMaterialsData)S("_materialsData")!;
            var actual=Rows();var rootRows=actual.Where(r=>r.PositionId>0&&r.Source?.ParentId is null&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsSub).OrderBy(r=>r.PositionId).ToArray();
            var found=rootRows.Select(r=>r.PositionId).ToArray();
            var visibility=(MaterialsVisibleRows)S("_materialsVisibleRows")!;
            Need(MaterialsVisibleRows.SameReferences(actual,visibility.CaptureFilterWork("",false,false,FilterSystem)(default).Rows)&&
                found.SequenceEqual(expectedRoots)&&current.Positions.Count==expectedDtoIds.Count&&expectedDtoIds.SetEquals(current.Positions.Select(p=>p.Id))&&
                rootRows.All(r=>ReferenceEquals(r.Source,current.Positions.Single(p=>p.Id==r.PositionId))),"canonical displayed/native membership differs");
            // Build expected values through the actual existing canonical projection and
            // group accumulator, never an independent costing formula or filtered total.
            var built=EstimateView.MaterialsBuildKp(data,MaterialsProjection.SystemLabels(data.Systems),()=>counts,default);
            var lookup=(IReadOnlyDictionary<long,CostMaterialsPosition>)S("_materialsById")!;
            foreach(var row in rootRows)
            {
                var desired=built.Single(r=>r.PositionId==row.PositionId&&!r.IsGroup&&!r.IsSystemHeader&&!r.IsSub);
                var dto=data.Positions.Single(p=>p.Id==row.PositionId);var observed=row.Source!;
                Need(ReferenceEquals(observed,lookup[row.PositionId])&&observed.Plan==dto.Plan&&observed.UnitCost==dto.UnitCost&&
                    observed.Fact==dto.Fact&&observed.NativeProcurementId==dto.NativeProcurementId&&observed.Supplier==dto.Supplier&&
                    row.Plan==dto.Plan&&row.UnitCost==dto.UnitCost&&row.CostRaw==desired.CostRaw&&
                    row.PendingCostText==desired.PendingCostText&&row.PendingPurchaseAmount==desired.PendingPurchaseAmount&&
                    row.PendingMarkupText==desired.PendingMarkupText&&row.PendingMarginText==desired.PendingMarginText&&row.PendingCostMissing==desired.PendingCostMissing,
                    "canonical displayed leaf cost/markup/margin differs id="+row.PositionId);
            }
            var header=actual.Single(r=>r.IsSystemHeader&&r.SystemId==FilterSystem);
            var expectedHeader=built.Single(r=>r.IsSystemHeader&&r.SystemId==FilterSystem);
            Need(header.PendingPurchaseAmount==expectedHeader.PendingPurchaseAmount&&header.PendingMarginText==expectedHeader.PendingMarginText&&
                header.PendingAmountText==expectedHeader.PendingAmountText,"displayed system header differs");
            var (rev,cost,cov)=MaterialsTileTotals.IncludeTransport(counts.Total,data.TransportAmount,data.TransportCost);
            var margin=cov-cost;
            var revText=Money.Format(rev);var costText=cost!=0m?Money.Format(cost):"\u043d\u0435 \u0432\u043d\u0435\u0441\u0435\u043d\u0430";
            var marginText=cov!=0m?$"{Money.Format(margin)}  \u00b7  {(margin/cov*100m).ToString("0.0",CultureInfo.GetCultureInfo("ru-RU"))}%":"\u2014";
            Need(Tile("MatTileRevValue")==revText&&Tile("MatTileCostValue")==costText&&Tile("MatTileMarginValue")==marginText,
                "canonical whole-document material tiles differ under preserved filter");
            Console.WriteLine($"FINAL_QA_MAT_PLAN_FRAME applied={applied} visible_roots={found.Length} selected_blank={Selected.Count(id=>Row(id).Plan is null)} full_rev={rev} full_cost={cost} full_coverage={cov} group_leaf_tiles_exact=true");
        }
        void NativeImage(bool applied,long journal)
        {
            var now=Read(cs,nonce);
            Need(now.Header.Journal==journal&&now.Header.Graph.Cells.Count==graph.Cells.Count&&now.Header.Graph.HasCompleteNativeSnapshot&&
                now.Header.Graph.OwnerId==graph.OwnerId&&now.OtherPositionFields==before.OtherPositionFields&&
                now.ProcurementCount==before.ProcurementCount&&now.ProcurementFields==before.ProcurementFields&&now.SupplierDirectory==before.SupplierDirectory&&
                now.Plans.Count==before.Plans.Count&&now.Maps.Count==before.Maps.Count&&now.RootRows.Count==before.RootRows.Count&&before.RootRows.All(p=>now.RootRows.TryGetValue(p.Key,out var root)&&root==p.Value)&&
                before.SelectedPurchases.All(p=>now.SelectedPurchases.TryGetValue(p.Key,out var purchase)&&purchase==p.Value)&&
                before.Plans.All(p=>now.Plans.TryGetValue(p.Key,out var value)&&value.Equals(applied&&Selected.Contains(p.Key)?empty:p.Value))&&
                before.Maps.All(p=>now.Maps.TryGetValue(p.Key,out var value)&&value.Equals(applied&&Selected.Contains(p.Key)?clearedMap:p.Value))&&
                graph.Cells.All(p=>now.Header.Graph.Cells.TryGetValue(p.Key,out var value)&&
                    value.Equals(applied&&p.Key.Entity==SqlWriteEntity.Position&&Selected.Contains(p.Key.Id)?p.Key.Field switch
                    {"purchase_price"=>empty,"formulas"=>clearedMap,_=>p.Value}:p.Value))&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(now.Header.Cursor),
                "native entire raw positions/procurement/graph or checkpoint mismatch; no replay");
        }
        Frame(false);NativeImage(false,0);
        Window owner=Window.GetWindow(page)!;ContextMenu? opened=null;bool watching=false;
        EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>
        {if(watching&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,grid))opened=menu;}));
        DataGridCell SelectBoth()
        {
            var a=Row(A);var b=Row(B);owner.Activate();grid.ScrollIntoView(a,costColumn);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,a,costColumn)??throw new InvalidOperationException("actual selected cost cell not realized");
            GridEditingChecks.Click(cell,1);
            Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,a)&&GridSelectionScope.Rows(grid,costColumn).SequenceEqual([a]),
                "actual first physical selection unavailable");
            // This is the real mounted DataGrid's native extended selection,
            // as in RuntimeKsVolumeFinalQaChecks.Filters, no private admission token.
            grid.SelectedCells.Add(new DataGridCellInfo(b,costColumn));
            var selected=GridSelectionScope.Rows(grid,costColumn);
            Need(grid.SelectedCells.Count==2&&selected.SequenceEqual([a,b],ReferenceEqualityComparer.Instance)&&
                ContextMenuTarget.KeyboardCell(grid).IsValid,"actual two physical exact same-column selection unavailable");
            var clearIds=(long[])typeof(EstimateView).GetMethod("MaterialsClearIds",Members)!.Invoke(page,["purchase_price",costColumn])!;
            var admitted=typeof(EstimateView).GetMethod("ScopedMaterialsSelection",Members)!.Invoke(page,["purchase_price",clearIds,costColumn,false]) as EstimateView.MaterialsRow[];
            Need(clearIds.SequenceEqual([A,B])&&admitted is not null&&admitted.SequenceEqual([a,b],ReferenceEqualityComparer.Instance)&&
                typeof(EstimateView).GetMethod("CaptureMaterialsPlanClear",Members)!.Invoke(page,[clearIds,admitted]) is not null,
                "exact native multi-clear selection witness unavailable; no action");
            return cell;
        }
        void Choose(bool apply)
        {
            var cell=SelectBoth();opened=null;watching=true;Exception? dialogError=null;bool confirmed=false;
            try
            {
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;
                cell.RaiseEvent(args);Need(args.Handled,"actual keyboard context route not handled");
                Program.PumpUntil(()=>opened is {IsOpen:true},"actual material context menu");
                var choice=opened!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"\u041e\u0447\u0438\u0441\u0442\u0438\u0442\u044c \u0437\u0430\u043a\u0443\u043f"));
                Need(choice.IsEnabled,"real scoped multi-clear menu disabled");
                CostTabToolbarChecks.OpenModal<Window>(()=>((IInvokeProvider)new MenuItemAutomationPeer(choice).GetPattern(PatternInterface.Invoke)!).Invoke(),dialog=>
                {
                    try
                    {
                        Need(ReferenceEquals(dialog.Owner,owner)&&dialog.Title=="\u041e\u0447\u0438\u0441\u0442\u043a\u0430 \u043c\u0430\u0442\u0435\u0440\u0438\u0430\u043b\u043e\u0432"&&
                            CostTabToolbarChecks.Walk<TextBlock>(dialog).Any(t=>t.Text=="\u041e\u0447\u0438\u0441\u0442\u0438\u0442\u044c \u0437\u0430\u043a\u0443\u043f \u0443 2 \u043f\u043e\u0437\u0438\u0446\u0438\u0439?"),
                            "owned real confirmation title/body/target count differs");
                        dialog.UpdateLayout();var buttons=CostTabToolbarChecks.Walk<Button>(dialog).ToArray();
                        var no=buttons.Single(b=>Equals(b.Content,"\u041d\u0435\u0442"));var yes=buttons.Single(b=>Equals(b.Content,"\u0414\u0430"));
                        Need(no.IsDefault&&!yes.IsDefault&&no.IsEnabled&&yes.IsEnabled,"safe default or real confirmation controls differ");
                        confirmed=true;
                        ((IInvokeProvider)new ButtonAutomationPeer(apply?yes:no).GetPattern(PatternInterface.Invoke)!).Invoke();
                    }
                    catch(Exception failure){dialogError=failure;if(dialog.IsVisible&&ReferenceEquals(dialog.Owner,owner))dialog.Close();}
                });
                if(dialogError is not null)throw new InvalidOperationException("actual owned clear confirmation failed; no replay",dialogError);
                Need(confirmed,"real owned No/Yes not handled");
            }
            finally{watching=false;if(opened is {IsOpen:true})opened.IsOpen=false;}
        }
        SelectBoth();
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,A,B,StartedUtc=DateTime.UtcNow});
        Choose(false);Wait("real No kept current selection",Ready);
        Need(History().Length==0&&History(false).Length==0&&GridSelectionScope.Rows(grid,costColumn).OfType<EstimateView.MaterialsRow>().Select(r=>r.PositionId).SequenceEqual([A,B]),
            "Cancel changed history or exact selection");NativeImage(false,0);Frame(false);
        Console.WriteLine("FINAL_QA_MAT_PLAN_CANCEL real_modal=true journal=0 exact_native=true selection_retained=true");
        Choose(true);Wait("actual two-root clear confirmed",()=>Ready()&&History().Length==1&&History(false).Length==0);
        var own=new HashSet<Guid>();
        void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool applied)
        {
            var cmd=step.Command;var receipt=step.Result.Receipt;
            Need(cmd.Adapter is SqlFinancialGraphCommand {IsSummaryPlanClear:true}&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&
                own.Add(cmd.Intent.OperationId)&&receipt is {Changes.Count:4},"expected own atomic typed plan-clear receipt with two raw map normalizations");
            var changes=receipt!.Changes.ToDictionary(c=>c.Target);
            Need(Selected.All(id=>changes.TryGetValue(Target(id,"purchase_price"),out var plan)&&
                plan.Before.Equals(applied?before.Plans[id]:empty)&&plan.After.Equals(applied?empty:before.Plans[id])&&
                changes.TryGetValue(Target(id,"formulas"),out var map)&&map.Before.Equals(applied?originalMap:clearedMap)&&map.After.Equals(applied?clearedMap:originalMap)),
                "exact raw selected plan/NULL and empty-to-normalized map receipt differs");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt.Changes)&&!r.Read(),"durable own plan-clear receipt differs");
            Console.WriteLine($"FINAL_QA_MAT_PLAN_RECEIPT applied={applied} changed_plans=2 changed_maps=2 exact_native_null_to_positive={!applied} adapter={cmd.Adapter.GetType().Name}");
        }
        Receipt(History().Single(),true);NativeImage(true,1);
        Exception? displayError=null;try{Frame(true);}catch(Exception ex){displayError=ex;Console.WriteLine("FINAL_QA_MAT_PLAN_DISPLAY_DEFECT "+ex.Message);}
        CostTabToolbarChecks.Click((Button)page.FindName("UndoButton"));
        Wait("actual own plan-clear Undo",()=>Ready()&&History().Length==0&&History(false).Length==1);
        Receipt(History(false).Single(),false);NativeImage(false,2);Frame(false);
        if(displayError is not null)throw new InvalidOperationException("confirmed plan clear display differed; own native Undo restored",displayError);
        Need(own.Count==2,"expected exact two own durable plan clear operations");
        Console.WriteLine($"FINAL_QA_MATERIALS_PLAN_CLEAR_RESULT actual_menu=true real_cancel_confirm=true targets=2 a={A} b={B} proc_unchanged={before.ProcurementCount} graph_cells={graph.Cells.Count} other_positions_unchanged={Positions-2} receipts=2 exact_native_restore=true exact_paint=true pass=True");
        return 0;
    }
}

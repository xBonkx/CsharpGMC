using System.Data;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    internal const string Large27DerivedFlag="GMC_INPUT_LARGE27_DERIVED_IDLE";
    private const int Large27Document=27;
    private const string Large27DerivedDb="GmcSmetaPilot_TxMeasure_20261228Large27Derived5",Large27DerivedDeployment="001aec60654143b8b7b695bd55af2862";
    private static readonly Guid Large27DerivedGuid=Guid.Parse("32c2f775-579d-4eb9-adf0-6b1ec964b351"),Large27DerivedEpoch=Guid.Parse("b9890a83-512e-42c1-b033-0a2c310ca2dd");
    private sealed record LargeDerivedCase(string Tab,long Root,long System,long Catalog,double Qty,double Price,double Plan,long Procurement,int Children,string Field);
    private static readonly LargeDerivedCase[] LargeDerivedCases=[
        new("Materials",12664,1249,312,101.2d,410d,160.33d,1666,1,"price"),
        new("Materials",12955,1266,312,55.9d,410d,160.33d,1683,1,"purchase_price"),
        new("Summary",13775,1324,1027,21.316d,1500d,937d,1572,6,"price"),
        new("Summary",13797,1327,1543,0.3d,356d,215d,2215,1,"purchase_price")];
    private static void LargeDerivedNeed(bool condition,string cause)
    {if(!condition)throw new InvalidOperationException("LARGE27_DERIVED: "+cause);}
    internal static void ValidateLarge27DerivedSelector()
    {
        var flag=Environment.GetEnvironmentVariable(Large27DerivedFlag);if(flag is null)return;
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var cs=new SqlConnectionStringBuilder(Env("GMC_SMETA_SQL_CONNECTION"));
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){Large27DerivedFlag,"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED"};
        LargeDerivedNeed(flag=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&cs.InitialCatalog==Large27DerivedDb&&cs.DataSource=="localhost"&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==Large27DerivedGuid&&Env("GMC_COST_DOCUMENT")=="27"&&
            Env("GMC_COST_DEPLOYMENT")==Large27DerivedDeployment&&Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==Large27DerivedEpoch&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(key=>key.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(key)&&Env(key)!=""),
            "exact dedicated fresh Large27 isolated selector required");
    }
    private sealed record LargeDerivedNative(SqlSectionIdentity Owner,SqlLinkedFinancialGraph.Snapshot Graph,
        Dictionary<long,Dictionary<string,object?>> Rows,Dictionary<long,Dictionary<string,object?>> Procurement,
        ContractTotals Totals,long Journal,HashSet<Guid> Own);
    private static LargeDerivedNative ReadLargeDerived(string connection,string nonce,Guid session)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce,ct);
            using(var verify=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                  EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                  AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch)
                THEN 1 ELSE 0 END);
                """,conn,tx))
            {
                verify.Parameters.AddWithValue("@db",Large27DerivedDb);verify.Parameters.AddWithValue("@server",Environment.MachineName);
                verify.Parameters.AddWithValue("@guid",Large27DerivedGuid);verify.Parameters.AddWithValue("@deployment",Large27DerivedDeployment);
                verify.Parameters.AddWithValue("@epoch",Large27DerivedEpoch);
                LargeDerivedNeed(verify.ExecuteScalar() is true,"wrong native database/deployment");
            }
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
            var owner=SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,Large27Document,ct,renameAndOrder:true);
            var graph=SqlLinkedFinancialGraph.Read(conn,tx,Large27Document);
            LargeDerivedNeed(!cp.Cursor.IsPartial&&!cp.HistoryLost&&cp.Cursor.ProtocolEpoch==Large27DerivedEpoch&&
                owner is {ContractId:Large27Document,ObjectId:2,CompanyId:2,Kind:"kp",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,AnnexNumber:""}&&
                owner.ProtocolEpoch==Large27DerivedEpoch&&graph.HasCompleteNativeSnapshot&&!graph.HasOtherContract&&graph.OwnerId==Large27Document,
                "exact native owner/complete graph required");
            using var cmd=new SqlCommand("""
                SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT q.* FROM dbo.procurement q JOIN dbo.positions p ON p.id=q.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY q.id;
                SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.stage_src IN (12664,12955,13775,13797))
                  AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id IN (12664,12955,13775,13797))
                  AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id IN (12664,12955,13775,13797))
                  AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines s WHERE s.position_id IN (12664,12955,13775,13797))
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.stage_of=@doc OR c.base_contract_id=@doc) THEN 1 ELSE 0 END;
                SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
                SELECT operation_id FROM dbo.gmc_write_operations WHERE client_session_id=@session AND outcome=1;
                """,conn,tx);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=Large27Document;
            cmd.Parameters.Add("@session",SqlDbType.UniqueIdentifier).Value=session;
            using var reader=cmd.ExecuteReader();
            Dictionary<long,Dictionary<string,object?>> Rows()
            {
                var result=new Dictionary<long,Dictionary<string,object?>>();
                while(reader.Read())
                {
                    var row=new Dictionary<string,object?>(StringComparer.Ordinal);
                    for(int i=0;i<reader.FieldCount;i++)row.Add(reader.GetName(i),reader.IsDBNull(i)?null:reader.GetValue(i));
                    result.Add(Convert.ToInt64(row["id"],CultureInfo.InvariantCulture),row);
                }
                return result;
            }
            var positions=Rows();LargeDerivedNeed(reader.NextResult(),"pristine procurement image missing");var procurement=Rows();
            LargeDerivedNeed(reader.NextResult()&&reader.Read()&&reader.GetInt32(0)==1&&!reader.Read(),"reviewed root link or protected reference changed");
            LargeDerivedNeed(reader.NextResult()&&reader.Read(),"journal image missing");long journal=reader.GetInt64(0);
            LargeDerivedNeed(!reader.Read()&&reader.NextResult(),"own journal image missing");var own=new HashSet<Guid>();
            while(reader.Read())LargeDerivedNeed(own.Add(reader.GetGuid(0)),"duplicate journal operation");
            LargeDerivedNeed(!reader.NextResult()&&positions.Count==2323&&journal==own.Count,"exact physical roots and only confirmed own journal required");
            reader.Close();
            return new LargeDerivedNative(owner,graph,positions,procurement,Totals.ReadSelected(conn,[Large27Document],ct,tx,rehearsalSchema:32).Single(),journal,own);
        },default).GetAwaiter().GetResult();

    private static int RunLarge27DerivedIdle(EstimateView page,string connection,string nonce,int document,Func<string,object?> state,Func<bool> idle)
    {
        string phase="preflight";
        try
        {
            ValidateLarge27DerivedSelector();
            LargeDerivedNeed(document==Large27Document&&nonce==Large27DerivedDeployment&&state("_scopedSession") is Guid sessionValue&&sessionValue!=Guid.Empty&&
                state("_doc") is DocRow {Id:Large27Document,ObjectId:2,CompanyId:2,Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false}&&idle(),"exact mounted owner/session required");
            var session=(Guid)state("_scopedSession")!;
            bool Unsafe()=>state("_scopedUnresolved") is not null||state("_saveError") is not null||state("_serverConflict") is true||
                state("_scopedQueue") is ContractCellSaveQueue q&&(q.Blocked||q.FirstFailure is not null);
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack)=>
                state(stack) is IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> h?h.ToArray():[];
            void Settle(string title,Func<bool>? condition=null)
            {
                Program.PumpUntil(()=>Unsafe()||idle()&&(condition?.Invoke()??true),title);
                LargeDerivedNeed(!Unsafe()&&idle()&&(condition?.Invoke()??true),title+" unresolved; no replay");
            }
            LargeDerivedNative Read()=>ReadLargeDerived(connection,nonce,session);
            bool SameNative(LargeDerivedNative a,LargeDerivedNative b)=>a.Owner==b.Owner&&SqlLinkedFinancialGraph.Same(a.Graph,b.Graph)&&
                AreaRowsEqual(a.Rows,b.Rows)&&AreaRowsEqual(a.Procurement,b.Procurement)&&a.Totals==b.Totals;
            var baseline=Read();LargeDerivedNeed(baseline.Journal==0&&baseline.Own.Count==0&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&!Unsafe(),"fresh J0/local history required");
            foreach(var item in LargeDerivedCases)
            {
                var root=baseline.Rows[item.Root];var map=SqlWriteValue.From(root["formulas"]);
                LargeDerivedNeed(root["parent_id"] is null&&root["stage_src"] is null&&root["area_manual"] is null&&root["out_of_kp"] is false&&
                    Convert.ToInt64(root["system_id"])==item.System&&Convert.ToInt64(root["catalog_item_id"])==item.Catalog&&
                    AreaNativeEqual(root["qty"],item.Qty)&&AreaNativeEqual(root["price"],item.Price)&&AreaNativeEqual(root["purchase_price"],item.Plan)&&
                    root["unit"] is string unit&&unit=="\u043c2"&&Area.IsSummary(root["extra_json"] as string)&&map.Value is string {Length:0}&&
                    new[]{"qty","price","purchase_price"}.All(f=>SqlFormulaKeyEvidence.Read(map,f).Value is null)&&
                    baseline.Rows.Values.Count(r=>r["parent_id"] is {} parent&&Convert.ToInt64(parent)==item.Root)==item.Children&&
                    baseline.Procurement.Values.Where(r=>Convert.ToInt64(r["position_id"])==item.Root).ToArray() is [var proc]&&
                    Convert.ToInt64(proc["id"])==item.Procurement&&proc["cost_price"] is null,
                    $"exact reviewed derived root/retained operands {item.Root} required");
                if(item.Field=="purchase_price")
                {
                    var child=baseline.Rows.Values.Single(r=>r["parent_id"] is {} parent&&Convert.ToInt64(parent)==item.Root);
                    LargeDerivedNeed(child["purchase_price"] is null&&child["price"] is double&&child["stage_src"] is null&&
                        child["out_of_kp"] is false&&Convert.ToInt64(child["system_id"])==item.System&&
                        !baseline.Procurement.Values.Any(p=>Convert.ToInt64(p["position_id"])==Convert.ToInt64(child["id"]))&&
                        !baseline.Rows.Values.Any(r=>r["parent_id"] is {} parent&&Convert.ToInt64(parent)==Convert.ToInt64(child["id"])),
                        "exact single child without plan/procurement/stage/grandchildren required");
                }
            }
            ClaimChaos(document,Large27Document); // one consumed marker for this exact GUID/epoch
            var journal=new HashSet<Guid>();int admitted=0,refused=0,alternate=0,alternateRefused=0,hints=0;
            bool Attempt(LargeDerivedCase item,string tab,bool fallback)
            {
                phase=$"{tab}/{item.Root}/{item.Field}";
                bool derivedMaterialsPlan=!fallback&&tab=="Materials"&&item.Field=="purchase_price";
                var mode=tab.ToLowerInvariant();
                ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
                Settle("exact idle "+tab,()=>Equals(state("_visibleEstimateMode"),mode));
                var grid=tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):(DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
                if(tab=="Estimate"&&item.Field=="purchase_price")
                {
                    var toggle=(CheckBox)page.FindName("PurchaseToggle");LargeDerivedNeed(toggle.IsVisible&&toggle.IsEnabled,"real purchase toggle unavailable");toggle.IsChecked=true;
                }
                LargeDerivedNeed(tab=="Estimate"||Equals(state(tab=="Materials"?"_materialsMode":"_summaryMode"),"kp"),"exact ungrouped cost projection required");
                object Row()=>grid.Items.Cast<object>().Single(r=>r is EditableEstimateRow kp?kp.Id==item.Root&&kp.IsAreaSummary&&!kp.IsVirtual&&!kp.IsGroup&&!kp.IsSub&&!kp.OutOfKp:PhysicalId(r)==item.Root);
                var row=Row();var column=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&
                    (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)==item.Field||RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")==item.Field));
                var old=item.Field=="price"?item.Price:item.Plan;string input=(Convert.ToDecimal(old,CultureInfo.InvariantCulture)+1.25m).ToString("0.00",CultureInfo.InvariantCulture);
                var map=SqlWriteValue.From(baseline.Rows[item.Root]["formulas"]);
                // Actual idle full-graph CreateCells / CreateMaterialsPlannedPurchase both
                // use PrepareFinancialCellBatch without preserveLiteralFormulaMap.
                // Unlike the addressed leaf writer, a changed literal normalizes raw EMPTY to {}.
                var prepared=SqlServerDatabase.PrepareScopedPurchasePrice(SqlWriteValue.From(old),map,input,item.Field);
                var mapAfter=prepared.Formulas;
                LargeDerivedNeed(prepared.Price.Value is double&&map.Value is string {Length:0}&&mapAfter.Value is string json&&json=="{}"&&
                    new[]{"qty","price","purchase_price"}.All(f=>SqlFormulaKeyEvidence.Read(mapAfter,f).Value is null),"exact full-graph EMPTY to empty JSON normalization required");
                var desired=(double)prepared.Price.Value!;
                string Old()=>old.ToString("R",CultureInfo.InvariantCulture);
                string initialDisplay=Displayed(row,item.Field);
                bool initialStoredDisplay=MatchesText(item.Field,initialDisplay,Old());
                // A composed cost display can own a computed effective rate,
                // not its stored plan. Still observe its actual refusal; only
                // a confirmed exact root receipt can count as a direct edit.
                LargeDerivedNeed(tab!="Estimate"||initialStoredDisplay,"Estimate displayed root does not match stored price/plan before input");
                var before=Read();LargeDerivedNeed(SameNative(baseline,before)&&before.Own.SetEquals(journal)&&before.Journal==journal.Count&&History("_scopedUndo").Length==0,"prior inverse not exactly restored; no next input");
                var priorRedo=History("_scopedRedo");DataGridBeginningEditEventArgs? begun=null;
                void Beginning(object? _,DataGridBeginningEditEventArgs e){if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column))begun=e;}
                var sample=new Sample(new Slot(1,item.Field,item.Root,true)){Input=input};
                var status=Window.GetWindow(page)?.FindName("StatusText") as TextBlock;
                string priorStatus=status?.Text??"";
                grid.BeginningEdit+=Beginning;bool immediate;
                double editorReadyMs=double.NaN;long gestureStart=Stopwatch.GetTimestamp();
                try{immediate=Gesture(grid,row,column,sample,editorReady:()=>editorReadyMs=Stopwatch.GetElapsedTime(gestureStart).TotalMilliseconds,enterStarting:()=>{});}finally{grid.BeginningEdit-=Beginning;}
                Console.WriteLine(FormattableString.Invariant($"LARGE27_DERIVED_GESTURE tab={tab} root={item.Root} field={item.Field} ready={sample.Ready} editor_ready_with_scroll_click_ms={editorReadyMs:F2} scroll_ms={sample.ScrollMs:F2} enter_ms={sample.EnterMs:F2} trace={StartupTrace.Enabled} no_speed_credit=True"));
                var notice=page.FindName("EstimateOperationNotice") as TextBlock;
                var summaryPanel=tab=="Summary"?(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child:null;
                var summaryHint=summaryPanel?.FindName("SummaryQuantityRefusal") as TextBlock;
                var materialRefusal=state("_derivedCostRefusal");
                bool materialCurrent=materialRefusal is not null&&ReferenceEquals(Member(materialRefusal,"Grid"),grid)&&
                    ReferenceEquals(Member(materialRefusal,"Row"),row)&&ReferenceEquals(Member(materialRefusal,"Stamp"),notice?.Tag);
                bool summaryCurrent=summaryPanel is not null&&ReferenceEquals(Member(summaryPanel,"_quantityRefusalItem"),row)&&ReferenceEquals(Member(summaryPanel,"_quantityRefusalColumn"),column);
                string statusText=status?.Text??"";bool statusVisible=status?.IsVisible==true;
                bool exactCell=ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column);
                bool cellReadOnly=column.IsReadOnly||ScopedEnterHarness.VisibleCell(grid,row,column)?.IsReadOnly==true;
                bool materialShown=materialCurrent&&notice is {IsVisible:true}&&notice.Text.Length>0;
                bool summaryShown=summaryCurrent&&summaryHint is {IsVisible:true}&&summaryHint.Text.Length>0;
                bool shown=materialShown||summaryShown;
                string hint=summaryShown?summaryHint!.Text:materialShown?notice!.Text:"";
                Settle("actual derived numeric terminal");var after=Read();var history=History("_scopedUndo");
                if(!sample.Ready)
                {
                    bool canceled=begun is {Cancel:true}||cellReadOnly;
                    LargeDerivedNeed(exactCell&&canceled&&sample.CommitEvents==0&&history.Length==0&&History("_scopedRedo").SequenceEqual(priorRedo)&&
                        SameNative(before,after)&&after.Journal==before.Journal&&after.Own.SetEquals(before.Own),"refused actual editor, J unchanged and native unchanged not proved");
                    if(fallback)alternateRefused++;else refused++;
                    if(!fallback&&item.Field=="purchase_price"&&shown&&
                        hint=="Плановую цену закупки составной позиции м² меняйте в «Смете» после завершения сохранения."&&
                        (tab=="Summary"?summaryShown:materialShown))hints++;
                    Console.WriteLine($"LARGE27_DERIVED_REFUSAL tab={tab} root={item.Root} field={item.Field} fallback={fallback} native_begin_cancel={begun?.Cancel} cell_readonly={cellReadOnly} displayed_matches_stored={initialStoredDisplay} native_unchanged=True journal_delta=0 hint_visible={shown} hint={System.Text.Json.JsonSerializer.Serialize(hint)} status_visible={statusVisible} status_changed={statusText!=priorStatus} status={System.Text.Json.JsonSerializer.Serialize(statusText)}");
                    if(derivedMaterialsPlan)
                    {
                        var mat=(EstimateView.MaterialsRow)row;var source=mat.Source;
                        var markup=state("_scopedMaterialsMarkup");var financial=state("_scopedMaterialsFinancial");
                        var matCursor=state("_scopedMaterialsCursor") as SqlWriteFeedCursor;var owner=state("_scopedCursor") as SqlWriteFeedCursor;
                        var observed=state("_materialsFeedObserved") as SqlWriteFeedCursor;
                        bool hasMarkup=markup is not null&&Member(markup,"Originals") is IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> originals&&originals.ContainsKey(item.Root);
                        Console.WriteLine($"LARGE27_MATERIALS_PLAN_REFUSAL_DIAGNOSTIC root={item.Root} row_children={mat.HasChildren} row_fact={mat.HasFact} source_area={source?.IsAreaSummary} source_plan_present={source?.Plan is not null} source_raw_cost={source?.NativeCostValues is not null} markup_present={markup is not null} markup_root={hasMarkup} financial_present={financial is not null} owner_checkpoint={matCursor?.IsSameCompletedCheckpoint(owner)} observed_checkpoint={observed?.IsSameCompletedCheckpoint(matCursor)} identity_owner={ReferenceEquals(state("_scopedIdentityCursor"),owner)} material_basis={ReferenceEquals(state("_materialsFeedBasis"),matCursor)} data_published={ReferenceEquals(state("_materialsData"),state("_materialsKpPublished"))} ordinary_owner={Member(page,"OrdinaryEstimateMoneyOwner")} pending={state("_scopedWritePending")} burst={state("_scopedCellBurst") is not null} input_readback={state("_inputReadback") is not null} confirmed_readback={state("_scopedConfirmedReadback") is not null} journal_unchanged=True");
                        var witness=financial is null?null:Member(financial,"DerivedMaterialsGraph");
                        var parent=state("_scopedEstimateFinancial");var witnessedParent=witness is null?null:Member(witness,"Parent");
                        bool ParentRef(string name)=>witnessedParent is not null&&parent is not null&&ReferenceEquals(Member(witnessedParent,name),Member(parent,name));
                        bool TabRef(string name,string tabName)=>witness is not null&&financial is not null&&ReferenceEquals(Member(witness,name),Member(financial,tabName));
                        bool parentOwner=witnessedParent is not null&&ReferenceEquals(Member(witnessedParent,"Cursor"),owner);
                        bool tabMounted=witness is not null&&ReferenceEquals(Member(witness,"TabCursor"),matCursor);
                        Console.WriteLine($"LARGE27_MATERIALS_PLAN_WITNESS root={item.Root} witness_present={witness is not null} parent_basis={parent is not null} parent_snapshot_complete={parent is not null&&Member(parent,"Original") is SqlFinancialGraphOriginal p&&p.Graph.HasCompleteNativeSnapshot} parent_original_ref={ParentRef("Original")} parent_cursor_ref={ParentRef("Cursor")} parent_owner_ref={parentOwner} tab_original_ref={TabRef("Tab","Original")} tab_cursor_ref={TabRef("TabCursor","Cursor")} tab_mounted_cursor_ref={tabMounted}");
                        // Read only this process's existing fixed-name trace after its
                        // actual refusal/native J proof; never write or enable a trace here.
                        var names=new[]{"materials_derived_plan_parent_graph_proved","materials_derived_plan_parent_unavailable","materials_derived_plan_parent_graph_mismatch"};
                        var marks=names.ToDictionary(n=>n,_=>0);bool traceRead=false;
                        try
                        {
                            var trace=Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR");
                            if(StartupTrace.Enabled&&trace is not null)
                            {
                                foreach(var file in Directory.EnumerateFiles(trace,$"startup-{Environment.ProcessId}-*.csv"))
                                foreach(var line in File.ReadLines(file))
                                {
                                    var fields=line.Split(',');if(fields.Length>2&&marks.TryGetValue(fields[2],out int count))marks[fields[2]]=count+1;
                                }
                                traceRead=true;
                            }
                        }
                        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
                        Console.WriteLine($"LARGE27_MATERIALS_PLAN_GRAPH_TRACE observed={traceRead} "+string.Join(" ",marks.Select(m=>$"{m.Key}={m.Value}")));
                        LargeDerivedNeed(false,"expected Materials composed plan editor refused; no alternate or retry");
                    }
                    return false;
                }
                LargeDerivedNeed(sample.CommitEvents==1&&history is [var step]&&step.Command.Adapter is SqlFinancialGraphCommand&&History("_scopedRedo").Length==0,
                    "actual admitted financial command/own step missing; no retry or alternate to avoid replay");
                var amount=new SqlWriteTarget(SqlWriteEntity.Position,item.Root,item.Field);
                var formulas=new SqlWriteTarget(SqlWriteEntity.Position,item.Root,"formulas");
                void Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) entry,bool inverse)
                {
                    var receipt=SqlWriteReceipt.RequireConfirmed(session,entry.Command.Intent,entry.Result);
                    LargeDerivedNeed(receipt.GeneratedIdentity is null&&receipt.Changes.Count==2&&receipt.Changes.All(c=>c.Target==amount?
                        c.Before.MatchesNative(inverse?desired:old)&&c.After.MatchesNative(inverse?old:desired):c.Target==formulas&&c.Before.Equals(inverse?mapAfter:map)&&c.After.Equals(inverse?map:mapAfter)),"own exact number/raw-map receipt required");
                    using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
                    RuntimeInlineGroupedStageChecks.VerifyJournal(conn,null,session,entry.Command.Intent,entry.Result);
                    LargeDerivedNeed(journal.Add(entry.Command.Intent.OperationId),"duplicate own operation");
                }
                var ownStep=history[0];Receipt(ownStep,false);
                LargeDerivedNeed(((SqlFinancialGraphCommand)ownStep.Command.Adapter).IsDerivedMaterialsPlan==derivedMaterialsPlan,"exact typed Materials full-graph plan route required");
                var expectedRows=before.Rows.ToDictionary(p=>p.Key,p=>new Dictionary<string,object?>(p.Value,StringComparer.Ordinal));expectedRows[item.Root][item.Field]=desired;expectedRows[item.Root]["formulas"]=mapAfter.Value;
                var expectedGraph=before.Graph.ProjectCells([new(amount,SqlWriteValue.From(old),SqlWriteValue.From(desired)),new(formulas,map,mapAfter)]);
                LargeDerivedNeed(after.Owner==before.Owner&&SqlLinkedFinancialGraph.Same(expectedGraph,after.Graph)&&AreaRowsEqual(expectedRows,after.Rows)&&
                    AreaRowsEqual(before.Procurement,after.Procurement)&&after.Own.SetEquals(journal)&&after.Journal==journal.Count&&
                    state("_estimate") is EstimateDocument exactDoc&&exactDoc.Totals==after.Totals&&MatchesText(item.Field,Displayed(Row(),item.Field),input),
                    "exact full native graph/root-only postimage, own journal and displayed result required before Undo");
                admitted++;if(fallback)alternate++;
                Console.WriteLine($"LARGE27_DERIVED_FORWARD tab={tab} root={item.Root} field={item.Field} fallback={fallback} displayed_matches_stored={initialStoredDisplay} immediate={immediate} native_exact=True map_before=EMPTY map_after=EMPTY_OBJECT journal={after.Journal}");
                phase+="/undo";var undo=(Button)page.FindName("UndoButton");
                Settle("actual own toolbar ready",()=>undo.IsVisible&&undo.IsEnabled&&History("_scopedUndo").Length==1&&ReferenceEquals(History("_scopedUndo")[0].Command,ownStep.Command));
                CostTabToolbarChecks.Click(undo);
                Settle("actual derived own Undo",()=>History("_scopedUndo").Length==0&&History("_scopedRedo").Length==1);
                var inverse=History("_scopedRedo")[0];LargeDerivedNeed(inverse.Command.Adapter is SqlFinancialGraphCommand inverseGraph&&inverseGraph.IsDerivedMaterialsPlan==derivedMaterialsPlan,"exact own financial inverse/derived role required");Receipt(inverse,true);
                var restored=Read();LargeDerivedNeed(SameNative(baseline,restored)&&restored.Own.SetEquals(journal)&&restored.Journal==journal.Count&&
                    state("_estimate") is EstimateDocument restoredDoc&&restoredDoc.Totals==restored.Totals&&Displayed(Row(),item.Field)==initialDisplay,
                    "own inverse must restore every raw native position/procurement/graph and visible value");
                Console.WriteLine($"LARGE27_DERIVED_UNDO tab={tab} root={item.Root} field={item.Field} fallback={fallback} native_restored=True map_before=EMPTY_OBJECT map_after=EMPTY journal={restored.Journal}");
                LargeDerivedNeed(!derivedMaterialsPlan||immediate,"actual composed Materials plan did not paint immediately; exact own Undo already restored");
                return true;
            }
            foreach(var item in LargeDerivedCases)
                if(!Attempt(item,item.Tab,false))
                {
                    LargeDerivedNeed(item.Tab=="Summary"&&item.Field=="purchase_price","unexpected primary refusal; no alternate or retry");
                    _=Attempt(item,"Estimate",true);
                }
            var final=Read();LargeDerivedNeed(SameNative(baseline,final)&&final.Journal==2*admitted&&final.Own.SetEquals(journal)&&admitted==4-refused+alternate,
                "exact final classification/restore with no extra operations");
            LargeDerivedNeed(refused==1&&alternate==1&&alternateRefused==0&&admitted==4&&final.Journal==8&&hints==1,
                $"expected three direct cost-tab inputs, one Summary plan refusal with visible guidance and one Estimate alternate; refused={refused} alternate={alternate} alternate_refused={alternateRefused} hints={hints} journal={final.Journal}");
            Console.WriteLine($"PASS LARGE27_DERIVED_CLASSIFICATION primary=4 admitted={4-refused} refused={refused} alternate_estimate_admitted={alternate} alternate_refused={alternateRefused} visible_hints={hints} own_forward_inverse={journal.Count} native_restored=True no_replay=True");
            return 0;
        }
        catch(Exception ex){Console.WriteLine($"FAIL LARGE27_DERIVED phase={phase} error={ex.GetType().Name} reason={(ex is InvalidOperationException&&ex.Message.StartsWith("LARGE27_DERIVED:",StringComparison.Ordinal)?ex.Message:"bounded failure")} no_replay=True");return 1;}
    }
}

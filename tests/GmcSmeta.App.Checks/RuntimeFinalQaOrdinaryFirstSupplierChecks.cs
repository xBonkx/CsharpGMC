using System.Data;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Bounded R25.21 / 563 native full-server acceptance; no fake mixed, limit,
// peer-conflict or lost ACK claim. Only two independently selected unassigned
// roots in the reviewed disposable restored ordinary KP may create procurement.
internal static class RuntimeFinalQaOrdinaryFirstSupplierChecks
{
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\ordinary-first-supplier-fixture-3012a",Database="GmcSmetaPilot_Test_Dot_OrdinaryFirstSupplier_20261230A",Server="WIN-03810OJ4GLM";
    private static readonly Guid DatabaseGuid=Guid.Parse("90D2889C-EFAE-47F8-865F-7BA54EF07CD5");
    private const int Document=30072,Owner=1,Positions=47,Section=42953;
    private const long A=71138,B=71139,C=71140,Desired=30,OriginalProcurementMax=4660,OriginalAuditMax=117193;
    private static readonly long[] Targets=[A,B],Controls=[A,B,C];
    private const string Assign="\u041d\u0430\u0437\u043d\u0430\u0447\u0438\u0442\u044c \u043f\u043e\u0441\u0442\u0430\u0432\u0449\u0438\u043a\u0430",NameColumn="\u041d\u0430\u0438\u043c\u0435\u043d\u043e\u0432\u0430\u043d\u0438\u0435",Save="\u0421\u043e\u0445\u0440\u0430\u043d\u0438\u0442\u044c";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("ORDINARY_FIRST_SUPPLIER: "+why);}
    private static string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private static void Invoke(Button button){Need(button.IsEnabled&&button.IsVisible,"actual button unavailable");((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();}
    private sealed record Procurement(long Id,long Supplier,DateTime UpdatedAt,string UpdatedBy);
    private sealed record Frame(SqlWriteFeedCursor Cursor,Dictionary<string,(long Count,string Digest)> Native,
        Dictionary<long,Procurement?> Selected,IReadOnlyList<SqlSupplierChoice> Directory,long Journal,long Audit,long AuditTail,long DocProcurements);

    // Exact fixture roster, not executable SQL from database metadata. Use
    // the same native JSON/hash proof as independent postflight; supply each
    // fully visible SELECT to the existing strict guard (no server-side EXEC).
    private static readonly string[] NativeTables=[
        "access_lists","act_lines","acts","agreement_files","agreement_migration_links","agreements","attachments","cars",
        "catalog_items","change_log","companies","contracts","gmc_letter_files","gmc_letter_history","gmc_letter_releases",
        "gmc_letter_sending","gmc_letters","gmc_metal_lots","gmc_metal_materials","gmc_metal_movements","gmc_metal_opening",
        "gmc_metal_register","gmc_metal_register_history","metal_entries","movements","objects","people","positions","presence",
        "price_history","procurement","shipment_lines","shipments","smr_costs","spec_revisions","suppliers","systems","tags","trash"];
    private static string NativeKey(string table)=>table switch
    {
        "agreement_migration_links"=>"[document_id]",
        "gmc_letter_sending"=>"[letter_id]",
        _=>"[id]"
    };
    private static string NativeTableRead(string table)
    {
        Need(NativeTables.Contains(table,StringComparer.Ordinal),"unexpected fixture image table");
        string where=table switch
        {
            "procurement"=>" WHERE position_id NOT IN(71138,71139)",
            "change_log"=>" WHERE id<=117193",
            _=>""
        };
        string from=" FROM dbo.["+table+"]"+where;
        return $"SELECT N'{table}',(SELECT COUNT_BIG(*){from}),CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT *{from} ORDER BY {NativeKey(table)} FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2);";
    }

    // All 39 images, exact owner/roots/directory and journal remain under
    // one owned Snapshot, every stage. Only selected procurement and the
    // positively append-only audit tail are separately checked below.
    private static Frame Native(string cs,string nonce,Guid epoch)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial,"native checkpoint incomplete");
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(kinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind)&&SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default),"exact first supplier adapter or receipt slot absent");
        using var cmd=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
              AND EXISTS(SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=30072 AND c.object_id=1 AND c.company_id IS NULL AND c.form=N'' AND c.kind=N'kp' AND c.locked=0 AND c.stage_of IS NULL AND c.base_contract_id IS NULL AND c.agreement_id IS NULL AND c.stage_rest=0 AND c.m2_mode=N'' AND o.archived=0)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.stage_of=30072 OR c.base_contract_id=30072)
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links WHERE document_id=30072)
              AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=30072)
              AND (SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=30072)=47
              AND (SELECT COUNT(*) FROM dbo.positions p WHERE id IN(71138,71139,71140) AND system_id=42953 AND parent_id IS NULL AND stage_src IS NULL AND out_of_kp=0 AND area_manual IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id))=3 THEN 1 ELSE 0 END);
            SELECT t.name,STRING_AGG(CONVERT(nvarchar(max),QUOTENAME(c.name)),N',') WITHIN GROUP (ORDER BY k.key_ordinal)
            FROM sys.tables t LEFT JOIN sys.indexes i ON i.object_id=t.object_id AND i.is_primary_key=1 LEFT JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0 LEFT JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE t.is_ms_shipped=0 AND SCHEMA_NAME(t.schema_id)=N'dbo' AND t.name NOT IN(N'meta',N'gmc_write_protocol',N'gmc_write_guard_manifest',N'gmc_write_adapters',N'gmc_write_operations',N'gmc_write_runtime') GROUP BY t.name ORDER BY t.name;
            """+string.Join("\n",NativeTables.Select(NativeTableRead))+"""
            SELECT p.id,p.name,p.unit,p.qty,p.price,p.purchase_price,pr.id,pr.supplier_id,pr.source,pr.stage,pr.cost_price,pr.order_ref,pr.invoice_ref,pr.paid_date,pr.due_date,pr.responsible,pr.replacement,pr.direct_to_site,pr.note,pr.buy_name,pr.updated_at,pr.updated_by
            FROM dbo.positions p LEFT JOIN dbo.procurement pr ON pr.position_id=p.id WHERE p.id IN(71138,71139,71140) ORDER BY p.id;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),(SELECT COUNT_BIG(*) FROM dbo.change_log),
              (SELECT COUNT_BIG(*) FROM dbo.change_log WHERE id>117193 AND entity=N'contract' AND entity_id=30072 AND action=N'update' AND contract_id=30072 AND object_id=1),
              (SELECT COUNT_BIG(*) FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=30072);
            """,conn,tx){CommandTimeout=90};
        cmd.Parameters.AddWithValue("@db",Database);cmd.Parameters.AddWithValue("@guid",DatabaseGuid);
        Dictionary<string,(long Count,string Digest)> images=new(StringComparer.Ordinal);var selected=new Dictionary<long,Procurement?>();long journal,audit,tail,docProc;
        using(var rd=cmd.ExecuteReader())
        {
            Need(rd.Read()&&rd.GetBoolean(0)&&!rd.Read()&&rd.NextResult(),"exact natural document/physical roots unavailable");
            var keys=new Dictionary<string,string>(StringComparer.Ordinal);
            while(rd.Read()){Need(!rd.IsDBNull(1),"original native table has no PK");keys.Add(rd.GetString(0),rd.GetString(1));}
            Need(keys.Count==39&&NativeTables.Length==39&&NativeTables.All(t=>keys.TryGetValue(t,out var key)&&key==NativeKey(t))&&rd.NextResult(),"exact original native table/PK roster differs");
            foreach(string table in NativeTables)
            {
                Need(rd.Read()&&rd.GetString(0)==table,"missing original native image");
                images.Add(table,(rd.GetInt64(1),rd.GetString(2)));
                Need(!rd.Read()&&rd.NextResult(),"extra original native image or missing result");
            }
            Need(images.Count==39&&images["positions"].Count==20983&&images["procurement"].Count==3665&&images["suppliers"].Count==58&&images["change_log"].Count==27657,"original table image set/count differs");
            string[] nameHashes=["49E1F76CB467965D67CD4B33C3B72B6B1DDD68E5C9E8569E01449BFEA2D02B01","6D4BDB2404E4964F2AF0DDDDD75ACE66FBF8E408207ACC6883A2B58B8408CE94","F4346171DE58930D83EF8E2BB2CCED9D826EA52E396848EB92F0C04CB23D8815"];
            double[] prices=[1d,1d,326d],plans=[1d,116688d,125d];
            for(int i=0;i<Controls.Length;i++)
            {
                Need(rd.Read()&&SqlInteger.ReadInt64(rd,0)==Controls[i]&&Hash(rd.GetString(1))==nameHashes[i]&&!EstimateStatistics.IsWorkName(rd.GetString(1))&&Hash(rd.GetString(2))=="16AC2A6104B1D574AE708935212F4B7CB58B94E35343D0D321EA0C9CBFAD59A6"&&rd.GetDouble(3)==1d&&rd.GetDouble(4)==prices[i]&&rd.GetDouble(5)==plans[i],"exact root source differs");
                if(rd.IsDBNull(6)){selected.Add(Controls[i],null);continue;}
                Need(i<2&&SqlInteger.ReadInt64(rd,6)>OriginalProcurementMax&&SqlInteger.ReadInt64(rd,7)==Desired&&rd.GetString(8)=="buy"&&rd.GetString(9)=="plan"&&rd.IsDBNull(10)&&rd.GetString(11)==""&&rd.GetString(12)==""&&rd.IsDBNull(13)&&rd.IsDBNull(14)&&rd.GetString(15)==""&&rd.GetString(16)==""&&!SqlFlag.Read(rd,17)&&rd.GetString(18)==""&&rd.GetString(19)==rd.GetString(1)&&!rd.IsDBNull(20)&&rd.GetString(21).Length>0,"created procurement does not have exact native defaults");
                selected.Add(Controls[i],new(SqlInteger.ReadInt64(rd,6),SqlInteger.ReadInt64(rd,7),rd.GetDateTime(20),rd.GetString(21)));
            }
            Need(!rd.Read()&&rd.NextResult()&&rd.Read(),"unexpected selected native rows/journal");journal=rd.GetInt64(0);audit=rd.GetInt64(1);tail=rd.GetInt64(2);docProc=rd.GetInt64(3);Need(!rd.Read()&&!rd.NextResult(),"extra native results");
        }
        var directory=SqlSupplierChoice.ReadDirectory(conn,tx,epoch,default)??throw new InvalidOperationException("actual native supplier directory unavailable");
        var choice=directory.Single(c=>c.Id==Desired);Need(directory.Count==58&&Hash(choice.Name)=="46E1A3BF641898749BC562BD60F24C91316E49913970E05AD3833D666EBE0A48"&&SqlSupplierChoice.TryResolveDirectoryName(directory,choice.Name,out var resolved)&&resolved?.Id==Desired,"known existing supplier is not unique exact ID");
        tx.Commit();return new(cursor,images,selected,directory,journal,audit,tail,docProc);
    }

    internal static int Run(string manifestPath)
    {
        Application? app=null;MainWindow? shell=null;string phase="preflight";var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        using var watch=new System.Threading.Timer(_=>{Console.Error.WriteLine("R25.21 TIMEOUT phase="+phase+"; inspect exact native journal; never replay");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(300),Timeout.InfiniteTimeSpan);
        try
        {
            var marker=Path.Combine(Root,"ordinary-first-supplier-wpf-attempt.json");var dep=Env("GMC_FINALQA_ORDINARY_FIRST_SUPPLIER_DEPLOYMENT");var epochText=Env("GMC_FINALQA_ORDINARY_FIRST_SUPPLIER_EPOCH");
            Need(Env("GMC_INPUT_FINAL_QA_ORDINARY_FIRST_SUPPLIER")=="1"&&Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.MachineName==Server&&Path.GetFullPath(manifestPath)==Path.Combine(Root,"approved-target.json")&&Guid.ParseExact(Env("GMC_FINALQA_ORDINARY_FIRST_SUPPLIER_GUID"),"N")==DatabaseGuid&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(dep)&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(epochText)&&!File.Exists(marker),"exact fresh isolated supplier fixture required");
            var epoch=Guid.ParseExact(epochText,"N");string T(JsonElement e,string k)=>e.GetProperty(k).GetString()??"";
            using var approval=JsonDocument.Parse(File.ReadAllText(manifestPath));var m=approval.RootElement;var cs=T(m,"ConnectionString");string evidence=Path.Combine(Root,"runtime-evidence");
            Need(T(m,"Server")==Server&&T(m,"Database")==Database&&Guid.Parse(T(m,"DatabaseGuid"))==DatabaseGuid&&T(m,"EvidenceDirectory")==evidence,"wrong approved exact target");
            using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence,"installation-status.json")));var st=install.RootElement;
            Need(T(st,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&T(st,"Server")==Server&&T(st,"Database")==Database&&Guid.Parse(T(st,"DatabaseGuid"))==DatabaseGuid&&T(st,"Deployment")==dep&&Guid.Parse(T(st,"Epoch"))==epoch&&st.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong installation evidence");
            var target=new SqlRuntimeInstallTarget(cs,Server,Database,DatabaseGuid);using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,dep,epoch,default).GetAwaiter().GetResult();var nonce=lease.Nonce;using var strict=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            Need(nonce==dep&&lease.Cursor.ProtocolEpoch==epoch&&!lease.Cursor.IsPartial&&lease.Documents.Any(d=>d.Id==Document&&d.ObjectId==Owner&&d.Kind=="kp"&&d.CompanyId is null&&!d.Locked&&!d.IsStage&&!d.StageRest&&d.BaseContractId is null),"ordinary unlocked native workspace required");
            var original=Native(cs,nonce,epoch);Need(original.Cursor.IsSameCompletedCheckpoint(lease.Cursor)&&original.Journal==0&&original.Audit==27657&&original.AuditTail==0&&original.DocProcurements==0&&original.Selected.Values.All(p=>p is null),"pristine native J0 required");
            var known=original.Directory.Single(c=>c.Id==Desired);long[] retired=[];var operations=new HashSet<Guid>();
            using(var mark=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))JsonSerializer.Serialize(mark,new{DatabaseGuid,dep,epoch,Document,Targets,Desired,started=DateTime.UtcNow});
            var profile=Path.Combine(Root,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");app=Program.CreateApplication();GridEditInteraction.Install();shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1440,Height=900};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));shell.InitializeWorkspaceNavigation();shell.Show();var init=shell.InitializeWorkspaceAsync(offerRetry:false);Program.PumpUntil(()=>init.IsCompleted,"actual ordinary supplier workspace");Need(init.GetAwaiter().GetResult(),"workspace initialization failed");shell.Activate();
            var host=(ContentControl)shell.FindName("PageHost");shell.RetentionOpen(Document);Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&!p.CacheReadOrWriteInProgress&&p.CacheRowWeight>0&&Equals(M(p,"_contractId"),Document),"actual ordinary KP");
            var page=(EstimateView)host.Content;object? S(string name)=>M(page,name);
            bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
            bool Ready()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&S("_materialsBusy") is false&&Equals(S("_visibleEstimateMode"),"materials")&&S("ScopedMaterialsRequestReady") is true&&S("_scopedCursor") is SqlWriteFeedCursor floor&&S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&material.IsCompletedContinuationOf(floor);
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
            void Wait(string label,Func<bool> condition){phase=label;Program.PumpUntil(()=>Failed()||condition(),label);Need(!Failed()&&condition(),label+" unavailable/recovery; no replay");}
            var session=(Guid)S("_scopedSession")!;Need(session!=Guid.Empty&&!Failed()&&History().Length==0&&History(false).Length==0,"fresh own history required");
            ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;Wait("actual ordinary Materials",Ready);
            var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;var grid=(DataGrid)panel.FindName("MaterialsGrid");var filter=(ComboBox)panel.FindName("MaterialsSystemFilter");
            Need(Equals(S("_materialsMode"),"kp")&&Equals(S("_materialsSort"),"kp"),"ungrouped Materials required");
            filter.SelectedItem=filter.Items.Cast<object>().Single(o=>Equals(M(o,"Id"),(long)Section));Wait("actual section filter",Ready);
            var col=grid.Columns.Single(c=>Equals(c.Header,NameColumn));var before=(CostMaterialsData)S("_materialsData")!;
            Need(Controls.All(id=>before.Positions.Single(p=>p.Id==id) is {ParentId:null,Work:false,IsAreaSummary:false,NativeProcurementId:null,Fact:null,Supplier.Length:0}),"actual three vacant physical material roots required");
            EstimateView.MaterialsRow Row(long id)=>grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>r.PositionId==id&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsSub&&r.Source?.ParentId is null);
            string?[] Tiles()=>new[]{"MatTileRevValue","MatTileCostValue","MatTileMarginValue"}.Select(k=>((TextBlock)panel.FindName(k)).Text).ToArray();var tiles=Tiles();
            void FrameCheck(Frame now,long journal,long[] created)
            {
                bool applied=created.Length>0;Need(now.Journal==journal&&now.Audit==27657+journal&&now.AuditTail==journal&&now.DocProcurements==created.Length&&now.Native.Count==original.Native.Count&&original.Native.All(p=>now.Native.TryGetValue(p.Key,out var value)&&value==p.Value)&&now.Selected[C] is null&&now.Directory.Count==original.Directory.Count&&now.Directory.Zip(original.Directory).All(p=>p.First.Id==p.Second.Id&&p.First.Name==p.Second.Name),"original 39 table images/audit/directory/untouched root differ");
                Need(!applied?Targets.All(id=>now.Selected[id] is null):Targets.Select(id=>now.Selected[id]?.Id??0).SequenceEqual(created),"exact generated procurement rows differ");
                var current=(CostMaterialsData)S("_materialsData")!;Need(current.Positions.Count==before.Positions.Count&&current.Positions.Zip(before.Positions).All(pair=>pair.First.Id==pair.Second.Id&&pair.First.Qty==pair.Second.Qty&&pair.First.Price==pair.Second.Price&&pair.First.Plan==pair.Second.Plan&&pair.First.Fact==pair.Second.Fact&&pair.First.Name==pair.Second.Name&&pair.First.Unit==pair.Second.Unit&&(!Targets.Contains(pair.First.Id)?pair.First.Supplier==pair.Second.Supplier&&pair.First.NativeProcurementId==pair.Second.NativeProcurementId:pair.First.Supplier==(applied?known.Name:"")&&pair.First.NativeProcurementId==now.Selected[pair.First.Id]?.Id)),"actual authoritative Materials values differ");
                Need(Controls.All(id=>Row(id).Supplier==(applied&&Targets.Contains(id)?known.Name:"")&&Row(id).PendingSupplier==Row(id).Supplier)&&Tiles().SequenceEqual(tiles)&&Equals(M(filter.SelectedItem,"Id"),(long)Section)&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(now.Cursor),"actual retained visible frame/tiles/filter or exact checkpoint differs");
                Console.WriteLine($"R25.21 FRAME J{journal} selected_procurement={string.Join(',',created)} untouched={C} original_tables=39 exact=true");
            }
            ContextMenu? opened=null;bool watching=false;EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>{if(watching&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,grid))opened=menu;}));
            void Choose(bool apply)
            {
                phase=apply?"actual two-root supplier Save":"actual two-root supplier Cancel";opened=null;watching=true;Exception? dialogError=null;
                try
                {
                    var first=Row(A);grid.UnselectAllCells();grid.ScrollIntoView(first,col);grid.UpdateLayout();var cell=ScopedEnterHarness.VisibleCell(grid,first,col)??throw new InvalidOperationException("physical first row not realized");GridEditingChecks.Click(cell,1);
                    var second=new DataGridCellInfo(Row(B),col);if(!grid.SelectedCells.Contains(second))grid.SelectedCells.Add(second);
                    var selection=GridSelectionScope.Rows(grid);Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,first)&&selection.Length==2&&Targets.All(id=>selection.Any(r=>ReferenceEquals(r,Row(id))))&&ContextMenuTarget.KeyboardCell(grid).IsValid,"exact actual two-root selection unavailable");
                    var basis=S("_scopedMaterialsSupplier");var directory=(IReadOnlyList<SqlSupplierChoice>?)M(basis,"Directory");Need(directory is not null&&SqlSupplierChoice.TryResolveDirectoryName(directory,known.Name,out var actual)&&actual?.Id==Desired,"mounted directory exact known choice unavailable");
                    var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;cell.RaiseEvent(args);Need(args.Handled,"actual keyboard context route not handled");Program.PumpUntil(()=>opened is {IsOpen:true},"actual material context menu");
                    var action=opened!.Items.OfType<MenuItem>().SingleOrDefault(i=>i.Header?.ToString()?.StartsWith(Assign,StringComparison.Ordinal)==true);Need(action is {IsEnabled:true}&&action.Header?.ToString()?.Contains("(2)",StringComparison.Ordinal)==true&&GridSelectionScope.Rows(grid).Length==2,"actual two-root supplier assignment menu missing");
                    CostTabToolbarChecks.OpenModal<PromptDialog>(()=>((IInvokeProvider)new MenuItemAutomationPeer(action!).GetPattern(PatternInterface.Invoke)!).Invoke(),dialog=>
                    {
                        var cancel=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel);
                        try{Need(ReferenceEquals(dialog.Owner,shell)&&dialog.Value=="","exact supplier prompt owner/current value differs");if(!apply){Invoke(cancel);return;}var box=(TextBox)M(dialog,"Box")!;((IValueProvider)new TextBoxAutomationPeer(box).GetPattern(PatternInterface.Value)!).SetValue(known.Name);Need(dialog.Value==known.Name,"exact known directory choice missing");var save=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,Save));Need(!save.IsDefault&&!save.IsCancel,"bulk supplier Save must be explicit");Invoke(save);}
                        catch(Exception ex){dialogError=ex;if(dialog.IsVisible)Invoke(cancel);}
                    });if(dialogError is not null)throw new InvalidOperationException("actual supplier prompt failed; no replay",dialogError);
                }
                finally{watching=false;if(opened is {IsOpen:true})opened.IsOpen=false;}
            }
            long[] Receipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool delete,Frame now)
            {
                var receipt=step.Result.Receipt;var cmd=step.Command;Need(cmd.Adapter is SqlMaterialSupplierCreateCommand {IsOwnedMaterialCreation:true}&&receipt is not null&&receipt.GeneratedIdentity is not null&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,step.Result)&&!step.Result.AlreadyRecorded&&operations.Add(cmd.Intent.OperationId)&&cmd.Intent.Changes.Count==2,"exact own typed batch receipt unavailable");
                var writer=(SqlMaterialSupplierCreateCommand)cmd.Adapter;var creation=writer.ConfirmedCreation(receipt!,receipt!.GeneratedIdentity!);
                Need(creation is not null&&creation.Delete==delete&&creation.Existing.Count==0&&creation.Created.Select(p=>p.Absence.PositionId).SequenceEqual(Targets)&&creation.Created.All(p=>p.Absence.ContractId==Document&&p.Absence.ObjectId==Owner&&p.Absence.SystemId==Section&&p.Absence.MaterialCompanyId is null&&p.Absence.ParentId is null&&p.Proof.Supplier.Id==Desired&&p.Proof.Supplier.Name==known.Name),"receipt typed ordinal/identity or owner differs");
                var ids=creation!.Created.Select(p=>p.Proof.Id).ToArray();Need(ids.Distinct().Count()==2&&ids.All(id=>id>OriginalProcurementMax),"exact new physical procurement identity absent");
                if(!delete)Need(creation.Created.All(p=>now.Selected[p.Absence.PositionId]==new Procurement(p.Proof.Id,p.Proof.Supplier.Id,p.Proof.UpdatedAt,p.Proof.UpdatedBy)),"generated ID/touch proof differs from independent native row");
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var q=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt,notification,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);q.Parameters.AddWithValue("@op",cmd.Intent.OperationId);q.Parameters.AddWithValue("@session",session);using var rd=q.ExecuteReader();
                Need(rd.Read()&&((byte[])rd[0]).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&rd.GetInt32(1)==SqlWriteReceiptCodec.Version&&rd.GetByte(2)==1&&SqlWriteReceiptCodec.Decode((byte[])rd[3],cmd.Intent).Changes.SequenceEqual(receipt.Changes)&&((byte[])rd[4]).SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,epoch))&&((byte[])rd[5]).SequenceEqual(receipt.GeneratedIdentity!)&&!rd.Read()&&!rd.NextResult(),"durable own generated receipt differs");
                return ids;
            }
            FrameCheck(original,0,[]);Choose(false);Wait("real supplier Cancel",Ready);Need(History().Length==0&&History(false).Length==0,"Cancel created history");FrameCheck(Native(cs,nonce,epoch),0,[]);
            Choose(true);Wait("actual own first supplier Save",()=>Ready()&&History().Length==1&&History(false).Length==0);var saved=Native(cs,nonce,epoch);var firstIds=Receipt(History().Single(),false,saved);FrameCheck(saved,1,firstIds);
            Invoke((Button)page.FindName("UndoButton"));Wait("actual first supplier Undo",()=>Ready()&&History().Length==0&&History(false).Length==1);var undone=Native(cs,nonce,epoch);Need(Receipt(History(false).Single(),true,undone).SequenceEqual(firstIds),"Undo did not own first generated IDs");retired=firstIds;FrameCheck(undone,2,[]);
            Invoke((Button)page.FindName("RedoButton"));Wait("actual first supplier Redo",()=>Ready()&&History().Length==1&&History(false).Length==0);var redone=Native(cs,nonce,epoch);var secondIds=Receipt(History().Single(),false,redone);Need(!secondIds.Intersect(retired).Any(),"Redo reused previously retired physical IDs");FrameCheck(redone,3,secondIds);
            Invoke((Button)page.FindName("UndoButton"));Wait("actual final first supplier Undo",()=>Ready()&&History().Length==0&&History(false).Length==1);var terminal=Native(cs,nonce,epoch);Need(Receipt(History(false).Single(),true,terminal).SequenceEqual(secondIds)&&operations.Count==4&&!File.Exists(strict.ReportPath),"final exact own generated history/strict guard differs");FrameCheck(terminal,4,[]);
            Console.WriteLine("R25.21_563_PASS actual two selected known directory first supplier in ungrouped Materials; Cancel J0, Save/Undo/Redo/final Undo J4; own ordinal IDs/touch receipts, new Redo IDs, untouched peer and 39 original images, no meta.rev. Bounded natural scenario only.");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("R25.21 RED phase="+phase+"; inspect exact native journal, no replay: "+ex);Console.Error.Flush();Environment.Exit(1);return 1;}
        finally{if(shell is {IsVisible:true})RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}

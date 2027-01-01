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
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\ordinary-first-supplier-fixture-3012b",Database="GmcSmetaPilot_Test_Dot_OrdinaryFirstSupplier_20261230B",Server="WIN-03810OJ4GLM";
    private static readonly Guid DatabaseGuid=Guid.Parse("19BA5EB0-8A4C-4A4B-BBD1-22D530A20310");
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
        // Managed mode is intentionally unavailable through the legacy process
        // selector until the common lab adapter validates the exact owner lease
        // and consumes its atomic marker. Environment fields are not authority.
        if(Env("GMC_FORGE_MANAGED_RUN_MANIFEST").Length!=0||
            Env("GMC_FORGE_MANAGED_RUN_SHA256").Length!=0||
            Env("GMC_FORGE_MANAGED_CASE_PAYLOAD_SHA256").Length!=0)
        {Console.Error.WriteLine("MANAGED_SUPPLIER BLOCKED: common reviewed adapter required");return 1;}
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

// Managed acceptance helper: deliberately not reachable from Program's
    // legacy entry until gmc lab provides the reviewed lease/one-shot dispatcher.
    // The common adapter, not command-line/environment flags, owns admission.
    internal sealed record ManagedSupplierInvocation(
        SqlWorkspaceStartupAdmission.OwnedStartupLease Lease, Guid FixtureId, long ObjectId,
        string PayloadPath, string PayloadSha256, string ProfileDirectory, Guid DatabaseGuid, Guid Epoch);
    private sealed record ManagedRoot(long PositionId,long SystemId,long? ProcurementId,long? SupplierId,
        string NameHash,string UnitHash);
    private sealed record ManagedDocument(string Role,int DocumentId,long SystemId,ManagedRoot[] Targets,ManagedRoot[] Controls)
    {
        internal ManagedRoot[] Rows => Targets.Concat(Controls).ToArray();
    }
    private sealed record ManagedOwner(string Marker,long ObjectId,ManagedDocument Mixed,ManagedDocument Same,
        (long Id,string NameHash)[] Known,string NewName);
    private sealed record ManagedNativeRoot(long Id,long SystemId,string NameHash,string UnitHash,
        long? ProcurementId,long? SupplierId,string? Source,string? ProcurementBody,string PositionBody);
    private sealed record ManagedFrame(SqlWriteFeedCursor Cursor,Dictionary<long,ManagedNativeRoot> Rows,
        string OwnerBody,long OwnApplied,long PeerApplied,IReadOnlyList<SqlSupplierChoice> Directory);

    private static bool Sha256Text(string s) => s.Length==64 && s.All(Uri.IsHexDigit);
    private static string ManagedText(JsonElement o,string k) => o.GetProperty(k).GetString() ??
        throw new InvalidDataException("missing managed supplier payload text: "+k);
    private static long ManagedPositive(JsonElement o,string k)
    {
        long id=o.GetProperty(k).GetInt64(); Need(id>0,"invalid managed owner identifier: "+k); return id;
    }
    private static long? ManagedNullable(JsonElement o,string k)
    {
        var v=o.GetProperty(k);return v.ValueKind==JsonValueKind.Null?null:ManagedPositive(o,k);
    }
    private static ManagedOwner ReadManagedOwner(ManagedSupplierInvocation accepted)
    {
        Need(accepted.FixtureId!=Guid.Empty&&accepted.ObjectId>0&&Sha256Text(accepted.PayloadSha256),
            "reviewed common supplier payload pin absent");
        Need(new FileInfo(accepted.PayloadPath).Length is >0 and <=262144,"managed payload size outside review bound");
        byte[] bytes=File.ReadAllBytes(accepted.PayloadPath);
        Need(bytes.Length is >0 and <=262144&&string.Equals(Convert.ToHexString(SHA256.HashData(bytes)),
            accepted.PayloadSha256,StringComparison.OrdinalIgnoreCase),"supplier payload exact file digest differs");
        using var json=JsonDocument.Parse(bytes);var top=json.RootElement;
        string marker=ManagedText(top,"ownerMarker");
        Need(ManagedText(top,"schema")=="gmc-forge.managed-supplier-owner.v1"&&
            Guid.ParseExact(ManagedText(top,"fixtureId"),"N")==accepted.FixtureId&&
            marker=="GMC-QA-MANAGED-"+accepted.FixtureId.ToString("N")&&
            ManagedPositive(top,"objectId")==accepted.ObjectId&&
            Sha256Text(ManagedText(top,"setupReceiptProofSha256"))&&Sha256Text(ManagedText(top,"ownerBaselineSha256")),
            "managed owner identity/proof differs from common lease");
        ManagedRoot Root(JsonElement e)
        {
            long? p=ManagedNullable(e,"procurementId"),s=ManagedNullable(e,"supplierId");
            string n=ManagedText(e,"nameHash"),u=ManagedText(e,"unitHash");
            Need((p.HasValue||!s.HasValue)&&Sha256Text(n)&&Sha256Text(u),"invalid nullable procurement evidence");
            return new(ManagedPositive(e,"positionId"),ManagedPositive(e,"systemId"),p,s,n.ToUpperInvariant(),u.ToUpperInvariant());
        }
        ManagedDocument Doc(JsonElement e) => new(ManagedText(e,"role"),checked((int)ManagedPositive(e,"documentId")),
            ManagedPositive(e,"systemId"),e.GetProperty("targets").EnumerateArray().Select(Root).ToArray(),
            e.GetProperty("controls").EnumerateArray().Select(Root).ToArray());
        var docs=top.GetProperty("documents").EnumerateArray().Select(Doc).ToArray();
        Need(docs.Length==2&&docs.Select(d=>d.Role).ToHashSet(StringComparer.Ordinal).SetEquals(["SUP-MIXED","SUP-SAME"])&&
            docs.Select(d=>d.DocumentId).Distinct().Count()==2&&
            docs.SelectMany(d=>d.Rows).Select(r=>r.PositionId).Distinct().Count()==docs.Sum(d=>d.Rows.Length)&&
            docs.SelectMany(d=>d.Rows).Where(r=>r.ProcurementId.HasValue).Select(r=>r.ProcurementId).Distinct().Count()==
                docs.SelectMany(d=>d.Rows).Count(r=>r.ProcurementId.HasValue),
            "first managed batch requires only distinct MIXED and SAME owner documents");
        var mixed=docs.Single(d=>d.Role=="SUP-MIXED");var same=docs.Single(d=>d.Role=="SUP-SAME");
        var known=top.GetProperty("knownSuppliers").EnumerateArray().Select(e=>(Id:ManagedPositive(e,"id"),
            NameHash:ManagedText(e,"nameHash").ToUpperInvariant())).ToArray();
        Need(known.Length>=3&&known.Length<=8&&known.Select(k=>k.Id).Distinct().Count()==known.Length&&
            known.All(k=>Sha256Text(k.NameHash)),"reviewed QA supplier identities absent");
        Need(mixed.Targets.Length is >=3 and <=32&&mixed.Controls.Length>=1&&mixed.Targets.All(r=>r.SystemId==mixed.SystemId&&r.ProcurementId.HasValue)&&
            mixed.Targets.Select(r=>(r.NameHash,r.UnitHash)).Distinct().Count()==mixed.Targets.Length&&
            mixed.Targets.Select(r=>r.SupplierId).Distinct().Count()>=3&&mixed.Targets.Any(r=>r.SupplierId is null)&&
            mixed.Targets.Where(r=>r.SupplierId.HasValue).All(r=>known.Any(k=>k.Id==r.SupplierId)),
            "MIXED needs three distinct proven prior suppliers including SQL NULL");
        Need(same.Targets.Length is >=1 and <=2&&same.Targets.All(r=>r.SystemId==same.SystemId&&r.ProcurementId.HasValue&&r.SupplierId is null)&&
            same.Controls.Any(r=>r.SystemId!=same.SystemId&&r.ProcurementId is null&&r.SupplierId is null&&
                same.Targets.Any(t=>t.NameHash==r.NameHash&&t.UnitHash==r.UnitHash)),
            "SAME needs hidden same-key absent neighbor outside selected system");
        string newName=ManagedText(top,"newSupplierName");
        Need(newName.StartsWith(marker+"-SUP-",StringComparison.Ordinal)&&newName.Length<=220&&
            newName==newName.Trim(),"new supplier name must be confined to QA namespace");
        return new(marker,accepted.ObjectId,mixed,same,known,newName);
    }

    private static ManagedFrame ReadManagedNative(ManagedSupplierInvocation accepted,ManagedOwner owner,
        ManagedDocument doc,Guid own,Guid peer,bool baseline)
    {
        var lease=accepted.Lease;var cs=lease.ConnectionString;var nonce=lease.Nonce;var epoch=accepted.Epoch;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial,"managed native complete checkpoint unavailable");
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(kinds.Contains(SqlMaterialSupplierCreateCommand.FixtureKind)&&kinds.Contains(SqlProcurementFieldCommand.FixtureKind)&&
            SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default),"managed supplier adapters/receipt column unavailable");
        using var cmd=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=N'GmcSmetaPilot_Test_Home_20261224_153318' AND DB_ID()=193 AND
              EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
              AND EXISTS(SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                  WHERE c.id=@doc AND c.object_id=@owner AND o.name=@marker AND o.archived=0 AND c.name=@name
                    AND c.company_id IS NULL AND c.form IN(N'',N'kp') AND c.kind=N'kp' AND c.locked=0
                    AND c.stage_of IS NULL AND c.base_contract_id IS NULL AND c.agreement_id IS NULL AND c.stage_rest=0 AND c.m2_mode=N'')
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.stage_of=@doc OR c.base_contract_id=@doc)
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links WHERE document_id=@doc)
              AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@doc)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc
                  AND (p.parent_id IS NOT NULL OR p.stage_src IS NOT NULL OR (p.out_of_kp IS NULL OR p.out_of_kp<>0) OR p.area_manual IS NOT NULL
                  OR EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)
                  OR EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
                  OR EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)
                  OR EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)))
              THEN 1 ELSE 0 END);
            SELECT p.id,p.system_id,p.name,p.unit,pr.id,pr.supplier_id,pr.source,
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT pr.id,pr.position_id,pr.source,pr.stage,pr.cost_price,pr.order_ref,
                  pr.invoice_ref,pr.paid_date,pr.due_date,pr.responsible,pr.replacement,pr.direct_to_site,pr.note,pr.buy_name
                  FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
              CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT p.* FOR JSON PATH,INCLUDE_NULL_VALUES)),2)
            FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id LEFT JOIN dbo.procurement pr ON pr.position_id=p.id
              WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',COALESCE((SELECT c.* FROM dbo.contracts c WHERE c.id=@doc
              FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')+COALESCE((SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc
              ORDER BY s.id FOR JSON PATH,INCLUDE_NULL_VALUES),N'[]')),2),
              (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE client_session_id=@own AND outcome=1),
              (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE client_session_id=@peer AND outcome=1);
            """,conn,tx){CommandTimeout=30};
        cmd.Parameters.AddWithValue("@guid",accepted.DatabaseGuid);cmd.Parameters.AddWithValue("@doc",doc.DocumentId);
        cmd.Parameters.AddWithValue("@owner",owner.ObjectId);cmd.Parameters.AddWithValue("@marker",owner.Marker);
        cmd.Parameters.AddWithValue("@name",owner.Marker+"-"+doc.Role);
        cmd.Parameters.AddWithValue("@own",own);cmd.Parameters.AddWithValue("@peer",peer);
        var rows=new Dictionary<long,ManagedNativeRoot>();string ownerBody;long ownJ,peerJ;
        using(var rd=cmd.ExecuteReader())
        {
            Need(rd.Read()&&rd.GetBoolean(0)&&!rd.Read()&&rd.NextResult(),"native managed legal/owner identity refused");
            while(rd.Read())
            {
                long id=SqlInteger.ReadInt64(rd,0);string name=rd.GetString(2);long? pr=rd.IsDBNull(4)?null:SqlInteger.ReadInt64(rd,4);
                Need(!EstimateStatistics.IsWorkName(name),"non-material position in managed owner scope");
                rows.Add(id,new(id,SqlInteger.ReadInt64(rd,1),Hash(name),Hash(rd.GetString(3)),pr,
                    rd.IsDBNull(5)?null:SqlInteger.ReadInt64(rd,5),rd.IsDBNull(6)?null:rd.GetString(6),
                    pr.HasValue?rd.GetString(7):null,rd.GetString(8)));
            }
            Need(rd.NextResult()&&rd.Read(),"missing managed owner/journal frame");
            ownerBody=rd.GetString(0);ownJ=rd.GetInt64(1);peerJ=rd.GetInt64(2);
            Need(!rd.Read()&&!rd.NextResult(),"unexpected managed frame result");
        }
        Need(rows.Count==doc.Rows.Length&&doc.Rows.All(r=>rows.TryGetValue(r.PositionId,out var n)&&
            n.SystemId==r.SystemId&&n.NameHash==r.NameHash&&n.UnitHash==r.UnitHash&&
            (!baseline||n.ProcurementId==r.ProcurementId&&n.SupplierId==r.SupplierId)),
            "exact managed physical row roster/preimage differs");
        var directory=SqlSupplierChoice.ReadDirectory(conn,tx,epoch,default) ??
            throw new InvalidOperationException("managed native supplier directory unavailable");
        Need(owner.Known.All(k=>directory.Any(d=>d.Id==k.Id&&Hash(d.Name)==k.NameHash&&d.Name.StartsWith(owner.Marker+"-SUP-",StringComparison.Ordinal))),
            "managed known supplier identity differs");
        tx.Commit();return new(cursor,rows,ownerBody,ownJ,peerJ,directory);
    }

    private static void ManagedUnchanged(ManagedFrame before,ManagedFrame after,long[] selected,bool allowOwnCreation=false)
    {
        Need(before.OwnerBody==after.OwnerBody&&before.Rows.Count==after.Rows.Count&&
            before.Rows.All(kv=>after.Rows.TryGetValue(kv.Key,out var now)&&
                (selected.Contains(kv.Key)?kv.Value.PositionBody==now.PositionBody&&
                    (allowOwnCreation||kv.Value.ProcurementId==now.ProcurementId&&
                        kv.Value.Source==now.Source&&kv.Value.ProcurementBody==now.ProcurementBody):
                    kv.Value==now)),"managed owner, native source or unselected neighbor changed");
        Need(before.Directory.Where(d=>before.Rows.Values.Any(r=>r.SupplierId==d.Id)).All(d=>after.Directory.Any(a=>a.Id==d.Id&&a.Name==d.Name)),
            "managed directory identity was deleted/renamed");
    }

    private static SqlWriteReceipt ManagedDurable(ManagedSupplierInvocation accepted,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,Guid session,HashSet<Guid> operations)
    {
        var intent=step.Command.Intent;var receipt=step.Result.Receipt;
        Need(receipt is not null&&SqlWriteReceipt.IsConfirmed(session,intent,step.Result)&&
            !step.Result.AlreadyRecorded&&operations.Add(intent.OperationId),"exact new own managed receipt unavailable");
        var lease=accepted.Lease;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(lease.ConnectionString,lease.Nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
        using var q=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt,notification,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn,tx);
        q.Parameters.AddWithValue("@op",intent.OperationId);q.Parameters.AddWithValue("@session",session);
        using(var rd=q.ExecuteReader())
            Need(rd.Read()&&((byte[])rd[0]).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
                rd.GetInt32(1)==SqlWriteReceiptCodec.Version&&rd.GetByte(2)==1&&
                SqlWriteReceiptCodec.Decode((byte[])rd[3],intent).Changes.SequenceEqual(receipt!.Changes)&&
                ((byte[])rd[4]).SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,accepted.Epoch))&&
                (receipt.GeneratedIdentity is null?rd.IsDBNull(5):!rd.IsDBNull(5)&&((byte[])rd[5]).SequenceEqual(receipt.GeneratedIdentity))&&
                !rd.Read()&&!rd.NextResult(),"native durable supplier receipt differs");
        tx.Commit();return receipt!;
    }

    private static SqlProcurementFieldOriginal[] ManagedOriginals(ManagedSupplierInvocation accepted,
        ManagedDocument doc,long[] ids)
    {
        var lease=accepted.Lease;using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(lease.ConnectionString,lease.Nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
        Need(ids.All(id=>doc.Rows.Any(r=>r.PositionId==id)),"managed native peer targets escaped owner");
        var result=SqlProcurementFieldOriginal.ReadCurrent(conn,tx,ids.Select(id=>((long)doc.DocumentId,id)).ToArray(),
            SqlProcurementField.Supplier,schema32Fixture:true,materialSupplier:true).ToArray();
        Need(result.Select(r=>r.PositionId).SequenceEqual(ids)&&result.All(r=>r.ContractId==doc.DocumentId&&
            r.ProtocolEpoch==accepted.Epoch&&r.NativeParentId is null&&r.MaterialCompanyId is null&&
            r.LegalOwner is null&&!r.DocumentLocked),"managed native procurement originals differ");
        tx.Commit();return result;
    }

    private static SqlMaterialSupplierAbsence ManagedAbsence(ManagedSupplierInvocation accepted,ManagedDocument doc,long id)
    {
        Need(doc.Rows.Any(r=>r.PositionId==id),"managed peer absence escaped owner");
        var lease=accepted.Lease;using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(lease.ConnectionString,lease.Nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,lease.Nonce);
        var row=SqlProcurementFieldOriginal.ReadMaterialSupplierAbsence(conn,tx,doc.DocumentId,[id],default,
            projectFirstAssignment:true).Single();
        Need(row.PositionId==id&&row.ContractId==doc.DocumentId&&row.ObjectId==accepted.ObjectId&&
            row.ProtocolEpoch==accepted.Epoch&&row.ParentId is null&&row.MaterialCompanyId is null&&!row.Locked,
            "managed peer absence exact root differs");
        tx.Commit();return row;
    }

    private static (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) ExecuteManagedPeer(
        ManagedSupplierInvocation accepted,SqlMaterialSupplierCreateCommand command,Guid peer,HashSet<Guid> operations)
    {
        Need(command.Intent.ClientSessionId==peer&&command.Intent.ProtocolEpoch==accepted.Epoch,"peer intent owner differs");
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        var result=SqlWriteExecutor.ExecutePrepared(accepted.Lease.ConnectionString,prepared);
        ManagedDurable(accepted,(prepared,result),peer,operations);
        return (prepared,result);
    }

    private static void ManagedAssigned(ManagedFrame current,long[] ids,long? supplier)
        =>Need(ids.All(id=>current.Rows[id].SupplierId==supplier),"managed native supplier assignment differs");

    // No direct launch from the old Program selector. This member is called
    // only after the common managed adapter has admitted the exclusive run,
    // verified the payload/owner preimage and consumed its own one-shot marker.
    internal static int RunManagedSupplierOwner(ManagedSupplierInvocation accepted)
    {
        Application? app=null;MainWindow? shell=null;string phase="managed admission";var originalProfile=EstimateUiSettings.CheckProfileDirectory;
        var peer=Guid.NewGuid();var operations=new HashSet<Guid>();
        using var watch=new System.Threading.Timer(_=>{Console.Error.WriteLine("MANAGED_SUPPLIER RED timeout phase="+phase+
            "; quarantine exact owner, reconcile own native receipts, never replay");Console.Error.Flush();Environment.Exit(1);},
            null,TimeSpan.FromSeconds(300),Timeout.InfiniteTimeSpan);
        try
        {
            var lease=accepted.Lease;
            Need(SqlRuntimeAdmission.Active&&SqlRuntimeAdmission.ContractVersion==1&&
                Environment.MachineName=="WIN-PJILKU9M5U1"&&accepted.DatabaseGuid==Guid.Parse("8e351f6a-2b90-4dc4-be79-558d3593a4b7")&&
                accepted.Epoch!=Guid.Empty&&lease.Cursor.ProtocolEpoch==accepted.Epoch&&!lease.Cursor.IsPartial&&
                new SqlConnectionStringBuilder(lease.ConnectionString).InitialCatalog=="GmcSmetaPilot_Test_Home_20261224_153318"&&lease.HasRetainedTransport,
                "reviewed common runtime admission for designated Test_Home required");
            var owner=ReadManagedOwner(accepted);
            Need(Directory.Exists(accepted.ProfileDirectory),"reviewed exclusive WPF profile absent");
            EstimateUiSettings.CheckProfileDirectory=accepted.ProfileDirectory;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            // Protect both owner documents before mounting or mutating either.
            var preMixed=ReadManagedNative(accepted,owner,owner.Mixed,Guid.Empty,peer,baseline:true);
            var preSame=ReadManagedNative(accepted,owner,owner.Same,Guid.Empty,peer,baseline:true);
            Need(!preMixed.Directory.Any(d=>string.Equals(d.Name.Trim(),owner.NewName,StringComparison.OrdinalIgnoreCase)||
                string.Equals(d.Name.Trim(),owner.NewName+"-REFUSE",StringComparison.OrdinalIgnoreCase)),
                "fresh managed QA supplier names already occupied");
            var known=preMixed.Directory.Where(d=>owner.Known.Any(k=>k.Id==d.Id)).ToArray();
            app=Program.CreateApplication();GridEditInteraction.Install();
            shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1440,Height=900};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(accepted.ProfileDirectory,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();
            var init=shell.InitializeWorkspaceAsync(offerRetry:false);Program.PumpUntil(()=>init.IsCompleted,"managed actual workspace");
            Need(init.GetAwaiter().GetResult(),"managed workspace initialization refused");shell.Activate();
            var host=(ContentControl)shell.FindName("PageHost");
            ContextMenu? opened=null;DataGrid? watched=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>{
                if(watched is not null&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,watched))opened=menu;}));
            var status=(TextBlock)shell.FindName("StatusText");
            void RunDoc(ManagedDocument doc,ManagedFrame original)
            {
                phase=doc.Role+" open";shell.RetentionOpen(doc.DocumentId);
                Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&!p.CacheReadOrWriteInProgress&&p.CacheRowWeight>0&&Equals(M(p,"_contractId"),doc.DocumentId),phase);
                var page=(EstimateView)host.Content;object? S(string name)=>M(page,name);
                bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
                bool Ready()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress&&
                    S("_materialsBusy") is false&&Equals(S("_visibleEstimateMode"),"materials")&&S("ScopedMaterialsRequestReady") is true&&
                    S("_scopedCursor") is SqlWriteFeedCursor floor&&S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&material.IsCompletedContinuationOf(floor);
                (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
                    ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)S(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
                void Wait(string description,Func<bool> ok)
                {phase=doc.Role+" "+description;Program.PumpUntil(()=>Failed()||ok(),phase);Need(!Failed()&&ok(),"actual managed UI failed: "+description);}
                var session=(Guid)S("_scopedSession")!;
                Need(session!=Guid.Empty&&session!=peer&&!Failed()&&History().Length==0&&History(false).Length==0,"fresh managed page history required");
                ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;Wait("Materials",Ready);
                var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
                var grid=(DataGrid)panel.FindName("MaterialsGrid");var filter=(ComboBox)panel.FindName("MaterialsSystemFilter");
                Need(Equals(S("_materialsMode"),"kp")&&Equals(S("_materialsSort"),"kp"),"actual ordinary Materials mode required");
                filter.SelectedItem=filter.Items.Cast<object>().Single(o=>Equals(M(o,"Id"),doc.SystemId));Wait("section filter",Ready);
                var column=grid.Columns.Single(c=>Equals(c.Header,NameColumn));
                EstimateView.MaterialsRow Row(long id)=>grid.Items.OfType<EstimateView.MaterialsRow>().Single(r=>
                    r.PositionId==id&&!r.IsSystemHeader&&!r.IsGroup&&!r.IsSub&&r.Source?.ParentId is null);
                string?[] Tiles()=>new[]{"MatTileRevValue","MatTileCostValue","MatTileMarginValue"}.Select(k=>((TextBlock)panel.FindName(k)).Text).ToArray();
                var tiles=Tiles();var targets=doc.Targets.Select(r=>r.PositionId).ToArray();
                ManagedFrame Native(bool baseline=false)=>ReadManagedNative(accepted,owner,doc,session,peer,baseline);
                var before=Native(baseline:true);
                Need(before.OwnApplied==0&&before.OwnerBody==original.OwnerBody&&before.Rows.All(r=>r.Value==original.Rows[r.Key]),
                    "owner changed between shared baseline and actual mounted page");
                void Frame(ManagedFrame frame,long[] ids,long? assigned,bool originalValues=false)
                {
                    ManagedUnchanged(before,frame,ids);
                    if(originalValues)Need(frame.Rows.All(kv=>kv.Value.SupplierId==before.Rows[kv.Key].SupplierId),
                        "managed inverse did not restore exact prior suppliers");
                    else ManagedAssigned(frame,ids,assigned);
                    var current=(CostMaterialsData)S("_materialsData")!;
                    Need(current.Positions.Count==frame.Rows.Count&&current.Positions.All(p=>frame.Rows.TryGetValue(p.Id,out var n)&&
                        p.NativeProcurementId==n.ProcurementId&&p.Supplier==(n.SupplierId is long sid?
                            frame.Directory.Single(d=>d.Id==sid).Name:""))&&Tiles().SequenceEqual(tiles)&&
                        Equals(M(filter.SelectedItem,"Id"),doc.SystemId),"actual supplier UI differs from native owner frame");
                    Need(ids.All(id=>Row(id).PendingSupplier==Row(id).Supplier),"actual supplier pending display retained");
                }
                void Choose(long[] ids,string name,bool apply=true,Action? afterTyping=null)
                {
                    opened=null;watched=grid;Exception? dialogError=null;
                    try
                    {
                        var first=Row(ids[0]);grid.UnselectAllCells();grid.ScrollIntoView(first,column);grid.UpdateLayout();
                        var cell=ScopedEnterHarness.VisibleCell(grid,first,column)??throw new InvalidOperationException("actual selected root not realized");
                        GridEditingChecks.Click(cell,1);
                        foreach(long id in ids.Skip(1)){var item=new DataGridCellInfo(Row(id),column);if(!grid.SelectedCells.Contains(item))grid.SelectedCells.Add(item);}
                        var selected=GridSelectionScope.Rows(grid);
                        Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,first)&&selected.Length==ids.Length&&
                            ids.All(id=>selected.Any(r=>ReferenceEquals(r,Row(id))))&&ContextMenuTarget.KeyboardCell(grid).IsValid,
                            "exact actual supplier roots not selected");
                        var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;
                        cell.RaiseEvent(args);Need(args.Handled,"actual supplier context route not handled");
                        Program.PumpUntil(()=>opened is {IsOpen:true},"actual supplier menu");
                        var action=opened!.Items.OfType<MenuItem>().SingleOrDefault(i=>i.Header?.ToString()?.StartsWith(Assign,StringComparison.Ordinal)==true);
                        Need(action is {IsEnabled:true}&&(ids.Length==1||action.Header?.ToString()?.Contains("("+ids.Length+")",StringComparison.Ordinal)==true),
                            "actual supplier action unavailable");
                        CostTabToolbarChecks.OpenModal<PromptDialog>(()=>((IInvokeProvider)new MenuItemAutomationPeer(action!).GetPattern(PatternInterface.Invoke)!).Invoke(),dialog=>{
                            var cancel=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel);
                            try
                            {
                                Need(ReferenceEquals(dialog.Owner,shell),"actual managed prompt owner changed");
                                if(!apply){Invoke(cancel);return;}
                                var box=(TextBox)M(dialog,"Box")!;((IValueProvider)new TextBoxAutomationPeer(box).GetPattern(PatternInterface.Value)!).SetValue(name);
                                Need(dialog.Value==name,"actual supplier text not entered");afterTyping?.Invoke();
                                var save=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,Save));
                                Need(!save.IsCancel&&(ids.Length==1||!save.IsDefault),"explicit bulk supplier Save required");Invoke(save);
                            }
                            catch(Exception ex){dialogError=ex;if(dialog.IsVisible)Invoke(cancel);}
                        });if(dialogError is not null)throw new InvalidOperationException("managed actual supplier prompt failed",dialogError);
                    }
                    finally{watched=null;if(opened is {IsOpen:true})opened.IsOpen=false;}
                }
                void VerifyHistory((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,long[] ids,ManagedFrame native,bool byName)
                {
                    var receipt=ManagedDurable(accepted,step,session,operations);
                    var current=ManagedOriginals(accepted,doc,ids);
                    if(byName)
                    {
                        Need(step.Command.Adapter is SqlMaterialSupplierCreateCommand {IsOwnedMaterialReassignment:true} writer&&
                            receipt.GeneratedIdentity is {} payload&&writer.ConfirmedMaterialReassignment(receipt,payload,current) is {} pairs&&
                            pairs.Select(p=>p.After.PositionId).SequenceEqual(ids)&&pairs.All(p=>p.After.ProcurementId==native.Rows[p.After.PositionId].ProcurementId),
                            "actual generated by-name reassignment receipt/physical pairs differ");
                    }
                    else
                    {
                        Need(step.Command.Adapter is SqlProcurementFieldCommand writer&&writer.MaterialSupplierTransition is not null&&
                            writer.PositionIds.SequenceEqual(ids)&&writer.AdvanceConfirmed(session,step.Result).Zip(current).All(p=>p.First.SameEvidence(p.Second)),
                            "actual known supplier native transition receipt differs");
                    }
                }
                void Cycle(string name,bool byName)
                {
                    Choose(targets,name,false);Wait("Cancel",Ready);var cancel=Native();
                    Need(cancel.OwnApplied==0&&History().Length==0&&(!byName||!cancel.Directory.Any(d=>d.Name==name)),"Cancel changed own history/journal/directory");Frame(cancel,targets,null,true);
                    Choose(targets,name);Wait("Save",()=>Ready()&&History().Length==1&&History(false).Length==0);
                    var saved=Native();var desired=saved.Directory.Single(d=>d.Name==name).Id;
                    Need(saved.OwnApplied==1,"one actual Save receipt required");VerifyHistory(History().Single(),targets,saved,byName);Frame(saved,targets,desired);
                    Invoke((Button)page.FindName("UndoButton"));Wait("Undo",()=>Ready()&&History().Length==0&&History(false).Length==1);
                    var undone=Native();Need(undone.OwnApplied==2,"one actual own Undo receipt required");
                    VerifyHistory(History(false).Single(),targets,undone,byName);Frame(undone,targets,null,true);
                    Invoke((Button)page.FindName("RedoButton"));Wait("Redo",()=>Ready()&&History().Length==1&&History(false).Length==0);
                    var redone=Native();Need(redone.OwnApplied==3,"one actual own Redo receipt required");
                    VerifyHistory(History().Single(),targets,redone,byName);Frame(redone,targets,desired);
                    Invoke((Button)page.FindName("UndoButton"));Wait("final Undo",()=>Ready()&&History().Length==0&&History(false).Length==1);
                    var terminal=Native();Need(terminal.OwnApplied==4&&terminal.Directory.Any(d=>d.Id==desired&&d.Name==name),
                        "own history or retained supplier directory differs");
                    VerifyHistory(History(false).Single(),targets,terminal,byName);Frame(terminal,targets,null,true);
                    Console.WriteLine($"MANAGED_SUPPLIER {doc.Role} actual positives: selected={targets.Length}, own applied=4, exact source and physical IDs restored.");
                }
                // Refusal must be an actual actual shell error status event, not timeout, disabled control,
                // or an inferred SQL block. Never retry a failed unknown operation.
                void Refuse(string name,Action actualPeer,long[] peerChanged)
                {
                    phase=doc.Role+" peer stale modal";
                    var pre=Native();string previous=status.Text;bool observed=false;
                    var textD=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock));
                    var fgD=System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.ForegroundProperty,typeof(TextBlock));
                    EventHandler changed=(_,_)=>{if(status.Text!=previous&&!string.IsNullOrWhiteSpace(status.Text)&&
                        status.Foreground is System.Windows.Media.SolidColorBrush brush&&brush.Color==System.Windows.Media.Color.FromRgb(0xC5,0x30,0x30))observed=true;};
                    textD.AddValueChanged(status,changed);fgD.AddValueChanged(status,changed);
                    try
                    {
                        Choose(targets,name,afterTyping:actualPeer);
                        Program.PumpUntil(()=>observed&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites,"actual managed peer refusal");
                        Need(observed&&!page.HasUnsettledCacheWrites&&S("_scopedUnresolved") is null,"no confirmed shell refusal / unresolved owner");
                        var now=Native();
                        Need(now.OwnApplied==pre.OwnApplied&&History().Length==0,"stale selected composition applied unexpectedly");
                        ManagedUnchanged(pre,now,peerChanged,allowOwnCreation:true);
                        Need(pre.Rows.Where(r=>!peerChanged.Contains(r.Key)).All(r=>r.Value==now.Rows[r.Key]),"foreign selected row changed during refusal");
                        Console.WriteLine($"MANAGED_SUPPLIER {doc.Role} actual modal peer conflict refused; no own applied receipt.");
                    }
                    finally{textD.RemoveValueChanged(status,changed);fgD.RemoveValueChanged(status,changed);}
                }
                void Refresh()
                {
                    var expected=Native();
                    phase=doc.Role+" actual F5";
                    var src=PresentationSource.FromVisual(grid)??throw new InvalidOperationException("mounted grid presentation source absent");
                    var key=new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,src,Environment.TickCount,System.Windows.Input.Key.F5)
                        {RoutedEvent=System.Windows.Input.Keyboard.KeyDownEvent};
                    grid.RaiseEvent(key);Need(key.Handled,"actual F5 route not observed");
                    Program.PumpUntil(()=>!Failed()&&Ready()&&S("_materialsData") is CostMaterialsData data&&data.Positions.Count==expected.Rows.Count&&
                        data.Positions.All(p=>expected.Rows.TryGetValue(p.Id,out var n)&&p.NativeProcurementId==n.ProcurementId&&
                            p.Supplier==(n.SupplierId is long sid?expected.Directory.Single(d=>d.Id==sid).Name:"")),"actual F5 owner recovery");
                    Need(!Failed()&&Ready(),"managed F5 recovery unresolved");
                }
                if(doc.Role=="SUP-MIXED")
                {
                    Cycle(owner.NewName,true);
                    long changedId=targets[0];var choice=known.First(k=>k.Id!=before.Rows[changedId].SupplierId);
                    (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) peerStep=default;
                    string refusalName=owner.NewName+"-REFUSE";
                    Refuse(refusalName,()=>{
                        var exact=ManagedOriginals(accepted,doc,[changedId]);
                        var command=SqlMaterialSupplierCreateCommand.ReassignByName(lease.Nonce,exact,choice.Name,Guid.NewGuid(),peer);
                        peerStep=ExecuteManagedPeer(accepted,command,peer,operations);
                        var changed=Native().Rows[changedId];var prior=before.Rows[changedId];
                        Need(changed.SupplierId==choice.Id&&changed.ProcurementId==prior.ProcurementId&&changed.ProcurementBody==prior.ProcurementBody&&
                            command.ConfirmedMaterialReassignment(peerStep.Result.Receipt!,peerStep.Result.Receipt!.GeneratedIdentity!,ManagedOriginals(accepted,doc,[changedId])) is {Count:1},
                            "actual native peer changed exact existing row not observed");
                    },[changedId]);
                    Need(!Native().Directory.Any(d=>d.Name==refusalName),"refused name created a supplier directory entry");
                    var inverse=((SqlMaterialSupplierCreateCommand)peerStep.Command.Adapter).CreateInverse(peer,peerStep.Result,Guid.NewGuid());
                    ExecuteManagedPeer(accepted,inverse,peer,operations);Refresh();
                    Frame(Native(),targets,null,true);
                    Console.WriteLine("MANAGED_SUPPLIER #589 covered mixed selection, peer refusal and exact native restoration (actual count="+targets.Length+").");
                }
                else
                {
                    var hidden=doc.Controls.First(r=>r.SystemId!=doc.SystemId&&r.ProcurementId is null&&
                        doc.Targets.Any(t=>t.NameHash==r.NameHash&&t.UnitHash==r.UnitHash));
                    Need(!grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.PositionId==hidden.PositionId),"actual same-key neighbor not hidden");
                    var choice=known[0];Cycle(choice.Name,false);
                    (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) created=default;
                    Refuse(choice.Name,()=>{
                        var absent=ManagedAbsence(accepted,doc,hidden.PositionId);
                        created=ExecuteManagedPeer(accepted,SqlMaterialSupplierCreateCommand.Create(lease.Nonce,absent,choice,Guid.NewGuid(),peer),peer,operations);
                        var native=Native().Rows[hidden.PositionId];var writer=(SqlMaterialSupplierCreateCommand)created.Command.Adapter;
                        var proof=writer.ConfirmedCreation(created.Result.Receipt!,created.Result.Receipt!.GeneratedIdentity!);
                        Need(proof is {Delete:false,Created.Count:1}&&proof.Created[0].Absence.PositionId==hidden.PositionId&&
                            native.ProcurementId==proof.Created[0].Proof.Id&&native.SupplierId==choice.Id&&native.Source=="buy",
                            "actual exact peer procurement creation not observed");
                    },[hidden.PositionId]);
                    var firstId=Native().Rows[hidden.PositionId].ProcurementId;
                    Refresh();
                    Refuse(choice.Name,()=>{
                        var reverse=((SqlMaterialSupplierCreateCommand)created.Command.Adapter).CreateInverse(peer,created.Result,Guid.NewGuid());
                        var removed=ExecuteManagedPeer(accepted,reverse,peer,operations);
                        var redo=reverse.CreateInverse(peer,removed.Result,Guid.NewGuid());
                        created=ExecuteManagedPeer(accepted,redo,peer,operations);
                        var native=Native().Rows[hidden.PositionId];
                        var proof=redo.ConfirmedCreation(created.Result.Receipt!,created.Result.Receipt!.GeneratedIdentity!);
                        Need(native.ProcurementId is long id&&id!=firstId&&proof is {Delete:false,Created.Count:1}&&id==proof.Created[0].Proof.Id&&
                            native.SupplierId==choice.Id,"actual peer procurement ID replacement not observed");
                    },[hidden.PositionId]);
                    var cleanup=((SqlMaterialSupplierCreateCommand)created.Command.Adapter).CreateInverse(peer,created.Result,Guid.NewGuid());
                    ExecuteManagedPeer(accepted,cleanup,peer,operations);Refresh();
                    Frame(Native(),targets,null,true);
                    Console.WriteLine("MANAGED_SUPPLIER #634 covered hidden same-key absence, true peer creation/replacement and own inverse restoration.");
                }
            }
            RunDoc(owner.Mixed,preMixed);RunDoc(owner.Same,preSame);
            // Re-read both entire exact owner documents after the combined run,
            // never a global J0 or user table hash. Common adapter owns broader
            // setup/lease/postflight and validates other fixture collateral.
            var finalMixed=ReadManagedNative(accepted,owner,owner.Mixed,Guid.Empty,peer,baseline:true);
            var finalSame=ReadManagedNative(accepted,owner,owner.Same,Guid.Empty,peer,baseline:true);
            ManagedUnchanged(preMixed,finalMixed,owner.Mixed.Targets.Select(r=>r.PositionId).ToArray());
            ManagedUnchanged(preSame,finalSame,owner.Same.Targets.Select(r=>r.PositionId).ToArray());
            Need(finalMixed.Directory.Any(d=>d.Name==owner.NewName)&&!finalMixed.Directory.Any(d=>d.Name==owner.NewName+"-REFUSE"),
                "managed terminal QA directory identities differ");
            Console.WriteLine("MANAGED_SUPPLIER GROUP terminal actual scenarios; #559/#583/#563 remain open (unknown COMMIT and limit drift not exercised).");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine("MANAGED_SUPPLIER RED phase="+phase+"; exact owner requires reconciliation, never replay: "+ex.GetType().Name);
            return 1;
        }
        finally
        {
            if(shell is {IsVisible:true})RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=originalProfile;
        }
    }
}

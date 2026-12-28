using System.Data;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// R44.03/23/05: one genuine Excel 97-2003 workbook with two separately reviewed
// valid blocks. Use the actual document menu/file dialog/preview and the original
// atomic typed append route. Ordinary append explicitly has no automatic Ctrl+Z.
internal static partial class RuntimeExcelQuantityReviewChecks
{
    private const string Biff8AppendFlag="GMC_INPUT_EXCEL_BIFF8_APPEND_MANIFEST";
    private sealed record Biff8Row(long Catalog,string Sheet,int SourceRow,decimal Qty,decimal Sale,decimal Purchase,string Note,string Extra,long? ParentCatalog);
    private static readonly Biff8Row[] Biff8Rows=[
        new(2,"R44-BIFF8-A",3,2,11,3,"qa-A-root","meta-A-root",null),
        new(3,"R44-BIFF8-A",4,1,0,2,"qa-A-child","meta-A-child",2),
        new(4,"R44-BIFF8-B",3,3,13,4,"qa-B-root1","meta-B-root1",null),
        new(1,"R44-BIFF8-B",4,1,17,5,"qa-B-root2","meta-B-root2",null)];
    private static int RunBiff8Append(string manifestPath)
    {
        Application? app=null;MainWindow? window=null;string phase="preflight";string? marker=null;
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        try
        {
            var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY",Biff8AppendFlag};
            Need(Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Path.IsPathFullyQualified(manifestPath)&&
                !manifestPath.StartsWith("\\\\",StringComparison.Ordinal)&&!Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>
                    k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(k)&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(k))),"exact isolated BIFF8 append manifest/selectors required");
            string Text(JsonElement r,string name)=>r.GetProperty(name).GetString()??"";
            using var approval=JsonDocument.Parse(File.ReadAllText(manifestPath));var a=approval.RootElement;
            string db=Text(a,"Database"),server=Text(a,"Server"),folder=Text(a,"EvidenceDirectory"),cs=Text(a,"ConnectionString");
            Guid guid=Guid.Parse(Text(a,"DatabaseGuid"));Need(server==Environment.MachineName&&guid!=Guid.Empty&&Regex.IsMatch(db,@"\AGmcSmetaPilot_Test_Dot_ExcelBiff8Append_[0-9a-f]{12}\z"),"wrong exact BIFF8 copy");
            string expected=Path.Combine(@"D:\GMC-S01-Dot-Cache-20261226","excel-biff8-append-"+db[^12..]);
            Need(folder==expected&&Path.GetFullPath(manifestPath)==Path.Combine(expected,"approved-target.json"),"wrong fixture location");
            marker=Path.Combine(folder,"excel-biff8-append-attempt.json");Need(!File.Exists(marker),"consumed BIFF8 append; never replay");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"installation-status.json")));var status=installed.RootElement;
            string nonce=Text(status,"Deployment");Guid epoch=Guid.Parse(Text(status,"Epoch"));
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==server&&Text(status,"Database")==db&&
                Guid.Parse(Text(status,"DatabaseGuid"))==guid&&Guid.TryParseExact(nonce,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==nonce&&epoch!=Guid.Empty&&
                status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong official test installation");
            var builder=new SqlConnectionStringBuilder(cs);Need(builder.InitialCatalog==db&&builder.IntegratedSecurity&&!builder.TrustServerCertificate&&
                builder.DataSource is "localhost" or "tcp:localhost,1433","wrong protected local BIFF8 connection");
            using var book=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"workbook-manifest.json")));var b=book.RootElement;
            string workbook=Text(b,"Workbook"),sha=Text(b,"Sha256");
            Need(workbook==Path.Combine(folder,"two-reviewed-sections.xls")&&Text(b,"Format")=="Excel 97-2003 BIFF8 (56)"&&
                b.GetProperty("Document").GetInt32()==Document&&b.GetProperty("Owner").GetInt32()==Owner&&b.GetProperty("Length").GetInt64()==new FileInfo(workbook).Length&&
                Regex.IsMatch(sha,@"\A[0-9A-F]{64}\z"),"wrong genuine workbook manifest");
            using(var file=File.OpenRead(workbook)){var magic=new byte[8];file.ReadExactly(magic);Need(Convert.ToHexString(magic)=="D0CF11E0A1B11AE1","not genuine OLE BIFF8");}
            var (fingerprint,parsed)=ExcelWorkbookReader.ReadWithFingerprint(workbook,default);
            Need(fingerprint.Equals(sha,StringComparison.OrdinalIgnoreCase)&&parsed.Blocks.Count==2&&parsed.Blocks.All(x=>x.Ok&&!x.HasUnusableFormulaCache&&
                x.PositionCount==2&&x.Sections.Count==1&&!x.HasWork)&&parsed.Blocks.Select(x=>x.Sheet).SequenceEqual(Biff8Rows.Select(x=>x.Sheet).Distinct())&&
                parsed.Blocks.Select(x=>x.MaterialSum).SequenceEqual([22m,56m]),"exact valid BIFF8 selected blocks differ; no DML");
            var target=new SqlRuntimeInstallTarget(cs,server,db,guid);using(var conn=new SqlConnection(cs)){conn.Open();target.RequireIdentity(conn);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,nonce,epoch,default).GetAwaiter().GetResult();
            var owner=lease.Documents.Single(d=>d.Id==Document);Need(owner is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null}&&
                owner.ObjectId==Owner&&owner.LegalIdentity?.AgreementId is null&&lease.Cursor.ProtocolEpoch==epoch&&JournalCount(cs,nonce)==0,"pristine exact native owner required");
            var names=new Dictionary<long,(string Name,string Unit)>();
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var cmd=new SqlCommand("SELECT id,name,unit,[key] FROM dbo.catalog_items WHERE id IN (1,2,3,4) ORDER BY id",conn))using(var r=cmd.ExecuteReader())
                while(r.Read()){var name=r.GetString(1);var unit=r.GetString(2);Need(r.GetString(3)==Catalog.Key(name,unit),"exact catalog key differs");names.Add(SqlInteger.ReadInt64(r,0),(name,unit));}
            Need(names.Count==4&&Hash(names[1].Name)==AppendNameHash&&Hash(names[2].Name)=="9242689408BAEF150D9FE81F83B7C39BD54E2A48A1F14D4A3E09A987F667FD3F"&&
                Hash(names[3].Name)=="FF8A7353E384592A6785BE81870A0923D461064FB6C1CC7B701FC1FE74FF5581"&&Hash(names[4].Name)=="4A627C944EAB6AC6150FBED6AF813882D423C9E9B89F70A54AE44FC525917E4C","exact native catalog witness differs");
            _=ReadMixedCatalog(cs,nonce);
            string Section(string sheet)=>sheet=="R44-BIFF8-A"?"S01 QA R44 BIFF8 A":"S01 QA R44 BIFF8 B";
            void Review(IReadOnlyList<ExcelImportBlock> blocks)
            {
                Need(blocks.Count==2&&blocks.Select(x=>x.Sheet).SequenceEqual(["R44-BIFF8-A","R44-BIFF8-B"])&&blocks.All(x=>x.Ok&&!x.HasUnusableFormulaCache&&x.Sections.Count==1&&x.Sections[0].Name==Section(x.Sheet)&&x.PositionCount==2),"reviewed exact two BIFF8 blocks differ");
                foreach(var block in blocks)
                {
                    var flat=ExcelExistingUpdatePlan.Flatten([block]);var expectedRows=Biff8Rows.Where(x=>x.Sheet==block.Sheet).ToArray();Need(flat.Count==2,"reviewed exact physical row count differs");
                    for(int i=0;i<2;i++)
                    {
                        var e=expectedRows[i];var r=flat[i];var native=names[e.Catalog];
                        Need(r.SourceRow==e.SourceRow&&r.Name==native.Name&&r.Unit==native.Unit&&r.Quantity==e.Qty&&r.Price==e.Sale&&r.PurchasePrice==e.Purchase&&
                            r.SectionPath==Section(e.Sheet)&&r.ParentOrdinal==(e.ParentCatalog.HasValue?flat[0].Ordinal:(int?)null),"reviewed direct-child/catalog/quantity/price source mismatch");
                    }
                    var physical=block.Sections[0].Positions.SelectMany(p=>new[]{p}.Concat(p.Children)).ToArray();
                    Need(physical.Length==2&&physical.Zip(expectedRows).All(x=>x.First.Note==x.Second.Note&&x.First.Extra.TryGetValue("J",out var raw)&&raw==x.Second.Extra),"reviewed notes or raw Excel extra metadata differ");
                }
            }
            Review(parsed.Blocks);
            var baseline=ReadImage(cs,nonce);
            Need(baseline.Keys.Where(k=>k.Table=="p").Select(k=>k.Id).Distinct().Count()==47&&baseline.Keys.Where(k=>k.Table=="s").Select(k=>k.Id).Distinct().Count()==20&&
                !baseline.Any(x=>x.Key.Table=="s"&&x.Key.Field=="name"&&Biff8Rows.Any(e=>x.Value.MatchesNative(Section(e.Sheet)))),"original native owner differs or test data already exists");
            using(var attempt=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(attempt,new{db,guid,nonce,epoch,sha,Document,Owner,StartedUtc=DateTime.UtcNow});attempt.Flush(true);}
            string profile=Path.Combine(folder,"wpf-private-profile");Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;TableColumnMenu.TestProfileDirectory=profile;
            app=Program.CreateApplication();GridEditInteraction.Install();window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation();window.Show();Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"BIFF8 runtime workspace"),"workspace startup failed");
            window.RetentionOpen(Document);var host=Named<ContentControl>(window,"PageHost");Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&Member(p,"_estimate") is EstimateDocument d&&d.ContractId==Document,"actual ordinary KP ready");
            var page=(EstimateView)host.Content;var session=Field<Guid>(page,"_scopedSession");uint thread=GetCurrentThreadId();
            bool Idle()=>page.CanTransferDocument&&!page.HasUnsettledCacheWrites&&!page.HasCellRecovery&&Member(page,"_serverConflict") is false&&window.IsCurrentEstimatePage(Document,Owner,page);
            EstimateDocument Shown()=>(EstimateDocument)Member(page,"_estimate")!;
            int HistoryCount(string name)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Member(page,name)!).Count();
            var prior=Shown();Need(Idle()&&prior.Positions==47&&prior.Systems==20&&HistoryCount("_scopedUndo")==0&&HistoryCount("_scopedRedo")==0&&
                Member(page,"_scopedFeedKinds") is IReadOnlySet<string> kinds&&kinds.Contains(SqlExcelAppendCommand.FixtureKind),"actual original protected workbook owner unavailable");
            phase="actual menu";Click(Named<Button>(page,"MoreActionsButton"));var menu=Field<ContextMenu>(page,"_documentActionsMenu");
            var item=menu.Items.OfType<MenuItem>().Single(i=>i.Header is string title&&title is "Проверить и загрузить строки из Excel…" or "Загрузить строки из файла Excel…");
            Need(menu.IsOpen&&item.IsEnabled,"actual standard append menu unavailable");
            const string chooseTitle="Загрузить строки КП из Excel";int stage=0;ExcelAppendPreviewDialog? preview=null;SqlExcelAppendCommand.Original? original=null;Exception? failure=null;
            using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("R44 BIFF8 watchdog; exact native state only, no replay");Environment.Exit(1);},null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                try
                {
                    if(stage==0)
                    {
                        var hwnd=new WindowInteropHelper(window).Handle;var candidates=NativeWindows(thread,hwnd).Where(h=>WindowIdentity(h)==("#32770",chooseTitle)&&(Owned(h,hwnd)||GetWindowThreadProcessId(h,out _)==thread)).ToArray();
                        Need(candidates.Length<=1,"ambiguous exact application picker");if(candidates.Length==0)return;var dialog=candidates[0];var input=FileNameInput(dialog,Owned(dialog,hwnd)&&GetWindowThreadProcessId(dialog,out _)==thread,out _);
                        if(input==0)return;Need(SetWindowText(input,workbook)&&PostMessage(dialog,0x111,1,0),"identified actual own file picker but failed exact file submit");stage=1;phase="actual file preview";return;
                    }
                    if(stage==1)
                    {
                        preview=Application.Current.Windows.OfType<ExcelAppendPreviewDialog>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,window));if(preview is null)return;
                        original=Member(page,"_scopedExcelAppendOriginal") as SqlExcelAppendCommand.Original;Need(original is {RequiresProtectedGraph:true}&&original.Identity.ContractId==Document&&JournalCount(cs,nonce)==0,"actual original graph or journal differs");
                        Review(preview.SelectedBlocks);Need(Visuals<CheckBox>(preview).Count(x=>x.IsChecked==true)==2,"actual two independently selected valid blocks differ");
                        stage=2;phase="actual confirmation";preview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Visuals<Button>(preview).Single(x=>Equals(x.Content,"Добавить разделы")))));return;
                    }
                    if(stage==2&&preview is not null&&ApproveText(thread,preview,"Подтверждение импорта",text=>text.Contains("Будут добавлены новые разделы и позиции, без замены существующих.",StringComparison.Ordinal)&&text.Contains("Ctrl+Z",StringComparison.Ordinal)&&JournalCount(cs,nonce)==0))
                    {stage=3;phase="actual typed append";}
                }
                catch(Exception ex){failure=ex;timer.Stop();if(preview is {IsVisible:true})preview.Close();Console.Error.WriteLine(ex);Environment.Exit(1);}
            };
            timer.Start();try{item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));Program.PumpUntil(()=>failure is not null||stage==3&&Idle()&&Shown().PositionsInOrder.Count==51,"actual two-block BIFF8 import");}finally{timer.Stop();}
            Need(failure is null&&stage==3&&original is not null&&Idle()&&Shown().Positions==51&&Shown().Systems==22,"actual BIFF8 atomic completion differs");
            phase="native receipt";SqlExcelAppendCommand command;SqlWriteExecutionResult result;long[] sections;
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                using(var cmd=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations;",conn,tx))using(var r=cmd.ExecuteReader())
                {
                    Need(r.Read()&&r.GetGuid(1)==session&&r.GetInt32(3)==1&&r.GetByte(4)==1&&!r.IsDBNull(6),"native exact one owned protected receipt missing");
                    var op=r.GetGuid(0);var hash=(byte[])r.GetValue(2);var data=(byte[])r.GetValue(5);var payload=(byte[])r.GetValue(6);Need(!r.Read(),"multi-block workbook was not one atomic receipt");
                    command=SqlExcelAppendCommand.CreateOwnedSchema32(nonce,original!,workbook,parsed.Blocks,op,session);
                    Need(hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint))&&!command.SupportsOwnHistory,"actual typed workbook intent differs or unexpected ordinary Undo");
                    var decoded=SqlWriteReceiptCodec.Decode(data,command.Intent);result=new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,decoded.Changes){GeneratedIdentity=payload});
                    Need(SqlWriteReceipt.IsConfirmed(session,command.Intent,result)&&payload.Length==SqlWriteGeneratedIds.PayloadBytes(2)+32,"actual protected two-section receipt differs");
                    sections=SqlWriteGeneratedIds.Decode(payload[..^32],command.Intent,nonce,2);Need(sections.Distinct().Count()==2,"duplicate section map");
                }
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);var values=command.ReadReceiptValues(conn,tx,default);Need(command.Intent.Changes.All(c=>values.TryGetValue(c.Target,out var value)&&value.Equals(c.Desired)),"native durable workbook graph differs");tx.Commit();
            }
            var after=ReadImage(cs,nonce);Need(baseline.All(x=>after.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"original native rows/terms/dependencies changed");
            var added=after.Keys.Where(k=>!baseline.ContainsKey(k)).ToArray();var newSystems=added.Where(k=>k.Table=="s").Select(k=>k.Id).Distinct().ToArray();var newRows=added.Where(k=>k.Table=="p").Select(k=>k.Id).Distinct().ToArray();
            Need(added.All(k=>k.Table is "p" or "s")&&newSystems.Length==2&&newRows.Length==4&&newSystems.ToHashSet().SetEquals(sections),"exact generated native section/position map differs");
            var nativeIds=new Dictionary<long,long>();
            foreach(var e in Biff8Rows)
            {
                long system=newSystems.Single(s=>after[("s",s,"name")].MatchesNative(Section(e.Sheet)));long pid=newRows.Single(p=>after[("p",p,"catalog_item_id")].MatchesNative(e.Catalog));nativeIds.Add(e.Catalog,pid);
                SqlWriteValue V(string f)=>after[("p",pid,f)];var parent=e.ParentCatalog.HasValue?nativeIds[e.ParentCatalog.Value]:(long?)null;string json=(string)V("extra_json").Value!;var extra=JsonNode.Parse(json)!;var n=names[e.Catalog];
                Need(V("system_id").MatchesNative(system)&&V("parent_id").MatchesNative(parent)&&V("source_row").MatchesNative((long)e.SourceRow)&&V("name").MatchesNative(n.Name)&&V("unit").MatchesNative(n.Unit)&&
                    V("qty").MatchesNative((double)e.Qty)&&V("price").MatchesNative((double)e.Sale)&&V("purchase_price").MatchesNative((double)e.Purchase)&&V("note").MatchesNative(e.Note)&&
                    ExcelSourceIdentity.Valid(json)&&ExcelSourceIdentity.FirstName(json)==n.Name&&extra["J"]?.GetValue<string>()==e.Extra&&extra["excel_imported_qty"]?.GetValue<string>()==e.Qty.ToString(System.Globalization.CultureInfo.InvariantCulture)&&
                    new[]{"qa_proc","qa_acts","qa_movements","qa_shipments"}.All(f=>V(f).MatchesNative(0L))&&V("qa_links").MatchesNative(e.Catalog==2?1L:0L),"native generated workbook row/parent/provenance/collateral differs");
                var shown=Shown().PositionsInOrder.Single(p=>p.Id==pid);Need(shown.SystemId==system&&shown.ParentPositionId==parent&&shown.Qty==e.Qty&&shown.Price==e.Sale&&shown.PurchasePrice==e.Purchase&&shown.Note==e.Note,"visible inserted workbook rows differ");
            }
            _=ReadMixedCatalog(cs,nonce);Need(JournalCount(cs,nonce)==1&&HistoryCount("_scopedUndo")==0&&HistoryCount("_scopedRedo")==0&&Shown().Totals.Materials==prior.Totals.Materials+78m&&
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(workbook)))==sha,"native catalog/own history/visible totals/file changed");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);var native=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
                Need(native.Systems==22&&native.Positions==51&&native.Totals==Shown().Totals&&native.NativeSectionOrders?.Count==22&&native.NativePositionOrders?.Count==51,
                    "actual native/visible canonical financial and structural snapshot differs");tx.Commit();
            }
            var labels=EstimateView.FormatEstimateMoneyLabels(Shown(),provisional:false);Need(Named<TextBlock>(page,"MaterialsText").Text==labels.Materials&&Named<TextBlock>(page,"TotalText").Text==labels.Total,"visible canonical sums differ");
            Console.WriteLine($"R44_BIFF8_APPEND PASS journal=1 operation={command.Intent.OperationId:D} sections={string.Join(",",sections)} positions={string.Join(",",nativeIds.Values)} source_rows_exact=true parent_exact=true note_extra_exact=true old_graph_exact=true material_delta=78 no_automatic_undo=true");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine($"R44_BIFF8_APPEND RED phase={phase}; no replay: "+ex);if(marker is not null&&File.Exists(marker))Environment.Exit(1);return 1;}
        finally{window?.Close();app?.Shutdown();}
    }
}
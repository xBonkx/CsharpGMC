using System.Data;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeExcelQuantityReviewChecks
{
    // One new exact restored backup. No source/provenance or formula seed. Two
    // real workbooks, the actual protected first import, local arithmetic cell
    // input, and the actual repeated comparison with an explicit approval.
    private const string GenuineProvenanceFlag="GMC_INPUT_EXCEL_GENUINE_PROVENANCE_ONLY";
    private static bool GenuineFamilyRequested=>Environment.GetEnvironmentVariable(GenuineProvenanceFlag)=="2";
    private static string GenuineDatabase=>GenuineFamilyRequested?"GmcSmetaPilot_Test_Dot_ExcelGenuineFamily_20261228I":"GmcSmetaPilot_Test_Dot_ExcelGenuine_20261228H";
    private static string GenuineDeployment=>GenuineFamilyRequested?"a25d649225324e94b2a1f53f6f80ec22":"28811aeb9ab54453b2f547c011683036";
    private static Guid GenuineGuid=>Guid.Parse(GenuineFamilyRequested?"d9da0820-276f-4548-9489-8b79eed11ad3":"9594835f-ab68-4345-a397-0c36cedd6e47");
    private static Guid GenuineEpoch=>Guid.Parse(GenuineFamilyRequested?"e7eddd35-bc50-42ff-88a1-75bfdbddf20c":"5ea0643d-1456-434e-9cc9-0bb8c1f4e5d9");
    private static string GenuineDirectory=>GenuineFamilyRequested?@"D:\GMC-S01-Dot-Cache-20261226\excel-genuine-family-db-20261228I":@"D:\GMC-S01-Dot-Cache-20261226\excel-genuine-db-20261228H";
    private static string GenuineSection=>GenuineFamilyRequested?"S01 QA R45.21 actual family":"S01 QA A1983 actual import";
    private const string InitialPicker="Загрузить строки КП из Excel";
    private sealed record GenuineCatalog(long Id,string Name,string Unit);
    private static int RunGenuineProvenance()
    {
        Application? app=null;MainWindow? window=null;
        var marker=Path.Combine(GenuineDirectory,"genuine-excel-attempt.json");
        try
        {
            var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",GenuineProvenanceFlag};
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==GenuineGuid&&
                Env("GMC_COST_DEPLOYMENT")==GenuineDeployment&&Guid.Parse(Env("GMC_COST_EPOCH"))==GenuineEpoch&&Env("GMC_COST_DOCUMENT")=="30072"&&
                !File.Exists(marker)&&!Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                    !selectors.Contains(k)&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(k))),"exact fresh genuine workbook fixture required; never replay");
            string cs=Env("GMC_SMETA_SQL_CONNECTION");var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,GenuineDatabase,GenuineGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,GenuineDeployment,GenuineEpoch,default).GetAwaiter().GetResult();
            string nonce=lease.Nonce;var doc=lease.Documents.Single(d=>d.Id==Document);
            Need(doc is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null}&&
                doc.ObjectId==Owner&&doc.LegalIdentity?.AgreementId is null&&lease.Cursor.ProtocolEpoch==GenuineEpoch&&JournalCount(cs,nonce)==0,"pristine exact native owner required");
            GenuineCatalog CatalogRow(long id,string nameHash,string unitHash)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("SELECT name,unit,[key] FROM dbo.catalog_items WHERE id=@id",conn);
                cmd.Parameters.AddWithValue("@id",id);using var r=cmd.ExecuteReader();Need(r.Read(),"expected actual catalog row missing");
                var name=r.GetString(0);var unit=r.GetString(1);
                Need(Hash(name)==nameHash&&Hash(unit)==unitHash&&r.GetString(2)==Catalog.Key(name,unit)&&!r.Read(),"exact genuine fixture catalog changed");
                return new(id,name,unit);
            }
            var a=CatalogRow(2,"9242689408BAEF150D9FE81F83B7C39BD54E2A48A1F14D4A3E09A987F667FD3F",UnitHash);
            var b=CatalogRow(4,"4A627C944EAB6AC6150FBED6AF813882D423C9E9B89F70A54AE44FC525917E4C","CD63EE95411DBBEE9AB9C622620FCC09292D0702ADA8C233076322F985C4AE78");
            var add=CatalogRow(1,AppendNameHash,UnitHash);_=ReadMixedCatalog(cs,nonce);
            var child=GenuineFamilyRequested?CatalogRow(3,"FF8A7353E384592A6785BE81870A0923D461064FB6C1CC7B701FC1FE74FF5581","D76B0763BBFD9C5084F6D70FF8769C4F557E35F283414D52291C9DBDA35016F0"):null;
            int initialCount=GenuineFamilyRequested?3:2;
            var baseline=ReadImage(cs,nonce);
            Need(baseline.Keys.Where(k=>k.Item1=="p").Select(k=>k.Item2).Distinct().Count()==47&&
                baseline.Keys.Where(k=>k.Item1=="s").Select(k=>k.Item2).Distinct().Count()==20&&
                !baseline.Any(p=>p.Key.Item1=="s"&&p.Key.Item3=="name"&&p.Value.MatchesNative(GenuineSection)),"first import source section already exists");
            (string Path,string Fingerprint,ExcelImportBlock Block) Workbook(bool second)
            {
                string path=Path.Combine(GenuineDirectory,second?"repeated-reviewed.xlsx":"original-import.xlsx");Need(!File.Exists(path),"existing evidence workbook; never overwrite");
                using var book=new XLWorkbook();var sheet=book.AddWorksheet("A1983 actual import");
                var headers=new[]{"№","Наименование","Ед.","Кол-во","Цена закупки","Сумма закупки","Цена розничная","Всего"};
                for(int i=0;i<headers.Length;i++)sheet.Cell(1,i+1).Value=headers[i];sheet.Cell(2,2).Value=GenuineSection;
                void Row(int row,GenuineCatalog item,int qty,int price,int purchase,bool directChild=false)
                {
                    sheet.Cell(row,2).Value=item.Name;sheet.Cell(row,3).Value=item.Unit;sheet.Cell(row,4).Value=qty;
                    sheet.Cell(row,5).Value=purchase;sheet.Cell(row,6).Value=qty*purchase;
                    if(!directChild){sheet.Cell(row,7).Value=price;sheet.Cell(row,8).Value=qty*price;}
                }
                if(child is not null)
                {
                    Row(3,b,second?2:1,1,1);Row(4,a,1,1,1);Row(5,child,1,0,1,directChild:true);
                    if(second)Row(6,add,3,0,2,directChild:true);
                    sheet.Cell(second?7:6,2).Value="Итого";sheet.Cell(second?7:6,8).Value=second?3:2;
                }
                else
                {
                    Row(3,a,1,1,1);Row(4,b,second?2:1,1,1);if(second)Row(5,add,3,4,2);
                    sheet.Cell(second?6:5,2).Value="Итого";sheet.Cell(second?6:5,8).Value=second?15:2;
                }
                book.SaveAs(path);
                var(fingerprint,parsed)=ExcelWorkbookReader.ReadWithFingerprint(path,default);var block=parsed.Blocks.Single();var rows=ExcelExistingUpdatePlan.Flatten([block]);
                Need(block.Ok&&!block.HasUnusableFormulaCache&&rows.Count==initialCount+(second?1:0)&&rows.All(r=>r.SectionPath==GenuineSection),"exact genuine parsed workbook differs");
                if(child is not null)
                    Need(rows[0] is {SourceRow:3,ParentOrdinal:null}&&rows[0].Name==b.Name&&rows[0].Unit==b.Unit&&rows[0].Quantity==(second?2m:1m)&&
                        rows[1] is {SourceRow:4,ParentOrdinal:null,Quantity:1m,Price:1m,PurchasePrice:1m}&&rows[1].Name==a.Name&&rows[1].Unit==a.Unit&&
                        rows[2] is {SourceRow:5,Quantity:1m,Price:0m,PurchasePrice:1m}&&rows[2].Name==child.Name&&rows[2].Unit==child.Unit&&rows[2].ParentOrdinal==rows[1].Ordinal&&
                        (!second||rows[3] is {SourceRow:6,Quantity:3m,Price:0m,PurchasePrice:2m}&&rows[3].Name==add.Name&&rows[3].Unit==add.Unit&&rows[3].ParentOrdinal==rows[1].Ordinal),"actual workbook did not produce the exact direct family");
                else Need(rows.All(r=>r.ParentOrdinal is null)&&rows[0].SourceRow==3&&rows[0].Name==a.Name&&rows[0].Unit==a.Unit&&rows[0].Quantity==1m&&
                    rows[1].SourceRow==4&&rows[1].Name==b.Name&&rows[1].Unit==b.Unit&&rows[1].Quantity==(second?2m:1m)&&
                    (!second||rows[2].SourceRow==5&&rows[2].Name==add.Name&&rows[2].Unit==add.Unit&&rows[2].Quantity==3m),"exact genuine parsed ordinary workbook differs");
                return(path,fingerprint,block);
            }
            var initialFile=Workbook(false);var repeatFile=Workbook(true);Need(initialFile.Fingerprint!=repeatFile.Fingerprint,"repeat workbook must differ");
            // File fingerprints are recorded from the parser, not installed as
            // fake native provenance. Keep both workbooks on the test D drive.
            using(var attempt=new FileStream(marker,FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(attempt,new{GenuineDatabase,GenuineGuid,GenuineDeployment,GenuineEpoch,Initial=initialFile.Fingerprint,Repeat=repeatFile.Fingerprint,StartedUtc=DateTime.UtcNow});
            string profile=Path.Combine(GenuineDirectory,"wpf-private-profile");Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;TableColumnMenu.TestProfileDirectory=profile;
            app=Program.CreateApplication();GridEditInteraction.Install();window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation();window.Show();Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"genuine runtime workspace"),"workspace startup failed");
            window.RetentionOpen(Document);var host=Named<ContentControl>(window,"PageHost");Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&Member(p,"_estimate") is EstimateDocument d&&d.ContractId==Document,"actual ordinary KP ready");
            var page=(EstimateView)host.Content;var session=Field<Guid>(page,"_scopedSession");uint thread=GetCurrentThreadId();
            bool Idle()=>page.CanTransferDocument&&!page.HasUnsettledCacheWrites&&!page.HasCellRecovery&&Member(page,"_serverConflict") is false&&window.IsCurrentEstimatePage(Document,Owner,page);
            EstimateDocument Shown()=>(EstimateDocument)Member(page,"_estimate")!;
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string key)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Member(page,key)!).ToArray();
            Need(Idle()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&Member(page,"_scopedFeedKinds") is IReadOnlySet<string> kinds&&
                kinds.Contains(SqlExcelAppendCommand.FixtureKind)&&kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind),"exact protected ordinary import/input capability unavailable");
            MenuItem Menu(Func<string,bool> matches)
            {
                Click(Named<Button>(page,"MoreActionsButton"));var menu=Field<ContextMenu>(page,"_documentActionsMenu");
                var item=menu.Items.OfType<MenuItem>().Single(i=>i.Header is string title&&matches(title));Need(menu.IsOpen&&item.IsEnabled,"actual standard menu unavailable");return item;
            }
            bool ChooseExactFile(string title,string path)
            {
                var hwnd=new WindowInteropHelper(window).Handle;
                var candidates=NativeWindows(thread,hwnd).Where(h=>WindowIdentity(h)==("#32770",title)&&
                    (Owned(h,hwnd)||GetWindowThreadProcessId(h,out _)==thread)).ToArray();
                Need(candidates.Length<=1,"ambiguous exact application picker");if(candidates.Length==0)return false;
                var dialog=candidates[0];var input=FileNameInput(dialog,Owned(dialog,hwnd)&&GetWindowThreadProcessId(dialog,out _)==thread,out _);
                if(input==0)return false;Need(SetWindowText(input,path)&&PostMessage(dialog,0x111,1,0),"identified actual own file picker but failed exact file submit");return true;
            }
            void Drive(string label,Action open,Func<bool> done,Action poll)
            {
                Console.WriteLine("EXCEL_GENUINE_PHASE "+label);Console.Out.Flush();
                using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("EXCEL_GENUINE timeout "+label+"; inspect exact native journal; never retry");Environment.Exit(1);},null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                timer.Tick+=(_,_)=>{try{poll();}catch(Exception ex){timer.Stop();Console.Error.WriteLine(ex);Environment.Exit(1);}};
                timer.Start();try{open();Program.PumpUntil(done,label);}finally{timer.Stop();}
            }
            var seen=new HashSet<Guid>();
            (Guid Operation,Guid Owner,byte[] Hash,byte[] Receipt,byte[]? Generated) NextJournal(int count)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations",conn);using var r=cmd.ExecuteReader();
                var records=new List<(Guid Operation,Guid Owner,byte[] Hash,byte[] Receipt,byte[]? Generated)>();while(r.Read())
                {
                    Need(r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5),"native receipt is not confirmed applied");
                    records.Add((r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),(byte[])r.GetValue(5),r.IsDBNull(6)?null:(byte[])r.GetValue(6)));
                }
                Need(records.Count==count&&records.Count(x=>!seen.Contains(x.Operation))==1,"exact one new journal receipt required");var found=records.Single(x=>!seen.Contains(x.Operation));
                Need(found.Owner==session&&seen.Add(found.Operation),"foreign or repeated receipt");return found;
            }
            SqlWriteExecutionResult Decode(SqlWriteIntent intent,(Guid Operation,Guid Owner,byte[] Hash,byte[] Receipt,byte[]? Generated) durable)
            {
                Need(intent.OperationId==durable.Operation&&intent.ClientSessionId==session&&intent.ProtocolEpoch==GenuineEpoch&&
                    durable.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),"durable exact typed request hash differs");
                var decoded=SqlWriteReceiptCodec.Decode(durable.Receipt,intent);
                var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,decoded.Changes){GeneratedIdentity=durable.Generated});
                Need(SqlWriteReceipt.IsConfirmed(session,intent,result),"actual native intent receipt not confirmed");return result;
            }
            SqlWriteExecutionResult HistoryReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int count)
            {
                var result=Decode(step.Command.Intent,NextJournal(count));
                Need(SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&result.Receipt!.Changes.SequenceEqual(step.Result.Receipt!.Changes)&&
                    (result.Receipt.GeneratedIdentity is null?step.Result.Receipt.GeneratedIdentity is null:
                     step.Result.Receipt.GeneratedIdentity is {} artifact&&artifact.SequenceEqual(result.Receipt.GeneratedIdentity)),"displayed own receipt differs from actual journal");return result;
            }
            int firstStage=0;ExcelAppendPreviewDialog? appendPreview=null;SqlExcelAppendCommand.Original? importOriginal=null;
            var firstItem=Menu(t=>t is "Проверить и загрузить строки из Excel…" or "Загрузить строки из файла Excel…");
            Drive("actual first workbook import",()=>firstItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),()=>firstStage==3&&Idle()&&Shown().PositionsInOrder.Count==47+initialCount,()=>
            {
                if(firstStage==0&&ChooseExactFile(InitialPicker,initialFile.Path)){firstStage=1;return;}
                if(firstStage==1)
                {
                    appendPreview=Application.Current.Windows.OfType<ExcelAppendPreviewDialog>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,window));if(appendPreview is null)return;
                    importOriginal=Member(page,"_scopedExcelAppendOriginal") as SqlExcelAppendCommand.Original;
                    var selected=appendPreview.SelectedBlocks;Need(importOriginal is not null&&selected.Count==1&&selected[0].PositionCount==initialCount&&selected[0].Sections.Single().Name==GenuineSection&&JournalCount(cs,nonce)==0,"actual first import preview/owner differs");
                    firstStage=2;appendPreview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Visuals<Button>(appendPreview).Single(x=>Equals(x.Content,"Добавить разделы")))));return;
                }
                if(firstStage==2&&appendPreview is not null&&ApproveText(thread,appendPreview,"Подтверждение импорта",text=>text.Contains("Будут добавлены новые разделы и позиции, без замены существующих.",StringComparison.Ordinal))){firstStage=3;}
            });
            var firstJournal=NextJournal(1);var importCommand=SqlExcelAppendCommand.CreateOwnedSchema32(nonce,importOriginal!,initialFile.Path,[initialFile.Block],firstJournal.Operation,session);
            var initialReceipt=Decode(importCommand.Intent,firstJournal);Need(initialReceipt.Receipt!.GeneratedIdentity is not null&&!importCommand.SupportsOwnHistory,"first original import protected graph/history differs");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                var actual=importCommand.ReadReceiptValues(conn,tx,default);Need(importCommand.Intent.Changes.All(c=>actual.TryGetValue(c.Target,out var value)&&value.Equals(c.Desired)),"first actual workbook durable graph differs");tx.Commit();
            }
            var imported=ReadImage(cs,nonce);Need(baseline.All(x=>imported.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"initial import changed previously existing native rows");
            var added=imported.Keys.Where(k=>!baseline.ContainsKey(k)).ToArray();var roots=added.Where(k=>k.Item1=="p").Select(k=>k.Item2).Distinct().ToArray();
            var sections=added.Where(k=>k.Item1=="s").Select(k=>k.Item2).Distinct().ToArray();Need(roots.Length==initialCount&&sections.Length==1&&added.All(k=>k.Item1 is "p" or "s"),"first import exact native additions differ");long system=sections.Single();
            long Imported(GenuineCatalog item,int sourceRow,long? parent=null)
            {
                var id=roots.Single(id=>imported[("p",id,"name")].MatchesNative(item.Name));object? V(string f)=>imported[("p",id,f)].Value;
                var raw=(string)V("extra_json")!;var provenance=JsonNode.Parse(raw)!;
                Need(Convert.ToInt64(V("system_id"))==system&&Convert.ToInt64(V("catalog_item_id"))==item.Id&&Convert.ToInt32(V("source_row"))==sourceRow&&(parent.HasValue?Convert.ToInt64(V("parent_id"))==parent.Value:V("parent_id") is null)&&
                    ExcelSourceIdentity.Valid(raw)&&ExcelSourceIdentity.FirstName(raw)==item.Name&&provenance["excel_imported_qty"]?.GetValue<string>()=="1"&&Equals(V("qty"),1d),"first actual workbook did not produce native provenance");return id;
            }
            if(child is not null)
            {
                long familyIndependentId=Imported(b,3),familyParentId=Imported(a,4),familyChildId=Imported(child,5,familyParentId);
                Need(History("_scopedUndo").Length==0&&Convert.ToInt64(imported[("p",familyParentId,"qa_links")].Value)==1&&
                    imported[("p",familyChildId,"price")].MatchesNative(0d)&&imported[("p",familyParentId,"price")].MatchesNative(1d),"actual original direct-family topology differs");
                Console.WriteLine($"EXCEL_GENUINE_FAMILY_FIRST journal=1 section={system} independent={familyIndependentId} parent={familyParentId} child={familyChildId} actual_original_provenance=true");
                var familyExtra=(string)imported[("p",familyIndependentId,"extra_json")].Value!;var familyNewExtra=ExcelSourceIdentity.Applied(familyExtra,b.Name,2m);
                int familyStage=0;bool explicitlyReviewed=false;ExcelExistingUpdatePreviewWindow? familyPreview=null;string? familyDescription=null;
                Window? familyRootDialog=null,familyChildDialog=null;ExcelExistingUpdatePlan.ScopedMappingRow? familyReviewRow=null;ExcelExistingUpdatePlan.ScopedMappingOffer? familyChildOffer=null;
                SqlServerExcelExistingUpdate.ScopedSpecificationPreview? beforeReview=null;ExcelImportBlock? familyReviewBlock=null;
                Button ReviewButton(Window dialog,string label)=>Visuals<Button>(dialog).Single(x=>Equals(x.Content,label));
                string DialogText(Window dialog)=>string.Join("\n",Visuals<TextBlock>(dialog).Select(x=>x.Text));
                var familyItem=Menu(t=>t=="Сравнить КП со спецификацией Excel…");
                Drive("actual repeated direct-child family review and independent qty",()=>familyItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),()=>familyStage==9&&Idle()&&History("_scopedUndo").Length==1,()=>
                {
                    if(familyStage==0&&Member(page,"_specificationUpdateOpening") is true&&ChooseExactFile(PickerTitle,repeatFile.Path)){familyStage=1;return;}
                    if(familyStage==1)
                    {
                        familyPreview=Application.Current.Windows.OfType<ExcelExistingUpdatePreviewWindow>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,window));if(familyPreview is null)return;
                        familyStage=2;Click(Field<Button>(familyPreview,"_compare"));return;
                    }
                    if(familyStage==2&&familyPreview is not null&&!Field<bool>(familyPreview,"_busy")&&Member(familyPreview,"_scopedResult") is SqlServerExcelExistingUpdate.ScopedSpecificationPreview familyComparison)
                    {
                        if(!explicitlyReviewed&&familyComparison.Mapping is { } mapping)
                        {
                            Need(familyComparison is {ApplyEvidence:null,NewSection:null}&&mapping.Rows.Count==1&&JournalCount(cs,nonce)==1,"unreviewed genuine family would mutate or has more unresolved rows");
                            beforeReview=familyComparison;familyReviewRow=mapping.Rows.Single();var actualParent=familyReviewRow.Candidates.Single(c=>c.Id==familyParentId);
                            familyChildOffer=familyReviewRow.FamilyReviewFor(actualParent.Id);
                            Need(familyReviewRow.Source is {SourceRow:4}&&actualParent.SystemId==system&&actualParent.OrdinaryFamilyChildCount==1&&familyChildOffer is {AllowsNewChildren:true,Rows.Count:2}&&
                                familyChildOffer.RequiredNativeChildren!.SequenceEqual(new[]{familyChildId})&&familyChildOffer.Rows[0].Source.SourceRow==5&&familyChildOffer.Rows[1].Source.SourceRow==6&&
                                familyChildOffer.Rows[0].Candidates.Any(c=>c.Id==familyChildId)&&Member(Field<ComboBox>(familyPreview,"_blocks").SelectedItem,"Block") is ExcelImportBlock,
                                "actual imported root/child and exact new direct component offer missing; no DML");
                            familyReviewBlock=(ExcelImportBlock)Member(Field<ComboBox>(familyPreview,"_blocks").SelectedItem,"Block")!;
                            Field<DataGrid>(familyPreview,"_grid").SelectedItem=familyComparison.Differences.Single(d=>d.Source==familyReviewRow.Source);
                            Need(Field<Button>(familyPreview,"_resolve").IsEnabled&&!Field<Button>(familyPreview,"_confirm").IsEnabled,"manual review not required before Apply");
                            familyStage=3;familyPreview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Field<Button>(familyPreview,"_resolve"))));return;
                        }
                        var familyPacket=familyComparison.NewSection;Need(familyComparison.Mapping is null&&familyComparison.ApplyEvidence is null&&familyPacket is {SupportsOwnHistory:true,AddsExistingRoot:true,SectionRows:1,ComponentRows:1,ChangedQuantities:1,UnchangedRows:2,NewCatalogNotice:""}&&familyPacket.KeepsReceivingParent(familyParentId),"genuine complete retained-family/qty/new-child packet refused; no DML: "+familyComparison.ApplyUnavailableReason);
                        var familyRows=familyComparison.Differences.Where(x=>x.Source is not null).OrderBy(x=>x.Source!.SourceRow).ToArray();
                        Need(familyRows.Length==4&&familyRows[0] is {Kind:ExcelExistingChangeKind.Changed,Source:{SourceRow:3,Quantity:2m}}&&familyRows[0].Existing?.Id==familyIndependentId&&familyPacket.ChangesQuantity(familyRows[0].Source!.Ordinal)&&
                            familyRows[1].Existing?.Id==familyParentId&&familyRows[1].Source!.SourceRow==4&&familyRows[1].Existing!.Quantity==1m&&familyRows[1].Existing.Price==1m&&
                            familyRows[2].Existing?.Id==familyChildId&&familyRows[2].Source!.SourceRow==5&&familyRows[2].Existing!.Quantity==1m&&familyRows[2].Existing.ParentId==familyParentId&&
                            familyRows[3] is {Kind:ExcelExistingChangeKind.Added,Existing:null,Source:{SourceRow:6,Quantity:3m,Price:0m,PurchasePrice:2m,ParentOrdinal:not null}}&&familyRows[3].Source!.Name==add.Name&&
                            familyRows[3].Source.ParentOrdinal==familyRows[1].Source!.Ordinal&&familyPacket.AddsToExistingSection(GenuineSection)&&
                            familyPacket.Intent.Changes.Count==3&&familyPacket.Intent.Changes.All(c=>c.Target.Entity!=SqlWriteEntity.Position||c.Target.Id==familyIndependentId)&&
                            familyPacket.Intent.Changes.Any(c=>c.Target.Id==familyIndependentId&&c.Target.Field=="qty"&&c.Expected.MatchesNative(1d)&&c.Desired.MatchesNative(2d))&&
                            familyPacket.Intent.Changes.Any(c=>c.Target.Id==familyIndependentId&&c.Target.Field=="extra_json"&&c.Expected.MatchesNative(familyExtra)&&c.Desired.MatchesNative(familyNewExtra))&&
                            Field<DataGrid>(familyPreview,"_grid").IsReadOnly&&Field<Button>(familyPreview,"_confirm").IsEnabled&&JournalCount(cs,nonce)==1,
                            "genuine reviewed family native order/retained rows or own exact quantity packet differs");
                        familyDescription=familyPacket.SectionDescription;familyStage=8;familyPreview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Field<Button>(familyPreview,"_confirm"))));return;
                    }
                    if(familyStage==3&&familyPreview is not null)
                    {
                        familyRootDialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,familyPreview)&&w.Title==RootReviewTitle);if(familyRootDialog is null)return;
                        var choices=Visuals<ListBox>(familyRootDialog).Single();var accept=ReviewButton(familyRootDialog,"Подтвердить выбор");
                        Need(choices.SelectedIndex==-1&&!accept.IsEnabled&&DialogText(familyRootDialog).Contains(SqlServerExcelExistingUpdate.ReviewSourceText(familyReviewBlock,familyReviewRow!.Source),StringComparison.Ordinal),"genuine parent choice must not be preselected");
                        choices.SelectedIndex=choices.Items.Cast<object>().Select((o,i)=>(Row:Member(o,"Row") as ExcelExistingDbRow,Index:i)).Single(c=>c.Row?.Id==familyParentId).Index;
                        Need(accept.IsEnabled,"genuine parent choice did not enable review");familyStage=4;familyRootDialog.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(accept)));return;
                    }
                    if(familyStage==4&&familyRootDialog is not null)
                    {
                        familyChildDialog=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,familyRootDialog)&&w.Title==ChildReviewTitle);if(familyChildDialog is null)return;
                        var selectors=Visuals<ComboBox>(familyChildDialog).ToArray();var accept=ReviewButton(familyChildDialog,"Подтвердить комплектующие");Need(selectors.Length==2&&selectors.All(c=>c.SelectedIndex==-1)&&!accept.IsEnabled,"incomplete direct-family review accepted");
                        for(int i=0;i<2;i++)
                        {
                            Need(DialogText(familyChildDialog).Contains(SqlServerExcelExistingUpdate.ReviewSourceText(familyReviewBlock,familyChildOffer!.Rows[i].Source),StringComparison.Ordinal),"actual exact component source missing");
                            var options=selectors[i].Items.Cast<object>().Select((o,index)=>(Row:Member(o,"Row") as ExcelExistingDbRow,New:Member(o,"NewChild") is true,Index:index)).ToArray();
                            selectors[i].SelectedIndex=options.Single(c=>i==0?c.Row?.Id==familyChildId:c.New&&c.Row is null).Index;Need(accept.IsEnabled==(i==1),"review accepted incomplete child choices or refused complete choice");
                        }
                        familyStage=5;familyChildDialog.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(accept)));return;
                    }
                    if(familyStage==5&&familyRootDialog is not null)
                    {
                        var p=familyReviewRow!.Candidates.Single(c=>c.Id==familyParentId);var existingChild=familyChildOffer!.Rows[0].Candidates.Single(c=>c.Id==familyChildId);
                        if(ApproveText(thread,familyRootDialog,ManualReviewTitle,body=>body.Contains(SqlServerExcelExistingUpdate.ReviewSourceText(familyReviewBlock,familyReviewRow.Source),StringComparison.Ordinal)&&body.Contains(SqlServerExcelExistingUpdate.ReviewNativeText(p),StringComparison.Ordinal)&&
                            body.Contains(SqlServerExcelExistingUpdate.ReviewSourceText(familyReviewBlock,familyChildOffer.Rows[0].Source)+" → "+SqlServerExcelExistingUpdate.ReviewNativeText(existingChild),StringComparison.Ordinal)&&
                            body.Contains(SqlServerExcelExistingUpdate.ReviewSourceText(familyReviewBlock,familyChildOffer.Rows[1].Source)+" → добавить новую комплектующую",StringComparison.Ordinal)))familyStage=6;
                        return;
                    }
                    if(familyStage==6&&familyPreview is not null&&familyRootDialog is {IsVisible:false})
                    {
                        Need(!ReferenceEquals(Member(familyPreview,"_scopedResult"),beforeReview)&&JournalCount(cs,nonce)==1,"manual genuine review did not return fresh comparison with no DML");explicitlyReviewed=true;familyStage=2;return;
                    }
                    if(familyStage==8&&familyPreview is not null&&Approve(thread,familyPreview,familyDescription)){familyStage=9;return;}
                });
                long familyGenerated=0,familyAudit=0;string? familyDigest=null,familyGraph=null;
                void FamilyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int count,bool changed)
                {
                    var result=HistoryReceipt(step,count);Need(step.Command.Adapter is SqlExcelAppendCommand {SupportsOwnHistory:true,AddsExistingRoot:true,SectionRows:1,ComponentRows:1,ChangedQuantities:1,UnchangedRows:2} cmd&&cmd.RemovesSection!=changed&&cmd.KeepsReceivingParent(familyParentId)&&result.Receipt!.GeneratedIdentity is not null,"wrong protected family packet direction or generated receipt");
                    var proof=SqlExcelAppendCommand.UnpackSection(result.Receipt!.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(step.Command.Intent),nonce,2,[1],independentOrders:true);
                    Need(proof.Ids.Length==2&&proof.Ids[0]==system&&!imported.Keys.Any(k=>k.Item1=="p"&&k.Item2==proof.Ids[1]),"new direct child belongs to an old row");long id=proof.Ids[1];
                    if(changed){Need(id!=familyGenerated,"Redo reused old native child ID");familyGenerated=id;familyGraph=proof.Graph;}else Need(id==familyGenerated&&proof.Graph==familyGraph,"Undo did not reverse exact generated child graph");
                    if(familyAudit==0){familyAudit=proof.Audit;familyDigest=proof.AuditDigest;}Need(familyAudit==proof.Audit&&familyDigest==proof.AuditDigest,"own imported audit proof changed");
                    var expected=new Dictionary<(string Table,long Id,string Field),SqlWriteValue>(imported);
                    if(changed){expected[("p",familyIndependentId,"qty")]=SqlWriteValue.From(2d);expected[("p",familyIndependentId,"extra_json")]=SqlWriteValue.From(familyNewExtra);expected[("p",familyParentId,"qa_links")]=SqlWriteValue.From(2L);}
                    var actual=ReadImage(cs,nonce);Need(expected.All(x=>actual.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"retained native parent/child, prior provenance or unrelated native field changed");
                    var unexpected=actual.Keys.Where(k=>!expected.ContainsKey(k)).ToArray();Need(changed?unexpected.Length>0&&unexpected.All(k=>k.Item1=="p"&&k.Item2==id):unexpected.Length==0,"unexpected added or remaining native rows");
                    if(changed)
                    {
                        object? V(string f)=>actual[("p",id,f)].Value;var provenance=JsonNode.Parse((string)V("extra_json")!)!;
                        Need(Convert.ToInt64(V("system_id"))==system&&Convert.ToInt64(V("parent_id"))==familyParentId&&Convert.ToInt64(V("catalog_item_id"))==add.Id&&Convert.ToInt32(V("source_row"))==6&&Convert.ToInt32(V("order"))==proof.Order&&
                            Equals(V("name"),add.Name)&&Equals(V("unit"),add.Unit)&&Equals(V("qty"),3d)&&Equals(V("price"),0d)&&Equals(V("purchase_price"),2d)&&
                            new[]{"qa_proc","qa_links","qa_acts","qa_movements","qa_shipments"}.All(f=>Convert.ToInt64(V(f))==0)&&provenance["excel_source_sha256"]?.GetValue<string>()==repeatFile.Fingerprint&&
                            ExcelSourceIdentity.FirstName((string)V("extra_json")!)==add.Name&&provenance["excel_imported_qty"]?.GetValue<string>()=="3","new native genuine direct child/provenance differs");
                    }
                    Need(Shown().PositionsInOrder.Single(p=>p.Id==familyChildId).ParentPositionId==familyParentId&&Shown().PositionsInOrder.Single(p=>p.Id==familyParentId).Qty==1m&&
                        Shown().PositionsInOrder.Single(p=>p.Id==familyIndependentId).Qty==(changed?2m:1m)&&Shown().PositionsInOrder.Any(p=>p.Id==id&&p.ParentPositionId==familyParentId)==changed&&ReadMixedCatalog(cs,nonce)==(add.Name,add.Unit),"actual mounted direct family and independent qty differs");
                    Console.WriteLine($"EXCEL_GENUINE_FAMILY_FRAME journal={count} changed={changed} parent={familyParentId} retained_child={familyChildId} generated_child={id} native_family_exact=true");
                }
                FamilyReceipt(History("_scopedUndo").Single(),2,true);
                Click(Named<Button>(page,"UndoButton"));Program.PumpUntil(()=>Idle()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==1,"own direct family Undo");FamilyReceipt(History("_scopedRedo").Single(),3,false);
                Click(Named<Button>(page,"RedoButton"));Program.PumpUntil(()=>Idle()&&History("_scopedUndo").Length==1&&History("_scopedRedo").Length==0,"own direct family Redo");FamilyReceipt(History("_scopedUndo").Single(),4,true);
                Console.WriteLine($"EXCEL_GENUINE_FAMILY_RESULT first_actual_import=true genuine_retained_family=true explicit_manual_mapping={explicitlyReviewed} explicit_packet_confirmation=true mixed_qty_new_direct_child=true own_undo_redo=true journal=4 native_retained_family_unchanged=true");return 0;
            }
            long local=Imported(a,3),independent=Imported(b,4);Need(History("_scopedUndo").Length==0,"ordinary first append unexpectedly owns old history");
            Console.WriteLine($"EXCEL_GENUINE_FIRST_IMPORT journal=1 section={system} local={local} independent={independent} parsed_sha256={initialFile.Fingerprint} actual_native_provenance=true");
            var grid=Named<DataGrid>(page,"EstimateGrid");Program.PumpUntil(()=>grid.Items.OfType<EditableEstimateRow>().Any(r=>r.Id==local),"imported local formula row mounted");
            var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==local);var col=grid.Columns.Single(c=>c.SortMemberPath=="qty");
            var editor=ScopedEnterHarness.Begin(grid,row,col)??throw new InvalidOperationException("actual imported quantity editor refused");editor.Text="=1+1";ScopedEnterHarness.Enter(grid);
            Program.PumpUntil(()=>Idle()&&History("_scopedUndo").Length==1&&Shown().PositionsInOrder.Single(p=>p.Id==local).Qty==2m,"protected own arithmetic cell receipt");
            var formulaStep=History("_scopedUndo").Single();HistoryReceipt(formulaStep,2);
            var localBasis=ReadImage(cs,nonce);var formula=(string)localBasis[("p",local,"formulas")].Value!;var formulaMap=JsonNode.Parse(formula)!.AsObject();
            Need(formulaMap.Count==1&&formulaMap["qty"]?.GetValue<string>()=="=1+1"&&localBasis[("p",local,"qty")].MatchesNative(2d)&&
                SqlSystemCopyCommand.CopyFormulaValuesMatch(formula,true,2d,1d,1d)&&localBasis.Count==imported.Count&&
                imported.All(x=>x.Key==("p",local,"qty")||x.Key==("p",local,"formulas")||localBasis.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"protected local arithmetic changed original provenance or unrelated native fields");
            var originalExtra=(string)localBasis[("p",independent,"extra_json")].Value!;var newExtra=ExcelSourceIdentity.Applied(originalExtra,b.Name,2m);
            Console.WriteLine($"EXCEL_GENUINE_LOCAL_FORMULA journal=2 native_id={local} formula={formula} local_qty=2 original_imported_qty=1 exact_provenance=true");
            int compareStage=0;ExcelExistingUpdatePreviewWindow? preview=null;string? description=null;
            var compareItem=Menu(t=>t=="Сравнить КП со спецификацией Excel…");
            Drive("actual repeat review retain local arithmetic and append",()=>compareItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),()=>compareStage==3&&Idle()&&History("_scopedUndo").Length==2,()=>
            {
                if(compareStage==0&&Member(page,"_specificationUpdateOpening") is true&&ChooseExactFile(PickerTitle,repeatFile.Path)){compareStage=1;return;}
                if(compareStage==1)
                {
                    preview=Application.Current.Windows.OfType<ExcelExistingUpdatePreviewWindow>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,window));if(preview is null)return;
                    compareStage=2;Click(Field<Button>(preview,"_compare"));return;
                }
                if(compareStage==2&&preview is not null&&!Field<bool>(preview,"_busy")&&Member(preview,"_scopedResult") is SqlServerExcelExistingUpdate.ScopedSpecificationPreview comparison)
                {
                    var packet=comparison.NewSection;Need(comparison.Mapping is null&&comparison.ApplyEvidence is null&&packet is {SupportsOwnHistory:true,AddsExistingRoot:true,SectionRows:1,ChangedQuantities:1,UnchangedRows:1},"actual complete typed retained/append packet refused: "+comparison.ApplyUnavailableReason);
                    var sources=comparison.Differences.Where(x=>x.Source is not null).ToArray();Need(sources.Length==3,"repeated workbook native source rows differ");
                    var retained=sources.Single(x=>x.Existing?.Id==local);var quantity=sources.Single(x=>x.Existing?.Id==independent);var appended=sources.Single(x=>x.Existing is null);
                    Need(ExcelExistingUpdatePlan.IsExactOrdinaryPreservedSource(retained)&&retained.Existing!.Formulas==formula&&retained.Existing.Quantity==2m&&retained.Source!.Quantity==1m&&retained.Action==ExcelExistingAction.Skip&&
                        quantity.Source!.Quantity==2m&&appended.Source!.Name==add.Name&&appended.Source.Quantity==3m&&packet!.AddsToExistingSection(GenuineSection)&&
                        packet.Intent.Changes.Count==3&&packet.Intent.Changes.All(c=>c.Target.Entity!=SqlWriteEntity.Position||c.Target.Id==independent)&&
                        packet.Intent.Changes.Any(c=>c.Target.Id==independent&&c.Target.Field=="qty"&&c.Expected.MatchesNative(1d)&&c.Desired.MatchesNative(2d))&&
                        packet.Intent.Changes.Any(c=>c.Target.Id==independent&&c.Target.Field=="extra_json"&&c.Expected.MatchesNative(originalExtra)&&c.Desired.MatchesNative(newExtra))&&
                        Field<DataGrid>(preview,"_grid").IsReadOnly&&Field<Button>(preview,"_confirm").IsEnabled&&JournalCount(cs,nonce)==2,"local formula/source quantity not explicitly retained or packet modified unintended target");
                    description=packet.SectionDescription;compareStage=4;preview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Field<Button>(preview,"_confirm"))));return;
                }
                if(compareStage==4&&preview is not null&&Approve(thread,preview,description)){compareStage=3;}
            });
            long generated=0,audit=0;string? graph=null,auditDigest=null;
            void CheckMixed((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int count,bool changed)
            {
                var result=HistoryReceipt(step,count);Need(step.Command.Adapter is SqlExcelAppendCommand {SupportsOwnHistory:true,AddsExistingRoot:true,SectionRows:1,ChangedQuantities:1,UnchangedRows:1} cmd&&cmd.RemovesSection!=changed&&
                    result.Receipt!.GeneratedIdentity is not null,"wrong protected repeated packet direction/artifact");
                var proof=SqlExcelAppendCommand.UnpackSection(result.Receipt!.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(step.Command.Intent),nonce,2,[1],independentOrders:true);
                Need(proof.Ids.Length==2&&proof.Ids[0]==system&&!localBasis.Keys.Any(k=>k.Item1=="p"&&k.Item2==proof.Ids[1]),"repeated import generated ID belongs to existing native row");
                long id=proof.Ids[1];if(changed){Need(id!=generated,"Redo resurrected previous native ID");generated=id;graph=proof.Graph;}else Need(id==generated&&proof.Graph==graph,"Undo did not reverse exact generated graph");
                if(audit==0){audit=proof.Audit;auditDigest=proof.AuditDigest;}Need(audit==proof.Audit&&auditDigest==proof.AuditDigest,"own imported audit proof changed");
                var expected=new Dictionary<(string Table,long Id,string Field),SqlWriteValue>(localBasis);
                if(changed){expected[("p",independent,"qty")]=SqlWriteValue.From(2d);expected[("p",independent,"extra_json")]=SqlWriteValue.From(newExtra);}
                var actual=ReadImage(cs,nonce);Need(expected.All(x=>actual.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"retained formula, original provenance or unrelated native field changed");
                var extra=actual.Keys.Where(k=>!expected.ContainsKey(k)).ToArray();Need(changed?extra.Length>0&&extra.All(k=>k.Item1=="p"&&k.Item2==id):extra.Length==0,"unexpected added or remaining native rows");
                if(changed)
                {
                    object? V(string f)=>actual[("p",id,f)].Value;var provenance=JsonNode.Parse((string)V("extra_json")!)!;
                    Need(Convert.ToInt64(V("system_id"))==system&&Convert.ToInt64(V("catalog_item_id"))==add.Id&&Convert.ToInt32(V("source_row"))==5&&Convert.ToInt32(V("order"))==proof.Order&&
                        Equals(V("name"),add.Name)&&Equals(V("unit"),add.Unit)&&Equals(V("qty"),3d)&&Equals(V("price"),4d)&&Equals(V("purchase_price"),2d)&&V("parent_id") is null&&
                        provenance["excel_source_sha256"]?.GetValue<string>()==repeatFile.Fingerprint&&ExcelSourceIdentity.FirstName((string)V("extra_json")!)==add.Name&&provenance["excel_imported_qty"]?.GetValue<string>()=="3","new native reviewed workbook row provenance differs");
                }
                Need(Shown().PositionsInOrder.Single(p=>p.Id==local).Qty==2m&&Shown().PositionsInOrder.Single(p=>p.Id==independent).Qty==(changed?2m:1m)&&
                    Shown().PositionsInOrder.Any(p=>p.Id==id)==changed&&ReadMixedCatalog(cs,nonce)==(add.Name,add.Unit),"actual mounted retained/independent/new row differs");
                Console.WriteLine($"EXCEL_GENUINE_REPEAT journal={count} changed={changed} retained={local} independent={independent} generated={id} native_formula_provenance=true");
            }
            CheckMixed(History("_scopedUndo")[^1],3,true);
            Click(Named<Button>(page,"UndoButton"));Program.PumpUntil(()=>Idle()&&History("_scopedUndo").Length==1&&History("_scopedRedo").Length==1,"own repeated Excel Undo");
            CheckMixed(History("_scopedRedo").Single(),4,false);
            Click(Named<Button>(page,"RedoButton"));Program.PumpUntil(()=>Idle()&&History("_scopedUndo").Length==2&&History("_scopedRedo").Length==0,"own repeated Excel Redo");
            CheckMixed(History("_scopedUndo")[^1],5,true);
            Need(History("_scopedUndo")[0].Command.Intent.OperationId==formulaStep.Command.Intent.OperationId,"repeated import consumed unrelated own formula history");
            Console.WriteLine("EXCEL_GENUINE_PROVENANCE_RESULT first_actual_import=true local_protected_formula=true exact_repeat_retain=true explicit_packet_confirmation=true mixed_qty_append=true own_undo_redo=true journal=5 native_formula_provenance_unchanged=true");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);Console.Error.Flush();if(File.Exists(marker))Environment.Exit(1);return 1;}
        finally{window?.Close();app?.Shutdown();}
    }
}
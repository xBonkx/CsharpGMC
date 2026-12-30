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

// A1017/R45: genuine initial workbook import, then a second actual specification
// whose unchanged row proves the original native owner and whose new section has
// precisely one absent catalog key. The real inverse retains that common key.
internal static partial class RuntimeExcelQuantityReviewChecks
{
    private const string NewSectionFlag="GMC_INPUT_EXCEL_NEW_SECTION_MANIFEST";
    private sealed record NewSectionCatalog(long Count,string RetainedHash,long? Id,string? Raw,long[] Collateral);
    private sealed record NewSectionRow(long? KnownCatalog,string Name,string Unit,int SourceRow,decimal Qty,decimal Sale,decimal Purchase,string Note,int ParentOrdinal=0);
    private static int RunGenuineNewSection(string manifestPath)
    {
        Application? app=null;MainWindow? window=null;string phase="preflight";string? marker=null;
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        try
        {
            var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY",NewSectionFlag};
            Need(Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Path.IsPathFullyQualified(manifestPath)&&
                !manifestPath.StartsWith("\\\\",StringComparison.Ordinal)&&!Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>
                    k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!selectors.Contains(k)&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(k))),"exact isolated new-section manifest/selectors required");
            string Text(JsonElement r,string name)=>r.GetProperty(name).GetString()??"";
            using var approval=JsonDocument.Parse(File.ReadAllText(manifestPath));var a=approval.RootElement;
            string db=Text(a,"Database"),server=Text(a,"Server"),folder=Text(a,"EvidenceDirectory"),cs=Text(a,"ConnectionString");
            Guid guid=Guid.Parse(Text(a,"DatabaseGuid"));Need(server==Environment.MachineName&&guid!=Guid.Empty&&Regex.IsMatch(db,@"\AGmcSmetaPilot_Test_Dot_ExcelNewSection_[0-9a-f]{12}\z"),"wrong exact new-section copy");
            string expected=Path.Combine(@"D:\GMC-S01-Dot-Cache-20261226","excel-new-section-"+db[^12..]);
            Need(folder==expected&&Path.GetFullPath(manifestPath)==Path.Combine(expected,"approved-target.json"),"wrong fixture location");
            marker=Path.Combine(folder,"excel-new-section-attempt.json");Need(!File.Exists(marker),"consumed new-section fixture; never replay");
            using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"installation-status.json")));var status=installed.RootElement;
            string nonce=Text(status,"Deployment");Guid epoch=Guid.Parse(Text(status,"Epoch"));
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==server&&Text(status,"Database")==db&&
                Guid.Parse(Text(status,"DatabaseGuid"))==guid&&Guid.TryParseExact(nonce,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==nonce&&epoch!=Guid.Empty&&
                status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong official test installation");
            var builder=new SqlConnectionStringBuilder(cs);Need(builder.InitialCatalog==db&&builder.IntegratedSecurity&&!builder.TrustServerCertificate&&
                builder.DataSource is "localhost" or "tcp:localhost,1433","wrong protected local new-section connection");
            using var books=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"workbooks-manifest.json")));var b=books.RootElement;
            string retainedName=Text(b,"RetainedName"),retainedUnit=Text(b,"RetainedUnit"),newName=Text(b,"NewName"),newUnit=Text(b,"NewUnit"),retainedSection=Text(b,"RetainedSection"),newSection=Text(b,"NewSection");
            Need(newName=="S01 QA A1017 new key "+db[^12..]&&newUnit=="шт"&&retainedSection=="S01 QA A1017 retained"&&newSection=="S01 QA A1017 new"&&Text(b,"Sheet")=="R45-A1017"&&
                b.GetProperty("Document").GetInt32()==Document&&b.GetProperty("Owner").GetInt32()==Owner&&Hash(retainedName)=="9242689408BAEF150D9FE81F83B7C39BD54E2A48A1F14D4A3E09A987F667FD3F"&&Hash(retainedUnit)==UnitHash,"wrong exact workbook/native names");
            bool families=b.TryGetProperty("FamilyScenario",out var shape)&&shape.GetBoolean();
            bool foreignConflict=b.TryGetProperty("ForeignConflict",out var conflictMode)&&conflictMode.GetBoolean();
            bool foreignCreation=b.TryGetProperty("ForeignCreation",out var creationMode)&&creationMode.GetBoolean();
            bool foreignUiRedo=b.TryGetProperty("ForeignUiRedo",out var uiRedoMode)&&uiRedoMode.GetBoolean();
            const string uiRedoDatabase="GmcSmetaPilot_Test_Dot_ExcelNewSection_b17d1c2a6f53";
            Guid uiRedoGuid=Guid.Parse("9EFB4F8E-361A-4491-BA62-3F0DDB07630F");
            Need((db==uiRedoDatabase)==foreignUiRedo&&(guid==uiRedoGuid)==foreignUiRedo&&
                (!foreignUiRedo||foreignConflict&&families&&!foreignCreation&&
                 Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(manifestPath)))=="CCC512E4612F4EA183CAF11BB5540A574DB3F3A3FDEB6FCDBB084DFE64845ABF"&&
                 Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(folder,"workbooks-manifest.json"))))=="140D699B3A32BF9941BF2B20DB726F43F52046098F689525450B1E706C9641EF"),
                "exact fresh UI Redo fixture and workbook approval required");
            bool ambiguous=b.TryGetProperty("AmbiguousNewLabel",out var ambiguousMode)&&ambiguousMode.GetBoolean();
            string otherLabel=ambiguous?Text(b,"OtherRawLabel"):newName;
            Need(!ambiguous||families&&!foreignCreation&&!foreignConflict&&otherLabel==newName.ToUpperInvariant()&&otherLabel!=newName&&
                Catalog.Key(otherLabel,newUnit)==Catalog.Key(newName,newUnit),"two different raw labels for exactly one missing key required");
            const int peerDocument=30073,peerOwner=10020,peerCompany=2;
            const string peerSection="S01 QA A1017 peer create";
            Need(!foreignCreation||families&&!foreignConflict&&b.GetProperty("PeerDocument").GetInt32()==peerDocument&&b.GetProperty("PeerOwner").GetInt32()==peerOwner&&b.GetProperty("PeerCompany").GetInt32()==peerCompany&&Text(b,"PeerSection")==peerSection,"exact independent peer fixture required");
            if(foreignConflict)
            {
                Need(families,"a fresh independent family fixture is required for catalog conflict");
                using var registered=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"catalog-rename-status.json")));var registration=registered.RootElement;
                Need(Text(registration,"Scope")=="DATABASE_METADATA_ONLY"&&Text(registration,"Kind")==SqlCatalogRenameCommand.FixtureKind&&registration.GetProperty("AdapterEnabled").GetBoolean()&&
                    registration.GetProperty("NativeRanges").GetBoolean()&&registration.GetProperty("Ready").GetBoolean(),"standard exact catalog rename registration required; never enable here");
            }
            // Same actual dialog/owner/history route; the family variant uses two
            // independently known root keys and one absent shared component key.
            string rootName1=families?Text(b,"FirstRootName"):"",rootUnit1=families?Text(b,"FirstRootUnit"):"";
            string rootName2=families?Text(b,"SecondRootName"):"",rootUnit2=families?Text(b,"SecondRootUnit"):"";
            if(families)Need(Hash(rootName1)==AppendNameHash&&Hash(rootName2)=="4A627C944EAB6AC6150FBED6AF813882D423C9E9B89F70A54AE44FC525917E4C"&&
                new[]{Catalog.Key(rootName1,rootUnit1),Catalog.Key(rootName2,rootUnit2),Catalog.Key(newName,newUnit)}.Distinct().Count()==3,"exact distinct catalog family keys differ");
            NewSectionRow[] newRows=families?
                [new(1,rootName1,rootUnit1,5,3m,12m,5m,"qa-a1017-root-a"),new(null,newName,newUnit,6,2m,0m,7m,"qa-a1017-child-a",1),
                 new(4,rootName2,rootUnit2,7,4m,17m,6m,"qa-a1017-root-b"),new(null,otherLabel,newUnit,8,1m,0m,8m,"qa-a1017-child-b",3)] :
                [new(null,newName,newUnit,5,3m,12m,5m,"qa-a1017-new")];
            int appendedCount=newRows.Length;int[]? parents=families?[0,1,0,3]:null;
            decimal materialsDelta=newRows.Sum(r=>r.Qty*r.Sale);
            (string Path,string Fingerprint,ExcelImportBlock Block) Workbook(bool repeat)
            {
                var f=b.GetProperty(repeat?"Repeat":"Initial");string path=Text(f,"Path"),sha=Text(f,"Sha256");
                Need(path==Path.Combine(folder,repeat?"repeat-new-section.xlsx":"initial-retained.xlsx")&&Regex.IsMatch(sha,@"\A[0-9A-F]{64}\z")&&f.GetProperty("Length").GetInt64()==new FileInfo(path).Length,"wrong workbook identity");
                var (fingerprint,parsed)=ExcelWorkbookReader.ReadWithFingerprint(path,default);var block=parsed.Blocks.Single();
                Need(fingerprint.Equals(sha,StringComparison.OrdinalIgnoreCase)&&block is {Sheet:"R45-A1017",Ok:true,HasUnusableFormulaCache:false,HasWork:false}&&block.Warnings.Count==0&&
                    block.PositionCount==(repeat?1+appendedCount:1)&&block.Sections.Count==(repeat?2:1)&&block.MaterialSum==(repeat?16m+materialsDelta:16m)&&block.Sections[0].Name==retainedSection&&(!repeat||block.Sections[1].Name==newSection),"wrong exact parsed workbook blocks");
                var rows=ExcelExistingUpdatePlan.Flatten([block]);Need(rows.Count==(repeat?1+appendedCount:1)&&rows[0] is {SourceRow:3,ParentOrdinal:null,Quantity:2m,Price:8m,PurchasePrice:3m,Note:"qa-a1017-original"}&&rows[0].Name==retainedName&&rows[0].Unit==retainedUnit&&rows[0].SectionPath==retainedSection,"exact retained source row differs");
                if(repeat)
                {
                    var layout=SqlExcelAppendCommand.DescribeFamilies(new ExcelImportBlock{Sections={block.Sections[1]}});
                    Need(layout.Rows==appendedCount&&layout.Components==(families?2:0)&&(parents is null?layout.ParentOrdinals is null:layout.ParentOrdinals!.SequenceEqual(parents)),"exact new physical family parent map differs");
                    for(int i=0;i<newRows.Length;i++)
                    {
                        var e=newRows[i];var r=rows[i+1];var parent=e.ParentOrdinal==0?null:rows[e.ParentOrdinal];
                        Need(r.SourceRow==e.SourceRow&&r.ParentOrdinal==parent?.Ordinal&&r.ParentName==(parent?.Name??"")&&r.Name==e.Name&&r.Unit==e.Unit&&r.SectionPath==newSection&&r.Quantity==e.Qty&&r.Price==e.Sale&&r.PurchasePrice==e.Purchase&&r.Note==e.Note,"exact parsed new row differs: "+e.SourceRow);
                    }
                }
                Need(block.Sections.SelectMany(s=>s.Positions).All(p=>p.Extra.Count==0&&p.Children.All(c=>c.Children.Count==0&&c.Extra.Count==0)),"unexpected source metadata/deep family");
                return(path,fingerprint,block);
            }
            var initialFile=Workbook(false);var repeatFile=Workbook(true);Need(initialFile.Fingerprint!=repeatFile.Fingerprint,"repeat workbook must differ");
            Need(!foreignUiRedo||initialFile.Fingerprint.Equals("766F60EC376CF6194154B0DE404E2B96CB659C6034ED61E754D1C39F848E8B27",StringComparison.OrdinalIgnoreCase)&&repeatFile.Fingerprint.Equals("B84E3A11B25767B0178CFFFAD4FB3D2A9DE2118651E7515679C844074A41FD0D",StringComparison.OrdinalIgnoreCase),"wrong exact UI Redo workbook bytes");
            (string Path,string Fingerprint,ExcelImportBlock Block)? peerFile=null;
            if(foreignCreation)
            {
                var f=b.GetProperty("Peer");string path=Text(f,"Path"),sha=Text(f,"Sha256");Need(path==Path.Combine(folder,"peer-create.xlsx")&&Regex.IsMatch(sha,@"\A[0-9A-F]{64}\z")&&f.GetProperty("Length").GetInt64()==new FileInfo(path).Length,"wrong peer workbook identity");
                var (fingerprint,parsed)=ExcelWorkbookReader.ReadWithFingerprint(path,default);var block=parsed.Blocks.Single();var row=ExcelExistingUpdatePlan.Flatten([block]).Single();
                Need(fingerprint.Equals(sha,StringComparison.OrdinalIgnoreCase)&&block is {Sheet:"R45-A1017-PEER",Ok:true,HasUnusableFormulaCache:false,HasWork:false,PositionCount:1,MaterialSum:19m}&&block.Warnings.Count==0&&block.Sections.Single().Name==peerSection&&block.Sections.Single().Positions.Single().Extra.Count==0&&
                    row is {SourceRow:3,ParentOrdinal:null,Quantity:1m,Price:19m,PurchasePrice:4m,Note:"qa-a1017-peer-created"}&&row.Name==newName&&row.Unit==newUnit&&row.SectionPath==peerSection,"exact peer creating the same missing key differs");
                peerFile=(path,fingerprint,block);
            }
            var target=new SqlRuntimeInstallTarget(cs,server,db,guid);using(var conn=new SqlConnection(cs)){conn.Open();target.RequireIdentity(conn);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,nonce,epoch,default).GetAwaiter().GetResult();
            if(foreignConflict)
            {
                bool enabled=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(SqlCatalogRenameCommand.FixtureKind)&&SqlCatalogRenameCommand.ReviewedShape(conn,tx),default).GetAwaiter().GetResult();
                Need(enabled,"native catalog range or standard registration unavailable");
            }
            var doc=lease.Documents.Single(d=>d.Id==Document);Need(doc is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null}&&
                doc.ObjectId==Owner&&doc.LegalIdentity?.AgreementId is null&&lease.Cursor.ProtocolEpoch==epoch&&JournalCount(cs,nonce)==0,"pristine exact native owner required");
            SqlExcelAppendCommand.Original? peerOriginal=null;Dictionary<(string Table,long Id,string Field),SqlWriteValue>? peerBefore=null;
            if(foreignCreation)
            {
                var peerDoc=lease.Documents.Single(d=>d.Id==peerDocument);Need(peerDoc is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:peerCompany}&&peerDoc.ObjectId==peerOwner&&peerDoc.LegalIdentity?.AgreementId is null,"peer document not independent ordinary exact legal owner");
                peerOriginal=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>SqlExcelAppendCommand.ReadOriginal(conn,tx,peerDocument,ct),default).GetAwaiter().GetResult();
                Need(peerOriginal is {RequiresProtectedGraph:true,Identity:{ContractId:peerDocument,ObjectId:peerOwner,CompanyId:peerCompany,AgreementId:null,StageOf:null,BaseContractId:null,Kind:"kp",Locked:false,Schema32Fixture:true}}&&peerOriginal.Identity.ProtocolEpoch==epoch,"peer original lacks protected independent graph");
                peerBefore=ReadImage(cs,nonce,peerDocument,peerOwner);Need(peerBefore.Keys.Where(k=>k.Table=="s").Select(k=>k.Id).Distinct().Count()==1&&peerBefore.Keys.Where(k=>k.Table=="p").Select(k=>k.Id).Distinct().Count()==12&&
                    !peerBefore.Any(x=>x.Key.Table=="s"&&x.Key.Field=="name"&&x.Value.MatchesNative(peerSection)),"exact peer original graph differs");
            }
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var cmd=new SqlCommand("SELECT name,unit,[key] FROM dbo.catalog_items WHERE id=2",conn))using(var r=cmd.ExecuteReader())
                Need(r.Read()&&r.GetString(0)==retainedName&&r.GetString(1)==retainedUnit&&r.GetString(2)==Catalog.Key(retainedName,retainedUnit)&&!r.Read(),"exact existing catalog witness differs");
            if(families)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("SELECT id,name,unit,[key] FROM dbo.catalog_items WHERE id IN (1,4) ORDER BY id",conn);using var r=cmd.ExecuteReader();
                Need(r.Read()&&SqlInteger.ReadInt64(r,0)==1&&r.GetString(1)==rootName1&&r.GetString(2)==rootUnit1&&r.GetString(3)==Catalog.Key(rootName1,rootUnit1)&&
                    r.Read()&&SqlInteger.ReadInt64(r,0)==4&&r.GetString(1)==rootName2&&r.GetString(2)==rootUnit2&&r.GetString(3)==Catalog.Key(rootName2,rootUnit2)&&!r.Read(),"exact two existing root catalog witnesses differ");
            }
            _=ReadMixedCatalog(cs,nonce);string newKey=Catalog.Key(newName,newUnit);
            NewSectionCatalog CatalogFrame(string? selectedName=null)
            {
                string label=selectedName??newName,key=Catalog.Key(label,newUnit);using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);using var cmd=new SqlCommand("""
                    SELECT COUNT_BIG(*),CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.catalog_items WHERE [key]<>@key ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2) FROM dbo.catalog_items;
                    SELECT id,name,unit,[key],(SELECT * FROM dbo.catalog_items item WHERE item.id=c.id FOR JSON PATH,INCLUDE_NULL_VALUES) FROM dbo.catalog_items c WHERE [key]=@key;
                    SELECT (SELECT COUNT_BIG(*) FROM dbo.procurement),(SELECT COUNT_BIG(*) FROM dbo.movements),(SELECT COUNT_BIG(*) FROM dbo.shipment_lines),(SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.act_lines);
                    """,conn,tx);cmd.Parameters.AddWithValue("@key",key);using var r=cmd.ExecuteReader();Need(r.Read(),"catalog native counts absent");long count=r.GetInt64(0);string hash=r.GetString(1);Need(!r.Read()&&r.NextResult(),"catalog native frame absent");long? found=null;string? raw=null;
                if(r.Read()){found=SqlInteger.ReadInt64(r,0);Need(found>0&&r.GetString(1)==label&&r.GetString(2)==newUnit&&r.GetString(3)==key,"new exact native key/name/unit differs");raw=r.GetString(4);Need(!r.Read(),"duplicate new catalog key");}
                Need(r.NextResult()&&r.Read(),"native stock/legal collateral absent");var collateral=Enumerable.Range(0,r.FieldCount).Select(r.GetInt64).ToArray();Need(!r.Read()&&!r.NextResult(),"ambiguous native collateral");r.Close();tx.Commit();return new(count,hash,found,raw,collateral);
            }
            var originalCatalog=CatalogFrame();Need(originalCatalog is {Count:5079,Id:null,Raw:null,RetainedHash:CatalogHash},"new test key already exists or old catalog differs");
            var baseline=ReadImage(cs,nonce);Need(baseline.Keys.Where(k=>k.Table=="p").Select(k=>k.Id).Distinct().Count()==47&&baseline.Keys.Where(k=>k.Table=="s").Select(k=>k.Id).Distinct().Count()==20&&
                !baseline.Any(x=>x.Key.Table=="s"&&x.Key.Field=="name"&&(x.Value.MatchesNative(retainedSection)||x.Value.MatchesNative(newSection))),"wrong original owner graph");
            using(var attempt=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){JsonSerializer.Serialize(attempt,new{db,guid,nonce,epoch,Initial=initialFile.Fingerprint,Repeat=repeatFile.Fingerprint,Peer=peerFile?.Fingerprint,newKey,Document,Owner,foreignConflict,foreignCreation,foreignUiRedo,ambiguous,StartedUtc=DateTime.UtcNow});attempt.Flush(true);}
            string profile=Path.Combine(folder,"wpf-private-profile");Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;TableColumnMenu.TestProfileDirectory=profile;
            app=Program.CreateApplication();GridEditInteraction.Install();window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation();window.Show();Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"new-section runtime workspace"),"workspace startup failed");
            window.RetentionOpen(Document);var host=Named<ContentControl>(window,"PageHost");Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&Member(p,"_estimate") is EstimateDocument d&&d.ContractId==Document,"actual ordinary KP ready");
            var page=(EstimateView)host.Content;var session=Field<Guid>(page,"_scopedSession");uint thread=GetCurrentThreadId();
            bool Idle()=>page.CanTransferDocument&&!page.HasUnsettledCacheWrites&&!page.HasCellRecovery&&Member(page,"_serverConflict") is false&&window.IsCurrentEstimatePage(Document,Owner,page);
            EstimateDocument Shown()=>(EstimateDocument)Member(page,"_estimate")!;
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Member(page,name)!).ToArray();
            Need(Idle()&&Shown().Positions==47&&Shown().Systems==20&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&Member(page,"_scopedFeedKinds") is IReadOnlySet<string> kinds&&kinds.Contains(SqlExcelAppendCommand.FixtureKind),"exact protected ordinary import owner unavailable");
            MenuItem Menu(Func<string,bool> matches){Click(Named<Button>(page,"MoreActionsButton"));var menu=Field<ContextMenu>(page,"_documentActionsMenu");var item=menu.Items.OfType<MenuItem>().Single(i=>i.Header is string title&&matches(title));Need(menu.IsOpen&&item.IsEnabled,"actual standard menu unavailable");return item;}
            bool ChooseExactFile(string title,string path)
            {
                var hwnd=new WindowInteropHelper(window).Handle;var candidates=NativeWindows(thread,hwnd).Where(h=>WindowIdentity(h)==("#32770",title)&&(Owned(h,hwnd)||GetWindowThreadProcessId(h,out _)==thread)).ToArray();
                Need(candidates.Length<=1,"ambiguous exact application picker");if(candidates.Length==0)return false;var dialog=candidates[0];var input=FileNameInput(dialog,Owned(dialog,hwnd)&&GetWindowThreadProcessId(dialog,out _)==thread,out _);
                if(input==0)return false;Need(SetWindowText(input,path)&&PostMessage(dialog,0x111,1,0),"identified actual own file picker but failed exact file submit");return true;
            }
            void Drive(string label,Action open,Func<bool> done,Action poll)
            {
                phase=label;Console.WriteLine("A1017_PHASE "+label);Console.Out.Flush();using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("A1017 watchdog; no replay "+label);Environment.Exit(1);},null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};timer.Tick+=(_,_)=>{try{poll();}catch(Exception ex){timer.Stop();Console.Error.WriteLine(ex);Environment.Exit(1);}};
                timer.Start();try{open();Program.PumpUntil(done,label);}finally{timer.Stop();}
            }
            var seen=new HashSet<Guid>();
            (Guid Op,Guid Owner,byte[] Hash,byte[] Receipt,byte[] Generated) NextJournal(int count)
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations",conn);using var r=cmd.ExecuteReader();
                var rows=new List<(Guid Op,Guid Owner,byte[] Hash,byte[] Receipt,byte[] Generated)>();while(r.Read()){Need(r.GetInt32(3)==1&&r.GetByte(4)==1&&!r.IsDBNull(6),"native receipt is not exact applied graph");rows.Add((r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),(byte[])r.GetValue(5),(byte[])r.GetValue(6)));}
                Need(rows.Count==count&&rows.Count(x=>!seen.Contains(x.Op))==1,"exact one new journal receipt required");var found=rows.Single(x=>!seen.Contains(x.Op));Need(found.Owner==session&&seen.Add(found.Op),"foreign or repeated receipt");return found;
            }
            SqlWriteExecutionResult Decode(SqlWriteIntent intent,(Guid Op,Guid Owner,byte[] Hash,byte[] Receipt,byte[] Generated) durable)
            {
                Need(intent.OperationId==durable.Op&&intent.ClientSessionId==session&&intent.ProtocolEpoch==epoch&&durable.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),"durable exact typed request hash differs");
                var decoded=SqlWriteReceiptCodec.Decode(durable.Receipt,intent);var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(intent,decoded.Changes){GeneratedIdentity=durable.Generated});Need(SqlWriteReceipt.IsConfirmed(session,intent,result),"actual native intent receipt not confirmed");return result;
            }
            int firstStage=0;ExcelAppendPreviewDialog? appendPreview=null;SqlExcelAppendCommand.Original? importOriginal=null;var firstItem=Menu(t=>t is "Проверить и загрузить строки из Excel…" or "Загрузить строки из файла Excel…");
            Drive("initial genuine row import",()=>firstItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),()=>firstStage==3&&Idle()&&Shown().Positions==48,()=>
            {
                if(firstStage==0&&ChooseExactFile(InitialPicker,initialFile.Path)){firstStage=1;return;}
                if(firstStage==1)
                {
                    appendPreview=Application.Current.Windows.OfType<ExcelAppendPreviewDialog>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,window));if(appendPreview is null)return;
                    importOriginal=Member(page,"_scopedExcelAppendOriginal") as SqlExcelAppendCommand.Original;var selected=appendPreview.SelectedBlocks;
                    Need(importOriginal is {RequiresProtectedGraph:true}&&selected.Count==1&&selected[0].PositionCount==1&&selected[0].Sections.Single().Name==retainedSection&&JournalCount(cs,nonce)==0,"initial actual preview/native owner differs");
                    firstStage=2;appendPreview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Visuals<Button>(appendPreview).Single(x=>Equals(x.Content,"Добавить разделы")))));return;
                }
                if(firstStage==2&&appendPreview is not null&&ApproveText(thread,appendPreview,"Подтверждение импорта",text=>text.Contains("Будут добавлены новые разделы и позиции, без замены существующих.",StringComparison.Ordinal)&&JournalCount(cs,nonce)==0))firstStage=3;
            });
            var first=NextJournal(1);var import=SqlExcelAppendCommand.CreateOwnedSchema32(nonce,importOriginal!,initialFile.Path,[initialFile.Block],first.Op,session);var importResult=Decode(import.Intent,first);
            Need(!import.SupportsOwnHistory&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&first.Generated.Length==SqlWriteGeneratedIds.PayloadBytes(1)+32,"initial actual protected append history differs");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {var actual=import.ReadReceiptValues(conn,tx,default);Need(import.Intent.Changes.All(c=>actual.TryGetValue(c.Target,out var value)&&value.Equals(c.Desired)),"initial actual receipt graph differs");tx.Commit();}
            var imported=ReadImage(cs,nonce);Need(baseline.All(x=>imported.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"initial import changed original native rows");
            var firstAdded=imported.Keys.Where(k=>!baseline.ContainsKey(k)).ToArray();long retainedId=firstAdded.Where(k=>k.Table=="p").Select(k=>k.Id).Distinct().Single();long retainedSystem=firstAdded.Where(k=>k.Table=="s").Select(k=>k.Id).Distinct().Single();
            Need(firstAdded.All(k=>k.Table is "p" or "s")&&SqlWriteGeneratedIds.Decode(first.Generated[..^32],import.Intent,nonce,1).Single()==retainedSystem&&CatalogFrame() is {Count:5079,Id:null,RetainedHash:CatalogHash},"initial native generated graph/catalog differs");
            SqlWriteValue R(string f)=>imported[("p",retainedId,f)];string retainedExtra=(string)R("extra_json").Value!;var retainedJson=JsonNode.Parse(retainedExtra)!;
            Need(R("system_id").MatchesNative(retainedSystem)&&R("catalog_item_id").MatchesNative(2L)&&R("source_row").MatchesNative(3L)&&R("qty").MatchesNative(2d)&&R("price").MatchesNative(8d)&&R("purchase_price").MatchesNative(3d)&&R("note").MatchesNative("qa-a1017-original")&&ExcelSourceIdentity.Valid(retainedExtra)&&ExcelSourceIdentity.FirstName(retainedExtra)==retainedName&&retainedJson["excel_imported_qty"]?.GetValue<string>()=="2","initial genuine source provenance differs");
            var importedTotals=Shown().Totals;Console.WriteLine($"A1017_INITIAL journal=1 section={retainedSystem} original={retainedId} amount=16");
            Guid peerSession=Guid.Empty,peerOperation=Guid.Empty;long peerSystem=0,peerPosition=0;
            Dictionary<(string Table,long Id,string Field),SqlWriteValue>? peerAfter=null;NewSectionCatalog? peerCatalogAfter=null;
            SqlExcelAppendCommand? peerCommand=null;SqlWriteExecutionResult? peerResult=null;
            void CreatePeerKeyBeforeYes()
            {
                // Called only inside the actual owner confirmation, after the test has
                // proved the exact text and default No. The independent client applies
                // its genuine reviewed workbook through the standard protected writer.
                Need(foreignCreation&&peerFile.HasValue&&peerOriginal is not null&&peerBefore is not null&&peerCommand is null&&JournalCount(cs,nonce)==1&&CatalogFrame() is {Count:5079,Id:null,RetainedHash:CatalogHash},"peer creation already attempted or shared key is not absent");
                var file=peerFile!.Value;peerSession=Guid.NewGuid();peerOperation=Guid.NewGuid();Need(peerSession!=session&&peerSession!=Guid.Empty,"distinct real peer author required");
                using var hold=File.Open(file.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
                Need(SqlServerExcelExistingUpdate.FileFingerprint(hold,default)==file.Fingerprint,"peer workbook changed before submission");
                var current=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>SqlExcelAppendCommand.ReadOriginal(conn,tx,peerDocument,ct),default).GetAwaiter().GetResult();
                Need(current==peerOriginal,"peer original graph changed before reviewed append");
                peerCommand=SqlExcelAppendCommand.CreateOwnedSchema32(nonce,current,file.Path,[file.Block],peerOperation,peerSession);
                var prepared=SqlWriteExecutor.Prepare(peerCommand.Intent,peerCommand);peerResult=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,prepared)).GetAwaiter().GetResult();
                Need(!peerCommand.SupportsOwnHistory&&SqlWriteReceipt.IsConfirmed(peerSession,peerCommand.Intent,peerResult)&&!peerResult.AlreadyRecorded&&JournalCount(cs,nonce)==2,"peer typed append not confirmed exactly once");
                var generated=peerResult.Receipt!.GeneratedIdentity!;Need(generated.Length==SqlWriteGeneratedIds.PayloadBytes(1)+32,"peer exact generated section proof absent");
                peerSystem=SqlWriteGeneratedIds.Decode(generated[..^32],peerCommand.Intent,nonce,1).Single();
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    var values=peerCommand.ReadReceiptValues(conn,tx,default);Need(peerCommand.Intent.Changes.All(c=>values.TryGetValue(c.Target,out var value)&&value.Equals(c.Desired)),"peer durable native append graph not confirmed");tx.Commit();
                }
                peerCatalogAfter=CatalogFrame();Need(peerCatalogAfter is {Count:5080,RetainedHash:CatalogHash,Id:>0,Raw:not null}&&peerCatalogAfter.Collateral.SequenceEqual(originalCatalog.Collateral),"peer did not create exactly one otherwise unchanged shared catalog key");
                peerAfter=ReadImage(cs,nonce,peerDocument,peerOwner);Need(peerBefore!.All(x=>peerAfter.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"peer changed unrelated original graph");
                var keys=peerAfter.Keys.Where(k=>!peerBefore.ContainsKey(k)).ToArray();peerPosition=keys.Where(k=>k.Table=="p").Select(k=>k.Id).Distinct().Single();
                Need(keys.Where(k=>k.Table=="s").Select(k=>k.Id).Distinct().SequenceEqual([peerSystem])&&keys.All(k=>k.Table is "s" or "p")&&peerAfter[("s",peerSystem,"name")].MatchesNative(peerSection),"peer produced unexpected physical graph");
                SqlWriteValue V(string f)=>peerAfter[("p",peerPosition,f)];string raw=(string)V("extra_json").Value!;var extra=JsonNode.Parse(raw)!;
                Need(V("system_id").MatchesNative(peerSystem)&&V("parent_id").Value is null&&V("stage_src").Value is null&&V("catalog_item_id").MatchesNative(peerCatalogAfter.Id)&&V("source_row").MatchesNative(3L)&&V("name").MatchesNative(newName)&&V("unit").MatchesNative(newUnit)&&
                    V("qty").MatchesNative(1d)&&V("price").MatchesNative(19d)&&V("purchase_price").MatchesNative(4d)&&V("note").MatchesNative("qa-a1017-peer-created")&&ExcelSourceIdentity.Valid(raw)&&ExcelSourceIdentity.FirstName(raw)==newName&&extra["excel_imported_qty"]?.GetValue<string>()=="1"&&
                    new[]{"qa_proc","qa_links","qa_acts","qa_movements","qa_shipments"}.All(f=>V(f).MatchesNative(0L)),"peer new row/provenance/dependencies differ");
                Console.WriteLine($"A1017_PEER_CREATED journal=2 peer={peerSession} operation={peerOperation} document={peerDocument} section={peerSystem} position={peerPosition} catalog={peerCatalogAfter.Id} original_confirmation_still_open=true");
            }
            void VerifyForeignCreationRefusal(string reason)
            {
                phase="actual owner stale-approval refusal";Need(peerCommand is not null&&peerResult is not null&&peerAfter is not null&&peerCatalogAfter is not null&&JournalCount(cs,nonce)==2&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0,"unexpected own partial receipt or missing foreign receipt");
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var cmd=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations",conn))using(var r=cmd.ExecuteReader())
                {
                    int ownCount=0,peerCount=0;
                    while(r.Read())
                    {
                        Guid op=r.GetGuid(0),author=r.GetGuid(1);Need(r.GetInt32(3)==1&&r.GetByte(4)==1&&!r.IsDBNull(6),"unexpected stale or unproved journal outcome");
                        if(author==session){Need(op==first.Op&&++ownCount==1&&((byte[])r.GetValue(2)).SequenceEqual(first.Hash)&&((byte[])r.GetValue(5)).SequenceEqual(first.Receipt)&&((byte[])r.GetValue(6)).SequenceEqual(first.Generated),"original owner journal changed after stale approval");continue;}
                        Need(author==peerSession&&op==peerOperation&&++peerCount==1&&((byte[])r.GetValue(2)).SequenceEqual(Convert.FromHexString(peerCommand!.Intent.RequestFingerprint))&&((byte[])r.GetValue(6)).SequenceEqual(peerResult!.Receipt!.GeneratedIdentity!),"foreign durable receipt/author changed");
                        var native=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(5),peerCommand.Intent);Need(SqlWriteReceipt.IsConfirmed(peerSession,peerCommand.Intent,new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(peerCommand.Intent,native.Changes){GeneratedIdentity=(byte[])r.GetValue(6)})),"foreign exact native receipt differs");
                    }
                    Need(ownCount==1&&peerCount==1,"exact one original and one foreign receipt only");
                }
                var now=ReadImage(cs,nonce);var nowPeer=ReadImage(cs,nonce,peerDocument,peerOwner);var catalog=CatalogFrame();
                Need(now.Count==imported.Count&&imported.All(x=>now.TryGetValue(x.Key,out var value)&&value.Equals(x.Value))&&nowPeer.Count==peerAfter!.Count&&peerAfter.All(x=>nowPeer.TryGetValue(x.Key,out var value)&&value.Equals(x.Value))&&
                    catalog.Id==peerCatalogAfter!.Id&&catalog.Raw==peerCatalogAfter.Raw&&catalog.Count==5080&&catalog.RetainedHash==CatalogHash&&catalog.Collateral.SequenceEqual(originalCatalog.Collateral),"stale owner approval changed either graph/collateral or foreign key");
                Need(Shown().Systems==21&&Shown().Positions==48&&Shown().Totals==importedTotals,"stale owner approval published an unconfirmed graph");
                Console.WriteLine($"A1017_PEER_CREATE PASS journal=2 own={session} peer={peerSession} peer_op={peerOperation} shared_catalog={catalog.Id} original_yes_submitted=true refusal=<{reason}> owner_no_partial=true peer_exact=true");Console.Out.Flush();Environment.Exit(0);
            }
            int stage=0;ExcelExistingUpdatePreviewWindow? preview=null;string? description=null,notice=null;var compareItem=Menu(t=>t=="Сравнить КП со спецификацией Excel…");
            Drive("actual repeated new-section review",()=>compareItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),()=>ambiguous?stage==5&&Idle()&&Member(page,"_specificationUpdateOpening") is false:!foreignCreation&&stage==4&&Idle()&&History("_scopedUndo").Length==1,()=>
            {
                if(stage==0&&Member(page,"_specificationUpdateOpening") is true&&ChooseExactFile(PickerTitle,repeatFile.Path)){stage=1;return;}
                if(stage==1){preview=Application.Current.Windows.OfType<ExcelExistingUpdatePreviewWindow>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,window));if(preview is null)return;stage=2;Click(Field<Button>(preview,"_compare"));return;}
                if(stage==2&&preview is not null&&!Field<bool>(preview,"_busy")&&Member(preview,"_scopedResult") is SqlServerExcelExistingUpdate.ScopedSpecificationPreview comparison)
                {
                    var packet=comparison.NewSection;
                    var diffs=comparison.Differences.Where(x=>x.Source is not null).ToArray();Need(diffs.Length==1+appendedCount,"actual comparison did not publish every Excel row");
                    var rows=ExcelExistingUpdatePlan.Flatten([repeatFile.Block]);var retained=diffs.Single(x=>x.Existing?.Id==retainedId);var old=retained.Existing!;var incoming=retained.Source!;
                    // IsExactOrdinaryPreservedSource is the different/manual-value retention predicate,
                    // not the unchanged literal-row proof. An identical ordinary row must instead
                    // be published Unchanged and retain the complete original provenance and values.
                    Need(retained is {Kind:ExcelExistingChangeKind.Unchanged,Action:ExcelExistingAction.Skip,SafeToApply:false,ScopedApplyAllowed:false}&&incoming==rows[0]&&
                        old is {ParentId:null,ParentName:"",HasChildren:false,AreaMember:false,HasDependencies:false,HasSignedAct:false,IsImported:true,SourceRow:3}&&old.SystemId==retainedSystem&&old.SectionPath==retainedSection&&old.ExtraJson==retainedExtra&&
                        old.Name==retainedName&&old.Unit==retainedUnit&&old.Number==incoming.Number&&old.Quantity==2m&&old.Price==8m&&old.PurchasePrice==3m&&old.WorkPrice==incoming.WorkPrice&&old.Note=="qa-a1017-original"&&old.Formulas is "" or "{}",
                        "actual unchanged literal row/native provenance differs: kind="+retained.Kind+" action="+retained.Action);
                    var added=diffs.Where(x=>x.Existing is null).OrderBy(x=>x.Source!.Ordinal).ToArray();
                    // Only a prepared successful atomic packet publishes these new rows as Added.
                    // Refusal retains the original Conflict rows, including both direct children.
                    var expectedKind=ambiguous?ExcelExistingChangeKind.Conflict:ExcelExistingChangeKind.Added;
                    Need(added.Length==appendedCount&&added.All(x=>x.Kind==expectedKind&&x is {Action:ExcelExistingAction.Skip,SafeToApply:false,ScopedApplyAllowed:false})&&
                        added.Select(x=>x.Source!).SequenceEqual(rows.Skip(1)),"actual independently new section physical rows/parents differ: "+string.Join(",",added.Select(x=>$"{x.Source!.SourceRow}:{x.Kind}/{x.Action}/{x.SafeToApply}/{x.ScopedApplyAllowed}")));
                    if(ambiguous)
                    {
                        const string reason="В Excel одному новому ключу справочника соответствуют разные наименования или единицы.";
                        var confirm=Field<Button>(preview,"_confirm");var grid=Field<DataGrid>(preview,"_grid");
                        Need(packet is null&&comparison.ApplyEvidence is null&&comparison.Mapping is null&&comparison.ApplyUnavailableReason==reason&&
                            grid.IsReadOnly&&!confirm.IsEnabled&&Equals(confirm.ToolTip,reason)&&Field<TextBlock>(preview,"_summary").Text.Contains(reason,StringComparison.Ordinal),
                            "ambiguous missing catalog labels did not disable the real apply button with the exact explanation: "+comparison.ApplyUnavailableReason);
                        Need(JournalCount(cs,nonce)==1&&CatalogFrame() is {Count:5079,Id:null,RetainedHash:CatalogHash},"ambiguous review mutated data before closing");
                        var close=Visuals<Button>(preview).Single(x=>x.IsCancel&&Equals(x.Content,"Закрыть")&&x.IsEnabled);
                        stage=5;Click(close);return;
                    }
                    Need(comparison.Mapping is null&&comparison.ApplyEvidence is null&&packet is {SupportsOwnHistory:true,AddsExistingRoot:false,ChangedQuantities:0,UnchangedRows:1}&&packet.SectionRows==appendedCount&&packet.ComponentRows==(families?2:0)&&packet.SpecFileHash==repeatFile.Fingerprint&&packet.NewCatalogNotice.Trim()=="Новых наименований в общем справочнике: 1. После отмены импорта они останутся в справочнике.","actual retained/new key packet refused: "+comparison.ApplyUnavailableReason);
                    Need(packet!.Intent.Changes.Count==1&&packet.Intent.Changes.Single().Target==new SqlWriteTarget(SqlWriteEntity.Contract,Document,"excel_append_operation"),"unexpected typed operation: not one owner append intent");
                    Need(Field<DataGrid>(preview,"_grid").IsReadOnly&&Field<Button>(preview,"_confirm").IsEnabled,"actual read-only typed append confirmation unavailable");
                    Need(JournalCount(cs,nonce)==1&&CatalogFrame() is {Count:5079,Id:null,RetainedHash:CatalogHash},"catalog absence/initial journal changed before confirmation");
                    description=packet.SectionDescription;notice=packet.NewCatalogNotice;Console.WriteLine("A1017_REVIEW retained_exact=true new_key_absent=true notice="+notice);stage=3;preview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Field<Button>(preview,"_confirm"))));return;
                }
                if(stage==3&&preview is not null&&ApproveText(thread,preview,ConfirmTitle,text=>text.Contains("Добавить "+description,StringComparison.Ordinal)&&text.Contains("Существующие строки и цены не изменятся.",StringComparison.Ordinal)&&text.Contains(notice!.Trim(),StringComparison.Ordinal)&&JournalCount(cs,nonce)==1,foreignCreation?CreatePeerKeyBeforeYes:null))stage=4;
                if(stage==4&&foreignCreation)
                {
                    string? warning=ActualPostApprovalWarning(thread,window);bool opening=Member(page,"_specificationUpdateOpening") is true;
                    bool settled=Member(page,"_scopedWritePending") is false&&Field<int>(page,"_pendingWrites")==0&&Member(page,"_scopedUnresolved") is null&&!page.HasCellRecovery&&!page.HasUnsettledCacheWrites;
                    if(warning is not null)
                    {
                        Need(warning.Contains("Изменились состав КП или допуск S-01.",StringComparison.Ordinal),"unexpected actual stale-approval warning: "+warning);
                        if(settled)VerifyForeignCreationRefusal(warning);
                    }
                    else if(settled&&!opening)VerifyForeignCreationRefusal("actual preview closed without admission after peer commit");
                    else if(settled&&preview is {IsVisible:true}&&Member(preview,"_scopedResult") is SqlServerExcelExistingUpdate.ScopedSpecificationPreview stale&&
                        Member(preview,"_scopedComparison") is ExcelExistingUpdatePreviewWindow.ScopedComparison gate&&!gate.Current(stale.Cursor))VerifyForeignCreationRefusal("actual preview owner/checkpoint became stale before submission");
                }
            });
            if(ambiguous)
            {
                phase="closed ambiguous-label review";
                var now=ReadImage(cs,nonce);var catalog=CatalogFrame();
                Need(preview is {IsVisible:false,ApprovedScopedRows:null}&&Shown().Systems==21&&Shown().Positions==48&&Shown().Totals==importedTotals&&
                    History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&now.Count==imported.Count&&imported.All(x=>now.TryGetValue(x.Key,out var value)&&value.Equals(x.Value))&&
                    catalog is {Count:5079,Id:null,Raw:null,RetainedHash:CatalogHash}&&catalog.Collateral.SequenceEqual(originalCatalog.Collateral),"ambiguous-label close changed owner/catalog/collateral");
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var cmd=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations",conn))using(var r=cmd.ExecuteReader())
                    Need(r.Read()&&r.GetGuid(0)==first.Op&&r.GetGuid(1)==session&&((byte[])r.GetValue(2)).SequenceEqual(first.Hash)&&r.GetInt32(3)==1&&r.GetByte(4)==1&&
                        ((byte[])r.GetValue(5)).SequenceEqual(first.Receipt)&&((byte[])r.GetValue(6)).SequenceEqual(first.Generated)&&!r.Read(),"not exactly the untouched genuine initial receipt");
                Console.WriteLine($"A1017_AMBIGUOUS PASS journal=1 first_op={first.Op} own={session} labels=2 missing_key=1 catalog_count={catalog.Count} preview_disabled=true native_owner_exact=true no_second_submission=true");
                Console.Out.Flush();Environment.Exit(0);
            }
            SqlExcelAppendCommand.SectionProof? previous=null;long? catalogId=null;string? catalogRaw=null;long audit=0;string? auditDigest=null;var allSections=new HashSet<long>();var allPositions=new HashSet<long>();
            void CheckHistory((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int j,bool inserted)
            {
                var durable=NextJournal(j);var result=Decode(step.Command.Intent,durable);Need(step.Command.Adapter is SqlExcelAppendCommand {SupportsOwnHistory:true,AddsExistingRoot:false,ChangedQuantities:0,UnchangedRows:1} cmd&&cmd.SectionRows==appendedCount&&cmd.ComponentRows==(families?2:0)&&cmd.RemovesSection!=inserted&&cmd.SpecFileHash==repeatFile.Fingerprint&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&step.Result.Receipt!.GeneratedIdentity!.SequenceEqual(durable.Generated),"actual own repeated packet/durable receipt differs");
                var proof=SqlExcelAppendCommand.UnpackSection(durable.Generated,new SqlWriteGeneratedIds.RequestIdentity(step.Command.Intent),nonce,1+appendedCount,[appendedCount],parents);long sy=proof.Ids[0];long[] pids=proof.Ids[1..];
                if(inserted){Need(allSections.Add(sy)&&sy!=retainedSystem&&pids.All(pid=>pid!=retainedId&&allPositions.Add(pid)),"Redo reused generated row IDs");previous=proof;}
                else Need(previous is not null&&previous.Ids.SequenceEqual(proof.Ids)&&previous.Graph==proof.Graph,"Undo did not reverse exact own generated graph");
                if(audit==0){audit=proof.Audit;auditDigest=proof.AuditDigest;}Need(audit==proof.Audit&&auditDigest==proof.AuditDigest,"own imported audit/created catalog proof changed");
                var currentCatalog=CatalogFrame();Need(currentCatalog is {Count:5080,RetainedHash:CatalogHash,Id:>0,Raw:not null}&&currentCatalog.Collateral.SequenceEqual(originalCatalog.Collateral),"catalog not exactly one new key or stock/legal collateral changed");
                if(catalogId is null){catalogId=currentCatalog.Id;catalogRaw=currentCatalog.Raw;}Need(currentCatalog.Id==catalogId&&currentCatalog.Raw==catalogRaw,"Undo/Redo changed or deleted shared new catalog key");
                var actual=ReadImage(cs,nonce);Need(imported.All(x=>actual.TryGetValue(x.Key,out var v)&&v.Equals(x.Value)),"retained original row/metadata/owner changed");var extra=actual.Keys.Where(k=>!imported.ContainsKey(k)).ToArray();
                if(inserted)
                {
                    Need(extra.Where(k=>k.Table=="s").Select(k=>k.Id).Distinct().SequenceEqual([sy])&&extra.Where(k=>k.Table=="p").Select(k=>k.Id).Distinct().Order().SequenceEqual(pids.Order())&&extra.All(k=>k.Table is "s" or "p"),"wrong native new-section identities");
                    Need(actual[("s",sy,"name")].MatchesNative(newSection)&&actual[("s",sy,"order")].MatchesNative(proof.Order),"wrong native new section/order");
                    for(int i=0;i<newRows.Length;i++)
                    {
                        var e=newRows[i];long pid=pids[i];SqlWriteValue V(string f)=>actual[("p",pid,f)];string raw=(string)V("extra_json").Value!;var json=JsonNode.Parse(raw)!;
                        long? parent=e.ParentOrdinal==0?null:pids[e.ParentOrdinal-1];
                        Need(V("system_id").MatchesNative(sy)&&V("parent_id").MatchesNative(parent)&&V("stage_src").Value is null&&V("order").MatchesNative(i)&&V("catalog_item_id").MatchesNative(e.KnownCatalog??catalogId)&&V("source_row").MatchesNative((long)e.SourceRow)&&
                            V("name").MatchesNative(e.Name)&&V("unit").MatchesNative(e.Unit)&&V("qty").MatchesNative((double)e.Qty)&&V("price").MatchesNative((double)e.Sale)&&V("purchase_price").MatchesNative((double)e.Purchase)&&V("note").MatchesNative(e.Note)&&ExcelSourceIdentity.Valid(raw)&&ExcelSourceIdentity.FirstName(raw)==e.Name&&json["excel_imported_qty"]?.GetValue<string>()==e.Qty.ToString(System.Globalization.CultureInfo.InvariantCulture)&&
                            new[]{"qa_proc","qa_acts","qa_movements","qa_shipments"}.All(f=>V(f).MatchesNative(0L)),"native generated row/provenance/stock differs: "+e.SourceRow);
                        // The native aggregate qa_links counts direct children OR stage-source references.
                        // Every own child's parent_id and null stage_src are proved above. Thus precisely
                        // the expected own child count also proves no additional incoming reference.
                        Need(V("qa_links").MatchesNative(newRows.LongCount(child=>child.ParentOrdinal==i+1)),"unexpected incoming link count: "+e.SourceRow);
                        var shown=Shown().PositionsInOrder.Single(p=>p.Id==pid);
                        Need(shown.SystemId==sy&&shown.ParentPositionId==parent&&shown.Qty==e.Qty&&shown.Price==e.Sale&&shown.PurchasePrice==e.Purchase&&shown.Note==e.Note,"visible generated physical row differs: "+e.SourceRow);
                    }
                }
                else Need(extra.Length==0,"own Undo left generated section or row");
                Need(Shown().Systems==(inserted?22:21)&&Shown().Positions==(inserted?48+appendedCount:48)&&Shown().Totals.Materials==importedTotals.Materials+(inserted?materialsDelta:0m)&&pids.All(pid=>Shown().PositionsInOrder.Any(p=>p.Id==pid)==inserted),"visible exact new-section/Undo projection differs");
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                {SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);var native=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();Need(native.Totals==Shown().Totals&&native.Systems==Shown().Systems&&native.Positions==Shown().Positions,"canonical native/visible sums or structure differ");tx.Commit();}
                var labels=EstimateView.FormatEstimateMoneyLabels(Shown(),provisional:false);Need(Named<TextBlock>(page,"MaterialsText").Text==labels.Materials&&Named<TextBlock>(page,"TotalText").Text==labels.Total,"visible canonical sums differ");
                Console.WriteLine($"A1017_FRAME journal={j} inserted={inserted} section={sy} positions={string.Join(",",pids)} retained_catalog={catalogId} old_source_exact=true audit={audit}");
            }
            CheckHistory(History("_scopedUndo").Single(),2,true);
            void Inverse(bool undo,int j)
            {
                Click(Named<Button>(page,undo?"UndoButton":"RedoButton"));Program.PumpUntil(()=>Idle()&&History(undo?"_scopedUndo":"_scopedRedo").Length==0&&History(undo?"_scopedRedo":"_scopedUndo").Length==1,"actual own repeated new-section inverse");
                CheckHistory(History(undo?"_scopedRedo":"_scopedUndo").Single(),j,!undo);
            }
            Inverse(true,3);Inverse(false,4);Inverse(true,5);Need(allSections.Count==2&&allPositions.Count==2*appendedCount&&seen.Count==5&&CatalogFrame().Id==catalogId&&JournalCount(cs,nonce)==5,"final exact own history differs");
            if(foreignConflict)
            {
                phase=foreignUiRedo?"independent catalog rename then own actual toolbar Redo":"independent catalog rename then own stale native Redo";
                var undone=History("_scopedRedo").Single();Need(undone.Command.Adapter is SqlExcelAppendCommand {RemovesSection:true,SupportsOwnHistory:true}&&catalogId is >0&&catalogRaw is not null,"actual own J5 receipt absent");
                Button redoButton=Named<Button>(page,"RedoButton");
                Need(!foreignUiRedo||Idle()&&redoButton.IsVisible&&redoButton.IsEnabled&&History("_scopedUndo").Length==0&&
                    SqlWriteReceipt.IsConfirmed(session,undone.Command.Intent,undone.Result),"real own Redo unavailable before peer mutation");
                // The new UI variant neither constructs nor dispatches the stale inverse.
                SqlExcelAppendCommand? staleRedo=foreignUiRedo?null:((SqlExcelAppendCommand)undone.Command.Adapter).InvertSpecification(session,undone.Result);
                var stalePrepared=staleRedo is null?null:SqlWriteExecutor.Prepare(staleRedo.Intent,staleRedo);
                Guid peer=Guid.NewGuid();string peerName=newName+" peer",peerKey=Catalog.Key(peerName,newUnit);Need(peer!=session&&(foreignUiRedo||staleRedo is not null&&staleRedo.Intent.ClientSessionId==session&&!staleRedo.RemovesSection)&&CatalogFrame(peerName).Id is null,"distinct peer and absent replacement key required");
                // The peer uses the same standard reviewed catalog selection, receipt and
                // transaction executor as the user-facing catalog rename. No direct SQL DML.
                var rename=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                {
                    var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,lease.Cursor);
                    var card=SqlCatalogRenameCommand.ReadNative(conn,tx,catalogId!.Value,false,ct);
                    Need(cursor.IsCompletedContinuationOf(lease.Cursor)&&card is not null&&card.Item.Id==catalogId&&card.Item.Name==newName&&card.Item.Unit==newUnit&&card.Item.Key==newKey&&card.Item.Uses==0&&card.Positions.Count==0,"exact orphaned common card/peer cursor differs");
                    var entry=new SqlServerWorkspaceNavigation.CatalogEntry(card!.Item.Id,newName,newUnit,0m,0m,0);
                    var basis=SqlCatalogRenameCommand.ForSelection(conn,tx,nonce,cursor,entry,ct);
                    Need(basis is not null&&basis.Item==card.Item&&SqlCatalogRenameCommand.Reversible(basis.Item),"ordinary typed foreign rename basis unavailable");
                    return SqlCatalogRenameCommand.FromEditor(basis!,peerName,newUnit,Guid.NewGuid(),peer)??throw new InvalidOperationException("foreign rename is empty");
                },default).GetAwaiter().GetResult();
                var peerPrepared=SqlWriteExecutor.Prepare(rename.Intent,rename);var peerRenameResult=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,peerPrepared)).GetAwaiter().GetResult();
                Need(SqlWriteReceipt.IsConfirmed(peer,rename.Intent,peerRenameResult)&&!peerRenameResult.AlreadyRecorded&&JournalCount(cs,nonce)==6,"foreign catalog rename not confirmed exactly once");
                SqlWriteExecutionResult? refusal=null;
                string JournalAndAudit()
                {
                    using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
                    using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                    using var cmd=new SqlCommand("""
                        SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.gmc_write_operations ORDER BY operation_id FOR JSON PATH,INCLUDE_NULL_VALUES)),2),
                               CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.change_log ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2);
                        """,conn,tx);
                    using var r=cmd.ExecuteReader();Need(r.Read(),"missing durable journal/audit frame");string value=r.GetString(0)+"/"+r.GetString(1);
                    Need(!r.Read()&&!r.NextResult(),"ambiguous durable journal/audit frame");r.Close();tx.Commit();return value;
                }
                SqlWriteFeedCursor ReadPeerCursor()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,rename.Original.Cursor),default).GetAwaiter().GetResult();
                SqlWriteFeedCursor? peerCursor=foreignUiRedo?ReadPeerCursor():null;
                string? j6=foreignUiRedo?JournalAndAudit():null;
                bool OwnerFeedObserved()=>Member(page,"_scopedFeedCursor") is SqlWriteFeedCursor feed&&feed.IsCompletedContinuationOf(peerCursor);
                bool OwnerReadbackObserved()=>Member(page,"_scopedCursor") is SqlWriteFeedCursor read&&read.IsCompletedContinuationOf(peerCursor);
                if(foreignUiRedo)
                {
                    phase="actual stale toolbar Redo after independent retained catalog rename";
                    const string missingKey="Отсутствует точное соответствие в каталоге";
                    var recovery=Field<CellEditRecoveryLedger>(page,"_cellRecovery");
                    Need(recovery.Count==0&&redoButton.IsVisible&&redoButton.IsEnabled&&History("_scopedRedo") is [var prior]&&
                        ReferenceEquals(prior.Command,undone.Command)&&ReferenceEquals(prior.Result,undone.Result)&&peerCursor is not null&&
                        Member(page,"_scopedFeedCursor") is SqlWriteFeedCursor beforePeer&&peerCursor.Version>beforePeer.Version&& !OwnerFeedObserved(),
                        "the exact stale enabled UI history must still belong to J5 before the actual click");
                    int nativeRefusal=0;
                    void Observe(object? _,System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
                    {
                        if(args.Exception is SqlException sql&&sql.Errors.Cast<SqlError>().Any(e=>e.Number==51007&&e.Message==missingKey))
                            Interlocked.Exchange(ref nativeRefusal,1);
                    }
                    AppDomain.CurrentDomain.FirstChanceException+=Observe;
                    try
                    {
                        Console.WriteLine($"A1017_UI_STALE peer_op={rename.Intent.OperationId} owner={session} peer={peer} journal=6 before_actual_redo=true");Console.Out.Flush();
                        Click(redoButton); // exactly one real button click; no test-side inverse/dispatch/retry
                        Program.PumpUntil(()=>Volatile.Read(ref nativeRefusal)==1&&Member(page,"_scopedUnresolved") is null&&
                            page.CanOfferDocumentSwitchRecovery&&OwnerReadbackObserved()&&OwnerFeedObserved(),"actual toolbar Redo SQL refusal, authoritative readback and recovery");
                    }
                    finally{AppDomain.CurrentDomain.FirstChanceException-=Observe;}
                    var rejected=recovery.Snapshot();
                    Need(rejected is [{UnknownCommit:false,Edit:{ContractId:Document,Field:"excel_spec_section",Label:"Повтор добавлений Excel"}}]&&
                        !string.IsNullOrWhiteSpace(rejected[0].Error)&&History("_scopedUndo").Length==0&&
                        History("_scopedRedo").Length<=1&&History("_scopedRedo").All(step=>ReferenceEquals(step.Command,undone.Command)&&ReferenceEquals(step.Result,undone.Result))&&
                        JournalCount(cs,nonce)==6&&JournalAndAudit()==j6&&Shown().Systems==21&&Shown().Positions==48&&Shown().Totals==importedTotals,
                        "stale toolbar Redo did not settle to the exact authoritative owner and definite recovery; no replay");
                    Console.WriteLine($"A1017_UI_REFUSED sql=51007 missing_retained_key=true exact_recovery=true owner_feed_observed=true journal_audit_exact=true redo_enabled_after_refusal={redoButton.IsEnabled}");
                    // Resolve only the explicitly rejected input through the real report. No
                    // clipboard overwrite, recovery field mutation, history injection or resend.
                    Window? report=null;int reportStage=0;
                    var recoveryMenu=Menu(t=>t=="Несохранённые правки…");
                    Drive("actual definite rejected Redo recovery report discard",()=>recoveryMenu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),
                        ()=>reportStage==2&&report is {IsVisible:false}&&Idle(),()=>
                        {
                            if(reportStage==0)
                            {
                                report=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&ReferenceEquals(w.Owner,window)&&w.Title=="Несохранённые правки");
                                if(report is null)return;
                                var box=Visuals<TextBox>(report).Single();
                                Need(box.IsReadOnly&&box.Text.Contains("excel_spec_section",StringComparison.Ordinal)&&box.Text.Contains("Повтор добавлений Excel",StringComparison.Ordinal)&&
                                    box.Text.Contains("Правка отклонена или не отправлена.",StringComparison.Ordinal)&&!box.Text.Contains("Исход записи неизвестен.",StringComparison.Ordinal),"wrong definite recovery report");
                                reportStage=1;report.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Visuals<Button>(report).Single(b=>Equals(b.Content,"Отбросить")))));return;
                            }
                            if(reportStage==1&&report is not null&&ApproveText(thread,report,"Несохранённые правки",
                                body=>body.Contains("Отбросить сохранённый список введённых значений?",StringComparison.Ordinal)))reportStage=2;
                        });
                    Need(recovery.Count==0&&!page.HasCellRecovery&&Member(page,"_scopedUnresolved") is null&&OwnerReadbackObserved()&&OwnerFeedObserved()&&
                        History("_scopedUndo").Length==0&&History("_scopedRedo").Length<=1&&History("_scopedRedo").All(step=>ReferenceEquals(step.Command,undone.Command)&&ReferenceEquals(step.Result,undone.Result))&&
                        JournalCount(cs,nonce)==6&&JournalAndAudit()==j6,"explicit recovery discard changed actual terminal state");
                    Console.WriteLine($"A1017_UI_REDO_TERMINAL journal=6 journal_audit={j6} exact_readback=true redo_enabled_after_discard={redoButton.IsEnabled}");
                }
                else
                {
                    // Preserve the already accepted distinct native-only negative mode.
                    refusal=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,stalePrepared!)).GetAwaiter().GetResult();
                    Need(refusal.State==SqlWriteExecutionState.Rejected&&refusal.HasConsistentEvidence&&refusal.Receipt is null&&!refusal.AlreadyRecorded&&JournalCount(cs,nonce)==6,
                        "stale own Redo did not conclusively refuse: "+refusal.State+" "+refusal.ErrorType+" "+refusal.SqlErrorNumber);
                }
                using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    using(var cmd=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations",conn,tx))using(var r=cmd.ExecuteReader())
                    {
                        var actualOwn=new HashSet<Guid>();int peerCount=0;
                        while(r.Read())
                        {
                            Guid op=r.GetGuid(0),author=r.GetGuid(1);Need(r.GetInt32(3)==1&&r.GetByte(4)==1&&(staleRedo is null||op!=staleRedo.Intent.OperationId),"unexpected applied/fenced stale operation");
                            if(author==session){Need(seen.Contains(op)&&actualOwn.Add(op)&&!r.IsDBNull(6),"original own journal changed");continue;}
                            Need(author==peer&&op==rename.Intent.OperationId&&++peerCount==1&&r.IsDBNull(6)&&((byte[])r.GetValue(2)).SequenceEqual(Convert.FromHexString(rename.Intent.RequestFingerprint)),"unexpected foreign journal receipt");
                            var decoded=SqlWriteReceiptCodec.Decode((byte[])r.GetValue(5),rename.Intent);
                            Need(SqlWriteReceipt.IsConfirmed(peer,rename.Intent,new(SqlWriteExecutionState.ConfirmedApplied,decoded)),"foreign durable receipt differs");
                        }
                        Need(actualOwn.SetEquals(seen)&&peerCount==1,"exact five original receipts and one peer receipt required");
                    }
                    var actualCard=SqlCatalogRenameCommand.ReadNative(conn,tx,catalogId!.Value,false,default);Need(actualCard is not null&&actualCard.Item==rename.Desired&&actualCard.Positions.Count==0,"peer card not retained or original links changed");
                    tx.Commit();
                }
                var peerCatalog=CatalogFrame(peerName);Need(peerCatalog is {Count:5080,RetainedHash:CatalogHash}&&peerCatalog.Id==catalogId&&peerCatalog.Collateral.SequenceEqual(originalCatalog.Collateral)&&CatalogFrame().Id is null,"old key resurrected or another common card changed");
                var expectedCard=JsonNode.Parse(catalogRaw!)![0]!;expectedCard["name"]=peerName;expectedCard["key"]=peerKey;
                Need(JsonNode.DeepEquals(expectedCard,JsonNode.Parse(peerCatalog.Raw!)![0]),"peer card raw values other than key/name changed");
                var post=ReadImage(cs,nonce);Need(post.Count==imported.Count&&imported.All(x=>post.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"stale native Redo changed original or generated graph");
                if(foreignUiRedo)
                {
                    Need(OwnerFeedObserved()&&OwnerReadbackObserved()&&JournalCount(cs,nonce)==6&&JournalAndAudit()==j6&&
                        Shown().Systems==21&&Shown().Positions==48&&Shown().Totals==importedTotals&&Idle(),"real UI refusal terminal differs");
                    Console.WriteLine($"A1017_UI_REDO PASS journal=6 own={session} peer={peer} peer_op={rename.Intent.OperationId} retained_catalog={catalogId} old_key_absent=true native_graph_exact=true ui_feed_observed=true ui_redo_submitted_once=true sql_refusal=51007");
                }
                else
                {
                    // Observe the actual feed, but do not submit a second Redo merely to see UI status.
                    peerCursor=ReadPeerCursor();
                    var until=System.Diagnostics.Stopwatch.StartNew();Program.PumpUntil(()=>OwnerFeedObserved()||until.Elapsed>=TimeSpan.FromSeconds(5),"observe peer catalog feed without new submission");
                    bool observed=OwnerFeedObserved();
                    Need(JournalCount(cs,nonce)==6,"unexpected additional journal after read-only UI observation");
                    Console.WriteLine($"A1017_FOREIGN PASS journal=6 own={session} peer={peer} peer_op={rename.Intent.OperationId} rejected_redo={staleRedo!.Intent.OperationId} rejection={refusal!.ErrorType}/{refusal.SqlErrorNumber} retained_catalog={catalogId} old_key_absent=true native_graph_exact=true ui_feed_observed={observed} ui_redo_enabled={redoButton.IsEnabled} ui_redo_submitted=false");
                }
                return 0;
            }
            Console.WriteLine($"A1017 PASS journal=5 families={families} physical_rows={appendedCount} initial={retainedId} retained_catalog={catalogId} new_sections={string.Join(",",allSections)} new_positions={string.Join(",",allPositions)} exact_unchanged_source=true exact_new_key_retained=true own_undo_redo_undo=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine($"A1017 RED phase={phase}; no replay: "+ex);if(marker is not null&&File.Exists(marker))Environment.Exit(1);return 1;}
        finally{window?.Close();app?.Shutdown();}
    }
}
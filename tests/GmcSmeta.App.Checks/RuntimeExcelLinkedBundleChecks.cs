using System.Collections.Concurrent;
using System.Data;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeExcelQuantityReviewChecks
{
    private const string BundleRoot=@"D:\GMC-S01-Dot-Cache-20261226\excel-linked-bundle-fixture-3012c",BundleDatabase="GmcSmetaPilot_Test_Dot_ExcelLinkedBundle_20261230C",BundleServer="WIN-03810OJ4GLM";
    private static readonly Guid BundleGuid=Guid.Parse("B1DF8E2C-66A3-4992-9756-5E1004B83D28");
    private const string BundleSha="F9DDED29FE82B957D9F4B3A9C196EB019086CE0C841F37B7D0332DC249C5073B",BundleObject="S01 QA965 Linked Bundle 3012A",BundleFile="linked-annex-ds-965.xlsx";
    private const string BundleDate="30.12.2026",BundleAgreement="QA965-3012",BundleConfirmation="\u0421\u043e\u0437\u0434\u0430\u043d\u0438\u0435 \u043e\u0431\u044a\u0435\u043a\u0442\u0430 \u0438 \u0434\u043e\u0433\u043e\u0432\u043e\u0440\u0430";
    private static readonly string[] BundleSheets=["ANNEX-A","ANNEX-B","DOP-A","DOP-B"],BundleKinds=["main","main","dop","dop"],BundleNumbers=[BundleAgreement,BundleAgreement,"QA965-D1","QA965-D2"];
    private static readonly string[] BundleOrderedSheets=["ANNEX-B","ANNEX-A","DOP-A","DOP-B"];
    private const int BundleRows=650,BundlePositions=4*BundleRows;
    private static readonly IReadOnlyDictionary<string,long> BundleAdditions=new Dictionary<string,long>(StringComparer.Ordinal)
    { ["objects"]=1,["agreements"]=1,["contracts"]=4,["systems"]=4,["positions"]=BundlePositions,["catalog_items"]=BundlePositions,["change_log"]=5 };
    private sealed record BundleTable(long Rows,long Total,long? OriginalMax,string NativeHash);
    private sealed record BundleColumn(string Name,int KeyOrder);
    private static string BundleId(string text)=>"["+text.Replace("]","]]")+"]";

    // Preserve all 39 original non-meta native images with the existing raw
    // MigrationValueHash codec, including peer agreements, signatures, supplier
    // and position graphs. Meta is checked by exact external SQL; the strict
    // product runner must not read or write meta.rev. Only known append-only
    // tables may exclude their positively generated new ID tail.
    private static IReadOnlyDictionary<string,BundleTable> BundleNative(string cs,string nonce,IReadOnlyDictionary<string,BundleTable>? original=null)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var schema=new Dictionary<string,List<BundleColumn>>(StringComparer.Ordinal);
        using(var cmd=new SqlCommand("""
            SELECT SCHEMA_NAME(t.schema_id),t.name,c.name,COALESCE(k.key_ordinal,0)
            FROM sys.tables t JOIN sys.columns c ON c.object_id=t.object_id
            LEFT JOIN sys.indexes pk ON pk.object_id=t.object_id AND pk.is_primary_key=1
            LEFT JOIN sys.index_columns k ON k.object_id=pk.object_id AND k.index_id=pk.index_id AND k.column_id=c.column_id
            WHERE t.is_ms_shipped=0 ORDER BY t.schema_id,t.name,c.column_id;
            """,conn,tx))
        using(var rd=cmd.ExecuteReader())
        {
            while(rd.Read())
            {
                Need(rd.GetString(0)=="dbo","unexpected non-dbo fixture table");var table=rd.GetString(1);
                if(SqlRuntimeInstaller.AddedTables.Contains(table,StringComparer.Ordinal))continue;
                if(!schema.TryGetValue(table,out var columns))schema.Add(table,columns=[]);
                columns.Add(new(rd.GetString(2),Convert.ToInt32(rd.GetValue(3))));
            }
            Need(!rd.NextResult(),"extra schema result");
        }
        Need(schema.Remove("meta")&&schema.Count==39&&BundleAdditions.Keys.All(schema.ContainsKey)&&
            (original is null||schema.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(original.Keys)),"original native table set changed");
        var result=new Dictionary<string,BundleTable>(StringComparer.Ordinal);
        foreach(var (table,columns) in schema)
        {
            var order=columns.Where(c=>c.KeyOrder>0).OrderBy(c=>c.KeyOrder).ToArray();Need(order.Length>0,"missing native PK: "+table);
            string full="[dbo]."+BundleId(table);long? oldMax=null;long total;
            bool appended=BundleAdditions.ContainsKey(table);
            using(var cmd=new SqlCommand("SELECT COUNT_BIG(*)"+(appended?",COALESCE(MAX(id),0)":"")+" FROM "+full,conn,tx){CommandTimeout=60})
            using(var rd=cmd.ExecuteReader())
            {
                Need(rd.Read(),"missing native count");total=rd.GetInt64(0);
                if(appended){Need(order is [{Name:"id"}],"non-single append identity");oldMax=original is null?SqlInteger.ReadInt64(rd,1):original[table].OriginalMax;}
                Need(!rd.Read()&&!rd.NextResult(),"extra native count");
            }
            using var q=new SqlCommand{Connection=conn,Transaction=tx,CommandTimeout=60};
            string where=oldMax.HasValue?" WHERE id<=@max":"";if(oldMax.HasValue)q.Parameters.Add("@max",SqlDbType.BigInt).Value=oldMax.Value;
            q.CommandText="SELECT "+string.Join(",",columns.Select(c=>"CONVERT(varbinary(max),"+BundleId(c.Name)+")"))+" FROM "+full+where+" ORDER BY "+string.Join(",",order.Select(c=>BundleId(c.Name)));
            using var reader=q.ExecuteReader(CommandBehavior.SequentialAccess);using var hash=new MigrationValueHash();long rows=0;
            while(reader.Read()){for(int c=0;c<columns.Count;c++)hash.Append(reader.IsDBNull(c)?null:reader.GetFieldValue<byte[]>(c));rows++;}
            Need(!reader.NextResult(),"extra native rows");result.Add(table,new(rows,total,oldMax,hash.Finish()));
        }
        tx.Commit();return result;
    }

    private static void BundlePreserved(IReadOnlyDictionary<string,BundleTable> before,IReadOnlyDictionary<string,BundleTable> after,bool created)
    {
        Need(before.Count==after.Count&&before.All(p=>after.TryGetValue(p.Key,out var value)&&value.Rows==p.Value.Rows&&value.OriginalMax==p.Value.OriginalMax&&value.NativeHash==p.Value.NativeHash&&
            value.Total==p.Value.Total+(created?BundleAdditions.GetValueOrDefault(p.Key):0)),"native original/append counts differ: "+string.Join(",",before.Where(p=>!after.TryGetValue(p.Key,out var value)||value.Rows!=p.Value.Rows||value.NativeHash!=p.Value.NativeHash||value.Total!=p.Value.Total+(created?BundleAdditions.GetValueOrDefault(p.Key):0)).Select(p=>p.Key)));
    }

    private static (long Object,long Agreement,long[] Docs) ProveBundle( string cs,string nonce,Guid epoch,Guid session,SqlExcelCreateCommand.Basis basis,ExcelImportChoice[] choices,string path,
        IReadOnlyDictionary<string,BundleTable> before)
    {
        SqlExcelCreateCommand expected;SqlWriteExecutionResult confirmed;long owner,legal;long[] docs;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using(var cmd=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,notification,generated_identity FROM dbo.gmc_write_operations;",conn,tx))
            using(var rd=cmd.ExecuteReader())
            {
                Need(rd.Read()&&rd.GetGuid(1)==session&&rd.GetInt32(3)==SqlWriteReceiptCodec.Version&&rd.GetByte(4)==1&&!rd.IsDBNull(7),"sole exact own compound receipt absent");
                expected=new SqlExcelCreateCommand(nonce,basis,path,choices,rd.GetGuid(0),session,BundleObject,BundleSha);
                var intent=expected.Intent;var decoded=SqlWriteReceiptCodec.Decode((byte[])rd[5],intent);var payload=(byte[])rd[7];
                var receipt=new SqlWriteReceipt(intent,decoded.Changes){GeneratedIdentity=payload};
                Need(((byte[])rd[2]).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&((byte[])rd[6]).SequenceEqual(SqlWriteNotificationCodec.Encode(receipt,epoch))&&
                    decoded.Changes.Count==1&&decoded.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Object,1,"excel_create_object_operation")&&
                    decoded.Changes[0].Before.Equals(intent.Changes.Single().Expected)&&decoded.Changes[0].After.Equals(intent.Changes.Single().Desired)&&!rd.Read(),"own request/receipt/notification or J1 count differs");
                var generated=SqlExcelCreateCommand.ReadNewObjectIds(intent,nonce,payload,payload,5,withAgreement:true);owner=generated.ObjectId;legal=generated.ContractIds[0];docs=generated.ContractIds[1..];
                confirmed=new(SqlWriteExecutionState.ConfirmedApplied,receipt);
                Need(owner>before["objects"].OriginalMax&&legal>before["agreements"].OriginalMax&&docs.Length==4&&docs.Distinct().Count()==4&&docs.All(id=>id>before["contracts"].OriginalMax),"receipt did not identify strictly new native object/agreement/documents");
                Console.WriteLine($"R44.965 confirmed operation={intent.OperationId:N} owner={owner} legal={legal} docs={string.Join(',',docs)} receipt={payload.Length}B");
            }
            var draft=SqlExcelCreateCommand.FirstMainDraft(owner,BundleObject,choices[0]);
            _=SqlEmptyObjectAgreementCreate.VerifyCreated(conn,tx,owner,legal,draft,linkedMain:docs[0],documents:docs);
            for(int i=0;i<choices.Length;i++)
            {
                var choice=choices[i].UseFirstImportedMain?SqlServerExcelImport.BindNewMain(choices[i],docs[0],choices[0].CompanyId):choices[i];
                Need(SqlServerExcelImport.MatchesFirstMainHeader(conn,tx,docs[i],owner,legal,BundleFile,choice,basis.VatForCreate,i+1,choices[0]),"exact native linked document header differs");
            }
            using(var cmd=new SqlCommand("""
                SELECT c.id,c.source_sheet,c.kind,c.base_contract_id,c.agreement_id,c.company_id,c.[order],s.id,s.name,s.[order],s.parent_id,
                    p.id,p.[order],p.source_row,p.name,p.unit,p.qty,p.price,p.note,p.parent_id,p.stage_src,p.area_manual,p.out_of_kp,p.purchase_price,p.work_price,p.formulas,
                    ci.id,ci.[key],p.num,p.basis,p.extra_json
                FROM dbo.contracts c JOIN dbo.systems s ON s.contract_id=c.id JOIN dbo.positions p ON p.system_id=s.id
                JOIN dbo.catalog_items ci ON ci.id=p.catalog_item_id WHERE c.object_id=@owner ORDER BY c.[order],p.[order],p.id;
                """,conn,tx))
            {
                cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner;using var rd=cmd.ExecuteReader();var positions=new HashSet<long>();var catalog=new HashSet<long>();var systems=new HashSet<long>();
                for(int d=0;d<choices.Length;d++)
                {
                    var choice=choices[d];var section=choice.Block.Sections.Single();long? previousSystem=null;
                    for(int i=0;i<BundleRows;i++)
                    {
                        var row=section.Positions[i];Need(rd.Read(),"native import is missing rows");long sys=SqlInteger.ReadInt64(rd,7),pos=SqlInteger.ReadInt64(rd,11),cat=SqlInteger.ReadInt64(rd,26);
                        Need(SqlInteger.ReadInt64(rd,0)==docs[d]&&rd.GetString(1)==BundleOrderedSheets[d]&&rd.GetString(2)==choice.Kind&&
                            (choice.Kind=="dop"?!rd.IsDBNull(3)&&SqlInteger.ReadInt64(rd,3)==docs[0]:rd.IsDBNull(3))&&SqlInteger.ReadInt64(rd,4)==legal&&SqlInteger.ReadInt64(rd,5)==basis.CompanyId&&SqlInteger.ReadInt32(rd,6)==d+1&&
                            sys>before["systems"].OriginalMax&&(!previousSystem.HasValue||sys==previousSystem)&&rd.GetString(8)==section.Name&&SqlInteger.ReadInt32(rd,9)==0&&rd.IsDBNull(10)&&
                            pos>before["positions"].OriginalMax&&positions.Add(pos)&&SqlInteger.ReadInt32(rd,12)==i&&SqlInteger.ReadInt32(rd,13)==row.SourceRow&&rd.GetString(14)==row.Name&&rd.GetString(15)==row.Unit&&
                            BitConverter.DoubleToInt64Bits(rd.GetDouble(16))==BitConverter.DoubleToInt64Bits((double)row.Quantity)&&BitConverter.DoubleToInt64Bits(rd.GetDouble(17))==BitConverter.DoubleToInt64Bits((double)row.Price)&&rd.GetString(18)==row.Note&&
                            rd.IsDBNull(19)&&rd.IsDBNull(20)&&rd.IsDBNull(21)&&!SqlFlag.Read(rd,22)&&rd.IsDBNull(23)&&rd.IsDBNull(24)&&rd.GetString(25)==""&&cat>before["catalog_items"].OriginalMax&&catalog.Add(cat)&&
                            rd.GetString(27)==Catalog.Key(row.Name,row.Unit)&&rd.GetString(28)==row.Number&&rd.GetString(29)==""&&rd.GetString(30)==ExcelSourceIdentity.InitialFromCells(row.Extra,row.Name,row.Quantity),"native linked root differs at "+choice.Block.Sheet+"/"+i);
                        if(!previousSystem.HasValue){Need(systems.Add(sys),"shared section across documents");previousSystem=sys;}
                    }
                }
                Need(!rd.Read()&&!rd.NextResult()&&positions.Count==BundlePositions&&catalog.Count==BundlePositions&&systems.Count==4,"extra native rows or duplicate physical IDs");
            }
            using(var cmd=new SqlCommand("""
                SELECT COUNT(*) FROM dbo.change_log WHERE id>@audit AND object_id=@owner AND
                  ((entity=N'object' AND entity_id=@owner AND action=N'create' AND contract_id IS NULL)
                   OR (entity=N'contract' AND action=N'import' AND contract_id=entity_id AND contract_id IN(SELECT id FROM dbo.contracts WHERE object_id=@owner)));
                """,conn,tx))
            {cmd.Parameters.AddWithValue("@audit",before["change_log"].OriginalMax!.Value);cmd.Parameters.AddWithValue("@owner",owner);Need(Equals(cmd.ExecuteScalar(),5),"native import audit not exactly object + four documents");}
            tx.Commit();
        }
        var result=Wait(expected.ReadConfirmedAsync(cs,session,confirmed),"official compound receipt readback");Need(!result.Superseded&&result.ObjectId==owner&&result.Count==4,"reopened compound receipt not authoritative");
        return (owner,legal,docs);
    }

    internal static int RunLinkedBundle(string manifestPath)
    {
        Application? app=null;MainWindow? shell=null;string phase="preflight";var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        using var watch=new System.Threading.Timer(_=>{Console.Error.WriteLine("R44.965 TIMEOUT phase="+phase+"; inspect exact native journal; never replay");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(300),Timeout.InfiniteTimeSpan);
        try
        {
            var marker=Path.Combine(BundleRoot,"linked-bundle-wpf-attempt.json");var dep=Env("GMC_FINALQA_EXCEL_LINKED_BUNDLE_DEPLOYMENT");var epochText=Env("GMC_FINALQA_EXCEL_LINKED_BUNDLE_EPOCH");
            Need(Env("GMC_INPUT_FINAL_QA_EXCEL_LINKED_BUNDLE")=="1"&&Env("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.MachineName==BundleServer&&
                Path.GetFullPath(manifestPath)==Path.Combine(BundleRoot,"approved-target.json")&&Guid.ParseExact(Env("GMC_FINALQA_EXCEL_LINKED_BUNDLE_GUID"),"N")==BundleGuid&&
                SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(dep)&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(epochText)&&!File.Exists(marker),"exact pristine isolated combined Excel fixture required");
            var epoch=Guid.ParseExact(epochText,"N");string T(JsonElement e,string k)=>e.GetProperty(k).GetString()??"";
            using var approval=JsonDocument.Parse(File.ReadAllText(manifestPath));var m=approval.RootElement;var cs=T(m,"ConnectionString");string evidence=Path.Combine(BundleRoot,"runtime-evidence");
            Need(T(m,"Server")==BundleServer&&T(m,"Database")==BundleDatabase&&Guid.Parse(T(m,"DatabaseGuid"))==BundleGuid&&T(m,"EvidenceDirectory")==evidence,"wrong exact approved target");
            using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(evidence,"installation-status.json")));var st=install.RootElement;
            Need(T(st,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&T(st,"Server")==BundleServer&&T(st,"Database")==BundleDatabase&&Guid.Parse(T(st,"DatabaseGuid"))==BundleGuid&&T(st,"Deployment")==dep&&Guid.Parse(T(st,"Epoch"))==epoch&&st.GetProperty("ContractVersion").GetInt32() is (1 or 2)&&st.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong official installation evidence");
            var target=new SqlRuntimeInstallTarget(cs,BundleServer,BundleDatabase,BundleGuid);using(var conn=new SqlConnection(target.ConnectionString)){conn.Open();target.RequireIdentity(conn);}
            var path=Path.Combine(BundleRoot,BundleFile);using var wm=JsonDocument.Parse(File.ReadAllText(Path.Combine(BundleRoot,"workbook-manifest.json")));var book=wm.RootElement;
            Need(T(book,"Scenario")=="SYNTHETIC_2600_LINKED_BUNDLE_FUNCTIONAL_NOT_HISTORICAL_OR_LATENCY"&&Guid.Parse(T(book,"DatabaseGuid"))==BundleGuid&&T(book,"File")==path&&T(book,"Sha256")==BundleSha&&T(book,"Object")==BundleObject&&T(book,"Agreement")==BundleAgreement&&T(book,"BaseSheet")=="ANNEX-B"&&new FileInfo(path).Length==89596&&book.GetProperty("Length").GetInt64()==89596,"wrong isolated source workbook binding");
            var (sha,parsed)=ExcelWorkbookReader.ReadWithFingerprint(path,default);
            Need(sha.Equals(BundleSha,StringComparison.OrdinalIgnoreCase)&&parsed.Blocks.Count==4&&parsed.Blocks.Select(b=>b.Sheet).SequenceEqual(BundleSheets),"frozen workbook parser sheet order differs");
            for(int d=0;d<4;d++)
            {
                var b=parsed.Blocks[d];char letter=(char)('A'+d);int price=11+d;var s=b.Sections.Single();
                Need(b.Kind==BundleKinds[d]&&b.Number==BundleNumbers[d]&&b.Date==BundleDate&&b.Ok&&!b.HasWork&&!b.HasUnusableFormulaCache&&b.PositionCount==BundleRows&&b.CalculatedTotal==BundleRows*2m*price&&
                    s.Name==$"P{d+1} QA965 section {letter}"&&s.Positions.Select((row,i)=>row.Name==$"S01 QA965 item {letter} {i+1:0000}"&&row.Unit=="\u0448\u0442"&&row.Number==(i+1).ToString(System.Globalization.CultureInfo.InvariantCulture)&&row.Quantity==2m&&row.Price==price&&row.Note==$"QA965 note {letter} {i+1:0000}"&&row.SourceRow==i+4&&row.Children.Count==0&&row.PurchasePrice is null&&row.WorkPrice is null).All(x=>x),"exact real parser shape differs: "+b.Sheet);
            }
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,dep,epoch,default).GetAwaiter().GetResult();var nonce=lease.Nonce;using var strict=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            Need(nonce==dep&&lease.Cursor.ProtocolEpoch==epoch&&!lease.Cursor.IsPartial&&JournalCount(cs,nonce)==0&&lease.Objects.All(o=>o.Name!=BundleObject),"exact fresh workspace J0 differs");
            var native=BundleNative(cs,nonce);Need(native["objects"].Rows==25&&native["contracts"].Rows==54&&native["agreements"].Rows==13&&native["positions"].Rows==20983&&native["catalog_items"].Rows==5079&&native["change_log"].Rows==27657,"original pristine native counts differ");
            var basis=SqlExcelCreateCommand.CaptureAsync(cs,nonce,null,lease.Cursor).GetAwaiter().GetResult();
            if(!(basis.CanCreateFirstMain&&basis.CompanyId>0&&basis.ObjectId==0&&basis.Legal.Count==0&&basis.Bases.Count==0&&basis.Members.Count==0))
            {
                // Diagnostic on refusal only. Use the same product predicates;
                // do not infer availability from an adapter row alone.
                var metadata=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>new
                {
                    FirstMainRanges=SqlExcelCreateCommand.ReviewedLegalShape(conn,tx,ct,ds:true,firstMain:true),
                    TrustedOwnerKeys=SqlServerExcelImport.HasOwnedObjectForeignKeys(conn,tx),
                    NewMainAvailable=SqlExcelCreateCommand.NewMainAvailable(conn,tx,ct)
                },default).GetAwaiter().GetResult();
                throw new InvalidOperationException($"exact standard MAIN+DS new-object capability absent: firstMain={basis.CanCreateFirstMain} company={basis.CompanyId} owner={basis.ObjectId} legal={basis.Legal.Count} bases={basis.Bases.Count} members={basis.Members.Count}; firstMainRanges={metadata.FirstMainRanges} trustedOwnerKeys={metadata.TrustedOwnerKeys} newMainAvailable={metadata.NewMainAvailable}. Inspect --legal-history-ranges-status; never bypass or replay.");
            }
            using(var mark=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))JsonSerializer.Serialize(mark,new{BundleGuid,dep,epoch,BundleSha,started=DateTime.UtcNow});
            File.WriteAllText(Path.Combine(BundleRoot,"postinstall-original-native.json"),JsonSerializer.Serialize(native));
            var profile=Path.Combine(BundleRoot,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");app=Program.CreateApplication();GridEditInteraction.Install();shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));shell.InitializeWorkspaceNavigation();shell.Show();Need(Wait(shell.InitializeWorkspaceAsync(offerRetry:false),"actual bundle workspace"),"workspace failed");
            var button=Named<Button>(shell,"SidebarImportButton");Need(button.Command is RoutedCommand&&ReferenceEquals(button.Command,shell.FindResource("ShellExcelImportCommand")),"shared real picker toolbar route absent");var command=(RoutedCommand)button.Command!;
            bool Idle()=>Member(shell,"_excelCreateBusy") is false&&Member(shell,"_excelCreatePending") is null;
            bool Ready()=>Idle()&&button.IsVisible&&button.IsEnabled&&command.CanExecute(button.CommandParameter,button.CommandTarget??button);
            uint thread=GetCurrentThreadId();string pickerTitle=MainWindow.CreateExcelCreatePicker().Title;var session=Field<Guid>(shell,"_excelCreateSession");
            SqlExcelCreateCommand.Basis? submittedBasis=null;ExcelImportChoice[]? submittedChoices=null;
            // After one actual Yes, keep a bounded diagnostic for the existing
            // protected command only. Never use a caught exception as a reason
            // to replay a write. C's consumed marker still blocks this binary.
            int observeSubmission=0,observedCount=0;
            var firstChance=new ConcurrentQueue<string>();var statusChanges=new HashSet<string>(StringComparer.Ordinal);
            string WriteState()=> $"busy={Member(shell,"_excelCreateBusy")} pending={Member(shell,"_excelCreatePending") is not null} root_enabled={Named<UIElement>(shell,"RootLayout").IsEnabled} status={Named<TextBlock>(shell,"StatusText").Text}";
            void Observe(object? _,FirstChanceExceptionEventArgs args)
            {
                if(Volatile.Read(ref observeSubmission)==0||args.Exception is not (SqlException or SqlWriteDependencyException or DBConcurrencyException or InvalidOperationException or ArgumentException or InvalidDataException))return;
                var ex=args.Exception;var stack=ex.StackTrace??"";
                var relevant=stack.Contains("SqlExcelCreateCommand",StringComparison.Ordinal)||stack.Contains("SqlServerExcelImport",StringComparison.Ordinal)||stack.Contains("SqlServerExcelPositionBatch",StringComparison.Ordinal)||stack.Contains("SqlEmptyObjectAgreementCreate",StringComparison.Ordinal)||stack.Contains("RunOwnedExcelCreateAsync",StringComparison.Ordinal)||stack.Contains("SqlWriteExecutor",StringComparison.Ordinal)||stack.Contains("SqlWriteReceiptStore",StringComparison.Ordinal);
                if(!relevant||Interlocked.Increment(ref observedCount)>32)return;
                // The exact fixture is synthetic. Log exact reviewed SQL guard
                // text, but do not dump arbitrary provider data or native rows.
                var message=ex.Message;
                if(ex is SqlException sql&&sql.Number is not (51000 or 51001 or 51002 or 51003 or 51004 or 51005 or 51006 or 51007 or 51008 or 51009 or 51010))message="provider_message_sha="+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(message)));
                string code=ex is SqlException err?$" SQL={err.Number}":"";
                var frame=stack.Split('\n').FirstOrDefault(line=>line.Contains("GmcSmeta.",StringComparison.Ordinal))?.Trim()??"no_product_frame";
                firstChance.Enqueue($"{ex.GetType().Name}{code} {message} | {frame}");
            }
            void TraceSubmission(ExcelImportPreviewWindow? preview)
            {
                if(Volatile.Read(ref observeSubmission)==0)return;
                var state=$"preview_visible={preview?.IsVisible} preview_enabled={preview?.IsEnabled} "+WriteState();
                if(statusChanges.Count<32&&statusChanges.Add(state))Console.WriteLine("R44.965 post-Yes "+state);
                while(firstChance.TryDequeue(out var line))Console.WriteLine("R44.965_FIRST_CHANCE "+line);
            }
            void Modal(bool submit)
            {
                phase=submit?"actual linked import second picker":"actual linked import Cancel picker";
                CommandManager.InvalidateRequerySuggested();Program.PumpUntil(Ready,"actual sidebar file import readiness");
                int stage=0;Exception? failure=null;ExcelImportPreviewWindow? preview=null;var reported=new HashSet<string>();
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                bool Summary(string text)=>text.Contains(BundleObject,StringComparison.Ordinal)&&text.Contains(BundleAgreement,StringComparison.Ordinal)&&text.Contains("\u041f\u0440\u0438\u043b\u043e\u0436\u0435\u043d\u0438\u0439 \u2014 2, \u0414\u0421 \u2014 2",StringComparison.Ordinal)&&text.Contains("\u043b\u0438\u0441\u0442 \u00abANNEX-B\u00bb",StringComparison.Ordinal);
                // A preview Confirm opens a nested modal synchronously. Posting
                // the real WPF button invocation lets this timer return before
                // the dialog opens, as in the actual legal-transfer QA driver.
                void InvokePreview(Button action)
                {
                    Need(action.IsEnabled&&action.IsVisible,"unavailable actual preview button");
                    var invoke=new ButtonAutomationPeer(action).GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                    Need(invoke is not null,"actual preview button invocation unavailable");invoke!.Invoke();
                }
                bool OwnedQuestionClosed()=>preview is not null&&preview.IsEnabled&&
                    !Application.Current.Windows.OfType<Window>().Any(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,preview));
                void CheckOwnedQuestion()
                {
                    var owned=Application.Current.Windows.OfType<Window>().Where(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,preview)).ToArray();
                    Need(owned.Length<=1&&owned.All(w=>w.Title==BundleConfirmation),"unexpected actual preview modal: "+string.Join(";",owned.Select(w=>w.Title)));
                }
                timer.Tick+=(_,_)=>
                {
                    try
                    {
                        if(stage==0){if(ChooseFile(thread,shell,path,reported,pickerTitle,exactTitle:true)){stage=1;phase="actual new-object Excel preview";}return;}
                        if(stage==1)
                        {
                            preview=Application.Current.Windows.OfType<ExcelImportPreviewWindow>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,shell));if(preview is null)return;
                            var actualBasis=Field<SqlExcelCreateCommand.Basis>(preview,"_ownedBasis");Need(actualBasis.CanCreateFirstMain&&actualBasis.CompanyId==basis.CompanyId,"actual preview capability differs");
                            var rows=Field<List<ExcelImportPreviewWindow.PreviewRow>>(preview,"_rows");Need(rows.Count==4&&rows.Select(r=>r.Sheet).SequenceEqual(BundleSheets)&&rows.All(r=>r.Selected&&r.Positions==BundleRows),"actual parsed four selected grid blocks absent");
                            var objects=Field<ComboBox>(preview,"_objects");objects.SelectedIndex=0;Need(preview.ObjectId is null,"new object actual choice unavailable");Field<TextBox>(preview,"_newName").Text=BundleObject;
                            var company=Field<ComboBox>(preview,"_annexCompany");Need(company.Items.Count==1&&company.Items[0] is CompanyInfo co&&co.Id==basis.CompanyId,"actual exact admitted company choice differs");company.SelectedIndex=0;
                            var baseDocs=Field<ComboBox>(preview,"_baseDocs");var confirm=Field<Button>(preview,"_confirm");
                            Need(baseDocs.Items.Count==2&&baseDocs.SelectedIndex==-1&&!confirm.IsEnabled,"linked import silently selected a base or enabled before explicit base");
                            var second=baseDocs.Items.Cast<object>().Single(x=>Member(x,"Row") is ExcelImportPreviewWindow.PreviewRow {Sheet:"ANNEX-B"});baseDocs.SelectedItem=second;
                            var choices=preview.Choices.ToArray();Need(confirm.IsEnabled&&choices.Select(c=>c.Block.Sheet).SequenceEqual(BundleOrderedSheets)&&SqlExcelCreateCommand.IsFirstMain(choices,actualBasis.CompanyId)&&choices.Count(c=>c.UseFirstImportedMain)==2,"actual second application base and DOP choices not exact");
                            if(!submit){stage=6;InvokePreview(Visuals<Button>(preview).Single(b=>b.IsCancel));return;}
                            Console.WriteLine($"R44.965 actual explicit second MAIN, preview confirm via UIA, current_cell={Field<DataGrid>(preview,"_table").CurrentCell.IsValid}");
                            stage=2;phase="actual linked bundle default No";InvokePreview(confirm);return;
                        }
                        if(stage==2&&preview is not null)
                        {
                            CheckOwnedQuestion();
                            if(ApproveText(thread,preview,BundleConfirmation,Summary,approve:false)){stage=3;Console.WriteLine("R44.965 actual exact owned default No selected");}
                            return;
                        }
                        if(stage==3&&preview is {IsVisible:true})
                        {
                            var confirm=Field<Button>(preview,"_confirm");if(!OwnedQuestionClosed()||!confirm.IsEnabled||!confirm.IsVisible)return;
                            Need(JournalCount(cs,nonce)==0&&preview.Choices.Select(c=>c.Block.Sheet).SequenceEqual(BundleOrderedSheets),"No changed native journal or chosen base");
                            Console.WriteLine("R44.965_NO_PASS actual question closed and J0 unchanged, explicit base retained");
                            stage=4;phase="actual compound Yes";InvokePreview(confirm);return;
                        }
                        if(stage==5){TraceSubmission(preview);return;}
                        if(stage==4&&preview is not null)CheckOwnedQuestion();
                        if(stage==4&&preview is not null&&ApproveText(thread,preview,BundleConfirmation,Summary,()=>
                        {
                            Need(JournalCount(cs,nonce)==0&&preview.ObjectId is null&&preview.NewObjectName==BundleObject,"compound submit not exact J0");
                            submittedBasis=Field<SqlExcelCreateCommand.Basis>(preview,"_ownedBasis").ForNewObject();submittedChoices=preview.Choices.ToArray();
                            Need(SqlExcelCreateCommand.IsFirstMain(submittedChoices,submittedBasis.CompanyId)&&submittedChoices.Select(c=>c.Block.Sheet).SequenceEqual(BundleOrderedSheets),"actual compound Yes changed frozen base");
                            Volatile.Write(ref observeSubmission,1);
                        })) {stage=5;phase="compound native receipt and publication";Console.WriteLine("R44.965 actual exact owned Yes selected once");return;}
                    }
                    catch(Exception ex){failure=ex;timer.Stop();Console.Error.WriteLine("R44.965 modal stage="+stage+" "+ex);Console.Error.Flush();Environment.Exit(1);}
                };
                if(submit)AppDomain.CurrentDomain.FirstChanceException+=Observe;
                timer.Start();try
                {
                    ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
                    Program.PumpUntil(()=>failure is not null||(!submit?stage==6&&preview is {IsVisible:false}&&Idle():stage==5&&preview is {IsVisible:false}&&Idle()&&Member(shell,"_objects") is List<ObjectRow> objects&&objects.Count(o=>o.Name==BundleObject)==1),submit?"actual linked bundle published":"actual linked bundle cancelled");
                }
                finally
                {
                    timer.Stop();if(submit){TraceSubmission(preview);AppDomain.CurrentDomain.FirstChanceException-=Observe;Volatile.Write(ref observeSubmission,0);}
                }
                if(failure is not null)throw new InvalidOperationException("Actual linked import failed",failure);
                Need(stage==(submit?5:6),"wrong actual import stage");
            }
            Modal(false);Need(JournalCount(cs,nonce)==0,"Cancel imported data");BundlePreserved(native,BundleNative(cs,nonce,native),false);Console.WriteLine("R44.965_CANCEL_PASS real preview cancel J0; all39 original native exact");
            Modal(true);Need(submittedBasis is not null&&submittedChoices is not null&&JournalCount(cs,nonce)==1,"actual compound result not single own J1");
            var created=ProveBundle(cs,nonce,epoch,session,submittedBasis!,submittedChoices!,path,native);var after=BundleNative(cs,nonce,native);BundlePreserved(native,after,true);
            File.WriteAllText(Path.Combine(BundleRoot,"postinstall-native-result.json"),JsonSerializer.Serialize(new{created.Object,created.Agreement,created.Docs,Originals=after}));
            Need(Member(shell,"_objects") is List<ObjectRow> loaded&&loaded.Single(o=>o.Id==created.Object).Name==BundleObject&&Member(shell,"_docs") is List<DocRow> documents&&documents.Where(d=>d.ObjectId==created.Object).Select(d=>(long)d.Id).Order().SequenceEqual(created.Docs.Order()),"native receipt not published actual object/card membership");
            // Reopen the chosen foundation and both DOPs through the existing
            // document route, then inspect live authoritative totals. The old
            // shell import never owned an inverse for this compound creation.
            var host=Named<ContentControl>(shell,"PageHost");
            foreach(int i in new[]{0,2,3})
            {
                shell.RetentionOpen(checked((int)created.Docs[i]));Program.PumpUntil(()=>host.Content is EstimateView view&&view.IsLoaded&&view.CanTransferDocument&&Member(view,"_estimate") is EstimateDocument d&&d.ContractId==created.Docs[i],"actual generated document reopen");
                var page=(EstimateView)host.Content;var dto=Field<EstimateDocument>(page,"_estimate");Need(dto.Positions==BundleRows&&dto.Systems==1&&dto.Totals.Materials==submittedChoices![i].Block.MaterialSum&&
                    Member(page,"_scopedUndo") is System.Collections.ICollection history&&history.Count==0,"actual reopened linked rows/totals or fabricated Undo differs");
            }
            Need(JournalCount(cs,nonce)==1&&!File.Exists(strict.ReportPath)&&SqlServerExcelExistingUpdate.FileFingerprint(path).Equals(BundleSha,StringComparison.OrdinalIgnoreCase),"extra receipt, global meta.rev or frozen source changed");
            Console.WriteLine("R44.965_BUNDLE_PASS actual Cancel and No J0, Yes single J1, two MAIN + two DOP rooted on explicitly selected second MAIN, 2600 exact rows, 39 native originals retained, actual reopen, no fake Undo, meta.rev0; synthetic functional, not latency");Console.Out.Flush();return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("R44.965 RED phase="+phase+"; no replay: "+ex);Console.Error.Flush();Environment.Exit(1);return 1;}
        finally{if(shell is {IsVisible:true})RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}

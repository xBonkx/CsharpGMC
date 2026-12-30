using System.Data;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// One reviewed disposable copy, actual document menu/file picker/preview UI,
// no direct writer or admission injection. A confirmed receipt is required
// before any own history button, and an unknown outcome is never retried.
internal static partial class RuntimeExcelQuantityReviewChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_PosPairExcelC_20261226",Deployment="11541fbb60984b919b7799c2c7c82c7d";
    private static readonly Guid DatabaseId=Guid.Parse("9e023e67-c6e1-4490-ac99-4963e1335713"),Epoch=Guid.Parse("43fbc248-fa9e-4ced-a224-574c699f9081");
    private const int Document=30072,Owner=1,Position=71136,SystemId=42952;
    private const string MixedDatabase="GmcSmetaPilot_Test_Dot_PosPairExcelMixedH_20261226";
    private static readonly Guid MixedDatabaseId=Guid.Parse("108014f6-b45f-4f8f-ac01-dc1247d0cfec");
    private const string FamilyDatabase="GmcSmetaPilot_Test_Dot_PosPairExcelFamily_20261226";
    private static readonly Guid FamilyDatabaseId=Guid.Parse("6cf47234-3ed9-44a0-91e1-8b906e4646b2");
    private const string FormulaFamilyDatabase="GmcSmetaPilot_Test_Dot_PosPairExcelFormulaFamily_20261226";
    private static readonly Guid FormulaFamilyDatabaseId=Guid.Parse("933e296d-6db4-40c6-ae8f-fbefeafc2743");
    private const string ParentFormulaMap="""{"qty":"=1.5*2","price":"=79*2","purchase_price":"=32*2"}""",ChildFormulaMap="""{"qty":"=2*5","purchase_price":"=343*2"}""";
    private const long FamilyParent=71149,FamilyChild=71150,FamilySystem=42959;
    private const string FamilyParentSource="S01 QA Family Parent",FamilyChildSource="S01 QA Family Child",FamilySectionHash="4313FD38EA6713E309A1E69C82FA9F318D2042EB15F85F3579A687963018789A",
        FamilyParentExtraHash="07C6433E0A6C1F80EE3866C4AC745C743B069C97136174EE0568833078F1ED0A",FamilyChildExtraHash="F2C02975EC1405C9E6EF8348ACA38DCC2FA98FFCA0C00547802839D1B7CD9D64";
    private const string RootReviewTitle="Подтверждение соответствия Excel → SQL",ChildReviewTitle="Соответствие комплектующих",ManualReviewTitle="Ручное соответствие";
    private const long AppendCatalogId=1;
    private const string AppendNameHash="AC59CDE6FCFE4968734B0FFA855232F2437B4A3E97DFE8C8571ED4EFAC5726A5",CatalogHash="2F89BC2E8F4C29F19C065C1148936BEB9023E7A1164A81A6523728A6EA7E4E52";
    private const string NameHash="E59AB8A84DA31C97FF6A9CF66D640F905273DEFA2B0C9F5F968846808ED11A4B",SectionHash="7FFA67D3198344D2BFF56CFC941F13AF02A7F62C69E1C024868DE0A1B1BFB1F6",
        UnitHash="16AC2A6104B1D574AE708935212F4B7CB58B94E35343D0D321EA0C9CBFAD59A6",ExtraHash="F36A8631B66C64CBB9265294DDEC956DFD75A5A7C0A00C20A501083D875833F4";
    private const string PickerTitle="Сравнить КП со спецификацией Excel",ConfirmTitle="Подтверждение Excel";
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static T Field<T>(object value,string name)=>(T)Member(value,name)!;
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("EXCEL_QTY_REVIEW_UI: "+why);}
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException("Missing "+name);
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(value)));
    private static T Wait<T>(Task<T> task,string label){Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"unavailable actual button "+b.Name+" "+b.Content);b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T match)yield return match;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
    }
    private static Dictionary<(string Table,long Id,string Field),SqlWriteValue> ReadImage(string cs,string nonce,int document=Document,int owner=Owner)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        using var cmd=new SqlCommand("""
            SELECT p.*,(SELECT COUNT_BIG(*) FROM dbo.procurement q WHERE q.position_id=p.id) AS qa_proc,
                (SELECT COUNT_BIG(*) FROM dbo.positions q WHERE q.parent_id=p.id OR q.stage_src=p.id) AS qa_links,
                (SELECT COUNT_BIG(*) FROM dbo.act_lines q WHERE q.position_id=p.id) AS qa_acts,
                (SELECT COUNT_BIG(*) FROM dbo.movements q WHERE q.position_id=p.id) AS qa_movements,
                (SELECT COUNT_BIG(*) FROM dbo.shipment_lines q WHERE q.position_id=p.id) AS qa_shipments
            FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT * FROM dbo.systems WHERE contract_id=@doc ORDER BY id;
            SELECT c.*,(SELECT COUNT_BIG(*) FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id) AS qa_links,
                (SELECT COUNT_BIG(*) FROM dbo.acts a WHERE a.contract_id=c.id) AS qa_acts FROM dbo.contracts c WHERE c.id=@doc;
            SELECT * FROM dbo.objects WHERE id=@owner;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@doc",document);cmd.Parameters.AddWithValue("@owner",owner);
        var result=new Dictionary<(string,long,string),SqlWriteValue>();using(var r=cmd.ExecuteReader())
        {
            foreach(var table in new[]{"p","s","c","o"})
            {
                int ordinal=r.GetOrdinal("id");
                while(r.Read())
                {
                    long id=SqlInteger.ReadInt64(r,ordinal);
                    for(int i=0;i<r.FieldCount;i++)
                        result.Add((table,id,r.GetName(i)),SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i) is byte[] bytes?Convert.ToHexString(bytes):r.GetValue(i)));
                }
                Need(r.NextResult()==(table!="o"),"unexpected native snapshot resultsets");
            }
        }
        tx.Commit();return result;
    }
    private static long JournalCount(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;",conn);
        return Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
    }
    private static (string Name,string Unit) ReadMixedCatalog(string cs,string nonce)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("""
            SELECT name,unit,[key],CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.catalog_items ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2)
            FROM dbo.catalog_items WHERE id=@id;
            """,conn);
        cmd.Parameters.AddWithValue("@id",AppendCatalogId);using var r=cmd.ExecuteReader();
        Need(r.Read(),"exact existing catalog row absent");string name=r.GetString(0),unit=r.GetString(1);
        Need(Hash(name)==AppendNameHash&&Hash(unit)==UnitHash&&r.GetString(2)==Catalog.Key(name,unit)&&r.GetString(3)==CatalogHash&&!r.Read(),"exact existing catalog changed or new key needed");
        return (name,unit);
    }
    private static void VerifyNativeStagingCollation(string cs,string nonce)
    {
        // Real SQL on this exact disposable DB only. Create the production
        // temporary tables, use temporary rows, run the real duplicate guard,
        // then rollback. No application write, receipt, or business DML.
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            using var cmd=new SqlCommand("""
                SELECT CONVERT(nvarchar(128),DATABASEPROPERTYEX(DB_NAME(),'Collation')) AS native_collation,
                       CONVERT(nvarchar(128),DATABASEPROPERTYEX('tempdb','Collation')) AS tempdb_collation,
                       (SELECT COUNT(*) FROM sys.columns WHERE collation_name=CONVERT(nvarchar(128),DATABASEPROPERTYEX(DB_NAME(),'Collation')) AND
                          (object_id=OBJECT_ID('dbo.positions') AND name IN ('name','unit') OR object_id=OBJECT_ID('dbo.catalog_items') AND name IN ('key','name','unit')));
                """,conn,tx);
            using(var r=cmd.ExecuteReader())Need(r.Read()&&r.GetString(0)=="Latin1_General_100_BIN2"&&r.GetString(1)=="Cyrillic_General_CI_AS"&&r.GetInt32(2)==5&&!r.Read(),"exact native/tempdb collation regression fixture differs");
            cmd.CommandText=SqlServerExcelExistingUpdate.InsertAdditionStagingSql;cmd.ExecuteNonQuery();SqlServerExcelPositionBatch.CreateStaging(conn,tx);
            cmd.CommandText="""
                SELECT COUNT(*) FROM tempdb.sys.columns c WHERE collation_name=CONVERT(nvarchar(128),DATABASEPROPERTYEX(DB_NAME(),'Collation')) AND
                 (c.object_id=OBJECT_ID('tempdb..#excel_new') AND c.name IN ('key','name','unit') OR
                  c.object_id=OBJECT_ID('tempdb..#excel_rows') AND c.name IN ('catalog_key','name','unit'));
                """;
            Need(Convert.ToInt32(cmd.ExecuteScalar())==6,"temporary append comparison columns inherited the wrong database collation");
            foreach(bool mixedStage in new[]{false,true})
            {
                string staging=mixedStage?"#excel_rows":"#excel_new",key=mixedStage?"catalog_key":"[key]";
                foreach(bool duplicate in new[]{true,false})
                {
                    string columns=mixedStage?"idx,parent_idx,system_id,row_order,catalog_key,num,basis,name,unit,qty,price,purchase_price,work_price,note,extra_json,source_row":"idx,sy,min_order,[key],num,basis,name,unit,qty,price,purchase_price,work_price,note,extra_json,source_row";
                    string physical=mixedStage?"1,NULL,p.system_id,0":"1,p.system_id,0";
                    cmd.CommandText=$"""
                        DELETE FROM {staging};
                        INSERT {staging}({columns})
                        SELECT {physical},c.[key],N'',N'',CASE WHEN @duplicate=1 THEN p.name ELSE c.name END,
                            CASE WHEN @duplicate=1 THEN p.unit ELSE c.unit END,3,4,2,NULL,N'',N'',4
                        FROM dbo.positions p JOIN dbo.catalog_items c ON c.id=CASE WHEN @duplicate=1 THEN p.catalog_item_id ELSE @catalog END
                        WHERE p.id=@position AND p.system_id=@system;
                        SELECT @@ROWCOUNT;
                        """;
                    cmd.Parameters.Clear();cmd.Parameters.AddWithValue("@duplicate",duplicate?1:0);cmd.Parameters.AddWithValue("@catalog",AppendCatalogId);
                    cmd.Parameters.AddWithValue("@position",Position);cmd.Parameters.AddWithValue("@system",SystemId);
                    Need(Convert.ToInt32(cmd.ExecuteScalar())==1,"exact temporary duplicate/new row not staged");
                    bool duplicateRejected=false;
                    try{SqlServerExcelExistingUpdate.VerifyNewOrdinaryRoots(conn,tx,protectedCatalog:true,mixedStage:mixedStage);}
                    catch(DBConcurrencyException){duplicateRejected=true;}
                    Need(duplicateRejected==duplicate,"native name/unit duplicate decision changed after collation fix");
                    if(!duplicate)
                    {
                        cmd.CommandText=$"SELECT c.id FROM {staging} n JOIN dbo.catalog_items c ON c.[key]=n.{key};";
                        Need(Convert.ToInt64(cmd.ExecuteScalar())==AppendCatalogId,"native catalog key did not resolve exactly after collation fix");
                    }
                }
            }
            // Regression for SQL8101: capture a real identity generated by a
            // private temp source into the exact production OUTPUT destination.
            // The stage id is an explicit 64-bit payload, never an identity.
            cmd.Parameters.Clear();cmd.CommandText=SqlServerExcelAppend.AppendAuditStagingSql;cmd.ExecuteNonQuery();
            cmd.CommandText="""
                SELECT COUNT(*) FROM sys.columns native JOIN tempdb.sys.columns staged
                    ON CONVERT(varbinary(512),native.name)=CONVERT(varbinary(512),staged.name)
                WHERE native.object_id=OBJECT_ID('dbo.change_log') AND staged.object_id=OBJECT_ID('tempdb..#excel_append_audit')
                  AND native.system_type_id=staged.system_type_id AND native.max_length=staged.max_length
                  AND native.precision=staged.precision AND native.scale=staged.scale AND native.is_nullable=staged.is_nullable
                  AND ISNULL(CONVERT(varbinary(512),native.collation_name),0x)=ISNULL(CONVERT(varbinary(512),staged.collation_name),0x)
                  AND staged.is_identity=0 AND staged.is_computed=0;
                """;
            Need(Convert.ToInt32(cmd.ExecuteScalar())==9,"audit stage changed native payload types/length/nullability/collation or inherited identity");
            cmd.CommandText="""
                CREATE TABLE #excel_append_audit_source(
                    id bigint IDENTITY(5000000001,1) NOT NULL, ts datetime2(7) NOT NULL, [user] nvarchar(64) COLLATE DATABASE_DEFAULT NOT NULL,
                    entity nvarchar(32) COLLATE DATABASE_DEFAULT NOT NULL, entity_id bigint NULL,
                    action nvarchar(32) COLLATE DATABASE_DEFAULT NOT NULL, details nvarchar(max) COLLATE DATABASE_DEFAULT NOT NULL,
                    contract_id bigint NULL, object_id bigint NULL);
                INSERT #excel_append_audit_source(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                 OUTPUT INSERTED.id,INSERTED.ts,INSERTED.[user],INSERTED.entity,INSERTED.entity_id,INSERTED.action,INSERTED.details,INSERTED.contract_id,INSERTED.object_id
                 INTO #excel_append_audit(id,ts,[user],entity,entity_id,action,details,contract_id,object_id)
                 VALUES (CONVERT(datetime2(7),'2026-12-26T01:02:03.1234567'),N'S01 QA',N'contract',30072,N'excel_append',N'S01 audit payload  ',30072,1);
                SELECT CONVERT(bit,CASE WHEN (SELECT COUNT(*) FROM #excel_append_audit_source)=1 AND (SELECT COUNT(*) FROM #excel_append_audit)=1
                 AND EXISTS(SELECT 1 FROM #excel_append_audit WHERE id=CONVERT(bigint,5000000001))
                 AND NOT EXISTS(SELECT id,ts,CONVERT(varbinary(max),[user]),CONVERT(varbinary(max),entity),entity_id,CONVERT(varbinary(max),action),CONVERT(varbinary(max),details),contract_id,object_id FROM #excel_append_audit_source
                 EXCEPT SELECT id,ts,CONVERT(varbinary(max),[user]),CONVERT(varbinary(max),entity),entity_id,CONVERT(varbinary(max),action),CONVERT(varbinary(max),details),contract_id,object_id FROM #excel_append_audit)
                 THEN 1 ELSE 0 END);
                """;
            Need(cmd.ExecuteScalar() is true,"real temp generated audit ID/whole payload not captured exactly");
        }
        finally{tx.Rollback();}
        Console.WriteLine("EXCEL_COLLATION_STAGING_REGRESSION native=Latin1_General_100_BIN2 tempdb=Cyrillic_General_CI_AS exact_columns=6 duplicate_refused=2 new_key_exact=2 rollback=true no_business_dml=true");
        Console.WriteLine("EXCEL_AUDIT_IDENTITY_STAGING_REGRESSION native_payload_columns=9 generated_temp_id=5000000001 exact_all_bytes=true nonidentity_stage=true rollback=true no_business_dml=true");
    }
    private static SqlExcelAppendCommand.SectionProof? VerifyJournal(string cs,string nonce,Guid session,SqlWritePreparedCommand command,SqlWriteExecutionResult result,int count,bool mixed,bool family)
    {
        Need((mixed?command.Adapter is SqlExcelAppendCommand {SupportsOwnHistory:true,AddsExistingRoot:true,SectionRows:1,ChangedQuantities:1} packet&&packet.ComponentRows==(family?1:0)&&packet.UnchangedRows==(family?2:0):command.Adapter is SqlEstimateIdentityCommand {IsExcelQuantityBatch:true})&&
            SqlWriteReceipt.IsConfirmed(session,command.Intent,result)&&result.Receipt!.Changes.Count==(mixed?3:2),"not the exact own Excel typed receipt");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("SELECT client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op;",conn);
        cmd.Parameters.AddWithValue("@op",command.Intent.OperationId);using var r=cmd.ExecuteReader();
        Need(r.Read()&&r.GetGuid(0)==session&&((byte[])r.GetValue(1)).SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint))&&r.GetInt32(2)==SqlWriteReceiptCodec.Version&&r.GetByte(3)==1&&
            SqlWriteReceiptCodec.Decode((byte[])r.GetValue(4),command.Intent).Changes.SequenceEqual(result.Receipt!.Changes),"exact persisted journal/receipt differs");
        SqlExcelAppendCommand.SectionProof? proof=null;
        if(mixed)
        {
            Need(result.Receipt!.GeneratedIdentity is {Length:>0} bytes&&!r.IsDBNull(5)&&bytes.AsSpan().SequenceEqual((byte[])r.GetValue(5)),"generated identity differs from persisted journal");
            proof=SqlExcelAppendCommand.UnpackSection(result.Receipt!.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(command.Intent),nonce,2,[1],independentOrders:true);
            Need(proof.Ids.Length==2&&proof.Ids[0]==(family?FamilySystem:SystemId)&&proof.Ids[1]>0&&proof.Ids[1]!=Position&&proof.Ids[1]!=FamilyParent&&proof.Ids[1]!=FamilyChild,"generated proof not for exact existing system and fresh root");
        }
        Need(!r.Read(),"duplicate operation receipt");r.Close();Need(JournalCount(cs,nonce)==count,"more than one operation per actual gesture");return proof;
    }
    private sealed record FamilyWorkbook(string Section,string ParentUnit,string ChildUnit);
    private static string WriteWorkbook(string path,string section,string name,string unit,(string Name,string Unit)? append,FamilyWorkbook? family)
    {
        Need(!File.Exists(path),"test workbook path unexpectedly occupied");using var book=new XLWorkbook();var sheet=book.AddWorksheet("S01 quantity");
        var headers=new[]{"№","Наименование","Ед.","Кол-во","Цена закупки","Сумма закупки","Цена розничная","Всего"};
        for(int i=0;i<headers.Length;i++)sheet.Cell(1,i+1).Value=headers[i];
        sheet.Cell(2,2).Value=section;sheet.Cell(3,2).Value=name;sheet.Cell(3,3).Value=unit;
        sheet.Cell(3,4).Value=2;sheet.Cell(3,5).Value=1;sheet.Cell(3,6).Value=2;sheet.Cell(3,7).Value=1;sheet.Cell(3,8).Value=2;
        int total=4;
        if(family is {} retained)
        {
            sheet.Cell(4,2).Value=retained.Section;
            // Old Excel aliases/quantities differ from manually retained
            // native names/values. Blank retail price + total + number makes
            // these actual parser-recognized direct children, not root rows.
            sheet.Cell(5,2).Value=FamilyParentSource;sheet.Cell(5,3).Value=retained.ParentUnit;sheet.Cell(5,4).Value=1;
            sheet.Cell(5,5).Value=64;sheet.Cell(5,6).Value=64;sheet.Cell(5,7).Value=158;sheet.Cell(5,8).Value=158;
            sheet.Cell(6,2).Value=FamilyChildSource;sheet.Cell(6,3).Value=retained.ChildUnit;sheet.Cell(6,4).Value=8;
            sheet.Cell(6,5).Value=686;sheet.Cell(6,6).Value=5488;
            sheet.Cell(7,2).Value=append!.Value.Name;sheet.Cell(7,3).Value=append.Value.Unit;sheet.Cell(7,4).Value=3;
            sheet.Cell(7,5).Value=2;sheet.Cell(7,6).Value=6;total=8;
        }
        else if(append is {} added)
        {
            sheet.Cell(4,2).Value=added.Name;sheet.Cell(4,3).Value=added.Unit;sheet.Cell(4,4).Value=3;
            sheet.Cell(4,5).Value=2;sheet.Cell(4,6).Value=6;sheet.Cell(4,7).Value=4;sheet.Cell(4,8).Value=12;total=5;
        }
        sheet.Cell(total,2).Value="Итого";sheet.Cell(total,8).Value=family is not null?160:append is null?2:14;book.SaveAs(path);
        var (fingerprint,import)=ExcelWorkbookReader.ReadWithFingerprint(path,default);var parsed=import.Blocks.Single();var rows=ExcelExistingUpdatePlan.Flatten([parsed]);var row=rows[0];
        Need(rows.Count==(family is not null?4:append is null?1:2)&&row.SourceRow==3&&row.SectionPath==section&&row.Name==name&&row.Unit==unit&&row.Quantity==2m&&row.Price==1m&&row.PurchasePrice==1m&&row.ParentOrdinal is null&&!parsed.HasUnusableFormulaCache,"synthetic workbook did not produce the exact reviewed row");
        if(family is {} sourceFamily)
        {
            Need(rows[1] is {SourceRow:5,ParentOrdinal:null,Quantity:1m,Price:158m,PurchasePrice:64m}&&rows[1].Name==FamilyParentSource&&rows[1].Unit==sourceFamily.ParentUnit&&rows[1].SectionPath==sourceFamily.Section&&
                rows[2] is {SourceRow:6,Quantity:8m,Price:0m,PurchasePrice:686m}&&rows[2].ParentOrdinal==rows[1].Ordinal&&rows[2].Name==FamilyChildSource&&rows[2].Unit==sourceFamily.ChildUnit&&rows[2].SectionPath==sourceFamily.Section&&
                rows[3] is {SourceRow:7,Quantity:3m,Price:0m,PurchasePrice:2m}&&rows[3].ParentOrdinal==rows[1].Ordinal&&rows[3].Name==append!.Value.Name&&rows[3].Unit==append.Value.Unit&&rows[3].SectionPath==sourceFamily.Section&&parsed.Warnings.Count==0&&parsed.Checks.All(check=>check.Passed),"family workbook not exact two direct physical children plus independent quantity");
        }
        else if(append is {} extra)Need(rows[1] is {SourceRow:4,ParentOrdinal:null,Quantity:3m,Price:4m,PurchasePrice:2m}&&rows[1].Name==extra.Name&&rows[1].Unit==extra.Unit&&rows[1].SectionPath==section&&parsed.Warnings.Count==0&&parsed.Checks.All(check=>check.Passed),"mixed workbook not exact clean second physical ordinary row");
        return fingerprint;
    }
    private static bool Owned(nint handle,nint owner)
    {
        if(owner==0)return false;for(nint p=GetWindow(handle,4);p!=0;p=GetWindow(p,4))if(p==owner)return true;return false;
    }
    private static nint[] NativeWindows(uint thread,nint owner)
    {
        // The Common Item Dialog may have its own STA thread or a temporary
        // owner window. Inspect only this process or an actual descendant
        // of the test owner HWND (e.g. shell-hosted dialog); never inspect an unrelated window.
        var windows=new HashSet<nint>();
        bool Add(nint w)
        {
            GetWindowThreadProcessId(w,out uint pid);
            if(IsWindowVisible(w)&&(pid==(uint)Environment.ProcessId||Owned(w,owner)))windows.Add(w);
            return true;
        }
        EnumThreadWindows(thread,(w,_)=>Add(w),0);
        EnumWindows((w,_)=>Add(w),0);
        return windows.ToArray();
    }
    private static (string Class,string Title) WindowIdentity(nint window)
    {
        var cls=new StringBuilder(64);GetClassName(window,cls,cls.Capacity);var name=new StringBuilder(256);GetWindowText(window,name,name.Capacity);
        return (cls.ToString(),name.ToString());
    }
    private static bool NativeDialog(uint thread,Window owner,string title,Func<nint,bool> act)
    {
        nint ownerHandle=new WindowInteropHelper(owner).Handle;
        var candidates=NativeWindows(thread,ownerHandle).Where(w=>WindowIdentity(w)==("#32770",title)&&
            (Owned(w,ownerHandle)||GetWindowThreadProcessId(w,out _)==thread)).ToArray();
        Need(candidates.Length<=1,"ambiguous exact owned test dialog "+title);
        if(candidates.Length==0)return false;
        try{return act(candidates[0]);}
        catch(Exception ex){EndDialog(candidates[0],title==ConfirmTitle||title==ManualReviewTitle?7:2);throw new InvalidOperationException("Owned native dialog failed",ex);}
    }
    private static nint FileNameInput(nint window,bool exactOwnedDialog,out string editIds)
    {
        var edits=new List<(nint Handle,int Id,bool Visible)>();EnumChildWindows(window,(control,_)=>
        {
            var cls=new StringBuilder(32);GetClassName(control,cls,cls.Capacity);
            if(cls.ToString()=="Edit")edits.Add((control,GetDlgCtrlID(control),IsWindowVisible(control)));
            return true;
        },0);
        // ID1001 is the proven existing Common Item Dialog filename edit.
        // The actual owned SpecificationUpdate picker on the test PC instead
        // exposed visible ID1148 and hidden ID41477. Accept that exact alternate
        // only for the same owner/title/class/STA and a unique visible Edit.
        editIds=string.Join(",",edits.Select(e=>$"{e.Id}:{e.Visible}"));
        var visible=edits.Where(e=>e.Visible).ToArray();
        if(exactOwnedDialog&&visible.Length==1&&visible[0].Id==1148)return visible[0].Handle;
        var exact=edits.Where(e=>e.Id==1001).ToArray();var filename=exact.Where(e=>e.Visible).ToArray();
        return filename.Length==1?filename[0].Handle:exact.Length==1?exact[0].Handle:0;
    }
    private static bool ChooseFile(uint thread,Window owner,string path,HashSet<string> reported,string pickerTitle=PickerTitle,bool exactTitle=false)
    {
        nint ownerHandle=new WindowInteropHelper(owner).Handle;
        var candidates=new List<(nint Dialog,nint Input)>();
        foreach(var window in NativeWindows(thread,ownerHandle))
        {
            var (cls,title)=WindowIdentity(window);
            bool owned=Owned(window,ownerHandle),sameThread=GetWindowThreadProcessId(window,out _)==thread;
            // Report only handles/class/title and control IDs, never any
            // filename input, unrelated window contents or another process.
            string ids="not-a-file-dialog";nint input=0;
            if(cls=="#32770"||title==pickerTitle)input=FileNameInput(window,cls=="#32770"&&title==pickerTitle&&owned&&sameThread,out ids);
            string diagnostic=$"EXCEL_QTY_PICKER_WINDOW hwnd={window} owner_hwnd={ownerHandle} actual_owner={GetWindow(window,4)} owned={owned} same_thread={sameThread} class={cls} title=«{title}» edit_ids={ids}";
            if(reported.Add(diagnostic))Console.WriteLine(diagnostic);
            // Exact visible own-process file edit while SpecificationUpdate
            // is actually opening; existing file-dialog check proves ID1001.
            // If shell changed the caption/owner, the same STA is sufficient;
            // if shell uses another STA, require exact title or owner chain.
            if(input!=0&&(sameThread||owned||title==pickerTitle)&&(!exactTitle||cls=="#32770"&&title==pickerTitle&&owned&&sameThread))candidates.Add((window,input));
        }
        Need(candidates.Count<=1,"ambiguous owned filename controls; no selection submitted");
        if(candidates.Count==0)return false;
        var selected=candidates[0];
        Need(SetWindowText(selected.Input,path)&&PostMessage(selected.Dialog,0x111,1,0),"identified actual own file picker but could not submit exact file");
        Console.WriteLine($"EXCEL_QTY_PICKER_SUBMIT hwnd={selected.Dialog} filename_edit_id={GetDlgCtrlID(selected.Input)} accepted=true");
        return true;
    }
    private static bool Approve(uint thread,Window owner,string? mixedDescription,Action? beforeYes=null)=>ApproveText(thread,owner,ConfirmTitle,text=>mixedDescription is null?
        text.Contains("Записать новые объёмы для 1 строк",StringComparison.Ordinal):
        text.Contains("Добавить "+mixedDescription,StringComparison.Ordinal)&&text.Contains("Одновременно записать новые объёмы для 1 проверенных строк",StringComparison.Ordinal),beforeYes);
    private static bool ApproveText(uint thread,Window owner,string title,Func<string,bool> expected,Action? beforeYes=null,bool approve=true)
    {
        var themed=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,owner)&&w.Title==title);
        if(themed is not null)
        {
            string text=string.Join("\n",Visuals<TextBlock>(themed).Select(t=>t.Text));var buttons=Visuals<Button>(themed).ToArray();
            bool safe=expected(text)&&buttons.SingleOrDefault(b=>b.IsDefault)?.Content?.ToString()=="Нет";
            if(!safe){Click(buttons.Single(b=>Equals(b.Content,"Нет")));throw new InvalidOperationException("Exact single-row warning must default No");}
            if(approve)beforeYes?.Invoke();
            Click(buttons.Single(b=>Equals(b.Content,approve?"Да":"Нет")));return true;
        }
        return NativeDialog(thread,owner,title,window=>
        {
            var content=new StringBuilder();EnumChildWindows(window,(control,_)=>{var t=new StringBuilder(8192);GetWindowText(control,t,t.Capacity);content.AppendLine(t.ToString());return true;},0);
            Need(expected(content.ToString())&&(SendMessage(window,0x400,0,0).ToInt64()&0xffff)==7,"exact single-row warning must default No");
            if(approve)beforeYes?.Invoke();
            return EndDialog(window,approve?6:7);
        });
    }
    private static string? ActualPostApprovalWarning(uint thread,Window owner)
    {
        const string title="Сравнение со спецификацией";
        var themed=Application.Current.Windows.OfType<Window>().Where(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,owner)&&w.Title==title).ToArray();
        Need(themed.Length<=1,"ambiguous exact owned comparison warning");
        if(themed.Length==1)return string.Join(" | ",Visuals<TextBlock>(themed[0]).Select(t=>t.Text));
        nint ownerHandle=new WindowInteropHelper(owner).Handle;
        var native=NativeWindows(thread,ownerHandle).Where(w=>WindowIdentity(w)==("#32770",title)&&Owned(w,ownerHandle)).ToArray();
        Need(native.Length<=1,"ambiguous exact native comparison warning");
        if(native.Length==0)return null;
        var body=new StringBuilder();EnumChildWindows(native[0],(control,_)=>
        {
            if(WindowIdentity(control).Class=="Static"&&IsWindowVisible(control))
            {
                var text=new StringBuilder(8192);GetWindowText(control,text,text.Capacity);if(text.Length!=0)body.AppendLine(text.ToString());
            }
            return true;
        },0);
        return body.ToString();
    }
    internal static int Run(bool mixed=false,bool family=false,bool formulaFamily=false)
    {
        if(Environment.GetEnvironmentVariable(NewSectionFlag) is {Length:>0} newSection)
        {
            Need(mixed&&!family&&!formulaFamily,"new-section selector requires only the actual mixed Excel review host");
            return RunGenuineNewSection(newSection);
        }
        if(Environment.GetEnvironmentVariable(Biff8AppendFlag) is {Length:>0} biff8)
        {
            Need(mixed&&!family&&!formulaFamily,"BIFF8 append selector requires only the actual mixed Excel review host");
            return RunBiff8Append(biff8);
        }
        if(Environment.GetEnvironmentVariable(GenuineProvenanceFlag) is {Length:>0} genuine)
        {
            Need((genuine is "1" or "2")&&mixed&&!family&&!formulaFamily,"genuine provenance selector requires only the actual mixed Excel review mode");
            return RunGenuineProvenance();
        }
        Application? app=null;MainWindow? window=null;string? path=null;
        try
        {
            Need((!family||mixed)&&(!formulaFamily||family),"formula family uses only the existing mixed packet");
            string database=formulaFamily?FormulaFamilyDatabase:family?FamilyDatabase:mixed?MixedDatabase:Database,deployment=Env("GMC_COST_DEPLOYMENT");Guid databaseId=formulaFamily?FormulaFamilyDatabaseId:family?FamilyDatabaseId:mixed?MixedDatabaseId:DatabaseId,epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            // MixedH is pinned to the exact fresh database GUID/name before
            // setup. Its official installation generates deployment and epoch
            // after the shared build. The real runtime launch below verifies
            // both, with no alternate target, and requires pristine journal
            // and exact seeded native provenance / existing catalog hashes.
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==databaseId&&
                Guid.TryParseExact(deployment,"N",out var deploymentId)&&deploymentId!=Guid.Empty&&epoch!=Guid.Empty&&
                (mixed||deployment==Deployment&&epoch==Epoch),"only exact disposable installed PosPairExcel");
            string cs=Env("GMC_SMETA_SQL_CONNECTION");var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,database,databaseId);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            var doc=lease.Documents.Single(d=>d.Id==Document);string nonce=lease.Nonce;
            Need(doc is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,CompanyId:null}&&doc.ObjectId==Owner&&doc.LegalIdentity?.AgreementId is null&&lease.Cursor.ProtocolEpoch==epoch&&JournalCount(cs,nonce)==0,"pristine exact ordinary native owner/journal required; never replay");
            var baseline=ReadImage(cs,nonce);object? P(string field)=>baseline[("p",Position,field)].Value;
            string name=(string)P("name")!,unit=(string)P("unit")!,section=(string)baseline[("s",SystemId,"name")].Value!,originalExtra=(string)P("extra_json")!;
            Need(Hash(name)==NameHash&&Hash(section)==SectionHash&&Hash(unit)==UnitHash&&Hash(originalExtra)==ExtraHash&&Convert.ToInt64(P("system_id"))==SystemId&&Convert.ToInt32(P("source_row"))==3&&
                P("qty") is double q&&q==1d&&P("price") is double price&&price==1d&&P("purchase_price") is double purchase&&purchase==1d&&P("parent_id") is null&&P("stage_src") is null&&P("area_manual") is null&&
                P("work_price") is null&&P("work_sell") is null&&P("work_cost") is double wc&&wc==1300d&&new[]{"qa_proc","qa_links","qa_acts","qa_movements","qa_shipments"}.All(k=>Convert.ToInt64(P(k))==0),"exact pre-runtime source/root metadata changed");
            var json=JsonNode.Parse(originalExtra)!.AsObject();Need(json["src"]!.GetValue<string>()==name&&json["excel_source_name"]!.GetValue<string>()==name&&json["excel_imported_qty"]!.GetValue<string>()=="1","exact original workbook provenance absent");
            json["excel_imported_qty"]="2";string newExtra=ExcelSourceIdentity.Applied(originalExtra,name,2m);
            Need(JsonNode.DeepEquals(json,JsonNode.Parse(newExtra)),"unexpected provenance delta");
            (string Name,string Unit)? append=mixed?ReadMixedCatalog(cs,nonce):null;
            if(append is {} newRoot)Need(!baseline.Any(pair=>pair.Key.Item1=="p"&&(pair.Key.Item3=="catalog_item_id"&&pair.Value.Value is not null&&Convert.ToInt64(pair.Value.Value)==AppendCatalogId||pair.Key.Item3=="name"&&pair.Value.MatchesNative(newRoot.Name))),"catalog candidate is not a new root in this exact document");
            if(mixed)
            {
                VerifyNativeStagingCollation(cs,nonce);
                var preserved=ReadImage(cs,nonce);Need(JournalCount(cs,nonce)==0&&preserved.Count==baseline.Count&&baseline.All(x=>preserved.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"temporary SQL regression changed native source or journal");
            }
            FamilyWorkbook? familyWorkbook=null;
            if(family)
            {
                object? NativeFamily(long id,string field)=>baseline[("p",id,field)].Value;
                string familySection=(string)baseline[("s",FamilySystem,"name")].Value!,parentExtra=(string)NativeFamily(FamilyParent,"extra_json")!,childExtra=(string)NativeFamily(FamilyChild,"extra_json")!;
                Need(Hash(familySection)==FamilySectionHash&&Hash(parentExtra)==FamilyParentExtraHash&&Hash(childExtra)==FamilyChildExtraHash&&
                    Convert.ToInt64(NativeFamily(FamilyParent,"system_id"))==FamilySystem&&Convert.ToInt64(NativeFamily(FamilyChild,"system_id"))==FamilySystem&&
                    NativeFamily(FamilyParent,"parent_id") is null&&Convert.ToInt64(NativeFamily(FamilyChild,"parent_id"))==FamilyParent&&
                    Convert.ToInt32(NativeFamily(FamilyParent,"source_row"))==5&&Convert.ToInt32(NativeFamily(FamilyChild,"source_row"))==6&&
                    Equals(NativeFamily(FamilyParent,"qty"),3d)&&Equals(NativeFamily(FamilyChild,"qty"),10d)&&Convert.ToInt32(NativeFamily(FamilyParent,"order"))==3&&Convert.ToInt32(NativeFamily(FamilyChild,"order"))==4&&
                    ExcelSourceIdentity.FirstName(parentExtra)==FamilyParentSource&&ExcelSourceIdentity.FirstName(childExtra)==FamilyChildSource&&
                    Convert.ToInt64(NativeFamily(FamilyParent,"qa_links"))==1&&Convert.ToInt64(NativeFamily(FamilyChild,"qa_links"))==0,"exact synthetic retained direct family not present");
                if(formulaFamily)
                {
                    Need(Equals(NativeFamily(FamilyParent,"formulas"),ParentFormulaMap)&&Equals(NativeFamily(FamilyChild,"formulas"),ChildFormulaMap)&&
                        Equals(NativeFamily(FamilyParent,"price"),158d)&&Equals(NativeFamily(FamilyParent,"purchase_price"),64d)&&Equals(NativeFamily(FamilyChild,"price"),1200d)&&Equals(NativeFamily(FamilyChild,"purchase_price"),686d)&&
                        SqlSystemCopyCommand.CopyFormulaValuesMatch(ParentFormulaMap,true,3d,158d,64d)&&SqlSystemCopyCommand.CopyFormulaValuesMatch(ChildFormulaMap,true,10d,null,686d),"exact retained arithmetic formula maps/native values not present");
                    Console.WriteLine("EXCEL_FORMULA_FAMILY_UI pinned_parent_formula_sha="+Hash(ParentFormulaMap)+" pinned_child_formula_sha="+Hash(ChildFormulaMap)+" raw_parent=3,158,64 raw_child=10,1200,686");
                }
                familyWorkbook=new(familySection,(string)NativeFamily(FamilyParent,"unit")!,(string)NativeFamily(FamilyChild,"unit")!);
            }
            path=Path.Combine(Path.GetTempPath(),"gmc-s01-excel-qty-"+Guid.NewGuid().ToString("N")+".xlsx");string fingerprint=WriteWorkbook(path,section,name,unit,append,familyWorkbook);
            app=Program.CreateApplication();GridEditInteraction.Install();window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation();window.Show();Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"actual runtime workspace"),"workspace startup failed");
            window.RetentionOpen(Document);var host=Named<ContentControl>(window,"PageHost");Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&Member(p,"_estimate") is EstimateDocument d&&d.ContractId==Document,"actual ordinary KP ready");
            var page=(EstimateView)host.Content;var session=Field<Guid>(page,"_scopedSession");
            Need(Member(page,"_scopedFeedKinds") is IReadOnlySet<string> kinds&&kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)&&(!mixed||kinds.Contains(SqlExcelAppendCommand.FixtureKind))&&page.CanTransferDocument,"native numeric adapter unavailable");
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string key)=>((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Member(page,key)!).ToArray();
            bool Idle()=>page.CanTransferDocument&&!page.HasUnsettledCacheWrites&&!page.HasCellRecovery&&Member(page,"_serverConflict") is false;
            bool Visible(double qty)=>Member(page,"_estimate") is EstimateDocument d&&d.PositionsInOrder.Single(p=>p.Id==Position).Qty==(decimal)qty;
            Need(History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&Visible(1),"existing own history or wrong visible input");
            Click(Named<Button>(page,"MoreActionsButton"));var menu=Field<ContextMenu>(page,"_documentActionsMenu");
            var entry=menu.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Сравнить КП со спецификацией Excel…"));Need(entry.IsEnabled,"actual Excel comparison command unavailable");
            uint thread=GetCurrentThreadId();int stage=0,stopped=0;Exception? failure=null;ExcelExistingUpdatePreviewWindow? preview=null;
            var reportedPickerWindows=new HashSet<string>();bool menuReturned=false,openingLogged=false;string? mixedDescription=null,lastPostApproval=null;
            Window? rootReview=null,childReview=null;ExcelExistingUpdatePlan.ScopedMappingRow? reviewRow=null;ExcelExistingUpdatePlan.ScopedMappingOffer? childOffer=null;
            SqlServerExcelExistingUpdate.ScopedSpecificationPreview? beforeReview=null;ExcelImportBlock? actualReviewBlock=null;bool familyReviewed=false;
            Button ReviewButton(Window dialog,string text)=>Visuals<Button>(dialog).Single(b=>Equals(b.Content,text));
            string Text(Window dialog)=>string.Join("\n",Visuals<TextBlock>(dialog).Select(t=>t.Text));
            // Observe the actual common FIFO/recovery owner, never call a
            // private admission/writer or dismiss an unconfirmed warning.
            // A proved settled refusal must not wait for a success-only pump
            // timeout, then get stuck in the normal unsaved-input close guard.
            void ObservePostApproval()
            {
                if(!mixed)return;
                bool opening=Member(page,"_specificationUpdateOpening") is true,writePending=Member(page,"_scopedWritePending") is true;
                int pending=Field<int>(page,"_pendingWrites"),undo=History("_scopedUndo").Length,redo=History("_scopedRedo").Length;
                var recovery=Field<CellEditRecoveryLedger>(page,"_cellRecovery").Snapshot();bool unresolved=Member(page,"_scopedUnresolved") is not null;
                string? saveError=Member(page,"_saveError") as string;string status=(window.FindName("StatusText") as TextBlock)?.Text??"<status unavailable>";
                string? warning=ActualPostApprovalWarning(thread,window);
                string failures=string.Join(" | ",recovery.Select(r=>$"field={r.Edit.Field} unknown={r.UnknownCommit} error=<{r.Error}>"));
                string observed=$"EXCEL_MIXED_STAGE4 opening={opening} write_pending={writePending} pending_writes={pending} server_conflict={Member(page,"_serverConflict")} unresolved={unresolved} readback_pending={Member(page,"_saveAwaitingReadback")} unsettled={page.HasUnsettledCacheWrites} recovery_count={recovery.Length} undo={undo} redo={redo} save_error=<{saveError}> status=<{status}> warning=<{warning}> failures=<{failures}>";
                if(lastPostApproval!=observed){lastPostApproval=observed;Console.WriteLine(observed);Console.Out.Flush();}
                bool knownNoReceipt=!writePending&&pending==0&&undo==0&&redo==0&&!unresolved&&recovery.All(r=>!r.UnknownCommit)&&(!opening||warning is not null);
                if(!knownNoReceipt)return;
                // The exact test-only target is settled with no own receipt;
                // check the native journal once, then fail (never replay).
                // A pre-writer warning is observed, not clicked. Do not lose
                // this error in the production unsaved-input close dialog.
                long journal=JournalCount(cs,nonce);var image=ReadImage(cs,nonce);
                bool nativeBaseline=image.Count==baseline.Count&&baseline.All(x=>image.TryGetValue(x.Key,out var value)&&value.Equals(x.Value));
                Console.Error.WriteLine($"EXCEL_MIXED_UI_SETTLED_REFUSAL journal={journal} native_baseline={nativeBaseline} no_own_receipt=true opening={opening} save_error=<{saveError}> status=<{status}> warning=<{warning}> failures=<{failures}>; never retry");
                Console.Error.Flush();Console.Out.Flush();Environment.Exit(1);
            }
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
            timer.Tick+=(_,_)=>
            {
                try
                {
                    if(stage==0)
                    {
                        bool opening=Member(page,"_specificationUpdateOpening") is true;
                        if(opening&&!openingLogged){openingLogged=true;Console.WriteLine("EXCEL_QTY_UI actual_specification_opening=true");}
                        if(!opening&&menuReturned)throw new InvalidOperationException("Actual standard menu returned without opening file picker; current owner/admission refused before SQL.");
                        if(opening&&ChooseFile(thread,window,path,reportedPickerWindows)){stage=1;Console.WriteLine("EXCEL_QTY_UI exact_file_selected=true");}
                        return;
                    }
                    if(stage==1)
                    {
                        preview=Application.Current.Windows.OfType<ExcelExistingUpdatePreviewWindow>().SingleOrDefault(w=>w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,window));
                        if(preview is null)
                        {
                            if(menuReturned&&Member(page,"_specificationUpdateOpening") is false)throw new InvalidOperationException("Actual picker returned without a comparison preview; no Apply submitted.");
                            return;
                        }
                        stage=2;Click(Field<Button>(preview,"_compare"));return;
                    }
                    if(stage==2&&preview is not null)
                    {
                        if(Field<bool>(preview,"_busy"))return;
                        var comparison=Member(preview,"_scopedResult") as SqlServerExcelExistingUpdate.ScopedSpecificationPreview;
                        if(family&&!familyReviewed)
                        {
                            Need(comparison is {ApplyEvidence:null,NewSection:null,Mapping:{Rows.Count:1}}&&JournalCount(cs,nonce)==0,"actual explicit expanded family review not offered; no DML: "+comparison?.ApplyUnavailableReason);
                            beforeReview=comparison;reviewRow=comparison!.Mapping!.Rows.Single();
                            var parent=reviewRow.Candidates.Single(c=>c.Id==FamilyParent);childOffer=reviewRow.FamilyReviewFor(parent.Id);
                            Need(reviewRow.Source.SourceRow==5&&reviewRow.Source.Name==FamilyParentSource&&parent.SystemId==FamilySystem&&parent.OrdinaryFamilyChildCount==1&&
                                childOffer is {AllowsNewChildren:true,Rows.Count:2}&&childOffer.RequiredNativeChildren!.SequenceEqual(new[]{FamilyChild})&&childOffer.Rows[0].Source.SourceRow==6&&childOffer.Rows[1].Source.SourceRow==7&&childOffer.Rows[0].Candidates.Any(c=>c.Id==FamilyChild)&&
                                Member(Field<ComboBox>(preview,"_blocks").SelectedItem,"Block") is ExcelImportBlock,"exact expanded family source/native choice missing; no DML");
                            if(formulaFamily)
                            {
                                var child=childOffer!.Rows[0].Candidates.Single(c=>c.Id==FamilyChild);
                                Need(parent.Formulas==ParentFormulaMap&&child.Formulas==ChildFormulaMap&&parent.Quantity==3m&&parent.Price==158m&&parent.PurchasePrice==64m&&child.Quantity==10m&&child.Price==1200m&&child.PurchasePrice==686m&&
                                    ExcelExistingUpdatePlan.RetainedFamilyFormula(parent)&&ExcelExistingUpdatePlan.RetainedFamilyFormula(child),"actual native reviewed family lost exact arithmetic formula/value witness; no DML");
                            }
                            actualReviewBlock=(ExcelImportBlock)Member(Field<ComboBox>(preview,"_blocks").SelectedItem,"Block")!;
                            var familyGrid=Field<DataGrid>(preview,"_grid");familyGrid.SelectedItem=comparison.Differences.Single(d=>d.Source==reviewRow.Source);
                            Need(Field<Button>(preview,"_resolve").IsEnabled&&!Field<Button>(preview,"_confirm").IsEnabled,"actual family review button unavailable or unreviewed apply enabled");
                            stage=5;preview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Field<Button>(preview,"_resolve"))));return;
                        }
                        if(mixed)
                        {
                            Need(comparison is {ApplyEvidence:null,NewSection:{SupportsOwnHistory:true,AddsExistingRoot:true,SectionRows:1,ChangedQuantities:1,NewCatalogNotice:""},Mapping:null}&&comparison.NewSection.ComponentRows==(family?1:0)&&comparison.NewSection.UnchangedRows==(family?2:0),"native atomic quantity+append comparison refused; no DML: "+comparison?.ApplyUnavailableReason);
                            var packet=comparison!.NewSection!;var roots=comparison.Differences.Where(d=>d.Source is not null).OrderBy(d=>d.Source!.SourceRow).ToArray();
                            Need(roots.Length==(family?4:2)&&roots[0] is {Kind:ExcelExistingChangeKind.Changed,Existing:{Id:Position},Source:{SourceRow:3,Quantity:2m}}&&packet.ChangesQuantity(roots[0].Source!.Ordinal)&&
                                (family?roots[1] is {ReviewedRetained:true,Existing:{Id:FamilyParent},Source:{SourceRow:5}}&&roots[2] is {ReviewedRetained:true,Existing:{Id:FamilyChild},Source:{SourceRow:6}}&&
                                    roots[3] is {Kind:ExcelExistingChangeKind.Added,Existing:null,Source:{SourceRow:7,Quantity:3m,Price:0m,PurchasePrice:2m,ParentOrdinal:not null}}&&roots[3].Source!.Name==append!.Value.Name&&roots[3].Source.SectionPath==familyWorkbook!.Section&&packet.AddsToExistingSection(familyWorkbook.Section):
                                    roots[1] is {Kind:ExcelExistingChangeKind.Added,Existing:null,Source:{SourceRow:4,Quantity:3m,Price:4m,PurchasePrice:2m,ParentOrdinal:null}}&&roots[1].Source!.Name==append!.Value.Name&&roots[1].Source.SectionPath==section&&packet.AddsToExistingSection(section))&&
                                packet.Intent.Changes.Count==3&&packet.Intent.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Id==Position&&c.Target.Field=="qty"&&c.Expected.MatchesNative(1d)&&c.Desired.MatchesNative(2d))&&
                                packet.Intent.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Id==Position&&c.Target.Field=="extra_json"&&c.Expected.MatchesNative(originalExtra)&&c.Desired.MatchesNative(newExtra))&&
                                Field<DataGrid>(preview,"_grid").IsReadOnly&&Field<Button>(preview,"_confirm").IsEnabled&&JournalCount(cs,nonce)==0,"whole approved packet not exact two source rows, native qty/provenance, one new root; no DML");
                            if(formulaFamily)
                                Need(roots[1].Existing!.Formulas==ParentFormulaMap&&roots[2].Existing!.Formulas==ChildFormulaMap&&
                                    roots[1].Existing.Quantity==3m&&roots[2].Existing.Quantity==10m&&
                                    packet.Intent.Changes.All(c=>c.Target.Entity!=SqlWriteEntity.Position||c.Target.Id==Position),"reviewed formula family became a write target or lost read-only formula witness; no DML");
                            mixedDescription=packet.SectionDescription;Console.WriteLine(family?"EXCEL_FAMILY_UI exact_whole_packet=true existing_id=71136 retained_parent=71149 retained_child=71150 source_rows=3,5,6,7 new_child_catalog_id=1 retained_formula="+formulaFamily:"EXCEL_MIXED_UI exact_whole_packet=true existing_id=71136 source_rows=3,4 append_catalog_id=1 no_separate_quantity=true");
                            stage=3;preview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Field<Button>(preview,"_confirm"))));return;
                        }
                        Need(comparison is {ApplyEvidence:not null,NewSection:null,Mapping:null},"native quantity-only comparison refused; no DML: "+comparison?.ApplyUnavailableReason);
                        var diff=comparison!.Differences.Single(d=>d.Source is not null);
                        Need(diff is {Kind:ExcelExistingChangeKind.Changed,ScopedApplyAllowed:true,Apply:false}&&diff.Source!.SourceRow==3&&diff.Source.Quantity==2m&&diff.Existing!.Id==Position&&comparison.Differences.Count(d=>d.ScopedApplyAllowed)==1&&
                            comparison.ApplyEvidence!.Edits is [var edit]&&edit.Existing.Id==Position&&edit.NextQuantity.MatchesNative(2d)&&edit.NextProvenance.MatchesNative(newExtra)&&JournalCount(cs,nonce)==0,"not exactly one proven selectable native quantity row");
                        var grid=Field<DataGrid>(preview,"_grid");grid.ScrollIntoView(diff,grid.Columns[1]);grid.UpdateLayout();var container=grid.ItemContainerGenerator.ContainerFromItem(diff) as DataGridRow;
                        Need(container is not null,"actual one-row approval cell not realized");var box=Visuals<CheckBox>(container!).Single();Need(box.IsEnabled&&box.IsChecked==false,"actual checkbox not independently selectable");
                        box.IsChecked=true;box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Need(diff.Apply&&Field<Button>(preview,"_confirm").IsEnabled,"actual approval checkbox did not enable Apply");
                        stage=3;preview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(Field<Button>(preview,"_confirm"))));return;
                    }
                    if(stage==5&&preview is not null)
                    {
                        rootReview=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,preview)&&w.Title==RootReviewTitle);
                        if(rootReview is null)return;
                        var choices=Visuals<ListBox>(rootReview).Single();var accept=ReviewButton(rootReview,"Подтвердить выбор");
                        Need(choices.SelectedIndex==-1&&!accept.IsEnabled&&Text(rootReview).Contains(SqlServerExcelExistingUpdate.ReviewSourceText(actualReviewBlock,reviewRow!.Source),StringComparison.Ordinal),"root review missing exact source or preselected physical family");
                        var candidates=choices.Items.Cast<object>().Select((o,i)=>(Row:Member(o,"Row") as ExcelExistingDbRow,Index:i)).ToArray();
                        choices.SelectedIndex=candidates.Single(c=>c.Row?.Id==FamilyParent).Index;
                        Need(accept.IsEnabled,"actual explicit root selection didn't enable nested review");
                        stage=6;rootReview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(accept)));return;
                    }
                    if(stage==6&&rootReview is not null)
                    {
                        childReview=Application.Current.Windows.OfType<Window>().SingleOrDefault(w=>w.IsVisible&&w.IsLoaded&&ReferenceEquals(w.Owner,rootReview)&&w.Title==ChildReviewTitle);
                        if(childReview is null)return;
                        var selectors=Visuals<ComboBox>(childReview).ToArray();var accept=ReviewButton(childReview,"Подтвердить комплектующие");
                        Need(selectors.Length==2&&selectors.All(c=>c.SelectedIndex==-1)&&!accept.IsEnabled,"nested family review preselected child or accepted incomplete pair");
                        for(int i=0;i<2;i++)
                        {
                            Need(Text(childReview).Contains(SqlServerExcelExistingUpdate.ReviewSourceText(actualReviewBlock,childOffer!.Rows[i].Source),StringComparison.Ordinal),"actual physical child source missing");
                            var choices=selectors[i].Items.Cast<object>().Select((o,index)=>(Row:Member(o,"Row") as ExcelExistingDbRow,New:Member(o,"NewChild") is true,Index:index)).ToArray();
                            selectors[i].SelectedIndex=choices.Single(o=>i==0?o.Row?.Id==FamilyChild:o.New&&o.Row is null).Index;
                            Need(accept.IsEnabled==(i==1),"incomplete direct family accepted or complete explicit pair refused");
                        }
                        stage=7;childReview.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>Click(accept)));return;
                    }
                    if(stage==7&&rootReview is not null)
                    {
                        var parent=reviewRow!.Candidates.Single(c=>c.Id==FamilyParent);var child=childOffer!.Rows[0].Candidates.Single(c=>c.Id==FamilyChild);
                        if(ApproveText(thread,rootReview,ManualReviewTitle,text=>text.Contains(SqlServerExcelExistingUpdate.ReviewSourceText(actualReviewBlock,reviewRow.Source),StringComparison.Ordinal)&&
                            text.Contains(SqlServerExcelExistingUpdate.ReviewNativeText(parent),StringComparison.Ordinal)&&
                            text.Contains(SqlServerExcelExistingUpdate.ReviewSourceText(actualReviewBlock,childOffer.Rows[0].Source)+" → "+SqlServerExcelExistingUpdate.ReviewNativeText(child),StringComparison.Ordinal)&&
                            text.Contains(SqlServerExcelExistingUpdate.ReviewSourceText(actualReviewBlock,childOffer.Rows[1].Source)+" → добавить новую комплектующую",StringComparison.Ordinal)))
                        {stage=8;Console.WriteLine("EXCEL_FAMILY_UI exact_manual_mapping_confirmed=true parent=71149 retained_child=71150 new_source_row=7 default_no=true");}
                        return;
                    }
                    if(stage==8&&preview is not null&&rootReview is {IsVisible:false})
                    {
                        Need(!ReferenceEquals(Member(preview,"_scopedResult"),beforeReview)&&JournalCount(cs,nonce)==0,"actual family review returned without a new comparison; no DML");
                        familyReviewed=true;stage=2;return;
                    }
                    if(stage==3&&preview is not null&&Approve(thread,preview,mixedDescription)){stage=4;Console.WriteLine(mixed?"EXCEL_MIXED_UI exact_whole_packet_approved=true":"EXCEL_QTY_UI exact_one_row_approved=true");return;}
                    if(stage==4)ObservePostApproval();
                }
                catch(Exception ex){failure=ex;timer.Stop();if(stage<3&&preview is {IsVisible:true})preview.Close();}
            };
            using(var watchdog=new System.Threading.Timer(_=>{if(Interlocked.CompareExchange(ref stopped,1,0)==0){Console.Error.WriteLine("EXCEL_QTY_UI timeout stage="+stage+"; inspect exact native journal; never retry");Environment.Exit(1);}},null,TimeSpan.FromSeconds(75),Timeout.InfiniteTimeSpan))
            {
                timer.Start();try
                {
                    Console.WriteLine($"EXCEL_QTY_UI actual_menu_click=true menu_open={menu.IsOpen} can_transfer={page.CanTransferDocument} owner_hwnd={new WindowInteropHelper(window).Handle}");
                    entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));menuReturned=true;
                    Program.PumpUntil(()=>failure is not null||stage==4&&Member(page,"_specificationUpdateOpening") is false&&Idle()&&History("_scopedUndo").Length==1,"actual native Excel Apply and receipt");
                }
                catch(Exception) when(mixed&&stage==4){ObservePostApproval();throw;}
                finally{timer.Stop();Interlocked.Exchange(ref stopped,1);}
            }
            if(failure is not null)throw new InvalidOperationException("Actual Excel review failed",failure);
            Need(stage==4&&History("_scopedUndo").Length==1,"missing actual confirmed Excel operation; no replay");
            var ids=new HashSet<Guid>();var generatedIds=new HashSet<long>();long latestGenerated=0,auditId=0;string? auditDigest=null,graph=null;
            void Confirm(bool changed,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int count)
            {
                Need(ids.Add(step.Command.Intent.OperationId),"reused operation ID");var proof=VerifyJournal(cs,nonce,session,step.Command,step.Result,count,mixed,family);
                var expected=new Dictionary<(string,long,string),SqlWriteValue>(baseline){[("p",Position,"qty")]=SqlWriteValue.From(changed?2d:1d),[("p",Position,"extra_json")]=SqlWriteValue.From(changed?newExtra:originalExtra)};
                // qa_links is a derived diagnostic, not parent row data. A
                // single new direct child adds one own edge only on Apply/Redo.
                if(family&&changed)expected[("p",FamilyParent,"qa_links")]=SqlWriteValue.From(2L);
                var actual=ReadImage(cs,nonce);Need(expected.All(x=>actual.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),"native field outside own qty/provenance changed");
                if(formulaFamily)
                {
                    // The entire p.* image (including raw FLOAT bits, provenance,
                    // formula text/coefficients, native parent/order) was just
                    // compared. Only the diagnostic edge count changes on append.
                    Need(actual[("p",FamilyParent,"formulas")].MatchesNative(ParentFormulaMap)&&actual[("p",FamilyChild,"formulas")].MatchesNative(ChildFormulaMap),"retained formula was altered by own packet/history");
                    Console.WriteLine($"EXCEL_FORMULA_FAMILY_UI receipt={count} changed={changed} exact_parent_child_native_formula=true");
                }
                if(mixed)
                {
                    Need(proof is not null&&step.Command.Adapter is SqlExcelAppendCommand command&&command.RemovesSection!=changed,"own generated graph receipt has wrong direction");
                    long id=proof!.Ids[1];
                    if(changed){Need(generatedIds.Add(id)&&!baseline.Keys.Any(k=>k.Item1=="p"&&k.Item2==id),"Redo resurrected old/foreign native ID");latestGenerated=id;graph=proof.Graph;}
                    else Need(id==latestGenerated&&proof.Graph==graph,"Undo did not reverse exact generated graph");
                    if(auditId==0){auditId=proof.Audit;auditDigest=proof.AuditDigest;}
                    Need(proof.Audit==auditId&&proof.AuditDigest==auditDigest&&ReadMixedCatalog(cs,nonce)==append!.Value,"own retained audit/catalog changed");
                    var extra=actual.Where(x=>!expected.ContainsKey(x.Key)).ToArray();
                    Need(changed?extra.Length>0&&extra.All(x=>x.Key.Item1=="p"&&x.Key.Item2==id):extra.Length==0,"unexpected appended or remaining native rows");
                    if(changed)
                    {
                        object? Added(string field)=>actual[("p",id,field)].Value;
                        var extraJson=JsonNode.Parse((string)Added("extra_json")!)!.AsObject();
                        Need(Convert.ToInt64(Added("system_id"))==(family?FamilySystem:SystemId)&&Convert.ToInt64(Added("catalog_item_id"))==AppendCatalogId&&Convert.ToInt32(Added("source_row"))==(family?7:4)&&Convert.ToInt32(Added("order"))==proof.Order&&
                            Equals(Added("name"),append!.Value.Name)&&Equals(Added("unit"),append.Value.Unit)&&Equals(Added("qty"),3d)&&Equals(Added("price"),family?0d:4d)&&Equals(Added("purchase_price"),2d)&&
                            (family?Convert.ToInt64(Added("parent_id"))==FamilyParent:Added("parent_id") is null)&&Added("stage_src") is null&&Added("area_manual") is null&&Added("work_price") is null&&Added("work_cost") is null&&Added("work_sell") is null&&
                            new[]{"qa_proc","qa_links","qa_acts","qa_movements","qa_shipments"}.All(k=>Convert.ToInt64(Added(k))==0)&&
                            extraJson["excel_source_sha256"]?.GetValue<string>()==fingerprint&&ExcelSourceIdentity.FirstName((string)Added("extra_json")!)==append.Value.Name&&extraJson["excel_imported_qty"]?.GetValue<string>()=="3","new native physical root/provenance differs");
                    }
                    using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
                    {
                        using var cmd=new SqlCommand("""
                            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.change_log WHERE id=@audit AND entity=N'contract' AND action=N'excel_append' AND entity_id=@doc AND contract_id=@doc AND object_id=@owner) THEN 1 ELSE 0 END,
                                (SELECT COUNT(*) FROM dbo.change_log WHERE entity=N'contract' AND action=N'excel_append_operation' AND entity_id=@doc AND contract_id=@doc AND object_id=@owner AND LEFT(details,LEN(@prefix))=@prefix),
                                (SELECT COUNT(*) FROM dbo.positions WHERE id IN (SELECT value FROM OPENJSON(@generated)));
                            """,conn);
                        cmd.Parameters.AddWithValue("@audit",auditId);cmd.Parameters.AddWithValue("@doc",Document);cmd.Parameters.AddWithValue("@owner",Owner);
                        cmd.Parameters.AddWithValue("@prefix","ExcelQuantityAppendV2|"+step.Command.Intent.OperationId.ToString("N")+"|");cmd.Parameters.AddWithValue("@generated",System.Text.Json.JsonSerializer.Serialize(generatedIds));
                        using var r=cmd.ExecuteReader();Need(r.Read()&&r.GetInt32(0)==1&&r.GetInt32(1)==1&&r.GetInt32(2)==(changed?1:0)&&!r.Read(),"exact own audit/marker or global generated-ID absence differs");
                    }
                    Need(Member(page,"_estimate") is EstimateDocument d&&(changed?d.PositionsInOrder.Count(p=>p.Id==id&&p.Qty==3m&&(!family||p.ParentPositionId==FamilyParent))==1:!d.PositionsInOrder.Any(p=>p.Id==id)),"new root not visible/restored by actual UI");
                    Console.WriteLine($"EXCEL_MIXED_UI receipt={count} changed={changed} generated={id} audit={auditId} exact_native=true");
                }
                else Need(actual.Count==expected.Count,"additional native fields outside own qty/provenance changed");
                var changes=step.Result.Receipt!.Changes;Need(changes.Count==(mixed?3:2)&&changes.Count(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Id==Position)==2&&
                    (!mixed||changes.Any(c=>c.Target.Entity==SqlWriteEntity.Contract&&c.Target.Id==Document&&c.Target.Field=="excel_append_operation"&&c.After.MatchesNative(step.Command.Intent.OperationId.ToString("N"))))&&
                    changes.Any(c=>c.Target.Field=="qty"&&c.Before.MatchesNative(changed?1d:2d)&&c.After.MatchesNative(changed?2d:1d))&&
                    changes.Any(c=>c.Target.Field=="extra_json"&&c.Before.MatchesNative(changed?originalExtra:newExtra)&&c.After.MatchesNative(changed?newExtra:originalExtra))&&Visible(changed?2:1),"exact receipt or actual displayed quantity mismatch");
            }
            Confirm(true,History("_scopedUndo")[^1],1);
            void Move(bool undo,int count)
            {
                string from=undo?"_scopedUndo":"_scopedRedo",to=undo?"_scopedRedo":"_scopedUndo";int prior=History(from).Length,other=History(to).Length;
                Need(prior==1&&other==0&&Idle(),"previous genuine Excel history not settled");
                var button=Named<Button>(page,undo?"UndoButton":"RedoButton");var statusBlock=window.FindName("StatusText") as TextBlock;
                string? previousStatus=statusBlock?.Text,lastHistoryState=null;
                if(mixed)Console.WriteLine($"EXCEL_MIXED_HISTORY before_click={count} undo={undo} button_enabled={button.IsEnabled} button_visible={button.IsVisible} prior_operation={History(from)[^1].Command.Intent.OperationId} status=<{previousStatus}>");
                Click(button);
                bool CompleteHistory()
                {
                    int remaining=History(from).Length,arrived=History(to).Length;
                    if(!mixed)return Idle()&&remaining==0&&arrived==1;
                    bool pending=Member(page,"_scopedWritePending") is true,unresolved=Member(page,"_scopedUnresolved") is not null;
                    int pendingCount=Field<int>(page,"_pendingWrites");var recovery=Field<CellEditRecoveryLedger>(page,"_cellRecovery").Snapshot();
                    string? saveError=Member(page,"_saveError") as string,status=statusBlock?.Text;
                    bool errorStatus=statusBlock?.Foreground is SolidColorBrush brush&&brush.Color==Color.FromRgb(0xC5,0x30,0x30)&&status!=previousStatus;
                    string errors=string.Join(" | ",recovery.Select(r=>$"field={r.Edit.Field} unknown={r.UnknownCommit} error=<{r.Error}>"));
                    string state=$"EXCEL_MIXED_HISTORY count={count} undo={undo} remaining={remaining} arrived={arrived} write_pending={pending} pending_writes={pendingCount} server_conflict={Member(page,"_serverConflict")} unresolved={unresolved} readback_pending={Member(page,"_saveAwaitingReadback")} unsettled={page.HasUnsettledCacheWrites} recovery_count={recovery.Length} save_error=<{saveError}> status=<{status}> errors=<{errors}>";
                    if(lastHistoryState!=state){lastHistoryState=state;Console.WriteLine(state);Console.Out.Flush();}
                    if(!pending&&pendingCount==0&&!unresolved&&remaining==1&&arrived==0&&recovery.All(r=>!r.UnknownCommit)&&
                        (saveError is not null||recovery.Length!=0||errorStatus))
                    {
                        long journal=JournalCount(cs,nonce);Console.Error.WriteLine($"EXCEL_MIXED_HISTORY_SETTLED_REFUSAL expected_receipts={count} actual_journal={journal} no_history_move=true; never retry");
                        Console.Error.Flush();Console.Out.Flush();Environment.Exit(1);
                    }
                    return Idle()&&remaining==0&&arrived==1;
                }
                try{Program.PumpUntil(CompleteHistory,"actual own Excel "+(undo?"Undo":"Redo"));}
                catch(Exception) when(mixed){CompleteHistory();Console.Error.WriteLine("EXCEL_MIXED_HISTORY_NO_CONFIRMATION; inspect exact native journal; never retry");throw;}
                Confirm(!undo,History(to)[^1],count);
            }
            Move(true,2);Move(false,3);Move(true,4);
            Console.WriteLine(mixed?(formulaFamily?"EXCEL_FORMULA_FAMILY_REVIEW_UI_RESULT retained_parent=71149 retained_child=71150 exact_formula_maps=true ":family?"EXCEL_FAMILY_REVIEW_UI_RESULT retained_parent=71149 retained_child=71150 ":"EXCEL_MIXED_REVIEW_UI_RESULT ")+" actual_standard_menu=true actual_whole_packet_confirmation=true typed_receipts=4 existing_position=71136 generated_ids="+string.Join(",",generatedIds)+" qty=1->2->1->2->1 exact_native_restore=true own_history=true no_other_fields=true":"EXCEL_QTY_REVIEW_UI_RESULT actual_standard_menu=true actual_file_compare_checkbox_confirmation=true typed_receipts=4 position=71136 qty=1->2->1->2->1 exact_native_restore=true own_history=true no_other_fields=true");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{window?.Close();app?.Shutdown();if(path is not null&&File.Exists(path))File.Delete(path);}
    }
    private delegate bool Visitor(nint window,nint state);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread,Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint processId);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint window,Visitor visitor,nint state);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window,uint command);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint window,StringBuilder text,int capacity);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool SetWindowText(nint window,string text);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window,uint message,nint wparam,nint lparam);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint window,uint message,nint wparam,nint lparam);
    [DllImport("user32.dll")] private static extern bool EndDialog(nint window,nint response);
}

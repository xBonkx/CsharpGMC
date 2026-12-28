using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A1967: actual menu on a genuine, unlinked native KP in the supplied backup.
// Only the official by-system opt-in is enabled on this private copy.
// No source fixture writes, no fabricated groups, no manual replay.
internal static partial class RuntimeFinalQaAreaChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_AREA_ONLY";
    private static bool ArithmeticRequested=>Environment.GetEnvironmentVariable(Flag)=="2";
    private static bool WholePartialRequested=>Environment.GetEnvironmentVariable(Flag)=="3";
    // Separate untouched official runtime fixture: only the actual rectangular-by-system menu.
    private static bool WholeRectangularRequested=>Environment.GetEnvironmentVariable(Flag)=="5";
    private static bool RectangularRequested=>Environment.GetEnvironmentVariable(Flag)=="4"||WholeRectangularRequested;
    private static bool WholeRequested=>WholePartialRequested||WholeRectangularRequested;
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1"||ArithmeticRequested||WholePartialRequested||RectangularRequested;
    // The second selector is a separate, reviewed restore of the same backup,
    // with one exact arithmetic input seeded BEFORE installing the runtime.
    // It cannot retarget or replay the original exhausted Area C fixture.
    private static string Database=>WholeRectangularRequested?"GmcSmetaPilot_Test_Dot_AreaWholeRectSynthetic_20261229X":RectangularRequested?"GmcSmetaPilot_Test_Dot_AreaRectangularV2_20261229W":WholePartialRequested?"GmcSmetaPilot_Test_Dot_AreaWholePartial_20261228H":ArithmeticRequested?"GmcSmetaPilot_Test_Dot_AreaArithmetic_20261228B":"GmcSmetaPilot_Test_Dot_FinalQA_Area_20261227C";
    private static string Deployment=>WholeRectangularRequested?"9669d22703414c1aa4517cbac99254cf":RectangularRequested?"fb9c99d1f9214c328405b67ddaec83c4":WholePartialRequested?"065f565b848a4d3aaee70418beadf77b":ArithmeticRequested?"96c3c5c325a1430e8e5eacf5601c1cca":"0940d7ebe1bb4521b4c309e9691680e5";
    private static Guid DatabaseGuid=>Guid.Parse(WholeRectangularRequested?"095acb84-3bfb-448a-8f64-8074d6e2babb":RectangularRequested?"949d263d-2af3-44e7-9c71-e4c545bd2f0d":WholePartialRequested?"9894bae3-e8e6-4b7e-bc60-9842bb6eae8e":ArithmeticRequested?"37a959ea-076d-4586-b464-c2500f65df92":"80048248-3b93-4035-a99b-21052aad348b");
    private static Guid Epoch=>Guid.Parse(WholeRectangularRequested?"8fe248ad-b391-49aa-a59d-660087613c3b":RectangularRequested?"dbce7895-d364-4a02-a8f0-c102900f30aa":WholePartialRequested?"4c44fe56-6541-45d6-8cf8-764b60f1cd2b":ArithmeticRequested?"748302e6-f7cd-4d46-bcfb-1eaf7931b74f":"b2364027-846d-4c0c-aee0-4db5c93db098");
    private const string ArithmeticMap="""{"qty":"=5+5","purchase_price":"=700-14"}""";
    // Selector 5 owns an explicitly synthetic QA KP inserted additively before runtime install.
    // It does not claim that the historical backup contained this geometry.
    private static int Document=>WholeRectangularRequested?40075:30072;
    private static int ObjectId=>WholeRectangularRequested?30021:1;
    private static int Positions=>WholeRectangularRequested?4:47;
    private static int Systems=>WholeRectangularRequested?2:20;
    private const string SyntheticFormulaA="""{"qty":"=1+1","purchase_price":"=30+30"}""",
        SyntheticFormulaB="""{"qty":"=1+2","purchase_price":"=25+5"}""";
    private const string Collapse="Свернуть воздуховоды и изоляцию в м² — по системам",
        Expand="Развернуть м² обратно в строки";
    private static string CollapseCaption=>WholeRectangularRequested?"Свернуть только прямоугольные в м² — на всё КП":RectangularRequested?"Свернуть только прямоугольные в м² — по системам":Collapse;
    private static string AttemptPath=>WholeRectangularRequested?@"D:\GMC-S01-Dot-Cache-20261226\area-whole-rectangular-v2-synthetic-db-20261229X\whole-rectangular-synthetic-attempt.json":RectangularRequested?@"D:\GMC-S01-Dot-Cache-20261226\area-rectangular-v2-db-20261229W\area-rectangular-v2-attempt.json":WholePartialRequested?@"D:\GMC-S01-Dot-Cache-20261226\area-whole-partial-db-20261228H\whole-partial-attempt.json":ArithmeticRequested?@"D:\GMC-S01-Dot-Cache-20261226\area-arith-db-20261228B\area-arithmetic-attempt.json":
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalQAAreaC-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? F(object? instance,string field)=>instance?.GetType().GetField(field,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(field,Members)?.GetValue(instance);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_AREA: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&
            guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath),
            "exact reviewed area fixture required; never replay");
    }
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual control "+name);
    private static void Click(Button b)
    {
        Need(b.IsVisible&&b.IsEnabled,"actual button inaccessible "+b.Name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    private static void Click(MenuItem item)
    {
        Need(item.IsEnabled,"actual menu item inaccessible "+item.Header);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
    }
    private static string Body(Window w)=>string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(w).Select(t=>t.Text));
    private static Button Choice(Window w,string text)=>CostTabToolbarChecks.Walk<Button>(w).Single(b=>Equals(b.Content,text));
    private static long Id(Dictionary<string,object?> row)=>SqlInteger.RequireInt64(row["id"]);
    private static decimal NativeMoney(object? value)=>Money.FromDouble(Convert.ToDouble(value));

    private sealed record Native(SqlAreaBySystemCommand.Inspection Inspection,SqlAreaBySystemCommand.Original? Original,
        EstimateDocument Document,SqlWriteFeedCursor Cursor,long Journal,long[] OtherCounts,IReadOnlySet<string> Kinds);
    private static Native Read(string cs,string nonce,bool ordinary,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? step=null)
    {
        SqlRuntimeAdmission.RequireEpoch(Epoch);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
              EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
              AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch)
            THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",DatabaseGuid);verify.Parameters.AddWithValue("@deployment",Deployment);
            verify.Parameters.AddWithValue("@epoch",Epoch);
            Need(verify.ExecuteScalar() is true,"wrong native database/deployment");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial&&kinds.Contains(SqlAreaBySystemCommand.FixtureKind)&&
            !kinds.Contains("fixture32_kp_copy")&&!kinds.Contains("fixture32_kp_rate_transfer")&&!kinds.Contains("fixture32_empty_kp_to_trash")&&
            SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default),"wrong native area capability/generated slot");
        var inspection=SqlAreaBySystemCommand.Original.ReadOwned(conn,tx,Document,default);
        Need(inspection.Identity is {CompanyId:null,Kind:"kp",Schema32Fixture:true,
            Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}&&inspection.Identity.ContractId==Document&&
            inspection.Identity.ObjectId==ObjectId&&inspection.Identity.ProtocolEpoch==Epoch,
            "actual native standalone area identity differs");
        var original=ordinary?SqlAreaBySystemCommand.Original.ForDisplay(conn,tx,inspection,default):null;
        if(step is {} applied)
        {
            var command=applied.Command.Adapter as SqlAreaBySystemCommand??throw new InvalidOperationException("actual area history adapter missing");
            var intent=applied.Command.Intent;
            Need(command.Intent==intent&&command.FixtureNonce==nonce&&intent.ProtocolEpoch==Epoch&&command.WholeContract==WholeRequested&&
                command.RectangularOnly==RectangularRequested&&SqlWriteReceipt.IsConfirmed(intent.ClientSessionId,intent,applied.Result),
                "actual own by-system confirmed history absent");
            using(var journal=new SqlCommand("""
                SELECT client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
                FROM dbo.gmc_write_operations WHERE operation_id=@operation;
                """,conn,tx))
            {
                journal.Parameters.AddWithValue("@operation",intent.OperationId);
                using var reader=journal.ExecuteReader();
                Need(reader.Read()&&reader.GetGuid(0)==intent.ClientSessionId&&
                    ((byte[])reader.GetValue(1)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
                    reader.GetInt32(2)==SqlWriteReceiptCodec.Version&&reader.GetByte(3)==1&&!reader.IsDBNull(4),
                    "own exact durable area receipt absent");
                var receipt=SqlWriteReceiptCodec.Decode((byte[])reader.GetValue(4),intent);
                var actual=applied.Result.Receipt!;
                Need(receipt.Changes.SequenceEqual(actual.Changes),"durable actual receipt differs");
                byte[]? generated=reader.IsDBNull(5)?null:(byte[])reader.GetValue(5);
                Need((generated is null&&actual.GeneratedIdentity is null||
                    generated is not null&&actual.GeneratedIdentity is {} artifact&&generated.SequenceEqual(artifact))&&
                    (!command.IsExpansion||WholeRequested?generated is not null:generated is null)&&!reader.Read()&&!reader.NextResult(),
                    "exact generated collapse/inverse identity slot differs");
            }
            var hydrated=command.AttachCommittedIds(conn,tx,applied.Result,default);
            command.RequireReadbackEdges(conn,tx,hydrated,default);
            Need(command.MatchesReadback(inspection,hydrated),"existing typed protected image/readback differs");
        }
        var dto=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true).GetAwaiter().GetResult();
        using var counts=new SqlCommand("""
            SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
              (SELECT COUNT_BIG(*) FROM dbo.contracts),(SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id<>@doc),
              (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id<>@doc),
              (SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.procurement),
              (SELECT COUNT_BIG(*) FROM dbo.movements),(SELECT COUNT_BIG(*) FROM dbo.shipment_lines);
            """,conn,tx);
        counts.Parameters.AddWithValue("@doc",Document);
        using var countReader=counts.ExecuteReader();
        Need(countReader.Read(),"missing exact area baseline counts");
        var count=Enumerable.Range(0,countReader.FieldCount).Select(countReader.GetInt64).ToArray();
        Need(!countReader.Read()&&!countReader.NextResult(),"ambiguous native area counts");
        countReader.Close();tx.Commit();
        return new(inspection,original,dto,cursor,count[0],count[1..],kinds);
    }

    // Native estimates use Id=0 for every system pseudo-row; its real identity is
    // SystemId. Physical positions keep their own positive Id, even if systems
    // and positions happen to share the same integer in separate tables.
    private static (RowKind Kind,int NativeId) RowKey(EstimateRow row)
    {
        Need(row.SystemId>0&&(row.Kind switch
        { RowKind.System=>row.Id==0, RowKind.Position=>row.Id>0, _=>false }),
            "visible/native row has no exact physical system or position identity");
        return (row.Kind,row.IsSystem?row.SystemId:row.Id);
    }

    private static bool SameShown(EstimateRow shown,EstimateRow native)=>
        shown.Kind==native.Kind&&shown.Id==native.Id&&shown.SystemId==native.SystemId&&shown.ParentPositionId==native.ParentPositionId&&
        shown.IsAreaSummary==native.IsAreaSummary&&shown.IsSub==native.IsSub&&shown.OutOfKp==native.OutOfKp&&
        shown.Name==native.Name&&shown.Unit==native.Unit&&shown.Qty==native.Qty&&shown.Price==native.Price&&
        shown.PurchasePrice==native.PurchasePrice&&shown.Amount==native.Amount&&shown.Formulas==native.Formulas&&shown.Note==native.Note;

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        if(WholePartialRequested)return RunWholePartial(page,cs,nonce);
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");
        object? M(string name)=>F(page,name);
        var session=(Guid)M("_scopedSession")!;
        bool Current()=>main.IsCurrentEstimatePage(Document,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate")&&
            Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible;
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            M("_materialsPrewarmScheduled") is false&&M("_scopedPublishedArea") is {} pub&&
            ReferenceEquals(F(pub,"Displayed"),M("_estimate"))&&ReferenceEquals(F(pub,"Cursor"),M("_scopedCursor"))&&Equals(F(pub,"Nonce"),nonce);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        var more=Named<Button>(page,"MoreActionsButton");
        var undo=Named<Button>(page,"UndoButton");var redo=Named<Button>(page,"RedoButton");
        void WaitFor(string label,Func<bool> ready)
        {
            try{Program.PumpUntil(()=>Failed()||ready(),label);}
            finally{if(Failed()||!ready())Console.WriteLine($"FINAL_QA_AREA_WAIT phase={label} current={Current()} idle={Idle()} " +
                $"guard={page.CanTransferDocument} recovery={page.HasCellRecovery} unavailable=<{F(M("_scopedPublishedArea"),"ScopeRefusal")}> " +
                $"collapse_refusal=<{F(M("_scopedPublishedArea"),"CollapseRefusal")}> status=<{Named<TextBlock>(main,"StatusText").Text}>");}
            Need(!Failed()&&ready(),label+" failed; no replay");
        }
        WaitFor("initial exact current native area publication",Idle);
        // Three small, genuine ordinary KPs verified in the reviewed restore.
        // Open these read-only to evict the prior view via the normal LRU.
        var visitors=new (int Id,int Owner)[]{(30073,10020),(20070,10020),(39,13)};
        if(ArithmeticRequested)Need(visitors.Length==EstimateCachePolicy.MaxViews&&main.RetentionContains(page),
            "fresh fixture cannot evict this ordinary view via normal navigation");
        var baseline=Read(cs,nonce,ordinary:true);
        var fullOriginal=baseline.Original??throw new InvalidOperationException("native first area original absent");
        var original=WholeRectangularRequested?fullOriginal.WholeRectangularVariant??throw new InvalidOperationException("native synthetic whole rectangular original absent"):
            RectangularRequested?fullOriginal.RectangularVariant??throw new InvalidOperationException("native rectangular original absent"):fullOriginal;
        Need(baseline.Journal==0&&baseline.Inspection.Image.Snapshot.Rows("positions").Count==Positions&&
            baseline.Inspection.Image.Snapshot.Rows("systems").Count==Systems&&baseline.OtherCounts[0]==(WholeRectangularRequested?54:53)&&
            baseline.Inspection.Image.Snapshot.Rows("contract").Single()["m2_mode"] is ""&&
            !fullOriginal.RectangularOnly&&!fullOriginal.Whole&&fullOriginal.Groups.Count>=(WholeRectangularRequested?2:5)&&
            original.RectangularOnly==RectangularRequested&&original.Whole==WholeRectangularRequested&&
            (RectangularRequested?original.Groups.Count==1&&original.Mode==(WholeRectangularRequested?"all_rect":"sys_rect"):original.Groups.Count>=5)&&
            History().Length==0&&History(false).Length==0,
            "exact fresh native area source differs");
        // Five genuine duct rows independently inspected in the supplied backup.
        // Do not infer the remaining canonical members from text; the actual
        // typed native planner determines them and must retain these five.
        var known=new (long Id,long System,decimal Area,decimal Price,decimal Purchase)[]
        { (71150,42959,10m,1200m,686m),(71156,42963,21m,1350m,842m),(71157,42964,5m,1200m,686m),
          (71163,42966,13m,1200m,686m),(71168,42967,7m,1200m,686m) };
        var sourceRows=baseline.Inspection.Image.Snapshot.Rows("positions").ToDictionary(Id);
        var sourceSystems=baseline.Inspection.Image.Snapshot.Rows("systems").ToDictionary(Id);
        var fullCandidates=fullOriginal.Groups.SelectMany(g=>g.Rows).ToDictionary(r=>r.Id);
        var candidates=original.Groups.SelectMany(g=>g.Rows).ToDictionary(r=>r.Id);
        if(!WholeRectangularRequested)Need(known.All(k=>sourceRows.TryGetValue(k.Id,out var row)&&row["system_id"] is long sys&&sys==k.System&&
            row["unit"] is "м2"&&NativeMoney(row["qty"])==k.Area&&NativeMoney(row["price"])==k.Price&&
            NativeMoney(row["purchase_price"])==k.Purchase&&row["area_manual"] is null&&
            fullCandidates.TryGetValue(k.Id,out var candidate)&&candidate.SystemId==k.System&&candidate.Area==k.Area&&
            candidate.Amount==k.Area*k.Price&&candidate.PurchaseAmount==k.Area*k.Purchase),
            "exact nonfabricated known native m2 source witness differs");
        if(ArithmeticRequested)
            Need(Equals(sourceRows[71150]["formulas"],ArithmeticMap),"exact native arithmetic witness missing");
        if(WholeRectangularRequested)
        {
            // Two compatible rectangular end-caps on distinct original sections
            // plus one excluded round and one ambiguous duct. Geometry is explicit:
            // 2*(0.4*0.3+0.02*1.4)=0.296; 3*(0.6*0.2+0.02*1.6)=0.456.
            // Whole area 0.752, sale 690, purchase 210; unit values 917.55/279.26.
            var contract=baseline.Inspection.Image.Snapshot.Rows("contract").Single();
            Need(Equals(contract["name"],"SYNTHETIC QA ONLY all_rect X")&&
                original is {ExistingWholeSystemId:null,NewWholeSystemOrder:2}&&
                sourceSystems.Keys.Order().SequenceEqual(new long[]{52991,52992})&&
                sourceSystems.Values.All(r=>r["parent_id"] is null&&!Equals(r["name"],Area.AllSystems))&&
                fullCandidates.Keys.Order().SequenceEqual(new long[]{81362,81363,81364,81365})&&
                candidates.Keys.Order().SequenceEqual(new long[]{81362,81365}),"synthetic whole native fixture not exact");
            (long Id,long System,int Order,string Name,string Unit,decimal Qty,decimal Sale,decimal Purchase,string Formulas)[] expected=
            [ (81362,52991,0,"Заглушка 400х300","шт",2,120,60,SyntheticFormulaA),
              (81363,52991,1,"Заглушка Ø250","шт",1,200,100,""),
              (81364,52992,0,"Воздуховод оцинк. 0,7мм","м2",7,100,50,""),
              (81365,52992,1,"Заглушка 600х200","шт",3,150,30,SyntheticFormulaB) ];
            Need(expected.All(e=>sourceRows.TryGetValue(e.Id,out var r)&&Equals(r["system_id"],e.System)&&
                Equals(r["order"],e.Order)&&Equals(r["name"],e.Name)&&Equals(r["unit"],e.Unit)&&
                NativeMoney(r["qty"])==e.Qty&&NativeMoney(r["price"])==e.Sale&&NativeMoney(r["purchase_price"])==e.Purchase&&
                Equals(r["formulas"],e.Formulas)&&r["parent_id"] is null&&r["area_manual"] is null)&&
                candidates[81362].Area==0.296m&&candidates[81362].Amount==240m&&candidates[81362].PurchaseAmount==120m&&
                candidates[81365].Area==0.456m&&candidates[81365].Amount==450m&&candidates[81365].PurchaseAmount==90m&&
                original.Groups.Single().OriginalSystemId is null&&original.Groups.Single().Area==0.752m&&
                original.Groups.Single().Money==690m&&original.Groups.Single().Purchase==210m,
                "synthetic exact two-section rows, arithmetic formulas or geometry differ");
        }
        else if(RectangularRequested)
        {
            // Genuine unmodified backup: the single rectangular end-cap 400x300
            // is 0.4*0.3 + 0.02*(2*(0.4+0.3)) = 0.148 m². The five duct
            // rows without unambiguously rectangular dimensions must stay ordinary.
            var endCap=sourceRows[71154];
            Need(candidates.Count==1&&candidates.TryGetValue(71154,out var rect)&&
                rect.SystemId==42962&&rect.Order==1&&rect.Area==0.148m&&rect.Amount==0m&&rect.PurchaseAmount==0m&&
                fullCandidates.ContainsKey(71154)&&known.All(k=>!candidates.ContainsKey(k.Id))&&
                endCap["name"] is "Заглушка 400х300"&&endCap["unit"] is "шт"&&
                NativeMoney(endCap["qty"])==1m&&NativeMoney(endCap["price"])==0m&&
                endCap["purchase_price"] is null&&endCap["area_manual"] is null&&endCap["parent_id"] is null,
                "exact native rectangular end-cap and excluded duct rows differ");
        }
        var pubBasis=F(M("_scopedPublishedArea"),"Original") as SqlAreaBySystemCommand.Original;
        var pubOriginal=WholeRectangularRequested?pubBasis?.WholeRectangularVariant:RectangularRequested?pubBasis?.RectangularVariant:pubBasis;
        Need(pubOriginal is not null&&pubOriginal.Identity==original.Identity&&
            SqlAreaBySystemCommand.Original.MatchesImage(original.Image,pubOriginal.Image)&&
            pubOriginal.Groups.SelectMany(g=>g.Rows).SequenceEqual(original.Groups.SelectMany(g=>g.Rows)),
            "mounted native area plan differs from independent source capture");
        Console.WriteLine($"FINAL_QA_AREA_BASIS groups={original.Groups.Count} children={candidates.Count} area={original.Groups.Sum(g=>g.Area)} "+
            $"rect_variant={original.RectangularVariant is not null} whole_variant={original.WholeVariant is not null} known_rows={known.Length}");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,ObjectId,StartedUtc=DateTime.UtcNow});

        var wholeSections=new List<long>();
        bool SameNative(Dictionary<string,object?> before,Dictionary<string,object?> after)=>before.Count==after.Count&&
            before.All(f=>after.TryGetValue(f.Key,out var value)&&SqlWriteValue.From(f.Value).MatchesNative(value));
        HashSet<long> Frame(long journal,bool collapsed,(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? step=null,
            bool reopened=false)
        {
            var native=Read(cs,nonce,ordinary:!collapsed,step);
            var positionRows=native.Inspection.Image.Snapshot.Rows("positions").ToDictionary(Id);
            var sections=native.Inspection.Image.Snapshot.Rows("systems").ToDictionary(Id);
            Need(native.Journal==journal&&native.Kinds.SetEquals(baseline.Kinds)&&native.OtherCounts.SequenceEqual(baseline.OtherCounts)&&
                sections.Count==Systems+(collapsed&&WholeRectangularRequested?1:0)&&Current()&&
                M("_scopedCursor") is SqlWriteFeedCursor shownCursor&&shownCursor.IsSameCompletedCheckpoint(native.Cursor)&&
                M("_estimate") is EstimateDocument shown&&shown.ContractId==Document&&shown.Totals==native.Document.Totals&&
                shown.Rows.Count==native.Document.Rows.Count,"native area totals/context/owner/physical count differs");
            var shownRows=((EstimateDocument)M("_estimate")!).Rows.ToDictionary(RowKey);
            Need(native.Document.Rows.All(r=>shownRows.TryGetValue(RowKey(r),out var actual)&&SameShown(actual,r)),
                "actual visible estimate row projection differs from native DTO");
            if(ArithmeticRequested)
                Need(Equals(positionRows[71150]["formulas"],ArithmeticMap)&&Equals(positionRows[71150]["qty"],sourceRows[71150]["qty"])&&
                    Equals(positionRows[71150]["purchase_price"],sourceRows[71150]["purchase_price"]),"native arithmetic or exact numeric inputs changed");
            var summaries=positionRows.Keys.Except(sourceRows.Keys).ToHashSet();
            var shownSummary=shownRows.Values.Where(r=>r.IsAreaSummary).Select(r=>(long)r.Id).ToHashSet();
            Need(shownSummary.SetEquals(summaries),"actual area summary projection does not correspond to native inserted IDs");
            var mounted=Named<DataGrid>(page,"EstimateGrid").Items.OfType<EditableEstimateRow>()
                .Where(r=>r.IsAreaSummary).Select(r=>(long)r.Id).ToHashSet();
            if(collapsed)
            {
                var applied=step??throw new InvalidOperationException("actual collapsed own history missing");
                var areaCommand=applied.Command.Adapter as SqlAreaBySystemCommand??
                    throw new InvalidOperationException("actual collapsed own area adapter missing");
                Need(!areaCommand.IsExpansion&&summaries.Count==original.Groups.Count&&positionRows.Count==Positions+summaries.Count&&
                    sourceRows.Keys.All(positionRows.ContainsKey)&&mounted.SetEquals(summaries)&&
                    Equals(native.Inspection.Image.Snapshot.Rows("contract").Single()["m2_mode"],original.Mode),
                    "collapsed native/mounted summary count or actual own command differs");
                long? wholeSection=null;
                if(WholeRectangularRequested)
                {
                    var made=sections.Keys.Except(sourceSystems.Keys).ToArray();
                    Need(made.Length==1&&sourceSystems.All(p=>sections.TryGetValue(p.Key,out var raw)&&SameNative(p.Value,raw)),
                        "synthetic whole collapse changed a native home section");
                    wholeSection=made.Single();var section=sections[wholeSection.Value];wholeSections.Add(wholeSection.Value);
                    var summary=positionRows[summaries.Single()];
                    Need(Equals(section["name"],Area.AllSystems)&&Equals(section["contract_id"],(long)Document)&&
                        Equals(section["order"],2)&&section["parent_id"] is null&&section["stage_sys_src"] is null&&
                        sourceRows.Where(p=>!candidates.ContainsKey(p.Key)).All(p=>SameNative(p.Value,positionRows[p.Key]))&&
                        candidates.Values.All(c=>positionRows[c.Id].Count==sourceRows[c.Id].Count&&
                            sourceRows[c.Id].Where(f=>f.Key is not ("system_id" or "parent_id" or "extra_json")).All(f=>positionRows[c.Id].TryGetValue(f.Key,out var value)&&SqlWriteValue.From(f.Value).MatchesNative(value))&&
                            AreaCollapsePlan.OriginalLocation((string?)positionRows[c.Id]["extra_json"])==(c.SystemId,c.Order))&&
                        NativeMoney(summary["qty"])==0.752m&&NativeMoney(summary["price"])==917.55m&&NativeMoney(summary["purchase_price"])==279.26m,
                        "synthetic whole exact service section, geometry/formulas or excluded rows differ");
                }
                else if(RectangularRequested)
                {
                    var summary=positionRows[summaries.Single()];
                    var child=positionRows[71154];
                    Need(sourceRows.Where(p=>p.Key!=71154).All(p=>positionRows[p.Key].Count==p.Value.Count&&
                        p.Value.All(f=>positionRows[p.Key].TryGetValue(f.Key,out var value)&&SqlWriteValue.From(f.Value).MatchesNative(value)))&&
                        sourceRows[71154].Count==child.Count&&
                        sourceRows[71154].Where(f=>f.Key is not ("parent_id" or "extra_json")).All(f=>child.TryGetValue(f.Key,out var value)&&SqlWriteValue.From(f.Value).MatchesNative(value))&&
                        AreaCollapsePlan.OriginalLocation((string?)child["extra_json"])==(42962L,1)&&
                        NativeMoney(summary["qty"])==0.148m&&NativeMoney(summary["price"])==0m&&summary["purchase_price"] is null,
                        "rectangular-only changed an excluded row or lost exact end-cap location/area");
                }
                foreach(var group in original.Groups)
                {
                    var parents=group.Rows.Select(r=>Convert.ToInt64(positionRows[r.Id]["parent_id"])).Distinct().ToArray();
                    Need(parents is [var summary]&&summaries.Contains(summary)&&areaCommand.HasOwnSummary(applied.Result,reopened?areaCommand.Intent.ClientSessionId:session,summary)&&
                        Convert.ToInt64(positionRows[summary]["system_id"])==(wholeSection??group.OriginalSystemId)&&
                        group.Rows.All(r=>Convert.ToInt64(positionRows[r.Id]["system_id"])==(wholeSection??r.SystemId)),
                        "protected actual group ID/child membership differs");
                }
            }
            else Need(summaries.Count==0&&mounted.Count==0&&positionRows.Count==Positions&&
                SqlAreaBySystemCommand.Original.MatchesImage(baseline.Inspection.Image,native.Inspection.Image)&&
                baseline.Document.Totals==native.Document.Totals,"full original native area image/totals not restored");
            Console.WriteLine($"FINAL_QA_AREA_FRAME journal={journal} collapsed={collapsed} summaries={summaries.Count} positions={positionRows.Count} "+
                $"systems={sections.Count} actual_grid={mounted.Count} original_cells={sourceRows.Values.Sum(r=>r.Count)}");
            return summaries;
        }
        Frame(0,false);
        MenuItem Open(string caption)
        {
            Need(Idle(),"actual area page no longer idle");
            var menu=CostTabToolbarChecks.OpenMenu(more,()=>Click(more));
            var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,caption));
            Need(menu.IsOpen&&ReferenceEquals(menu.PlacementTarget,more)&&item.IsEnabled,
                $"actual area menu refused {caption}: {item.ToolTip}");
            return item;
        }
        void Confirm(string caption,bool accepted)
        {
            var item=Open(caption);bool seen=false;
            CostTabToolbarChecks.OpenModal<Window>(()=>Click(item),dialog=>
            {
                var body=Body(dialog);
                Need(dialog.GetType()==typeof(Window)&&ReferenceEquals(dialog.Owner,main)&&
                    (caption==CollapseCaption?dialog.Title=="Сворачивание в м²"&&body.Contains(WholeRectangularRequested?"на всё КП":"по системам",StringComparison.Ordinal)&&
                        (!RectangularRequested||body.Contains("оставив круглые и неоднозначные",StringComparison.Ordinal))&&
                        body.Contains($"{candidates.Count} строк в {original.Groups.Count} группах.",StringComparison.Ordinal):
                        dialog.Title=="Развернуть м²"&&body.Contains("Развернуть все оставшиеся группы м² по исходному снимку?",StringComparison.Ordinal)),
                    "wrong exact owned area modal; no confirmation");
                var no=Choice(dialog,"Нет");var yes=Choice(dialog,"Да");
                Need(no.IsDefault&&!yes.IsDefault,"area action default must be No");
                seen=true;Click(accepted?yes:no);
            });
            Need(seen,"actual area confirmation absent");
        }
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) Settle(bool onUndo,bool expansion,Guid? previous=null)
        {
            bool Done()=>Idle()&&History(onUndo) is [var step]&&History(!onUndo).Length==0&&
                step.Command.Adapter is SqlAreaBySystemCommand c&&c.IsExpansion==expansion&&c.RectangularOnly==RectangularRequested&&c.WholeContract==WholeRectangularRequested&&
                step.Command.Intent.OperationId!=previous&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&
                Equals(F(M("_scopedPublishedArea"),onUndo?"CanUndo":"CanRedo"),step.Command.Intent.OperationId)&&
                (onUndo?undo.IsEnabled:redo.IsEnabled);
            WaitFor("exact actual area history/native publication",Done);
            return History(onUndo).Single();
        }

        Confirm(CollapseCaption,accepted:false);WaitFor("default No leaves exact original owner",Idle);Frame(0,false);
        Need(History().Length==0&&History(false).Length==0,"cancel changed actual Undo/Redo");
        Confirm(CollapseCaption,accepted:true);
        var collapse=Settle(onUndo:true,expansion:false);var first=Frame(1,true,collapse);
        if(ArithmeticRequested)
        {
            var oldPage=page;var oldSession=session;
            var checkpoint=(SqlWriteFeedCursor)M("_scopedCursor")!;
            var host=Named<ContentControl>(main,"PageHost");
            void Close()
            {
                main.RetentionClose();
                Program.PumpUntil(()=>host.Content is null&&main.RetentionCacheState() is {Settled:true,OverBudget:false},
                    "ordinary clean cache detachment");
            }
            void Visit(int id,int owner)
            {
                main.RetentionOpen(id);
                Program.PumpUntil(()=>host.Content is EstimateView view&&view.IsLoaded&&view.IsEnabled&&
                    main.IsCurrentEstimatePage(id,owner,view)&&view.ScopedNonce==nonce&&view.ScopedCursor is {} read&&
                    read.IsSameCompletedCheckpoint(checkpoint)&&view.CanTransferDocument,"ordinary native visit "+id);
            }
            Close();
            foreach(var visit in visitors){Visit(visit.Id,visit.Owner);Close();}
            Need(!main.RetentionContains(oldPage),"ordinary cache did not evict prior owner; no artificial history reset");
            Visit(Document,ObjectId);
            page=(EstimateView)host.Content;session=(Guid)M("_scopedSession")!;
            more=Named<Button>(page,"MoreActionsButton");undo=Named<Button>(page,"UndoButton");redo=Named<Button>(page,"RedoButton");
            WaitFor("actual reopened area from protected journal",Idle);
            Need(!ReferenceEquals(page,oldPage)&&session!=oldSession&&History().Length==0&&History(false).Length==0&&
                !undo.IsEnabled&&!redo.IsEnabled&&F(M("_scopedPublishedArea"),"Reopened") is SqlAreaBySystemCommand.ReopenedSource reopened&&
                reopened.CanExpand(session,null)&&!reopened.CanExpand(oldSession,null),"reopened page acquired foreign Undo or lost explicit expansion");
            Frame(1,true,collapse,reopened:true);
            Confirm(Expand,accepted:true);
            var expansion=Settle(onUndo:true,expansion:true,collapse.Command.Intent.OperationId);Frame(2,false,expansion);
            Click(undo);var restored=Settle(onUndo:false,expansion:false,expansion.Command.Intent.OperationId);
            var restoredIds=Frame(3,true,restored);
            Need(!restoredIds.Overlaps(first),"own Undo resurrected retired first-client generated IDs");
            Click(redo);var final=Settle(onUndo:true,expansion:true,restored.Command.Intent.OperationId);Frame(4,false,final);
            Need(new[]{collapse.Command.Intent.OperationId,expansion.Command.Intent.OperationId,restored.Command.Intent.OperationId,
                final.Command.Intent.OperationId}.Distinct().Count()==4,"reopened own receipt IDs not distinct");
            Console.WriteLine($"FINAL_QA_AREA_ARITHMETIC_RESULT actual_reopen=true distinct_sessions=true foreign_undo=false explicit_expand=true "+
                $"actual_own_undo=true actual_own_redo=true native_arithmetic=true exact_raw_restored=true journal=4 groups={original.Groups.Count} "+
                $"old_owner={oldSession} reopen_owner={session} first_ids={string.Join(",",first.Order())} undo_ids={string.Join(",",restoredIds.Order())}");
            return 0;
        }
        Click(undo);var back=Settle(onUndo:false,expansion:true,collapse.Command.Intent.OperationId);Frame(2,false,back);
        Click(redo);var again=Settle(onUndo:true,expansion:false,back.Command.Intent.OperationId);var second=Frame(3,true,again);
        Need(!first.Overlaps(second),"Redo reused retired generated summaries instead of new protected IDs");
        Confirm(Expand,accepted:true);
        var expanded=Settle(onUndo:false,expansion:true,again.Command.Intent.OperationId);Frame(4,false,expanded);
        Need(new[]{collapse.Command.Intent.OperationId,back.Command.Intent.OperationId,again.Command.Intent.OperationId,
            expanded.Command.Intent.OperationId}.Distinct().Count()==4,"area own receipt IDs not distinct");
        if(WholeRectangularRequested)
            Need(wholeSections.Count==2&&wholeSections.Distinct().Count()==2,"Redo reused retired whole service section identity");
        Console.WriteLine($"FINAL_QA_AREA_RESULT actual_cancel=true by_system={!WholeRectangularRequested} actual_undo=true actual_redo=true actual_expand=true "+
            $"rectangular_only={RectangularRequested} synthetic_qa_only={WholeRectangularRequested} whole_sections={string.Join(",",wholeSections)} excluded_known={(WholeRectangularRequested?2:RectangularRequested?known.Length:0)} groups={original.Groups.Count} children={candidates.Count} first_summary_ids={string.Join(",",first.Order())} "+
            $"redo_summary_ids={string.Join(",",second.Order())} journal=4 distinct=4 full_raw_restored=true "+
            $"collapse_op={collapse.Command.Intent.OperationId} undo_op={back.Command.Intent.OperationId} "+
            $"redo_op={again.Command.Intent.OperationId} expand_op={expanded.Command.Intent.OperationId}");
        return 0;
    }
}

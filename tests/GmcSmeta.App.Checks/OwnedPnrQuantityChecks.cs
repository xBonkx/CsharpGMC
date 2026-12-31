using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A fresh provenance-checked schema32 fixture, actual WPF events, normal command executor and terminal reader.
// Hold only the first physical writer; no fabricated native originals, ACK, cursor or screen data.
internal static class OwnedPnrQuantityChecks
{
    internal static int Run(string path, bool refuse = false,bool sale = false,bool reverse = false,bool transport = false,SqlTotalsArticle? expenseKind = null,bool clearExpense = false,bool smr = false,string mode = "sum",bool footerPercent = false,bool triple = false,int tripleRootIndex=0,bool twoRoots=false,int twoRootArticleIndex=2,bool oppositeRootField=false,bool fourWrites=false,string? fourSequence=null)
    {
        var requestedNative=Environment.GetEnvironmentVariable("GMC_INPUT_PNR_NATIVE_ACCEPTANCE");
        bool nativeAcceptance=requestedNative=="A1117";
        if (!string.IsNullOrEmpty(requestedNative) && !nativeAcceptance)
            throw new InvalidDataException("Unknown native PNR acceptance selector.");
        byte[]? manifestBytes=null;
        string? manifestHash=null;
        if(nativeAcceptance)
        {
            NativeNeed(!refuse&&!sale&&!reverse&&!transport&&!expenseKind.HasValue&&!clearExpense&&!smr&&mode=="sum"&&
                !footerPercent&&!triple&&tripleRootIndex==0&&!twoRoots&&twoRootArticleIndex==2&&!oppositeRootField&&
                !fourWrites&&fourSequence is null,"only the reviewed positive A1117 pair");
            NativeNeed(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
                Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
                Path.IsPathFullyQualified(path)&&!path.StartsWith("\\\\",StringComparison.Ordinal)&&Path.GetFileName(path)=="fixture.json"&&
                (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0&&new FileInfo(path).Length is >0 and <=65536,
                "fresh isolated local provisioner manifest required");
            var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_PNR_NATIVE_ACCEPTANCE","GMC_INPUT_PNR_MANIFEST_SHA256"};
            NativeNeed(Environment.GetEnvironmentVariable("GMC_S01_DIAGNOSTIC_CASE_ID") is null&&
                !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                    !selectors.Contains(k)&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(k))),
                "normal activation and exact A1117 selectors required");
            manifestBytes=File.ReadAllBytes(path);
            NativeNeed(manifestBytes.Length is >0 and <=65536,"manifest changed or exceeded its reviewed bound");
            manifestHash=Convert.ToHexString(SHA256.HashData(manifestBytes));
            NativeNeed(string.Equals(manifestHash,Environment.GetEnvironmentVariable("GMC_INPUT_PNR_MANIFEST_SHA256"),
                StringComparison.OrdinalIgnoreCase),"exact independently approved manifest SHA256 required");
        }
        using var manifest = manifestBytes is null ? JsonDocument.Parse(File.ReadAllText(path)) : JsonDocument.Parse(manifestBytes);
        string Get(string name) => manifest.RootElement.GetProperty(name).GetString() ?? "";
        var nonce=Get("Nonce"); var epoch=Get("Epoch"); var instance=Get("Instance");
        if (Get("FixtureProfile")!=(clearExpense ? "strict-expense-clear-v1" : mode!="sum" ? $"strict-{mode}-root-v1" : "strict-pnr-quantity-v1") || Get("Status")!="PASS" ||
            !Regex.IsMatch(instance,@"\AGmcSqlConcur_[0-9a-f]{8}\z") ||
            !Guid.TryParseExact(nonce,"N",out var ng) || ng==Guid.Empty || ng.ToString("N")!=nonce ||
            !Guid.TryParseExact(epoch,"N",out var eg) || eg==Guid.Empty || Get("Database")!="GmcSmetaPilot_SqlConcur_"+nonce[..12] ||
            string.IsNullOrWhiteSpace(Get("ServerIdentity"))) throw new InvalidDataException("A fresh mixed-check LocalDB manifest is required.");
        var cs=new SqlConnectionStringBuilder { DataSource=@"(localdb)\"+instance, InitialCatalog=Get("Database"),
            IntegratedSecurity=true, Encrypt=false, Pooling=false, ConnectRetryCount=0, Enlist=false }.ConnectionString;
        var directory=Path.GetDirectoryName(Path.GetFullPath(path))!;
        NativePnrFixture? fixture=null;
        NativePnrFrame? initial=null;
        if(nativeAcceptance)
        {
            NativeNeed(string.Equals(directory,Get("NativePnrEvidenceDirectory"),StringComparison.OrdinalIgnoreCase)&&
                (File.GetAttributes(directory)&FileAttributes.ReparsePoint)==0,"manifest must stay at its provisioned native evidence location");
            var marker=Path.Combine(directory,"a1117-native-"+nonce+".consumed.json");
            NativeNeed(!File.Exists(marker),"consumed native fixture");
            NativeNeed(Guid.TryParse(Get("DatabaseGuid"),out var guid)&&guid!=Guid.Empty,"fresh native GUID required");
            fixture=ReadFreshPnrFixture(cs,nonce,Get("Database"),Get("ServerIdentity"),guid,eg);
            initial=ReadNativePnrFrame(cs,nonce,fixture,null,[]);
            VerifyNativePnrFrame(fixture,initial,initial,0d,2d);
            // Take the one-shot identity before opening the WPF owner. An
            // aborted or partially submitted attempt stays consumed forever.
            using var attempt=new FileStream(marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(attempt,new{Case="A1117",Fixture=fixture,ManifestSha256=manifestHash,Nonce=nonce,
                ProcessId=Environment.ProcessId,StartedUtc=DateTime.UtcNow});
            attempt.Flush(true);
        }
        var output=Directory.CreateDirectory(Path.Combine(directory,
            "mixed-wpf-"+Guid.NewGuid().ToString("N"))).FullName;
        void Set(string key,string value) => Environment.SetEnvironmentVariable(key,value);
        Set("GMC_SMETA_SQL_CONNECTION",cs); Set("GMC_S01_TAB_NONCE",nonce); Set("GMC_S01_TAB_EPOCH",epoch);
        Set("GMC_S01_TAB_OUTPUT",output); Set("GMC_S01_TAB_ONLY","Totals"); Set("GMC_S01_TAB_DOCUMENT_INDEX","0");
        Set("GMC_S01_STRICT_META_REV","1"); Set("GMC_SMETA_NO_UPDATE","1"); Set("GMC_SMETA_AUTO_RESTART","0");
        Set("GMC_SMETA_STARTUP_TRACE_DIR",output);
        if(!nativeAcceptance) Set("GMC_S01_DIAGNOSTIC_CASE_ID",Guid.NewGuid().ToString("N"));
        var old=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            EstimateUiSettings.CheckProfileDirectory=output;
            if(nativeAcceptance) return OwnedS01TabChecks.Run(page=>ExerciseNativePnrQuantity(page,cs,nonce,fixture!,initial!));
            return OwnedS01TabChecks.Run(page=>Exercise(page,cs,nonce,output,refuse,sale,reverse,transport,expenseKind,clearExpense,smr,mode,footerPercent,triple,tripleRootIndex,twoRoots,twoRootArticleIndex,oppositeRootField,fourWrites,fourSequence));
        }
        finally { EstimateUiSettings.CheckProfileDirectory=old; }
    }


    // Exact A1117 only. The older matrix remains useful as a diagnostic of
    // the injected pre-executor gate; never represent it as a native hold.
    private sealed record NativePnrFixture(string Database,string Server,Guid DatabaseGuid,Guid Epoch,
        long Document,long Object,long Position,long System);
    private sealed record NativePnrTable(string[] Columns,object?[][] Rows);
    private sealed record NativePnrAudit(long Id,string Entity,long? EntityId,long? Document);
    private sealed record NativePnrFrame(Dictionary<string,NativePnrTable> Tables,long Journal,long Applied,
        int Operations,int Sessions,long AuditMax,NativePnrAudit[] Audits);

    private static void NativeNeed(bool condition,string why)
    {
        if (!condition) throw new InvalidOperationException("A1117 native acceptance: "+why+"; no replay");
    }

    private static void RequirePnrIdentity(SqlConnection conn,SqlTransaction tx,string database,string server,Guid guid)
    {
        using var q=new SqlCommand("""
            SELECT DB_NAME(),CONVERT(nvarchar(128),@@SERVERNAME),database_guid
            FROM sys.database_recovery_status WHERE database_id=DB_ID();
            """,conn,tx) { CommandTimeout=5 };
        using var r=q.ExecuteReader();
        NativeNeed(r.Read()&&r.GetString(0)==database&&r.GetString(1)==server&&r.GetGuid(2)==guid&&
            !r.Read()&&!r.NextResult(),"native database/server/GUID mismatch");
    }

    private static NativePnrFixture ReadFreshPnrFixture(string cs,string nonce,string database,string server,Guid guid,Guid epoch)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        RequirePnrIdentity(conn,tx,database,server,guid);
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
        var kinds=SqlWriteProtocolAdmission.Fixture32Kinds.Append(SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind)
            .Append(SqlSectionCreateCommand.FixtureKind);
        NativeNeed(checkpoint.Cursor.ProtocolEpoch==epoch&&!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost&&
            checkpoint.EnabledKinds.SetEquals(kinds),"unexpected native epoch or capability set");
        using(var guard=new SqlCommand("SELECT CASE WHEN ("+SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate+") THEN 1 ELSE 0 END",conn,tx))
            NativeNeed(Equals(guard.ExecuteScalar(),1),"incomplete native guard coverage");
        using var q=new SqlCommand("""
            SELECT c.id,c.object_id,p.id,p.system_id
            FROM dbo.contracts c JOIN dbo.systems s ON s.contract_id=c.id
            JOIN dbo.positions p ON p.system_id=s.id
            WHERE c.number=N'R66 isolated draft 0' AND c.kind=N'kp' AND c.form=N'kp'
            AND c.locked=0 AND c.company_id IS NULL AND c.stage_of IS NULL AND c.agreement_id IS NULL
            AND c.base_contract_id IS NULL AND c.stage_rest=0 AND c.smr_mode=N'sum'
            AND c.pnr_amount=0 AND c.transport_amount=0 AND c.smr_amount=0 AND c.vat_rate=0
            AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
            AND s.parent_id IS NULL AND s.name=N'R66 exact rows'
            AND p.name=N'Row 1' AND p.[order]=1 AND p.parent_id IS NULL AND p.stage_src IS NULL
            AND p.out_of_kp=0 AND p.qty=2 AND p.price=17.5 AND p.purchase_price IS NULL
            AND p.catalog_item_id IS NULL AND DATALENGTH(p.formulas)=0
            AND NOT EXISTS(SELECT 1 FROM dbo.positions z WHERE z.parent_id=p.id OR z.stage_src=p.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.procurement z WHERE z.position_id=p.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.act_lines z WHERE z.position_id=p.id)
            AND (SELECT COUNT_BIG(*) FROM dbo.positions x JOIN dbo.systems y ON y.id=x.system_id WHERE y.contract_id=c.id)=2500
            AND EXISTS(SELECT 1 FROM dbo.tags WHERE [key]=N'kp' AND rules=N'{"round_rows":true}')
            AND NOT EXISTS(SELECT 1 FROM dbo.gmc_write_operations);
            """,conn,tx) { CommandTimeout=10 };
        using var r=q.ExecuteReader();
        NativeNeed(r.Read(),"expected exact J0 standalone 2500-row PNR fixture");
        var fixture=new NativePnrFixture(database,server,guid,epoch,r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3));
        NativeNeed(!r.Read()&&!r.NextResult(),"ambiguous native fixture target");
        r.Close();tx.Commit();
        return fixture;
    }

    private static NativePnrFrame ReadNativePnrFrame(string cs,string nonce,NativePnrFixture fixture,
        long? auditFloor,IReadOnlyList<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)> steps)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        RequirePnrIdentity(conn,tx,fixture.Database,fixture.Server,fixture.DatabaseGuid);
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
        NativeNeed(checkpoint.Cursor.ProtocolEpoch==fixture.Epoch&&!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost,
            "native feed checkpoint invalid");
        // Independent, exact SQL scalar images of the entire synthetic document,
        // its sibling and their stored collateral. Do not copy application values.
        var tables=new Dictionary<string,NativePnrTable>(StringComparer.Ordinal);
        foreach(var table in new[]{"objects","companies","agreements","contracts","systems","positions",
            "catalog_items","procurement","acts","act_lines","smr_costs","tags"})
        {
            using var q=new SqlCommand("SELECT * FROM dbo.["+table+"] ORDER BY id;",conn,tx){CommandTimeout=15};
            using var r=q.ExecuteReader();
            var columns=Enumerable.Range(0,r.FieldCount).Select(r.GetName).ToArray();
            var rows=new List<object?[]>();
            while(r.Read()) rows.Add(Enumerable.Range(0,r.FieldCount).Select(i=>r.IsDBNull(i)?null:r.GetValue(i)).ToArray());
            NativeNeed(!r.NextResult(),"ambiguous native frame");
            tables.Add(table,new(columns,rows.ToArray()));
        }
        long journal,applied;int operations,sessions;
        using(var q=new SqlCommand("""
            SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),
                COUNT(DISTINCT operation_id),COUNT(DISTINCT client_session_id) FROM dbo.gmc_write_operations;
            """,conn,tx))
        using(var r=q.ExecuteReader())
        {
            NativeNeed(r.Read(),"missing journal counts");
            journal=r.GetInt64(0);applied=r.GetInt64(1);operations=r.GetInt32(2);sessions=r.GetInt32(3);
            NativeNeed(!r.Read()&&!r.NextResult(),"ambiguous journal counts");
        }
        NativeNeed(journal==steps.Count&&applied==steps.Count&&operations==steps.Count&&sessions==(steps.Count==0?0:1),
            "native journal has missing, extra, rejected or foreign entries");
        foreach(var step in steps)
        {
            using var q=new SqlCommand("""
                SELECT client_session_id,request_hash,receipt_version,outcome,DATALENGTH(receipt) AS receipt_length,
                    CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND @max THEN receipt END AS receipt_payload,
                    DATALENGTH(notification) AS notification_length,
                    CASE WHEN DATALENGTH(notification) BETWEEN 1 AND @max THEN HASHBYTES('SHA2_256',notification) END AS notification_hash
                FROM dbo.gmc_write_operations WHERE operation_id=@op;
                """,conn,tx);
            q.Parameters.Add("@max",SqlDbType.Int).Value=SqlWriteReceiptCodec.MaxPayloadBytes;
            q.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=step.Command.Intent.OperationId;
            SqlWriteJournalResult stored;
            using(var r=q.ExecuteReader(CommandBehavior.SequentialAccess))
                stored=SqlWriteReceiptStore.ReadLookup(r,step.Command.Intent);
            NativeNeed(stored.State==SqlWriteJournalState.Recorded&&stored.Receipt is {} exact&&
                step.Result.Receipt is {} own&&exact.Changes.SequenceEqual(own.Changes),
                "independently stored receipt differs from UI history");
        }
        long auditMax;
        using(var q=new SqlCommand("SELECT COALESCE(MAX(id),CONVERT(bigint,0)) FROM dbo.change_log;",conn,tx))
            auditMax=(long)q.ExecuteScalar()!;
        var audits=new List<NativePnrAudit>();
        if(auditFloor is long floor)
        {
            using var q=new SqlCommand("SELECT id,entity,entity_id,contract_id FROM dbo.change_log WHERE id>@floor ORDER BY id;",conn,tx);
            q.Parameters.Add("@floor",SqlDbType.BigInt).Value=floor;
            using var r=q.ExecuteReader();
            while(r.Read()) audits.Add(new(r.GetInt64(0),r.GetString(1),r.IsDBNull(2)?null:r.GetInt64(2),r.IsDBNull(3)?null:r.GetInt64(3)));
            NativeNeed(!r.NextResult(),"ambiguous audit frame");
        }
        tx.Commit();
        return new(tables,journal,applied,operations,sessions,auditMax,audits.ToArray());
    }

    private static void VerifyNativePnrFrame(NativePnrFixture fixture,NativePnrFrame before,NativePnrFrame after,
        double pnr,double quantity)
    {
        static bool Exact(object? a,object? b)=>a switch
        {
            double d => b is double e&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(e),
            byte[] bytes => b is byte[] other&&bytes.AsSpan().SequenceEqual(other),
            _=>object.Equals(a,b)
        };
        NativeNeed(before.Tables.Count==after.Tables.Count,"native table set changed");
        int header=0,root=0;
        foreach(var (table,prior) in before.Tables)
        {
            var next=after.Tables[table];
            NativeNeed(prior.Columns.SequenceEqual(next.Columns)&&prior.Rows.Length==next.Rows.Length,"native shape changed: "+table);
            int key=Array.IndexOf(prior.Columns,"id");
            NativeNeed(key>=0,"native table identity missing");
            for(int i=0;i<prior.Rows.Length;i++)
            {
                var id=Convert.ToInt64(prior.Rows[i][key],CultureInfo.InvariantCulture);
                for(int c=0;c<prior.Columns.Length;c++)
                {
                    object? expected=prior.Rows[i][c];
                    if(table=="contracts"&&id==fixture.Document&&prior.Columns[c]=="pnr_amount"){ expected=pnr;header++; }
                    if(table=="positions"&&id==fixture.Position&&prior.Columns[c]=="qty"){ expected=quantity;root++; }
                    if(!Exact(expected,next.Rows[i][c])) NativeNeed(false,"unexpected native delta: "+table+"."+prior.Columns[c]);
                }
            }
        }
        NativeNeed(header==1&&root==1,"native targets missing or ambiguous");
    }

    private static void VerifyNativePnrAudit(NativePnrFrame frame,long from,NativePnrFixture fixture,
        params (string Entity,long Id)[] expected)
    {
        var actual=new List<(string Entity,long Id)>();
        foreach(var audit in frame.Audits.Where(a=>a.Id>from))
        {
            NativeNeed(audit.Document==fixture.Document&&audit.EntityId.HasValue,"foreign native audit");
            var target=(audit.Entity,audit.EntityId!.Value);
            if(actual.Count==0||actual[^1]!=target)actual.Add(target);
        }
        NativeNeed(actual.SequenceEqual(expected),"actual audit order/owner mismatch");
    }


    private static void ExerciseNativePnrQuantity(EstimateView page,string cs,string nonce,NativePnrFixture fixture,
        NativePnrFrame baseline)
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        object? Member(object? value,string name)=>value?.GetType().GetField(name,members)?.GetValue(value)
            ??value?.GetType().GetProperty(name,members)?.GetValue(value);
        object? State(string name)=>Member(page,name);
        T Control<T>(string name) where T:FrameworkElement=>(T)page.FindName(name);
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.HasNestedCacheActivity;
        void Wait(Func<bool> done,string reason)
        {
            Program.PumpUntil(()=>Unsafe()||done(),"A1117 "+reason);
            NativeNeed(!Unsafe()&&done(),reason);
        }
        var grid=Control<DataGrid>("EstimateGrid");
        var panel=(EstimateTotalsPanel)Control<Border>("TotalsPanel").Child;
        var totals=panel.TotalsGrid;
        Wait(()=>Idle(),"native startup/prewarm settled");
        var original=State("_estimate") as EstimateDocument;
        var read=State("_totalsPublishedRead") as SqlServerCostTotals.OwnedTotals;
        NativeNeed(original is { Locked:false,RoundRows:true,SmrMode:"sum",MoneyFromStages:false }&&
            original.ContractId==fixture.Document&&original.PositionsInOrder.Count==2500&&original.Totals.Total==87500m&&
            original.Totals.Pnr==0m&&read?.Opening?.Nonce==nonce&&read.MixedFinancial is {HasExactClientBasis:true} basis&&
            ReferenceEquals(basis.Cursor,read.Cursor)&&read.Cursor.ProtocolEpoch==fixture.Epoch&&
            State("_scopedSession") is Guid own&&own!=Guid.Empty&&History(true).Length==0&&History(false).Length==0&&Idle(),
            "mounted native owner/header basis differs");
        var session=(Guid)State("_scopedSession")!;
        var source=original!.PositionsInOrder.Single(r=>r.Id==fixture.Position);
        NativeNeed(source.Qty==2m&&source.Price==17.5m&&source.SystemId==fixture.System&&
            read!.MixedFinancial!.MatchesMixedRoot(source),"exact native independent root missing");
        var pnrTarget=new SqlWriteTarget(SqlWriteEntity.Contract,fixture.Document,"pnr_amount");
        var qtyTarget=new SqlWriteTarget(SqlWriteEntity.Position,fixture.Position,"qty");
        EditableEstimateRow Root()=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==fixture.Position&&!r.IsSystem&&!r.IsVirtual);
        EstimateView.TotalsRow Pnr()=>totals.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key=="pnr");
        bool Shown(string text,decimal wanted)=>decimal.TryParse(text,NumberStyles.Number,CultureInfo.GetCultureInfo("ru-RU"),out var value)&&value==wanted;
        bool Footer(decimal pnr,decimal expected)=>Shown(Control<TextBox>("PnrEdit").Text,pnr)&&Shown(Control<TextBlock>("TotalText").Text,expected);
        bool Tile(decimal pnr,decimal expected)=>Pnr().SellDisplay==Money.Format(pnr)&&panel.TotalsTileSellValue.Text==Money.Format(expected);
        bool RootAmount(decimal wanted)=>Root().DisplayAmountText==EstimateVisualPolicy.AmountText(wanted);
        bool WarmInputReady()=>State("_acceptedCellTab") is {} tab&&Member(tab,"InputPrefix") is not null;
        void SelectTab(string mode)
        {
            var radio=Control<RadioButton>(mode+"ModeTab");
            NativeNeed(radio.IsVisible&&radio.IsEnabled,"actual tab unavailable: "+mode);
            ((ISelectionItemProvider)new RadioButtonAutomationPeer(radio).GetPattern(PatternInterface.SelectionItem)!).Select();
            page.UpdateLayout();
            NativeNeed(radio.IsChecked==true,"actual tab selection refused: "+mode);
        }
        void Edit(DataGrid g,object row,string field,string text)
        {
            var column=g.Columns.Single(c=>c.SortMemberPath==field&&c.Visibility==Visibility.Visible);
            var cell=ScopedEnterHarness.VisibleCell(g,row,column);
            if(cell is null){g.ScrollIntoView(row,column);g.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(g,row,column);}
            NativeNeed(cell is not null,"actual cell unavailable: "+field);
            var sourceItems=g.ItemsSource;
            bool Current()=>ReferenceEquals(g.ItemsSource,sourceItems)&&ReferenceEquals(g.CurrentCell.Item,row)&&
                ReferenceEquals(g.CurrentCell.Column,column)&&ReferenceEquals(cell!.DataContext,row);
            var clock=Stopwatch.StartNew();
            GridEditingChecks.Click(cell!,1);
            NativeNeed(Current()&&cell!.IsKeyboardFocusWithin&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(g) is null,
                "single click did not only select the actual cell");
            var first=GridEditingChecks.TypeAtCell(cell!,text[..1]);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(g));
            NativeNeed(first.Handled&&Current()&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==text[..1],
                "actual first typed symbol not accepted: "+field);
            double ready=clock.Elapsed.TotalMilliseconds;
            if(text.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,text[1..]));
            NativeNeed(Current()&&ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(g)))&&
                NumberText.Parse(editor!.Text)==decimal.Parse(text,CultureInfo.InvariantCulture),"actual typed value lost");
            clock.Restart();ScopedEnterHarness.Enter(g);
            Console.WriteLine(FormattableString.Invariant($"A1117_GESTURE field={field} click_to_editor_ms={ready:F2} enter_handler_ms={clock.Elapsed.TotalMilliseconds:F2}"));
        }
        SqlWritePreparedCommand[] Pending(int count)
        {
            var burst=State("_scopedCellBurst");
            var entries=(Member(burst,"Accepted") as IEnumerable)?.Cast<object>().ToArray();
            NativeNeed(entries?.Length==count&&entries.All(e=>Member(e,"Completion") is Task {IsCompleted:false})&&
                State("_scopedQueue") is ContractCellSaveQueue&&History(true).Length==0,"stock FIFO pending prefix differs");
            return entries!.Select(e=>(SqlWritePreparedCommand)Member(e,"Command")!).ToArray();
        }
        static void VerifyChange(SqlWriteReceipt receipt,SqlWriteTarget target,double old,double next)
        {
            var changed=receipt.Changes.Where(c=>!c.Before.Equals(c.After)).ToArray();
            NativeNeed(changed.Length==1&&changed[0].Target==target&&changed[0].Before.MatchesNative(old)&&changed[0].After.MatchesNative(next),
                "own receipt edited a different native value");
        }
        void PreAckNative()
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            RequirePnrIdentity(c,tx,fixture.Database,fixture.Server,fixture.DatabaseGuid);
            using var q=new SqlCommand("""
                SELECT c.pnr_amount,p.qty, (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)
                FROM dbo.contracts c JOIN dbo.systems s ON s.contract_id=c.id JOIN dbo.positions p ON p.system_id=s.id
                WHERE c.id=@doc AND c.object_id=@object AND p.id=@position;
                """,c,tx){CommandTimeout=3};
            q.Parameters.Add("@doc",SqlDbType.BigInt).Value=fixture.Document;
            q.Parameters.Add("@object",SqlDbType.BigInt).Value=fixture.Object;
            q.Parameters.Add("@position",SqlDbType.BigInt).Value=fixture.Position;
            using var r=q.ExecuteReader();
            NativeNeed(r.Read()&&r.GetDouble(0)==0d&&r.GetDouble(1)==2d&&r.GetInt64(2)==0&&!r.Read()&&!r.NextResult(),
                "pre-ACK original values or J0 changed");
            r.Close();tx.Commit();
        }
        Wait(()=>Idle()&&panel.TotalsTileSellValue.Text==Money.Format(87500m),"initial real Totals");
        GridEditInteraction.Install();
        Window.GetWindow(page)!.Activate();
        NativeNeed(State("_scopedQueue") is null,"unexpected prior writer");
        SqlWritePreparedCommand[] pending;
        // A non-mutating SQL lock, not a substituted queue or an artificial
        // acknowledgement. The real first write must wait in the SQL engine.
        using(var holder=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=holder.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                SqlWriteClientAdmission.RequireOwnedFixture(holder,tx,nonce);
                RequirePnrIdentity(holder,tx,fixture.Database,fixture.Server,fixture.DatabaseGuid);
                using(var hold=new SqlCommand("""
                    SELECT id FROM dbo.contracts WITH(UPDLOCK,HOLDLOCK,ROWLOCK)
                    WHERE id=@doc AND object_id=@object AND locked=0 AND pnr_amount=0;
                    """,holder,tx){CommandTimeout=3})
                {
                    hold.Parameters.Add("@doc",SqlDbType.BigInt).Value=fixture.Document;
                    hold.Parameters.Add("@object",SqlDbType.BigInt).Value=fixture.Object;
                    NativeNeed(Equals(hold.ExecuteScalar(),fixture.Document),"exact isolated native header hold refused");
                }
                int Waiter()
                {
                    using var q=new SqlCommand("""
                        SELECT session_id FROM sys.dm_exec_requests WHERE database_id=DB_ID()
                        AND blocking_session_id=@@SPID AND session_id<>@@SPID AND wait_type LIKE N'LCK[_]M[_]%';
                        """,holder,tx){CommandTimeout=2};
                    using var r=q.ExecuteReader();
                    if(!r.Read())return 0;
                    int id=Convert.ToInt32(r.GetValue(0),CultureInfo.InvariantCulture);
                    NativeNeed(id>0&&!r.Read()&&!r.NextResult(),"ambiguous native blocked session");
                    return id;
                }
                Edit(totals,Pnr(),"sell","13");
                int waiter=0;var clock=Stopwatch.StartNew();
                Program.PumpUntil(()=>Unsafe()||(waiter=Waiter())>0||clock.ElapsedMilliseconds>=4000,"actual isolated article SQL lock");
                NativeNeed(!Unsafe()&&waiter>0,"first stock writer did not genuinely wait");
                Wait(()=>Tile(13m,87513m),"pending article paint while SQL is held");
                NativeNeed(Waiter()==waiter,"native first writer wait vanished");
                var first=Pending(1).Single();
                SelectTab("Estimate");
                Wait(()=>Footer(13m,87513m)&&WarmInputReady(),"warm estimate from first pending article");
                Edit(grid,Root(),"qty","4");
                Wait(()=>Footer(13m,87548m)&&RootAmount(70m),"both independently painted before ACK");
                pending=Pending(2);
                NativeNeed(ReferenceEquals(pending[0],first)&&pending[0].Adapter is SqlTotalsArticleCommand&&
                    pending[1].Adapter is SqlPurchasePriceKeyCommand&&pending.All(p=>p.Intent.ClientSessionId==session&&p.Intent.ProtocolEpoch==fixture.Epoch)&&
                    pending[0].Intent.OperationId!=pending[1].Intent.OperationId&&Waiter()==waiter,
                    "actual independent FIFO order or native wait lost");
                PreAckNative();
                SelectTab("Totals");
                Wait(()=>Tile(13m,87548m),"return to true Totals while first writer is still held");
                NativeNeed(ReferenceEquals(State("_totalsPublishedRead"),read)&&Pending(2).Zip(pending).All(p=>ReferenceEquals(p.First,p.Second))&&Waiter()==waiter,
                    "warm return changed read/queue or released SQL prematurely");
                SelectTab("Estimate");
                Wait(()=>Footer(13m,87548m)&&RootAmount(70m),"return to accepted estimate before ACK");
                PreAckNative();
                NativeNeed(Waiter()==waiter&&Pending(2).Zip(pending).All(p=>ReferenceEquals(p.First,p.Second)),
                    "native wait or stock FIFO prefix ceased before release");
                Console.WriteLine("A1117_PREACK actual_sql_wait=true stock_fifo=true journal=0 two_pending=true totals_return=true");
            }
            finally{tx.Rollback();}
        }
        Wait(()=>Idle()&&History(true).Length==2&&History(false).Length==0,"durable two-operation settlement");
        var forward=History(true);
        NativeNeed(forward.Select(s=>s.Command.Intent.OperationId).SequenceEqual(pending.Select(p=>p.Intent.OperationId))&&
            forward.All(s=>!s.Result.AlreadyRecorded&&SqlWriteReceipt.IsConfirmed(session,s.Command.Intent,s.Result)),
            "settled history is not the two original own FIFO operations");
        VerifyChange(forward[0].Result.Receipt!,pnrTarget,0d,13d);
        VerifyChange(forward[1].Result.Receipt!,qtyTarget,2d,4d);
        var verified=new List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>(forward);
        var j2=ReadNativePnrFrame(cs,nonce,fixture,baseline.AuditMax,verified);
        VerifyNativePnrFrame(fixture,baseline,j2,13d,4d);
        VerifyNativePnrAudit(j2,baseline.AuditMax,fixture,("contract",fixture.Document),("position",fixture.Position));
        NativeNeed(State("_mixedArticleTerminal") is {} terminal&&Member(terminal,"Read") is SqlServerCostTotals.OwnedTotals,
            "missing real sparse mixed terminal");
        var fresh=(SqlServerCostTotals.OwnedTotals)Member(State("_mixedArticleTerminal"),"Read")!;
        SelectTab("Totals");
        Wait(()=>Tile(13m,87548m),"own terminal totals return");
        NativeNeed(ReferenceEquals(State("_totalsPublishedRead"),fresh)&&ReferenceEquals(State("_scopedTotalsGridOriginal"),fresh.Original)&&
            ReferenceEquals(State("_estimate"),fresh.Parent)&&fresh.Document?.Total==87548m,
            "terminal read was replaced instead of reusing its exact native postimage");
        SelectTab("Estimate");
        Wait(()=>Idle()&&Footer(13m,87548m)&&RootAmount(70m),"settled estimate before own inverse");
        long audit=j2.AuditMax;
        for(int i=1;i>=0;i--)
        {
            var button=Control<Button>("UndoButton");
            NativeNeed(button.IsEnabled&&button.IsVisible&&!GridEditInteraction.HasPendingEdit(grid),"actual own Undo unavailable");
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
            Wait(()=>Idle()&&History(true).Length==i&&History(false).Length==2-i,"own actual Undo "+(2-i));
            var inverse=History(false)[^1];
            var receipt=SqlWriteReceipt.RequireConfirmed(session,inverse.Command.Intent,inverse.Result);
            var originalReceipt=forward[i].Result.Receipt!;
            NativeNeed(!inverse.Result.AlreadyRecorded&&verified.All(s=>s.Command.Intent.OperationId!=receipt.OperationId)&&
                receipt.Changes.Count==originalReceipt.Changes.Count&&originalReceipt.Changes.All(old=>receipt.Changes.Any(delta=>
                    delta.Target==old.Target&&delta.Before.Equals(old.After)&&delta.After.Equals(old.Before))),
                "actual own inverse does not exactly reverse the forward receipt");
            verified.Add(inverse);
            var frame=ReadNativePnrFrame(cs,nonce,fixture,baseline.AuditMax,verified);
            VerifyNativePnrFrame(fixture,baseline,frame,i==1?13d:0d,2d);
            VerifyNativePnrAudit(frame,audit,fixture,i==1?("position",fixture.Position):("contract",fixture.Document));
            NativeNeed(Footer(i==1?13m:0m,i==1?87513m:87500m)&&RootAmount(35m),
                "actual inverse visible figures differ");
            audit=frame.AuditMax;
        }
        Console.WriteLine("A1117_NATIVE_PASS actual_wpf=true actual_sql_hold=true two_own_receipts=true sparse_terminal_reused=true journal=0->2->4 exact_native_restored=true peer_unknown_not_run=true");
    }

    private static void Exercise(EstimateView page,string cs,string nonce,string output,bool refuse,bool sale,bool reverse,bool transport,SqlTotalsArticle? expenseKind,bool clearExpense,bool smr,string mode,bool footerPercent,bool triple,int tripleRootIndex,bool twoRoots,int twoRootArticleIndex,bool oppositeRootField,bool fourWrites,string? fourSequence)
    {
        const BindingFlags priv=BindingFlags.Instance|BindingFlags.NonPublic;
        object? Field(string key)=>typeof(EstimateView).GetField(key,priv)!.GetValue(page);
        T Control<T>(string name) where T:FrameworkElement => (T)page.FindName(name);
        static void Check(bool ok,string why) { if (!ok) throw new InvalidOperationException("Mixed client article/root: "+why); }
        var field=sale ? "price" : "qty";
        var sale2=oppositeRootField ? !sale : sale; var secondField=sale2 ? "price" : "qty";
        var expense=expenseKind.HasValue;
        if(clearExpense && !expense) throw new InvalidOperationException("Only a direct expense can be cleared.");
        var kind=expenseKind ?? (footerPercent ? SqlTotalsArticle.SmrPercent : smr ? SqlTotalsArticle.SmrAmount : transport ? SqlTotalsArticle.TransportAmount : SqlTotalsArticle.PnrAmount);
        var articleField=SqlTotalsArticlePolicy.Column(kind);
        Check(!triple || tripleRootIndex is >=0 and <=2 && reverse==(tripleRootIndex==0) && mode=="sum" && kind==SqlTotalsArticle.PnrAmount,"invalid triple fixture");
        Check(!twoRoots || fourWrites || reverse==(twoRootArticleIndex!=0) && twoRootArticleIndex is >=0 and <=2 && !triple && mode=="sum" && kind==SqlTotalsArticle.PnrAmount,"invalid two-root fixture");
        Check(!fourWrites || !triple && mode=="sum" && kind==SqlTotalsArticle.PnrAmount,"invalid four-write fixture");
        var rootCount=twoRoots ? 2 : 1;
        var fourLayout=fourSequence ?? (reverse ? new string('r',rootCount)+new string('a',4-rootCount) :
            new string('a',4-rootCount)+new string('r',rootCount));
        var headerCount=fourLayout.Length-rootCount;
        Check(!fourWrites || SqlTotalsArticlePolicy.FitsMixedRootSeries(rootCount,headerCount) &&
            fourLayout.Length>=4 && fourLayout.Count(c=>c=='r')==rootCount &&
            fourLayout.Count(c=>c=='a')==headerCount,"invalid mixed layout");
        var expectedCount=fourWrites ? fourLayout.Length : triple || twoRoots ? 3 : 2;
        var secondArticle=triple || fourWrites && headerCount>=2 ? 7m : 0m;
        var thirdArticle=fourWrites && headerCount>=3 ? 11m : 0m;
        var fourRootSlots=Enumerable.Range(0,fourLayout.Length).Where(i=>fourLayout[i]=='r').ToArray();
        // Exhaust the native ruble fields, including both cost and client
        // cells of PNR/transport; no repeat of the same native field.
        var seriesKinds=new[]{SqlTotalsArticle.PnrAmount,SqlTotalsArticle.TransportAmount,SqlTotalsArticle.SmrAmount,
            SqlTotalsArticle.PnrCost,SqlTotalsArticle.TransportCost,SqlTotalsArticle.ConsumablesCost,SqlTotalsArticle.OtherCost,SqlTotalsArticle.ReserveCost};
        var seriesValues=new[]{13m,7m,11m,2m,3m,4m,5m,6m};
        var percent=mode=="percent"; var derived=mode!="sum";
        Check(SqlTotalsArticlePolicy.AllowsMixedRootMode(kind,mode),"invalid mode and article");
        var rowKey=expense ? SqlTotalsArticlePolicy.ExpenseLine(kind) ?? throw new InvalidOperationException("Not a direct expense") :
            smr || footerPercent ? "smr" : transport ? "trans" : "pnr";
        var column=expense ? "cost" : "sell";
        decimal baseSmr=mode switch {"percent"=>8750m,"pos"=>2.5m,"systems"=>12.34m,_=>0m};
        decimal rootSmr=mode switch {"percent"=>8753.5m,"pos" when !sale=>5m,_=>baseSmr};
        decimal baseSale=87500m+baseSmr, rootSale=87535m+rootSmr+(twoRoots ? 35m : 0m);
        decimal articleSmr=footerPercent ? 11375m : baseSmr, mixedSmr=footerPercent ? 11379.55m : rootSmr;
        decimal articleSale=footerPercent ? 87500m+articleSmr : baseSale+(expense ? 0m : 13m);
        decimal mixedSale=footerPercent ? 87535m+mixedSmr : rootSale+(expense ? 0m : 13m);
        double initial=sale ? 17.5 : 2, next=sale ? 35 : 4;
        double initial2=sale2 ? 17.5 : 2, next2=sale2 ? 35 : 4;
        var grid=Control<DataGrid>("EstimateGrid");
        var panel=(EstimateTotalsPanel)Control<Border>("TotalsPanel").Child; var tg=panel.TotalsGrid;
        var read=Field("_totalsPublishedRead") as SqlServerCostTotals.OwnedTotals;
        var doc=(EstimateDocument)Field("_estimate")!;
        var target=doc.PositionsInOrder.Single(r=>r.Name=="Row 1");
        var secondTarget=twoRoots ? doc.PositionsInOrder.Single(r=>r.Name=="Row 2") : null; // not a row number in the rendered table
        Check(doc.PositionsInOrder.Count==2500 && doc.RoundRows==true && !doc.Locked && doc.SmrMode==mode &&
            (!percent || doc.SmrPercent==10m) && doc.Totals.Total==baseSale && doc.Totals.Pnr==0m && doc.Totals.Transport==0m &&
            doc.Totals.Smr==baseSmr && target.Qty==2m && target.Price==17.5m,
            "fixture is not exact 2500 ordinary rows and expected mixed header");
        Check(read?.Opening?.Nonce==nonce && read.MixedFinancial is {HasExactClientBasis:true} f &&
            ReferenceEquals(f.Cursor,read.Cursor) && f.MatchesMixedRoot(target) &&
            (!twoRoots || secondTarget is {Qty:2m,Price:17.5m} && f.MatchesMixedRoot(secondTarget)), "production cold opening has no exact client basis for B");
        // This fixture root has no purchase/work cost; changing its quantity or
        // sale cannot change the expense tile. Only the selected expense article can.
        if(expense) Check(read!.Opening!.Data.Rows.Single(r=>r.Id==target.Id) is
            {MCost:0m,WCost:0m,UCost:null or 0m,UWcost:null or 0m},"fixture root has a dependent expense");
        if(fourWrites && headerCount>3)
        {
            bool NoCost(long id)=>read!.Opening!.Data.Rows.Single(r=>r.Id==id) is {MCost:0m,WCost:0m,UCost:null or 0m,UWcost:null or 0m};
            Check(NoCost(target.Id) && (!twoRoots || NoCost(secondTarget!.Id)),"mixed series requires literal roots with no dependent purchase/work cost");
        }
        if(clearExpense) Check(read!.Original!.Value(kind).Value is double oldExpense && oldExpense>0,
            "clear fixture needs a non-null native expense");
        var expectedMixedCost=read!.Totals.ArticleSubtotals().Cost-
            (read.Totals.Lines.Single(l=>l.Key==rowKey).Cost ?? 0m)+(clearExpense ? 0m : 13m);
        decimal SeriesCost(int enteredHeaders)
        {
            var cost=read.Totals.ArticleSubtotals().Cost;
            for(var i=3;i<enteredHeaders;i++)
                cost+=seriesValues[i]-(read.Totals.Lines.Single(l=>l.Key==SqlTotalsArticlePolicy.ExpenseLine(seriesKinds[i])).Cost ?? 0m);
            return cost;
        }
        var articleInput=clearExpense ? "" : "13";
        var session=(Guid)Field("_scopedSession")!;
        var commands=new ConcurrentQueue<SqlWritePreparedCommand>();
        var results=new ConcurrentQueue<SqlWriteExecutionResult>();
        var gate=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Only substitute the transport scheduling point before any command. The worker, admission, executor and journal stay real.
        Check(Field("_scopedQueue") is null,"unexpected prior writer");
        var fifo=new ContractCellSaveQueue(new SqlWriteQueueMode(session,read!.Cursor.ProtocolEpoch,async cmd=>
        {
            commands.Enqueue(cmd);
            if(commands.Count==1 && !await gate.Task.ConfigureAwait(false)) return new(SqlWriteExecutionState.Rejected,errorType:"CheckAbortedBeforeSQL");
            var result=SqlWriteExecutor.ExecutePrepared(cs,cmd);
            results.Enqueue(result); return result;
        }));
        typeof(EstimateView).GetField("_scopedQueue",priv)!.SetValue(page,fifo);
        DataGridColumn Col(DataGrid g,string name)=>g.Columns.Single(c=>c.SortMemberPath==name);
        EditableEstimateRow Row()=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Source.Id==target.Id && !r.IsSystem);
        EditableEstimateRow Row2()=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Source.Id==secondTarget!.Id && !r.IsSystem);
        void Edit(DataGrid g,object row,string field,string value)
        {
            var editor=ScopedEnterHarness.Begin(g,row,Col(g,field)) ?? throw new Exception("Unavailable native editor: "+field);
            editor.Text=value; ScopedEnterHarness.Enter(g);
        }
        bool Shown(string text,decimal wanted)=>decimal.TryParse(text,NumberStyles.Number,CultureInfo.GetCultureInfo("ru-RU"),out var value) && value==wanted;
        bool Footer(decimal client,decimal total,decimal second=0m,decimal third=0m)=>Shown(Control<TextBox>("PnrEdit").Text,transport || expense || smr || footerPercent ? 0m : client) &&
            Shown(Control<TextBox>("TransportEdit").Text,triple || fourWrites ? second : transport && !expense ? client : 0m) &&
            (!fourWrites || Shown(Control<TextBox>("SmrEdit").Text,third)) &&
            (!smr || Shown(Control<TextBox>("SmrEdit").Text,client)) && (!derived || Shown(Control<TextBox>("SmrEdit").Text,
                percent ? footerPercent && client!=0m ? client : 10m : total==rootSale+(expense ? 0m : client) ? rootSmr : baseSmr)) &&
            Shown(Control<TextBlock>("TotalText").Text,total+second+third);
        decimal RootValue()=>sale ? Row().Source.Price : Row().Source.Qty;
        decimal Root2Value()=>sale2 ? Row2().Source.Price : Row2().Source.Qty;
        void Native(double client,double root,Guid? operation=null,bool cleared=false,double second=0,double? secondRoot=null,double third=0,int headerPrefix=0,SqlTotalsArticle? peerArticle=null,double peerValue=0)
        {
            using var connection=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=connection.BeginTransaction(System.Data.IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(connection,tx,nonce);
            // All nine SQL-native article columns, not just the edited one.
            var nativeColumns=SqlTotalsArticlePolicy.Articles;
            var select=string.Join(",",nativeColumns.Select(a=>"c."+SqlTotalsArticlePolicy.Column(a)));
            using var cmd=new SqlCommand("SELECT "+select+",p.qty,p.price,c.smr_mode,p.work_price,s.smr_amount FROM dbo.contracts c JOIN dbo.systems s ON s.contract_id=c.id "+
                "JOIN dbo.positions p ON p.system_id=s.id WHERE c.id=@c AND p.id=@p",connection,tx);
            cmd.Parameters.Add("@c",System.Data.SqlDbType.BigInt).Value=doc.ContractId;
            cmd.Parameters.Add("@p",System.Data.SqlDbType.BigInt).Value=target.Id;
            using(var rows=cmd.ExecuteReader())
            {
                bool Same(int ordinal,SqlTotalsArticle article)
                {
                    var before=read.Original!.Value(article).Value as double?;
                    var seriesIndex=Array.IndexOf(seriesKinds,article);
                    double? expected=peerArticle==article ? peerValue :
                        fourWrites && seriesIndex>=3 && seriesIndex<headerPrefix ? (double)seriesValues[seriesIndex] :
                        fourWrites && article==SqlTotalsArticle.SmrAmount && third!=0d ? third :
                        (triple || fourWrites) && article==SqlTotalsArticle.TransportAmount && second!=0d ? second :
                        article==kind && cleared ? null : article==kind && client!=0d ? client : before;
                    return rows.IsDBNull(ordinal) ? expected is null : rows.GetDouble(ordinal)==expected;
                }
                Check(rows.Read()&&nativeColumns.Select((article,i)=>Same(i,article)).All(ok=>ok)&&
                    rows.GetDouble(nativeColumns.Length)==(sale ? 2 : root)&&rows.GetDouble(nativeColumns.Length+1)==(sale ? root : 17.5)&&
                    rows.GetString(nativeColumns.Length+2)==mode &&
                    (mode!="pos" || rows.GetDouble(nativeColumns.Length+3)==1.25d) &&
                    (mode!="systems" || rows.GetDouble(nativeColumns.Length+4)==12.34d) && !rows.Read(),"native readback");
            }
            if(twoRoots)
            {
                using var secondPosition=new SqlCommand("SELECT qty,price FROM dbo.positions WHERE id=@id",connection,tx);
                secondPosition.Parameters.Add("@id",System.Data.SqlDbType.BigInt).Value=secondTarget!.Id;
                using var secondRead=secondPosition.ExecuteReader();
                Check(secondRead.Read() && secondRead.GetDouble(0)==(sale2 ? 2 : secondRoot ?? initial2) &&
                    secondRead.GetDouble(1)==(sale2 ? secondRoot ?? initial2 : 17.5) && !secondRead.Read(),"second root native readback");
            }
            if (operation is Guid op)
            {
                using var journal=new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session AND outcome=1 AND receipt IS NOT NULL AND notification IS NOT NULL",connection,tx);
                journal.Parameters.Add("@op",System.Data.SqlDbType.UniqueIdentifier).Value=op;
                journal.Parameters.Add("@session",System.Data.SqlDbType.UniqueIdentifier).Value=session;
                Check((int)journal.ExecuteScalar()! == 1,"durable own inverse journal");
            }
            tx.Commit();
        }
        void Wait(Func<bool> done,string name)=>Program.PumpUntil(done,name);
        int History()=>((IList)Field("_scopedUndo")!).Count;
        var undo=Control<Button>("UndoButton");
        try
        {
            Native(0,initial);
            Window.GetWindow(page)!.Activate();
            EstimateView.TotalsRow Article()=>tg.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key==rowKey);
            void EditArticle()
            {
                if(!footerPercent) { Edit(tg,Article(),column,articleInput); return; }
                Control<RadioButton>("EstimateModeTab").IsChecked=true; page.UpdateLayout();
                var box=Control<TextBox>("SmrEdit");
                Check(!box.IsReadOnly && box.Focus(),"native percent editor unavailable");
                box.Text=articleInput;
                Check(grid.Focus(),"could not leave native percent editor");
            }
            bool DerivedSmr(decimal expected)=>!derived || tg.Items.OfType<EstimateView.TotalsRow>()
                .Single(r=>r.Key=="smr").SellDisplay==Money.Format(expected);
            EstimateView.TotalsRow Transport()=>tg.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key=="trans");
            EstimateView.TotalsRow Smr()=>tg.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key=="smr");
            bool MixedTile(decimal second=0m,decimal third=0m)=>panel.TotalsTileSellValue.Text==Money.Format(mixedSale+second+third) && DerivedSmr(mixedSmr) &&
                (!(triple || fourWrites) || second==0m || Transport().SellDisplay==Money.Format(second)) &&
                (!fourWrites || (third==0m || Smr().SellDisplay==Money.Format(third)) &&
                    panel.TotalsTileCostValue.Text==Money.Format(SeriesCost(headerCount))) &&
                (footerPercent || (expense ? Article().CostDisplay : Article().SellDisplay)==(clearExpense ? "—" : Money.Format(13m))) &&
                (!expense || panel.TotalsTileCostValue.Text==Money.Format(expectedMixedCost));
            bool WarmInputReady()=>Field("_acceptedCellTab") is {} tab &&
                tab.GetType().GetProperty("InputPrefix",priv)?.GetValue(tab) is not null;
            void EditRoot()=>Edit(grid,Row(),field,next.ToString(CultureInfo.InvariantCulture));
            if(fourWrites)
            {
                var enteredRoots=0; var enteredHeaders=0;
                foreach(var nextKind in fourLayout)
                {
                    var pnr=enteredHeaders>=1 ? 13m : 0m;
                    var extra=enteredHeaders>=2 ? 7m : 0m; var fixedSmr=enteredHeaders>=3 ? 11m : 0m;
                    var before=baseSale+35m*enteredRoots+pnr;
                    if(nextKind=='r')
                    {
                        Control<RadioButton>("EstimateModeTab").IsChecked=true; page.UpdateLayout();
                        Wait(()=>Footer(pnr,before,extra,fixedSmr) && (enteredHeaders==0 || WarmInputReady()),
                            "exact warm root editor before "+enteredRoots+" in "+fourLayout);
                        if(enteredRoots==0) EditRoot();
                        else Edit(grid,Row2(),secondField,next2.ToString(CultureInfo.InvariantCulture));
                        enteredRoots++;
                        Wait(()=>Row().DisplayAmount==70 && (enteredRoots==1 || Row2().DisplayAmount==70) &&
                            Footer(pnr,before+35m,extra,fixedSmr),"independent root paints before ACK");
                    }
                    else
                    {
                        Control<RadioButton>("TotalsModeTab").IsChecked=true; page.UpdateLayout();
                        Wait(()=>tg.Tag is true && panel.TotalsTileSellValue.Text==Money.Format(before+extra+fixedSmr) &&
                            panel.TotalsTileCostValue.Text==Money.Format(SeriesCost(enteredHeaders)),
                            "exact warm article editor before "+enteredHeaders+" in "+fourLayout);
                        var article=seriesKinds[enteredHeaders]; var value=seriesValues[enteredHeaders];
                        var costKey=SqlTotalsArticlePolicy.ExpenseLine(article);
                        var line=costKey is null ? article switch {SqlTotalsArticle.PnrAmount=>Article(),SqlTotalsArticle.TransportAmount=>Transport(),_=>Smr()} :
                            tg.Items.OfType<EstimateView.TotalsRow>().Single(r=>r.Key==costKey);
                        var sell=costKey is null;
                        Edit(tg,line,sell ? "sell" : "cost",value.ToString(CultureInfo.InvariantCulture)); enteredHeaders++;
                        Wait(()=>(sell ? line.SellDisplay : line.CostDisplay)==Money.Format(value) &&
                            panel.TotalsTileSellValue.Text==Money.Format(before+extra+fixedSmr+(sell ? value : 0m)) &&
                            panel.TotalsTileCostValue.Text==Money.Format(SeriesCost(enteredHeaders)),"independent article paints before ACK");
                    }
                }
                Control<RadioButton>("EstimateModeTab").IsChecked=true; page.UpdateLayout();
            }
            else if(reverse)
            {
                Control<RadioButton>("EstimateModeTab").IsChecked=true; page.UpdateLayout();
                EditRoot(); Wait(()=>commands.Count==1 && Footer(0,rootSale-(twoRoots ? 35m : 0m)),"root A not painted");
                if(twoRoots && twoRootArticleIndex==2)
                {
                    Edit(grid,Row2(),secondField,next2.ToString(CultureInfo.InvariantCulture));
                    Wait(()=>Row2().DisplayAmount==70 && Footer(0,rootSale),"independent root B must paint before A ACK");
                }
                if(footerPercent) EditArticle();
                else
                {
                    Control<RadioButton>("TotalsModeTab").IsChecked=true; page.UpdateLayout();
                    Wait(()=>panel.TotalsTileSellValue.Text==Money.Format(rootSale-(twoRoots && twoRootArticleIndex==1 ? 35m : 0m)) &&
                        DerivedSmr(rootSmr) && tg.Tag is true,"warm Totals A not ready for B");
                    EditArticle(); Wait(()=>MixedTile(twoRoots && twoRootArticleIndex==1 ? -35m : 0m),"mixed root→article before ACK");
                    if(triple)
                    {
                        Wait(()=>tg.Tag is true,"second distinct article unavailable while first writer parked");
                        var installed=typeof(EstimateView.TotalsRow).GetField("_pendingFigures",priv)!;
                        var unchanged=tg.Items.OfType<EstimateView.TotalsRow>().Where(r=>r.Kind=="line" && r.Key!="trans")
                            .Select(row=>(Row:row,Figure:installed.GetValue(row))).ToArray();
                        Edit(tg,Transport(),"sell","7"); Wait(()=>MixedTile(secondArticle),"all three inputs must paint before first ACK");
                        Check(unchanged.Length==6 && unchanged.All(p=>p.Figure is not null &&
                            ReferenceEquals(p.Figure,installed.GetValue(p.Row))),"reformatted the other six mixed Totals articles");
                    }
                    Control<RadioButton>("EstimateModeTab").IsChecked=true; page.UpdateLayout();
                    if(twoRoots && twoRootArticleIndex==1)
                    {
                        Wait(()=>Footer(13,mixedSale-35m) && WarmInputReady(),"warm root+article frame must admit independent root B");
                        Edit(grid,Row2(),secondField,next2.ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
            else
            {
                EditArticle(); Wait(()=>commands.Count==1,"real first writer parked");
                if(triple && tripleRootIndex==2)
                {
                    Wait(()=>tg.Tag is true,"second header unavailable");
                    Edit(tg,Transport(),"sell","7");
                    Wait(()=>Transport().SellDisplay==Money.Format(7m) &&
                        panel.TotalsTileSellValue.Text==Money.Format(articleSale+7m),"both header inputs must paint while A is parked");
                }
                Control<RadioButton>("EstimateModeTab").IsChecked=true; page.UpdateLayout();
                Wait(()=>Footer(13,articleSale,triple && tripleRootIndex==2 ? secondArticle : 0m) && WarmInputReady(),"A not painted on warm КП");
                EditRoot();
                if(twoRoots)
                {
                    Wait(()=>Footer(13,mixedSale-35m) && WarmInputReady(),"article and first native root must admit independent root B");
                    Edit(grid,Row2(),secondField,next2.ToString(CultureInfo.InvariantCulture));
                }
                if(triple && tripleRootIndex==1)
                {
                    Wait(()=>Row().DisplayAmount==70 && Footer(13,mixedSale),"root after A not painted");
                    Control<RadioButton>("TotalsModeTab").IsChecked=true; page.UpdateLayout();
                    Wait(()=>MixedTile() && WarmInputReady() && tg.Tag is true,"warm mixed frame must admit third field");
                    Edit(tg,Transport(),"sell","7");
                    Wait(()=>MixedTile(secondArticle),"all three inputs must paint before first ACK");
                    Control<RadioButton>("EstimateModeTab").IsChecked=true; page.UpdateLayout();
                }
            }
            Wait(()=>Row().DisplayAmount==70 && (!twoRoots || Row2().DisplayAmount==70) && Footer(13,mixedSale,secondArticle,thirdArticle),"B and combined figures must paint before first SQL ACK");
            Check(commands.Count==1 && results.IsEmpty && History()==0,"B escaped FIFO or premature own Undo"); Native(0,initial);
            if(!refuse)
            {
                Control<RadioButton>("TotalsModeTab").IsChecked=true; page.UpdateLayout();
                Wait(()=>MixedTile(secondArticle,thirdArticle),"warm Totals must show the entire series before SQL");
                Check(ReferenceEquals(Field("_totalsPublishedRead"),read) && results.IsEmpty,"warm A+B requested another SQL opening");
                Control<RadioButton>("EstimateModeTab").IsChecked=true; page.UpdateLayout();
            }
            if(refuse)
            {
                var other=Guid.NewGuid();
                var peerKind=fourWrites ? seriesKinds[headerCount-1] : triple ? SqlTotalsArticle.TransportAmount : kind;
                var peerAmount=fourWrites && SqlTotalsArticlePolicy.ExpenseLine(peerKind) is not null ? 99m : 5m;
                var peer=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,read.Original!,Guid.NewGuid(),other,
                    new Dictionary<SqlTotalsArticle,decimal?>{{peerKind,peerAmount}});
                var won=SqlWriteExecutor.Execute(cs,peer.Intent,peer);
                Check(won.State==SqlWriteExecutionState.ConfirmedApplied && won.Receipt?.ClientSessionId==other,"independent client-article winner");
                gate.SetResult(true);
                Wait(()=>!results.IsEmpty && Field("_scopedWritePending") is false,"real CAS refusal");
                var rejected=results.Last(); var ledger=((CellEditRecoveryLedger)Field("_cellRecovery")!).Snapshot();
                if(fourWrites)
                {
                    var prefix=results.ToArray(); var writes=commands.ToArray();
                    var failedAt=fourLayout.LastIndexOf('a');
                    var failedField=SqlTotalsArticlePolicy.Column(peerKind);
                    Check(prefix.Length>=failedAt+1 && prefix.Length<=expectedCount && prefix.Length==writes.Length &&
                        prefix[failedAt].State==SqlWriteExecutionState.Rejected && prefix[failedAt].Conflict is not null &&
                        prefix.Where((_,i)=>i!=failedAt).All(r=>r.State==SqlWriteExecutionState.ConfirmedApplied && r.Receipt?.ClientSessionId==session) &&
                        ledger.Any(f=>!f.UnknownCommit && f.Edit.Field==failedField) &&
                        !Footer(13,mixedSale,secondArticle,thirdArticle),"last article conflict must retain exact confirmed prefix and rejected/unsent inputs");
                    bool SavedRoot(long id,string cell)=>writes.Zip(prefix).Any(pair=>pair.First.Adapter is SqlPurchasePriceKeyCommand &&
                        pair.First.Intent.Changes.Any(c=>c.Target.Id==id && c.Target.Field==cell) &&
                        SqlWriteReceipt.IsConfirmed(session,pair.First.Intent,pair.Second));
                    var savedA=SavedRoot(target.Id,field);
                    var savedB=twoRoots && SavedRoot(secondTarget!.Id,secondField);
                    Check((savedA || ledger.Any(f=>!f.UnknownCommit && f.Edit.Field==field && f.Edit.PositionIds.Contains((long)target.Id))) &&
                        (!twoRoots || savedB || ledger.Any(f=>!f.UnknownCommit && f.Edit.Field==secondField && f.Edit.PositionIds.Contains((long)secondTarget!.Id))),
                        "independent suffix was neither durably saved nor retained");
                    Native(13,savedA ? next : initial,second:headerCount-1>=2 ? 7 : 0,
                        secondRoot:savedB ? next2 : initial2,third:headerCount-1>=3 ? 11 : 0,
                        headerPrefix:headerCount-1,peerArticle:peerKind,peerValue:(double)peerAmount);
                    for(var i=prefix.Length-1;i>=0;i--)
                    {
                        if(i==failedAt) continue;
                        SqlWriteExecutionResult restored;
                        if(writes[i].Adapter is SqlPurchasePriceKeyCommand root)
                        {
                            var own=root.CreateInverse(session,prefix[i],Guid.NewGuid());
                            restored=SqlWriteExecutor.Execute(cs,own.Intent,own);
                        }
                        else if(writes[i].Adapter is SqlTotalsArticleCommand article)
                        {
                            var own=article.CreateInverse(session,prefix[i],Guid.NewGuid());
                            restored=SqlWriteExecutor.Execute(cs,own.Intent,own);
                        }
                        else throw new InvalidOperationException("Unexpected inverse adapter");
                        Check(restored.State==SqlWriteExecutionState.ConfirmedApplied,"confirmed own inverse");
                    }
                    Native(0,initial,peerArticle:peerKind,peerValue:(double)peerAmount);
                    var peerUndo=peer.CreateInverse(other,won,Guid.NewGuid());
                    Check(SqlWriteExecutor.Execute(cs,peerUndo.Intent,peerUndo).State==SqlWriteExecutionState.ConfirmedApplied,"peer own inverse");
                    Native(0,initial); return;
                }
                if(twoRoots)
                {
                    var prefix=results.ToArray(); var writes=commands.ToArray();
                    Check(prefix.Length==twoRootArticleIndex+1 && prefix.Take(twoRootArticleIndex).All(r=>r.State==SqlWriteExecutionState.ConfirmedApplied &&
                            r.Receipt?.ClientSessionId==session) && rejected.State==SqlWriteExecutionState.Rejected && rejected.Conflict is not null &&
                        ledger.Any(f=>!f.UnknownCommit && f.Edit.Field==articleField && f.Edit.Input==articleInput) &&
                        (twoRootArticleIndex>0 || ledger.Any(f=>!f.UnknownCommit && f.Edit.Field==field && f.Edit.PositionIds.Contains((long)target.Id))) &&
                        (twoRootArticleIndex==2 || ledger.Any(f=>!f.UnknownCommit && f.Edit.Field==secondField && f.Edit.PositionIds.Contains((long)secondTarget!.Id))) &&
                        !Footer(13,mixedSale),"peer article must preserve confirmed roots and retain unsent roots");
                    Native(5,twoRootArticleIndex>0 ? next : initial,secondRoot:twoRootArticleIndex==2 ? next2 : initial2);
                    for(var i=twoRootArticleIndex-1;i>=0;i--)
                    {
                        var own=((SqlPurchasePriceKeyCommand)writes[i].Adapter).CreateInverse(session,prefix[i],Guid.NewGuid());
                        Check(SqlWriteExecutor.Execute(cs,own.Intent,own).State==SqlWriteExecutionState.ConfirmedApplied,"confirmed root own inverse");
                    }
                    Native(5,initial);
                    var peerUndo=peer.CreateInverse(other,won,Guid.NewGuid());
                    Check(SqlWriteExecutor.Execute(cs,peerUndo.Intent,peerUndo).State==SqlWriteExecutionState.ConfirmedApplied,"peer own inverse");
                    Native(0,initial); return;
                }
                if(triple)
                {
                    var prefix=results.ToArray(); var writes=commands.ToArray();
                    if(tripleRootIndex==2)
                    {
                        Check(prefix.Length==2 && prefix[0].State==SqlWriteExecutionState.ConfirmedApplied &&
                            prefix[0].Receipt?.ClientSessionId==session && rejected.State==SqlWriteExecutionState.Rejected &&
                            rejected.Conflict is not null && ledger.Any(f=>!f.UnknownCommit && f.Edit.Field=="transport_amount") &&
                            ledger.Any(f=>!f.UnknownCommit && f.Edit.Field==field) && !Footer(13,mixedSale,7m),
                            "refused second header must stop root before SQL and retain both inputs");
                        Native(13,initial,second:5);
                        var articleUndo=((SqlTotalsArticleCommand)writes[0].Adapter).CreateInverse(session,prefix[0],Guid.NewGuid());
                        Check(SqlWriteExecutor.Execute(cs,articleUndo.Intent,articleUndo).State==SqlWriteExecutionState.ConfirmedApplied,"confirmed article own inverse");
                        var peerUndo=peer.CreateInverse(other,won,Guid.NewGuid());
                        Check(SqlWriteExecutor.Execute(cs,peerUndo.Intent,peerUndo).State==SqlWriteExecutionState.ConfirmedApplied,"peer own inverse");
                        Native(0,initial); return;
                    }
                    Check(prefix.Length==3 && prefix.Take(2).All(r=>r.State==SqlWriteExecutionState.ConfirmedApplied && r.Receipt?.ClientSessionId==session) &&
                        rejected.State==SqlWriteExecutionState.Rejected && rejected.Conflict is not null &&
                        ledger.Any(f=>!f.UnknownCommit && f.Edit.Field=="transport_amount" && f.Edit.Input=="7") &&
                        !Footer(13,mixedSale,7m),"peer won third field; loss or stale mixed preview");
                    Native(13,next,second:5);
                    var headerIndex=tripleRootIndex==0 ? 1 : 0;
                    var ownHeader=((SqlTotalsArticleCommand)writes[headerIndex].Adapter).CreateInverse(session,prefix[headerIndex],Guid.NewGuid());
                    Check(SqlWriteExecutor.Execute(cs,ownHeader.Intent,ownHeader).State==SqlWriteExecutionState.ConfirmedApplied,"confirmed article own inverse");
                    var ownRoot=((SqlPurchasePriceKeyCommand)writes[tripleRootIndex].Adapter).CreateInverse(session,prefix[tripleRootIndex],Guid.NewGuid());
                    Check(SqlWriteExecutor.Execute(cs,ownRoot.Intent,ownRoot).State==SqlWriteExecutionState.ConfirmedApplied,"confirmed root own inverse");
                    Native(0,initial,second:5);
                    var peerRollback=peer.CreateInverse(other,won,Guid.NewGuid());
                    Check(SqlWriteExecutor.Execute(cs,peerRollback.Intent,peerRollback).State==SqlWriteExecutionState.ConfirmedApplied,"peer own inverse");
                    Native(0,initial); return;
                }
                if(reverse)
                {
                    Check(results.Count==2 && results.First().State==SqlWriteExecutionState.ConfirmedApplied &&
                        rejected.State==SqlWriteExecutionState.Rejected && rejected.Conflict is not null &&
                        ledger.Any(f=>!f.UnknownCommit && f.Edit.Field==articleField && f.Edit.Input==articleInput) &&
                        (expense ? Field("_totalsPendingDisplay") is null : !Footer(13,mixedSale)),"peer client-article conflict lost A or left B's forecast");
                    Native(5,next);
                    var own=((SqlPurchasePriceKeyCommand)commands.First().Adapter).CreateInverse(session,results.First(),Guid.NewGuid());
                    Check(SqlWriteExecutor.Execute(cs,own.Intent,own).State==SqlWriteExecutionState.ConfirmedApplied,"confirmed root own inverse");
                    Native(5,initial);
                    var peerInverse=peer.CreateInverse(other,won,Guid.NewGuid());
                    Check(SqlWriteExecutor.Execute(cs,peerInverse.Intent,peerInverse).State==SqlWriteExecutionState.ConfirmedApplied,"peer inverse");
                    Native(0,initial); return;
                }
                rejected=results.First();
                Check(rejected.State==SqlWriteExecutionState.Rejected && rejected.Conflict is not null &&
                    ledger.Any(f=>!f.UnknownCommit && f.Edit.ContractId==doc.ContractId && f.Edit.Field==articleField && f.Edit.Input==articleInput) &&
                    (expense ? Field("_totalsPendingDisplay") is null : !Footer(13,mixedSale)),"definitive conflict lost A or left its predicted total");
                if(commands.Count==1)
                {
                    Check(History()==0 && ledger.Any(f=>!f.UnknownCommit && f.Edit.Field==field &&
                        f.Edit.Input==next.ToString(CultureInfo.InvariantCulture) && f.Edit.PositionIds.SequenceEqual(new long[]{target.Id})),"unsent B missing from exact recovery ledger");
                    Native(5,initial); Console.WriteLine("Conflict suffix: skipped B preserved in recovery ledger");
                }
                else
                {
                    Check(commands.Count==2 && results.Count==2 && results.Last().State==SqlWriteExecutionState.ConfirmedApplied &&
                        results.Last().Receipt?.ClientSessionId==session && History()==1,"isolated conflict drained B without its own receipt");
                    Native(5,next);
                    var own=((SqlPurchasePriceKeyCommand)commands.Last().Adapter).CreateInverse(session,results.Last(),Guid.NewGuid());
                    Check(SqlWriteExecutor.Execute(cs,own.Intent,own).State==SqlWriteExecutionState.ConfirmedApplied,"confirmed B own inverse");
                    Native(5,initial); Console.WriteLine("Conflict suffix: independently confirmed B, own inverse preserved peer article");
                }
                var inverse=peer.CreateInverse(other,won,Guid.NewGuid());
                Check(SqlWriteExecutor.Execute(cs,inverse.Intent,inverse).State==SqlWriteExecutionState.ConfirmedApplied,"peer's own inverse");
                Native(0,initial); Console.WriteLine("PASS mixed refusal: competing owner won article=5; exact B disposition, peer own inverse restored fixture."); return;
            }
            gate.SetResult(true);
            Wait(()=>results.Count==expectedCount && Field("_saveAwaitingReadback") is false && History()==expectedCount && undo.IsEnabled,"mixed durable readback and history");
            var entries=commands.ToArray(); var ack=results.ToArray();
            var fourHeaders=seriesKinds.Take(headerCount).Select(SqlTotalsArticlePolicy.Column).ToArray();
            var fourRoots=twoRoots ? new[]{field,secondField} : new[]{field};
            var rootOrdinal=0; var headerOrdinal=0;
            var fourOrder=fourLayout.Select(c=>c=='r' ? fourRoots[rootOrdinal++] : fourHeaders[headerOrdinal++]).ToArray();
            Check(entries.Select(e=>e.Intent.Changes.Single(c=>!c.Expected.Equals(c.Desired)).Target.Field).SequenceEqual(fourWrites ? fourOrder : twoRoots ? (twoRootArticleIndex switch {0=>new[]{articleField,field,secondField},1=>new[]{field,articleField,secondField},_=>new[]{field,secondField,articleField}}) : triple ? (tripleRootIndex switch {0=>new[]{field,articleField,"transport_amount"},1=>new[]{articleField,field,"transport_amount"},_=>new[]{articleField,"transport_amount",field}}) : reverse ? new[]{field,articleField} : new[]{articleField,field}) &&
                entries.Zip(ack).All(pair=>SqlWriteReceipt.IsConfirmed(session,pair.First.Intent,pair.Second)) &&
                entries.Select(e=>e.Intent.OperationId).Distinct().Count()==expectedCount &&
                entries.Select(e=>e.Intent.OperationId).SequenceEqual(ack.Select(r=>r.Receipt!.OperationId)) &&
                Footer(13,mixedSale,secondArticle,thirdArticle) && RootValue()==(decimal)next &&
                (!twoRoots || Root2Value()==(decimal)next2 &&
                    entries[fourWrites ? fourRootSlots[0] : twoRootArticleIndex==0 ? 1 : 0].Intent.Changes[0].Target.Id==target.Id &&
                    entries[fourWrites ? fourRootSlots[1] : twoRootArticleIndex==2 ? 1 : 2].Intent.Changes[0].Target.Id==secondTarget!.Id),"terminal FIFO proof or screen differs from preview");
            Native(13,next,cleared:clearExpense,second:(double)secondArticle,secondRoot:twoRoots ? next2 : null,third:(double)thirdArticle,headerPrefix:fourWrites ? headerCount : 0);
            // Owned startup intentionally disables the external trace file. The actual
            // retained terminal read exists only after the mixed native receipt proof.
            var terminal=Field("_mixedArticleTerminal") ?? throw new Exception("Mixed terminal read not retained for next Totals visit");
            var fresh=(SqlServerCostTotals.OwnedTotals)terminal.GetType().GetProperty("Read")!.GetValue(terminal)!;
            Control<RadioButton>("TotalsModeTab").IsChecked=true; page.UpdateLayout();
            Check(ReferenceEquals(Field("_totalsPublishedRead"),fresh) && ReferenceEquals(Field("_scopedTotalsGridOriginal"),fresh.Original) &&
                ReferenceEquals(Field("_estimate"),fresh.Parent) && fresh.Document?.Total==mixedSale+secondArticle+thirdArticle &&
                (!(triple || fourWrites) || MixedTile(secondArticle,thirdArticle)) &&
                (!derived || fresh.Document?.Smr==mixedSmr && DerivedSmr(mixedSmr)),
                "warm Totals did not reuse the actual mixed terminal read");
            Control<RadioButton>("EstimateModeTab").IsChecked=true; page.UpdateLayout();
            var ownOperations=entries.Select(e=>e.Intent.OperationId).ToHashSet();
            bool ActiveEditor()=>typeof(EstimateView).GetMethod("HasActiveEstimateEdit",priv)!.Invoke(page,null) is true;
            void Undo(int remaining,SqlWriteReceipt forward,double pnr,double root,decimal total,bool stillCleared=false,decimal second=0m,double? secondRoot=null,decimal third=0m,int headerPrefix=0)
            {
                // A fresh authoritative snapshot retires the initial held transport. The
                // normal Undo creates a new queue; observe the confirmed redo step, not the old counter.
                var redo=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)Field("_scopedRedo")!;
                try
                {
                    undo.Focus();
                    Wait(()=>undo.IsEnabled && !page.HasNestedCacheActivity && !page.CacheReadOrWriteInProgress &&
                        !page.HasUnsettledCacheWrites && !ActiveEditor(),"idle before own Undo");
                    undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Wait(()=>History()==remaining && redo.Count==expectedCount-remaining && Field("_saveAwaitingReadback") is false &&
                        Footer((decimal)pnr,total,second,third) && RootValue()==(decimal)root &&
                        (!twoRoots || Root2Value()==(decimal)(secondRoot ?? initial2)),"own inverse #"+(expectedCount-remaining));
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"Undo remaining={remaining}; history={History()}; redo={redo.Count}; " +
                        $"pending={Field("_saveAwaitingReadback")}; conflict={Field("_serverConflict")}; saveError={Field("_saveError")}; " +
                        $"article={Control<TextBox>(smr || footerPercent ? "SmrEdit" : transport ? "TransportEdit" : "PnrEdit").Text}; total={Control<TextBlock>("TotalText").Text}; {field}={RootValue()}; " +
                        $"nested={page.HasNestedCacheActivity}; busy={page.CacheReadOrWriteInProgress}; editor={ActiveEditor()}",ex);
                }
                var inverse=redo[^1];
                var receipt=inverse.Result.Receipt;
                Check(SqlWriteReceipt.IsConfirmed(session,inverse.Command.Intent,inverse.Result) && receipt is not null &&
                    ownOperations.Add(receipt.OperationId) && receipt.Changes.Count==forward.Changes.Count &&
                    forward.Changes.All(old=>receipt.Changes.Any(delta=>delta.Target==old.Target &&
                        delta.Before.Equals(old.After) && delta.After.Equals(old.Before))),"exact own inverse receipt");
                Native(pnr,root,receipt!.OperationId,cleared:stillCleared,second:(double)second,secondRoot:secondRoot,third:(double)third,headerPrefix:headerPrefix);
            }
            if(fourWrites)
            {
                for(var remaining=expectedCount-1;remaining>=0;remaining--)
                {
                    var rootsDone=fourLayout.Take(remaining).Count(c=>c=='r');
                    var headersDone=remaining-rootsDone;
                    var pnr=headersDone>=1 ? 13m : 0m;
                    Undo(remaining,ack[remaining].Receipt!,(double)pnr,rootsDone>=1 ? next : initial,baseSale+35m*rootsDone+pnr,
                        second:headersDone>=2 ? 7m : 0m,secondRoot:rootsDone>=2 ? next2 : initial2,third:headersDone>=3 ? 11m : 0m,headerPrefix:headersDone);
                }
                return;
            }
            if(twoRoots)
            {
                if(twoRootArticleIndex==2)
                {
                    Undo(2,ack[2].Receipt!,0,next,rootSale,secondRoot:next2);
                    Undo(1,ack[1].Receipt!,0,next,rootSale-35m);
                }
                else
                {
                    Undo(2,ack[2].Receipt!,13,next,mixedSale-35m);
                    if(twoRootArticleIndex==1) Undo(1,ack[1].Receipt!,0,next,rootSale-35m);
                    else Undo(1,ack[1].Receipt!,13,initial,articleSale);
                }
                Undo(0,ack[0].Receipt!,0,initial,baseSale); return;
            }
            if(triple && tripleRootIndex==2)
            {
                Undo(2,ack[2].Receipt!,13,initial,articleSale,second:secondArticle);
                Undo(1,ack[1].Receipt!,13,initial,articleSale);
                Undo(0,ack[0].Receipt!,0,initial,baseSale); return;
            }
            if(triple) Undo(2,ack[2].Receipt!,13,next,mixedSale);
            if(reverse) Undo(1,ack[1].Receipt!,0,next,rootSale);
            else Undo(1,ack[1].Receipt!,13,initial,articleSale,stillCleared:clearExpense);
            Undo(0,ack[0].Receipt!,0,initial,baseSale);
            Console.WriteLine("PASS mixed SQL/WPF: 2500 native rows, exact client and expense figures before ACK, two own receipts, sparse readback, both own Undo.");
        }
        finally { gate.TrySetResult(false); }
    }
}

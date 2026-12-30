using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A1981: one actual protected draft-row removal, with an independent stale
// preparation refusal and exact native receipt / survivor reconciliation.
// A consumed fixture is never retried, including after unknown COMMIT.
internal static partial class RuntimeOwnedShipmentRemovalChecks
{
    private sealed record Fixture(string Root,string Database,string Deployment,Guid DatabaseId,Guid Epoch,bool FullDelete,bool HeaderEdit=false,bool CreateDraft=false,bool FixedHeaderEdit=false)
    {
        internal string Manifest=>Path.Combine(Root,"approved-target.json");
        internal string Attempt=>Path.Combine(Root,"wpf-attempt.json");
    }
    private const string Server="WIN-03810OJ4GLM";
    private static readonly Fixture RemovalFixture=new(
        @"D:\GMC-S01-Dot-Cache-20261226\shipment-draft-removal-fixture-2812h",
        "GmcSmetaPilot_Test_Dot_ShipmentDraftRemoval_20261228H","496251b8e36c483294fd6d93b4240cb5",
        Guid.Parse("a5d1e1eb-8254-4574-a2c3-87009d6b2a54"),Guid.Parse("71838dca-7449-48fe-889e-51a5c5206fb8"),false);
    private static readonly Fixture DeleteFixture=new(
        @"D:\GMC-S01-Dot-Cache-20261226\shipment-full-delete-fixture-2812i",
        "GmcSmetaPilot_Test_Dot_ShipmentFullDelete_20261228I","cb9465456d354fe0ac114c1baeb53049",
        Guid.Parse("fd2c216a-bbdd-43f4-9967-39fd977677a8"),Guid.Parse("86082d32-ce2c-48e0-ad40-776e9f31fde9"),true);
    private static readonly Fixture HeaderFixture=new(
        @"D:\GMC-S01-Dot-Cache-20261226\shipment-header-fixture-2812j",
        "GmcSmetaPilot_Test_Dot_ShipmentHeader_20261228J","3b1e705e4d544ee9b4a006e4d6c482d8",
        Guid.Parse("e3ed246e-a3d1-4231-a5d8-e9bec7cec6cb"),Guid.Parse("3836504a-af5a-432a-ae85-b7a9a73785c1"),false,true);
    private static readonly Fixture CreateFixture=new(
        @"D:\GMC-S01-Dot-Cache-20261226\shipment-create-fixture-2812m",
        "GmcSmetaPilot_Test_Dot_ShipmentCreate_20261228M","0b601bd348574e1396b94fe094195999",
        Guid.Parse("c89c93c6-9bf6-44c0-9464-01e8ac291283"),Guid.Parse("7322976f-2a2b-40f9-91f2-f1d40234bf17"),false,false,true);
    private static readonly Fixture FixedHeaderFixture=new(
        @"D:\GMC-S01-Dot-Cache-20261226\shipment-fixed-header-fixture-2812r",
        "GmcSmetaPilot_Test_Dot_ShipmentFixedHeader_20261228R","287d05496a2b45ae856ff99d5a292032",
        Guid.Parse("3e301b5c-be97-4fc9-a462-3635550170e4"),Guid.Parse("c3fc1c53-aa3b-4008-8af8-b9b082db545f"),false,false,false,true);
    private static Fixture fixture=RemovalFixture;
    private static string Root=>fixture.Root;
    private static string Database=>fixture.Database;
    private static string Deployment=>fixture.Deployment;
    private static Guid DatabaseId=>fixture.DatabaseId;
    private static Guid Epoch=>fixture.Epoch;
    private static bool FullDelete=>fixture.FullDelete;
    private static bool HeaderEdit=>fixture.HeaderEdit;
    private static bool CreateDraft=>fixture.CreateDraft;
    private static bool FixedHeaderEdit=>fixture.FixedHeaderEdit;
    private static bool FilteredAddition=>Database==StockFilteredDatabase||Database==AllFilteredDatabase;
    private static bool DraftQuantity=>Database==DraftQtyDatabase;
    private static string Manifest=>fixture.Manifest;
    private static string Attempt=>fixture.Attempt;
    private const int ObjectId=30021,DocumentId=40075,SystemId=52991;
    private const long Positive=3,Peer=1,Stale=2,LineA=5,LineB=6,LineC=7,StaleLine=3,
        PositionA=81362,PositionB=81363,PositionC=81364,PositionD=81365;
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string message)
    {
        if(!condition)throw new InvalidOperationException("OWNED_SHIPMENT_REMOVAL "+message);
    }
    private static T Field<T>(object target,string name)=>
        (T)(target.GetType().GetField(name,Members)??throw new InvalidOperationException("Missing actual "+name)).GetValue(target)!;
    private static T Named<T>(FrameworkElement element,string name) where T:class=>
        element.FindName(name) as T??throw new InvalidOperationException("Missing actual "+name);
    private static T Wait<T>(Task<T> task,string label)
    {Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static string ExactConnection(string manifest)
    {
        Need(Path.GetFullPath(manifest)==Manifest&&Environment.MachineName==Server&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&!File.Exists(Attempt),
            "fresh exact private fixture required; never replay");
        using var targetJson=JsonDocument.Parse(File.ReadAllText(Manifest));
        using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"runtime-evidence","installation-status.json")));
        string Text(JsonElement json,string key)=>json.GetProperty(key).GetString()??"";
        var t=targetJson.RootElement;var i=install.RootElement;
        Need(Text(t,"Database")==Database&&Text(t,"Server")==Server&&Guid.Parse(Text(t,"DatabaseGuid"))==DatabaseId&&
            Text(i,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(i,"Database")==Database&&
            Guid.Parse(Text(i,"DatabaseGuid"))==DatabaseId&&Text(i,"Deployment")==Deployment&&
            Guid.Parse(Text(i,"Epoch"))==Epoch&&i.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean()&&
            i.GetProperty("ContractVersion").GetInt32()==1,"installation evidence mismatch");
        if(!FullDelete&&!HeaderEdit&&!CreateDraft)
        {
            using var activation=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"activation.log")));
            var a=activation.RootElement;
            Need(Text(a,"Status")=="ADAPTER_ENABLED"&&Text(a,"Operation")=="--enable-shipment-draft-remove"&&
                Text(a,"Database")==Database&&a.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean(),"opt-in evidence mismatch");
        }
        var cs=Text(t,"ConnectionString");
        var target=new SqlRuntimeInstallTarget(cs,Server,Database,DatabaseId);
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();target.RequireIdentity(conn);
        return cs;
    }

    private sealed record Journal(Guid Operation,Guid Session,byte[] Hash,byte[] Payload);
    private sealed record Native(SqlWriteFeedCursor Cursor,SqlServerShipments.ShipmentInfo[] Shipments,
        Dictionary<long,SqlServerShipmentPrintData.NativeLine[]> Lines,SqlWriteValue[] PositiveHeader,
        Dictionary<string,Dictionary<long,SqlWriteValue[]>> Graph,Journal[] Journal,int GlobalSelected);
    private static Native Read(string cs,string nonce,SqlWriteFeedCursor floor,bool deleted=false,long? createdId=null)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,floor);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(kinds.Contains(SqlServerShipments.OwnedShipmentDelete.FixtureKind)&&
            kinds.Contains(SqlServerShipments.OwnedShipmentHeader.FixtureKind)&&
            (FullDelete||HeaderEdit||CreateDraft?!kinds.Contains(SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind):
                kinds.Contains(SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind)&&SqlShipmentDraftRemovalRanges.ReviewedShape(conn,tx)),
            "native capability differs from exact fixture mode");
        if(Database==AddDatabase||FilteredAddition||DraftQuantity)Need(kinds.Contains(SqlServerShipments.OwnedShipmentAddRows.FixtureKind)&&
            SqlShipmentDraftAdditionRanges.ReviewedShape(conn,tx),"Add native capability/ranges mismatch");
        if(DraftQuantity)Need(kinds.Contains(SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind)&&
            SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx)&&SqlShipmentDraftQuantityRanges.ReviewedShape(conn,tx),
            "quantity native capability/ranges mismatch");
        var shipments=SqlServerShipments.ShipmentsOf(conn,ObjectId,transaction:tx).ToArray();
        Need(!CreateDraft||kinds.Contains(SqlServerShipments.OwnedShipmentCreate.FixtureKind)&&
            SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default),"generated draft identity not admitted");
        var expectedIds=deleted?new[]{Peer,Stale}:createdId is { } id?new[]{Peer,Stale,Positive,id}:new[]{Peer,Stale,Positive};
        Need(shipments.Select(s=>s.Id).SequenceEqual(expectedIds)&&shipments.All(s=>s.Fixed==(FixedHeaderEdit&&s.Id==Positive)),
            "exact unposted test drafts required");
        var lines=new Dictionary<long,SqlServerShipmentPrintData.NativeLine[]>();
        foreach(var shipment in shipments)
        {
            var print=new List<SqlServerShipmentPrintData.NativeLine>();
            _=SqlServerShipments.LinesOf(conn,shipment.Id,null,default,tx,print);
            lines.Add(shipment.Id,print.ToArray());
        }
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.objects WHERE id=@obj ORDER BY id;
            SELECT * FROM dbo.contracts WHERE id=@doc ORDER BY id;
            SELECT * FROM dbo.systems WHERE contract_id=@doc ORDER BY id;
            SELECT * FROM dbo.positions WHERE system_id=@sys ORDER BY id;
            SELECT * FROM dbo.shipments WHERE object_id=@obj ORDER BY id;
            SELECT sl.* FROM dbo.shipment_lines sl JOIN dbo.shipments sh ON sh.id=sl.shipment_id
                WHERE sh.object_id=@obj ORDER BY sl.id;
            SELECT m.* FROM dbo.movements m WHERE @allMovements=1 OR EXISTS
                (SELECT 1 FROM dbo.positions p WHERE p.id=m.position_id AND p.system_id=@sys) ORDER BY m.id;
            SELECT object_id,CONVERT(bit,fixed),fixed_at,fixed_by,number,[date],recipient,issued_by,note,created_at
                FROM dbo.shipments WHERE id=@positive;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations ORDER BY operation_id;
            SELECT COUNT(*) FROM dbo.shipment_lines WHERE id IN (@lineA,@lineB) OR (@full=1 AND id=@lineC);
            """,conn,tx);
        cmd.Parameters.Add("@allMovements",SqlDbType.Bit).Value=Database==AddDatabase||FilteredAddition||DraftQuantity;
        cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=ObjectId;
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=DocumentId;
        cmd.Parameters.Add("@sys",SqlDbType.BigInt).Value=SystemId;
        cmd.Parameters.Add("@positive",SqlDbType.BigInt).Value=Positive;
        cmd.Parameters.Add("@lineA",SqlDbType.BigInt).Value=LineA;
        cmd.Parameters.Add("@lineB",SqlDbType.BigInt).Value=LineB;
        cmd.Parameters.Add("@lineC",SqlDbType.BigInt).Value=LineC;
        cmd.Parameters.Add("@full",SqlDbType.Bit).Value=FullDelete;
        var graph=new Dictionary<string,Dictionary<long,SqlWriteValue[]>>(StringComparer.Ordinal);
        using var reader=cmd.ExecuteReader();
        SqlWriteValue[] Row()=>Enumerable.Range(0,reader.FieldCount)
            .Select(i=>SqlWriteValue.From(reader.IsDBNull(i)?null:reader.GetValue(i))).ToArray();
        foreach(var table in new[]{"objects","contracts","systems","positions","shipments","shipment_lines","movements"})
        {
            var rows=new Dictionary<long,SqlWriteValue[]>();
            while(reader.Read())rows.Add(SqlInteger.ReadInt64(reader,0),Row());
            graph.Add(table,rows);
            Need(reader.NextResult(),"native result shape");
        }
        Need(reader.FieldCount==10,"positive native header shape");
        var exists=reader.Read();
        Need(exists!=deleted,"unexpected positive header presence");
        var header=exists?Row():Array.Empty<SqlWriteValue>();
        Need(!reader.Read()&&reader.NextResult(),"header result ambiguous");
        var journal=new List<Journal>();
        while(reader.Read())
        {
            Need(reader.GetInt32(3)==SqlWriteReceiptCodec.Version&&reader.GetByte(4)==1&&!reader.IsDBNull(5),
                "only exact confirmed own journal may exist");
            journal.Add(new(reader.GetGuid(0),reader.GetGuid(1),(byte[])reader.GetValue(2),(byte[])reader.GetValue(5)));
        }
        Need(reader.NextResult()&&reader.Read(),"missing ID absence result");
        int selected=reader.GetInt32(0);
        Need(!reader.Read()&&!reader.NextResult(),"ambiguous ID absence");
        reader.Close();tx.Commit();
        return new(cursor,shipments,lines,header,graph,journal.ToArray(),selected);
    }

    private static string Digest(Native native,bool omitSelected=false,bool omitPositiveHeader=false,long? omitCreatedHeader=null,IReadOnlySet<long>? omitLineIds=null)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        foreach(var (table,rows) in native.Graph)
        {
            SqlWriteBinaryCodec.Text(writer,table);
            var expected=rows.Where(pair=>(table!="shipment_lines"||omitLineIds?.Contains(pair.Key)!=true)&&
                    (table!="shipments"||(!omitPositiveHeader||pair.Key!=Positive)&&pair.Key!=omitCreatedHeader)&&
                    (!omitSelected||
                    !(table=="shipment_lines"&&((pair.Key is LineA or LineB)||FullDelete&&pair.Key==LineC))&&
                    !(FullDelete&&table=="shipments"&&pair.Key==Positive)))
                .OrderBy(pair=>pair.Key).ToArray();
            writer.Write(expected.Length);
            foreach(var pair in expected)
            {
                writer.Write(pair.Key);
                writer.Write(pair.Value.Length);
                foreach(var field in pair.Value)SqlWriteBinaryCodec.Scalar(writer,field);
            }
        }
    });
    private static void CheckBaseline(Native n)
    {
        Need(n.Journal.Length==0&&n.GlobalSelected==(FullDelete?3:2)&&n.Graph["positions"].Keys.SequenceEqual(
            new[]{PositionA,PositionB,PositionC,PositionD})&&n.Graph["movements"].Count==(FixedHeaderEdit?7:4)&&
            n.Graph["shipment_lines"].Count==7&&n.Shipments.Single(s=>s.Id==Positive).Number=="QA-POSITIVE"&&
            n.Shipments.Single(s=>s.Id==Positive).Lines==3&&
            n.Lines[Positive].Select(l=>l.LineId).SequenceEqual(new[]{LineA,LineB,LineC})&&
            n.Lines[Positive].Select(l=>l.PositionId).SequenceEqual(new[]{PositionA,PositionB,PositionC})&&
            n.Lines[Positive][0].QuantityBits==BitConverter.DoubleToInt64Bits(2.5)&&
            n.Lines[Positive][1].Note==""&&n.Lines[Positive][2].QuantityBits==BitConverter.DoubleToInt64Bits(0.10000000000000002d)&&
            n.Lines[Positive][2].Note=="survivor "&&n.Lines[Peer].Length==2&&n.Lines[Stale].Length==2&&
            n.Lines[Stale][0].LineId==StaleLine&&n.Lines[Stale][0].QuantityBits==BitConverter.DoubleToInt64Bits(2.75),
            "synthetic native line identity/count/quantity/stock mismatch");
    }

    private static void StalePreparation(string cs,string nonce,Native before)
    {
        var draft=before.Shipments.Single(s=>s.Id==Stale);
        // Preinstall seed captured exactly 2.5 for line 3, then changed that
        // quantity to 2.75 without changing the owner, count, text or ID.
        var stale=before.Lines[Stale].Select(row=>row.LineId==StaleLine
            ?row with{QuantityBits=BitConverter.DoubleToInt64Bits(2.5)}:row).ToArray();
        try
        {
            if(FullDelete)
                _=Wait(SqlServerShipments.PrepareOwnedShipmentDeleteAsync(cs,nonce,ObjectId,before.Cursor,draft,
                    stale,Guid.NewGuid(),Guid.NewGuid()),"stale native draft delete prepare");
            else
                _=Wait(SqlServerShipments.PrepareOwnedShipmentRemoveRowsAsync(cs,nonce,ObjectId,before.Cursor,draft,
                    stale,[PositionA],Guid.NewGuid(),Guid.NewGuid()),"stale native removal prepare");
            throw new InvalidOperationException("Stale same-count native draft unexpectedly admitted");
        }
        catch(DBConcurrencyException ex) when(!FullDelete)
        {
            Need(ex.Message.Contains("Ведомость или её движения изменились при удалении",StringComparison.Ordinal),
                "stale proof failed at an unrelated step");
        }
        catch(SqlWriteDependencyException ex) when(FullDelete)
        {
            Need(ex.Message=="Изменился состав ведомости. Обновите выдачу.","full-delete stale preimage refused for unrelated reason");
        }
        if(FullDelete)
        {
            // Distinct stale native request uses the actual reviewed adapter
            // and common executor; OUTPUT preimage mismatch must roll back.
            // A non-confirmed outcome is a hard stop, never another attempt.
            var session=Guid.NewGuid();
            var adapter=new SqlServerShipments.OwnedShipmentDelete(nonce,before.Cursor,ObjectId,draft,
                SqlServerShipments.CaptureDisplayedShipmentLines(draft,stale),Guid.NewGuid(),session);
            var result=Wait(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(adapter.Intent,adapter))),
                "stale full draft delete native denial");
            Need(result.State==SqlWriteExecutionState.Rejected&&
                SqlWriteReceipt.IsConfirmedNonApplication(session,adapter.Intent,result,journalOnly:false),
                "stale actual deletion was not conclusively refused; never replay");
        }
        var after=Read(cs,nonce,before.Cursor);
        Need(after.Journal.Length==0&&Digest(after)==Digest(before),"stale preparation mutated the draft");
        Console.WriteLine("OWNED_SHIPMENT_REMOVAL stale changed qty refused; exact native unchanged J0");
    }

    private static bool Ready(ShipmentsPane pane,int lines,long shipment=Positive)=>
        pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!Field<bool>(pane,"_building")&&
        !Field<bool>(pane,"_quantityBusy")&&!Field<bool>(pane,"_needsReloadAfterAttach")&&
        Field<object?>(pane,"_pendingScopedShipment") is null&&Field<object?>(pane,"_shipmentReadback") is null&&
        Field<long>(pane,"_shipmentId")==shipment&&
        Named<DataGrid>(pane,"LinesGrid").Items.OfType<ShipmentPreviewRow>().Count(row=>row.InShipment)==lines;
    private static void AwaitConfirmedReadback(ShipmentsPane pane,int lines,long shipment,string expectedFooter)
    {
        try{Program.PumpUntil(()=>Ready(pane,lines,shipment),"actual confirmed issuance readback");}
        catch(TimeoutException)
        {
            Console.Error.WriteLine($"OWNED_SHIPMENT_READBACK loaded={pane.IsLoaded} visible={pane.IsVisible} enabled={pane.IsEnabled}"+
                $" building={Field<bool>(pane,"_building")} busy={Field<bool>(pane,"_quantityBusy")}"+
                $" reload={Field<bool>(pane,"_needsReloadAfterAttach")} pending={Field<object?>(pane,"_pendingScopedShipment") is not null}"+
                $" receipt={Field<object?>(pane,"_shipmentReadback") is not null} selected={Field<long>(pane,"_shipmentId")}"+
                $" visible_lines={Named<DataGrid>(pane,"LinesGrid").Items.OfType<ShipmentPreviewRow>().Count(r=>r.InShipment)}"+
                $" footer={Named<TextBlock>(pane,"FooterText").Text}");
            throw;
        }
        Need(Named<TextBlock>(pane,"FooterText").Text==expectedFooter,
            "readback did not match the confirmed typed receipt; never replay");
    }
    private static ShipmentsWindow Open(SqlWorkspaceStartupAdmission.OwnedStartupLease lease,SqlWriteFeedCursor cursor)
    {
        var view=new ShipmentsWindow(lease.ConnectionString,ObjectId,FixedHeaderEdit?"DOT QA Shipment 778 R":CreateDraft?"DOT QA Shipment 778 M":HeaderEdit?"DOT QA Shipment 778 J":FullDelete?"DOT QA Shipment 1977 I":"DOT QA Shipment 1981 H",()=>false,lease.Nonce,
            ()=>SqlRuntimeAdmission.Active&&lease.Objects.Any(o=>o.Id==ObjectId&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="main"&&!d.IsKpArchived),
            cursor,()=>lease.Cursor)
        {WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1366,Height=820};
        view.Show();return view;
    }
    private static ShipmentsPane Pane(ShipmentsWindow window)=>
        Named<ContentControl>(window,"InlinePaneHost").Content as ShipmentsPane??throw new InvalidOperationException("actual issuance pane missing");

    internal static int Run(string manifest,bool addition=false)
    {
        if(addition&&Path.GetFullPath(manifest)==Path.Combine(DraftFixRoot,"approved-target.json"))return RunDraftFixFixture(manifest);
        Application? app=null;ShipmentsWindow? window=null;
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            fixture=addition?AddFixtureFromEvidence(manifest):new[]{RemovalFixture,DeleteFixture,HeaderFixture,CreateFixture,FixedHeaderFixture}.SingleOrDefault(f=>f.Manifest==Path.GetFullPath(manifest))
                ??throw new InvalidOperationException("Unknown exact shipment fixture manifest.");
            var cs=ExactConnection(manifest);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,
                timeout.Token),"exact admitted runtime");
            Need(lease.Nonce==Deployment&&lease.Cursor.ProtocolEpoch==Epoch&&lease.Objects.Any(o=>o.Id==ObjectId&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="main"&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived),
                "exact active synthetic document owner not admitted");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);
            var before=Read(cs,Deployment,lease.Cursor);if(DraftQuantity)CheckDraftQuantityBaseline(before);else if(FilteredAddition)CheckStockFilteredBaseline(before);else if(addition)CheckAddBaseline(before);else CheckBaseline(before);
            using(var marker=new FileStream(Attempt,FileMode.CreateNew,FileAccess.Write))
                JsonSerializer.Serialize(marker,new{Database,DatabaseId,Deployment,Epoch,ObjectId,Positive,StartedUtc=DateTime.UtcNow});
            if(!addition&&!HeaderEdit&&!CreateDraft&&!FixedHeaderEdit)StalePreparation(cs,Deployment,before);

            var profile=Path.Combine(Root,"private-profile");Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=Open(lease,before.Cursor);
            if(addition){var addWindow=window;window=null;return DraftQuantity?RunDraftQuantity(addWindow,lease,before,guard.ReportPath):FilteredAddition?
                RunFilteredAddition(addWindow,lease,before,guard.ReportPath):RunAddition(addWindow,lease,before,guard.ReportPath);}
            var pane=Pane(window);
            Program.PumpUntil(()=>Ready(pane,3),"actual admitted draft opening");
            Need(Ready(pane,3),"draft window did not settle");
            var displayed=Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines");
            Need(displayed.SequenceEqual(before.Lines[Positive]),"published native evidence differs from baseline");
            if(HeaderEdit||CreateDraft||FixedHeaderEdit)
            {
                var operationWindow=window;window=null;
                return FixedHeaderEdit?RunFixedHeader(operationWindow,lease,before,guard.ReportPath):
                    CreateDraft?RunCreate(operationWindow,lease,before,guard.ReportPath):
                    RunHeader(operationWindow,lease,before,guard.ReportPath);
            }
            var session=Field<Guid>(pane,"_scopedShipmentSession");
            var grid=Named<DataGrid>(pane,"LinesGrid");
            if(FullDelete)
            {
                Need(!Named<Button>(pane,"RemoveRowsButton").IsEnabled,"optional composition writer unexpectedly enabled");
                var more=Named<Button>(pane,"DeleteShipmentButton");
                Need(more.IsLoaded&&more.IsVisible&&more.IsEnabled&&Equals(more.Content,"Ещё"),"actual draft More menu unavailable");
                ContextMenu? popup=null;
                EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
                    new RoutedEventHandler((sender,_)=>{if(sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,more))popup=menu;}),true);
                more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,more));
                Program.PumpUntil(()=>popup is { IsOpen:true },"actual shipment More menu");
                Need(popup is {IsOpen:true},"missing exact own context menu");
                var menuItem=popup!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Удалить ведомость…"));
                Need(menuItem.IsEnabled,"actual full draft deletion not admitted");
                try{
                    ConfirmAction(window,()=>menuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,menuItem)),
                        "Удаление ведомости",
                        "Удалить черновик Ведомость № QA-POSITIVE от 28.12.2026?\n"+
                        "Строк в ведомости: 3. Смета и складские движения не изменятся.\n"+
                        "Восстановление черновика не предусмотрено.");
                }
                finally{popup.IsOpen=false;}
                AwaitConfirmedReadback(pane,2,Stale,"Ведомость удалена.");
                Need(Ready(pane,2,Stale),"deleted draft still selected or wrong surviving draft");
            }
            else
            {
                var rows=grid.Items.OfType<ShipmentPreviewRow>().Where(row=>row.PositionId is PositionA or PositionB).ToArray();
                Need(rows.Length==2&&rows.All(r=>r.InShipment&&r.WriteEvidence?.Line is not null)&&
                    GridSelectionScope.SelectRows(grid,rows),"actual two selected draft rows");
                Need(GridSelectionScope.Rows(grid).OfType<ShipmentPreviewRow>().Select(r=>r.PositionId)
                    .ToHashSet().SetEquals(new[]{PositionA,PositionB}),"exact visible selection lost");
                Need(!Named<Button>(pane,"AddRowsButton").IsEnabled&&!Named<Button>(pane,"StockRowsButton").IsEnabled&&
                    !Named<CheckBox>(pane,"FixedCheck").IsEnabled,"unsupported issue commands enabled");
                var remove=Named<Button>(pane,"RemoveRowsButton");
                Need(remove.IsLoaded&&remove.IsVisible&&remove.IsEnabled&&Equals(remove.Content,"Убрать из ведомости"),
                    "actual protected remove button not admitted");
                ConfirmAction(window,()=>remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,remove)),
                    "Удаление строк","Убрать 2 поз. из ведомости Ведомость № QA-POSITIVE?\nСмета и складские движения не изменятся.");
                AwaitConfirmedReadback(pane,1,Positive,"Убрано 2 строк одной транзакцией.");
                Need(Ready(pane,1)&&grid.Items.OfType<ShipmentPreviewRow>().Where(r=>r.InShipment).Single().PositionId==PositionC,
                    "selected rows still shown or wrong survivor");
            }
            var after=Read(cs,Deployment,before.Cursor,deleted:FullDelete);
            Need(after.Journal.Length==1&&after.Journal[0].Session==session&&after.GlobalSelected==0&&
                Digest(after)==Digest(before,omitSelected:true),"native selected/global absence or unrelated values changed");
            var evidence=after.Journal[0];
            var original=before.Shipments.Single(s=>s.Id==Positive);
            var originalLines=SqlServerShipments.CaptureDisplayedShipmentLines(original,before.Lines[Positive]);
            if(FullDelete)
            {
                var command=new SqlServerShipments.OwnedShipmentDelete(Deployment,before.Cursor,ObjectId,original,
                    originalLines,evidence.Operation,session);
                Need(evidence.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint)),
                    "native durable full-delete journal does not prove exact typed request");
                var receipt=SqlWriteReceiptCodec.Decode(evidence.Payload,command.Intent);
                var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
                Need(command.MatchesReadback(after.Shipments,session,confirmed)&&receipt.Changes.Count==1&&!after.Lines.ContainsKey(Positive),
                    "native receipt does not prove exact removed draft");
            }
            else
            {
                var command=new SqlServerShipments.OwnedShipmentRemoveRows(Deployment,before.Cursor,ObjectId,original,
                    originalLines,[PositionA,PositionB],before.PositiveHeader,evidence.Operation,session);
                Need(evidence.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint)),
                    "native durable journal does not prove exact typed request");
                var receipt=SqlWriteReceiptCodec.Decode(evidence.Payload,command.Intent);
                var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
                Need(command.MatchesReadback(after.Shipments,after.Lines[Positive],session,confirmed)&&receipt.Changes.Count==2&&
                    after.Lines[Positive].Length==1&&after.Lines[Positive][0]==before.Lines[Positive][2],
                    "native receipt does not prove the two exact removed rows");
            }
            var reopenedId=FullDelete?Stale:Positive;var reopenedCount=FullDelete?2:1;
            window.Close();window=null;
            window=Open(lease,after.Cursor);pane=Pane(window);
            Program.PumpUntil(()=>Ready(pane,reopenedCount,reopenedId),"reopen confirmed issuance");
            Need(Ready(pane,reopenedCount,reopenedId)&&Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines")
                .SequenceEqual(after.Lines[reopenedId]),"reopen native survivor differs");
            var reopened=Read(cs,Deployment,after.Cursor,deleted:FullDelete);
            Need(reopened.Journal.Length==1&&reopened.Journal[0].Operation==evidence.Operation&&
                Digest(reopened)==Digest(after)&&!File.Exists(guard.ReportPath),"reopen or prohibited SQL altered data");
            Console.WriteLine(FullDelete
                ?$"PASS A1977 actual WPF menu full-draft delete={Positive}, exact three original IDs absent, stale native denial J0, exact receipt={evidence.Operation} J0->1 peer/positions/stock/reopen unchanged meta.rev blocks=0"
                :$"PASS A1981 actual WPF remove=2 survivor={LineC} exact receipt={evidence.Operation} J0->1 peer/positions/stock/reopen unchanged meta.rev blocks=0");
            Console.WriteLine($"OWNED_SHIPMENT_REMOVAL exact native graph {Digest(after)}");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{window?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;}
    }

    private static bool SameJournal(Native left,Native right)=>left.Journal.Length==right.Journal.Length&&
        left.Journal.All(a=>right.Journal.Any(b=>a.Operation==b.Operation&&a.Session==b.Session&&
            a.Hash.SequenceEqual(b.Hash)&&a.Payload.SequenceEqual(b.Payload)));

    private static int RunFixedHeader(ShipmentsWindow first,SqlWorkspaceStartupAdmission.OwnedStartupLease lease,
        Native before,string guardReport)
    {
        ShipmentsWindow? owner=first,reopened=null;
        try
        {
            var pane=Pane(first);var cs=lease.ConnectionString;
            var session=Field<Guid>(pane,"_scopedShipmentSession");
            var original=before.Shipments.Single(s=>s.Id==Positive);
            Need(original.Fixed&&before.Graph["shipments"][Positive].Length==11&&
                !Named<Button>(pane,"SaveHeaderButton").IsEnabled&&!Named<Button>(pane,"DeleteShipmentButton").IsEnabled,
                "issued draft does not require the explicit edit step");
            var edit=Named<Button>(pane,"EditFixedButton");
            Need(edit.IsLoaded&&edit.IsVisible&&edit.IsEnabled&&Equals(edit.Content,"Изменить"),"actual fixed edit unavailable");
            ConfirmAction(first,()=>edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,edit)),
                "Изменить выданную ведомость","Изменения сразу отразятся в складских движениях. Продолжить?");
            Program.PumpUntil(()=>Ready(pane,3)&&Field<long>(pane,"_editingFixedId")==Positive&&
                Named<Button>(pane,"SaveHeaderButton").IsEnabled&&Named<Button>(pane,"FinishFixedButton").IsVisible,
                "explicit issued header edit loaded");
            Need(!Named<Button>(pane,"RemoveRowsButton").IsEnabled&&!Named<Button>(pane,"StockRowsButton").IsEnabled&&
                !Named<Button>(pane,"AddRowsButton").IsEnabled&&!Named<CheckBox>(pane,"FixedCheck").IsEnabled,
                "unsupported fixed composition or fixation command enabled");
            var scope=(SqlServerShipments.RowWriteScope?)pane.GetType().GetMethod("CaptureWholeShipmentScope",Members)!
                .Invoke(pane,[original]);
            Need(scope is {Rows.Count:3}&&scope.Shipment==original,"actual complete issued scope missing");
            var lines=before.Graph["shipment_lines"].Values.Where(row=>row[1].Equals(SqlWriteValue.From(Positive))).
                Select(row=>new[]{row[2],row[0],row[3],row[4],SqlWriteValue.From((long)SystemId),
                    SqlWriteValue.From((long)DocumentId),SqlWriteValue.From((long)ObjectId),SqlWriteValue.From("main")}).ToArray();
            var movementRows=before.Graph["movements"].Values.Where(row=>row[6].Equals(SqlWriteValue.From(Positive))).ToArray();
            var native=new SqlServerShipments.ShipmentRemovalWitness(before.PositiveHeader,lines,
                movementRows.Select(row=>new[]{row[1],row[0],row[2],row[4],row[3],row[5],row[7],row[8],row[9]}).ToArray(),[],[]);
            SqlServerShipments.RequireFixedHeaderWitnessShape(native,ObjectId,original);
            var baseline=Read(cs,Deployment,before.Cursor);
            Need(baseline.Journal.Length==0&&Digest(baseline)==Digest(before),"enter edit wrote native data");

            var desired=original with{Number="QA-FIXED-R",Date=new DateTime(2026,12,29),Recipient="QA issued recipient R",IssuedBy="QA issued by R"};
            Named<TextBox>(pane,"NumberBox").Text=desired.Number;
            Named<DatePicker>(pane,"DateBox").SelectedDate=desired.Date;
            Named<TextBox>(pane,"RecipientBox").Text=desired.Recipient;Named<TextBox>(pane,"IssuedByBox").Text=desired.IssuedBy;
            var save=Named<Button>(pane,"SaveHeaderButton");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,save));
            AwaitConfirmedReadback(pane,3,Positive,"Реквизиты сохранены.");
            var after=Read(cs,Deployment,before.Cursor);
            var expected=before.Graph.ToDictionary(table=>table.Key,table=>table.Value.ToDictionary(row=>row.Key,row=>row.Value.ToArray()));
            var expectedHeader=expected["shipments"][Positive];
            expectedHeader[2]=SqlWriteValue.From(desired.Number);expectedHeader[3]=SqlWriteValue.From(desired.Date);
            expectedHeader[4]=SqlWriteValue.From(desired.Recipient);expectedHeader[5]=SqlWriteValue.From(desired.IssuedBy);
            foreach(var movement in expected["movements"].Values.Where(row=>row[6].Equals(SqlWriteValue.From(Positive))))
            {
                movement[3]=SqlWriteValue.From(desired.Date);movement[5]=SqlWriteValue.From(SqlServerShipments.TitleOf(desired.Number));
                movement[7]=SqlWriteValue.From(desired.Recipient);
            }
            Need(after.Journal.Length==1&&after.Journal[0].Session==session&&Digest(after)==Digest(before with{Graph=expected})&&
                after.Lines[Positive].SequenceEqual(before.Lines[Positive])&&after.Shipments.Single(s=>s.Id==Positive)==desired,
                "fixed header/derived ledger changed retained native IDs, bits, ownership, or peer");
            var evidence=after.Journal.Single();
            var command=new SqlServerShipments.OwnedShipmentHeader(Deployment,before.Cursor,ObjectId,original,scope!,
                desired.Number,desired.Date,desired.Recipient,desired.IssuedBy,evidence.Operation,session,native);
            Need(evidence.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint)),
                "native durable fixed header/whole ledger request fingerprint mismatch");
            var receipt=SqlWriteReceiptCodec.Decode(evidence.Payload,command.Intent);
            var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
            Need(receipt.Changes.Count==4&&command.MatchesReadback(after.Shipments,session,result),"exact own fixed requisites receipt mismatch");

            var finish=Named<Button>(pane,"FinishFixedButton");
            Need(finish.IsVisible&&finish.IsEnabled&&Equals(finish.Content,"Готово"),"actual issued edit finish unavailable");
            finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,finish));
            Program.PumpUntil(()=>Ready(pane,3)&&Field<long>(pane,"_editingFixedId")==0&&
                !Named<Button>(pane,"SaveHeaderButton").IsEnabled&&Named<Button>(pane,"EditFixedButton").IsVisible,
                "actual fixed edit exit");
            var finished=Read(cs,Deployment,after.Cursor);
            Need(SameJournal(after,finished)&&Digest(after)==Digest(finished),"finish wrote or changed issued ledger");
            owner.Close();owner=null;reopened=Open(lease,after.Cursor);pane=Pane(reopened);
            Program.PumpUntil(()=>Ready(pane,3),"reopen issued header");
            Need(Named<TextBox>(pane,"NumberBox").Text==desired.Number&&Named<DatePicker>(pane,"DateBox").SelectedDate==desired.Date&&
                Named<TextBox>(pane,"RecipientBox").Text==desired.Recipient&&Named<TextBox>(pane,"IssuedByBox").Text==desired.IssuedBy&&
                Named<CheckBox>(pane,"FixedCheck").IsChecked==true&&!Named<Button>(pane,"SaveHeaderButton").IsEnabled&&
                Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines").SequenceEqual(before.Lines[Positive]),
                "reopen exact fixed header/composition differs");
            var terminal=Read(cs,Deployment,after.Cursor);
            Need(SameJournal(after,terminal)&&Digest(after)==Digest(terminal)&&!File.Exists(guardReport),
                "reopen changed issued native values or prohibited SQL called");
            Console.WriteLine($"PASS 778 issued WPF explicit edit/finish, four header fields and only three derived ledger columns, exact own receipt={evidence.Operation} J0->1; original lines/native movement IDs/qty bits/user/created_at/peer/stock/reopen preserved meta.rev blocks=0");
            Console.WriteLine($"OWNED_SHIPMENT_FIXED_HEADER exact native graph {Digest(terminal)}");
            return 0;
        }
        finally{reopened?.Close();owner?.Close();}
    }

    private static int RunCreate(ShipmentsWindow first,SqlWorkspaceStartupAdmission.OwnedStartupLease lease,
        Native before,string guardReport)
    {
        ShipmentsWindow? owner=first,staleWindow=null,reopened=null;
        try
        {
            var pane=Pane(first);var cs=lease.ConnectionString;
            var session=Field<Guid>(pane,"_scopedShipmentSession");
            Need(before.Shipments.Single(s=>s.Id==Peer).Number=="7"&&
                before.Shipments.Single(s=>s.Id==Positive) is {Number:"QA-POSITIVE",Recipient:"receiver",IssuedBy:"QA"},
                "exact native predecessor number and last header required");
            var state=new SqlServerShipments.CreateState("DOT QA Shipment 778 M",8,"receiver","QA");
            Button CreateButton(ShipmentsPane view)
            {
                var button=Named<Button>(view,"NewShipmentButton");
                Need(button.IsLoaded&&button.IsVisible&&button.IsEnabled&&Equals(button.Content,"Новая ведомость"),
                    "actual typed create button unavailable");
                return button;
            }
            staleWindow=Open(lease,before.Cursor);var peer=Pane(staleWindow);
            Program.PumpUntil(()=>Ready(peer,3),"second actual draft-list window");
            Need(Field<Guid>(peer,"_scopedShipmentSession")!=session&&
                Field<List<SqlServerShipments.ShipmentInfo>>(peer,"_shipments").SequenceEqual(before.Shipments),
                "second window did not capture exact old list");

            var create=CreateButton(pane);
            var day=DateTime.Today;
            create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,create));
            bool NewReady()=>Field<long>(pane,"_shipmentId") is var selected&&selected>Positive&&Ready(pane,0,selected);
            try{Program.PumpUntil(NewReady,"actual generated draft selection/readback");}
            catch(TimeoutException)
            {
                Console.Error.WriteLine($"OWNED_SHIPMENT_CREATE selected={Field<long>(pane,"_shipmentId")}"+
                    $" building={Field<bool>(pane,"_building")} busy={Field<bool>(pane,"_quantityBusy")}"+
                    $" reload={Field<bool>(pane,"_needsReloadAfterAttach")} pending={Field<object?>(pane,"_pendingScopedShipment") is not null}"+
                    $" receipt={Field<object?>(pane,"_shipmentReadback") is not null} footer={Named<TextBlock>(pane,"FooterText").Text}");
                throw;
            }
            var created=Field<long>(pane,"_shipmentId");
            AwaitConfirmedReadback(pane,0,created,"Ведомость создана.");
            var after=Read(cs,Deployment,before.Cursor,createdId:created);
            Need(after.Journal.Length==1&&after.Journal[0].Session==session&&after.GlobalSelected==2&&
                after.Lines[created].Length==0&&Digest(after,omitCreatedHeader:created)==Digest(before),
                "creation changed pre-existing native values or receipt count");
            var evidence=after.Journal.Single();
            var command=new SqlServerShipments.OwnedShipmentCreate(Deployment,before.Cursor,ObjectId,before.Shipments,state,
                evidence.Operation,session);
            Need(evidence.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint)),
                "native generated draft request fingerprint mismatch");

            SqlWriteReceipt ReadOwnGeneratedReceipt()
            {
                // Journal reconciliation is read-only. Never replay a create,
                // or infer the generated identity from the highest table ID.
                var result=Wait(Task.Run(()=>SqlWriteExecutor.ReconcileOwnedSchema32(cs,Deployment,command.Intent)),
                    "read own durable generated identity");
                Need(result.AlreadyRecorded&&SqlWriteReceipt.RequireConfirmed(session,command.Intent,result).GeneratedIdentity is null,
                    "exact journal-only result was not exercised");
                var hydrated=Wait(command.HydrateConfirmedAsync(cs,session,result),
                    "actual read-only owned generated artifact hydration");
                var receipt=SqlWriteReceipt.RequireConfirmed(session,command.Intent,hydrated);
                Need(receipt.Changes.Count==1&&hydrated.AlreadyRecorded&&receipt.GeneratedIdentity is not null&&
                    command.ConfirmedId(session,hydrated)==created&&command.MatchesReadback(after.Shipments,session,hydrated),
                    "generated receipt does not prove this exact draft selection");
                return receipt;
            }
            var generated=ReadOwnGeneratedReceipt().GeneratedIdentity!;
            var nativeHeader=after.Graph["shipments"][created];
            Need(DateTime.Today==day&&nativeHeader.Length==11&&nativeHeader[0].Equals(SqlWriteValue.From(created))&&
                nativeHeader[1].Equals(SqlWriteValue.From((long)ObjectId))&&nativeHeader[2].Equals(SqlWriteValue.From("8"))&&
                nativeHeader[3].Equals(SqlWriteValue.From(DateTime.SpecifyKind(day,DateTimeKind.Unspecified)))&&
                nativeHeader[4].Equals(SqlWriteValue.From("receiver"))&&nativeHeader[5].Equals(SqlWriteValue.From("QA"))&&
                nativeHeader[6].Equals(SqlWriteValue.From(""))&&nativeHeader[7].Equals(SqlWriteValue.From(false))&&
                nativeHeader[8].Value is null&&nativeHeader[9].Equals(SqlWriteValue.From(""))&&nativeHeader[10].Value is DateTime,
                "new native header/defaults differ");
            Need(Named<TextBox>(pane,"NumberBox").Text=="8"&&Named<TextBox>(pane,"RecipientBox").Text=="receiver"&&
                Named<TextBox>(pane,"IssuedByBox").Text=="QA"&&!Named<CheckBox>(pane,"FixedCheck").IsChecked.GetValueOrDefault()&&
                Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines").Count==0,
                "actual visible generated draft differs");

            // Only exercise the second real gesture if its displayed basis is
            // still precisely the first list. A background refresh must never
            // turn this stale-denial check into a legitimate second creation.
            Need(Ready(peer,3)&&Field<List<SqlServerShipments.ShipmentInfo>>(peer,"_shipments").SequenceEqual(before.Shipments),
                "second window no longer has the stale exact list; no second click");
            var staleCreate=CreateButton(peer);
            staleCreate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,staleCreate));
            const string conflict="Список ведомостей объекта изменился. Перечитайте данные.";
            Program.PumpUntil(()=>Ready(peer,3)&&Named<TextBlock>(peer,"FooterText").Text==conflict,
                "stale second draft-list creation refused");
            var denied=Read(cs,Deployment,after.Cursor,createdId:created);
            Need(SameJournal(after,denied)&&Digest(after)==Digest(denied),"stale create changed native values");
            var refresh=CostTabToolbarChecks.Walk<Button>(peer).Single(b=>Equals(b.Content,"Обновить"));
            Need(refresh.IsLoaded&&refresh.IsVisible&&refresh.IsEnabled,"actual refresh unavailable");
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,refresh));
            Program.PumpUntil(()=>Ready(peer,3)&&Field<List<SqlServerShipments.ShipmentInfo>>(peer,"_shipments").SequenceEqual(after.Shipments),
                "stale draft-list authoritative refresh");
            staleWindow.Close();staleWindow=null;owner.Close();owner=null;

            reopened=Open(lease,after.Cursor);pane=Pane(reopened);
            Program.PumpUntil(()=>Ready(pane,0,created),"reopen exact generated draft");
            Need(Named<TextBox>(pane,"NumberBox").Text=="8"&&Named<TextBox>(pane,"RecipientBox").Text=="receiver"&&
                Named<TextBox>(pane,"IssuedByBox").Text=="QA"&&
                Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines").Count==0,
                "reopen exact generated header/contents differ");
            var terminal=Read(cs,Deployment,after.Cursor,createdId:created);
            Need(SameJournal(after,terminal)&&Digest(after)==Digest(terminal)&&
                ReadOwnGeneratedReceipt().GeneratedIdentity!.SequenceEqual(generated)&&!File.Exists(guardReport),
                "reopen changed native values, generated receipt, or prohibited SQL called");
            Console.WriteLine($"PASS 778 actual WPF create draft={created} number=8, exact own generated-ID receipt={evidence.Operation} J0->1; stale second window refused, refresh/reopen/peer/stock unchanged meta.rev blocks=0");
            Console.WriteLine($"OWNED_SHIPMENT_CREATE exact native graph {Digest(terminal)}");
            return 0;
        }
        finally{reopened?.Close();staleWindow?.Close();owner?.Close();}
    }

    private static void CheckHeaderControls(ShipmentsPane pane,SqlServerShipments.ShipmentInfo expected)
    {
        Need(Ready(pane,3)&&Named<TextBox>(pane,"NumberBox").Text==expected.Number&&
            Named<DatePicker>(pane,"DateBox").SelectedDate?.Date==expected.Date.Date&&
            Named<TextBox>(pane,"RecipientBox").Text==expected.Recipient&&
            Named<TextBox>(pane,"IssuedByBox").Text==expected.IssuedBy&&
            Named<Button>(pane,"SaveHeaderButton") is {IsLoaded:true,IsVisible:true,IsEnabled:true}&&
            !Named<Button>(pane,"RemoveRowsButton").IsEnabled&&!Named<Button>(pane,"AddRowsButton").IsEnabled&&
            !Named<Button>(pane,"StockRowsButton").IsEnabled&&!Named<CheckBox>(pane,"FixedCheck").IsEnabled,
            "exact editable ordinary header and disabled unsupported commands required");
    }

    private static int RunHeader(ShipmentsWindow first,SqlWorkspaceStartupAdmission.OwnedStartupLease lease,
        Native before,string guardReport)
    {
        ShipmentsWindow? owner=first,staleWindow=null,reopened=null;
        try
        {
            var pane=Pane(first);var cs=lease.ConnectionString;
            var session=Field<Guid>(pane,"_scopedShipmentSession");
            var initial=before.Shipments.Single(s=>s.Id==Positive);
            CheckHeaderControls(pane,initial);
            // The complete native shipment row is id + the ten named preimage
            // values captured by Read; all other rows are compared byte-exact.
            Need(before.Graph["shipments"][Positive].Length==11,"native header shape changed");
            var expectedGraph=Digest(before,omitPositiveHeader:true);
            var prior=before;
            Native Save(string field,Action edit,SqlServerShipments.ShipmentInfo desired,int nativeIndex,SqlWriteValue nativeValue)
            {
                var original=prior.Shipments.Single(s=>s.Id==Positive);
                CheckHeaderControls(pane,original);
                edit();
                var save=Named<Button>(pane,"SaveHeaderButton");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,save));
                AwaitConfirmedReadback(pane,3,Positive,"Реквизиты сохранены.");
                CheckHeaderControls(pane,desired);
                var after=Read(cs,Deployment,prior.Cursor);
                var expectedHeader=prior.PositiveHeader.ToArray();expectedHeader[nativeIndex]=nativeValue;
                Need(after.PositiveHeader.SequenceEqual(expectedHeader)&&
                    after.Graph["shipments"][Positive].Length==11&&Digest(after,omitPositiveHeader:true)==expectedGraph&&
                    after.Lines[Positive].SequenceEqual(before.Lines[Positive])&&
                    after.GlobalSelected==2&&after.Journal.Length==prior.Journal.Length+1,
                    "header save changed other native values or receipt count");
                var newJournal=after.Journal.Where(a=>prior.Journal.All(b=>b.Operation!=a.Operation)).Single();
                Need(newJournal.Session==session&&prior.Journal.All(a=>after.Journal.Any(b=>a.Operation==b.Operation&&
                    a.Session==b.Session&&a.Hash.SequenceEqual(b.Hash)&&a.Payload.SequenceEqual(b.Payload))),
                    "earlier own receipts changed or new receipt not owned");
                var scope=new SqlServerShipments.RowWriteScope(ObjectId,original,Array.Empty<SqlServerShipments.RowWriteEvidence>());
                var command=new SqlServerShipments.OwnedShipmentHeader(Deployment,prior.Cursor,ObjectId,original,scope,
                    desired.Number,desired.Date,desired.Recipient,desired.IssuedBy,newJournal.Operation,session);
                Need(newJournal.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint)),
                    "native header journal request fingerprint mismatch");
                var receipt=SqlWriteReceiptCodec.Decode(newJournal.Payload,command.Intent);
                var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
                Need(receipt.Changes.Count==1&&command.MatchesReadback(after.Shipments,session,result)&&
                    after.Shipments.Single(s=>s.Id==Positive)==desired,"single-field receipt/readback mismatch");
                Console.WriteLine($"OWNED_SHIPMENT_HEADER field={field} exact receipt={newJournal.Operation} J{prior.Journal.Length}->{after.Journal.Length}");
                return after;
            }

            var desired=initial with{Number="QA-HEADER-N"};
            prior=Save("number",()=>Named<TextBox>(pane,"NumberBox").Text=desired.Number,desired,4,SqlWriteValue.From(desired.Number));
            desired=desired with{Date=new DateTime(2026,12,29)};
            prior=Save("date",()=>Named<DatePicker>(pane,"DateBox").SelectedDate=desired.Date,desired,5,SqlWriteValue.From(desired.Date));
            desired=desired with{Recipient="QA recipient new"};
            prior=Save("recipient",()=>Named<TextBox>(pane,"RecipientBox").Text=desired.Recipient,desired,6,SqlWriteValue.From(desired.Recipient));

            // Independent real window retains its exact old displayed header;
            // an unsaved draft blocks auto-refresh while the first window writes.
            staleWindow=Open(lease,prior.Cursor);var peer=Pane(staleWindow);
            Program.PumpUntil(()=>Ready(peer,3),"second actual header window");
            CheckHeaderControls(peer,desired);
            Need(Field<Guid>(peer,"_scopedShipmentSession")!=session,"second window must own a distinct session");
            Named<TextBox>(peer,"RecipientBox").Text="QA stale unsaved recipient";
            desired=desired with{IssuedBy="QA issued by new"};
            prior=Save("issued_by",()=>Named<TextBox>(pane,"IssuedByBox").Text=desired.IssuedBy,desired,7,SqlWriteValue.From(desired.IssuedBy));

            var staleSave=Named<Button>(peer,"SaveHeaderButton");
            staleSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,staleSave));
            const string conflict="Ведомость изменилась. Перечитайте данные.";
            Program.PumpUntil(()=>Ready(peer,3)&&Named<TextBlock>(peer,"FooterText").Text==conflict,
                "second stale header refused before write");
            Need(Named<TextBox>(peer,"RecipientBox").Text=="QA stale unsaved recipient",
                "conflict lost the user's unsaved draft before confirmation");
            var refused=Read(cs,Deployment,prior.Cursor);
            Need(SameJournal(prior,refused)&&Digest(refused)==Digest(prior),"stale save mutated native rows");
            var refresh=CostTabToolbarChecks.Walk<Button>(peer).Single(b=>Equals(b.Content,"Обновить"));
            Need(refresh.IsLoaded&&refresh.IsVisible&&refresh.IsEnabled,"actual refresh unavailable");
            ConfirmAction(staleWindow,()=>refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,refresh)),
                "Обновление","Отбросить несохранённые реквизиты?");
            Program.PumpUntil(()=>Ready(peer,3)&&Named<TextBox>(peer,"RecipientBox").Text==desired.Recipient,
                "explicit discard and authoritative header reload");
            CheckHeaderControls(peer,desired);
            var discarded=Read(cs,Deployment,prior.Cursor);
            Need(SameJournal(prior,discarded)&&Digest(discarded)==Digest(prior),"discard changed native rows");
            staleWindow.Close();staleWindow=null;owner.Close();owner=null;

            reopened=Open(lease,prior.Cursor);pane=Pane(reopened);
            Program.PumpUntil(()=>Ready(pane,3),"reopen confirmed header");
            CheckHeaderControls(pane,desired);
            Need(Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines")
                .SequenceEqual(before.Lines[Positive]),"reopen changed composition");
            var terminal=Read(cs,Deployment,prior.Cursor);
            Need(SameJournal(prior,terminal)&&Digest(terminal)==Digest(prior)&&!File.Exists(guardReport),
                "reopen changed native values or forbidden SQL called");
            Console.WriteLine("PASS 778 ordinary WPF header four independently saved fields J0->4; distinct stale window refused, explicit discard, exact own receipts/peer/stock/composition/reopen unchanged meta.rev blocks=0");
            Console.WriteLine($"OWNED_SHIPMENT_HEADER exact native graph {Digest(terminal)}");
            return 0;
        }
        finally{reopened?.Close();staleWindow?.Close();owner?.Close();}
    }

    // ShipmentPane.Ask uses the application's global StyledMessageBox alias.
    // The real confirmation is an owned WPF Window, not a Win32 #32770.
    // The modal dispatcher admits exactly one fresh own confirmation, whose
    // complete detail, title, explicit default No and actual Yes control are
    // checked before invoking its click. No native/global input fallback.
    internal static void ConfirmAction(Window owner,Action click,string title,string body,bool answerYes=true,bool deferred=false,bool warning=false,Action? beforeAnswer=null,
        Func<Window,bool>? expectedIntermediate=null)
    {
        Need(owner.IsLoaded&&owner.IsVisible&&PresentationSource.FromVisual(owner) is not null,
            "exact actual WPF owner not mounted");
        var before=Application.Current.Windows.Cast<Window>().ToHashSet();
        using var watchdog=new System.Threading.Timer(_=>Stop("own WPF removal confirmation timeout; no replay"),
            null,TimeSpan.FromSeconds(30),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        bool answered=false;
        timer.Tick+=(_,_) =>
        {
            try
            {
                var dialogs=Application.Current.Windows.Cast<Window>().Where(w=>!before.Contains(w)&&w.IsLoaded&&w.IsVisible).ToArray();
                if(dialogs.Length==0)return;
                Need(dialogs.Length==1,"ambiguous fresh WPF modal; no answer sent");
                var dialog=dialogs[0];
                // A caller may explicitly identify its one actual movement
                // editor before the later confirmation. All other windows
                // still fail closed, and no choice is invoked in the editor.
                if(expectedIntermediate?.Invoke(dialog)==true)return;
                var texts=CostTabToolbarChecks.Walk<TextBlock>(dialog).Where(t=>t.IsVisible).Select(t=>t.Text).ToArray();
                var buttons=CostTabToolbarChecks.Walk<Button>(dialog).Where(b=>b.IsVisible&&b.IsLoaded).ToArray();
                var titleMatch=dialog.Title==title&&texts.Contains(title,StringComparer.Ordinal);
                var bodyMatch=texts.Contains(body,StringComparer.Ordinal);
                var ownerMatch=ReferenceEquals(dialog.Owner,owner)&&dialog.GetType()==typeof(Window);
                Console.WriteLine($"OWNED_SHIPMENT_CONFIRM observed WPF window owner={ownerMatch} title={titleMatch} detail={bodyMatch} visible_choices={buttons.Length}");
                Need(ownerMatch&&titleMatch&&bodyMatch&&buttons.Length==(warning?1:2),"unexpected WPF confirmation, no answer sent");
                if(warning)
                {
                    var ok=buttons.Single(b=>Equals(b.Content,"ОК"));
                    Need(ok.IsEnabled,"exact one-OK refusal required; no answer sent");
                    timer.Stop();answered=true;
                    Console.WriteLine("OWNED_SHIPMENT_CONFIRM exact owned refusal; actual OK invoked");
                    ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,ok));return;
                }
                var no=buttons.Single(b=>Equals(b.Content,"Нет"));
                var yes=buttons.Single(b=>Equals(b.Content,"Да"));
                Need(no.IsEnabled&&yes.IsEnabled&&no.IsDefault&&!yes.IsDefault,"exact default-No confirmation required; no answer sent");
                timer.Stop();answered=true;
                beforeAnswer?.Invoke();
                Console.WriteLine($"OWNED_SHIPMENT_CONFIRM exact owned WPF default No; actual {(answerYes ? "Yes" : "No")} invoked");
                var answer=answerYes?yes:no;answer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,answer));
            }
            catch(Exception ex)
            {
                timer.Stop();Console.Error.WriteLine(ex);Stop("unexpected own WPF modal; no replay");
            }
        };
        timer.Start();
        try{click();if(deferred)Program.PumpUntil(()=>answered,"exact deferred own confirmation");}
        finally{timer.Stop();}
        Need(answered,"actual owned WPF confirmation not answered");
    }
    private static void Stop(string reason){Console.Error.WriteLine(reason);Console.Error.Flush();Environment.Exit(3);}
}

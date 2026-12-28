using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A1981: one actual protected draft-row removal, with an independent stale
// preparation refusal and exact native receipt / survivor reconciliation.
// A consumed fixture is never retried, including after unknown COMMIT.
internal static class RuntimeOwnedShipmentRemovalChecks
{
    private sealed record Fixture(string Root,string Database,string Deployment,Guid DatabaseId,Guid Epoch,bool FullDelete)
    {
        internal string Manifest=>Path.Combine(Root,"approved-target.json");
        internal string Attempt=>Path.Combine(Root,"wpf-attempt.json");
    }
    private const string Server="WIN-03810OJ4GLM";
    private static readonly Fixture RemovalFixture=new(
        @"D:\GMC-S01-Dot-Cache-20261226\shipment-draft-removal-fixture-2812d",
        "GmcSmetaPilot_Test_Dot_ShipmentDraftRemoval_20261228D","9a699be634db485ab0de76328be8194a",
        Guid.Parse("6e47e486-b8cc-454f-a3ce-379b6cd72da8"),Guid.Parse("5decdd86-e6d8-4ede-9e16-195ffe838fb3"),false);
    private static readonly Fixture DeleteFixture=new(
        @"D:\GMC-S01-Dot-Cache-20261226\shipment-full-delete-fixture-2812d",
        "GmcSmetaPilot_Test_Dot_ShipmentFullDelete_20261228E","58785a5ad788411484c93ad20e95372d",
        Guid.Parse("75de58b3-cd2c-4a84-91ad-5fae955b63fb"),Guid.Parse("ef7057f6-cb0d-46a4-82c3-7d78f2fb1021"),true);
    private static Fixture fixture=RemovalFixture;
    private static string Root=>fixture.Root;
    private static string Database=>fixture.Database;
    private static string Deployment=>fixture.Deployment;
    private static Guid DatabaseId=>fixture.DatabaseId;
    private static Guid Epoch=>fixture.Epoch;
    private static bool FullDelete=>fixture.FullDelete;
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
        if(!FullDelete)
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
    private static Native Read(string cs,string nonce,SqlWriteFeedCursor floor,bool deleted=false)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,floor);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(kinds.Contains(SqlServerShipments.OwnedShipmentDelete.FixtureKind)&&
            kinds.Contains(SqlServerShipments.OwnedShipmentHeader.FixtureKind)&&
            (FullDelete?!kinds.Contains(SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind):
                kinds.Contains(SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind)&&SqlShipmentDraftRemovalRanges.ReviewedShape(conn,tx)),
            "native capability differs from exact fixture mode");
        var shipments=SqlServerShipments.ShipmentsOf(conn,ObjectId,transaction:tx).ToArray();
        Need(shipments.Select(s=>s.Id).SequenceEqual(deleted?new[]{Peer,Stale}:new[]{Peer,Stale,Positive})&&shipments.All(s=>!s.Fixed),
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
            SELECT m.* FROM dbo.movements m JOIN dbo.positions p ON p.id=m.position_id
                WHERE p.system_id=@sys ORDER BY m.id;
            SELECT object_id,CONVERT(bit,fixed),fixed_at,fixed_by,number,[date],recipient,issued_by,note,created_at
                FROM dbo.shipments WHERE id=@positive;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations ORDER BY operation_id;
            SELECT COUNT(*) FROM dbo.shipment_lines WHERE id IN (@lineA,@lineB) OR (@full=1 AND id=@lineC);
            """,conn,tx);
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

    private static string Digest(Native native,bool omitSelected=false)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        foreach(var (table,rows) in native.Graph)
        {
            SqlWriteBinaryCodec.Text(writer,table);
            var expected=rows.Where(pair=>!omitSelected||
                    !(table=="shipment_lines"&&((pair.Key is LineA or LineB)||FullDelete&&pair.Key==LineC))&&
                    !(FullDelete&&table=="shipments"&&pair.Key==Positive))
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
            new[]{PositionA,PositionB,PositionC,PositionD})&&n.Graph["movements"].Count==4&&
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
    private static ShipmentsWindow Open(SqlWorkspaceStartupAdmission.OwnedStartupLease lease,SqlWriteFeedCursor cursor)
    {
        var view=new ShipmentsWindow(lease.ConnectionString,ObjectId,FullDelete?"DOT QA Shipment 1977 E":"DOT QA Shipment 1981 D",()=>false,lease.Nonce,
            ()=>SqlRuntimeAdmission.Active&&lease.Objects.Any(o=>o.Id==ObjectId&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="main"&&!d.IsKpArchived),
            cursor,()=>lease.Cursor)
        {WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1366,Height=820};
        view.Show();return view;
    }
    private static ShipmentsPane Pane(ShipmentsWindow window)=>
        Named<ContentControl>(window,"InlinePaneHost").Content as ShipmentsPane??throw new InvalidOperationException("actual issuance pane missing");

    internal static int Run(string manifest)
    {
        Application? app=null;ShipmentsWindow? window=null;
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            fixture=new[]{RemovalFixture,DeleteFixture}.SingleOrDefault(f=>f.Manifest==Path.GetFullPath(manifest))
                ??throw new InvalidOperationException("Unknown exact shipment fixture manifest.");
            var cs=ExactConnection(manifest);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,
                timeout.Token),"exact admitted runtime");
            Need(lease.Nonce==Deployment&&lease.Cursor.ProtocolEpoch==Epoch&&lease.Objects.Any(o=>o.Id==ObjectId&&!o.Archived)&&
                lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="main"&&!d.IsStage&&!d.StageRest&&!d.IsKpArchived),
                "exact active synthetic document owner not admitted");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);
            var before=Read(cs,Deployment,lease.Cursor);CheckBaseline(before);
            using(var marker=new FileStream(Attempt,FileMode.CreateNew,FileAccess.Write))
                JsonSerializer.Serialize(marker,new{Database,DatabaseId,Deployment,Epoch,ObjectId,Positive,StartedUtc=DateTime.UtcNow});
            StalePreparation(cs,Deployment,before);

            var profile=Path.Combine(Root,"private-profile");Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=Open(lease,before.Cursor);
            var pane=Pane(window);
            Program.PumpUntil(()=>Ready(pane,3),"actual admitted draft opening");
            Need(Ready(pane,3),"draft window did not settle");
            var displayed=Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines");
            Need(displayed.SequenceEqual(before.Lines[Positive]),"published native evidence differs from baseline");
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
                Program.PumpUntil(()=>Ready(pane,2,Stale),"full draft deletion readback");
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
                Program.PumpUntil(()=>Ready(pane,1),"actual removal returned to confirmed readback");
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

    // Only the exact native MessageBox created by this actual button, on
    // this isolated desktop, same process and HWND owner, is answered.
    private static void ConfirmAction(Window owner,Action click,string title,string body)
    {
        var ownerHandle=new WindowInteropHelper(owner).Handle;
        var thread=GetWindowThreadProcessId(ownerHandle,out var process);
        Need(ownerHandle!=0&&thread!=0&&process==(uint)Environment.ProcessId,"exact native window owner unavailable");
        using var cancel=new CancellationTokenSource();
        var watcher=Task.Run(()=>
        {
            var watch=Stopwatch.StartNew();
            while(!cancel.IsCancellationRequested)
            {
                var dialogs=new HashSet<nint>();
                EnumThreadWindows(thread,(h,_)=>ObjectCandidate(h),0);
                bool ObjectCandidate(nint h)
                {
                    GetWindowThreadProcessId(h,out var pid);
                    if(pid==(uint)Environment.ProcessId&&IsWindowVisible(h)&&GetWindow(h,4)==ownerHandle&&
                        Class(h)=="#32770"&&Text(h)==title)dialogs.Add(h);
                    return true;
                }
                if(dialogs.Count>1)Stop("ambiguous own removal dialog");
                if(dialogs.Count==1)
                {
                    var dialog=dialogs.Single();var texts=new List<string>();
                    EnumChildWindows(dialog,(h,_)=>{if(IsWindowVisible(h)&&Class(h)=="Static")texts.Add(Text(h).Replace("\r\n","\n"));return true;},0);
                    var yes=GetDlgItem(dialog,6);var no=GetDlgItem(dialog,7);
                    if(!texts.Contains(body,StringComparer.Ordinal)||yes==0||no==0||Class(yes)!="Button"||Class(no)!="Button"||
                        !IsWindowVisible(yes)||!IsWindowVisible(no)||!IsWindowEnabled(yes)||!IsWindowEnabled(no))
                        Stop("native confirmation text/button mismatch; no answer sent");
                    if(!PostMessage(dialog,0x111,6,yes))Stop("native exact Yes response not delivered");
                    return true;
                }
                if(watch.Elapsed>TimeSpan.FromSeconds(20))Stop("own removal dialog never appeared; no replay");
                Thread.Sleep(20);
            }
            return false;
        });
        try{click();}
        finally{cancel.Cancel();}
        Need(watcher.GetAwaiter().GetResult(),"native exact confirmation not answered");
    }
    private static void Stop(string reason){Console.Error.WriteLine(reason);Console.Error.Flush();Environment.Exit(3);}
    private static string Text(nint h){var b=new StringBuilder(1024);GetWindowText(h,b,b.Capacity);return b.ToString();}
    private static string Class(nint h){var b=new StringBuilder(128);GetClassName(h,b,b.Capacity);return b.ToString();}
    private delegate bool EnumCallback(nint h,nint p);
    [DllImport("user32.dll")]private static extern bool EnumThreadWindows(uint id,EnumCallback callback,nint p);
    [DllImport("user32.dll")]private static extern bool EnumChildWindows(nint h,EnumCallback callback,nint p);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint h,out uint id);
    [DllImport("user32.dll")]private static extern nint GetWindow(nint h,uint cmd);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")]private static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")]private static extern nint GetDlgItem(nint h,int id);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetWindowText(nint h,StringBuilder b,int max);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(nint h,StringBuilder b,int max);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern bool PostMessage(nint h,uint msg,nint w,nint l);
}

using System.Data;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeOwnedShipmentRemovalChecks
{
    // One restored, GUID-pinned preinstall copy. Installation generates the nonce
    // and epoch; read its status, then verify both against the actual native lease.
    private const string AddRoot=@"D:\GMC-S01-Dot-Cache-20261226\shipment-draft-add-fixture-2912b";
    private const string AddDatabase="GmcSmetaPilot_Test_Dot_ShipmentDraftAdd_20261229B";
    private static readonly Guid AddDatabaseId=Guid.Parse("b4098a5b-dccb-4d75-b4f6-59ecb8e1d456");
    private static Fixture AddFixtureFromEvidence(string manifest)
    {
        var path=Path.GetFullPath(manifest);
        if(path==Path.Combine(DraftQtyRoot,"approved-target.json"))return DraftQuantityFixtureFromEvidence(path);
        if(path==Path.Combine(StockFilteredRoot,"approved-target.json")||path==Path.Combine(AllFilteredRoot,"approved-target.json"))
            return FilteredFixtureFromEvidence(path);
        Need(path==Path.Combine(AddRoot,"approved-target.json"),"unknown Add manifest");
        using var e=JsonDocument.Parse(File.ReadAllText(Path.Combine(AddRoot,"runtime-evidence","installation-status.json")));
        using var a=JsonDocument.Parse(File.ReadAllText(Path.Combine(AddRoot,"activation-add.log")));
        var status=e.RootElement;var opt=a.RootElement;
        var nonce=status.GetProperty("Deployment").GetString()!;
        var epoch=status.GetProperty("Epoch").GetGuid();
        Need(status.GetProperty("DatabaseGuid").GetGuid()==AddDatabaseId&&status.GetProperty("Database").GetString()==AddDatabase&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&epoch!=Guid.Empty&&
            opt.GetProperty("Status").GetString()=="ADAPTER_ENABLED"&&opt.GetProperty("Operation").GetString()=="--enable-shipment-draft-add"&&
            opt.GetProperty("Database").GetString()==AddDatabase&&opt.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean(),
            "Add installation/opt-in evidence mismatch");
        return new(AddRoot,AddDatabase,nonce,AddDatabaseId,epoch,false);
    }

    private static void CheckAddBaseline(Native n)
    {
        Need(n.Journal.Length==0&&n.GlobalSelected==0&&n.Graph["positions"].Keys.SequenceEqual(
            new[]{PositionA,PositionB,PositionC,PositionD})&&n.Graph["movements"].Count==6&&new long[]{4,5,6,7}.All(n.Graph["movements"].ContainsKey)&&n.Graph["shipment_lines"].Count==5&&
            n.Lines[Positive] is [var c]&&c.LineId==LineC&&c.PositionId==PositionC&&
            c.Note=="survivor "&&c.QuantityBits==BitConverter.DoubleToInt64Bits(0.10000000000000002d)&&
            n.Lines[Peer].Select(x=>x.LineId).SequenceEqual(new long[]{1,2})&&
            n.Lines[Stale].Select(x=>x.LineId).SequenceEqual(new long[]{StaleLine,4})&&
            n.Lines[Stale][0].PositionId==PositionA&&n.Lines[Stale][0].QuantityBits==BitConverter.DoubleToInt64Bits(2.75)&&
            n.Shipments.Single(s=>s.Id==Positive) is {Number:"QA-POSITIVE",Fixed:false,Lines:1},
            "exact three-draft, four-stock-movement H copy required; do not retry");
    }

    private static ShipmentPreviewRow[] SelectAddRows(ShipmentsPane pane,params long[] ids)
    {
        var grid=Named<DataGrid>(pane,"LinesGrid");
        var rows=grid.Items.OfType<ShipmentPreviewRow>().Where(r=>ids.Contains(r.PositionId)).ToArray();
        Need(rows.Length==ids.Length&&GridSelectionScope.SelectRows(grid,rows)&&
            GridSelectionScope.Rows(grid).OfType<ShipmentPreviewRow>().Select(r=>r.PositionId).Order()
                .SequenceEqual(ids.Order()),"exact WPF selected materials");
        return rows;
    }
    private static SqlServerShipments.RowWriteEvidence[] AbsentEvidence(ShipmentPreviewRow[] rows)
    {
        Need(rows.All(r=>!r.InShipment&&r.WriteEvidence is {Line:null}),"expected absent visible candidate rows");
        return rows.Select(r=>r.WriteEvidence!).ToArray();
    }
    private static Journal NewJournal(Native old,Native after,Guid session)
    {
        Need(after.Journal.Length==old.Journal.Length+1&&old.Journal.All(a=>after.Journal.Any(b=>
            a.Operation==b.Operation&&a.Session==b.Session&&a.Hash.SequenceEqual(b.Hash)&&a.Payload.SequenceEqual(b.Payload))),
            "unexpected new receipt or prior receipt changed");
        var row=after.Journal.Single(a=>old.Journal.All(b=>a.Operation!=b.Operation));
        Need(row.Session==session,"different receipt owner");
        return row;
    }
    private static SqlWriteExecutionResult ConfirmNative(Journal evidence,SqlWriteIntent intent)
    {
        Need(evidence.Operation==intent.OperationId&&evidence.Session==intent.ClientSessionId&&
            evidence.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),"wrong durable request");
        return new(SqlWriteExecutionState.ConfirmedApplied,SqlWriteReceiptCodec.Decode(evidence.Payload,intent));
    }

    // Only the read-only Prepare probes are synthesized for the fixed edge.
    // No posted document is fabricated; real disabled controls are checked for empty/mixed selection.
    private static Native StaleDraftAdd(ShipmentsPane pane,SqlWorkspaceStartupAdmission.OwnedStartupLease lease,Native initial)
    {
        var cs=lease.ConnectionString;
        var drafts=Named<ListBox>(pane,"ShipmentCombo");
        drafts.SelectedIndex=Array.FindIndex(initial.Shipments,s=>s.Id==Stale);
        Program.PumpUntil(()=>Ready(pane,2,Stale),"actual stale draft open");
        var displayed=Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines");
        Need(displayed.SequenceEqual(initial.Lines[Stale]),"stale source window did not publish exact original");
        var selected=AbsentEvidence(SelectAddRows(pane,PositionB,PositionD));
        var old=initial.Shipments.Single(s=>s.Id==Stale);
        var owner=Field<Guid>(pane,"_scopedShipmentSession");var peer=Guid.NewGuid();
        Need(owner!=peer,"distinct writer sessions required");
        try
        {
            _=Wait(SqlServerShipments.PrepareOwnedShipmentAddRowsAsync(cs,Deployment,ObjectId,initial.Cursor,
                old with{Fixed=true},displayed,selected,Guid.NewGuid(),owner),"fixed prepare must refuse");
            throw new InvalidOperationException("Fixed header probe admitted!");
        }
        catch(SqlWriteDependencyException ex) when(ex.Message=="The selected draft or its material/stock evidence changed. Refresh the shipment."){}
        var prepared=Wait(SqlServerShipments.PrepareOwnedShipmentAddRowsAsync(cs,Deployment,ObjectId,initial.Cursor,
            old,displayed,selected,Guid.NewGuid(),owner),"prepare B/D before distinct peer write");
        var command=Wait(SqlServerShipments.PrepareOwnedShipmentRemoveRowsAsync(cs,Deployment,ObjectId,initial.Cursor,
            old,displayed,[PositionA],Guid.NewGuid(),peer),"peer remove A");
        var run=Wait(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(command.Intent,command))),
            "peer remove once");
        _=SqlWriteReceipt.RequireConfirmed(peer,command.Intent,run);
        var after=Read(cs,Deployment,initial.Cursor);
        var native=ConfirmNative(NewJournal(initial,after,peer),command.Intent);
        Need(command.MatchesReadback(after.Shipments,after.Lines[Stale],peer,native)&&
            Digest(after)==Digest(initial,omitLineIds:new HashSet<long>{StaleLine}),"J1 peer removal touched another native value");
        var refused=Wait(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(prepared.Intent,prepared))),
            "stale B/D actual executor exactly once");
        Need(refused.State==SqlWriteExecutionState.Rejected&&
            SqlWriteReceipt.IsConfirmedNonApplication(owner,prepared.Intent,refused,journalOnly:false),
            "stale Add was not conclusively refused; never replay");
        var final=Read(cs,Deployment,after.Cursor);
        Need(SameJournal(after,final)&&Digest(after)==Digest(final)&&!final.Graph["shipment_lines"].ContainsKey(StaleLine),
            "stale Add changed native rows/journal");
        Console.WriteLine("DRAFT_ADD fixed prepare refused; peer removal A J1; stale selected B/D conclusively refused, J1 unchanged");
        return final;
    }

    private static long[] ReadGenerated(string cs,SqlWriteIntent intent,bool expectPresent,int expectedCount=2)
    {
        Need(expectedCount is 2 or 3 && intent.Changes.Count==expectedCount,"exact fixture generated identity count required");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,Deployment);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,Deployment);
        var payload=SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(intent),SqlWriteGeneratedIds.PayloadBytes(expectedCount),default)
            ??throw new InvalidDataException("missing exact generated shipment line IDs");
        var ids=SqlWriteGeneratedIds.Decode(payload,intent,Deployment,expectedCount);
        Need(ids.Length==expectedCount&&ids.Distinct().Count()==expectedCount&&ids.All(id=>id>LineC),"unexpected generated IDs");
        var parameters=Enumerable.Range(0,expectedCount).Select(i=>$"@id{i}").ToArray();
        using var check=new SqlCommand($"SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE id IN ({string.Join(',',parameters)})",conn,tx);
        for(var i=0;i<ids.Length;i++)check.Parameters.Add(parameters[i],SqlDbType.BigInt).Value=ids[i];
        Need(Convert.ToInt64(check.ExecuteScalar())==(expectPresent?expectedCount:0),"global generated line presence mismatch");
        tx.Commit();return ids;
    }

    private static int RunAddition(ShipmentsWindow first,SqlWorkspaceStartupAdmission.OwnedStartupLease lease,
        Native initial,string guardReport)
    {
        var cs=lease.ConnectionString;ShipmentsWindow? owner=first;
        try
        {
            var pane=Pane(first);Program.PumpUntil(()=>Ready(pane,1),"actual positive opening");
            var add=Named<Button>(pane,"AddRowsButton");
            Need(add.IsVisible&&add.IsLoaded&&Equals(add.Content,"Весь остаток"),"scoped Add button not mounted");
            Named<DataGrid>(pane,"LinesGrid").UnselectAllCells();
            Need(GridSelectionScope.Rows(Named<DataGrid>(pane,"LinesGrid")).Length==0&&add.IsEnabled,
                "bounded whole remainder route should be offered, but this test uses only explicit selection");
            _=SelectAddRows(pane,PositionA,PositionC);
            Need(!add.IsEnabled&&!Named<Button>(pane,"StockRowsButton").IsEnabled&&!Named<CheckBox>(pane,"FixedCheck").IsEnabled,
                "mixed selection or unrestricted actions admitted");
            var invalid=Read(cs,Deployment,initial.Cursor);
            Need(SameJournal(initial,invalid)&&Digest(initial)==Digest(invalid),"invalid selections mutated native rows");
            var before=StaleDraftAdd(pane,lease,invalid);
            owner.Close();owner=null;

            owner=Open(lease,before.Cursor);pane=Pane(owner);Program.PumpUntil(()=>Ready(pane,1),"positive draft after peer write");
            var original=before.Shipments.Single(s=>s.Id==Positive);
            var originalLines=Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines");
            Need(originalLines.SequenceEqual(before.Lines[Positive]),"positive draft native evidence mismatch");
            var session=Field<Guid>(pane,"_scopedShipmentSession");
            var selected=AbsentEvidence(SelectAddRows(pane,PositionA,PositionD));
            void SelectedAddReady(string phase)
            {
                var button=Named<Button>(pane,"AddRowsButton");
                var projection=Field<object>(pane,"_objectSnapshot");
                var selectedRows=GridSelectionScope.Rows(Named<DataGrid>(pane,"LinesGrid")).OfType<ShipmentPreviewRow>().ToArray();
                var ready=projection.GetType().GetProperty("DraftAdditionRangesReady",Members)?.GetValue(projection);
                var canStart=pane.GetType().GetProperty("CanStartScopedWrite",Members)?.GetValue(pane);
                var headerDirty=pane.GetType().GetMethod("HasHeaderDraft",Members)?.Invoke(pane,null);
                Console.WriteLine($"DRAFT_ADD {phase}: add_visible={button.IsVisible} add_enabled={button.IsEnabled}"+
                    $" remove_enabled={Named<Button>(pane,"RemoveRowsButton").IsEnabled} ranges={ready} can_start={canStart} header_dirty={headerDirty}"+
                    $" building={Field<bool>(pane,"_building")} busy={Field<bool>(pane,"_quantityBusy")}"+
                    $" pending={Field<object?>(pane,"_pendingScopedShipment") is not null} selected={string.Join(",",selectedRows.Select(r=>r.PositionId))}");
                Need(button.IsVisible&&button.IsEnabled&&selectedRows.Length==2&&
                    selectedRows.All(r=>!r.InShipment&&r.WriteEvidence?.Line is null)&&
                    selectedRows.Select(r=>r.PositionId).Order().SequenceEqual(new[]{PositionA,PositionD}),
                    "actual selected-only Add not enabled for exact two absent positions");
            }
            SelectedAddReady("before independent prepare");
            // Removal was already admitted by draft capability independent of
            // selection. Its actual handler (not its button state) guards
            // absent A/D. This is not permission to remove anything.
            var oldRemove=Named<Button>(pane,"RemoveRowsButton");
            Need(oldRemove.IsVisible&&oldRemove.IsEnabled,"existing removal capability missing");
            oldRemove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,oldRemove));
            var invalidRemove=Read(cs,Deployment,before.Cursor);
            Need(Ready(pane,1)&&SameJournal(before,invalidRemove)&&Digest(before)==Digest(invalidRemove),
                "invalid selected removal mutated native rows");

            var proof=Wait(SqlServerShipments.PrepareOwnedShipmentAddRowsAsync(cs,Deployment,ObjectId,before.Cursor,
                original,originalLines,selected,Guid.NewGuid(),session),"snapshot-only expected native Add intent").Intent;
            add=Named<Button>(pane,"AddRowsButton");
            SelectedAddReady("after independent prepare");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,add));
            AwaitConfirmedReadback(pane,3,Positive,"Добавлено 2 строк, количества сохранены.");
            var after=Read(cs,Deployment,before.Cursor);var j2=NewJournal(before,after,session);
            var intent=new SqlWriteIntent(j2.Operation,session,proof.Kind,proof.Changes,proof.Expectations,proof.AtomicGroupId,proof.ProtocolEpoch);
            var j2Result=ConfirmNative(j2,intent);
            Need(SqlWriteReceipt.RequireConfirmed(session,intent,j2Result).Changes.Count==2,"two own Add changes required");
            var ids=ReadGenerated(cs,intent,expectPresent:true);
            var added=after.Lines[Positive];
            Need(added.Length==3&&added.Single(x=>x.LineId==LineC)==before.Lines[Positive].Single()&&
                added.Any(x=>x.LineId==ids[0]&&x.PositionId==PositionA&&x.QuantityBits==BitConverter.DoubleToInt64Bits(10d)&&x.Note=="")&&
                added.Any(x=>x.LineId==ids[1]&&x.PositionId==PositionD&&x.QuantityBits==BitConverter.DoubleToInt64Bits(13d)&&x.Note=="")&&
                Digest(after,omitLineIds:ids.ToHashSet())==Digest(before),"addition generated membership/amount/stock/native postimage mismatch");
            Need(Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines").SequenceEqual(added),
                "WPF did not publish the exact committed A/D and original C");

            _=SelectAddRows(pane,PositionA,PositionD);
            var remove=Named<Button>(pane,"RemoveRowsButton");
            Need(!add.IsEnabled&&remove.IsVisible&&remove.IsEnabled,"expected actual explicit removal only");
            ConfirmAction(owner,()=>remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,remove)),
                    "Удаление строк","Убрать 2 поз. из ведомости Ведомость № QA-POSITIVE?\nСмета и складские движения не изменятся.");
            AwaitConfirmedReadback(pane,1,Positive,"Убрано 2 строк одной транзакцией.");
            var terminal=Read(cs,Deployment,after.Cursor);var j3=NewJournal(after,terminal,session);
            var prior=after.Shipments.Single(s=>s.Id==Positive);
            var inverse=new SqlServerShipments.OwnedShipmentRemoveRows(Deployment,after.Cursor,ObjectId,prior,
                SqlServerShipments.CaptureDisplayedShipmentLines(prior,added),[PositionA,PositionD],after.PositiveHeader,j3.Operation,session);
            var confirmed=ConfirmNative(j3,inverse.Intent);
            Need(inverse.MatchesReadback(terminal.Shipments,terminal.Lines[Positive],session,confirmed)&&Digest(terminal)==Digest(before)&&
                ReadGenerated(cs,intent,expectPresent:false).SequenceEqual(ids),"explicit own removal did not restore exact draft/stock");
            owner.Close();owner=null;owner=Open(lease,terminal.Cursor);pane=Pane(owner);
            Program.PumpUntil(()=>Ready(pane,1),"reopen final sole C survivor");
            Need(Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines").SequenceEqual(before.Lines[Positive]),
                "reopen WPF did not match original C");
            var reopened=Read(cs,Deployment,terminal.Cursor);
            Need(SameJournal(terminal,reopened)&&Digest(reopened)==Digest(before)&&!File.Exists(guardReport),
                "reopen changed graph or forbidden SQL called");
            Console.WriteLine($"PASS R34 WPF selected-only Add A/D 10,13 line IDs {ids[0]},{ids[1]}, J2={j2.Operation}; explicit own Remove J3={j3.Operation}; C/peer/native movements preserved; reopen/meta.rev0. No automatic Undo, all-filtered acceptance or Fix claimed.");
            return 0;
        }
        finally{owner?.Close();}
    }
}

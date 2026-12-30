using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeOwnedShipmentRemovalChecks
{
    // New H preinstall restore: no seed mutations and no reused shipment DB.
    private const string DraftQtyRoot=@"D:\GMC-S01-Dot-Cache-20261226\shipment-draft-qty-fixture-3012d";
    private const string DraftQtyDatabase="GmcSmetaPilot_Test_Dot_ShipmentDraftQty_20261230D";
    private static readonly Guid DraftQtyDatabaseId=Guid.Parse("59426459-90a1-43cd-a0ff-109cfebc9464");
    private static Fixture DraftQuantityFixtureFromEvidence(string manifest)
    {
        using var target=JsonDocument.Parse(File.ReadAllText(manifest));
        using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(DraftQtyRoot,"runtime-evidence","installation-status.json")));
        using var add=JsonDocument.Parse(File.ReadAllText(Path.Combine(DraftQtyRoot,"activation-add.log")));
        using var quantity=JsonDocument.Parse(File.ReadAllText(Path.Combine(DraftQtyRoot,"activation-qty.log")));
        var t=target.RootElement;var i=installed.RootElement;var a=add.RootElement;var q=quantity.RootElement;
        var nonce=i.GetProperty("Deployment").GetString()!;var epoch=i.GetProperty("Epoch").GetGuid();
        Need(t.GetProperty("DatabaseGuid").GetGuid()==DraftQtyDatabaseId&&t.GetProperty("Database").GetString()==DraftQtyDatabase&&
            t.GetProperty("Server").GetString()==Server&&i.GetProperty("DatabaseGuid").GetGuid()==DraftQtyDatabaseId&&
            i.GetProperty("Database").GetString()==DraftQtyDatabase&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&epoch!=Guid.Empty&&
            a.GetProperty("Status").GetString()=="ADAPTER_ENABLED"&&a.GetProperty("Operation").GetString()=="--enable-shipment-draft-add"&&
            a.GetProperty("Database").GetString()==DraftQtyDatabase&&a.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean()&&
            a.GetProperty("GeneratedIdentitySlotVerifiedBeforeCommit").GetBoolean()&&
            q.GetProperty("Status").GetString()=="ADAPTER_ENABLED"&&q.GetProperty("Operation").GetString()=="--enable-shipment-draft-qty"&&
            q.GetProperty("Database").GetString()==DraftQtyDatabase&&q.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean(),
            "exact D quantity opt-in evidence mismatch");
        return new(DraftQtyRoot,DraftQtyDatabase,nonce,DraftQtyDatabaseId,epoch,false);
    }

    private static void CheckDraftQuantityBaseline(Native n)
    {
        Need(n.Journal.Length==0&&n.GlobalSelected==2&&n.Graph["positions"].Keys.SequenceEqual(new[]{PositionA,PositionB,PositionC,PositionD})&&
            n.Graph["movements"].Count==6&&n.Graph["shipment_lines"].Count==7&&
            n.Shipments.Single(s=>s.Id==Positive) is {Fixed:false,Lines:3,Number:"QA-POSITIVE"}&&
            n.Lines[Positive].Select(l=>l.LineId).SequenceEqual(new[]{LineA,LineB,LineC})&&
            n.Lines[Positive].Select(l=>l.PositionId).SequenceEqual(new[]{PositionA,PositionB,PositionC})&&
            n.Lines[Positive][0].QuantityBits==BitConverter.DoubleToInt64Bits(2.5d)&&
            n.Lines[Positive][1].QuantityBits==BitConverter.DoubleToInt64Bits(3.125d)&&
            n.Lines[Positive][1].Note==""&&n.Lines[Positive][2].QuantityBits==BitConverter.DoubleToInt64Bits(0.10000000000000002d)&&
            n.Lines[Positive][2].Note=="survivor "&&n.Lines[Peer].Length==2&&n.Lines[Stale].Length==2&&
            n.Lines[Stale][0].LineId==StaleLine&&n.Lines[Stale][0].QuantityBits==BitConverter.DoubleToInt64Bits(2.75d),
            "exact original H graph required for quantity D, do not retry an old copy");
    }

    private static int RunDraftQuantity(ShipmentsWindow first,SqlWorkspaceStartupAdmission.OwnedStartupLease lease,
        Native initial,string guardReport)
    {
        var cs=lease.ConnectionString;ShipmentsWindow? owner=first;
        try
        {
            var pane=Pane(first);Program.PumpUntil(()=>Ready(pane,3),"actual draft quantity opening");
            DataGrid Grid()=>Named<DataGrid>(pane,"LinesGrid");
            DataGridColumn Qty()=>Named<DataGridColumn>(pane,"QtyColumn");
            ShipmentPreviewRow Row(long id)=>Grid().Items.OfType<ShipmentPreviewRow>().Single(r=>r.PositionId==id);
            TextBox? Editor()=>GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(Grid()));
            void Select(long id)
            {
                var r=Row(id);var g=Grid();var c=Qty();
                g.ScrollIntoView(r,c);g.UpdateLayout();g.Focus();
                g.CurrentCell=new DataGridCellInfo(r,c);g.UnselectAllCells();g.SelectedCells.Add(new(r,c));
                Need(ReferenceEquals(g.CurrentCell.Item,r)&&ReferenceEquals(g.CurrentCell.Column,c),"exact native quantity cell selection");
            }
            TextBox Begin(long id)
            {
                Select(id);var r=Row(id);
                Need(!Qty().IsReadOnly&&r.CanEditDraftQuantity&&r.InShipment&&r.WriteEvidence?.Line is not null&&Grid().BeginEdit(),"actual existing draft editor not admitted");
                Program.PumpUntil(()=>Editor() is not null,"mounted native quantity editor");
                return Editor()!;
            }
            void Put(TextBox editor,decimal qty)=>editor.Text=ShipmentQuantityPolicy.Format(qty,CultureInfo.CurrentCulture);
            Native ReadNow(SqlWriteFeedCursor floor)=>Read(cs,Deployment,floor);
            var session=Field<Guid>(pane,"_scopedShipmentSession");var peer=Guid.NewGuid();
            SqlServerShipments.OwnedShipmentDraftQuantity Prepare(long id,decimal quantity,Guid who,SqlWriteFeedCursor cursor)
            {
                var r=Row(id);var header=Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines");
                var selected=initial.Shipments.Single(s=>s.Id==Positive);
                Need(r.WriteEvidence?.Line is not null,"exact displayed line evidence");
                return Wait(SqlServerShipments.PrepareOwnedShipmentDraftQuantityAsync(cs,Deployment,ObjectId,cursor,selected,header,
                    r.WriteEvidence!,quantity,Guid.NewGuid(),who),"read-only exact draft quantity prepare");
            }
            SqlWriteFeedCursor Cursor()=>Field<SqlWriteFeedCursor>(pane,"_scopedShipmentCursor");
            void NativeAmounts(Native state,double a,double b)
            {
                var expected=initial.Lines[Positive].Select(line=>line.LineId==LineA?line with{QuantityBits=BitConverter.DoubleToInt64Bits(a)}:
                    line.LineId==LineB?line with{QuantityBits=BitConverter.DoubleToInt64Bits(b)}:line).ToArray();
                Need(state.Lines[Positive].SequenceEqual(expected)&&Digest(state,omitLineIds:new HashSet<long>{LineA,LineB})==
                    Digest(initial,omitLineIds:new HashSet<long>{LineA,LineB}),"quantity changed peer/historical/stock/other native rows or note");
            }
            (Native State,Journal Receipt) PeerWrite(Native before,SqlServerShipments.OwnedShipmentDraftQuantity command)
            {
                var saved=Wait(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(command.Intent,command))),"independent exact client quantity");
                _=SqlWriteReceipt.RequireConfirmed(peer,command.Intent,saved);
                var after=ReadNow(before.Cursor);var receipt=NewJournal(before,after,peer);
                _=ConfirmNative(receipt,command.Intent);
                Need(command.MatchesReadback(after.Shipments,after.Lines[Positive],peer,saved),"peer quantity receipt/readback mismatch");
                return(after,receipt);
            }
            (Native State,Journal Receipt) OwnerWrite(Native before,SqlServerShipments.OwnedShipmentDraftQuantity proof)
            {
                Need(Grid().CommitEdit(DataGridEditingUnit.Cell,true),"actual cell commit was not accepted");
                AwaitConfirmedReadback(pane,3,Positive,"Количество сохранено.");
                var after=ReadNow(before.Cursor);var receipt=NewJournal(before,after,session);
                var intent=new SqlWriteIntent(receipt.Operation,session,proof.Intent.Kind,proof.Intent.Changes,proof.Intent.Expectations,
                    proof.Intent.AtomicGroupId,proof.Intent.ProtocolEpoch);
                var result=ConfirmNative(receipt,intent);
                Need(SqlWriteReceipt.RequireConfirmed(session,intent,result).Changes.Count==1&&
                    Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines").SequenceEqual(after.Lines[Positive]),
                    "actual quantity readback must publish exact native line graph");
                return(after,receipt);
            }
            foreach(var bad in new[]{"0","invalid quantity","999999"})
            {
                var editor=Begin(PositionA);editor.Text=bad;
                Need(!Grid().CommitEdit(DataGridEditingUnit.Cell,true)&&Named<TextBlock>(pane,"FooterText").Text.Contains("положительное количество",StringComparison.Ordinal),
                    "zero/invalid/over-estimate must not enter the writer");
                Grid().CancelEdit(DataGridEditingUnit.Cell);Grid().CancelEdit(DataGridEditingUnit.Row);
                Program.PumpUntil(()=>Editor() is null,"invalid editor cancellation");
            }
            Select(PositionD);Need(!Row(PositionD).CanEditDraftQuantity&&!Grid().BeginEdit(),"absent line must not enter quantity editor");
            Need(!Named<CheckBox>(pane,"FixedCheck").IsEnabled,"Fix must remain disabled");
            try
            {
                var current=initial.Shipments.Single(s=>s.Id==Positive);
                _=Wait(SqlServerShipments.PrepareOwnedShipmentDraftQuantityAsync(cs,Deployment,ObjectId,Cursor(),current with{Fixed=true},
                    initial.Lines[Positive],Row(PositionA).WriteEvidence!,4m,Guid.NewGuid(),peer),"fixed typed preflight refusal");
                throw new InvalidOperationException("fixed quantity preflight unexpectedly accepted");
            }
            catch(SqlWriteDependencyException){/* H has only unposted drafts: this is a typed fixed preflight, not a live fixed UI. */}
            var denied=ReadNow(initial.Cursor);Need(SameJournal(initial,denied)&&Digest(initial)==Digest(denied),"invalid/fixed preflight wrote native graph");

            var openA=Begin(PositionA);Put(openA,4.25m);
            var ownA=Prepare(PositionA,4.25m,session,Cursor());
            var peerB=Prepare(PositionB,4.75m,peer,Cursor());
            var (afterB,j1)=PeerWrite(denied,peerB);NativeAmounts(afterB,2.5d,4.75d);
            Need(ReferenceEquals(Editor(),openA)&&ReferenceEquals(Grid().CurrentCell.Item,Row(PositionA))&&
                ShipmentQuantityPolicy.TryParseEdit(openA.Text,out var currentInput)&&currentInput==4.25m,"held A editor lost during peer B quantity");
            var (afterA,j2)=OwnerWrite(afterB,ownA);NativeAmounts(afterA,4.25d,4.75d);

            var held=Begin(PositionA);Put(held,5.25m);
            var peerA=Prepare(PositionA,3.5m,peer,Cursor());
            var (afterPeerA,j3)=PeerWrite(afterA,peerA);NativeAmounts(afterPeerA,3.5d,4.75d);
            Need(ReferenceEquals(Editor(),held),"held stale A editor lost before commit");
            Need(Grid().CommitEdit(DataGridEditingUnit.Cell,true),"WPF stale edit did not complete its UI transaction");
            Program.PumpUntil(()=>Ready(pane,3)&&Row(PositionA).RecordedQty==3.5m,"native stale rejection/restored readback");
            Need(Named<TextBlock>(pane,"FooterText").Text.Contains("Изменились строка, реквизиты или остаток выдачи",StringComparison.Ordinal),"wrong stale terminal status");
            var refused=ReadNow(afterPeerA.Cursor);
            Need(SameJournal(afterPeerA,refused)&&Digest(afterPeerA)==Digest(refused),"stale native A intent was applied or journaled");

            var restore=Begin(PositionA);Put(restore,2.5m);
            var restoreA=Prepare(PositionA,2.5m,session,Cursor());
            var (afterRestoreA,j4)=OwnerWrite(refused,restoreA);NativeAmounts(afterRestoreA,2.5d,4.75d);
            var restoreB=Prepare(PositionB,3.125m,peer,Cursor());
            var (terminal,j5)=PeerWrite(afterRestoreA,restoreB);NativeAmounts(terminal,2.5d,3.125d);
            Need(Digest(terminal)==Digest(initial)&&terminal.Journal.Length==5,"explicit restoration did not recover exact native graph");
            owner.Close();owner=null;owner=Open(lease,terminal.Cursor);pane=Pane(owner);
            Program.PumpUntil(()=>Ready(pane,3),"reopen three unchanged draft line identities");
            var reopened=ReadNow(terminal.Cursor);
            Need(SameJournal(terminal,reopened)&&Digest(reopened)==Digest(initial)&&
                Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines").SequenceEqual(initial.Lines[Positive])&&
                !File.Exists(guardReport),"quantity reopen/meta.rev mismatch");
            Console.WriteLine($"PASS R34 single live draft quantity A 2.5→4.25 while B peer 3.125→4.75; peer A 3.5 stale owner denied; explicit restoration A/B; J1={j1.Operation} J2={j2.Operation} J3={j3.Operation} J4={j4.Operation} J5={j5.Operation}; invalid/zero/over/absent/fixed typed J0; exact native unchanged, same line IDs, reopen/meta.rev0.");
            return 0;
        }
        finally{owner?.Close();}
    }
}

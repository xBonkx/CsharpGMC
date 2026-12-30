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
    // One new independent preinstall clone, not the consumed A2060 copy.
    private const string StockFilteredRoot=@"D:\GMC-S01-Dot-Cache-20261226\shipment-stock-filtered-fixture-3012a";
    private const string StockFilteredDatabase="GmcSmetaPilot_Test_Dot_ShipmentStockFiltered_20261230A";
    private const string AllFilteredRoot=@"D:\GMC-S01-Dot-Cache-20261226\shipment-all-filtered-fixture-3012c";
    private const string AllFilteredDatabase="GmcSmetaPilot_Test_Dot_ShipmentAllFiltered_20261230C";
    private static readonly Guid AllFilteredDatabaseId=Guid.Parse("2cf72f6e-c19c-4ce0-a1fe-2b4bb76cb526");
    private static readonly Guid StockFilteredDatabaseId=Guid.Parse("c7c48c97-9ae5-4399-91e6-1b7249ea0d6c");
    private const int OutsideCount=65;
    private const long FirstOutside=PositionD+1,PeerOutsideLine=8;
    private static Fixture FilteredFixtureFromEvidence(string manifest)
    {
        var all=manifest==Path.Combine(AllFilteredRoot,"approved-target.json");
        var root=all?AllFilteredRoot:StockFilteredRoot;
        var database=all?AllFilteredDatabase:StockFilteredDatabase;
        Need(manifest==Path.Combine(root,"approved-target.json"),"unknown exact filtered fixture manifest");
        using var target=JsonDocument.Parse(File.ReadAllText(manifest));
        using var installed=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"runtime-evidence","installation-status.json")));
        using var activation=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"activation-add.log")));
        var t=target.RootElement;var i=installed.RootElement;var a=activation.RootElement;
        var id=t.GetProperty("DatabaseGuid").GetGuid();var epoch=i.GetProperty("Epoch").GetGuid();
        var nonce=i.GetProperty("Deployment").GetString()!;
        Need(id!=Guid.Empty&&id!=AddDatabaseId&&epoch!=Guid.Empty&&
            (all?id==AllFilteredDatabaseId:id==StockFilteredDatabaseId)&&
            t.GetProperty("Database").GetString()==database&&t.GetProperty("Server").GetString()==Server&&
            i.GetProperty("Database").GetString()==database&&i.GetProperty("DatabaseGuid").GetGuid()==id&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&
            a.GetProperty("Status").GetString()=="ADAPTER_ENABLED"&&a.GetProperty("Database").GetString()==database&&
            a.GetProperty("Operation").GetString()=="--enable-shipment-draft-add"&&
            a.GetProperty("NativeRangesVerifiedBeforeCommit").GetBoolean()&&
            a.GetProperty("GeneratedIdentitySlotVerifiedBeforeCommit").GetBoolean(),"stock fixture installation/opt-in evidence mismatch");
        // Common ExactConnection independently requires SQL Server's exact database GUID,
        // native lease, unconsumed attempt marker, remove activation and strict test flags.
        return new(root,database,nonce,id,epoch,false);
    }

    private static void CheckStockFilteredBaseline(Native n)
    {
        Need(n.Journal.Length==0&&n.GlobalSelected==0&&
            n.Graph["positions"].Keys.SequenceEqual(Enumerable.Range(0,4+OutsideCount).Select(offset=>PositionA+offset))&&
            n.Graph["movements"].Count==5+OutsideCount&&
            n.Graph["shipment_lines"].Count==6&&n.Lines[Positive] is [var c]&&
            c.LineId==LineC&&c.PositionId==PositionC&&c.QuantityBits==BitConverter.DoubleToInt64Bits(0.10000000000000002d)&&
            c.Note=="survivor "&&n.Lines[Peer].Select(x=>x.LineId).SequenceEqual(new long[]{1,2,PeerOutsideLine})&&
            n.Lines[Peer].Any(x=>x.LineId==PeerOutsideLine&&x.PositionId==FirstOutside&&
                x.QuantityBits==BitConverter.DoubleToInt64Bits(1.25d)&&x.Note=="out of filter peer ")&&
            n.Lines[Stale].Select(x=>x.LineId).SequenceEqual(new long[]{StaleLine,4})&&
            n.Shipments.Single(s=>s.Id==Positive) is {Number:"QA-POSITIVE",Fixed:false,Lines:1},
            "exact fresh stock-filtered preinstall graph required; stop without replay");
    }

    private static int RunFilteredAddition(ShipmentsWindow first,SqlWorkspaceStartupAdmission.OwnedStartupLease lease,
        Native initial,string guardReport)
    {
        var onlyStock=Database==StockFilteredDatabase;
        long[] targetIds=onlyStock?[PositionA,PositionD]:[PositionA,PositionB,PositionD];
        double[] targetQuantities=onlyStock?[10d,13d]:[10d,20d,13d];
        var count=targetIds.Length;
        ShipmentsWindow? owner=first;
        var cs=lease.ConnectionString;
        try
        {
            var pane=Pane(first);Program.PumpUntil(()=>Ready(pane,1),"stock filtered draft open");
            var grid=Named<DataGrid>(pane,"LinesGrid");
            var search=Named<TextBox>(pane,"RowSearch");
            var stock=Named<Button>(pane,"StockRowsButton");
            var add=Named<Button>(pane,"AddRowsButton");
            void ClearSelection()=>grid.UnselectAllCells();
            ShipmentPreviewRow[] Visible()=>grid.Items.OfType<ShipmentPreviewRow>().OrderBy(r=>r.PositionId).ToArray();
            void Search(string query,int expected)
            {
                ClearSelection();search.Text=query;
                Program.PumpUntil(()=>Visible().Length==expected,"exact visible search membership");
                ClearSelection();
                Need(!GridSelectionScope.HasSelection(grid),"filtered action must have no explicit selection");
            }
            Need(stock.IsLoaded&&stock.IsVisible&&Equals(stock.Content,"Отметить всё, что на складе")&&
                add.IsLoaded&&add.IsVisible&&Equals(add.Content,"Весь остаток"),"real filtered action buttons not mounted");
            var button=onlyStock?stock:add;
            Search("QA overflow",OutsideCount);
            Need(Visible().Select(r=>r.PositionId).SequenceEqual(Enumerable.Range(0,OutsideCount).Select(offset=>FirstOutside+offset))&&
                Visible().All(r=>!r.InShipment&&r.Stock==2m&&r.Remaining==100m&&r.Suggested==2m)&&!stock.IsEnabled&&!add.IsEnabled,
                "overflow must reject the entire actual filtered scope, not permit the first 64 rows");
            var tooMany=Read(cs,Deployment,initial.Cursor);
            Need(SameJournal(initial,tooMany)&&Digest(initial)==Digest(tooMany),"oversized scope changed native graph");

            Search("QA stock focus B",1);
            Need(Visible() is [{PositionId:PositionB,Stock:0m,Suggested:20m}]&&add.IsEnabled&&!stock.IsEnabled,
                "zero-stock positive remainder must be available only to Whole remainder");
            Search("QA stock focus",4);
            var shown=Visible();
            Need(shown.Select(r=>r.PositionId).SequenceEqual(new[]{PositionA,PositionB,PositionC,PositionD})&&
                shown[0] is {InShipment:false,Stock:10m,Suggested:10m}&&
                shown[1] is {InShipment:false,Stock:0m,Remaining:20m,Suggested:20m}&&
                shown[2].InShipment&&shown[3] is {InShipment:false,Stock:13m,Suggested:13m}&&stock.IsEnabled,
                "stock filter needs A/D only; B's nonzero estimate remainder is not stock; C is already recorded");
            _=SelectAddRows(pane,PositionA,PositionB);
            Need(add.IsEnabled&&!stock.IsEnabled,"mixed stock/zero-stock explicit selection must refuse stock operation");
            ClearSelection();
            Need(stock.IsEnabled&&add.IsEnabled,"both exact filtered commands must be independently enabled");
            var caption=onlyStock?"Добавление со склада":"Добавление в ведомость";
            var confirmation=onlyStock?"Добавить в черновик позиции со складским остатком из текущего фильтра: 2?"
                :"Добавить 3 позиций из всех отфильтрованных строк?";
            ConfirmAction(owner,()=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button)),caption,confirmation,answerYes:false);
            var canceled=Read(cs,Deployment,tooMany.Cursor);
            Need(SameJournal(initial,canceled)&&Digest(initial)==Digest(canceled)&&Ready(pane,1),
                "default No mutated or replaced the native draft");
            if(!onlyStock)
            {
                // Programmatic change of the actual search while the user's Yes/No
                // dialog is held: the frozen scope no longer matches even if refresh
                // of the collection view is deferred. Yes must not dispatch SQL.
                ConfirmAction(owner,()=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button)),caption,confirmation,
                    beforeAnswer:()=>search.Text="QA stock focus B");
                Need(search.Text=="QA stock focus B","held filter did not change");
                // The filter refresh itself may have been deferred while the modal
                // owner was disabled. Wait for any dispatched write to settle,
                // then inspect the exact durable journal and native data.
                Program.PumpUntil(()=>!Field<bool>(pane,"_quantityBusy")&&!Field<bool>(pane,"_building")&&
                    Field<object?>(pane,"_pendingScopedShipment") is null&&pane.IsEnabled,"stale Yes terminal");
                var refused=Read(cs,Deployment,canceled.Cursor);
                Need(SameJournal(canceled,refused)&&Digest(canceled)==Digest(refused),"stale filter Yes wrote the old or the new scope");
                canceled=refused;
                Search("QA stock focus",4);
                shown=Visible();
            }
            var original=initial.Shipments.Single(s=>s.Id==Positive);
            var originalLines=Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines");
            Need(initial.Lines[Positive].SequenceEqual(originalLines),"published exact original required");
            var evidence=AbsentEvidence(shown.Where(r=>targetIds.Contains(r.PositionId)).ToArray());
            var session=Field<Guid>(pane,"_scopedShipmentSession");
            var proof=Wait(SqlServerShipments.PrepareOwnedShipmentAddRowsAsync(cs,Deployment,ObjectId,canceled.Cursor,
                original,originalLines,evidence,Guid.NewGuid(),session),"snapshot-only expected native filtered Add intent").Intent;

            Need(button.IsEnabled&&!GridSelectionScope.HasSelection(grid),"filtered intent changed before confirmation");
            ConfirmAction(owner,()=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button)),caption,confirmation);
            AwaitConfirmedReadback(pane,1+count,Positive,$"Добавлено {count} строк, количества сохранены.");
            var after=Read(cs,Deployment,canceled.Cursor);var receipt=NewJournal(canceled,after,session);
            var intent=new SqlWriteIntent(receipt.Operation,session,proof.Kind,proof.Changes,proof.Expectations,proof.AtomicGroupId,proof.ProtocolEpoch);
            var applied=ConfirmNative(receipt,intent);
            Need(SqlWriteReceipt.RequireConfirmed(session,intent,applied).Changes.Count==count,"exact own changes required");
            var ids=ReadGenerated(cs,intent,expectPresent:true,expectedCount:count);
            var added=after.Lines[Positive];
            Need(added.Length==1+count&&added.Single(x=>x.LineId==LineC)==initial.Lines[Positive].Single()&&
                Enumerable.Range(0,count).All(i=>added.Any(x=>x.LineId==ids[i]&&x.PositionId==targetIds[i]&&
                    x.QuantityBits==BitConverter.DoubleToInt64Bits(targetQuantities[i])&&x.Note==""))&&
                Digest(after,omitLineIds:ids.ToHashSet())==Digest(initial)&&
                Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines").SequenceEqual(added),
                "filtered Add changed unrelated peer/stock/zero-stock rows or published wrong generated IDs");

            _=SelectAddRows(pane,targetIds);
            var remove=Named<Button>(pane,"RemoveRowsButton");
            Need(remove.IsLoaded&&remove.IsVisible&&remove.IsEnabled&&!stock.IsEnabled&&!add.IsEnabled,
                "newly inserted rows must support only explicit removal");
            ConfirmAction(owner,()=>remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,remove)),
                "Удаление строк",$"Убрать {count} поз. из ведомости Ведомость № QA-POSITIVE?\nСмета и складские движения не изменятся.");
            AwaitConfirmedReadback(pane,1,Positive,$"Убрано {count} строк одной транзакцией.");
            var terminal=Read(cs,Deployment,after.Cursor);var removal=NewJournal(after,terminal,session);
            var prior=after.Shipments.Single(s=>s.Id==Positive);
            var inverse=new SqlServerShipments.OwnedShipmentRemoveRows(Deployment,after.Cursor,ObjectId,prior,
                SqlServerShipments.CaptureDisplayedShipmentLines(prior,added),targetIds,after.PositiveHeader,removal.Operation,session);
            Need(inverse.MatchesReadback(terminal.Shipments,terminal.Lines[Positive],session,ConfirmNative(removal,inverse.Intent))&&
                Digest(terminal)==Digest(initial)&&ReadGenerated(cs,intent,expectPresent:false,expectedCount:count).SequenceEqual(ids),
                "explicit removal did not exactly restore original graph");
            owner.Close();owner=null;owner=Open(lease,terminal.Cursor);pane=Pane(owner);
            Program.PumpUntil(()=>Ready(pane,1),"reopen sole native survivor");
            var reopened=Read(cs,Deployment,terminal.Cursor);
            Need(Field<IReadOnlyList<SqlServerShipmentPrintData.NativeLine>>(pane,"_scopedPublishedPrintLines").SequenceEqual(initial.Lines[Positive])&&
                SameJournal(terminal,reopened)&&Digest(reopened)==Digest(initial)&&!File.Exists(guardReport),
                "reopen changed graph or forbidden SQL called");
            Console.WriteLine($"PASS R34.01 WPF {(onlyStock?"stock A/D":"whole remainder A/B/D")} filtered qty {string.Join(',',targetQuantities)} line IDs {string.Join(',',ids)}, J1={receipt.Operation}; explicit removal J2={removal.Operation}; 65 overflow denied, C/outside peer/native stock preserved; default No J0{(onlyStock?"":" and held changed-filter Yes J0")}; reopen/meta.rev0.");
            return 0;
        }
        finally{owner?.Close();}
    }
}

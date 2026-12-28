using System.Data;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using TrashCommand = GmcSmeta.Core.Db.SqlServerWorkspace.SqlEmptyKpTrashCommand;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimeFinalQaEmptyTrashChecks
{
    // The genuine ordinary KP in the reviewed backup was collapsed by the
    // existing pre-runtime CollapseAreaInTransaction, with its normal guards.
    // Six actual legacy groups, no S-01 area locator. The distinct second
    // selector arranges one genuine row (71154) alongside 71150 BEFORE
    // collapsing; no numeric values, names or formula inputs are fabricated.
    // Rectangular-only is a fresh unchanged ordinary KP; the same legacy
    // route itself chooses only genuine rectangular fitting row 71154.
    private static int RunLegacyArea(EstimateView page,string cs,string nonce)
    {
        int expectedPositions=RectAreaRequested?48:53,expectedGroups=RectAreaRequested?1:6,expectedSections=WholeRectAreaRequested?21:20;
        string expectedMode=WholeRectAreaRequested?"all_rect":RectAreaRequested?"sys_rect":"sys";
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");
        var host=Named<ContentControl>(main,"PageHost");
        SqlWriteFeedCursor Floor()=>F(main,"ScopedShellCursor") as SqlWriteFeedCursor??throw new InvalidOperationException("native cursor absent");
        IEnumerable<DocRow> Documents()=>F(main,"_docs") as IEnumerable<DocRow>??throw new InvalidOperationException("native navigation absent");
        bool Idle()=>F(main,"_emptyKpTrashBusy") is false&&F(main,"_emptyKpTrashPending") is null&&
            F(main,"_shellTrashBusy") is false&&F(main,"_shellTrashPending") is null;
        bool Settled(long id)=>Equals(F(main,"ScopedShellNonce"),nonce)&&Equals(F(main,"CurrentMode"),NavigationMode.Kp)&&
            Floor().ProtocolEpoch==Epoch&&!Floor().IsPartial&&Equals(F(main,"_openDocumentId"),checked((int)id))&&
            host.Content is EstimateView editor&&editor.IsLoaded&&editor.CanTransferDocument&&F(editor,"_materialsPrewarmScheduled") is false&&
            F(editor,"_estimate") is EstimateDocument dto&&dto.ContractId==id&&main.IsCurrentEstimatePage(checked((int)id),ObjectId,editor);
        Program.PumpUntil(()=>Settled(Source)&&Idle(),"initial exact legacy KP");
        long Journal(long current,int count)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
            Need(kinds.Contains(TrashCommand.LegacyAreaFixtureKind)&&kinds.Contains(SqlStandaloneTrashRestoreCommand.FixtureKind)&&
                !kinds.Contains(SqlAreaBySystemCommand.FixtureKind)&&SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default),"legacy-only capability missing");
            using var cmd=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                    EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid) AND
                    EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch) THEN 1 ELSE 0 END),
                    (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                    (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id=@current),
                    (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@current),
                    (SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=@current);
                """,conn,tx);
            cmd.Parameters.AddWithValue("@db",Database);cmd.Parameters.AddWithValue("@server",Environment.MachineName);
            cmd.Parameters.AddWithValue("@guid",DatabaseGuid);cmd.Parameters.AddWithValue("@deployment",Deployment);
            cmd.Parameters.AddWithValue("@epoch",Epoch);cmd.Parameters.AddWithValue("@current",current);
            using var r=cmd.ExecuteReader();Need(r.Read()&&r.GetBoolean(0)&&r.GetInt64(2)==(count==0?0:1)&&
                r.GetInt64(3)==count&&r.GetInt64(4)==(count==0?0:expectedSections),"wrong exact fixture graph/count");
            long journal=r.GetInt64(1);Need(!r.Read()&&!r.NextResult(),"ambiguous native fixture graph");r.Close();tx.Commit();return journal;
        }
        JsonElement Dump(long id)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var payload=SqlServerTrash.CapturePopulatedKpPayload(conn,tx,id,ObjectId,out var rows,legacyArea:true);
            Need(rows.Systems.Length==expectedSections&&rows.Positions.Length==expectedPositions,"native legacy snapshot wrong counts");
            var dump=JsonSerializer.SerializeToElement(payload);tx.Commit();return dump;
        }
        static long Id(JsonElement r)=>r.GetProperty("id").GetInt64();
        static long Order(JsonElement r)=>r.GetProperty("order").GetInt64();
        static long? Link(JsonElement r,string name)=>r.GetProperty(name).ValueKind==JsonValueKind.Null?null:r.GetProperty(name).GetInt64();
        static string? Extra(JsonElement r)=>r.GetProperty("extra_json").GetString();
        static bool SameExcept(JsonElement a,JsonElement b,params string[] omit)=>a.EnumerateObject().Count()==b.EnumerateObject().Count()&&
            a.EnumerateObject().Where(p=>!omit.Contains(p.Name)).All(p=>b.TryGetProperty(p.Name,out var v)&&p.Value.GetRawText()==v.GetRawText());
        Need(Journal(Source,expectedPositions)==0,"legacy fixture already consumed");
        var baseline=Dump(Source);var contract=baseline.GetProperty("contracts")[0];
        var systems=baseline.GetProperty("systems").EnumerateArray().ToArray();var positions=baseline.GetProperty("positions").EnumerateArray().ToArray();
        var groups=positions.Where(r=>Area.IsSummary(Extra(r))).ToArray();
        var children=positions.Where(r=>AreaCollapsePlan.OriginalLocation(Extra(r)) is not null).ToArray();
        Need(contract.GetProperty("m2_mode").GetString()==expectedMode&&groups.Length==expectedGroups&&children.Length==expectedGroups&&
            groups.Select(r=>Link(r,"system_id")).Distinct().Count()==(MixedAreaRequested?5:expectedGroups)&&systems.Select(Order).Distinct().Count()==expectedSections&&
            positions.Select(r=>(Link(r,"system_id"),Order(r))).Distinct().Count()==expectedPositions,"exact independent legacy groups/order witness differs");
        if(MixedAreaRequested)
        {
            var mixed=groups.Where(r=>Link(r,"system_id")==42959).ToArray();
            Need(mixed.Length==2&&mixed.Select(r=>AreaCollapsePlan.ExistingKey(Extra(r))).Distinct().Count()==2&&
                children.Where(r=>Link(r,"system_id")==42959).Select(Id).Order().SequenceEqual(new long[]{71150,71154})&&
                children.Single(r=>Id(r)==71150).GetProperty("qty").GetDouble()==10&&
                children.Single(r=>Id(r)==71154).GetProperty("qty").GetDouble()==1&&
                AreaCollapsePlan.OriginalLocation(Extra(children.Single(r=>Id(r)==71150)))==(42959L,4)&&
                AreaCollapsePlan.OriginalLocation(Extra(children.Single(r=>Id(r)==71154)))==(42959L,5),
                "exact two distinct genuine groups/source orders absent");
        }
        if(RectAreaRequested)
        {
            var child=children.Single();var remaining=positions.Single(r=>Id(r)==71150);
            long destination=WholeRectAreaRequested?Id(systems.Single(r=>r.GetProperty("name").GetString()==Area.AllSystems&&Link(r,"parent_id")==null)):42962;
            Need((!WholeRectAreaRequested||destination!=42962)&&Id(child)==71154&&Link(child,"system_id")==destination&&Link(groups.Single(),"system_id")==destination&&
                AreaCollapsePlan.OriginalLocation(Extra(child))==(42962L,1)&&child.GetProperty("qty").GetDouble()==1&&
                child.GetProperty("price").GetDouble()==0&&child.GetProperty("purchase_price").ValueKind==JsonValueKind.Null&&
                Link(remaining,"parent_id")==null&&AreaCollapsePlan.OriginalLocation(Extra(remaining)) is null&&
                remaining.GetProperty("qty").GetDouble()==10,"exact genuine rectangular source/ordinary excluded row differs");
        }
        var basis=Wait(TrashCommand.CaptureOfferedAsync(cs,nonce,Floor(),Source,ObjectId),"exact legacy trash original");
        Need(basis.HasLegacyArea&&basis.Sections==expectedSections&&basis.Positions==expectedPositions&&Documents().Single(d=>d.Id==Source).Positions>0,"legacy native trash original missing");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Source,ObjectId,StartedUtc=DateTime.UtcNow});
        MenuItem MoveItem()
        {
            var actions=Named<Button>((EstimateView)host.Content,"MoreActionsButton");
            var menu=CostTabToolbarChecks.OpenMenu(actions,()=>Click(actions));
            return menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,MainWindow.KpTrashCaption(true)));
        }
        void MovePrompt(Window w,bool approve)
        {
            Need(w is WorkspaceDeletionDialog&&ReferenceEquals(w.Owner,main)&&Body(w).Contains(basis.Title,StringComparison.Ordinal)&&
                Body(w).Contains(basis.ObjectName,StringComparison.Ordinal)&&Body(w).Contains("свёртка м² и исходные строки",StringComparison.Ordinal),"wrong legacy move confirmation");
            var no=Choice(w,"Отмена");var yes=Choice(w,"Продолжить");Need(no.IsDefault&&!yes.IsDefault,"unsafe default confirmation");Click(approve?yes:no);
        }
        bool canceled=false;var item=MoveItem();
        Drive(main,"legacy populated move cancel",()=>Click(item),()=>canceled&&Idle(),w=>{MovePrompt(w,false);canceled=true;});
        Need(Journal(Source,expectedPositions)==0&&Settled(Source),"cancel changed native legacy graph");
        var secondItem=MoveItem();bool first=false,second=false,info=false;long trashId=0;
        Guid moveSession=(Guid)F(main,"_emptyKpTrashSession")!;
        Drive(main,"legacy populated two native confirmations",()=>Click(secondItem),()=>info&&Idle()&&!Documents().Any(d=>d.Id==Source),w=>
        {
            if(!first){MovePrompt(w,true);first=true;return;}
            if(!second)
            {
                Need(w is ConfirmDeleteDialog&&ReferenceEquals(w.Owner,main)&&Body(w).Contains(basis.Title,StringComparison.Ordinal)&&
                    Body(w).Contains(Source.ToString(),StringComparison.Ordinal)&&Body(w).Contains("свёртка м²",StringComparison.Ordinal),"wrong second legacy confirmation");
                var q=Named<TextBlock>(w,"QuestionText").Text;var numbers=Regex.Matches(q,"[0-9]+").Select(m=>int.Parse(m.Value)).ToArray();
                int answer=numbers.Length switch{1=>numbers[0],2 when q.Contains('+')=>numbers.Sum(),2 when q.Contains("или",StringComparison.Ordinal)=>numbers.Max(),_=>throw new InvalidOperationException("unknown arithmetic confirmation")};
                var delete=Named<Button>(w,"DeleteButton");Need(!delete.IsEnabled&&!delete.IsDefault,"unconfirmed destructive action enabled");
                Input(Named<TextBox>(w,"AnswerBox"),answer.ToString());second=true;Click(delete);return;
            }
            var journal=ReadJournal(cs,nonce,moveSession);var move=new TrashCommand(nonce,basis,journal.Operation,moveSession);
            var confirmed=Confirmed(journal,move.Intent);
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,basis.Cursor);
                trashId=move.ReadConfirmedEntry(conn,tx,moveSession,confirmed,cursor,default);tx.Commit();
            }
            Need(w.GetType()==typeof(Window)&&ReferenceEquals(w.Owner,main)&&trashId>0&&Body(w).Contains("Запись №"+trashId,StringComparison.Ordinal)&&
                Body(w).Contains(basis.Title,StringComparison.Ordinal),"wrong legacy move receipt notice");info=true;Click(Choice(w,"ОК"));
        });
        Need(Journal(Source,0)==1,"legacy move not one confirmed operation");
        var list=Wait(SqlServerTrash.ReadOwnedStageListAsync(cs,nonce,0,Epoch,default,includeStandalone:true,displayed:Floor()),"native legacy trash list");
        var entry=list.Entries.Single(e=>e.Id==trashId);Need(entry.IsLegacyAreaKpSnapshot&&entry.LegacyAreaSnapshotRestoreAvailable&&entry.Rows==expectedPositions,"legacy entry unavailable for restore");
        var top=Named<MenuItem>(main,"MainMenuItem");top.IsSubmenuOpen=true;
        var trashItem=top.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Корзина (удалённые карточки и документы)…"));
        TrashWindow? trashWindow=null;bool restoreClicked=false,restoreApproved=false;
        Drive(main,"actual legacy trash list and restore",()=>Click(trashItem),()=>restoreApproved&&trashWindow is {IsVisible:false,ScopedStandaloneSelection:not null}&&Idle()&&
            F(main,"_openDocumentId") is int opened&&opened!=Source&&Settled(opened),w=>
        {
            if(w is TrashWindow dialog)
            {
                Need(ReferenceEquals(dialog.Owner,main)&&(trashWindow is null||ReferenceEquals(dialog,trashWindow)),"wrong trash window");trashWindow=dialog;
                if(restoreClicked)return;var grid=Named<DataGrid>(dialog,"TrashGrid");if(F(dialog,"_loadCancellation") is not null||!grid.IsEnabled)return;
                var row=grid.Items.Cast<object>().Single(r=>F(r,"Id") is long id&&id==trashId);
                Need(F(row,"Entry") is SqlServerTrash.TrashEntry actual&&actual==entry,"wrong exact legacy entry");grid.SelectedItem=row;
                var restore=Named<Button>(dialog,"RestoreButton");Need(restore.IsEnabled,"legacy restore disabled");restoreClicked=true;
                dialog.Dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(()=>Click(restore)));return;
            }
            Need(restoreClicked&&!restoreApproved&&trashWindow is not null&&Body(w).Contains("Запись №"+trashId,StringComparison.Ordinal),"wrong legacy restore confirmation");
            restoreApproved=true;Question(w,trashWindow!,"Восстановление из корзины",basis.Title,basis.ObjectName,true);
        });
        // The list decorates TrashEntry with capability flags; the SQL picker captures
        // the immutable physical metadata and carries HasLegacyArea separately.
        var original=trashWindow!.ScopedStandaloneSelection!;
        Need(SqlServerTrash.SameTrashMetadata(original.Entry,entry)&&original.HasLegacyArea&&original.RootId==Source&&
            original.ObjectId==ObjectId&&original.DestinationExists&&original.Contracts.SequenceEqual([(long)Source])&&
            original.Agreements.Length==0&&original.LinkedContracts.Length==0&&original.ProcurementCount==0&&
            original.RequiresProtectedIdentity&&original.Epoch==Epoch,"wrong protected legacy restore source");
        Guid restoreSession=(Guid)F(main,"_shellTrashSession")!;
        var receipt=ReadJournal(cs,nonce,restoreSession);var oracle=SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce,original,receipt.Operation,restoreSession);
        var restored=Wait(oracle.ReadConfirmedRestoredIdAsync(cs,restoreSession,Confirmed(receipt,oracle.Intent)),"own exact legacy restored ID");
        Need(restored!=Source&&Settled(restored)&&Journal(restored,expectedPositions)==2&&Journal(Source,0)==2,"legacy restore not one exact new document");
        var after=Dump(restored);Need(SameExcept(contract,after.GetProperty("contracts")[0],"id"),"native legacy header changed");
        var newSystems=after.GetProperty("systems").EnumerateArray().ToDictionary(Order);
        var systemMap=systems.ToDictionary(Id,r=>Id(newSystems[Order(r)]));
        Need(!systems.Select(Id).Intersect(systemMap.Values).Any(),"retired systems reused");
        foreach(var old in systems){var now=newSystems[Order(old)];var parent=Link(old,"parent_id");Need(SameExcept(old,now,"id","contract_id","parent_id")&&Link(now,"contract_id")==restored&&Link(now,"parent_id")== (parent.HasValue?systemMap[parent.Value]:(long?)null),"native restored section differs");}
        var newPositions=after.GetProperty("positions").EnumerateArray().ToDictionary(r=>(Link(r,"system_id")!.Value,Order(r)));
        var posMap=positions.ToDictionary(Id,r=>Id(newPositions[(systemMap[Link(r,"system_id")!.Value],Order(r))]));
        Need(!positions.Select(Id).Intersect(posMap.Values).Any(),"retired positions reused");
        foreach(var old in positions)
        {
            var now=newPositions[(systemMap[Link(old,"system_id")!.Value],Order(old))];var parent=Link(old,"parent_id");var raw=Extra(old);
            Need(SameExcept(old,now,"id","system_id","parent_id","extra_json")&&Link(now,"parent_id")== (parent.HasValue?posMap[parent.Value]:(long?)null)&&
                Extra(now)==(raw is null?null:AreaCollapsePlan.RemapOriginalLocation(raw,systemMap)),"restored legacy raw origin/parent/native values differ");
        }
        if(MixedAreaRequested)
        {
            // Independently compare both legacy partial rank sequences on the
            // actual before and remapped after IDs, without executing an old
            // write on the protected runtime or replaying a receipt.
            var nativeGroups=groups.Where(r=>Link(r,"system_id")==42959).Select(Id).ToArray();
            var nativeRows=positions.Where(r=>Link(r,"system_id")==42959).ToArray();
            long[][] Unfold(long first,long second,Func<long,long> physicalId)
            {
                var order=nativeRows.ToDictionary(Id,r=>checked((int)Order(r)));
                var sequence=new List<long[]>();
                foreach(var group in new[]{first,second})
                {
                    order.Remove(group);
                    foreach(var child in nativeRows.Where(r=>Link(r,"parent_id")==group))
                        order[Id(child)]=AreaCollapsePlan.OriginalLocation(Extra(child))!.Value.Order;
                    var ranks=order.OrderBy(r=>r.Value).ThenBy(r=>physicalId(r.Key)).Select(r=>r.Key).ToArray();
                    sequence.Add(ranks);order=ranks.Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>x.i);
                }
                return sequence.ToArray();
            }
            foreach(var (firstGroup,secondGroup) in new[]{(nativeGroups[0],nativeGroups[1]),(nativeGroups[1],nativeGroups[0])})
            {
                var expected=Unfold(firstGroup,secondGroup,id=>id);var remapped=Unfold(firstGroup,secondGroup,id=>posMap[id]);
                Need(expected[0].SequenceEqual(remapped[0])&&expected[1].SequenceEqual(remapped[1]),"actual two-family partial rank proof differs");
            }
            Console.WriteLine($"FINAL_QA_LEGACY_AREA_MIXED_PARTIAL old_section=42959 new_section={systemMap[42959]} old_groups={string.Join(",",nativeGroups)} both_permutations=true");
        }
        if(WholeRectAreaRequested)
        {
            var oldDestination=Id(systems.Single(r=>r.GetProperty("name").GetString()==Area.AllSystems));
            var relocated=newPositions[(systemMap[oldDestination],Order(children.Single()))];
            Need(AreaCollapsePlan.OriginalLocation(Extra(relocated))==(systemMap[42962],1)&&
                Link(relocated,"system_id")==systemMap[oldDestination]&&systemMap[oldDestination]!=systemMap[42962],
                "whole rectangular restored home must differ from its actual overall section");
            Console.WriteLine($"FINAL_QA_LEGACY_AREA_ALL_RECT_HOME old_home=42962 new_home={systemMap[42962]} overall={systemMap[oldDestination]} distinct=true");
        }
        Console.WriteLine($"FINAL_QA_LEGACY_AREA_TRASH_RESULT source={Source} restored={restored} trash={trashId} mode={expectedMode} groups={expectedGroups} children={expectedGroups} sections={expectedSections} positions={expectedPositions} mixed={MixedAreaRequested} cancel_noop=true confirmed_move_restore=true raw_m2_sys_only=true journal=2");
        return 0;
    }
}
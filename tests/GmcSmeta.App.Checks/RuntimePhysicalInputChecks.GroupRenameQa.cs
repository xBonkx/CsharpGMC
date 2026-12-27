using System.Data;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The normal grouped Name editor, exactly one live group and one native
// shared identity command. No direct writes, no synthetic/group ID DML.
internal static partial class RuntimePhysicalInputChecks
{
    private const string FinalQaGroupRenameFlag="GMC_INPUT_FINALQA_GROUP_RENAME";
    private const string GroupRenameDb="GmcSmetaPilot_Test_Dot_FinalQA_ContextGroupRename_20261227A";
    private static readonly Guid GroupRenameGuid=new("8930ba1d-7ab4-4935-a615-2e4d57ae6b21");
    private static readonly Guid GroupRenameEpoch=new("5494fbde-cc54-46cd-9ca8-a7b8db07cd8c");
    private const string GroupRenameDeployment="315e2746b07a4e3c89bbaa8dc44f0e90";
    private const string GroupRenameEvidence=@"C:\Users\user\GMC_S01_Dot_20261225\finalqa-context-group-rename-A";

    private sealed record GroupRenameNative(SqlFinancialGraphOriginal Graph,SqlEstimateIdentityOriginal Identity,
        SqlWriteFeedCursor Cursor,long Journal,long Applied,int Unique,
        IReadOnlyDictionary<long,string> CatalogKeys,
        (long Id,SqlWriteValue Order,SqlWriteValue Note,SqlWriteValue CostNote,SqlWriteValue Color)[] Side,
        object?[][] Procurement,bool Durable);

    private static int RunFinalQaGroupRename(EstimateView page,string connection,string nonce,int document)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_PHYSICAL_MIXED",FinalQaGroupRenameFlag};
        void Need(bool condition,string why)
        {
            if(!condition)throw new InvalidOperationException("FINALQA_GROUP_RENAME "+why);
        }
        Need(Env(FinalQaGroupRenameFlag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Env("GMC_INPUT_PHYSICAL_MIXED")=="1"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k=>k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&!allowed.Contains(k)&&Env(k)!="")&&
            document==20066&&Env("GMC_COST_DOCUMENT")=="20066"&&Env("GMC_COST_DEPLOYMENT")==GroupRenameDeployment&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==GroupRenameGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var epoch)&&epoch==GroupRenameEpoch&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==GroupRenameDb&&SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,
            "exact_one_fresh_disposable_fixture");
        object? State(string key)=>Member(page,key);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)State(stack)!).ToArray();
        void WaitFor(Func<bool> done,string name)
        {
            var clock=Stopwatch.StartNew();
            Program.PumpUntil(()=>Unsafe()||done()||clock.Elapsed>=TimeSpan.FromSeconds(25),name);
            Need(!Unsafe()&&done(),name+" timeout/guard");
        }
        GroupRenameNative Read(string catalogKey,IReadOnlyCollection<long> additionalCatalogs,
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? own=null)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            var graph=SqlFinancialGraphOriginal.Capture(conn,tx,document,nonce,estimateCells:true);
            Need(checkpoint.Cursor.ProtocolEpoch==GroupRenameEpoch&&!checkpoint.Cursor.IsPartial&&
                graph.Identity is {ContractId:20066,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                graph.Identity.ProtocolEpoch==GroupRenameEpoch&&!graph.Graph.HasOtherContract,"exact_native_owner");
            var native=SqlEstimateIdentityOriginal.Capture(conn,tx,nonce,graph.Identity,default,estimateCells:true);
            var targets=additionalCatalogs.Distinct().Order().ToArray();
            var parameters=targets.Select((_,i)=>"@cat"+i).ToArray();
            var include=targets.Length==0?"":" OR i.id IN ("+string.Join(',',parameters)+")";
            using var cmd=new SqlCommand("""
                SELECT p.id,p.[order],p.note,p.cost_note,p.cost_color
                FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT p.id,pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id,pr.id;
                SELECT i.id,i.[key] FROM dbo.catalog_items i WHERE i.id IN
                    (SELECT p.catalog_item_id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc)
                    OR i.[key]=@key
                """+include+"""
                 ORDER BY i.id;
                SELECT COUNT_BIG(*),COUNT_BIG(CASE WHEN outcome=1 THEN 1 END),COUNT(DISTINCT operation_id)
                FROM dbo.gmc_write_operations;
                """,conn,tx);
            cmd.Parameters.AddWithValue("@doc",document);cmd.Parameters.AddWithValue("@key",catalogKey);
            for(int i=0;i<targets.Length;i++)cmd.Parameters.Add(parameters[i],SqlDbType.BigInt).Value=targets[i];
            var side=new List<(long,SqlWriteValue,SqlWriteValue,SqlWriteValue,SqlWriteValue)>();
            var procurement=new List<object?[]>();var catalogs=new Dictionary<long,string>();
            long journal,applied;int unique;
            using(var r=cmd.ExecuteReader())
            {
                SqlWriteValue V(int i)=>SqlWriteValue.From(r.IsDBNull(i)?null:r.GetValue(i));
                while(r.Read())side.Add((Convert.ToInt64(r.GetValue(0)),V(1),V(2),V(3),V(4)));
                Need(r.NextResult(),"native_procurement_read");
                while(r.Read())procurement.Add(Enumerable.Range(0,r.FieldCount).Select(i=>r.IsDBNull(i)?null:r.GetValue(i)).ToArray());
                Need(r.NextResult(),"native_catalog_read");
                while(r.Read())catalogs.Add(Convert.ToInt64(r.GetValue(0)),r.GetString(1));
                Need(r.NextResult()&&r.Read(),"native_journal_read");
                journal=r.GetInt64(0);applied=r.GetInt64(1);unique=r.GetInt32(2);
            }
            bool durable=false;
            if(own is {} step)
            {
                using var q=new SqlCommand("""
                    SELECT client_session_id,request_hash,receipt_version,outcome,DATALENGTH(receipt) AS receipt_length,
                        CASE WHEN DATALENGTH(receipt) BETWEEN 1 AND @max THEN receipt END AS receipt_payload,DATALENGTH(notification) AS notification_length,
                        CASE WHEN DATALENGTH(notification) BETWEEN 1 AND @max THEN HASHBYTES('SHA2_256',notification) END AS notification_hash
                    FROM dbo.gmc_write_operations WHERE operation_id=@op
                    """,conn,tx);
                q.Parameters.Add("@max",SqlDbType.Int).Value=SqlWriteReceiptCodec.MaxPayloadBytes;
                q.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=step.Command.Intent.OperationId;
                SqlWriteJournalResult recorded;
                using(var r=q.ExecuteReader(CommandBehavior.SequentialAccess))
                    recorded=SqlWriteReceiptStore.ReadLookup(r,step.Command.Intent);
                durable=recorded.State==SqlWriteJournalState.Recorded&&recorded.Receipt is {} exact&&
                    step.Result.Receipt is {} receipt&&exact.Changes.SequenceEqual(receipt.Changes)&&
                    receipt.GeneratedIdentity is {} artifact&&
                    SqlWriteGeneratedIds.ReadPayload(conn,tx,step.Command.Intent,artifact.Length,default) is {} actual&&actual.AsSpan().SequenceEqual(artifact);
            }
            tx.Commit();return new(graph,native,checkpoint.Cursor,journal,applied,unique,catalogs,side.ToArray(),procurement.ToArray(),durable);
        }
        WaitFor(Idle,"original_authoritative_owner");
        var doc=State("_estimate") as EstimateDocument;
        var basis=State("_scopedEstimateFinancial");
        var original=Member(basis!,"Original") as SqlFinancialGraphOriginal;
        var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        var floor=State("_scopedCursor") as SqlWriteFeedCursor;
        var session=State("_scopedSession") is Guid sid?sid:Guid.Empty;
        Need(doc is {ContractId:20066,Locked:false,MoneyFromStages:false,SmrMode:"sum",Rows.Count:1338}&&
            original is not null&&identity is not null&&floor is not null&&session!=Guid.Empty&&
            ReferenceEquals(floor,State("_scopedIdentityCursor"))&&identity.Owner==original.Identity&&identity.Nonce==nonce&&
            History().Length==0&&Equals(State("_visibleEstimateMode"),"estimate"),"mounted_TVINS");
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var nameCol=grid.Columns.Single(c=>c.SortMemberPath=="name"&&c.Visibility==Visibility.Visible&&!c.IsReadOnly);
        var groupButton=(Button)page.FindName("GroupButton");
        IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T target)yield return target;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        Need(groupButton is {IsLoaded:true,IsVisible:true,IsEnabled:true},"actual_group_button");
        groupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu=PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(s=>s.RootVisual is not Window and not null).SelectMany(s=>Walk<ContextMenu>(s.RootVisual))
            .Single(m=>m.IsOpen&&ReferenceEquals(m.PlacementTarget,groupButton));
        try
        {
            var modes=menu.Items.OfType<MenuItem>().Where(i=>i.IsEnabled&&i.IsCheckable).ToArray();
            Need(modes.Length>=4,"actual_group_choices");
            modes[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        finally{menu.IsOpen=false;}
        page.UpdateLayout();
        Need(Equals(State("_temporaryGroupMode"),EstimateGroups.Same),"actual_combined_position_mode");
        HashSet<long> NativeEligibleRoots()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
            Need(checkpoint.Cursor.ProtocolEpoch==GroupRenameEpoch&&floor!.IsSameCompletedCheckpoint(checkpoint.Cursor),"candidate_native_checkpoint");
            using var cmd=new SqlCommand("""
                SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                WHERE s.contract_id=@doc AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.area_manual IS NULL
                    AND NOT EXISTS(SELECT 1 FROM dbo.positions z WHERE z.parent_id=p.id OR z.stage_src=p.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.act_lines z WHERE z.position_id=p.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.procurement z WHERE z.position_id=p.id AND z.cost_price IS NOT NULL)
                    AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines z WHERE z.position_id=p.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.movements z WHERE z.position_id=p.id);
                """,conn,tx);
            cmd.Parameters.AddWithValue("@doc",document);var roots=new HashSet<long>();
            using(var r=cmd.ExecuteReader())while(r.Read())roots.Add(Convert.ToInt64(r.GetValue(0)));
            tx.Commit();return roots;
        }
        var eligibleNative=NativeEligibleRoots();
        bool SameCapturedIdentity(SqlEstimateIdentityOriginal.Row a,SqlEstimateIdentityOriginal.Row b)=>
            a.Id==b.Id&&a.System==b.System&&a.Parent==b.Parent&&a.StageSource==b.StageSource&&
            a.SourceOwner==b.SourceOwner&&a.Outside==b.Outside&&a.Name.Equals(b.Name)&&a.Unit.Equals(b.Unit)&&
            a.Catalog.Equals(b.Catalog)&&a.Quantity.Equals(b.Quantity)&&a.Manual.Equals(b.Manual)&&
            a.Extra.Equals(b.Extra)&&a.Formulas.Equals(b.Formulas);
        var ready=typeof(EstimateView).GetMethod("CanEditScopedCell",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var physical=doc!.Rows.Where(r=>!r.IsSystem&&!r.IsSub&&!r.OutOfKp).ToDictionary(r=>(long)r.Id);
        var group=grid.Items.OfType<EditableEstimateRow>().Where(r=>r.IsGroup&&r.IsVirtual&&r.Id<0&&r.GroupMemberIds.Count is >=2 and <=5)
            .FirstOrDefault(r=>r.GroupMemberIds.Order().SequenceEqual(identity!.Group(r.GroupKey))&&
                r.GroupMemberIds.All(id=>id>0&&eligibleNative.Contains(id)&&identity.Supports(id,"name")&&!identity.HasChildren(id)&&
                    identity.Rows[id] is { Parent:null, StageSource:null,SourceOwner:null,Outside:false,Manual.Value:null } native&&
                    !SqlEstimateIdentityOriginal.Summary(native)&&
                    native.Name.Value is string n&&n==r.Name&&!string.IsNullOrWhiteSpace(n)&&native.Unit.Value is string u&&u==r.Unit&&
                    physical.TryGetValue(id,out var p)&&p.Name==n&&p.Unit==u&&!p.IsAreaSummary&&
                    !EstimateStatistics.IsWorkName(n)&&Area.AutoArea(n,u).Value is null)&&
                ready.Invoke(page,[r,"name"]) is true);
        Need(group is not null,"actual_supported_complete_group_2_to_5_independent_material_leaves");
        var ids=group!.GroupMemberIds.Order().ToArray();
        var originalGroupKey=group.GroupKey;var oldName=group.Name;var unit=group.Unit;
        var oldQty=group.Source.Qty;var oldAmount=group.Source.Amount;var oldTotals=doc.Totals;
        var input="QA grouped position "+Guid.NewGuid().ToString("N");
        var newGroupKey=EstimateGroups.Key(input,unit);
        var catalogKey=Catalog.Key(input,unit);
        Need(!EstimateStatistics.IsWorkName(input)&&Area.AutoArea(input,unit).Value is null&&identity!.Group(newGroupKey).Length==0,
            "new_unambiguous_name_key");
        var opening=Read(catalogKey,[]);
        Need(opening is {Journal:0,Applied:0,Unique:0}&&opening.Identity.Rows.Count==1248&&
            floor!.IsSameCompletedCheckpoint(opening.Cursor)&&identity.Owner==opening.Identity.Owner&&
            SqlLinkedFinancialGraph.Same(original!.Graph,opening.Graph.Graph)&&
            opening.Identity.Group(originalGroupKey).SequenceEqual(ids)&&opening.Identity.Group(newGroupKey).Length==0&&
            !opening.CatalogKeys.Values.Contains(catalogKey,StringComparer.Ordinal)&&
            ids.All(id=>SameCapturedIdentity(identity.Rows[id],opening.Identity.Rows[id])),"exact_full_native_editor_preimage");
        var oldCatalogs=ids.Select(id=>opening.Identity.Rows[id].Catalog.Value as long?).OfType<long>().Distinct().ToArray();
        Need(oldCatalogs.All(opening.CatalogKeys.ContainsKey),"old_catalog_assignments");
        var expectedChanges=ids.Select(id=>new SqlWriteChange(new(SqlWriteEntity.Position,id,"name"),
            opening.Identity.Rows[id].Name,SqlWriteValue.From(input))).ToArray();
        var preflight=SqlEstimateIdentityCommand.Create(identity,"name",ids,input,Guid.NewGuid(),session,originalGroupKey);
        Need(preflight.Intent.Changes.SequenceEqual(expectedChanges),"common_native_group_command_prepared_exact_targets");
        _=SqlWriteExecutor.Prepare(preflight.Intent,preflight);
        bool partialRejected=false;
        try{_=SqlEstimateIdentityCommand.Create(identity,"name",ids.Skip(1),input,Guid.NewGuid(),session,originalGroupKey);}
        catch(SqlWriteDependencyException){partialRejected=true;}
        Need(partialRejected,"partial_membership_not_accepted");
        Console.WriteLine($"FINALQA_GROUP_RENAME_CANDIDATE count={ids.Length} ids={string.Join(',',ids)} eligible_roots={eligibleNative.Count} partial_refused=true catalog_existing={oldCatalogs.Length}");
        // Consume before even the first typed key. There is no replay if the
        // live editor/receipt is refused, fails or becomes uncertain.
        Directory.CreateDirectory(GroupRenameEvidence);
        using(var consumed=new FileStream(Path.Combine(GroupRenameEvidence,GroupRenameGuid.ToString("N")+".consumed"),
            FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {using var writer=new StreamWriter(consumed,leaveOpen:true);writer.WriteLine($"session={session:D}");writer.Flush();consumed.Flush(true);}
        var sample=new Sample(new Slot(1,"name",group.Id,false)){Input=input};
        bool immediate=Gesture(grid,group,nameCol,sample,enterStarting:()=>{});
        Console.WriteLine($"FINALQA_GROUP_RENAME_EDIT immediate={immediate} ready={sample.Ready} commits={sample.CommitEvents} enter_ms={sample.EnterMs:F2} reason={sample.Reason}");
        WaitFor(Idle,"known_native_terminal");
        var history=History();
        if(history.Length!=1)
        {
            var refused=Read(catalogKey,oldCatalogs);
            Console.WriteLine($"FINALQA_GROUP_RENAME_REFUSED history={history.Length} journal={refused.Journal} graph_unchanged={SqlLinkedFinancialGraph.Same(opening.Graph.Graph,refused.Graph.Graph)}");
            return 1;
        }
        var step=history[0];
        Need(step.Command.Adapter is SqlEstimateIdentityCommand,"existing_group_identity_writer");
        var command=(SqlEstimateIdentityCommand)step.Command.Adapter;
        Need(!step.Result.AlreadyRecorded&&SqlWriteReceipt.IsConfirmed(session,step.Command.Intent,step.Result)&&
            step.Command.Intent.Changes.SequenceEqual(expectedChanges)&&step.Result.Receipt!.GeneratedIdentity is not null,
            "exact_own_full_group_forward_receipt");
        var delta=command.DecodeProof(step.Result.Receipt!.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(step.Command.Intent));
        var saved=Read(catalogKey,oldCatalogs,step);
        var expectedByTarget=expectedChanges.ToDictionary(c=>c.Target,c=>c.Desired);
        bool graphExact=saved.Graph.Graph.OwnerId==opening.Graph.Graph.OwnerId&&
            saved.Graph.Graph.Cells.Count==opening.Graph.Graph.Cells.Count&&opening.Graph.Graph.Cells.All(p=>
                saved.Graph.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(expectedByTarget.GetValueOrDefault(p.Key,p.Value)));
        bool assignments=delta.Keys.Order().SequenceEqual(ids)&&ids.All(id=>
            delta[id].Before==(opening.Identity.Rows[id].Catalog.Value as long?)&&delta[id].After is >0&&
            saved.CatalogKeys.TryGetValue(delta[id].After!.Value,out var key)&&key==catalogKey);
        bool identityExact=assignments&&saved.Identity.Rows.Count==opening.Identity.Rows.Count&&
            opening.Identity.Rows.All(p=>saved.Identity.Rows.TryGetValue(p.Key,out var current)&&current==
                (delta.TryGetValue(p.Key,out var d)?p.Value with {Name=SqlWriteValue.From(input),Catalog=SqlWriteValue.From(d.After)}:p.Value));
        bool preserved=opening.Side.SequenceEqual(saved.Side)&&SameClickProcurement(opening.Procurement,saved.Procurement)&&
            opening.CatalogKeys.All(p=>saved.CatalogKeys.TryGetValue(p.Key,out var value)&&value==p.Value);
        bool complete=saved is {Journal:1,Applied:1,Unique:1,Durable:true}&&graphExact&&identityExact&&preserved&&
            saved.Identity.Group(newGroupKey).SequenceEqual(ids)&&saved.Identity.Group(originalGroupKey).Length==0;
        var currentGroup=grid.Items.OfType<EditableEstimateRow>().SingleOrDefault(r=>r.IsGroup&&r.GroupKey==newGroupKey);
        bool painted=currentGroup is not null&&currentGroup.Name==input&&currentGroup.GroupMemberIds.Order().SequenceEqual(ids)&&
            currentGroup.Source.Qty==oldQty&&currentGroup.Source.Amount==oldAmount&&((EstimateDocument)State("_estimate")!).Totals==oldTotals;
        Console.WriteLine($"FINALQA_GROUP_RENAME_FORWARD exact={complete} graph={graphExact} catalog={assignments} identities={identityExact} preserved={preserved} painted={painted} journal={saved.Journal} member_count={ids.Length}");
        if(!complete||page.FindName("UndoButton") is not Button {IsEnabled:true} undo)return 1;
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(()=>Idle()&&History().Length==0&&History("_scopedRedo").Length==1,"actual_toolbar_own_group_undo");
        var inverse=History("_scopedRedo")[0];
        var final=Read(catalogKey,oldCatalogs,inverse);
        Need(inverse.Command.Adapter is SqlEstimateIdentityCommand&&
            SqlWriteReceipt.IsConfirmed(session,inverse.Command.Intent,inverse.Result)&&inverse.Result.Receipt!.GeneratedIdentity is not null,
            "native_inverse_own_receipt");
        var inverseChanges=expectedChanges.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)).ToArray();
        var reverse=((SqlEstimateIdentityCommand)inverse.Command.Adapter).DecodeProof(inverse.Result.Receipt!.GeneratedIdentity!,
            new SqlWriteGeneratedIds.RequestIdentity(inverse.Command.Intent));
        bool restored=final is {Journal:2,Applied:2,Unique:2,Durable:true}&&inverse.Command.Intent.Changes.SequenceEqual(inverseChanges)&&
            reverse.Keys.Order().SequenceEqual(ids)&&ids.All(id=>reverse[id].Before==delta[id].After&&reverse[id].After==delta[id].Before)&&
            SqlLinkedFinancialGraph.Same(opening.Graph.Graph,final.Graph.Graph)&&
            opening.Identity.Rows.Count==final.Identity.Rows.Count&&opening.Identity.Rows.All(p=>final.Identity.Rows.TryGetValue(p.Key,out var actual)&&actual==p.Value)&&
            opening.Side.SequenceEqual(final.Side)&&SameClickProcurement(opening.Procurement,final.Procurement)&&
            opening.CatalogKeys.All(p=>final.CatalogKeys.TryGetValue(p.Key,out var key)&&key==p.Value)&&
            final.Identity.Group(originalGroupKey).SequenceEqual(ids)&&final.Identity.Group(newGroupKey).Length==0;
        var oldGroup=grid.Items.OfType<EditableEstimateRow>().SingleOrDefault(r=>r.IsGroup&&r.GroupKey==originalGroupKey);
        bool oldPaint=oldGroup is not null&&oldGroup.Name==oldName&&oldGroup.GroupMemberIds.Order().SequenceEqual(ids)&&
            oldGroup.Source.Qty==oldQty&&oldGroup.Source.Amount==oldAmount&&((EstimateDocument)State("_estimate")!).Totals==oldTotals;
        // The shared writer owns assignment, not deletion of dictionary rows.
        // A newly resolved catalog entry may intentionally remain after Undo.
        var retainedNewCatalog=final.CatalogKeys.Count(p=>p.Value==catalogKey);
        Console.WriteLine($"FINALQA_GROUP_RENAME_TERMINAL immediate={immediate} forward_painted={painted} restored={restored} original_group_painted={oldPaint} journal={final.Journal} retained_new_catalog_entries={retainedNewCatalog} no_replay=true");
        return immediate&&painted&&restored&&oldPaint?0:1;
    }
}

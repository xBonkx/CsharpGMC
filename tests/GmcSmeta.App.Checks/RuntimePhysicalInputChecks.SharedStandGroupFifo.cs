using System.Collections;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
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

// A single parameterized positive contour for 804, 828, 834 and 852. It is
// deliberately separate from the historical disposable-copy/J0 selectors.
// No setup DML, schema/adapter activation, arbitrary runtime invocation, or
// alternative writer is admitted here. The managed stand owns the lease,
// verified target, one-shot attempt, setup evidence and per-case run identity.
internal static partial class RuntimePhysicalInputChecks
{
    internal const string SharedStandGroupManifest = "GMC_INPUT_SHARED_STAND_GROUP_MANIFEST";
    internal const string SharedStandGroupManifestSha = "GMC_INPUT_SHARED_STAND_GROUP_SHA256";
    internal static bool SharedStandGroupRequested =>
        Environment.GetEnvironmentVariable(SharedStandGroupManifest) is not null ||
        Environment.GetEnvironmentVariable(SharedStandGroupManifestSha) is not null;
    private const string SharedGroupDatabase = "GmcSmetaPilot_Test_Home_20261224_153318";
    private const int SharedGroupDatabaseId = 193;
    private static readonly Guid SharedGroupDatabaseGuid = Guid.Parse("8e351f6a-2b90-4dc4-be79-558d3593a4b7");
    private static readonly int[] SharedGroupSizes = [2,8,9,17,32,33,127,257];
    private static readonly string[] SharedGroupControls = ["qty","price","work","note","repeat"];
    internal sealed record SharedStandGroupOwner(string FixtureId,string Marker,int ObjectId,int DocumentId,int SystemId,
        Dictionary<int,long[]> Groups,Dictionary<string,long> Controls,double Quantity,double Sale,double Purchase,double Work,
        string? Note,string SetupReceiptSha256,string NativeOwnerSha256);
    internal sealed record SharedGroupCase(string Id,int Card,int Size,string Field,string[] Following,bool Expanded);
    // Only the reviewed common managed runner may construct this after its
    // live native/lease checks. The old command line cannot construct it.
    internal sealed record SharedGroupAdmission(Guid RunId,Guid DatabaseGuid,int DatabaseId,Guid Epoch,long FeedVersion,
        string NativeOwnerSha256);
    internal static SharedGroupCase[] SharedStandGroupCases()
    {
        var cases = new List<SharedGroupCase>();
        foreach(var f in new[]{"qty","price","work_price"})
            cases.Add(new($"804-buy2-{f}",804,2,"purchase_price",[f],false));
        foreach(int size in new[]{2,8})
            cases.Add(new($"828-sale{size}",828,size,"price",["price","qty","work_price"],false));
        foreach(int size in new[]{9,17,32})
            cases.Add(new($"834-buy{size}",834,size,"purchase_price",["note","qty","price","work_price"],true));
        foreach(int size in new[]{33,127,257})
            foreach(var field in new[]{"price","purchase_price","work_price"})
                cases.Add(new($"852-{size}-{field}",852,size,field,["note","qty","price","work_price"],false));
        return cases.ToArray();
    }
    private static void SharedGroupNeed(bool value,string reason)
    { if(!value)throw new InvalidOperationException("SHARED_GROUP_FIFO "+reason+"; no automatic replay"); }
    private static bool SharedGroupHex(string? value,int n) =>
        value?.Length==n && value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');
    private static void SharedGroupKeys(JsonElement value,params string[] exact)
    {
        SharedGroupNeed(value.ValueKind==JsonValueKind.Object,"expected exact object");
        var keys=value.EnumerateObject().Select(x=>x.Name).ToArray();
        SharedGroupNeed(keys.Length==exact.Length&&keys.Distinct(StringComparer.Ordinal).Count()==keys.Length&&
            keys.ToHashSet(StringComparer.Ordinal).SetEquals(exact),"unknown/duplicate/missing payload field");
    }
    internal static SharedStandGroupOwner ReadSharedStandGroupOwner(string path,string expectedSha256)
    {
        SharedGroupNeed(Path.IsPathFullyQualified(path)&&SharedGroupHex(expectedSha256,64),"absolute exact payload/hash required");
        var file=new FileInfo(Path.GetFullPath(path));
        SharedGroupNeed(file.Exists&&file.Length is >0 and <=65536&&
            (file.Attributes&FileAttributes.ReparsePoint)==0,"ordinary bounded managed payload");
        var bytes=File.ReadAllBytes(file.FullName);
        SharedGroupNeed(bytes.LongLength==file.Length&&Convert.ToHexString(SHA256.HashData(bytes)).Equals(expectedSha256,StringComparison.OrdinalIgnoreCase),
            "payload SHA mismatch");
        using var json=JsonDocument.Parse(bytes);
        var root=json.RootElement;
        SharedGroupKeys(root,"schema","fixtureId","ownerMarker","objectId","documentId","systemId","groups","controls",
            "setupReceiptSha256","nativeOwnerSha256","baseline");
        string Str(string key)=>root.GetProperty(key).GetString()??"";
        var fixture=Str("fixtureId");var marker=Str("ownerMarker");
        SharedGroupNeed(Str("schema")=="gmc-forge.managed-group-owner.v1"&&
            Guid.TryParseExact(fixture,"N",out var fid)&&fid!=Guid.Empty&&fixture==fid.ToString("N")&&
            marker=="GMC-QA-MANAGED-"+fixture,"exact managed QA fixture marker");
        int obj=root.GetProperty("objectId").GetInt32(),doc=root.GetProperty("documentId").GetInt32(),sys=root.GetProperty("systemId").GetInt32();
        SharedGroupNeed(obj>0&&doc>0&&sys>0,"positive generated owner identities");
        var groups=root.GetProperty("groups");
        SharedGroupNeed(groups.ValueKind==JsonValueKind.Object,"complete current cohort map");
        var groupKeys=groups.EnumerateObject().Select(x=>x.Name).ToArray();
        var sizes=groupKeys.Select(s=>int.Parse(s,CultureInfo.InvariantCulture)).Order().ToArray();
        SharedGroupNeed(sizes.Length is >=1 and <=8&&sizes.SequenceEqual(SharedGroupSizes.Take(sizes.Length))&&
            groupKeys.Length==groupKeys.Distinct(StringComparer.Ordinal).Count()&&
            groupKeys.ToHashSet(StringComparer.Ordinal).SetEquals(sizes.Select(n=>n.ToString(CultureInfo.InvariantCulture))),
            "complete current phased cohort roster");
        var sets=sizes.ToDictionary(n=>n,n=>groups.GetProperty(n.ToString(CultureInfo.InvariantCulture)).EnumerateArray().Select(x=>x.GetInt64()).ToArray());
        foreach(var (size,ids) in sets)SharedGroupNeed(ids.Length==size&&ids.All(x=>x is >0 and <=int.MaxValue)&&
            ids.SequenceEqual(ids.Distinct().Order()),"complete ordered group membership "+size);
        var controls=root.GetProperty("controls");SharedGroupKeys(controls,SharedGroupControls);
        var one=SharedGroupControls.ToDictionary(k=>k,k=>controls.GetProperty(k).GetInt64(),StringComparer.Ordinal);
        var all=sets.Values.SelectMany(x=>x).Concat(one.Values).ToArray();
        SharedGroupNeed(all.Length==sizes.Sum()+5&&all.All(x=>x is >0 and <=int.MaxValue)&&all.Distinct().Count()==all.Length,"complete disjoint current phased owner");
        var baseValues=root.GetProperty("baseline");SharedGroupKeys(baseValues,"qty","price","purchasePrice","workPrice","note");
        double Number(string key)=>baseValues.GetProperty(key).GetDouble();
        var values=new[]{Number("qty"),Number("price"),Number("purchasePrice"),Number("workPrice")};
        var note=baseValues.GetProperty("note").GetString();
        SharedGroupNeed(values.All(x=>double.IsFinite(x)&&x>0&&x<=1000000)&&
            (note is null||note.Length<=256)&&SharedGroupHex(Str("setupReceiptSha256"),64)&&SharedGroupHex(Str("nativeOwnerSha256"),64),
            "bounded exact owner setup values and digests");
        return new(fixture,marker,obj,doc,sys,sets,one,values[0],values[1],values[2],values[3],note,
            Str("setupReceiptSha256").ToUpperInvariant(),Str("nativeOwnerSha256").ToUpperInvariant());
    }
    // The existing command is merely a fail-closed discoverable selector until
    // DEV-TEST-STAND-02 supplies the reviewed common managed runner binding.
    // It must not pretend the user shared database is a disposable copy.
    internal static int DescribeSharedStandGroupRequest(string? sectionScenario)
    {
        SharedGroupNeed(sectionScenario is null&&Environment.GetEnvironmentVariables().Keys.Cast<string>().All(k=>
            !k.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)||
            k.Equals(SharedStandGroupManifest,StringComparison.OrdinalIgnoreCase)||
            k.Equals(SharedStandGroupManifestSha,StringComparison.OrdinalIgnoreCase)||
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable(k))),"exclusive managed selector");
        var owner=ReadSharedStandGroupOwner(Environment.GetEnvironmentVariable(SharedStandGroupManifest)??"",
            Environment.GetEnvironmentVariable(SharedStandGroupManifestSha)??"");
        Console.WriteLine($"SHARED_GROUP_FIFO BLOCKED managed_target_admission_required=true document={owner.DocumentId} cases={SharedStandGroupCases().Count(x=>owner.Groups.ContainsKey(x.Size))} no_sql=true no_acceptance=true");
        return 2;
    }
    private static string[] SharedGroupNativeFields => ["system_id","parent_id","stage_src","out_of_kp","catalog_item_id",
        "name","unit","qty","price","purchase_price","work_price","note","formulas","area_manual","work_cost","work_sell",
        "cost_note","extra_json","source_row","order","basis","cost_color"];
    private sealed record SharedGroupFrame(Dictionary<(long Id,string Field),object?> Values,string Digest,long FeedVersion);
    // Read the entire exact QA owner, not a few visible rows; field order, SQL
    // NULLs, IDs, physical order and catalog identity are part of the digest.
    private static void RequireSharedGroupConnection(string cs)
    {
        var b=new SqlConnectionStringBuilder(cs);
        SharedGroupNeed(b.InitialCatalog==SharedGroupDatabase&&b.DataSource is ("localhost" or "tcp:localhost,1433")&&
            b.IntegratedSecurity&&string.IsNullOrEmpty(b.UserID)&&string.IsNullOrEmpty(b.Password),"sole approved localhost runtime");
    }
    private static SharedGroupFrame ReadSharedGroupFrame(string cs,string nonce,SharedStandGroupOwner owner,Guid epoch)
    {
        RequireSharedGroupConnection(cs);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using(var verify=new SqlCommand("SELECT CASE WHEN DB_ID()=@id AND DB_NAME()=@db AND EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=@id AND database_guid=@guid) THEN 1 ELSE 0 END",conn){CommandTimeout=5})
        {
            verify.Parameters.AddWithValue("@id",SharedGroupDatabaseId);verify.Parameters.AddWithValue("@db",SharedGroupDatabase);
            verify.Parameters.AddWithValue("@guid",SharedGroupDatabaseGuid);
            SharedGroupNeed(Equals(verify.ExecuteScalar(),1),"sole approved native Test_Home identity");
        }
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,default);
        SharedGroupNeed(checkpoint.Cursor.ProtocolEpoch==epoch&&!checkpoint.Cursor.IsPartial&&!checkpoint.HistoryLost,
            "exact complete runtime snapshot");
        using var guard=new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
              JOIN dbo.systems s ON s.contract_id=c.id AND s.id=@sys
            WHERE DB_ID()=@dbid AND DB_NAME()=@db AND EXISTS(SELECT 1 FROM sys.database_recovery_status
              WHERE database_id=@dbid AND database_guid=@guid)
              AND c.id=@doc AND c.object_id=@obj AND o.archived=0 AND o.name=@marker
              AND c.name=@name AND c.kind=N'kp' AND c.locked=0 AND c.company_id IS NULL
              AND c.stage_of IS NULL AND ISNULL(c.stage_no,0)=0 AND c.stage_rest=0 AND c.base_contract_id IS NULL
              AND c.agreement_id IS NULL AND ISNULL(c.annex_number,N'')=N'' AND c.smr_mode=N'pos'
              AND s.name=@system AND s.parent_id IS NULL AND s.stage_sys_src IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.systems t WHERE t.contract_id=c.id AND t.id<>s.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id OR d.stage_of=c.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND m.[value] IS NOT NULL)
              AND NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.system_id=s.id AND
                  (EXISTS(SELECT 1 FROM dbo.positions q WHERE q.parent_id=p.id) OR EXISTS(SELECT 1 FROM dbo.positions q WHERE q.stage_src=p.id)
                   OR EXISTS(SELECT 1 FROM dbo.procurement z WHERE z.position_id=p.id)
                   OR EXISTS(SELECT 1 FROM dbo.act_lines z WHERE z.position_id=p.id)
                   OR (p.catalog_item_id IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.positions z
                     WHERE z.catalog_item_id=p.catalog_item_id AND z.system_id<>s.id))))
            """,conn,tx){CommandTimeout=15};
        guard.Parameters.AddWithValue("@dbid",SharedGroupDatabaseId);guard.Parameters.AddWithValue("@db",SharedGroupDatabase);
        guard.Parameters.AddWithValue("@guid",SharedGroupDatabaseGuid);guard.Parameters.AddWithValue("@doc",owner.DocumentId);
        guard.Parameters.AddWithValue("@obj",owner.ObjectId);guard.Parameters.AddWithValue("@sys",owner.SystemId);
        guard.Parameters.AddWithValue("@marker",owner.Marker);guard.Parameters.AddWithValue("@name",owner.Marker+"-BASE");
        guard.Parameters.AddWithValue("@system",owner.Marker+"-GROUP-BASE");
        SharedGroupNeed(Equals(guard.ExecuteScalar(),1L),"native exclusive QA document/scope");
        var fields=SharedGroupNativeFields;
        var values=new Dictionary<(long,string),object?>();
        using(var cmd=new SqlCommand("SELECT p.id,"+string.Join(',',fields.Select(f=>"p.["+f+"]"))+
            " FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id",conn,tx){CommandTimeout=15})
        {
            cmd.Parameters.AddWithValue("@doc",owner.DocumentId);
            using var r=cmd.ExecuteReader();
            while(r.Read())
            {
                long id=r.GetInt64(0);
                for(int i=0;i<fields.Length;i++)values.Add((id,fields[i]),r.IsDBNull(i+1)?null:r.GetValue(i+1));
            }
        }
        var ids=owner.Groups.Values.SelectMany(x=>x).Concat(owner.Controls.Values).Order().ToArray();
        SharedGroupNeed(values.Count==ids.Length*fields.Length&&values.Keys.Select(k=>k.Item1).Distinct().Order().SequenceEqual(ids),
            "all exact current physical rows");
        object? V(long id,string f)=>values[(id,f)];
        foreach(long id in ids)
            SharedGroupNeed(Convert.ToInt64(V(id,"system_id"))==owner.SystemId&&V(id,"parent_id") is null&&V(id,"stage_src") is null&&
                Equals(V(id,"out_of_kp"),false)&&Equals(V(id,"unit"),"шт")&&V(id,"formulas") is null&&
                V(id,"area_manual") is null&&V(id,"work_cost") is null&&V(id,"work_sell") is null,
                "ordinary unlinked literal physical root");
        foreach(var (size,set) in owner.Groups)
        {
            SharedGroupNeed(set.All(id=>Equals(V(id,"name"),owner.Marker+"-G"+size.ToString("D3",CultureInfo.InvariantCulture)))&&
                set.Select(id=>V(id,"catalog_item_id")).Distinct().Count()==1,"exact full native group "+size);
        }
        foreach(var (key,id) in owner.Controls)
            SharedGroupNeed(Equals(V(id,"name"),owner.Marker+"-CTRL-"+key.ToUpperInvariant()),"exact independent root "+key);
        // Ordered typed primitives, no culture-dependent formatting. This
        // witness is also the digest format for the managed owner sidecar.
        var canonical=ids.Select(id=>new object?[]{id}.Concat(fields.Select(f=>V(id,f))).ToArray()).ToArray();
        var digest=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical)));
        tx.Commit();
        return new(values,digest,checkpoint.Cursor.Version);
    }
    internal static string ReadSharedStandGroupOwnerSha256(string connection,string nonce,SharedStandGroupOwner owner,Guid epoch) =>
        ReadSharedGroupFrame(connection,nonce,owner,epoch).Digest;
    private static Dictionary<Guid,byte> SharedGroupOwnJournal(string cs,string nonce,Guid session)
    {
        RequireSharedGroupConnection(cs);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var cmd=new SqlCommand("SELECT operation_id,outcome FROM dbo.gmc_write_operations WHERE client_session_id=@session",conn){CommandTimeout=10};
        cmd.Parameters.AddWithValue("@session",session);
        using var r=cmd.ExecuteReader();var result=new Dictionary<Guid,byte>();
        while(r.Read())result.Add(r.GetGuid(0),r.GetByte(1));
        return result;
    }
    private static void SharedGroupCheckBaseline(SharedStandGroupOwner owner,SharedGroupFrame frame)
    {
        SharedGroupNeed(frame.Digest==owner.NativeOwnerSha256,"post-setup complete native owner digest");
        foreach(long id in owner.Groups.Values.SelectMany(x=>x).Concat(owner.Controls.Values))
        {
            foreach(var (field,value) in new (string,object?)[]{("qty",owner.Quantity),("price",owner.Sale),("purchase_price",owner.Purchase),
                ("work_price",owner.Work),("note",owner.Note)})
                SharedGroupNeed(SqlWriteValue.From(value).MatchesNative(frame.Values[(id,field)]),"exact baseline "+field);
        }
    }
    // This is a genuine mounted production EstimateView contour, to be called
    // from the common managed runner only after it has verified its run lease
    // and exact owner. It neither creates/opens a different database nor
    // replaces the FIFO/executor or fabricates a receipt. A positive contour
    // does not alone close the conflict/refusal/unknown-COMMIT criteria.
    internal static int RunSharedStandGroupCase(EstimateView page,string connection,string nonce,SharedStandGroupOwner owner,
        SharedGroupAdmission admission,string caseId)
    {
        RequireSharedGroupConnection(connection);
        SharedGroupNeed(admission.RunId!=Guid.Empty&&admission.DatabaseGuid==SharedGroupDatabaseGuid&&admission.DatabaseId==SharedGroupDatabaseId&&
            admission.Epoch!=Guid.Empty&&admission.NativeOwnerSha256==owner.NativeOwnerSha256,
            "reviewed exact managed Test_Home admission");
        var test=SharedStandGroupCases().Single(x=>x.Id==caseId&&owner.Groups.ContainsKey(x.Size));
        object? State(string field)=>Member(page,field);
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string field)=>
            State(field) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        void Until(Func<bool> done,string name){Program.PumpUntil(()=>Unsafe()||done(),name);SharedGroupNeed(!Unsafe(),name+" refused");}
        var opening=ReadSharedGroupFrame(connection,nonce,owner,admission.Epoch);
        SharedGroupCheckBaseline(owner,opening);
        SharedGroupNeed(opening.FeedVersion==admission.FeedVersion&&Idle()&&!Unsafe()&&
            State("_estimate") is EstimateDocument {Locked:false,MoneyFromStages:false} doc&&doc.ContractId==owner.DocumentId&&
            State("_scopedEstimateIdentity") is SqlEstimateIdentityOriginal identity&&identity.Nonce==nonce&&
            identity.Owner is {Kind:"kp",Schema32Fixture:true,Locked:false,StageOf:null,AgreementId:null,CompanyId:null,BaseContractId:null}&&
            identity.Owner.ContractId==owner.DocumentId&&identity.Rows.Count==owner.Groups.Values.Sum(ids=>ids.Length)+5&&
            State("_scopedCursor") is SqlWriteFeedCursor {IsPartial:false} cursor&&cursor.ProtocolEpoch==admission.Epoch&&
            State("_scopedSession") is Guid session0&&session0!=Guid.Empty&&
            History("_scopedUndo").Length==0,"exact mounted owner/session with no pending own Undo");
        var baselineDoc=(EstimateDocument)State("_estimate")!;
        var session=(Guid)State("_scopedSession")!;
        var journalStart=SharedGroupOwnJournal(connection,nonce,session);
        Dictionary<Guid,byte> NewJournal()
        {
            var current=SharedGroupOwnJournal(connection,nonce,session);
            SharedGroupNeed(journalStart.All(p=>current.TryGetValue(p.Key,out byte v)&&v==p.Value),"prior own journal immutable");
            return current.Where(p=>!journalStart.ContainsKey(p.Key)).ToDictionary(p=>p.Key,p=>p.Value);
        }
        var grid=(DataGrid)page.FindName("EstimateGrid");
        Window.GetWindow(page)?.Activate();page.UpdateLayout();
        if(page.FindName("PurchaseToggle") is CheckBox {IsVisible:true,IsEnabled:true} purchase)purchase.IsChecked=true;
        var button=(Button)page.FindName("GroupButton");
        SharedGroupNeed(button.IsEnabled&&button.IsVisible,"actual group menu entry");
        MenuItem Choose(string title)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu=PresentationSource.CurrentSources.OfType<PresentationSource>()
                .Where(x=>x.RootVisual is not Window and not null).SelectMany(x=>Walk(x.RootVisual!))
                .OfType<ContextMenu>().Single(x=>x.IsOpen&&ReferenceEquals(x.PlacementTarget,button));
            var item=menu.Items.OfType<MenuItem>().Single(x=>x.IsEnabled&&
                (x.Header?.ToString()??"").Contains(title,StringComparison.OrdinalIgnoreCase));
            try{item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}finally{menu.IsOpen=false;}
            page.UpdateLayout();return item;
        }
        static IEnumerable<DependencyObject> Walk(DependencyObject root)
        { yield return root;for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Walk(VisualTreeHelper.GetChild(root,i)))yield return child; }
        _=Choose("Одинаковые позиции вместе");
        EditableEstimateRow Group()=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsGroup&&
            r.GroupMemberIds.Order().SequenceEqual(owner.Groups[test.Size]));
        EditableEstimateRow Root(long id)=>grid.Items.OfType<EditableEstimateRow>().Single(r=>!r.IsVirtual&&!r.IsGroup&&!r.IsSystem&&!r.IsSub&&r.Id==id);
        SharedGroupNeed(Equals(State("_temporaryGroupMode"),EstimateGroups.Same),"actual same grouping");
        if(test.Expanded&&Group().IsCollapsed)_=Choose("Развернуть");
        SharedGroupNeed(!test.Expanded||!Group().IsCollapsed,"expanded actual group");
        long Control(string field)=>owner.Controls[field=="work_price"?"work":field];
        string Input(string field)=>field switch
        { "qty"=>(owner.Quantity+1).ToString("0.##########",CultureInfo.InvariantCulture),
          "price"=>(owner.Sale+2).ToString("0.##########",CultureInfo.InvariantCulture),
          "purchase_price"=>(owner.Purchase+2).ToString("0.##########",CultureInfo.InvariantCulture),
          "work_price"=>(owner.Work+1).ToString("0.##########",CultureInfo.InvariantCulture),
          "note"=>owner.Marker+"-NOTE-"+admission.RunId.ToString("N"),_=>throw new InvalidOperationException("unregistered field") };
        var saleBefore=Group().DisplayAmountText;
        var steps=new List<(long[] Ids,string Field,string Text,EditableEstimateRow Row)>{(owner.Groups[test.Size],test.Field,Input(test.Field),Group())};
        steps.AddRange(test.Following.Select(f=>(new[]{Control(f)},f,Input(f),Root(Control(f)))));
        DataGridColumn Column(string f)=>grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&!c.IsReadOnly&&RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath)==f);
        string Display(EditableEstimateRow row,string f)=>f=="work_price"?row.PreviewWorkText:Displayed(row,f);
        SqlWritePreparedCommand[] Accepted()
        {
            var burst=State("_scopedCellBurst");
            return burst is not null&&Member(burst,"Accepted") is IEnumerable list?
                list.Cast<object>().Select(e=>Member(e,"Command")).OfType<SqlWritePreparedCommand>().ToArray():[];
        }
        bool CommandExact(SqlWritePreparedCommand command,(long[] Ids,string Field,string Text,EditableEstimateRow Row) step)
        {
            var changed=command.Intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)).ToArray();
            object desired=step.Field=="note"?step.Text:double.Parse(step.Text,CultureInfo.InvariantCulture);
            return command.Intent.ClientSessionId==session&&command.Intent.ProtocolEpoch==admission.Epoch&&
                changed.Length==step.Ids.Length&&changed.Select(c=>c.Target.Id).Order().SequenceEqual(step.Ids.Order())&&
                changed.All(c=>c.Target.Entity==SqlWriteEntity.Position&&c.Target.Field==step.Field&&c.Expected.MatchesNative(opening.Values[(c.Target.Id,step.Field)])&&
                    c.Desired.MatchesNative(desired))&&(step.Ids.Length==1||command.Intent.AtomicGroupId is not null&&
                    command.Adapter is SqlPurchasePriceKeyCommand);
        }
        // Compute canonical money outside the timed dispatcher gestures, never
        // inject these values into production rows. Purchase and note do not
        // alter the client total.
        var moneyEdits=steps.Where(s=>EstimateEditPreview.AffectsMoney(s.Field))
            .SelectMany(s=>s.Ids.Select(id=>new EstimateEditPreview.Edit(checked((int)id),s.Field,s.Text))).ToArray();
        var expectedMoney=EstimateEditPreview.TryCreate(baselineDoc,moneyEdits);
        SharedGroupNeed(expectedMoney is not null,"canonical money projection available");
        using(var holdConnection=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var holdTx=holdConnection.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) JOIN dbo.systems s ON s.id=p.system_id WHERE p.id=@id AND s.contract_id=@doc AND p.parent_id IS NULL",holdConnection,holdTx){CommandTimeout=5};
                hold.Parameters.AddWithValue("@id",steps[0].Ids[0]);hold.Parameters.AddWithValue("@doc",owner.DocumentId);
                SharedGroupNeed(Convert.ToInt64(hold.ExecuteScalar())==steps[0].Ids[0],"own QA native held row");
                for(int i=0;i<steps.Count;i++)
                {
                    var step=steps[i];var column=Column(step.Field);var watch=Stopwatch.StartNew();
                    // Group preparation may be asynchronous. Observe real
                    // WPF click/typing/Enter and its actual immutable commands,
                    // not a fabricated immediate model or synthetic editor.
                    SharedGroupNeed(SharedGroupGesture(grid,step.Row,column,step.Text),"actual editor/Enter "+step.Field);
                    Until(()=>Accepted().Length>=i+1&&MatchesText(step.Field,Display(step.Row,step.Field),step.Text),"pre-ACK exact group/scalar paint");
                    var accepted=Accepted();
                    var burst=State("_scopedCellBurst");
                    SharedGroupNeed(accepted.Length==i+1&&CommandExact(accepted[i],step)&&History("_scopedUndo").Length==0&&
                        burst is not null&&Member(burst,"Accepted") is IEnumerable actual&&
                        actual.Cast<object>().Count()==i+1&&actual.Cast<object>().All(e=>Member(e,"Completion") is Task {IsCompleted:false}),
                        "ordered exact admission and incomplete actual receipts before first native ACK");
                    if(i==0&&test.Field=="purchase_price")SharedGroupNeed(Group().DisplayAmountText==saleBefore,"group client amount unchanged by purchase");
                    if(i==0&&test.Expanded)
                    {
                        var realized=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsGroup&&!r.IsVirtual&&steps[0].Ids.Contains(r.Id)&&
                            grid.ItemContainerGenerator.ContainerFromItem(r) is DataGridRow visual&&ReferenceEquals(visual.Item,r)).ToArray();
                        SharedGroupNeed(realized.Length>0&&realized.All(r=>MatchesText(step.Field,Display(r,step.Field),step.Text)),"realized expanded group members reflect admitted value");
                        Console.WriteLine($"SHARED_GROUP_REALIZED case={caseId} realized={realized.Length} recycling=NOT_EXERCISED");
                    }
                    Console.WriteLine($"SHARED_GROUP_INPUT case={caseId} ordinal={i+1} size={step.Ids.Length} field={step.Field} local_ms={watch.Elapsed.TotalMilliseconds:F2}");
                }
                using var wait=new SqlCommand("SELECT COUNT_BIG(*) FROM sys.dm_exec_requests WHERE database_id=DB_ID() AND blocking_session_id=@@SPID",holdConnection,holdTx){CommandTimeout=5};
                SharedGroupNeed(Convert.ToInt64(wait.ExecuteScalar())>0,"genuine native SQL wait");
                var total=(TextBlock)page.FindName("TotalText");
                SharedGroupNeed(total.IsVisible&&MatchesText("price",total.Text,expectedMoney!.Totals.Total.ToString(CultureInfo.InvariantCulture)),
                    "canonical UI document total before held ACK");
            }
            finally{holdTx.Rollback();}
        }
        Until(Idle,"terminal native group receipts");
        var history=History("_scopedUndo");
        SharedGroupNeed(history.Length==steps.Count&&history.Select(x=>x.Command.Intent.OperationId).Distinct().Count()==steps.Count&&
            history.Zip(steps).All(p=>CommandExact(p.First.Command,p.Second)&&SqlWriteReceipt.IsConfirmed(session,p.First.Command.Intent,p.First.Result)),
            "separate own FIFO receipts");
        void ExactNativePrefix(int count)
        {
            var applied=ReadSharedGroupFrame(connection,nonce,owner,admission.Epoch);
            var expected=steps.Take(count).SelectMany(s=>s.Ids.Select(id=>((id,s.Field),s.Field=="note"?(object?)s.Text:double.Parse(s.Text,CultureInfo.InvariantCulture))))
                .ToDictionary(x=>x.Item1,x=>x.Item2);
            SharedGroupNeed(applied.Values.Count==opening.Values.Count&&opening.Values.All(x=>applied.Values.TryGetValue(x.Key,out var actual)&&
                SqlWriteValue.From(expected.TryGetValue(x.Key,out var desired)?desired:x.Value).MatchesNative(actual)),
                "complete native owner prefix and collateral fields "+count);
        }
        ExactNativePrefix(steps.Count);
        var journal=NewJournal();
        SharedGroupNeed(journal.Count==steps.Count&&history.All(x=>journal.TryGetValue(x.Command.Intent.OperationId,out byte outcome)&&outcome==1),
            "native one receipt for each actual operation");
        for(int i=steps.Count-1;i>=0;i--)
        {
            SharedGroupNeed(page.FindName("UndoButton") is Button {IsEnabled:true},"actual own Undo enabled");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(()=>Idle()&&History("_scopedUndo").Length==i,"own independent Undo");
            SharedGroupNeed(History("_scopedRedo").Length==steps.Count-i,"exact own inverse ordering");
            ExactNativePrefix(i); // inverse settles independently, not merely final equality
        }
        var restored=ReadSharedGroupFrame(connection,nonce,owner,admission.Epoch);
        var finalJournal=NewJournal();
        SharedGroupNeed(restored.Digest==opening.Digest&&finalJournal.Count==2*steps.Count&&
            finalJournal.All(p=>p.Value==1)&&journal.Keys.All(finalJournal.ContainsKey),"own inverses restore exact entire QA owner");
        Console.WriteLine($"SHARED_GROUP_FIFO POSITIVE_CONTOUR case={caseId} card={test.Card} held=true accepted={steps.Count} own_receipts={steps.Count} undo={steps.Count} native_owner_restored=true unknown_commit=NOT_EXERCISED peer_conflict=NOT_EXERCISED bulk_transport_trace=NOT_EXERCISED result=PARTIAL");
        return 2; // The literal acceptance also requires real negative/fault contours.
    }
    private static bool SharedGroupGesture(DataGrid grid,EditableEstimateRow row,DataGridColumn column,string text)
    {
        // Reuse the stock routed mouse/text/Enter primitives. Group money and
        // work price need a separate postimage observer because the legacy
        // scalar Gesture helper cannot read PreviewWorkText and requires
        // synchronous paint before an asynchronously prepared group is ready.
        grid.ScrollIntoView(row,column);grid.UpdateLayout();
        var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
        if(cell is null)return false;
        bool success=false;
        try
        {
            GridEditingChecks.Click(cell,1);
            bool Current()=>ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column);
            if(!Current()||!cell.IsKeyboardFocusWithin||cell.IsEditing)return false;
            var first=GridEditingChecks.TypeAtCell(cell,text[..1]);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            if(!first.Handled||editor is not {IsKeyboardFocusWithin:true,IsReadOnly:false}||editor.Text!=text[..1]||!Current())return false;
            if(text.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor,text[1..]));
            if(!Current()||editor.Text!=text)return false;
            int commits=0;bool canceled=false;
            void Observe(object? _,DataGridCellEditEndingEventArgs e)
            { if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,column)&&e.EditAction==DataGridEditAction.Commit){commits++;canceled|=e.Cancel;} }
            grid.CellEditEnding+=Observe;
            try{ScopedEnterHarness.Enter(grid);}
            finally{grid.CellEditEnding-=Observe;}
            success=commits==1&&!canceled&&!cell.IsEditing&&GridEditInteraction.EditingCellContent(grid) is null;
            return success;
        }
        finally
        {
            // Cancel only an unsubmitted local draft; never undo an uncertain
            // committed result, and never retry a refused gesture.
            if(!success&&(GridEditInteraction.EditingCellContent(grid) is not null||GridEditInteraction.HasPendingEdit(grid)))
            {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
        }
    }
}

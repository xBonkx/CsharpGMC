using System.Data;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A genuine, reviewed 12-row ordinary KP from the uploaded test backup.
// Real routed Insert with the standard protected generated ID and own history.
// No test business setup, no alternate writer, no unknown replay.
internal static class RuntimeFinalQaBlankInsertChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_BLANK_INSERT_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_BlankInsert_20261227C",Deployment="abc1a74e66014fde844ab5fbe775ffb1";
    private static readonly Guid DatabaseGuid=Guid.Parse("19761880-a161-4e75-b1f2-7f410db7c885"), Epoch=Guid.Parse("4ac95ab4-26f0-4024-bdf2-a00d89f0eaf4");
    private const int Document=30073,ObjectId=10020,CompanyId=2,SystemId=42968,Positions=12;
    private const long Anchor=71176;
    private const int InsertOrder=2;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalQABlankInsertC-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? F(object? instance,string field)=>instance?.GetType().GetField(field,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(field,Members)?.GetValue(instance);
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_BLANK_INSERT: "+why+"; no replay");
    }
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&
            guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath),
            "exact fresh BlankInsert C required");
    }
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual control "+name);
    private static long Id(Dictionary<string,object?> row)=>SqlInteger.RequireInt64(row["id"]);
    private static long Num(Dictionary<string,object?> row,string field)=>SqlInteger.RequireInt64(row[field]);
    private static bool SameScalar(object? before,object? after)=>before switch
    {
        double d=>after is double x&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(x),
        float f=>after is float x&&BitConverter.SingleToInt32Bits(f)==BitConverter.SingleToInt32Bits(x),
        byte[] bytes=>after is byte[] other&&bytes.SequenceEqual(other),
        _=>Equals(before,after)
    };
    private sealed record Journal(byte[] Hash,int Version,byte Outcome,byte[]? Receipt,byte[]? Artifact);
    private sealed record Image(CellWriteBaseline Raw,EstimateDocument Dto,SqlWriteFeedCursor Cursor,
        Dictionary<Guid,Journal> Journal,long[] Counts,IReadOnlySet<string> Kinds,long? VerifiedId);

    private static Image Read(string cs,string nonce,Guid session,SqlRootPositionInsertCommand? root=null)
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
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial&&kinds.Contains(SqlRootPositionInsertCommand.FixtureKind)&&
            !kinds.Contains("fixture32_kp_copy")&&!kinds.Contains("fixture32_kp_rate_transfer")&&
            !kinds.Contains("fixture32_area_by_system")&&!kinds.Contains("fixture32_empty_kp_to_trash")&&
            SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default),"wrong native insertion capability/generated slot");
        var raw=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,Document,default)??
            throw new InvalidOperationException("native exact owner snapshot absent");
        var dto=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true).GetAwaiter().GetResult();
        var journal=new Dictionary<Guid,Journal>();
        using(var cmd=new SqlCommand("""
            SELECT operation_id,request_hash,receipt_version,outcome,receipt,generated_identity,client_session_id
            FROM dbo.gmc_write_operations ORDER BY operation_id;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.contracts),
              (SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id<>@doc),
              (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id<>@doc),
              (SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.act_lines),
              (SELECT COUNT_BIG(*) FROM dbo.procurement),(SELECT COUNT_BIG(*) FROM dbo.movements),
              (SELECT COUNT_BIG(*) FROM dbo.shipment_lines),
              (SELECT COUNT_BIG(*) FROM dbo.agreement_migration_links),
              (SELECT COUNT_BIG(*) FROM
               (SELECT p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
                 WHERE s.contract_id=@doc AND (p.stage_src IS NOT NULL OR p.parent_id IS NOT NULL OR p.out_of_kp=1)
                UNION SELECT p.id FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                  JOIN dbo.positions x ON x.parent_id=p.id WHERE s.contract_id=@doc
                UNION SELECT p.id FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                  JOIN dbo.positions x ON x.stage_src=p.id WHERE s.contract_id=@doc
                UNION SELECT p.id FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                  JOIN dbo.act_lines a ON a.position_id=p.id WHERE s.contract_id=@doc
                UNION SELECT p.id FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                  JOIN dbo.procurement q ON q.position_id=p.id WHERE s.contract_id=@doc
                UNION SELECT p.id FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                  JOIN dbo.movements m ON m.position_id=p.id WHERE s.contract_id=@doc
                UNION SELECT p.id FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                  JOIN dbo.shipment_lines x ON x.position_id=p.id WHERE s.contract_id=@doc) dependency_ids),
              (SELECT COUNT_BIG(*) FROM dbo.contracts c WHERE c.stage_of=@doc OR c.base_contract_id=@doc),
              (SELECT COUNT_BIG(*) FROM dbo.acts a WHERE a.contract_id=@doc),
              (SELECT COUNT_BIG(*) FROM dbo.agreement_migration_links m WHERE m.document_id=@doc);
            """,conn,tx))
        {
            cmd.Parameters.AddWithValue("@doc",Document);
            using var r=cmd.ExecuteReader();
            while(r.Read())
                Need(r.GetGuid(6)==session&&journal.TryAdd(r.GetGuid(0),new((byte[])r.GetValue(1),r.GetInt32(2),r.GetByte(3),
                    r.IsDBNull(4)?null:(byte[])r.GetValue(4),r.IsDBNull(5)?null:(byte[])r.GetValue(5)))&&journal.Count<=4,
                    "foreign or ambiguous journal");
            Need(r.NextResult()&&r.Read(),"missing raw independent counts");
            var counts=Enumerable.Range(0,r.FieldCount).Select(r.GetInt64).ToArray();
            Need(!r.Read()&&!r.NextResult(),"ambiguous native counts");
            r.Close();
            long? verified=root is null?null:root.RemovesRoot?root.ReadRemovedId(conn,tx):root.ReadCreatedId(conn,tx);
            tx.Commit();
            return new(raw,dto,cursor,journal,counts,kinds,verified);
        }
    }

    private static bool Blank(Dictionary<string,object?> row)=>
        Num(row,"system_id")==SystemId&&Num(row,"order")==InsertOrder&&
        row["qty"] is double qty&&BitConverter.DoubleToInt64Bits(qty)==BitConverter.DoubleToInt64Bits(1d)&&
        row["price"] is double price&&BitConverter.DoubleToInt64Bits(price)==0&&!SqlFlag.Require(row["out_of_kp"])&&
        row["unit"] is "\u0448\u0442"&&
        new[]{"parent_id","stage_src","catalog_item_id","purchase_price","work_price","work_cost","work_sell","source_row","area_manual"}
            .All(field=>row[field] is null)&&
        new[]{"num","basis","name","note","formulas","extra_json","cost_note","cost_color"}.All(field=>row[field] is "");

    private static bool SameRaw(CellWriteBaseline before,CellWriteBaseline after,long? created)
    {
        if(before.ContractId!=after.ContractId||before.Context!=after.Context||
            !before.Snapshot.TableNames.ToHashSet().SetEquals(after.Snapshot.TableNames))return false;
        foreach(var table in before.Snapshot.TableNames)
        {
            var a=before.Snapshot.Rows(table);var b=after.Snapshot.Rows(table);
            if(table=="positions")
            {
                var wanted=a.ToDictionary(Id);var got=b.ToDictionary(Id);
                if(got.Count!=wanted.Count+(created.HasValue?1:0) ||
                    created is long id&&(wanted.ContainsKey(id)||!got.TryGetValue(id,out var blank)||!Blank(blank)))return false;
                foreach(var (key,row) in wanted)
                {
                    if(!got.TryGetValue(key,out var actual)||actual.Count!=row.Count||
                        !row.All(pair=>actual.TryGetValue(pair.Key,out var value)&&
                           (created.HasValue&&pair.Key=="order"&&Num(row,"order")>=InsertOrder
                              ? SameScalar(checked((int)Num(row,"order")+1),value):SameScalar(pair.Value,value))))return false;
                }
            }
            else
            {
                if(a.Count!=b.Count)return false;
                for(int i=0;i<a.Count;i++)
                    if(a[i].Count!=b[i].Count||!a[i].All(pair=>b[i].TryGetValue(pair.Key,out var value)&&SameScalar(pair.Value,value)))return false;
            }
        }
        return true;
    }
    private static (RowKind Kind,int NativeId) RowKey(EstimateRow row)
    {
        Need(row.SystemId>0&&(row.Kind switch {RowKind.System=>row.Id==0,RowKind.Position=>row.Id>0,_=>false}),
            "invalid physical identity in DTO");
        return(row.Kind,row.IsSystem?row.SystemId:row.Id);
    }
    private static bool SameShown(EstimateRow a,EstimateRow b)=>
        a.Kind==b.Kind&&a.Id==b.Id&&a.SystemId==b.SystemId&&a.ParentSystemId==b.ParentSystemId&&a.ParentPositionId==b.ParentPositionId&&
        a.Level==b.Level&&a.SortKey==b.SortKey&&a.Num==b.Num&&a.IsSub==b.IsSub&&a.IsAreaSummary==b.IsAreaSummary&&a.OutOfKp==b.OutOfKp&&
        a.Name==b.Name&&a.Unit==b.Unit&&a.Qty==b.Qty&&a.Price==b.Price&&a.PurchasePrice==b.PurchasePrice&&a.WorkPrice==b.WorkPrice&&
        a.Amount==b.Amount&&a.Formulas==b.Formulas&&a.Note==b.Note&&a.AreaManual==b.AreaManual;

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,
            Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual main missing");
        object? M(string name)=>F(page,name);
        var session=(Guid)M("_scopedSession")!;
        var grid=Named<DataGrid>(page,"EstimateGrid");var undo=Named<Button>(page,"UndoButton");var redo=Named<Button>(page,"RedoButton");
        bool Current()=>main.IsCurrentEstimatePage(Document,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate")&&Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible;
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Quiescent()=>Current()&&!Failed()&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            !page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_initialEstimateOpening") is null;
        bool Idle()=>Quiescent()&&page.CanTransferDocument;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void WaitFor(string label,Func<bool> ready)
        {
            try{Program.PumpUntil(()=>Failed()||ready(),label);}
            finally{if(Failed()||!ready())Console.WriteLine($"FINAL_QA_BLANK_INSERT_WAIT phase={label} current={Current()} idle={Idle()} "+
                $"guard={page.CanTransferDocument} recovery={page.HasCellRecovery} nested={page.HasNestedCacheActivity} "+
                $"prewarm={M("_materialsPrewarmScheduled")} status=<{Named<TextBlock>(main,"StatusText").Text}>");}
            Need(!Failed()&&ready(),label);
        }
        WaitFor("initial clean exact owner",Idle);
        var baseline=Read(cs,nonce,session);
        var rows=baseline.Raw.Snapshot.Rows("positions").ToDictionary(Id);
        var header=baseline.Raw.Snapshot.Rows("contract").Single();var system=baseline.Raw.Snapshot.Rows("systems").Single();
        var original=rows.OrderBy(r=>Num(r.Value,"order")).Select(r=>r.Key).ToArray();
        Need(session!=Guid.Empty&&baseline.Journal.Count==0&&baseline.Counts[0]==53&&baseline.Counts.Skip(9).All(x=>x==0)&&
            rows.Count==Positions&&original.SequenceEqual(new long[]{71178,71176,71174,71182,71181,71175,71186,71177,71179,71185,71187,71180})&&
            original.Select((id,i)=>Num(rows[id],"order")==i).All(x=>x)&&Id(system)==SystemId&&Num(system,"contract_id")==Document&&
            Num(system,"order")==0&&system["parent_id"] is null&&system["stage_sys_src"] is null&&
            Id(header)==Document&&Num(header,"object_id")==ObjectId&&Num(header,"company_id")==CompanyId&&
            header["kind"] is "kp"&&header["form"] is ""&&!SqlFlag.Require(header["locked"])&&header["stage_of"] is null&&
            header["agreement_id"] is null&&header["base_contract_id"] is null&&header["m2_mode"] is ""&&
            rows.Values.All(row=>Num(row,"system_id")==SystemId&&row["parent_id"] is null&&row["stage_src"] is null&&
               row["formulas"] is (null or "" or "{}")&&row["extra_json"] is (null or "" or "{}"))&&
            baseline.Raw.Snapshot.Rows("procurement").Count==0&&History().Length==0&&History(false).Length==0,
            "exact genuine ordinary insert source differs");
        Need(M("_scopedPositionInsertOriginals") is IReadOnlyDictionary<long,SqlRootPositionInsertCommand.Original> basis&&
            basis.TryGetValue(SystemId,out var owner)&&owner.RequiresProtectedIdentity&&
            owner.Identity is {ContractId:Document,ObjectId:ObjectId,CompanyId:CompanyId,
               Kind:"kp",Form:"",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}&&
            owner.Identity.ProtocolEpoch==Epoch&&owner.Members is {Count:Positions} members&&
            members.OrderBy(e=>e.Order).Select(e=>e.Id).SequenceEqual(original)&&members.All(e=>e.ParentId is null&&e.StageSource is null),
            "exact mounted native protected insert basis absent");

        long[] Shown()=>grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsVirtual)
            .Select(r=>(long)r.Id).ToArray();
        long[] Expected(long? id)=>id is long created?original.Take(InsertOrder).Append(created).Concat(original.Skip(InsertOrder)).ToArray():original;
        Image Frame(int count,long? created,SqlRootPositionInsertCommand? root=null)
        {
            var actual=Read(cs,nonce,session,root);
            Need(actual.Journal.Count==count&&actual.Kinds.SetEquals(baseline.Kinds)&&actual.Counts.SequenceEqual(baseline.Counts)&&
                SameRaw(baseline.Raw,actual.Raw,created)&&M("_scopedCursor") is SqlWriteFeedCursor cursor&&
                cursor.IsSameCompletedCheckpoint(actual.Cursor)&&M("_estimate") is EstimateDocument shown&&
                shown.ContractId==Document&&shown.Totals==actual.Dto.Totals&&shown.Rows.Count==actual.Dto.Rows.Count&&
                actual.Dto.Totals==(baseline.Dto.Totals with {Positions=baseline.Dto.Totals.Positions+(created.HasValue?1:0)})&&
                actual.Dto.Positions==Positions+(created.HasValue?1:0),"exact native raw owner/order/financial readback differs");
            var map=((EstimateDocument)M("_estimate")!).Rows.ToDictionary(RowKey);
            Need(actual.Dto.Rows.All(row=>map.TryGetValue(RowKey(row),out var visible)&&SameShown(visible,row)),
                "actual visible row DTO values/order/identity differ");
            Need(Shown().SequenceEqual(Expected(created))&&!grid.Items.OfType<EditableEstimateRow>().Any(r=>r.IsPendingInsert),
                "actual grid physical IDs/order or stale pending draft differs");
            Console.WriteLine($"FINAL_QA_BLANK_INSERT_FRAME journal={count} created={created} physical={Shown().Length} totals_exact=true");
            return actual;
        }
        Frame(0,null);
        var pivot=grid.Items.OfType<EditableEstimateRow>().Single(r=>!r.IsSystem&&!r.IsVirtual&&r.Id==Anchor);
        var number=grid.Columns.Single(c=>c.SortMemberPath=="number"&&c.Visibility==Visibility.Visible&&c.IsReadOnly);
        main.Activate();grid.ScrollIntoView(pivot,number);grid.UpdateLayout();
        grid.SelectedItems.Clear();grid.CurrentCell=new DataGridCellInfo(pivot,number);grid.SelectedItem=pivot;
        var cell=ScopedEnterHarness.VisibleCell(grid,pivot,number)??throw new InvalidOperationException("actual current cell not realized");
        cell.Focus();Keyboard.Focus(cell);
        // Scoped Insert is a structural shortcut, not an editing/clipboard
        // shortcut. Probe the same route as the real PreviewKeyDown handler.
        var keyboardTarget=ContextMenuTarget.KeyboardCell(grid);
        bool keyboard=keyboardTarget.IsValid&&ReferenceEquals(keyboardTarget.Item,pivot)&&
            ReferenceEquals(keyboardTarget.Column,number);
        bool action=(bool)typeof(EstimateView).GetMethod("BlankInsertActionReady",Members)!
            .Invoke(page,new object?[]{pivot,false})!;
        bool idle=Idle(),focus=grid.IsKeyboardFocusWithin,selected=grid.SelectedItems.Count==1&&
            ReferenceEquals(grid.SelectedItem,pivot)&&ReferenceEquals(grid.CurrentItem,pivot),
            noEdit=!GridEditInteraction.HasPendingEdit(grid),modifiers=Keyboard.Modifiers==ModifierKeys.None;
        Console.WriteLine($"FINAL_QA_BLANK_INSERT_ADMISSION idle={idle} actual_blank_action={action} keyboard_cell={keyboard} "+
            $"focus={focus} selected_current={selected} no_edit={noEdit} no_modifiers={modifiers} "+
            $"focus_type={Keyboard.FocusedElement?.GetType().Name??"none"}");
        Need(idle&&action&&focus&&keyboard&&selected&&noEdit&&modifiers,
            "actual routed Insert admission refused");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,SystemId,Anchor,Session=session,StartedUtc=DateTime.UtcNow});

        bool draftSeen=false,draftExact=true;double draftMs=-1;
        var watch=Stopwatch.StartNew();
        var collection=grid.ItemsSource as INotifyCollectionChanged??throw new InvalidOperationException("actual visible collection not observable");
        NotifyCollectionChangedEventHandler onChange=(_,args)=>
        {
            if(args.NewItems?.OfType<EditableEstimateRow>().FirstOrDefault(r=>r.IsPendingInsert) is not {} pending)return;
            draftSeen=true;draftMs=watch.Elapsed.TotalMilliseconds;
            if(grid.ItemsSource is not IEnumerable<EditableEstimateRow> mounted){draftExact=false;return;}
            var visible=mounted.ToArray();
            int at=Array.IndexOf(visible,pending);
            draftExact&=pending.Id<0&&pending.IsVirtual&&!pending.IsSystem&&pending.Source.SystemId==SystemId&&
                pending.Source.ParentPositionId is null&&pending.Source.Name==""&&pending.Source.Unit=="\u0448\u0442"&&
                pending.Source.Qty==1m&&pending.Source.Price==0m&&pending.Source.PurchasePrice is null&&
                at>0&&visible[at-1].Id==Anchor&&visible.Where(r=>!r.IsSystem&&!r.IsVirtual).Select(r=>(long)r.Id).SequenceEqual(original);
        };
        collection.CollectionChanged+=onChange;
        try
        {
            var presentation=PresentationSource.FromVisual(cell)??throw new InvalidOperationException("actual Insert presentation source missing");
            var key=new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,Key.Insert)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            cell.RaiseEvent(key);
            Need(key.Handled,"actual production routed Insert not handled");
            WaitFor("actual protected blank insert publication",()=>Quiescent()&&History().Length==1&&History(false).Length==0);
        }
        finally{collection.CollectionChanged-=onChange;}
        Console.WriteLine($"FINAL_QA_BLANK_INSERT_GESTURE actual_insert=true draft_seen={draftSeen} draft_exact={draftExact} draft_ms={draftMs:F2} published_ms={watch.Elapsed.TotalMilliseconds:F2}");

        var operations=new HashSet<Guid>();var generated=new List<long>();long latest=0;Guid previousOperation=Guid.Empty;
        void CloseOnlyPristineName(long id)
        {
            // SetDocument posts its final generated-name editor at Background.
            // A synchronous Loaded-priority callback can race ahead of it. Wait
            // for a real subsequent Background dispatch, not a time delay.
            var barrier=grid.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{}));
            Program.PumpUntil(()=>Failed()||barrier.Status is DispatcherOperationStatus.Completed or DispatcherOperationStatus.Aborted,
                "generated-name background dispatch");
            Need(!Failed()&&barrier.Status==DispatcherOperationStatus.Completed&&Current(),
                "generated-name dispatch owner changed");
            WaitFor("generated-name exact owner after background",Quiescent);
            var editing=GridEditInteraction.EditingCellContent(grid);
            Console.WriteLine($"FINAL_QA_BLANK_INSERT_NAME_READY id={id} current={(grid.CurrentCell.Item as EditableEstimateRow)?.Id} "+
                $"column={grid.CurrentCell.Column?.SortMemberPath} active_editor={editing is not null} pending={GridEditInteraction.HasPendingEdit(grid)}");
            if(editing is {} content)
            {
                Need(grid.CurrentCell.Item is EditableEstimateRow row&&row.Id==id&&!row.IsVirtual&&row.Source.Name==""&&
                    grid.CurrentCell.Column?.SortMemberPath=="name"&&GridEditInteraction.FindTextEditor(content) is {Text:""}&&
                    ReferenceEquals(content.DataContext,row),"unexpected active editor; not canceling");
                Need(grid.CancelEdit(DataGridEditingUnit.Cell)&&GridEditInteraction.FinishIdleRowEdit(grid),
                    "pristine generated-name test editor did not cancel");
                Console.WriteLine($"FINAL_QA_BLANK_INSERT_PRISTINE_EDITOR id={id} canceled=true");
            }
            else if(GridEditInteraction.HasPendingEdit(grid))
            {
                Need(grid.CurrentCell.Item is EditableEstimateRow row&&row.Id==id&&row.Source.Name==""&&
                    GridEditInteraction.FinishIdleRowEdit(grid),"stray non-pristine test row editor");
            }
            WaitFor("actual settled owner after pristine name",Idle);
            Need(GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid),
                "pristine generated editor not fully retired");
        }
        void Terminal(bool inserted,int count,bool onUndo)
        {
            var steps=History(onUndo);
            Need(Quiescent()&&steps.Length==1&&History(!onUndo).Length==0,"actual one own history step missing");
            var step=steps.Single();var intent=step.Command.Intent;
            var root=step.Command.Adapter as SqlRootPositionInsertCommand??throw new InvalidOperationException("wrong native root adapter");
            Need(root.FixtureNonce==nonce&&root.RemovesRoot!=inserted&&!root.CreatesFirstSection&&
                SqlWriteReceipt.IsConfirmed(session,intent,step.Result)&&!step.Result.AlreadyRecorded&&intent.ProtocolEpoch==Epoch&&
                operations.Add(intent.OperationId),"wrong exact own root receipt provenance");
            var receipt=step.Result.Receipt!;long previousId=latest;
            if(inserted)
            {
                Need(receipt.GeneratedIdentity is not null,"protected generated identity absent");
                var id=SqlWriteGeneratedIds.Decode(receipt.GeneratedIdentity!,new SqlWriteGeneratedIds.RequestIdentity(intent),nonce,1).Single();
                Need(id>0&&!rows.ContainsKey(id)&&!generated.Contains(id),"native generated ID reused or collides");
                latest=id;generated.Add(id);CloseOnlyPristineName(id);
            }
            else
            {
                Need(latest>0&&receipt.GeneratedIdentity is null,"unexpected protected artifact for ordinary removal");
                WaitFor("actual settled removal",Idle);
            }
            var expectedChanges=rows.Values.Where(r=>Num(r,"order")>=InsertOrder)
                .ToDictionary(r=>new SqlWriteTarget(SqlWriteEntity.Position,Id(r),"order"),r=>checked((int)Num(r,"order")));
            var rootTarget=new SqlWriteTarget(SqlWriteEntity.System,SystemId,"root_position_creation");
            var rootChange=intent.Changes.Single(c=>c.Target==rootTarget);
            bool Expect(string field,object? value)=>intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.System,SystemId,field)&&e.Expected.Equals(SqlWriteValue.From(value)));
            Need(intent.Changes.Count==expectedChanges.Count+1&&intent.Changes.Count(c=>c.Target==rootTarget)==1&&
                intent.Changes.Where(c=>c.Target!=rootTarget).All(c=>expectedChanges.TryGetValue(c.Target,out var order)&&
                    c.Expected.Equals(SqlWriteValue.From(inserted?order:order+1))&&c.Desired.Equals(SqlWriteValue.From(inserted?order+1:order)))&&
                rootChange.Expected.Equals(SqlWriteValue.From(inserted?null:previousOperation.ToString("N")))&&
                rootChange.Desired.Equals(SqlWriteValue.From(inserted?intent.OperationId.ToString("N"):null))&&
                Expect("root_protected_identity",true)&&Expect("root_creation_after",Anchor)&&Expect("root_creation_parent",null)&&
                (count==1||Expect("root_history_operation",previousOperation.ToString("N"))&&Expect("root_history_position",previousId)),
                "exact native root plus ten shifted orders receipt differs");
            var actual=Frame(count,inserted?latest:null,root);
            Need(actual.VerifiedId==latest&&operations.SetEquals(actual.Journal.Keys)&&
                actual.Journal.TryGetValue(intent.OperationId,out var stored)&&stored.Version==SqlWriteReceiptCodec.Version&&stored.Outcome==1&&
                stored.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&stored.Receipt is not null&&
                stored.Receipt.SequenceEqual(SqlWriteReceiptCodec.Encode(receipt))&&
                (inserted?stored.Artifact is not null&&stored.Artifact.SequenceEqual(receipt.GeneratedIdentity!):stored.Artifact is null),
                "exact durable native generated/removal identity and receipt differs");
            previousOperation=intent.OperationId;
            Console.WriteLine($"FINAL_QA_BLANK_INSERT_TERMINAL count={count} inserted={inserted} id={latest} operation={intent.OperationId:D} native_exact=true");
        }
        Terminal(true,1,true);
        void Inverse(bool ownUndo,int count)
        {
            var button=ownUndo?undo:redo;
            bool Ready()=>(bool)typeof(EstimateView).GetMethod("ScopedHistoryReady",Members)!.Invoke(page,new object[]{ownUndo,false})!&&button.IsEnabled;
            WaitFor("exact actual own history admission",()=>Idle()&&Ready());
            bool historyNoEdit=GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid);
            Console.WriteLine($"FINAL_QA_BLANK_INSERT_HISTORY_READY undo={ownUndo} idle={Idle()} route={Ready()} no_edit={historyNoEdit} "+
                $"history={History(ownUndo).Length} button={button.IsEnabled}");
            Need(historyNoEdit,"actual own inverse must not start over a generated editor");
            var sw=Stopwatch.StartNew();CostTabToolbarChecks.Click(button);
            WaitFor("exact actual own inverse publication",()=>Quiescent()&&History(!ownUndo).Length==1&&History(ownUndo).Length==0);
            Terminal(!ownUndo,count,!ownUndo);
            Console.WriteLine($"FINAL_QA_BLANK_INSERT_INVERSE undo={ownUndo} settled_ms={sw.Elapsed.TotalMilliseconds:F2}");
        }
        Inverse(true,2);Inverse(false,3);Inverse(true,4);
        Need(draftSeen&&draftExact,"native insert/own inverses restored but actual pending draft not observed/exact");
        Console.WriteLine($"FINAL_QA_BLANK_INSERT_RESULT actual_insert=true actual_undo=true actual_redo=true final_undo=true "+
            $"doc={Document} system={SystemId} anchor={Anchor} generated={string.Join(",",generated)} journal=4 distinct={operations.Count} all_raw_restored=true "+
            $"original_cells={rows.Values.Sum(r=>r.Count)} final_rows={Positions}");
        return 0;
    }
}

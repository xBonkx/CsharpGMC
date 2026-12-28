using System.Data;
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
// Real routed Delete with the standard protected vector and own history.
// No test business setup, no alternate writer, no unknown replay.
internal static class RuntimeFinalQaDelChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_STRUCTURAL_DEL_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag) is "1" or "2" or "3";
    // O removes the naturally occurring root/child and original procurement.
    // U removes only the child, retaining its original parent and procurement.
    private static readonly bool ChildOnly=Environment.GetEnvironmentVariable(Flag)=="3";
    private static readonly bool Family=Environment.GetEnvironmentVariable(Flag) is "2" or "3";
    private static string Database=>ChildOnly?"GmcSmetaPilot_Test_Dot_RetainedComponentDelete_20261228U":Family?"GmcSmetaPilot_Test_Dot_PositionFamilyDelete_20261228O":"GmcSmetaPilot_Test_Dot_FinalQA_StructuralDel_20261227B";
    private static string Deployment=>ChildOnly?"60f10cb580e7453492c8634f0377a677":Family?"ab6479970c854fef8de25a8d9d32c7f0":"5510abc77e8d4384aa7897ee91a858d0";
    private static Guid DatabaseGuid=>Guid.Parse(ChildOnly?"4282c3d8-f6d7-4cc4-9a21-37fc8918f601":Family?"1b9055fc-90f1-4d86-b3e5-f996acd44bd8":"5223671a-a940-4d52-8db1-11cf19b6b5b7");
    private static Guid Epoch=>Guid.Parse(ChildOnly?"3be9667d-0d91-42e5-bd16-3cd387753316":Family?"e0f65fd5-e377-4cf1-a30e-60cd79767e7c":"ebc2372f-9938-4a0c-b841-0695513d088e");
    private static int Document=>Family?41:30073;
    private static int ObjectId=>Family?2:10020;
    private const int CompanyId=2;
    private static int SystemId=>Family?1730:42968;
    private static int Positions=>Family?728:12;
    private const long FamilyRoot=20188,FamilyChild=20189,FamilyProcurement=2669;
    private static readonly long[] FamilyMembers=[FamilyRoot,FamilyChild];
    private static readonly long[] Targets=ChildOnly?[FamilyChild]:Family?FamilyMembers:[71178,71174];
    private static long Retained=>ChildOnly?FamilyRoot:Family?17976:71176;
    private static string AttemptPath=>ChildOnly?@"D:\GMC-S01-Dot-Cache-20261226\retained-component-delete-db-20261228U\component-delete-attempt.json":Family?@"D:\GMC-S01-Dot-Cache-20261226\position-family-delete-db-20261228O\family-delete-attempt.json":Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","finalQAStructuralDelB-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? F(object? instance,string field)=>instance?.GetType().GetField(field,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(field,Members)?.GetValue(instance);
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_STRUCTURAL_DEL: "+why+"; no replay");
    }
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&catalog==Database&&
            guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Document&&!File.Exists(AttemptPath),
            "exact fresh StructuralDel B required");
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
        Dictionary<Guid,Journal> Journal,long[] Counts,IReadOnlySet<string> Kinds);

    private static Image Read(string cs,string nonce,Guid session)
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
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial&&kinds.Contains(SqlSchema32NoteCommand.CommandKind)&&
            !kinds.Contains("fixture32_kp_copy")&&!kinds.Contains("fixture32_kp_rate_transfer")&&
            !kinds.Contains("fixture32_area_by_system")&&!kinds.Contains("fixture32_empty_kp_to_trash")&&
            SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default),"wrong native removal capability/generated slot");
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
                    r.IsDBNull(4)?null:(byte[])r.GetValue(4),r.IsDBNull(5)?null:(byte[])r.GetValue(5)))&&journal.Count<=(Family&&!ChildOnly?6:4),
                    "foreign or ambiguous journal");
            Need(r.NextResult()&&r.Read(),"missing raw independent counts");
            var counts=Enumerable.Range(0,r.FieldCount).Select(r.GetInt64).ToArray();
            Need(!r.Read()&&!r.NextResult(),"ambiguous native counts");
            r.Close();tx.Commit();
            return new(raw,dto,cursor,journal,counts,kinds);
        }
    }

    private static bool SameRaw(CellWriteBaseline before,CellWriteBaseline after,bool deleted)
    {
        if(before.ContractId!=after.ContractId||before.Context!=after.Context||
            !before.Snapshot.TableNames.ToHashSet().SetEquals(after.Snapshot.TableNames))return false;
        foreach(var table in before.Snapshot.TableNames)
        {
            var a=before.Snapshot.Rows(table);var b=after.Snapshot.Rows(table);
            if(table=="positions"&&deleted)
            {
                var wanted=a.Where(row=>!Targets.Contains(Id(row))).ToArray();
                var got=b.ToDictionary(Id);
                if(wanted.Length!=got.Count)return false;
                // Only the touched system is compacted; retain the exact raw
                // order of every unrelated section, including old area rows.
                var packed=wanted.Where(row=>Num(row,"system_id")==SystemId).OrderBy(row=>Num(row,"order")).ThenBy(Id)
                    .Select((row,index)=>(Id:Id(row),Order:index)).ToDictionary(p=>p.Id,p=>p.Order);
                foreach(var row in wanted)
                {
                    if(!got.TryGetValue(Id(row),out var actual)||actual.Count!=row.Count||
                        !row.All(pair=>actual.TryGetValue(pair.Key,out var value)&&
                           (pair.Key=="order"&&packed.TryGetValue(Id(row),out var order)?SameScalar(order,value):SameScalar(pair.Value,value))))return false;
                }
            }
            else if(table=="procurement"&&deleted&&Family&&!ChildOnly)
            {
                var wanted=a.Where(row=>Id(row)!=FamilyProcurement).ToArray();var got=b.ToDictionary(Id);
                if(wanted.Length!=got.Count||wanted.Any(row=>!got.TryGetValue(Id(row),out var actual)||actual.Count!=row.Count||
                    !row.All(pair=>actual.TryGetValue(pair.Key,out var value)&&SameScalar(pair.Value,value))))return false;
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
        var grid=Named<DataGrid>(page,"EstimateGrid");
        var undo=Named<Button>(page,"UndoButton");var redo=Named<Button>(page,"RedoButton");
        bool Current()=>main.IsCurrentEstimatePage(Document,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate")&&Named<FrameworkElement>(page,"EstimateTablePanel").IsVisible;
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            !page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_initialEstimateOpening") is null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void WaitFor(string label,Func<bool> ready)
        {
            try{Program.PumpUntil(()=>Failed()||ready(),label);}
            finally{if(Failed()||!ready())Console.WriteLine($"FINAL_QA_DEL_WAIT phase={label} current={Current()} idle={Idle()} "+
                $"guard={page.CanTransferDocument} recovery={page.HasCellRecovery} nested={page.HasNestedCacheActivity} "+
                $"prewarm={M("_materialsPrewarmScheduled")} status=<{Named<TextBlock>(main,"StatusText").Text}>");}
            Need(!Failed()&&ready(),label);
        }
        WaitFor("initial clean exact owner",Idle);
        var baseline=Read(cs,nonce,session);
        var rows=baseline.Raw.Snapshot.Rows("positions").ToDictionary(Id);
        var header=baseline.Raw.Snapshot.Rows("contract").Single();
        var systems=baseline.Raw.Snapshot.Rows("systems");var system=systems.Single(row=>Id(row)==SystemId);
        var procurement=baseline.Raw.Snapshot.Rows("procurement");
        Need(session!=Guid.Empty&&baseline.Journal.Count==0&&baseline.Counts[0]==53&&baseline.Counts.Skip(10).All(x=>x==0)&&
            baseline.Counts[9]==(Family?728:0)&&rows.Count==Positions&&systems.Count==(Family?40:1)&&
            Num(system,"contract_id")==Document&&Num(system,"order")== (Family?140:0)&&system["parent_id"] is null&&system["stage_sys_src"] is null&&
            Id(header)==Document&&Num(header,"object_id")==ObjectId&&Num(header,"company_id")==CompanyId&&
            header["kind"] is "kp"&&header["form"] is ""&&!SqlFlag.Require(header["locked"])&&header["stage_of"] is null&&
            header["agreement_id"] is null&&header["base_contract_id"] is null&&header["m2_mode"] is ""&&History().Length==0&&History(false).Length==0,
            "exact genuine ordinary document owner differs");
        bool Clean(Dictionary<string,object?> row)=>Num(row,"system_id")==SystemId&&row["stage_src"] is null&&
            row["formulas"] is (null or "" or "{}")&&row["extra_json"] is (null or "" or "{}");
        Need(Family?
            FamilyMembers.All(id=>Clean(rows[id]))&&rows[FamilyRoot]["parent_id"] is null&&Num(rows[FamilyChild],"parent_id")==FamilyRoot&&
            rows.Values.Where(row=>row["parent_id"] is not null&&Num(row,"parent_id")==FamilyRoot).Select(Id).SequenceEqual([FamilyChild])&&
            Num(rows[FamilyRoot],"order")==4&&Num(rows[FamilyChild],"order")==5&&Num(rows[Retained],"order")== (ChildOnly?4:1)&&
            procurement.Count==334&&procurement.Where(row=>FamilyMembers.Contains(Num(row,"position_id"))).Select(Id).SequenceEqual([FamilyProcurement])&&
            Num(procurement.Single(row=>Id(row)==FamilyProcurement),"position_id")==FamilyRoot&&Num(procurement.Single(row=>Id(row)==FamilyProcurement),"supplier_id")==9:
            rows.Values.All(row=>Clean(row)&&row["parent_id"] is null)&&Num(rows[Targets[0]],"order")==0&&
            Num(rows[Retained],"order")==1&&Num(rows[Targets[1]],"order")==2&&procurement.Count==0,
            "exact native root/direct child/procurement or prior simple-root source differs");
        var tree=M("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        Need(tree is not null&&tree.Nonce==nonce&&tree.Owner is {CompanyId:CompanyId,
             Kind:"kp",Form:"",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,AnnexNumber:""}&&
             tree.Owner.ContractId==Document&&tree.Owner.ObjectId==ObjectId&&tree.Owner.ProtocolEpoch==Epoch&&tree.Rows.Count==Positions&&rows.All(pair=>tree.Rows.TryGetValue(pair.Key,out var member)&&
             member.System==Num(pair.Value,"system_id")&&member.Parent==(pair.Value["parent_id"] is null?(long?)null:Num(pair.Value,"parent_id"))&&member.Name.MatchesNative(pair.Value["name"])&&
             member.Quantity.MatchesNative(pair.Value["qty"])&&member.Formulas.MatchesNative(pair.Value["formulas"])),
             "exact mounted native identity witness absent");
        long[] selectedIds=Family?[Targets[0]]:Targets;
        EditableEstimateRow[] SelectedRows()=>selectedIds.Select(id=>grid.Items.OfType<EditableEstimateRow>().Single(r=>!r.IsSystem&&r.Id==id)).ToArray();
        bool Visible(long id)=>grid.Items.OfType<EditableEstimateRow>().Any(r=>!r.IsSystem&&r.Id==id);
        string DisplayName(EditableEstimateRow row)=>string.IsNullOrWhiteSpace(row.Source.Name)?"(без названия)":row.Source.Name.Trim();
        string[] Names()=>SelectedRows().OrderBy(row=>row.Source.SortKey).Select(DisplayName).ToArray();
        void InvokeActualSelection()
        {
            var selected=SelectedRows();var pivot=selected[0];
            var number=grid.Columns.Single(c=>c.SortMemberPath=="number"&&c.Visibility==Visibility.Visible&&c.IsReadOnly);
            grid.ScrollIntoView(pivot,number);grid.UpdateLayout();
            grid.SelectedItems.Clear();grid.CurrentCell=new DataGridCellInfo(pivot,number);grid.SelectedItem=pivot;
            var cell=ScopedEnterHarness.VisibleCell(grid,pivot,number)??throw new InvalidOperationException("actual current cell not realized");
            cell.Focus();Keyboard.Focus(cell);
            foreach(var other in selected.Skip(1))grid.SelectedItems.Add(other);
            var target=ContextMenuTarget.KeyboardCell(grid);
            Need(target.IsValid&&ReferenceEquals(target.Item,pivot)&&grid.SelectedItems.Count==selectedIds.Length&&
                grid.SelectedItems.OfType<EditableEstimateRow>().Select(r=>(long)r.Id).ToHashSet().SetEquals(selectedIds)&&
                ReferenceEquals(grid.SelectedItem,pivot)&&!GridEditInteraction.HasPendingEdit(grid)&&Keyboard.Modifiers==ModifierKeys.None,
                "actual keyboard selection differs");
        }
        bool CanRemove(EditableEstimateRow[] selection)=>(bool)typeof(EstimateView).GetMethod("CanRemoveScopedPosition",Members)!
            .Invoke(page,new object[]{selection})!;
        void Admission()
        {
            var selection=grid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
            bool keyboard=(bool)typeof(EstimateView).GetMethod("CanRunEditingClipboardShortcut",Members)!
                .Invoke(page,new object?[]{Key.Delete,ModifierKeys.None,null})!;
            bool remove=CanRemove(selection);
            Console.WriteLine($"FINAL_QA_DEL_ADMISSION remove={remove} keyboard={keyboard} focus={grid.IsKeyboardFocusWithin} idle={Idle()} "+
                $"nested={page.HasNestedCacheActivity} prewarm={M("_materialsPrewarmScheduled")}");
            Need(Idle()&&remove&&keyboard&&grid.IsKeyboardFocusWithin&&!GridEditInteraction.HasActiveCellEditor(grid),
                "production routed Del admission refused");
            var pseudo=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==SystemId);
            Need(!CanRemove([selection[0],pseudo]),"mixed physical/header selection accidentally admitted");
        }

        Image Frame(int count,bool deleted)
        {
            var actual=Read(cs,nonce,session);
            var counts=baseline.Counts.ToArray();if(Family&&deleted){if(!ChildOnly)counts[5]--;counts[9]-=Targets.Length;}
            Need(actual.Journal.Count==count&&actual.Kinds.SetEquals(baseline.Kinds)&&actual.Counts.SequenceEqual(counts)&&
                SameRaw(baseline.Raw,actual.Raw,deleted)&&M("_scopedCursor") is SqlWriteFeedCursor cursor&&
                cursor.IsSameCompletedCheckpoint(actual.Cursor)&&M("_estimate") is EstimateDocument shown&&
                shown.ContractId==Document&&shown.Totals==actual.Dto.Totals&&shown.Rows.Count==actual.Dto.Rows.Count,
                "exact native raw owner/compaction/current financial readback differs");
            var map=((EstimateDocument)M("_estimate")!).Rows.ToDictionary(RowKey);
            Need(actual.Dto.Rows.All(row=>map.TryGetValue(RowKey(row),out var visible)&&SameShown(visible,row)),
                "actual visible row DTO values/order/identity differ");
            var native=actual.Raw.Snapshot.Rows("positions").Select(Id).ToHashSet();
            var mounted=grid.Items.OfType<EditableEstimateRow>().Where(row=>!row.IsSystem).Select(row=>(long)row.Id).ToHashSet();
            Need((Family?mounted.IsSubsetOf(native):native.SetEquals(mounted))&&native.Count==Positions-(deleted?Targets.Length:0)&&Visible(Retained)&&
                Targets.All(id=>Visible(id)==!deleted),"actual grid physical membership/retained peer differs");
            Console.WriteLine($"FINAL_QA_DEL_FRAME journal={count} deleted={deleted} physical={native.Count} native_raw_cells={rows.Values.Sum(r=>r.Count)} "+
                $"retained={Retained} totals_exact=true");
            return actual;
        }
        Frame(0,false);
        main.Activate();InvokeActualSelection();Admission();
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Document,Targets,Retained,Session=session,StartedUtc=DateTime.UtcNow});

        void Gesture(bool confirm)
        {
            InvokeActualSelection();Admission();
            var selected=SelectedRows()[0];
            var cell=ScopedEnterHarness.VisibleCell(grid,selected,grid.CurrentCell.Column)??throw new InvalidOperationException("actual Del cell lost");
            var presentation=PresentationSource.FromVisual(cell)??throw new InvalidOperationException("actual Del presentation source missing");
            bool answered=false; Exception? modalError=null;double modalMs=-1,answerMs=-1;
            var sw=Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(20)};
            void CloseOwned(DeletePositionsDialog d){if(ReferenceEquals(d.Owner,main)&&d.IsVisible)d.Close();}
            timer.Tick+=(_,_)=>
            {
                var dialogs=Application.Current.Windows.OfType<DeletePositionsDialog>().Where(d=>d.IsVisible).ToArray();
                var owned=dialogs.Where(d=>ReferenceEquals(d.Owner,main)).ToArray();
                if(sw.Elapsed>TimeSpan.FromSeconds(15)&&!answered)
                    modalError??=new TimeoutException("exact native Del confirmation deadline");
                if(modalError is not null){foreach(var d in owned)CloseOwned(d);return;}
                if(dialogs.Length==0)return;
                if(dialogs.Length!=1||owned.Length!=1||answered)
                {
                    modalError=new InvalidOperationException("unexpected deletion confirmation; no answer");
                    foreach(var d in owned)CloseOwned(d);return;
                }
                var modal=owned[0];
                try
                {
                    var cancel=Named<Button>(modal,"CancelButton");var delete=Named<Button>(modal,"DeleteButton");
                    var shown=Named<ItemsControl>(modal,"NamesList").Items.Cast<object>().Select(x=>x as string).ToArray();
                    Need(shown.SequenceEqual(Names())&&cancel is {IsDefault:true,IsCancel:true,IsEnabled:true,IsVisible:true}&&
                        !delete.IsDefault&&delete.IsEnabled&&delete.IsVisible,"wrong exact owned native confirmation");
                    if(Family)
                    {
                        var expected=selectedIds.Length==1&&!ChildOnly?"Дополнительно будут удалены комплектующие: 1.":"Удаление затронет только выбранные позиции.";
                        // Compare the actual explicit count/selection semantics rather
                        // than permitting removal of an unshown extra physical row.
                        Need(Named<TextBlock>(modal,"ComponentsNote").Text==expected,"wrong implicit component warning or explicit child double-counted");
                    }
                    modalMs=sw.Elapsed.TotalMilliseconds;answered=true;
                    CostTabToolbarChecks.Click(confirm?delete:cancel);answerMs=sw.Elapsed.TotalMilliseconds;
                }
                catch(Exception ex){modalError=ex;CloseOwned(modal);}
            };
            timer.Start();
            try
            {
                var key=new KeyEventArgs(Keyboard.PrimaryDevice,presentation,Environment.TickCount,Key.Delete)
                    {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                cell.RaiseEvent(key);
                Need(key.Handled,"actual production routed Del not handled");
                Program.PumpUntil(()=>modalError is not null||Failed()||answered&&Idle()&&
                    !Application.Current.Windows.OfType<DeletePositionsDialog>().Any(d=>d.IsVisible)&&
                    (!confirm||History().Length==1),"actual native Del confirmation/settlement");
                if(modalError is not null)throw modalError;
                Need(answered&&Idle(),"actual Del gesture did not settle");
                Console.WriteLine($"FINAL_QA_DEL_GESTURE confirm={confirm} modal_ms={modalMs:F2} answer_ms={answerMs:F2} settled_ms={sw.Elapsed.TotalMilliseconds:F2}");
            }
            finally
            {
                timer.Stop();
                foreach(var d in Application.Current.Windows.OfType<DeletePositionsDialog>().Where(d=>d.IsVisible).ToArray())CloseOwned(d);
            }
        }
        Gesture(false);
        var canceled=Frame(0,false);
        Need(canceled.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&History().Length==0&&History(false).Length==0,
            "Cancel unexpectedly changed checkpoint/history");

        var operations=new HashSet<Guid>();
        void Terminal(bool deleted,int count,bool onUndo)
        {
            var steps=History(onUndo);
            Need(Idle()&&steps.Length==1&&History(!onUndo).Length==0,"actual one own history step missing");
            var step=steps.Single();var actual=Frame(count,deleted);
            var intent=step.Command.Intent;
            Need(step.Command.Adapter is SqlEstimateIdentityCommand {IsPositionRemoval:true} adapter&&adapter.Nonce==nonce&&
                SqlWriteReceipt.IsConfirmed(session,intent,step.Result)&&!step.Result.AlreadyRecorded&&intent.ProtocolEpoch==Epoch&&
                intent.Changes.Select(c=>c.Target).SequenceEqual(Targets.Select(id=>new SqlWriteTarget(SqlWriteEntity.Position,id,"position_deletion"))
                    .OrderBy(target=>target,SqlWriteTarget.CanonicalOrder))&&
                operations.Add(intent.OperationId)&&operations.SetEquals(actual.Journal.Keys),"wrong exact own deletion vector/receipt provenance");
            var receipt=step.Result.Receipt!;
            var artifact=receipt.GeneratedIdentity;var len=SqlWriteGeneratedIds.PayloadBytes(Targets.Length);
            Need(artifact is not null&&artifact.Length==len+33&&artifact[^1]==(deleted?0:1)&&
                SqlWriteGeneratedIds.Decode(artifact[..len],new SqlWriteGeneratedIds.RequestIdentity(intent),nonce,Targets.Length).SequenceEqual(Targets),
                "native generated identity/state artifact differs");
            Need(actual.Journal.TryGetValue(intent.OperationId,out var stored)&&stored.Version==SqlWriteReceiptCodec.Version&&stored.Outcome==1&&
                stored.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&stored.Receipt is not null&&
                stored.Receipt.SequenceEqual(SqlWriteReceiptCodec.Encode(receipt))&&stored.Artifact is not null&&stored.Artifact.SequenceEqual(artifact!),
                "exact durable native structural receipt differs");
            Console.WriteLine($"FINAL_QA_DEL_TERMINAL count={count} deleted={deleted} operation={intent.OperationId:D} native_exact=true");
        }
        Gesture(true);Terminal(true,1,true);
        void Inverse(bool ownUndo,int count)
        {
            var button=ownUndo?undo:redo;
            bool Ready()=>(bool)typeof(EstimateView).GetMethod("ScopedHistoryReady",Members)!.Invoke(page,new object[]{ownUndo,false})!&&button.IsEnabled;
            WaitFor("exact actual own history admission",()=>Idle()&&Ready());
            var sw=Stopwatch.StartNew();CostTabToolbarChecks.Click(button);
            WaitFor("exact actual own inverse readback",()=>Idle()&&History(!ownUndo).Length==1&&History(ownUndo).Length==0);
            Terminal(!ownUndo,count,!ownUndo);
            Console.WriteLine($"FINAL_QA_DEL_INVERSE undo={ownUndo} settled_ms={sw.Elapsed.TotalMilliseconds:F2}");
        }
        Inverse(true,2);Inverse(false,3);Inverse(true,4);
        if(Family&&!ChildOnly)
        {
            // Select the root and its already included child explicitly. A second
            // real Del must neither duplicate nor omit any physical/procurement ID.
            selectedIds=Targets;Gesture(false);Frame(4,false);
            Gesture(true);Terminal(true,5,true);Inverse(true,6);
            Need(operations.Count==6,"wrong six distinct root/family history receipts");
            Console.WriteLine("FINAL_QA_FAMILY_DELETE_RESULT root_only=true explicit_child_dedup=true procurement_restored=true journal=6");
        }
        if(ChildOnly)Console.WriteLine($"FINAL_QA_CHILD_ONLY_DELETE_RESULT actual_cancel=true actual_selected_child=true retained_parent={FamilyRoot} retained_procurement={FamilyProcurement} native_retained_exact=true own_undo_redo=true journal={operations.Count}");
        Console.WriteLine($"FINAL_QA_DEL_RESULT actual_cancel=true actual_routed_del=true actual_undo=true actual_redo=true final_undo=true "+
            $"doc={Document} system={SystemId} targets={string.Join(",",Targets)} retained={Retained} journal={operations.Count} distinct={operations.Count} all_raw_restored=true "+
            $"original_cells={rows.Values.Sum(r=>r.Count)} final_rows={Positions}");
        return 0;
    }
}

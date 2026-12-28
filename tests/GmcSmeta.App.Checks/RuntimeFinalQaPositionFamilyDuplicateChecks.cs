using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native KP18: a root with one component and procurement, plus an ordinary
// leaf in the following section. Real Ctrl+D row context, never a clipboard
// write or a cross-system move of protected procurement. Own generated IDs only.
internal static class RuntimeFinalQaPositionFamilyDuplicateChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_POSITION_FAMILY_DUPLICATE_ONLY",ManifestFlag="GMC_INPUT_POSITION_FAMILY_MANIFEST";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const int Document=18,ObjectId=8,Source=1032,Destination=1033,Positions=253,Systems=50;
    private const int Root=10399,Child=10401,Anchor=10419,InsertOrder=17;
    private static readonly int[] Donors=[Root,Child,Anchor];
    private sealed record Fixture(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch);
    private static Fixture? fixture;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",$"position-family-{fixture!.DatabaseGuid:N}-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static DataGrid? watchGrid;
    private static ContextMenu? openedMenu;
    private static int openedCount;
    static RuntimeFinalQaPositionFamilyDuplicateChecks()=>EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
        new RoutedEventHandler((sender,_)=>{if(watchGrid is not null&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,watchGrid))
            {openedMenu=menu;openedCount++;}}),true);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_POSITION_FAMILY_DUPLICATE: "+why+"; no replay");}
    private static object? F(object? instance,string field)=>instance?.GetType().GetField(field,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(field,Members)?.GetValue(instance);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static long Num(Dictionary<string,object?> row,string key)=>SqlInteger.RequireInt64(row[key]);
    private static long Id(Dictionary<string,object?> row)=>Num(row,"id");
    private static bool SameValue(object? a,object? b)=>a switch
    {
        double d=>b is double e&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(e),
        float f=>b is float g&&BitConverter.SingleToInt32Bits(f)==BitConverter.SingleToInt32Bits(g),
        byte[] raw=>b is byte[] other&&raw.SequenceEqual(other),_=>Equals(a,b)
    };
    private static bool SameRow(Dictionary<string,object?> a,Dictionary<string,object?> b)=>a.Count==b.Count&&
        a.All(x=>b.TryGetValue(x.Key,out var value)&&SameValue(x.Value,value));
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        var path=Environment.GetEnvironmentVariable(ManifestFlag)??"";
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Path.IsPathFullyQualified(path)&&
            !path.StartsWith("\\\\",StringComparison.Ordinal),"explicit locally isolated test manifest required");
        var f=JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path))??throw new InvalidDataException("Invalid duplicate-family manifest");
        Need(Regex.IsMatch(catalog,@"\AGmcSmetaPilot_Test_Dot_PositionFamily_[0-9a-f]{12}\z")&&f.Database==catalog&&f.DatabaseGuid==guid&&guid!=Guid.Empty&&
            f.Epoch==epoch&&epoch!=Guid.Empty&&f.Deployment==deployment&&Guid.TryParseExact(deployment,"N",out var d)&&d!=Guid.Empty&&
            d.ToString("N")==deployment&&document==Document&&(fixture is null||fixture==f),"exact ordinary fixture identity required");
        fixture=f;Need(!File.Exists(AttemptPath),"duplicate-family fixture consumed");
    }
    private sealed record Image(CellWriteBaseline Raw,EstimateDocument Dto,SqlWriteFeedCursor Cursor,IReadOnlySet<string> Kinds,
        long Journal,string Procurement,long[] Collateral,long[] GeneratedDependencies);
    private static Image Read(string cs,string nonce,long[]? generated=null)
    {
        var f=fixture!;using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch)
                AND EXISTS(SELECT 1 FROM dbo.contracts WHERE id=18 AND object_id=8 AND company_id=2 AND kind=N'kp'
                    AND locked=0 AND stage_of IS NULL AND stage_rest=0 AND agreement_id IS NULL AND base_contract_id IS NULL
                    AND annex_number=N'' AND smr_mode=N'sum' AND m2_mode=N'' AND form=N'' AND vat_rate=22 AND discount_percent=0)
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=18 OR base_contract_id=18)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=18)
                AND (SELECT COUNT(*) FROM dbo.procurement WHERE position_id IN(10399,10401))=1
                AND (SELECT COUNT(*) FROM dbo.procurement WHERE position_id=10419)=1
                AND NOT EXISTS(SELECT 1 FROM dbo.movements WHERE position_id IN(10399,10401,10419))
                AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE position_id IN(10399,10401,10419))
            THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",f.Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",f.DatabaseGuid);verify.Parameters.AddWithValue("@deployment",f.Deployment);
            verify.Parameters.AddWithValue("@epoch",f.Epoch);Need(verify.ExecuteScalar() is true,"wrong native identity, owner or donor procurement");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(cursor.ProtocolEpoch==f.Epoch&&!cursor.IsPartial&&kinds.Contains(SqlRootPositionInsertCommand.FixtureKind)&&
            !kinds.Contains("fixture32_kp_copy")&&!kinds.Contains("fixture32_kp_rate_transfer")&&
            SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default),"wrong standard native capability");
        var raw=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,Document)??throw new InvalidOperationException("ordinary owner raw absent");
        var dto=EstimateReader.LoadSqlAsync(conn,Document,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        using var check=new SqlCommand("""
            SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                (SELECT q.* FROM dbo.procurement q WHERE q.position_id IN(10399,10401,10419) ORDER BY q.id FOR JSON PATH,INCLUDE_NULL_VALUES);
            SELECT (SELECT COUNT_BIG(*) FROM dbo.procurement),(SELECT COUNT_BIG(*) FROM dbo.movements),
                (SELECT COUNT_BIG(*) FROM dbo.shipment_lines),(SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.act_lines),
                (SELECT COUNT_BIG(*) FROM dbo.catalog_items),(SELECT COUNT_BIG(*) FROM dbo.systems),(SELECT COUNT_BIG(*) FROM dbo.contracts);
            SELECT (SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id IN(@a,@b,@c)),
                (SELECT COUNT_BIG(*) FROM dbo.movements WHERE position_id IN(@a,@b,@c)),
                (SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE position_id IN(@a,@b,@c)),
                (SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE position_id IN(@a,@b,@c)),
                (SELECT COUNT_BIG(*) FROM dbo.positions WHERE stage_src IN(@a,@b,@c));
            """,conn,tx);
        var ids=generated??[-1,-1,-1];
        Need(ids.Length==3,"wrong generated count");
        for(int i=0;i<3;i++)check.Parameters.AddWithValue("@"+(char)('a'+i),ids[i]);
        using var reader=check.ExecuteReader();
        Need(reader.Read(),"journal absent");var journal=reader.GetInt64(0);var procurement=reader.GetString(1);
        Need(!reader.Read()&&reader.NextResult()&&reader.Read(),"collateral absent");
        var counts=Enumerable.Range(0,reader.FieldCount).Select(reader.GetInt64).ToArray();
        Need(!reader.Read()&&reader.NextResult()&&reader.Read(),"generated dependencies absent");
        var deps=Enumerable.Range(0,reader.FieldCount).Select(reader.GetInt64).ToArray();
        Need(!reader.Read()&&!reader.NextResult(),"ambiguous native counts");
        reader.Close();tx.Commit();return new(raw,dto,cursor,kinds,journal,procurement,counts,deps);
    }
    private static bool Retained(CellWriteBaseline before,CellWriteBaseline after,long[]? generated)
    {
        var ids=generated?.ToHashSet()??[];
        if(before.ContractId!=after.ContractId||before.Context!=after.Context||!before.Snapshot.TableNames.ToHashSet().SetEquals(after.Snapshot.TableNames))return false;
        foreach(var table in before.Snapshot.TableNames)
        {
            var a=before.Snapshot.Rows(table);var b=after.Snapshot.Rows(table);
            var kept=table=="positions"?b.Where(r=>!ids.Contains(Id(r))).ToArray():b.ToArray();
            if(a.Count!=kept.Length||!a.Zip(kept).All(pair=>SameRow(pair.First,pair.Second))||
                table=="positions"&&b.Count!=a.Count+ids.Count)return false;
        }
        return true;
    }
    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual MainWindow absent");
        object? M(string n)=>F(page,n);var session=(Guid)M("_scopedSession")!;
        var grid=Named<DataGrid>(page,"EstimateGrid");var undo=Named<Button>(page,"UndoButton");var redo=Named<Button>(page,"RedoButton");
        bool Current()=>main.IsCurrentEstimatePage(Document,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate");
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            !page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_initialEstimateOpening") is null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(Func<bool> done,string reason){Program.PumpUntil(()=>Failed()||done(),reason);Need(!Failed()&&done(),reason+" status="+Named<TextBlock>(main,"StatusText").Text);}
        Wait(Idle,"clean actual owner");var before=Read(cs,nonce);
        var native=before.Raw.Snapshot.Rows("positions").ToDictionary(Id);
        var src=Donors.Select(id=>native[id]).ToArray();
        Need(before.Journal==0&&History().Length==0&&History(false).Length==0&&before.Dto.Positions==Positions&&before.Dto.Systems==Systems&&
            before.Dto.NativePositionOrders?.Count==Positions&&before.Dto.NativeSectionOrders?.Count==Systems&&
            Num(src[0],"system_id")==Source&&Num(src[1],"system_id")==Source&&Num(src[2],"system_id")==Destination&&
            Num(src[0],"order")==3&&Num(src[1],"order")==4&&Num(src[2],"order")==InsertOrder-1&&
            src[0]["parent_id"] is null&&Num(src[1],"parent_id")==Root&&src[2]["parent_id"] is null&&
            native.Values.Count(r=>r["parent_id"] is not null&&Num(r,"parent_id")==Root)==1&&native.Values.All(r=>r["parent_id"] is null||Num(r,"parent_id")!=Anchor)&&
            src.All(r=>r["stage_src"] is null&&r["formulas"] is ""&&r["work_price"] is null&&!SqlFlag.Require(r["out_of_kp"]))&&
            native.Values.Where(r=>Num(r,"system_id")==Destination).OrderBy(r=>Num(r,"order"))
                .Select(r=>Num(r,"order")).SequenceEqual(Enumerable.Range(0,InsertOrder).Select(i=>(long)i))&&
            src.Select(r=>Num(r,"catalog_item_id")).SequenceEqual([2157L,2158L,151L]),"exact donor/destination native membership missing");
        var sourceDtos=Donors.Select(id=>before.Dto.PositionsInOrder.Single(r=>r.Id==id)).ToArray();
        Need(!before.Dto.VatTop&&before.Dto.Totals.DiscountPercent==0m&&sourceDtos[0].Qty==21m&&sourceDtos[0].Price==19126.8m&&
            sourceDtos[1].Qty==21m&&sourceDtos[1].Price==0m&&sourceDtos[2].Qty==1m&&sourceDtos[2].Price==0m,
            "exact donor amounts/financial basis changed");
        decimal amount=sourceDtos[0].Amount+sourceDtos[2].Amount;
        void Frame(long journal,long[]? ids,long[]? removed=null)
        {
            var a=Read(cs,nonce,ids??removed);var delta=ids?.Length??0;
            Need(a.Journal==journal&&a.Kinds.SetEquals(before.Kinds)&&a.Procurement==before.Procurement&&a.Collateral.SequenceEqual(before.Collateral)&&
                a.GeneratedDependencies.All(x=>x==0)&&Retained(before.Raw,a.Raw,ids)&&a.Dto.Positions==Positions+delta&&a.Dto.Systems==Systems&&
                Current()&&M("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(a.Cursor)&&
                M("_estimate") is EstimateDocument shown&&shown.Positions==a.Dto.Positions&&shown.Totals==a.Dto.Totals&&
                shown.NativePositionOrders?.Count==a.Dto.Positions,"exact native collateral, procurement or displayed owner differs");
            var totals=before.Dto.Totals;var sum=delta==0?0m:amount;
            Need(a.Dto.Totals==(totals with {Materials=totals.Materials+sum,Net=totals.Net+sum,Total=totals.Total+sum,
                Vat=Money.VatIncluded(totals.Total+sum,totals.VatRate),Positions=totals.Positions+delta}),"canonical total/VAT differs");
            var labels=EstimateView.FormatEstimateMoneyLabels(a.Dto,provisional:false);
            Need(Named<TextBlock>(page,"TotalText").Text==labels.Total&&Named<TextBlock>(page,"MaterialsText").Text==labels.Materials,"visible totals differ");
            if(ids is not null)
            {
                var physical=a.Raw.Snapshot.Rows("positions").ToDictionary(Id);
                for(int i=0;i<3;i++)
                {
                    var r=physical[ids[i]];var old=src[i];var dto=sourceDtos[i];
                    Need(Num(r,"system_id")==Destination&&Num(r,"order")==InsertOrder+i&&
                        (i==1?Num(r,"parent_id")==ids[0]:r["parent_id"] is null)&&
                        Num(r,"catalog_item_id")==Num(old,"catalog_item_id")&&Equals(r["name"],dto.Name)&&Equals(r["unit"],dto.Unit)&&
                        Equals(r["note"],dto.Note)&&SameValue(r["qty"],(double)dto.Qty)&&SameValue(r["price"],i==1?0d:(double)dto.Price)&&
                        SameValue(r["purchase_price"],i==1||dto.PurchasePrice is null?null:(double)dto.PurchasePrice.Value)&&
                        r["work_price"] is null&&r["work_sell"] is null&&r["work_cost"] is null&&r["stage_src"] is null&&r["source_row"] is null&&
                        r["area_manual"] is null&&!SqlFlag.Require(r["out_of_kp"])&&
                        new[]{"num","basis","extra_json","cost_note","cost_color","formulas"}.All(k=>r[k] is ""),
                        "new native row values/order/parent/catalog/defaults differ");
                    var shownRow=grid.Items.OfType<EditableEstimateRow>().Single(row=>row.Id==ids[i]&&!row.IsSystem);
                    Need(shownRow.Source.SystemId==Destination&&shownRow.Source.ParentPositionId==(i==1?checked((int?)ids[0]):null),"visible generated parent/section differs");
                }
            }
            else Need(before.Raw.MatchesDocument(a.Raw),"own Undo did not restore original native graph");
            Console.WriteLine($"FINAL_QA_POSITION_FAMILY_DUPLICATE_FRAME journal={journal} native={a.Dto.Positions} generated={string.Join(",",ids??[])} procurement_exact=true total={a.Dto.Totals.Total}");
        }
        Frame(0,null);
        var rows=new[]{Root,Anchor}.Select(id=>grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==id&&!r.IsSystem&&!r.IsSub&&!r.IsAreaSummary)).ToArray();
        var col=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible);
        bool SelectedExact()=>grid.SelectedItems.OfType<EditableEstimateRow>().Select(r=>r.Id).ToHashSet().SetEquals([Root,Anchor])&&grid.SelectedItems.Count==2;
        main.Activate();grid.ScrollIntoView(rows[0],col);grid.UpdateLayout();
        var cell=ScopedEnterHarness.VisibleCell(grid,rows[0],col)??throw new InvalidOperationException("actual donor cell absent");
        GridEditingChecks.Click(cell,1);grid.SelectedItems.Add(rows[1]);
        Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,rows[0])&&SelectedExact()&&ContextMenuTarget.KeyboardCell(grid).IsValid,
            "actual exact cross-section selection failed");
        Directory.CreateDirectory(Path.GetDirectoryName(AttemptPath)!);
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(marker,new{fixture,Document,Source,Destination,Donors,Session=session,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
        watchGrid=grid;openedMenu=null;openedCount=0;MenuItem duplicate;
        try
        {
            var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;
            cell.RaiseEvent(args);Need(args.Handled,"actual keyboard context route not handled");
            Wait(()=>openedMenu is not null,"actual duplicate row popup");
            Need(openedCount==1&&openedMenu is {IsOpen:true}&&ReferenceEquals(openedMenu.PlacementTarget,grid),"wrong actual row popup");
            duplicate=openedMenu!.Items.OfType<MenuItem>().Single(i=>i.InputGestureText=="Ctrl+D");
            Need(duplicate.IsEnabled&&duplicate.IsVisible&&SelectedExact(),"actual cross-section duplicate unavailable");
        }
        finally{if(openedMenu is not null)openedMenu.IsOpen=false;watchGrid=null;cell.Focus();}
        Need(SelectedExact(),"closing popup changed selection");
        duplicate.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Wait(()=>Idle()&&History().Length==1&&History(false).Length==0,"actual confirmed duplicate");
        var ops=new HashSet<Guid>();var allGenerated=new HashSet<long>();long[] latest=[];
        void Terminal(bool inserted,int journal,bool onUndoStack)
        {
            var step=History(onUndoStack).Single();var cmd=step.Command;
            var adapter=cmd.Adapter as SqlRootPositionInsertCommand??throw new InvalidOperationException("wrong duplicate adapter");
            Need(adapter.IsClipboardInsert&&!adapter.CreatesFirstSection&&adapter.RemovesRoot!=inserted&&adapter.FixtureNonce==nonce&&
                ops.Add(cmd.Intent.OperationId)&&cmd.Intent.Changes.Count==1&&
                cmd.Intent.Changes.Single().Target==new SqlWriteTarget(SqlWriteEntity.System,Destination,"root_position_creation"),
                "wrong typed destination/receipt");
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            Need(receipt.GeneratedIdentity is not null,"exact batch identity absent");
            var payload=receipt.GeneratedIdentity!;
            var decoded=adapter.DecodeClipboardBatchIdentity(payload,new SqlWriteGeneratedIds.RequestIdentity(cmd.Intent));
            var map=decoded.Ids;
            Need(decoded.Catalog is null&&map.Length==3&&map.Distinct().Count()==3&&!map.Any(native.ContainsKey),"wrong protected duplicate map");
            if(inserted){Need(map.All(allGenerated.Add),"Redo reused generated identities");latest=map;}
            else Need(map.SequenceEqual(latest),"Undo removed IDs not owned by exact previous receipt");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
                Need((inserted?adapter.ReadCreatedId(conn,tx):adapter.ReadRemovedId(conn,tx,default,payload))==map[0],
                    "native generated receipt differs");tx.Commit();
            }
            Frame(journal,inserted?map:null,inserted?null:map);
            Console.WriteLine($"FINAL_QA_POSITION_FAMILY_DUPLICATE_RECEIPT op={cmd.Intent.OperationId:D} inserted={inserted} ids={string.Join(",",map)} exact=true");
        }
        Terminal(true,1,true);
        void Inverse(bool ownUndo,int journal)
        {
            var button=ownUndo?undo:redo;
            Wait(()=>Idle()&&button.IsEnabled&&History(ownUndo).Length==1,"actual own inverse available");
            Need(GridEditInteraction.EditingCellContent(grid) is null&&!GridEditInteraction.HasPendingEdit(grid),"active editor before own inverse");
            CostTabToolbarChecks.Click(button);
            Wait(()=>Idle()&&History(!ownUndo).Length==1&&History(ownUndo).Length==0,"actual inverse settled");
            Terminal(!ownUndo,journal,!ownUndo);
        }
        Inverse(true,2);Inverse(false,3);Inverse(true,4);
        Need(ops.Count==4&&allGenerated.Count==6,"wrong native history");
        Console.WriteLine("FINAL_QA_POSITION_FAMILY_DUPLICATE PASS: actual Ctrl+D across two sections, generated root+child+leaf, source procurement intact, no generated protected links, full native/visible sums, own Undo/Redo/Undo four receipts.");return 0;
    }
}
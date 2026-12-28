using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// R38: real ordinary cross-object system copy with one direct component,
// including the generated identity, independent destination read and own undo.
internal static class RuntimeFinalQaSystemCopyChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_SYSTEM_COPY_ONLY",ManifestFlag="GMC_INPUT_SYSTEM_COPY_MANIFEST";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const int Source=18,SourceObject=8,Destination=20070,DestinationObject=10020,SourceSystem=1032;
    private const int SourcePositions=253,SourceSystems=50,DestinationPositions=13,DestinationSystems=1;
    private static readonly long[] CopiedPositions=[10396,10397,10398,10399,10400,10401,10402];
    private const long Child=10401,Parent=10399;
    private sealed record Fixture(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch);
    private static Fixture? fixture;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",$"system-copy-{fixture!.DatabaseGuid:N}-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static DataGrid? watchGrid;
    private static ContextMenu? openedMenu;
    private static int openedCount;
    static RuntimeFinalQaSystemCopyChecks()=>EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
        new RoutedEventHandler((sender,_)=>{if(watchGrid is not null&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,watchGrid))
        {openedMenu=menu;openedCount++;}}),true);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_SYSTEM_COPY: "+why+"; no replay");}
    private static object? F(object? instance,string field)=>instance?.GetType().GetField(field,Members)?.GetValue(instance)??
        instance?.GetType().GetProperty(field,Members)?.GetValue(instance);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??
        throw new InvalidOperationException("Missing actual control "+name);
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"unavailable actual button");((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        var path=Environment.GetEnvironmentVariable(ManifestFlag)??"";
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Path.IsPathFullyQualified(path)&&
            !path.StartsWith("\\\\",StringComparison.Ordinal),"explicit locally isolated test manifest required");
        var f=JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path))??throw new InvalidDataException("Invalid system copy manifest");
        Need(Regex.IsMatch(catalog,@"\AGmcSmetaPilot_Test_Dot_SystemCopy_[0-9a-f]{12}\z")&&f.Database==catalog&&f.DatabaseGuid==guid&&guid!=Guid.Empty&&
            epoch!=Guid.Empty&&f.Epoch==epoch&&f.Deployment==deployment&&Guid.TryParseExact(deployment,"N",out var d)&&d!=Guid.Empty&&
            d.ToString("N")==deployment&&document==Source&&(fixture is null||fixture==f),"exact reviewed source/deployment required");
        fixture=f;Need(!File.Exists(AttemptPath),"system copy fixture consumed");
    }
    private static long Id(Dictionary<string,object?> row)=>SqlInteger.RequireInt64(row["id"]);
    private static bool SameValue(object? a,object? b)=>a switch
    {
        double d=>b is double e&&BitConverter.DoubleToInt64Bits(d)==BitConverter.DoubleToInt64Bits(e),
        float f=>b is float g&&BitConverter.SingleToInt32Bits(f)==BitConverter.SingleToInt32Bits(g),
        byte[] raw=>b is byte[] other&&raw.SequenceEqual(other),_=>Equals(a,b)
    };
    private static bool SameRow(Dictionary<string,object?> a,Dictionary<string,object?> b)=>a.Count==b.Count&&
        a.All(x=>b.TryGetValue(x.Key,out var value)&&SameValue(x.Value,value));
    private sealed record Image(CellWriteBaseline SourceRaw,CellWriteBaseline DestinationRaw,EstimateDocument SourceDto,
        EstimateDocument DestinationDto,SqlWriteFeedCursor Cursor,long Journal,IReadOnlySet<string> Kinds);
    private static Image Read(string cs,string nonce)
    {
        var f=fixture!;
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch)
                AND (SELECT COUNT(*) FROM dbo.contracts c WHERE ((c.id=18 AND c.object_id=8) OR (c.id=20070 AND c.object_id=10020))
                    AND c.company_id=2 AND c.kind=N'kp' AND c.locked=0 AND c.stage_of IS NULL AND c.stage_rest=0 AND c.agreement_id IS NULL
                    AND c.base_contract_id IS NULL AND c.annex_number=N'' AND c.smr_mode=N'sum')=2
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of IN (18,20070) OR base_contract_id IN (18,20070))
                AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id IN (18,20070))
                AND EXISTS(SELECT 1 FROM dbo.systems WHERE id=1032 AND contract_id=18 AND parent_id IS NULL AND [order]=48)
                AND NOT EXISTS(SELECT 1 FROM dbo.systems WHERE parent_id=1032)
                THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",f.Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",f.DatabaseGuid);verify.Parameters.AddWithValue("@deployment",f.Deployment);
            verify.Parameters.AddWithValue("@epoch",f.Epoch);Need(verify.ExecuteScalar() is true,"wrong exact ordinary database/owner/tree");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(cursor.ProtocolEpoch==f.Epoch&&!cursor.IsPartial&&kinds.Contains(SqlSystemCopyCommand.FixtureKind)&&
            !kinds.Contains("fixture32_kp_copy")&&!kinds.Contains("fixture32_kp_rate_transfer"),"wrong standard runtime capability");
        var source=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,Source)??throw new InvalidOperationException("source raw absent");
        var target=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,Destination)??throw new InvalidOperationException("destination raw absent");
        var sd=EstimateReader.LoadSqlAsync(conn,Source,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        var td=EstimateReader.LoadSqlAsync(conn,Destination,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        using var count=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        long journal=(long)count.ExecuteScalar()!;tx.Commit();return new(source,target,sd,td,cursor,journal,kinds);
    }
    private static bool OriginalDestinationPreserved(CellWriteBaseline before,CellWriteBaseline after,SqlKpCopyReceiptMap? map)
    {
        if(before.ContractId!=after.ContractId||before.Context!=after.Context||!before.Snapshot.TableNames.ToHashSet().SetEquals(after.Snapshot.TableNames))return false;
        var newSystems=map?.Sections.Select(e=>e.Target).ToHashSet()??new HashSet<long>();
        var newPositions=map?.Positions.Select(e=>e.Target).ToHashSet()??new HashSet<long>();
        foreach(var table in before.Snapshot.TableNames)
        {
            var a=before.Snapshot.Rows(table);var b=after.Snapshot.Rows(table);
            var added=table=="systems"?newSystems:table=="positions"?newPositions:null;
            if(added is not null&&b.Where(r=>added.Contains(Id(r))).Count()!=added.Count)return false;
            var retained=added is null?b.ToArray():b.Where(r=>!added.Contains(Id(r))).ToArray();
            if(a.Count!=retained.Length||!a.Zip(retained).All(pair=>SameRow(pair.First,pair.Second)))return false;
        }
        return true;
    }
    private static void CheckMap(Image before,Image after,SqlKpCopyReceiptMap map,string name)
    {
        Need(map.SourceId==SourceSystem&&map.DestinationDigest is {Length:64}&&map.Sections.SequenceEqual([new SqlKpCopyReceiptMap.Edge(SourceSystem,map.TargetId)])&&
            map.Positions.Select(e=>e.Source).SequenceEqual(CopiedPositions),"wrong generated source system/position map");
        var targetSystems=after.DestinationRaw.Snapshot.Rows("systems");
        var section=targetSystems.Single(r=>Id(r)==map.TargetId);
        Need(SqlInteger.RequireInt64(section["contract_id"])==Destination&&section["parent_id"] is null&&SqlInteger.RequireInt64(section["order"])==DestinationSystems&&
            Equals(section["name"],name)&&section["stage_sys_src"] is null&&Equals(section["heading"],"")&&Equals(section["source_num"],""),"new system native owner/order/name differs");
        var src=before.SourceRaw.Snapshot.Rows("positions").Where(r=>CopiedPositions.Contains(Id(r))).ToDictionary(Id);
        var dst=after.DestinationRaw.Snapshot.Rows("positions").ToDictionary(Id);
        var ids=map.Positions.ToDictionary(e=>e.Source,e=>e.Target);
        foreach(var edge in map.Positions)
        {
            var old=src[edge.Source];var now=dst[edge.Target];
            Need(SqlInteger.RequireInt64(now["system_id"])==map.TargetId&&
                (old["parent_id"] is null?now["parent_id"] is null:SqlInteger.RequireInt64(now["parent_id"])==ids[SqlInteger.RequireInt64(old["parent_id"])])&&
                old.Count==now.Count&&old.All(field=>field.Key is "id" or "system_id" or "parent_id" ||
                    now.TryGetValue(field.Key,out var value)&&SameValue(field.Value,value)),"copied native position fields/parent differ");
        }
        Need(SqlInteger.RequireInt64(dst[ids[Child]]["parent_id"])==ids[Parent],"component did not follow mapped physical parent");
    }

    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual MainWindow absent");
        object? M(string n)=>F(page,n);var session=(Guid)M("_scopedSession")!;
        var grid=Named<DataGrid>(page,"EstimateGrid");
        bool Current()=>main.IsCurrentEstimatePage(Source,SourceObject,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate");
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            !page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_scopedSystemCopyPreparing") is false;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(Func<bool> done,string reason){Program.PumpUntil(()=>Failed()||done(),reason);Need(!Failed()&&done(),reason+" status="+Named<TextBlock>(main,"StatusText").Text);}
        Wait(Idle,"clean actual source owner");var before=Read(cs,nonce);var name=$"R38 system copy {fixture!.DatabaseGuid:N}";
        var initial=before.SourceRaw.Snapshot.Rows("positions").Where(r=>SqlInteger.RequireInt64(r["system_id"])==SourceSystem).ToArray();
        Need(before.Journal==0&&History().Length==0&&History(false).Length==0,"fixture must be pristine J0 and own history empty");
        Need(before.SourceDto.Positions==SourcePositions&&before.SourceDto.Systems==SourceSystems&&
            before.DestinationDto.Positions==DestinationPositions&&before.DestinationDto.Systems==DestinationSystems,
            $"independent source/target row counts differ: {before.SourceDto.Positions}/{before.SourceDto.Systems}, {before.DestinationDto.Positions}/{before.DestinationDto.Systems}");
        Need(initial.Select(Id).SequenceEqual(CopiedPositions)&&initial.Count(r=>r["parent_id"] is not null)==1&&
            SqlInteger.RequireInt64(initial.Single(r=>Id(r)==Child)["parent_id"])==Parent,"native root/component shape differs");
        Need(before.SourceDto.NativeSectionOrders?.Count==SourceSystems&&before.SourceDto.NativePositionOrders?.Count==SourcePositions&&
            SqlSystemCopyCommand.SupportsPlainSystem(before.SourceDto,SourceSystem),"independent native order/source support missing");
        var independentShape=SqlSystemCopyCommand.CaptureDisplayed(before.SourceDto,SourceSystem);
        Need(M("_estimate") is EstimateDocument displayed&&SqlSystemCopyCommand.SupportsPlainSystem(displayed,SourceSystem),
            "actual displayed source system is not eligible");
        var visibleShape=SqlSystemCopyCommand.CaptureDisplayed((EstimateDocument)M("_estimate")!,SourceSystem);
        Need(independentShape.Order.SequenceEqual(visibleShape.Order)&&independentShape.Positions.SequenceEqual(visibleShape.Positions)&&
            independentShape.Positions.Select(p=>p.Id).SequenceEqual(CopiedPositions),"displayed native source shape differs from independent SQL checkpoint");
        Need(before.SourceDto.Form==before.DestinationDto.Form&&before.SourceDto.RoundRows==before.DestinationDto.RoundRows&&
            !before.SourceDto.VatTop&&!before.DestinationDto.VatTop&&before.DestinationDto.Totals.DiscountPercent==0m&&
            before.SourceDto.VatRate==before.DestinationDto.VatRate,"financial basis differs");
        void Frame(long journal,SqlKpCopyReceiptMap? map)
        {
            var a=Read(cs,nonce);int delta=map is null?0:1;
            Need(a.Journal==journal&&a.Kinds.SetEquals(before.Kinds)&&before.SourceRaw.MatchesDocument(a.SourceRaw)&&
                a.SourceDto.Totals==before.SourceDto.Totals&&OriginalDestinationPreserved(before.DestinationRaw,a.DestinationRaw,map)&&
                a.DestinationDto.Systems==DestinationSystems+delta&&a.DestinationDto.Positions==DestinationPositions+delta*CopiedPositions.Length&&
                Current()&&M("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(a.Cursor)&&
                M("_estimate") is EstimateDocument shown&&shown.ContractId==Source&&shown.Totals==before.SourceDto.Totals&&
                shown.Positions==SourcePositions&&shown.Systems==SourceSystems,"source/target exact native collateral or owner restoration differs");
            var labels=EstimateView.FormatEstimateMoneyLabels(before.SourceDto,provisional:false);
            Need(Named<TextBlock>(page,"TotalText").Text==labels.Total&&Named<TextBlock>(page,"MaterialsText").Text==labels.Materials,"visible original source footer changed");
            if(map is not null)
            {
                CheckMap(before,a,map,name);
                decimal amount=before.SourceDto.Rows.Single(r=>r.IsSystem&&r.SystemId==SourceSystem).Amount;
                var originalTotals=before.DestinationDto.Totals;decimal total=originalTotals.Total+amount;
                Need(a.DestinationDto.Rows.Single(r=>r.IsSystem&&r.SystemId==map.TargetId).Amount==amount&&
                    a.DestinationDto.Totals==(originalTotals with {Materials=originalTotals.Materials+amount,Net=originalTotals.Net+amount,
                        Total=total,Vat=Money.VatIncluded(total,originalTotals.VatRate),Positions=originalTotals.Positions+CopiedPositions.Length}),
                    "destination system subtotal or canonical material/net/total/VAT differs");
            }
            else Need(before.DestinationRaw.MatchesDocument(a.DestinationRaw)&&a.DestinationDto.Totals==before.DestinationDto.Totals,"original destination graph not restored");
            Console.WriteLine($"FINAL_QA_SYSTEM_COPY_FRAME journal={journal} source={SourcePositions} target={a.DestinationDto.Positions} generated={map?.TargetId} original_rows_exact=true target_total={a.DestinationDto.Totals.Total}");
        }
        Frame(0,null);
        MenuItem OpenMenu()
        {
            var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem&&r.Source.SystemId==SourceSystem);
            var column=grid.Columns.Single(c=>c.SortMemberPath=="name"&&c.Visibility==Visibility.Visible);
            main.Activate();grid.ScrollIntoView(row,column);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,column)??throw new InvalidOperationException("source header not realized");
            GridEditingChecks.Click(cell,1);Need(!cell.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,row)&&grid.SelectedItems.Count==1&&ContextMenuTarget.KeyboardCell(grid).IsValid,"actual system header selection failed");
            watchGrid=grid;openedMenu=null;openedCount=0;
            try
            {
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[cell,true,-1d,-1d],null)!;
                cell.RaiseEvent(args);Need(args.Handled,"actual keyboard context route not handled");
                Wait(()=>openedMenu is not null,"actual copy system menu");
                Need(openedCount==1&&openedMenu is {IsOpen:true}&&ReferenceEquals(openedMenu.PlacementTarget,grid),"wrong actual context popup");
                var items=openedMenu!.Items.OfType<MenuItem>().ToArray();
                // The row context menu and toolbar Add-options menu deliberately
                // have different captions for the same existing safe command.
                var copies=items.Where(i=>Equals(i.Header,"Копировать систему…")).ToArray();
                Need(copies.Length==1,"exact context copy command missing; actual captions="+string.Join(" | ",items.Select(i=>i.Header)));
                var copy=copies.Single();
                Need(copy.IsEnabled,"actual context system copy disabled: "+copy.ToolTip);
                Need(typeof(EstimateView).GetMethod("CanStartScopedSystemCopy",Members)!.Invoke(page,[row]) is true,
                    "actual selected source no longer passes existing copy admission");
                return copy;
            }
            finally{if(openedMenu is not null)openedMenu.IsOpen=false;watchGrid=null;cell.Focus();}
        }
        Directory.CreateDirectory(Path.GetDirectoryName(AttemptPath)!);
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(marker,new{fixture,Source,SourceObject,Destination,DestinationObject,SourceSystem,CopiedPositions,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
        var action=OpenMenu();Exception? dialogError=null;bool approved=false;string dialogPhase="open actual modal";
        CostTabToolbarChecks.OpenModal<SystemCopyDialog>(()=>action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),dialog=>
        {
            try
            {
                Need(ReferenceEquals(dialog.Owner,main)&&dialog.Target?.Id==Source&&dialog.Title=="Копировать систему","actual copy dialog owner/default/title differs");
                dialogPhase="identify exact visible name field and target selector";
                // The ComboBox template contains a hidden PART_EditableTextBox.
                // Identify the dialog's own fields, then require their unique
                // actual visible visual-tree instances; no action bypass.
                var names=F(dialog,"_name") as TextBox??throw new InvalidOperationException("dialog name field absent");
                var combo=F(dialog,"_targets") as ComboBox??throw new InvalidOperationException("dialog target selector absent");
                Need(names.IsVisible&&names.IsEnabled&&!names.IsReadOnly&&CostTabToolbarChecks.Walk<TextBox>(dialog).Count(t=>ReferenceEquals(t,names))==1,
                    "dialog name field is not its unique visible actual instance");
                Need(combo.IsVisible&&combo.IsEnabled&&CostTabToolbarChecks.Walk<ComboBox>(dialog).Count(t=>ReferenceEquals(t,combo))==1,
                    "dialog target selector is not its unique visible actual instance");
                var toggles=CostTabToolbarChecks.Walk<CheckBox>(dialog).Where(c=>c.IsVisible&&Equals(c.Content,"Показать КП других объектов")).ToArray();
                var copies=CostTabToolbarChecks.Walk<Button>(dialog).Where(b=>b.IsVisible&&Equals(b.Content,"Копировать")).ToArray();
                var cancels=CostTabToolbarChecks.Walk<Button>(dialog).Where(b=>b.IsVisible&&Equals(b.Content,"Отмена")).ToArray();
                Need(toggles.Length==1&&copies.Length==1&&cancels.Length==1&&cancels[0].IsCancel&&!copies[0].IsCancel,
                    "exact visible cross-object checkbox/Copy/Cancel controls differ");
                var across=toggles.Single();var go=copies.Single();
                dialogPhase="explicitly select different object and real destination";
                DocRow Choice(object item)=>F(item,"Document") as DocRow??item as DocRow??throw new InvalidOperationException("unknown target choice");
                Need(across.IsVisible&&across.IsChecked!=true&&!combo.Items.Cast<object>().Any(i=>Choice(i).Id==Destination),"external target visible before explicit opt-in");
                across.IsChecked=true;names.Text=name;combo.SelectedItem=combo.Items.Cast<object>().Single(i=>Choice(i).Id==Destination);
                Need(dialog.Target?.Id==Destination&&!go.IsEnabled,"target became writable before native review");
                dialogPhase="native destination review";
                string[] VisibleHints()=>CostTabToolbarChecks.Walk<TextBlock>(dialog).Where(t=>t.IsVisible).Select(t=>t.Text).ToArray();
                Program.PumpUntil(()=>dialog.CheckedDestination is not null||!dialog.IsVisible||VisibleHints().Any(t=>t.StartsWith("Назначение недоступно",StringComparison.Ordinal)),"actual source/destination native review");
                Need(dialog.CheckedDestination is not null,"protected source/destination review missing: "+string.Join(" | ",VisibleHints()));
                var basis=dialog.CheckedDestination??throw new InvalidOperationException("protected source/destination review missing");
                Need(go.IsEnabled&&basis.Source==SourceSystem&&basis.Positions.Select(p=>p.Id).SequenceEqual(CopiedPositions)&&
                    basis.CrossObjects is { } reviewed&&basis.Destination is { } dest&&reviewed.Matches(basis.Owner,dest.Identity)&&
                    reviewed==new SqlSystemCopyCommand.ReviewedOwners(Source,SourceObject,Destination,DestinationObject),"exact reviewed native copy shape/owner differs");
                Console.WriteLine("FINAL_QA_SYSTEM_COPY_REVIEW exact_native_source_and_cross_object_destination=true");
                void Confirm(bool accept)
                {
                    dialogPhase=accept?"actual affirmative cross-object confirmation":"actual default-No cross-object confirmation";
                    Exception? error=null;bool seen=false;
                    CostTabToolbarChecks.OpenModal<Window>(()=>Click(go),w=>
                    {
                        try
                        {
                            var text=string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(w).Select(t=>t.Text));var controls=CostTabToolbarChecks.Walk<Button>(w).ToArray();
                            Need(ReferenceEquals(w.Owner,dialog)&&text.Contains("№8, КП №18",StringComparison.Ordinal)&&text.Contains("№10020, КП №20070",StringComparison.Ordinal)&&
                                text.Contains(name,StringComparison.Ordinal)&&text.Contains(before.SourceDto.Rows.Single(r=>r.IsSystem&&r.SystemId==SourceSystem).Name,StringComparison.Ordinal)&&
                                controls.Length==2&&controls.Count(b=>b.IsDefault)==1&&Equals(controls.Single(b=>b.IsDefault).Content,"Нет")&&
                                controls.Count(b=>Equals(b.Content,"Да"))==1&&controls.Count(b=>Equals(b.Content,"Нет"))==1,"cross-object confirmation lacks exact owners/source/name/default No");
                            seen=true;Click(controls.Single(b=>Equals(b.Content,accept?"Да":"Нет")));
                        }catch(Exception ex){error=ex;if(w.Owner==dialog)w.Close();}
                    });Need(seen&&error is null,"cross-object confirmation failed: "+error);
                }
                Confirm(false);Need(dialog.IsVisible&&ReferenceEquals(dialog.CheckedDestination,basis)&&go.IsEnabled,"No did not retain verified copy preview");
                Frame(0,null);Console.WriteLine("FINAL_QA_SYSTEM_COPY_CANCEL J0 unchanged");Confirm(true);approved=true;
            }
            catch(Exception ex){dialogError=ex;if(dialog.IsVisible)dialog.Close();}
        });
        Need(approved&&dialogError is null,"actual system copy modal failed phase="+dialogPhase+": "+dialogError);
        Wait(()=>Idle()&&History().Length==1&&History(false).Length==0,"authoritative copy receipt");
        var ops=new HashSet<Guid>();
        SqlKpCopyReceiptMap? Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,bool undo)
        {
            var cmd=step.Command;Need(cmd.Adapter is SqlSystemCopyCommand,"wrong system copy adapter");var copy=(SqlSystemCopyCommand)cmd.Adapter;
            Need(copy.IsUndo==undo&&copy.OwnsHistoryDestination(Source,SourceObject,Destination,DestinationObject)&&ops.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,Destination,SqlSystemCopyCommand.CopyField),"wrong exact copy command owner/intent");
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
            Need(copy.ReadConfirmed(conn,tx,Source,fixture!.Epoch,receipt,default)==0,"remote copy must not focus a local phantom row");
            SqlKpCopyReceiptMap? mapped=null;
            if(undo)Need(receipt.GeneratedIdentity is null,"Undo generated a new identity");
            else
            {
                var stored=SqlKpCopyReceiptMap.ReadStored(conn,tx,cmd.Intent,default);
                Need(receipt.GeneratedIdentity is { } generated&&generated.AsSpan().SequenceEqual(stored),"generated identity differs from exact journal payload");
                mapped=SqlKpCopyReceiptMap.Decode(stored,cmd.Intent,nonce,SourceSystem);
            }
            tx.Commit();Console.WriteLine($"FINAL_QA_SYSTEM_COPY_RECEIPT op={cmd.Intent.OperationId:D} undo={undo} root={mapped?.TargetId} positions={mapped?.Positions.Count} exact=true");return mapped;
        }
        var first=Verify(History()[^1],false)!;Frame(1,first);
        void Inverse(bool undo)
        {
            var button=Named<Button>(page,undo?"UndoButton":"RedoButton");Wait(()=>Idle()&&button.IsVisible&&button.IsEnabled,"actual own system copy history available");
            Click(button);Wait(()=>Idle()&&History().Length==(undo?0:1)&&History(false).Length==(undo?1:0),"actual own system copy history confirmed");
        }
        Inverse(true);Need(Verify(History(false)[^1],true) is null,"undo map unexpected");Frame(2,null);
        Inverse(false);var redone=Verify(History()[^1],false)!;Need(redone.TargetId!=first.TargetId&&!redone.Positions.Select(e=>e.Target).Intersect(first.Positions.Select(e=>e.Target)).Any(),"redo reused removed generated identities");Frame(3,redone);
        Inverse(true);Need(Verify(History(false)[^1],true) is null&&ops.Count==4,"wrong four history receipts");Frame(4,null);
        Console.WriteLine("FINAL_QA_SYSTEM_COPY PASS: cross-object real context copy and confirmation No J0; generated root+seven positions/direct component mapped, original source and destination raw members preserved, own Undo/Redo/Undo four exact receipts.");return 0;
    }
}

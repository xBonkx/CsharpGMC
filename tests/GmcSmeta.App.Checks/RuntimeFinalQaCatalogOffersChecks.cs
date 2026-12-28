using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A genuine native KP39 and two existing first-page catalog offers. Actual
// «Из справочника» -> checkboxes/quantities -> confirmation No/Yes -> own batch
// history. Existing catalog and donor prices are read-only; no OS clipboard.
internal static partial class RuntimeFinalQaCatalogOffersChecks
{
    internal const string Flag="GMC_INPUT_FINAL_QA_CATALOG_OFFERS_ONLY",ManifestFlag="GMC_INPUT_CATALOG_OFFERS_MANIFEST";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const int Document=39,ObjectId=13,SystemId=1642,Anchor=16762,Positions=16,Systems=16;
    private static readonly long[] CatalogIds=[2515,2080],DonorIds=[11007,10180];
    private static readonly decimal[] Quantities=[2m,3m];
    private sealed record Fixture(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch);
    private static Fixture? fixture;
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",$"catalog-offers-{fixture!.DatabaseGuid:N}-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_CATALOG_OFFERS: "+why+"; no replay");}
    private static object? F(object target,string name)=>target.GetType().GetField(name,Members)?.GetValue(target)??
        target.GetType().GetProperty(name,Members)?.GetValue(target);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static T Field<T>(object target,string name)=>F(target,name) is T value?value:throw new InvalidOperationException("Missing exact control "+name);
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
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"actual button unavailable");((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        var path=Environment.GetEnvironmentVariable(ManifestFlag)??"";
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Path.IsPathFullyQualified(path)&&
            !path.StartsWith("\\\\",StringComparison.Ordinal),"explicit locally isolated test manifest required");
        var f=JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path))??throw new InvalidDataException("Invalid catalogue offer manifest");
        Need(Regex.IsMatch(catalog,@"\AGmcSmetaPilot_Test_Dot_CatalogOffers_[0-9a-f]{12}\z")&&f.Database==catalog&&f.DatabaseGuid==guid&&guid!=Guid.Empty&&
            f.Epoch==epoch&&epoch!=Guid.Empty&&f.Deployment==deployment&&Guid.TryParseExact(deployment,"N",out var d)&&d!=Guid.Empty&&
            d.ToString("N")==deployment&&document==Document&&(fixture is null||fixture==f),"exact ordinary fixture identity required");
        fixture=f;Need(!File.Exists(AttemptPath),"catalogue offer fixture consumed");
    }
    private sealed record Image(CellWriteBaseline Raw,EstimateDocument Dto,SqlWriteFeedCursor Cursor,IReadOnlySet<string> Kinds,
        long Journal,string Catalogue,string Donors,long[] Collateral,long[] GeneratedDependencies);
    private static Image Read(string cs,string nonce,long[]? generated=null,int document=Document,int owner=ObjectId,double secondDonorPrice=4230d)
    {
        Need(secondDonorPrice is 4230d or 4231d,"exact reviewed donor price required");
        var f=fixture!;using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime WHERE id=1 AND deployment_id=@deployment AND epoch=@epoch)
                AND EXISTS(SELECT 1 FROM dbo.contracts WHERE id=@document AND object_id=@owner AND company_id=2 AND kind=N'kp'
                    AND locked=0 AND stage_of IS NULL AND stage_rest=0 AND agreement_id IS NULL AND base_contract_id IS NULL
                    AND annex_number=N'' AND smr_mode=N'sum' AND m2_mode=N'' AND form=N'' AND vat_rate=22 AND discount_percent=0)
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=@document OR base_contract_id=@document)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@document)
                AND EXISTS(SELECT 1 FROM dbo.positions WHERE id=11007 AND catalog_item_id=2515 AND price=CONVERT(float,321.66) AND purchase_price IS NULL)
                AND EXISTS(SELECT 1 FROM dbo.positions WHERE id=10180 AND catalog_item_id=2080 AND price=@secondDonorPrice AND purchase_price=2760)
            THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",f.Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",f.DatabaseGuid);verify.Parameters.AddWithValue("@deployment",f.Deployment);
            verify.Parameters.Add("@secondDonorPrice",SqlDbType.Float).Value=secondDonorPrice;
            verify.Parameters.AddWithValue("@epoch",f.Epoch);verify.Parameters.AddWithValue("@document",document);verify.Parameters.AddWithValue("@owner",owner);Need(verify.ExecuteScalar() is true,"wrong native identity, owner or exact donor offers");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(cursor.ProtocolEpoch==f.Epoch&&!cursor.IsPartial&&kinds.Contains(SqlRootPositionInsertCommand.FixtureKind)&&
            SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default)&&!kinds.Contains("fixture32_kp_copy"),"wrong standard native capability");
        var raw=SqlServerDatabase.ReadCellWriteBaseline(conn,tx,document)??throw new InvalidOperationException("owner raw absent");
        var dto=EstimateReader.LoadSqlAsync(conn,document,default,tx,includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
        using var cmd=new SqlCommand("""
            SELECT (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
                (SELECT c.* FROM dbo.catalog_items c WHERE c.id IN(2515,2080) ORDER BY c.id FOR JSON PATH,INCLUDE_NULL_VALUES),
                (SELECT p.* FROM dbo.positions p WHERE p.id IN(11007,10180) ORDER BY p.id FOR JSON PATH,INCLUDE_NULL_VALUES);
            SELECT (SELECT COUNT_BIG(*) FROM dbo.catalog_items),(SELECT COUNT_BIG(*) FROM dbo.procurement),
                (SELECT COUNT_BIG(*) FROM dbo.movements),(SELECT COUNT_BIG(*) FROM dbo.shipment_lines),
                (SELECT COUNT_BIG(*) FROM dbo.acts),(SELECT COUNT_BIG(*) FROM dbo.act_lines),
                (SELECT COUNT_BIG(*) FROM dbo.systems),(SELECT COUNT_BIG(*) FROM dbo.contracts);
            SELECT (SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id IN(@a,@b)),
                (SELECT COUNT_BIG(*) FROM dbo.movements WHERE position_id IN(@a,@b)),
                (SELECT COUNT_BIG(*) FROM dbo.shipment_lines WHERE position_id IN(@a,@b)),
                (SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE position_id IN(@a,@b)),
                (SELECT COUNT_BIG(*) FROM dbo.positions WHERE stage_src IN(@a,@b) OR parent_id IN(@a,@b));
            """,conn,tx);
        var ids=generated??[-1,-1];Need(ids.Length==2,"wrong generated count");
        cmd.Parameters.AddWithValue("@a",ids[0]);cmd.Parameters.AddWithValue("@b",ids[1]);
        using var reader=cmd.ExecuteReader();
        Need(reader.Read(),"journal absent");var journal=reader.GetInt64(0);var catalog=reader.GetString(1);var donors=reader.GetString(2);
        Need(!reader.Read()&&reader.NextResult()&&reader.Read(),"collateral absent");var counts=Enumerable.Range(0,reader.FieldCount).Select(reader.GetInt64).ToArray();
        Need(!reader.Read()&&reader.NextResult()&&reader.Read(),"generated dependencies absent");var deps=Enumerable.Range(0,reader.FieldCount).Select(reader.GetInt64).ToArray();
        Need(!reader.Read()&&!reader.NextResult(),"ambiguous native counts");
        reader.Close();tx.Commit();return new(raw,dto,cursor,kinds,journal,catalog,donors,counts,deps);
    }
    private static bool Retained(CellWriteBaseline before,CellWriteBaseline after,long[]? generated,long? generatedSection=null)
    {
        var ids=generated?.ToHashSet()??[];
        if(before.ContractId!=after.ContractId||before.Context!=after.Context||!before.Snapshot.TableNames.ToHashSet().SetEquals(after.Snapshot.TableNames))return false;
        foreach(var table in before.Snapshot.TableNames)
        {
            var a=before.Snapshot.Rows(table);var b=after.Snapshot.Rows(table);
            var kept=table=="positions"?b.Where(r=>!ids.Contains(Id(r))).ToArray():
                table=="systems"&&generatedSection is long section?b.Where(r=>Id(r)!=section).ToArray():b.ToArray();
            int delta=table=="positions"?ids.Count:table=="systems"&&generatedSection.HasValue?1:0;
            if(a.Count!=kept.Length||!a.Zip(kept).All(pair=>SameRow(pair.First,pair.Second))||b.Count!=a.Count+delta)return false;
        }
        return true;
    }
    internal static int Run(EstimateView page,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var main=Window.GetWindow(page) as MainWindow??throw new InvalidOperationException("actual MainWindow absent");
        object? M(string n)=>F(page,n);var session=(Guid)M("_scopedSession")!;
        var grid=Named<DataGrid>(page,"EstimateGrid");var toolbar=Named<Button>(page,"CatalogAddButton");
        bool Current()=>main.IsCurrentEstimatePage(Document,ObjectId,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate");
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            !page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_initialEstimateOpening") is null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(Func<bool> done,string reason){Program.PumpUntil(()=>Failed()||done(),reason);Need(!Failed()&&done(),reason+" status="+Named<TextBlock>(main,"StatusText").Text);}
        Wait(Idle,"clean actual owner");var before=Read(cs,nonce);var native=before.Raw.Snapshot.Rows("positions").ToDictionary(Id);
        Need(before.Journal==0&&before.Dto.Positions==Positions&&before.Dto.Systems==Systems&&before.Dto.NativePositionOrders?.Count==Positions&&
            before.Dto.NativeSectionOrders?.Count==Systems&&!before.Dto.VatTop&&before.Dto.Totals.DiscountPercent==0m&&
            native.Values.Where(r=>Num(r,"system_id")==SystemId).Select(Id).SequenceEqual([(long)Anchor])&&
            Num(native[Anchor],"order")==0&&native[Anchor]["parent_id"] is null&&!SqlFlag.Require(native[Anchor]["out_of_kp"])&&
            History().Length==0&&History(false).Length==0,"exact pristine native placement and financial basis required");
        var independent=SqlServerWorkspaceNavigation.CatalogOwnedPageAsync(cs,nonce,"",0,201,before.Cursor,default,includeEstimateOffer:true).GetAwaiter().GetResult();
        var offers=CatalogIds.Select(id=>independent.Rows.Single(e=>e.Id==id)).ToArray();
        Need(independent.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&independent.Rows.Take(4).Select(e=>e.Id).SequenceEqual([218L,3339L,2515L,2080L])&&
            offers[0].EstimateOffer is {DonorId:11007} a&&a.Price.MatchesNative(321.66d)&&a.PurchasePrice.Value is null&&
            offers[1].EstimateOffer is {DonorId:10180} b&&b.Price.MatchesNative(4230d)&&b.PurchasePrice.MatchesNative(2760d),
            "exact independently read native offer and nullable/filled purchase price differs");
        decimal amount=13333.32m;
        void Frame(long journal,long[]? ids,long[]? removed=null)
        {
            var actual=Read(cs,nonce,ids??removed);var delta=ids?.Length??0;
            Need(actual.Journal==journal&&actual.Kinds.SetEquals(before.Kinds)&&actual.Catalogue==before.Catalogue&&actual.Donors==before.Donors&&
                actual.Collateral.SequenceEqual(before.Collateral)&&actual.GeneratedDependencies.All(x=>x==0)&&Retained(before.Raw,actual.Raw,ids)&&
                actual.Dto.Positions==Positions+delta&&actual.Dto.Systems==Systems&&Current()&&
                M("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(actual.Cursor)&&M("_estimate") is EstimateDocument shown&&
                shown.Positions==actual.Dto.Positions&&shown.Totals==actual.Dto.Totals,"exact original rows, catalogue, donors, protected links or visible owner differ");
            var totals=before.Dto.Totals;var sum=delta==0?0m:amount;
            Need(actual.Dto.Totals==(totals with {Materials=totals.Materials+sum,Net=totals.Net+sum,Total=totals.Total+sum,
                Vat=Money.VatIncluded(totals.Total+sum,totals.VatRate),Positions=totals.Positions+delta}),"canonical total/VAT differs");
            var labels=EstimateView.FormatEstimateMoneyLabels(actual.Dto,provisional:false);
            Need(Named<TextBlock>(page,"TotalText").Text==labels.Total&&Named<TextBlock>(page,"MaterialsText").Text==labels.Materials,"visible totals differ");
            if(ids is not null)
            {
                var physical=actual.Raw.Snapshot.Rows("positions").ToDictionary(Id);
                for(int i=0;i<2;i++)
                {
                    var r=physical[ids[i]];var e=offers[i];var offer=e.EstimateOffer!.Value;
                    Need(Num(r,"system_id")==SystemId&&Num(r,"order")==1+i&&r["parent_id"] is null&&Num(r,"catalog_item_id")==e.Id&&
                        Equals(r["name"],e.Name)&&Equals(r["unit"],e.Unit)&&SameValue(r["qty"],(double)Quantities[i])&&
                        offer.Price.MatchesNative(r["price"])&&offer.PurchasePrice.MatchesNative(r["purchase_price"])&&
                        r["work_price"] is null&&r["work_cost"] is null&&r["work_sell"] is null&&r["stage_src"] is null&&r["source_row"] is null&&
                        r["area_manual"] is null&&!SqlFlag.Require(r["out_of_kp"])&&
                        new[]{"num","basis","extra_json","note","formulas","cost_note","cost_color"}.All(k=>r[k] is ""),
                        "new native catalogue row quantity/price/purchase absence/defaults differ");
                    var shownRow=grid.Items.OfType<EditableEstimateRow>().Single(row=>row.Id==ids[i]&&!row.IsSystem);
                    Need(shownRow.Source.SystemId==SystemId&&shownRow.Source.ParentPositionId is null&&shownRow.Source.Qty==Quantities[i]&&shownRow.Source.Price==e.Price,
                        "actual visible generated row differs");
                }
            }
            else Need(before.Raw.MatchesDocument(actual.Raw),"own Undo did not restore all original rows");
            Console.WriteLine($"FINAL_QA_CATALOG_OFFERS_FRAME journal={journal} native={actual.Dto.Positions} generated={string.Join(",",ids??[])} offers_exact=true total={actual.Dto.Totals.Total}");
        }
        Frame(0,null);
        var sectionName=before.Dto.Rows.Single(r=>r.IsSystem&&r.SystemId==SystemId).Name;
        var anchorName=before.Dto.PositionsInOrder.Single(r=>r.Id==Anchor).Name;
        void SelectAnchor()
        {
            var row=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==Anchor&&!r.IsSystem&&!r.IsSub);
            var col=grid.Columns.Single(c=>c.SortMemberPath=="name"&&c.Visibility==Visibility.Visible);
            main.Activate();grid.ScrollIntoView(row,col);grid.UpdateLayout();
            var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("actual anchor cell absent");
            GridEditingChecks.Click(cell,1);
            Need(!cell.IsEditing&&ReferenceEquals(grid.SelectedItem,row)&&ReferenceEquals(grid.CurrentItem,row)&&grid.SelectedItems.Count==1&&
                typeof(EstimateView).GetMethod("CanStartScopedPositionInsert",Members)!.Invoke(page,new object?[]{row,false,null}) is true&&
                toolbar.IsVisible&&toolbar.IsEnabled&&Equals(toolbar.Content,"Из справочника"),"actual exact placement toolbar unavailable");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(AttemptPath)!);
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {JsonSerializer.Serialize(marker,new{fixture,Document,SystemId,Anchor,CatalogIds,DonorIds,Quantities,Session=session,StartedUtc=DateTime.UtcNow});marker.Flush(true);}
        void Choose(bool accept)
        {
            SelectAnchor();int phase=0;Exception? error=null;CatalogPickerWindow? dialog=null;bool busy=false;var clock=Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(25)};
            timer.Tick+=(_,_) =>
            {
                if(busy)return;busy=true;
                try
                {
                    if(clock.Elapsed>TimeSpan.FromSeconds(35))throw new TimeoutException("catalogue picker/confirmation phase "+phase);
                    if(phase==0)
                    {
                        var wrong=Application.Current.Windows.OfType<CatalogWindow>().SingleOrDefault(w=>w.IsVisible&&w.Owner==main);
                        if(wrong is not null){wrong.Close();throw new InvalidOperationException("actual toolbar opened browse-only catalogue");}
                        dialog=Application.Current.Windows.OfType<CatalogPickerWindow>().SingleOrDefault(w=>w.IsVisible&&w.Owner==main);
                        if(dialog is null||!Field<bool>(dialog,"_pageReady"))return;
                        Need(Field<Func<bool>>(dialog,"_scopedOwner")()&&Current(),"exact picker owner changed");
                        var picker=Field<DataGrid>(dialog,"_items");var rows=Field<IReadOnlyList<CatalogPickRow>>(dialog,"_rows");
                        Need(ReferenceEquals(picker.ItemsSource,rows)&&rows.Select(e=>e.Id).SequenceEqual(independent.Rows.Take(200).Select(e=>e.Id))&&
                            rows.All(e=>!e.Selected&&e.Qty=="1"),"actual native page/default selection differs");
                        var checkCol=picker.Columns.OfType<DataGridCheckBoxColumn>().Single();
                        var qtyCol=picker.Columns.OfType<DataGridTextColumn>().Single(c=>c.Binding is Binding binding&&binding.Path.Path==nameof(CatalogPickRow.Qty));
                        DataGridCell Edit(CatalogPickRow row,DataGridColumn col)
                        {
                            picker.ScrollIntoView(row,col);picker.UpdateLayout();
                            var cell=ScopedEnterHarness.VisibleCell(picker,row,col)??throw new InvalidOperationException("actual picker cell absent");
                            GridEditingChecks.Click(cell,1);
                            if(!cell.IsEditing)Need(picker.BeginEdit(),"actual picker edit refused");
                            picker.UpdateLayout();Need(cell.IsEditing&&ReferenceEquals(picker.CurrentCell.Item,row),"wrong actual picker editor");
                            return cell;
                        }
                        foreach(var (e,i) in offers.Select((entry,i)=>(entry,i)))
                        {
                            var row=rows.Single(x=>x.Id==e.Id);Need(row.ScopedOffer==e&&row.Name==e.Name&&row.Unit==e.Unit&&row.Price==e.Price&&
                                row.PurchasePrice==e.PurchasePrice,"displayed offer differs from independent native read");
                            var cell=Edit(row,checkCol);
                            var check=CostTabToolbarChecks.Walk<CheckBox>(cell).Single(x=>x.IsVisible&&x.IsEnabled);
                            if(!row.Selected)((IToggleProvider)new CheckBoxAutomationPeer(check).GetPattern(PatternInterface.Toggle)!).Toggle();
                            Need(GridEditInteraction.TryCommitEditor(picker)&&row.Selected,"actual mark failed");
                            var qtyCell=Edit(row,qtyCol);
                            var editor=CostTabToolbarChecks.Walk<TextBox>(qtyCell).Single(x=>x.IsVisible&&x.IsEnabled&&!x.IsReadOnly);
                            var quantity=Quantities[i].ToString(CultureInfo.InvariantCulture);
                            ((IValueProvider)new TextBoxAutomationPeer(editor).GetPattern(PatternInterface.Value)!).SetValue(quantity);
                            Need(GridEditInteraction.TryCommitEditor(picker)&&row.Qty==quantity&&row.Selected,"actual quantity edit/mark failed");
                        }
                        var chosen=Field<Dictionary<long,CatalogPickRow>>(dialog,"_chosen");
                        Need(chosen.Keys.SequenceEqual(CatalogIds)&&chosen.Values.All(x=>x.Selected)&&dialog.PickedScoped.Count==0,"exact selected native offer set differs");
                        phase=1;Click(Field<Button>(dialog,"_add"));return;
                    }
                    if(phase==1)
                    {
                        var confirm=Application.Current.Windows.Cast<Window>().SingleOrDefault(w=>w.IsVisible&&w.Owner==main&&w.Title=="Из справочника");
                        if(confirm is null)return;
                        var text=string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(confirm).Select(t=>t.Text));
                        var buttons=CostTabToolbarChecks.Walk<Button>(confirm).Where(b=>b.IsVisible).ToArray();
                        Need(dialog is not null&&!dialog.IsVisible&&dialog.DialogResult==true&&dialog.PickedScoped.Select(p=>p.Entry.Id).SequenceEqual(CatalogIds)&&
                            dialog.PickedScoped.Select(p=>p.Qty).SequenceEqual(Quantities)&&text.Contains("Добавить позиций: 2",StringComparison.Ordinal)&&
                            text.Contains(sectionName,StringComparison.Ordinal)&&text.Contains(anchorName,StringComparison.Ordinal)&&
                            offers.Select((e,i)=>(e,i)).All(x=>text.Contains($"{x.e.Name}: {Quantities[x.i]:G} {x.e.Unit}. Цена: {Money.Format(x.e.Price)}; закупка: {(x.e.EstimateOffer!.Value.PurchasePrice.Value is null?"не указана":Money.Format(x.e.PurchasePrice))}.",StringComparison.Ordinal))&&
                            buttons.Length==2&&buttons.Count(b=>b.IsDefault)==1&&Equals(buttons.Single(b=>b.IsDefault).Content,"Нет")&&
                            buttons.Count(b=>Equals(b.Content,"Да"))==1&&buttons.Count(b=>Equals(b.Content,"Нет"))==1,
                            "confirmation lacks exact native offers, quantities, target or default No");
                        phase=2;timer.Stop();Click(buttons.Single(b=>Equals(b.Content,accept?"Да":"Нет")));
                    }
                }
                catch(Exception ex)
                {
                    error=ex;timer.Stop();
                    var confirm=Application.Current.Windows.Cast<Window>().SingleOrDefault(w=>w.IsVisible&&w.Owner==main&&w.Title=="Из справочника");
                    confirm?.Close();if(dialog is {IsVisible:true}&&dialog.Owner==main)dialog.Close();
                }
                finally{busy=false;}
            };
            timer.Start();try{Click(toolbar);Wait(()=>error is not null||phase==2,"actual picker and confirmation");}finally{timer.Stop();}
            Need(error is null&&phase==2,"actual catalogue picker/confirmation failed: "+error);
            Wait(()=>Idle()&&History().Length==(accept?1:0)&&History(false).Length==0,"actual catalogue decision settled");
            Console.WriteLine($"FINAL_QA_CATALOG_OFFERS_CONFIRM accept={accept} exact_native_offers=true");
        }
        Choose(false);Frame(0,null);Choose(true);
        var ops=new HashSet<Guid>();var allGenerated=new HashSet<long>();long[] latest=[];
        void Terminal(bool inserted,int journal,bool onUndoStack)
        {
            var step=History(onUndoStack).Single();var cmd=step.Command;
            var adapter=cmd.Adapter as SqlRootPositionInsertCommand??throw new InvalidOperationException("wrong catalogue batch adapter");
            Need(adapter.IsClipboardInsert&&!adapter.CreatesFirstSection&&adapter.RemovesRoot!=inserted&&adapter.FixtureNonce==nonce&&
                ops.Add(cmd.Intent.OperationId)&&cmd.Intent.Changes.Count==1&&
                cmd.Intent.Changes.Single().Target==new SqlWriteTarget(SqlWriteEntity.System,SystemId,"root_position_creation"),"wrong typed catalogue destination");
            if(inserted)
            {
                bool Expect(long id,string field,object? value)=>cmd.Intent.Expectations.Any(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.CatalogItem,id,field)&&x.Expected.MatchesNative(value));
                Need(offers.Select((e,i)=>(e,i)).All(x=>Expect(x.e.Id,"catalog_insert_donor",DonorIds[x.i])&&Expect(x.e.Id,"catalog_insert_quantity",(double)Quantities[x.i])&&
                    Expect(x.e.Id,"catalog_insert_price",x.e.EstimateOffer!.Value.Price.Value)&&Expect(x.e.Id,"catalog_insert_purchase_price",x.e.EstimateOffer!.Value.PurchasePrice.Value)),
                    "wrong exact independently captured catalogue donor/quantity/native price expectations");
            }
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            Need(receipt.GeneratedIdentity is not null,"protected generated batch identity absent");
            var payload=receipt.GeneratedIdentity!;var decoded=adapter.DecodeClipboardBatchIdentity(payload,new SqlWriteGeneratedIds.RequestIdentity(cmd.Intent));var map=decoded.Ids;
            Need(decoded.Catalog is null&&map.Length==2&&map.Distinct().Count()==2&&!map.Any(native.ContainsKey),"wrong protected catalogue position map");
            if(inserted){Need(map.All(allGenerated.Add),"Redo reused generated identities");latest=map;}
            else Need(map.SequenceEqual(latest),"Undo removed IDs not owned by exact previous receipt");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
                Need((inserted?adapter.ReadCreatedId(conn,tx):adapter.ReadRemovedId(conn,tx,default,payload))==map[0],"native receipt identity differs");tx.Commit();
            }
            Frame(journal,inserted?map:null,inserted?null:map);
            Console.WriteLine($"FINAL_QA_CATALOG_OFFERS_RECEIPT op={cmd.Intent.OperationId:D} inserted={inserted} ids={string.Join(",",map)} exact=true");
        }
        Terminal(true,1,true);
        void Inverse(bool ownUndo,int journal)
        {
            var button=Named<Button>(page,ownUndo?"UndoButton":"RedoButton");
            Wait(()=>Idle()&&button.IsEnabled&&History(ownUndo).Length==1,"actual own catalogue inverse available");Click(button);
            Wait(()=>Idle()&&History(!ownUndo).Length==1&&History(ownUndo).Length==0,"actual catalogue inverse settled");
            Terminal(!ownUndo,journal,!ownUndo);
        }
        Inverse(true,2);Inverse(false,3);Inverse(true,4);
        Need(ops.Count==4&&allGenerated.Count==4,"wrong native history");
        Console.WriteLine("FINAL_QA_CATALOG_OFFERS PASS: actual picker two existing nullable/filled offers, quantities 2/3, confirmation No J0, exact native/visible sums, no catalogue or stock mutation, own Undo/Redo/Undo four receipts.");return 0;
    }
}
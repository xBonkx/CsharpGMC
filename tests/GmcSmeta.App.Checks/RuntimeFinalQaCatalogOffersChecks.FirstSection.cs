using System.Data;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A continuation of the actual New KP UI scenario, on its own newly generated
// empty ordinary KP. Reuse the native offer/batch proof from ordinary insertion;
// this path has a different CatalogWindow and generated section identity.
internal static partial class RuntimeFinalQaCatalogOffersChecks
{
    internal const string FirstManifestFlag="GMC_INPUT_CATALOG_FIRST_MANIFEST";
    internal sealed record FirstTarget(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch,string ConnectionString,
        string EvidenceDirectory,string Marker,bool SingleWithTransport,bool PeerStaleOffer);
    internal static FirstTarget RequireFirstTarget(string manifestPath)
    {
        Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Path.IsPathFullyQualified(manifestPath)&&
            !manifestPath.StartsWith("\\\\",StringComparison.Ordinal),"exact isolated first-section manifest required");
        var selectors=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY",FirstManifestFlag};
        Need(!Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
            !selectors.Contains(name)&&!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))),"clean first-section selectors required");
        string Text(JsonElement root,string name)=>root.GetProperty(name).GetString()??"";
        using var approved=JsonDocument.Parse(File.ReadAllText(manifestPath));var target=approved.RootElement;
        string db=Text(target,"Database"),server=Text(target,"Server"),folder=Text(target,"EvidenceDirectory"),cs=Text(target,"ConnectionString");
        Guid guid=Guid.Parse(Text(target,"DatabaseGuid"));
        Need(server==Environment.MachineName&&guid!=Guid.Empty&&Regex.IsMatch(db,@"\AGmcSmetaPilot_Test_Dot_CatalogFirst_[0-9a-f]{12}\z"),
            "wrong exact first-section target");
        string expected=Path.Combine(@"D:\GMC-S01-Dot-Cache-20261226","catalog-first-"+db[^12..]);
        Need(folder==expected&&Path.GetFullPath(manifestPath)==Path.Combine(expected,"approved-target.json"),"wrong test fixture location");
        var marker=Path.Combine(folder,"catalog-first-attempt.json");Need(!File.Exists(marker),"first-section test consumed");
        using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,"installation-status.json")));var status=install.RootElement;
        string deployment=Text(status,"Deployment");Guid epoch=Guid.Parse(Text(status,"Epoch"));
        Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==server&&Text(status,"Database")==db&&
            Guid.Parse(Text(status,"DatabaseGuid"))==guid&&Guid.TryParseExact(deployment,"N",out var id)&&id!=Guid.Empty&&id.ToString("N")==deployment&&
            epoch!=Guid.Empty&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),
            "official exact test installation not verified");
        var builder=new SqlConnectionStringBuilder(cs);
        Need(builder.InitialCatalog==db&&builder.IntegratedSecurity&&!builder.TrustServerCertificate&&
            builder.DataSource is "localhost" or "tcp:localhost,1433","wrong local protected connection");
        bool single=target.TryGetProperty("SingleWithTransport",out var mode)&&mode.GetBoolean();
        bool peer=target.TryGetProperty("PeerStaleOffer",out var stale)&&stale.GetBoolean();Need(!single||!peer,"mutually exclusive first-section scenarios");
        return new(db,guid,deployment,epoch,cs,folder,marker,single,peer);
    }
    internal static void RunFirstSection(EstimateView page,MainWindow main,string cs,string nonce,FirstTarget target,int document,int owner)
    {
        Need(File.Exists(target.Marker)&&document>0&&owner==12,"exact New KP positive setup required; no standalone first section");
        fixture=new(target.Database,target.DatabaseGuid,target.Deployment,target.Epoch);
        var session=(Guid)F(page,"_scopedSession")!;
        var grid=Named<DataGrid>(page,"EstimateGrid");var toolbar=Named<Button>(page,"CatalogAddButton");
        object? M(string n)=>F(page,n);
        bool Current()=>main.IsCurrentEstimatePage(document,owner,page)&&Equals(M("_scopedSession"),session)&&
            Equals(M("_scopedReadNonce"),nonce)&&Equals(M("_visibleEstimateMode"),"estimate");
        bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
        bool Idle()=>Current()&&!Failed()&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
            !page.HasNestedCacheActivity&&M("_materialsPrewarmScheduled") is false&&M("_initialEstimateOpening") is null;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool u=true)=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(u?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Wait(Func<bool> done,string reason){Program.PumpUntil(()=>Failed()||done(),reason);Need(!Failed()&&done(),reason+" status="+Named<TextBlock>(main,"StatusText").Text);}
        Wait(Idle,"new genuine empty owner settled");
        var created=Read(cs,nonce,document:document,owner:owner);
        Need(created.Journal==1&&created.Dto.Positions==0&&created.Dto.Systems==0&&created.Dto.NativePositionOrders?.Count==0&&
            created.Dto.Totals.Total==0m&&!created.Dto.VatTop&&created.Dto.Totals.DiscountPercent==0m&&
            created.Raw.Snapshot.Rows("positions").Count==0&&created.Raw.Snapshot.Rows("systems").Count==0&&
            M("_scopedFirstSectionOriginal") is SqlRootPositionInsertCommand.Original {SystemId:0,RequiresProtectedIdentity:true} original&&
            original.Identity.ContractId==document&&original.Identity.ObjectId==owner&&grid.SelectedItems.Count==0&&
            History().Length==0&&History(false).Length==0,"exact generated empty owner after separate J1 create differs");
        const decimal transport=137m;
        bool single=target.SingleWithTransport,peerStale=target.PeerStaleOffer;
        long baselineJournal=single?2:1;
        int prefix=single?1:0;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)? expenseStep=null;
        if(single)
        {
            // Use the ordinary footer control and its existing LostFocus
            // handler. No injected adapter or manual SQL prerequisite.
            var box=Named<TextBox>(page,"TransportEdit");
            Need(box.IsVisible&&box.IsEnabled&&!box.IsReadOnly&&NumberText.Parse(box.Text)==0m,"ordinary empty KP transport editor unavailable");
            ((IValueProvider)new TextBoxAutomationPeer(box).GetPattern(PatternInterface.Value)!).SetValue("137");
            Need(box.Text=="137","actual footer transport input differs");
            box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
            Wait(()=>Idle()&&History().Length==1&&History(false).Length==0&&NumberText.Parse(box.Text)==transport&&
                M("_estimate") is EstimateDocument d&&d.Totals.Transport==transport,"actual ordinary transport write settled");
            expenseStep=History().Single();var e=expenseStep.Value;var change=e.Command.Intent.Changes.Single();
            Need(e.Command.Adapter is SqlTotalsArticleCommand&&change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,document,"transport_amount")&&
                (change.Expected.Value is null||change.Expected.MatchesNative(0d))&&change.Desired.MatchesNative((double)transport)&&
                SqlWriteReceipt.IsConfirmed(session,e.Command.Intent,e.Result),"wrong separate typed transport receipt");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,e.Command.Intent,e.Result);tx.Commit();}
            Console.WriteLine($"CATALOG_FIRST_EXPENSE own={session} op={e.Command.Intent.OperationId} transport={transport} actual_footer=true");
        }
        var before=single?Read(cs,nonce,document:document,owner:owner):created;
        if(single)
        {
            var emptyTotals=created.Dto.Totals;
            Need(before.Journal==2&&before.Dto.Positions==0&&before.Dto.Systems==0&&
                before.Dto.Totals==(emptyTotals with{Transport=transport,Net=transport,Total=transport,Vat=Money.VatIncluded(transport,emptyTotals.VatRate)})&&
                before.Catalogue==created.Catalogue&&before.Donors==created.Donors&&before.Collateral.SequenceEqual(created.Collateral)&&
                before.Kinds.SetEquals(created.Kinds)&&before.Raw.Context==created.Raw.Context&&before.Raw.Snapshot.TableNames.ToHashSet().SetEquals(created.Raw.Snapshot.TableNames),
                "ordinary empty KP did not retain exact nonzero expense totals/owner");
            foreach(string table in created.Raw.Snapshot.TableNames)
            {
                var old=created.Raw.Snapshot.Rows(table);var now=before.Raw.Snapshot.Rows(table);
                if(table!="contract"){Need(old.Count==now.Count&&old.Zip(now).All(pair=>SameRow(pair.First,pair.Second)),"transport changed unrelated "+table);continue;}
                var expected=new Dictionary<string,object?>(old.Single());expected["transport_amount"]=(double)transport;
                Need(SameRow(expected,now.Single()),"transport changed another native contract field");
            }
        }
        var independent=SqlServerWorkspaceNavigation.CatalogOwnedPageAsync(cs,nonce,"",0,201,before.Cursor,default,includeEstimateOffer:true).GetAwaiter().GetResult();
        long[] selectedIds=peerStale?[CatalogIds[1]]:single?CatalogIds.Take(1).ToArray():CatalogIds;
        var allOffers=CatalogIds.Select(id=>independent.Rows.Single(e=>e.Id==id)).ToArray();
        var offers=selectedIds.Select(id=>allOffers.Single(e=>e.Id==id)).ToArray();
        Need(independent.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&independent.Rows.Take(4).Select(e=>e.Id).SequenceEqual([218L,3339L,2515L,2080L])&&
            allOffers[0].EstimateOffer is {DonorId:11007} a&&a.Price.MatchesNative(321.66d)&&a.PurchasePrice.Value is null&&
            allOffers[1].EstimateOffer is {DonorId:10180} b&&b.Price.MatchesNative(4230d)&&b.PurchasePrice.MatchesNative(2760d),
            "exact first-section native donor offers differ");
        const decimal quantity=2m;decimal amount=peerStale?8460m:single?643.32m:9103.32m;
        void Frame(long journal,SqlRootPositionInsertCommand.FirstSectionIds? map,SqlRootPositionInsertCommand.FirstSectionIds? removed=null)
        {
            var dependencyIds=(map??removed)?.PositionIds.ToArray();
            if(dependencyIds is {Length:1})dependencyIds=[dependencyIds[0],-1L]; // common native two-slot dependency reader, second sentinel is not a generated row
            var actual=Read(cs,nonce,dependencyIds,document,owner);
            var positions=map?.PositionIds.ToArray();
            int delta=positions?.Length??0,sections=map is null?0:1;
            var collateral=(long[])before.Collateral.Clone();collateral[6]+=sections;
            Need(actual.Journal==journal&&actual.Kinds.SetEquals(before.Kinds)&&actual.Catalogue==before.Catalogue&&actual.Donors==before.Donors&&
                actual.Collateral.SequenceEqual(collateral)&&actual.GeneratedDependencies.All(x=>x==0)&&Retained(before.Raw,actual.Raw,positions,map?.SectionId)&&
                actual.Dto.Systems==sections&&actual.Dto.Positions==delta&&Current()&&
                (!single||History().Take(prefix).SequenceEqual([expenseStep!.Value]))&&
                M("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(actual.Cursor)&&M("_estimate") is EstimateDocument shown&&
                shown.Systems==sections&&shown.Positions==delta&&shown.Totals==actual.Dto.Totals&&shown.NativePositionOrders?.Count==delta,
                "exact native created empty owner, catalogue, donors, collateral or visible projection differs");
            var sum=delta==0?0m:amount;var totals=before.Dto.Totals;
            Need(actual.Dto.Totals==(totals with {Materials=totals.Materials+sum,Net=totals.Net+sum,Total=totals.Total+sum,
                Vat=Money.VatIncluded(totals.Total+sum,totals.VatRate),Positions=totals.Positions+delta}),"first-section canonical totals/VAT differ");
            var labels=EstimateView.FormatEstimateMoneyLabels(actual.Dto,provisional:false);
            Need(Named<TextBlock>(page,"TotalText").Text==labels.Total&&Named<TextBlock>(page,"MaterialsText").Text==labels.Materials,"visible first-section sums differ");
            if(map is not null)
            {
                var section=actual.Raw.Snapshot.Rows("systems").Single();
                Need(Id(section)==map.SectionId&&Num(section,"contract_id")==document&&Num(section,"order")==0&&section["parent_id"] is null&&
                    Equals(section["name"],SqlServerDatabase.FirstSectionName)&&section["stage_sys_src"] is null,"generated section native owner/order/name differs");
                var physical=actual.Raw.Snapshot.Rows("positions").ToDictionary(Id);
                for(int i=0;i<selectedIds.Length;i++)
                {
                    var r=physical[map.PositionIds[i]];var e=offers[i];var offer=e.EstimateOffer!.Value;
                    Need(Num(r,"system_id")==map.SectionId&&Num(r,"order")==i&&r["parent_id"] is null&&Num(r,"catalog_item_id")==e.Id&&
                        Equals(r["name"],e.Name)&&Equals(r["unit"],e.Unit)&&SameValue(r["qty"],(double)quantity)&&
                        offer.Price.MatchesNative(r["price"])&&offer.PurchasePrice.MatchesNative(r["purchase_price"])&&
                        r["work_price"] is null&&r["work_cost"] is null&&r["work_sell"] is null&&r["stage_src"] is null&&r["source_row"] is null&&
                        r["area_manual"] is null&&!SqlFlag.Require(r["out_of_kp"])&&
                        new[]{"num","basis","extra_json","note","formulas","cost_note","cost_color"}.All(k=>r[k] is ""),
                        "new first-section native position offer/quantity/defaults differ");
                    var shownRow=grid.Items.OfType<EditableEstimateRow>().Single(row=>row.Id==map.PositionIds[i]&&!row.IsSystem);
                    Need(shownRow.Source.SystemId==map.SectionId&&shownRow.Source.ParentPositionId is null&&shownRow.Source.Qty==quantity&&shownRow.Source.Price==e.Price,
                        "visible first-section catalogue row differs");
                }
                Need(actual.Dto.Rows.Single(r=>r.IsSystem&&r.SystemId==map.SectionId).Amount==amount,"generated section visible subtotal differs");
            }
            else Need(before.Raw.MatchesDocument(actual.Raw),"own Undo did not restore the genuine newly created empty KP");
            Console.WriteLine($"CATALOG_FIRST_FRAME journal={journal} native={actual.Dto.Positions}/{actual.Dto.Systems} section={map?.SectionId} positions={string.Join(",",positions??[])} offers_exact=true total={actual.Dto.Totals.Total}");
        }
        Frame(baselineJournal,null);
        const int peerDocument=18,peerOwner=8;
        const long peerPosition=10180,peerSystem=985;
        const double peerNewPrice=4231d;
        Guid peerSession=Guid.Empty,peerOperation=Guid.Empty;
        CellWriteBaseline? peerAfter=null;
        CellWriteBaseline PeerImage()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlServerDatabase.ReadCellWriteBaseline(conn,tx,peerDocument,ct)??throw new InvalidOperationException("peer owner absent"),default).GetAwaiter().GetResult();
        var peerBefore=peerStale?PeerImage():null;
        void PeerWins(Window confirmation)
        {
            Need(peerStale&&peerBefore is not null&&peerAfter is null&&peerSession==Guid.Empty&&confirmation.IsVisible&&
                Current()&&History().Length==0&&History(false).Length==0&&Read(cs,nonce,document:document,owner:owner).Journal==1,
                "exact one independent peer during actual first-section approval required");
            // The generic legacy-shaped numeric bootstrap cannot admit this
            // company-owned donor. Use the same exact company financial root
            // snapshot + literal reservation as the current Estimate editor.
            var capture=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var graph=SqlFinancialGraphOriginal.Capture(conn,tx,peerDocument,nonce,estimateCells:true,token:ct);
                return (Graph:graph,Series:SqlFinancialGraphCommand.FinancialRootSeries.CaptureNative(conn,tx,graph,ct));
            },default).GetAwaiter().GetResult();
            var basis=capture.Graph;var series=capture.Series;
            var expectedTarget=new SqlWriteTarget(SqlWriteEntity.Position,peerPosition,"price");
            bool Native(string field,object? value)=>basis.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,peerPosition,field),out var actual)&&actual.MatchesNative(value);
            var donor=peerBefore.Snapshot.Rows("positions").Single(row=>Id(row)==peerPosition);
            Need(basis.Identity is {ContractId:peerDocument,ObjectId:peerOwner,CompanyId:2,Kind:"kp",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null}&&
                basis.Graph.OwnerId==peerDocument&&!basis.Graph.HasOtherContract&&basis.EstimateCells&&Num(donor,"catalog_item_id")==2080&&
                Native("system_id",peerSystem)&&Native("parent_id",null)&&Native("stage_src",null)&&Native("price",4230d)&&
                Native("purchase_price",2760d)&&Native("formulas","")&&SqlFinancialGraphCommand.SupportsCell(basis,peerPosition,"price")&&
                series is not null&&series.CanReserve(basis,peerPosition,"price"),
                "exact ordinary company donor financial root reservation unavailable");
            peerSession=Guid.NewGuid();peerOperation=Guid.NewGuid();Need(peerSession!=session&&peerSession!=Guid.Empty,"distinct peer client required");
            var command=series!.Prepare(basis,peerPosition,"price","4231",peerOperation,peerSession);
            Need(command.Intent.Changes.Any(c=>c.Target==expectedTarget&&c.Expected.MatchesNative(4230d)&&c.Desired.MatchesNative(peerNewPrice))&&
                command.Intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)).Select(c=>c.Target).SequenceEqual([expectedTarget]),"unexpected effective peer mutation targets");
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);var result=Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,prepared)).GetAwaiter().GetResult();
            Need(SqlWriteReceipt.IsConfirmed(peerSession,command.Intent,result)&&!result.AlreadyRecorded,"peer changed offer not confirmed exactly once");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,peerSession,command.Intent,result);tx.Commit();}
            peerAfter=PeerImage();
            Need(peerBefore.ContractId==peerAfter.ContractId&&peerBefore.Context==peerAfter.Context&&peerBefore.Snapshot.TableNames.ToHashSet().SetEquals(peerAfter.Snapshot.TableNames),"peer owner changed");
            foreach(string table in peerBefore.Snapshot.TableNames)
            {
                var old=peerBefore.Snapshot.Rows(table);var now=peerAfter.Snapshot.Rows(table);
                Need(old.Count==now.Count,"peer changed native membership "+table);
                foreach(var pair in old.Zip(now))
                {
                    if(table!="positions"||Id(pair.First)!=peerPosition){Need(SameRow(pair.First,pair.Second),"peer changed another native row "+table);continue;}
                    var expected=new Dictionary<string,object?>(pair.First);Need(SameValue(expected["price"],4230d),"peer donor original price differs");expected["price"]=peerNewPrice;
                    Need(SameRow(expected,pair.Second),"peer changed other donor native fields");
                }
            }
            var ownerAfter=Read(cs,nonce,document:document,owner:owner,secondDonorPrice:peerNewPrice);
            Need(ownerAfter.Journal==2&&ownerAfter.Raw.MatchesDocument(before.Raw)&&ownerAfter.Catalogue==before.Catalogue&&
                ownerAfter.Collateral.SequenceEqual(before.Collateral)&&ownerAfter.Dto.Totals==before.Dto.Totals&&confirmation.IsVisible,
                "peer changed original owner or confirmation disappeared");
            Console.WriteLine($"CATALOG_FIRST_PEER journal=2 peer={peerSession} op={peerOperation} document={peerDocument} donor={peerPosition} price={peerNewPrice} confirmation_held=true");
        }
        void Choose(bool accept)
        {
            Need(grid.SelectedItems.Count==0&&toolbar.IsVisible&&toolbar.IsEnabled&&Equals(toolbar.Content,"Из справочника")&&
                M("_scopedFirstSectionOriginal") is SqlRootPositionInsertCommand.Original {SystemId:0,RequiresProtectedIdentity:true},
                "actual empty estimate toolbar must admit first section");
            int phase=0;Exception? error=null;CatalogWindow? dialog=null;bool busy=false;var clock=Stopwatch.StartNew();
            var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(25)};
            timer.Tick+=(_,_) =>
            {
                if(busy)return;busy=true;
                try
                {
                    if(clock.Elapsed>TimeSpan.FromSeconds(35))throw new TimeoutException("first-section picker/confirmation phase "+phase);
                    if(phase==0)
                    {
                        var wrong=Application.Current.Windows.OfType<CatalogPickerWindow>().SingleOrDefault(w=>w.IsVisible&&w.Owner==main);
                        if(wrong is not null){wrong.Close();throw new InvalidOperationException("actual empty estimate opened existing-section picker");}
                        dialog=Application.Current.Windows.OfType<CatalogWindow>().SingleOrDefault(w=>w.IsVisible&&w.Owner==main);
                        if(dialog is null||F(dialog,"_catalogPage") is not SqlServerWorkspaceNavigation.CatalogPageBasis basis)return;
                        Need(dialog.Title=="Добавить из справочника"&&Field<bool>(dialog,"_allowMultipleForEstimate"),"actual first-section picker title/mode differs: "+dialog.Title);
                        Need(Field<Func<bool>>(dialog,"_catalogRouteCurrent")()&&Current(),"actual first-section picker owner no longer current");
                        Need(basis.Rows.Take(200).SequenceEqual(independent.Rows.Take(200)),"actual first-section native offer page differs");
                        var picker=Field<DataGrid>(dialog,"_items");var rows=picker.Items.OfType<SqlServerWorkspaceNavigation.CatalogEntry>().ToArray();
                        Need(rows.SequenceEqual(independent.Rows.Take(200))&&picker.SelectionMode==DataGridSelectionMode.Extended,"actual native selectable catalogue page differs");
                        var first=rows.Single(e=>e.Id==selectedIds[0]);var second=rows.Single(e=>e.Id==CatalogIds[1]);
                        var col=picker.Columns.OfType<DataGridTextColumn>().Single(c=>c.Binding is System.Windows.Data.Binding binding&&binding.Path.Path=="Name");
                        picker.ScrollIntoView(first,col);picker.UpdateLayout();
                        var cell=ScopedEnterHarness.VisibleCell(picker,first,col)??throw new InvalidOperationException("actual catalogue row absent");
                        GridEditingChecks.Click(cell,1);if(selectedIds.Length==2)picker.SelectedItems.Add(second);
                        Need(picker.SelectedItems.OfType<SqlServerWorkspaceNavigation.CatalogEntry>().Select(e=>e.Id).SequenceEqual(selectedIds),
                            "exact actual catalogue rows not selected");
                        var qty=CostTabToolbarChecks.Walk<TextBox>(dialog).Single(t=>t.IsVisible&&t.IsEnabled&&!t.IsReadOnly&&AutomationProperties.GetName(t)=="Количество");
                        ((IValueProvider)new TextBoxAutomationPeer(qty).GetPattern(PatternInterface.Value)!).SetValue("2");
                        Need(qty.Text=="2"&&dialog.EstimatePicks is null&&picker.SelectedItems.Count==selectedIds.Length,"actual common quantity or selection differs");
                        var go=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsVisible&&Equals(b.Content,"Добавить отмеченные"));
                        phase=1;Click(go);return;
                    }
                    if(phase==1)
                    {
                        var confirm=Application.Current.Windows.Cast<Window>().SingleOrDefault(w=>w.IsVisible&&w.Owner==main&&w.Title=="Из справочника");
                        if(confirm is null)return;
                        var text=string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(confirm).Select(t=>t.Text));
                        var buttons=CostTabToolbarChecks.Walk<Button>(confirm).Where(b=>b.IsVisible).ToArray();
                        Need(dialog is not null&&!dialog.IsVisible&&dialog.DialogResult==true&&dialog.EstimatePicks is { } picks&&picks.Count==selectedIds.Length&&
                            picks.Select(p=>p.Item.Id).SequenceEqual(selectedIds)&&picks.All(p=>p.Quantity==quantity)&&
                            text.Contains($"Создать первый раздел «{SqlServerDatabase.FirstSectionName}» и добавить {selectedIds.Length} поз. из справочника?",StringComparison.Ordinal)&&
                            offers.All(e=>text.Contains($"• {e.Name}, {quantity:G} {e.Unit} — {Money.Format(e.Price)}",StringComparison.Ordinal))&&
                            text.Contains($"Сумма: {Money.Format(amount)}",StringComparison.Ordinal)&&
                            buttons.Length==2&&buttons.Count(b=>b.IsDefault)==1&&Equals(buttons.Single(b=>b.IsDefault).Content,"Нет")&&
                            buttons.Count(b=>Equals(b.Content,"Да"))==1&&buttons.Count(b=>Equals(b.Content,"Нет"))==1,
                            "confirmation lacks exact first section, offers, common quantity or default No");
                        if(peerStale&&accept)PeerWins(confirm);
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
            timer.Start();try
            {
                Click(toolbar);
                if(peerStale&&accept)Program.PumpUntil(()=>error is not null||phase==2,"actual stale first-section Yes");
                else Wait(()=>error is not null||phase==2,"actual first-section picker and confirmation");
            }finally{timer.Stop();}
            Need(error is null&&phase==2,"actual first-section picker/confirmation failed: "+error);
            if(!(peerStale&&accept))Wait(()=>Idle()&&History().Length==prefix+(accept?1:0)&&History(false).Length==0,"actual first-section decision settled");
            Console.WriteLine($"CATALOG_FIRST_CONFIRM accept={accept} exact_native_offers=true");
        }
        Choose(false);Frame(baselineJournal,null);
        // Observe the actual writer's managed rejection before its existing executor
        // translates it to the generic queue message; no writer or admission hook.
        int diagnosticCount=0,diagnosticActive=0;string? exactPeerRefusal=null;
        void FirstSectionException(object? _,System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs args)
        {
            if(Interlocked.Exchange(ref diagnosticActive,1)!=0)return;
            try
            {
                var ex=args.Exception;var stack=ex.StackTrace??"";
                if(!stack.Contains("SqlRootPositionInsertCommand.ApplyFirstSectionCore",StringComparison.Ordinal)&&
                    !stack.Contains("SqlRootPositionInsertCommand.RemoveExactOwnFirstSection",StringComparison.Ordinal))return;
                if(Interlocked.Increment(ref diagnosticCount)>8)return;
                if(peerStale&&ex is SqlWriteDependencyException&&ex.Message=="Запись справочника или источник цены изменились. Ничего не добавлено.")
                    Volatile.Write(ref exactPeerRefusal,ex.Message);
                Console.Error.WriteLine($"CATALOG_FIRST_WRITER_EXCEPTION type={ex.GetType().FullName} sql_number={(ex is SqlException sql?sql.Number:(int?)null)} message={ex.Message}\n{stack}");
            }
            catch{ /* Diagnostics must not change the writer outcome. */ }
            finally{Volatile.Write(ref diagnosticActive,0);}
        }
        AppDomain.CurrentDomain.FirstChanceException+=FirstSectionException;
        try
        {
        Choose(true);
        if(peerStale)
        {
            string? refusal=null;var statusText=Named<TextBlock>(main,"StatusText");
            Program.PumpUntil(()=>
            {
                string text=statusText.Text;
                if(text.Contains("Ошибка",StringComparison.Ordinal)&&M("_serverConflict") is true)refusal=text;
                return refusal is not null&&M("_scopedWritePending") is false&&M("_pendingWrites") is 0&&M("_scopedUnresolved") is null&&
                    M("_estimate") is EstimateDocument shown&&shown.Positions==0&&shown.Systems==0&&shown.Totals==before.Dto.Totals;
            },"actual visible stale first-section rejection and prior owner restored");
            Need(Volatile.Read(ref exactPeerRefusal) is not null&&peerAfter is not null&&PeerImage().MatchesDocument(peerAfter)&&Current()&&
                History().Length==0&&History(false).Length==0,"wrong terminal stale-quote refusal or peer changed");
            var terminal=Read(cs,nonce,document:document,owner:owner,secondDonorPrice:peerNewPrice);
            Need(terminal.Journal==2&&terminal.Raw.MatchesDocument(before.Raw)&&terminal.Dto.Totals==before.Dto.Totals&&
                terminal.Dto.Positions==0&&terminal.Dto.Systems==0&&terminal.Catalogue==before.Catalogue&&terminal.Kinds.SetEquals(before.Kinds)&&
                terminal.Collateral.SequenceEqual(before.Collateral)&&terminal.GeneratedDependencies.All(x=>x==0)&&
                Named<TextBlock>(page,"TotalText").Text==EstimateView.FormatEstimateMoneyLabels(terminal.Dto,provisional:false).Total,
                "stale Yes changed empty owner, stock, catalog, or visible amount");
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var cmd=new SqlCommand("SELECT operation_id,client_session_id,receipt_version,outcome FROM dbo.gmc_write_operations",conn))
            using(var r=cmd.ExecuteReader())
            {
                int count=0,peer=0;while(r.Read())
                {count++;Need(r.GetInt32(2)==1&&r.GetByte(3)==1&&r.GetGuid(1)!=session,"unexpected own partial receipt");if(r.GetGuid(0)==peerOperation&&r.GetGuid(1)==peerSession)peer++;}
                Need(count==2&&peer==1,"only New KP receipt and one exact peer receipt expected");
            }
            Console.WriteLine($"CATALOG_FIRST_PEER_STALE PASS owner={document} journal=2 peer={peerSession} operation={peerOperation} actual_yes=true no_owner_append=true peer_exact=true native_empty_unchanged=true visible_refusal={refusal} exact_writer_refusal={exactPeerRefusal}");
            return;
        }
        var ops=new HashSet<Guid>();var allGeneratedSections=new HashSet<long>();var allGeneratedPositions=new HashSet<long>();
        SqlRootPositionInsertCommand.FirstSectionIds? latest=null;
        void Terminal(bool inserted,int journal,bool onUndoStack)
        {
            var step=History(onUndoStack).Last();var cmd=step.Command;
            var adapter=cmd.Adapter as SqlRootPositionInsertCommand??throw new InvalidOperationException("wrong first-section catalogue adapter");
            Need(adapter.CreatesFirstSection&&!adapter.IsClipboardInsert&&adapter.RemovesRoot!=inserted&&adapter.FixtureNonce==nonce&&
                ops.Add(cmd.Intent.OperationId)&&cmd.Intent.Changes.Count==1&&
                cmd.Intent.Changes.Single().Target==new SqlWriteTarget(SqlWriteEntity.Contract,document,"root_position_creation"),"wrong typed first-section owner");
            if(inserted)
            {
                bool Expect(long id,string field,object? value)=>cmd.Intent.Expectations.Any(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.CatalogItem,id,field)&&x.Expected.MatchesNative(value));
                Need(offers.Select((e,i)=>(e,i)).All(x=>Expect(x.e.Id,"catalog_insert_donor",DonorIds[x.i])&&Expect(x.e.Id,"catalog_insert_quantity",(double)quantity)&&
                    Expect(x.e.Id,"catalog_insert_price",x.e.EstimateOffer!.Value.Price.Value)&&Expect(x.e.Id,"catalog_insert_purchase_price",x.e.EstimateOffer!.Value.PurchasePrice.Value)),
                    "wrong exact independently captured first-section donor/quantity/native price expectations");
            }
            var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
            using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
            {SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);tx.Commit();}
            // The async adapter awaits the snapshot worker and resumes on this Dispatcher.
            // Keep the actual WPF test pump alive until the exact readback is terminal.
            var resolve=adapter.ResolveConfirmedFirstSectionAsync(cs,session,step.Result,(SqlWriteFeedCursor)M("_scopedCursor")!);
            Program.PumpUntil(()=>resolve.IsCompleted,"exact first-section native receipt readback");
            var resolved=resolve.GetAwaiter().GetResult();
            SqlRootPositionInsertCommand.FirstSectionIds map;
            if(inserted)
            {
                Need(receipt.GeneratedIdentity is not null,"protected generated first-section identity absent");
                map=adapter.DecodeFirstSectionIds(new SqlWriteGeneratedIds.RequestIdentity(cmd.Intent),receipt.GeneratedIdentity!);
                Need(resolved.SectionId==map.SectionId&&resolved.PositionIds.SequenceEqual(map.PositionIds),"native first-section terminal receipt differs");
                Need(allGeneratedSections.Add(map.SectionId)&&map.PositionIds.All(allGeneratedPositions.Add),"Redo reused generated identities");latest=map;
            }
            else
            {
                // The catalog-only inverse records a normal durable receipt, then
                // resolves its exact ordered deletion audit (no generated-ID payload).
                Need(receipt.GeneratedIdentity is null,"catalog-only inverse unexpectedly carries a generated payload");map=resolved;
                Need(latest is not null&&map.SectionId==latest.SectionId&&map.PositionIds.SequenceEqual(latest.PositionIds),"Undo removed IDs not owned by exact previous receipt");
            }
            Need(map.CatalogIds is null&&map.SectionId>0&&map.PositionIds.Count==selectedIds.Length&&map.PositionIds.All(id=>id>0)&&map.PositionIds.Distinct().Count()==selectedIds.Length,
                "wrong protected first-section position map");
            Frame(journal,inserted?map:null,inserted?null:map);
            Console.WriteLine($"CATALOG_FIRST_RECEIPT op={cmd.Intent.OperationId:D} inserted={inserted} section={map.SectionId} ids={string.Join(",",map.PositionIds)} exact=true");
        }
        Terminal(true,checked((int)baselineJournal+1),true);
        void Inverse(bool ownUndo,int journal)
        {
            var button=Named<Button>(page,ownUndo?"UndoButton":"RedoButton");
            Wait(()=>Idle()&&button.IsEnabled&&History(ownUndo).Length==(ownUndo?prefix+1:1),"actual own first-section inverse available");Click(button);
            Wait(()=>Idle()&&History(!ownUndo).Length==(!ownUndo?prefix+1:1)&&History(ownUndo).Length==(ownUndo?prefix:0),"actual first-section inverse settled");
            Terminal(!ownUndo,journal,!ownUndo);
        }
        Inverse(true,checked((int)baselineJournal+2));Inverse(false,checked((int)baselineJournal+3));Inverse(true,checked((int)baselineJournal+4));
        Need(ops.Count==4&&allGeneratedSections.Count==2&&allGeneratedPositions.Count==2*selectedIds.Length,"wrong native first-section history");
        Console.WriteLine(single
            ?"CATALOG_FIRST_SINGLE_TRANSPORT PASS: genuine New KP, actual footer expense137 J2; one nullable purchase offer/qty2, Cancel J2, actual Add/Undo/Redo/final Undo J3-6, retained expense exact and own original expense history preserved."
            :"CATALOG_FIRST PASS: genuine newly created empty KP, actual multi-select catalog window/qty2, confirmation No at J1, two exact nullable/filled offers, generated first-section+position maps, own Undo/Redo/Undo four receipts.");
        }
        finally{AppDomain.CurrentDomain.FirstChanceException-=FirstSectionException;}
    }
}
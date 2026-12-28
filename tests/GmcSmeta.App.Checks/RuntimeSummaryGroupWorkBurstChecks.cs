using System.Data;
using System.Diagnostics;
using System.Globalization;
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

// Real routed native Summary group editing with the first complete physical
// group held by a separate read-only SQL transaction. No fake receipts or
// direct private writer/editor admission. Run this exact fixture once only.
internal static class RuntimeSummaryGroupWorkBurstChecks
{
    private const int Document=30072;
    private const string Database="GmcSmetaPilot_Test_Dot_GroupWorkUiB_20261227",Deployment="56fe2900eed14095a35bb117462c4dc4";
    private static readonly Guid DatabaseGuid=Guid.Parse("38b6dd2a-15ce-4d2e-938e-f085d1987fb0"),Epoch=Guid.Parse("843f048c-c6a4-4af7-a358-2055016b9567");
    private const string TabsDatabase="GmcSmetaPilot_Test_Dot_GroupWorkTabs_20261227",TabsDeployment="73ec6b016ac04eff9253a69bd92f7aa8";
    // A coordinator-generated pin allows a fresh authorized restore without a rebuild.
    // The existing runtime launcher verifies the actual native GUID and startup
    // lease's deployment/epoch before this test receives the canonical nonce.
    private const string RepeatDatabase="GmcSmetaPilot_Test_Dot_GroupWorkRepeat_20261228";
    private const string RepeatDatabaseB="GmcSmetaPilot_Test_Dot_GroupWorkRepeat_20261228B";
    private const string InterleaveCostDatabase="GmcSmetaPilot_Test_Dot_GroupWorkInterleaveCost_20261229A";
    private const string InterleaveSellDatabase="GmcSmetaPilot_Test_Dot_GroupWorkInterleaveSell_20261229A";
    private const string InterleaveMode="GMC_INPUT_SUMMARY_GROUP_WORK_INTERLEAVE";
    private const string UnpreparedFlag="GMC_INPUT_SUMMARY_GROUP_WORK_UNPREPARED";
    private const string UnpreparedDatabase="GmcSmetaPilot_Test_Dot_GroupWorkUnpreparedCost_20261229A";
    private const string RepeatManifest="GMC_INPUT_SUMMARY_GROUP_WORK_REPEAT_MANIFEST";
    private sealed record RepeatTarget(string Database,Guid DatabaseGuid,string Deployment,Guid Epoch,string Marker);
    private static RepeatTarget PinRepeat(string connection,int document,string interleave,bool unprepared)
    {
        string Env(string key)=>Environment.GetEnvironmentVariable(key)??"";
        var builder=new SqlConnectionStringBuilder(connection);
        using var manifest=JsonDocument.Parse(File.ReadAllText(Path.GetFullPath(Env(RepeatManifest))));
        var root=manifest.RootElement;
        string Read(string key)=>root.GetProperty(key).GetString()??"";
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID","GMC_INPUT_SUMMARY_GROUP_SAVE",
            "GMC_INPUT_SUMMARY_GROUP_WORK_BURST","GMC_INPUT_SUMMARY_WORK_BURST",
            "GMC_INPUT_SUMMARY_GROUP_WORK_REPEAT",RepeatManifest
        };
        if(interleave.Length!=0)allowed.Add(InterleaveMode);
        if(unprepared)allowed.Add(UnpreparedFlag);
        var guid=Guid.Parse(Read("DatabaseGuid"));var epoch=Guid.Parse(Read("Epoch"));var deployment=Read("Deployment");
        var database=Read("Database");
        bool exactDatabase=unprepared?interleave=="cost-sell-cost"&&database==UnpreparedDatabase&&builder.DataSource=="localhost":interleave switch
        {
            "cost-sell-cost"=>database==InterleaveCostDatabase && builder.DataSource=="localhost",
            "sell-cost-sell"=>database==InterleaveSellDatabase && builder.DataSource=="localhost",
            ""=>database is RepeatDatabase or RepeatDatabaseB,
            _=>false
        };
        Need(exactDatabase && builder.InitialCatalog==database &&
            builder.DataSource==Read("DataSource") && document==Document && root.GetProperty("Document").GetInt32()==Document &&
            Env("GMC_COST_DOCUMENT")==Document.ToString(CultureInfo.InvariantCulture) &&
            guid!=Guid.Empty && epoch!=Guid.Empty && Guid.TryParseExact(deployment,"N",out var deployed) && deployed!=Guid.Empty &&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var actualGuid) && actualGuid==guid &&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var actualEpoch) && actualEpoch==epoch &&
            Env("GMC_COST_DEPLOYMENT")==deployment && SqlRuntimeAdmission.Active &&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name=>
                name.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase) && !allowed.Contains(name) && Env(name)!=""),
            "exact dedicated fresh repeated-group manifest required");
        // A per-GUID, stable marker path is independent of manifest copies/names.
        // Never retry on a consumed target, even if a gesture failed pre-ticket.
        var marker=Path.Combine(Path.GetTempPath(),"GmcSmetaPilot_GroupWorkRepeat_"+guid.ToString("N")+".consumed");
        Need(!File.Exists(marker),"repeated-group target already consumed");
        return new(database,guid,deployment,epoch,marker);
    }
    private static readonly Guid TabsDatabaseGuid=Guid.Parse("097e0756-7dab-40be-8989-25e8f1ae3593"),TabsEpoch=Guid.Parse("74991f0f-38c8-4bdc-b9a2-184990752c02");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private sealed record Group(long System,long[] Ids,string Field,double Desired,double? Original)
    {internal string Column=>Field=="work_cost"?"w_ucost":"w_usell";}
    private static readonly Group[] Groups=[new(42949,[71124,71125,71126,71127],"work_cost",7,null),
        new(42950,[71128,71129,71130,71131],"work_sell",8,null),new(42951,[71132,71133,71134,71135],"work_sell",0,312312)];
    private static readonly long[] Ids=Groups.SelectMany(g=>g.Ids).ToArray();
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("REAL_GROUP_WORK_BURST: "+why);}
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static string Sum(decimal x)=>Math.Abs(x)>=0.005m?Money.Format(x):"";
    private static string[] Values(decimal mc,decimal ms,decimal wc,decimal ws,decimal oc=0,decimal os=0)=>
        [Sum(mc),Sum(ms),Sum(wc),Sum(ws),Sum(mc+wc+oc),Sum(ms+ws+os)];
    private static string[] Paint(EstimateView.SummaryRow row)=>[row.ShownMoney.Value.MCostText,row.ShownMoney.Value.MSellText,
        row.ShownMoney.Value.WCostText,row.ShownMoney.Value.WSellText,row.PreviewTotalCostText,row.PreviewTotalSellText];
    private sealed record NativeImage(SqlWriteFeedCursor Cursor,SqlLinkedFinancialGraph.Snapshot Graph,string Owner,string Systems,
        string OtherPositions,Dictionary<(long,string),SqlWriteValue> Work,Dictionary<(long,string),SqlScopedNumericCell> Numbers,long Journal);
    private static string Digest(SqlDataReader reader,Action<SqlDataReader>? capture,out int count,params string[] omit)
    {
        int rows=0;var hash=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            writer.Write(reader.FieldCount);
            while(reader.Read())
            {
                rows++;writer.Write(true);capture?.Invoke(reader);
                for(int i=0;i<reader.FieldCount;i++)
                {var field=reader.GetName(i);writer.Write(field);if(!omit.Contains(field,StringComparer.Ordinal))SqlNativeValueWitness.WriteEvidence(writer,reader,i);}
            }
            writer.Write(false);
        });count=rows;return hash;
    }

    // The test observes the actual dispatcher-owned reservations, not test
    // substitutes for prepared writers. Both native fixtures use this oracle.
    internal static void AssertLocalWorkPrefix(EstimateView page,(string Field,string Input)[] expected,int count)
    {
        var burst=Member(page,"_scopedCellBurst");var lane=Member(burst,"SummaryGroupLane");
        var reservations=((System.Collections.IEnumerable?)Member(lane,"Reservations"))?.Cast<object>().ToArray()??[];
        var accepted=((System.Collections.IEnumerable?)Member(burst,"Accepted"))?.Cast<object>().ToArray()??[];
        var pending=Member(burst,"Pending") as System.Collections.IEnumerable;
        var opening=Member(reservations.FirstOrDefault(),"WorkOpening");
        Need(reservations.Length==count&&accepted.Length==0&&opening is not null&&
            Member(burst,"Preparation") is Task {IsCompleted:false}&&pending is not null&&
            pending.Cast<object>().Count()==expected.Take(count).Select(x=>x.Field).Distinct().Count()&&
            reservations.Select((r,i)=>ReferenceEquals(Member(r,"WorkOpening"),opening)&&
                Member(r,"Prepared") is null&&Member(r,"FullMembership") is null&&
                Equals(Member(r,"Field"),expected[i].Field)&&Equals(Member(r,"Input"),expected[i].Input)).All(x=>x),
            "actual no-pump local reservation prefix differs; no prepared/ACKed ticket may exist");
        Console.WriteLine($"GROUP_LOCAL_PREFIX reservations={count} accepted={accepted.Length} prepared=0 pending={pending!.Cast<object>().Count()} witness=true");
    }

    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        bool tabs=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_WORK_TABS")=="1";
        bool repeat=Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_WORK_REPEAT")=="1";
        var interleaveMode=Environment.GetEnvironmentVariable(InterleaveMode)??"";
        var unpreparedMode=Environment.GetEnvironmentVariable(UnpreparedFlag)??"";
        bool interleave=interleaveMode is "cost-sell-cost" or "sell-cost-sell";bool unprepared=unpreparedMode=="1";
        Need((interleaveMode.Length==0 || interleave && repeat) && (!repeat || !tabs) &&
            (unpreparedMode.Length==0 || unprepared && interleaveMode=="cost-sell-cost"&&repeat),"exact repeat/interleave/unprepared mode, and no held tab mix");
        var repeatTarget=repeat?PinRepeat(connection,document,interleaveMode,unprepared):null;
        var epoch=repeatTarget?.Epoch??(tabs?TabsEpoch:Epoch);
        Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_SAVE")=="1"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_GROUP_WORK_BURST")=="1"&&
            Environment.GetEnvironmentVariable("GMC_INPUT_SUMMARY_WORK_BURST")=="1"&&document==Document&&
            new SqlConnectionStringBuilder(connection).InitialCatalog==(repeatTarget?.Database??(tabs?TabsDatabase:Database))&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID"),out var guid)&&guid==(repeatTarget?.DatabaseGuid??(tabs?TabsDatabaseGuid:DatabaseGuid))&&
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")==(repeatTarget?.Deployment??(tabs?TabsDeployment:Deployment))&&
            Guid.TryParse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH"),out var generation)&&generation==epoch&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce),"only exact untouched private WPF fixture");
        object? S(string name)=>Member(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null;
        string State()=> $"unsafe={Unsafe()} pending={S("_scopedWritePending")} writes={S("_pendingWrites")} readback={S("_saveAwaitingReadback")} save_error={S("_saveError")} conflict={S("_serverConflict")} unresolved={S("_scopedUnresolved") is not null}";
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string name)=>
            S(name) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        var session=(Guid)S("_scopedSession")!;
        var ledger=(CellEditRecoveryLedger)S("_cellRecovery")!;
        bool SummaryCurrent()=>Idle()&&!Unsafe()&&Equals(S("_visibleEstimateMode"),"summary")&&
            S("_scopedCursor") is SqlWriteFeedCursor current&&S("_scopedSummaryCursor") is SqlWriteFeedCursor summary&&
            current.IsSameCompletedCheckpoint(summary)&&S("_costSummaryData") is CostSummaryData;
        Need(Idle()&&!Unsafe()&&History("_scopedUndo").Length==0&&History("_scopedRedo").Length==0&&ledger.Count==0,"fresh real owner/history required");
        // Warm both real sibling tabs for the exact same native owner before
        // entering the group. work_cost/work_sell are not contract work_price,
        // so neither Materials money nor the KP contract amount should change.
        var kpGrid=(DataGrid)page.FindName("EstimateGrid");
        string[] KpPaint()=>kpGrid.Items.OfType<EditableEstimateRow>().Select(r=>$"{r.Id}|{r.Source.SystemId}|{r.PreviewQtyText}|{r.PreviewPriceText}|{r.DisplayAmountText}|{r.PreviewPurchaseText}")
            .Concat(new[]{"MaterialsText","TotalText","VatText"}.Select(n=>((TextBlock)page.FindName(n)).Text)).ToArray();
        DataGrid? matGrid=null;FrameworkElement? matPanel=null;
        string[] MatPaint()=>matGrid!.Items.OfType<EstimateView.MaterialsRow>()
            .Select(r=>$"{r.SystemId}|{r.PositionId}|{string.Join(',',r.MemberIds)}|{r.QtyText}|{r.PriceText}|{r.PendingCostText}|{r.PendingAmountText}|{r.PendingPurchaseAmount}|{r.PendingMarginText}")
            .Concat(new[]{"MatTileRevValue","MatTileCostValue","MatTileMarginValue"}.Select(n=>((TextBlock)matPanel!.FindName(n)).Text)).ToArray();
        string[]? kpInitial=null,matInitial=null;
        ContractTotals? contractInitial=null;
        if(tabs)
        {
            Need(Equals(S("_visibleEstimateMode"),"estimate")&&((RadioButton)page.FindName("EstimateModeTab")).IsChecked==true&&
                kpGrid.IsVisible&&S("_estimate") is EstimateDocument,"exact initial KP view missing");
            kpGrid.UpdateLayout();Need(GridViewportOffsets.VisibleItems(kpGrid).Any(),"actual initial KP rows missing");
            kpInitial=KpPaint();contractInitial=((EstimateDocument)S("_estimate")!).Totals;
            ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
            Program.PumpUntil(()=>Unsafe()||Idle()&&S("_materialsData") is CostMaterialsData&&
                S("_scopedMaterialsCursor") is SqlWriteFeedCursor material&&S("_scopedCursor") is SqlWriteFeedCursor parent&&material.IsSameCompletedCheckpoint(parent),
                "exact native warm Materials baseline");
            matPanel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
            matGrid=(DataGrid)matPanel.FindName("MaterialsGrid");matGrid.UpdateLayout();
            Need(!Unsafe()&&matGrid.IsVisible&&GridViewportOffsets.VisibleItems(matGrid).Any()&&
                ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked==true,"actual initial Materials rows missing");
            matInitial=MatPaint();
            Console.WriteLine($"GROUP_UI_TAB_BASELINE kp_rows={kpGrid.Items.Count} materials_rows={matGrid.Items.Count} same_contract_amounts=true");
        }
        ((RadioButton)page.FindName("SummaryModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Unsafe()||SummaryCurrent(),"current native Summary opening");
        Need(SummaryCurrent()&&Equals(S("_summaryMode"),"kp")&&Equals(S("_summarySort"),"kp")&&S("_summaryMissingOn") is false,"ordinary unfiltered KP Summary unavailable "+State());
        var panel=(FrameworkElement)((Border)page.FindName("SummaryPanel")).Child;
        var grid=(DataGrid)panel.FindName("SummaryGrid");grid.UpdateLayout();
        var warm=(CostSummaryData)S("_costSummaryData")!;
        var doc=(EstimateDocument)S("_estimate")!;
        var source=grid.ItemsSource;
        EstimateView.SummaryRow Header(Group g)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsSystemHeader&&r.SystemId==g.System);
        EstimateView.SummaryRow Row(long id)=>grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsPositionRow&&r.PositionId==id);
        DataGridColumn Column(string key)=>grid.Columns.Single(c=>c.SortMemberPath==key&&c.Visibility==Visibility.Visible);
        Need(!Column("w_ucost").IsReadOnly&&!Column("w_usell").IsReadOnly&&Groups.All(g=>Header(g).MemberIds.SequenceEqual(g.Ids))&&
            Ids.All(id=>Row(id) is {Kind:"pos",IsFact:false,IsWork:false,HasKids:false,IsTransport:false,SupplierGroupKey:null,MemberIds:[var physical]}&&id==physical),"exact complete native group UI membership missing");
        var before=Read();
        Need(before.Journal==0&&before.Cursor.ProtocolEpoch==epoch&&S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(before.Cursor)&&
            !before.Graph.HasOtherContract&&before.Graph.HasCompleteNativeSnapshot&&doc is {Locked:false,MoneyFromStages:false}&&
            doc.ContractId==Document&&doc.SmrMode==(repeat?"sum":"pos")&&warm.Rows.Count==47&&
            (repeat ? Groups[0].Ids.Zip(new[]{15d,8d,19.5d,2d}).All(pair=>
                before.Work[(pair.First,"work_cost")].Value is null && before.Work[(pair.First,"work_sell")].Value is null &&
                before.Graph.Cells[new(SqlWriteEntity.Position,pair.First,"qty")].MatchesNative(pair.Second) &&
                before.Graph.Cells[new(SqlWriteEntity.Position,pair.First,"work_price")].Value is null) :
                Groups.All(g=>g.Ids.All(id=>before.Work[(id,g.Field)].MatchesNative(g.Original)))),
            "exact pristine baseline differs; no replay");
        var original=before.Graph;
        var firstField=interleaveMode=="sell-cost-sell"?"work_sell":"work_cost";
        var secondField=firstField=="work_cost"?"work_sell":"work_cost";
        Group[] steps=interleave?[Groups[0] with{Field=firstField},Groups[0] with{Field=secondField,Desired=9d},
            Groups[0] with{Field=firstField,Original=7d,Desired=0d}]:
            repeat?[Groups[0],Groups[0] with {Original=7d,Desired=9d}]:Groups;
        int n=steps.Length;
        var desired=steps.Select(g=>g.Ids.Select(id=>new SqlWriteChange(new(SqlWriteEntity.Position,id,g.Field),
            SqlWriteValue.From(g.Original),SqlWriteValue.From(g.Desired))).ToArray()).ToArray();
        // Independent expected physical row products from native raw quantities;
        // no production group preview/preparation is pre-warmed by the oracle.
        var frames=new CostSummaryData[n+1];frames[0]=warm;
        for(int i=0;i<n;i++)
        {
            var g=steps[i];var rate=Money.FromDouble(g.Desired);
            frames[i+1]=frames[i] with {Rows=frames[i].Rows.Select(r=>
            {
                if(!g.Ids.Contains(r.Id))return r;
                Need(r.SystemId==g.System&&r.ProcurementIdentityKnown&&r.NativeProcurementId is null&&!r.Fact&&!r.Kids&&!r.Work&&r.FactPrice is null&&r.ComponentCost==0m&&
                    original.Cells[new(SqlWriteEntity.Position,r.Id,"qty")].Value is double q&&r.Qty==Money.FromDouble(q),"independent group row preimage differs");
                var amount=Money.Amount(r.Qty,rate,MidpointRounding.ToEven);
                return g.Field=="work_cost"?r with{UWcost=rate,WCost=amount,NowCost=false}:r with{UWsell=rate,WSell=amount,NowSell=false};
            }).ToArray()};
        }
        var leafUnits=Ids.ToDictionary(id=>id,id=>(Row(id).PreviewWorkCostText,Row(id).PreviewWorkSellText));
        var groupUnits=Groups.ToDictionary(g=>g.System,g=>(Header(g).PreviewWorkCostText,Header(g).PreviewWorkSellText));
        bool ExactPaint(int prefix,bool report=false)
        {
            bool ok=true;var frame=frames[prefix];var amounts=CostSummaryAmounts.Calculate(frame);
            foreach(var g in Groups)
            {
                foreach(var id in g.Ids)
                {
                    var row=Row(id);var expected=frame.Rows.Single(r=>r.Id==id);var units=leafUnits[id];
                    foreach(var entered in steps.Take(prefix).Where(x=>x.System==g.System))
                    {
                        var text=SummaryMoneyDisplay.Unit(Money.FromDouble(entered.Desired),false,false).Text;
                        units=entered.Field=="work_cost"?(text,units.Item2):(units.Item1,text);
                    }
                    bool same=Paint(row).SequenceEqual(Values(expected.MCost,expected.MSell,expected.WCost,expected.WSell))&&
                        row.PreviewWorkCostText==units.Item1&&row.PreviewWorkSellText==units.Item2;
                    if(report&&!same)Console.WriteLine($"GROUP_UI_LEAF_MISMATCH id={id} got={string.Join('|',Paint(row))}/{row.PreviewWorkCostText}/{row.PreviewWorkSellText} expected={string.Join('|',Values(expected.MCost,expected.MSell,expected.WCost,expected.WSell))}/{units.Item1}/{units.Item2}");
                    ok&=same;
                }
                var header=Header(g);var group=frame.Rows.Where(r=>g.Ids.Contains(r.Id)).ToArray();var headerUnits=groupUnits[g.System];
                foreach(var entered in steps.Take(prefix).Where(x=>x.System==g.System))
                {
                    var text=entered.Desired==0?"":Money.Format(Money.FromDouble(entered.Desired));
                    headerUnits=entered.Field=="work_cost"?(text,headerUnits.Item2):(headerUnits.Item1,text);
                }
                var want=Values(group.Sum(r=>r.MCost),group.Sum(r=>r.MSell),group.Sum(r=>r.WCost),group.Sum(r=>r.WSell));
                bool sameHeader=Paint(header).SequenceEqual(want)&&header.PreviewWorkCostText==headerUnits.Item1&&header.PreviewWorkSellText==headerUnits.Item2;
                if(report&&!sameHeader)Console.WriteLine($"GROUP_UI_HEADER_MISMATCH system={g.System} got={string.Join('|',Paint(header))}/{header.PreviewWorkCostText}/{header.PreviewWorkSellText} expected={string.Join('|',want)}/{headerUnits.Item1}/{headerUnits.Item2}");
                ok&=sameHeader;
            }
            var footer=grid.Items.OfType<EstimateView.SummaryRow>().Single(r=>r.IsTotalRow);
            var sums=Values(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,amounts.OtherCost,amounts.OtherSell);
            bool total=Paint(footer).SequenceEqual(sums);if(report&&!total)Console.WriteLine($"GROUP_UI_FOOTER_MISMATCH got={string.Join('|',Paint(footer))} expected={string.Join('|',sums)}");
            ok&=total;
            (string,decimal)[] tiles=[("SummaryTileMatValue",amounts.DocumentMaterialSell),("SummaryTileWorkValue",amounts.WorkSell),
                ("SummaryTileCostValue",amounts.TotalCost),("SummaryTileSellValue",amounts.DocumentSell),("SummaryTileMatMarginValue",amounts.MaterialMargin),("SummaryTileWorkMarginValue",amounts.WorkMargin)];
            foreach(var (name,value) in tiles)
            {
                var tile=panel.FindName(name) as TextBlock;bool same=tile is {IsVisible:true}&&tile.Text==Money.Format(value);
                if(report&&!same)Console.WriteLine($"GROUP_UI_TILE_MISMATCH {name}: {tile?.Text} expected {Money.Format(value)}");ok&=same;
            }
            return ok;
        }
        // Compare native displayed operands/amounts separately from raw SQL
        // bits, since the independent expected DOM DTO does not own native
        // replacement evidence for edited work fields.
        bool ExactPublished(int prefix)=>SummaryCurrent()&&S("_scopedCellBurst") is null&&S("_saveAwaitingReadback") is false&&
            (!interleave || S("_estimate") is EstimateDocument currentDoc&&currentDoc.Totals==doc.Totals)&&
            S("_costSummaryData") is CostSummaryData current&&current.Rows.Count==frames[prefix].Rows.Count&&
            frames[prefix].Rows.All(expected=>current.Rows.SingleOrDefault(r=>r.Id==expected.Id) is {} actual&&
                actual.UWcost==expected.UWcost&&actual.UWsell==expected.UWsell&&actual.WCost==expected.WCost&&actual.WSell==expected.WSell&&
                (!interleave || actual.NowCost==expected.NowCost&&actual.NowSell==expected.NowSell)&&
                actual.Qty==expected.Qty&&actual.MCost==expected.MCost&&actual.MSell==expected.MSell&&actual.ProcurementIdentityKnown==expected.ProcurementIdentityKnown&&
                actual.NativeProcurementId==expected.NativeProcurementId)&&ExactPaint(prefix);
        Need(ExactPaint(0,report:true),"native initial display differs");
        bool Gesture(Group g,string label,bool refuse=false,string? pendingRaw=null)
        {
            var row=Header(g);var col=Column(refuse?g.Field=="work_cost"?"w_usell":"w_ucost":g.Column);
            var watch=Stopwatch.StartNew();var cell=ScopedEnterHarness.VisibleCell(grid,row,col);bool visible=cell is not null;
            Need(!unprepared||visible,"no-pump group cell was not pre-mounted");
            if(cell is null){grid.ScrollIntoView(row,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,col);}
            var scroll=watch.Elapsed.TotalMilliseconds;Need(cell is not null,"actual mounted group cell missing "+label);
            watch.Restart();GridEditingChecks.Click(cell!,1);
            bool selected=ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col)&&cell!.IsKeyboardFocusWithin&&!cell.IsEditing;
            var click=watch.Elapsed.TotalMilliseconds;watch.Restart();
            var input=refuse?"99":g.Desired.ToString(CultureInfo.InvariantCulture);
            var typed=GridEditingChecks.TypeAtCell(cell!,input);
            var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
            bool opened=selected&&typed.Handled&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==input;
            if(pendingRaw is not null)
            {
                var captured=S("_scopedSummaryInlineEdit");
                Need(opened&&Equals(Member(captured,"NativeLiteral"),pendingRaw)&&Member(captured,"GroupRateRepeat") is true,
                    "actual immediate repeated editor did not capture the latest unprepared raw literal");
                Console.WriteLine($"GROUP_LOCAL_EDITOR field={g.Field} previous_literal={pendingRaw} focused={editor?.IsKeyboardFocusWithin}");
            }
            var symbol=watch.Elapsed.TotalMilliseconds;int commits=0;bool canceled=false;double enter=0;
            void End(object? _,DataGridCellEditEndingEventArgs e)
            {if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col)&&e.EditAction==DataGridEditAction.Commit){commits++;canceled|=e.Cancel;}}
            if(opened&&!refuse)
            {
                grid.CellEditEnding+=End;watch.Restart();
                try{ScopedEnterHarness.Enter(grid);}finally{grid.CellEditEnding-=End;enter=watch.Elapsed.TotalMilliseconds;}
            }
            bool accepted=opened&&!refuse&&commits==1&&!canceled&&GridEditInteraction.EditingCellContent(grid) is null;
            if(!accepted&&editor is not null)grid.CancelEdit(DataGridEditingUnit.Cell);
            Console.WriteLine($"GROUP_UI_GESTURE {label} system={g.System} visible={visible} scroll_ms={scroll:F2} click_ms={click:F2} first_symbol_ms={symbol:F2} enter_ms={enter:F2} opened={opened} accepted={accepted} {State()}");
            return refuse?!opened:accepted;
        }
        SqlWritePreparedCommand[] Held()=>((System.Collections.IEnumerable?)Member(S("_scopedCellBurst"),"Accepted"))?.Cast<object>()
            .Select(a=>(SqlWritePreparedCommand)Member(a,"Command")!).ToArray()??[];
        bool tabOk=!tabs;
        var held=Array.Empty<SqlWritePreparedCommand>();
        bool HeldUnchanged(object? burst,SqlWritePreparedCommand[] commands,int pendingRecovery) =>
            !Unsafe()&&ReferenceEquals(S("_scopedCellBurst"),burst)&&ReferenceEquals(grid.ItemsSource,source)&&
            Held().SequenceEqual(commands)&&History("_scopedUndo").Length==0&&ledger.Count==pendingRecovery&&
            S("_scopedWritePending") is true&&S("_saveAwaitingReadback") is false;
        string TabState(RadioButton target)
        {
            var accepted=S("CurrentAcceptedCellTab");var navigable=S("NavigableCellTab");
            bool pending=typeof(EstimateView).GetMethod("HasPendingTabWrite",Members)!.Invoke(page,[target]) is true;
            bool? origin=(Member(accepted,"SummaryOriginReturn") as Func<bool>)?.Invoke();
            var view=(System.ComponentModel.IEditableCollectionView)grid.Items;
            return $"mode={S("_visibleEstimateMode")} checked={target.IsChecked} pending_tab={pending} accepted={accepted is not null} navigable={navigable is not null} origin_current={origin} editor={GridEditInteraction.EditingCellContent(grid) is not null} row_edit={view.IsEditingItem} source_same={ReferenceEquals(source,grid.ItemsSource)} {State()}";
        }
        bool Tab(string radio,string mode,FrameworkElement shown,DataGrid targetGrid,Func<bool> expected,
            object? burst,SqlWritePreparedCommand[] commands,int pendingRecovery)
        {
            var target=(RadioButton)page.FindName(radio);
            var args=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                {RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent,Source=target};
            var initial=TabState(target);var watch=Stopwatch.StartNew();
            target.RaiseEvent(args);
            var previewMs=watch.Elapsed.TotalMilliseconds;
            if(!args.Handled)target.IsChecked=true;
            var checkedMs=watch.Elapsed.TotalMilliseconds;
            bool displayed=!args.Handled&&target.IsChecked==true&&Equals(S("_visibleEstimateMode"),mode)&&shown.IsVisible;
            bool ready=false;
            if(displayed)
            {
                targetGrid.UpdateLayout();
                Program.PumpUntil(()=>Unsafe()||!HeldUnchanged(burst,commands,pendingRecovery)||
                    (ready=targetGrid.IsVisible&&GridViewportOffsets.VisibleItems(targetGrid).Any()&&expected())||
                    watch.ElapsedMilliseconds>1000,"first exact visible held-group tab "+mode);
            }
            bool ok=displayed&&ready&&HeldUnchanged(burst,commands,pendingRecovery)&&
                GridEditInteraction.EditingCellContent(grid) is null&&!((System.ComponentModel.IEditableCollectionView)grid.Items).IsEditingItem;
            Console.WriteLine($"GROUP_UI_TAB target={mode} preview_ms={previewMs:F2} checked_ms={checkedMs:F2} exact_frame_ms={watch.Elapsed.TotalMilliseconds:F2} preview_refused={args.Handled} visible={displayed} frame={ready} accepted_unchanged={HeldUnchanged(burst,commands,pendingRecovery)} pass={ok} before=[{initial}] after=[{TabState(target)}]");
            return ok;
        }
        bool NavigateHeld()
        {
            var burst=S("_scopedCellBurst");var pendingRecovery=ledger.Count;
            Need(pendingRecovery==0&&HeldUnchanged(burst,held,pendingRecovery)&&
                Member(Member(burst,"SummaryGroupLane"),"Reservations") is System.Collections.ICollection {Count:3},
                "exact held group owner/recovery before tab test");
            // A fourth disjoint visible group is typed but never submitted.
            // Find it by the same live read-only owner gate, then use the real
            // cell click/first-key route; no private BeginEdit or writer.
            var availability=typeof(EstimateView).GetMethod("SummaryGroupWorkAvailable",Members)!;
            var draft=grid.Items.OfType<EstimateView.SummaryRow>().FirstOrDefault(r=>r.IsSystemHeader&&
                !r.MemberIds.Any(Ids.Contains)&&availability.Invoke(page,[r,"w_ucost"]) is true);
            bool draftOpened=false;
            if(draft is not null)
            {
                var column=Column("w_ucost");grid.ScrollIntoView(draft,column);grid.UpdateLayout();
                if(ScopedEnterHarness.VisibleCell(grid,draft,column) is {} cell)
                {
                    GridEditingChecks.Click(cell,1);
                    var typed=GridEditingChecks.TypeAtCell(cell,"777");
                    draftOpened=typed.Handled&&GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is
                        {IsKeyboardFocusWithin:true,IsReadOnly:false,Text:"777"};
                }
            }
            Console.WriteLine($"GROUP_UI_TAB_DRAFT system={draft?.SystemId} opened={draftOpened} accepted_unchanged={HeldUnchanged(burst,held,pendingRecovery)}");
            Need(HeldUnchanged(burst,held,pendingRecovery),"unsubmitted draft changed accepted group ownership");
            var mat=(FrameworkElement)matPanel!;
            bool matOk=Tab("MaterialsModeTab","materials",mat,matGrid!,()=>MatPaint().SequenceEqual(matInitial!),burst,held,pendingRecovery);
            if(!matOk&&GridEditInteraction.EditingCellContent(grid) is {} editor)
            {
                // Refused preview remains in old tab. Use ordinary Escape,
                // never commit the draft or force navigation; preserve A/B/C.
                Need(HeldUnchanged(burst,held,pendingRecovery),"refused tab changed accepted groups");
                editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(editor),Environment.TickCount,Key.Escape)
                    {RoutedEvent=Keyboard.KeyDownEvent});
            }
            bool summarize()=>ReferenceEquals(grid.ItemsSource,source)&&ExactPaint(3,report:false);
            bool backMat=Equals(S("_visibleEstimateMode"),"summary")?summarize():
                Tab("SummaryModeTab","summary",panel,grid,summarize,burst,held,pendingRecovery);
            bool kpOk=false,backKp=false;
            if(backMat&&GridEditInteraction.EditingCellContent(grid) is null&&HeldUnchanged(burst,held,pendingRecovery))
            {
                kpOk=Tab("EstimateModeTab","estimate",kpGrid,kpGrid,()=>KpPaint().SequenceEqual(kpInitial!)&&
                    S("_estimate") is EstimateDocument parent&&parent.Totals==contractInitial,burst,held,pendingRecovery);
                backKp=Equals(S("_visibleEstimateMode"),"summary")?summarize():
                    Tab("SummaryModeTab","summary",panel,grid,summarize,burst,held,pendingRecovery);
            }
            Need(Equals(S("_visibleEstimateMode"),"summary")&&GridEditInteraction.EditingCellContent(grid) is null&&
                HeldUnchanged(burst,held,pendingRecovery)&&summarize(),"held tab path did not restore exact Summary owner; no replay");
            Console.WriteLine($"GROUP_UI_TAB_ROUNDTRIP draft_discarded={draftOpened&&matOk} materials={matOk} back_materials={backMat} estimate={kpOk} back_estimate={backKp} exact_accepted=true");
            return draftOpened&&matOk&&backMat&&kpOk&&backKp;
        }
        if(unprepared)
        {
            // Real WPF layout before the first Enter. The three gestures below
            // must run on this one stack without any dispatcher pump or layout.
            foreach(var step in steps.Take(2)){grid.ScrollIntoView(Header(step),Column(step.Column));grid.UpdateLayout();}
            Need(steps.Take(2).All(g=>ScopedEnterHarness.VisibleCell(grid,Header(g),Column(g.Column)) is not null),
                "both actual no-pump group cells must be mounted simultaneously");
        }
        if(repeatTarget is not null)
        {
            // The real WPF/native baseline above is still pristine. Burn the
            // GUID before the first routed write; FileMode.CreateNew is atomic.
            using var consumed=new FileStream(repeatTarget.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(consumed,new{repeatTarget.Database,repeatTarget.DatabaseGuid,repeatTarget.Deployment,repeatTarget.Epoch,
                Document,Session=session,StartedUtc=DateTime.UtcNow});
            consumed.Flush(true);
        }
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("SELECT p.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE p.id=@id AND p.system_id=@system AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.work_cost IS NULL AND p.work_sell IS NULL;",conn,tx){CommandTimeout=5};
                var idParam=hold.Parameters.Add("@id",SqlDbType.BigInt);hold.Parameters.Add("@system",SqlDbType.BigInt).Value=Groups[0].System;
                foreach(var id in Groups[0].Ids){idParam.Value=id;Need(Convert.ToInt64(hold.ExecuteScalar())==id,"cannot hold complete exact physical A system");}
                if(unprepared)
                {
                    (string Field,string Input)[] local=steps.Select(g=>(g.Field,g.Desired.ToString(CultureInfo.InvariantCulture))).ToArray();
                    Need(Gesture(steps[0],"A-local"),"local A refused");AssertLocalWorkPrefix(page,local,1);
                    Need(Gesture(steps[1],"B-local-opposite"),"local B refused");AssertLocalWorkPrefix(page,local,2);
                    Need(Gesture(steps[2],"C-local-repeat",pendingRaw:"7"),"local C refused");AssertLocalWorkPrefix(page,local,3);
                }
                else Need(Gesture(steps[0],"A") && (repeat || Gesture(steps[1],"B-immediate")),"group A/B actual editor refused");
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",conn,tx){CommandTimeout=2};
                bool blocked=false;var clock=Stopwatch.StartNew();
                Program.PumpUntil(()=>Unsafe()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||clock.ElapsedMilliseconds>3000,"A actual native SQL lock wait");
                Need(blocked&&!Unsafe(),"A was not actually waiting on held physical group "+State());
                if(interleave&&!unprepared)
                {
                    // Both independent fields belong to the same complete
                    // native System. Wait for A and B's actual prepared tickets
                    // (SQL remains blocked), then open both real pending editors.
                    Need(Held().Length==1&&Gesture(steps[1],"B-opposite-before-ACK"),"opposite B refused");
                    clock.Restart();Program.PumpUntil(()=>Unsafe()||Held().Length==2&&ExactPaint(2)||clock.ElapsedMilliseconds>3000,
                        "both exact pending Work group fields");
                    Need(!Unsafe()&&Held().Length==2&&Read().Journal==0&&ExactPaint(2,report:true),"opposite B lacked exact ticket/frame");
                    bool PendingEditor(Group g,string expected)
                    {
                        var row=Header(g);var col=Column(g.Column);
                        var cell=ScopedEnterHarness.VisibleCell(grid,row,col);
                        if(cell is null){grid.ScrollIntoView(row,col);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,col);}
                        Need(cell is not null,"pending opposite editor cell missing");
                        GridEditingChecks.Click(cell!,1);GridEditingChecks.Click(cell!,2);
                        grid.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                        var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                        bool nativeWait=Convert.ToInt32(inspect.ExecuteScalar())>0;
                        bool exact=editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==expected&&nativeWait;
                        Console.WriteLine($"GROUP_INTERLEAVE_EDITOR field={g.Field} expected={expected} actual={JsonSerializer.Serialize(editor?.Text)} focused={editor?.IsKeyboardFocusWithin} sql_wait={nativeWait}");
                        if(editor is not null)editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(editor),Environment.TickCount,Key.Escape)
                            {RoutedEvent=Keyboard.KeyDownEvent});
                        return exact&&GridEditInteraction.EditingCellContent(grid) is null&&Held().Length==2&&Read().Journal==0;
                    }
                    Need(PendingEditor(steps[0],"7")&&PendingEditor(steps[1],"9"),"pending field literal or Escape differs");
                    Need(Gesture(steps[2],"C-first-field-zero-before-ACK"),"repeated first field C refused");
                }
                else if(repeat&&!unprepared)
                {
                    var first=steps[0];var col=Column(first.Column);var row=Header(first);
                    var cell=ScopedEnterHarness.VisibleCell(grid,row,col);
                    Need(cell is not null && Held().Length==1,"missing actual submitted A");
                    // Diagnostically distinguish the model gate, lineage,
                    // WPF gesture/cancellation, literal capture and editor.
                    // None of these probes commits or opens an editor.
                    var burst=S("_scopedCellBurst");
                    var lane=Member(burst,"SummaryGroupLane");
                    var reservations=((System.Collections.IEnumerable?)Member(lane,"Reservations"))?.Cast<object>().ToArray()??[];
                    var admitted=((System.Collections.IEnumerable?)Member(burst,"Accepted"))?.Cast<object>().ToArray()??[];
                    var prior=reservations.SingleOrDefault();
                    object? Call(string name,params object?[] args)=>typeof(EstimateView).GetMethod(name,Members)?.Invoke(page,args);
                    var nativeColumn=first.Field;
                    var latch=Member(prior,"FullMembership") as long[];
                    var reservationKey=Member(prior,"Key");
                    var rowKey=typeof(EstimateView).GetMethod("SummaryGroupKey",BindingFlags.Static|BindingFlags.NonPublic)
                        ?.Invoke(null,[row,"kp"]);
                    bool? serial=null;
                    if(prior is not null && burst is not null && rowKey is not null)
                    {
                        var cohort=Array.CreateInstance(prior.GetType(),1);cohort.SetValue(prior,0);
                        serial=Call("SerialWorkCohort",burst,cohort,rowKey,row.MemberIds,row,nativeColumn) as bool?;
                    }
                    var completePrefix=admitted.SingleOrDefault();
                    var match=prior is not null && completePrefix is not null ?
                        typeof(EstimateView).GetMethod("GroupWorkMatches",BindingFlags.Static|BindingFlags.NonPublic)?.Invoke(null,[prior,completePrefix]):null;
                    Console.WriteLine($"GROUP_REPEAT_LINEAGE key={Equals(reservationKey,rowKey)} owner={(Member(lane,"Owner") as Func<bool>)?.Invoke()} company_basis={Member(lane,"CompanyBasis") is not null} reservations={reservations.Length} accepted={admitted.Length} predecessor_matches={match} prepared={Member(prior,"Prepared") is SqlWritePreparedCommand} full={string.Join(',',latch??[])} same_row={ReferenceEquals(Member(prior,"Row"),row)} same_native={ReferenceEquals(Member(prior,"Originals"),S("_scopedSummaryNumbers"))} refused={Member(prior,"RefusedBeforeTicket")} missingMayChange={Member(prior,"SummaryMissingMayChange")} pending_or_confirmed={(completePrefix is null?null:Call("PendingOrConfirmedPrice",completePrefix))} serial={serial}");
                    void Capture(string phase)
                    {
                        var el=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                        var edit=S("_scopedSummaryInlineEdit");
                        var mounted=ScopedEnterHarness.VisibleCell(grid,row,col);
                        Console.WriteLine($"GROUP_REPEAT_GATE phase={phase} display={S("SummaryDisplayCurrent")} owner={S("SummaryDisplayOwnerCurrent")} standalone={Call("SummaryCellAllowed",row,first.Column)} common={Call("SummaryGroupWorkAvailable",row,first.Column,false)} literal={JsonSerializer.Serialize(Call("SummaryGroupRepeatLiteral",row,first.Column))} row_mounted={mounted is not null} same_cell={ReferenceEquals(cell,mounted)} same_grid_source={ReferenceEquals(grid.ItemsSource,source)} cell_focus={cell!.IsKeyboardFocusWithin} cell_editing={cell.IsEditing} cell_readonly={cell.IsReadOnly} grid_readonly={grid.IsReadOnly} current_row={ReferenceEquals(grid.CurrentCell.Item,row)} current_column={ReferenceEquals(grid.CurrentCell.Column,col)} captured_literal={JsonSerializer.Serialize(Member(edit,"NativeLiteral"))} captured_repeat={Member(edit,"GroupRateRepeat")} editor_exists={el is not null} editor_focus={el?.IsKeyboardFocusWithin} editor_readonly={el?.IsReadOnly} editor_text={JsonSerializer.Serialize(el?.Text)}");
                    }
                    Capture("pre-click");
                    int beginnings=0;bool beginCanceled=false;
                    void Starting(object? _,DataGridBeginningEditEventArgs e)
                    {
                        if(ReferenceEquals(e.Row.Item,row)&&ReferenceEquals(e.Column,col))
                        {beginnings++;beginCanceled|=e.Cancel;}
                    }
                    grid.BeginningEdit+=Starting;
                    try
                    {
                        GridEditingChecks.Click(cell!,1);Capture("after-single");
                        GridEditingChecks.Click(cell!,2);
                        // Native DoubleClick and WPF focus/text publication can
                        // complete at ApplicationIdle, not just RaiseEvent return.
                        grid.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                    }
                    finally{grid.BeginningEdit-=Starting;}
                    Capture("after-double");
                    Console.WriteLine($"GROUP_REPEAT_BEGIN events={beginnings} canceled={beginCanceled} actual_sql_wait={Convert.ToInt32(inspect.ExecuteScalar())>0}");
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    Need(editor is {IsKeyboardFocusWithin:true,IsReadOnly:false,Text:"7"},"actual repeated editor did not show A=7 before ACK");
                    editor!.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(editor),Environment.TickCount,Key.Escape)
                        {RoutedEvent=Keyboard.KeyDownEvent});
                    Need(GridEditInteraction.EditingCellContent(grid) is null && Held().Length==1 &&
                        Read().Journal==0 && Gesture(steps[1],"same-A-9-before-ACK"),"repeated edit/escape disturbed A or B refused");
                }
                else if(!unprepared)Need(Gesture(Groups[2],"C-A-held")&&Gesture(Groups[0],"overlap-refused",true),"independent C or overlapping A control differs");
                clock.Restart();Program.PumpUntil(()=>Unsafe()||Held().Length==n&&ExactPaint(n)||clock.ElapsedMilliseconds>3000,"all complete mounted group amounts before A release");
                held=Held();
                var interleaveReservations=((System.Collections.IEnumerable?)Member(Member(S("_scopedCellBurst"),"SummaryGroupLane"),"Reservations"))?.Cast<object>().ToArray()??[];
                bool ExactInterleave()
                {
                    if(held.Length!=3||interleaveReservations.Length!=3||held.Any(h=>h.Adapter is not SqlPurchasePriceKeyCommand))return false;
                    var a=(SqlPurchasePriceKeyCommand)held[0].Adapter;var b=(SqlPurchasePriceKeyCommand)held[1].Adapter;
                    var c=(SqlPurchasePriceKeyCommand)held[2].Adapter;
                    var dependencies=interleaveReservations.Select(r=>((System.Collections.IEnumerable?)Member(r,"SerialPredecessors"))?.Cast<object>().ToArray()??[]).ToArray();
                    return new[]{a,b,c}.All(w=>w.IsOrderedCompleteSummarySystemWorkRate)&&
                        b.CanComposeIndependentSummaryGroupWith(a)&&c.CanComposeIndependentSummaryGroupWith(b)&&
                        c.FollowsOwnedSummaryGroup(a)&&!c.FollowsOwnedSummaryGroup(b)&&
                        !held[0].DomainScope.ConflictsWith(held[1].DomainScope)&&held[0].DomainScope.ConflictsWith(held[2].DomainScope)&&
                        !held[1].DomainScope.ConflictsWith(held[2].DomainScope)&&dependencies[0].Length==0&&dependencies[1].Length==0&&
                        dependencies[2] is [var prior]&&ReferenceEquals(Member(prior,"Command"),held[0]);
                }
                Need(!Unsafe()&&held.Length==n&&held.Select((cmd,i)=>cmd.Intent.Changes.SequenceEqual(desired[i])&&
                    cmd.Intent.AtomicGroupId is not null&&cmd.Adapter is SqlPurchasePriceKeyCommand {RequiresOwnedSummarySaleJournalProof:true} number&&
                    number.MatchesOwnedGroupComposition(steps[i].Ids)).All(x=>x)&&
                    (interleave?ExactInterleave():repeat?held[0].DomainScope.ConflictsWith(held[1].DomainScope) &&
                        ((SqlPurchasePriceKeyCommand)held[1].Adapter).FollowsOwnedSummaryGroup((SqlPurchasePriceKeyCommand)held[0].Adapter):
                        held.Select((cmd,i)=>held.Take(i).All(prior=>!prior.DomainScope.ConflictsWith(cmd.DomainScope))).All(x=>x))&&
                    Member(Member(S("_scopedCellBurst"),"SummaryGroupLane"),"Members") is IEnumerable<long> reserved&&reserved.ToHashSet().SetEquals(steps.SelectMany(g=>g.Ids))&&
                    ReferenceEquals(grid.ItemsSource,source)&&History("_scopedUndo").Length==0&&Read().Journal==0,
                    "exact native group intents not held before A ACK "+State());
                Need(ExactPaint(n,report:true),"dependent full frame missing while native SQL A is held");
                Console.WriteLine($"GROUP_UI_PREACK actual_wait=true accepted={n} repeat={repeat} interleave={interleaveMode} journal=0 exact_leaves_groups_footer_six_tiles=true");
                if(tabs)
                {
                    tabOk=NavigateHeld();
                    Need(Read().Journal==0&&Convert.ToInt32(inspect.ExecuteScalar())>0,"group ACK arrived before real tab roundtrip");
                }
            }
            finally{tx.Rollback();}
        }
        Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==n,"native grouped FIFO, own receipts and readback");
        Need(!Unsafe()&&Idle()&&History("_scopedUndo").Select(h=>h.Command).SequenceEqual(held)&&ledger.Count==0,"native group writes/readback not settled; no replay "+State());
        var saved=History("_scopedUndo");var opIds=new HashSet<Guid>();
        for(int i=0;i<saved.Length;i++)VerifyReceipt(saved[i],i,false);
        SqlLinkedFinancialGraph.Snapshot ExpectedGraph(int prefix)
        {
            var graph=original;
            foreach(var change in desired.Take(prefix).SelectMany(x=>x))graph=graph.ProjectCell(change);
            return graph;
        }
        var expectedGraph=ExpectedGraph(n);
        Same(interleave?Read(saved[1],saved[2]):repeat?Read(saved[^1]):Read(saved),expectedGraph,n,n,"actual native group commits");
        if(!ExactPublished(n))ExactPaint(n,report:true);
        Need(ExactPublished(n),"mandatory mounted native grouped readback differs "+State());
        Console.WriteLine($"GROUP_UI_SETTLED receipts={n}, complete mounted Summary, all owner fields preserved");
        for(int i=n-1;i>=0;i--)
        {
            var undo=(Button)page.FindName("UndoButton");Need(undo.IsEnabled,"real group own Undo unavailable at slot "+i);
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            int prefix=i;Program.PumpUntil(()=>Unsafe()||Idle()&&History("_scopedUndo").Length==prefix,"actual toolbar group own Undo "+(i+1));
            Need(!Unsafe()&&History("_scopedUndo").Length==i&&History("_scopedRedo").Length==n-i&&ledger.Count==0,"group own Undo/readback refused; no retry "+State());
            var inverse=History("_scopedRedo")[^1];VerifyReceipt(inverse,i,true);
            expectedGraph=ExpectedGraph(i);
            Same(Read([inverse,..saved.Take(i)]),expectedGraph,i,n*2-i,"own inverse "+(i+1));
            if(!ExactPublished(i))ExactPaint(i,report:true);
            Need(ExactPublished(i),"mounted partial own group restoration differs "+State());
            Console.WriteLine($"GROUP_UI_UNDO slot={i+1} preserved_prefix={i} native_exact=true mounted_exact=true");
        }
        Need(tabOk,"held group tab/draft scenario failed, native graph safely restored");
        if(interleave){Console.WriteLine($"PASS REAL_GROUP_WORK_INTERLEAVE {interleaveMode} unprepared={unprepared} A7 B9 C0 pre-ACK, exact same-field predecessor, J6 own Undo including SQL NULL != zero, full native and mounted restored");return 0;}
        if(repeat){Console.WriteLine("PASS REAL_GROUP_WORK_REPEAT pre-ACK A=7 editor+Escape then B=9, J4 including own Undo 9->7->NULL, pristine native graph + full mounted frame restored");return 0;}
        Console.WriteLine("PASS REAL_GROUP_WORK_BURST three independent actual WPF group entries before SQL ACK, all 6 real ordered group receipts and 24 raw physical changes, complete native graph + mounted original restored by own toolbar Undo; "+
            (tabs?"actual Materials/KP roundtrip and draft cancellation before ACK":"tab switch not exercised"));
        return 0;

        void VerifyReceipt((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,int index,bool inverse)
        {
            var (cmd,result)=step;var receipt=result.Receipt;
            var changes=desired[index].Select(c=>new SqlWriteAppliedChange(c.Target,inverse?c.Desired:c.Expected,inverse?c.Expected:c.Desired));
            Need(opIds.Add(cmd.Intent.OperationId)&&SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result)&&receipt is not null&&receipt.Changes.SequenceEqual(changes)&&
                cmd.Adapter is SqlPurchasePriceKeyCommand number&&number.MatchesOwnedGroupComposition(steps[index].Ids),"exact own full native group receipt differs");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id=@op AND client_session_id=@session",conn);
            sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);sql.Parameters.AddWithValue("@session",session);
            using var r=sql.ExecuteReader();Need(r.Read()&&((byte[])r.GetValue(0)).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                r.GetInt32(1)==SqlWriteReceiptCodec.Version&&r.GetByte(2)==1&&!r.IsDBNull(3)&&
                SqlWriteReceiptCodec.Decode((byte[])r.GetValue(3),cmd.Intent).Changes.SequenceEqual(receipt!.Changes)&&!r.Read(),"durable native journal receipt differs");
        }
        void Same(NativeImage image,SqlLinkedFinancialGraph.Snapshot graph,int prefix,int journal,string phase)
        {
            var work=new Dictionary<(long,string),SqlWriteValue>(before.Work);
            foreach(var change in desired.Take(prefix).SelectMany(x=>x))work[(change.Target.Id,change.Target.Field)]=change.Desired;
            Need(image.Journal==journal&&image.Owner==before.Owner&&image.Systems==before.Systems&&image.OtherPositions==before.OtherPositions&&
                SqlLinkedFinancialGraph.Same(image.Graph,graph)&&image.Work.Count==work.Count&&work.All(x=>image.Work.TryGetValue(x.Key,out var value)&&value.Equals(x.Value)),
                phase+": native graph/raw work or unrelated native columns changed");
        }
        NativeImage Read(params (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] terminal)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);Need(cursor.ProtocolEpoch==epoch&&!cursor.IsPartial,"native epoch changed");
            var graph=SqlLinkedFinancialGraph.Read(conn,tx,Document);
            using var sql=new SqlCommand("""
                SELECT c.* FROM dbo.contracts c WHERE c.id=@doc AND c.kind=N'kp' AND c.locked=0 AND c.company_id IS NULL
                    AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_sum IS NULL AND c.smr_mode=@smrMode
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id);
                SELECT s.* FROM dbo.systems s WHERE s.contract_id=@doc ORDER BY s.id;
                SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
                SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,
                  CASE WHEN EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) THEN 1 ELSE 0 END,
                  CASE WHEN EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id) THEN 1 ELSE 0 END
                FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND s.id IN(42949,42950,42951) ORDER BY p.id;
                SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
                """,conn,tx);
            sql.Parameters.Add("@doc",SqlDbType.BigInt).Value=Document;
            sql.Parameters.Add("@smrMode",SqlDbType.NVarChar,16).Value=repeat?"sum":"pos";
            string owner,systems,other;long journal;var work=new Dictionary<(long,string),SqlWriteValue>();
            using(var r=sql.ExecuteReader())
            {
                owner=Digest(r,null,out var owners);Need(owners==1&&r.NextResult(),"exact unsigned standalone KP missing");
                systems=Digest(r,null,out int numSystems);Need(numSystems==20&&r.NextResult(),"system set changed");
                int key=r.GetOrdinal("id"),cost=r.GetOrdinal("work_cost"),sell=r.GetOrdinal("work_sell");
                other=Digest(r,row=>{var id=row.GetInt64(key);work.Add((id,"work_cost"),SqlWriteValue.From(row.IsDBNull(cost)?null:row.GetValue(cost)));work.Add((id,"work_sell"),SqlWriteValue.From(row.IsDBNull(sell)?null:row.GetValue(sell)));},out var rows,"work_cost","work_sell");
                Need(rows==47&&r.NextResult(),"physical row set changed");var members=new Dictionary<long,List<long>>();
                while(r.Read())
                {
                    Need(r.IsDBNull(2)&&r.IsDBNull(3)&&!r.GetBoolean(4)&&r.GetInt32(5)==0&&r.GetInt32(6)==0,"group linked/child/procurement/hidden row changed");
                    var sy=r.GetInt64(1);if(!members.TryGetValue(sy,out var ids))members.Add(sy,ids=new());ids.Add(r.GetInt64(0));
                }
                Need(members.Count==3&&Groups.All(g=>members.TryGetValue(g.System,out var ids)&&ids.SequenceEqual(g.Ids))&&r.NextResult()&&r.Read(),"exact complete group membership changed");
                journal=r.GetInt64(0);Need(!r.Read()&&!r.NextResult(),"unexpected native Snapshot result");
            }
            var targets=Ids.Select(id=>((long)Document,id)).ToArray();
            var numbers=SqlScopedNumericCell.FromProjection(SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,targets,SqlPositionNumericField.WorkCost,requireInEstimate:true)
                .Concat(SqlPurchasePriceOriginal.ReadCurrentSchema32(conn,tx,targets,SqlPositionNumericField.WorkSell,requireInEstimate:true)).ToArray(),default)
                .ToDictionary(c=>(c.PositionId,SqlPositionNumericPolicy.Column(c.Field)));
            Need(numbers.Count==24&&numbers.All(x=>x.Value.Value.Equals(work[x.Key]))&&terminal.All(t=>
                t.Command.Adapter is SqlPurchasePriceKeyCommand number&&number.MatchesOrdinarySummaryWorkReadback(conn,tx,t.Result.Receipt!,numbers,default)),"exact group native selector/receipt readback differs");
            tx.Commit();return new(cursor,graph,owner,systems,other,work,numbers,journal);
        }
    }
}

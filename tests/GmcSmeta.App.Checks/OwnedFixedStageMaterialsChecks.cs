using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row=GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App.Checks;

// The parent checks the actual KP tree, SQL owner/lineage, checkpoint and zero
// journal before and after the visit. Here we exercise only its normal cold
// Materials tab, without synthetic rows, artificial pauses or forced prewarm.
internal static class OwnedFixedStageMaterialsChecks
{
    private static object? F(object? owner,string field) => owner?.GetType()
        .GetField(field,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(owner);
    private static void Need(bool condition,string error)
    { if(!condition)throw new InvalidOperationException("FIXED_STAGE_MATERIALS: "+error); }
    private static bool SamePosition(CostMaterialsPosition a,CostMaterialsPosition b) =>
        a.Id==b.Id && a.SystemId==b.SystemId && a.ParentId==b.ParentId && a.Name==b.Name && a.Unit==b.Unit &&
        a.Qty==b.Qty && a.Price==b.Price && a.Plan==b.Plan && a.Fact==b.Fact && a.Supplier==b.Supplier &&
        a.CostNote==b.CostNote && a.CostColor==b.CostColor && a.Work==b.Work && a.IsAreaSummary==b.IsAreaSummary;
    private static bool SameRow(Row a,Row b) => a.SystemId==b.SystemId && a.PositionId==b.PositionId &&
        a.IsSystemHeader==b.IsSystemHeader && a.IsGroup==b.IsGroup && a.IsSub==b.IsSub &&
        a.MemberIds.SequenceEqual(b.MemberIds) && a.Name==b.Name && a.Unit==b.Unit &&
        a.QtyText==b.QtyText && a.PriceText==b.PriceText && a.AmountText==b.AmountText &&
        a.CostSumText==b.CostSumText && a.MarginText==b.MarginText && a.Supplier==b.Supplier && a.NoteText==b.NoteText;

    internal static void Run(EstimateView page,DocRow document,SqlWriteFeedCursor floor,Func<bool> uiFailed,
        Func<CostMaterialsData> nativeRead)
    {
        Need(document.IsStage && !document.StageRest && document.Positions==2500 &&
            F(page,"_estimate") is EstimateDocument && page.ScopedCursor?.IsSameCompletedCheckpoint(floor)==true &&
            page.MatchesDocumentMetadata(document) && !page.HasUnsettledCacheWrites &&
            F(page,"_materialsData") is null && F(page,"_materialsLoading") is false &&
            F(page,"_materialsAcceptedPrewarm") is null && Equals(F(page,"_materialsMode"),"kp") &&
            Equals(F(page,"_materialsSort"),"kp"),"confirmed direct stage with an untouched cold Materials tab required");

        var parent=(EstimateDocument)F(page,"_estimate")!;
        var revision=page.ServerRevision;
        int originalVersion=(int)F(page,"_materialsLoadVersion")!;
        var panel=(Border)page.FindName("MaterialsPanel");var tab=(RadioButton)page.FindName("MaterialsModeTab");
        Need(tab.IsEnabled && tab.Visibility==Visibility.Visible && tab.IsChecked!=true,"Materials tab is unavailable");
        bool Current()=>page.IsLoaded && page.MatchesDocumentMetadata(document) && ReferenceEquals(F(page,"_estimate"),parent) &&
            page.ScopedCursor?.IsSameCompletedCheckpoint(floor)==true && page.ServerRevision==revision &&
            !page.HasCellRecovery && !page.HasUnsettledCacheWrites && F(page,"_serverConflict") is false &&
            Equals(F(page,"_visibleEstimateMode"),"materials");
        var watch=Stopwatch.StartNew();
        tab.IsChecked=true; // production Checked handler; no direct private load
        var view=(FrameworkElement)panel.Child;
        var grid=(DataGrid)view.FindName("MaterialsGrid");
        Need(Current() && grid.ItemsSource is null &&
            F(page,"_materialsData") is null && F(page,"_materialsLoading") is true,
            "not a naturally pending cold native Materials visit");
        // The Materials grid does not toggle the entire IsReadOnly property.
        // Its checked opening and BeginningEdit fence deny all early editors.
        bool Unadmitted()=>Current() && F(page,"_materialsData") is null && F(page,"_scopedMaterialsCursor") is null &&
            F(page,"_materialsLoading") is true && F(page,"_checkedMaterialsOpening") is not null &&
            F(page,"_scopedMaterialsEditor") is null;
        using var probe=new OwnedKsOpeningChecks.PrefixProbe<Row>(grid,Unadmitted,requireGridReadOnly:false);
        ObservableCollection<Row>? source=null;
        CostMaterialsData? earlyPacket=null;
        (Row Row,string Name,string Qty,string Price,string Amount,string Cost,string Margin)[] prefix=[];
        int firstVisible=0,firstMounted=0;
        double firstMs=0;
        string? failure=null;
        string Text(string name)=>((TextBlock)view.FindName(name)).Text;
        string? earlyRevenue=null;
        void Render(object? sender,EventArgs e)
        {
            if(source is not null || failure is not null || !grid.IsVisible ||
                grid.ItemsSource is not ObservableCollection<Row> mounted)return;
            var visible=GridViewportOffsets.VisibleItems(grid).OfType<Row>().ToArray();
            if(!visible.Any(r=>r.Source is not null && !r.IsSub && !r.IsGroup))return;
            try
            {
                source=mounted; firstMounted=mounted.Count; firstVisible=visible.Length;
                firstMs=watch.Elapsed.TotalMilliseconds;
                prefix=mounted.Select(r=>(r,r.Name,r.QtyText,r.PriceText,r.AmountText,r.CostSumText,r.MarginText)).ToArray();
                var opening=F(page,"_checkedMaterialsOpening");
                earlyPacket=F(opening,"Data") as CostMaterialsData;
                Need(Unadmitted() && ReferenceEquals(probe.Source,mounted) && ReferenceEquals(F(opening,"Source"),mounted) &&
                    earlyPacket is not null && earlyPacket.Positions.Count==2500 && firstMounted==firstVisible+4 &&
                    firstMounted<earlyPacket.Positions.Count && !grid.CanUserSortColumns,"first actual Materials viewport was not guarded/limited");
                earlyRevenue=Text("MatTileRevValue");
                // Try a real physical material row in its ordinary name editor.
                // BeginningEdit must refuse before any draft or committed input can exist.
                var leaf=visible.First(r=>r.Source is not null && !r.IsSub && !r.IsGroup);
                var name=grid.Columns.Single(c=>c.ClipboardContentBinding is System.Windows.Data.Binding b && b.Path?.Path=="Name");
                Need(!name.IsReadOnly,"unexpected permanently read-only column");
                grid.CurrentCell=new DataGridCellInfo(leaf,name);
                Need(!grid.BeginEdit() && GridEditInteraction.EditingCellContent(grid) is null && Unadmitted(),"early editor escaped checked opening");
                Console.WriteLine($"FIXED_STAGE_MATERIALS_PREFIX doc={document.Id} visible={firstVisible} mounted={firstMounted} first_ms={firstMs:F1} "+
                    $"early_edit_refused=true footer_pending={string.IsNullOrEmpty(earlyRevenue)}");
            }
            catch(Exception ex){failure=ex is InvalidOperationException?ex.Message:ex.GetType().Name;}
        }
        bool Ready()=>Current() && F(page,"_materialsData") is CostMaterialsData &&
            F(page,"_materialsLoading") is false && F(page,"_checkedMaterialsOpening") is null &&
            Equals(F(page,"_materialsRevision"),revision) &&
            F(page,"_scopedMaterialsCursor") is SqlWriteFeedCursor cursor && cursor.IsSameCompletedCheckpoint(floor);
        CompositionTarget.Rendering+=Render;
        try
        {
            Program.PumpUntil(()=>source is not null || failure is not null || uiFailed() || Ready(),
                "fixed stage Materials first native frame");
            Need(source is not null && earlyPacket is not null && failure is null && !uiFailed(),
                failure??"no guarded Materials prefix before terminal view");
            Program.PumpUntil(()=>Ready() || failure is not null || uiFailed(),"fixed stage Materials terminal native frame");
        }
        finally
        {
            CompositionTarget.Rendering-=Render;
            Console.WriteLine($"FIXED_STAGE_MATERIALS_STATE stage={document.Id} ready={Ready()} current={Current()} "+
                $"loading={F(page,"_materialsLoading")} native={F(page,"_materialsData") is not null} cursor={F(page,"_scopedMaterialsCursor") is not null} "+
                $"opening={F(page,"_checkedMaterialsOpening") is not null} source_count={source?.Count} grid_count={grid.Items.Count} "+
                $"additions={probe.Additions} max_background={probe.MaxPortion} ui_failed={uiFailed()}");
        }
        var readyMs=watch.Elapsed.TotalMilliseconds;
        Need(Ready() && failure is null && !uiFailed() && probe.Error is null &&
            ReferenceEquals(F(page,"_materialsData"),earlyPacket) &&
            ReferenceEquals(grid.ItemsSource,source) && (int)F(page,"_materialsLoadVersion")! == originalVersion+1,
            failure??probe.Error??"final Materials read lost the same native packet or restarted");

        // Independent, fresh Snapshot read AFTER capturing the actual opening;
        // it must prove exact physical stage rows and their sums, not the UI DTO alone.
        var expected=nativeRead();var final=(CostMaterialsData)F(page,"_materialsData")!;
        Need(expected.Systems.Count==2 && expected.Positions.Count==2500 &&
            expected.Positions.All(r=>r.ParentId is null && r.Qty==1m && !r.Work && !r.IsAreaSummary) &&
            expected.Positions.Sum(r=>r.Qty*r.Price)==53437.50m && expected.TransportAmount==0m &&
            expected.Systems.SequenceEqual(final.Systems) && expected.Positions.Count==final.Positions.Count &&
            expected.Positions.Zip(final.Positions).All(pair=>SamePosition(pair.First,pair.Second)) &&
            expected.TransportAmount==final.TransportAmount && expected.TransportCost==final.TransportCost &&
            expected.Locked==final.Locked && expected.TransportNoteJson==final.TransportNoteJson &&
            expected.RowRounding==final.RowRounding,"Materials packet does not belong to the independently read physical child");
        var rows=EstimateView.MaterialsBuildKp(expected,MaterialsProjection.SystemLabels(expected.Systems),
            ()=>MaterialsTileTotals.CountBySystem(expected.Positions),default);
        var actual=grid.Items.OfType<Row>().ToArray();
        Need(rows.Count==2502 && actual.Length==rows.Count && actual.Zip(rows).All(pair=>SameRow(pair.First,pair.Second)) &&
            actual.Where(r=>r.Source is not null).Zip(final.Positions).All(pair=>ReferenceEquals(pair.First.Source,pair.Second)) &&
            probe.Additions==rows.Count-firstMounted && probe.MaxPortion is >0 and <=64,
            "final native grid/section totals or dispatcher tail differ");
        for(var i=0;i<firstMounted;i++)
        {
            var a=prefix[i];var b=rows[i];
            Need(ReferenceEquals(a.Row,actual[i]) && a.Name==b.Name && a.Qty==b.QtyText && a.Price==b.PriceText &&
                a.Amount==b.AmountText && a.Cost==b.CostSumText && a.Margin==b.MarginText,
                "first rendered rows or exact dependent section sums differ");
        }
        var totals=MaterialsTileTotals.IncludeTransport(MaterialsTileTotals.Count(expected.Positions),
            expected.TransportAmount,expected.TransportCost);
        string margin=Text("MatTileMarginValue");
        Need((string.IsNullOrEmpty(earlyRevenue)||earlyRevenue==Money.Format(totals.Rev)) &&
            Text("MatTileRevValue")==Money.Format(totals.Rev) &&
            Text("MatTileCostValue")== (totals.Cost==0m?"не внесена":Money.Format(totals.Cost)) &&
            (totals.Cov==0m?margin=="-":margin.StartsWith(Money.Format(totals.Cov-totals.Cost),StringComparison.Ordinal) &&
                margin.EndsWith(((totals.Cov-totals.Cost)/totals.Cov*100m).ToString("0.0",CultureInfo.GetCultureInfo("ru-RU"))+"%",StringComparison.Ordinal)),
            "visible stage Materials footer differs or exposed unconfirmed/foreign amounts");
        Need(GridEditInteraction.EditingCellContent(grid) is null && Current(),"no open draft or wrong parent checkpoint");
        Console.WriteLine($"FIXED_STAGE_MATERIALS doc={document.Id} rows=2500 first_visible={firstVisible} first_mounted={firstMounted} "+
            $"first_ms={firstMs:F1} native_ready_ms={readyMs:F1} tail={probe.Additions} max_background={probe.MaxPortion} "+
            "native_footer=true same_owner_checkpoint=true pass=True");
    }
}
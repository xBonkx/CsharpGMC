using System.Collections.ObjectModel;
using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

internal static class SummaryFilteredLabelChecks
{
    internal static void Run()
    {
        static void Require(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
        static CostSummaryRow Leaf(long id, long sys, decimal sale) => new(id, sys, "R"+id, "u", 1m, "",
            0m, sale, 0m, 0m, false, false, false, false, 0m, sale, null, null, false, null, false, false);
        var source = new CostSummaryData([(1L,"A",false),(2L,"B",false),(3L,"hidden",false)],
            [Leaf(11,1,10m),Leaf(12,1,100m),Leaf(21,2,5m),Leaf(31,3,999m)], [], [], 0m);
        var labels = source.Systems.ToDictionary(s=>s.Id,s=>s.Label);
        EstimateView.SummaryProjection Project(decimal sale)
        {
            var data = source with { Rows = [Leaf(11,1,sale),source.Rows[1],source.Rows[2],source.Rows[3]] };
            return EstimateView.BuildSummaryProjection(new(data,new CostSummarySearchIndex(data.Rows,labels),labels,
                new(){1,2},"","kp","sell",false,CostMissingPrice.None,new(),new(),new()),default);
        }
        var original=Project(10m);
        Require(original.Filtered && original.Shown==3 &&
            original.Rows.Where(r=>r.IsPositionRow).Select(r=>r.PositionId).SequenceEqual(new long[]{12,11,21}),
            "Expected two selected systems in descending sale order, excluding hidden system.");
        var mounted=new ObservableCollection<Row>(original.Rows);
        var grid=new DataGrid {ItemsSource=mounted,IsReadOnly=true,AutoGenerateColumns=false};
        var selected=original.Rows.Single(r=>r.PositionId==11 && r.IsPositionRow);
        grid.SelectedItem=selected;
        var group=original.Rows.Single(r=>r.IsSystemHeader && r.SystemId==1);
        var total=original.Rows.Single(r=>r.IsTotalRow);
        var history=new Dictionary<Row,List<string>>(ReferenceEqualityComparer.Instance);
        foreach (var row in mounted)
        {
            history[row]=new();
            row.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(Row.ShownMoney)) history[row].Add(row.ShownMoney.Value.MSellText);};
        }
        var actual=new TextBlock();
        actual.SetBinding(TextBlock.TextProperty,new Binding("ShownMoney.Value.MSellText"){Source=total});
        var painted=new List<Row>();
        Dictionary<string,Row> Groups(EstimateView.SummaryProjection p)=>p.Rows
            .Where(r=>r.IsTotalRow || r.IsSystemHeader && r.MemberIds.Contains(11L)).ToDictionary(SummaryRowSequence.Identity);
        var first=Groups(Project(11m)); var second=Groups(Project(12m));
        int structure=0; mounted.CollectionChanged+=(_,_)=>structure++;
        bool Paint(Dictionary<string,Row>? p,bool current=true)=>EstimateView.PublishProjectedSummaryGroups(grid,painted,p,true,()=>current);
        Require(Paint(first) && actual.Text==Money.Format(116m) && Paint(second) && actual.Text==Money.Format(117m) &&
            Paint(second) && !Paint(first,false), "Wrong projected amount, repeated frame or stale frame ownership.");
        Require(history[group].SequenceEqual(new[]{Money.Format(111m),Money.Format(112m)}) &&
            history[total].SequenceEqual(new[]{Money.Format(116m),Money.Format(117m)}) &&
            history.Where(p=>!ReferenceEquals(p.Key,group)&&!ReferenceEquals(p.Key,total)).All(p=>p.Value.Count==0),
            "An unchanged or intermediate confirmed label was published.");
        Require(Paint(null) && ReferenceEquals(group.ShownMoney.Value,group) && ReferenceEquals(total.ShownMoney.Value,total)
            && actual.Text==Money.Format(115m) && painted.Count==0 && structure==0 &&
            ReferenceEquals(grid.ItemsSource,mounted) && ReferenceEquals(grid.SelectedItem,selected),
            "Removing a projected frame failed to restore the mounted original value/selection.");
        Console.WriteLine("SUMMARY_FILTERED_SORTED_LABELS accepted=2 affected_events=4 repeated=0 stale=0 restore_events=2 collection_changes=0");
    }
}

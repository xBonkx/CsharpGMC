using System.Collections;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.MaterialsRow;

namespace GmcSmeta.App.Checks;

internal static class MaterialsFlatAggregateChecks
{
    private sealed class CountedRows(IReadOnlyList<Row> rows) : IReadOnlyList<Row>
    {
        public int Visits { get; set; }
        public int Count => rows.Count;
        public Row this[int index] { get { Visits++; return rows[index]; } }
        public IEnumerator<Row> GetEnumerator()
        {
            for (int i = 0; i < Count; ++i) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal static void Run()
    {
        foreach (var size in new[]{2500, 10000}) Check(size);
    }

    private static void Check(int count)
    {
        static void Require(bool good, string why) { if (!good) throw new InvalidOperationException(why); }
        var roots = Enumerable.Range(1,count).Select(i => new CostMaterialsPosition(i, i%2+1, null,
            $"R{count-i:D5}", "m", 2m, 3.125m, i%7==0 ? null : 1.25m, i%11==0 ? 0m : null,
            "", "", "", i%13==0)).ToList();
        var child = roots[0] with {Id=count+1, ParentId=1, Plan=7m};
        var positions = CostRowPreview.OwnIndexedSnapshot(roots.Append(child).ToArray(), MaterialsProjection.PreviewRowId);
        var data = new CostMaterialsData([(1,"A",false,null),(2,"B",false,null)],positions,13m,5m,false);
        var labels = MaterialsProjection.SystemLabels(data.Systems);
        var sorted = new MaterialsOrder().Order(7, "kp", "name", roots, RowColorPalette.Colors);
        var built = new CountedRows(EstimateView.MaterialsBuildOrderedRows(sorted,labels,"kp",default));
        var counts = MaterialsTileTotals.CountSnapshot(positions);
        var publication = new EstimateView.MaterialsOrderedPublication(data,7,"kp","name",31,built,counts);
        var flat = publication.FlatRowsFor(data,7,"kp","name",31,counts);
        Require(ReferenceEquals(flat,built) && built.Count==count, "Missing exact ordered publication.");

        var a = roots[0]; var b = roots[^1];
        var price = a with {Price=7.235m}; var quantity = b with {Qty=5m};
        static EstimateView.MaterialMoneyBatch Draft(CostMaterialsPosition old,CostMaterialsPosition next) =>
            new(new Dictionary<long,CostMaterialsPosition>{{old.Id,old}},new Dictionary<long,CostMaterialsPosition>{{old.Id,next}});
        var drafts = new[]{ Draft(a,price), Draft(b,quantity) };
        EstimateView.MaterialAggregate? Project(IReadOnlyList<Row>? witness, IReadOnlyList<Row>? rows=null) =>
            EstimateView.ProjectMaterialsAggregate(data,"kp",rows??built,drafts,null,counts,default,flatRows:witness);
        var baseline = Project(null)!;
        var scanned = built.Visits; built.Visits=0;
        var after = Project(flat)!;
        var warmVisits = built.Visits;
        var native = MaterialsProjection.PreviewRows(data,new HashSet<long>{a.Id,b.Id},p=>p.Id==a.Id?price:quantity);
        var plan = MaterialsKpPatchPlan.TryCreate(data,native,2,"kp")!;
        var expected = MaterialsTileTotals.CountSnapshot(native.Positions).Total;
        Require(scanned==count && warmVisits==0 && plan.FinancialChanges.Count==2 &&
            CostRowPreview.TryGetChangedIndices(positions,native.Positions)?.Count==2 &&
            after.Tiles==expected && baseline.Tiles==expected && after.Headers.Count==0 && baseline.Headers.Count==0 &&
            MaterialsTileTotals.IncludeTransport(after.Tiles,13m,5m)==MaterialsTileTotals.IncludeTransport(expected,13m,5m),
            "Mixed price/quantity did not match the full totals or still visited the flat grid.");

        Require(publication.FlatRowsFor(data with {},7,"kp","name",31,counts) is null &&
            publication.FlatRowsFor(data,8,"kp","name",31,counts) is null &&
            publication.FlatRowsFor(data,7,"kp","name",32,counts) is null &&
            publication.FlatRowsFor(data,7,"kp","cost_up",31,counts) is null &&
            publication.FlatRowsFor(data,7,"sup","name",31,counts) is null &&
            publication.FlatRowsFor(data,7,"kp","name",31,MaterialsTileTotals.CountSnapshot(positions)) is null &&
            (publication with {Sort="kp"}).FlatRowsFor(data,7,"kp","kp",31,counts) is null,
            "Foreign or differently grouped totals acquired the flat shortcut.");
        // A replaced/partial view must still enumerate its displayed headers.
        var header = new Row{IsSystemHeader=true,SystemId=a.SystemId};
        Require(Project(flat,[header])?.Headers.ContainsKey(header)==true &&
            EstimateView.ProjectMaterialsAggregate(data,"kp",built,[Draft(a with {},price)],null,counts,default,flatRows:flat) is null,
            "Shortcut trusted a different hierarchy or stale before-row.");

        // Beyond the bounded decimal proof, fall back to the canonical native-order fold.
        built.Visits=0;
        var precise= a with {Price=3.123456789123m};
        var outside=EstimateView.ProjectMaterialsAggregate(data,"kp",built,[Draft(a,precise)],null,counts,default,flatRows:flat);
        var canonical=MaterialsTileTotals.CountSnapshot(MaterialsProjection.PreviewRows(data,new HashSet<long>{a.Id},_=>precise).Positions);
        Require(built.Visits==count && outside?.Tiles==canonical.Total, "Unproved precision did not take the original full pass.");
        Console.WriteLine($"MATERIALS_FLAT_MIXED roots={count} hidden_components=1 presentation_rows={scanned}->{warmVisits} native_delta_rows={plan.FinancialChanges.Count} exact_totals=true stale_and_partial_refused=true precision_fallback=true");
    }
}

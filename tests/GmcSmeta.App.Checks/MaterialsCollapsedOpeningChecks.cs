using System.Reflection;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

internal static class MaterialsCollapsedOpeningChecks
{
    internal static void Run()
    {
        var builder = typeof(EstimateView).GetMethod("MaterialsBuildKp", BindingFlags.Static | BindingFlags.NonPublic)!;
        CostMaterialsPosition Row(long id, long? parent = null, bool area = false) =>
            new(id, 1, parent, $"P{id}", "шт", 2m, 5m, 3m, null, "", "", "", false) { IsAreaSummary = area };
        var data = new CostMaterialsData([(1L, "A", false, null)], [
            Row(1, area: true), Row(2, 1), Row(3, 1), Row(4), Row(5, 4), Row(6, area: true), Row(7, 6), Row(8)
        ], 0m, null, false);
        List<EstimateView.MaterialsRow> Build(CostMaterialsData source, int limit,
            Action<IReadOnlyList<object>>? prefix, CancellationToken token = default) =>
            (List<EstimateView.MaterialsRow>)builder.Invoke(null, [source,
                source.Positions.Where(p => p.ParentId is null).ToList(), new Dictionary<long, string> { [1] = "A" },
                new Dictionary<long, (decimal, decimal, decimal, int, int)>(), token, prefix, limit])!;
        string Name(object row) => (string)row.GetType().GetProperty("Name")!.GetValue(row)!;
        var canonical = Build(data, 0, null);
        foreach (var limit in new[] { 4, 20 })
        {
            var calls = 0;
            var result = Build(data, limit, rows =>
            {
                calls++;
                var visible = canonical.Where(row => row.Parent?.IsExpanded != false)
                    .Take(limit).Select(row => row.Name);
                if (!rows.Select(Name).SequenceEqual(visible))
                    throw new InvalidOperationException("The Materials prefix omitted, reordered or exposed a collapsed row.");
            });
            if (calls != 1 || !result.Select(r => (r.PositionId, r.Parent?.PositionId, r.Num, r.CostText))
                .SequenceEqual(canonical.Select(r => (r.PositionId, r.Parent?.PositionId, r.Num, r.CostText))) ||
                result.Any(r => r.Parent is { } parent && !result.Contains(parent)))
                throw new InvalidOperationException("The completed Materials grid must preserve canonical rows and parent objects.");
        }

        // If a hidden row were formatted before the first screen, its quantity × price would
        // overflow before cancellation. The prefix is not an edit or a completed projection.
        var invalidHidden = data with { Positions = data.Positions.Select(p =>
            p.Id == 2 ? p with { Qty = decimal.MaxValue } : p).ToArray() };
        using var stop = new CancellationTokenSource();
        try { Build(invalidHidden, 4, _ => stop.Cancel(), stop.Token); }
        catch (TargetInvocationException e) when (e.InnerException is OperationCanceledException && stop.IsCancellationRequested)
        { return; }
        throw new InvalidOperationException("Cancellation after the Materials prefix must stop deferred formatting.");
    }
}

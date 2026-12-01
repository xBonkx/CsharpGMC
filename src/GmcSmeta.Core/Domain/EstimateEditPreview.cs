using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Pure display-only projection of an ordered series of cell edits.
/// The confirmed snapshot, its revision, and all SQL write guards remain authoritative.</summary>
public static class EstimateEditPreview
{
    public sealed record Edit(int PositionId, string Field, string Input);

    public static bool AffectsMoney(string field) =>
        field is not ("note" or "basis" or "purchase_price");

    public static EstimateDocument? TryCreate(EstimateDocument source, IReadOnlyList<Edit> edits)
    {
        if (source.RoundRows is not bool roundRows || source.MoneyFromStages ||
            edits.Count == 0 || edits.Count > 10_000 || source.Locked) return null;
        var positions = source.Rows.Where(r => !r.IsSystem).ToArray();
        var systems = source.Rows.Where(r => r.IsSystem).ToArray();
        if (positions.Length != source.Totals.Positions || positions.Length != source.Positions ||
            systems.Length != source.Systems ||
            positions.Select(r => r.Id).Distinct().Count() != positions.Length ||
            systems.Select(r => r.SystemId).Distinct().Count() != systems.Length) return null;
        var byId = positions.ToDictionary(r => r.Id);
        var systemIds = systems.Select(r => r.SystemId).ToHashSet();
        if (positions.Any(r => !systemIds.Contains(r.SystemId))) return null;

        try
        {
            // Do not predict a document whose confirmed amounts cannot be reproduced.
            var before = EstimateDeletePreview.Calculate(source, source.Rows, roundRows);
            if (before.Totals != source.Totals || before.Statistics != source.Statistics) return null;
            foreach (var edit in edits)
            {
                if (!byId.TryGetValue(edit.PositionId, out var row) ||
                    SqlServerDatabase.ValidateCellInput(edit.Field, edit.Input,
                        out _, out _, out var value) is not null) return null;
                if (!AffectsMoney(edit.Field)) continue;
                // Area summaries and component quantity can update a different
                // position in SQL. Name/unit edits can change area and work classification.
                if (row.IsAreaSummary || row.IsSub || row.ParentPositionId is not null ||
                    edit.Field is not ("qty" or "price" or "work_price") ||
                    (edit.Field == "qty" && positions.Any(r => r.ParentPositionId == row.Id && r.IsAreaSummary)))
                    return null;
                // SQL stores a float. Use the same round trip as the reader.
                var number = (decimal)(double)(value ?? 0m);
                row = edit.Field switch
                {
                    "qty" => row with { Qty = number },
                    "price" => row with { Price = number },
                    _ => row with { WorkPrice = number }
                };
                byId[row.Id] = row with { Amount = Money.Round2(row.Qty * row.Price) };
            }
            var projected = source.Rows.Select(r => r.IsSystem ? r : byId[r.Id]).ToArray();
            return EstimateDeletePreview.Calculate(source, projected, roundRows);
        }
        catch (OverflowException) { return null; }
    }
}

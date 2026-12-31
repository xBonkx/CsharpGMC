namespace GmcSmeta.Core.Db;

/// <summary>Projects already-read stage quantities and formulas without SQL or writes.
/// Stages retain their original ordering; a negative remainder is not clamped.
/// </summary>
internal sealed class StageDistributionProjection
{
    private readonly Dictionary<long, decimal>[] _quantities;
    private readonly Dictionary<long, string>[] _formulas;

    internal StageDistributionProjection(IReadOnlyList<SqlServerStages.StageInfo> stages,
        IReadOnlyList<Dictionary<long, decimal>> quantities,
        IReadOnlyDictionary<long, Dictionary<long, string>> formulas)
    {
        if (stages.Count != quantities.Count)
            throw new ArgumentException("Stage and quantity map counts differ.", nameof(quantities));
        _quantities = quantities.ToArray();
        _formulas = stages.Select(stage => formulas[stage.Id]).ToArray();
    }

    internal SqlServerStages.StageTableRow Project(long systemId, string systemName, long sourceId,
        string name, string unit, decimal quantity, decimal price)
    {
        var perStage = new decimal[_quantities.Length];
        var stageFormulas = new string[_quantities.Length];
        var taken = 0m;
        for (var i = 0; i < _quantities.Length; i++)
        {
            perStage[i] = _quantities[i].GetValueOrDefault(sourceId);
            taken += perStage[i];
            stageFormulas[i] = _formulas[i].GetValueOrDefault(sourceId, "");
        }
        return new SqlServerStages.StageTableRow(systemId, systemName, sourceId, name, unit,
            quantity, price, perStage, quantity - taken)
        {
            StageFormulas = stageFormulas
        };
    }

    // The linked-card handoff has already proved and removed the exact source
    // ID. Native distribution rows own arrays produced by Project. Compare
    // those rows without constructing a second projected row and two vectors.
    internal bool Matches(SqlServerStages.StageTableRow row, long systemId, string systemName,
        long sourceId, string name, string unit, decimal quantity, decimal price)
    {
        if (row.PerStage is not { } actualQuantities || row.StageFormulas is not string[] actualFormulas)
        {
            // Preserve the original SequenceEqual contract for any other list
            // representation (including null or custom enumerators).
            var expected = Project(systemId, systemName, sourceId, name, unit, quantity, price);
            return MatchesMetadata(row, expected.SystemId, expected.SystemName, expected.Name,
                expected.Unit, expected.Qty, expected.Price, expected.Rest) &&
                row.PerStage!.SequenceEqual(expected.PerStage) &&
                row.StageFormulas.SequenceEqual(expected.StageFormulas);
        }

        var taken = 0m;
        var valuesMatch = actualQuantities.Length == _quantities.Length &&
            actualFormulas.Length == _quantities.Length;
        for (var i = 0; i < _quantities.Length; i++)
        {
            var value = _quantities[i].GetValueOrDefault(sourceId);
            taken += value;
            var formula = _formulas[i].GetValueOrDefault(sourceId, "");
            if (valuesMatch && (actualQuantities[i] != value || actualFormulas[i] != formula))
                valuesMatch = false;
        }
        // Accumulate in the same stage order even after a mismatch. Preserve
        // the existing projection's overflow and remainder arithmetic.
        var rest = quantity - taken;
        return MatchesMetadata(row, systemId, systemName, name, unit, quantity, price, rest) && valuesMatch;
    }

    private static bool MatchesMetadata(SqlServerStages.StageTableRow row, long systemId,
        string systemName, string name, string unit, decimal quantity, decimal price, decimal rest) =>
        row.SystemId == systemId && row.SystemName == systemName && row.Name == name &&
        row.Unit == unit && row.Qty == quantity && row.Price == price && row.Rest == rest;
}

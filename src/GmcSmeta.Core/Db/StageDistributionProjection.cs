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
}

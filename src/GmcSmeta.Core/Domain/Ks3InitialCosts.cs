using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Missing work before the first recorded KS-3, on a NET basis.
/// The annual portion belongs to one calendar year. The inception amount
/// carries forward; the annual portion must not carry into another year.
/// No period amount, act quantity, VAT, or act number is rewritten.</summary>
public sealed record Ks3InitialCosts(int Year, decimal StartNet, decimal YearNet)
{
    private const decimal Maximum = 999_999_999_999.99m;

    public void Validate()
    {
        if (Year is < 1900 or > 9999 || StartNet < 0m || YearNet < 0m ||
            YearNet > StartNet || StartNet > Maximum ||
            decimal.Round(StartNet, 2) != StartNet || decimal.Round(YearNet, 2) != YearNet)
            throw new InvalidOperationException("Начальные стоимости должны быть неотрицательными, с точностью до копеек. Сумма за год не может превышать сумму с начала работ.");
    }

    public (decimal StartNet, decimal YearNet) ForDate(DateTime date) =>
        date.Year < Year ? (0m, 0m) : (StartNet, date.Year == Year ? YearNet : 0m);

    public static Ks3InitialCosts FromTargets(SqlServerKsContractScope.Scope scope,
        string firstKey, decimal targetStart, decimal targetYear)
    {
        if (scope.Opening is not null)
            throw new InvalidOperationException("У договора уже есть импортированный начальный остаток с НДС. Нельзя смешивать его с ручной корректировкой без НДС.");
        if (scope.Acts.Any(a => a.Signed))
            throw new InvalidOperationException("Корректировка затронет накопительные суммы подписанных КС. Сначала согласуйте изменение подписанных документов.");
        var first = KsWorkspaceProjection.Build(scope.Acts).FirstOrDefault();
        if (first is null || first.Key != firstKey)
            throw new InvalidOperationException("Первая КС-3 изменилась. Обновите список актов.");
        if (targetStart < 0m || targetYear < 0m || targetStart > Maximum || targetYear > Maximum ||
            decimal.Round(targetStart, 2) != targetStart || decimal.Round(targetYear, 2) != targetYear)
            throw new InvalidOperationException("Введите корректные суммы без НДС с точностью до копеек.");
        var baseline = KsGroupReport.Calculate(scope with { InitialCosts = null }, firstKey);
        var correction = new Ks3InitialCosts(baseline.Date.Year,
            targetStart - decimal.Round(baseline.SinceStartNet, 2),
            targetYear - decimal.Round(baseline.YearNet, 2));
        correction.Validate();
        return correction;
    }
}

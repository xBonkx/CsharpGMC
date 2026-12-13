namespace GmcSmeta.Core.Domain;

/// <summary>
/// Pure KS command preparation. SQL adapters must still independently validate
/// revision, exact document/position ownership, signatures and transaction scope.
/// Does not access connections, tables, files or the UI.
/// </summary>
public static class ActCommandPolicy
{
    private const decimal MaximumCharge = 1_000_000_000_000m;

    public static bool ValidCharges(decimal? smr, decimal transport, decimal pnr) =>
        !new decimal?[] { smr, transport, pnr }
            .Any(v => v is decimal amount && (amount < 0m || amount > MaximumCharge));

    public static bool ChargesMatchMode(string smrMode, decimal? smr) =>
        (smrMode == "pos") == (smr is null);

    // Direct charge edits share the ordinary UI/SQL rules. Manual section
    // allocations can only be changed through their own grouped writer.
    public static bool CanEditCharge(string charge, string smrMode, bool manualSections) => charge switch
    {
        "Smr" => smrMode != "pos" && !manualSections,
        "Transport" => !manualSections,
        "Pnr" => true,
        _ => false
    };

    public static string? BatchInputError(IReadOnlyList<(long PositionId, decimal Qty)>? changes,
        bool hasCharges)
    {
        if (changes is null || (changes.Count == 0 && !hasCharges))
            return "Нет строк для изменения.";
        if (changes.Any(c => c.PositionId <= 0 || c.Qty < 0m) ||
            changes.Select(c => c.PositionId).Distinct().Count() != changes.Count)
            return "Список объёмов содержит неверные или повторные позиции.";
        return null;
    }

    public static (string Number, DateTime Date, DateTime From, DateTime To) NormalizeDraftHeader(
        string? number, DateTime date, DateTime from, DateTime to,
        decimal smr, decimal transport, decimal pnr)
    {
        number = (number ?? "").Trim();
        if (number.Length is 0 or > 32)
            throw new ArgumentException("Укажите номер КС-2 (не более 32 символов).");
        if (date == default)
            throw new ArgumentException("Укажите дату акта.");
        date = date.Date;
        to = to.Date > date ? date : to.Date;
        from = from.Date > to ? to : from.Date;
        if (from == default || to == default)
            throw new ArgumentException("Укажите начало и конец периода.");
        if (!ValidCharges(smr, transport, pnr))
            throw new ArgumentOutOfRangeException("edit", "СМР, транспорт и ПНР должны быть неотрицательными.");
        return (number, date, from, to);
    }

    /// <summary>Preserves the edited row first, its literal formula even if it has no
    /// references, and the original topological order/tolerance of dependent updates.</summary>
    public static IReadOnlyList<(long PositionId, decimal Qty, string Formula, bool FromEdit)>
        PlanFormulaUpdates(IReadOnlyDictionary<long, (string QtyFormula, decimal Qty)> lines,
            IReadOnlySet<long> sources, long positionId, decimal qty, string formula)
    {
        var edits = new Dictionary<long, (decimal Qty, string Formula)>
        {
            [positionId] = (qty, formula),
        };
        var calculated = ActQuantityFormulas.Calculate(lines, edits, sources);
        var pending = new List<(long PositionId, decimal Qty, string Formula, bool FromEdit)>();
        pending.Add((positionId,
            calculated.TryGetValue(positionId, out var ownQty) ? ownQty : qty,
            formula, true));
        foreach (var (pid, newQty) in calculated)
        {
            if (pid == positionId) continue;
            var oldQty = lines.TryGetValue(pid, out var line) ? line.Qty : 0m;
            if (Math.Abs(newQty - oldQty) <= 0.000000000001m) continue;
            pending.Add((pid, newQty, lines.TryGetValue(pid, out var existing) ? existing.QtyFormula : "", false));
        }
        return pending;
    }
}

using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Session-local preview, never an authoritative SQL snapshot.
/// Uses the same formula plan, balance check and SQL quantity round trip as the writer.</summary>
public sealed class KsQuantityPreview
{
    private const decimal Eps = 0.000001m;
    private readonly SqlServerActs.ActSheetData _base;
    private readonly Dictionary<long, SqlServerActs.ActSheetRow> _rows;
    private readonly Dictionary<long, (string QtyFormula, decimal Qty)> _lines;
    private readonly HashSet<long> _sources;
    public KsQuantityPreview(SqlServerActs.ActSheetData sheet)
    {
        _base = sheet;
        _rows = sheet.Positions.ToDictionary(p => p.PositionId);
        _lines = sheet.Positions.Where(p => p.LineId.HasValue)
            .ToDictionary(p => p.PositionId, p => (p.LineFormula, p.LineQty));
        _sources = sheet.Positions.Where(p => !p.OutOfKp).Select(p => p.PositionId).ToHashSet();
    }

    public sealed record Plan(IReadOnlyList<SqlServerActs.ActSheetRow> Rows,
        IReadOnlyList<SqlServerActs.ActSheetRow> Over, bool RequiresLegacy);

    public Plan Prepare(long id, decimal quantity, string formula)
    {
        if (!_rows.TryGetValue(id, out var own))
            throw new InvalidOperationException("Позиция не найдена в текущем акте.");
        // A new or deleted extra changes the act's structural numbering.
        // An existing extra with a positive volume is safe to preview in place.
        if (own.OutOfKp && own.LineId is null) return new([], [], true);
        var changes = new List<SqlServerActs.ActSheetRow>();
        var over = new List<SqlServerActs.ActSheetRow>();
        foreach (var (pid, qty, expression, _) in ActCommandPolicy.PlanFormulaUpdates(
            _lines, _sources, id, quantity, formula))
        {
            if (!_rows.TryGetValue(pid, out var row))
                throw new InvalidOperationException("Позиция формулы не найдена.");
            if (qty < -Eps) throw new InvalidOperationException("Количество не может быть отрицательным.");
            // Deleting an extra may delete the underlying estimate position.
            if (row.OutOfKp && (row.LineId is null || qty <= Eps)) return new([], [], true);
            if (!row.OutOfKp && ActQuantityPolicy.ExceedsKp(qty, row.QtyByKp, row.ClosedByOthers, row.LineQty, Eps))
                over.Add(row);
            var exists = qty > Eps;
            changes.Add(row with
            {
                LineId = exists ? row.LineId ?? -1 : null,
                LineQty = exists ? Money.FromDouble((double)qty) : 0m,
                QtyByKp = row.OutOfKp ? Money.FromDouble((double)(row.ClosedByOthers + qty)) : row.QtyByKp,
                LineFormula = exists ? expression : "",
                LinePrice = exists ? row.LineId.HasValue ? row.LinePrice : row.Price : 0m,
                LineWorkPrice = exists ? row.LineId.HasValue ? row.LineWorkPrice : row.WorkPrice : 0m,
            });
        }
        return new(changes, over, false);
    }

    public void Apply(Plan plan)
    {
        if (plan.RequiresLegacy) throw new InvalidOperationException("Нужна отдельная запись.");
        foreach (var row in plan.Rows)
        {
            _rows[row.PositionId] = row;
            if (row.LineId.HasValue) _lines[row.PositionId] = (row.LineFormula, row.LineQty);
            else _lines.Remove(row.PositionId);
        }
    }

    /// <summary>Provisional amounts use the same financial policy as the SQL
    /// act list. Never publish this as a confirmed server result.</summary>
    public static KsFinancialPolicy.Amounts FinancialAmounts(SqlServerActs.ActSheetData sheet,
        SqlServerActs.ActDetails details, SqlServerActs.ActInfo current)
    {
        var lines = sheet.Positions.Where(p => p.LineId.HasValue).ToArray();
        var materials = KsFinancialPolicy.Materials(lines.Select(p => (p.LineQty, p.LinePrice)),
            current.RowsExact, current.RoundRows);
        var smr = details.SmrMode == "pos"
            ? Money.FromDouble(SqlServerDatabase.CalculateActWork(lines.OrderBy(p=>p.PositionId)
                .Select(p=>((double)p.LineQty,(double)p.LineWorkPrice))))
            : details.Smr;
        return KsFinancialPolicy.Calculate(materials, smr, details.Transport, details.Pnr,
            current.VatRate, current.VatOnTop, current.GrossAdjustmentCents,
            current.DiscountPercent, current.ManualTotalCents);
    }

    // Display only, based on the exact prepared values. No storage/history or printable act is changed.
    internal static KsFinancialPolicy.Amounts? PendingTotals(SqlServerActs.ActInfo act,SqlWritePreparedCommand write)
    {
        if(act.Signed) return null;
        var materials=act.Materials; var smr=act.Smr; var transport=act.Transport; var pnr=act.Pnr;
        var discount=act.DiscountPercent; var cents=act.ManualTotalCents;
        if(write.Adapter is SqlActQuantityCommand quantity)
        {
            if(quantity.PreviewMaterials(act) is not decimal changed) return null;
            materials=changed;
        }
        else if(write.Adapter is SqlActChargeCommand or SqlActAdjustmentCommand)
        {
            foreach(var change in write.Intent.Changes)
            {
                if(change.Target.Entity!=SqlWriteEntity.Act || change.Target.Id!=act.Id) return null;
                switch(change.Target.Field,change.Desired.Value)
                {
                    case ("smr_amount",double v): smr=Money.FromDouble(v); break;
                    case ("transport_amount",double v): transport=Money.FromDouble(v); break;
                    case ("pnr_amount",double v): pnr=Money.FromDouble(v); break;
                    case ("discount_percent",double v): discount=KsFinancialPolicy.NativeDecimal(v); break;
                    case ("manual_total_cents",long v): cents=v; break;
                    case ("discount_override",bool) or ("smr_by_system",bool) or ("section_amounts_json",string): break;
                    default: return null;
                }
            }
        }
        else return null;
        return KsFinancialPolicy.Calculate(materials,smr,transport,pnr,act.VatRate,act.VatOnTop,
            act.GrossAdjustmentCents,discount,cents);
    }

    public SqlServerActs.ActSheetData Snapshot() =>
        _base with { Positions = _base.Positions.Select(p => _rows[p.PositionId]).ToArray() };
}

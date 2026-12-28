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

    // A rounded SQL total cannot supply missing fractions. Exact-row drafts need every native line.
    internal static decimal? ReplaceMaterials(SqlServerActs.ActInfo act,IEnumerable<(double Qty,double Price)> before,
        IEnumerable<(double Qty,double Price)> after,bool fullGraph)
    {
        if(NativeSum(act,before) is not { } old || old.Count>act.Lines) return null;
        if(old.Count==act.Lines) return old.Total==act.Materials ? NativeSum(act,after)?.Total : null;
        if(fullGraph || act.RowsExact || NativeSum(act,after) is not { } next) return null;
        return act.Materials-old.Total+next.Total;
    }

    // The full aggregate and every subset must fit exactly at the shared decimal scale.
    // The paid-row menu can then subtract any individual native term, not its rounded display.
    private readonly record struct TermBound(decimal Largest,int Scale)
    {
        internal TermBound Include(decimal term)=>new(Math.Max(Largest,Math.Abs(term)),Math.Max(Scale,term.Scale));
        internal bool Fits(int count)
        {
            if(count<=1)return true;
            decimal limit=10000000000000000000000000000m/count;
            for(var i=0;i<Scale;i++)limit/=10m;
            return Largest<=limit;
        }
    }

    private static KsFinancialPolicy.MaterialAccumulator? NativeSum(SqlServerActs.ActInfo act,
        IEnumerable<(double Qty,double Price)> lines,Action<decimal>? captureTerm=null) => NativeSum(act,lines,out _,captureTerm);

    private static KsFinancialPolicy.MaterialAccumulator? NativeSum(SqlServerActs.ActInfo act,
        IEnumerable<(double Qty,double Price)> lines,out TermBound bound,Action<decimal>? captureTerm=null)
    {
        var sum=new KsFinancialPolicy.MaterialAccumulator(act.RowsExact,act.RoundRows);
        bound=default;
        foreach(var (qty,price) in lines)
        {
            var term=sum.AddTerm(KsFinancialPolicy.NativeDecimal(qty),KsFinancialPolicy.NativeDecimal(price));
            if(act.RowsExact || captureTerm is not null)bound=bound.Include(term);
            captureTerm?.Invoke(term);
        }
        return (act.RowsExact || captureTerm is not null) && !bound.Fits(sum.Count) ? null : sum;
    }

    internal static IReadOnlyDictionary<long,decimal>? PrivateRemovalMaterials(SqlServerActs.ActInfo act,
        IReadOnlyList<SqlActExtraCommand.Line> lines,CancellationToken token)
    {
        if(lines.Count!=act.Lines) return null;
        var terms=new List<decimal>(lines.Count);
        if(NativeSum(act,lines.Select(l=>{token.ThrowIfCancellationRequested(); return (l.Qty,l.Price);}),terms.Add)
            is not { } sum || sum.Total!=act.Materials) return null;
        var result=new Dictionary<long,decimal>(lines.Count);
        for(var i=0;i<lines.Count;i++)
            if(!result.TryAdd(lines[i].PositionId,sum.TotalWithout(terms[i]))) return null;
        return result;
    }

    // Exact row mode cannot subtract rounded displayed money. Prepare the
    // immutable native accumulator and each active term once on the owned
    // snapshot worker, using the existing sheet index and exact subset bound.
    private sealed record ExactMaterialTerms(SqlServerActs.ActInfo Act,KsFinancialPolicy.MaterialAccumulator Sum,
        TermBound Bound,IReadOnlyDictionary<long,decimal> Terms);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SqlServerActs.ActSheetData,ExactMaterialTerms> ExactTerms=new();

    internal static void PrepareExactMaterials(SqlServerActs.ActInfo act,SqlServerActs.ActSheetData sheet,CancellationToken token)
    {
        if(act.Signed || !act.RowsExact || sheet.NativeOwner!=(act.ContractId,act.Id) ||
            ExactTerms.TryGetValue(sheet,out _) || KsBatchSelection.PreparedRowsFor(sheet) is not {} rows)return;
        try
        {
            var active=new List<(long Position,double Qty,double Price)>(act.Lines);
            var ids=new HashSet<long>();
            foreach(var row in rows.Values)
            {
                token.ThrowIfCancellationRequested();
                if(row.LineId is not long id)continue;
                if(id<=0 || !ids.Add(id) || row.NativeLineBits is not {} bits)return;
                active.Add((row.PositionId,BitConverter.Int64BitsToDouble(bits.Qty),BitConverter.Int64BitsToDouble(bits.Price)));
            }
            if(active.Count!=act.Lines)return;
            var terms=new Dictionary<long,decimal>(active.Count);int i=0;
            if(NativeSum(act,active.Select(r=>{token.ThrowIfCancellationRequested();return (r.Qty,r.Price);}),
                out var bound,term=>terms.Add(active[i++].Position,term))
                is not {} sum || sum.Total!=act.Materials)return;
            token.ThrowIfCancellationRequested();
            ExactTerms.GetValue(sheet,_=>new(act,sum,bound,terms));
        }
        catch(Exception ex) when(ex is OverflowException or FormatException or ArgumentException)
        { /* Optional display acceleration; keep the existing full projection. */ }
    }

    internal static (decimal Materials,int Lines)? PreparedExactMaterials(SqlServerActs.ActInfo act,SqlServerActs.ActSheetData sheet,
        IReadOnlyList<(SqlWritePreparedCommand Command,SqlWriteTarget Target)> quantities,
        IReadOnlyDictionary<long,SqlActQuantityCommand.Original> originals)
    {
        if(!ExactTerms.TryGetValue(sheet,out var prepared) || !ReferenceEquals(prepared.Act,act) ||
            sheet.NativeOwner!=(act.ContractId,act.Id) || quantities.Count>SqlWriteQueueMode.MaxPendingCommands ||
            KsBatchSelection.PreparedRowsFor(sheet) is not {} rows)return null;
        try
        {
            decimal delta=0m; int lines=prepared.Sum.Count;
            var bound=prepared.Bound;var seen=new HashSet<long>();
            foreach(var (write,target) in quantities)
            {
                if(write.Adapter is not SqlActQuantityCommand {RequiresTerminalGraph:false} command ||
                    command.ReceiptPositionOwners.Take(2).ToArray() is not [var owner] || !seen.Add(owner.PositionId) ||
                    !rows.TryGetValue(owner.PositionId,out var row) || row.OutOfKp || row.SystemId!=owner.SystemId ||
                    !originals.TryGetValue(owner.PositionId,out var basis) || basis.Rows is not [var native] ||
                    basis.Header.ActId!=act.Id || basis.Header.Identity.ContractId!=act.ContractId ||
                    native.Target!=target ||
                    PreparedOrdinaryCells(write,originals) is not {Count:1} rates || !rates.TryGetValue(owner.PositionId,out var next))
                    return null;
                var slot=SqlWriteReceipt.FindTarget(write.Intent,target);
                if(slot<0)return null;
                if(native.Quantity.Value is double old)
                {
                    if(row.LineId is not long id || row.NativeLineBits is not {} bits ||
                        (native.HistoricalPrice??native.Price.Value as double?) is not double oldPrice ||
                        (native.HistoricalWorkPrice??native.WorkPrice.Value as double?) is not double oldWorkPrice ||
                        !row.MatchesNativeActLine(new(id,row.PositionId,old,native.Formula,oldPrice,oldWorkPrice)) ||
                        !prepared.Terms.TryGetValue(row.PositionId,out var term))return null;
                    delta+=term;lines--;
                    if(write.Intent.Changes[slot].Desired.Value is not null &&
                        bits.Price!=BitConverter.DoubleToInt64Bits(next.Price))return null;
                }
                else if(native.Quantity.Value is not null || row.LineId.HasValue || prepared.Terms.ContainsKey(row.PositionId))return null;
                if(write.Intent.Changes[slot].Desired.Value is not null)
                {
                    var term=KsFinancialPolicy.MaterialRowAmount(KsFinancialPolicy.NativeDecimal(next.Qty),
                        KsFinancialPolicy.NativeDecimal(next.Price),act.RowsExact,act.RoundRows);
                    bound=bound.Include(term);delta-=term;lines++;
                }
            }
            // Every intermediate subset (old native sum plus up to two
            // terms per edit) must be exactly representable at common scale.
            if(!bound.Fits(checked(prepared.Sum.Count+2*quantities.Count)))return null;
            return (prepared.Sum.TotalWithout(delta),lines);
        }
        catch(Exception ex) when(ex is OverflowException or FormatException or ArgumentException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {return null;}
    }

    // The existing writer supplies the exact ordinary receipt rates once,
    // including preserved historical prices. Never decode a displayed string.
    internal static IReadOnlyDictionary<long,(double Qty,double Price)> PreparedOrdinaryCells(SqlWritePreparedCommand write,
        IReadOnlyDictionary<long,SqlActQuantityCommand.Original> originals)
    {
        var result=new Dictionary<long,(double Qty,double Price)>();
        if(write.Adapter is not SqlActQuantityCommand command || !ReferenceEquals(command.Intent,write.Intent))return result;
        var owners=command.ReceiptPositionOwners.ToDictionary(r=>r.PositionId,r=>r.SystemId);
        foreach(var rate in command.ReceiptOrdinaryRates())
        {
            if(!originals.TryGetValue(rate.PositionId,out var own) || own.Rows is not [var row] || row.PositionId!=rate.PositionId ||
                own.Header.ActId!=row.ActId || own.Header.Identity.Epoch!=write.Intent.ProtocolEpoch ||
                !owners.TryGetValue(row.PositionId,out var system) || system!=row.SystemId)continue;
            var index=SqlWriteReceipt.FindTarget(write.Intent,row.Target);
            if(index<0)continue;
            var change=write.Intent.Changes[index];
            if(!change.Expected.Equals(row.Quantity) || change.Expected.Equals(change.Desired))continue;
            if(change.Desired.Value is null) { result.Add(row.PositionId,(0d,0d));continue; }
            if(change.Desired.Value is double qty && rate.Price?.Value is double price && double.IsFinite(qty) && double.IsFinite(price))
                result.Add(row.PositionId,(qty,price));
        }
        return result;
    }

    // Existing saved extra only. A generated line/clone is never keyed by a guessed ID.
    internal static (double Qty,double Price)? PreparedExtraCell(SqlServerActs.ActInfo act,
        SqlServerActs.ActSheetRow row,SqlWritePreparedCommand write)
    {
        if(act.Signed || write.Adapter is not (SqlActQuantityCommand or SqlActExtraCommand) ||
            row is not {OutOfKp:true,LineId:long id,NativeLineBits:{ } bits} ||
            !write.DomainScope.TryGetMode(new(SqlWriteEntity.Act,act.Id,SqlWriteScopeRole.State),out _) ||
            !write.DomainScope.TryGetMode(new(SqlWriteEntity.Contract,act.ContractId,SqlWriteScopeRole.State),out _))
            return null;
        SqlWriteChange? Field(string key)
        {
            var i=SqlWriteReceipt.FindTarget(write.Intent,new(SqlWriteEntity.ActLine,id,key));
            return i<0 ? null : write.Intent.Changes[i];
        }
        // Shared-row renames can create a private identity; wait for its receipt.
        if(Field("extra_clone") is not null || Field("position_id") is not null) return null;
        if(Field("extra_exists")?.Desired.Value is false || Field("line_exists")?.Desired.Value is false) return (0d,0d);
        var qty=Field("qty"); var price=Field("price");
        if(qty is null && price is null) return null;
        static bool Matches(SqlWriteChange? c,long old)=>c is null ||
            c.Expected.Value is double previous && BitConverter.DoubleToInt64Bits(previous)==old && c.Desired.Value is double;
        if(!Matches(qty,bits.Qty) || !Matches(price,bits.Price)) return null;
        return (qty?.Desired.Value as double? ?? BitConverter.Int64BitsToDouble(bits.Qty),
            price?.Desired.Value as double? ?? BitConverter.Int64BitsToDouble(bits.Price));
    }

    // Display only, based on the exact prepared values. No storage/history or printable act is changed.
    internal static KsFinancialPolicy.Amounts? PendingTotals(SqlServerActs.ActInfo act,SqlWritePreparedCommand write,
        SqlServerActs.ActSheetData? sheet=null)
    {
        if(act.Signed) return null;
        var materials=act.Materials; var smr=act.Smr; var transport=act.Transport; var pnr=act.Pnr;
        var discount=act.DiscountPercent; var cents=act.ManualTotalCents;
        if(write.Adapter is SqlActQuantityCommand or SqlActExtraCommand)
        {
            var projected=write.Adapter is SqlActQuantityCommand quantity
                ? quantity.PreviewMaterials(act,sheet) : ((SqlActExtraCommand)write.Adapter).PreviewMaterials(act);
            if(projected is not decimal changed) return null;
            materials=changed;
            decimal PreparedCharge(string field,decimal current)
            {
                var index=SqlWriteReceipt.FindTarget(write.Intent,new(SqlWriteEntity.Act,act.Id,field));
                return index<0 ? current : Money.FromDouble((double)write.Intent.Changes[index].Desired.Value!);
            }
            smr=PreparedCharge("smr_amount",smr); transport=PreparedCharge("transport_amount",transport);
            pnr=PreparedCharge("pnr_amount",pnr);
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

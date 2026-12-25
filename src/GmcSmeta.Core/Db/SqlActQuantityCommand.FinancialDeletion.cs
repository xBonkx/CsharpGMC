using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlActQuantityCommand
{
    // One financial witness for the existing complete formula writer.
    // The graph owns all line/position DML; the same financial projector
    // used for explicit deletion proves its whole changed legal postimage.
    private sealed record NativeFinancialRows(SqlActExtraCommand.Line[] Lines,
        SqlActExtraCommand.AllocationOwner[] Owners,IReadOnlySet<long> Systems)
    {
        internal bool Same(NativeFinancialRows other) =>
            Lines.Length==other.Lines.Length && Lines.Zip(other.Lines).All(p=>p.First==p.Second &&
                SameNativeAmount(p.First.Qty,p.Second.Qty) && SameNativeAmount(p.First.Price,p.Second.Price) &&
                SameNativeAmount(p.First.WorkPrice,p.Second.WorkPrice)) &&
            Owners.SequenceEqual(other.Owners) && Systems.SetEquals(other.Systems);
        internal IEnumerable<(double Qty,double Price)> Materials => Lines.Select(l=>(l.Qty,l.Price));
    }

    private sealed record FinancialDeletion(SqlActExtraCommand.PayableLegalProof Legal,NativeFinancialRows Before,
        NativeFinancialRows After,SqlServerActs.ActInfo Expected,KsFinancialPolicy.Amounts Money,KsActAllocation.SectionAmounts Shares)
    {
        internal void RequireBefore(Original current,Original displayed)
        {
            if(!Legal.Matches(current.StructuralLegal) || !Before.Same(FinancialRows(current)) ||
                !current.Header.UnselectedAmounts.SequenceEqual(displayed.Header.UnselectedAmounts) ||
                !current.Header.Value.Equals(displayed.Header.Value))
                throw new SqlWriteDependencyException("Изменился исходный финансовый состав удаления доппозиции.");
        }

        internal void RequireAfter(Original current,SqlActExtraCommand.PayableLegalProof legal)
        {
            var actual=FinancialRows(current);
            if(!After.Same(actual) || !Legal.MatchesAfter(legal,Legal.Basis,Expected) ||
                ResolveShares(current.Header.Identity,actual,legal.Basis) is not { } shares ||
                !SameShares(Shares,shares))
                throw new InvalidDataException("Пересчёт удаления изменил финансовый состав или разбивку КС-2.");
        }
    }

    internal KsFinancialPolicy.Amounts? FinancialDeletionPreview(SqlServerActs.ActInfo displayed) =>
        financialDeletion is { } deletion && deletion.Legal.MatchesBasis(displayed) ? deletion.Money : null;

    internal bool MatchesFinancialDeletionAfter(SqlServerActs.ActInfo? act,SqlServerActs.ActSheetData? sheet)
    {
        if(financialDeletion is not { } deletion) return true;
        if(act!=deletion.Expected || sheet?.NativeOwner!=(deletion.Expected.ContractId,deletion.Expected.Id) ||
            !deletion.After.Systems.SetEquals(sheet.Systems.Select(s=>s.SystemId))) return false;
        var native=sheet.Positions.Where(p=>p.LineId.HasValue).ToDictionary(p=>p.PositionId);
        return native.Count==deletion.After.Lines.Length && deletion.After.Lines.Zip(deletion.After.Owners).All(p=>
            native.TryGetValue(p.First.PositionId,out var row) && row.SystemId==p.Second.SystemId && row.MatchesNativeActLine(p.First));
    }

    private static Original CaptureStructuralLegal(SqlConnection conn,SqlTransaction tx,Original graph,
        CancellationToken token,SqlKsReadModel? readModel=null)
    {
        if(!graph.HasManualFinancialSettings || graph.LinkedExtraEvidence?.SectionRows is not {Count:>0} ||
            graph.StructuralLegal is not null) return graph;
        try { return graph with {StructuralLegal=SqlActExtraCommand.ReadPayableLegal(conn,tx,graph.Header,token,readModel)}; }
        catch(SqlWriteDependencyException) { return graph; } // ordinary nonstructural inputs retain their original admission
    }

    private static NativeFinancialRows FinancialRows(Original graph,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue>? desired=null,SqlActExtraCommand.FormulaDeletionPlan? plan=null)
    {
        var sections=graph.LinkedExtraEvidence?.SectionRows ??
            throw new SqlWriteDependencyException("Нет полного исходного порядка разделов КС.");
        var orders=sections.ToDictionary(s=>s.Id,s=>s.Order ??
            throw new SqlWriteDependencyException("Нет исходного порядка раздела КС."));
        var lines=new List<(SqlActExtraCommand.Line Line,SqlActExtraCommand.AllocationOwner Owner)>();
        void Add(SqlActExtraCommand.Line line,long system)
        {
            if(!orders.TryGetValue(system,out var order))
                throw new SqlWriteDependencyException("Нет исходного раздела строки КС.");
            lines.Add((line,new(line.PositionId,system,order)));
        }
        foreach(var row in graph.Rows)
        {
            if((desired is null ? row.Quantity : desired[row.Target]).Value is not double qty) continue;
            // A structural clear never needs a newly generated ordinary line.
            // Its unallocated/rounding order cannot be inferred before SQL.
            if(graph.OrdinaryReadbackLineIds?.TryGetValue(row.PositionId,out var id)!=true || id<=0)
                throw new SqlWriteDependencyException("Нет исходного ID строки при удалении доппозиции.");
            var rates=desired is null ? (SqlWriteValue.From(row.HistoricalPrice??(double)row.Price.Value!),
                SqlWriteValue.From(row.HistoricalWorkPrice??(double)row.WorkPrice.Value!)) : row.ReceiptRates(desired);
            Add(new(id,row.PositionId,qty,desired is null ? row.Formula : (string)desired[row.FormulaTarget].Value!,
                (double)rates.Item1!.Value!,(double)rates.Item2!.Value!),row.SystemId);
        }
        foreach(var extra in graph.FixedExtras)
        {
            var line=plan is null ? extra.NativeLine : plan.ExpectedLine(extra.NativeLine);
            if(line is null) continue;
            if(graph.ExtraReadbackOwners?.TryGetValue(line.PositionId,out var owner)!=true)
                throw new SqlWriteDependencyException("Нет исходного владельца доппозиции.");
            Add(line,owner.SystemId);
        }
        var sorted=lines.OrderBy(x=>x.Line.PositionId).ToArray();
        if(sorted.Select(x=>x.Line.Id).Distinct().Count()!=sorted.Length ||
            sorted.Select(x=>x.Line.PositionId).Distinct().Count()!=sorted.Length)
            throw new SqlWriteDependencyException("Неоднозначный исходный состав строк КС.");
        return new(sorted.Select(x=>x.Line).ToArray(),sorted.Select(x=>x.Owner).ToArray(),orders.Keys.ToHashSet());
    }

    private static KsActAllocation.SectionAmounts? ResolveShares(SqlActChargeOriginal.Scope header,
        NativeFinancialRows rows,SqlServerActs.ActInfo act) =>
        !act.SmrBySystem && act.SectionAmountsJson.Length==0
            ? KsActAllocation.Resolve([],rows.Systems,act.Smr,act.Transport,false,false,"")
            : SqlActExtraCommand.ExactPayableAllocation(header,rows.Systems,act.Smr,act.Transport)
                ? SqlActExtraCommand.ResolvePayableShares(rows.Lines,rows.Owners,rows.Systems,act,null,header.SmrMode=="pos")
                : null;

    private static bool SameShares(KsActAllocation.SectionAmounts left,KsActAllocation.SectionAmounts right) =>
        left.Smr.OrderBy(p=>p.Key).SequenceEqual(right.Smr.OrderBy(p=>p.Key)) &&
        left.Transport.OrderBy(p=>p.Key).SequenceEqual(right.Transport.OrderBy(p=>p.Key));

    private static FinancialDeletion PrepareFinancialDeletion(Original graph,SqlActExtraCommand.FormulaDeletionPlan plan,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> desired)
    {
        var legal=graph.StructuralLegal ??
            throw new SqlWriteDependencyException("Нет исходного юридического финансового состава удаления КС-2.");
        var act=legal.Basis;
        var header=graph.Header;
        var before=FinancialRows(graph);
        var after=FinancialRows(graph,desired,plan);
        decimal Charge(double native) => act.SmrBySystem || act.SectionAmountsJson.Length!=0
            ? KsFinancialPolicy.NativeDecimal(native) : Money.FromDouble(native);
        if(act.Signed || act.Id!=header.ActId || act.ContractId!=header.Identity.ContractId ||
            act.ManualTotalCents!=header.Identity.ManualTotalCents || act.SectionAmountsJson!=header.Identity.SectionJson ||
            act.SmrBySystem!=header.Identity.SmrBySystem || act.Lines!=before.Lines.Length ||
            header.UnselectedAmounts is not [var transport,var smr] ||
            header.Value.Value is not double pnr || transport.Value is not double nativeTransport || smr.Value is not double nativeSmr ||
            act.Pnr!=Money.FromDouble(pnr) || act.Transport!=Charge(nativeTransport) ||
            act.Smr!=Charge(nativeSmr) ||
            ResolveShares(header.Identity,before,act) is null ||
            KsQuantityPreview.ReplaceMaterials(act,before.Materials,after.Materials,true) is not decimal materials)
            throw new SqlWriteDependencyException("Не подтверждены исходные суммы и распределение удаления КС-2.");
        var nextSmr=header.Identity.SmrMode=="pos"
            ? Charge((double)desired[graph.SmrTarget].Value!) : act.Smr;
        var money=KsFinancialPolicy.Calculate(materials,nextSmr,act.Transport,act.Pnr,act.VatRate,act.VatOnTop,
            act.GrossAdjustmentCents,act.DiscountPercent,act.ManualTotalCents);
        var projected=SqlActExtraCommand.PayableLegalProof.FinancialPostimage(act,after.Lines.Length,money);
        if(act.ManualTotalCents>=0 && projected.Total!=act.Total ||
            !legal.CanProject(act,projected) || ResolveShares(header.Identity,after,projected) is not { } shares)
            throw new SqlWriteDependencyException("Не подтверждён финансовый итог или подписанная история после удаления КС-2.");
        return new(legal,before,after,projected,money,shares);
    }

    private static SqlWriteExpectation StructuralLegalExpectation(Original graph)=>
        new(new(SqlWriteEntity.Act,graph.Header.ActId,"quantity_extra_financial_legal"),
            SqlWriteValue.From(SqlActSignatureCommand.Digest(new {
                Legal=graph.StructuralLegal?.Digest ??
                    throw new SqlWriteDependencyException("Нет подтверждённого финансового состава удаления КС-2."),
                graph.Header.Value,graph.Header.UnselectedAmounts,graph.OrdinaryReadbackLineIds,graph.ExtraReadbackOwners})));
}

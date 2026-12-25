using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlActExtraCommand
{
    internal sealed record AllocationOwner(long PositionId,long SystemId,int Order);

    // Explicit transport/non-positional SMR remains fixed; positional SMR
    // uses existing work operands instead of an editable SMR map.
    // The usual resolver owns the unallocated bucket and reporting semantics;
    // a foreign section, sub-kopeck or over-assigned amount cannot be hidden
    // by filtering/re-rounding that map. The original JSON stays untouched.
    internal static bool ExactPayableAllocation(SqlActChargeOriginal.Scope header,IReadOnlySet<long>? systems,
        decimal smr,decimal transport) =>
        ExactPayableAllocation(header.SectionJson,header.SmrBySystem,header.SmrMode=="pos",systems,smr,transport);

    internal static bool ExactPayableAllocation(string sectionJson,bool bySystem,bool positional,IReadOnlySet<long>? systems,
        decimal smr,decimal transport)
    {
        if(sectionJson.Length==0) return !bySystem || systems is {Count:>0};
        if(systems is not {Count:>0}) return false;
        KsActAllocation.SectionAmounts manual;
        try { manual=KsActAllocation.ReadManual(sectionJson,exact:true)!; }
        catch(Exception ex) when(ex is FormatException or System.Text.Json.JsonException or InvalidOperationException or OverflowException)
        { return false; }
        bool ValidMap(IReadOnlyDictionary<long,decimal> map,decimal total)=>map.All(x=>
            (x.Key==0 || systems.Contains(x.Key)) && x.Value==Money.Round2(x.Value)) && map.Values.Sum()<=total;
        if(!ValidMap(manual.Smr,smr) || !ValidMap(manual.Transport,transport) ||
            (positional && manual.Smr.Count!=0 || !bySystem && manual.Smr.Keys.Any(id=>id!=0))) return false;
        // The complete positional operands are checked separately below.
        var resolved=KsActAllocation.ResolveParsed([],systems,smr,transport,positional,bySystem,manual,false);
        return resolved.Smr.Values.Sum()==smr && resolved.Transport.Values.Sum()==transport;
    }

    // In a legacy proportional split the last system receives the cent residue.
    // The print package walks section order and six-decimal grid operands;
    // the section-budget editor walks act-line IDs and native SQL operands.
    // Read each native row only once. Never choose a different last system
    // or repair a different split as a side effect of deleting an extra.
    internal static bool AgreeOnAutomaticShares(IReadOnlyList<Line> lines,IReadOnlyList<AllocationOwner>? owners,
        IReadOnlySet<long>? systems,SqlServerActs.ActInfo act,long? removed,bool positional=false)
    {
        if(!positional && (!act.SmrBySystem || act.SectionAmountsJson.Length!=0) ||
            positional && !act.SmrBySystem && act.SectionAmountsJson.Length==0) return owners is null;
        return ResolvePayableShares(lines,owners,systems,act,removed,positional) is not null;
    }

    internal static KsActAllocation.SectionAmounts? ResolvePayableShares(IReadOnlyList<Line> lines,
        IReadOnlyList<AllocationOwner>? owners,IReadOnlySet<long>? systems,SqlServerActs.ActInfo act,
        long? removed,bool positional)
    {
        if(owners is null || systems is not {Count:>0} || owners.Count!=lines.Count ||
            !owners.Select(o=>o.PositionId).SequenceEqual(lines.Select(l=>l.PositionId)) ||
            owners.Any(o=>!systems.Contains(o.SystemId))) return null;
        try
        {
            var active=lines.Zip(owners).Where(p=>p.First.PositionId!=removed).ToArray();
            KsActAllocation.Line Operand((Line First,AllocationOwner Second) p,Func<double,decimal> read)=>
                new(p.Second.SystemId,read(p.First.Qty),read(p.First.Price),read(p.First.WorkPrice));
            var print=active.OrderBy(p=>p.Second.Order).ThenBy(p=>p.Second.SystemId)
                .Select(p=>Operand(p,Money.FromDouble)).ToArray();
            var budgets=active.OrderBy(p=>p.First.Id).Select(p=>Operand(p,KsFinancialPolicy.NativeDecimal)).ToArray();
            var printed=KsActAllocation.Resolve(print,systems,act.Smr,act.Transport,positional,act.SmrBySystem,act.SectionAmountsJson,act.RoundRows);
            var editor=KsActAllocation.Resolve(budgets,systems,act.Smr,act.Transport,positional,act.SmrBySystem,act.SectionAmountsJson,act.RoundRows);
            return printed.Smr.Values.Sum()==act.Smr && printed.Transport.Values.Sum()==act.Transport &&
                printed.Smr.Count==editor.Smr.Count && printed.Smr.All(p=>
                    editor.Smr.TryGetValue(p.Key,out var value) && value==p.Value) &&
                printed.Transport.Count==editor.Transport.Count && printed.Transport.All(p=>
                    editor.Transport.TryGetValue(p.Key,out var value) && value==p.Value) ? printed : null;
        }
        catch(Exception ex) when(ex is OverflowException or FormatException or ArgumentOutOfRangeException)
        { return null; }
    }
}

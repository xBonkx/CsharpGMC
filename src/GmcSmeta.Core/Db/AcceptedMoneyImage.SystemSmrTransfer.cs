using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial record AcceptedMoneyImage
{
    internal SqlWritePreparedCommand? SystemTransferWriter { get; private init; }

    // Only the ordinary, already-in-systems-mode snapshot carries native section
    // amounts for *every* system, including systems absent from the transfer.
    // A transfer estimate is display-only, never an editor baseline or receipt.
    internal static AcceptedMoneyImage? FromSystemTransfer(EstimateDocument basis,
        SqlSystemSmrTransferOriginal source,SqlWritePreparedCommand writer,CancellationToken token)
    {
        if (!source.OrdinarySystemsAggregate || basis.SmrMode!="systems" || basis.ContractId!=source.ContractId ||
            basis.Totals.Id!=basis.ContractId || basis.Totals.Kind!="kp" || basis.Locked || basis.MoneyFromStages ||
            basis.NativeSectionOrders is not {} orders || basis.NativeSectionSources is not {} sources ||
            orders.Count!=basis.Systems || sources.Count!=orders.Count || basis.Statistics!=EstimateReader.Statistics(basis.Totals) ||
            writer.Adapter is not SqlSystemSmrTransferCommand {DirectSystemId:null} command ||
            !ReferenceEquals(command.Intent,writer.Intent) || writer.Intent.AtomicGroupId is null ||
            writer.Intent.ProtocolEpoch!=source.ProtocolEpoch || writer.Intent.Kind!=SqlSystemSmrTransferCommand.FixtureKind ||
            writer.Intent.Changes.Count!=source.Entries.Count+1) return null;
        var mode=new SqlWriteTarget(SqlWriteEntity.Contract,basis.ContractId,"smr_mode");
        var changes=writer.Intent.Changes.ToDictionary(c=>c.Target);
        if (!changes.Remove(mode,out var head) || !head.Expected.MatchesNative("systems") || !head.Desired.Equals(head.Expected)) return null;
        var edits=new Dictionary<long,(decimal Old,decimal Next)>();
        foreach(var entry in source.Entries)
        {
            token.ThrowIfCancellationRequested();
            if(!changes.Remove(new(SqlWriteEntity.System,entry.Id,"smr_amount"),out var edit) ||
                !entry.Original.Equals(edit.Expected) || !edit.Desired.MatchesNative((double)entry.Amount) ||
                !Decode(edit.Expected,out var old) || !Decode(edit.Desired,out var next) ||
                !edits.TryAdd(entry.Id,(old??0m,next??0m))) return null;
        }
        if(changes.Count!=0 || !edits.Values.Any(e=>e.Old!=e.Next))return null;
        var tree=new Dictionary<long,(string Name,int? Parent)>();
        var sectionAmounts=new Dictionary<int,(decimal Old,decimal Next)>();
        var children=new Dictionary<int,(decimal Old,decimal Next)>();
        decimal originalTotal=0m,nextTotal=0m;
        foreach(var row in basis.Rows)
        {
            token.ThrowIfCancellationRequested();
            if(!row.IsSystem)continue;
            if(row.SystemId<=0 || !orders.ContainsKey(row.SystemId) || !sources.TryGetValue(row.SystemId,out var stage) ||
                stage is not null || row.SystemSmrBasis is not {} fact || fact.Parent!=row.ParentSystemId ||
                !tree.TryAdd(row.SystemId,(row.Name,row.ParentSystemId)))return null;
            decimal amount=fact.Amount;
            if(edits.Remove(row.SystemId,out var change))
            {
                if(change.Old!=amount)return null;
                amount=change.Next;
            }
            sectionAmounts.Add(row.SystemId,(fact.Amount,amount));
            originalTotal+=fact.Amount; nextTotal+=amount;
            if(row.ParentSystemId is {} p)
            {
                var old=children.GetValueOrDefault(p);children[p]=(old.Old+fact.Amount,old.Next+amount);
            }
        }
        if(edits.Count!=0 || tree.Count!=orders.Count ||
            tree.Values.Any(r=>r.Parent is {} p && (!tree.TryGetValue(p,out var parent) || parent.Parent is not null)) ||
            basis.Totals.Smr!=Totals.SmrForMode("systems",0m,0m,originalTotal,0m,0m) ||
            Totals.WithClientArticles(basis.Totals,basis.VatTop,basis.Totals.Transport,basis.Totals.Pnr)!=basis.Totals) return null;
        var totals=Totals.WithClientArticles(basis.Totals with {Smr=Totals.SmrForMode("systems",0m,0m,nextTotal,0m,0m)},
            basis.VatTop,basis.Totals.Transport,basis.Totals.Pnr);
        var rows=basis.Rows.ToArray();var sections=new List<(EstimateRow,EstimateRow)>();
        for(int i=0;i<rows.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            if(rows[i] is not {IsSystem:true} row)continue;
            var amounts=sectionAmounts[row.SystemId]; bool has=children.TryGetValue(row.SystemId,out var group);
            if(row.Note!=EstimateReader.SystemSmrNote(amounts.Old,has?group.Old:null))return null;
            var note=EstimateReader.SystemSmrNote(amounts.Next,has?group.Next:null);
            if(amounts.Old==amounts.Next && row.Note==note)continue;
            rows[i]=row with {SystemSmrBasis=(amounts.Next,row.ParentSystemId),Note=note};sections.Add((row,rows[i]));
        }
        var image=basis with {Rows=rows,Totals=totals,Statistics=EstimateReader.Statistics(totals)};
        // No position changed. The normal Summary projection checks the complete
        // section tree, retains the retail rows and rebuilds only its contract amounts.
        return new(basis,image,new Dictionary<long,(EstimateRow,EstimateRow)>(),sections,[]){
            SystemTransferWriter=writer,SmrSections=tree };
    }
}

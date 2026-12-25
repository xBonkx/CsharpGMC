using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlStageTargetCommand
{
    // The full client amount differs from a stage's contribution to its
    // parent. Keep both; in particular VAT/discount and half-kopeck SMR
    // rounding must not be inherited from the allocation share calculator.
    internal sealed record ClientMoney(ContractTotals Totals,string Mode,bool VatTop,
        TagRules.FormEvidence? Rules,SqlWriteValue Vat,SqlWriteValue Discount);
    internal sealed record ClientMoneyPair(ClientMoney Stage,ClientMoney Parent);

    private static ClientMoneyPair? ReadCanonicalClientAmounts(SqlConnection conn,SqlTransaction tx,
        long fullId,long stageId,CancellationToken token)
    {
        // The existing canonical KP/Totals model addresses Int32 documents.
        // Do not change the separate native stage-writer admission for larger IDs.
        if(fullId is <=0 or >int.MaxValue || stageId is <=0 or >int.MaxValue) return null;
        var terms=new Dictionary<int,(SqlWriteValue Vat,SqlWriteValue Discount)>();
        var modes=new Dictionary<int,string>();
        static SqlWriteValue Native(object? raw)=>SqlWriteValue.From(raw is DBNull?null:raw);
        var read=Totals.ReadSqlBatch(conn,new ContractReadScope([(int)fullId,(int)stageId]),out var rules,
            rehearsalSchema:32,token:token,transaction:tx,
            observedTerms:(id,vat,discount)=>terms.Add(id,(Native(vat),Native(discount))),
            observedContract:c=>modes.Add(c.Id,c.SmrMode));
        if(read.Count!=2 || terms.Count!=2 || modes.Count!=2)
            throw new SqlWriteDependencyException("Нет полного клиентского расчёта этапа и полного КП.");
        ClientMoney One(long id)
        {
            var value=read.Single(t=>t.Id==id);
            var (vat,discount)=terms[value.Id];
            return new(value,modes[value.Id],rules.Has(value.Form,"vat_top"),rules.ExactForm(value.Form),vat,discount);
        }
        return new(One(stageId),One(fullId));
    }

    // The actual typed stage and parent postimages were already planned and
    // checked under the existing group scopes. Build only their complete
    // canonical client totals, including untouched VAT/discount/form identity.
    // A changed positional mode on own Undo uses the confirmed pre-DML SMR.
    internal static void RequireCanonicalClientAmounts(ClientMoneyPair? before,ClientMoneyPair? after,
        StageMoney stage,IReadOnlyList<SqlServerStages.StageSystemMoneyOriginal> systems,
        (decimal Smr,decimal Transport)? parent,decimal? restoredPosSmr=null)
    {
        if(before is null && after is null) return;
        if(before is null || after is null || stage.Mode.Value is not string mode)
            throw new SqlWriteDependencyException("Нет подтверждённого клиентского расчёта этапа.");
        static decimal Amount(SqlWriteValue v)=>v.Value is double d?Money.FromDouble(d):0m;
        var old=before.Stage;
        if(mode=="pos" && old.Mode!="pos" && restoredPosSmr is null)
            throw new SqlWriteDependencyException("Нет подтверждённой исходной суммы СМР по позициям.");
        var smr=Totals.SmrForMode(mode,old.Totals.Materials,restoredPosSmr??old.Totals.Smr,
            systems.Sum(s=>Amount(s.Amount)),Amount(stage.Smr),Amount(stage.Percent));
        var stageTotals=Totals.WithClientArticles(old.Totals with {Smr=smr},old.VatTop,Amount(stage.Transport),Amount(stage.Pnr));
        var expectedStage=old with {Totals=stageTotals,Mode=mode};
        var expectedParent=before.Parent;
        if(parent is {} p)
        {
            // Exactly the parent amounts written by WriteParentMoney, not a
            // second rounding policy or a sum of the stages' VAT-inclusive tiles.
            var parentTotals=Totals.WithClientArticles(expectedParent.Totals with {Smr=Money.FromDouble((double)p.Smr)},
                expectedParent.VatTop,Money.FromDouble((double)p.Transport),expectedParent.Totals.Pnr);
            expectedParent=expectedParent with {Totals=parentTotals,Mode="sum"};
        }
        if(after.Stage!=expectedStage || after.Parent!=expectedParent)
            throw new SqlWriteDependencyException("Клиентские итоги этапа или полного КП не совпадают с подтверждёнными суммами.");
    }
}

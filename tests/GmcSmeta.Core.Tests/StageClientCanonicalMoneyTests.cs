using System.Data;
using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class StageClientCanonicalMoneyTests
{
    private static SqlWriteValue V(object? raw)=>SqlWriteValue.From(raw);

    [Theory]
    [InlineData("sum",false)]
    [InlineData("sum",true)]
    [InlineData("percent",false)]
    [InlineData("percent",true)]
    [InlineData("systems",false)]
    [InlineData("systems",true)]
    [InlineData("pos",false)]
    [InlineData("pos",true)]
    public void ActualStageArticleUsesCanonicalStageAndParentWithoutTreatingParentContributionAsStageSmr(string mode,bool top)
    {
        const decimal percent=50m,stored=9.125m;
        using var tagTable=new DataTable();tagTable.Columns.Add("key");tagTable.Columns.Add("rules");
        tagTable.Rows.Add("qa",top?"{\"vat_top\":true,\"round_rows\":false}":"{\"round_rows\":true}");
        using var reader=tagTable.CreateDataReader();var tags=TagRules.Read(reader);
        var stageTerms=new TotalsContract(11,"kp","qa",22m,mode,stored,percent,2.25m,1.005m,3.543436268m);
        var roots=new[]{new TotalsPosition(71,1m,1.005m,.125m,false,false),new(71,100m,999m,0m,false,true)};
        var stageSystems=new[]{new TotalsSystem(71,7.125m)};
        var oldStage=Totals.CalculateOne(tags,stageTerms,stageSystems,roots,2);
        // 1.01 × 50% is a deliberately different subject: the old parent
        // contribution rounds .505 to an even .50; the contract's SMR is .51.
        decimal contribution=mode switch
        {
            "percent"=>StageMoneyAllocation.ParentPercent(oldStage.Materials,percent),
            "systems"=>StageMoneyAllocation.RoundParent(7.125m),
            "pos"=>StageMoneyAllocation.RoundParent(.125m),
            _=>stored
        };
        var parts=new SqlServerStages.ParentMoneyPart[]{new(11,contribution,2.25m),new(12,10m,3m)};
        var priorParent=SqlServerStages.TotalParentMoney(parts);
        var parentTerms=new TotalsContract(10,"main","qa",18m,"sum",priorParent.Smr,0m,priorParent.Transport,5.125m,7.125m);
        var parentRows=new[]{new TotalsPosition(72,3m,10.125m,4m,false,false)};
        var parentSystems=new[]{new TotalsSystem(72,0m)};
        var oldParent=Totals.CalculateOne(tags,parentTerms,parentSystems,parentRows,1);
        SqlStageTargetCommand.ClientMoney Client(ContractTotals totals,TotalsContract terms)=>new(totals,terms.SmrMode,top,
            tags.ExactForm("qa"),V((double)terms.VatRate),V((double)terms.DiscountPercent));
        var before=new SqlStageTargetCommand.ClientMoneyPair(Client(oldStage,stageTerms),Client(oldParent,parentTerms));

        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var child=new SqlSectionIdentity(11,20,epoch,"qa","kp",null,2,null,"","version","","main",false,true,10,"main");
        var parent=child with {ContractId=10,Kind="main",StageOf=null,ParentKind=null};
        var stage=new SqlStageTargetCommand.StageMoney(11,false,false,"qa",V(null),V(mode),V((double)percent),V((double)stored),V(2.25d),V(1.005d));
        var fixedStage=new SqlStageTargetCommand.StageMoney(12,false,true,"qa",V(123d),V("sum"),V(null),V(10d),V(3d),V(null));
        var money=new SqlStageTargetCommand.NativeMoney(V("sum"),V((double)priorParent.Smr),V((double)priorParent.Transport),[stage,fixedStage],true);
        var systems=new SqlServerStages.StageSystemMoneyOriginal[]{new(71,"П1",V(7.125d))};
        var original=new SqlStageTargetCommand.Original(new(epoch,20,10,11,"parent","stage",2,"version",null),money,
            priorParent.Smr,priorParent.Transport,"original",parts,
            new(systems,new(11,10,"stage",mode,oldStage.Smr,2.25m,oldStage.Materials,null,true,false,false),"material"),null)
            {ArticleOwners=new(child,parent)};
        var amounts=Enum.GetValues<SqlTotalsArticle>().Select(_=>V(null)).ToArray();
        amounts[(int)SqlTotalsArticle.SmrAmount]=stage.Smr;amounts[(int)SqlTotalsArticle.SmrPercent]=stage.Percent;
        amounts[(int)SqlTotalsArticle.TransportAmount]=stage.Transport;
        var displayed=(SqlTotalsArticleOriginal)typeof(SqlTotalsArticleOriginal).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single().Invoke(
            [11L,20L,epoch,V("qa"),amounts,V(false),V(mode),true,V(""),child,true,true,true,false]);
        var writer=SqlStageTargetCommand.CreateDirectArticleOwnedSchema32(Guid.NewGuid().ToString("N"),original,displayed,
            SqlTotalsArticle.TransportAmount,5.25m,Guid.NewGuid(),session);
        decimal Changed(long id,string field)=>(decimal)(double)writer.Intent.Changes.Single(c=>c.Target.Id==id && c.Target.Field==field).Desired.Value!;
        var stageAfter=stage with{Transport=V((double)Changed(11,"transport_amount"))};
        var parentAfter=(Smr:Changed(10,"smr_amount"),Transport:Changed(10,"transport_amount"));
        Assert.DoesNotContain(writer.Intent.Changes,c=>c.Target.Id==fixedStage.Id);
        var nextStage=Totals.CalculateOne(tags,stageTerms with{Transport=5.25m},stageSystems,roots,2);
        var nextParent=Totals.CalculateOne(tags,parentTerms with{SmrAmount=parentAfter.Smr,Transport=parentAfter.Transport},parentSystems,parentRows,1);
        var after=new SqlStageTargetCommand.ClientMoneyPair(Client(nextStage,stageTerms),Client(nextParent,parentTerms));
        SqlStageTargetCommand.RequireCanonicalClientAmounts(before,after,stageAfter,systems,parentAfter);
        if(mode=="percent") {Assert.Equal(.51m,nextStage.Smr);Assert.Equal(10.50m,nextParent.Smr);}
        Assert.Equal(oldStage.Materials,nextStage.Materials);Assert.Equal(oldParent.Materials,nextParent.Materials);
        Assert.NotEqual(oldStage.Total,nextStage.Total);Assert.NotEqual(oldParent.Total,nextParent.Total);
        // Equal formatted numbers cannot authorize a different native tax or
        // discount. A trigger changing a dependent amount or historical rule
        // is not a successful stage receipt, even if the raw edited article is right.
        foreach(var wrong in new[]{after with{Stage=after.Stage with{Vat=V(Math.BitIncrement(22d))}},
            after with{Parent=after.Parent with{Discount=V(Math.BitIncrement((double)parentTerms.DiscountPercent))}},
            after with{Stage=after.Stage with{Rules=new TagRules.FormEvidence(true,"{}")}},
            after with{Stage=after.Stage with{Totals=after.Stage.Totals with{Total=after.Stage.Totals.Total+.01m}}},
            after with{Parent=after.Parent with{Totals=after.Parent.Totals with{Smr=after.Parent.Totals.Smr+.01m}}}})
            Assert.Throws<SqlWriteDependencyException>(()=>SqlStageTargetCommand.RequireCanonicalClientAmounts(before,wrong,stageAfter,systems,parentAfter));
    }

    [Fact]
    public void PositionalUndoNeedsTheConfirmedPreDmlCanonicalSmrAndDoesNotInventItFromTheFixedSum()
    {
        var stage=new ContractTotals(11,"kp","",0m,10m,8m,18m,18m,0m,1);
        var parent=new ContractTotals(10,"kp","",0m,20m,8m,28m,28m,0m,1);
        SqlStageTargetCommand.ClientMoney Client(ContractTotals t,string mode)=>new(t,mode,false,new TagRules.FormEvidence(false,null),V(0d),V(0d));
        var before=new SqlStageTargetCommand.ClientMoneyPair(Client(stage,"sum"),Client(parent,"sum"));
        var after=new SqlStageTargetCommand.ClientMoneyPair(Client(new(11,"kp","",0m,10m,2.68m,12.68m,12.68m,0m,1),"pos"),
            Client(new(10,"kp","",0m,20m,2.67m,22.67m,22.67m,0m,1),"sum"));
        var saved=new SqlStageTargetCommand.StageMoney(11,false,false,"",V(null),V("pos"),V(null),V(77d),V(null),V(null));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageTargetCommand.RequireCanonicalClientAmounts(before,after,saved,[],(2.67m,0m)));
        SqlStageTargetCommand.RequireCanonicalClientAmounts(before,after,saved,[],(2.67m,0m),2.68m);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlStageTargetCommand.RequireCanonicalClientAmounts(before,after,saved,[],(2.67m,0m),2.67m));
    }
}

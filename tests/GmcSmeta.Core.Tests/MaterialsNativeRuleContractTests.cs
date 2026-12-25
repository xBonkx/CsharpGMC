using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsNativeRuleContractTests
{
    [Theory]
    [InlineData("sum")]
    [InlineData("percent")]
    [InlineData("pos")]
    [InlineData("systems")]
    public void ExactMaterialsRuleAsPartOfActualCanonicalPreviewAndReadback(string mode)
    {
        foreach(var json in new [] { "{}", """{"round_rows":false}""", """{"round_rows":true}""" })
        {
            using var table=new DataTable();table.Columns.Add("key");table.Columns.Add("rules");table.Rows.Add("kp",json);
            using var reader=table.CreateDataReader();var tags=TagRules.Read(reader);
            var terms=new TotalsContract(41,"kp","kp",0m,mode,19.125m,5m,2m,3m,0m);
            var decided=tags.RowRounding("kp");
            var totals=Totals.CalculateOne(tags,terms,[new(7,7.125m)],[new(7,1m,10m,0m,false,false)],1);
            var row=new EstimateRow(RowKind.Position,1,1,1,false,"1","Клапан","шт",1m,10m,10m,null,false,"")
                {SystemId=7,WorkPrice=0m}.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d,10d,null));
            var section=new EstimateRow(RowKind.System,0,0,0,false,"","П1","",0,0,10m,null,false,""){SystemId=7};
            var document=new EstimateDocument(41,"","","","","kp",0m,false,false,"",1,1,[section,row],[row],totals)
                {RoundRows=decided.Effective,RowRounding=decided,SmrMode=mode,SmrPercent=terms.SmrPercent,Statistics=EstimateReader.Statistics(totals)};
            var material=new CostMaterialsPosition(1,7,null,row.Name,row.Unit,1m,10m,null,null,"","","",false)
                .CaptureNativeSaleInputs(1d,10d);
            var materials=new CostMaterialsData([(7L,"П1",false,(long?)null)], [material],terms.Transport,null,false)
                {NativeRowRounding=CostMaterialsData.MaterialRowRounding.Read("kp","kp",json)};
            Assert.Equal(decided,materials.RowRounding);
            var change=new SqlWriteChange(new(SqlWriteEntity.Position,1,"price"),SqlWriteValue.From(10d),SqlWriteValue.From(12d));
            EstimateDocument? projected=null;
            Assert.NotNull(SqlServerCostSummary.PreviewMaterialsContract(document,materials,[[change]],default,share:image=>projected=image));
            Assert.Equal(12m,projected!.Totals.Materials);
            var accepted=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(document,projected,[[change]],default));
            var next=Assert.IsType<CostMaterialsData>(accepted.Materials(materials,default));
            Assert.Equal(decided,next.RowRounding);
            Assert.Null(next.Positions[0].NativeReadValues); // pending clones never acquire native authority

            // Explicit false and absent differ even if both use the same
            // existing decimal amount policy; different form is not an alias.
            var wrong=decided.Rule==TagRules.RoundRowsRule.Absent ? new TagRules.RoundRowsDecision(TagRules.RoundRowsRule.Disabled,false) :
                new TagRules.RoundRowsDecision(TagRules.RoundRowsRule.Absent,false);
            foreach(var stale in new[]{
                materials with {NativeRowRounding=new("kp",wrong)},
                materials with {NativeRowRounding=new("other",decided)},
                materials with {NativeRowRounding=new("kp",null)}})
            {
                Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(document,stale,[[change]],default));
                Assert.Null(accepted.Materials(stale,default));
                Assert.Null(MaterialsProjection.TryReuseEqualReadback(materials,stale));
                Assert.Null(MaterialsKpPatchPlan.TryCreate(materials,stale));
            }
        }
    }
}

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

    // Prove the exact local policy through both cost readers/preview reducers;
    // no server connection, fabricated receipt or arithmetic policy change.
    [Theory]
    [InlineData("sum")]
    [InlineData("percent")]
    [InlineData("pos")]
    [InlineData("systems")]
    public void FourRoundRowsStatesRequireExactWarmReadbackAndForm(string mode)
    {
        string[] jsons=["{}", """{"round_rows":false}""", """{"round_rows":true}""",
            "{damaged", """{"round_rows":true,"round_rows":false}"""];
        TagRules Read(string json)
        {
            using var table=new DataTable();table.Columns.Add("key");table.Columns.Add("rules");
            table.Rows.Add("kp",json);using var reader=table.CreateDataReader();return TagRules.Read(reader);
        }
        var terms=new TotalsContract(41,"kp","kp",0m,mode,19.125m,5m,2m,3m,0m);
        TotalsPosition[] cents=[new(7,1m,1.005m,0m,false,false),new(7,1m,1.005m,0m,false,false)];
        foreach(var json in jsons)
        {
            var tags=Read(json);var rule=tags.RowRounding("kp");
            Assert.Equal(tags.Has("kp","round_rows"),rule.Effective);
            // The same old boolean must still give the same cent-sensitive totals,
            // even when the exact provenance is absent or malformed.
            var old=Read(rule.Effective ? """{"round_rows":true}""" : """{"round_rows":false}""");
            Assert.Equal(Totals.CalculateOne(old,terms,[new(7,7.125m)],cents,2),
                Totals.CalculateOne(tags,terms,[new(7,7.125m)],cents,2));

            var totals=Totals.CalculateOne(tags,terms,[new(7,7.125m)],[new(7,1m,10m,0m,false,false)],1);
            var row=new EstimateRow(RowKind.Position,1,1,1,false,"1","Material","u",1m,10m,10m,null,false,"")
                {SystemId=7,WorkPrice=0m}.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(1d,10d,null));
            var section=new EstimateRow(RowKind.System,0,0,0,false,"","System","",0,0,10m,null,false,""){SystemId=7};
            var document=new EstimateDocument(41,"","","","","kp",0m,false,false,"",1,1,[section,row],[row],totals)
            {
                RoundRows=rule.Effective,RowRounding=rule,FormRuleEvidence=tags.ExactForm("kp"),
                NativeVatRate=SqlWriteValue.From(0d),NativeDiscountRate=SqlWriteValue.From(0d),
                SmrMode=mode,SmrPercent=terms.SmrPercent,Statistics=EstimateReader.Statistics(totals)
            };
            var material=new CostMaterialsPosition(1,7,null,row.Name,row.Unit,1m,10m,null,null,"","","",false)
                .CaptureNativeSaleInputs(1d,10d);
            var materials=new CostMaterialsData([(7L,"System",false,(long?)null)],[material],terms.Transport,null,false)
                {NativeRowRounding=CostMaterialsData.MaterialRowRounding.Read("kp","kp",json)};
            var summaryRow=SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(
                1,7,row.Name,row.Unit,1d,10d,null,null,null,null,"","","",true,null),roundClientRows:rule.Effective);
            var summary=new CostSummaryData([(7L,"System",false)],[summaryRow],[],[],totals.Smr)
                {DocumentTotals=totals,RoundClientRows=rule.Effective,RowRounding=SqlServerCostSummary.ClientRowRounding(41,totals,tags)};
            Assert.Equal(rule,materials.RowRounding);
            Assert.Equal(rule,summary.RowRounding);
            Assert.True(EstimateReader.SameFinancialReuseTerms(document,document with {}));
            var sameM=Assert.IsType<CostMaterialsData>(MaterialsProjection.TryReuseEqualReadback(materials,materials with {Positions=materials.Positions.ToArray()}));
            var sameS=Assert.IsType<CostSummaryData>(SqlServerCostSummary.TryReuseEqualReadback(summary,summary with {Rows=summary.Rows.ToArray()}));
            Assert.Same(materials.Positions,sameM.Positions);Assert.Same(summary.Rows,sameS.Rows);
            Assert.NotNull(MaterialsKpPatchPlan.TryCreate(materials,sameM));

            var change=new SqlWriteChange(new(SqlWriteEntity.Position,1,"price"),SqlWriteValue.From(10d),SqlWriteValue.From(12d));
            EstimateDocument? projected=null;
            var expected=Assert.IsType<ContractTotals>(SqlServerCostSummary.PreviewMaterialsContract(document,materials,[[change]],default,share:image=>projected=image));
            Assert.Equal(expected,SqlServerCostSummary.PreviewContract(document,summary,[[change]],default));
            Assert.Equal(12m,expected.Materials);
            var accepted=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.Create(document,projected!,[[change]],default));
            Assert.Equal(rule,Assert.IsType<CostMaterialsData>(accepted.Materials(materials,default)).RowRounding);
            Assert.Equal(rule,Assert.IsType<CostSummaryData>(accepted.Summary(summary,default)).RowRounding);

            // An equal effective boolean and all equal input amounts are not
            // sufficient: false -> absent/malformed, true -> malformed, and
            // the inverse transitions must refuse the settled warm source.
            foreach(var nextJson in jsons)
            {
                var nextTags=Read(nextJson);var nextRule=nextTags.RowRounding("kp");
                if(nextRule==rule)continue;
                var staleM=materials with {NativeRowRounding=CostMaterialsData.MaterialRowRounding.Read("kp","kp",nextJson)};
                var staleS=summary with {RowRounding=nextRule,RoundClientRows=nextRule.Effective};
                var staleDoc=document with {RowRounding=nextRule,RoundRows=nextRule.Effective,FormRuleEvidence=nextTags.ExactForm("kp")};
                Assert.False(EstimateReader.SameFinancialReuseTerms(document,staleDoc));
                Assert.Null(MaterialsProjection.TryReuseEqualReadback(materials,staleM));
                Assert.Null(MaterialsKpPatchPlan.TryCreate(materials,staleM));
                Assert.Null(SqlServerCostSummary.TryReuseEqualReadback(summary,staleS));
                Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(document,staleM,[[change]],default));
                Assert.Null(SqlServerCostSummary.PreviewContract(document,staleS,[[change]],default));
                Assert.Null(accepted.Materials(staleM,default));Assert.Null(accepted.Summary(staleS,default));
            }
            var foreignM=materials with {NativeRowRounding=new("other",rule)};
            var foreignS=summary with {DocumentTotals=totals with {Form="other"}};
            Assert.Null(MaterialsProjection.TryReuseEqualReadback(materials,foreignM));
            Assert.Null(MaterialsKpPatchPlan.TryCreate(materials,foreignM));
            Assert.Null(SqlServerCostSummary.TryReuseEqualReadback(summary,foreignS));
            Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(document,foreignM,[[change]],default));
            Assert.Null(SqlServerCostSummary.PreviewContract(document,foreignS,[[change]],default));
            Assert.Null(accepted.Materials(foreignM,default));Assert.Null(accepted.Summary(foreignS,default));
            Assert.Null(SqlServerCostSummary.PreviewMaterialsContract(document with {Locked=true},materials,[[change]],default));
            Assert.Null(SqlServerCostSummary.PreviewContract(document with {Locked=true},summary,[[change]],default));
            Assert.Null(SqlServerCostSummary.ClientRowRounding(41,totals with {Kind="main"},tags));
            Assert.Equal(totals,document.Totals);Assert.Equal(10m,materials.Positions[0].Price);
        }
    }
}

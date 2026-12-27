using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EstimatePaletteTransportTests
{
    [Fact]
    public void TestTransportChangesOnlyTheExactTypedRequestedRows()
    {
        const string values="(VALUES {{targets}}) requested(contract_id,position_id,ordinal,mask)";
        const string json="(SELECT @contract AS contract_id,palette.position_id,palette.ordinal,palette.mask FROM OPENJSON(@palette) WITH (position_id bigint 'strict $.position_id',ordinal int 'strict $.ordinal',mask int 'strict $.mask') AS palette) requested";
        var baseline=SqlPlainPositionRead.EstimatePaletteSql(values);
        var candidate=SqlPlainPositionRead.EstimatePaletteSql(json);
        Assert.Equal(2,baseline.Split(values,StringSplitOptions.None).Length);
        Assert.Equal(baseline.Replace(values,json,StringComparison.Ordinal),candidate);
        Assert.DoesNotContain("{{targets}}",candidate);
        Assert.Contains("CASE WHEN requested.mask=1 THEN p.note ELSE NULL END",candidate);
        Assert.Contains("ORDER BY requested.ordinal;",candidate);
        Assert.Contains("AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0",candidate);
        Assert.Contains("AND c.stage_of IS NULL AND p.stage_src IS NULL",candidate);
        Assert.Contains("WHERE al.position_id=p.id AND a.contract_id<>c.id",candidate);
    }
}

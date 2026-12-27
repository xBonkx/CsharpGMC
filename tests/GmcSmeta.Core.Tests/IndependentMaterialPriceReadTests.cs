using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentMaterialPriceReadTests
{
    [Fact]
    public void CompanyMapKeepsExactOriginalOwnerAndNativeColumnOrder()
    {
        var old = SqlPlainPositionRead.IndependentMaterialPriceReadSql(true, false);
        var bounded = SqlPlainPositionRead.IndependentMaterialPriceReadSql(true, true);
        Assert.Equal(SqlPlainPositionRead.IndependentMaterialPriceReadSql(false, false),
            SqlPlainPositionRead.IndependentMaterialPriceReadSql(false, true));
        const string keyed = "FROM (VALUES {{targets}}) requested(contract_id,position_id,ordinal{{maskColumn}}) JOIN dbo.positions p ON p.id=requested.position_id";
        const string order = "ORDER BY requested.ordinal;";
        const string fact = "CASE WHEN NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id AND pr.cost_price IS NOT NULL) THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END";
        var from=old.IndexOf(keyed,StringComparison.Ordinal);
        var end=old.IndexOf(order,StringComparison.Ordinal);
        Assert.True(from>0 && end>from);
        var expected=old[from..end]
            .Replace(keyed,"FROM @materialPriceTargets requested JOIN dbo.positions p ON p.id=requested.position_id",StringComparison.Ordinal)
            .Replace("NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id)","NOT EXISTS(SELECT 1 FROM @materialPriceBlocked b WHERE b.id=p.id)",StringComparison.Ordinal)
            .Replace("AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)","",StringComparison.Ordinal)
            .Replace("AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)","",StringComparison.Ordinal)
            .Replace("AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)","",StringComparison.Ordinal);
        Assert.Contains("SELECT requested.ordinal,p.id,pm.epoch,"+fact+" "+expected+";",bounded);
        Assert.Contains(old[..from].Replace("pm.epoch","requested.epoch AS epoch",StringComparison.Ordinal)
            .Replace(fact,"CAST(requested.plan_allowed AS bit)",StringComparison.Ordinal)+
            "FROM @materialPriceEligible requested INNER LOOP JOIN dbo.positions p ON p.id=requested.position_id",bounded);
        Assert.Contains("ORDER BY requested.ordinal;",bounded);
        Assert.Contains("ch.parent_id=k.position_id",bounded);
        Assert.Contains("ch.stage_src=k.position_id",bounded);
        Assert.Contains("al.position_id=k.position_id",bounded);
        Assert.Contains("sl.position_id=k.position_id",bounded);
        Assert.Contains("m.position_id=k.position_id",bounded);
        Assert.Equal(1,bounded.Split("{{targets}}",StringSplitOptions.None).Length-1);
        Assert.DoesNotContain("{{maskColumn}}",bounded);
        Assert.DoesNotContain("HOLDLOCK",bounded);
        var narrow=bounded[..bounded.IndexOf("SELECT requested.epoch AS epoch",StringComparison.Ordinal)];
        Assert.DoesNotContain("p.formulas",narrow);
        Assert.DoesNotContain("p.extra_json",narrow);
    }

    [Fact]
    public void SameOrdinalKeysAndNativeParameterTypesInFullPacket()
    {
        using var command=new SqlCommand();
        var targets=Enumerable.Range(0,256).Select(i=>(ContractId:20066L,PositionId:100000L+(i%255))).ToArray();
        var keys=SqlPlainPositionRead.BindTargets(command,targets,null);
        Assert.Equal(257,command.Parameters.Count);
        Assert.Equal(System.Data.SqlDbType.BigInt,command.Parameters["@contract"].SqlDbType);
        Assert.Equal(20066L,command.Parameters["@contract"].Value);
        Assert.Contains("(@contract,@position0,0)",keys);
        Assert.Contains("(@contract,@position255,255)",keys);
        Assert.Equal(command.Parameters["@position0"].Value,command.Parameters["@position255"].Value);
        Assert.All(command.Parameters.Cast<SqlParameter>(),p=>Assert.Equal(System.Data.SqlDbType.BigInt,p.SqlDbType));
    }
}

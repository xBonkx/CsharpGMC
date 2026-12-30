using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentMaterialPriceReadTests
{
    [Fact]
    public void CompanyMissingWorkPacketKeepsOwnerRootAndEveryHistoryExclusion()
    {
        var sql=SqlPlainPositionRead.CompanyMissingWorkPacketSql();
        Assert.Contains("OPENJSON(@palette)",sql);
        Assert.Contains(SqlPlainPositionRead.CompanyWorkOwnerPredicate,sql);
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id)",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id)",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id)",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)",sql);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)",sql);
        Assert.Contains("p.work_cost,c.name,sy.name,c.form,requested.ordinal,p.work_sell",sql);
        Assert.DoesNotContain("{{",sql);
        Assert.DoesNotContain("HOLDLOCK",sql);
        Assert.EndsWith("ORDER BY requested.ordinal;",sql.TrimEnd());
    }

    [Fact]
    public void CompanyDirectMaterialPacketChangesOnlyTransportOfTheExactOriginalPredicate()
    {
        var sql=SqlPlainPositionRead.CompanyMaterialPriceDirectPacketSql();
        Assert.Contains("OPENJSON(@palette)",sql);
        Assert.Equal(SqlPlainPositionRead.IndependentMaterialPriceReadSql(true,false),
            sql.Replace("FROM "+SqlPlainPositionRead.EstimatePaletteJsonSource+" JOIN dbo.positions p ON p.id=requested.position_id",
                "FROM (VALUES {{targets}}) requested(contract_id,position_id,ordinal{{maskColumn}}) JOIN dbo.positions p ON p.id=requested.position_id",StringComparison.Ordinal));
        Assert.DoesNotContain("{{",sql);
    }

    [Theory]
    [InlineData(257)]
    [InlineData(1024)]
    public void CompanyPacketChangesOnlyTheKeySourceAndKeepsExactOrdinals(int count)
    {
        var sql=SqlPlainPositionRead.CompanyMaterialPricePacketSql();
        Assert.Contains("OPENJSON(@palette)",sql);
        Assert.Equal(SqlPlainPositionRead.IndependentMaterialPriceReadSql(true,true),
            sql.Replace(SqlPlainPositionRead.EstimatePaletteJsonSource,
                "(VALUES {{targets}}) requested(contract_id,position_id,ordinal)",StringComparison.Ordinal));
        using var command=new SqlCommand();
        var ids=Enumerable.Range(0,count).Select(i=>(20066L,long.MaxValue-i)).ToArray();
        SqlPlainPositionRead.BindCompanyMaterialPricePacket(command,ids);
        Assert.Equal(20066L,command.Parameters["@contract"].Value);
        using var json=System.Text.Json.JsonDocument.Parse((string)command.Parameters["@palette"].Value);
        Assert.Equal(count,json.RootElement.GetArrayLength());
        for(int i=0;i<count;i++)
        {
            Assert.Equal(i,json.RootElement[i].GetProperty("ordinal").GetInt32());
            Assert.Equal(ids[i].Item2,json.RootElement[i].GetProperty("position_id").GetInt64());
        }
    }

    [Fact]
    public void CompanyPacketRejectsUnboundedMixedOrRepeatedKeysBeforeBinding()
    {
        using var command=new SqlCommand();
        var keys=Enumerable.Range(1,1025).Select(i=>(20066L,(long)i)).ToArray();
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlPlainPositionRead.BindCompanyMaterialPricePacket(command,keys[..256]));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlPlainPositionRead.BindCompanyMaterialPricePacket(command,keys));
        foreach(var bad in new[]{keys[0],(20067L,257L),(20066L,0L)})
            Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.BindCompanyMaterialPricePacket(command,keys[..256].Append(bad).ToArray()));
        Assert.Empty(command.Parameters);
    }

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

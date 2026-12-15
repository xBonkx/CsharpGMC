using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ExtraDeletionProcurementIdentityTests
{
    [Fact]
    public void AbsenceQueryKeepsPhysicalProcurementKeysSeparateFromPositionKeys()
    {
        using var command = SqlServerProcurement.BuildExtraDeletionAbsenceQuery(
            [10L, 20L], new Dictionary<long,long> { [10L] = 100L, [90L] = 900L });
        Assert.Contains("dbo.procurement WHERE position_id IN (@id0,@id1) OR id IN (@proc0)", command.CommandText);
        Assert.Equal(10L, command.Parameters["@id0"].Value);
        Assert.Equal(20L, command.Parameters["@id1"].Value);
        Assert.Equal(100L, command.Parameters["@proc0"].Value);
        Assert.Equal(3, command.Parameters.Count);
        Assert.Equal(SqlDbType.BigInt, command.Parameters["@proc0"].SqlDbType);
        using var legacy = SqlServerProcurement.BuildExtraDeletionAbsenceQuery([10L, 20L], null);
        Assert.DoesNotContain(" OR id IN (", legacy.CommandText);
        Assert.Equal(2, legacy.Parameters.Count);
    }

    [Fact]
    public void CompleteChunkUsesOnlyItsBoundedPhysicalKeys()
    {
        var positions = Enumerable.Range(1, 256).Select(id => (long)id).ToArray();
        var keys = Enumerable.Range(1, 2500).ToDictionary(id => (long)id, id => (long)id + 5_000);
        using var command = SqlServerProcurement.BuildExtraDeletionAbsenceQuery(positions, keys);
        Assert.Equal(512, command.Parameters.Count);
        Assert.Equal(5256L, command.Parameters["@proc255"].Value);
        Assert.False(command.Parameters.Contains("@proc256"));
    }
}

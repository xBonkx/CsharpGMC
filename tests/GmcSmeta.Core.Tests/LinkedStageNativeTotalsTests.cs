using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedStageNativeTotalsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NullOriginalIsNotZeroOrAnOmittedSmrWrite(bool restoreSmr)
    {
        var command = SqlServerStages.CreateStageTotalsWrite(14, 29, new(null, 0d, null), restoreSmr);
        Assert.Equal(restoreSmr, command.Parameters.Contains("@smr"));
        if (restoreSmr)
            Assert.Same(DBNull.Value, command.Parameters["@smr"].Value);
        Assert.Equal(0d, command.Parameters["@tr"].Value);
        Assert.Equal(SqlDbType.Float, command.Parameters["@pnr"].SqlDbType);
        Assert.Same(DBNull.Value, command.Parameters["@pnr"].Value);
        Assert.Equal(29L, command.Parameters["@id2"].Value);
        Assert.Equal(14L, command.Parameters["@full"].Value);
        Assert.EndsWith("WHERE id=@id2 AND stage_of=@full", command.CommandText);
    }
}

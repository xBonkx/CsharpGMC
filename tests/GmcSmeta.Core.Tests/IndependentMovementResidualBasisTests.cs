using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class IndependentMovementResidualBasisTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("native")]
    [InlineData("zero-not-null")]
    [InlineData("wrong-width")]
    public void MovementBasisReaderPreservesNullableOwnerAndExactQuantityBytes(string scenario)
    {
        using var rows = new DataTable();
        rows.Columns.Add("prefix", typeof(string));
        rows.Columns.Add("parent", typeof(long));
        rows.Columns.Add("stage", typeof(long));
        rows.Columns.Add("outside", typeof(long));
        rows.Columns.Add("quantity", typeof(byte[]));
        byte[] raw = scenario == "wrong-width" ? [0, 0, 0, 0] : [128, 0, 0, 0, 0, 0, 0, 0];
        rows.Rows.Add("ignored",
            scenario == "native" ? 11L : DBNull.Value,
            scenario == "native" ? 19L : DBNull.Value,
            scenario == "null" ? DBNull.Value : 0L,
            scenario == "null" ? DBNull.Value : raw);
        using var reader = rows.CreateDataReader();
        Assert.True(reader.Read());
        if (scenario == "wrong-width")
        {
            Assert.Throws<InvalidDataException>(() => SqlServerProcurement.ReadIndependentMovementBasis(reader, 1));
            return;
        }
        var actual = SqlServerProcurement.ReadIndependentMovementBasis(reader, 1);
        Assert.Equal(scenario == "native" ? 11L : (long?)null, actual.ParentId);
        Assert.Equal(scenario == "native" ? 19L : (long?)null, actual.StageSource);
        Assert.Equal(scenario == "null" ? (long?)null : 0L, actual.Outside);
        if (scenario == "null") Assert.Null(actual.QuantityBytes);
        else Assert.Equal(raw, actual.QuantityBytes);
    }
}

using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class StageExistingRowReaderTests
{
    private static DataTable Table()
    {
        var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("qty", typeof(double));
        return table;
    }

    [Fact]
    public void MissingRowIsNotAnExistingZeroQuantityRow()
    {
        using var table = Table();
        using (var empty = table.CreateDataReader())
            Assert.Null(StageExistingRowReader.ReadUnique(empty));
        table.Rows.Add(42L, DBNull.Value);
        using var reader = table.CreateDataReader();
        Assert.Equal(new StageExistingRowReader.Row(42L, 0m), StageExistingRowReader.ReadUnique(reader));
    }

    [Fact]
    public void PreservesLargeIdentityAndQuantityPrecision()
    {
        using var table = Table();
        table.Rows.Add(5_000_000_000L, 12.345678d);
        using var reader = table.CreateDataReader();
        Assert.Equal(new StageExistingRowReader.Row(5_000_000_000L, 12.345678m, 12.345678d),
            StageExistingRowReader.ReadUnique(reader));
    }

    [Fact]
    public void RejectsDuplicateSourceEvenWhenQuantitiesMatch()
    {
        using var table = Table();
        table.Rows.Add(42L, 1d);
        table.Rows.Add(43L, 1d);
        using var reader = table.CreateDataReader();
        Assert.Throws<InvalidOperationException>(() => StageExistingRowReader.ReadUnique(reader));
    }

    [Fact]
    public void LookupRetainsDocumentAndPositionScope()
    {
        var sql = StageExistingRowReader.ReadSql;
        Assert.Contains("TOP(2) p.id,p.qty", sql);
        Assert.Contains("sy.contract_id=@stage AND p.stage_src=@src", sql);
        Assert.Contains("p.parent_id IS NULL AND p.out_of_kp=0", sql);
    }
    [Fact]
    public void StageMapPreservesSourceIdentityZeroAndPrecision()
    {
        using var table = new DataTable();
        table.Columns.Add("src", typeof(long));
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("qty", typeof(double));
        table.Rows.Add(10L, 5000000000L, DBNull.Value);
        table.Rows.Add(11L, 5000000001L, 12.345678d);
        using var reader = table.CreateDataReader();
        var rows = StageExistingRowReader.ReadStageRows(reader);
        Assert.Equal(2, rows.Count);
        Assert.Equal(new StageExistingRowReader.Row(5000000000L, 0m), rows[10L]);
        Assert.Equal(new StageExistingRowReader.Row(5000000001L, 12.345678m, 12.345678d), rows[11L]);
        Assert.False(rows.ContainsKey(12L));
        Assert.Null(rows[10L].NativeQuantity);
        Assert.Equal(12.345678d, rows[11L].NativeQuantity);
    }

    [Fact]
    public void StageMapRejectsDuplicateSource()
    {
        using var table = new DataTable();
        table.Columns.Add("src", typeof(long));
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("qty", typeof(double));
        table.Rows.Add(10L, 42L, 1d);
        table.Rows.Add(10L, 43L, 1d);
        using var reader = table.CreateDataReader();
        Assert.Throws<InvalidOperationException>(() => StageExistingRowReader.ReadStageRows(reader));
    }

}

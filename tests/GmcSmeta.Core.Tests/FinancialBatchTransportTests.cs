using System.Data;
using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class FinancialBatchTransportTests
{
    [Theory]
    [InlineData(33)]
    [InlineData(2501)]
    [InlineData(10001)]
    public void TypedStagingPreservesEveryNativeValueAndNoOp(int count)
    {
        var edits = Enumerable.Range(1, count).Select(i => Edit(i)).ToArray();
        using var rows = SqlNumericBatchTransport.CreateRows(edits, hasFormula: true, markup: false);
        Assert.Equal(count, rows.Rows.Count);
        Assert.Equal(typeof(double), rows.Columns["bp"]!.DataType);
        Assert.Equal(typeof(long), rows.Columns["after_catalog"]!.DataType);
        foreach (DataRow row in rows.Rows)
        {
            var id = (long)row["id"];
            Assert.Equal(BitConverter.DoubleToInt64Bits(1.0000000000000002d),
                BitConverter.DoubleToInt64Bits((double)row["bp"]));
            Assert.Equal(DBNull.Value, row["parent_id"]);
            Assert.Equal(DBNull.Value, row["after_catalog"]);
            Assert.Equal(" {\"qty\":\"=1+2\"} \r\n", row["bf"]);
            Assert.Equal("Фланец <&>\0\t 𐐷", row["after_name"]);
            Assert.Equal(id % 2 == 0, row["changed"]);
            Assert.Equal(id % 2 == 0 ? "native audit" : DBNull.Value, row["details"]);
        }
    }

    [Fact]
    public void StagingRejectsDuplicateOrUnorderedRowsAndPhysicalByteOverflow()
    {
        Assert.Throws<ArgumentException>(() => SqlNumericBatchTransport.CreateRows([Edit(2), Edit(1)], true, false));
        Assert.Throws<ArgumentException>(() => SqlNumericBatchTransport.CreateRows([Edit(1), Edit(1)], true, false));
        var edit = Edit(1) with { Details = new string('x', SqlWriteBinaryCodec.MaxPayloadBytes / 2 + 1) };
        // Make it an actual edit so its audit text must be retained.
        edit = edit with { Price = edit.Price with { Desired = SqlWriteValue.From(2d) } };
        Assert.Throws<SqlWriteDependencyException>(() => SqlNumericBatchTransport.CreateRows([edit], true, false));
    }

    [Fact]
    public void FinancialScopesRemainExactCanonicalAndRequireExplicitExecutorAdmission()
    {
        var requests = Enumerable.Range(1, 10001).Select(i =>
            new SqlWriteScopeRequest(new(SqlWriteEntity.Position, i, SqlWriteScopeRole.Field, "price"), SqlWriteLockMode.Exclusive));
        Assert.Throws<SqlWriteDependencyException>(() => new SqlWriteScopePlan(requests));
        var plan = new SqlWriteScopePlan(requests, estimateColorSelection: false, financialSelection: true);
        Assert.Throws<SqlWriteDependencyException>(() => SqlWriteScopeLocks.RequireDomainBudget(plan));
        SqlWriteScopeLocks.RequireDomainBudget(plan, financialSelection: true);
        var operation = Guid.NewGuid();
        var execution = plan.WithExecutorPrefix(operation);
        Assert.Equal(10003, execution.Requests.Count);
        Assert.Equal(SqlWriteScopeKey.ForOperation(operation), execution.Requests[0].Key);
        using var cmd = new SqlCommand();
        SqlWriteScopeLocks.BindAcquisition(cmd, execution, 0, prefixCount: 2);
        SqlWriteScopeLocks.AppendRemainingAcquisition(cmd, execution, 2);
        Assert.True(cmd.Parameters.Count < 10);
        Assert.Contains("sp_getapplock", cmd.CommandText);
        Assert.Contains("@resourceBatch", cmd.CommandText);
        var unrelated = new SqlWriteScopePlan([new(new(SqlWriteEntity.Position, 20000, SqlWriteScopeRole.Field, "price"), SqlWriteLockMode.Exclusive)]);
        Assert.False(plan.ConflictsWith(unrelated));
        var peer = new SqlWriteScopePlan([new(new(SqlWriteEntity.Position, 2501, SqlWriteScopeRole.Field, "price"), SqlWriteLockMode.Shared)]);
        Assert.True(plan.ConflictsWith(peer));
    }

    private static SqlPurchasePricePhysicalEdit Edit(long id)
    {
        var basis = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(basis, value);
        Set("Schema32Fixture", true); Set("ProtocolEpoch", Guid.Parse("aaee6719-9660-4ffc-baca-94a808aaed43"));
        Set("ContractId", 12L); Set("ObjectId", 13L); Set("SystemId", 14L); Set("PositionId", id);
        Set("Name", SqlWriteValue.From("Фланец <&>\0\t 𐐷")); Set("Unit", SqlWriteValue.From("шт"));
        Set("CatalogId", SqlWriteValue.From(null)); Set("Form", SqlWriteValue.From("default"));
        var price = SqlWriteValue.From(1.0000000000000002d);
        var map = SqlWriteValue.From(" {\"qty\":\"=1+2\"} \r\n");
        var original = new SqlPurchasePriceOriginal(basis, price, map, SqlPositionNumericField.PurchasePrice);
        return new(original, new(original.Target("purchase_price"), price, id % 2 == 0 ? SqlWriteValue.From(2d) : price),
            new(original.Target("formulas"), map, map), "native audit");
    }
}

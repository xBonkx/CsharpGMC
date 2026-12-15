using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActAdjustedDraftAdmissionTests
{
    [Fact]
    public void ReopenedDraftAdjustmentUsesFrozenGrossOperandInSnapshotAndReceipt()
    {
        var adjustment = SqlActAdjustedSignatureAdmissionTests.Source("SqlActAdjustmentCommand");
        Assert.Contains("ReadBasis(conn,tx,contract,act,info.GrossAdjustmentCents,token)", adjustment);
        Assert.Contains("current!=original", adjustment);
        Assert.Contains("ReadBasis(conn,tx,h.ContractId,act,original.GrossAdjustmentCents)", adjustment);
        Assert.Contains("expectedGrossAdjustmentCents:grossAdjustmentCents", adjustment);
        Assert.Contains("SqlActSignatureCommand.ProjectionDigest(info,details,sheet)", adjustment);
        Assert.Contains("a.note,a.created_at,a.gross_adjustment_cents", adjustment);
        Assert.Contains("[property:System.Text.Json.Serialization.JsonIgnore]", adjustment);
        var readback = SqlActAdjustedSignatureAdmissionTests.Source("SqlActReceiptReadback");
        Assert.Contains("END),a.gross_adjustment_cents", readback);
        Assert.Contains("SqlActSignatureCommand signature=>signature.ReceiptGrossAdjustmentCents", readback);
        Assert.Contains("SqlActAdjustmentCommand adjustment=>adjustment.ReceiptGrossAdjustmentCents", readback);
        Assert.Contains("witness.Matches(reader,19,SqlWriteValue.From(grossAdjustment))", readback);
    }

    [Theory]
    [InlineData(-500L)]
    [InlineData(0L)]
    [InlineData(500L)]
    public void PublicationWitnessRejectsChangedOrNullBigInt(long expected)
    {
        using var rows = new DataTable();
        rows.Columns.Add("gross_adjustment_cents", typeof(long));
        rows.Rows.Add(expected);
        rows.Rows.Add(expected + 1);
        rows.Rows.Add(DBNull.Value);
        using var reader = rows.CreateDataReader();
        var witness = new SqlNativeValueWitness();
        Assert.True(reader.Read());
        Assert.True(witness.Matches(reader, 0, SqlWriteValue.From(expected)));
        Assert.True(reader.Read());
        Assert.False(witness.Matches(reader, 0, SqlWriteValue.From(expected)));
        Assert.True(reader.Read());
        Assert.False(witness.Matches(reader, 0, SqlWriteValue.From(expected)));
    }
}

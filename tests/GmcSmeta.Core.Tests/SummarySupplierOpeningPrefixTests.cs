using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummarySupplierOpeningPrefixTests
{
    private static ScriptedReader Packet(int[] ordinals, int bad)
    {
        var names = Enumerable.Range(0,12).Select(i => "c"+i).ToArray();
        return ScriptedReader.Of((names,ordinals.Select(i =>
        {
            var row = new object?[12];
            row[3] = i == bad ? new string('я',SqlWriteBinaryCodec.MaxTextLength+1) : "Строка";
            row[10] = i;
            row[11] = i switch { 2 => null, 3 => -0d, _ => Math.BitIncrement(16d + i) };
            return row;
        }).ToArray()));
    }

    [Theory]
    [InlineData(-1,1)] // success: both routes need one packet
    [InlineData(4,2)] // optional row 3 fits, but all optional rows must be discarded
    public void OneOrderedPacketMatchesTheOriginalStrictRetryIncludingNullableFloats(int bad,int oldCommands)
    {
        const int required = 3; // ordinal 1 was absent from the SQL eligibility result
        int commands = 0;
        SqlWriteValue[] Run(int[] ordinals, SqlPlainPositionRead.SupplierOpeningPrefix? prefix)
        {
            commands++;
            var budget = new SqlFeedProjectionBudget();
            var values = new List<SqlWriteValue>();
            using var reader = Packet(ordinals,bad);
            while (reader.Read())
            {
                if (prefix is null) budget.ChargeIdentity(reader);
                else if (!prefix.Charge(reader,budget)) continue;
                values.Add(SqlWriteValue.From(reader.IsDBNull(11) ? null : reader.GetDouble(11)));
            }
            return (prefix?.Complete(values) ?? values).ToArray();
        }
        SqlWriteValue[] expected;
        try { expected = Run([0,2,3,4],null); }
        catch (SqlWriteDependencyException) { expected = Run([0,2],null); }
        Assert.Equal(oldCommands,commands);
        commands = 0;
        var mixed = new SqlPlainPositionRead.SupplierOpeningPrefix(required);
        Assert.Equal(new[]{0,0,0,1,1},Enumerable.Range(0,5).Select(mixed.Mask));
        Assert.Equal(expected,Run([0,2,3,4],mixed));
        Assert.Equal(1,commands);
        Assert.Null(expected[1].Value);
        Assert.Equal(bad < 0 ? 4 : 2,expected.Length);
    }

    [Fact]
    public void RequiredBudgetFailureIsNotSuppressedAndReceiptsNeverUseTheOptionalMask()
    {
        using var r = Packet([2],2);
        Assert.True(r.Read());
        var mixed = new SqlPlainPositionRead.SupplierOpeningPrefix(3);
        Assert.Throws<SqlWriteDependencyException>(() => mixed.Charge(r,new()));
        var sql = SqlPlainPositionRead.MixedOpeningSupplierWorkEligibility;
        Assert.Contains("(requested.mask=1 OR sg.cost_price IS NULL)",sql);
        Assert.Contains("sg.supplier_id IS NOT NULL",sql);
        Assert.Contains("sg.cost_price IS NULL",SqlPlainPositionRead.SummarySupplierWorkCostReceiptEligibility);
        Assert.DoesNotContain("requested.mask",SqlPlainPositionRead.SummarySupplierWorkCostReceiptEligibility);
        Assert.DoesNotContain("requested.mask",SqlPlainPositionRead.SummarySupplierWorkSellWithFactReceiptEligibility);
    }
}

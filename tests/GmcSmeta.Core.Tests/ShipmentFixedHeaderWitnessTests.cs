using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentFixedHeaderWitnessTests
{
    private static readonly DateTime Day=new(2026,12,28);
    private static readonly DateTime Created=Day.AddHours(9).AddTicks(123);
    private static SqlWriteValue[] Row(params object?[] values)=>values.Select(SqlWriteValue.From).ToArray();
    private static SqlServerShipments.ShipmentInfo Header()=>new(5,"7",Day,"receiver","QA",true,1,"note ");
    private static SqlServerShipments.ShipmentRemovalWitness Witness()=>new(
        Row(7L,true,Created,"QA","7",Day,"receiver","QA","note ",Created),
        [Row(21L,11L,Math.BitIncrement(2.5),"line ",41L,31L,7L,"main")],
        [Row(21L,51L,"out",Math.BitIncrement(2.5),Day,"Ведомость № 7","receiver","QA",Created)],[],[]);

    [Fact]
    public void FixedHeaderExpectedChangesOnlyTheFourRequisitesAndThreeDerivedLedgerColumns()
    {
        var before=Witness();
        SqlServerShipments.RequireFixedHeaderWitnessShape(before,7,Header());
        var expected=SqlServerShipments.FixedHeaderExpected(before,"8",Day.AddDays(1),"new receiver","new issuer");
        Assert.Equal("7",before.Header[4].Value);
        Assert.Equal("Ведомость № 7",before.Movements[0][5].Value);
        Assert.Equal(Row("8",Day.AddDays(1),"new receiver","new issuer"),expected.Header[4..8]);
        Assert.Equal(before.Header[..4],expected.Header[..4]);
        Assert.Equal(before.Header[8..],expected.Header[8..]);
        Assert.Equal(before.Lines[0],expected.Lines[0]);
        Assert.Equal(before.Movements[0][..4],expected.Movements[0][..4]);
        Assert.Equal(Row(Day.AddDays(1),"Ведомость № 8","new receiver"),expected.Movements[0][4..7]);
        Assert.Equal(before.Movements[0][7..],expected.Movements[0][7..]);
        using var exact=GraphReader(expected);
        SqlServerShipments.RequireFixedHeaderTerminal(exact,expected);
    }

    [Theory]
    [InlineData(true,1,99L)] // physical movement ID
    [InlineData(true,3,2.5)] // one-bit same-display difference
    [InlineData(true,7,"other user")]
    [InlineData(false,1,12L)] // physical line ID
    [InlineData(false,3,"line")] // trailing-space native line evidence
    public void TerminalRejectsAChangedRetainedNativeValue(bool movement,int column,object other)
    {
        var expected=SqlServerShipments.FixedHeaderExpected(Witness(),"8",Day,"new receiver","new issuer");
        var actual=SqlServerShipments.FixedHeaderExpected(Witness(),"8",Day,"new receiver","new issuer");
        (movement?actual.Movements:actual.Lines)[0][column]=SqlWriteValue.From(other);
        using var reader=GraphReader(actual);
        Assert.Throws<DBConcurrencyException>(()=>SqlServerShipments.RequireFixedHeaderTerminal(reader,expected));
    }

    [Fact]
    public void FixedLedgerRejectsUnequalNativeBitsWrongOwnerAndMissingMovement()
    {
        var bad=Witness();
        bad.Movements[0][3]=SqlWriteValue.From(2.5);
        Assert.Throws<DBConcurrencyException>(()=>SqlServerShipments.RequireFixedHeaderWitnessShape(bad,7,Header()));
        bad=Witness();bad.Lines[0][6]=SqlWriteValue.From(8L);
        Assert.Throws<DBConcurrencyException>(()=>SqlServerShipments.RequireFixedHeaderWitnessShape(bad,7,Header()));
        Assert.Throws<DBConcurrencyException>(()=>SqlServerShipments.RequireFixedHeaderWitnessShape(Witness() with{Movements=[]},7,Header()));
        bad=Witness();bad.Movements[0][8]=SqlWriteValue.From(null);
        Assert.Throws<DBConcurrencyException>(()=>SqlServerShipments.RequireFixedHeaderWitnessShape(bad,7,Header()));
    }

    [Fact]
    public void FixedHeaderIntentCannotBePreparedWithoutTheExactRetainedLedger()
    {
        var header=Header();var scope=new SqlServerShipments.RowWriteScope(7,header,[]);
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),10,1,42);
        const string nonce="abcdef0123456789abcdef0123456789";
        Assert.Throws<SqlWriteDependencyException>(()=>new SqlServerShipments.OwnedShipmentHeader(nonce,cursor,7,header,scope,
            "8",Day,"receiver","QA",Guid.NewGuid(),Guid.NewGuid()));
        var witness=Witness();var digest=SqlServerShipments.FixedHeaderWitnessDigest(witness);
        var command=new SqlServerShipments.OwnedShipmentHeader(nonce,cursor,7,header,scope,
            "8",Day,"receiver","QA",Guid.NewGuid(),Guid.NewGuid(),witness);
        Assert.Equal(digest,command.Intent.Expectations.Single(x=>x.Target.Field=="fixed_ledger_digest").Expected.Value);
        witness.Movements[0][8]=SqlWriteValue.From(Created.AddTicks(1));
        Assert.NotEqual(digest,SqlServerShipments.FixedHeaderWitnessDigest(witness));
        Assert.Equal(digest,command.Intent.Expectations.Single(x=>x.Target.Field=="fixed_ledger_digest").Expected.Value);
    }

    private static DataTableReader GraphReader(SqlServerShipments.ShipmentRemovalWitness witness)
    {
        static DataTable Table(params SqlWriteValue[][] rows)
        {
            var table=new DataTable();
            for(var i=0;i<rows[0].Length;i++)
            {
                var column=table.Columns.Add("c"+i,rows[0][i].Value!.GetType());
                if(column.DataType==typeof(DateTime))column.DateTimeMode=DataSetDateTime.Unspecified;
            }
            foreach(var row in rows) table.Rows.Add(row.Select(v=>v.Value??DBNull.Value).ToArray());
            return table;
        }
        return new DataTableReader([Table(witness.Header),Table(witness.Lines.ToArray()),Table(witness.Movements.ToArray())]);
    }
}
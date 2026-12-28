using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlSectionIdentityGeneratedSlotTests
{
    private static readonly Guid Epoch=new("184b5352-45a3-4f3e-b483-066d54b1053c");

    private static DataTable Slot(params int[] states)
    {
        var table=new DataTable();table.Columns.Add("slot",typeof(int));
        foreach(var state in states)table.Rows.Add(state);
        return table;
    }

    private static DataTable Owner(bool locked=false,int rows=1,bool wrongShape=false)
    {
        var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(string),typeof(string),typeof(long),typeof(long),
            typeof(long),typeof(string),typeof(string),typeof(string),typeof(string),typeof(bool),
            typeof(long),typeof(string),typeof(long)];
        for(int i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
        for(int i=0;i<rows;i++)table.Rows.Add(Epoch,10016L,"kp","kp",2L,DBNull.Value,DBNull.Value,"",
            DBNull.Value,"37",DBNull.Value,locked,DBNull.Value,DBNull.Value,DBNull.Value);
        if(wrongShape)table.Columns.Add("extra",typeof(string));
        return table;
    }

    [Fact]
    public void BatchedProbePreservesTheExistingTypedOwnerDecoder()
    {
        using var separate=Owner().CreateDataReader();
        var expected=SqlSectionIdentity.ReadOwned(separate,20066,default);
        using var batched=new DataTableReader([Slot(1),Owner()]);
        var actual=SqlSectionOrderOriginal.DecodeRenameOrderIdentityWithGeneratedSlot(batched,20066,default);
        Assert.Equal(expected,actual);
        Assert.NotNull(actual);
        Assert.Equal(Epoch,actual.ProtocolEpoch);
        Assert.Equal(2L,actual.CompanyId);
        Assert.Null(actual.AgreementId);
        Assert.Null(actual.StageOf);
    }

    [Fact]
    public void MissingGeneratedSlotCannotGrantAnOwnerEvenIfTheOwnerRowExists()
    {
        using var reader=new DataTableReader([Slot(0),Owner()]);
        Assert.Null(SqlSectionOrderOriginal.DecodeRenameOrderIdentityWithGeneratedSlot(reader,20066,default));
    }

    [Theory]
    [InlineData("malformed",typeof(InvalidDataException))]
    [InlineData("unknown",typeof(InvalidDataException))]
    [InlineData("empty-probe",typeof(InvalidDataException))]
    [InlineData("duplicate-probe",typeof(InvalidDataException))]
    [InlineData("missing-result",typeof(InvalidDataException))]
    [InlineData("wrong-owner-shape",typeof(InvalidDataException))]
    [InlineData("duplicate-owner",typeof(InvalidDataException))]
    [InlineData("missing-owner",typeof(SqlWriteDependencyException))]
    [InlineData("locked-owner",typeof(SqlWriteDependencyException))]
    [InlineData("trailing-result",typeof(SqlWriteDependencyException))]
    public void UnsafeOrAmbiguousBatchNeverProvidesAnOwner(string defect,Type error)
    {
        DataTable[] tables=defect switch
        {
            "malformed"=>[Slot(-1),Owner()],
            "unknown"=>[Slot(2),Owner()],
            "empty-probe"=>[Slot(),Owner()],
            "duplicate-probe"=>[Slot(1,1),Owner()],
            "missing-result"=>[Slot(1)],
            "wrong-owner-shape"=>[Slot(1),Owner(wrongShape:true)],
            "duplicate-owner"=>[Slot(1),Owner(rows:2)],
            "missing-owner"=>[Slot(1),Owner(rows:0)],
            "locked-owner"=>[Slot(1),Owner(locked:true)],
            "trailing-result"=>[Slot(1),Owner(),Slot(1)],
            _=>throw new ArgumentOutOfRangeException(nameof(defect))
        };
        using var reader=new DataTableReader(tables);
        Assert.Throws(error,()=>SqlSectionOrderOriginal.DecodeRenameOrderIdentityWithGeneratedSlot(reader,20066,default));
    }

    [Fact]
    public void CanceledBatchNeverProducesAnOwner()
    {
        using var reader=new DataTableReader([Slot(1),Owner()]);
        using var stop=new CancellationTokenSource();
        stop.Cancel();
        Assert.Throws<OperationCanceledException>(()=>
            SqlSectionOrderOriginal.DecodeRenameOrderIdentityWithGeneratedSlot(reader,20066,stop.Token));
    }
}

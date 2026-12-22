using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSystemCopyArithmeticTests
{
    [Theory]
    [InlineData("""{"qty":"=2*3","price":"=0,1+0,2","purchase_price":"=(4+2)/2"}""",true)]
    [InlineData("""{ "price": "=0.3*1" }""",true)]
    [InlineData("""{"qty":"=2+3"}""",false)]
    [InlineData("""{"price":"=A1*2"}""",false)]
    [InlineData("""{"qty":"=2*3","qty":"=3+3"}""",false)]
    [InlineData("""{"QTY":"=2*3"}""",false)]
    [InlineData("""{"qty":null}""",false)]
    [InlineData("""{"qty":"6"}""",false)]
    [InlineData("""{"qty":"=6/0"}""",false)]
    [InlineData("""{"work_price":"=2*3"}""",false)]
    [InlineData("""{"other":{"system":123}}""",false)]
    [InlineData("""["=2*3"]""",false)]
    [InlineData("""{"qty":""",false)]
    public void WholeMapRequiresCanonicalLocalArithmeticAndEveryExactNativeResult(string raw,bool safe)
    {
        Assert.Equal(safe,SqlSystemCopyCommand.CopyFormulaValuesMatch(raw,true,6d,0.3d,3d));
        Assert.False(SqlSystemCopyCommand.CopyFormulaValuesMatch(raw,false,6d,0.3d,3d));
    }

    [Fact]
    public void RoundedPriceMissingScalarOrANonLeafCannotReceiveAFormulaCapability()
    {
        const string formula="""{"price":"=0.1+0.2"}""";
        Assert.True(SqlSystemCopyCommand.CopyFormulaValuesMatch(formula,true,null,0.3d,null));
        Assert.False(SqlSystemCopyCommand.CopyFormulaValuesMatch(formula,true,null,double.BitIncrement(0.3d),null));
        Assert.False(SqlSystemCopyCommand.CopyFormulaValuesMatch(formula,true,null,null,null));
        Assert.False(SqlSystemCopyCommand.CopyFormulaValuesMatch(formula,false,null,0.3d,null));
        foreach (var empty in new string?[]{null,"","{}","[]"})
            Assert.True(SqlSystemCopyCommand.CopyFormulaValuesMatch(empty,false,null,null,null));
    }

    [Fact]
    public void StoredCopyMapKeepsNativeFormulaAndScalarBoundToTheActualDestinationForUndo()
    {
        const string raw="""{"price":"=0.1+0.2"}""";
        var source=Native(44,7,10,raw,0.3d);
        var target=Native(50,84,110,raw,0.3d);
        Assert.NotEqual(target,Native(50,84,110," "+raw,0.3d));
        Assert.NotEqual(target,Native(50,84,110,raw,double.BitIncrement(0.3d)));
        Assert.NotEqual(target,Native(50,84,110,"{}",0.3d));
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var op=Guid.NewGuid();
        var nonce=Guid.NewGuid().ToString("N");
        SqlSectionIdentity Owner(long id) => new(id,21,epoch,"","kp",null,null,null,"",null,null,null,false,true);
        var basis=new SqlSystemCopyCommand.Basis(Owner(44),7,[new(7,null,0)],[new(10,null,0)],source)
            { Destination=new(Owner(50),new("kp","2","2026-02-01","Второе КП"),[]) };
        var copy=SqlSystemCopyCommand.Create(nonce,basis,"Отопление",op,session);
        Assert.NotEqual(copy.Intent.RequestFingerprint,SqlSystemCopyCommand.Create(nonce,basis with
            { NativeDigest=Native(44,7,10," "+raw,0.3d) },"Отопление",op,session).Intent.RequestFingerprint);
        var map=new SqlKpCopyReceiptMap(7,84,[new(7,84)],[new(10,110)],target);
        var payload=map.Encode(copy.Intent,nonce);
        var receipt=new SqlWriteReceipt(copy.Intent,copy.Intent.Changes.Select(w => new SqlWriteAppliedChange(w.Target,w.Expected,w.Desired)))
            { GeneratedIdentity=payload };
        var saved=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var undo=copy.InvertStoredCopy(session,saved,Guid.NewGuid(),payload);
        Assert.True(undo.RemovesCopyWithId(84)); Assert.False(undo.RemovesCopyWithId(7));
        Assert.Equal(50L,undo.Intent.Changes.Single().Target.Id);
        Assert.Contains(undo.Intent.Expectations,e => e.Target.Field=="copy_destination_native" && Equals(e.Expected.Value,target));
        Assert.Throws<SqlWriteDependencyException>(() => copy.InvertStoredCopy(session,saved,Guid.NewGuid(),
            map.WithDestinationProof(Native(50,84,110,raw,0.31d)).Encode(copy.Intent,nonce)));
        Assert.Throws<InvalidOperationException>(() => copy.InvertStoredCopy(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid(),payload));
    }

    [Fact]
    public void StageLinksAreBoundInSourceEvidenceButNeverAllowedOnTheNewCopy()
    {
        var source=Native(44,7,10,"{}",1,100,true);
        Assert.NotEqual(source,Native(44,7,10,"{}",1,101,true));
        Assert.Throws<SqlWriteDependencyException>(() => Native(44,7,10,"{}",1,100,false));
    }

    private static string Native(long doc,long system,long pos,string raw,double scalar,long? link=null,bool stage=false)
    {
        using var owner=new DataTable(); owner.Columns.Add("witness_id",typeof(long)); owner.Columns.Add("object_id",typeof(long));
        owner.Rows.Add(doc,21L);
        using var section=new DataTable(); section.Columns.Add("witness_id",typeof(long)); section.Columns.Add("stage_sys_src",typeof(long));
        section.Rows.Add(system,DBNull.Value);
        using var row=new DataTable(); row.Columns.Add("witness_id",typeof(long)); row.Columns.Add("stage_src",typeof(long));
        row.Columns.Add("formulas",typeof(string)); row.Columns.Add("price",typeof(double)); row.Rows.Add(pos,(object?)link ?? DBNull.Value,raw,scalar);
        using var count=new DataTable(); count.Columns.Add("count",typeof(long)); count.Rows.Add(1L);
        using var reader=new DataTableReader([owner,section,row,count]);
        return SqlKpCopyDestinationProof.ReadNativeGraph(reader,doc,[system],[pos],default,verifyPhysicalCount:true,stageSource:stage);
    }
}

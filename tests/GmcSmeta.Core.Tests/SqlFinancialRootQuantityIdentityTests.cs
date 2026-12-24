using GmcSmeta.Core.Db;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFinancialRootQuantityIdentityTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);

    [Theory]
    [InlineData("literal")]
    [InlineData("formulaOnly")]
    [InlineData("priorQty")]
    [InlineData("priorMap")]
    [InlineData("unrelatedKey")]
    [InlineData("nativeMap")]
    [InlineData("foreignRow")]
    [InlineData("catalog")]
    [InlineData("child")]
    [InlineData("owner")]
    [InlineData("duplicate")]
    public void OwnQuantityKeepsOnlyExactNativeLogicalKeyPatch(string mode)
    {
        var owner=new SqlSectionIdentity(12,14,Guid.NewGuid(),"kp","kp",55L,null,null,"",null,"1","0",false,true,null,null);
        var root=new Row(1,11,null,null,false,V("root"),V("m"),V(71L),V(5d),V(null),V(null),
            V("{\"qty\":\"=2+3\",\"price\":\"=8+2\",\"x\":7}"));
        var untouched=root with {Id=2,Parent=mode=="child"?1L:null};
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,[root,untouched]){EstimateCells=true};
        var next=SqlFormulaKeyEvidence.Patch(root.Formulas,"qty",SqlFormulaKeyEvidence.Read(root.Formulas,"qty"),V(null));
        if(mode=="unrelatedKey")next=V("{\"price\":\"=8+3\",\"x\":7}");
        var qty=new SqlWriteAppliedChange(new(SqlWriteEntity.Position,1,"qty"),
            mode=="priorQty"?V(Math.BitIncrement(5d)):root.Quantity,V(mode=="formulaOnly"?5d:7.12500001d));
        var formulas=new SqlWriteAppliedChange(new(SqlWriteEntity.Position,mode=="foreignRow"?2:1,"formulas"),
            mode=="priorMap"?V("{}"):root.Formulas,next);
        var native=root with {Quantity=qty.After,Formulas=mode=="nativeMap"?V("{}"):next,
            Catalog=mode=="catalog"?V(72L):root.Catalog};
        (Row,SqlWriteAppliedChange,SqlWriteAppliedChange)[] changes=mode=="duplicate"?
            [(native,qty,formulas),(native,qty,formulas)]:[(native,qty,formulas)];
        var result=original.AfterOwnFinancialRootQuantities(Nonce,mode=="owner"?owner with {CompanyId=56L}:owner,changes);
        if(mode is not ("literal" or "formulaOnly")){Assert.Null(result);return;}
        Assert.NotNull(result);Assert.Equal(native,result.Rows[1]);Assert.Same(untouched,result.Rows[2]);
        Assert.Same(root,original.Rows[1]);Assert.Equal(V("\"=8+2\""),SqlFormulaKeyEvidence.Read(result.Rows[1].Formulas,"price"));
        Assert.Null(SqlFormulaKeyEvidence.Read(result.Rows[1].Formulas,"qty").Value);
    }
}

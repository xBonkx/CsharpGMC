using GmcSmeta.Core.Db;
using Row = GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAddressedLinkedSaleIdentityTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);

    [Theory]
    [InlineData("literal")]
    [InlineData("unchanged")]
    [InlineData("inverse")]
    [InlineData("blankInverse")]
    [InlineData("rawPrice")]
    [InlineData("priorMap")]
    [InlineData("nativeMap")]
    [InlineData("wrongTarget")]
    [InlineData("foreignRow")]
    [InlineData("quantity")]
    [InlineData("catalog")]
    [InlineData("child")]
    [InlineData("owner")]
    [InlineData("duplicate")]
    public void OwnLinkedSaleKeepsNativeIdentityAndExactMapPostimage(string mode)
    {
        var owner=new SqlSectionIdentity(12,14,Guid.NewGuid(),"kp","kp",55L,null,null,"",null,"1","0",false,true,null,null);
        var map=mode switch {"inverse" or "blankInverse"=>V("{}"),"unchanged"=>V("{\"qty\":\"=2+3\",\"x\":7}"),_=>V(null)};
        var next=mode switch {"inverse"=>V(null),"blankInverse"=>V(" "),"unchanged"=>map,_=>V("{}")};
        var root=new Row(1,11,null,null,false,V("root"),V("m"),V(71L),V(5d),V(null),V(null),map);
        var untouched=root with {Id=2,Parent=mode=="child"?1L:null};
        var original=new SqlEstimateIdentityOriginal(Nonce,owner,[root,untouched]){EstimateCells=true};
        // The addressed command and complete journal separately verify the
        // typed price and raw-map receipt, including the inverse of NULL.
        var price=new SqlWriteAppliedChange(new(SqlWriteEntity.Position,1,mode=="wrongTarget"?"qty":"price"),V(4d),
            mode=="inverse"?V(null):V(2.67500049d));
        var formulas=new SqlWriteAppliedChange(new(SqlWriteEntity.Position,mode=="foreignRow"?2:1,"formulas"),
            mode=="priorMap"?V("{} "):map,next);
        var native=root with {Formulas=mode=="nativeMap"?V("{} "):next,
            Quantity=mode=="quantity"?V(7d):root.Quantity,Catalog=mode=="catalog"?V(72L):root.Catalog};
        var actualPrice=mode=="rawPrice"?V(2.675d):price.After;
        (Row,SqlWriteValue,SqlWriteAppliedChange,SqlWriteAppliedChange)[] changes=mode=="duplicate"?
            [(native,actualPrice,price,formulas),(native,actualPrice,price,formulas)]:[(native,actualPrice,price,formulas)];
        var result=original.AfterOwnAddressedLinkedSales(Nonce,mode=="owner"?owner with {CompanyId=56L}:owner,changes);
        if(mode is not ("literal" or "unchanged" or "inverse" or "blankInverse")){Assert.Null(result);return;}
        Assert.NotNull(result);Assert.Equal(native,result.Rows[1]);Assert.Same(untouched,result.Rows[2]);
        Assert.Same(root,original.Rows[1]);Assert.Equal(next,result.Rows[1].Formulas);
        if(mode=="unchanged")Assert.Same(original,result);
    }
}

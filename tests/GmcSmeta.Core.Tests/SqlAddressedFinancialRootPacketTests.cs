using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlAddressedFinancialRootPacketTests
{
    [Theory]
    [InlineData(true,true)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(false,false)]
    public void SameOwnerAndAbsenceProofPrecedeOneExactNativeOperandSet(bool estimateCells,bool includeQuantity)
    {
        var owner=estimateCells?SqlSectionOrderOriginal.EstimateCellIdentitySql:SqlFinancialGraphOriginal.IdentitySql;
        var guard=SqlFinancialGraphCommand.DirectCompanyQuantitySql(lockAbsence:true,exactPosition:true,retainedRootPlan:true);
        var packet=SqlFinancialGraphCommand.AddressedFinancialRootProofSql(guard,estimateCells,includeQuantity);
        var point=SqlMaterialMarkupOriginal.PointOperandSql(includeQuantity);
        const string separator="\nIF @@ROWCOUNT <> 1 RETURN;\n";
        Assert.Equal(owner+separator+guard+separator+point,packet);
        Assert.Contains("p WITH(UPDLOCK,HOLDLOCK)",guard);
        Assert.Contains("pr.id<>@retainedRootPlan",guard);
        Assert.Contains("p.id=@position",guard);
        Assert.Contains("c.id=@owner",point);
        Assert.Contains("p.id=@position",point);
        Assert.Contains("LEFT JOIN dbo.procurement pr WITH (HOLDLOCK)",point);
        Assert.DoesNotContain("@targets",point);
        Assert.DoesNotContain("x.t.value",point);
        var bulk=SqlMaterialMarkupOriginal.MaterialOperandSql(false,includeQuantity);
        Assert.Equal(bulk[..bulk.IndexOf("FROM",StringComparison.Ordinal)],
            point[..point.IndexOf("FROM",StringComparison.Ordinal)]);
        Assert.Equal(includeQuantity,point.Contains("pr.id,pr.cost_price,p.id,p.qty ",StringComparison.Ordinal));
    }

    private static readonly string[] Names=["epoch","system_id","object_id","name","unit","catalog_item_id",
        "price","contract_name","system_name","form","purchase_price","formulas","procurement_id","fact","id","qty"];

    [Fact]
    public void PointDecoderPreservesExactNativeScalarsMapNullFactAndQty()
    {
        object?[] row=[Guid.NewGuid(),2L,3L,"Part","unit",4L,Math.BitIncrement(8d),"Doc","Section","kp",
            Math.BitIncrement(3d),"{\"qty\":null}",77L,null,31L,Math.BitIncrement(2d)];
        using var native=ScriptedReader.Of((Names,[row]));
        var value=SqlMaterialMarkupOriginal.DecodePointOperand(native,1,31,includeQuantity:true);
        Assert.Equal(31L,value.PositionId);
        Assert.Equal(77L,value.ProcurementId);
        Assert.Equal(SqlWriteValue.From(null),value.Fact);
        Assert.Equal(SqlWriteValue.From(row[6]),value.Sale.Price);
        Assert.Equal(SqlWriteValue.From(row[10]),value.Plan.Price);
        Assert.Equal(SqlWriteValue.From(row[11]),value.Plan.Formulas);
        Assert.Equal(SqlWriteValue.From(row[15]),value.Quantity);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("wrong-position")]
    [InlineData("missing-qty")]
    [InlineData("extra-qty")]
    public void PointDecoderRejectsMissingDuplicateWrongRootOrColumnShape(string mode)
    {
        object?[] row=[Guid.NewGuid(),2L,3L,"Part","unit",4L,8d,"Doc","Section","kp",3d,"{}",77L,null,31L,2d];
        if(mode=="wrong-position")row[14]=32L;
        var names=mode=="missing-qty"?Names[..^1]:Names;
        if(mode=="missing-qty")row=row[..^1];
        object?[][] rows=mode switch {"missing"=>[], "duplicate"=>[row,row], _=>[row]};
        using var native=ScriptedReader.Of((names,rows));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialMarkupOriginal.DecodePointOperand(native,1,31,includeQuantity:mode!="extra-qty"));
    }
}

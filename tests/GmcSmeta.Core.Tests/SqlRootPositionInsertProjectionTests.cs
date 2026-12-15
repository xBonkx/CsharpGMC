using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlRootPositionInsertProjectionTests
{
    [Theory]
    [InlineData(false, "exact", true)]
    [InlineData(true, "exact", true)]
    [InlineData(false, "contract", false)]
    [InlineData(false, "system", false)]
    [InlineData(false, "order", false)]
    [InlineData(false, "null-order", false)]
    [InlineData(false, "stage", false)]
    [InlineData(false, "null-outside", false)]
    [InlineData(false, "existing", false)]
    [InlineData(false, "missing-native", false)]
    [InlineData(false, "missing-display", false)]
    [InlineData(true, "parent", false)]
    [InlineData(true, "display-parent", false)]
    public void FocusRequiresAVisibleNewNativeIdForThePlannedInsertion(bool component, string drift, bool expected)
    {
        const int contract=41, system=17, existing=51, generated=72;
        var identity=new SqlSectionIdentity(contract,8,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var zero=SqlWriteValue.From(0);
        var basis=new SqlRootPositionInsertCommand.Original(identity,system,"Section","Estimate",zero,zero,zero,
            Members:[new(existing,null,0,null,false)]);
        int? parent=component?existing:null;
        var command=SqlRootPositionInsertCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),basis,
            Guid.NewGuid(),Guid.NewGuid(),parentPositionId:parent);
        var id=drift=="existing"?existing:generated;
        var row=new EstimateRow(RowKind.Position,1,999,id,component,"","","шт",1,0,0,null,false,"")
        { SystemId=system, ParentPositionId=drift=="display-parent"?null:parent };
        IReadOnlyList<EstimateRow> visible=drift=="missing-display"?[]:[row];
        var document=new EstimateDocument(drift=="contract"?contract+1:contract,"","","","","",22,false,false,"",
            1,visible.Count,visible,visible,new(contract,"kp","",22,0,0,0,0,0,visible.Count))
        {
            NativePositionOrders=drift=="missing-native"?null:new Dictionary<int,(int,int?,int?,long?,bool?)>
            {
                [id]=(drift=="system"?system+1:system,drift=="parent"?null:parent,
                    drift=="null-order"?null:drift=="order"?2:1,drift=="stage"?9L:null,drift=="null-outside"?null:false)
            }
        };
        Assert.Equal(expected,command.MatchesCreatedPositionProjection(document,id));
    }
}

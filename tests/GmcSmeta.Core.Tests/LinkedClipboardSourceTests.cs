using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Command=GmcSmeta.Core.Db.SqlRootPositionInsertCommand;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedClipboardSourceTests
{
    private static EstimateRow Row(int id,int sort,int? parent=null) =>
        new EstimateRow(RowKind.Position,parent.HasValue?2:1,sort,id,parent.HasValue,"","Материал "+id,"шт",3m,
            parent.HasValue?0m:2m,parent.HasValue?0m:6m,null,false,"")
        {SystemId=7,ParentPositionId=parent};

    [Fact]
    public void LinkedSelectionRetainsTwoDistinctNativeSourceFamiliesAndDoesNotInventParentIds()
    {
        var root=Row(18,1); var child=Row(19,2,18);
        var other=Row(20,3);
        var header=new EstimateRow(RowKind.System,0,0,0,false,"","Раздел","",0,0,0,null,false,""){SystemId=7};
        var native=new Dictionary<int,(int SystemId,int? ParentId,int? Order,long? StageSource,bool? Outside)>
            { [18]=(7,null,0,81,false),[19]=(7,18,1,82,false),[20]=(7,null,2,83,false) };
        var source=new EstimateDocument(42,"","","","","",20,true,false,"",1,3,[header,root,child,other],
            new EstimateReader.OpeningPositions([root,child,other],false),
            new(42,"kp","",20,0,0,0,0,0,3))
        {NativePositionOrders=native,NativeSectionSources=new Dictionary<int,long?>{[7]=30}};
        CopiedRow Bare(EstimateRow row,IReadOnlyList<CopiedChild>? parts=null)=>
            new(row.Name,row.Unit,row.Qty,row.Price,row.PurchasePrice,row.Note,row.Formulas,parts);
        var selected=new[]{(root,Bare(root,[new(child.Name,child.Unit,child.Qty,child.Note)])),(other,Bare(other))};
        var shape=Command.FirstFormulaOriginal.LinkedClipboardShape(source,selected);
        Assert.Equal(new[]{18,19},shape.Families[0].Ids);
        Assert.Equal(new long[]{81,82},shape.Families[0].Links);
        Assert.Equal(new long[]{83},shape.Families[1].Links);
        Assert.Equal(new SqlSystemCopyCommand.Position[]{new(18,null,0,7,81),new(19,18,1,7,82),new(20,null,2,7,83)},shape.Positions);
        Assert.Throws<SqlWriteDependencyException>(()=>Command.FirstFormulaOriginal.LinkedClipboardShape(source,selected.Reverse().ToArray()));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.FirstFormulaOriginal.LinkedClipboardShape(source,[(root,Bare(root)),selected[1]]));
        Assert.Throws<SqlWriteDependencyException>(()=>Command.FirstFormulaOriginal.LinkedClipboardShape(source,[(root with {},selected[0].Item2),selected[1]]));
        foreach(var bad in new (int,int?,int?,long?,bool?)[]{(7,18,1,null,false),(7,18,1,81,false),(8,18,1,82,false),(7,18,1,82,true)})
        {
            var changed=native.ToDictionary(); changed[19]=bad;
            Assert.Throws<SqlWriteDependencyException>(()=>Command.FirstFormulaOriginal.LinkedClipboardShape(source with {NativePositionOrders=changed},selected));
        }
    }

    [Fact]
    public void NativeLinkedCopyIsFrozenAtCtrlCWithOwnerLinkClosureAndOrdinaryTypedPaste()
    {
        var source=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.Linked.cs");
        Assert.Contains("checkpoint.Cursor.Version!=shown.Version",source);
        Assert.Contains("SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,owner.ContractId,ct)!=owner",source);
        Assert.Contains("src.id=p.stage_src AND src.id=e.stage_src",source);
        Assert.Contains("src.parent_id=parent.stage_src",source);
        Assert.Contains("child.parent_id=e.id",source);
        Assert.Contains("EstimateReader.ExactClipboardFloat",source);
        Assert.Contains("CopyFormulaValuesMatch",source);
        Assert.DoesNotContain("UPDATE dbo.positions",source);
        Assert.DoesNotContain("INSERT INTO dbo.positions",source);
        var ui=AppResourceSource.ReadSource("EstimateView.Clipboard.cs");
        Assert.Contains("await SqlRootPositionInsertCommand.FirstFormulaOriginal.CaptureLinkedAsync",ui);
        Assert.Contains("if(!SameSource()) return;",ui);
        var paste=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlRootPositionInsertCommand.Clipboard.cs");
        Assert.Contains("clipboard_linked_position",paste);
        Assert.Contains("clipboard_linked_source",paste);
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL",paste);
    }
}

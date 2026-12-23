using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlExcelNewSectionTests
{
    private static ExcelImportBlock Sample()
    {
        var b=new ExcelImportBlock { Sheet="Лист", FirstRow=2,LastRow=6 };
        var s=new ExcelImportSection { Name=" Новый раздел " };
        s.Positions.Add(new() { Name="Шкаф", Unit="шт.", Quantity=1, Price=200, SourceRow=3 });
        s.Positions.Add(new() { Name="Насос", Unit="шт.", Quantity=2, Price=100, SourceRow=5 });
        b.Sections.Add(s);
        return b;
    }

    private static ExcelExistingDifference[] Diff(ExcelImportBlock b)=>ExcelExistingUpdatePlan.Flatten([b]).Select(s=>
        new ExcelExistingDifference { Kind=ExcelExistingChangeKind.Conflict,Existing=null,Source=s,Explanation="новый раздел" }).ToArray();

    [Fact]
    public void WholeSectionUsesOnlyExactUnmatchedOrdinalsInAnUnoccupiedNativePath()
    {
        var b=Sample(); var diff=Diff(b);
        Assert.True(SqlExcelAppendCommand.IsNewOrdinarySection(b,diff,[new(14,null,"старый",null)]));
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,diff[..1],[]));
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,diff,[new(14,null,"НОВЫЙ  РАЗДЕЛ",null)]));
        b.Sections[0].Name="Родитель / Подраздел";diff=Diff(b);
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,diff,[new(8,3,"Подраздел","Родитель")]));
        b.Sections[0].Name="Новое имя";
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,diff,[])); // old published rows
        b.Sections[0].Positions[0].Extra["position_id"]="123";
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,Diff(b),[]));
        b.Sections[0].Positions[0].Extra.Clear();
        b.Sections[0].Positions[1].Name=" ШКАФ ";
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,Diff(b),[]));
        b.Sections[0].Positions[0].Children.Add(new() { Name="Крепёж",SourceRow=6 });
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,Diff(b),[]));
    }

    [Fact]
    public void WholeBlockAdmitsRepeatedCatalogKeyAcrossRootsButRefusesAnyOccupiedSectionOrUnownedRow()
    {
        var b=Sample(); var second=new ExcelImportSection { Name="Щитовая" };
        second.Positions.Add(new() { Name="Шкаф", Unit="шт.", Quantity=4, Price=200, SourceRow=6 });
        b.Sections.Add(second);
        Assert.True(SqlExcelAppendCommand.IsNewOrdinarySection(b,Diff(b),[]));
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,Diff(b),[new(14,null," щитовая ",null)]));
        second.Positions[0].SourceRow=3;
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,Diff(b),[]));
        second.Positions[0].SourceRow=6; second.Name="НОВЫЙ  РАЗДЕЛ";
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,Diff(b),[]));
        second.Name="Щитовая"; second.Parent="Другое";
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,Diff(b),[]));
        second.Parent=""; second.Positions[0].Extra["gmc_position_id"]="11";
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(b,Diff(b),[]));
    }

    [Fact]
    public void MultiRootReceiptBindsEverySectionBoundaryAndActualOrdinalWithoutConflatingTableIds()
    {
        var intent=Intent();var nonce=Guid.NewGuid().ToString("N");var request=new SqlWriteGeneratedIds.RequestIdentity(intent);
        var proof=new SqlExcelAppendCommand.SectionProof([71,31,31,52,71,16],3,14,new string('C',64),new string('D',64));
        var stored=SqlExcelAppendCommand.PackSection(intent,nonce,proof,[1,3]);
        var read=SqlExcelAppendCommand.UnpackSection(stored,request,nonce,6,[1,3]);
        Assert.Equal(proof.Ids,read.Ids);
        Assert.Equal((proof.Order,proof.Audit,proof.Graph,proof.AuditDigest),(read.Order,read.Audit,read.Graph,read.AuditDigest));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored,request,nonce,6,[3,1]));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored,request,nonce,6));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,proof,[0,4]));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,proof with { Ids=[71,71,31,52,71,16] },[1,3]));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,proof with { Ids=[71,31,31,52,31,16] },[1,3]));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,proof with {Order=int.MaxValue},[1,3]));
        // A single old artifact has identical bytes, even when its section ID matches a row ID.
        var old=proof with { Ids=[71,31,71] };
        Assert.Equal(SqlExcelAppendCommand.PackSection(intent,nonce,old),SqlExcelAppendCommand.PackSection(intent,nonce,old,[2]));
        Assert.Equal(SqlWriteGeneratedIds.Encode(intent,nonce,old.Ids,independentParent:true),
            SqlWriteGeneratedIds.Encode(intent,nonce,old.Ids,firstNamespaceCount:1));
    }

    [Fact]
    public void NativeInverseBuildsAllOwnersAndRanksFromTheProtectedInputNotFromLiveSelection()
    {
        var shape=SqlKpCopyUndoSql.AppendedShape([71,31,31,52,71,16],4,[1,3]);
        Assert.Equal(new[]{(71L,4),(31L,5)},shape.Sections.Select(x=>(x.Id,x.Order)));
        Assert.Equal(new[]{(31L,71L,0),(52L,31L,0),(71L,31L,1),(16L,31L,2)},shape.Rows.Select(x=>(x.Id,x.SystemId,x.Order)));
        Assert.All(shape.Rows,p=>Assert.Null(p.ParentId));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedShape([71,31,52,31],4,[2,1]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedShape([71,31,52,52],4,[1,1]));
        var sql=SqlKpCopyUndoSql.BuildSystemRemovalSql(flatRoots:true);
        Assert.Contains("WHERE m.parent_id IS NULL AND sy.contract_id=@doc",sql);
        Assert.Contains("IF @@ROWCOUNT<>@systemCount THROW",sql);
        Assert.Contains("IF @@ROWCOUNT<>0 THROW",sql);
        Assert.DoesNotContain("WHERE m.id=@target",sql);
        Assert.Contains("WHERE m.id=@target",SqlKpCopyUndoSql.SystemRemovalSql);
    }

    private static SqlWriteIntent Intent(Guid? session=null,Guid? epoch=null)=>new(Guid.NewGuid(),session??Guid.NewGuid(),
        SqlExcelAppendCommand.FixtureKind,[new(new(SqlWriteEntity.Contract,41,"excel_append_operation"),
            SqlWriteValue.From(null),SqlWriteValue.From("ordinary"))],protocolEpoch:epoch??Guid.NewGuid());

    [Fact]
    public void GeneratedProofKeepsInputOrderAndExactAuditAndRejectsOtherReceiptAndSession()
    {
        var intent=Intent();var nonce=Guid.NewGuid().ToString("N");
        var proof=new SqlExcelAppendCommand.SectionProof([18,30,18],7,41,new string('A',64),new string('B',64));
        var stored=SqlExcelAppendCommand.PackSection(intent,nonce,proof);
        var id=new SqlWriteGeneratedIds.RequestIdentity(intent);
        var saved=SqlExcelAppendCommand.UnpackSection(stored,id,nonce,3);
        Assert.Equal(proof.Ids,saved.Ids);
        Assert.Equal((7,41L,proof.Graph,proof.AuditDigest),(saved.Order,saved.Audit,saved.Graph,saved.AuditDigest));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored,id,nonce,2));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored[..^1],id,nonce,3));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored,id,Guid.NewGuid().ToString("N"),3));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored,id with { ClientSessionId=Guid.NewGuid() },nonce,3));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored,id with { OperationId=Guid.NewGuid() },nonce,3));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored,id with { ProtocolEpoch=Guid.NewGuid() },nonce,3));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,proof with { Ids=[18,42,42] }));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,proof with { Ids=[18,0] }));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,proof with { Order=-1 }));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,proof with { Audit=0 }));
    }

    [Fact]
    public void CaptureOriginalAuditUsesActualOutputAndDoesNotMutateTheOrdinaryAuditCommand()
    {
        const string key="ExcelAppend|лист|3-5";
        var legacy=Assert.Single(Assert.Single(SqlServerExcelAppend.BuildAuditBatches([key],5,8,"сметчик",default)));
        var typed=Assert.Single(Assert.Single(SqlServerExcelAppend.BuildAuditBatches([key],5,8,"сметчик",default,captureAudit:true)));
        Assert.DoesNotContain("OUTPUT",legacy.CommandText);
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.ts",typed.CommandText);
        Assert.Contains("INTO #excel_append_audit",typed.CommandText);
        Assert.Equal(key,typed.Parameters["@details"].Value);
        Assert.Equal(legacy.Parameters["@obj"].Value,typed.Parameters["@obj"].Value);
    }
}

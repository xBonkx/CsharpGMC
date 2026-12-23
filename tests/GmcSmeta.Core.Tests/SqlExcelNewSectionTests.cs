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

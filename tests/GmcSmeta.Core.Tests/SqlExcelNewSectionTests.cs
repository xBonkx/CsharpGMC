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
    public void UnusableFormulaCacheRefusesAppendEvenWhenVisibleNumericRowsAndChecksLookValid()
    {
        var block=Sample();
        Assert.True(SqlExcelAppendCommand.IsNewOrdinarySection(block,Diff(block),[]));
        block.HasUnusableFormulaCache=true;
        block.Checks.Clear(); // a stale numeric cache can still appear to match all totals
        Assert.False(SqlExcelAppendCommand.IsNewOrdinarySection(block,Diff(block),[]));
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

    private static (ExcelImportBlock Block,ExcelExistingDbRow Old) MixedBlock()
    {
        var b=Sample(); var section=new ExcelImportSection { Name="Оборудование" };
        section.Positions.Add(new() { Name="Щит ЩР",Number="1",Unit="шт.",Quantity=2.5m,
            Price=77m,PurchasePrice=52m,Note="Ручная строка",SourceRow=2 });
        b.Sections.Insert(0,section);
        return (b,new ExcelExistingDbRow(120,14,null,section.Name,"","1","Щит ЩР","шт.",2.5m,77m,52m,null,
            "Ручная строка","",null,"{}",false,false,false));
    }

    private static SqlExcelAppendCommand.SectionSelection? SelectMixed(ExcelImportBlock b,
        params ExcelExistingDbRow[] existing)
    {
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),existing,
            ExcelExistingUpdatePlan.Flatten([b]),["Оборудование"]);
        return SqlExcelAppendCommand.SelectNewSections(b,plan.Differences,[new(14,null,"Оборудование",null)]);
    }

    [Fact]
    public void ActualMatcherKeepsTheManualTargetOutOfTheWriteAndPreservesTheFullBlockAudit()
    {
        var (b,old)=MixedBlock();
        var result=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(b,old));
        var kept=Assert.Single(result.Kept);
        Assert.Equal((1,2,14L,120L),(kept.Source.Ordinal,kept.Source.SourceRow,kept.Existing.SystemId,kept.Existing.Id));
        var newRoot=Assert.Single(result.Added.Sections);
        Assert.Equal(b.Sections[1].Name,newRoot.Name);
        Assert.Equal(new[]{3,5},newRoot.Positions.Select(p=>p.SourceRow));
        Assert.Equal(SqlServerExcelAppend.ValidateInput("файл.xlsx",[b],default).Single(),
            SqlServerExcelAppend.ValidateInput("файл.xlsx",[result.Added],default).Single());
        b.Sections[1].Positions[0].Quantity=99m;
        Assert.Equal(1m,newRoot.Positions[0].Quantity); // detached before admission
        b.Sections.RemoveAt(1);
        Assert.Null(SelectMixed(b,old)); // nothing new to write
    }

    [Fact]
    public void AppendAfterExactImportedRowKeepsItsPricesAndNoteAndOnlyUndoesNewIds()
    {
        var (block,row)=MixedBlock();
        var old=row with {IsImported=true,SourceRow=2,ExtraJson=ExcelSourceIdentity.Initial("{}",row.Name,row.Quantity),
            Price=123.25m,PurchasePrice=null,WorkPrice=0m,Note="Ручная пометка коллеги"};
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[old],
            ExcelExistingUpdatePlan.Flatten([block]),["Оборудование"]);
        var diff=Assert.Single(plan.Differences,d=>d.Existing is not null);
        Assert.True(diff.ReferenceOnlyPriceNoteDifference);
        Assert.False(diff.SafeToApply);
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,old));
        Assert.Equal(old,Assert.Single(selected.Kept).Existing);
        Assert.Equal(1,selected.Added.Sections.Count);
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        var inverse=SqlKpCopyUndoSql.AppendedShape([71,122,123],6,layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal(new[]{122L,123L},inverse.Rows.Select(x=>x.Id));
        var manual=old with {Quantity=row.Quantity+1};
        var retained=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,manual));
        Assert.True(Assert.Single(retained.Kept).RetainsOrdinaryValues);
        Assert.Equal(manual,Assert.Single(retained.Kept).Existing);
        Assert.Null(retained.ChangedOrdinals);
        foreach(var blocked in new[]{ old with {Quantity=row.Quantity+1,ExtraJson=ExcelSourceIdentity.Initial("{}",old.Name,99m)},old with {SourceRow=8},
            old with {ExtraJson=ExcelSourceIdentity.Initial("{}",old.Name,99m)},old with {HasSignedAct=true},
            old with {HasDependencies=true},old with {Formulas="{\"qty\":\"=2\"}"} })
            Assert.Null(SelectMixed(block,blocked));
        Assert.Null(SelectMixed(block,old,old with {Id=121}));
    }

    [Fact]
    public void KnownCatalogKeyForNewRootUsesTheSameStagedIdentityWhileManualOriginalValuesStayOutsideUndo()
    {
        var (block,row)=MixedBlock();
        block.Sections.RemoveAt(1);
        var original=row with {IsImported=true,SourceRow=2,ExtraJson=ExcelSourceIdentity.Initial("{}",row.Name,row.Quantity),
            Name="Ручная маркировка ЩР",Quantity=7m,Price=123.25m,PurchasePrice=null,WorkPrice=0m,Note="Ручная пометка коллеги"};
        var added=new ExcelImportPosition {Name="ШКАФ   X",Unit="ШТ.",Number="2",Quantity=1,Price=200,SourceRow=5};
        block.Sections[0].Positions.Add(added);
        var selection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,original));
        var kept=Assert.Single(selection.Kept);
        Assert.True(kept.RetainsOrdinaryValues);
        Assert.Equal(original,kept.Existing);
        Assert.Null(selection.ChangedOrdinals);
        Assert.Equal(new[]{14L},selection.ExistingSections);
        var catalogKey=Catalog.Key("Шкаф X","шт");
        Assert.Equal(catalogKey,Assert.Single(SqlExcelAppendCommand.SpecificationCatalogKeys(selection.Added)));
        Assert.Null(SqlExcelAppendCommand.PlanCatalogCreations(selection.Added,[])); // exact existing native key, never create a second card
        using var stage=SqlServerExcelPositionBatch.NewTable();
        int index=0;long chars=0;
        SqlServerExcelPositionBatch.AddSectionRows(stage,14,Assert.Single(selection.Added.Sections),ref index,ref chars,_=>throw new InvalidOperationException(),default);
        var staged=Assert.Single(stage.Rows.Cast<System.Data.DataRow>());
        Assert.Equal(catalogKey,staged["catalog_key"]);
        Assert.Equal(added.Name,staged["name"]);
        Assert.Equal(added.Unit,staged["unit"]);
        var inverse=SqlKpCopyUndoSql.AppendedRootsShape([new(14,12)],[122],[1]);
        Assert.Equal(122L,Assert.Single(inverse).Id);
        Assert.DoesNotContain(inverse,p=>p.Id==original.Id);
        // Neither the manually changed amount nor a similar alias proves a replacement
        // when the workbook itself changes its original quantity or the physical row.
        block.Sections[0].Positions[0].Quantity=3m;
        Assert.Null(SelectMixed(block,original));
        block.Sections[0].Positions[0].Quantity=row.Quantity;
        Assert.Null(SelectMixed(block,original with {SourceRow=8}));
        Assert.Null(SelectMixed(block,original,original with {Id=121,ExtraJson=ExcelSourceIdentity.Initial("{}","Сосед",2m)}));
    }

    [Fact]
    public void OneExactNewOrdinaryRootInExistingSectionOwnsNoExistingRowsOrSection()
    {
        var (block,old)=MixedBlock();
        block.Sections.RemoveAt(1);
        var added=new ExcelImportPosition {Name="Автомат",Unit="шт.",Number="2",Quantity=1,Price=200,SourceRow=5};
        block.Sections[0].Positions.Add(added);
        var selection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,old));
        Assert.Equal(new[]{14L},selection.ExistingSections);
        Assert.Equal(old,Assert.Single(selection.Kept).Existing);
        var chosen=Assert.Single(Assert.Single(selection.Added.Sections).Positions);
        Assert.Equal((added.Name,added.SourceRow),(chosen.Name,chosen.SourceRow));
        Assert.Equal(SqlServerExcelAppend.ValidateInput("файл.xlsx",[block],default).Single(),
            SqlServerExcelAppend.ValidateInput("файл.xlsx",[selection.Added],default).Single());
        // The reused proof has separate owner and row namespaces, including coincident IDs.
        var intent=Intent();var nonce=Guid.NewGuid().ToString("N");
        var proof=new SqlExcelAppendCommand.SectionProof([14,14],9,41,new string('A',64),new string('B',64));
        var stored=SqlExcelAppendCommand.PackSection(intent,nonce,proof,[1]);
        var read=SqlExcelAppendCommand.UnpackSection(stored,new(intent),nonce,2,[1]);
        Assert.Equal(proof.Ids,read.Ids);Assert.Equal((9,41L),(read.Order,read.Audit));

        Assert.Null(SelectMixed(block,old with {Quantity=99m}));
        Assert.Null(SelectMixed(block,old with {HasSignedAct=true}));
        Assert.Null(SelectMixed(block,old,old with {Id=121,Name=added.Name,Number="8"}));
        added.Children.Add(new(){Name="Деталь",Unit="шт.",Quantity=1,SourceRow=6});
        var family=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,old));
        Assert.Equal(new[]{0,1},SqlExcelAppendCommand.DescribeFamilies(family.Added).ParentOrdinals);
        added.Children.Clear();
        block.Sections[0].Positions.Add(new(){Name="Ещё",Unit="шт.",Quantity=1,SourceRow=6});
        Assert.Equal(2,Assert.Single(Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,old)).Added.Sections).Positions.Count);
        block.Sections.Add(Sample().Sections[0]);
        Assert.Null(SelectMixed(block,old)); // reused physical source row remains ambiguous
    }

    [Fact]
    public void ExistingSectionPacketRetainsEveryOrdinaryRootOrdinalAndDeletesOnlyOwnGeneratedShape()
    {
        var (block,old)=MixedBlock();
        block.Sections.RemoveAt(1);
        block.Sections[0].Positions.Add(new(){Name="Автомат",Unit="шт.",Number="2",Quantity=1,SourceRow=4});
        block.Sections[0].Positions.Add(new(){Name="Рубильник",Unit="шт.",Number="3",Quantity=2,SourceRow=5});
        var result=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,old));
        Assert.Equal(new[]{14L},result.ExistingSections);
        Assert.Equal(old,Assert.Single(result.Kept).Existing);
        Assert.Equal(new[]{("Автомат",4),("Рубильник",5)},Assert.Single(result.Added.Sections).Positions.Select(p=>(p.Name,p.SourceRow)));
        Assert.Equal(SqlServerExcelAppend.ValidateInput("файл.xlsx",[block],default).Single(),
            SqlServerExcelAppend.ValidateInput("файл.xlsx",[result.Added],default).Single());

        // OUTPUT order is bound by the protected ordinal map, not by numeric ID order.
        var intent=Intent();var nonce=Guid.NewGuid().ToString("N");
        var proof=new SqlExcelAppendCommand.SectionProof([14,71,14],19,41,new string('A',64),new string('B',64));
        var stored=SqlExcelAppendCommand.PackSection(intent,nonce,proof,[2]);
        var read=SqlExcelAppendCommand.UnpackSection(stored,new(intent),nonce,3,[2]);
        var shape=SqlKpCopyUndoSql.AppendedRootsShape(read.Ids[0],read.Ids[1..],read.Order);
        Assert.Equal(new[]{(71L,14L,19),(14L,14L,20)},shape.Select(p=>(p.Id,p.SystemId,p.Order)));
        Assert.All(shape,p=>Assert.Null(p.ParentId));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsShape(14,[71,71],19));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsShape(14,[71,14],int.MaxValue));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored,new(intent),nonce,2,[1]));

        // Existing root sections share one receipt, while each keeps its own native order.
        // The second section must not be dropped or become a generated system.
        var other=new ExcelImportSection{Name="Другая система"};
        other.Positions.Add(new(){Name="Шина",Unit="шт.",Quantity=3,SourceRow=6});
        block.Sections.Add(other);
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[old],
            ExcelExistingUpdatePlan.Flatten([block]),["Оборудование","Другая система"]);
        var across=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,
            [new(14,null,"Оборудование",null),new(15,null,"Другая система",null)]));
        Assert.Equal(new[]{14L,15L},across.ExistingSections);
        Assert.Equal(new[]{2,1},SqlExcelAppendCommand.DescribeFamilies(across.Added).RowsPerSection);
        Assert.Equal("Шина",Assert.Single(across.Added.Sections[1].Positions).Name);
        Assert.Equal(old,Assert.Single(across.Kept).Existing);
        var map=new SqlExcelAppendCommand.SectionProof([14,15,81,14,15],19,42,new string('A',64),new string('B',64));
        var packet=SqlExcelAppendCommand.PackSection(intent,nonce,map,[2,1],independentOrders:true);
        var restored=SqlExcelAppendCommand.UnpackSection(packet,new(intent),nonce,5,[2,1],independentOrders:true);
        SqlKpCopyUndoSql.RootAppendTarget[] targets=[new(14,19),new(15,3)];
        var acrossShape=SqlKpCopyUndoSql.AppendedRootsShape(targets,restored.Ids[2..],[2,1]);
        Assert.Equal(new[]{(81L,14L,19),(14L,14L,20),(15L,15L,3)},acrossShape.Select(p=>(p.Id,p.SystemId,p.Order)));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(packet,new(intent),nonce,5,[1,2],independentOrders:true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsShape([new(14,19),new(14,3)],[81,14,15],[2,1]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsShape(targets,[81,14,81],[2,1]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsShape(targets,[81,14,15],[3,0]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsShape([new(14,int.MaxValue),new(15,3)],[81,14,15],[2,1]));

        // Each section has its own order domain; the first can end at Int32.MaxValue.
        var last=map with { Ids=[14,15,81,15],Order=int.MaxValue };
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,last,[1,1]));
        var edge=SqlExcelAppendCommand.PackSection(intent,nonce,last,[1,1],independentOrders:true);
        Assert.Equal(int.MaxValue,SqlExcelAppendCommand.UnpackSection(edge,new(intent),nonce,4,[1,1],independentOrders:true).Order);
        Assert.Equal(new[]{int.MaxValue,3},SqlKpCopyUndoSql.AppendedRootsShape([new(14,int.MaxValue),new(15,3)],[81,15],[1,1]).Select(p=>p.Order));
        block.Sections.Remove(other);
        block.Sections[0].Positions[2].Name="АВТОМАТ";
        Assert.Null(SelectMixed(block,old));
    }

    [Fact]
    public void MixedOrdinaryAppendKeepsOneMapAcrossNewAndExistingSectionsAndOwnInverse()
    {
        var (block,old)=MixedBlock();
        block.Sections[0].Positions.Add(new(){Name="Автомат",Unit="шт.",Number="2",Quantity=1,SourceRow=4});
        var result=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,old));
        Assert.Equal(new[]{14L,0L},result.ExistingSections);
        Assert.Equal(old,Assert.Single(result.Kept).Existing);
        Assert.Equal(new[]{1,2},SqlExcelAppendCommand.DescribeFamilies(result.Added).RowsPerSection);
        Assert.Equal(SqlServerExcelAppend.ValidateInput("файл.xlsx",[block],default).Single(),
            SqlServerExcelAppend.ValidateInput("файл.xlsx",[result.Added],default).Single());

        var intent=Intent();var nonce=Guid.NewGuid().ToString("N");var request=new SqlWriteGeneratedIds.RequestIdentity(intent);
        SqlKpCopyUndoSql.RootAppendTarget[] targets=[new(14,9),new(0,3)];
        var proof=new SqlExcelAppendCommand.SectionProof([14,71,71,14,92],9,41,new string('A',64),new string('B',64));
        var stored=SqlExcelAppendCommand.PackSection(intent,nonce,proof,[1,2],independentOrders:true);
        var saved=SqlExcelAppendCommand.UnpackSection(stored,request,nonce,5,[1,2],independentOrders:true);
        var shape=SqlExcelAppendCommand.DescribeMixed(targets,saved,[1,2]);
        Assert.Equal("[71]",shape.NewSections);Assert.Equal("[71]",shape.ExistingPositions); // coincident system and position IDs
        Assert.Equal(new[]{(71L,14L,9)},SqlKpCopyUndoSql.AppendedRootsShape(shape.ExistingTargets,shape.ExistingRows,shape.ExistingCounts)
            .Select(p=>(p.Id,p.SystemId,p.Order)));
        var added=SqlKpCopyUndoSql.AppendedShape(shape.NewIds,shape.NewOrder,shape.NewCounts);
        Assert.Equal((71L,3),(Assert.Single(added.Sections).Id,Assert.Single(added.Sections).Order));
        Assert.Equal(new[]{(14L,71L,0),(92L,71L,1)},added.Rows.Select(p=>(p.Id,p.SystemId,p.Order)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.DescribeMixed([new(15,9),new(0,3)],saved,[1,2]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.DescribeMixed(targets,saved with {Ids=[14,14,71,14,92]},[1,2]));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(stored,request,nonce,5,[2,1],independentOrders:true));

        using var stage=SqlServerExcelPositionBatch.NewTable();
        int index=0;long chars=0;
        SqlServerExcelPositionBatch.AddSectionRows(stage,14,result.Added.Sections[0],ref index,ref chars,_=>throw new InvalidOperationException(),default,9,"hash");
        SqlServerExcelPositionBatch.AddSectionRows(stage,71,result.Added.Sections[1],ref index,ref chars,_=>throw new InvalidOperationException(),default);
        var staged=stage.Rows.Cast<System.Data.DataRow>().ToArray();
        Assert.Equal(new[]{(0,14L,9),(1,71L,0),(2,71L,1)},staged.Select(r=>((int)r["idx"],(long)r["system_id"],(int)r["row_order"])));
        Assert.Contains("excel_source_sha256",(string)staged[0]["extra_json"]);
        Assert.DoesNotContain("excel_source_sha256",(string)staged[1]["extra_json"]);

        block.Sections[1].Positions[0].Children.Add(new(){Name="Деталь",Unit="шт.",Quantity=1,SourceRow=6});
        var family=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,old));
        Assert.Equal(new[]{0,0,2,0},SqlExcelAppendCommand.DescribeFamilies(family.Added).ParentOrdinals);
        Assert.Null(SelectMixed(block,old with {Quantity=9m}));
    }

    [Fact]
    public void MixedFamiliesRebaseProtectedChildOrdinalsOnlyAcrossNewSectionPartitions()
    {
        var (block,old)=MixedBlock();
        block.LastRow=10;
        block.Sections[0].Positions.Add(new(){Name="Автомат",Unit="шт.",Number="2",Quantity=1,SourceRow=3});
        block.Sections[1].Positions[0].SourceRow=4;
        block.Sections[1].Positions[0].Children.Add(new(){Name="Крепёж",Unit="шт.",Quantity=2,SourceRow=5});
        block.Sections[1].Positions[1].SourceRow=6;
        block.Sections[1].Positions[1].Children.Add(new(){Name="Клапан",Unit="шт.",Quantity=1,SourceRow=7});
        var other=new ExcelImportSection{Name="Другая система"};
        other.Positions.Add(new(){Name="Шина",Unit="шт.",Quantity=3,SourceRow=8});
        block.Sections.Add(other);
        var newFamily=new ExcelImportSection{Name="Ещё система"};
        newFamily.Positions.Add(new(){Name="Установка",Unit="шт.",Quantity=1,SourceRow=9});
        newFamily.Positions[0].Children.Add(new(){Name="Регулятор",Unit="шт.",Quantity=2,SourceRow=10});
        block.Sections.Add(newFamily);
        SqlExcelAppendCommand.SectionSelection? Select() =>
            SqlExcelAppendCommand.SelectNewSections(block,ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[old],
                ExcelExistingUpdatePlan.Flatten([block]),["Оборудование","Другая система"]).Differences,
                [new(14,null,"Оборудование",null),new(15,null,"Другая система",null)]);
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select());
        Assert.Equal(new[]{14L,0L,15L,0L},selected.ExistingSections);
        Assert.Equal(old,Assert.Single(selected.Kept).Existing);
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        Assert.Equal(new[]{1,4,1,2},layout.RowsPerSection);
        Assert.Equal(new[]{0,0,2,0,4,0,0,7},layout.ParentOrdinals);
        Assert.Equal(3,layout.Components);

        SqlKpCopyUndoSql.RootAppendTarget[] targets=[new(14,9),new(0,3),new(15,4),new(0,4)];
        var proof=new SqlExcelAppendCommand.SectionProof([14,71,15,72,81,91,92,93,94,15,14,72],
            9,41,new string('A',64),new string('B',64));
        var intent=Intent();var nonce=Guid.NewGuid().ToString("N");var request=new SqlWriteGeneratedIds.RequestIdentity(intent);
        var packet=SqlExcelAppendCommand.PackSection(intent,nonce,proof,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true);
        var confirmed=SqlExcelAppendCommand.UnpackSection(packet,request,nonce,12,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true);
        var shape=SqlExcelAppendCommand.DescribeMixed(targets,confirmed,layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal(new[]{4,2},shape.NewCounts);
        Assert.Equal(new[]{0,1,0,3,0,5},shape.NewParents);
        Assert.Equal(new[]{71L,72L,91L,92L,93L,94L,14L,72L},shape.NewIds);
        var newUndo=SqlKpCopyUndoSql.AppendedShape(shape.NewIds,shape.NewOrder,shape.NewCounts,shape.NewParents);
        Assert.Equal(new long?[]{null,91,null,93,null,14},newUndo.Rows.Select(p=>p.ParentId));
        Assert.Equal(new[]{71L,71L,71L,71L,72L,72L},newUndo.Rows.Select(p=>p.SystemId));
        var oldUndo=SqlKpCopyUndoSql.AppendedRootsShape(shape.ExistingTargets,shape.ExistingRows,shape.ExistingCounts);
        Assert.Equal(new[]{(81L,14L,9),(15L,15L,4)},oldUndo.Select(p=>(p.Id,p.SystemId,p.Order)));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(packet,request,nonce,12,layout.RowsPerSection,
            [0,0,2,0,4,0,0,4],independentOrders:true)); // changed child source map
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.DescribeMixed(targets,confirmed,layout.RowsPerSection,[0,0,2,0,4,0,0,4]));
        // A different, independently proved packet can have families on both
        // sides; each projected map rebases its own parent ordinals.
        var both=SqlExcelAppendCommand.DescribeMixed(targets,confirmed,[2,3,1,2],[0,1,0,3,0,0,0,7]);
        Assert.Equal(new[]{0,1,0},both.ExistingParents);
        Assert.Equal(new[]{0,1,0,0,4},both.NewParents);
        Assert.Equal(new long?[]{null,81,null},SqlKpCopyUndoSql.AppendedRootsShape(both.ExistingTargets,both.ExistingRows,both.ExistingCounts,both.ExistingParents)
            .Select(p=>p.ParentId));
        block.LastRow=11;
        block.Sections[0].Positions[1].Children.Add(new(){Name="Крепёж",Unit="шт.",Quantity=1,SourceRow=11});
        var complete=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select());
        Assert.Equal(new[]{2,4,1,2},SqlExcelAppendCommand.DescribeFamilies(complete.Added).RowsPerSection);
        Assert.Equal(new[]{0,1,0,3,0,5,0,0,8},SqlExcelAppendCommand.DescribeFamilies(complete.Added).ParentOrdinals);
    }

    [Fact]
    public void CompleteNewFamilyInExistingSectionKeepsAllNativeChildrenAndUsesOwnChildFirstInverse()
    {
        var (block,old)=MixedBlock();
        block.Sections.RemoveAt(1);
        block.LastRow=6;
        var added=new ExcelImportPosition {Name="Установка",Unit="шт.",Number="2",Quantity=1,Price=200,SourceRow=3};
        added.Children.Add(new(){Name="Крепёж",Unit="шт.",Quantity=2,SourceRow=4});
        added.Children.Add(new(){Name="Деталь",Unit="шт.",Quantity=1,SourceRow=5});
        block.Sections[0].Positions.Add(added);
        block.Sections[0].Positions.Add(new(){Name="Шина",Unit="шт.",Number="3",Quantity=1,SourceRow=6});
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(block,old));
        Assert.Equal(new[]{14L},selected.ExistingSections);
        Assert.Equal(old,Assert.Single(selected.Kept).Existing);
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        Assert.Equal(new[]{4},layout.RowsPerSection);
        Assert.Equal(new[]{0,1,1,0},layout.ParentOrdinals);
        Assert.Equal(2,layout.Components);
        var intent=Intent();var nonce=Guid.NewGuid().ToString("N");var request=new SqlWriteGeneratedIds.RequestIdentity(intent);
        var proof=new SqlExcelAppendCommand.SectionProof([14,71,14,81,92],19,41,new string('A',64),new string('B',64));
        var payload=SqlExcelAppendCommand.PackSection(intent,nonce,proof,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true);
        var read=SqlExcelAppendCommand.UnpackSection(payload,request,nonce,5,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true);
        var owned=SqlKpCopyUndoSql.AppendedRootsShape([new(14,19)],read.Ids[1..],layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal(new[]{(71L,14L,19),(14L,14L,20),(81L,14L,21),(92L,14L,22)},owned.Select(p=>(p.Id,p.SystemId,p.Order)));
        Assert.Equal(new long?[]{null,71,71,null},owned.Select(p=>p.ParentId));
        var inverse=SqlKpCopyUndoSql.OwnPositionRemovalSql;
        Assert.Contains("IF @@ROWCOUNT<>@childCount",inverse);
        Assert.True(inverse.IndexOf("IF @@ROWCOUNT<>@childCount",StringComparison.Ordinal)<
            inverse.IndexOf("IF @@ROWCOUNT<>@rootCount",StringComparison.Ordinal));
        Assert.DoesNotContain("DELETE sy",inverse);
        Assert.DoesNotContain("UPDATE dbo.systems",inverse);
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(payload,request,nonce,5,layout.RowsPerSection,[0,1,2,0],independentOrders:true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsShape([new(14,19)],read.Ids[1..],[2,2],[0,1,1,0]));
        Assert.Null(SelectMixed(block,old,old with {Id=121,Name=added.Name,Unit="компл.",Number="9"}));
        var child=added.Children[1];child.Name="КРЕПЁЖ";
        Assert.Null(SelectMixed(block,old));
        child.Name="Деталь";child.Children.Add(new(){Name="Вложенная деталь",Unit="шт.",Quantity=1,SourceRow=7});
        Assert.Null(SelectMixed(block,old));
    }

    [Fact]
    public void ExactImportedQuantityAndNewRootCanBeSelectedTogetherWithoutDroppingEither()
    {
        var (block,row)=MixedBlock();
        block.Sections.RemoveAt(1);
        var old=row with {IsImported=true,SourceRow=2,ExtraJson=ExcelSourceIdentity.Initial("{}",row.Name,row.Quantity)};
        block.Sections[0].Positions[0].Quantity=3;
        block.Sections[0].Positions.Add(new(){Name="Автомат",Unit="шт.",Number="2",Quantity=1,SourceRow=5});
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[old],
            ExcelExistingUpdatePlan.Flatten([block]),["Оборудование"]);
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,[new(14,null,"Оборудование",null)]));
        var both=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,
            [new(14,null,"Оборудование",null)],includeQuantity:true));
        Assert.True(SqlServerExcelExistingUpdate.MayPrepareSpecificationQuantities(plan.Differences,both));
        // With the exact same source, preliminary rejection of its append (or
        // an unavailable append adapter) must not enable an independent write.
        Assert.False(SqlServerExcelExistingUpdate.MayPrepareSpecificationQuantities(plan.Differences,null));
        var skipped=plan.Differences.Select(d=>d.Existing is not null ? d : new ExcelExistingDifference
            {Kind=d.Kind,Existing=null,Source=d.Source,Explanation=d.Explanation,ExplicitlySkipped=true}).ToArray();
        Assert.True(SqlServerExcelExistingUpdate.MayPrepareSpecificationQuantities(skipped,null));
        Assert.Equal(new[]{1},both.ChangedOrdinals);
        Assert.Equal(new[]{14L},both.ExistingSections);
        Assert.Empty(both.Kept);
        Assert.Equal("Автомат",Assert.Single(Assert.Single(both.Added.Sections).Positions).Name);
        Assert.Equal(SqlServerExcelAppend.ValidateInput("файл.xlsx",[block],default).Single(),
            SqlServerExcelAppend.ValidateInput("файл.xlsx",[both.Added],default).Single());

        var noProof=old with {ExtraJson=ExcelSourceIdentity.Initial("{}",old.Name,99m)};
        var changed=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[noProof],
            ExcelExistingUpdatePlan.Flatten([block]),["Оборудование"]);
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,changed.Differences,[new(14,null,"Оборудование",null)],includeQuantity:true));
    }

    [Fact]
    public void ManualQuantityPriceNoteIdentityAndCompositionMustAllBeUnchanged()
    {
        var (b,old)=MixedBlock();
        foreach(var changed in new[]{ old with {Quantity=9m}, old with {Price=0m}, old with {PurchasePrice=null},
            old with {WorkPrice=0m}, old with {Note=old.Note+" "}, old with {Number="01"},
            old with {Unit="ШТ."}, old with {SystemId=15}, old with {HasSignedAct=true},
            old with {HasChildren=true}, old with {Formulas="{\"qty\":\"=2.5\"}"} })
            Assert.Null(SelectMixed(b,changed));
        b.Sections[0].Positions.Add(new() { Name="Ещё одна", Unit="шт.",SourceRow=4 });
        var all=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(b,old));
        Assert.Equal(new[]{14L,0L},all.ExistingSections);
        Assert.Equal(3,all.Added.PositionCount); // whole mixed packet, not only new sections
    }

    [Fact]
    public void StableReferenceDoesNotOverrideAmbiguityOrAnotherPhysicalOwner()
    {
        var (b,old)=MixedBlock();
        var p=b.Sections[0].Positions[0]; p.Extra["position_id"]="120";
        Assert.NotNull(SelectMixed(b,old));
        Assert.Null(SelectMixed(b,old,old with {Id=121}));
        Assert.Null(SelectMixed(b,old,old with {Id=121,ExtraJson="{\"src\":\"Второй щит\"}"}));
        p.Extra["position_id"]="999";
        Assert.Null(SelectMixed(b,old));
        p.Extra["position_id"]="120";p.Extra["unknown"]="x";
        Assert.Null(SelectMixed(b,old));
    }

    [Fact]
    public void NativeFloatAndNullAreNotInferredFromDecimalDisplay()
    {
        Assert.True(SqlExcelAppendCommand.ExactSpecNumber(2.5d,2.5m));
        Assert.True(SqlExcelAppendCommand.ExactSpecNumber(null,null));
        Assert.False(SqlExcelAppendCommand.ExactSpecNumber(0d,null));
        Assert.False(SqlExcelAppendCommand.ExactSpecNumber(null,0m));
        Assert.False(SqlExcelAppendCommand.ExactSpecNumber(Math.BitIncrement(2.5d),2.5m));
        Assert.False(SqlExcelAppendCommand.ExactSpecNumber(2.5m,2.5m)); // native SQL type differs
        Assert.False(SqlExcelAppendCommand.ExactSpecNumber(0.1d,0.100000000000000000000001m));
    }

    [Fact]
    public void ParsedComponentsUseTheSameOrdinalsInComparisonStagingAndNativeOwnInverse()
    {
        IReadOnlyList<IReadOnlyList<object?>> rows=[
            ["№","Наименование","Ед.","Кол-во","Цена","Всего"],
            [null,"П1",null,null,null,null],
            [1,"Установка","шт",1,100,100],
            [null,"Крепёж","компл",2,null,null],
            [2,"Насос","шт",1,50,50],
            [null,"Крепёж","компл",3,null,null],
            [null,"Итого",null,null,null,150]];
        var b=Assert.Single(ExcelImportParser.ParseWorkbook("спецификация.xlsx",[("Лист1",rows)]).Blocks);
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[],ExcelExistingUpdatePlan.Flatten([b]),[]);
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(b,plan.Differences,[]));
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        Assert.Equal(2,layout.Components);Assert.Equal(new[]{4},layout.RowsPerSection);
        Assert.Equal(new[]{0,1,0,3},layout.ParentOrdinals);
        Assert.Equal(3,SqlExcelAppendCommand.SpecificationCatalogKeys(selected.Added).Length);
        Assert.Contains(Catalog.Key("Крепёж","компл"),SqlExcelAppendCommand.SpecificationCatalogKeys(selected.Added));

        using var stage=SqlServerExcelPositionBatch.NewTable();
        int index=0;long chars=0;
        Assert.Equal(2,SqlServerExcelPositionBatch.AddSectionRows(stage,71,selected.Added.Sections.Single(),ref index,ref chars,
            _=>throw new InvalidOperationException("unneeded flush"),default));
        Assert.Equal(new[]{0,1,0,3},stage.Rows.Cast<System.Data.DataRow>().Select(r=>r.IsNull("parent_idx")?0:(int)r["parent_idx"]+1));
        Assert.Equal(new[]{0,1,2,3},stage.Rows.Cast<System.Data.DataRow>().Select(r=>(int)r["row_order"]));
        var shape=SqlKpCopyUndoSql.AppendedShape([71,100,230,221,17],6,layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal(new long?[]{null,100,null,221},shape.Rows.Select(r=>r.ParentId));
        Assert.All(shape.Rows,r=>Assert.Equal(71L,r.SystemId));
    }

    [Fact]
    public void MixedManualAndFamilyRebasesOnlyNewOrdinalsAndRefusesNestedOrAmbiguousChildren()
    {
        var (b,old)=MixedBlock(); var root=b.Sections[1].Positions[0];
        var child=new ExcelImportPosition { Name="Регулятор",Unit="шт.",SourceRow=4,Quantity=2m };
        root.Children.Add(child);
        var selection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SelectMixed(b,old));
        Assert.Equal(120L,Assert.Single(selection.Kept).Existing.Id);
        Assert.Equal(new[]{0,1,0},SqlExcelAppendCommand.DescribeFamilies(selection.Added).ParentOrdinals);
        child.Children.Add(new() {Name="Внук",SourceRow=7});
        Assert.Null(SelectMixed(b,old));
        child.Children.Clear();child.Extra["gmc_position_id"]="120";
        Assert.Null(SelectMixed(b,old));child.Extra.Clear();
        root.Children.Add(new() { Name=" РЕГУЛЯТОР ",Unit="шт",SourceRow=6 });
        Assert.Null(SelectMixed(b,old));root.Children.RemoveAt(1);
        b.Sections[1].Positions[1].Name=root.Name;b.Sections[1].Positions[1].Unit="компл";
        Assert.Null(SelectMixed(b,old)); // parent labels ambiguous even though root units differ
    }

    [Fact]
    public void ProtectedFamiliesRejectCrossParentCrossSectionAndDifferentOwnerOrIntent()
    {
        var intent=Intent();var nonce=Guid.NewGuid().ToString("N");var request=new SqlWriteGeneratedIds.RequestIdentity(intent);
        var p=new SqlExcelAppendCommand.SectionProof([71,31,31,52,71,16],3,14,new string('C',64),new string('D',64));
        int[] counts=[2,2],owners=[0,1,0,3];var wire=SqlExcelAppendCommand.PackSection(intent,nonce,p,counts,owners);
        Assert.Equal(p.Ids,SqlExcelAppendCommand.UnpackSection(wire,request,nonce,6,counts,owners).Ids);
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(wire,request,nonce,6,counts,[0,0,0,3]));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(wire,request,nonce,6,counts));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(wire,request with {ClientSessionId=Guid.NewGuid()},nonce,6,counts,owners));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(wire,request with {RequestFingerprint=new string('E',64)},nonce,6,counts,owners));
        foreach(int[] bad in new int[][]{[0,1,1,1],[0,2,0,3],[0,0,0,0],[0,1,0]})
            Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,p,counts,bad));
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.PackSection(intent,nonce,p,[5],[0,1,2,0,4]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedShape(p.Ids,p.Order,counts,[0,1,1,1]));
    }

    [Theory]
    [InlineData(0,null,null,0,null,true)]
    [InlineData(1,71L,0,1,71L,true)]
    [InlineData(1,71L,0,1,72L,false)] // same section, wrong physical parent
    [InlineData(1,71L,1,1,71L,false)] // source order names another root
    [InlineData(1,71L,0,0,71L,false)] // wrong SQL OUTPUT map
    [InlineData(0,null,null,0,71L,false)] // root silently reparented
    [InlineData(1,71L,0,1,null,false)] // child silently detached
    public void PhysicalOutputMustMatchTheTypedParent(int ordinal,long? parent,int? staged,int kind,long? native,bool matches) =>
        Assert.Equal(matches,SqlExcelAppendCommand.MatchesGeneratedParent(ordinal,parent,staged,kind,native));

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
    public void NewSharedCatalogUsesOneExactLabelPerMissingKeyAcrossFamiliesAndIgnoresExistingKeys()
    {
        var b=Sample();var rows=b.Sections[0].Positions;
        foreach(var root in rows)root.Children.Add(new(){Name="Крепёж",Unit="уп.",SourceRow=root.SourceRow+1});
        var first=Catalog.Key(rows[0].Name,rows[0].Unit);var child=Catalog.Key("Крепёж","уп.");
        var planned=Assert.IsType<SqlExcelAppendCommand.CatalogInput[]>(SqlExcelAppendCommand.PlanCatalogCreations(b,[child,first]));
        Assert.Equal(2,planned.Length);
        Assert.Contains(new SqlExcelAppendCommand.CatalogInput(child,"Крепёж","уп."),planned);
        Assert.Contains(new SqlExcelAppendCommand.CatalogInput(first,rows[0].Name,rows[0].Unit),planned);
        Assert.Null(SqlExcelAppendCommand.PlanCatalogCreations(b,[])); // old envelope
        rows[1].Children[0].Name="КРЕПЁЖ"; // same normalized key, different proposed public label
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanCatalogCreations(b,[child]));
        Assert.Single(SqlExcelAppendCommand.PlanCatalogCreations(b,[first])!); // already-existing key isn't renamed
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanCatalogCreations(b,["unknown"]));
    }

    [Fact]
    public void ExistingSectionRootsShareOneCreatedKeyAndUseTheSameProtectedCatalogStageAsSectionAppend()
    {
        var (block,old)=MixedBlock();
        block.Sections.RemoveAt(1);
        block.Sections[0].Positions.Add(new(){Name="Новый выключатель",Unit="шт.",Number="2",Quantity=1,SourceRow=4});
        block.Sections[0].Positions.Add(new(){Name="Шина",Unit="шт.",Number="3",Quantity=2,SourceRow=5});
        var other=new ExcelImportSection{Name="Другая система"};
        other.Positions.Add(new(){Name="Новый выключатель",Unit="шт.",Quantity=3,SourceRow=6});
        block.Sections.Add(other);
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[old],
            ExcelExistingUpdatePlan.Flatten([block]),["Оборудование","Другая система"]);
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,
            [new(14,null,"Оборудование",null),new(15,null,"Другая система",null)]));
        Assert.Equal(new[]{14L,15L},selected.ExistingSections);
        Assert.Equal(old,Assert.Single(selected.Kept).Existing);
        var missing=Catalog.Key("Новый выключатель","шт.");
        var created=Assert.Single(SqlExcelAppendCommand.PlanCatalogCreations(selected.Added,[missing])!);
        Assert.Equal(new SqlExcelAppendCommand.CatalogInput(missing,"Новый выключатель","шт."),created);
        Assert.Contains(Catalog.Key("Шина","шт."),SqlExcelAppendCommand.SpecificationCatalogKeys(selected.Added));

        const string seek="WITH (UPDLOCK,HOLDLOCK,FORCESEEK ([ux] ([key]))) ";
        var rootSql=SqlServerExcelPositionBatch.StagedCatalogSql(true,seek);
        var sectionSql=SqlServerExcelPositionBatch.StagedCatalogSql(false,seek);
        Assert.Equal(sectionSql,rootSql.Replace("[key] AS catalog_key","catalog_key AS catalog_key")
            .Replace("FROM #excel_new GROUP BY [key]","FROM #excel_rows GROUP BY catalog_key"));
        Assert.Contains(SqlServerDatabase.NewExcelCatalogWitnessSql,rootSql);
        Assert.Contains(SqlServerDatabase.NewExcelCatalogOutputSql,rootSql);
        Assert.Contains("FROM dbo.catalog_items ci "+seek,rootSql);
        Assert.DoesNotContain("#copy_new_catalog",SqlServerExcelPositionBatch.StagedCatalogSql(true,null));

        // Undo is still constructed exclusively from the generated POSITION IDs; the
        // new common catalog card is retained by its existing receipt audit digest.
        var shape=SqlKpCopyUndoSql.AppendedRootsShape([new(14,12),new(15,4)],[70,71,72],[2,1]);
        Assert.Equal(new[]{70L,71L,72L},shape.Select(p=>p.Id));
        Assert.Equal(new[]{14L,14L,15L},shape.Select(p=>p.SystemId));
        Assert.DoesNotContain(shape,p=>p.Id==777); // catalog ID does not enter the removal map
        other.Positions[0].Name="НОВЫЙ ВЫКЛЮЧАТЕЛЬ";
        var conflictingPlan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),[old],
            ExcelExistingUpdatePlan.Flatten([block]),["Оборудование","Другая система"]);
        var conflicting=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,conflictingPlan.Differences,
            [new(14,null,"Оборудование",null),new(15,null,"Другая система",null)]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanCatalogCreations(conflicting.Added,[missing]));
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("duplicate-id")]
    [InlineData("same-key")]
    [InlineData("other-key")]
    [InlineData("other-name")]
    [InlineData("other-unit")]
    public void NativeCatalogOutputMustContainEveryCreatedCanonicalLabelAndUniquePhysicalId(string condition)
    {
        SqlExcelAppendCommand.CatalogInput[] wanted=[new("щит|шт","Щит","шт."),new("крепёж|уп","Крепёж","уп")];
        using var data=new System.Data.DataTable();
        data.Columns.Add("id",typeof(long));
        foreach(var f in new[]{"key","name","unit"})data.Columns.Add(f,typeof(string));
        data.Rows.Add(17L,wanted[1].Key,wanted[1].Name,wanted[1].Unit);
        if(condition!="missing")data.Rows.Add(condition=="duplicate-id"?17L:31L,
            condition=="same-key"?wanted[1].Key:condition=="other-key"?"замена|шт":wanted[0].Key,
            condition=="other-name"?"щит":wanted[0].Name,condition=="other-unit"?"шт":wanted[0].Unit);
        if(condition=="extra")data.Rows.Add(41L,"лишний|м","Лишний","м");
        using var reader=data.CreateDataReader();
        if(condition=="exact")Assert.Equal(new long[]{17,31},SqlExcelAppendCommand.ReadCreatedCatalog(reader,wanted));
        else Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.ReadCreatedCatalog(reader,wanted));
    }

    [Fact]
    public void UndoAndRedoReceiptRetainsNativeCatalogIdentityAndOriginalAuditWithoutChangingOldWire()
    {
        string Digest(long id,string label)
        {
            using var t=new System.Data.DataTable();
            t.Columns.Add("id",typeof(long));
            foreach(var name in new[]{"key","name","unit"})t.Columns.Add(name,typeof(string));
            t.Rows.Add(id,"щит|шт",label,"шт.");using var rd=t.CreateDataReader();
            return SqlExcelAppendCommand.DigestRows(rd,default);
        }
        var audit=new string('A',64);var catalog=Digest(42,"Щит");
        var retained=SqlExcelAppendCommand.BindRetainedAudit(audit,catalog);
        Assert.Equal(audit,SqlExcelAppendCommand.BindRetainedAudit(audit,null));
        Assert.NotEqual(retained,SqlExcelAppendCommand.BindRetainedAudit(audit,Digest(43,"Щит")));
        Assert.NotEqual(retained,SqlExcelAppendCommand.BindRetainedAudit(audit,Digest(42,"ЩИТ")));
        Assert.NotEqual(retained,SqlExcelAppendCommand.BindRetainedAudit(new string('B',64),catalog));
        var intent=Intent();var nonce=Guid.NewGuid().ToString("N");
        var proof=new SqlExcelAppendCommand.SectionProof([71,18],1,32,new string('C',64),retained);
        var bytes=SqlExcelAppendCommand.PackSection(intent,nonce,proof);
        Assert.Equal(retained,SqlExcelAppendCommand.UnpackSection(bytes,new(intent),nonce,2).AuditDigest);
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

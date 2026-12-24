using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlExcelKeptFamilyTests
{
    private static readonly ExcelExistingDbRow Root = new(101,14,null,"П1","","1","Установка","шт",1,100,
        null,null,"","",3,ExcelSourceIdentity.Initial("{\"basis\":\"СП-1\"}","Установка",1),false,false,true) { HasChildren=true };
    private static readonly ExcelExistingDbRow Member = new(102,14,101,"П1","Установка","","Крепёж","компл",2,0,
        null,null,"","",4,ExcelSourceIdentity.Initial("{\"basis\":\"ТУ-1\"}","Крепёж",2),false,false,true);

    private static readonly ExcelExistingDbRow Second=Member with { Id=98,Name="Регулятор",Unit="шт",SourceRow=5,Quantity=3,
        ExtraJson=ExcelSourceIdentity.Initial("{\"basis\":\"ТУ-2\"}","Регулятор",3) };

    private static ExcelImportBlock Parse(bool more=false)
    {
        List<IReadOnlyList<object?>> rows=[
            ["№","Наименование","Ед.","Кол-во","Цена","Всего","Обоснование"],
            [null,"П1",null,null,null,null,null],
            [1,"Установка","шт",1,100,100,"СП-1"],
            [null,"Крепёж","компл",2,null,null,"ТУ-1"],
            [null,"П2",null,null,null,null,null],
            [2,"Шкаф","шт",1,50,50,null],
            [null,"Итого",null,null,null,150,null]];
        if (more)rows.Insert(4,[null,"Регулятор","шт",3,null,null,"ТУ-2"]);
        return Assert.Single(ExcelImportParser.ParseWorkbook("спецификация.xlsx",[("Лист1",rows)]).Blocks);
    }

    private static (ExcelExistingUpdatePlan Plan,SqlExcelAppendCommand.SectionSelection? Selection)
        Select(ExcelImportBlock block,params ExcelExistingDbRow[] existing)
    {
        var native=new ExcelExistingAreaProjection("",existing,new Dictionary<long,string>{{14,"П1"}},["П1"])
            {NativeSections=[new(14,null,"П1",null)]};
        var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),native.Rows,
            ExcelExistingUpdatePlan.Flatten([block]),native.InsertionSystems);
        return (plan,SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,native.NativeSections));
    }

    [Fact]
    public void WholeKeptFamilyRemainsProtectedWhileOnlyTheNewSectionEntersTheWriteAndInverse()
    {
        var (plan,selection)=Select(Parse(),Root,Member);
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(selection);
        Assert.Equal(new[]{(101L,(long?)null,1,"СП-1"),(102L,(long?)101,2,"ТУ-1")},selected.Kept.Select(r=>
            (r.Existing.Id,r.Existing.ParentId,r.Source.Ordinal,r.Source.Basis)));
        Assert.All(plan.Differences.Where(d=>d.Existing is not null),d=>{
            Assert.Equal(ExcelExistingChangeKind.Unchanged,d.Kind);
            Assert.True(d.Existing!.HasDependencies);
            Assert.False(d.SafeToApply);
        });
        Assert.Equal("П2",Assert.Single(selected.Added.Sections).Name);
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        var inverse=SqlKpCopyUndoSql.AppendedShape([71,119],6,layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal(119L,Assert.Single(inverse.Rows).Id);
    }

    [Fact]
    public void CompleteMultiMemberFamilyIsRetainedByNativeIdRegardlessOfReaderOrder()
    {
        var (plan,selection)=Select(Parse(more:true),Second,Root,Member);
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(selection);
        Assert.Equal(new[]{(101L,(long?)null,3,"СП-1"),(102L,(long?)101,4,"ТУ-1"),(98L,(long?)101,5,"ТУ-2")},
            selected.Kept.Select(r=>(r.Existing.Id,r.Existing.ParentId,r.Source.SourceRow,r.Source.Basis)));
        Assert.All(plan.Differences.Where(d=>d.Existing is not null),d=>{
            Assert.True(d.Existing!.HasDependencies);
            Assert.False(d.SafeToApply);
            Assert.Equal(ExcelExistingChangeKind.Unchanged,d.Kind);
        });
        var added=Assert.Single(selected.Added.Sections);
        Assert.Equal("П2",added.Name);
        Assert.Equal("Шкаф",Assert.Single(added.Positions).Name);
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        var inverse=SqlKpCopyUndoSql.AppendedShape([71,119],6,layout.RowsPerSection,layout.ParentOrdinals);
        Assert.Equal(119L,Assert.Single(inverse.Rows).Id);
    }

    [Fact]
    public void ACountAloneCannotAdmitMissingSubstitutedNestedOrChangedMembers()
    {
        var b=Parse(more:true);
        // Both existing physical members are exact; the genuinely new child
        // and the new section must now enter the SAME packet, not be dropped.
        var exact=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(b,Root,Member).Selection);
        Assert.Equal(new[]{14L,0L},exact.ExistingSections);
        Assert.Equal(new[]{Root.Id,Member.Id},exact.Kept.Select(row=>row.Existing.Id));
        Assert.Equal((Root.Id,14L,1),(Assert.Single(exact.ParentTargets).Id,exact.ParentTargets[0].Span!.SectionId,exact.ParentTargets[0].Span!.Count));
        Assert.Equal(new[]{"Регулятор","Шкаф"},exact.Appended!.Select(row=>row.Name));
        var replaced=Parse(more:true);
        replaced.Sections[0].Positions[0].Children.RemoveAt(0);
        Assert.Null(Select(replaced,Root,Member).Selection); // same child count, but an existing member was substituted
        Assert.Null(Select(Parse(),Root,Member,Second).Selection);
        var absent=Second with {Id=200,Name="Не указанная в файле деталь",SourceRow=17,
            ExtraJson=ExcelSourceIdentity.Initial("{}","Не указанная в файле деталь",3)};
        // The root still physically owns TWO rows, yet the matched second row belongs elsewhere.
        Assert.Null(Select(b,Root,Member,absent,Second with {ParentId=999}).Selection);
        foreach(var changed in new[]{Second with {HasSignedAct=true},Second with {HasDependencies=true},
            Second with {SourceRow=8},Second with {Quantity=4},Second with {Price=1},Second with {PurchasePrice=0},
            Second with {HasChildren=true},Second with {ExtraJson=ExcelSourceIdentity.Initial("{}","Регулятор",7)}})
            Assert.Null(Select(b,Root,Member,changed).Selection);
        b.Sections[0].Positions[0].Children[1].Name=Member.Name;
        b.Sections[0].Positions[0].Children[1].Unit=Member.Unit;
        Assert.Null(Select(b,Root,Member,Second).Selection);
    }

    [Fact]
    public void ExactExistingTailFamilyAddsOnlyNewLeavesAndOwnChildShape()
    {
        IReadOnlyList<IReadOnlyList<object?>> rows=[
            ["№","Наименование","Ед.","Кол-во","Цена","Всего","Обоснование"],
            [null,"П1",null,null,null,null,null],
            [1,"Установка","шт",1,100,100,"СП-1"],
            [null,"Крепёж","компл",2,null,null,"ТУ-1"],
            [null,"Регулятор","шт",3,null,null,"ТУ-2"],
            [null,"Датчик","шт",4,null,null,"ТУ-3"],
            [null,"Итого",null,null,null,100,null]];
        var block=Assert.Single(ExcelImportParser.ParseWorkbook("спецификация.xlsx",[("Лист1",rows)]).Blocks);
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(block,Root,Member).Selection);
        Assert.Equal(new[]{14L},selected.ExistingSections);
        var parent=Assert.IsType<SqlExcelAppendCommand.ChildAppendTarget>(selected.ChildParent);
        Assert.Equal((101L,"Установка",1),(parent.Id,parent.Name,parent.ExistingChildren));
        Assert.Equal(new[]{101L,102L},selected.Kept.Select(x=>x.Existing.Id));
        var added=Assert.Single(selected.Added.Sections);
        Assert.Equal(new[]{("Регулятор",5),("Датчик",6)},added.Positions.Select(p=>(p.Name,p.SourceRow)));
        Assert.All(added.Positions,p=>Assert.Empty(p.Children));
        Assert.Equal(SqlServerExcelAppend.ValidateInput("файл.xlsx",[block],default).Single(),
            SqlServerExcelAppend.ValidateInput("файл.xlsx",[selected.Added],default).Single());

        List<(long Id,long? Parent,int Order,bool OutOfKp)> old=[(17,null,0,false),(101,null,4,false),(102,101,5,false)];
        var tail=SqlExcelAppendCommand.PlanChildOrder(old,parent,2);
        Assert.Equal(6,tail.Order);Assert.Empty(tail.Shifts);
        var later=SqlExcelAppendCommand.PlanChildOrder([..old,(19,null,6,false)],parent,2);
        Assert.Equal(6,later.Order);
        Assert.Equal(new[]{new SqlExcelAppendCommand.ChildOrderShift(19,6,8)},later.Shifts);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanChildOrder([(17,null,0,false),(101,null,4,false),(102,101,5,true)],parent,2));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanChildOrder([(101,null,0,false),(102,101,int.MaxValue,false)],parent,2));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanChildOrder([(101,null,0,false)],parent,2));

        using var stage=SqlServerExcelPositionBatch.NewTable();
        int index=0;long chars=0;
        SqlServerExcelPositionBatch.AddSectionRows(stage,14,added,ref index,ref chars,_=>throw new InvalidOperationException(),default,6,"hash",externalChildren:true);
        Assert.Equal(new[]{(0,-1,6),(1,-1,7)},stage.Rows.Cast<System.Data.DataRow>().Select(r=>((int)r["idx"],(int)r["parent_idx"],(int)r["row_order"])));
        var shape=SqlKpCopyUndoSql.AppendedChildrenShape(new(14,6),parent.Id,[14,73]);
        Assert.Equal(new[]{(14L,14L,(long?)101,6),(73L,14L,(long?)101,7)},shape.Select(p=>(p.Id,p.SystemId,p.ParentId,p.Order)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedChildrenShape(new(14,6),parent.Id,[101,73]));
        Assert.Contains("WHERE m.parent_id IS NOT NULL",SqlKpCopyUndoSql.OwnChildRemovalSql);
        Assert.DoesNotContain("DELETE sy",SqlKpCopyUndoSql.OwnChildRemovalSql);

        Assert.Null(Select(block,Root,Member with {Quantity=9}).Selection);
        Assert.Null(Select(block,Root,Member,Member with {Id=108,Name="Не указано в Excel",SourceRow=12}).Selection);
        Assert.Null(Select(block,Root with {HasSignedAct=true},Member).Selection);
        block.Sections[0].Positions[0].Children[2].Name="РЕГУЛЯТОР";
        Assert.Null(Select(block,Root,Member).Selection);
    }

    [Fact]
    public void TwoIndependentExistingSectionsAppendTheirOwnCompleteChildSetsInOneMap()
    {
        var secondParent=Root with {Id=201,SystemId=15,SectionPath="П2",Number="2",Name="Установка 2",SourceRow=7,
            HasChildren=false,ExtraJson=ExcelSourceIdentity.Initial("{\"basis\":\"СП-2\"}","Установка 2",1)};
        var block=new ExcelImportBlock {Sheet="Лист 1",FirstRow=2,LastRow=8};
        var first=new ExcelImportSection{Name="П1"};var second=new ExcelImportSection{Name="П2"};
        block.Sections.Add(first);block.Sections.Add(second);
        var parent=new ExcelImportPosition {Name=Root.Name,Number=Root.Number,Unit=Root.Unit,Quantity=Root.Quantity,Price=Root.Price,SourceRow=3};
        parent.Extra["basis"]="СП-1";first.Positions.Add(parent);
        var member=new ExcelImportPosition {Name=Member.Name,Unit=Member.Unit,Quantity=Member.Quantity,SourceRow=4};
        member.Extra["basis"]="ТУ-1";parent.Children.Add(member);
        parent.Children.Add(new(){Name="Регулятор",Unit="шт",Quantity=2,SourceRow=5});
        parent.Children.Add(new(){Name="Датчик",Unit="шт",Quantity=3,SourceRow=6});
        var root2=new ExcelImportPosition{Name=secondParent.Name,Number=secondParent.Number,Unit=secondParent.Unit,
            Quantity=secondParent.Quantity,Price=secondParent.Price,SourceRow=7};
        root2.Extra["basis"]="СП-2";second.Positions.Add(root2);
        root2.Children.Add(new(){Name="Регулятор",Unit="шт",Quantity=1,SourceRow=8});
        SqlExcelAppendCommand.SectionSelection? Select(params ExcelExistingDbRow[] rows)
        {
            var projection=new ExcelExistingAreaProjection("",rows,new Dictionary<long,string>{{14,"П1"},{15,"П2"}},["П1","П2"])
                {NativeSections=[new(14,null,"П1",null),new(15,null,"П2",null)]};
            var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),projection.Rows,
                ExcelExistingUpdatePlan.Flatten([block]),projection.InsertionSystems);
            return SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,projection.NativeSections);
        }
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(Root,Member,secondParent));
        Assert.Null(selected.ChildParent); // old single-parent wire is not repurposed
        Assert.Equal(new[]{14L,15L},selected.ExistingSections);
        Assert.Equal(new[]{(Root.Id,1),(secondParent.Id,0)},selected.ParentTargets.Select(p=>(p.Id,p.ExistingChildren)));
        Assert.Equal(new[]{Root.Id,Member.Id,secondParent.Id},selected.Kept.Select(row=>row.Existing.Id));
        Assert.Equal(new[]{3,4,6},selected.Appended!.Select(row=>row.Ordinal));
        var counts=SqlExcelAppendCommand.DescribeFamilies(selected.Added).RowsPerSection;
        Assert.Equal(new[]{2,1},counts);
        var p1=SqlExcelAppendCommand.PlanChildOrder([(Root.Id,null,10,false),(Member.Id,Root.Id,11,false),(301,null,12,false)],selected.ParentTargets[0],2);
        var p2=SqlExcelAppendCommand.PlanChildOrder([(secondParent.Id,null,4,false),(302,null,5,false)],selected.ParentTargets[1],1);
        Assert.Equal((12,5),(p1.Order,p2.Order));
        Assert.Equal(new[]{new SqlExcelAppendCommand.ChildOrderShift(301,12,14)},p1.Shifts);
        Assert.Equal(new[]{new SqlExcelAppendCommand.ChildOrderShift(302,5,6)},p2.Shifts);
        using var stage=SqlServerExcelPositionBatch.NewTable();int index=0;long chars=0;
        SqlServerExcelPositionBatch.AddSectionRows(stage,14,selected.Added.Sections[0],ref index,ref chars,_=>throw new InvalidOperationException(),default,p1.Order,"hash",externalChildren:true);
        SqlServerExcelPositionBatch.AddSectionRows(stage,15,selected.Added.Sections[1],ref index,ref chars,_=>throw new InvalidOperationException(),default,p2.Order,"hash",externalChildren:true);
        Assert.Equal(new[]{(0,14L,-1,12),(1,14L,-1,13),(2,15L,-1,5)},stage.Rows.Cast<System.Data.DataRow>().Select(r=>
            ((int)r["idx"],(long)r["system_id"],(int)r["parent_idx"],(int)r["row_order"])));
        SqlServerExcelPositionBatch.ExternalParent[] parents=[new(14,Root.Id,0,2,12),new(15,secondParent.Id,2,1,5)];
        Assert.True(SqlServerExcelPositionBatch.ValidExternalParents(parents,selected.ExistingSections));
        using(var binding=new Microsoft.Data.SqlClient.SqlCommand())
        {
            SqlServerExcelPositionBatch.BindExternalParents(binding,parents);
            Assert.Equal("[{\"SystemId\":14,\"ParentId\":101,\"FirstIndex\":0,\"Count\":2,\"Order\":12},{\"SystemId\":15,\"ParentId\":201,\"FirstIndex\":2,\"Count\":1,\"Order\":5}]",binding.Parameters["@externalParents"].Value);
        }
        Assert.False(SqlServerExcelPositionBatch.ValidExternalParents(parents.Reverse().ToArray(),selected.ExistingSections));
        Assert.False(SqlServerExcelPositionBatch.ValidExternalParents([new(14,Root.Id,0,2,12),new(14,secondParent.Id,2,1,13)]));
        Assert.False(SqlServerExcelPositionBatch.ValidExternalParents([new(14,Root.Id,0,2,12),new(15,Root.Id,2,1,5)]));
        SqlKpCopyUndoSql.RootAppendTarget[] targets=[new(14,p1.Order),new(15,p2.Order)];
        var positions=new[]{501L,502L,601L};
        var shape=SqlKpCopyUndoSql.AppendedChildrenShape(targets,parents.Select(p=>p.ParentId).ToArray(),positions,counts);
        Assert.Equal(new[]{(501L,14L,(long?)Root.Id,12),(502L,14L,(long?)Root.Id,13),(601L,15L,(long?)secondParent.Id,5)},
            shape.Select(row=>(row.Id,row.SystemId,row.ParentId,row.Order)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedChildrenShape(targets,[Root.Id,501],positions,counts));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedChildrenShape(targets,[Root.Id,Root.Id],positions,counts));
        var op=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");var epoch=Guid.NewGuid();
        var marker=new SqlWriteChange(new(SqlWriteEntity.Contract,42,"excel_append_operation"),SqlWriteValue.From(null),SqlWriteValue.From(op.ToString("N")));
        var changes=new[]{marker}.Concat(p1.Shifts.Concat(p2.Shifts).Select(shift=>new SqlWriteChange(new(SqlWriteEntity.Position,shift.Id,"order"),
            SqlWriteValue.From(shift.Before),SqlWriteValue.From(shift.After))));
        SqlWriteIntent Intent(SqlServerExcelPositionBatch.ExternalParent[] map)=>new(op,session,SqlExcelAppendCommand.FixtureKind,changes,
            [new(new(SqlWriteEntity.Contract,42,"excel_spec_history"),SqlWriteValue.From(SqlActSignatureCommand.Digest(map)))],protocolEpoch:epoch);
        var intent=Intent(parents);var ids=new[]{14L,15L}.Concat(positions).ToArray();
        var proof=new SqlExcelAppendCommand.SectionProof(ids,12,22,new string('A',64),new string('B',64));
        var packet=SqlExcelAppendCommand.PackSection(intent,nonce,proof,counts,independentOrders:true);
        Assert.Equal(ids,SqlExcelAppendCommand.UnpackSection(packet,new(intent),nonce,ids.Length,counts,independentOrders:true).Ids);
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(packet,new(Intent([new(14,secondParent.Id,0,2,12),new(15,Root.Id,2,1,5)])),nonce,ids.Length,counts,independentOrders:true));
        second.Positions.Add(new(){Name="Шкаф",Unit="шт",Number="3",Quantity=1,SourceRow=9});block.LastRow=9;
        var mixed=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(Root,Member,secondParent));
        Assert.Equal(new[]{14L,15L},mixed.ExistingSections);
        Assert.Equal(new[]{"Регулятор","Шкаф"},mixed.Added.Sections[1].Positions.Select(p=>p.Name));
        Assert.Equal(new[]{2,1},mixed.ParentTargets.Select(p=>p.Span!.Count));
        second.Positions.RemoveAt(1);block.Sections.RemoveAt(1);first.Positions.Insert(0,root2);
        block.FirstRow=1;root2.SourceRow=1;root2.Children[0].SourceRow=2;
        // Both parents now occupy ONE physical rank domain, while Excel lists
        // the later parent first. The same child label in two families is valid.
        var shared=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(Root,Member,secondParent with {SystemId=14,SectionPath="П1",SourceRow=1}));
        Assert.Equal(new[]{14L},shared.ExistingSections);
        Assert.Equal(new[]{secondParent.Id,Root.Id},shared.ParentTargets.Select(p=>p.Id));
        Assert.Equal(new[]{(14L,1),(14L,2)},shared.ParentTargets.Select(p=>(p.Span!.SectionId,p.Span.Count)));
        Assert.Equal(new[]{3},SqlExcelAppendCommand.DescribeFamilies(shared.Added).RowsPerSection);
        List<(long Id,long? Parent,int Order,bool OutOfKp)> old=[(Root.Id,null,10,false),(Member.Id,Root.Id,11,false),
            (301,null,12,false),(secondParent.Id,null,13,false),(302,null,14,false)];
        var requests=shared.ParentTargets.Select(p=>(p,p.Span!.Count)).ToArray();
        var plans=SqlExcelAppendCommand.PlanChildOrders(old,requests);
        Assert.Equal(new[]{16,12},plans.Select(p=>p.Order));
        Assert.Equal(new[]{new SqlExcelAppendCommand.ChildOrderShift(secondParent.Id,13,15),
            new SqlExcelAppendCommand.ChildOrderShift(301,12,14),new SqlExcelAppendCommand.ChildOrderShift(302,14,17)},plans[0].Shifts);
        Assert.Empty(plans[1].Shifts); // one CAS owns each rank preimage, even for the later parent's row
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanChildOrders([..old.Take(4),(302,null,13,false)],requests));
        SqlServerExcelPositionBatch.ExternalParent[] sharedMap=[new(14,secondParent.Id,0,1,16),new(14,Root.Id,1,2,12)];
        Assert.True(SqlServerExcelPositionBatch.ValidExternalParents(sharedMap,[14]));
        Assert.False(SqlServerExcelPositionBatch.ValidExternalParents([sharedMap[0],sharedMap[1] with {FirstIndex=0}]));
        Assert.False(SqlServerExcelPositionBatch.ValidExternalParents([sharedMap[0],sharedMap[1] with {Order=15}]));
        var sharedShape=SqlKpCopyUndoSql.AppendedChildrenShape(sharedMap,positions);
        Assert.Equal(new[]{(501L,14L,(long?)secondParent.Id,16),(502L,14L,(long?)Root.Id,12),(601L,14L,(long?)Root.Id,13)},
            sharedShape.Select(row=>(row.Id,row.SystemId,row.ParentId,row.Order)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedChildrenShape(sharedMap,[secondParent.Id,502,601]));
        var shiftedChanges=new[]{marker}.Concat(plans.SelectMany(p=>p.Shifts).Select(shift=>new SqlWriteChange(new(SqlWriteEntity.Position,shift.Id,"order"),
            SqlWriteValue.From(shift.Before),SqlWriteValue.From(shift.After))));
        SqlWriteIntent SharedIntent(SqlServerExcelPositionBatch.ExternalParent[] map)=>new(op,session,SqlExcelAppendCommand.FixtureKind,shiftedChanges,
            [new(new(SqlWriteEntity.Contract,42,"excel_spec_history"),SqlWriteValue.From(SqlActSignatureCommand.Digest(map)))],protocolEpoch:epoch);
        var sharedIds=new[]{14L}.Concat(positions).ToArray();var sharedIntent=SharedIntent(sharedMap);
        var sharedProof=new SqlExcelAppendCommand.SectionProof(sharedIds,16,23,new string('A',64),new string('B',64));
        var sharedPacket=SqlExcelAppendCommand.PackSection(sharedIntent,nonce,sharedProof,[3],independentOrders:true);
        Assert.Equal(sharedIds,SqlExcelAppendCommand.UnpackSection(sharedPacket,new(sharedIntent),nonce,sharedIds.Length,[3],independentOrders:true).Ids);
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(sharedPacket,new(SharedIntent([sharedMap[0] with {ParentId=Root.Id},sharedMap[1] with {ParentId=secondParent.Id}])),
            nonce,sharedIds.Length,[3],independentOrders:true));
    }

    [Fact]
    public void ChildOnlyAndNewRootFamilyInSeparateExistingSectionsShareSparseNativeMapAndOwnInverse()
    {
        var root=Root with {SourceRow=6};var member=Member with {SourceRow=7};
        var standalone=Root with {Id=201,SystemId=15,SectionPath="П2",Number="2",Name="Старый шкаф",SourceRow=3,
            HasChildren=false,ExtraJson=ExcelSourceIdentity.Initial("{\"basis\":\"СП-2\"}","Старый шкаф",1)};
        var block=new ExcelImportBlock {Sheet="Лист 1",FirstRow=2,LastRow=9};
        var ordinary=new ExcelImportSection{Name="П2"};var external=new ExcelImportSection{Name="П1"};
        block.Sections.Add(ordinary);block.Sections.Add(external);
        var kept=new ExcelImportPosition {Name=standalone.Name,Number=standalone.Number,Unit=standalone.Unit,Quantity=standalone.Quantity,Price=standalone.Price,SourceRow=3};
        kept.Extra["basis"]="СП-2";ordinary.Positions.Add(kept);
        var newRoot=new ExcelImportPosition{Name="Новая установка",Number="3",Unit="шт",Quantity=1,Price=200,SourceRow=4};
        newRoot.Children.Add(new(){Name="Регулятор",Unit="шт",Quantity=2,SourceRow=5});ordinary.Positions.Add(newRoot);
        var oldRoot=new ExcelImportPosition{Name=root.Name,Number=root.Number,Unit=root.Unit,Quantity=root.Quantity,Price=root.Price,SourceRow=6};
        oldRoot.Extra["basis"]="СП-1";external.Positions.Add(oldRoot);
        var oldChild=new ExcelImportPosition{Name=member.Name,Unit=member.Unit,Quantity=member.Quantity,SourceRow=7};
        oldChild.Extra["basis"]="ТУ-1";oldRoot.Children.Add(oldChild);
        oldRoot.Children.Add(new(){Name="Регулятор",Unit="шт",Quantity=2,SourceRow=8});
        oldRoot.Children.Add(new(){Name="Датчик",Unit="шт",Quantity=3,SourceRow=9});
        SqlExcelAppendCommand.SectionSelection? Select()
        {
            var projection=new ExcelExistingAreaProjection("",[root,member,standalone],new Dictionary<long,string>{{14,"П1"},{15,"П2"}},["П1","П2"])
                {NativeSections=[new(14,null,"П1",null),new(15,null,"П2",null)]};
            var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),projection.Rows,
                ExcelExistingUpdatePlan.Flatten([block]),projection.InsertionSystems);
            return SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,projection.NativeSections);
        }
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select());
        Assert.Equal(new[]{15L,14L},selected.ExistingSections);
        var parent=Assert.Single(selected.ParentTargets);
        Assert.Equal((root.Id,14L,2),(parent.Id,parent.Span!.SectionId,parent.Span.Count));
        Assert.Equal(new[]{standalone.Id,root.Id,member.Id},selected.Kept.Select(x=>x.Existing.Id));
        Assert.Equal(new[]{2,3,6,7},selected.Appended!.Select(p=>p.Ordinal));
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        Assert.Equal(new[]{2,2},layout.RowsPerSection);
        Assert.Equal(new[]{0,1,0,0},layout.ParentOrdinals);
        var rank=SqlExcelAppendCommand.PlanChildOrder([(root.Id,null,4,false),(member.Id,root.Id,5,false),(301,null,6,false)],parent,2);
        Assert.Equal(6,rank.Order);Assert.Equal(new[]{new SqlExcelAppendCommand.ChildOrderShift(301,6,8)},rank.Shifts);
        SqlKpCopyUndoSql.RootAppendTarget[] targets=[new(15,8),new(14,rank.Order)];
        SqlServerExcelPositionBatch.ExternalParent[] spans=[new(14,root.Id,2,2,rank.Order)];
        Assert.True(SqlServerExcelPositionBatch.ValidExternalParents(spans,selected.ExistingSections,allowGaps:true));
        Assert.False(SqlServerExcelPositionBatch.ValidExternalParents(spans,selected.ExistingSections));
        // A sparse source ordinal cannot be mistaken for a generated root index.
        using var stage=SqlServerExcelPositionBatch.NewTable();int index=0;long chars=0;
        Assert.Equal(1,SqlServerExcelPositionBatch.AddSectionRows(stage,15,selected.Added.Sections[0],ref index,ref chars,_=>throw new InvalidOperationException(),default,8,"hash"));
        SqlServerExcelPositionBatch.AddSectionRows(stage,14,selected.Added.Sections[1],ref index,ref chars,_=>throw new InvalidOperationException(),default,6,"hash",externalChildren:true);
        Assert.Equal(new[]{(0,15L,(int?)null,8),(1,15L,(int?)0,9),(2,14L,(int?)-1,6),(3,14L,(int?)-1,7)},stage.Rows.Cast<System.Data.DataRow>().Select(r=>
            ((int)r["idx"],(long)r["system_id"],r.IsNull("parent_idx") ? null : (int?)r["parent_idx"],(int)r["row_order"])));
        long[] ids=[501,502,601,602];
        var shape=SqlKpCopyUndoSql.AppendedRootsAndChildrenShape(targets,ids,layout.RowsPerSection,layout.ParentOrdinals,spans);
        Assert.Equal(new[]{(501L,15L,(long?)null,8),(502L,15L,(long?)501,9),(601L,14L,(long?)root.Id,6),(602L,14L,(long?)root.Id,7)},
            shape.Select(row=>(row.Id,row.SystemId,row.ParentId,row.Order)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsAndChildrenShape(targets,ids,layout.RowsPerSection,layout.ParentOrdinals,[spans[0] with {FirstIndex=1}]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsAndChildrenShape(targets,ids,layout.RowsPerSection,layout.ParentOrdinals,[spans[0] with {Count=1}]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsAndChildrenShape(targets,ids,layout.RowsPerSection,layout.ParentOrdinals,[spans[0] with {ParentId=501}]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsAndChildrenShape(targets,ids,layout.RowsPerSection,layout.ParentOrdinals,[spans[0] with {Order=7}]));
        // The new ordinary root in the external-child section joins the same packet.
        external.Positions.Add(new(){Name="Новая строка",Number="5",Unit="шт",Quantity=1,SourceRow=10});
        block.LastRow=10;
        var sameDomain=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select());
        Assert.Equal(new[]{2,3},SqlExcelAppendCommand.DescribeFamilies(sameDomain.Added).RowsPerSection);
        Assert.Equal(2,Assert.Single(sameDomain.ParentTargets).Span!.Count);
        Assert.Equal("Новая строка",sameDomain.Added.Sections[1].Positions[^1].Name);
        external.Positions.RemoveAt(1);
        // Whole newly unmatched sections can now enter the SAME packet. A full
        // family before the existing child span and a second new section after
        // it force the inverse to rebase source ordinals, not native parent IDs.
        var created=new ExcelImportSection{Name="П3"};
        var family=new ExcelImportPosition {Name="Новый узел",Number="1",Unit="шт",Quantity=1,SourceRow=1};
        family.Children.Add(new(){Name="Крепёж",Unit="шт",Quantity=2,SourceRow=2});created.Positions.Add(family);
        block.FirstRow=1;block.Sections.Insert(0,created);
        var another=new ExcelImportSection{Name="П4"};another.Positions.Add(new(){Name="Новая строка",Unit="шт",Quantity=1,SourceRow=10});
        block.Sections.Add(another);
        var whole=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select());
        Assert.Equal(new[]{0L,15L,14L,0L},whole.ExistingSections);
        Assert.Equal((root.Id,14L,2),(Assert.Single(whole.ParentTargets).Id,whole.ParentTargets[0].Span!.SectionId,whole.ParentTargets[0].Span!.Count));
        Assert.Equal(new[]{standalone.Id,root.Id,member.Id},whole.Kept.Select(x=>x.Existing.Id));
        var wholeLayout=SqlExcelAppendCommand.DescribeFamilies(whole.Added);
        Assert.Equal(new[]{2,2,2,1},wholeLayout.RowsPerSection);
        Assert.Equal(new[]{0,1,0,3,0,0,0},wholeLayout.ParentOrdinals);
        SqlKpCopyUndoSql.RootAppendTarget[] allTargets=[new(0,10),new(15,8),new(14,rank.Order),new(0,11)];
        SqlServerExcelPositionBatch.ExternalParent[] allSpans=[new(14,root.Id,4,2,rank.Order)];
        // System identity may numerically equal a retained POSITION identity.
        var allIds=new[]{root.Id,15L,14L,72L,801L,802L,501L,502L,601L,602L,901L};
        var proof=new SqlExcelAppendCommand.SectionProof(allIds,10,23,new string('A',64),new string('B',64));
        var partition=SqlExcelAppendCommand.DescribeMixed(allTargets,proof,wholeLayout.RowsPerSection,wholeLayout.ParentOrdinals,allSpans);
        Assert.Equal(new[]{root.Id,72L,801L,802L,901L},partition.NewIds);
        Assert.Equal(new[]{2,1},partition.NewCounts);Assert.Equal(new[]{0,1,0},partition.NewParents);
        Assert.Equal(new[]{501L,502L,601L,602L},partition.ExistingRows);
        Assert.Equal(new[]{2,2},partition.ExistingCounts);Assert.Equal(new[]{0,1,0,0},partition.ExistingParents);
        Assert.Equal(new[]{spans[0]},partition.ExistingExternalParents); // global idx=4 becomes existing-only idx=2
        var ownExisting=SqlKpCopyUndoSql.AppendedRootsAndChildrenShape(partition.ExistingTargets,partition.ExistingRows,
            partition.ExistingCounts,partition.ExistingParents,partition.ExistingExternalParents!);
        Assert.Equal(shape,ownExisting);
        var ownNew=SqlKpCopyUndoSql.AppendedShape(partition.NewIds,partition.NewOrder,partition.NewCounts,partition.NewParents);
        Assert.Equal(new[]{(801L,root.Id,(long?)null),(802L,root.Id,(long?)801),(901L,72L,(long?)null)},
            ownNew.Rows.Select(p=>(p.Id,p.SystemId,p.ParentId)));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.DescribeMixed(allTargets,proof,wholeLayout.RowsPerSection,wholeLayout.ParentOrdinals,[allSpans[0] with {FirstIndex=2}]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.DescribeMixed(allTargets,proof,wholeLayout.RowsPerSection,wholeLayout.ParentOrdinals,[allSpans[0] with {ParentId=802}]));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.DescribeMixed(allTargets,proof,wholeLayout.RowsPerSection,wholeLayout.ParentOrdinals,[allSpans[0] with {Count=1}]));
        var wrongParents=wholeLayout.ParentOrdinals!.ToArray();wrongParents[5]=5;
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.DescribeMixed(allTargets,proof,wholeLayout.RowsPerSection,wrongParents,allSpans));
        var op=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");var epoch=Guid.NewGuid();
        var marker=new SqlWriteChange(new(SqlWriteEntity.Contract,42,"excel_append_operation"),SqlWriteValue.From(null),SqlWriteValue.From(op.ToString("N")));
        var changes=new[]{marker}.Concat(rank.Shifts.Select(shift=>new SqlWriteChange(new(SqlWriteEntity.Position,shift.Id,"order"),
            SqlWriteValue.From(shift.Before),SqlWriteValue.From(shift.After))));
        SqlWriteIntent Intent(SqlServerExcelPositionBatch.ExternalParent[] map)=>new(op,session,SqlExcelAppendCommand.FixtureKind,changes,
            [new(new(SqlWriteEntity.Contract,42,"excel_spec_history"),SqlWriteValue.From(SqlActSignatureCommand.Digest(new{allTargets,map})))],protocolEpoch:epoch);
        var intent=Intent(allSpans);var packet=SqlExcelAppendCommand.PackSection(intent,nonce,proof,wholeLayout.RowsPerSection,wholeLayout.ParentOrdinals,independentOrders:true);
        Assert.Equal(allIds,SqlExcelAppendCommand.UnpackSection(packet,new(intent),nonce,allIds.Length,wholeLayout.RowsPerSection,wholeLayout.ParentOrdinals,independentOrders:true).Ids);
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(packet,new(Intent([allSpans[0] with {FirstIndex=2}])),
            nonce,allIds.Length,wholeLayout.RowsPerSection,wholeLayout.ParentOrdinals,independentOrders:true));
        // Ordinary portion may contain ONLY newly allocated sections; the
        // existing inverse is then exclusively the external child span.
        ordinary.Positions.Remove(newRoot);
        var allNewRest=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select());
        Assert.Equal(new[]{0L,14L,0L},allNewRest.ExistingSections);
        var restLayout=SqlExcelAppendCommand.DescribeFamilies(allNewRest.Added);
        var restIds=new[]{root.Id,14L,72L,801L,802L,601L,602L,901L};
        var rest=SqlExcelAppendCommand.DescribeMixed([new(0,10),new(14,rank.Order),new(0,11)],
            proof with {Ids=restIds},restLayout.RowsPerSection,restLayout.ParentOrdinals,[allSpans[0] with {FirstIndex=2}]);
        Assert.Equal(new[]{601L,602L},rest.ExistingRows);
        Assert.Equal(new[]{allSpans[0] with {FirstIndex=0}},rest.ExistingExternalParents);
        Assert.Null(rest.ExistingParents);
    }

    [Fact]
    public void OneRankDomainAppendsExternalChildrenAndNewRootFamiliesAfterTheShiftedSuffix()
    {
        var root=Root with {SourceRow=5};var member=Member with {SourceRow=6};
        var second=Root with {Id=201,Number="2",Name="Вторая установка",SourceRow=8,HasChildren=false,
            ExtraJson=ExcelSourceIdentity.Initial("{\"basis\":\"СП-2\"}","Вторая установка",1)};
        var block=new ExcelImportBlock {Sheet="Лист 1",FirstRow=2,LastRow=10};var section=new ExcelImportSection{Name="П1"};
        block.Sections.Add(section);
        var newRoot=new ExcelImportPosition {Name="Новый узел",Number="3",Unit="шт",Quantity=1,Price=200,SourceRow=3};
        newRoot.Children.Add(new(){Name="Регулятор",Unit="шт",Quantity=2,SourceRow=4});section.Positions.Add(newRoot);
        var oldRoot=new ExcelImportPosition{Name=root.Name,Number=root.Number,Unit=root.Unit,Quantity=root.Quantity,Price=root.Price,SourceRow=5};
        oldRoot.Extra["basis"]="СП-1";section.Positions.Add(oldRoot);
        var oldChild=new ExcelImportPosition{Name=member.Name,Unit=member.Unit,Quantity=member.Quantity,SourceRow=6};
        oldChild.Extra["basis"]="ТУ-1";oldRoot.Children.Add(oldChild);
        oldRoot.Children.Add(new(){Name="Регулятор",Unit="шт",Quantity=2,SourceRow=7});
        var secondRoot=new ExcelImportPosition{Name=second.Name,Number=second.Number,Unit=second.Unit,Quantity=second.Quantity,Price=second.Price,SourceRow=8};
        secondRoot.Extra["basis"]="СП-2";secondRoot.Children.Add(new(){Name="Регулятор",Unit="шт",Quantity=3,SourceRow=9});section.Positions.Add(secondRoot);
        section.Positions.Add(new(){Name="Новая строка",Number="4",Unit="шт",Quantity=1,SourceRow=10});
        SqlExcelAppendCommand.SectionSelection? Select(bool includeQuantity=false,params ExcelExistingDbRow[] rows)
        {
            var projection=new ExcelExistingAreaProjection("",rows,new Dictionary<long,string>{{14,"П1"}},["П1"])
                {NativeSections=[new(14,null,"П1",null)]};
            var plan=ExcelExistingUpdatePlan.Build(42,"shown",new string('A',64),projection.Rows,
                ExcelExistingUpdatePlan.Flatten([block]),projection.InsertionSystems);
            return SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,projection.NativeSections,includeQuantity);
        }
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(false,root,member,second));
        Assert.Equal(new[]{14L},selected.ExistingSections);
        Assert.Equal(new[]{(root.Id,14L,1),(second.Id,14L,1)},selected.ParentTargets.Select(p=>(p.Id,p.Span!.SectionId,p.Span.Count)));
        Assert.Equal(new[]{root.Id,member.Id,second.Id},selected.Kept.Select(p=>p.Existing.Id));
        Assert.Equal(new[]{1,2,5,7,8},selected.Appended!.Select(p=>p.Ordinal)); // original Excel source ordinals
        var added=Assert.Single(selected.Added.Sections);
        Assert.Equal(new[]{7,9,3,10},added.Positions.Select(p=>p.SourceRow)); // canonical leaves first, then new root families in original order
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        Assert.Equal(new[]{5},layout.RowsPerSection);Assert.Equal(new[]{0,0,0,3,0},layout.ParentOrdinals);
        List<(long Id,long? Parent,int Order,bool OutOfKp)> old=[(root.Id,null,10,false),(member.Id,root.Id,11,false),
            (301,null,12,false),(second.Id,null,13,false),(302,null,14,false)];
        var plans=SqlExcelAppendCommand.PlanChildOrders(old,selected.ParentTargets.Select(p=>(p,p.Span!.Count)).ToArray());
        Assert.Equal(new[]{12,15},plans.Select(p=>p.Order));Assert.Empty(plans[1].Shifts);
        Assert.Equal(new[]{new SqlExcelAppendCommand.ChildOrderShift(second.Id,13,14),new SqlExcelAppendCommand.ChildOrderShift(301,12,13),
            new SqlExcelAppendCommand.ChildOrderShift(302,14,16)},plans[0].Shifts);
        int tail=SqlExcelAppendCommand.ChildTailOrder(14,2,3);Assert.Equal(17,tail);
        Assert.Equal(int.MaxValue,SqlExcelAppendCommand.ChildTailOrder(int.MaxValue-3,2,1));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.ChildTailOrder(int.MaxValue-3,2,2));
        SqlKpCopyUndoSql.RootAppendTarget[] targets=[new(14,tail)];
        SqlServerExcelPositionBatch.ExternalParent[] spans=[new(14,root.Id,0,1,12),new(14,second.Id,1,1,15)];
        long[] ids=[601,602,501,502,503];
        var shape=SqlKpCopyUndoSql.AppendedRootsAndChildrenShape(targets,ids,layout.RowsPerSection,layout.ParentOrdinals,spans);
        Assert.Equal(new[]{(601L,14L,(long?)root.Id,12),(602L,14L,(long?)second.Id,15),(501L,14L,(long?)null,17),
            (502L,14L,(long?)501,18),(503L,14L,(long?)null,19)},shape.Select(row=>(row.Id,row.SystemId,row.ParentId,row.Order)));
        using var stage=SqlServerExcelPositionBatch.NewTable();int index=0;long chars=0;
        foreach(var span in spans)
        {
            var externalFamily=new ExcelImportSection{Name="П1"};externalFamily.Positions.AddRange(added.Positions.Skip(span.FirstIndex).Take(span.Count));
            SqlServerExcelPositionBatch.AddSectionRows(stage,14,externalFamily,ref index,ref chars,_=>throw new InvalidOperationException(),default,span.Order,"hash",externalChildren:true);
        }
        var ordinary=new ExcelImportSection{Name="П1"};ordinary.Positions.AddRange(added.Positions.Skip(2));
        Assert.Equal(2,SqlServerExcelPositionBatch.AddSectionRows(stage,14,ordinary,ref index,ref chars,_=>throw new InvalidOperationException(),default,tail,"hash"));
        Assert.Equal(new[]{(0,(int?)-1,12),(1,(int?)-1,15),(2,(int?)null,17),(3,(int?)2,18),(4,(int?)null,19)},stage.Rows.Cast<System.Data.DataRow>().Select(r=>
            ((int)r["idx"],r.IsNull("parent_idx")?null:(int?)r["parent_idx"],(int)r["row_order"])));
        var op=Guid.NewGuid();var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");var epoch=Guid.NewGuid();
        var marker=new SqlWriteChange(new(SqlWriteEntity.Contract,42,"excel_append_operation"),SqlWriteValue.From(null),SqlWriteValue.From(op.ToString("N")));
        var changes=new[]{marker}.Concat(plans.SelectMany(p=>p.Shifts).Select(shift=>new SqlWriteChange(new(SqlWriteEntity.Position,shift.Id,"order"),
            SqlWriteValue.From(shift.Before),SqlWriteValue.From(shift.After))));
        SqlWriteIntent Intent(int rootOrder)=>new(op,session,SqlExcelAppendCommand.FixtureKind,changes,
            [new(new(SqlWriteEntity.Contract,42,"excel_spec_history"),SqlWriteValue.From(SqlActSignatureCommand.Digest(new{rootOrder,spans})))],protocolEpoch:epoch);
        var intent=Intent(tail);var allIds=new[]{14L}.Concat(ids).ToArray();
        var proof=new SqlExcelAppendCommand.SectionProof(allIds,tail,23,new string('A',64),new string('B',64));
        var packet=SqlExcelAppendCommand.PackSection(intent,nonce,proof,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true);
        Assert.Equal(allIds,SqlExcelAppendCommand.UnpackSection(packet,new(intent),nonce,allIds.Length,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true).Ids);
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(packet,new(Intent(tail-1)),nonce,allIds.Length,
            layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsAndChildrenShape([new(14,15)],ids,layout.RowsPerSection,layout.ParentOrdinals,spans));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsAndChildrenShape(targets,ids,layout.RowsPerSection,[0,0,0,2,0],spans));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKpCopyUndoSql.AppendedRootsAndChildrenShape(targets,ids,layout.RowsPerSection,layout.ParentOrdinals,[spans[0],spans[1] with {FirstIndex=2}]));
        // The independent exact qty edit now joins the same mixed rank domain;
        // neither receiving parent is a qty target.
        var independent=root with {Id=301,Number="5",Name="Старая строка",SourceRow=11,HasChildren=false,Quantity=2m,
            ExtraJson=ExcelSourceIdentity.Initial("{}","Старая строка",2m)};
        section.Positions.Add(new(){Name=independent.Name,Number=independent.Number,Unit=independent.Unit,Quantity=3m,Price=independent.Price,SourceRow=11});
        block.LastRow=11;
        var combined=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(true,root,member,second,independent));
        Assert.Equal(9,Assert.Single(combined.ChangedOrdinals!));
        Assert.Equal(new[]{root.Id,member.Id,second.Id},combined.Kept.Select(p=>p.Existing.Id));
    }

    [Fact]
    public void PreviouslyImportedStandaloneTailRootCanReceiveItsFirstExactDirectChildrenWithoutRewritingIt()
    {
        IReadOnlyList<IReadOnlyList<object?>> rows=[
            ["№","Наименование","Ед.","Кол-во","Цена","Всего","Обоснование"],
            [null,"П1",null,null,null,null,null],
            [1,"Установка","шт",1,100,100,"СП-1"],
            [null,"Регулятор","шт",3,null,null,"ТУ-1"],
            [null,"Датчик","шт",4,null,null,"ТУ-2"],
            [null,"Итого",null,null,null,100,null]];
        var block=Assert.Single(ExcelImportParser.ParseWorkbook("спецификация.xlsx",[("Лист1",rows)]).Blocks);
        var standalone=Root with {HasChildren=false};
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(block,standalone).Selection);
        Assert.Equal(new[]{14L},selected.ExistingSections);
        var parent=Assert.IsType<SqlExcelAppendCommand.ChildAppendTarget>(selected.ChildParent);
        Assert.Equal((101L,"Установка",0),(parent.Id,parent.Name,parent.ExistingChildren));
        var kept=Assert.Single(selected.Kept);
        Assert.Equal(0,kept.Existing.OrdinaryFamilyChildCount);
        Assert.False(kept.Existing.HasChildren);
        Assert.False(kept.Existing.HasDependencies);
        Assert.Equal((standalone.Id,standalone.Quantity,standalone.Price,standalone.ExtraJson),
            (kept.Existing.Id,kept.Existing.Quantity,kept.Existing.Price,kept.Existing.ExtraJson));
        Assert.Equal(new[]{("Регулятор",4),("Датчик",5)},Assert.Single(selected.Added.Sections).Positions.Select(p=>(p.Name,p.SourceRow)));

        List<(long Id,long? Parent,int Order,bool OutOfKp)> old=[(17,null,0,false),(101,null,4,false)];
        var tail=SqlExcelAppendCommand.PlanChildOrder(old,parent,2);
        Assert.Equal(5,tail.Order);Assert.Empty(tail.Shifts);
        var later=SqlExcelAppendCommand.PlanChildOrder([..old,(19,null,5,false)],parent,2);
        Assert.Equal(5,later.Order);
        Assert.Equal(new[]{new SqlExcelAppendCommand.ChildOrderShift(19,5,7)},later.Shifts);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanChildOrder([..old,(102,101,5,false)],parent,2));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanChildOrder([(101,null,4,true)],parent,2));
        var owned=SqlKpCopyUndoSql.AppendedChildrenShape(new(14,5),parent.Id,[14,73]);
        Assert.Equal(new[]{(14L,(long?)101,5),(73L,(long?)101,6)},owned.Select(p=>(p.Id,p.ParentId,p.Order)));
        Assert.DoesNotContain(owned,p=>p.Id==101); // parent is never an owned generated row

        // A proven manual qty override on the receiving parent remains native.
        var manual=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(block,standalone with {Quantity=9m}).Selection);
        var retained=Assert.Single(manual.Kept);
        Assert.True(retained.PreserveParentQuantity);Assert.Equal((9m,1m),(retained.Existing.Quantity,retained.Source.Quantity));
        Assert.Equal(standalone.ExtraJson,retained.Existing.ExtraJson);
        Assert.False(ExcelExistingUpdatePlan.HasUnchangedImportQuantity(standalone with
            {ExtraJson="{\"excel_imported_qty\":\"1\",\"Excel_Imported_Qty\":\"1\"}"},exactKeys:true));
        // Absence means both the reader flag and the unfiltered native inverse
        // lookup agree. Missing/double-changed provenance, linked and changed identities still fail.
        foreach(var blocked in new[]{standalone with {HasChildren=true},standalone with {HasDependencies=true},standalone with {HasSignedAct=true},
            standalone with {IsImported=false},standalone with {SourceRow=null},
            standalone with {Quantity=9m,ExtraJson=ExcelSourceIdentity.Initial("{\"basis\":\"СП-1\"}",standalone.Name,99m)},
            standalone with {ExtraJson=ExcelSourceIdentity.Initial("{\"basis\":\"СП-1\"}",standalone.Name,99m)},
            standalone with {ExtraJson=ExcelSourceIdentity.Initial("{\"basis\":\"СП-1\"}","Иное имя",standalone.Quantity)}})
            Assert.Null(Select(block,blocked).Selection);
        Assert.Null(Select(block,standalone,Member).Selection);
        Assert.Null(Select(block,standalone,standalone with {Id=111,Unit="компл",Name=standalone.Name}).Selection);
    }

    [Fact]
    public void NonTailChildAppendShiftsOnlyExactLegacySuffixAndAuthenticatesEveryPreservedField()
    {
        var parent=new SqlExcelAppendCommand.ChildAppendTarget(101,"Установка",1);
        List<(long Id,long? Parent,int Order,bool OutOfKp)> old=[
            (17,null,0,false),(101,null,4,false),(102,101,5,false),
            (19,null,7,false),(20,19,8,false),(30,null,12,false)];
        var plan=SqlExcelAppendCommand.PlanChildOrder(old,parent,2);
        Assert.Equal(6,plan.Order);
        Assert.Equal(new[]{
            new SqlExcelAppendCommand.ChildOrderShift(19,7,9),new SqlExcelAppendCommand.ChildOrderShift(20,8,10),
            new SqlExcelAppendCommand.ChildOrderShift(30,12,14)},plan.Shifts);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanChildOrder(
            [(17,null,0,false),(101,null,4,false),(19,null,5,false),(102,101,6,false)],parent,2));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.PlanChildOrder(
            [..old.Take(5),(30,null,int.MaxValue-1,false)],parent,2));

        string Digest(bool shifted,bool restored=false,bool wrongRank=false,bool changedName=false,bool missing=false,bool otherRank=false)
        {
            using var contracts=new System.Data.DataTable();
            contracts.Columns.Add("id",typeof(long));contracts.Rows.Add(42L);
            using var systems=new System.Data.DataTable();
            systems.Columns.Add("id",typeof(long));systems.Rows.Add(14L);
            using var positions=new System.Data.DataTable();
            positions.Columns.Add("id",typeof(long));positions.Columns.Add("order",typeof(int));positions.Columns.Add("name",typeof(string));
            foreach(var row in old.OrderBy(row=>row.Id))
            {
                if(missing && row.Id==20)continue;
                int order=shifted ? (plan.Shifts.SingleOrDefault(shift=>shift.Id==row.Id)?.After??row.Order) : row.Order;
                if(wrongRank && row.Id==20 || otherRank && row.Id==17)order++;
                positions.Rows.Add(row.Id,order,changedName&&row.Id==20 ? "чужая правка" : "native "+row.Id);
            }
            using var rd=new System.Data.DataTableReader([contracts,systems,positions]);
            return SqlExcelAppendCommand.DigestRows(rd,default,shifted||restored ? plan.Shifts : null,restored);
        }
        var original=Digest(false);
        Assert.Equal(original,Digest(true));
        Assert.Equal(original,Digest(false,restored:true));
        Assert.Null(parent.Shifts); // tail/unplanned envelope remains byte-compatible
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(true,wrongRank:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(true,missing:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(true,restored:true));
        Assert.NotEqual(original,Digest(true,changedName:true));
        Assert.NotEqual(original,Digest(true,otherRank:true));
    }

    [Fact]
    public void ExternalDependenciesPhysicalFamilySourceIdentityAndExactValuesCannotBeSubstituted()
    {
        var block=Parse();
        foreach(var changed in new[]{Member with {HasDependencies=true},Member with {HasSignedAct=true},
            Member with {ParentId=888},Member with {HasChildren=true},Member with {SystemId=15},
            Member with {Quantity=3},Member with {Price=1},Member with {PurchasePrice=0},
            Member with {SourceRow=7},Member with {Formulas="{\"qty\":\"2\"}"},
            Member with {ExtraJson=ExcelSourceIdentity.Initial("{}","Крепёж",3)}})
            Assert.Null(Select(block,Root,changed).Selection);
        Assert.Null(Select(block,Root with {HasDependencies=true},Member).Selection);
        Assert.Null(Select(block,Root,Member,Member with {Id=105,Name="Дополнительная деталь"}).Selection);
        Assert.Null(Select(block,Root,Member,Root with {Id=113,Unit="компл",HasChildren=false}).Selection);
        block.Sections[0].Positions[0].Children.Clear();
        Assert.Null(Select(block,Root,Member).Selection);
    }
}

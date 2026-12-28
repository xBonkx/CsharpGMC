using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedExcelQuantityBatchEvidenceTests
{
    private static readonly string Hash = new('a', 64);
    private static readonly Guid Epoch = Guid.NewGuid();
    private static readonly SqlWriteFeedCursor Cursor = new(Epoch, 20, 1, 5);
    private static readonly SqlSectionIdentity Owner = new(42, 8, Epoch, "", "kp", 51, null,
        null, "", null, "КП", null, false, true);
    private static readonly string Nonce = Guid.NewGuid().ToString("N");

    private static ExcelExistingDbRow Existing(long id = 1, string source = "Труба") =>
        new(id, 7, null, "Раздел", "", "1", "Моя маркировка", "м", 2m, 100m, 20m, 10m, "Примечание",
            "", 3, ExcelSourceIdentity.Initial("{\"keep\":{\"id\":12}}", source, 2m), false, false, true);

    private static ExcelExistingSourceRow Incoming(ExcelExistingDbRow old, int ordinal = 1, string name = "Труба") =>
        new(ordinal, null, old.SectionPath, old.ParentName, old.Number, name, old.Unit, 3m, 999m, 200m, 0m,
            "Не заменять ручное примечание", 5 + ordinal, old.Id);

    private static SqlEstimateIdentityOriginal.Row Raw(ExcelExistingDbRow old) =>
        new(old.Id, old.SystemId, old.ParentId, null, false, SqlWriteValue.From(old.Name), SqlWriteValue.From(old.Unit),
            SqlWriteValue.From(9L), SqlWriteValue.From((double)old.Quantity), SqlWriteValue.From(null),
            SqlWriteValue.From(old.ExtraJson), SqlWriteValue.From(null));

    private static ExcelExistingUpdatePlan Plan(ExcelExistingDbRow[] existing, ExcelExistingSourceRow[] incoming,
        long objectId = 8, string areaMode = "", IReadOnlyDictionary<int, long>? map = null) =>
        ExcelExistingUpdatePlan.Build(42, SqlServerExcelExistingUpdate.ScopedSpecificationRevision(Cursor),
            Hash, existing, incoming, ["Раздел"], explicitMappings: map,
            composition: new(42, objectId, areaMode, [new(7, null, "Раздел", null)]));

    private static SqlWriteExecutionResult Confirm(SqlEstimateIdentityCommand command) =>
        new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(change=>new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired))));

    private static ScopedExcelQuantityBatchEvidence Prepare(ExcelExistingUpdatePlan plan,
        SqlEstimateIdentityOriginal.Row[] rows, int[] selected, SqlSectionIdentity? nativeOwner = null,
        SqlWriteFeedCursor? cursor = null, string? hash = null, CancellationToken token = default) =>
        ScopedExcelQuantityBatchEvidence.Prepare(plan, hash ?? Hash, cursor ?? Cursor, Owner,
            new(Nonce, nativeOwner ?? Owner, rows), selected, token);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuantityAndWholeNewSectionFamilyShareOneExactSelection(bool mixed)
    {
        var old=Existing();
        var block=new ExcelImportBlock {Sheet="Лист 1",FirstRow=2,LastRow=8};
        var existing=new ExcelImportSection{Name=old.SectionPath};
        existing.Positions.Add(new(){Name="Труба",Number=old.Number,Unit=old.Unit,Quantity=3m,
            Price=999m,PurchasePrice=200m,Note="Не заменять ручное примечание",SourceRow=3});
        block.Sections.Add(existing);
        var added=new ExcelImportSection{Name="Новый раздел"};
        block.Sections.Add(added);
        var root=new ExcelImportPosition{Name="Установка",Number="1",Unit="шт.",Quantity=1m,SourceRow=6};
        root.Children.Add(new(){Name="Комплектующая",Unit="шт.",Quantity=2m,SourceRow=7});
        added.Positions.Add(root);
        if(mixed)
        {
            var other=new ExcelImportPosition{Name="Фильтр",Number="2",Unit="шт.",Quantity=2m,SourceRow=4};
            other.Children.Add(new(){Name="Крепёж",Unit="шт.",Quantity=4m,SourceRow=5});
            existing.Positions.Add(other);
        }
        var plan=Plan([old],ExcelExistingUpdatePlan.Flatten([block]).ToArray());
        ExcelExistingSectionIdentity[] sections=[new(7,null,old.SectionPath,null)];
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,sections,includeQuantity:true));
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,sections));
        Assert.Equal(new[]{1},selected.ChangedOrdinals);
        Assert.Equal(mixed ? new[]{7L,0L} : Array.Empty<long>(),selected.ExistingSections);
        Assert.Equal(Enumerable.Range(2,mixed ? 4 : 2),selected.Appended!.Select(source=>source.Ordinal));
        var layout=SqlExcelAppendCommand.DescribeFamilies(selected.Added);
        Assert.Equal(mixed ? new[]{2,2} : new[]{2},layout.RowsPerSection);
        Assert.Equal(mixed ? new[]{0,1,0,3} : new[]{0,1},layout.ParentOrdinals);
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(plan,[Raw(old)],[1])); // cannot publish qty-only
        var native=new SqlEstimateIdentityOriginal(Nonce,Owner,[Raw(old)]);
        ScopedExcelQuantityBatchEvidence Combined(ExcelExistingUpdatePlan source,SqlExcelAppendCommand.SectionSelection selection,int[] ordinals) =>
            ScopedExcelQuantityBatchEvidence.Prepare(source,Hash,Cursor,Owner,native,ordinals,appendSelection:selection);
        var evidence=Combined(plan,selected,[1]);
        var edit=Assert.Single(evidence.Edits);
        Assert.Equal(old.Id,edit.Existing.Id);
        Assert.Equal(3d,edit.NextQuantity.Value);
        Assert.Equal(old.ExtraJson,edit.NativeOriginal.Extra.Value);
        var forward=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),Guid.NewGuid());
        var undo=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),Guid.NewGuid(),inverse:true);
        Assert.Equal(forward.Intent.Changes.Select(c=>(c.Target,c.Expected,c.Desired)),undo.Intent.Changes.Select(c=>(c.Target,c.Desired,c.Expected)));
        var operation=Guid.NewGuid();var session=Guid.NewGuid();
        var marker=new SqlWriteChange(new(SqlWriteEntity.Contract,Owner.ContractId,"excel_append_operation"),
            SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")));
        var packetIntent=new SqlWriteIntent(operation,session,SqlExcelAppendCommand.FixtureKind,
            new[]{marker}.Concat(forward.Intent.Changes),protocolEpoch:Epoch);
        var map=mixed ? new[]{7L,20L,100L,101L,102L,103L} : new[]{20L,102L,103L};
        var proof=new SqlExcelAppendCommand.SectionProof(map,mixed ? 10 : 4,21,new string('A',64),new string('B',64));
        var packet=SqlExcelAppendCommand.PackSection(packetIntent,Nonce,proof,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:mixed);
        var confirmed=SqlExcelAppendCommand.UnpackSection(packet,new(packetIntent),Nonce,map.Length,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:mixed);
        if(mixed)
        {
            var shape=SqlExcelAppendCommand.DescribeMixed([new(7,10),new(0,4)],confirmed,layout.RowsPerSection,layout.ParentOrdinals);
            Assert.Equal(new[]{20L,102L,103L},shape.NewIds);
            Assert.Equal(new[]{100L,101L},shape.ExistingRows);
            Assert.Equal(new[]{0,1},shape.ExistingParents);
        }
        else Assert.Equal(map,confirmed.Ids);
        var appendOnly=new SqlWriteIntent(operation,session,SqlExcelAppendCommand.FixtureKind,[marker],protocolEpoch:Epoch);
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(packet,new(appendOnly),Nonce,map.Length,
            layout.RowsPerSection,layout.ParentOrdinals,independentOrders:mixed)); // receipt is bound to the qty pairs too
        Assert.Throws<SqlWriteDependencyException>(()=>Combined(plan,selected,[1,2]));
        Assert.Throws<SqlWriteDependencyException>(()=>Combined(plan,selected with {Appended=selected.Appended!.Skip(1).ToArray()},[1]));
        root.Children[0].Quantity=3m;
        var changed=Plan([old],ExcelExistingUpdatePlan.Flatten([block]).ToArray());
        Assert.Throws<SqlWriteDependencyException>(()=>Combined(changed,selected,[1])); // same ordinal is not same native input
        root.Children[0].Extra["position_id"]=old.Id.ToString();
        var ambiguous=Plan([old],ExcelExistingUpdatePlan.Flatten([block]).ToArray());
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,ambiguous.Differences,sections,includeQuantity:true));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void QuantityAndChildOnlyAppendShareExactRankAndQuantityWitness(bool hasMember,bool nonTail)
    {
        var old=Existing() with {Number="2",SourceRow=nonTail ? 6 : 2};
        var parent=Existing(101,"Установка") with {Name="Установка",Number="1",Unit="шт.",Quantity=1m,
            PurchasePrice=null,WorkPrice=null,Note="",SourceRow=3,HasChildren=hasMember,HasDependencies=hasMember,
            OrdinaryFamilyChildCount=hasMember ? 1 : 0,ExtraJson=ExcelSourceIdentity.Initial("{}","Установка",1m)};
        var member=parent with {Id=102,ParentId=parent.Id,ParentName=parent.Name,Name="Крепёж",Number="",Quantity=2m,
            Price=0m,SourceRow=4,HasChildren=false,HasDependencies=true,OrdinaryFamilyChildCount=0,
            ExtraJson=ExcelSourceIdentity.Initial("{}","Крепёж",2m)};
        var block=new ExcelImportBlock {Sheet="Лист 1",FirstRow=1,LastRow=6};
        var section=new ExcelImportSection{Name=old.SectionPath};block.Sections.Add(section);
        var root=new ExcelImportPosition {Name=parent.Name,Number=parent.Number,Unit=parent.Unit,Quantity=parent.Quantity,Price=parent.Price,SourceRow=3};
        if(hasMember)root.Children.Add(new(){Name=member.Name,Unit=member.Unit,Quantity=member.Quantity,SourceRow=4});
        root.Children.Add(new(){Name="Регулятор",Unit="шт.",Quantity=3m,SourceRow=5});
        var qty=new ExcelImportPosition{Name="Труба",Number=old.Number,Unit=old.Unit,Quantity=3m,Price=999m,SourceRow=old.SourceRow!.Value};
        section.Positions.AddRange(nonTail ? new[]{root,qty} : new[]{qty,root});
        var rows=hasMember ? new[]{old,parent,member} : new[]{old,parent};
        ExcelExistingUpdatePlan Match()=>Plan(rows,ExcelExistingUpdatePlan.Flatten([block]).ToArray());
        var plan=Match();
        ExcelExistingSectionIdentity[] nativeSections=[new(7,null,old.SectionPath,null)];
        var selected=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,nativeSections,includeQuantity:true));
        var appendedParent=Assert.IsType<SqlExcelAppendCommand.ChildAppendTarget>(selected.ChildParent);
        Assert.Equal((parent.Id,parent.Name,hasMember?1:0),(appendedParent.Id,appendedParent.Name,appendedParent.ExistingChildren));
        Assert.Equal(new[]{7L},selected.ExistingSections);
        Assert.Equal(hasMember ? new[]{parent.Id,member.Id} : new[]{parent.Id},selected.Kept.Select(row=>row.Existing.Id));
        var addition=Assert.Single(selected.Appended!);
        Assert.Equal("Регулятор",addition.Name);Assert.NotNull(addition.ParentOrdinal);
        var ordinal=Assert.Single(selected.ChangedOrdinals!);
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(plan,[Raw(old)],[ordinal]));
        var native=new SqlEstimateIdentityOriginal(Nonce,Owner,rows.Select(Raw));
        ScopedExcelQuantityBatchEvidence Combined(SqlExcelAppendCommand.SectionSelection selection)=>
            ScopedExcelQuantityBatchEvidence.Prepare(plan,Hash,Cursor,Owner,native,[ordinal],appendSelection:selection);
        var evidence=Combined(selected);
        Assert.Equal(old.Id,Assert.Single(evidence.Edits).Existing.Id);
        Assert.Throws<SqlWriteDependencyException>(()=>Combined(selected with {ChildParent=appendedParent with {Id=old.Id}}));

        int oldOrder=nonTail ? (hasMember?6:5) : 0;
        var originalRanks=new List<(long Id,long? Parent,int Order,bool OutOfKp)> { (parent.Id,null,4,false),(old.Id,null,oldOrder,false) };
        if(hasMember)originalRanks.Add((member.Id,parent.Id,5,false));
        originalRanks.Sort((a,b)=>a.Order.CompareTo(b.Order));
        var order=SqlExcelAppendCommand.PlanChildOrder(originalRanks,appendedParent,1);
        Assert.Equal(hasMember?6:5,order.Order);
        if(nonTail)Assert.Equal(new[]{new SqlExcelAppendCommand.ChildOrderShift(old.Id,oldOrder,oldOrder+1)},order.Shifts);
        else Assert.Empty(order.Shifts);
        var child=Assert.Single(SqlKpCopyUndoSql.AppendedChildrenShape(new(7,order.Order),parent.Id,[303]));
        Assert.Equal((303L,7L,(long?)parent.Id,order.Order),(child.Id,child.SystemId,child.ParentId,child.Order));
        var operation=Guid.NewGuid();var session=Guid.NewGuid();
        var quantity=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,operation,session);
        var marker=new SqlWriteChange(new(SqlWriteEntity.Contract,Owner.ContractId,"excel_append_operation"),
            SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")));
        var shifts=order.Shifts.Select(shift=>new SqlWriteChange(new(SqlWriteEntity.Position,shift.Id,"order"),
            SqlWriteValue.From(shift.Before),SqlWriteValue.From(shift.After)));
        var combined=new SqlWriteIntent(operation,session,SqlExcelAppendCommand.FixtureKind,
            new[]{marker}.Concat(shifts).Concat(quantity.Intent.Changes),protocolEpoch:Epoch);
        Assert.Equal(nonTail?3:2,combined.Changes.Count(change=>change.Target.Entity==SqlWriteEntity.Position && change.Target.Id==old.Id));
        var proof=new SqlExcelAppendCommand.SectionProof([7,303],order.Order,21,new string('A',64),new string('B',64));
        var packet=SqlExcelAppendCommand.PackSection(combined,Nonce,proof,[1],independentOrders:true);
        Assert.Equal(proof.Ids,SqlExcelAppendCommand.UnpackSection(packet,new(combined),Nonce,2,[1],independentOrders:true).Ids);
        var appendOnly=new SqlWriteIntent(operation,session,SqlExcelAppendCommand.FixtureKind,new[]{marker}.Concat(shifts),protocolEpoch:Epoch);
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(packet,new(appendOnly),Nonce,2,[1],independentOrders:true));

        string Frame(bool after,bool normalize,bool wrongOrder=false,bool wrongQuantity=false,bool wrongHandField=false,bool wrongParentQuantity=false)
        {
            using var contracts=new System.Data.DataTable();contracts.Columns.Add("id",typeof(long));contracts.Rows.Add(42L);
            using var systems=new System.Data.DataTable();systems.Columns.Add("id",typeof(long));systems.Rows.Add(7L);
            using var positions=new System.Data.DataTable();positions.Columns.Add("id",typeof(long));positions.Columns.Add("order",typeof(int));
            positions.Columns.Add("qty",typeof(double));positions.Columns.Add("extra_json",typeof(string));positions.Columns.Add("name",typeof(string));
            var edit=Assert.Single(evidence.Edits);
            var q=(double)(after?edit.NextQuantity.Value:edit.NativeOriginal.Quantity.Value)!;
            positions.Rows.Add(old.Id,oldOrder+(after&&nonTail?1:0)+(wrongOrder?1:0),wrongQuantity?Math.BitIncrement(q):q,
                after?edit.NextProvenance.Value:edit.NativeOriginal.Extra.Value,wrongHandField?"Чужая правка":old.Name);
            positions.Rows.Add(parent.Id,4,wrongParentQuantity?Math.BitIncrement((double)parent.Quantity):(double)parent.Quantity,parent.ExtraJson,parent.Name);
            if(hasMember)positions.Rows.Add(member.Id,5,(double)member.Quantity,member.ExtraJson,member.Name);
            using var reader=new System.Data.DataTableReader([contracts,systems,positions]);
            return SqlExcelAppendCommand.DigestRows(reader,default,normalize?order.Shifts:null,restored:!after,quantity:normalize?evidence.Edits:null);
        }
        var baseline=Frame(false,false);
        Assert.Equal(baseline,Frame(true,true)); // rank and qty/extra on the same row normalize independently
        Assert.Equal(baseline,Frame(false,true)); // own Undo must restore both
        Assert.Throws<SqlWriteDependencyException>(()=>Frame(true,true,wrongQuantity:true));
        if(nonTail)Assert.Throws<SqlWriteDependencyException>(()=>Frame(true,true,wrongOrder:true));
        else Assert.NotEqual(baseline,Frame(true,true,wrongOrder:true));
        Assert.NotEqual(baseline,Frame(true,true,wrongHandField:true));
        Assert.NotEqual(baseline,Frame(true,true,wrongParentQuantity:true)); // not an owned qty target

        // The receiving parent may differ from the incoming qty, but its own
        // native amount and provenance stay untouched. An independent real qty
        // change plus a new root family now shares this SAME shifted rank domain.
        root.Quantity=2m;block.LastRow=8;
        var newRoot=new ExcelImportPosition {Name="Новая установка",Number="3",Unit="шт.",Quantity=1m,SourceRow=7};
        newRoot.Children.Add(new(){Name="Регулятор",Unit="шт.",Quantity=2m,SourceRow=8});section.Positions.Add(newRoot);
        var mixedPlan=Match();
        var mixed=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,mixedPlan.Differences,nativeSections,includeQuantity:true));
        Assert.Equal(ordinal,Assert.Single(mixed.ChangedOrdinals!));
        Assert.Equal(new[]{3},SqlExcelAppendCommand.DescribeFamilies(mixed.Added).RowsPerSection);
        var retained=Assert.Single(mixed.Kept,row=>row.PreserveParentQuantity);
        Assert.Equal((parent.Id,1m,2m,parent.ExtraJson),(retained.Existing.Id,retained.Existing.Quantity,retained.Source.Quantity,retained.Existing.ExtraJson));
        Assert.Throws<SqlWriteDependencyException>(()=>Combined(mixed)); // stale comparison cannot bless an updated parent source
        ScopedExcelQuantityBatchEvidence MixedEvidence(ExcelExistingUpdatePlan current,SqlEstimateIdentityOriginal raw,SqlExcelAppendCommand.SectionSelection selection)=>
            ScopedExcelQuantityBatchEvidence.Prepare(current,Hash,Cursor,Owner,raw,[ordinal],appendSelection:selection);
        var actual=MixedEvidence(mixedPlan,native,mixed);
        Assert.Equal(old.Id,Assert.Single(actual.Edits).Existing.Id);
        Assert.All(SqlEstimateIdentityCommand.CreateExcelQuantityBatch(actual,operation,session).Intent.Changes,change=>Assert.Equal(old.Id,change.Target.Id));
        int nativeMax=originalRanks[^1].Order;int tail=SqlExcelAppendCommand.ChildTailOrder(nativeMax,1,2);
        SqlServerExcelPositionBatch.ExternalParent[] ext=[new(7,parent.Id,0,1,order.Order)];
        var mixedLayout=SqlExcelAppendCommand.DescribeFamilies(mixed.Added);
        var shape=SqlKpCopyUndoSql.AppendedRootsAndChildrenShape([new(7,tail)],[303,304,305],mixedLayout.RowsPerSection,mixedLayout.ParentOrdinals,ext);
        Assert.Equal(new[]{(303L,(long?)parent.Id,order.Order),(304L,(long?)null,tail),(305L,(long?)304,tail+1)},shape.Select(row=>(row.Id,row.ParentId,row.Order)));
        Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(mixedPlan,Hash,Cursor,Owner,native,
            [ordinal,retained.Source.Ordinal],appendSelection:mixed)); // cannot opt the preserved parent into the qty CAS

        // A manual native parent override is also preserved when the file still
        // contains the exact original import baseline amount.
        root.Quantity=1m;
        var manual=parent with {Quantity=4m};
        var manualRows=rows.Select(row=>row.Id==manual.Id ? manual : row).ToArray();
        var manualPlan=Plan(manualRows,ExcelExistingUpdatePlan.Flatten([block]).ToArray());
        var manualSelection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,manualPlan.Differences,nativeSections,includeQuantity:true));
        var saved=Assert.Single(manualSelection.Kept,row=>row.PreserveParentQuantity);
        Assert.Equal((4m,1m,parent.ExtraJson),(saved.Existing.Quantity,saved.Source.Quantity,saved.Existing.ExtraJson));
        var manualNative=new SqlEstimateIdentityOriginal(Nonce,Owner,manualRows.Select(Raw));
        Assert.Equal(old.Id,Assert.Single(MixedEvidence(manualPlan,manualNative,manualSelection).Edits).Existing.Id);
        root.Quantity=2m; // neither the current SQL quantity NOR source equals the stored baseline
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,Plan(manualRows,ExcelExistingUpdatePlan.Flatten([block]).ToArray()).Differences,nativeSections,includeQuantity:true));
    }

    [Fact]
    public void CompanyKpPreparesQuantityTogetherWithExcelProvenanceAndPreservesCustomFields()
    {
        var old = Existing();
        var staged = Prepare(Plan([old], [Incoming(old)]), [Raw(old)], [1]);
        Assert.Equal(51, staged.Owner.CompanyId);
        Assert.Equal(Hash, staged.FileFingerprint);
        var edit = Assert.Single(staged.Edits);
        Assert.Equal(new[] { "qty", "extra_json" }, edit.Changes.Select(x => x.Target.Field));
        Assert.Equal(2d, edit.Changes[0].Expected.Value);
        Assert.Equal(3d, edit.Changes[0].Desired.Value);
        Assert.Equal(old.ExtraJson, edit.Changes[1].Expected.Value);
        using var updated = JsonDocument.Parse(Assert.IsType<string>(edit.NextProvenance.Value));
        Assert.Equal("3", updated.RootElement.GetProperty("excel_imported_qty").GetString());
        Assert.Equal("Труба", updated.RootElement.GetProperty("src").GetString());
        Assert.Equal(12, updated.RootElement.GetProperty("keep").GetProperty("id").GetInt32());
        Assert.Equal("Моя маркировка", edit.NativeOriginal.Name.Value);
    }

    [Fact]
    public void CombinedQuantityUsesExactNativePreimagesAndReversedTypedPairs()
    {
        var old=Existing();
        var staged=Prepare(Plan([old],[Incoming(old)]),[Raw(old)],[1]);
        var forward=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(staged,Guid.NewGuid(),Guid.NewGuid());
        var inverse=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(staged,Guid.NewGuid(),Guid.NewGuid(),inverse:true);
        Assert.Equal(forward.Intent.Changes.Select(c=>(c.Target,c.Expected,c.Desired)),
            inverse.Intent.Changes.Select(c=>(c.Target,c.Desired,c.Expected)));

        var edit=Assert.Single(staged.Edits);
        string Digest(bool after,bool restored=false,bool wrongQty=false,bool wrongExtra=false,bool wrongHandField=false,bool missing=false)
        {
            using var contracts=new System.Data.DataTable();
            contracts.Columns.Add("id",typeof(long));contracts.Rows.Add(42L);
            using var systems=new System.Data.DataTable();
            systems.Columns.Add("id",typeof(long));systems.Rows.Add(7L);
            using var positions=new System.Data.DataTable();
            positions.Columns.Add("id",typeof(long));positions.Columns.Add("qty",typeof(double));
            positions.Columns.Add("extra_json",typeof(string));positions.Columns.Add("name",typeof(string));
            if(!missing)
            {
                double qty=(double)(after ? edit.NextQuantity.Value : edit.NativeOriginal.Quantity.Value)!;
                var extra=(string)(after ? edit.NextProvenance.Value : edit.NativeOriginal.Extra.Value)!;
                positions.Rows.Add(old.Id,wrongQty ? Math.BitIncrement(qty) : qty,wrongExtra ? extra+" " : extra,
                    wrongHandField ? "чужая правка" : old.Name);
            }
            positions.Rows.Add(2L,5d,"{}","ручная строка");
            using var reader=new System.Data.DataTableReader([contracts,systems,positions]);
            return SqlExcelAppendCommand.DigestRows(reader,default,restored:restored,quantity:after||restored ? staged.Edits : null);
        }
        var original=Digest(false);
        Assert.Equal(original,Digest(true));
        Assert.Equal(original,Digest(false,restored:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(true,wrongQty:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(true,wrongExtra:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(true,missing:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(true,restored:true));
        Assert.NotEqual(original,Digest(true,wrongHandField:true));
    }

    [Fact]
    public void MultipleSelectionsStayOneImmutableCanonicalPackageAndNeverSilentlyDropRows()
    {
        var first = Existing();
        var second = Existing(2, "Хомут");
        var plan = Plan([first, second], [Incoming(second, 1, "Хомут"), Incoming(first, 2)]);
        var selected = new[] { 1, 2 };
        var staged = Prepare(plan, [Raw(second), Raw(first)], selected);
        selected[0] = 50;
        Assert.Equal(new long[] { 1, 2 }, staged.Edits.Select(edit => edit.Existing.Id));
        Assert.Equal(new[] { 2, 1 }, staged.Edits.Select(edit => edit.SourceOrdinal));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(plan, [Raw(first), Raw(second)], [1, 1]));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(plan, [Raw(first)], [1, 2]));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(plan, [Raw(first), Raw(second)], []));
    }

    [Fact]
    public void AppliedSubsetCannotPickAdditionalRowsOrChangeFrozenEvidence()
    {
        var first = Existing();
        var second = Existing(2, "Хомут");
        var plan = Plan([first, second], [Incoming(second, 1, "Хомут"), Incoming(first, 2)]);
        var whole = Prepare(plan, [Raw(second), Raw(first)], [1, 2]);
        var selected = whole.SelectOrdinals([2]);
        Assert.Equal(1, Assert.Single(selected.Edits).Existing.Id);
        Assert.Equal(whole.Owner, selected.Owner);
        Assert.Same(whole.Cursor, selected.Cursor);
        Assert.Equal(whole.Nonce, selected.Nonce);
        Assert.Equal(whole.PlanId, selected.PlanId);
        Assert.Equal(whole.FileFingerprint, selected.FileFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => whole.SelectOrdinals([2, 2]));
        Assert.Throws<SqlWriteDependencyException>(() => whole.SelectOrdinals([3]));
        Assert.Throws<SqlWriteDependencyException>(() => whole.SelectOrdinals([]));
    }

    [Fact]
    public void CompanyObjectCursorFileManualMappingAndAreaDriftAllReject()
    {
        var old = Existing();
        var raw = Raw(old);
        var input = Incoming(old);
        var plan = Plan([old], [input]);
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(plan, [raw], [1], nativeOwner: Owner with { CompanyId = 6 }));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Plan([old], [input], objectId: 99), [raw], [1]));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(plan, [raw], [1],
            cursor: new SqlWriteFeedCursor(Epoch, 21, 1, 5)));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(plan, [raw], [1], hash: new string('b', 64)));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Plan([old], [input], areaMode: "rect"), [raw], [1]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            Prepare(Plan([old], [input], map: new Dictionary<int, long> { [1] = old.Id }), [raw], [1]));
    }

    [Fact]
    public void DependenciesFormulaOrAdjacentNativeFloatCannotSlipThroughRoundedPreview()
    {
        var old = Existing();
        var input = Incoming(old);
        var plan = Plan([old], [input]);
        var raw = Raw(old);
        Assert.Throws<SqlWriteDependencyException>(() =>
            Prepare(plan, [raw with { Quantity = SqlWriteValue.From(Math.BitIncrement(2d)) }], [1]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            Prepare(plan, [raw with { Formulas = SqlWriteValue.From("{\"qty\":\"1+1\"}") }], [1]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            Prepare(plan, [raw with { StageSource = 4 }], [1]));
        var blocked = old with { HasDependencies = true };
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Plan([blocked], [input]), [Raw(blocked)], [1]));
        var signed = old with { HasSignedAct = true };
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Plan([signed], [input]), [Raw(signed)], [1]));
        var area = old with { AreaMember = true };
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Plan([area], [input]), [Raw(area)], [1]));
    }

    [Fact]
    public void MissingWorkbookRowStaysInformationalWhileExactMatchCanUpdate()
    {
        var old = Existing();
        var absent = Existing(2, "Хомут") with { Price = 87m, PurchasePrice = 42m, Note = "сохранить" };
        var plan = Plan([old, absent], [Incoming(old)]);
        var omitted = Assert.Single(plan.Differences, row => row.Kind == ExcelExistingChangeKind.DeletedInSource);
        Assert.Equal(absent, omitted.Existing);
        Assert.Null(omitted.Source);
        omitted.Apply = true;
        Assert.False(omitted.Apply);

        SqlEstimateIdentityOriginal.Row[] rows = [Raw(old), Raw(absent)];
        var staged = Prepare(plan, rows, [1]);
        var edit = Assert.Single(staged.Edits);
        Assert.Equal(old.Id, edit.Existing.Id);
        var writer = SqlEstimateIdentityCommand.CreateExcelQuantityBatch(staged, Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(new[] { "extra_json", "qty" }, writer.Intent.Changes.Select(change => change.Target.Field));
        Assert.All(writer.Intent.Changes, change => Assert.Equal(old.Id, change.Target.Id));
        Assert.Throws<SqlWriteDependencyException>(() => staged.SelectOrdinals([2]));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(plan, rows, [2]));
    }

    [Theory]
    [InlineData("customer")]
    [InlineData("purchase")]
    [InlineData("work")]
    [InlineData("note")]
    public void ReadOnlyPriceOrNoteDifferenceDoesNotBlockAnotherExactQuantity(string field)
    {
        var old = Existing();
        var preserved = Existing(2, "Хомут");
        var sameQuantity = Incoming(preserved, 2, "Хомут") with
        {
            Quantity = preserved.Quantity, Price = preserved.Price, PurchasePrice = preserved.PurchasePrice,
            WorkPrice = preserved.WorkPrice, Note = preserved.Note
        };
        var withoutQuantityChange = field switch
        {
            "customer" => sameQuantity with { Price = 999m },
            "purchase" => sameQuantity with { PurchasePrice = 999m },
            "work" => sameQuantity with { WorkPrice = 999m },
            _ => sameQuantity with { Note = "Из Excel" }
        };
        var plan = Plan([old, preserved], [Incoming(old), withoutQuantityChange]);
        var readOnly = Assert.Single(plan.Differences, row => row.Kind == ExcelExistingChangeKind.Conflict);
        Assert.Equal(preserved, readOnly.Existing);
        Assert.False(readOnly.SafeToApply);

        SqlEstimateIdentityOriginal.Row[] rows = [Raw(old), Raw(preserved)];
        var staged = Prepare(plan, rows, [1]);
        var edit = Assert.Single(staged.Edits);
        Assert.Equal(old.Id, edit.Existing.Id);
        Assert.Equal(new[] { "qty", "extra_json" }, edit.Changes.Select(change => change.Target.Field));
        Assert.Throws<SqlWriteDependencyException>(() => staged.SelectOrdinals([2]));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(plan, rows, [2]));
    }

    [Fact]
    public void ProtectedQuantityAndNonexactNameStillBlockASeparateSelection()
    {
        var old = Existing();
        var other = Existing(2, "Хомут") with { Formulas = "{\"qty\":\"=1+1\"}" };
        Assert.Throws<SqlWriteDependencyException>(() =>
            Prepare(Plan([old, other], [Incoming(old), Incoming(other, 2, "Хомут")]), [Raw(old), Raw(other)], [1]));

        var sameQuantityDifferentName = Incoming(other, 2, "ХОМУТ") with { Quantity = other.Quantity };
        var normal = other with { Formulas = "" };
        Assert.Throws<SqlWriteDependencyException>(() =>
            Prepare(Plan([old, normal], [Incoming(old), sameQuantityDifferentName]), [Raw(old), Raw(normal)], [1]));
    }

    [Fact]
    public void NewOrdinaryWorkbookRowIsShownButCannotBeInsertedWithExactQuantityUpdate()
    {
        var old = Existing();
        var newSource = Incoming(old, 2, "Отвод") with { StableId = null, Number = "2" };
        var input = Incoming(old);
        var plan = Plan([old], [input, newSource]);
        var addition = Assert.Single(plan.Differences, row => row.Kind == ExcelExistingChangeKind.Added);
        Assert.True(addition.SafeForBulk);
        var published = ScopedExcelQuantityBatchEvidence.ForScopedPreview(addition);
        Assert.Equal(addition.Source, published.Source);
        Assert.False(published.ScopedApplyAllowed);
        published.Apply = true;
        Assert.False(published.Apply);
        Assert.Contains("В КП не добавится", published.Explanation);
        var staged = Prepare(plan, [Raw(old)], [1]);
        Assert.Equal(old.Id, Assert.Single(staged.Edits).Existing.Id);
        Assert.All(SqlEstimateIdentityCommand.CreateExcelQuantityBatch(staged, Guid.NewGuid(), Guid.NewGuid()).Intent.Changes,
            change => Assert.Equal(old.Id, change.Target.Id));
        Assert.Throws<SqlWriteDependencyException>(() => ApplyBoth(plan));
        addition.Apply = true;
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(plan, [Raw(old)], [1]));

        foreach (var unproved in new[]
        {
            newSource with { StableId = 987 }, newSource with { SectionPath = "Новый раздел" },
            newSource with { ParentOrdinal = 1, ParentName = input.Name },
        })
            Assert.Throws<SqlWriteDependencyException>(() => Prepare(Plan([old], [input, unproved]), [Raw(old)], [1]));
        var possiblyRenamed = Existing(2, "Отвод с изменённой маркировкой") with { Number = "3" };
        Assert.Throws<SqlWriteDependencyException>(() =>
            Prepare(Plan([old, possiblyRenamed], [input, newSource]), [Raw(old), Raw(possiblyRenamed)], [1]));

        void ApplyBoth(ExcelExistingUpdatePlan plan) => Prepare(plan, [Raw(old)], [1, 2]);
    }

    [Fact]
    public void SimilarNewOrUnconfirmedWorkbookSourceStillRefusesTheBatch()
    {
        var old = Existing();
        var second = Existing(2, "Хомут");
        var input = Incoming(old);
        Assert.Throws<SqlWriteDependencyException>(() =>
            Prepare(Plan([old], [input, Incoming(second, 2, "Хомут") with { StableId = null }]), [Raw(old)], [1]));
        var missingProvenance = old with { ExtraJson = "{\"excel_imported_qty\":\"2\"}" };
        Assert.Throws<SqlWriteDependencyException>(() =>
            Prepare(Plan([missingProvenance], [Incoming(missingProvenance, name: "Моя маркировка")]),
                [Raw(missingProvenance)], [1]));
        Assert.Throws<OperationCanceledException>(() => Prepare(Plan([old], [input]), [Raw(old)], [1],
            token: new CancellationToken(true)));
    }

    [Fact]
    public void OnlyTheExplicitPhysicalTwinCanBeUpdatedAndLegacyOrStalePairCannotOpenScopedWrite()
    {
        var first=Existing(45);var second=Existing(73) with {Name="Ручная вторая марка",Note="Не заменять",SourceRow=7};
        var source=Incoming(first) with {StableId=null};var plan=Plan([first,second],[source]);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.Equal(new[]{45L,73L},Assert.Single(offer.Rows).Candidates.Select(c=>c.Id));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(plan,[Raw(first),Raw(second)],[1]));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(plan.WithExplicitMapping(1,73),[Raw(first),Raw(second)],[1]));
        var choice=new ExcelExistingUpdatePlan.ScopedMappingChoice(offer.PlanId,1,73);
        var mapped=plan.ResolveScopedQuantityMapping(Owner,[choice]);
        Assert.False(mapped.HasScopedOrdinaryQuantitySource(Owner with {CompanyId=999}));
        var edits=Prepare(mapped,[Raw(first),Raw(second)],[1]);
        var edit=Assert.Single(edits.Edits);
        Assert.Equal(second,edit.Existing);
        Assert.Equal(new[]{"qty","extra_json"},edit.Changes.Select(c=>c.Target.Field));
        Assert.All(edit.Changes,c=>Assert.Equal(73L,c.Target.Id));
        Assert.Throws<SqlWriteDependencyException>(()=>mapped.ResolveScopedQuantityMapping(Owner,[choice]));
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[choice with {Ordinal=2}]));
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[choice with {ExistingId=999}]));
        var stale=Plan([first with {Note=first.Note+" "},second],[source]);
        Assert.Throws<SqlWriteDependencyException>(()=>stale.ResolveScopedQuantityMapping(Owner,[choice]));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mapped,[Raw(first),Raw(second) with {System=8}],[1]));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mapped,[Raw(first),Raw(second) with {Quantity=SqlWriteValue.From(Math.BitIncrement(2d))}],[1]));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    public void ExplicitRenameUpdatesSourceIdentityWithoutTouchingManualFields(bool manual,bool unchanged)
    {
        var old=Existing() with{Quantity=manual?7m:2m};
        var source=Incoming(old,name:"Новая маркировка Excel") with{StableId=null,Quantity=unchanged?2m:3m};
        var plan=Plan([old],[source]);
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(plan,[Raw(old)],[1]));
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.Equal(old,Assert.Single(Assert.Single(offer.Rows).Candidates));
        var selection=new ExcelExistingUpdatePlan.ScopedMappingChoice(offer.PlanId,1,old.Id);
        var reviewed=plan.ResolveScopedQuantityMapping(Owner,[selection]);
        Assert.True(Assert.Single(reviewed.Differences).ReviewedRename);
        var evidence=Prepare(reviewed,[Raw(old)],[1]);
        var edit=Assert.Single(evidence.Edits);
        Assert.Equal(manual?7d:unchanged?2d:3d,edit.NextQuantity.Value);
        Assert.Equal(old.Name,edit.NativeOriginal.Name.Value);
        Assert.Equal(source.Name,ExcelSourceIdentity.MatchName((string)edit.NextProvenance.Value!,old.Name));
        using var metadata=JsonDocument.Parse((string)edit.NextProvenance.Value!);
        Assert.Equal(manual||unchanged?"2":"3",metadata.RootElement.GetProperty("excel_imported_qty").GetString());
        Assert.Equal("Труба",metadata.RootElement.GetProperty("src").GetString());
        Assert.Equal(12,metadata.RootElement.GetProperty("keep").GetProperty("id").GetInt32());
        var forward=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),Guid.NewGuid());
        var inverse=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),Guid.NewGuid(),true);
        Assert.Equal(forward.Intent.Changes.Select(c=>(c.Target,c.Expected,c.Desired)),
            inverse.Intent.Changes.Select(c=>(c.Target,c.Desired,c.Expected)));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,[Raw(old) with{Extra=SqlWriteValue.From("{}")}],[1]));
    }

    [Fact]
    public void DisputedFamilyCanBeExplicitlyExcludedWithoutReservingChildIds()
    {
        var old=Existing(1);
        var root=Existing(11,"Группа") with {Name="Группа",HasChildren=true,HasDependencies=true,OrdinaryFamilyChildCount=1,SourceRow=10};
        var child=Existing(12,"Старый компонент") with {ParentId=root.Id,ParentName=root.Name,HasDependencies=true,SourceRow=11};
        var input=Incoming(old) with{StableId=null};
        var parent=Incoming(root,2,"Группа") with{StableId=null,Quantity=root.Quantity,SourceRow=10};
        var component=Incoming(child,3,"Неизвестный компонент") with{StableId=null,ParentOrdinal=2,ParentName=parent.Name,SourceRow=11};
        var plan=Plan([old,root,child],[input,parent,component]);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        var family=Assert.Single(offer.Rows);
        Assert.Equal(parent,family.Source);
        Assert.Empty(family.Candidates);
        Assert.Equal(new[]{3},family.CoveredFamily);
        var skip=new ExcelExistingUpdatePlan.ScopedMappingChoice(offer.PlanId,parent.Ordinal,0);
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[skip with{ExistingId=root.Id}]));
        var reviewed=plan.ResolveScopedQuantityMapping(Owner,[skip]);
        Assert.Equal(new[]{2,3},reviewed.Differences.Where(d=>d.ExplicitlySkipped).Select(d=>d.Source!.Ordinal));
        Assert.Equal(old.Id,Assert.Single(Prepare(reviewed,[Raw(old),Raw(root),Raw(child)],[1]).Edits).Existing.Id);
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,[Raw(old),Raw(root),Raw(child)],[2]));
    }

    [Fact]
    public void QuantityOnlyReviewedCompleteFamilyCannotWriteOrReuseUnsealedNativeProof()
    {
        var old=Existing();
        var parent=Existing(11,"group") with {Name="manual parent",Quantity=7m,HasChildren=true,
            HasDependencies=true,OrdinaryFamilyChildCount=1,SourceRow=10};
        var child=Existing(12,"part") with {Name="manual child",Quantity=8m,ParentId=parent.Id,
            ParentName=parent.Name,HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=11};
        var twin=parent with {Id=21,SourceRow=20};
        var other=Existing(22,"other") with {ParentId=twin.Id,ParentName=twin.Name,
            HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=21};
        var native=new[]{old,parent,child,twin,other};
        var sourceRoot=Incoming(parent,2,"group") with {StableId=null,Quantity=2m,SourceRow=4};
        var sourceChild=Incoming(child,3,"part") with {StableId=null,ParentOrdinal=2,ParentName="group",SourceRow=5};
        var plan=Plan(native,[Incoming(old) with {StableId=null},sourceRoot,sourceChild]);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner,allowFamilyAppend:false));
        Assert.Contains(Assert.Single(offer.Rows).Candidates,row=>row.Id==parent.Id);
        var reviewed=plan.ResolveScopedQuantityMapping(Owner,[new(offer.PlanId,2,parent.Id)],allowFamilyAppend:false);
        var evidence=Prepare(reviewed,native.Select(Raw).ToArray(),[1]);
        Assert.Equal(new[]{parent.Id,child.Id},evidence.ReviewedFamily.Select(row=>row.Existing.Id));
        Assert.Equal(old.Id,Assert.Single(evidence.Edits).Existing.Id);
        Assert.All(evidence.Edits.SelectMany(edit=>edit.Changes),change=>Assert.Equal(old.Id,change.Target.Id));
        Assert.Null(evidence.ReviewedFamilyDigest);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,native.Select(Raw).ToArray(),[2]));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,native.Select(row=>row.Id==child.Id?
            Raw(row) with {Quantity=SqlWriteValue.From(Math.BitIncrement((double)row.Quantity))}:Raw(row)).ToArray(),[1]));
        Assert.Equal(evidence.ReviewedFamily,evidence.SelectOrdinals([1]).ReviewedFamily);
    }

    [Fact]
    public void QuantityOnlyReviewedSubsetRetainsOmittedNativeChildWithoutExcelOrdinal()
    {
        var old=Existing();
        var parent=Existing(11,"group") with {Name="manual parent",Quantity=7m,HasChildren=true,
            HasDependencies=true,OrdinaryFamilyChildCount=2,SourceRow=10};
        var child=Existing(12,"part") with {Name="manual child",Quantity=8m,ParentId=parent.Id,
            ParentName=parent.Name,HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=11};
        var spare=child with {Id=13,Name="manual omitted",Quantity=5m,SourceRow=12,Note="manual note retained",
            Formulas="{\"qty\":\"=2+3\"}",ExtraJson=ExcelSourceIdentity.Initial("{\"keep\":{\"id\":13}}","old omitted",1m)};
        var native=new[]{old,parent,child,spare};
        var sourceRoot=Incoming(parent,2,"group") with {StableId=null,Quantity=2m,SourceRow=4};
        var sourceChild=Incoming(child,3,"renamed part") with {StableId=null,ParentOrdinal=2,ParentName="group",SourceRow=5};
        var incoming=new[]{Incoming(old) with {StableId=null},sourceRoot,sourceChild};
        SqlEstimateIdentityOriginal.Row Actual(ExcelExistingDbRow row)=>Raw(row) with
            {Formulas=SqlWriteValue.From(row.Formulas.Length==0?null:row.Formulas)};
        var raw=native.Select(Actual).ToArray();
        var plan=Plan(native,incoming);
        Assert.True(plan.HasUnreviewedRequiredFamilyParents);
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(plan,raw,[1]));
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner,allowFamilyAppend:false));
        var shown=Assert.Single(offer.Rows);
        Assert.Contains(parent,shown.Candidates);
        Assert.Null(shown.FamilyFor(parent.Id)); // actual subset must explicitly choose a physical member
        var members=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(shown.FamilyReviewFor(parent.Id));
        Assert.False(members.AllowsNewChildren);
        Assert.Contains(child,Assert.Single(members.Rows).Candidates);
        var choice=offer.Choose([],2,parent.Id,[new(Assert.Single(members.Rows).Source,child)]);
        var reviewed=plan.ResolveScopedQuantityMapping(Owner,choice,allowFamilyAppend:false);
        var omitted=Assert.Single(reviewed.Differences,d=>d.Existing==spare);
        Assert.Null(omitted.Source);Assert.Equal(ExcelExistingChangeKind.DeletedInSource,omitted.Kind);
        Assert.Equal(ExcelExistingAction.Skip,omitted.Action);Assert.False(reviewed.IsReviewedMapping(Owner,omitted));

        var evidence=Prepare(reviewed,raw,[1]);
        Assert.Equal(new[]{2,3},evidence.ReviewedFamily.Select(row=>row.Source.Ordinal));
        Assert.Equal(new[]{parent.Id,child.Id},evidence.ReviewedFamily.Select(row=>row.Existing.Id));
        Assert.Equal(spare,Assert.Single(evidence.ReviewedOmittedChildren));
        Assert.Equal(new[]{parent.Id,child.Id,spare.Id},evidence.ReviewedNativeFamily.Select(row=>row.Id));
        var edit=Assert.Single(evidence.Edits);
        Assert.Equal(old.Id,edit.Existing.Id);
        Assert.Equal(new[]{"qty","extra_json"},edit.Changes.Select(change=>change.Target.Field));
        Assert.All(edit.Changes,change=>Assert.Equal(old.Id,change.Target.Id));
        Assert.Equal(SqlWriteValue.From((double)old.Quantity),edit.Changes[0].Expected);
        Assert.Equal(SqlWriteValue.From(3d),edit.Changes[0].Desired);
        Assert.Null(evidence.ReviewedFamilyDigest);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw,[2]));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw,[3]));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw,[4])); // no fictitious Excel ordinal for the omitted child
        Assert.Same(evidence.ReviewedScope,evidence.SelectOrdinals([1]).ReviewedScope);

        // Every omitted native original is required at comparison; a different
        // raw value, formula, parent or missing member cannot be silently retained.
        foreach(var changed in new[]{
            Actual(spare) with {Quantity=SqlWriteValue.From(Math.BitIncrement((double)spare.Quantity))},
            Actual(spare) with {Formulas=SqlWriteValue.From("{\"qty\":\"=5\"}")},
            Actual(spare) with {Extra=SqlWriteValue.From(spare.ExtraJson+" ")},
            Actual(spare) with {Parent=child.Id}})
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw.Select(row=>row.Id==spare.Id?changed:row).ToArray(),[1]));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw.Where(row=>row.Id!=spare.Id).ToArray(),[1]));
        var protectedPlan=Plan(native.Select(row=>row.Id==spare.Id?row with{HasSignedAct=true}:row).ToArray(),incoming);
        var protectedOffer=protectedPlan.ScopedQuantityMapping(Owner,allowFamilyAppend:false);
        Assert.True(protectedOffer is null || Assert.Single(protectedOffer.Rows).Candidates.Count==0);
        Assert.Throws<SqlWriteDependencyException>(()=>protectedPlan.ResolveScopedQuantityMapping(Owner,choice,allowFamilyAppend:false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void QuantityOnlyReviewedAllOmittedDirectChildrenKeepsOneRealParentOrdinal(bool canAppend)
    {
        var old=Existing();
        var parent=Existing(11,"group") with {Name="manual parent",Quantity=7m,HasChildren=true,
            HasDependencies=true,OrdinaryFamilyChildCount=2,SourceRow=10};
        var first=Existing(12,"part A") with {Name="manual A",Quantity=8m,ParentId=parent.Id,
            ParentName=parent.Name,HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=11};
        var second=Existing(13,"part B") with {Name="manual B",Quantity=5m,ParentId=parent.Id,
            ParentName=parent.Name,HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=12,
            Formulas="{\"qty\":\"=2+3\"}",Note="native note"};
        var native=new[]{old,parent,first,second};
        var incoming=new[]{Incoming(old) with {StableId=null},
            Incoming(parent,2,"group") with {StableId=null,Quantity=2m,SourceRow=4}};
        SqlEstimateIdentityOriginal.Row Actual(ExcelExistingDbRow row)=>Raw(row) with
            {Formulas=SqlWriteValue.From(row.Formulas.Length==0?null:row.Formulas)};
        var raw=native.Select(Actual).ToArray();

        var plan=Plan(native,incoming);
        Assert.Equal(parent,Assert.Single(plan.Differences,row=>row.Source?.Ordinal==2).Existing);
        Assert.True(plan.HasUnreviewedRequiredFamilyParents);
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(plan,raw,[1]));
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner,allowFamilyAppend:canAppend));
        var root=Assert.Single(offer.Rows);
        Assert.Equal(parent,Assert.Single(root.Candidates));
        Assert.Empty(root.CoveredFamily!);
        Assert.Empty(root.FamilyFor(parent.Id)!);
        Assert.Null(root.FamilyReviewFor(parent.Id));
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[],allowFamilyAppend:canAppend));

        // The existing dialog must confirm the one real parent mapping; zero
        // source children is explicit, never a choice of their fabricated IDs.
        var choice=offer.Choose([],2,parent.Id,root.FamilyFor(parent.Id));
        Assert.Empty(Assert.Single(choice).FamilyChoices!);
        var reviewed=plan.ResolveScopedQuantityMapping(Owner,choice,allowFamilyAppend:canAppend);
        Assert.True(reviewed.HasReviewedFamily);
        var kept=Assert.Single(reviewed.Differences,row=>row.Source?.Ordinal==2);
        Assert.True(kept.ReviewedRetained);
        Assert.True(reviewed.IsReviewedMapping(Owner,kept));
        Assert.Equal(ExcelExistingAction.Skip,kept.Action);
        Assert.DoesNotContain(reviewed.Differences,row=>row.Source is not null && row.Existing is null);
        foreach(var child in new[]{first,second})
        {
            var omitted=Assert.Single(reviewed.Differences,row=>row.Existing==child);
            Assert.Null(omitted.Source);
            Assert.Equal(ExcelExistingChangeKind.DeletedInSource,omitted.Kind);
            Assert.Equal(ExcelExistingAction.Skip,omitted.Action);
        }
        var evidence=Prepare(reviewed,raw,[1]);
        var mapped=Assert.Single(evidence.ReviewedFamily);
        Assert.Equal(2,mapped.Source.Ordinal);
        Assert.Equal(parent,mapped.Existing);
        Assert.True(mapped.RetainsOrdinaryValues);
        Assert.Equal(new[]{first,second},evidence.ReviewedOmittedChildren);
        Assert.Equal(new[]{parent,first,second},evidence.ReviewedNativeFamily);
        var edit=Assert.Single(evidence.Edits);
        Assert.Equal(old.Id,edit.Existing.Id);
        Assert.Equal(new[]{"qty","extra_json"},edit.Changes.Select(change=>change.Target.Field));
        Assert.All(edit.Changes,change=>Assert.Equal(old.Id,change.Target.Id));
        Assert.Equal(SqlWriteValue.From(3d),edit.Changes[0].Desired);
        Assert.Same(evidence.ReviewedScope,evidence.SelectOrdinals([1]).ReviewedScope);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw,[2]));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw,[3]));

        foreach(var child in new[]{first,second})
        {
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw.Where(row=>row.Id!=child.Id).ToArray(),[1]));
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw.Select(row=>row.Id==child.Id?
                row with{Quantity=SqlWriteValue.From(Math.BitIncrement((double)child.Quantity))}:row).ToArray(),[1]));
        }
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw.Select(row=>row.Id==second.Id?
            row with{Formulas=SqlWriteValue.From("{\"qty\":\"=5\"}")}:row).ToArray(),[1]));
        var peer=Plan(native.Select(row=>row.Id==second.Id?row with{Note="peer note"}:row).ToArray(),incoming);
        Assert.Throws<SqlWriteDependencyException>(()=>peer.ResolveScopedQuantityMapping(Owner,choice,allowFamilyAppend:canAppend));
        var protectedPlan=Plan(native.Select(row=>row.Id==second.Id?row with{HasSignedAct=true}:row).ToArray(),incoming);
        var protectedOffer=protectedPlan.ScopedQuantityMapping(Owner,allowFamilyAppend:canAppend);
        Assert.True(protectedOffer is null || Assert.Single(protectedOffer.Rows).Candidates.Count==0);
        // No all-omitted family inference for an unresolved duplicate parent or
        // when this is not the independent quantity-only scenario.
        var twin=parent with {Id=21,SourceRow=21,OrdinaryFamilyChildCount=1};
        var twinChild=first with {Id=22,ParentId=twin.Id,SourceRow=22};
        var ambiguous=Plan(native.Concat(new[]{twin,twinChild}).ToArray(),incoming).ScopedQuantityMapping(Owner,allowFamilyAppend:canAppend);
        Assert.False(ambiguous?.Rows.Any(row=>row.CoveredFamily is {Count:0})==true);
        var extra=Incoming(old,3,"new unmatched root") with {StableId=null,Number="99",SourceRow=99};
        var withAppend=Plan(native,incoming.Append(extra).ToArray()).ScopedQuantityMapping(Owner,allowFamilyAppend:canAppend);
        Assert.False(withAppend?.Rows.Any(row=>row.CoveredFamily is {Count:0})==true);

        var preview=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"ExcelExistingUpdatePreviewWindow.cs"));
        Assert.Contains("Family.Count==0 && Row?.OrdinaryFamilyChildCount is int retainedCount && retainedCount>0",preview);
        Assert.Contains("Комплектующих в Excel: 0. Все {retainedCount} существующих комплектующих SQL и родитель останутся без изменений.",preview);
        Assert.Contains("choices.SelectedIndex = -1;",preview);
        Assert.Contains("offer.Choose(_mappingChoices,source.Ordinal,old?.Id??0,chosen.Family)",preview);
        Assert.Contains("scope.Read(block.Block,token,pairs)",preview);
    }

    [Fact]
    public void ReviewedSubsetNativeDigestIncludesOmittedChildAndRejectsLateRawOrMembershipDrift()
    {
        string Digest(double quantity=5d,string map="{\"qty\":\"=2+3\"}",string note="manual",bool remove=false,bool add=false)
        {
            object?[][] rows=[[11L,null,7d,"{}","parent"],[12L,11L,8d,"{}","child"],
                [13L,11L,quantity,map,note]];
            if(remove)rows=rows.Take(2).ToArray();
            if(add)rows=rows.Append([14L,11L,1d,"{}","new"]).ToArray();
            using var reader=ScriptedReader.Of((new[]{"id","name"},new object?[][]{[7L,"section"]}),
                (new[]{"id","parent_id","qty","formulas","note"},rows));
            return SqlEstimateIdentityCommand.DigestExcelNativeRows(reader,2,default,expectedRows:4);
        }
        var original=Digest();
        Assert.Equal(original,Digest());
        Assert.NotEqual(original,Digest(quantity:Math.BitIncrement(5d)));
        Assert.NotEqual(original,Digest(map:"{\"qty\":\"=5\"}"));
        Assert.NotEqual(original,Digest(note:"manual "));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(remove:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(add:true));
        // The active typed command seals the complete native guard list before
        // DML and checks the same digest after journaling, readback and inverse.
        var db=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db");
        var writer=File.ReadAllText(Path.Combine(db,"SqlEstimateIdentityCommand.Excel.cs"));
        Assert.Contains("var native=family.NativeRows;",writer);
        Assert.Contains("evidence.ReviewedNativeFamily.Any(row=>selected.Contains(row.Id))",writer);
        Assert.Equal(2,writer.Split("RequireReviewedExcelFamily(conn,tx,default)").Length-1);
        Assert.Contains("ReadReviewedExcelFamilyDigest(conn,tx,original.Owner.ContractId,family,token)",writer);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM @wanted member",writer);
        Assert.Contains("dbo.procurement p{{hold}} ON p.position_id=w.id",writer);
        Assert.Contains("RequireReviewedExcelFamily(conn,tx,token)",File.ReadAllText(Path.Combine(db,"SqlEstimateIdentityCommand.Sql.cs")));
    }


    [Fact]
    public void ReviewedFamilyNativeDigestRejectsRawPeerDriftAndMembershipChange()
    {
        string Digest(double quantity,string extra,bool addChild=false)
        {
            object?[][] rows=[[11L,null,7d,"root"],[12L,11L,quantity,extra]];
            if(addChild)rows=rows.Append([13L,11L,1d,"new"]).ToArray();
            using var reader=ScriptedReader.Of((new[]{"id","name"},new object?[][]{[7L,"section"]}),
                (new[]{"id","parent_id","qty","extra_json"},rows));
            return SqlEstimateIdentityCommand.DigestExcelNativeRows(reader,2,default,expectedRows:3);
        }
        var original=Digest(8d,"{}");
        Assert.Equal(original,Digest(8d,"{}"));
        Assert.NotEqual(original,Digest(Math.BitIncrement(8d),"{}"));
        Assert.NotEqual(original,Digest(8d,"{ }"));
        Assert.Throws<SqlWriteDependencyException>(()=>Digest(8d,"{}",true));
        var db=Path.Combine(AppResourceSource.AppDirectory(),"..","GmcSmeta.Core","Db");
        var writer=File.ReadAllText(Path.Combine(db,"SqlEstimateIdentityCommand.Excel.cs"));
        Assert.Equal(2,writer.Split("RequireReviewedExcelFamily(conn,tx,default)").Length-1);
        Assert.Contains("ReviewedFamilyDigest is null",writer);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM @wanted member",writer);
        Assert.Contains("dbo.procurement p{{hold}} ON p.position_id=w.id",writer);
        var intent=File.ReadAllText(Path.Combine(db,"SqlEstimateIdentityCommand.cs"));
        Assert.Contains("excel_reviewed_family",intent);
        var readback=File.ReadAllText(Path.Combine(db,"SqlEstimateIdentityCommand.Sql.cs"));
        Assert.Contains("RequireReviewedExcelFamily(conn,tx,token)",readback);
    }

    [Fact]
    public void ExplicitWholeFamilyChoiceBindsPhysicalChildUnderChosenParentAndRetainsManualFields()
    {
        var old=Existing();
        var parent=Existing(11,"Группа") with {Name="Ручная группа",Quantity=7m,Price=300m,HasChildren=true,
            HasDependencies=true,OrdinaryFamilyChildCount=1,SourceRow=10};
        var child=Existing(12,"Крепёж") with {Name="Ручная комплектующая",Quantity=8m,ParentId=parent.Id,
            ParentName=parent.Name,HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=11};
        var twin=parent with {Id=21,SourceRow=20};
        var other=Existing(22,"Другой компонент") with {ParentId=twin.Id,ParentName=twin.Name,
            HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=21};
        var block=new ExcelImportBlock {Sheet="Лист",FirstRow=2,LastRow=6};
        var section=new ExcelImportSection{Name=old.SectionPath};
        block.Sections.Add(section);
        section.Positions.Add(new(){Name="Труба",Number=old.Number,Unit=old.Unit,Quantity=3m,SourceRow=3});
        var family=new ExcelImportPosition {Name="Группа",Unit=parent.Unit,Quantity=2m,SourceRow=4};
        family.Children.Add(new(){Name="Крепёж",Unit=child.Unit,Quantity=3m,SourceRow=5});
        section.Positions.Add(family);
        section.Positions.Add(new(){Name="Новая строка",Unit="компл.",Quantity=1m,SourceRow=6});
        var incoming=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        var all=new[]{old,parent,child,twin,other};
        var plan=Plan(all,incoming);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        var shown=Assert.Single(offer.Rows);
        Assert.Equal(new[]{parent.Id,twin.Id},shown.Candidates.Select(c=>c.Id).Order());
        var member=Assert.Single(shown.FamilyFor(parent.Id)!);
        Assert.Equal(incoming[2],member.Source);
        Assert.Equal(child,member.Existing);
        Assert.Null(shown.FamilyFor(twin.Id)); // no inferred non-equivalent child
        var renameOffer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(shown.FamilyReviewFor(twin.Id));
        var renameRow=Assert.Single(renameOffer.Rows);
        Assert.Equal(incoming[2],renameRow.Source);
        Assert.Equal(other,Assert.Single(renameRow.Candidates));
        var choice=new ExcelExistingUpdatePlan.ScopedMappingChoice(offer.PlanId,2,parent.Id);
        Assert.Empty(Assert.Single(plan.ScopedQuantityMapping(Owner,allowFamilyAppend:false)!.Rows).Candidates);
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[choice],allowFamilyAppend:false));
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[choice with{ExistingId=twin.Id}]));
        var reviewed=plan.ResolveScopedQuantityMapping(Owner,[choice]);
        Assert.True(reviewed.HasReviewedFamily);
        Assert.NotEqual(plan.PlanId,reviewed.PlanId);
        Assert.Equal(new[]{11L,12L},reviewed.Differences.Where(d=>d.ReviewedRetained).Select(d=>d.Existing!.Id));
        Assert.All(reviewed.Differences.Where(d=>d.ReviewedRetained),d=>
        { Assert.True(reviewed.IsReviewedMapping(Owner,d)); Assert.False(d.SafeToApply); });
        ExcelExistingSectionIdentity[] sections=[new(7,null,old.SectionPath,null)];
        var selection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(
            block,reviewed,sections,Owner,includeQuantity:true));
        Assert.Equal(new[]{1},selection.ChangedOrdinals);
        Assert.Equal(4,Assert.Single(selection.Appended!).Ordinal);
        Assert.Equal(new[]{11L,12L},selection.Kept.Where(k=>k.RetainsOrdinaryValues).Select(k=>k.Existing.Id));
        var raw=all.Select(Raw).ToArray();
        ScopedExcelQuantityBatchEvidence Combined(SqlEstimateIdentityOriginal.Row[] rows,int[] selected) =>
            ScopedExcelQuantityBatchEvidence.Prepare(reviewed,Hash,Cursor,Owner,new(Nonce,Owner,rows),selected,appendSelection:selection);
        Assert.Equal(old.Id,Assert.Single(Combined(raw,[1]).Edits).Existing.Id);
        Assert.Throws<SqlWriteDependencyException>(()=>Combined(raw,[2]));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,raw,[1])); // no partial qty-only route
        Assert.Throws<SqlWriteDependencyException>(()=>Combined(raw.Select(row=>row.Id==child.Id ?
            row with {Quantity=SqlWriteValue.From(Math.BitIncrement((double)child.Quantity))}:row).ToArray(),[1]));
        Assert.Throws<SqlWriteDependencyException>(()=>Combined(raw.Select(row=>row.Id==child.Id ?
            row with {Parent=twin.Id}:row).ToArray(),[1]));

        // A non-equivalent source child can now be retained only through its
        // explicitly confirmed physical ID under the chosen parent.
        var userPair=new ExcelExistingUpdatePlan.ScopedFamilyMatch(renameRow.Source,other);
        var renameChoice=Assert.Single(offer.Choose([],2,twin.Id,[userPair]));
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[renameChoice with {FamilyChoices=null}]));
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[renameChoice with
            {FamilyChoices=[new(renameRow.Source.Ordinal,child.Id)]}]));
        var renamed=plan.ResolveScopedQuantityMapping(Owner,[renameChoice]);
        Assert.Equal(new[]{21L,22L},renamed.Differences.Where(d=>d.ReviewedRetained).Select(d=>d.Existing!.Id));
        Assert.All(renamed.Differences.Where(d=>d.ReviewedRetained),d=>Assert.False(d.SafeToApply));
        var renamedSelection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(
            block,renamed,sections,Owner,includeQuantity:true));
        Assert.Equal(new[]{21L,22L},renamedSelection.Kept.Where(k=>k.RetainsOrdinaryValues).Select(k=>k.Existing.Id));
        var renamedEvidence=ScopedExcelQuantityBatchEvidence.Prepare(renamed,Hash,Cursor,Owner,new(Nonce,Owner,raw),[1],appendSelection:renamedSelection);
        Assert.Equal(old.Id,Assert.Single(renamedEvidence.Edits).Existing.Id);
        Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(renamed,Hash,Cursor,Owner,
            new(Nonce,Owner,raw.Select(row=>row.Id==other.Id?row with {Parent=parent.Id}:row)),[1],appendSelection:renamedSelection));
        foreach(var invalid in new[]{other with {Unit="кг"},other with {HasSignedAct=true},other with {AreaMember=true},
            other with {OrdinaryFamilyChildCount=null},other with {Formulas="{\"qty\":\"=2+3\"}"}})
        {
            var rejected=Plan([old,parent,child,twin,invalid],incoming).ScopedQuantityMapping(Owner)!;
            Assert.DoesNotContain(Assert.Single(rejected.Rows).Candidates,c=>c.Id==twin.Id);
        }

        // Two equal child names require a separate explicit choice for each
        // source ordinal, with no default ordering or automatic assignment.
        var duplicateParent=parent with {OrdinaryFamilyChildCount=2};
        var duplicate=child with {Id=13,SourceRow=12};
        family.Children.Add(new(){Name="Крепёж",Unit=child.Unit,Quantity=3m,SourceRow=8});
        block.LastRow=8;
        var ambiguous=Plan([old,duplicateParent,child,duplicate,twin,other],ExcelExistingUpdatePlan.Flatten([block]).ToArray());
        var unresolved=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(ambiguous.ScopedQuantityMapping(Owner));
        var duplicateScope=Assert.Single(unresolved.Rows);
        Assert.Equal(new[]{duplicateParent.Id,twin.Id},duplicateScope.Candidates.Select(c=>c.Id).Order());
        // The smaller native family is now a separate explicit new-child
        // offer, never a fixed or automatically selected association.
        Assert.Null(duplicateScope.FamilyFor(twin.Id));
        Assert.True(Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(duplicateScope.FamilyReviewFor(twin.Id)).AllowsNewChildren);
        Assert.Null(duplicateScope.FamilyFor(duplicateParent.Id));
        var duplicateOffer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(duplicateScope.FamilyReviewFor(duplicateParent.Id));
        Assert.Equal(2,duplicateOffer.Rows.Count);
        Assert.All(duplicateOffer.Rows,row=>Assert.Equal(new[]{child.Id,duplicate.Id},row.Candidates.Select(c=>c.Id).Order()));
        var noProof=new ExcelExistingUpdatePlan.ScopedMappingChoice(unresolved.PlanId,2,duplicateParent.Id);
        var selected=duplicateOffer.Rows.Select((row,i)=>new ExcelExistingUpdatePlan.ScopedFamilyMatch(row.Source,i==0?duplicate:child)).ToArray();
        Assert.Throws<SqlWriteDependencyException>(()=>ambiguous.ResolveScopedQuantityMapping(Owner,[noProof]));
        Assert.Throws<SqlWriteDependencyException>(()=>unresolved.Choose([],2,duplicateParent.Id,[selected[0]]));
        Assert.Throws<SqlWriteDependencyException>(()=>unresolved.Choose([],2,duplicateParent.Id,[selected[0],selected[1] with {Existing=duplicate}]));
        Assert.Throws<SqlWriteDependencyException>(()=>unresolved.Choose([],2,duplicateParent.Id,[selected[0],selected[1] with {Existing=other}]));
        var duplicateChoice=unresolved.Choose([],2,duplicateParent.Id,selected);
        var retained=ambiguous.ResolveScopedQuantityMapping(Owner,duplicateChoice);
        Assert.Equal(new[]{duplicateParent.Id,duplicate.Id,child.Id},retained.Differences.Where(d=>d.ReviewedRetained).Select(d=>d.Existing!.Id));
        var swapped=ambiguous.ResolveScopedQuantityMapping(Owner,unresolved.Choose([],2,duplicateParent.Id,
            [selected[0] with {Existing=child},selected[1] with {Existing=duplicate}]));
        Assert.NotEqual(retained.PlanId,swapped.PlanId);
        var duplicateSelection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,retained,sections,Owner,includeQuantity:true));
        Assert.Equal(new[]{duplicateParent.Id,duplicate.Id,child.Id},duplicateSelection.Kept.Where(k=>k.RetainsOrdinaryValues).Select(k=>k.Existing.Id));
        var duplicateRaw=new[]{old,duplicateParent,child,duplicate,twin,other}.Select(Raw).ToArray();
        var duplicateEvidence=ScopedExcelQuantityBatchEvidence.Prepare(retained,Hash,Cursor,Owner,
            new(Nonce,Owner,duplicateRaw),[1],appendSelection:duplicateSelection);
        Assert.Equal(old.Id,Assert.Single(duplicateEvidence.Edits).Existing.Id);
    }

    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(false,true,false)]
    [InlineData(false,false,true)]
    public void RepeatedParentLabelsRequireDistinctReviewedNativeFamiliesAndKeepUnmatchedChildren(bool rename,bool extra,bool differentUnits)
    {
        var old=Existing();
        var parent=Existing(11,"Группа") with {Name="Ручная группа",SourceRow=10,Quantity=7m,
            HasChildren=true,HasDependencies=true,OrdinaryFamilyChildCount=1};
        var twin=parent with {Id=21,SourceRow=20,Unit=differentUnits?"компл":parent.Unit,OrdinaryFamilyChildCount=extra?2:1};
        var child=Existing(12,"Крепёж") with {Name="Ручная деталь",ParentId=parent.Id,ParentName=parent.Name,
            HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=11};
        var other=child with {Id=22,ParentId=twin.Id,ParentName=twin.Name,SourceRow=21};
        var spare=other with {Id=23,SourceRow=22,Quantity=9m,Price=250m};
        var native=extra?new[]{old,parent,twin,child,other,spare}:new[]{old,parent,twin,child,other};
        var block=new ExcelImportBlock {Sheet="Лист",FirstRow=2,LastRow=8};
        var section=new ExcelImportSection{Name=old.SectionPath};
        block.Sections.Add(section);
        section.Positions.Add(new(){Name="Труба",Number=old.Number,Unit=old.Unit,Quantity=3m,SourceRow=3});
        var first=new ExcelImportPosition {Name=rename?"Другая группа":"Группа",Unit=parent.Unit,Quantity=2m,SourceRow=4};
        first.Children.Add(new(){Name="Крепёж",Unit=child.Unit,Quantity=3m,SourceRow=5});
        var second=new ExcelImportPosition {Name=first.Name,Unit=twin.Unit,Quantity=2m,SourceRow=6};
        second.Children.Add(new(){Name="Крепёж",Unit=child.Unit,Quantity=3m,SourceRow=7});
        section.Positions.Add(first);section.Positions.Add(second);
        section.Positions.Add(new(){Name="Новая строка",Unit="упак",Quantity=1m,SourceRow=8});
        var incoming=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        var plan=Plan(native,incoming);
        Assert.True(plan.HasUnreviewedRequiredFamilyParents);
        ExcelExistingSectionIdentity[] sections=[new(7,null,old.SectionPath,null)];
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,plan,sections,Owner,includeQuantity:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(plan,native.Select(Raw).ToArray(),[1]));
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.Equal(new[]{2,4},offer.Rows.Select(row=>row.Source.Ordinal));
        var one=offer.Rows[0];var two=offer.Rows[1];
        var firstTarget=differentUnits?parent:twin;
        var secondTarget=differentUnits?twin:parent;
        Assert.Contains(firstTarget,one.Candidates);Assert.Contains(secondTarget,two.Candidates);
        if(!differentUnits)
        {
            Assert.Equal(new[]{11L,21L},one.Candidates.Select(c=>c.Id).Order());
            Assert.Equal(new[]{11L,21L},two.Candidates.Select(c=>c.Id).Order());
        }
        // Select the native parents in reverse source order when their units
        // permit it. The nested choice is a real child PK, not Excel row order.
        var firstChild=firstTarget.Id==parent.Id?child:other;
        var secondChild=secondTarget.Id==parent.Id?child:other;
        ExcelExistingUpdatePlan.ScopedMappingChoice[] choice(ExcelExistingUpdatePlan.ScopedMappingChoice[] prior,
            ExcelExistingUpdatePlan.ScopedMappingRow row,ExcelExistingDbRow target,ExcelExistingDbRow member)
        {
            if(row.FamilyReviewFor(target.Id) is {} detail)
            {
                Assert.Contains(member,Assert.Single(detail.Rows).Candidates);
                return offer.Choose(prior,row.Source.Ordinal,target.Id,[new(Assert.Single(detail.Rows).Source,member)]);
            }
            return offer.Choose(prior,row.Source.Ordinal,target.Id);
        }
        var partial=choice([],one,firstTarget,firstChild);
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,partial));
        Assert.DoesNotContain(offer.Available(two,partial),row=>row.Id==firstTarget.Id);
        var choices=choice(partial,two,secondTarget,secondChild);
        var retained=plan.ResolveScopedQuantityMapping(Owner,choices);
        Assert.False(retained.HasUnreviewedRequiredFamilyParents);
        Assert.Equal(new[]{firstTarget.Id,firstChild.Id,secondTarget.Id,secondChild.Id},
            retained.Differences.Where(row=>row.ReviewedRetained).Select(row=>row.Existing!.Id));
        Assert.All(retained.Differences.Where(row=>row.ReviewedRetained),row=>
        {Assert.True(retained.IsReviewedMapping(Owner,row));Assert.False(row.SafeToApply);});
        var selection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(
            block,retained,sections,Owner,includeQuantity:true));
        Assert.Equal(new[]{firstTarget.Id,firstChild.Id,secondTarget.Id,secondChild.Id},
            selection.Kept.Where(row=>row.RetainsOrdinaryValues).Select(row=>row.Existing.Id));
        Assert.Equal(6,Assert.Single(selection.Appended!).Ordinal);
        var raw=native.Select(Raw).ToArray();
        var quantity=ScopedExcelQuantityBatchEvidence.Prepare(retained,Hash,Cursor,Owner,new(Nonce,Owner,raw),[1],appendSelection:selection);
        Assert.Equal(old.Id,Assert.Single(quantity.Edits).Existing.Id);
        Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(retained,Hash,Cursor,Owner,
            new(Nonce,Owner,raw.Select(row=>row.Id==firstChild.Id?row with{Parent=secondTarget.Id}:row)),[1],appendSelection:selection));
        if(extra)
        {
            Assert.Contains(retained.Differences,row=>row.Existing==spare&&row.Source is null&&row.Kind==ExcelExistingChangeKind.DeletedInSource);
            Assert.DoesNotContain(selection.Kept,row=>row.Existing.Id==spare.Id);
            // The spare belongs to the reviewed complete physical family,
            // not a candidate for another import or an unsupported member.
            Assert.Null(one.FamilyFor(twin.Id));
            var changed=Plan(native.Select(row=>row.Id==spare.Id?row with{HasSignedAct=true}:row).ToArray(),incoming);
            var rejected=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(changed.ScopedQuantityMapping(Owner));
            Assert.All(rejected.Rows,row=>Assert.DoesNotContain(row.Candidates,candidate=>candidate.Id==twin.Id));
            Assert.Throws<SqlWriteDependencyException>(()=>changed.ResolveScopedQuantityMapping(Owner,choices));
        }
    }

    [Fact]
    public void ExactSingleParentWithNativeExtraChildRequiresExplicitSubsetReview()
    {
        var old=Existing();
        var parent=Existing(11,"Группа") with {Name="Группа",HasChildren=true,HasDependencies=true,
            OrdinaryFamilyChildCount=2,SourceRow=4};
        var child=Existing(12,"Крепёж") with {Name="Крепёж",ParentId=parent.Id,ParentName=parent.Name,
            HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=5};
        var spare=child with {Id=13,Name="Запасной",SourceRow=9,
            ExtraJson=ExcelSourceIdentity.Initial("{}","Запасной",child.Quantity)};
        var block=new ExcelImportBlock {Sheet="Лист",FirstRow=2,LastRow=6};
        var section=new ExcelImportSection{Name=old.SectionPath};
        block.Sections.Add(section);
        section.Positions.Add(new(){Name="Труба",Number=old.Number,Unit=old.Unit,Quantity=3m,SourceRow=3});
        var family=new ExcelImportPosition {Name=parent.Name,Number=parent.Number,Unit=parent.Unit,Quantity=parent.Quantity,SourceRow=4};
        family.Children.Add(new(){Name=child.Name,Number=child.Number,Unit=child.Unit,Quantity=child.Quantity,SourceRow=5});
        section.Positions.Add(family);
        section.Positions.Add(new(){Name="Новая строка",Unit="упак",Quantity=1m,SourceRow=6});
        var native=new[]{old,parent,child,spare};
        var incoming=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        var plan=Plan(native,incoming);
        Assert.True(plan.HasUnreviewedRequiredFamilyParents);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        var row=Assert.Single(offer.Rows);
        Assert.Equal(parent.Id,Assert.Single(row.Candidates).Id);
        Assert.Null(row.FamilyFor(parent.Id)); // no automatic pairing even for exact child label
        var members=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(row.FamilyReviewFor(parent.Id));
        var match=new ExcelExistingUpdatePlan.ScopedFamilyMatch(Assert.Single(members.Rows).Source,child);
        var retained=plan.ResolveScopedQuantityMapping(Owner,offer.Choose([],2,parent.Id,[match]));
        Assert.Contains(retained.Differences,d=>d.Existing==spare&&d.Source is null&&d.Kind==ExcelExistingChangeKind.DeletedInSource);
        var picked=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(
            block,retained,[new(7,null,old.SectionPath,null)],Owner,includeQuantity:true));
        Assert.Equal(new[]{parent.Id,child.Id},picked.Kept.Where(row=>row.RetainsOrdinaryValues).Select(row=>row.Existing.Id));
        Assert.Equal(4,Assert.Single(picked.Appended!).Ordinal);
        Assert.Equal(old.Id,Assert.Single(ScopedExcelQuantityBatchEvidence.Prepare(retained,Hash,Cursor,Owner,
            new(Nonce,Owner,native.Select(Raw).ToArray()),[1],appendSelection:picked).Edits).Existing.Id);
    }

    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(false,true,false)]
    [InlineData(false,false,true)]
    [InlineData(true,false,true)]
    [InlineData(true,true,true)]
    public void DisputedExpandedFamilyAddsOnlyExplicitSurplusToExactNativeParent(bool withQuantity,bool emptyParent,bool formulas)
    {
        var old=Existing();
        var parent=Existing(11,"Группа") with {Name="Ручная группа",SourceRow=10,Quantity=7m,
            HasChildren=!emptyParent,HasDependencies=!emptyParent,OrdinaryFamilyChildCount=emptyParent?0:1,
            Formulas=formulas?"{\"qty\":\"=3+4\",\"price\":\"=2*50\"}":""};
        var child=Existing(12,"Крепёж") with {Name="Ручная деталь",ParentId=parent.Id,ParentName=parent.Name,
            HasDependencies=true,OrdinaryFamilyChildCount=0,SourceRow=11,
            Formulas=formulas?"{\"qty\":\"=1+1\",\"purchase_price\":\"=5*4\"}":""};
        var native=new List<ExcelExistingDbRow>{parent};
        if(!emptyParent)native.Add(child);
        if(withQuantity)native.Insert(0,old);
        var block=new ExcelImportBlock {Sheet="Лист",FirstRow=2,LastRow=6};
        var section=new ExcelImportSection{Name=parent.SectionPath};
        block.Sections.Add(section);
        if(withQuantity)section.Positions.Add(new(){Name="Труба",Number=old.Number,Unit=old.Unit,Quantity=3m,SourceRow=3});
        var family=new ExcelImportPosition {Name="Переименованная группа",Unit=parent.Unit,Quantity=2m,SourceRow=4};
        family.Children.Add(new(){Name="Новая маркировка детали",Unit=child.Unit,Quantity=3m,SourceRow=5});
        family.Children.Add(new(){Name="Дополнение",Unit=child.Unit,Quantity=4m,SourceRow=6});
        section.Positions.Add(family);
        var incoming=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        int parentOrdinal=withQuantity?2:1,firstOrdinal=parentOrdinal+1,secondOrdinal=parentOrdinal+2;
        var plan=Plan(native.ToArray(),incoming);
        ExcelExistingSectionIdentity[] sections=[new(7,null,parent.SectionPath,null)];
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,plan,sections,Owner,includeQuantity:true));
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        var row=Assert.Single(offer.Rows);
        Assert.Equal(parentOrdinal,row.Source.Ordinal);
        Assert.Equal(parent.Id,Assert.Single(row.Candidates).Id);
        Assert.Null(row.FamilyFor(parent.Id));
        var nested=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(row.FamilyReviewFor(parent.Id));
        Assert.True(nested.AllowsNewChildren);
        Assert.Equal(emptyParent?Array.Empty<long>():new[]{child.Id},nested.RequiredNativeChildren);
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[new(offer.PlanId,parentOrdinal,parent.Id)]));
        Assert.Throws<SqlWriteDependencyException>(()=>offer.Choose([],parentOrdinal,parent.Id,[new(nested.Rows[0].Source,null)]));
        Assert.False(nested.CanCompleteFamily([new(firstOrdinal,0),new(secondOrdinal,null)])); // skip is NOT append
        Assert.False(nested.CanCompleteFamily([new(firstOrdinal,999),new(secondOrdinal,null)]));
        if(!emptyParent)
        {
            Assert.False(nested.CanCompleteFamily([new(firstOrdinal,null),new(secondOrdinal,null)]));
            Assert.False(nested.CanCompleteFamily([new(firstOrdinal,child.Id),new(secondOrdinal,child.Id)]));
        }
        var explicitRows=new ExcelExistingUpdatePlan.ScopedFamilyMatch[]{
            new(nested.Rows[0].Source,emptyParent?null:child),new(nested.Rows[1].Source,null)};
        var approved=offer.Choose([],parentOrdinal,parent.Id,explicitRows);
        var retained=plan.ResolveScopedQuantityMapping(Owner,approved);
        var added=retained.Differences.Where(d=>d.ReviewedNewChild).ToArray();
        Assert.Equal(emptyParent?new[]{firstOrdinal,secondOrdinal}:new[]{secondOrdinal},added.Select(d=>d.Source!.Ordinal));
        Assert.All(added,d=>{Assert.True(retained.IsReviewedChildAppend(Owner,d));Assert.Null(d.Existing);Assert.False(d.SafeToApply);});
        Assert.True(retained.HasReviewedFamily);
        var picked=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(
            block,retained,sections,Owner,includeQuantity:true));
        var target=Assert.Single(picked.ParentTargets);
        Assert.Equal((parent.Id,parent.Name,emptyParent?0:1),(target.Id,target.Name,target.ExistingChildren));
        Assert.Equal(emptyParent?new[]{parent.Id}:new[]{parent.Id,child.Id},picked.Kept.Select(row=>row.Existing.Id));
        if(formulas)Assert.Equal(emptyParent?new[]{parent.Formulas}:new[]{parent.Formulas,child.Formulas},picked.Kept.Select(row=>row.Existing.Formulas));
        Assert.Equal(added.Select(d=>d.Source!.Ordinal),picked.Appended!.Select(source=>source.Ordinal));
        Assert.Equal(added.Select(d=>d.Source!.Name),picked.Added.Sections.Single().Positions.Select(p=>p.Name));
        Assert.All(picked.Added.Sections.Single().Positions,p=>Assert.Empty(p.Children));
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,retained.Differences,sections,includeQuantity:true));
        if(withQuantity)
        {
            var raw=native.Select(r=>Raw(r) with {Formulas=SqlWriteValue.From(r.Formulas.Length==0?null:r.Formulas)}).ToArray();
            Assert.Equal(new[]{1},picked.ChangedOrdinals);
            Assert.Equal(old.Id,Assert.Single(ScopedExcelQuantityBatchEvidence.Prepare(retained,Hash,Cursor,Owner,
                new(Nonce,Owner,raw),[1],appendSelection:picked).Edits).Existing.Id);
            Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(retained,Hash,Cursor,Owner,
                new(Nonce,Owner,raw),[1],appendSelection:picked with{ChildParent=target with{Id=999}}));
            if(formulas)
            {
                var evidence=ScopedExcelQuantityBatchEvidence.Prepare(retained,Hash,Cursor,Owner,new(Nonce,Owner,raw),[1],appendSelection:picked);
                Assert.All(evidence.Edits.SelectMany(e=>e.Changes),change=>Assert.Equal(old.Id,change.Target.Id));
                Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(retained,Hash,Cursor,Owner,
                    new(Nonce,Owner,raw.Select(r=>r.Id==parent.Id?r with {Formulas=SqlWriteValue.From("{\"qty\":\"=4+3\",\"price\":\"=2*50\"}")}:r)),[1],appendSelection:picked));
            }
        }
        else Assert.Null(picked.ChangedOrdinals);
        if(!emptyParent)
        {
            var swapped=plan.ResolveScopedQuantityMapping(Owner,offer.Choose([],parentOrdinal,parent.Id,
                [new(nested.Rows[0].Source,null),new(nested.Rows[1].Source,child)]));
            Assert.NotEqual(retained.PlanId,swapped.PlanId);
            var unsupported=Plan(native.Select(r=>r.Id==child.Id?r with {HasSignedAct=true}:r).ToArray(),incoming);
            var unsupportedOffer=unsupported.ScopedQuantityMapping(Owner);
            Assert.True(unsupportedOffer is null || Assert.Single(unsupportedOffer.Rows).Candidates.Count==0);
            Assert.Throws<SqlWriteDependencyException>(()=>unsupported.ResolveScopedQuantityMapping(Owner,approved));
        }
    }

    [Theory]
    [InlineData("{\"qty\":\"=1+1\"}",true)]
    [InlineData("{\"purchase_price\":\"=5*4\"}",true)]
    [InlineData("{\"qty\":\"=2+3\"}",false)]
    [InlineData("{\"qty\":\"=@91+1\"}",false)]
    [InlineData("{\"qty\":\"=[1]+1\"}",false)]
    [InlineData("{\"qty\":\"=1+1\",\"qty\":\"=1+1\"}",false)]
    [InlineData("{\"price\":\"=50*2\"}",false)]
    public void RetainedDirectChildFormulaMustBeCanonicalLocalArithmeticWithExactValue(string map,bool accepted)
    {
        var parent=Existing(11) with {HasChildren=true,HasDependencies=true,OrdinaryFamilyChildCount=1};
        var child=Existing(12) with {ParentId=parent.Id,ParentName=parent.Name,HasDependencies=true,
            OrdinaryFamilyChildCount=0,Formulas=map};
        Assert.Equal(accepted,ExcelExistingUpdatePlan.IsRetainableFamilyMember(child,parent,0));
        Assert.False(ExcelExistingUpdatePlan.IsRetainableFamilyMember(child with {HasSignedAct=true},parent,0));
        Assert.False(ExcelExistingUpdatePlan.IsRetainableFamilyMember(child with {OrdinaryFamilyChildCount=null},parent,0));
    }

    [Fact]
    public void ManualQuantitySignedFormulaLinksUnitAndImpossibleAssignmentsStayProtected()
    {
        var old=Existing();var source=Incoming(old) with {StableId=null};var twin=Existing(71);
        foreach(var unavailable in new[]{twin with {Quantity=1m},twin with {IsImported=false},twin with {HasSignedAct=true},
            twin with {HasDependencies=true},twin with {HasChildren=true},twin with {Formulas="{\"qty\":\"1+1\"}"},
            twin with {SystemId=91},twin with {Unit="М"},twin with {AreaMember=true},twin with {SourceRow=null}})
        {
            var plan=Plan([old,unavailable],[source]);
            var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
            Assert.Equal(1L,Assert.Single(Assert.Single(offer.Rows).Candidates).Id); // still requires a click
            Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[new(offer.PlanId,1,71)]));
        }
        Assert.Null(Plan([old,twin],[source with {Quantity=old.Quantity}]).ScopedQuantityMapping(Owner));
        Assert.Null(Plan([old,twin],[source,source with {Ordinal=2,SourceRow=17},source with {Ordinal=3,SourceRow=18}]).ScopedQuantityMapping(Owner));
        Assert.Null(Plan([old,twin],[source with {StableId=old.Id}]).ScopedQuantityMapping(Owner));
        Assert.Null(Plan([old,twin],[source],objectId:900).ScopedQuantityMapping(Owner));
    }

    [Fact]
    public void ExplicitWorkbookPairsLeaveAnExactManualRowAndItsPrivateMetadataOutsideWriteAndUndo()
    {
        const string note="Проверено вручную";
        var first=Existing(45) with {PurchasePrice=null,WorkPrice=null,Note=""};
        var second=first with {Id=73,SourceRow=17};
        var manual=Existing(90) with {Number="М-7",Name="Комплект прокладок",Unit="компл",Quantity=3.5m,
            Price=120.5m,PurchasePrice=null,WorkPrice=null,Note=note,SourceRow=null,IsImported=false,
            ExtraJson="{\"operator\":\"Вручную\"}"};
        IReadOnlyList<IReadOnlyList<object?>> cells=[
            ["№","Наименование","Ед.","Количество","Цена","Всего","Примечание"],
            [null,"Раздел",null,null,null,null,null],
            [1,"Труба","м",5,100,500,null],
            [2,"Труба","м",7,100,700,null],
            ["М-7","Комплект прокладок","компл",3.5m,120.5m,421.75m,note],
            [null,"Итого",null,null,null,1621.75m,null]];
        var block=Assert.Single(ExcelImportParser.ParseWorkbook("повтор.xlsx",[("КП",cells)]).Blocks);
        var source=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        var plan=Plan([first,second,manual],source);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.Null(offer.For(source[2]));
        Assert.All(offer.Rows,row=>Assert.DoesNotContain(row.Candidates,c=>c.Id==manual.Id));
        var pairs=offer.Choose(offer.Choose([],1,second.Id),2,first.Id);
        var mapped=plan.ResolveScopedQuantityMapping(Owner,pairs);
        var kept=Assert.Single(mapped.Differences,d=>d.Existing?.Id==manual.Id);
        Assert.Equal(ExcelExistingChangeKind.Unchanged,kept.Kind);
        Assert.False(kept.CanMap);
        kept.Apply=true;
        Assert.False(kept.Apply);
        Assert.Equal(manual.ExtraJson,kept.Existing!.ExtraJson);
        Assert.Null(ExcelSourceIdentity.FirstName(kept.Existing.ExtraJson));
        var native=new[]{Raw(first),Raw(second),Raw(manual)};
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mapped,native,[1,2,3]));
        var batch=Prepare(mapped,native,[1,2]);
        Assert.Equal(new[]{(1,73L,5d),(2,45L,7d)},batch.Edits.OrderBy(e=>e.SourceOrdinal)
            .Select(e=>(e.SourceOrdinal,e.Existing.Id,(double)e.NextQuantity.Value!)));
        var session=Guid.NewGuid();
        var writer=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(batch,Guid.NewGuid(),session);
        Assert.Equal(4,writer.Intent.Changes.Count);
        Assert.All(writer.Intent.Changes,c=>Assert.True((c.Target.Id==first.Id || c.Target.Id==second.Id) &&
            (c.Target.Field is "qty" or "extra_json")));
        var undo=writer.CreateInverse(session,Confirm(writer),Guid.NewGuid());
        Assert.Equal(writer.Intent.Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)),undo.Intent.Changes);
        Assert.Equal(writer.Intent.Changes,undo.CreateInverse(session,Confirm(undo),Guid.NewGuid()).Intent.Changes);
        Assert.Null(Plan([first,second,manual with {Quantity=4m}],source).ScopedQuantityMapping(Owner));
    }

    [Fact]
    public void ReplacingAnExplicitPairLeavesTheUnmatchedNewRootReadOnlyThroughNativeUndoAndRedo()
    {
        var a=Existing(45);var b=Existing(73);var c=Existing(81);
        var first=Incoming(a) with {StableId=null,Quantity=5m};
        var second=Incoming(a,2) with {StableId=null,Quantity=7m};
        var extra=Incoming(a,3,"Отвод") with {StableId=null,Number="20"};
        var plan=Plan([a,b,c],[first,second,extra]);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.Equal(2,offer.Rows.Count);
        var chosen=offer.Choose([],1,a.Id);
        Assert.Contains(offer.Available(offer.For(first)!,chosen),r=>r.Id==b.Id);
        chosen=offer.Choose(chosen,1,b.Id);
        Assert.Equal(b.Id,Assert.Single(chosen).ExistingId); // did not pair the other row
        Assert.Equal(new[]{a.Id,c.Id},offer.Available(offer.For(second)!,chosen).Select(r=>r.Id));
        var all=offer.Choose(chosen,2,c.Id);
        var mapped=plan.ResolveScopedQuantityMapping(Owner,all);
        var diff=Assert.Single(mapped.Differences,d=>d.Source?.Ordinal==extra.Ordinal);
        Assert.True(ScopedExcelQuantityBatchEvidence.IsReferenceOnlyNewRoot(diff));
        var shown=ScopedExcelQuantityBatchEvidence.ForScopedPreview(diff);
        shown.Apply=true;
        Assert.False(shown.Apply);
        Assert.Contains("В КП не добавится",shown.Explanation);
        var native=new[]{Raw(a),Raw(b),Raw(c)};
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(mapped,native,[1,2,3]));
        var batch=Prepare(mapped,native,[1,2]);
        Assert.Equal(new[]{(1,73L,5d),(2,81L,7d)},batch.Edits.OrderBy(e=>e.SourceOrdinal)
            .Select(e=>(e.SourceOrdinal,e.Existing.Id,(double)e.NextQuantity.Value!)));
        var session=Guid.NewGuid();
        var writer=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(batch,Guid.NewGuid(),session);
        Assert.All(writer.Intent.Changes,change=>Assert.True((change.Target.Id==b.Id || change.Target.Id==c.Id) &&
            (change.Target.Field is "qty" or "extra_json")));
        var undo=writer.CreateInverse(session,Confirm(writer),Guid.NewGuid());
        Assert.Equal(writer.Intent.Changes.Select(x=>new SqlWriteChange(x.Target,x.Desired,x.Expected)),undo.Intent.Changes);
        Assert.Equal(writer.Intent.Changes,undo.CreateInverse(session,Confirm(undo),Guid.NewGuid()).Intent.Changes);

        foreach(var unsafeRow in new[]{extra with {SectionPath="Новый раздел"},extra with {SectionPath="РАЗДЕЛ"},
            extra with {Number=first.Number},extra with {StableId=987},extra with {ParentOrdinal=1,ParentName=first.Name}})
            Assert.Null(Plan([a,b,c],[first,second,unsafeRow]).ScopedQuantityMapping(Owner));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReviewedTwinsAndIndependentNewRootAreOneAtomicAppendSelection(bool two)
    {
        var a=Existing(45);
        var b=Existing(73) with {Name="Ручная вторая марка",Note="Не заменять",SourceRow=7};
        var manual=Existing(81) with {Quantity=9m,Price=750m,Note="Ручной объём"};
        var block=new ExcelImportBlock {Sheet="Лист 1",FirstRow=1,LastRow=8};
        var section=new ExcelImportSection{Name="Раздел"};block.Sections.Add(section);
        section.Positions.Add(new(){Name="Труба",Number="1",Unit="м",Quantity=5m,Price=999m,SourceRow=3});
        if(two)section.Positions.Add(new(){Name="Труба",Number="2",Unit="м",Quantity=7m,Price=999m,SourceRow=4});
        section.Positions.Add(new(){Name="Отвод",Number="20",Unit="м",Quantity=3m,Price=50m,SourceRow=5});
        var input=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        var rows=new[]{a,b,manual};
        var plan=Plan(rows,input);
        ExcelExistingSectionIdentity[] sections=[new(7,null,"Раздел",null)];
        SqlExcelAppendCommand.SectionSelection? Select(ExcelExistingUpdatePlan source,SqlSectionIdentity? owner=null) =>
            SqlExcelAppendCommand.SelectNewSections(block,source,sections,owner??Owner,includeQuantity:true);

        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.Equal(two?2:1,offer.Rows.Count);
        Assert.All(offer.Rows,row=>
        {
            Assert.Equal(new[]{45L,73L,81L},row.Candidates.Select(c=>c.Id));
            Assert.True(ExcelExistingUpdatePlan.RetainsReviewedQuantity(row.Source,manual)); // no qty write allowed
        });
        Assert.Null(Select(plan)); // no name/order fallback for unresolved twins
        var pairs=offer.Choose([],1,b.Id);
        if(two)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,pairs));
            pairs=offer.Choose(pairs,2,a.Id);
        }
        var mapped=plan.ResolveScopedQuantityMapping(Owner,pairs);
        var legacy=Plan(rows,input,map:pairs.ToDictionary(p=>p.Ordinal,p=>p.ExistingId));
        Assert.Null(Select(legacy));
        Assert.Null(Select(mapped,Owner with {CompanyId=999}));
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,mapped.Differences,sections,includeQuantity:true));
        var selection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(mapped));
        Assert.Equal(two?new[]{1,2}:new[]{1},selection.ChangedOrdinals);
        Assert.Equal(new[]{7L},selection.ExistingSections);
        Assert.Equal("Отвод",Assert.Single(Assert.Single(selection.Added.Sections).Positions).Name);
        Assert.Equal(input[^1],Assert.Single(selection.Appended!));
        Assert.Equal(manual,Assert.Single(mapped.Differences,d=>d.Existing?.Id==manual.Id).Existing);
        Assert.Equal(ExcelExistingChangeKind.DeletedInSource,Assert.Single(mapped.Differences,d=>d.Existing?.Id==manual.Id).Kind);
        Assert.Empty(selection.Kept);

        var native=new SqlEstimateIdentityOriginal(Nonce,Owner,rows.Select(Raw).ToArray());
        var evidence=ScopedExcelQuantityBatchEvidence.Prepare(mapped,Hash,Cursor,Owner,native,selection.ChangedOrdinals!,appendSelection:selection);
        Assert.Equal(two?new[]{(1,73L,5d),(2,45L,7d)}:new[]{(1,73L,5d)},
            evidence.Edits.OrderBy(e=>e.SourceOrdinal).Select(e=>(e.SourceOrdinal,e.Existing.Id,(double)e.NextQuantity.Value!)));
        var session=Guid.NewGuid();
        var writer=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),session);
        Assert.All(writer.Intent.Changes,c=>Assert.True((c.Target.Id==b.Id || two && c.Target.Id==a.Id) &&
            (c.Target.Field is "qty" or "extra_json")));
        var undo=writer.CreateInverse(session,Confirm(writer),Guid.NewGuid());
        Assert.Equal(writer.Intent.Changes.Select(x=>new SqlWriteChange(x.Target,x.Desired,x.Expected)),undo.Intent.Changes);
        Assert.Equal(writer.Intent.Changes,undo.CreateInverse(session,Confirm(undo),Guid.NewGuid()).Intent.Changes);

        var operation=Guid.NewGuid();
        var marker=new SqlWriteChange(new(SqlWriteEntity.Contract,Owner.ContractId,"excel_append_operation"),
            SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")));
        var packetIntent=new SqlWriteIntent(operation,session,SqlExcelAppendCommand.FixtureKind,
            new[]{marker}.Concat(writer.Intent.Changes),protocolEpoch:Epoch);
        var layout=SqlExcelAppendCommand.DescribeFamilies(selection.Added);
        var proof=new SqlExcelAppendCommand.SectionProof([7L,200L],4,21,new string('A',64),new string('B',64));
        var packet=SqlExcelAppendCommand.PackSection(packetIntent,Nonce,proof,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true);
        var confirmed=SqlExcelAppendCommand.UnpackSection(packet,new(packetIntent),Nonce,proof.Ids.Length,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true);
        Assert.Equal(proof.Ids,confirmed.Ids);
        var appendOnly=new SqlWriteIntent(operation,session,SqlExcelAppendCommand.FixtureKind,[marker],protocolEpoch:Epoch);
        Assert.Throws<InvalidDataException>(()=>SqlExcelAppendCommand.UnpackSection(packet,new(appendOnly),Nonce,
            proof.Ids.Length,layout.RowsPerSection,layout.ParentOrdinals,independentOrders:true));
        // A changed file or stale candidate cannot inherit the already confirmed mapping.
        Assert.Throws<SqlWriteDependencyException>(()=>Plan([a,b with {Note="Коллега изменил"},manual],input)
            .ResolveScopedQuantityMapping(Owner,pairs));
        section.Positions[^1].Name="Труба";
        Assert.Null(Select(mapped));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitSkipPreservesEveryUnchosenPhysicalTwinAndAllowsIndependentQuantityAndAppend(bool chooseOne)
    {
        var a=Existing(45) with {Quantity=chooseOne?2m:9m,Note="Ручная первая марка"};
        var b=Existing(73) with {Quantity=8m,Note="Ручная вторая марка",Price=775m};
        var other=Existing(91,"Хомут") with {Name="Хомут",Number="3"};
        var rows=new[]{a,b,other};
        var block=new ExcelImportBlock {Sheet="Лист 1",FirstRow=1,LastRow=8};
        var section=new ExcelImportSection{Name="Раздел"};block.Sections.Add(section);
        section.Positions.Add(new(){Name="Труба",Number="1",Unit="м",Quantity=5m,SourceRow=3});
        section.Positions.Add(new(){Name="Труба",Number="2",Unit="м",Quantity=7m,SourceRow=4});
        section.Positions.Add(new(){Name="Хомут",Number="3",Unit="м",Quantity=3m,SourceRow=5});
        section.Positions.Add(new(){Name="Отвод",Number="20",Unit="м",Quantity=3m,SourceRow=6});
        var sources=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        ExcelExistingSectionIdentity[] sections=[new(7,null,"Раздел",null)];
        SqlExcelAppendCommand.SectionSelection? Select(ExcelExistingUpdatePlan plan,SqlSectionIdentity? owner=null) =>
            SqlExcelAppendCommand.SelectNewSections(block,plan,sections,owner??Owner,includeQuantity:true);
        var plan=Plan(rows,sources);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.True(offer.CanComplete([])); // exact targets can also be retained without a write
        Assert.Null(Select(plan));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(plan,rows.Select(Raw).ToArray(),[3]));
        var first=offer.Choose([],1,0);
        Assert.True(Assert.Single(first).Skipped);
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,first));
        Assert.Equal(new[]{a.Id,b.Id},offer.Available(offer.For(sources[1])!,first).Select(c=>c.Id));
        Assert.True(ExcelExistingUpdatePlan.RetainsReviewedQuantity(sources[1],b));
        Assert.Equal(!chooseOne,ExcelExistingUpdatePlan.RetainsReviewedQuantity(sources[1],a));
        var decisions=offer.Choose(first,2,chooseOne?a.Id:0);
        var reviewed=plan.ResolveScopedQuantityMapping(Owner,decisions);
        Assert.NotEqual(plan.PlanId,reviewed.PlanId);
        Assert.Equal(reviewed.PlanId,reviewed.ReviewedNoWriteProof(Owner));
        Assert.Null(reviewed.ReviewedNoWriteProof(Owner with {CompanyId=999}));
        Assert.Null(reviewed.ScopedQuantityMapping(Owner));
        foreach(var skip in decisions.Where(choice=>choice.Skipped))
        {
            var diff=Assert.Single(reviewed.Differences,d=>d.Source?.Ordinal==skip.Ordinal);
            Assert.True(diff.ExplicitlySkipped);
            Assert.False(diff.CanMap);
            Assert.Equal(ExcelExistingChangeKind.Ambiguous,diff.Kind);
            Assert.Null(diff.Existing);
            diff.Apply=true;
            Assert.False(diff.Apply);
            Assert.Contains("пропущена",diff.Explanation);
        }
        Assert.Equal(ExcelExistingChangeKind.DeletedInSource,Assert.Single(reviewed.Differences,d=>d.Existing?.Id==b.Id).Kind);
        var selection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(reviewed));
        Assert.Equal(reviewed.PlanId,selection.ReviewProof);
        Assert.Equal(new[]{7L},selection.ExistingSections);
        Assert.Equal(sources[3],Assert.Single(selection.Appended!));
        Assert.Equal(chooseOne?new[]{2,3}:new[]{3},selection.ChangedOrdinals);
        Assert.Null(Select(reviewed,Owner with {CompanyId=999}));
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,reviewed.Differences,sections,includeQuantity:true));
        var native=new SqlEstimateIdentityOriginal(Nonce,Owner,rows.Select(Raw).ToArray());
        var evidence=ScopedExcelQuantityBatchEvidence.Prepare(reviewed,Hash,Cursor,Owner,native,selection.ChangedOrdinals!,appendSelection:selection);
        Assert.Equal(chooseOne?new[]{a.Id,other.Id}:new[]{other.Id},evidence.Edits.Select(edit=>edit.Existing.Id));
        Assert.DoesNotContain(evidence.Edits,edit=>edit.Existing.Id==b.Id);
        Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(reviewed,Hash,Cursor,Owner,native,
            selection.ChangedOrdinals!,appendSelection:selection with {ReviewProof=null}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,rows.Select(Raw).ToArray(),[1]));
        var session=Guid.NewGuid();
        var writer=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),session);
        Assert.All(writer.Intent.Changes,c=>Assert.True((c.Target.Id==other.Id || chooseOne && c.Target.Id==a.Id) &&
            (c.Target.Field is "qty" or "extra_json")));
        var undo=writer.CreateInverse(session,Confirm(writer),Guid.NewGuid());
        Assert.Equal(writer.Intent.Changes.Select(x=>new SqlWriteChange(x.Target,x.Desired,x.Expected)),undo.Intent.Changes);
        Assert.Equal(writer.Intent.Changes,undo.CreateInverse(session,Confirm(undo),Guid.NewGuid()).Intent.Changes);
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[decisions[0] with {Ordinal=3},decisions[1]]));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan([a,b with {Note="Коллега изменил"},other],sources).ResolveScopedQuantityMapping(Owner,decisions));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void ExactReviewedMappingCanRetainEqualOrManualQuantityBesideIndependentAppend(bool manual,bool withQuantity)
    {
        var a=Existing(45);
        var b=Existing(73) with {Quantity=manual?8m:2m,Name="Ручная вторая марка",Note="Не заменять",
            Price=775m,PurchasePrice=121m,WorkPrice=36m,SourceRow=7};
        var other=Existing(91,"Хомут") with {Name="Хомут",Number="3"};
        var rows=withQuantity?new[]{a,b,other}:new[]{a,b};
        var block=new ExcelImportBlock {Sheet="Лист 1",FirstRow=1,LastRow=8};
        var section=new ExcelImportSection{Name="Раздел"};block.Sections.Add(section);
        var root=new ExcelImportPosition{Name="Труба",Number="10",Unit="м",Quantity=manual?5m:2m,Price=999m,SourceRow=3};
        root.Extra["basis"]="Из файла";
        section.Positions.Add(root);
        if(withQuantity)section.Positions.Add(new(){Name="Хомут",Number="3",Unit="м",Quantity=3m,SourceRow=4});
        section.Positions.Add(new(){Name="Отвод",Number="20",Unit="м",Quantity=3m,SourceRow=6});
        var sources=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        ExcelExistingSectionIdentity[] sections=[new(7,null,"Раздел",null)];
        SqlExcelAppendCommand.SectionSelection? Select(ExcelExistingUpdatePlan plan,SqlSectionIdentity? owner=null) =>
            SqlExcelAppendCommand.SelectNewSections(block,plan,sections,owner??Owner,includeQuantity:true);
        var plan=Plan(rows,sources);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.Equal(new[]{a.Id,b.Id},Assert.Single(offer.Rows).Candidates.Select(c=>c.Id));
        Assert.True(ExcelExistingUpdatePlan.RetainsReviewedQuantity(sources[0],b));
        Assert.Null(Select(plan));
        var decisions=offer.Choose([],1,b.Id);
        var reviewed=plan.ResolveScopedQuantityMapping(Owner,decisions);
        var diff=Assert.Single(reviewed.Differences,d=>d.Source?.Ordinal==1);
        Assert.True(diff.ReviewedRetained);
        Assert.Equal(b,diff.Existing);
        Assert.False(diff.CanMap);
        diff.Apply=true;
        Assert.False(diff.Apply);
        Assert.False(diff.SafeForBulk);
        Assert.Contains("останутся без записи",diff.Explanation);
        Assert.Equal(reviewed.PlanId,reviewed.ReviewedNoWriteProof(Owner));
        var selection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(Select(reviewed));
        Assert.Equal(reviewed.PlanId,selection.ReviewProof);
        Assert.Equal(new[]{7L},selection.ExistingSections);
        Assert.Equal(sources[^1],Assert.Single(selection.Appended!));
        var kept=Assert.Single(selection.Kept);
        Assert.True(kept.RetainsOrdinaryValues);
        Assert.Equal(b,kept.Existing);
        Assert.Equal(sources[0],kept.Source);
        Assert.Null(Select(reviewed,Owner with {CompanyId=999}));
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,reviewed.Differences,sections,includeQuantity:true));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(reviewed,rows.Select(Raw).ToArray(),[1]));
        Assert.Throws<SqlWriteDependencyException>(()=>Plan(rows.Select(row=>row.Id==b.Id?row with {Note="Коллега изменил"}:row).ToArray(),sources)
            .ResolveScopedQuantityMapping(Owner,decisions));
        foreach(var protectedRow in new[]{b with {HasSignedAct=true},b with {HasDependencies=true},b with {Formulas="{\"qty\":\"1+1\"}"}})
        {
            var protectedPlan=Plan(rows.Select(row=>row.Id==b.Id?protectedRow:row).ToArray(),sources);
            var protectedOffer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(protectedPlan.ScopedQuantityMapping(Owner));
            Assert.DoesNotContain(Assert.Single(protectedOffer.Rows).Candidates,c=>c.Id==b.Id);
            Assert.Throws<SqlWriteDependencyException>(()=>protectedPlan.ResolveScopedQuantityMapping(Owner,[new(protectedOffer.PlanId,1,b.Id)]));
        }

        if(!withQuantity){Assert.Null(selection.ChangedOrdinals);return;}
        Assert.Equal(new[]{2},selection.ChangedOrdinals);
        var native=new SqlEstimateIdentityOriginal(Nonce,Owner,rows.Select(Raw).ToArray());
        var evidence=ScopedExcelQuantityBatchEvidence.Prepare(reviewed,Hash,Cursor,Owner,native,[2],appendSelection:selection);
        Assert.Equal(other.Id,Assert.Single(evidence.Edits).Existing.Id);
        Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(reviewed,Hash,Cursor,Owner,native,
            [2],appendSelection:selection with {Kept=[]}));
        var stale=new SqlEstimateIdentityOriginal(Nonce,Owner,rows.Select(row=>row.Id==b.Id?
            Raw(row) with {Quantity=SqlWriteValue.From((double)row.Quantity+1)}:Raw(row)).ToArray());
        Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(reviewed,Hash,Cursor,Owner,stale,[2],appendSelection:selection));
        var session=Guid.NewGuid();
        var writer=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),session);
        Assert.All(writer.Intent.Changes,c=>Assert.True(c.Target.Id==other.Id && (c.Target.Field is "qty" or "extra_json")));
        var undo=writer.CreateInverse(session,Confirm(writer),Guid.NewGuid());
        Assert.Equal(writer.Intent.Changes.Select(x=>new SqlWriteChange(x.Target,x.Desired,x.Expected)),undo.Intent.Changes);
        Assert.Equal(writer.Intent.Changes,undo.CreateInverse(session,Confirm(undo),Guid.NewGuid()).Intent.Changes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalImportedManualValuesRemainNativeWhileOtherActualQuantityAndKnownCatalogAppendAreOnePacket(bool localFormula)
    {
        var manual=Existing(45) with {Quantity=7m,Price=775m,PurchasePrice=null,Note="Не заменять"};
        if(localFormula)manual=manual with {Formulas="""{"qty":"=3+4"}"""};
        var other=Existing(91,"Хомут") with {Name="Хомут",Number="2"};
        var block=new ExcelImportBlock {Sheet="Лист 1",FirstRow=1,LastRow=8};
        var section=new ExcelImportSection{Name="Раздел"};block.Sections.Add(section);
        section.Positions.Add(new(){Name="Труба",Number="1",Unit="м",Quantity=2m,Price=12m,SourceRow=3});
        section.Positions.Add(new(){Name="Хомут",Number="2",Unit="м",Quantity=3m,SourceRow=4});
        section.Positions.Add(new(){Name="ШИНА  X",Number="3",Unit="м",Quantity=2m,SourceRow=5});
        var sources=ExcelExistingUpdatePlan.Flatten([block]).ToArray();
        var rows=new[]{manual,other};
        var plan=Plan(rows,sources);
        var selection=Assert.IsType<SqlExcelAppendCommand.SectionSelection>(SqlExcelAppendCommand.SelectNewSections(block,plan.Differences,
            [new(7,null,"Раздел",null)],includeQuantity:true));
        Assert.Equal(new[]{2},selection.ChangedOrdinals);
        Assert.Null(selection.ReviewProof); // exact original import marker, not invented user review
        var kept=Assert.Single(selection.Kept);
        Assert.True(kept.RetainsOrdinaryValues);
        Assert.Equal(manual,kept.Existing);
        Assert.Equal(sources[0],kept.Source);
        Assert.Equal(Catalog.Key("Шина X","м"),Assert.Single(SqlExcelAppendCommand.SpecificationCatalogKeys(selection.Added)));
        Assert.Null(SqlExcelAppendCommand.PlanCatalogCreations(selection.Added,[]));
        var rawManual=localFormula?Raw(manual) with {Formulas=SqlWriteValue.From(manual.Formulas)}:Raw(manual);
        var native=new SqlEstimateIdentityOriginal(Nonce,Owner,[rawManual,Raw(other)]);
        var evidence=ScopedExcelQuantityBatchEvidence.Prepare(plan,Hash,Cursor,Owner,native,[2],appendSelection:selection);
        Assert.Equal(other.Id,Assert.Single(evidence.Edits).Existing.Id);
        Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(plan,Hash,Cursor,Owner,native,
            [2],appendSelection:selection with {Kept=[]}));
        var stale=new SqlEstimateIdentityOriginal(Nonce,Owner,[rawManual with {Quantity=SqlWriteValue.From(8d)},Raw(other)]);
        if(localFormula)
        {
            var drift=new SqlEstimateIdentityOriginal(Nonce,Owner,[rawManual with {Formulas=SqlWriteValue.From("""{"qty":"=6+1"}""")},Raw(other)]);
            Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(plan,Hash,Cursor,Owner,drift,[2],appendSelection:selection));
        }
        Assert.Throws<SqlWriteDependencyException>(()=>ScopedExcelQuantityBatchEvidence.Prepare(plan,Hash,Cursor,Owner,stale,[2],appendSelection:selection));
        var session=Guid.NewGuid();
        var writer=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),session);
        Assert.All(writer.Intent.Changes,c=>Assert.True(c.Target.Id==other.Id && (c.Target.Field is "qty" or "extra_json")));
        var undo=writer.CreateInverse(session,Confirm(writer),Guid.NewGuid());
        Assert.Equal(writer.Intent.Changes.Select(x=>new SqlWriteChange(x.Target,x.Desired,x.Expected)),undo.Intent.Changes);
        Assert.Equal(writer.Intent.Changes,undo.CreateInverse(session,Confirm(undo),Guid.NewGuid()).Intent.Changes);
        section.Positions[0].Quantity=4m;
        var changed=Plan(rows,ExcelExistingUpdatePlan.Flatten([block]).ToArray());
        Assert.Null(SqlExcelAppendCommand.SelectNewSections(block,changed.Differences,[new(7,null,"Раздел",null)],includeQuantity:true));
    }

    [Fact]
    public void TwoExplicitTwinsAndAnOrdinaryMatchAreOneTypedUndoablePackageInUserChosenPhysicalOrder()
    {
        var a=Existing(45);var b=Existing(73) with {Name="Ручная вторая марка",Note="Оставить"};
        var other=Existing(91,"Хомут");
        var first=Incoming(a) with {StableId=null,Quantity=5m};
        var second=first with {Ordinal=2,SourceRow=8,Quantity=7m};
        var ordinary=Incoming(other,3,"Хомут") with {SourceRow=9};
        var plan=Plan([a,b,other],[first,second,ordinary]);
        var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.Equal(2,offer.Rows.Count);
        var chosen=offer.Choose([],2,45);
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,chosen));
        Assert.Equal(73L,Assert.Single(offer.Available(offer.For(first)!,chosen)).Id);
        chosen=offer.Choose(chosen,1,73);
        var mapped=plan.ResolveScopedQuantityMapping(Owner,chosen);
        Assert.All(mapped.Differences,row=>Assert.False(row.Apply)); // no checkbox selected by pairing
        var evidence=Prepare(mapped,[Raw(a),Raw(b),Raw(other)],[3,2,1]);
        Assert.Equal(new[]{(1,73L,5d),(2,45L,7d),(3,91L,3d)},evidence.Edits.OrderBy(e=>e.SourceOrdinal)
            .Select(e=>(e.SourceOrdinal,e.Existing.Id,(double)e.NextQuantity.Value!)));
        var subset=evidence.SelectOrdinals([2]);Assert.Equal(45L,Assert.Single(subset.Edits).Existing.Id);
        var session=Guid.NewGuid();var writer=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(evidence,Guid.NewGuid(),session);
        Assert.Equal(6,writer.Intent.Changes.Count);
        Assert.All(writer.Intent.Changes,c=>Assert.True(c.Target.Field is "qty" or "extra_json"));
        var undo=writer.CreateInverse(session,Confirm(writer),Guid.NewGuid());
        var redo=undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        Assert.Equal(writer.Intent.Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)),undo.Intent.Changes);
        Assert.Equal(writer.Intent.Changes,redo.Intent.Changes);
    }

    [Fact]
    public void ExactMappingOfferDoesNotRebuildDocumentKeysForEachAmbiguousSource()
    {
        const int groups=16;
        var twins=Enumerable.Range(1,groups).SelectMany(i=>new[]{Existing(i*2,"Марка "+i),
            Existing(i*2+1,"Марка "+i)}).ToArray();
        var input=Enumerable.Range(1,groups).Select(i=>Incoming(twins[(i-1)*2],i,"Марка "+i)
            with {StableId=null}).ToArray();
        var small=Plan(twins,input);
        var large=Plan(twins.Concat(Enumerable.Range(100,450).Select(i=>Existing(i,"Другая "+i))).ToArray(),input);

        // Only measure the offer for an already compared workbook, not either plan build.
        // Another 450 unrelated native rows must not create 16 x 450 sets of parsed
        // JSON provenance / normalized keys. The range allows for runtime bookkeeping.
        static long OfferBytes(ExcelExistingUpdatePlan plan)
        {
            long start=GC.GetAllocatedBytesForCurrentThread();
            var offer=plan.ScopedQuantityMapping(Owner);
            long allocated=GC.GetAllocatedBytesForCurrentThread()-start;
            Assert.NotNull(offer);
            Assert.Equal(groups,offer!.Rows.Count);
            foreach(var row in offer.Rows)
                Assert.Equal(new[]{row.Source.Ordinal*2L,row.Source.Ordinal*2L+1},row.Candidates.Select(c=>c.Id));
            return allocated;
        }
        var reference=OfferBytes(small);
        Assert.InRange(OfferBytes(large),0L,reference+128*1024);
    }

    [Fact]
    public void DeadEndCollisionStaleSnapshotOrRepeatingTheSameExcelRowNeverYieldAPartialWrite()
    {
        var a=Existing(11);var b=Existing(22) with {Quantity=3m,ExtraJson=ExcelSourceIdentity.Initial("{}","Труба",3m)};
        var flexible=Incoming(a) with {StableId=null,Quantity=4m};
        var narrow=flexible with {Ordinal=2,SourceRow=9,Quantity=3m}; // cannot overwrite unchanged native B
        var plan=Plan([a,b],[flexible,narrow]);var offer=Assert.IsType<ExcelExistingUpdatePlan.ScopedMappingOffer>(plan.ScopedQuantityMapping(Owner));
        Assert.Equal(new[]{11L,22L},offer.For(flexible)!.Candidates.Select(c=>c.Id));
        Assert.Equal(11L,Assert.Single(offer.For(narrow)!.Candidates).Id);
        Assert.Throws<SqlWriteDependencyException>(()=>offer.Choose([],1,11)); // would strand the other source
        // The dialog used to offer 11 for the first row and reject it only after confirmation.
        var firstId=Assert.Single(offer.Available(offer.For(flexible)!,[])).Id;
        Assert.Equal(22L,firstId);
        var one=offer.Choose([],1,firstId);
        var secondId=Assert.Single(offer.Available(offer.For(narrow)!,one)).Id;
        Assert.Equal(11L,secondId);
        var all=offer.Choose(one,2,secondId);
        Assert.Equal(firstId,Assert.Single(offer.Available(offer.For(flexible)!,all)).Id);
        Assert.Empty(offer.Available(offer.For(flexible)!,[one[0] with {PlanId="other"}]));
        Assert.False(offer.CanComplete([all[0],all[1] with {ExistingId=22}]));
        Assert.False(offer.CanComplete([all[0],all[1] with {Ordinal=1}]));
        Assert.False(offer.CanComplete([all[0],all[1] with {PlanId="other"}]));
        var stale=Plan([a with {Price=101m},b],[flexible,narrow]);
        Assert.Throws<SqlWriteDependencyException>(()=>stale.ResolveScopedQuantityMapping(Owner,all));
        Assert.Throws<SqlWriteDependencyException>(()=>plan.ResolveScopedQuantityMapping(Owner,[all[1],all[1]]));
        var mapped=plan.ResolveScopedQuantityMapping(Owner,all);
        var batch=Prepare(mapped,[Raw(a),Raw(b)],[1,2]);
        Assert.Equal(new[]{(1,22L,4d),(2,11L,3d)},batch.Edits.OrderBy(e=>e.SourceOrdinal)
            .Select(e=>(e.SourceOrdinal,e.Existing.Id,(double)e.NextQuantity.Value!)));
        var session=Guid.NewGuid();
        var writer=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(batch,Guid.NewGuid(),session);
        var undo=writer.CreateInverse(session,Confirm(writer),Guid.NewGuid());
        Assert.Equal(writer.Intent.Changes.Select(c=>new SqlWriteChange(c.Target,c.Desired,c.Expected)),undo.Intent.Changes);
        Assert.Equal(writer.Intent.Changes,undo.CreateInverse(session,Confirm(undo),Guid.NewGuid()).Intent.Changes);
        Assert.Null(Plan([a,b],[flexible,narrow with {SourceRow=flexible.SourceRow}]).ScopedQuantityMapping(Owner));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AvailableFollowsTheWholeAlternatingChainWithoutReassigningPinnedNativeIds(bool hasSpare)
    {
        var a=Existing(11);var b=Existing(22);var c=Existing(33);var spare=Existing(44);
        ExcelExistingUpdatePlan.ScopedMappingRow Row(int ordinal,params ExcelExistingDbRow[] choices) =>
            new(Incoming(a,ordinal) with {StableId=null},choices);
        var first=Row(1,a,c);
        var middle=Row(2,a,b);
        var last=hasSpare ? Row(3,b,spare) : Row(3,b);
        var offer=new ExcelExistingUpdatePlan.ScopedMappingOffer("current",[first,middle,last]);
        Assert.Equal(hasSpare ? new[]{11L,33L} : new[]{33L},offer.Available(first,[]).Select(x=>x.Id));
        var pins=offer.Choose([],3,b.Id);
        Assert.Equal(33L,Assert.Single(offer.Available(first,pins)).Id);
        Assert.Equal(3,Assert.Single(pins).Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TypedWriterBindsBothColumnsInOneScopeAndInverseRestoresBothForSameSession(bool explicitTwin)
    {
        var old=Existing();var twin=Existing(87);
        var plan=explicitTwin ? Plan([old,twin],[Incoming(old) with {StableId=null}]) : Plan([old],[Incoming(old)]);
        if(explicitTwin)plan=plan.ResolveScopedQuantityMapping(Owner,[new(plan.PlanId,1,old.Id)]);
        var prepared = Prepare(plan,explicitTwin ? [Raw(old),Raw(twin)] : [Raw(old)], [1]);
        var session = Guid.NewGuid();
        var writer = SqlEstimateIdentityCommand.CreateExcelQuantityBatch(prepared, Guid.NewGuid(), session);
        Assert.Equal(SqlPurchasePriceKeyCommand.FixtureKind, writer.Kind);
        Assert.Equal(Nonce, writer.Nonce);
        Assert.Equal(2, writer.Intent.Changes.Count);
        Assert.Contains(writer.Intent.Expectations,
            e => e.Target.Field == "excel_quantity_file" && e.Expected.MatchesNative(Hash));
        Assert.Contains(writer.Intent.Expectations,
            e => e.Target.Field == "company_id" && e.Expected.MatchesNative(51L));
        foreach (var target in writer.Intent.Changes.Select(x => x.Target))
        {
            Assert.True(writer.PrepareScope(writer.Intent).TryGetMode(
                new(SqlWriteEntity.Position, target.Id, SqlWriteScopeRole.Field, target.Field), out var mode));
            Assert.Equal(SqlWriteLockMode.Exclusive, mode);
        }
        Assert.True(writer.PrepareScope(writer.Intent).TryGetMode(
            new(SqlWriteEntity.Contract, 42, SqlWriteScopeRole.Membership), out var membership));
        Assert.Equal(SqlWriteLockMode.Exclusive, membership);
        Assert.Throws<InvalidOperationException>(() => writer.CreateInverse(Guid.NewGuid(), Confirm(writer), Guid.NewGuid()));
        var undo = writer.CreateInverse(session, Confirm(writer), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(writer.Intent.Changes.Select(c => new SqlWriteChange(c.Target, c.Desired, c.Expected)), undo.Intent.Changes);
        Assert.Equal(writer.Intent.Changes, redo.Intent.Changes);
    }

    [Fact]
    public void TypedWriterGuardsDependenciesBeforeDmlAndRechecksBothValuesAfterJournal()
    {
        const string relative = "src/GmcSmeta.Core/Db/SqlEstimateIdentityCommand.Excel.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var recheck = source.IndexOf("RequireCurrent(conn, tx, before", StringComparison.Ordinal);
        var targets = source.IndexOf("RequireExcelQuantityTargets(conn, tx, default)", recheck, StringComparison.Ordinal);
        var before = source.IndexOf("var preserved = ReadExcelPreservedDigest", targets, StringComparison.Ordinal);
        var update = source.IndexOf("WriteExcelQuantityPairs(conn, tx)", before, StringComparison.Ordinal);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", update, StringComparison.Ordinal);
        var terminal = source.IndexOf("RequireCurrent(conn, tx, after", journal, StringComparison.Ordinal);
        var after = source.IndexOf("ReadExcelPreservedDigest(conn, tx)", terminal, StringComparison.Ordinal);
        var proven = source.IndexOf("return receipt;", after, StringComparison.Ordinal);
        Assert.True(recheck >= 0 && targets > recheck && before > targets && update > before &&
            journal > update && terminal > journal && after > terminal && proven > after);
        Assert.Contains("UPDATE p SET qty=w.new_qty,extra_json=w.new_extra", source);
        Assert.Contains("DATALENGTH(p.extra_json)=DATALENGTH(w.old_extra)", source);
        Assert.Contains("RequireExcelIndexedRanges(conn, tx, default)", source);
        Assert.Contains("i.has_filter=0 AND i.allow_row_locks=1", source);
        Assert.Contains("k.key_ordinal=1", source);
        Assert.Contains("WITH(ROWLOCK,HOLDLOCK,FORCESEEK)", source);
        Assert.DoesNotContain("stage_of=@contract OR c.base_contract_id=@contract", source);
        Assert.DoesNotContain("parent_id=p.id OR child.stage_src=p.id", source);
        Assert.Contains("TOP(@limit)", source);
        foreach (var dependency in new[] { "stage_of=@contract", "dbo.acts", "parent_id=p.id", "stage_src=p.id",
                     "dbo.act_lines", "dbo.procurement", "dbo.movements", "dbo.shipment_lines" })
            Assert.Contains(dependency, source);
        Assert.DoesNotContain("BeginTransaction", source);
        Assert.DoesNotContain("BumpRevision", source);
        Assert.DoesNotContain("Commit(", source);
    }
}

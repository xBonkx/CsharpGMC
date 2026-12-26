using System.Data;
using System.Xml.Linq;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummarySupplierSelectionTests
{
    [Theory]
    [InlineData("main", null)]
    [InlineData("dop", 77L)]
    public void ExistingLegalSupplierKeepsAgreementAndFactInBothDirections(string kind, long? parent)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var owner = new SqlSectionIdentity(1,9,epoch,"kp",kind,3,44,parent,"1","0000000000000001","2",
            parent.HasValue ? "1" : null,false,true);
        var ordinary = Original(epoch,2,13,"buy");
        SqlProcurementFieldOriginal Legal(SqlSectionIdentity current) => new(ordinary.Identity,
            ordinary.ProcurementId,SqlProcurementField.Supplier,ordinary.Value,ordinary.Companion,ordinary.SupplierName,
            current,legalOutOfKp:false,legalBase:parent.HasValue ? new("main",44,3) : null,
            materialSupplier:true,documentLocked:current.Locked);
        var legal = Legal(owner);
        SqlProcurementFieldCommand.SummaryFactWitness[] facts = [new(2,22,17.0000000001d)];
        var named = SqlMaterialSupplierCreateCommand.ReassignByName(nonce,[legal],"Новый",Guid.NewGuid(),session,
            exactFacts:facts);
        Assert.False(named.IsOwnedMaterialReassignment);
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(22,default,"",new(55,"Новый"));
        var receipt = new SqlWriteReceipt(named.Intent,named.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            { GeneratedIdentity=named.EncodeProof(named.Intent,proof) };
        var undo = named.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        foreach (var command in new[] { named, undo })
        {
            var prepared = SqlWriteExecutor.Prepare(command.Intent,command);
            Assert.Contains(command.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Agreement,44,"row_version") &&
                e.Expected.MatchesNative(owner.AgreementVersion));
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="cost_price" && e.Expected.MatchesNative(facts[0].Value));
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Agreement,44,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                prepared.DomainScope.Requests);
        }
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.ReassignByName(
            nonce,[Legal(owner with {Locked=true})],"Новый",Guid.NewGuid(),session,exactFacts:facts));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.ReassignSummaryByName(
            nonce,legal,"Новый",Guid.NewGuid(),session,facts));
    }

    [Fact]
    public void CompanySupplierReassignmentPreservesNativeOwnerForKnownNamedAndUndo()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var raw = Original(epoch,2,13,"buy");
        SqlProcurementFieldOriginal Existing(long company) => new(raw.Identity,raw.ProcurementId,raw.Field,
            raw.Value,raw.Companion,raw.SupplierName,materialSupplier:true) { MaterialCompanyId=company };
        var original=Existing(15);
        Assert.False(original.SameOwnership(Existing(16)));
        Assert.True(original.SameOwnership(original.WithConfirmed(SqlWriteValue.From(null),raw.Companion)));
        var known=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,[original],Guid.NewGuid(),session,
            new SqlSupplierChoice(55,"Новый",epoch),Guid.NewGuid(),[]);
        var receipt=new SqlWriteReceipt(known.Intent,known.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var undo=known.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        var named=SqlMaterialSupplierCreateCommand.ReassignByName(nonce,[original],"Новый",Guid.NewGuid(),session);
        foreach (var intent in new[]{known.Intent,undo.Intent,named.Intent})
            Assert.Contains(intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,1,"company_id") &&
                e.Expected.MatchesNative(15L));
        Assert.Contains("c.company_id>0 AND p.parent_id IS NULL AND c.locked=0",SqlPlainPositionRead.ExistingMaterialSupplierTemplate);
    }

    [Fact]
    public void ExistingSupplierKeepsDocumentAndShipmentOwnershipWithHistory()
    {
        var sql = SqlPlainPositionRead.ExistingMaterialSupplierTemplate;
        Assert.Contains("JOIN dbo.procurement pr ON pr.position_id=p.id", sql);
        Assert.Contains("p.parent_id IS NULL AND c.locked=0", sql);
        Assert.Contains("a.id IS NULL OR a.contract_id<>c.id", sql);
        Assert.Contains("sl.position_id=p.id AND (sh.id IS NULL OR sh.object_id<>c.object_id)", sql);
        Assert.Contains("m.position_id=p.id AND m.shipment_id IS NOT NULL", sql);
        Assert.Contains("linked.stage_src=p.id", sql);
        var create = SqlPlainPositionRead.MaterialSupplierCreateOwner;
        Assert.DoesNotContain("LEFT JOIN dbo.shipments sh", create);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)", create);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)", create);
    }

    [Fact]
    public void WholeExplicitSelectionUsesOnePreparedCommandAndNoLegacyFallback()
    {
        var menu = AppResourceSource.ReadSource("EstimateView.CostSummary.cs");
        Assert.Contains("CaptureScopedSummarySupplierSelection(selection)", menu);
        Assert.Contains("await ApplyScopedSummarySupplierSelectionAsync(batch, hit, MenuOwnerCurrent)", menu);
        var source = AppResourceSource.ReadSource("EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("ApplyScopedSummarySupplierSelectionAsync(", source);
        Assert.Contains("selection.Length is < 2 or > SqlProcurementFieldCommand.MaxOwnedPositions", source);
        var route = source.Split("private async Task ApplyScopedSummarySupplierSelectionAsync(")[1];
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent(SummaryGrid, rows, hit)", route);
        Assert.Contains("window is { IsLoaded: true, IsVisible: true }", route);
        Assert.DoesNotContain("IsActive:", route);
        Assert.Contains("MessageBoxResult.No", route);
        Assert.Contains("SelectedOriginal.Matches(", route);
        Assert.Contains("SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(", route);
        Assert.Contains("ownerBeforeAdmission: () => OwnerCurrent() && (parked is null || !parked.Interrupted && MixedDraftCellCurrent(parked))", route);
        Assert.Single(route.Split("await SubmitScopedCellAsync(").Skip(1));
        Assert.DoesNotContain("QueueSummaryCellAsync", route);
        Assert.DoesNotContain("ReassignByName", route);
    }

    [Fact]
    public void FirstSelectionRequiresAllAbsencesAndMakesOneAtomicUiSubmission()
    {
        var route = AppResourceSource.ReadSource("EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("targets.Count(t => t.SelectedOriginal.IsProcurementAbsent)", route);
        Assert.Contains("FitsCreationScope(targets.Count - missing, missing,hasFacts)", route);
        Assert.Contains("if ((firstAssignment || mixedAssignment) && input.Length == 0) return;", route);
        Assert.Contains("!target.SelectedOriginal.MatchesAbsence(row, cursor.ProtocolEpoch, contract, target.Id)", route);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,", route);
        var writer = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("summaryFirst: summaryBatchCatalogIds is not null", writer);
        Assert.Contains("createTargets.Select(row => row.PositionId).Chunk(SqlProcurementFieldCommand.MaxPositions)", writer);
        Assert.Contains("SqlServerCostSummary.LogSupplierAssignments(conn, tx, part", writer);
        var batch = writer.Split("private SupplierPrepared PrepareCreateBatch(")[1].Split("private void BindCreateBatch(")[0];
        Assert.Contains("ReadNativeBatch(conn, tx, delete ? prior : null", batch);
        var terminal = batch.IndexOf("return SupplierTerminal(", StringComparison.Ordinal);
        Assert.True(terminal >= 0 && terminal < batch.IndexOf("ReadNativeBatch(conn, tx, delete ? null : proofs", StringComparison.Ordinal));
        Assert.DoesNotContain("SqlWriteReceiptStore.Record(", batch);
        var record = writer.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        Assert.True(record >= 0 && writer.IndexOf("staged.VerifyTerminal(", StringComparison.Ordinal) > record);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public void MixedSupplierOwnUndoBindsExistingAndCreatedPhysicalRows(bool known, int missingCount)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var existing = new[] { Original(epoch, 2, null, "shop"), Original(epoch, 3, 13, "buy") };
        var first = new SqlMaterialSupplierAbsence(1, 4, epoch, 11, 9, null, "Фланец", "шт",
            false, null, null) { OrdinaryRootForm = "kp" };
        var second = first with { PositionId = 5, SystemId = 12, Name = "Отвод" };
        (SqlMaterialSupplierAbsence Original, long? CatalogId)[] absent = missingCount == 1
            ? [(first, 77L)] : [(second, null), (first, 77L)];
        var choice = known ? new SqlSupplierChoice(55, "Новый", epoch) : null;
        var command = SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, existing.Reverse().ToArray(),
            absent, choice, " Новый ", operation, owner);
        Assert.Equal(2 + missingCount, command.Intent.Changes.Count);
        Assert.Equal(existing.Select(row => row.PositionId), command.Intent.Changes.Where(x =>
            x.Target.Field == "material_supplier_reassignment").Select(x => x.Target.Id));
        Assert.Equal(absent.Select(row => row.Original.PositionId).Order(), command.Intent.Changes.Where(x =>
            x.Target.Field == "material_supplier_creation").Select(x => x.Target.Id));
        foreach (var row in existing)
        {
            Assert.Contains(command.Intent.Expectations, x => x.Target.Id == row.PositionId &&
                x.Target.Field == "material_procurement_id" && Equals(x.Expected.Value, row.ProcurementId));
            Assert.Contains(command.Intent.Expectations, x => x.Target.Id == row.PositionId &&
                x.Target.Field == "summary_supplier_source" && x.Expected.Equals(row.Companion));
        }
        foreach (var row in absent)
            Assert.Contains(command.Intent.Expectations, x => x.Target.Id == row.Original.PositionId &&
                x.Target.Field == "catalog_id" && Equals(x.Expected.Value, row.CatalogId));
        _ = SqlWriteExecutor.Prepare(command.Intent, command);
        var proofs = Enumerable.Range(0, missingCount).Select(i =>
            new SqlMaterialSupplierCreateCommand.CreatedProof(101 + i, new DateTime(123456 + i), "operator", new(55, "Новый"))).ToArray();
        var payload = command.EncodeBatchProof(proofs);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(x =>
            new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))) { GeneratedIdentity = payload };
        var undo = command.CreateInverse(owner, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        _ = SqlWriteExecutor.Prepare(undo.Intent, undo);
        Assert.Equal(proofs, undo.DecodeBatchProof(payload, new(command.Intent)));
        Assert.All(undo.Intent.Changes.Where(x => x.Target.Field == "material_supplier_creation"),
            x => Assert.Null(x.Desired.Value));
        Assert.Equal(new object?[] { null, "Прежний" }, undo.Intent.Changes.Where(x =>
            x.Target.Field == "material_supplier_reassignment").Select(x => x.Desired.Value));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, existing,
            [(first with { PositionId = 2 }, 77L)], choice, "Новый", operation, owner));
        var different = SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, existing,
            absent.Select(row => (row.Original, row.CatalogId is null ? 88L : (long?)null)).ToArray(), choice, "Новый", operation, owner);
        Assert.Throws<InvalidDataException>(() => undo.DecodeBatchProof(payload, new(different.Intent)));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(17.25d)]
    public void MixedGroupSupplierPreviewKeepsExactExistingFactAndVacantRoot(double fact)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var existing=Original(epoch,2,13,"buy",name:"Труба");
        var absent=new SqlMaterialSupplierAbsence(1,4,epoch,8,9,null,"Труба","м",false,null,null){OrdinaryRootForm="kp"};
        var known=new SqlSupplierChoice(55,"Завод",epoch);
        var witnesses=new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>
        {
            [2]=new(22,13,"buy","Прежний",8,9,"Труба","м","kp",4){NativeInvoiceFact=fact},
            [4]=new(0,null,"",null,8,9,"Труба","м","kp",4)
        };
        CostSummaryRow Read(long id,long? procurement,long? supplier,string name,double? invoice)=>
            SqlServerCostSummary.FinalizeRow(SqlServerCostSummary.MapNativeSummaryPosition(id,8,"Труба","м",2d,10d,5d,
                3d,4d,invoice,name,"","",true,procurement,true,supplier)).CaptureNativeComponents(NativeSummaryComponents.Empty);
        var a=Read(2,22,13,"Прежний",fact);var b=Read(4,null,null,"",null);
        var data=new CostSummaryData([], [a,b], [], [], 0m){Origin=new(1,"server","fixture","fixture",false)};
        SqlMaterialSupplierCreateCommand Prepare(SqlSupplierChoice? choice)=>SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce,
            [existing],[(absent,4L)],choice,known.Name,Guid.NewGuid(),session,
            wideMaterials:true,sameGroups:[GmcSmeta.Core.Domain.MaterialsMerge.IdentityKey("Труба","м")],exactFacts:[new(2,22,fact)]);
        var writer=Prepare(known);
        var projected=Assert.IsAssignableFrom<IReadOnlyDictionary<long,CostSummaryRow>>(writer.PreviewMixedSummaryRows(data,witnesses));
        Assert.Equal(2,projected.Count);
        Assert.Equal(a with {Supplier=known.Name},projected[2]);
        Assert.Equal(b with {Supplier=known.Name,ProcurementIdentityKnown=false},projected[4]);
        Assert.Equal(22L,projected[2].NativeProcurementId);
        Assert.Equal(a.FactPrice,projected[2].FactPrice);
        Assert.Null(projected[4].NativeProcurementId);
        Assert.True(witnesses[2].MatchesPublishedRow(a));
        Assert.True(witnesses[4].MatchesPublishedRow(b));
        Assert.Null(writer.PreviewMixedSummaryRows(data with {Rows=[Read(2,22,13,"Прежний",null),b]},witnesses));
        Assert.Null(writer.PreviewMixedSummaryRows(data with {Rows=[a,Read(4,44,null,"",null)]},witnesses));
        Assert.Null(writer.PreviewMixedSummaryRows(data,new Dictionary<long,SqlServerCostSummary.SummarySupplierWitness>{[2]=witnesses[2]}));
        Assert.Null(Prepare(null).PreviewMixedSummaryRows(data,witnesses));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(17.25d)]
    public void MixedCreationPinsExistingNativeInvoiceFactInOwnReceiptAndInverse(double fact)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid(); var owner = Guid.NewGuid();
        var rows = new[] { Original(epoch, 2, null, "shop"), Original(epoch, 3, 13, "buy") };
        var absent = new SqlMaterialSupplierAbsence(1, 4, epoch, 11, 9, null, "Фланец", "шт",
            false, null, null) { OrdinaryRootForm = "kp" };
        var facts = new SqlProcurementFieldCommand.SummaryFactWitness[]
        {
            new(2, rows[0].ProcurementId, fact), new(3, rows[1].ProcurementId, null)
        };
        SqlMaterialSupplierCreateCommand Make(SqlProcurementFieldCommand.SummaryFactWitness[] witness) =>
            SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, rows, [(absent, 77L)],
                new(55, "Новый", epoch), "Новый", Guid.NewGuid(), owner, exactFacts: witness);
        var command = Make(facts.Reverse().ToArray());
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(3, command.Intent.Changes.Count);
        Assert.All(command.Intent.Changes, change => Assert.Contains(change.Target.Field,
            new[] { "material_supplier_reassignment", "material_supplier_creation" }));
        foreach (var witness in facts)
        {
            var target = new SqlWriteTarget(SqlWriteEntity.Procurement, witness.ProcurementId, "cost_price");
            Assert.Contains(command.Intent.Expectations, x => x.Target == target && x.Expected.MatchesNative(witness.Value));
            Assert.Contains(SqlPlainPositionRead.FieldScope(target, SqlWriteLockMode.Shared), prepared.DomainScope.Requests);
        }
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(101, new DateTime(123456), "operator", new(55, "Новый"));
        var payload = command.EncodeBatchProof([proof]);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(x =>
            new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))) { GeneratedIdentity = payload };
        var undo = command.CreateInverse(owner, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        _ = SqlWriteExecutor.Prepare(undo.Intent, undo);
        Assert.Equal(command.Intent.Expectations.Where(x => x.Target.Field == "cost_price"),
            undo.Intent.Expectations.Where(x => x.Target.Field == "cost_price"));
        Assert.Equal(proof, Assert.Single(undo.DecodeBatchProof(payload, new(command.Intent))));
        var deleted = Assert.Single(undo.Intent.Changes.Where(x => x.Target.Field == "material_supplier_creation"));
        Assert.Equal(absent.PositionId, deleted.Target.Id);
        Assert.Null(deleted.Desired.Value);
        Assert.Throws<SqlWriteDependencyException>(() => Make([facts[0]]));
        Assert.Throws<SqlWriteDependencyException>(() => Make([facts[0] with { ProcurementId = 99 }, facts[1]]));
        Assert.Throws<SqlWriteDependencyException>(() => Make([facts[0] with { PositionId = 4 }, facts[1]]));
        Assert.Throws<SqlWriteDependencyException>(() => Make([facts[0] with { Value = null }, facts[1]]));
        Assert.Throws<SqlWriteDependencyException>(() => Make([facts[0] with { Value = double.NaN }, facts[1]]));
    }

    [Theory]
    [InlineData(true,false,0d)]
    [InlineData(false,false,17.25d)]
    [InlineData(false,true,0d)]
    [InlineData(true,true,17.25d)]
    [InlineData(false,false,17.25000000001d,true)]
    [InlineData(false,true,0d,true)]
    public void AllExistingFactSupplierUsesExactKnownClearAndNamedAssignmentsWithOwnHistory(bool singleton,bool clear,double fact,bool materials=false)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var rows=singleton ? new[]{Original(epoch,2,13,"shop",name:"Труба")} :
            new[]{Original(epoch,2,13,"shop",name:"Труба"),Original(epoch,3,13,"buy",name:"Труба")};
        var facts=rows.Select((r,index)=>new SqlProcurementFieldCommand.SummaryFactWitness(r.PositionId,r.ProcurementId,index==0?fact:null)).ToArray();
        var choice=clear?null:new SqlSupplierChoice(55,"Новый",epoch);
        SqlProcurementFieldCommand Known(SqlProcurementFieldCommand.SummaryFactWitness[] values)=>singleton ?
            SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,rows,Guid.NewGuid(),session,choice,Guid.NewGuid(),[],
                summarySingleton:true,exactFacts:values) :
            materials ? SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,rows,Guid.NewGuid(),session,
                choice,Guid.NewGuid(),[("Труба","м")],exactFacts:values) :
            SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce,rows,Guid.NewGuid(),session,choice,Guid.NewGuid(),
                [("Труба","м")],values);
        SqlMaterialSupplierCreateCommand Named(SqlProcurementFieldCommand.SummaryFactWitness[] values)=>singleton ?
            SqlMaterialSupplierCreateCommand.ReassignSummaryByName(nonce,rows[0],"Новый",Guid.NewGuid(),session,values) :
            materials ? SqlMaterialSupplierCreateCommand.ReassignByName(nonce,rows,"Новый",Guid.NewGuid(),session,
                groupKey:("Труба","м"),exactFacts:values) :
            SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(nonce,rows,"Новый",Guid.NewGuid(),session,[("Труба","м")],values);
        void Check(ISqlWriteAdapter adapter,SqlWriteIntent intent)
        {
            var prepared=SqlWriteExecutor.Prepare(intent,adapter);
            foreach(var value in facts)
            {
                var target=new SqlWriteTarget(SqlWriteEntity.Procurement,value.ProcurementId,"cost_price");
                Assert.Contains(intent.Expectations,e=>e.Target==target && e.Expected.MatchesNative(value.Value));
                Assert.Contains(SqlPlainPositionRead.FieldScope(target,SqlWriteLockMode.Shared),prepared.DomainScope.Requests);
                Assert.DoesNotContain(intent.Changes,c=>c.Target==target);
            }
            Assert.DoesNotContain(intent.Changes,c=>c.Target.Field=="material_supplier_creation");
        }
        var known=Known(facts.Reverse().ToArray());
        Check(known,known.Intent);
        Assert.All(known.Intent.Changes.Where(c=>c.Target.Field=="supplier_id"),c=>Assert.Equal(choice?.Id,c.Desired.Value));
        Assert.All(known.Intent.Changes.Where(c=>c.Target.Field=="source"),c=>Assert.Equal(c.Expected,c.Desired));
        var knownReceipt=new SqlWriteReceipt(known.Intent,known.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var inverse=known.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,knownReceipt),Guid.NewGuid());
        Check(inverse,inverse.Intent);
        Assert.All(inverse.Intent.Changes.Where(c=>c.Target.Field=="supplier_id"),c=>Assert.Equal(13L,c.Desired.Value));

        var named=Named(facts);
        Check(named,named.Intent);
        Assert.All(named.Intent.Changes,c=>Assert.Equal("material_supplier_reassignment",c.Target.Field));
        Assert.Equal(!materials,named.IsOwnedSummaryReassignment); // retained native fact can use addressed ACK
        var proof=new SqlMaterialSupplierCreateCommand.CreatedProof(rows[0].ProcurementId,default,"",new(55,"Новый"));
        var namedReceipt=new SqlWriteReceipt(named.Intent,named.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=named.EncodeProof(named.Intent,proof)};
        var namedUndo=named.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,namedReceipt),Guid.NewGuid());
        Check(namedUndo,namedUndo.Intent);
        Assert.All(namedUndo.Intent.Changes,c=>Assert.Equal("Прежний",c.Desired.Value));
        Assert.Equal(proof,namedUndo.DecodeProof(namedReceipt.GeneratedIdentity!,new(named.Intent)));
        if (!materials)
        {
            var now=rows.Select(r=>r.WithConfirmed(SqlWriteValue.From(proof.Supplier.Id),r.Companion,proof.Supplier.Name)).ToArray();
            var exact=Assert.IsAssignableFrom<IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>>(
                named.ConfirmedSummaryReassignment(namedReceipt,namedReceipt.GeneratedIdentity!,now));
            Assert.Equal(rows.Length,exact.Count);
            for(int i=0;i<rows.Length;i++) { Assert.Same(rows[i],exact[i].Before);Assert.Same(now[i],exact[i].After); }
            var undoReceipt=new SqlWriteReceipt(namedUndo.Intent,namedUndo.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=namedUndo.EncodeProof(namedUndo.Intent,proof)};
            var restored=Assert.IsAssignableFrom<IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>>(
                namedUndo.ConfirmedSummaryReassignment(undoReceipt,undoReceipt.GeneratedIdentity!,rows));
            for(int i=0;i<rows.Length;i++) { Assert.True(restored[i].Before.SameEvidence(now[i]));Assert.Same(rows[i],restored[i].After); }
            Assert.Null(named.ConfirmedSummaryReassignment(namedReceipt,namedReceipt.GeneratedIdentity!,rows));
        }
        var bad=facts.ToArray();bad[0]=bad[0] with {ProcurementId=99};
        Assert.Throws<SqlWriteDependencyException>(()=>Known(bad));Assert.Throws<SqlWriteDependencyException>(()=>Named(bad));
        bad=facts.ToArray();bad[0]=bad[0] with {Value=null};
        Assert.Throws<SqlWriteDependencyException>(()=>Known(bad));Assert.Throws<SqlWriteDependencyException>(()=>Named(bad));
        Assert.Throws<SqlWriteDependencyException>(()=>Known(facts.Skip(1).ToArray()));
        Assert.True(SqlMaterialSupplierCreateCommand.FitsFactReassignmentScope(124));
        Assert.False(SqlMaterialSupplierCreateCommand.FitsFactReassignmentScope(125));
    }

    [Fact]
    public void RetainedSupplierHistoryDecoderPreservesEveryNonSupplierNativeValueAndExactCount()
    {
        var paid=new DateTime(123456);var due=new DateTime(123457);
        var negativeZero=BitConverter.Int64BitsToDouble(long.MinValue);
        object?[][] native = [["shop","received","Заказ","Счёт",paid,due,negativeZero,"Исполнитель","Замена",true,"Пометка","Название"],
            ["buy","plan","","",null,null,null,"","",false,"",""]];
        object?[] Read(int count)
        {
            using var reader=ScriptedReader.Of((Enumerable.Range(0,12).Select(i=>$"c{i}").ToArray(),native));
            return SqlMaterialSupplierCreateCommand.DecodeRetainedSupplierNative(reader,count);
        }
        var before=Read(2);
        Assert.Equal(new object?[]{"shop","received","Заказ","Счёт",paid,due,long.MinValue,
            "Исполнитель","Замена",true,"Пометка","Название"},before.Take(12));
        Assert.Null(before[18]);
        native[0][6]=0d;
        Assert.False(before.SequenceEqual(Read(2)));
        native[0][6]=negativeZero;
        native[0][3]="Другой счёт";
        Assert.False(before.SequenceEqual(Read(2)));
        native[0][3]="Счёт";
        Assert.Equal(before,Read(2));
        Assert.Throws<InvalidDataException>(()=>Read(1));
        Assert.Throws<SqlWriteDependencyException>(()=>Read(3));
    }

    [Fact]
    public void ActualFactOnlyReassignmentReusesNativePreflightAndTheFinalJournalWitness()
    {
        var ui=AppResourceSource.ReadSource("EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("ScopedSummarySupplierOriginal(SummaryRow row,bool allowExistingFact=true)",ui);
        Assert.Contains("allowExistingFact && plainDocument && double.IsFinite",ui);
        Assert.Contains("RequireSummaryLeafSelection(conn,tx,[position],token,exactFacts:exactFacts)",ui);
        Assert.Contains("summarySingleton: true,exactFacts:exactFacts",ui);
        Assert.Contains("missing == 0 ? !hasFacts || SqlMaterialSupplierCreateCommand.FitsFactReassignmentScope",ui);
        Assert.Contains("typed.RequireMixedSummaryFactSnapshot(conn,tx,token)",ui);
        Assert.Contains("command.RequireSummaryFactSnapshot(conn,tx,token)",ui);
        var known=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs");
        var apply=known.Split("private SqlWriteReceipt ApplyCore(")[1];
        var first=apply.IndexOf("ReadRetainedSupplierNative",StringComparison.Ordinal);
        var dml=apply.IndexOf("SqlProcurementFieldSql.Apply",StringComparison.Ordinal);
        var record=apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal);
        Assert.True(first>=0 && first<dml && dml<record &&
            apply.IndexOf("ReadRetainedSupplierNative",record,StringComparison.Ordinal)>record);
        var named=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("ReadReassignmentNative(SqlConnection conn, SqlTransaction tx)=>ReadRetainedSupplierNative",named);
        Assert.Contains("[\"source\",\"stage\",\"order_ref\",\"invoice_ref\",\"paid_date\",\"due_date\",\"cost_price\",\"responsible\",",named);
        Assert.Contains("\"replacement\",\"direct_to_site\",\"note\",\"buy_name\"]",named);
        Assert.Contains("RetainedNativeQuery(ExactPairs(rows.Count),writing:true,workbook:false)",named);
        Assert.Contains("DecodeRetainedFields(reader,proof.AsSpan(offset,RetainedNativeColumns.Length))",named);
    }

    [Fact]
    public void ExactInvoiceFactProbeDoesNotTreatZeroAsAbsenceOrIgnoreNativeLinks()
    {
        var facts = new SqlProcurementFieldCommand.SummaryFactWitness[] { new(2, 22, 0d), new(3, 23, null) };
        using var data = new DataTable();
        data.Columns.Add("position", typeof(long)); data.Columns.Add("procurement", typeof(long));
        data.Columns.Add("fact", typeof(double)); data.Columns.Add("blocked", typeof(bool));
        data.Rows.Add(2L, 22L, 0d, false); data.Rows.Add(3L, 23L, DBNull.Value, false);
        void Verify()
        {
            using var reader = data.CreateDataReader();
            SqlProcurementFieldCommand.RequireSummaryLeafFactRows(reader, facts, default);
        }
        Verify();
        foreach (var wrong in new object[] { DBNull.Value, double.Epsilon })
        {
            data.Rows[0][2] = wrong;
            Assert.Throws<SqlWriteDependencyException>(Verify);
        }
        data.Rows[0][2] = 0d; data.Rows[1][1] = 99L;
        Assert.Throws<SqlWriteDependencyException>(Verify);
        data.Rows[1][1] = 23L; data.Rows[1][3] = true;
        Assert.Throws<SqlWriteDependencyException>(Verify);
        data.Rows[1][3] = false; data.Rows.Add(3L, 23L, DBNull.Value, false);
        Assert.Throws<SqlWriteDependencyException>(Verify);
        data.Rows.RemoveAt(2); data.Rows.RemoveAt(1);
        Assert.Throws<SqlWriteDependencyException>(Verify);
        using var command = new SqlCommand();
        SqlProcurementFieldCommand.BindSummaryLeafProbe(command, [2, 3], readExactFacts: true);
        Assert.Contains("pr.id,pr.cost_price", command.CommandText);
        Assert.Contains("child.parent_id", command.CommandText);
        Assert.Contains("linked.stage_src", command.CommandText);
        Assert.Contains("LEFT JOIN dbo.procurement AS pr WITH (HOLDLOCK)", command.CommandText);
        var ui = AppResourceSource.ReadSource("EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("exactFacts:exactFacts", ui);
        Assert.Contains("create.RequireMixedSummaryFactSnapshot(conn,tx,token)", ui);
        var core = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.SummaryMixed.cs");
        Assert.Contains("RequireSummaryLeaf(conn, tx, default)", core);
        Assert.Contains("RequireSummaryLeaf(conn, tx, token)", core);
        Assert.Contains("untouched.SequenceEqual(ReadReassignmentNative(conn, tx))", core);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MixedMaterialsDisplayedGroupBindsBothKindsAndKeepsGeneratedUndoIdentity(bool known)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var existing = new[] { Original(epoch, 2, 13, "buy") };
        var missing = new SqlMaterialSupplierAbsence(1, 41, epoch, 22, 9, null, "Труба 2", "м",
            false, null, null) { OrdinaryRootForm = "kp" };
        var selected = known ? new SqlSupplierChoice(55, "Новый", epoch) : null;
        var key = (missing.Name, missing.Unit);
        SqlMaterialSupplierCreateCommand Prepare(SqlMaterialSupplierAbsence absent, (string Name, string Unit)? group) =>
            SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, existing, [(absent, 44L)], selected,
                "Новый", operation, session, wideMaterials: true, groupKey: group);
        var command = Prepare(missing, key);
        _ = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.NotEqual(Prepare(missing, null).Intent.RequestFingerprint, command.Intent.RequestFingerprint);
        var groupEvidence = Assert.Single(command.Intent.Expectations, x => x.Target.Field == "display_group");
        Assert.Contains("\"Ids\":[2,41]", Assert.IsType<string>(groupEvidence.Expected.Value));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(missing with { Name = "Отвод" }, key));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(missing with { ContractId = 50 }, key));
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(101, new DateTime(123456), "operator", new(55, "Новый"));
        var payload = command.EncodeBatchProof([proof]);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(x =>
            new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))) { GeneratedIdentity = payload };
        var inverse = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Contains(groupEvidence, inverse.Intent.Expectations);
        Assert.Equal(proof, Assert.Single(inverse.DecodeBatchProof(payload, new(command.Intent))));
        Assert.Equal("Прежний", inverse.Intent.Changes.Single(c => c.Target.Id == 2).Desired.Value);
        Assert.Null(inverse.Intent.Changes.Single(c => c.Target.Id == 41).Desired.Value);
    }

    [Theory]
    [InlineData(0, 248)]
    [InlineData(32, 192)]
    [InlineData(1, 200)]
    [InlineData(70, 125)]
    [InlineData(141, 1)]
    public void WideMaterialsFirstAssignmentKeepsOneReceiptAndItsOwnInverse(int changed, int created)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var choice = new SqlSupplierChoice(55, "Новый", epoch);
        var existing = Enumerable.Range(1, changed).Select(i => Original(epoch, i, 13, "buy")).ToArray();
        var absent = Enumerable.Range(1, created).Select(i => new SqlMaterialSupplierAbsence(1,
            500 + i, epoch, 900 + i, 9, null, "Фланец", "шт", false, null, null) { OrdinaryRootForm = "kp" }).ToArray();
        SqlMaterialSupplierCreateCommand Make(SqlMaterialSupplierAbsence[] targets) => changed == 0
            ? SqlMaterialSupplierCreateCommand.CreateBatch(nonce, targets, choice, Guid.NewGuid(), session)
            : SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, existing,
                targets.Select(r => (r, (long?)null)).ToArray(), choice, choice.Name, Guid.NewGuid(), session, wideMaterials: true);
        var command = Make(absent);
        _ = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(created + changed, command.Intent.Changes.Count);
        var proofs = absent.Select(r => new SqlMaterialSupplierCreateCommand.CreatedProof(2000 + r.PositionId,
            new DateTime(123456), "ПТО", new(choice.Id, choice.Name))).ToArray();
        var payload = command.EncodeBatchProof(proofs);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(x =>
            new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))) { GeneratedIdentity = payload };
        var undo = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        _ = SqlWriteExecutor.Prepare(undo.Intent, undo);
        Assert.Equal(proofs, undo.DecodeBatchProof(payload, new(command.Intent)));
        Assert.Equal(created, undo.Intent.Changes.Count(c => c.Target.Field == "material_supplier_creation" && c.Desired.Value is null));
        Assert.Equal(changed, undo.Intent.Changes.Count(c => c.Target.Field == "material_supplier_reassignment" && Equals(c.Desired.Value, "Прежний")));
        if (changed != 1)
            Assert.Throws<SqlWriteDependencyException>(() => Make([.. absent, absent[^1] with { PositionId = 9999 }]));
        if (changed > 32)
            Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, existing,
                absent.Select(r => (r, (long?)null)).ToArray(), choice, choice.Name, Guid.NewGuid(), session));
    }

    [Fact]
    public void SummaryMixedAssignmentNeverQueuesTwoIndependentWrites()
    {
        var route = AppResourceSource.ReadSource("EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("AssignSummaryMixed(nonce, ReadExisting().ToArray()", route);
        Assert.Contains("!target.SelectedOriginal.MatchesAbsence", route);
        Assert.Contains("!target.SelectedOriginal.Matches(row, cursor.ProtocolEpoch", route);
        var core = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.SummaryMixed.cs");
        var apply = core[core.IndexOf("private SupplierPrepared PrepareSummaryMixed", StringComparison.Ordinal)..];
        Assert.Contains("ReadNativeBatch(conn, tx, delete ? prior : null", apply);
        Assert.Contains("WriteReassignedBatch(conn, tx, from, to, changed.Length)", apply);
        Assert.Contains("WriteCreatedBatch(conn, tx, supplier, prior)", apply);
        Assert.DoesNotContain("SqlWriteReceiptStore.Record(", apply);
        var coreWriter = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs");
        Assert.Single(coreWriter.Split("SqlWriteReceiptStore.Record(").Skip(1));
        Assert.Contains("if (IsSummaryMixed) return PrepareSummaryMixed(", coreWriter);
        Assert.Contains("return SupplierTerminal(", apply);
        Assert.Contains("!MatchesSummaryMixedResult(conn, tx, proofs, default)", apply);
        Assert.DoesNotContain("ExecuteAsync", apply);
    }

    [Theory]
    [InlineData(33,true)]
    [InlineData(248,false)]
    public void WideFirstSummarySelectionFitsNativeLocksAndBindsEachRowThroughOwnInverse(int count,bool known)
    {
        const string nonce="abcdef0123456789abcdef0123456789", name="Завод";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var rows=Enumerable.Range(1,count+1).Select(i=>(new SqlMaterialSupplierAbsence(12,i,epoch,500+i,7,null,
            "Труба "+i,"м",false,null,null){OrdinaryRootForm="kp"},(long?)i)).ToArray();
        var choice=known?new SqlSupplierChoice(55,name,epoch):null;
        SqlMaterialSupplierCreateCommand Make(int n,bool strict)=>SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,
            rows.Take(n).ToArray(),choice,name,Guid.NewGuid(),session,exactFirstName:strict);
        var command=Make(count,!known);
        var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.True(prepared.DomainScope.Requests.Count<=SqlWriteScopeLocks.MaxDomainRequests);
        Assert.Equal(4*count+4+(known?1:0),prepared.DomainScope.Requests.Count);
        Assert.Equal(rows.Take(count).Select(r=>r.Item1.PositionId),command.Intent.Changes.Select(c=>c.Target.Id));
        Assert.Equal(count,command.Intent.Expectations.Count(e=>e.Target.Field=="catalog_id"));
        var supplier=new SqlServerSuppliers.Identity(55,name);
        var proofs=Enumerable.Range(1,count).Select(i=>new SqlMaterialSupplierCreateCommand.CreatedProof(900+i,
            new DateTime(99+i),"operator",supplier)).ToArray();
        var payload=command.EncodeBatchProof(proofs);
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))){GeneratedIdentity=payload});
        var undo=command.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Equal(proofs,undo.DecodeBatchProof(payload,new(command.Intent)));
        Assert.True(SqlWriteExecutor.Prepare(undo.Intent,undo).DomainScope.Requests.Count<=SqlWriteScopeLocks.MaxDomainRequests);
        Assert.All(undo.Intent.Changes,c=>Assert.Null(c.Desired.Value));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        if(count==248)
        {
            Assert.Throws<SqlWriteDependencyException>(()=>Make(count+1,true));
            Assert.Throws<SqlWriteDependencyException>(()=>Make(count,false)); // no speculative collated group name
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MultipleFoldedVacantGroupsShareExactNativeSelectorAndOnlyOneOwnedUndo(bool materials)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();
        var choice=new SqlSupplierChoice(55,"Завод",epoch);
        var a=new SqlMaterialSupplierAbsence(21,1,epoch,31,41,null,"А","шт",false,null,null){OrdinaryRootForm="kp"};
        var roots=new[]{a,a with {PositionId=2,Name=" а "},a with {PositionId=3,Name="Б"},
            a with {PositionId=4,Name=" б ",SystemId=32}};
        (string Name,string Unit)[] keys=[("Б","шт"),("А","шт")];
        SqlMaterialSupplierCreateCommand Build(SqlMaterialSupplierAbsence[] rows,(string Name,string Unit)[] names,SqlSupplierChoice? known) =>
            materials ? SqlMaterialSupplierCreateCommand.CreateBatch(nonce,rows,known!,operation,session,sameGroups:names) :
            SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,rows.Select(r=>(r,(long?)null)).ToArray(),
                known,choice.Name,operation,session,sameGroups:names);
        var cmd=Build(roots,keys,choice);
        var grouped=SqlCostGroupOriginal.FromOwnedMaterialSupplierGroups(roots,keys);
        Assert.True(grouped.Matches(31," б ","шт",null)); Assert.False(grouped.Matches(31,"В","шт",null));
        Assert.False(grouped.Matches(31,"А","м",null)); Assert.Contains(grouped.Evidence,cmd.Intent.Expectations);
        Assert.Equal(cmd.Intent.Expectations,Build(roots.Reverse().ToArray(),keys.Reverse().ToArray(),choice).Intent.Expectations);
        Assert.Equal(new long[]{1,2,3,4},cmd.Intent.Changes.Select(c=>c.Target.Id));
        Assert.Throws<SqlWriteDependencyException>(()=>Build(roots,keys,null));
        Assert.Throws<SqlWriteDependencyException>(()=>Build([..roots[..3],roots[3] with {Name="В"}],keys,choice));
        Assert.Throws<SqlWriteDependencyException>(()=>Build([..roots[..3],roots[3] with {ParentId=1}],keys,choice));
        Assert.Throws<SqlWriteDependencyException>(()=>Build([..roots[..3],roots[3] with {Locked=true}],keys,choice));
        var proofs=roots.Select(r=>new SqlMaterialSupplierCreateCommand.CreatedProof(100+r.PositionId,
            new DateTime(123456+r.PositionId),"operator",new(55,choice.Name))).ToArray();
        var bytes=cmd.EncodeBatchProof(proofs);
        var records=cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)).ToArray();
        Assert.Throws<InvalidOperationException>(()=>new SqlWriteReceipt(cmd.Intent,records[..3]));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent,records){GeneratedIdentity=bytes});
        var undo=cmd.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Contains(grouped.Evidence,undo.Intent.Expectations);
        Assert.Equal(proofs,undo.DecodeBatchProof(bytes,new(cmd.Intent)));
        Assert.All(undo.Intent.Changes,c=>Assert.Null(c.Desired.Value));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(session,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstSummaryBatchBindsEachCatalogAndKeepsExactOwnedUndoProof(bool known)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var a = new SqlMaterialSupplierAbsence(21, 100, epoch, 31, 41, null, "Фланец", "шт",
            false, null, null) { OrdinaryRootForm = "kp" };
        var b = a with { PositionId = 200, SystemId = 32, Name = "Отвод" };
        var choice = known ? new SqlSupplierChoice(55, "Поставщик", epoch) : null;
        var command = SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,
            [(b, 77L), (a, null)], choice, " Поставщик ", operation, owner);
        Assert.Equal(new long[] { 100, 200 }, command.Intent.Changes.Select(x => x.Target.Id));
        Assert.All(command.Intent.Changes, change =>
            Assert.Equal(known ? (object)55L : "Поставщик", change.Desired.Value));
        Assert.Contains(command.Intent.Expectations, x => x.Target.Id == 100 &&
            x.Target.Field == "catalog_id" && x.Expected.Value is null);
        Assert.Contains(command.Intent.Expectations, x => x.Target.Id == 200 &&
            x.Target.Field == "catalog_id" && Equals(x.Expected.Value, 77L));
        var different = SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,
            [(a, 77L), (b, null)], choice, "Поставщик", operation, owner);
        Assert.NotEqual(command.Intent.RequestFingerprint, different.Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateSummaryBatch(
            nonce, [(a, null), (b with { ParentId = a.PositionId }, 77L)], choice, "Поставщик", operation, owner));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateSummaryBatch(
            nonce, [(a, null), (a, 77L)], choice, "Поставщик", operation, owner));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateSummaryBatch(
            nonce, [(a, null), (b with { ProtocolEpoch = Guid.NewGuid() }, 77L)], choice, "Поставщик", operation, owner));

        SqlMaterialSupplierCreateCommand.CreatedProof[] rows =
        [
            new(1001L, new DateTime(123456), "operator", new(55, "Поставщик")),
            new(2001L, new DateTime(123457), "operator", new(55, "Поставщик"))
        ];
        _ = SqlWriteExecutor.Prepare(command.Intent, command);
        var payload = command.EncodeBatchProof(rows);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(change =>
            new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))) { GeneratedIdentity = payload };
        var undo = command.CreateInverse(owner, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Equal(rows, undo.DecodeBatchProof(payload, new(command.Intent)));
        Assert.Throws<InvalidDataException>(() => undo.DecodeBatchProof(payload, new(different.Intent)));
        Assert.Equal(command.Intent.Changes.Select(c => c.Target), undo.Intent.Changes.Select(c => c.Target));
        Assert.All(undo.Intent.Changes, change => Assert.Null(change.Desired.Value));
        Assert.All(command.Intent.Expectations.Where(x => x.Target.Field == "catalog_id"),
            item => Assert.Contains(item, undo.Intent.Expectations));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(141)]
    public void TypedSummaryBatchKeepsEveryPhysicalPurchaseSourceAndOwnInverse(int count)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var rows = Enumerable.Range(1, count).Select(i =>
            Original(epoch, i, i % 2 == 0 ? 13 : null, i % 2 == 0 ? "buy" : "shop")).ToArray();
        SqlMaterialSupplierCreateCommand Prepare(SqlProcurementFieldOriginal[] selection) =>
            SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(nonce, selection, " Новый ", operation, session);
        var command = Prepare(rows.Reverse().ToArray());
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(rows[0].ProcurementId, default, "", new(14, "Новый"));
        var payload = command.EncodeProof(command.Intent, proof);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))) { GeneratedIdentity = payload };
        var inverse = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        _ = SqlWriteExecutor.Prepare(command.Intent, command);
        _ = SqlWriteExecutor.Prepare(inverse.Intent, inverse);
        Assert.Equal(proof, inverse.DecodeProof(payload, new(command.Intent)));
        Assert.Equal(rows.Select(row => row.PositionId), command.Intent.Changes.Select(change => change.Target.Id));
        Assert.All(command.Intent.Changes, change => Assert.Equal("Новый", change.Desired.Value));
        Assert.Equal(rows.Select(row => row.SupplierName), inverse.Intent.Changes.Select(change => change.Desired.Value));
        foreach (var row in rows)
        {
            Assert.Contains(command.Intent.Expectations, x => x.Target.Id == row.PositionId &&
                x.Target.Field == "material_procurement_id" && Equals(x.Expected.Value, row.ProcurementId));
            Assert.Contains(command.Intent.Expectations, x => x.Target.Id == row.PositionId &&
                x.Target.Field == "summary_supplier_source" && x.Expected.Equals(row.Companion));
            Assert.Contains(inverse.Intent.Expectations, x => x.Target.Id == row.PositionId &&
                x.Target.Field == "summary_supplier_leaf" && Equals(x.Expected.Value, true));
        }
        var changed = rows[..^1].Append(Original(epoch, count, 13, "shop")).ToArray();
        Assert.NotEqual(command.Intent.RequestFingerprint, Prepare(changed).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(rows[..^1].Append(
            Original(epoch, count, 13, "shop", parent: 50)).ToArray()));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(Enumerable.Range(1, SqlMaterialSupplierCreateCommand.MaxMaterialsReassignmentPositions + 1).Select(i =>
            Original(epoch, i, 13, "buy")).ToArray()));
    }

    [Fact]
    public void TypedSummaryBatchReusesTheExactLeafProbeAndAuditsOwnChangedRowsOnly()
    {
        var route = AppResourceSource.ReadSource("EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("ReassignSummaryBatchByName(nonce, native.ToArray()", route);
        Assert.Contains("if (!allowNewName || directory is null", route);
        Assert.Contains("requiresCreation = prepared.Adapter is SqlMaterialSupplierCreateCommand", route);
        var writer = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("RequireSummaryLeafSelection(conn, tx, rows.Select(row => row.PositionId).ToArray()", writer);
        Assert.Contains(".Where(i => from[i] != to[i])", writer);
        Assert.Contains("delete ? old[i]?.Name ??", writer);
    }

    [Fact]
    public void WriterChecksEverySummaryLeafBeforeDmlAndThroughTheNativeReceiptReader()
    {
        var source = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs");
        Assert.Contains("AssignOwnedSummarySupplierSelection(", source);
        Assert.Contains("rows.Select(row => new SqlWriteExpectation(new(SqlWriteEntity.Position,", source);
        Assert.Contains("@positions.nodes('/ids/i')", source);
        Assert.Contains("WHERE child.parent_id=selected.n.value('(@id)[1]','bigint')", source);
        var nativeRead = source.Split("private IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> ReadRequestReceiptValues(")[1]
            .Split("// The standalone and mixed Materials ACK")[0];
        Assert.Contains("ReadRequestReceiptValues(connection,transaction,contractId,token,out _);", source);
        Assert.Contains("RequireSummaryLeaves(connection, transaction, token);", nativeRead);
        Assert.Contains("!before.SameOwnership(now)",nativeRead);
        Assert.Contains("native=current;",nativeRead);
        Assert.Contains("RequireSummaryLeaves(connection, transaction, default);", source.Split("public void Validate(")[1]);
        var apply = source.Split("private SqlWriteReceipt ApplyCore(")[1];
        Assert.True(apply.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal) <
            apply.IndexOf("ReadRequestReceiptValues(", StringComparison.Ordinal));
        Assert.Contains("reverse, materialInvoiceFact, summaryLeaves", source);
    }

    [Theory]
    [InlineData(33)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(2101)]
    [InlineData(2500)]
    public void FullOwnedSelectionAndItsUndoReachTheAlreadyAdmittedBulkScope(int count)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var group = Guid.NewGuid();
        var rows = Enumerable.Range(1, count).Select(i =>
            Original(epoch, i, i % 2 == 0 ? 13 : null, i % 2 == 0 ? "buy" : "shop")).ToArray();
        var command = SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce, rows,
            Guid.NewGuid(), session, new SqlSupplierChoice(15, "Новый поставщик", epoch), group);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.True(prepared.DomainScope.IsFinancialSelection);
        Assert.True(prepared.FixtureNonce == nonce);
        Assert.Equal(group, command.Intent.AtomicGroupId);
        Assert.Equal(2 * count, command.Intent.Changes.Count);
        Assert.Equal(rows.Select(row => row.PositionId), LeafIds(command));
        Assert.All(command.Intent.Changes.Where(change => change.Target.Field == "source"),
            change => Assert.Equal(change.Expected, change.Desired));
        if (count >= SqlProcurementFieldBatch.BulkThreshold)
        {
            using var staged = SqlProcurementFieldBatch.CreateBulkInput(command.Intent, rows, SqlProcurementField.Supplier, out var changed);
            Assert.Equal(count, staged.Rows.Count);
            Assert.Equal(count, changed);
            Assert.Equal(rows[^1].PositionId, staged.Rows[^1]["position_id"]);
            Assert.Equal(rows[^1].Companion!.Value, staged.Rows[^1]["as_"]);
        }
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(change =>
                new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        var preparedUndo = SqlWriteExecutor.Prepare(undo.Intent, undo);
        Assert.True(preparedUndo.DomainScope.IsFinancialSelection);
        Assert.Equal(group, undo.Intent.AtomicGroupId);
        Assert.Equal(rows.Select(row => row.PositionId), LeafIds(undo));
        Assert.Equal(command.Intent.Changes.Select(change => change.Expected),
            undo.Intent.Changes.Select(change => change.Desired));
    }

    [Fact]
    public void OversizeOrIneligibleTailRejectsTheWholeSelection()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var rows = Enumerable.Range(1, SqlProcurementFieldCommand.MaxOwnedPositions + 1)
            .Select(i => Original(epoch, i, null, "buy")).ToArray();
        SqlProcurementFieldCommand Build(IEnumerable<SqlProcurementFieldOriginal> originals) =>
            SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce, originals, Guid.NewGuid(),
                Guid.NewGuid(), new SqlSupplierChoice(15, "Поставщик", epoch), Guid.NewGuid());
        Assert.Equal(32, SqlProcurementFieldCommand.MaxPositions);
        Assert.Contains("2500", Assert.Throws<SqlWriteDependencyException>(() => Build(rows)).Message);
        Assert.Throws<SqlWriteDependencyException>(() => Build(rows.Take(64).Append(
            Original(epoch, 9999, null, "buy", parent: rows[0].PositionId))));
    }

    [Fact]
    public void LargestLeafProbeBindsEveryIdAsOneTypedParameter()
    {
        var ids = Enumerable.Range(1, SqlProcurementFieldCommand.MaxOwnedPositions).Select(i => 10_000L + i).ToArray();
        using var command = new SqlCommand();
        SqlProcurementFieldCommand.BindSummaryLeafProbe(command, ids);
        Assert.Contains("linked.stage_src=selected.n.value", command.CommandText);
        Assert.Contains("pr.cost_price IS NOT NULL", command.CommandText);
        Assert.Contains("dbo.procurement AS pr WITH (HOLDLOCK)", command.CommandText);
        using var root = new SqlCommand();
        SqlProcurementFieldCommand.BindSummaryLeafProbe(root, [42], requireLeaves: false);
        Assert.DoesNotContain("child.parent_id", root.CommandText);
        Assert.Contains("linked.stage_src", root.CommandText);
        Assert.Contains("pr.cost_price IS NOT NULL", root.CommandText);
        var parameter = Assert.Single(command.Parameters.Cast<SqlParameter>());
        Assert.Equal(SqlDbType.Xml, parameter.SqlDbType);
        Assert.Equal("@positions", parameter.ParameterName);
        var entries = XElement.Parse(Assert.IsType<string>(parameter.Value)).Elements("i");
        Assert.Equal(ids, entries.Select(entry => (long)entry.Attribute("id")!));
        using var invalid = new SqlCommand();
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldCommand.BindSummaryLeafProbe(invalid, ids.Append(99_999).ToArray()));
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldCommand.BindSummaryLeafProbe(invalid, [ids[0], ids[0]]));
        Assert.Empty(invalid.Parameters.Cast<SqlParameter>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MaterialSupplierAckMatchesUnchangedNativeCompanionAndEverySelectedRow(bool grouped)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var rows = grouped ? new[] { Original(epoch, 2, null, "shop", name: "Труба"),
            Original(epoch, 3, 13, "buy", name: "Труба") } : new[] { Original(epoch, 2, null, "shop") };
        var command = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce, rows, Guid.NewGuid(), session,
            new(15, "Новый поставщик", epoch), Guid.NewGuid(), grouped ? [("Труба", "м")] : []);
        SqlWriteReceipt Receipt(SqlProcurementFieldCommand action) => new(action.Intent, action.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var undo = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, Receipt(command)), Guid.NewGuid());
        foreach (var action in new[] { command, undo })
        {
            var receipt = Receipt(action);
            var native = receipt.Changes.ToDictionary(change => change.Target, change => change.After);
            var reads = 0;
            IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> Read() { reads++; return native; }
            Assert.Same(native, action.MatchOwnedMaterialReceipt(1, nonce, epoch, session, receipt, Read));
            Assert.Equal(1, reads);
            var companion = receipt.Changes.First(change => change.Target.Field == "source");
            native[companion.Target] = SqlWriteValue.From("peer");
            Assert.Null(action.MatchOwnedMaterialReceipt(1, nonce, epoch, session, receipt, Read));
            native[companion.Target] = companion.After;
            var supplier = receipt.Changes.Last(change => change.Target.Field == "supplier_id");
            native.Remove(supplier.Target);
            Assert.Null(action.MatchOwnedMaterialReceipt(1, nonce, epoch, session, receipt, Read));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MixedPriorSuppliersAndSourcesHaveOneExactOwnInverse(bool assign)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var group = Guid.NewGuid();
        var rows = new[] { Original(epoch, 2, null, "shop"), Original(epoch, 3, 13, "buy") };
        var selected = assign ? new SqlSupplierChoice(15, "Новый поставщик", epoch) : null;
        SqlProcurementFieldCommand Build(params SqlProcurementFieldOriginal[] input) =>
            SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce, input, operation, session, selected, group);
        var command = Build(rows);
        Assert.Equal(group, command.Intent.AtomicGroupId);
        Assert.Equal(new long[] { 2, 3 }, LeafIds(command));
        Assert.Equal(new[] { "shop", "buy" }, command.Intent.Changes.Where(c => c.Target.Field == "source")
            .Select(c => Assert.IsType<string>(c.Desired.Value)).ToArray());
        Assert.NotEqual(command.Intent.RequestFingerprint, SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            rows, operation, session, selected, group, []).Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Build(rows[0]));
        Assert.Throws<SqlWriteDependencyException>(() => Build(rows[0], Original(epoch, 3, 13, "buy", parent: 50)));
        Assert.Throws<SqlWriteDependencyException>(() => Build(rows[0], Original(epoch, 3, 13, "buy", locked: true)));
        Assert.Throws<SqlWriteDependencyException>(() => Build(rows[0], Original(epoch, 3, 13, "buy", form: "foreign")));
        Assert.Throws<ArgumentException>(() => Build(rows[0], rows[0]));
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var inverse = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Equal(group, inverse.Intent.AtomicGroupId);
        Assert.Equal(new long[] { 2, 3 }, LeafIds(inverse));
        Assert.Equal(new object?[] { null, 13L }, inverse.Intent.Changes.Where(c => c.Target.Field == "supplier_id")
            .Select(c => c.Desired.Value).ToArray());
        Assert.All(inverse.Intent.Changes.Where(c => c.Target.Field == "source"),
            c => Assert.Equal(c.Expected, c.Desired));
    }

    [Fact]
    public void SameSummaryFirstAssignmentBindsNativeRangeAsWellAsRowsAndGuardedInverse()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var operation = Guid.NewGuid();
        var a = new SqlMaterialSupplierAbsence(12, 31, epoch, 8, 4, null, "Труба", "м", false, null, null)
            { OrdinaryRootForm = "kp" };
        var b = a with { PositionId = 32, SystemId = 10, Name = " труба ", Unit = "М" };
        var choice = new SqlSupplierChoice(88, "Завод", epoch);
        var key = (a.Name, a.Unit);
        SqlMaterialSupplierCreateCommand Make(SqlMaterialSupplierAbsence other, SqlSupplierChoice? c, bool folded = true) =>
            SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce, [(a, null), (other, 11L)], c, choice.Name, operation,
                session, sameGroup: folded ? key : null);
        var group = Make(b, choice);
        var explicitSelection = Make(b, choice, false);
        var range = Assert.Single(group.Intent.Expectations.Except(explicitSelection.Intent.Expectations));
        Assert.NotEqual(group.Intent.RequestFingerprint, explicitSelection.Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => Make(b with { Name = "Другая" }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Make(b with { Unit = "кг" }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Make(b with { ParentId = a.PositionId }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Make(b with { Locked = true }, choice));
        Assert.Throws<SqlWriteDependencyException>(() => Make(b, null));
        Assert.Throws<SqlWriteDependencyException>(() => Make(a, choice));
        var proofs = new[] {
            new SqlMaterialSupplierCreateCommand.CreatedProof(101, new DateTime(123456), "user", new(88, choice.Name)),
            new SqlMaterialSupplierCreateCommand.CreatedProof(102, new DateTime(123457), "user", new(88, choice.Name)) };
        var payload = group.EncodeBatchProof(proofs);
        var receipt = new SqlWriteReceipt(group.Intent, group.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            { GeneratedIdentity = payload };
        var undo = group.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Contains(range, undo.Intent.Expectations);
        Assert.Equal(proofs, undo.DecodeBatchProof(payload, new(group.Intent)));
        Assert.Throws<InvalidDataException>(() => undo.DecodeBatchProof(payload, new(explicitSelection.Intent)));
        Assert.Equal(new long[] {31,32}, undo.Intent.Changes.Select(c => c.Target.Id));
        Assert.All(undo.Intent.Changes, change => Assert.Null(change.Desired.Value));
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(false, 2)]
    public void WideGroupedSupplierRetainsBothKeysAndOnlyOwnPurchases(bool materials, int existingCount)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var op = Guid.NewGuid();
        var existing = Enumerable.Range(1, existingCount).Select(i => Original(epoch, i, 13, "buy")).ToArray();
        var vacant = Enumerable.Range(10, 40).Select(i => new SqlMaterialSupplierAbsence(1, i, epoch, 8, 9,
            null, "Труба " + (i % 2 + 1), "м", false, null, null) { OrdinaryRootForm = "kp" }).ToArray();
        (string Name,string Unit)[] keys = [("Труба 1","м"), ("Труба 2","м")];
        var targets = vacant.Select(row => (row, (long?)null)).ToArray();
        var cmd = materials ? SqlMaterialSupplierCreateCommand.CreateBatchByName(nonce, vacant, "Завод", op, session, sameGroups: keys)
            : existingCount == 0 ? SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce, targets, null, "Завод", op, session,
                exactFirstName: true, sameGroups: keys)
            : SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce, existing, targets, null, "Завод", op, session,
                wideMaterials: true, sameGroups: keys);
        _ = SqlWriteExecutor.Prepare(cmd.Intent, cmd);
        var range = Assert.Single(cmd.Intent.Expectations, x => x.Target.Field == "display_group");
        var proofs = vacant.Select(r => new SqlMaterialSupplierCreateCommand.CreatedProof(100+r.PositionId,
            new DateTime(123456+r.PositionId), "operator", new(55,"Завод"))).ToArray();
        var receipt = new SqlWriteReceipt(cmd.Intent, cmd.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            { GeneratedIdentity = cmd.EncodeBatchProof(proofs) };
        var undo = cmd.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        _ = SqlWriteExecutor.Prepare(undo.Intent, undo);
        Assert.Contains(range, undo.Intent.Expectations);
        Assert.Equal(40 + existingCount, undo.Intent.Changes.Count);
        Assert.Equal(proofs, undo.DecodeBatchProof(receipt.GeneratedIdentity!, new(cmd.Intent)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedMaterialSupplierGroups(
            vacant, [keys[0], ("Другая", "м")], existing));
    }

    [Fact]
    public void ExistingGroupedSelectionKeepsGroupOnBothSupplierRoutes()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var rows = Enumerable.Range(1, 40).Select(i => Original(epoch, i, 13, "buy", name: "Труба")).ToArray();
        (string Name,string Unit)[] keys = [("Труба","м")];
        var known = SqlProcurementFieldCommand.AssignOwnedSummarySupplierSelection(nonce, rows,
            Guid.NewGuid(), session, new SqlSupplierChoice(55, "Завод", epoch), Guid.NewGuid(), keys);
        var typed = SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(nonce, rows, "Завод",
            Guid.NewGuid(), session, keys);
        _ = SqlWriteExecutor.Prepare(known.Intent, known);
        _ = SqlWriteExecutor.Prepare(typed.Intent, typed);
        Assert.Contains(Assert.Single(known.Intent.Expectations, x => x.Target.Field == "display_group"), typed.Intent.Expectations);
        Assert.Equal(40, LeafIds(known).Length);
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(
            nonce, rows, "Завод", Guid.NewGuid(), session, [("Другая","м")]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void ExistingNamedSummaryReceiptUsesProtectedNativeIdentityForForwardAndOwnInverse(int count)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var rows=Enumerable.Range(1,count).Select(i=>Original(epoch,i,i%2==0?null:13L,i%2==0?"shop":"buy",name:"Труба")).ToArray();
        var cmd=count==1?SqlMaterialSupplierCreateCommand.ReassignSummaryByName(nonce,rows[0],"Завод",Guid.NewGuid(),session):
            SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(nonce,rows,"Завод",Guid.NewGuid(),session,[("Труба","м")]);
        Assert.True(cmd.IsOwnedSummaryReassignment);
        Assert.Equal(rows.Select(r=>r.PositionId),cmd.SummaryReassignmentPositionIds);
        var proof=new SqlMaterialSupplierCreateCommand.CreatedProof(rows[0].ProcurementId,default,"",new(55,"Завод "));
        SqlWriteReceipt Receipt(SqlMaterialSupplierCreateCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=c.EncodeProof(c.Intent,proof)};
        var applied=Receipt(cmd);var payload=applied.GeneratedIdentity!;
        var now=rows.Select(r=>r.WithConfirmed(SqlWriteValue.From(proof.Supplier.Id),r.Companion,proof.Supplier.Name)).ToArray();
        var forward=Assert.IsAssignableFrom<IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>>(
            cmd.ConfirmedSummaryReassignment(applied,payload,now));
        Assert.Equal(count,forward.Count);
        for(int i=0;i<count;i++) { Assert.Same(rows[i],forward[i].Before);Assert.Same(now[i],forward[i].After); }
        var undo=cmd.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,applied),Guid.NewGuid());
        var reversed=Receipt(undo);
        var inverse=Assert.IsAssignableFrom<IReadOnlyList<(SqlProcurementFieldOriginal Before,SqlProcurementFieldOriginal After)>>(
            undo.ConfirmedSummaryReassignment(reversed,reversed.GeneratedIdentity!,rows));
        for(int i=0;i<count;i++) { Assert.True(inverse[i].Before.SameEvidence(now[i]));Assert.Same(rows[i],inverse[i].After); }
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,reversed),Guid.NewGuid());
        var retried=Receipt(redo);
        Assert.NotNull(redo.ConfirmedSummaryReassignment(retried,retried.GeneratedIdentity!,now));
        Assert.Null(undo.ConfirmedSummaryReassignment(applied,payload,rows));
        Assert.Null(cmd.ConfirmedSummaryReassignment(applied,reversed.GeneratedIdentity!,now));
        Assert.Null(cmd.ConfirmedSummaryReassignment(new(cmd.Intent,applied.Changes),payload,now));
        var wrong=now.ToArray();wrong[0]=wrong[0].WithConfirmed(SqlWriteValue.From(56L),wrong[0].Companion,proof.Supplier.Name);
        Assert.Null(cmd.ConfirmedSummaryReassignment(applied,payload,wrong));
        wrong[0]=now[0].WithConfirmed(now[0].Value,SqlWriteValue.From("peer"),now[0].SupplierName);
        Assert.Null(cmd.ConfirmedSummaryReassignment(applied,payload,wrong));
        wrong[0]=Original(epoch,99,55,"buy",name:"Труба");
        Assert.Null(cmd.ConfirmedSummaryReassignment(applied,payload,wrong));
        Assert.Null(cmd.ConfirmedSummaryReassignment(applied,payload,now.SkipLast(1).ToArray()));
        if(count>1)Assert.Null(cmd.ConfirmedSummaryReassignment(applied,payload,now.Reverse().ToArray()));
        Assert.False(SqlMaterialSupplierCreateCommand.ReassignByName(nonce,rows,"Завод",Guid.NewGuid(),session).IsOwnedSummaryReassignment);
        var vacant=new SqlMaterialSupplierAbsence(1,99,epoch,8,9,null,"Труба","м",false,null,null){OrdinaryRootForm="kp"};
        Assert.False(SqlMaterialSupplierCreateCommand.CreateSummary(nonce,vacant,null,new SqlSupplierChoice(55,"Завод",epoch),"Завод",Guid.NewGuid(),session).IsOwnedSummaryReassignment);
    }

    [Theory]
    [InlineData(0,1)]
    [InlineData(0,3)]
    [InlineData(2,2)]
    public void GeneratedSummaryCreationReceiptBindsEveryVacancyAndMixedFactThroughOwnInverse(int existingCount,int missingCount)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var choice=new SqlSupplierChoice(55,"Завод",epoch);
        var existing=Enumerable.Range(1,existingCount).Select(i=>Original(epoch,i,13,"buy",name:"Труба")).ToArray();
        var missing=Enumerable.Range(10,missingCount).Select(i=>(new SqlMaterialSupplierAbsence(1,i,epoch,8,9,null,"Труба","м",false,null,null)
            {OrdinaryRootForm="kp"},(long?)4)).ToArray();
        var fact=existingCount==0?null:existing.Select((r,i)=>new SqlProcurementFieldCommand.SummaryFactWitness(r.PositionId,r.ProcurementId,i==0?0d:null)).ToArray();
        var cmd=existingCount!=0?SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce,existing,missing,choice,choice.Name,Guid.NewGuid(),session,
            wideMaterials:true,exactFacts:fact):missingCount==1?SqlMaterialSupplierCreateCommand.CreateSummary(nonce,missing[0].Item1,missing[0].Item2,choice,choice.Name,Guid.NewGuid(),session):
            SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,missing,choice,choice.Name,Guid.NewGuid(),session);
        var proofs=missing.Select(x=>new SqlMaterialSupplierCreateCommand.CreatedProof(100+x.Item1.PositionId,new DateTime(123456+x.Item1.PositionId),"operator",new(55,choice.Name))).ToArray();
        SqlWriteReceipt Receipt(SqlMaterialSupplierCreateCommand c,SqlMaterialSupplierCreateCommand.CreatedProof[] generated)=>
            new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                {GeneratedIdentity=existingCount==0 && missingCount==1?c.EncodeProof(c.Intent,generated.Single()):c.EncodeBatchProof(generated)};
        Assert.True(cmd.IsOwnedSummaryCreation);Assert.False(cmd.IsOwnedMaterialCreation);
        var applied=Receipt(cmd,proofs);var payload=applied.GeneratedIdentity!;
        var now=existing.Select(r=>r.WithConfirmed(SqlWriteValue.From(choice.Id),r.Companion,choice.Name)).ToArray();
        var native=Assert.IsType<SqlMaterialSupplierCreateCommand.CreationReadback>(cmd.ConfirmedCreation(applied,payload,now));
        Assert.False(native.Delete);Assert.Equal(missing.Select(x=>x.Item1),native.Created.Select(x=>x.Absence));
        Assert.Equal(missing.Select(x=>x.Item2),native.Created.Select(x=>x.CatalogId));Assert.Equal(proofs,native.Created.Select(x=>x.Proof));
        Assert.Equal(existing, native.Existing.Select(x=>x.Before));Assert.Equal(now,native.Existing.Select(x=>x.After));
        if(existingCount!=0)Assert.Equal(fact!,native.ExistingFacts!);
        var undo=cmd.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,applied),Guid.NewGuid());
        var reversed=Receipt(undo,proofs);
        var deleted=Assert.IsType<SqlMaterialSupplierCreateCommand.CreationReadback>(undo.ConfirmedCreation(reversed,reversed.GeneratedIdentity!,existing));
        Assert.True(deleted.Delete);Assert.Equal(proofs,deleted.Created.Select(x=>x.Proof));
        for(int i=0;i<existingCount;i++) { Assert.True(now[i].SameEvidence(deleted.Existing[i].Before));Assert.Same(existing[i],deleted.Existing[i].After); }
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,reversed),Guid.NewGuid());
        var newProofs=proofs.Select(p=>p with {Id=p.Id+500}).ToArray();var retried=Receipt(redo,newProofs);
        Assert.Equal(newProofs,redo.ConfirmedCreation(retried,retried.GeneratedIdentity!,now)!.Created.Select(x=>x.Proof));
        Assert.Null(cmd.ConfirmedCreation(reversed,reversed.GeneratedIdentity!,now));Assert.Null(cmd.ConfirmedCreation(applied,reversed.GeneratedIdentity!,now));
        Assert.Null(cmd.ConfirmedCreation(new(cmd.Intent,applied.Changes),payload,now));
        if(existingCount!=0) { Assert.Null(cmd.ConfirmedCreation(applied,payload,now.SkipLast(1).ToArray()));var wrong=now.ToArray();wrong[0]=wrong[0].WithConfirmed(SqlWriteValue.From(56L),wrong[0].Companion,choice.Name);Assert.Null(cmd.ConfirmedCreation(applied,payload,wrong)); }
    }

    [Theory]
    [InlineData(1,"ok")]
    [InlineData(1,"undo")]
    [InlineData(62,"ok")]
    [InlineData(63,"budget")]
    [InlineData(1,"raw")]
    [InlineData(1,"missing")]
    [InlineData(1,"extra")]
    [InlineData(1,"terms")]
    [InlineData(1,"peer")]
    [InlineData(1,"silent")]
    [InlineData(1,"receipt")]
    [InlineData(1,"owner")]
    [InlineData(1,"act")]
    public void MixedSupplierPublicationReusesOnlyVerifiedReceiptAndExactAddressedNativeGraph(int missing,string mode)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var rows=new[]{Original(epoch,2,null,"shop"),Original(epoch,3,13,"buy")};
        var absences=Enumerable.Range(4,missing).Select(i=>new SqlMaterialSupplierAbsence(1,i,epoch,8,9,null,
            "Новый "+i,"м",false,null,null){OrdinaryRootForm="kp"}).ToArray();
        var facts=new SqlProcurementFieldCommand.SummaryFactWitness[]{new(2,22,17.25d),new(3,23,null)};
        var choice=new SqlSupplierChoice(55,"Завод",epoch);
        var command=SqlMaterialSupplierCreateCommand.AssignSummaryMixed(nonce,rows,absences.Select(a=>(a,(long?)null)).ToArray(),
            choice,choice.Name,Guid.NewGuid(),session,exactFacts:facts);
        var proofs=absences.Select(a=>new SqlMaterialSupplierCreateCommand.CreatedProof(1000+a.PositionId,default,"",new(choice.Id,choice.Name))).ToArray();
        SqlWriteReceipt Receipt(SqlMaterialSupplierCreateCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=c.EncodeBatchProof(proofs)};
        var own=Receipt(command);
        var post=rows.Select(r=>r.WithConfirmed(SqlWriteValue.From(choice.Id),r.Companion,choice.Name)).ToArray();
        if(mode=="undo")
        {
            command=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
            own=Receipt(command);post=rows;
        }
        var creation=Assert.IsType<SqlMaterialSupplierCreateCommand.CreationReadback>(command.ConfirmedCreation(own,own.GeneratedIdentity!,post));
        Assert.Same(own,creation.VerifiedReceipt);
        Assert.Equal(facts,creation.ExistingFacts);
        object?[] Position(long id,object? name)=>[id,name,"м",8L,null,null,false,2d,Math.BitIncrement(12.5d),9d,null,0d,0d,0d];
        var positions=rows.Select(r=>Position(r.PositionId,r.Identity.Name.Value)).Concat(absences.Select(a=>Position(a.PositionId,a.Name))).ToArray();
        (string[] Names,object?[][] Rows)[] Native()=>
        [
            (["id","name","object_id","kind","stage_of","stage_rest","stage_sum","locked","form","smr_mode","smr_percent","smr_amount",
                "transport_amount","pnr_amount","material_tag_id"],[[1L,"КП",9L,"kp",null,false,null,false,"kp","sum",0d,3d,4d,5d,23L]]),
            (["id","name","contract_id","stage_sys_src","smr_amount"],[[8L,"Система",1L,null,3d]]),
            (["id","name","unit","system_id","stage_src","parent_id","out_of_kp","qty","price","purchase_price","formulas",
                "work_price","work_sell","work_cost"],[..positions.Select(p=>p.ToArray()),Position(9999,"Чужая строка")]),
            (["id","contract_id","signed","smr_amount"],mode=="act"?[[40L,1L,true,3d]]:[]),
            (["id","act_id","position_id","price","qty","work_price"],[]),
            (["id","archived"],[[9L,false]]),
            (["id","key","rules"],[[23L,"kp","{}"]])
        ];
        using var native=ScriptedReader.Of(Native());
        var graph=Assert.IsType<SqlLinkedFinancialGraph.Snapshot>(SqlLinkedFinancialGraph.Read(1,native,null));
        var owner=new SqlSectionIdentity(1,9,epoch,"kp","kp",null,null,null,"",null,null,null,false,true);
        var before=new SqlFinancialGraphOriginal(nonce,owner,graph){EstimateCells=true};
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);var cursor=new SqlWriteFeedCursor(epoch,11,1,7);
        var target=own.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).ToArray();
        var page=new SqlWriteFeedPage(cursor,[new(mode=="peer"?Guid.NewGuid():own.OperationId,session,epoch,own.RequestFingerprint,11,target)],
            silentJournalEntries:mode=="silent");
        var reads=0;
        var result=command.AdvanceOwnMixedSupplierPublication(nonce,before,mode=="owner"?owner with {ObjectId=99}:owner,floor,page,
            mode=="receipt"?Receipt(command):own,session,creation,(expected,ids)=>
            {
                reads++;
                Assert.Same(graph,expected);
                Assert.Equal(positions.Select(p=>(long)p[0]!).Order(),ids.Order());
                Assert.DoesNotContain(9999L,ids);
                var sets=Native();
                if(mode=="raw")sets[2].Rows[0][8]=12.5d;
                if(mode=="terms")sets[0].Rows[0][12]=6d;
                var selected=sets[2].Rows.Where(r=>ids.Contains((long)r[0]!)).ToArray();
                if(mode=="missing")selected=selected.SkipLast(1).ToArray();
                if(mode=="extra")selected=[..selected,Position(9999,"Чужая строка")];
                using var terminal=ScriptedReader.Of([..sets.Where((_,index)=>index!=2),(sets[2].Names,selected)]);
                return SqlLinkedFinancialGraph.DecodeLinkedTerminalCurrent(terminal,expected,ids,default);
            });
        if(mode is "ok" or "undo")Assert.Same(before,result);else Assert.Null(result);
        Assert.Equal(mode is "ok" or "undo" or "raw" or "missing" or "extra" or "terms"?1:0,reads);
    }

    [Fact]
    public void MixedSupplierParentUsesTheExistingVerifiedNativeReceiptBeforeFullGraphFallback()
    {
        var ui=AppResourceSource.ReadSource("EstimateView.ScopedDiscount.cs");
        Assert.Contains("supplierCreationNative is {} creation && structural is not null",ui);
        Assert.Contains("mixedSupplierPage.Cursor.IsSameCompletedCheckpoint(cursor)",ui);
        Assert.Contains("mixedSupplier.AdvanceOwnMixedSupplierPublication(nonce,supplierBefore.Original,supplierIdentity.Owner,",ui);
        Assert.Contains("SqlLinkedFinancialGraph.LinkedTerminalCurrent(conn,tx,graph,ids,ct)",ui);
        Assert.Contains("retainedMixedSupplierFinancial=new(cursor,retained)",ui);
        Assert.Contains("retainedMixedSupplierFinancial ?? ReadScopedFinancialBasisForMarkupPublication",ui);
        var core=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.SummaryMixed.cs");
        Assert.Contains("ReferenceEquals(creation.VerifiedReceipt,own)",core);
        Assert.Contains("return terminalCurrent(graph,ids)?displayed:null",core);
    }

    private static long[] LeafIds(SqlProcurementFieldCommand command) => command.Intent.Expectations
        .Where(e => e.Target.Field == "summary_supplier_leaf").Select(e => e.Target.Id).Order().ToArray();

    internal static SqlProcurementFieldOriginal Original(Guid epoch, long pos, long? supplier, string source,
        long? parent = null, bool locked = false, string form = "kp", string? name = null)
    {
        using var readerData = new DataTable();
        readerData.Columns.Add("epoch", typeof(Guid));
        readerData.Columns.Add("system", typeof(long));
        readerData.Columns.Add("obj", typeof(long));
        readerData.Columns.Add("name", typeof(string));
        readerData.Columns.Add("unit", typeof(string));
        readerData.Columns.Add("catalog", typeof(long));
        readerData.Columns.Add("note", typeof(string));
        readerData.Columns.Add("contract", typeof(string));
        readerData.Columns.Add("systemname", typeof(string));
        readerData.Columns.Add("form", typeof(string));
        readerData.Rows.Add(epoch, 8L, 9L, name ?? "Труба " + pos, "м", 4L, "", "КП", "Система", form);
        using var reader = readerData.CreateDataReader();
        Assert.True(reader.Read());
        var identity = new SqlNoteWriteBaseline(reader, 1, pos, schema32Fixture: true);
        return new(identity, pos + 20, SqlProcurementField.Supplier, SqlWriteValue.From(supplier),
            SqlWriteValue.From(source), supplier is null ? null : "Прежний", nativeParentId: parent,
            materialSupplier: true, documentLocked: locked);
    }

}

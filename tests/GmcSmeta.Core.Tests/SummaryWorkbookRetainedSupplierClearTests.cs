using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryWorkbookRetainedSupplierClearTests
{
    [Fact]
    public void ClearingAnExistingPlanRetainsItsPhysicalProcurementAndExactOwnUndoRedoTouch()
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var row=ScopedSummarySupplierSelectionTests.Original(epoch,2,33,"buy");
        var oldSupplier=new SqlServerSuppliers.Identity(33,row.SupplierName!);
        var retained=new SqlSummaryWorkbookRetainedProcurement(row.PositionId,row.ProcurementId,oldSupplier,
            new DateTime(123456),"before",new string('A',64));
        var b=row.Identity;
        var basis=new SqlMaterialSupplierAbsence(row.ContractId,row.PositionId,epoch,b.SystemId,b.ObjectId,null,
            (string)b.Name.Value!,(string)b.Unit.Value!,false,null,null){OrdinaryRootForm="kp"};
        var oldPose=new SqlEstimateIdentityOriginal.Row(row.PositionId,b.SystemId,null,null,false,
            b.Name,b.Unit,b.CatalogId,SqlWriteValue.From(1d),SqlWriteValue.From(null),SqlWriteValue.From(null),SqlWriteValue.From(null));
        var link=new SqlSummaryWorkbookRetainedLink(retained,basis,oldPose,(long?)b.CatalogId.Value,
            "Named anew","pcs",0L);
        const long renamedCatalog=37;
        var create=SqlMaterialSupplierCreateCommand.ClearSummaryForWorkbook(nonce,row,retained,Guid.NewGuid(),session);
        var forward=create.AsWorkbookPart();
        var linked=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedSupplierPart>(forward);
        Assert.True(linked.MatchesRetainedLink(link,false,4L,retained));
        var change=Assert.Single(forward.Intent.Changes);
        Assert.Equal(oldSupplier.Name,change.Expected.Value);
        Assert.Null(change.Desired.Value);

        var proof=new SqlMaterialSupplierCreateCommand.CreatedProof(row.ProcurementId,new DateTime(123457),"clear",oldSupplier);
        var accepted=Confirm(forward,proof);
        var own=linked.ResolveRetainedProcurement(link,accepted.Receipt!);
        Assert.Equal(retained with {Supplier=null,UpdatedAt=proof.UpdatedAt,UpdatedBy=proof.UpdatedBy},own.Current);
        Assert.Throws<InvalidDataException>(()=>create.EncodeProof(create.Intent,proof with {Supplier=new(55,"Not the old directory")}));

        var inverse=linked.CreateRetainedTransitionInverse(session,accepted,Guid.NewGuid(),link,renamedCatalog);
        var undo=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedSupplierPart>(inverse);
        Assert.True(undo.MatchesRetainedLink(link,true,renamedCatalog,own.Current));
        Assert.False(undo.MatchesRetainedLink(link,true,renamedCatalog,retained));
        Assert.Null(Assert.Single(inverse.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Procurement &&
            e.Target.Field=="supplier_id").Expected.Value);
        Assert.Equal(own,undo.ResolvePriorRetainedProcurement(link,accepted.Receipt!.GeneratedIdentity!));
        var restore=Assert.Single(inverse.Intent.Changes);
        Assert.Null(restore.Expected.Value);
        Assert.Equal(oldSupplier.Name,restore.Desired.Value);
        var restoredTouch=proof with {UpdatedAt=proof.UpdatedAt.AddTicks(1),UpdatedBy="undo"};
        var undone=Confirm(inverse,restoredTouch);
        var restored=undo.ResolveRetainedProcurement(link,undone.Receipt!);
        Assert.Equal(retained with {UpdatedAt=restoredTouch.UpdatedAt,UpdatedBy=restoredTouch.UpdatedBy},restored.Current);
        var redo=undo.CreateRetainedTransitionInverse(session,undone,Guid.NewGuid(),link,renamedCatalog);
        var clearAgain=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedSupplierPart>(redo);
        Assert.True(clearAgain.MatchesRetainedLink(link,false,4L,restored.Current));
        Assert.False(clearAgain.MatchesRetainedLink(link,false,4L,retained));
        Assert.Null(Assert.Single(redo.Intent.Changes).Desired.Value);

        var empty=row.WithConfirmed(SqlWriteValue.From(null),row.Companion);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.ClearSummaryForWorkbook(
            nonce,empty,retained with {Supplier=null},Guid.NewGuid(),session));

        var native=SqlMaterialSupplierCreateCommand.ReassignmentSql(1);
        Assert.Contains("pr.supplier_id IS NULL AND assignment.supplier_before IS NULL",native);
        Assert.Contains("UPDATE pr SET supplier_id=assignment.supplier_after,updated_at=SYSDATETIME(),updated_by=@user",native);
        Assert.DoesNotContain("DELETE",native,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("buy_name=",native,StringComparison.OrdinalIgnoreCase);

        static SqlWriteExecutionResult Confirm(SqlSummaryWorkbookPart part,SqlMaterialSupplierCreateCommand.CreatedProof proof)
        {
            var command=Assert.IsType<SqlMaterialSupplierCreateCommand>(part.NativeAdapter);
            return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(part.Intent,
                part.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=command.EncodeProof(part.Intent,proof)});
        }
    }
}

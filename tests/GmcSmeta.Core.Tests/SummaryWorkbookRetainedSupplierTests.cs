using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryWorkbookRetainedSupplierTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private readonly Guid epoch=Guid.NewGuid(),session=Guid.NewGuid();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OwnRetainedAssignmentUsesExactTouchAndOldPhysicalSupplierInBothDirections(bool known)
    {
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
        var choice=new SqlSupplierChoice(55,"New supply",epoch);
        var forward=SqlMaterialSupplierCreateCommand.ReassignSummaryForWorkbook(Nonce,row,retained,known?choice:null,
            choice.Name,Guid.NewGuid(),session).AsWorkbookPart();
        var linked=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedSupplierPart>(forward);
        Assert.True(linked.MatchesRetainedLink(link,false,4L,retained));
        Assert.False(linked.MatchesRetainedLink(link,false,4L,retained with {UpdatedAt=retained.UpdatedAt!.Value.AddTicks(1)}));
        Assert.False(linked.MatchesRetainedLink(link,false,4L,retained with {NativeDigest=new string('B',64)}));

        const long renamedCatalog=37;
        var native=new SqlServerSuppliers.Identity(choice.Id,choice.Name);
        var proof=new SqlMaterialSupplierCreateCommand.CreatedProof(row.ProcurementId,new DateTime(123457),"forward",native);
        var accepted=Confirm(forward,proof);
        var own=linked.ResolveRetainedProcurement(link,accepted.Receipt!);
        Assert.Equal(retained with {Supplier=native,UpdatedAt=proof.UpdatedAt,UpdatedBy=proof.UpdatedBy},own.Current);
        var inverse=linked.CreateRetainedTransitionInverse(session,accepted,Guid.NewGuid(),link,renamedCatalog);
        var undo=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedSupplierPart>(inverse);
        Assert.True(undo.MatchesRetainedLink(link,true,renamedCatalog,own.Current));
        Assert.False(undo.MatchesRetainedLink(link,true,renamedCatalog+1,own.Current));
        Assert.False(undo.MatchesRetainedLink(link,true,renamedCatalog,retained));
        Assert.Equal(own,undo.ResolvePriorRetainedProcurement(link,accepted.Receipt!.GeneratedIdentity!));
        Assert.Equal("Named anew",Original(inverse,"name",SqlWriteEntity.Position));
        Assert.Equal(renamedCatalog,Original(inverse,"catalog_id",SqlWriteEntity.Position));
        Assert.Equal(55L,Original(inverse,"supplier_id",SqlWriteEntity.Procurement));
        Assert.Equal(33L,Original(inverse,"summary_retained_original_supplier",SqlWriteEntity.Position));

        var wrong=Confirm(forward,proof with {Id=row.ProcurementId+1});
        Assert.Throws<InvalidDataException>(()=>linked.ResolveRetainedProcurement(link,wrong.Receipt!));
        var noTouch=Confirm(forward,proof with {UpdatedAt=default});
        Assert.Throws<InvalidDataException>(()=>linked.ResolveRetainedProcurement(link,noTouch.Receipt!));

        // Undo restores supplier 33 in the existing row but owns a NEW touch;
        // it must not pretend the original pre-import timestamp survived.
        var newTouch=proof with {UpdatedAt=proof.UpdatedAt.AddTicks(1),UpdatedBy="undo"};
        var undone=Confirm(inverse,newTouch);
        var afterUndo=undo.ResolveRetainedProcurement(link,undone.Receipt!);
        Assert.Equal(retained with {UpdatedAt=newTouch.UpdatedAt,UpdatedBy=newTouch.UpdatedBy},afterUndo.Current);
        var redo=undo.CreateRetainedTransitionInverse(session,undone,Guid.NewGuid(),link,renamedCatalog);
        var redoLinked=Assert.IsAssignableFrom<ISqlSummaryWorkbookRetainedSupplierPart>(redo);
        Assert.True(redoLinked.MatchesRetainedLink(link,false,4L,afterUndo.Current));
        Assert.False(redoLinked.MatchesRetainedLink(link,false,4L,retained));
        Assert.Equal(afterUndo,redoLinked.ResolvePriorRetainedProcurement(link,undone.Receipt!.GeneratedIdentity!));
        Assert.Equal(oldPose.Name.Value,Original(redo,"name",SqlWriteEntity.Position));
        Assert.Equal(4L,Original(redo,"catalog_id",SqlWriteEntity.Position));
        Assert.Equal(33L,Original(redo,"supplier_id",SqlWriteEntity.Procurement));

        object? Original(SqlSummaryWorkbookPart part,string field,SqlWriteEntity entity) =>
            Assert.Single(part.Intent.Expectations,e=>e.Target.Entity==entity && e.Target.Field==field &&
                e.Target.Id==(entity==SqlWriteEntity.Position?row.PositionId:row.ProcurementId)).Expected.Value;
    }

    private static SqlWriteExecutionResult Confirm(SqlSummaryWorkbookPart part,SqlMaterialSupplierCreateCommand.CreatedProof proof)
    {
        var command=Assert.IsType<SqlMaterialSupplierCreateCommand>(part.NativeAdapter);
        return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(part.Intent,
            part.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
        {GeneratedIdentity=command.EncodeProof(part.Intent,proof)});
    }

    [Fact]
    public void NativeReadDistinguishesAbsenceProtectedRowsAndExactRetainedValues()
    {
        var original=Decode("buy","plan",null,"Exact buy name",false,1,100L);
        Assert.NotNull(original);
        Assert.Equal(2L,original.PositionId);
        Assert.Equal(22L,original.ProcurementId);
        Assert.Equal(new SqlServerSuppliers.Identity(33,"Supplier"),original.Supplier);
        var changed=Decode("buy","plan",null,"Different buy name",false,1,100L);
        Assert.NotEqual(original.NativeDigest,changed!.NativeDigest);
        Assert.Null(Decode("buy","plan",null,"Exact",false,0,100L));
        Assert.Throws<SqlWriteDependencyException>(()=>Decode("shop","plan",null,"Exact",false,1,100L));
        Assert.Throws<SqlWriteDependencyException>(()=>Decode("buy","paid",null,"Exact",false,1,100L));
        Assert.Throws<SqlWriteDependencyException>(()=>Decode("buy","plan",0d,"Exact",false,1,100L));
        Assert.Throws<SqlWriteDependencyException>(()=>Decode("buy","plan",null,"Exact",true,1,100L));
        Assert.Throws<SqlWriteDependencyException>(()=>Decode("buy","plan",null,"Exact",false,2,100L));
        Assert.Throws<SqlWriteDependencyException>(()=>Decode("buy","plan",null,"Exact",false,1,long.MaxValue));

        static SqlSummaryWorkbookRetainedProcurement? Decode(string source,string stage,double? fact,string buyName,
            bool protectedMarker,int count,long payload)
        {
            using var table=new DataTable();
            Type[] types=[typeof(string),typeof(string),typeof(string),typeof(string),typeof(DateTime),typeof(DateTime),
                typeof(double),typeof(string),typeof(string),typeof(bool),typeof(string),typeof(string),typeof(long),
                typeof(long),typeof(long),typeof(string),typeof(DateTime),typeof(string),typeof(long),typeof(bool)];
            for(var i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
            for(var i=0;i<count;i++)table.Rows.Add(source,stage,"","",DBNull.Value,DBNull.Value,(object?)fact??DBNull.Value,
                "","",false,"kept note",buyName,2L,22L+i,33L,"Supplier",new DateTime(123456),"writer",payload,protectedMarker);
            using var reader=table.CreateDataReader();
            return SqlMaterialSupplierCreateCommand.DecodeWorkbookRetainedProcurement(reader,2);
        }
    }
}

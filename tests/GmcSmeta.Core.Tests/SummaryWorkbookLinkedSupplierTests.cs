using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryWorkbookLinkedSupplierTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private readonly Guid epoch=Guid.NewGuid(),session=Guid.NewGuid();

    private SqlMaterialSupplierAbsence Original() =>
        new(1,11,epoch,8,9,null,"Original item","m",false,null,null){OrdinaryRootForm="kp"};

    private static SqlWriteExecutionResult Confirm(SqlSummaryWorkbookPart part,SqlMaterialSupplierCreateCommand.CreatedProof proof)
    {
        var native=Assert.IsType<SqlMaterialSupplierCreateCommand>(part.NativeAdapter);
        return new(SqlWriteExecutionState.ConfirmedApplied,new SqlWriteReceipt(part.Intent,
            part.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
        {GeneratedIdentity=native.EncodeProof(part.Intent,proof)});
    }

    [Theory]
    [InlineData(true,true)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(false,false)]
    public void IdentityFirstThenSupplierAndSupplierFirstThenUndoIdentityHaveExactCurrentDependencies(bool known,bool generated)
    {
        var old=Original();
        var link=new SqlSummaryWorkbookSupplierLink(old,4,"Renamed item","pcs",generated?0L:37L);
        const long renamedCatalog=37;
        var choice=new SqlSupplierChoice(55,"Supply",epoch);
        var supplier=SqlMaterialSupplierCreateCommand.CreateSummary(Nonce,old,4,known?choice:null,choice.Name,Guid.NewGuid(),session);
        var forward=supplier.AsWorkbookPart();
        var linked=Assert.IsAssignableFrom<ISqlSummaryWorkbookLinkedSupplierPart>(forward);
        Assert.True(linked.MatchesSupplierLink(link,false,4));
        Assert.False(linked.MatchesSupplierLink(link,false,5));
        Assert.False(linked.MatchesSupplierLink(link with {Before=old with {ObjectId=90}},false,4));

        var proof=new SqlMaterialSupplierCreateCommand.CreatedProof(123,new DateTime(123456),"operator",new(55,choice.Name));
        var accepted=Confirm(forward,proof);
        var own=linked.ResolveCreatedProcurement(accepted.Receipt!);
        Assert.Equal(123,own.ProcurementId);
        Assert.Equal(55,own.SupplierId);
        Assert.Equal(forward.Intent.RequestFingerprint,own.Fingerprint);

        var inverse=linked.CreateTransitionInverse(session,accepted,Guid.NewGuid(),link,renamedCatalog);
        var undo=Assert.IsAssignableFrom<ISqlSummaryWorkbookLinkedSupplierPart>(inverse);
        Assert.True(undo.MatchesSupplierLink(link,true,renamedCatalog));
        Assert.False(undo.MatchesSupplierLink(link,true,renamedCatalog+1));
        Assert.False(undo.MatchesSupplierLink(link with {AfterName="Alien name"},true,renamedCatalog));
        Assert.Equal("Renamed item",Expected(inverse,"name"));
        Assert.Equal("pcs",Expected(inverse,"unit"));
        Assert.Equal(renamedCatalog,Expected(inverse,"catalog_id"));
        Assert.Equal(own,undo.ResolvePriorCreatedProcurement(accepted.Receipt!.GeneratedIdentity!));

        // Another operation's artifact cannot authorize deleting this root,
        // even if its native supplier and procurement number happen to coincide.
        var unrelated=SqlMaterialSupplierCreateCommand.CreateSummary(Nonce,old,4,known?choice:null,choice.Name,Guid.NewGuid(),session).AsWorkbookPart();
        var unrelatedReceipt=Confirm(unrelated,proof);
        Assert.Throws<InvalidDataException>(()=>undo.ResolvePriorCreatedProcurement(unrelatedReceipt.Receipt!.GeneratedIdentity!));
        var undone=Confirm(inverse,proof);
        var deleted=undo.ResolveCreatedProcurement(undone.Receipt!);
        Assert.Equal(own.ProcurementId,deleted.ProcurementId);
        Assert.NotEqual(own.Fingerprint,deleted.Fingerprint);
        Assert.Throws<SqlWriteDependencyException>(()=>undo.CreateTransitionInverse(session,undone,Guid.NewGuid(),link,renamedCatalog+1));
        var redo=undo.CreateTransitionInverse(session,undone,Guid.NewGuid(),link,renamedCatalog);
        var createAgain=Assert.IsAssignableFrom<ISqlSummaryWorkbookLinkedSupplierPart>(redo);
        Assert.True(createAgain.MatchesSupplierLink(link,false,4));
        Assert.Equal("Original item",Expected(redo,"name"));
        Assert.Equal("m",Expected(redo,"unit"));
        Assert.Equal(4L,Expected(redo,"catalog_id"));
        Assert.Equal(deleted,createAgain.ResolvePriorCreatedProcurement(undone.Receipt!.GeneratedIdentity!));

        object? Expected(SqlSummaryWorkbookPart part,string field) => Assert.Single(part.Intent.Expectations,
            e=>e.Target.Entity==SqlWriteEntity.Position && e.Target.Id==old.PositionId && e.Target.Field==field).Expected.Value;
    }

    [Fact]
    public void NativeNewNameAndExactOwnedUntouchedProcurementAreRequiredBeforeDelete()
    {
        var after=Original() with {Name="Renamed item",Unit="pcs"};
        var supplier=new SqlServerSuppliers.Identity(55,"Supply");
        var proof=new SqlMaterialSupplierCreateCommand.CreatedProof(123,new DateTime(123456),"operator",supplier);
        Assert.True(Read(proof,123,"Renamed item","plan",null,proof.UpdatedAt));
        Assert.False(Read(proof,124,"Renamed item","plan",null,proof.UpdatedAt));
        Assert.False(Read(proof,123,"Original item","plan",null,proof.UpdatedAt));
        Assert.False(Read(proof,123,"Renamed item","paid",null,proof.UpdatedAt));
        Assert.False(Read(proof,123,"Renamed item","plan",6.5,proof.UpdatedAt));
        Assert.False(Read(proof,123,"Renamed item","plan",null,proof.UpdatedAt.AddTicks(1)));
        Assert.False(Read(null,123,"Renamed item","plan",null,proof.UpdatedAt));
        Assert.True(Read(null,null,"Renamed item","plan",null,proof.UpdatedAt));

        bool Read(SqlMaterialSupplierCreateCommand.CreatedProof? expected,long? id,string buyName,string stage,double? fact,DateTime touch)
        {
            using var owner=new DataTable();
            Add(owner,
                ("sys",typeof(long)),("obj",typeof(long)),("name",typeof(string)),("unit",typeof(string)),
                ("form",typeof(string)),("supplier",typeof(string)),("extra_bytes",typeof(long)),("extra_json",typeof(string)));
            owner.Rows.Add(after.SystemId,after.ObjectId,after.Name,after.Unit,"kp",supplier.Name,DBNull.Value,DBNull.Value);
            using var row=new DataTable();
            Add(row,
                ("id",typeof(long)),("supplier_id",typeof(long)),("source",typeof(string)),("stage",typeof(string)),
                ("order_ref",typeof(long)),("invoice_ref",typeof(long)),("paid",typeof(DateTime)),("due",typeof(DateTime)),
                ("cost",typeof(double)),("responsible",typeof(long)),("replacement",typeof(long)),("direct",typeof(bool)),
                ("note",typeof(long)),("buy_name",typeof(string)),("updated_at",typeof(DateTime)),("updated_by",typeof(string)));
            if(id.HasValue)row.Rows.Add(id,supplier.Id,"buy",stage,0L,0L,DBNull.Value,DBNull.Value,(object?)fact??DBNull.Value,
                0L,0L,false,0L,buyName,touch,"operator");
            using var reader=new DataTableReader([owner,row]);
            return SqlMaterialSupplierCreateCommand.ReadNativeResults(reader,after,expected,supplier);
        }
        static void Add(DataTable table,params (string Name,Type Type)[] columns)
        {
            foreach(var column in columns)table.Columns.Add(column.Name,column.Type);
        }
    }
}

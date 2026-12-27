using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CompanyFirstMaterialSupplierTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private static SqlMaterialSupplierAbsence Root(Guid epoch, long id, long? company = 12) =>
        new(1, id, epoch, id + 20, 3, null, $"Material {id}", "ea", false, null, null)
        { OrdinaryRootForm = "kp", MaterialCompanyId = company };

    private static void RequireSingleCompanyRoot(SqlMaterialSupplierCreateCommand command, SqlMaterialSupplierAbsence root, object desired)
    {
        var companyTarget = new SqlWriteTarget(SqlWriteEntity.Contract, root.ContractId, "company_id");
        Assert.Equal(root.MaterialCompanyId, Assert.Single(command.Intent.Expectations,
            e => e.Target == companyTarget).Expected.Value);
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            r => r.Key == SqlWriteScopeKey.ForField(companyTarget) && r.Mode == SqlWriteLockMode.Shared);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Entity == SqlWriteEntity.Contract &&
            e.Target.Id == root.ContractId && e.Target.Field == "locked" && Equals(e.Expected.Value, false));
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal(root.PositionId, change.Target.Id);
        Assert.Equal("material_supplier_creation", change.Target.Field);
        Assert.Null(change.Expected.Value);
        Assert.Equal(desired, change.Desired.Value);
    }

    [Fact]
    public void CompanyExplicitBatchBindsOneOwnerToBothGeneratedNativeIdsAndOwnHistory()
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var operation = Guid.NewGuid();
        var a = Root(epoch, 10); var b = Root(epoch, 20);
        var choice = new SqlSupplierChoice(55, "Supply", epoch);
        SqlMaterialSupplierCreateCommand Prepare(params SqlMaterialSupplierAbsence[] rows) =>
            SqlMaterialSupplierCreateCommand.CreateBatch(Nonce, rows, choice, operation, session);
        var command = Prepare(b, a);
        var companyTarget = new SqlWriteTarget(SqlWriteEntity.Contract, 1, "company_id");
        var evidence = Assert.Single(command.Intent.Expectations, e => e.Target == companyTarget);
        Assert.Equal(12L, evidence.Expected.Value);
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            r => r.Key == SqlWriteScopeKey.ForField(companyTarget) && r.Mode == SqlWriteLockMode.Shared);
        Assert.Equal(new long[] { 10, 20 }, command.Intent.Changes.Select(c => c.Target.Id));
        Assert.All(command.Intent.Changes, c =>
        { Assert.Equal("material_supplier_creation", c.Target.Field); Assert.Null(c.Expected.Value); Assert.Equal(55L, c.Desired.Value); });
        Assert.Equal(command.Intent.RequestFingerprint, Prepare(a, b).Intent.RequestFingerprint);
        var other = Prepare(a with { MaterialCompanyId = 13 }, b with { MaterialCompanyId = 13 });
        Assert.NotEqual(command.Intent.RequestFingerprint, other.Intent.RequestFingerprint);
        var supplier = new SqlServerSuppliers.Identity(55, "Supply");
        SqlMaterialSupplierCreateCommand.CreatedProof[] proofs =
            [new(100, new DateTime(123456), "operator", supplier), new(200, new DateTime(123457), "operator", supplier)];
        var payload = command.EncodeBatchProof(proofs);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))) { GeneratedIdentity = payload };
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        foreach (var pair in command.ConfirmedCreation(receipt, payload)!.Created)
            Assert.Equal(12L, pair.Absence.MaterialCompanyId);
        Assert.Throws<InvalidOperationException>(() => other.CreateInverse(session, result, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), result, Guid.NewGuid()));
        Assert.Throws<InvalidDataException>(() => other.DecodeBatchProof(payload, new(other.Intent)));
        var inverse = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.Contains(evidence, inverse.Intent.Expectations);
        Assert.Equal(proofs, inverse.DecodeBatchProof(payload, new(command.Intent)));
        Assert.All(inverse.Intent.Changes, c => { Assert.Equal(55L, c.Expected.Value); Assert.Null(c.Desired.Value); });
    }

    [Fact]
    public void CompanyCreationOwnsExactSingleRootButCannotBorrowMismatchedGroupOrSummaryCapability()
    {
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var op = Guid.NewGuid();
        var a = Root(epoch, 10); var b = Root(epoch, 20); var choice = new SqlSupplierChoice(55, "Supply", epoch);
        void Refuse(params SqlMaterialSupplierAbsence[] rows) => Assert.Throws<SqlWriteDependencyException>(() =>
            SqlMaterialSupplierCreateCommand.CreateBatch(Nonce, rows, choice, op, session));
        Refuse(a, b with { MaterialCompanyId = null });
        Refuse(a, b with { MaterialCompanyId = 13 });
        Refuse(a with { MaterialCompanyId = 0 }, b with { MaterialCompanyId = 0 });
        Refuse(a, b with { Locked = true });
        Refuse(a, b with { LockedBy = "peer" });
        Refuse(a, b with { LockedBy = "" });
        Assert.NotNull(SqlMaterialSupplierCreateCommand.CreateBatch(Nonce,
            [a with { LockedBy = "" }, b with { LockedBy = "" }], choice, op, session));
        Refuse(a, b with { LockedAt = new DateTime(2026, 12, 27) });
        Refuse(a, b with { ParentId = a.PositionId });
        // A1962 admits a single exact company Materials root, including Work;
        // it must retain the native company, state and own-position proof.
        var single = SqlMaterialSupplierCreateCommand.Create(Nonce, a, choice, op, session);
        RequireSingleCompanyRoot(single, a, 55L);
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.Create(Nonce,
            a with { Locked = true }, choice, op, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.Create(Nonce,
            a with { MaterialCompanyId = 0 }, choice, op, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.Create(Nonce,
            a, new SqlSupplierChoice(55, "Supply", Guid.NewGuid()), op, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateComponent(Nonce,
            b with { ParentId = a.PositionId }, choice, op, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateBatch(Nonce,
            [a, b], choice, op, session, (a.Name, a.Unit)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateBatchByName(Nonce,
            [a, b], choice.Name, op, session, (a.Name, a.Unit)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateSummaryBatch(Nonce,
            [(a, null), (b, null)], null, choice.Name, op, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateSummaryBatch(Nonce,
            [(a, null), (b, null)], choice, choice.Name, op, session));
        Assert.NotNull(SqlMaterialSupplierCreateCommand.CreateBatch(Nonce,
            [a with { MaterialCompanyId = null }, b with { MaterialCompanyId = null }], choice, op, session));
    }

    [Fact]
    public void CompanyTypedNameBatchBindsActualDirectoryIdentityAndAllHistoryToTheFrozenOwner()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();
        var a=Root(epoch,10);var b=Root(epoch,20);
        SqlMaterialSupplierCreateCommand Prepare(params SqlMaterialSupplierAbsence[] roots) =>
            SqlMaterialSupplierCreateCommand.CreateBatchByName(Nonce,roots,"  New Supply  ",operation,session);
        var command=Prepare(b,a);
        Assert.True(command.UnresolvedCompanyBatchForward);
        Assert.Equal(command.Intent.RequestFingerprint,Prepare(a,b).Intent.RequestFingerprint);
        Assert.Equal(new long[] {10,20},command.Intent.Changes.Select(c=>c.Target.Id));
        Assert.All(command.Intent.Changes,c=>{Assert.Null(c.Expected.Value);Assert.Equal("New Supply",c.Desired.Value);});
        var companyTarget=new SqlWriteTarget(SqlWriteEntity.Contract,1,"company_id");
        var evidence=Assert.Single(command.Intent.Expectations,e=>e.Target==companyTarget);
        Assert.Equal(12L,evidence.Expected.Value);
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            r=>r.Key==SqlWriteScopeKey.ForField(companyTarget)&&r.Mode==SqlWriteLockMode.Shared);
        // Native collation may reuse an existing exact directory spelling.
        // The protected artifact, rather than a guessed name or ID, owns that result.
        var supplier=new SqlServerSuppliers.Identity(55,"new supply");
        SqlMaterialSupplierCreateCommand.CreatedProof[] proofs=
            [new(100,new DateTime(123456),"operator",supplier),new(200,new DateTime(123457),"operator",supplier)];
        var payload=command.EncodeBatchProof(proofs);
        SqlWriteExecutionResult Confirm(SqlMaterialSupplierCreateCommand c,byte[] native) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) {GeneratedIdentity=native});
        var result=Confirm(command,payload);
        var created=command.ConfirmedCreation(result.Receipt!,payload)!;
        Assert.Equal(proofs,created.Created.Select(x=>x.Proof));
        Assert.All(created.Created,x=>Assert.Equal(12L,x.Absence.MaterialCompanyId));
        Assert.Throws<InvalidDataException>(()=>command.EncodeBatchProof([proofs[0],proofs[1] with { Supplier=new(56,"New Supply") }]));
        var other=Prepare(a with {MaterialCompanyId=13},b with {MaterialCompanyId=13});
        Assert.Throws<InvalidDataException>(()=>other.DecodeBatchProof(payload,new(other.Intent)));
        Assert.Throws<InvalidOperationException>(()=>other.CreateInverse(session,result,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
        var inverse=command.CreateInverse(session,result,Guid.NewGuid());
        Assert.False(inverse.UnresolvedCompanyBatchForward);
        Assert.Contains(evidence,inverse.Intent.Expectations);
        Assert.Equal(proofs,inverse.DecodeBatchProof(payload,new(command.Intent)));
        Assert.All(inverse.Intent.Changes,c=>{Assert.Equal("New Supply",c.Expected.Value);Assert.Null(c.Desired.Value);});
        var undone=Confirm(inverse,inverse.EncodeBatchProof(proofs));
        var redo=inverse.CreateInverse(session,undone,Guid.NewGuid());
        Assert.False(redo.UnresolvedCompanyBatchForward);
        Assert.Contains(evidence,redo.Intent.Expectations);
        Assert.Equal(proofs,redo.DecodeBatchProof(undone.Receipt!.GeneratedIdentity!,new(inverse.Intent)));
        Assert.All(redo.Intent.Changes,c=>{Assert.Null(c.Expected.Value);Assert.Equal("New Supply",c.Desired.Value);});
    }

    [Fact]
    public void CompanyTypedNameBatchRejectsMismatchedOwnerGroupsComponentsAndInvalidName()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();
        var a=Root(epoch,10);var b=Root(epoch,20);
        void Refuse(params SqlMaterialSupplierAbsence[] roots)=>Assert.Throws<SqlWriteDependencyException>(()=>
            SqlMaterialSupplierCreateCommand.CreateBatchByName(Nonce,roots,"New Supply",operation,session));
        Refuse(a);Refuse(a,a);Refuse(a,b with {MaterialCompanyId=null});Refuse(a,b with {MaterialCompanyId=13});
        Refuse(a,b with {ProtocolEpoch=Guid.NewGuid()});Refuse(a,b with {ContractId=2});
        Refuse(a,b with {ParentId=a.PositionId});Refuse(a,b with {Locked=true});Refuse(a,b with {LockedBy=""});
        Assert.Throws<ArgumentException>(()=>SqlMaterialSupplierCreateCommand.CreateBatchByName(Nonce,[a,b],"   ",operation,session));
        Assert.Throws<ArgumentException>(()=>SqlMaterialSupplierCreateCommand.CreateBatchByName(Nonce,[a,b],new string('x',256),operation,session));
        var single = SqlMaterialSupplierCreateCommand.CreateByName(Nonce,a,"New Supply",operation,session);
        RequireSingleCompanyRoot(single, a, "New Supply");
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.CreateByName(Nonce,
            a with { LockedBy = "peer" },"New Supply",operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.CreateByName(Nonce,
            a with { ParentId = b.PositionId },"New Supply",operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.CreateComponentByName(Nonce,
            b with {ParentId=a.PositionId},"New Supply",operation,session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.CreateBatchByName(Nonce,[a,b],"New Supply",operation,session,(a.Name,a.Unit)));
    }

    [Fact]
    public void CompanyNativeReadRequiresExactOwnerCurrentSupplierAndUntouchedOwnProcurement()
    {
        var root = Root(Guid.NewGuid(), 10);
        var supplier = new SqlServerSuppliers.Identity(55, "Supply");
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(123, new DateTime(123456), "operator", supplier);
        var predicate = SqlPlainPositionRead.MaterialSupplierCompanyCreateOwner;
        Assert.Contains("c.company_id>0", predicate);
        Assert.Contains("c.locked=0", predicate);
        Assert.Contains("c.agreement_id IS NULL", predicate);
        Assert.Contains("c.base_contract_id IS NULL", predicate);
        Assert.Contains("c.stage_of IS NULL", predicate);
        Assert.Contains("d.stage_of=c.id OR d.base_contract_id=c.id", predicate);
        Assert.Contains("p.parent_id IS NULL", predicate);
        Assert.Contains("ch.parent_id=p.id OR ch.stage_src=p.id", predicate);
        foreach (var table in new[] { "dbo.agreement_migration_links", "dbo.act_lines", "dbo.shipment_lines", "dbo.movements" })
            Assert.Contains(table, predicate);
        Assert.Contains("AND c.company_id=@company", SqlMaterialSupplierCreateCommand.NativeSql(true, true, company:true));
        Assert.DoesNotContain("@company", SqlMaterialSupplierCreateCommand.NativeSql(true, true));
        Assert.Throws<SqlWriteDependencyException>(()=> SqlMaterialSupplierCreateCommand.NativeSql(true, false, company:true));
        var unresolved=SqlMaterialSupplierCreateCommand.NativeSql(true,false,company:true,unresolvedCompanyPreflight:true);
        Assert.Contains("LEFT JOIN dbo.suppliers",unresolved);
        Assert.Contains("AND c.company_id=@company",unresolved);
        Assert.Contains("UPDLOCK,HOLDLOCK,FORCESEEK",unresolved);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.NativeSql(false,false,company:true,unresolvedCompanyPreflight:true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.NativeSql(true,true,company:true,unresolvedCompanyPreflight:true));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlMaterialSupplierCreateCommand.NativeSql(true,false,company:true,component:true,unresolvedCompanyPreflight:true));
        Assert.True(Read(null,null,12,supplierKnown:false));
        Assert.False(Read(null,null,13,supplierKnown:false));
        Assert.False(Read(null,proof.Id,12,supplierKnown:false));
        Assert.False(Read(proof,proof.Id,12,supplierKnown:false));
        Assert.True(Read(null, null, 12));
        Assert.True(Read(proof, proof.Id, 12));
        Assert.False(Read(null, proof.Id, 12));
        Assert.False(Read(null, null, 13));
        Assert.False(Read(proof, proof.Id, null));
        Assert.False(Read(proof, proof.Id, 13));
        Assert.False(Read(proof, proof.Id + 1, 12));
        Assert.False(Read(proof, proof.Id, 12, touchChanged:true));
        Assert.False(Read(proof, proof.Id, 12, fact:1));
        Assert.False(Read(proof, proof.Id, 12, supplierName:"Renamed"));
        Assert.False(Read(proof, proof.Id, 12, stage:"paid"));
        Assert.False(Read(proof, proof.Id, 12, lockedBy:""));

        bool Read(SqlMaterialSupplierCreateCommand.CreatedProof? expected, long? id, long? company,
            bool touchChanged = false, double? fact = null, string supplierName = "Supply", string stage = "plan", string? lockedBy = null,
            bool supplierKnown = true)
        {
            using var owner = new DataTable();
            Add(owner, ("sys",typeof(long)),("obj",typeof(long)),("name",typeof(string)),("unit",typeof(string)),
                ("form",typeof(string)),("supplier",typeof(string)),("extra_bytes",typeof(long)),("extra_json",typeof(string)),("company",typeof(long)),("locked_by",typeof(string)));
            owner.Rows.Add(root.SystemId,root.ObjectId,root.Name,root.Unit,"kp",supplierKnown?(object)supplierName:DBNull.Value,DBNull.Value,DBNull.Value,(object?)company??DBNull.Value,(object?)lockedBy??DBNull.Value);
            using var row = new DataTable();
            Add(row,("id",typeof(long)),("supplier_id",typeof(long)),("source",typeof(string)),("stage",typeof(string)),
                ("order_ref",typeof(long)),("invoice_ref",typeof(long)),("paid",typeof(DateTime)),("due",typeof(DateTime)),
                ("cost",typeof(double)),("responsible",typeof(long)),("replacement",typeof(long)),("direct",typeof(bool)),
                ("note",typeof(long)),("buy_name",typeof(string)),("updated_at",typeof(DateTime)),("updated_by",typeof(string)));
            if (id.HasValue)row.Rows.Add(id,supplier.Id,"buy",stage,0L,0L,DBNull.Value,DBNull.Value,(object?)fact??DBNull.Value,
                0L,0L,false,0L,root.Name,touchChanged?proof.UpdatedAt.AddTicks(1):proof.UpdatedAt,proof.UpdatedBy);
            using var reader = new DataTableReader([owner,row]);
            return SqlMaterialSupplierCreateCommand.ReadNativeResults(reader,root,expected,supplierKnown?supplier:null);
        }
        static void Add(DataTable table, params (string Name, Type Type)[] columns)
        { foreach (var column in columns)table.Columns.Add(column.Name,column.Type); }
    }
}

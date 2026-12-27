using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class CompanyFirstMaterialSupplierTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private static SqlMaterialSupplierAbsence Root(Guid epoch, long id, long? company = 12) =>
        new(1, id, epoch, id + 20, 3, null, $"Material {id}", "ea", false, null, null)
        { OrdinaryRootForm = "kp", MaterialCompanyId = company };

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
    public void CompanyCreationCannotBorrowOrdinarySingleGroupedNameOrSummaryCapability()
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
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.Create(Nonce, a, choice, op, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateComponent(Nonce,
            b with { ParentId = a.PositionId }, choice, op, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateBatch(Nonce,
            [a, b], choice, op, session, (a.Name, a.Unit)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateBatchByName(Nonce,
            [a, b], choice.Name, op, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateSummaryBatch(Nonce,
            [(a, null), (b, null)], choice, choice.Name, op, session));
        Assert.NotNull(SqlMaterialSupplierCreateCommand.CreateBatch(Nonce,
            [a with { MaterialCompanyId = null }, b with { MaterialCompanyId = null }], choice, op, session));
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
            bool touchChanged = false, double? fact = null, string supplierName = "Supply", string stage = "plan", string? lockedBy = null)
        {
            using var owner = new DataTable();
            Add(owner, ("sys",typeof(long)),("obj",typeof(long)),("name",typeof(string)),("unit",typeof(string)),
                ("form",typeof(string)),("supplier",typeof(string)),("extra_bytes",typeof(long)),("extra_json",typeof(string)),("company",typeof(long)),("locked_by",typeof(string)));
            owner.Rows.Add(root.SystemId,root.ObjectId,root.Name,root.Unit,"kp",supplierName,DBNull.Value,DBNull.Value,(object?)company??DBNull.Value,(object?)lockedBy??DBNull.Value);
            using var row = new DataTable();
            Add(row,("id",typeof(long)),("supplier_id",typeof(long)),("source",typeof(string)),("stage",typeof(string)),
                ("order_ref",typeof(long)),("invoice_ref",typeof(long)),("paid",typeof(DateTime)),("due",typeof(DateTime)),
                ("cost",typeof(double)),("responsible",typeof(long)),("replacement",typeof(long)),("direct",typeof(bool)),
                ("note",typeof(long)),("buy_name",typeof(string)),("updated_at",typeof(DateTime)),("updated_by",typeof(string)));
            if (id.HasValue)row.Rows.Add(id,supplier.Id,"buy",stage,0L,0L,DBNull.Value,DBNull.Value,(object?)fact??DBNull.Value,
                0L,0L,false,0L,root.Name,touchChanged?proof.UpdatedAt.AddTicks(1):proof.UpdatedAt,proof.UpdatedBy);
            using var reader = new DataTableReader([owner,row]);
            return SqlMaterialSupplierCreateCommand.ReadNativeResults(reader,root,expected,supplier);
        }
        static void Add(DataTable table, params (string Name, Type Type)[] columns)
        { foreach (var column in columns)table.Columns.Add(column.Name,column.Type); }
    }
}

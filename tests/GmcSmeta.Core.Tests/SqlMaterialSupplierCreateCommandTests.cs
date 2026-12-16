using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMaterialSupplierCreateCommandTests
{
    private static string Source(string directory, string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", directory, file));
    }

    [Fact]
    public void LegacyAndOwnedUseTheSamePlanProcurementInsert()
    {
        var batch = Source("GmcSmeta.Core/Db", "SqlServerCostOperations.Batch.cs");
        Assert.Contains("MaterialSupplierInsertSql(csv,", batch);
        Assert.Contains("N'buy',N'plan',N'',N'',N'',N'',0,N'',p.name", batch);
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("SqlServerCostOperations.MaterialSupplierInsertSql(", writer);
    }
    [Fact]
    public void OwnedSupplierCreationChecksClassificationAndNativeTouchBeforeUndoAndAfterJournal()
    {
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("EstimateStatistics.IsWorkName(original.Name)", writer);
        Assert.Contains("Area.IsSummary(reader.GetString(7))", writer);
        Assert.Contains("OUTPUT inserted.id,inserted.updated_at,inserted.updated_by", writer);
        Assert.Contains("ReadNative(conn, tx, delete ? prior : null, default, known, requireKeyShape: true)", writer);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("ReadNative(conn, tx, delete ? null : proof, default, proof.Supplier)", writer[journal..]);
        Assert.Contains("reader.GetDateTime(14) == proof.UpdatedAt", writer[journal..]);
        Assert.Contains("Exact(15, proof.UpdatedBy)", writer[journal..]);
    }

    [Fact]
    public void TypedNameFlowsThroughTheSameAtomicAssignmentAndDurableInverse()
    {
        var ui = Source("GmcSmeta.App", "EstimateView.Materials.Supplier.cs");
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateByName", ui);
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("prior?.Supplier ?? selected", writer);
        Assert.Contains("SqlServerSuppliers.ReuseOrCreateScoped(conn, tx", writer);
        Assert.Contains("ReadProtectedProof(conn, tx, new(intent), default) != proof", writer);
    }

    [Fact]
    public void TypedProofPreservesNativeNameAndMayUseTheSameNumericIdAsProcurement()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var basis = new SqlMaterialSupplierAbsence(1, 2, Guid.NewGuid(), 3, 4,
            null, "Фильтр", "шт.", false, null, null) { OrdinaryRootForm = "kp" };
        var session = Guid.NewGuid();
        var command = SqlMaterialSupplierCreateCommand.CreateByName(nonce, basis, "  ёлка  ", Guid.NewGuid(), session);
        Assert.Equal("ёлка", Assert.Single(command.Intent.Changes).Desired.Value);
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(123, new DateTime(123456), "operator",
            new SqlServerSuppliers.Identity(123, "Ёлка 🔧 "));
        var payload = command.EncodeProof(command.Intent, proof);
        Assert.Equal(proof, command.DecodeProof(payload, new(command.Intent)));
        var other = SqlMaterialSupplierCreateCommand.CreateByName(nonce, basis, "Ёлка", Guid.NewGuid(), session);
        Assert.Throws<InvalidDataException>(() => other.DecodeProof(payload, new(other.Intent)));
        var selected = SqlMaterialSupplierCreateCommand.Create(nonce, basis,
            new SqlSupplierChoice(123, proof.Supplier.Name, basis.ProtocolEpoch), Guid.NewGuid(), session);
        var selectedPayload = selected.EncodeProof(selected.Intent, proof);
        Assert.Equal(SqlWriteGeneratedIds.PayloadBytes(1) + 8 + 4 + 128, selectedPayload.Length);
        Assert.Equal(proof, selected.DecodeProof(selectedPayload, new(selected.Intent)));
    }
}

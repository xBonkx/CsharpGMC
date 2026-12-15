namespace GmcSmeta.Core.Tests;

public sealed class ProcurementSupplierBatchAfterImageSourceTests
{
    [Fact]
    public void ChangedOwnedSupplierBatchRechecksImmutableDirectoryAfterBusinessAudit()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var entryStart = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var journalStart = source.IndexOf("internal SqlWriteReceipt ApplyAndRecord(", StringComparison.Ordinal);
        var coreStart = source.IndexOf("private SqlWriteReceipt ApplyCore(", StringComparison.Ordinal);
        Assert.True(entryStart >= 0 && journalStart > entryStart && coreStart > journalStart);
        Assert.Contains("return ApplyCore(connection, transaction, intent);", source[entryStart..journalStart]);
        Assert.Contains("var receipt = ApplyCore(connection, transaction, intent);", source[journalStart..coreStart]);

        // The invoice-only post-journal proof is distinct from the shared supplier DML checks.
        var apply = source[coreStart..];
        var write = apply.IndexOf("SqlProcurementFieldSql.Apply(connection, transaction, intent, originals)", StringComparison.Ordinal);
        var gate = apply.IndexOf("if (materialSupplier)", StringComparison.Ordinal);
        var proof = apply.IndexOf("ReadRequestReceiptValues(connection, transaction, ContractId, default)", StringComparison.Ordinal);
        var exact = apply.IndexOf("!change.After.Equals(value)", StringComparison.Ordinal);
        var ordinary = apply.IndexOf("else if (RequiresOwnedSupplierReadback(Field, FixtureNonce, receipt, supplierChoices.Length))", StringComparison.Ordinal);
        var publish = apply.IndexOf("return receipt;", StringComparison.Ordinal);
        Assert.True(write >= 0 && gate > write && proof > gate && exact > proof && ordinary > exact && publish > ordinary);
        var native = source[source.IndexOf("internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadRequestReceiptValues", StringComparison.Ordinal)..
            source.IndexOf("internal (long ProcurementId, long PositionId)[] ReadbackKeys", StringComparison.Ordinal)];
        Assert.Contains("materialSupplier: materialSupplier", native);
        Assert.Contains("SqlSupplierChoice.RequireCurrent(connection, transaction, supplierChoices)", native);
        Assert.Contains("materialGroup.RequireCurrent(connection, transaction)", native);
        Assert.Contains("!before.SameOwnership(now)", native);
        Assert.Single(apply.Split("SqlSupplierChoice.RequireCurrent(", StringSplitOptions.None).Skip(1));
        Assert.Contains("if(requestProof.Length!=0) SqlSupplierRequestProof.RequireCurrent", apply);
        Assert.DoesNotContain("BeginTransaction", apply);
        Assert.DoesNotContain("Commit(", apply);
        // Only the original and desired supplier IDs in the selected command
        // supply choices. The existing bounded verifier never scans the directory.
        Assert.Contains("if (desiredSupplier is not null) AddChoice(desiredSupplier);", source);
        Assert.Contains("if (supplierAssignment && row.Value.Value is long oldId)", source);
        var directory = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlSupplierChoice.cs"));
        Assert.Contains("choices.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)", directory);
        Assert.Contains("SELECT id,name FROM dbo.suppliers WHERE id IN (", directory);
        Assert.Contains("choice.Name, StringComparison.Ordinal", directory);
    }
}

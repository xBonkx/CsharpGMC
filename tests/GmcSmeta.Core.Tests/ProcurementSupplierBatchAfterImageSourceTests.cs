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
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath)).ReplaceLineEndings("\n");
        var entryStart = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var journalStart = source.IndexOf("internal SqlWriteReceipt ApplyAndRecord(", StringComparison.Ordinal);
        var coreStart = source.IndexOf("private SqlWriteReceipt ApplyCore(", StringComparison.Ordinal);
        Assert.True(entryStart >= 0 && journalStart > entryStart && coreStart > journalStart);
        Assert.Contains("return ApplyCore(connection, transaction, intent);", source[entryStart..journalStart]);
        Assert.Contains("var receipt = ApplyCore(connection, transaction, intent);", source[journalStart..coreStart]);

        // Both normal DML and the standalone provisional-journal path reuse the same supplier proof.
        var terminal = source[journalStart..coreStart];
        Assert.Contains("if (materialSupplier)\n            return ApplyCore(connection, transaction, intent, recordMaterialSupplier: true);", terminal);
        Assert.Contains("internal bool IsMaterialSupplier => materialSupplier;", source);
        var executor = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Db/SqlWriteExecutor.cs"));
        var dispatch = executor.IndexOf("adapter is SqlProcurementFieldCommand { IsMaterialSupplier: true } materialSupplier", StringComparison.Ordinal);
        var generic = executor.IndexOf("receipt = adapter.Apply(conn, tx, intent)", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && generic > dispatch);
        Assert.Contains("SqlWriteJournalResult.Recorded(materialSupplier.ApplyAndRecord(conn, tx, intent))", executor[dispatch..generic]);
        var apply = source[coreStart..];
        var write = apply.IndexOf("SqlProcurementFieldSql.Apply(connection, transaction, intent, originals)", StringComparison.Ordinal);
        var gate = apply.IndexOf("if (materialSupplier)", StringComparison.Ordinal);
        var journal = apply.IndexOf("if (recordMaterialSupplier) SqlWriteReceiptStore.Record(connection, transaction, intent, receipt)", StringComparison.Ordinal);
        var proof = apply.IndexOf("ReadRequestReceiptValues(connection, transaction, ContractId, default)", StringComparison.Ordinal);
        var exact = apply.IndexOf("!change.After.Equals(value)", StringComparison.Ordinal);
        var ordinary = apply.IndexOf("else if (RequiresOwnedSupplierReadback(Field, FixtureNonce, receipt, supplierChoices.Length))", StringComparison.Ordinal);
        var publish = apply.IndexOf("return receipt;", StringComparison.Ordinal);
        Assert.True(write >= 0 && gate > write && journal > gate && proof > journal && exact > proof && ordinary > exact && publish > ordinary);
        Assert.Single(apply.Split("ReadRequestReceiptValues(", StringSplitOptions.None).Skip(1));
        var native = source[source.IndexOf("internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadRequestReceiptValues", StringComparison.Ordinal)..
            source.IndexOf("internal (long ProcurementId, long PositionId)[] ReadbackKeys", StringComparison.Ordinal)];
        Assert.Contains("materialSupplier: materialSupplier || materialInvoiceFact, materialInvoiceFact: materialInvoiceFact", native);
        Assert.Contains("if(!soleDirectoryChoiceRead)SqlSupplierChoice.RequireCurrent(connection, transaction, supplierChoices)", native);
        Assert.Contains("soleDirectoryChoiceRead=materialSupplier && supplierChoices is [var choice]",native);
        Assert.Contains("selected.ProtocolEpoch==choice.ProtocolEpoch",native);
        Assert.Contains("choice.MatchesNative(id,selected.SupplierName)",native);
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
        Assert.Contains("!choice.MatchesNative(SqlInteger.ReadInt64(reader, 0),reader.GetString(1))", directory);
        Assert.Contains("id==Id && string.Equals(name,Name,StringComparison.Ordinal)", directory);
    }
}

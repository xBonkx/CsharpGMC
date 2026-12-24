namespace GmcSmeta.Core.Tests;

public sealed class EstimateScalarReceiptWitnessSourceTests
{
    [Fact]
    public void OrdinaryNumericOnlySnapshotDoesNotRequireOrPublishNoteCapability()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var checkpoint = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedDiscount.cs"));
        Assert.Contains("noteAdapterEnabled: enabled.Contains(SqlSchema32NoteCommand.CommandKind)", checkpoint);
        var source = File.ReadAllText(Path.Combine(app, "EstimateView.ScopedCells.cs"));
        var start = source.IndexOf("if (!noteAdapterEnabled)", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("var materialParentIds", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var numericOnly = source[start..end];
        Assert.Contains("if (noteOnly) return null;", numericOnly);
        Assert.Contains("ReadScopedCellsForIds(conn, tx, nonce, contractId, ordinaryIds,", numericOnly);
        Assert.Contains("document.Locked ? SqlPositionFeedFields.PurchasePrice : SqlPositionFeedFields.FormulaNumeric", numericOnly);
        Assert.Contains("expectedEpoch: expectedEpoch", numericOnly);
        Assert.DoesNotContain("SqlPositionFeedFields.Note", numericOnly);
        Assert.DoesNotContain("includeEstimateFields:", numericOnly);
        Assert.DoesNotContain("includeCostNote:", numericOnly);
        Assert.DoesNotContain("estimateNoteIds:", numericOnly);
    }

    [Fact]
    public void ExpandedReceiptVerifiesNativeAfterValueBeforeReusingTheSubmittedReference()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var projection = File.ReadAllText(Path.Combine(db, "SqlPlainPositionRead.cs"));
        var start = projection.IndexOf("internal static SqlNoteWriteBaseline ReadEstimateScalarOriginal", StringComparison.Ordinal);
        var end = projection.IndexOf("// Full unsigned documents:", start, StringComparison.Ordinal);
        var scalar = projection[start..end];
        var charge = scalar.IndexOf("budget.Charge(reader, 6);", StringComparison.Ordinal);
        var verify = scalar.IndexOf("proof.Witness.Matches(reader, 6, proof.Expected)", StringComparison.Ordinal);
        var reuse = scalar.IndexOf("verifiedValue: receipt?.Expected", StringComparison.Ordinal);
        Assert.True(charge >= 0 && verify > charge && reuse > verify);
        Assert.Contains("SqlSectionIdentity.ReadOwnedRow", scalar);

        var write = File.ReadAllText(Path.Combine(db, "SqlNoteWriteSql.cs"));
        Assert.Contains("original.ContractId, original.PositionId, budget, field, (witness, change.Desired)", write);
        Assert.Contains("SqlPlainPositionRead.SameIdentity(original, actual)", write);
        Assert.Contains("witness.Matches(reader, ordinal, change.Expected)", write);
        Assert.Contains("if (index != originals.Count)", write);
        var baseline = File.ReadAllText(Path.Combine(db, "SqlNoteWriteBaseline.cs"));
        Assert.Contains("verifiedValue ?? Value(reader, valueOrdinal)", baseline);
    }
}

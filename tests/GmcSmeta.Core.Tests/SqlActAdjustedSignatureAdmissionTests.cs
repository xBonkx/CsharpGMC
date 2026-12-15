namespace GmcSmeta.Core.Tests;

public sealed class SqlActAdjustedSignatureAdmissionTests
{
    internal static string Source(string name)
    {
        var path = "src/GmcSmeta.Core/Db/" + name + ".cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, path));
    }

    [Fact]
    public void SignAndUnsignUseSameExactGrossAdjustmentBeforeReceipt()
    {
        var signature = Source("SqlActSignatureCommand");
        Assert.Contains("act.Signed,hasExtras,act.GrossAdjustmentCents,token", signature);
        Assert.Contains("current.GrossAdjustmentCents!=original.GrossAdjustmentCents", signature);
        var dml = signature.IndexOf("SqlServerActs.ApplySignature(", StringComparison.Ordinal);
        Assert.True(dml >= 0);
        var after = signature[dml..];
        Assert.Contains("desired,original.HasExtras,original.GrossAdjustmentCents", after[..after.IndexOf("return new(intent,", StringComparison.Ordinal)]);
    }

    [Fact]
    public void OtherChargeReadersAndDeletionDoNotGainTheNewCapability()
    {
        var charge = Source("SqlActChargeCommand");
        Assert.Contains("long expectedGrossAdjustmentCents=0", charge);
        Assert.Contains("a.gross_adjustment_cents=@grossAdjustment", charge);
        Assert.Contains("bool allowAdjustedSpecialForms=false", charge);
        Assert.Contains("allowAdjustedSpecialForms && allowSpecialForms && requireUnstaged", charge);
        Assert.Contains("@grossAdjustment=0 OR DATALENGTH(c.form)=0 OR @adjustedSpecialForm=1", charge);
        Assert.Contains("if(original.GrossAdjustmentCents!=0)", Source("SqlActLifecycleCommand"));
    }

    [Fact]
    public void AdjustedSpecialFormUsesStrictHeaderAndExistingDraftEditBeforeReceipt()
    {
        var signature = Source("SqlActSignatureCommand");
        var adjustment = Source("SqlActAdjustmentCommand");
        const string optIn = "expectedGrossAdjustmentCents:grossAdjustmentCents,allowAdjustedSpecialForms:true";
        Assert.Contains(optIn, signature);
        Assert.Contains(optIn, adjustment);
        var write = signature.IndexOf("if(SqlServerActs.ApplySignature(", StringComparison.Ordinal);
        var apply = signature.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var before = signature[apply..write];
        Assert.Contains("admission.ExecuteScalar() is not true", before);
        Assert.Contains("SqlActAdjustmentCommand.FixtureKind", before);
        Assert.Contains("RequireEditableDraft(SqlActAdjustmentCommand.Read(", before);
        var postAudit = signature[write..];
        var draft = postAudit.IndexOf("SqlActAdjustmentCommand.FromProjection(", StringComparison.Ordinal);
        Assert.True(draft > postAudit.IndexOf("after.Identity.SameNative(", StringComparison.Ordinal));
        Assert.Contains("if(!desired && original.RequiresEditableSpecialDraft)", postAudit[..draft]);
        var receipt = postAudit.IndexOf("return new(intent,", StringComparison.Ordinal);
        Assert.True(receipt > draft);
        Assert.Contains("RequireEditableDraft(draft,after.Identity)", postAudit[draft..receipt]);
        Assert.Contains("draft.GrossAdjustmentCents!=original.GrossAdjustmentCents", signature);
        Assert.Contains("draft.Identity.SameNative(expected)", signature);
    }
}

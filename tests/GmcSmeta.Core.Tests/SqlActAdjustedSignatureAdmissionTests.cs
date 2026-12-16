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
    public void ExecutorRecordsAdjustmentBeforeSingleExactNativeProof()
    {
        var executor = Source("SqlWriteExecutor");
        var dispatch = executor.IndexOf("adapter is SqlActAdjustmentCommand adjustment", StringComparison.Ordinal);
        var fallback = executor.IndexOf("var receipt = adapter.Apply(", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && fallback > dispatch);
        Assert.Contains("adjustment.ApplyAndRecord(conn, tx, intent)", executor[dispatch..fallback]);

        var source = Source("SqlActAdjustmentCommand");
        var dml = source.IndexOf("SqlServerActs.ApplySmrBySystem(", StringComparison.Ordinal);
        var journal = source.IndexOf("if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt)", StringComparison.Ordinal);
        var native = source.IndexOf("var persisted=ReadBasis(", StringComparison.Ordinal);
        var published = source.IndexOf("return receipt;", StringComparison.Ordinal);
        Assert.True(dml >= 0 && journal > dml && native > journal && published > native);
        var proof = source[native..published];
        Assert.Contains("RequirePersistedAdjustment(desired,actual)", proof);
        Assert.Contains("RequirePersistedIdentity", proof);
        Assert.Contains("RequirePersistedLines", proof);
        Assert.Contains("RequirePersistedHeader", proof);
        Assert.Contains("RequirePersistedBudget", proof);
        Assert.DoesNotContain("ReadBasis(", source[dml..journal]);
        Assert.Contains("Changes(act,n,desired,", source[dml..journal]);
    }

    [Fact]
    public void ExecutorRecordsSignatureBeforeExactGraphProof()
    {
        var executor = Source("SqlWriteExecutor");
        var dispatch = executor.IndexOf("adapter is SqlActSignatureCommand signature", StringComparison.Ordinal);
        Assert.True(dispatch >= 0);
        var fallback = executor.IndexOf("var receipt = adapter.Apply(", dispatch, StringComparison.Ordinal);
        Assert.True(fallback > dispatch);
        Assert.Contains("signature.ApplyAndRecord(conn, tx, intent)", executor[dispatch..fallback]);

        var source = Source("SqlActSignatureCommand");
        var dml = source.IndexOf("SqlServerActs.ApplySignature(", StringComparison.Ordinal);
        Assert.True(dml >= 0);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)", dml, StringComparison.Ordinal);
        var native = source.IndexOf("var after=ReadHeader(", dml, StringComparison.Ordinal);
        var reviewed = source.IndexOf("ReviewedContentDigest(afterDetails,afterSheet)", dml, StringComparison.Ordinal);
        var settings = source.IndexOf("!=financialSettings", dml, StringComparison.Ordinal);
        var published = source.IndexOf("return receipt;", dml, StringComparison.Ordinal);
        Assert.True(journal > dml && native > journal && reviewed > native &&
            settings > reviewed && published > settings);
    }

    [Fact]
    public void SignatureBindsExactFinancialSettingsFromReviewedSnapshotBeforeDml()
    {
        var signature = Source("SqlActSignatureCommand");
        var charge = Source("SqlActChargeCommand");
        var captureStart = signature.IndexOf("internal static Original FromProjection(", StringComparison.Ordinal);
        var capture = signature.IndexOf("var header=ReadHeader(conn,tx,contractId,actId,", captureStart, StringComparison.Ordinal);
        var captureEnd = signature.IndexOf("private static SqlActChargeOriginal ReadHeader(", StringComparison.Ordinal);
        Assert.True(captureStart >= 0 && captureEnd > captureStart && capture > captureStart && capture < captureEnd);
        Assert.Contains("captureSignatureFinancialSettings:true).Single()", signature[captureEnd..]);
        Assert.Contains("c.vat_rate,a.rows_exact", charge);
        Assert.Contains("? SqlActSignatureCommand.ReadNativeFinancialSettingsValues(reader,financial+6+unselected.Length+3) : null;", charge);
        Assert.Contains("result[i].NativeLineCount,result[i].SignatureFinancialSettings", charge);
        Assert.Contains("SqlWriteValue.From(Digest(new { original.Digest,settings.VatRateBits,settings.RowsExact }))", signature);
        var before = signature.IndexOf("var financialSettings=ReadNativeFinancialSettings(conn,tx,h.Identity.ContractId,h.ActId);", StringComparison.Ordinal);
        var compare = signature.IndexOf("financialSettings!=reviewedSettings", StringComparison.Ordinal);
        var dml = signature.IndexOf("SqlServerActs.ApplySignature(", StringComparison.Ordinal);
        Assert.True(before >= 0 && compare > before && dml > compare);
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
        Assert.Contains("desired,original.HasExtras,original.GrossAdjustmentCents", after[..after.IndexOf("return receipt;", StringComparison.Ordinal)]);
    }

    [Fact]
    public void OtherChargeReadersAndDeletionDoNotGainTheNewCapability()
    {
        var charge = Source("SqlActChargeCommand");
        Assert.Contains("long expectedGrossAdjustmentCents=0", charge);
        Assert.Contains("a.gross_adjustment_cents=@grossAdjustment", charge);
        Assert.Contains("bool allowAdjustedSpecialForms=false", charge);
        // The metadata-only extra reader independently opts into gross
        // support. Other callers must retain their original stage boundary.
        Assert.Contains("allowAdjustedSpecialForms && allowSpecialForms;", charge);
        Assert.Contains("requireUnstaged:expectedGrossAdjustmentCents!=0", charge);
        Assert.Contains("requireUnstaged:grossAdjustment!=0", charge);
        Assert.Equal(2, charge.Split("requireUnstaged:fullRestGraph is null ? grossAdjustment!=0 : !fullRestGraph.AllowChildStage",
            StringSplitOptions.None).Length-1);
        var quantity=Source("SqlActQuantityCommand");
        Assert.Contains("bool allowChildStage=false", quantity);
        Assert.Contains("(allowExtraFinancialMetadata || tryExtraFinancialMetadata || allowChildStage) && !fullFormulaScope", quantity);
        Assert.Contains("(allowExtraFinancialMetadata || allowChildStage) && graph.FixedExtras.Count==0", quantity);
        Assert.Contains("requireUnstaged:!childStage,allowExtras:true,captureUnselected:captureUnselectedCharges", quantity);
        Assert.Contains("requireUnstaged:!original.AllowChildStage,currentInTransaction:current.Header", quantity);
        Assert.Contains("requireUnstaged:true,expectedSigned:signed", Source("SqlActSignatureCommand"));
        Assert.Contains("requireUnstaged:true,captureUnselected:true,allowSpecialForms:true", Source("SqlActAdjustmentCommand"));
        Assert.Contains("@grossAdjustment=0 OR DATALENGTH(c.form)=0 OR @adjustedSpecialForm=1", charge);
        Assert.Contains("else if(identity.Form.Length!=0 || original.GrossAdjustmentCents!=0)", Source("SqlActLifecycleCommand"));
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
        var receipt = postAudit.IndexOf("return receipt;", StringComparison.Ordinal);
        Assert.True(receipt > draft);
        Assert.Contains("RequireEditableDraft(draft,after.Identity)", postAudit[draft..receipt]);
        Assert.Contains("draft.GrossAdjustmentCents!=original.GrossAdjustmentCents", signature);
        Assert.Contains("draft.Identity.SameNative(expected)", signature);
    }
}

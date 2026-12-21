namespace GmcSmeta.Core.Tests;

public sealed class ProcurementOwnedSheetInvoiceAfterImageSourceTests
{
    [Fact]
    public void EveryForwardFillChecksReadyNativeCollateralWithoutImposingForwardParityOnUndo()
    {
        const string relativePath="src/GmcSmeta.Core/Db/SqlServerProcurement.SheetInvoiceWrite.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relativePath))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relativePath));
        // Preparation, transaction replan, and pre-DML native proof only.
        // On inverse the target may now legitimately hold a different value.
        Assert.Contains("requiredLegacyFillParity:prepared.WrittenIds",source);
        Assert.Contains("requiredLegacyFillParity:WrittenIds)",source);
        Assert.Contains("requiredLegacyFillParity:displayed is not null ? WrittenIds : null",source);
        Assert.Contains("return new(FixtureNonce,null,inverse,Intent.RequestFingerprint)",source);
    }

    [Fact]
    public void InvoiceApplyReusesPostJournalReadForNativeDependenciesBeforeCommit()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerProcurement.SheetInvoiceWrite.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var applyAt = source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        var end = source.IndexOf("private SqlWriteExecutionResult ConfirmInner(", StringComparison.Ordinal);
        Assert.True(applyAt >= 0 && end > applyAt);
        var apply = source[applyAt..end];
        var nestedWrite = apply.IndexOf("writer.Apply(conn,tx,writer.Intent)", StringComparison.Ordinal);
        var native = apply.IndexOf("ReadSheetWriteOriginals(conn,tx,contractId,ids,Field)", StringComparison.Ordinal);
        var supplierProof = apply.IndexOf("writer.VerifyTerminalOwnedFields(conn,tx);", StringComparison.Ordinal);
        var exact = apply.IndexOf("MatchesInvoiceAfterImage(writer.Intent,", StringComparison.Ordinal);
        var journal = apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,Intent,receipt)", StringComparison.Ordinal);
        var receipt = apply.IndexOf("return receipt;", StringComparison.Ordinal);
        Assert.True(nestedWrite >= 0 && journal > nestedWrite && native > journal && exact > native && receipt > exact);
        Assert.True(supplierProof > journal && supplierProof < receipt);
        Assert.Single(apply.Split("ReadSheetWriteOriginals(", StringSplitOptions.None).Skip(1));
        Assert.Contains("row.Dependencies().Append", apply);
        Assert.Contains("row.ProtocolEpoch!=Intent.ProtocolEpoch", apply);
        Assert.Contains("preserveOthersOnly:true,invoiceWrites:ids", apply);
        Assert.Equal(2,apply.Split("ReadOwnedSheetNativeProof(conn,tx,contractId,reviewedIds,token",StringSplitOptions.None).Length-1);
        Assert.Contains("ReadSheetWriteOriginals(conn,tx,contractId,ids,Field)",apply);
        Assert.DoesNotContain("Execute", apply);
        Assert.DoesNotContain("Commit(", apply);
    }

    [Fact]
    public void NativeSheetProofIncludesExactOptionalSupplierNameInBothModes()
    {
        const string relativePath = "src/GmcSmeta.Core/Db/SqlServerProcurement.SheetImport.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relativePath))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relativePath));
        var first = source.IndexOf("private static string ReadOwnedSheetNativeProof(", StringComparison.Ordinal);
        var last = source.IndexOf("public static SheetPreview PreviewSheet(", StringComparison.Ordinal);
        Assert.True(first >= 0 && last > first);
        var proof = source[first..last];
        var supplier = proof.IndexOf("sup.name AS supplier_name", StringComparison.Ordinal);
        var nullableJoin = proof.IndexOf("LEFT JOIN dbo.suppliers sup ON sup.id=pr.supplier_id", StringComparison.Ordinal);
        var json = proof.IndexOf("FOR JSON PATH, INCLUDE_NULL_VALUES", StringComparison.Ordinal);
        Assert.True(supplier >= 0 && nullableJoin > supplier && json > nullableJoin);
        Assert.DoesNotContain("ISNULL(sup.name", proof);
        Assert.DoesNotContain("COALESCE(sup.name", proof);
        Assert.Contains("!invoiceWrites.IsSubsetOf(ids)",proof);
        Assert.Contains("invoiceWrites.Count!=ids.Count",proof);
        Assert.Contains("CASE WHEN p.id IN (",proof);
        Assert.Contains("invoice=Mask(pairedInvoiceWrites)+\"invoice_ref END AS invoice_ref\"",proof);
        Assert.Contains("invoiceWrites!.Concat(pairedInvoiceWrites).ToHashSet()",proof);
        Assert.Contains("var mask=Mask(metadataIds)",proof);
        Assert.Contains("invoice_ref END AS invoice_ref",proof);
        Assert.Contains("order_ref END AS order_ref",proof);
        Assert.Contains("stage=mask+\"stage END AS stage\"",proof);
        Assert.Contains("source=mask+\"source END AS source\"",proof);
        Assert.Contains("supplier_id END AS supplier_id,CASE WHEN p.id IN (",proof);
        Assert.Contains("THEN NULL ELSE sup.name END AS supplier_name",proof);
        Assert.Contains("THEN NULL ELSE CONVERT(binary(8),pr.cost_price) END AS cost_price",proof);
        Assert.Contains("CAST(NULL AS binary(8)) AS cost_price",proof);
        Assert.Contains("CONVERT(binary(8),p.purchase_price) AS purchase_price",proof);
        Assert.Contains("due_date END AS due_date",proof);
        Assert.Contains("else if(field==SqlProcurementField.DueDate) due=mask",proof);
        Assert.Contains("ELSE CONVERT(varbinary(max),pr.note) END AS note_native",proof);
        Assert.Contains("ELSE CONVERT(varbinary(max),pr.replacement) END AS replacement_native",proof);
        Assert.Contains("CAST(NULL AS varbinary(max)) AS replacement_native",proof);
        Assert.Contains("proof.cost_price IS NOT NULL OR p.purchase_price IS NULL",proof);
        Assert.Contains("proof.stage IS NOT NULL AND proof.order_ref IS NOT NULL AND proof.invoice_ref IS NOT NULL",proof);
        Assert.Contains("updated_at END AS updated_at",proof);
        Assert.Contains("updated_by END AS updated_by",proof);
    }
}

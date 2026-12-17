namespace GmcSmeta.Core.Tests;

public sealed class ProcurementOwnedSheetPreviewSourceTests
{
    [Fact]
    public void OwnedEntryConfirmsOneJournalCommandAndNeverCallsLegacySheetWriter()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementPane.SheetImport.cs")))
            root=root.Parent;
        Assert.NotNull(root);
        var app=Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var source=File.ReadAllText(Path.Combine(app,"ProcurementPane.SheetImport.cs"));
        var route=source.IndexOf("await PreviewOwnedProcurementSheetAsync(nonce);",StringComparison.Ordinal);
        Assert.True(route>=0 && route<source.IndexOf("TryBeginOperation()",StringComparison.Ordinal));
        var ownedStart=source.IndexOf("private async Task PreviewOwnedProcurementSheetAsync",StringComparison.Ordinal);
        var ownedEnd=source.IndexOf("private static string? PickSheet",ownedStart,StringComparison.Ordinal);
        var preview=source[ownedStart..ownedEnd];
        Assert.Contains("PreviewOwnedSheetAsync(",preview);
        Assert.Contains("IsCompletedContinuationOf(observed)",preview);
        Assert.Contains("visit == _controlExportVisibilityGeneration",preview);
        Assert.DoesNotContain("ApplySheet(",preview);
        Assert.DoesNotContain("BeginWrite(",preview);
        Assert.Contains("PrepareOwnedSheetInvoicesAsync(",preview);
        Assert.Contains("ConfirmOwnedInvoiceApply(sheet, preview, command.Field) || !IsCurrent()",preview);
        Assert.Contains("Text=FormatOwnedInvoiceReview(preview, field)",preview);
        Assert.Contains("VerticalScrollBarVisibility=ScrollBarVisibility.Auto",preview);
        Assert.Contains("ModalFormKeyboard.Configure(dialog,cancel,cancel,review,apply)",preview);
        Assert.Contains("SubmitScopedBuyPrepared(SqlWriteExecutor.Prepare(command.Intent, command), basis)",preview);
        Assert.DoesNotContain("ExecutePrepared(",preview);
        Assert.Contains("Предпросмотр импорта контроля из Excel…",File.ReadAllText(Path.Combine(app,"ProcurementPane.Navigation.cs")));
        var sql=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerProcurement.SheetImport.cs"));
        var scopedStart=sql.IndexOf("internal static Task<OwnedSheetPlan> PreviewOwnedSheetAsync",StringComparison.Ordinal);
        var scopedEnd=sql.IndexOf("public static SheetPreview PreviewSheet",scopedStart,StringComparison.Ordinal);
        var ownedSql=sql[scopedStart..scopedEnd];
        Assert.Contains("CaptureSchema32ReadCursor(conn, tx, ct, displayed)",ownedSql);
        Assert.Contains("ownedSnapshot: true",ownedSql);
        Assert.Contains("INCLUDE_NULL_VALUES",ownedSql);
        var blocked=ownedSql.IndexOf("if (decisions.Any(d => d.State == \"BLOCKED\"))",StringComparison.Ordinal);
        Assert.True(blocked>=0 && blocked<ownedSql.IndexOf("var names = decisions.Where",StringComparison.Ordinal));
        var blockedReturn=ownedSql[blocked..ownedSql.IndexOf("var names = decisions.Where",StringComparison.Ordinal)];
        Assert.Contains("Array.AsReadOnly(targets), [], \"\")",blockedReturn);
        Assert.DoesNotContain("ReadOwnedSheetNativeProof(",blockedReturn);
        Assert.Contains("OUTER APPLY (SELECT TOP (2) s.id FROM dbo.suppliers",ownedSql);
        Assert.Contains("found[ordinal].HasValue",ownedSql);
        Assert.Contains("found.Any(id=>id is not >0)",ownedSql);
        Assert.Contains("CONVERT(binary(8),p.purchase_price)",ownedSql);
        Assert.Contains("CONVERT(binary(8),pr.cost_price)",ownedSql);
        Assert.Contains("field:SqlProcurementField.Replacement",ownedSql);
        Assert.Contains("CONVERT(varbinary(max),pr.replacement) AS replacement_native",ownedSql);
        Assert.Contains("ELSE CONVERT(varbinary(max),pr.replacement) END AS replacement_native",ownedSql);
        Assert.Contains("proof.replacement IS NOT NULL AND proof.note IS NOT NULL",ownedSql);
        Assert.DoesNotContain("ExecuteNonQuery(",ownedSql);
        Assert.DoesNotContain("LockRevision(",ownedSql);
    }
}

namespace GmcSmeta.Core.Tests;

public sealed class Ks3FinancialExportSourceTests
{
    [Fact]
    public void FinancialExportUsesCapturedReportAndCancelableSafeSave()
    {
        var report = AppResourceSource.ReadSource("KsGroupReportWindow.xaml.cs").Replace("\r\n", "\n");
        var save = AppResourceSource.ReadSource("ContractDocumentSave.cs").Replace("\r\n", "\n");
        // The separate financial window is retired. The one embedded report
        // exports the exact accepted member/group snapshot with the shared forms.
        Assert.Contains("if (_package is not { } p) return;", report);
        Assert.Contains("stream => SaveWorkbook(stream, () => KsCustomerForms.Create(p)), p);", report);
        Assert.Contains("using var workbook = create();", report);
        Assert.Contains("if (workbook.Worksheets.Count == 0)", report);
        Assert.Contains("workbook.SaveAs(stream);", report);
        Assert.Contains("var token = _lifetime.Token;", report);
        Assert.Contains("_lifetime.Cancel();", report);
        Assert.Contains("if (_closed || _exportInProgress) return;", report);
        Assert.Contains("printPackage is not null && !ReferenceEquals(package, printPackage)", report);
        Assert.Contains("IsLoaded && IsVisible && ReferenceEquals(package, _package)", report);
        Assert.Contains("if (path is null || !IsCurrent()) return;", report);
        var staged = report.IndexOf("await Task.Run(() => ExportFilePublication.Stage(destination, render), token)", StringComparison.Ordinal);
        var stillCurrent = report.IndexOf("if (!IsCurrent()) return;", staged, StringComparison.Ordinal);
        var proven = report.IndexOf("prepared.PublishIfProvenAsync(IsCurrent,", stillCurrent, StringComparison.Ordinal);
        Assert.True(staged >= 0 && stillCurrent > staged && proven > stillCurrent);
        Assert.Contains("SqlServerKsPrintData.ProveOwnedGroupExportAsync", report);
        Assert.Contains("proved => proved.IsCompletedContinuationOf(_scopedReadFloor!.Invoke())", report);
        Assert.Contains("await Task.Run(prepared.Dispose);", report);
        Assert.DoesNotContain("XlsxExport.Save(this", report);
        Assert.Contains("return ExportFilePublication.Stage(destination, generate);", save);
        var stage = save.IndexOf("return ExportFilePublication.Stage(destination, generate);", StringComparison.Ordinal);
        var guard = save.IndexOf("isCurrent?.Invoke() == false", stage, StringComparison.Ordinal);
        var publish = save.IndexOf("prepared.Publish();", stage, StringComparison.Ordinal);
        Assert.True(stage >= 0 && guard > stage && publish > guard);
        Assert.Contains("await Task.Run(prepared.Dispose)", save);
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();\n                prepared.Publish();", save);
        Assert.Contains("using var check = new XLWorkbook(stream);", save);
        Assert.Contains("create, CancellationToken.None", save);
    }
}

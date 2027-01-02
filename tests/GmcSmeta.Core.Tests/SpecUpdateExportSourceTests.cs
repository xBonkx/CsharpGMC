namespace GmcSmeta.Core.Tests;

public sealed class SpecUpdateExportSourceTests
{
    [Fact]
    public void RevisionHistoryUsesSharedPickerBeforePublishingCapturedReport()
    {
        var source = AppResourceSource.ReadSource("EstimateView.SpecUpdate.cs");
        var guard = source.IndexOf("if (exporting || closed) return;", StringComparison.Ordinal);
        var captured = source.IndexOf("var snapshot = revisions.ToArray();", StringComparison.Ordinal);
        var picker = source.IndexOf("ContractDocumentSave.Destination(this, \"Экспорт изменений спецификаций\"", StringComparison.Ordinal);
        var closedGuard = source.IndexOf("if (destination is null || closed) return;", StringComparison.Ordinal);
        var disable = source.IndexOf("export.IsEnabled = false;", StringComparison.Ordinal);
        var publish = source.IndexOf("await Task.Run(() => SpecUpdateExcelReport.Export(destination, snapshot));", StringComparison.Ordinal);
        Assert.True(guard >= 0 && captured > guard && picker > captured && closedGuard > picker && disable > closedGuard && publish > disable);
        Assert.Contains("\"Excel (*.xlsx)|*.xlsx\", \".xlsx\", \"Изменения_спецификации.xlsx\"", source);
        Assert.DoesNotContain("new SaveFileDialog", source);
        Assert.Contains("if (!closed) export.IsEnabled = revisions.Count > 0;", source);

        var common = AppResourceSource.ReadSource("ContractDocumentSave.cs");
        Assert.Contains("IsolatedFileDialogPolicy.Apply(new SaveFileDialog", common);
        Assert.Contains("OverwritePrompt = true", common);
        var report = AppResourceSource.ReadSource("SpecUpdateExcelReport.cs");
        Assert.Contains("!path.EndsWith(\".xlsx\", StringComparison.OrdinalIgnoreCase)", report);
        Assert.Contains("ExportFilePublication.Write(path, stream => workbook.SaveAs(stream));", report);
    }
}

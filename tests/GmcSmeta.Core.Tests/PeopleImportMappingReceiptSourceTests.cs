namespace GmcSmeta.Core.Tests;

public sealed class PeopleImportMappingReceiptSourceTests
{
    [Fact]
    public void ImportRequiresCurrentSuccessfulMappingInsteadOfAnyOldNonemptyPreview()
    {
        var source = AppResourceSource.ReadSource("PeopleImportPreviewWindow.cs");
        Assert.Contains("private ColumnMapping? _reviewedMapping = new(null, null, null, null, null);", source);
        Assert.Contains("new(Column(_fio), Column(_post), Column(_birth), Column(_model), Column(_plate))", source);
        Assert.Contains("text.Length == 0) return null;", source);
        Assert.Contains("column is >= 1 and <= 30", source);
        Assert.Contains("_reviewedMapping is not null && ReadMapping() == _reviewedMapping", source);
        Assert.Contains("catch (ArgumentException) { return false; }", source);
        Assert.Contains("_import.IsEnabled = current && Preview.People.Count + Preview.Cars.Count > 0;", source);
        Assert.Contains("_mappingStatus.Visibility = current ? Visibility.Collapsed : Visibility.Visible;", source);
        Assert.Contains("field.TextChanged += (_, _) => RefreshImportAvailability();", source);
        var click = source[source.IndexOf("_import.Click +=", StringComparison.Ordinal)..
            source.IndexOf("var cancel = new Button", StringComparison.Ordinal)];
        var current = click.IndexOf("if (!PreviewMatchesMapping())", StringComparison.Ordinal);
        var refuse = click.IndexOf("return;", current, StringComparison.Ordinal);
        var content = click.IndexOf("if (Preview.People.Count + Preview.Cars.Count == 0)", refuse, StringComparison.Ordinal);
        var close = click.IndexOf("DialogResult = true;", content, StringComparison.Ordinal);
        Assert.True(current >= 0 && refuse > current && content > refuse && close > content);
        Assert.Contains("IsCancel = true", source);
    }

    [Fact]
    public void RereadInvalidatesPreviousMappingAndPublishesOnlySuccessfullyReadData()
    {
        var source = AppResourceSource.ReadSource("PeopleImportPreviewWindow.cs");
        var reload = source[source.IndexOf("private void ReloadMapping()", StringComparison.Ordinal)..
            source.IndexOf("private void ShowRows()", StringComparison.Ordinal)];
        var invalidate = reload.IndexOf("_reviewedMapping = null;", StringComparison.Ordinal);
        var disabled = reload.IndexOf("RefreshImportAvailability();", invalidate, StringComparison.Ordinal);
        var mapping = reload.IndexOf("var mapping = ReadMapping();", disabled, StringComparison.Ordinal);
        var read = reload.IndexOf("PeopleDocuments.ReadImport(_file, mapping.Fio, mapping.Post,", mapping, StringComparison.Ordinal);
        var publish = reload.IndexOf("Preview = next;", read, StringComparison.Ordinal);
        var show = reload.IndexOf("ShowRows();", publish, StringComparison.Ordinal);
        var reviewed = reload.IndexOf("_reviewedMapping = mapping;", show, StringComparison.Ordinal);
        var ready = reload.IndexOf("RefreshImportAvailability();", reviewed, StringComparison.Ordinal);
        var failure = reload.IndexOf("catch (Exception ex)", ready, StringComparison.Ordinal);
        Assert.True(invalidate >= 0 && disabled > invalidate && mapping > disabled && read > mapping && publish > read &&
            show > publish && reviewed > show && ready > reviewed && failure > ready);
        Assert.DoesNotContain("_reviewedMapping =", reload[failure..]);
        var caller = AppResourceSource.ReadSource("PeopleWindow.xaml.cs");
        Assert.Contains("new PeopleImportPreviewWindow(picker.FileName, detected)", caller);
        Assert.Contains("if (review.ShowDialog() != true) return;", caller);
        Assert.Contains("var preview = review.Preview;", caller);
        Assert.Contains("await MutateAsync(revision => _db.Import(preview, revision))", caller);
    }
}
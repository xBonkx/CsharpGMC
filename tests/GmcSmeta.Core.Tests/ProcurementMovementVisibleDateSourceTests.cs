namespace GmcSmeta.Core.Tests;

public sealed class ProcurementMovementVisibleDateSourceTests
{
    [Fact]
    public void MovementUsesExactVisibleDateAndFreezesItOnlyAfterExistingValidation()
    {
        var source=AppResourceSource.ReadSource("ProcurementMovementDialog.cs");
        Assert.Contains("private DateTime? _acceptedMovementDate;",source);
        Assert.Contains("public DateTime? MovementDate => _acceptedMovementDate ??",source);
        Assert.Contains("KsCreateActDialog.TryParseVisibleDate(_date, out var date) ? date.Date : null",source);
        var accept=source[source.IndexOf("private void Accept(object sender",StringComparison.Ordinal)..];
        var editor=accept.IndexOf("GridEditInteraction.TryCommitEditor(_grid)",StringComparison.Ordinal);
        var date=accept.IndexOf("if (!KsCreateActDialog.TryParseVisibleDate(_date, out var date))",StringComparison.Ordinal);
        var items=accept.IndexOf("Items = _lines.Where",StringComparison.Ordinal);
        var validation=accept.IndexOf("SqlServerProcurement.ValidateMovementBatch(Items, _kind)",StringComparison.Ordinal);
        var accepted=accept.IndexOf("_acceptedMovementDate = date.Date;",StringComparison.Ordinal);
        var close=accept.IndexOf("DialogResult = true;",StringComparison.Ordinal);
        Assert.True(editor>=0 && editor<date && date<items && items<validation && validation<accepted && accepted<close);
        Assert.Contains("return;",accept[date..items]);
        Assert.Contains("ReceiptMode.ScopedSecond or ReceiptMode.ScopedThird",accept[validation..accepted]);
        Assert.Contains("ReceiptMode.ScopedObjectReturn",accept[validation..accepted]);
        Assert.DoesNotContain("_date.SelectedDate",accept);
        var parser=AppResourceSource.ReadSource("KsCreateActDialog.cs");
        Assert.Contains("DateTime.TryParse(picker.Text, picker.Language.GetSpecificCulture(), DateTimeStyles.None, out parsed)",parser);
    }
}

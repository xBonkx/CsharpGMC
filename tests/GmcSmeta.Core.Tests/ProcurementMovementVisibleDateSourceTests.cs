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
    [Fact]
    public void MovementFreezesAllAcceptedDetailsAndClearsCanceledClosing()
    {
        var source=AppResourceSource.ReadSource("ProcurementMovementDialog.cs");
        Assert.Contains("public string Document => _acceptedMovementDetails?.Document ?? _document.Text.Trim();",source);
        Assert.Contains("public string Note => _acceptedMovementDetails?.Note ?? _note.Text.Trim();",source);
        Assert.Contains("public bool DirectToSite => _acceptedMovementDetails?.DirectToSite ?? (_direct.IsChecked == true);",source);
        var accept=source[source.IndexOf("private void Accept(object sender",StringComparison.Ordinal)..];
        var validated=accept.IndexOf("if(_receiptMode==ReceiptMode.ScopedObjectReturn",StringComparison.Ordinal);
        var date=accept.IndexOf("_acceptedMovementDate = date.Date;",StringComparison.Ordinal);
        var fields=accept.IndexOf("_acceptedMovementDetails = (_document.Text.Trim(), _note.Text.Trim(), _direct.IsChecked == true);",StringComparison.Ordinal);
        var close=accept.IndexOf("DialogResult = true;",StringComparison.Ordinal);
        var canceled=accept.IndexOf("if (DialogResult != true)",StringComparison.Ordinal);
        Assert.True(validated>=0 && validated<date && date<fields && fields<close && close<canceled);
        Assert.Contains("return;",accept[validated..date]);
        Assert.Contains("_acceptedMovementDate = null;",accept[canceled..]);
        Assert.Contains("_acceptedMovementDetails = null;",accept[canceled..]);
        Assert.Contains("Items = Array.Empty<SqlServerProcurement.MovementInput>();",accept[canceled..]);
    }
}

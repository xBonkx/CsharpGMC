using GmcSmeta.Core.Db;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementDueMenuTests
{
    [Fact]
    public void SetDateDoesNotSubmitAnUntouchedOrBlankDialog()
    {
        var menu = ScopedStatusMenu();
        var start = menu.IndexOf("MenuAction(menu, \"Ожидаем поставку к…\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = menu.IndexOf("}, \"History\", enabled: hasDue);", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var set = menu[start..end];
        Assert.Contains("dates[0].InputText", set);
        Assert.Contains("dates.All(original => original.InputText == common)", set);
        Assert.Contains("!string.IsNullOrWhiteSpace(prompt.Value)", set);
        Assert.Contains("prompt.Value != initial", set);
        Assert.Contains("Submit(SqlProcurementField.DueDate, dates, prompt.Value)", set);
    }

    [Fact]
    public void ClearDateConfirmsAndResubmitsOnlyIfTheExactViewAndSelectionAreStillCurrent()
    {
        var menu = ScopedStatusMenu();
        var start = menu.IndexOf("MenuAction(menu, \"Очистить срок поставки…\"", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var clear = menu[start..];
        var show = clear.IndexOf("MessageBox.Show(owner!", StringComparison.Ordinal);
        var apply = clear.IndexOf("Submit(SqlProcurementField.DueDate, dates, \"\")", StringComparison.Ordinal);
        Assert.True(show >= 0 && apply > show);
        Assert.Contains("if (!IsCurrent(SqlProcurementField.DueDate, dates))", clear[..show]);
        Assert.Contains("MessageBoxResult.No", clear[show..apply]);
        Assert.Contains("== MessageBoxResult.Yes", clear[show..apply]);
        Assert.Contains("visit == _controlExportVisibilityGeneration", menu);
        Assert.Contains("ReferenceEquals(owner, Window.GetWindow(this))", menu);
        Assert.Contains("TryGetScopedBulkField(selection, field, out var current) && originals.SequenceEqual(current)", menu);
        var submit = menu[menu.IndexOf("void Submit(", StringComparison.Ordinal)..start];
        Assert.Contains("if (!IsCurrent(field, originals))", submit);
        Assert.Contains("originals.ToDictionary(o => o.PositionId, _ => input)", submit);
        var app = AppResourceSource.AppDirectory();
        var pane = File.ReadAllText(Path.Combine(app, "ProcurementPane.xaml.cs"));
        var loading = File.ReadAllText(Path.Combine(app, "ProcurementPane.Loading.cs"));
        Assert.Contains("else SuspendBuyReads();", pane);
        Assert.Contains("private void SuspendBuyReads()", loading);
        Assert.Contains("InvalidateBuyReportVisit();", loading);
        var exports = File.ReadAllText(Path.Combine(app, "ProcurementPane.Exports.cs"));
        Assert.Contains("InvalidateBuyReportVisit() => ++_controlExportVisibilityGeneration", exports);
    }

    [Fact]
    public void ExplicitClearTargetsOnlySelectedNativeDatesAndUndoRestoresEachOwnValue()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var d1 = new DateTime(2026, 12, 21);
        var d2 = d1.AddDays(4);
        var first = Original(epoch, 1, d1);
        var sibling = Original(epoch, 2, d2);
        var last = Original(epoch, 3, null);
        var other = Original(epoch, 4, d2);
        var selected = new[] { first, sibling, last };
        var command = SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,
            selected, Guid.NewGuid(), session, selected.ToDictionary(o => o.PositionId, _ => ""), d1, Guid.NewGuid());
        var changes = command.Intent.Changes;
        Assert.Equal(selected.Select(x => x.ProcurementId), changes.Select(x => x.Target.Id));
        Assert.DoesNotContain(changes, c => c.Target.Id == other.ProcurementId);
        Assert.All(changes, c =>
        {
            Assert.Equal("due_date", c.Target.Field);
            Assert.Null(c.Desired.Value);
        });
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.All(changes, c => Assert.Equal(c.Expected, Assert.Single(undo.Intent.Changes, u => u.Target == c.Target).Desired));
    }

    private static string ScopedStatusMenu()
    {
        var app = AppResourceSource.AppDirectory();
        var source = File.ReadAllText(Path.Combine(app, "ProcurementPane.Navigation.cs"));
        return source[source.IndexOf("private bool PopulateScopedBulkStatusMenu(", StringComparison.Ordinal)..
            source.IndexOf("private void ProcurementStatusMenu_Click(", StringComparison.Ordinal)];
    }

    private static SqlProcurementFieldOriginal Original(Guid epoch, long id, DateTime? day)
    {
        var identity = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(identity, value);
        Set(nameof(identity.Schema32Fixture), true);
        Set(nameof(identity.ProtocolEpoch), epoch);
        Set(nameof(identity.PositionId), id);
        Set(nameof(identity.ContractId), 17L);
        Set(nameof(identity.ObjectId), 18L);
        Set(nameof(identity.SystemId), 19L);
        foreach (var column in new[] { nameof(identity.Name), nameof(identity.Unit), nameof(identity.Form), nameof(identity.CatalogId) })
            Set(column, SqlWriteValue.From(null));
        return new(identity, 10_000 + id, SqlProcurementField.DueDate, SqlWriteValue.From(day), null);
    }
}

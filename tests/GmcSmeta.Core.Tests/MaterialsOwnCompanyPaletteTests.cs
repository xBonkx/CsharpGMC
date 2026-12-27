using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialsOwnCompanyPaletteTests
{
    [Fact]
    public void MaterialsPassOnlyExplicitExactRowsToExistingPaletteWriter()
    {
        var source = AppResourceSource.ReadSource("EstimateView.Materials.Palette.cs");
        Assert.Contains("if (rows.Length != ids.Length) return null;", source);
        Assert.Contains("MaterialsColorRectangle(selection) ? selection.Where(row => !row.IsSystemHeader).ToArray() : selection", source);
        Assert.Contains("IsGroup: false, IsSub: false, IsSystemHeader: false,", source);
        Assert.Contains("Source: { ParentId: null, IsAreaSummary: false } source", source);
        Assert.Contains("row.IsWork != source.Work", source);
        Assert.Contains("source.Work && (!native.IsIndependentCompanyRootColor || native.NoteOwner?.CompanyId != _doc.CompanyId)", source);
        Assert.Contains("!ReferenceEquals(source, shown)", source);
        Assert.Contains("remaining.Count == 0 ? (palette, selection, originals) : null", source);
        Assert.Contains("!remaining.Remove(source.Id)", source);
        Assert.Contains("!palette.Originals.TryGetValue(source.Id, out var native)", source);
        Assert.Contains("native.ProtocolEpoch != palette.Cursor.ProtocolEpoch", source);
        Assert.Contains("ContextMenuTarget.MenuScopeCurrent<MaterialsRow>(grid, selected.Rows, null)", source);
        Assert.Contains("SqlSchema32NoteCommand.CreateEstimateColor(nonce, selected.Originals,", source);
        Assert.Contains("ownerBeforeAdmission: OwnerCurrent", source);
    }

    [Theory]
    [InlineData("#FFDDB3")]
    [InlineData("")]
    public void OwnCompanyColorUsesOneAtomicIntentAndRestoresEveryOriginal(string color)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var session = Guid.NewGuid();
        var group = Guid.NewGuid();
        var epoch = Guid.NewGuid();
        var owner = new SqlSectionIdentity(7, 9, epoch, "", "kp", 5, null, null, "", null, "001", null, false, true);
        using var rows = new DataTable();
        foreach (var type in new[] { typeof(Guid), typeof(long), typeof(long), typeof(string), typeof(string),
            typeof(long), typeof(string), typeof(string), typeof(string), typeof(string), typeof(long) })
            rows.Columns.Add(null, type);
        string?[] originals = [null, "", "#D4F0C8"];
        foreach (var position in Enumerable.Range(1, 33))
            rows.Rows.Add(epoch, 10L, 9L, "Воздуховод", "м", DBNull.Value,
                (object?)originals[(position - 1) % originals.Length] ?? DBNull.Value, "КП", "В1", "", DBNull.Value);
        using var reader = rows.CreateDataReader();
        var input = new List<SqlNoteWriteBaseline>();
        while (reader.Read()) input.Add(new(reader, 7, input.Count + 1, schema32Fixture: true,
            field: "cost_color", parentOrdinal: 10, estimateScalarOnly: true, noteOwner: owner));
        var command = SqlSchema32NoteCommand.CreateEstimateColor(nonce, input, Guid.NewGuid(), session, color, group, [], []);
        Assert.True(command.IsEstimateColorSelection);
        Assert.Equal(group, command.Intent.AtomicGroupId);
        Assert.Equal(Enumerable.Range(1, 33).Select(id => (long)id), command.Intent.Changes.Select(x => x.Target.Id));
        Assert.All(command.Intent.Changes, change =>
        {
            Assert.Equal("cost_color", change.Target.Field);
            Assert.Equal(color, change.Desired.Value);
        });
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.Equal(group, undo.Intent.AtomicGroupId);
        Assert.Equal(input.Select(x => x.OriginalNote), undo.Intent.Changes.Select(x => x.Desired));
    }
}

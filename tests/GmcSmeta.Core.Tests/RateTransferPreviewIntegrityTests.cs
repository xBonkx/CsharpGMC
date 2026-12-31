using System.Collections.Immutable;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class RateTransferPreviewIntegrityTests
{
    [Fact]
    public void RowActionsFollowTheSelectedPreviewItemEvenAfterSortingOrFiltering()
    {
        var markup = System.Xml.Linq.XDocument.Parse(AppResourceSource.ReadSource("RateTransferDialog.xaml"));
        var grid = Assert.Single(markup.Descendants().Where(n => n.Name.LocalName == "DataGrid"));
        Assert.Equal("PreviewSelection_Changed", (string?)grid.Attribute("SelectionChanged"));
        var dialog = AppResourceSource.ReadSource("RateTransferDialog.xaml.cs");
        Assert.DoesNotContain("PreviewGrid.SelectedIndex", dialog);
        Assert.Contains("PreviewGrid.SelectedItem as RatePreviewRow", dialog);
    }

    [Fact]
    public void ManualRecipientIsCapturedBeforeModalCloseAndRecheckedBeforePreviewEdit()
    {
        var dialog = AppResourceSource.ReadSource("RateTransferDialog.xaml.cs");
        var choose = dialog.Split("private void ChoosePosition()", 2)[1]
            .Split("private async void Apply_Click(", 2)[0];
        var click = choose.IndexOf("ok.Click += ", StringComparison.Ordinal);
        var selected = choose.IndexOf("if ((choice.SelectedItem as ComboItem)?.Id is not int selectedId) return;", StringComparison.Ordinal);
        var captured = choose.IndexOf("confirmedId = selectedId;", StringComparison.Ordinal);
        var closing = choose.IndexOf("dialog.DialogResult = true;", StringComparison.Ordinal);
        var show = choose.IndexOf("if (dialog.ShowDialog() != true || confirmedId is not int id ||", StringComparison.Ordinal);
        var guard = choose.IndexOf("!OwnerCurrent() || !candidates.Any(r => r.Id == id)) return;", StringComparison.Ordinal);
        var store = choose.IndexOf("_manual[row.Source.Id] = id;", StringComparison.Ordinal);
        Assert.True(click >= 0 && click < selected && selected < captured && captured < closing &&
            closing < show && show < guard && guard < store);
        Assert.DoesNotContain("choice.SelectedItem", choose[show..]);
        Assert.Contains("generation == _previewGeneration && ReferenceEquals(frozen, _data)", choose);
        Assert.Contains("ReferenceEquals(original, _ownedOriginal) && ReferenceEquals(row, SelectedRow())", choose);
        Assert.Contains("original!.HasOwnedOrdinaryRatePair(row.Source.Id, r.Id)", choose);
        Assert.Contains("original.HasOwnedCustomerPriceFormulaPair(row.Source.Id,r.Id)", choose);
        Assert.Contains("_allowZero.Remove(row.Source.Id);", choose);
        Assert.Contains("++_previewGeneration;", choose);
    }

    [Fact]
    public void OwnedReadUsesOneSnapshotForBothEstimatesAndNoGlobalRevision()
    {
        var source = File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(), "..",
            "GmcSmeta.Core", "Db", "SqlServerRateTransfer.cs"));
        Assert.Contains("ReadTransferOwnedAsync(", source);
        Assert.Contains("SqlFeedSnapshot.RunOwnedSchema32Async(", source);
        Assert.Contains("ReadDocument(conn, tx, rules, id, schema, token)", source);
        Assert.Contains("Totals.ReadOneWithRules(conn, id, token, tx, schema)", source);
    }

    [Fact]
    public void OnlyTheTargetRootsAllocatedToNonFixedStagesAreProtected()
    {
        using var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
            ATTACH DATABASE ':memory:' AS dbo;
            CREATE TABLE dbo.positions(id INTEGER PRIMARY KEY, system_id INTEGER, stage_src INTEGER);
            CREATE TABLE dbo.systems(id INTEGER PRIMARY KEY, contract_id INTEGER);
            CREATE TABLE dbo.contracts(id INTEGER PRIMARY KEY, stage_of INTEGER, stage_sum REAL);
            INSERT INTO dbo.contracts VALUES(1,NULL,NULL),(2,1,NULL),(3,1,100),(4,NULL,NULL),(5,4,NULL);
            INSERT INTO dbo.systems VALUES(10,1),(20,2),(30,3),(40,4),(50,5);
            INSERT INTO dbo.positions VALUES(101,10,NULL),(102,10,NULL),(103,10,NULL),(201,20,101),
                (202,20,101),(301,30,102),(401,40,NULL),(501,50,401);
            """;
        cmd.ExecuteNonQuery();
        cmd.CommandText = SqlServerRateTransfer.ProtectedStagePricesSql;
        cmd.Parameters.AddWithValue("@id", 1);
        using var result = cmd.ExecuteReader();
        Assert.True(result.Read());
        Assert.Equal(101, result.GetInt32(0));
        Assert.False(result.Read());
    }

    [Theory]
    [InlineData(true, true, 20)]
    [InlineData(true, false, 10)]
    [InlineData(false, true, 20)]
    [InlineData(false, false, 10)]
    public void PreviouslyBlockedMaterialPriceCannotBecomeApprovedWithoutNewPreview(
        bool changeSource, bool vatTop, int vatRate)
    {
        var row = new RateRow(11, 11, "Клапан", "1", "шт", ["Вентиляция"], "", null, "", null,
            1, [null, null, null, 150m], "");
        var source = new RateDocument(1, "Источник", 1, (false, 20m), 0, [row]);
        var target = new RateDocument(2, "Получатель", 2, (false, 20m), 0,
            [row with { Id = 22, Lineage = 22, Prices = [null, null, null, null] }]);
        var fresh = new TransferData(source, target, ImmutableHashSet<int>.Empty);
        var reviewed = new TransferData(
            changeSource ? source with { Vat = (vatTop, vatRate) } : source,
            !changeSource ? target with { Vat = (vatTop, vatRate) } : target,
            ImmutableHashSet<int>.Empty);

        var oldRow = Assert.Single(RateTransfer.MakePreview(reviewed, [RateFields.Price], false));
        var newRow = Assert.Single(RateTransfer.MakePreview(fresh, [RateFields.Price], false));
        Assert.False(oldRow.HasChanges);
        Assert.True(newRow.HasChanges);
        Assert.NotEqual(reviewed, fresh);
    }
}

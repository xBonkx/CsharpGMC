using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit.Abstractions;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelImportPositionBatchTests(ITestOutputHelper output)
{
    private static string LegacyExtra(ExcelImportPosition position) => ExcelSourceIdentity.Initial(
        JsonSerializer.Serialize(position.Extra), position.Name, position.Quantity);

    [Fact]
    public void StagingPreservesExactProvenanceBytesAndSourceDictionary()
    {
        var section = new ExcelImportSection { Name = "П1" };
        var root = new ExcelImportPosition { Name = "Тип <A> \"𐀀\"", Unit = "шт", Quantity = 12.3400m };
        root.Extra["src"] = "старое имя";
        root.Extra["basis"] = "1";
        root.Extra["excel_imported_qty"] = "old";
        root.Extra["SRC"] = "unrelated";
        root.Extra["имя"] = null!;
        root.Extra["ABC"] = "слэш\\ перенос\t <>&";
        root.Extra["excel_source_name"] = "old";
        var child = new ExcelImportPosition { Name = "Child", Quantity = 0m };
        root.Children.Add(child);
        section.Positions.Add(root);
        using var rows = SqlServerExcelPositionBatch.NewTable();
        var index = 0;
        var before = root.Extra.ToArray();
        SqlServerExcelPositionBatch.AddSectionRows(rows, 42, section, ref index, _ => { }, default);

        Assert.Equal(LegacyExtra(root), rows.Rows[0]["extra_json"]);
        Assert.Equal(LegacyExtra(child), rows.Rows[1]["extra_json"]);
        Assert.Equal(before, root.Extra.ToArray());
        Assert.Empty(child.Extra);
    }

    [Fact]
    public void StageStillRejectsDuplicateKeysAfterJsonReplacement()
    {
        var section = new ExcelImportSection { Name = "П1" };
        var root = new ExcelImportPosition { Name = "Root" };
        root.Extra["\ud800"] = "broken UTF-16";
        root.Extra["\ufffd"] = "replacement";
        section.Positions.Add(root);
        using var rows = SqlServerExcelPositionBatch.NewTable();
        var index = 0;
        var legacyError = Record.Exception(() => LegacyExtra(root));
        Assert.NotNull(legacyError);
        var stageError = Record.Exception(() =>
            SqlServerExcelPositionBatch.AddSectionRows(rows, 42, section, ref index, _ => { }, default));
        Assert.NotNull(stageError);
        Assert.Equal(legacyError.GetType(), stageError.GetType());
        Assert.Empty(rows.Rows);
        Assert.Equal(0, index);
    }

    [Fact]
    public void WideRowStagingAllocatesLessThanLegacyJsonPreparationAlone()
    {
        var section = new ExcelImportSection { Name = "П1" };
        var root = new ExcelImportPosition { Name = "Root", Quantity = 42.12m };
        var kit = new ExcelImportPosition { Name = "Kit", Quantity = 10m };
        root.Children.Add(kit);
        var text = new string('я', 280);
        for (var n = 0; n < 8; n++)
        {
            root.Extra[((char)('A' + n)).ToString()] = text;
            kit.Extra[((char)('A' + n)).ToString()] = text;
        }

        for (var i = 0; i < 32; i++) section.Positions.Add(root);
        using var rows = SqlServerExcelPositionBatch.NewTable();
        var rootExtra = LegacyExtra(root);
        var kitExtra = LegacyExtra(kit);
        long observed = 0;
        int flushes = 0;
        void Stage(DataTable buffer)
        {
            foreach (DataRow row in buffer.Rows)
            {
                var idx = (int)row["idx"];
                Assert.Equal(observed, (long)idx);
                Assert.Equal(idx % 2 == 0 ? (object)DBNull.Value : idx - 1, row["parent_idx"]);
                Assert.Equal(idx % 2 == 0 ? rootExtra : kitExtra, row["extra_json"]);
                observed++;
            }
            flushes++;
        }

        // Warm both staging and JSON conversion before taking thread-local counts.
        var warmup = new ExcelImportSection { Name = section.Name };
        warmup.Positions.Add(root);
        using var warmupRows = SqlServerExcelPositionBatch.NewTable();
        var warmupIndex = 0;
        SqlServerExcelPositionBatch.AddSectionRows(warmupRows, 42, warmup, ref warmupIndex, _ => { }, default);
        var index = 0;
        var start = GC.GetAllocatedBytesForCurrentThread();
        SqlServerExcelPositionBatch.AddSectionRows(rows, 42, section, ref index, Stage, default);
        SqlServerExcelPositionBatch.FlushRows(rows, Stage, default);
        var stagingBytes = GC.GetAllocatedBytesForCurrentThread() - start;

        start = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < section.Positions.Count; i++)
        {
            _ = LegacyExtra(root);
            _ = LegacyExtra(kit);
        }
        var legacyJsonBytes = GC.GetAllocatedBytesForCurrentThread() - start;

        Assert.Equal(64, index);
        Assert.Equal((long)index, observed);
        Assert.Equal(1, flushes);
        var metrics = $"Full staging: {stagingBytes:N0} B, legacy JSON alone: {legacyJsonBytes:N0} B.";
        output.WriteLine(metrics);
        Assert.True(stagingBytes < legacyJsonBytes, metrics);
    }
}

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
        long bufferedTextChars = 0;
        var before = root.Extra.ToArray();
        SqlServerExcelPositionBatch.AddSectionRows(rows, 42, section, ref index, ref bufferedTextChars, _ => { }, default);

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
        long bufferedTextChars = 0;
        var legacyError = Record.Exception(() => LegacyExtra(root));
        Assert.NotNull(legacyError);
        var stageError = Record.Exception(() =>
            SqlServerExcelPositionBatch.AddSectionRows(rows, 42, section, ref index, ref bufferedTextChars, _ => { }, default));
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
        long warmupTextChars = 0;
        SqlServerExcelPositionBatch.AddSectionRows(warmupRows, 42, warmup, ref warmupIndex, ref warmupTextChars, _ => { }, default);
        var index = 0;
        long bufferedTextChars = 0;
        var start = GC.GetAllocatedBytesForCurrentThread();
        SqlServerExcelPositionBatch.AddSectionRows(rows, 42, section, ref index, ref bufferedTextChars, Stage, default);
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

    [Fact]
    public void WideTextFlushPreservesGlobalParentAndSectionAcrossBuffers()
    {
        const int cap = SqlServerExcelPositionBatch.StagingBufferTextChars;
        var first = new ExcelImportSection { Name = "A" };
        var root = new ExcelImportPosition { Name = "Root" };
        root.Extra["wide"] = new string('x', cap / 2 + 1);
        var child = new ExcelImportPosition { Name = "Child" };
        child.Extra["wide"] = root.Extra["wide"];
        root.Children.Add(child);
        first.Positions.Add(root);
        var second = new ExcelImportSection { Name = "B" };
        var oversized = new ExcelImportPosition { Name = "Oversized" };
        oversized.Extra["wide"] = new string('y', cap + 1);
        second.Positions.Add(oversized);
        second.Positions.Add(new ExcelImportPosition { Name = "Tail" });
        using var rows = SqlServerExcelPositionBatch.NewTable();
        var staged = new List<(int Index, object Parent, long System)>();
        void Stage(DataTable buffer)
        {
            Assert.Single(buffer.Rows.Cast<DataRow>());
            var row = buffer.Rows[0];
            staged.Add(((int)row["idx"], row["parent_idx"], (long)row["system_id"]));
        }

        var index = 0;
        long bufferedTextChars = 0;
        SqlServerExcelPositionBatch.AddSectionRows(rows, 42, first, ref index, ref bufferedTextChars, Stage, default);
        Assert.Single(staged);
        Assert.Single(rows.Rows.Cast<DataRow>());
        SqlServerExcelPositionBatch.AddSectionRows(rows, 43, second, ref index, ref bufferedTextChars, Stage, default);
        Assert.Equal(3, staged.Count);
        Assert.Single(rows.Rows.Cast<DataRow>());
        SqlServerExcelPositionBatch.FlushRows(rows, Stage, default);
        Assert.Equal(4, index);
        Assert.Equal(new[] { (0, (object)DBNull.Value, 42L), (1, (object)0, 42L),
            (2, (object)DBNull.Value, 43L), (3, (object)DBNull.Value, 43L) }, staged);
    }
}

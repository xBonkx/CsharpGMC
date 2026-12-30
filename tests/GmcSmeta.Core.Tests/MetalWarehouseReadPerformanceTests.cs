using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class MetalWarehouseReadPerformanceTests
{
    [Fact]
    public void OnePassPlaceAggregationMatchesFormerScansIncludingSignedBalances()
    {
        var rows = Enumerable.Range(0, 25000).Select(i => new MetalPlaceView(
            i % 251, i % 3 == 0 ? MetalWarehouseRules.SupplierPlace : "Склад",
            i % 31 - 15, i % 11 - 5)).ToArray();
        var totals = MetalPlaceTotals.Aggregate(rows);
        foreach (var group in rows.GroupBy(r => r.MaterialId))
        {
            var own = group.Where(r => r.Place != MetalWarehouseRules.SupplierPlace);
            var supplier = group.Where(r => r.Place == MetalWarehouseRules.SupplierPlace);
            Assert.Equal(new MetalPlaceTotals(own.Sum(r => r.Area), own.Sum(r => r.Pieces),
                supplier.Sum(r => r.Area), supplier.Sum(r => r.Pieces)), totals[group.Key]);
        }
        Assert.Empty(MetalPlaceTotals.Aggregate(Array.Empty<MetalPlaceView>()));
        Assert.False(totals.ContainsKey(999));
    }

    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", file));
    }

    [Fact]
    public void JournalLoadsOnlyWhenVisibleAndUsesLookAhead()
    {
        var code = Source("GmcSmeta.App/MetalWarehouseWindow.xaml.cs");
        Assert.Contains("!JournalVisible || _busy || _journalLoading || !_journalDirty", code);
        Assert.Contains("if (_snapshot is not null && JournalVisible) _ = LoadJournal();", code);
        Assert.Contains("version != _journalVersion", code);
        Assert.Contains("rows.HasNext", code);
        Assert.Contains("_placesByMaterial?[selected.MaterialId]", code);
        Assert.Contains("_objectsByMaterial?[selected.MaterialId]", code);
        var sql = Source("GmcSmeta.Core/Db/SqlServerMetalWarehouse.Reads.cs");
        Assert.Contains("pageSize + (lookAhead ? 1 : 0)", sql);
        Assert.Contains("rows.Count > pageSize", sql);
        Assert.Contains("SqlDbType.NVarChar, 302", sql);
    }

    [Fact]
    public void HiddenOrClosedJournalCancelsItsReadAndFencesPublication()
    {
        var code = Source("GmcSmeta.App/MetalWarehouseWindow.xaml.cs");
        Assert.Contains("_journalRead?.Cancel();", code);
        Assert.Contains("if (_journalLoading) InvalidateJournal();", code);
        Assert.Contains("_closed = true;", code);
        Assert.Contains("cancellationToken: token), token", code);
        Assert.Contains("token.IsCancellationRequested", code);
        Assert.Contains("!ReferenceEquals(snapshot, _snapshot)", code);
        Assert.Contains("if (!_closed && version != _journalVersion", code);
        var sql = Source("GmcSmeta.Core/Db/SqlServerMetalWarehouse.Reads.cs");
        Assert.Contains("SqlReadCancellation.Register(cmd, cancellationToken)", sql);
        Assert.Contains("SqlReadCancellation.ExecuteReader(cmd, cancellationToken)", sql);
        Assert.Contains("cancellationToken.ThrowIfCancellationRequested();", sql);
    }

    [Fact]
    public void AggregateSnapshotUsesCancellableGuardedReadAndCloseFence()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerMetalWarehouse.Reads.cs");
        Assert.Contains("public MetalSnapshot ReadSnapshot() => ReadSnapshot(CancellationToken.None);", sql);
        Assert.Contains("SqlServerWorkspace.RequirePilotDatabase(_connectionString)", sql);
        Assert.Contains("SqlReadCancellation.Open(_connectionString, token)", sql);
        Assert.Contains("SqlWriteClientAdmission.ReadLegacyRevision(conn, token, tx)",sql);
        Assert.Contains("conn.BeginTransaction(IsolationLevel.Serializable)",sql);
        Assert.Contains("SqlReadCancellation.ExecuteReader(cmd, token)", sql);
        var code = Source("GmcSmeta.App/MetalWarehouseWindow.xaml.cs");
        Assert.Contains("_snapshotRead?.Cancel();", code);
        Assert.Contains("store.ReadSnapshot(token)", code);
        Assert.Contains("_busy && (_snapshotRead is null || _store is null)", code);
        Assert.Contains("_closed || token.IsCancellationRequested || version != _reloadVersion", code);
    }

    [Fact]
    public void LotSnapshotJoinsOnlyKindsUsedByItsUnchangedAggregates()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerMetalWarehouse.Reads.cs").Replace("\r\n", "\n");
        var start = sql.IndexOf("SELECT l.id,l.material_id,m.material", StringComparison.Ordinal);
        var end = sql.IndexOf("ORDER BY l.created_utc DESC,l.id DESC", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var lotQuery = sql[start..end];
        Assert.Contains("MAX(CASE WHEN e.kind=N'Оплата партии' THEN 1 ELSE 0 END) AS paid", lotQuery);
        Assert.Contains("COALESCE(SUM(CASE WHEN e.kind=N'Получение партии' THEN e.area_milli ELSE CONVERT(BIGINT,0) END),0)", lotQuery);
        Assert.Contains("COALESCE(SUM(CASE WHEN e.kind=N'Получение партии' THEN CONVERT(BIGINT,e.pieces) ELSE CONVERT(BIGINT,0) END),0)", lotQuery);
        Assert.Contains("LEFT JOIN dbo.gmc_metal_movements e ON e.lot_id=l.id AND e.kind IN (N'Оплата партии',N'Получение партии')\nGROUP BY", lotQuery);
        Assert.DoesNotContain("WHERE", lotQuery);
        Assert.Contains("GROUP BY l.id,l.material_id,m.material,l.supplier,l.invoice,l.area_milli,l.pieces,l.created_utc", lotQuery);
        // Every ordinary creation writes a linked movement which cannot affect these metrics.
        Assert.Contains("Append(conn, tx, materialId, \"Партия\", milli, count, lotId: lotId,",
            Source("GmcSmeta.Core/Db/SqlServerMetalWarehouse.Writes.cs"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LotJoinPrefilterPreservesUnpaidEmptyAndReceivedRows(bool ignoreCase)
    {
        // In both modeled collation cases the same equality is used by CASE and IN.
        // The left join supplies a NULL movement for a lot with no matching rows.
        var kindComparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        bool IsKind(string? value, string kind) => string.Equals(value?.TrimEnd(' '), kind, kindComparison);
        (long? Lot, string? Kind, long Area, int Pieces)[] movements =
        [
            (2, "Партия", 100, 2),
            (3, "Партия", 200, 4), (3, "Оплата партии", 200, 4), (3, "irrelevant", 500, 7),
            (4, "Партия", 300, 6), (4, "Оплата партии", 300, 6),
            (4, "Получение партии", 50, 1), (4, "Получение партии ", 100, 2), (4, "irrelevant", 900, 9),
            (5, null, 300, 6), (5, "irrelevant", 100, 3),
            (6, "получение партии", 42, 1),
            (999, "Получение партии", 800, 8), (null, "Оплата партии", 1000, 10)
        ];
        var lotIds = Enumerable.Range(1, 6).Select(i => (long)i).ToArray();
        int beforeMatches = 0, afterMatches = 0;
        var oldRows = new List<(long Lot, bool Paid, long Received, long ReceivedPieces)>();
        var newRows = new List<(long Lot, bool Paid, long Received, long ReceivedPieces)>();
        foreach (var id in lotIds)
        {
            var oldJoin = movements.Where(row => row.Lot == id).ToArray();
            var newJoin = oldJoin.Where(row => IsKind(row.Kind, "Оплата партии") || IsKind(row.Kind, "Получение партии")).ToArray();
            beforeMatches += oldJoin.Length;
            afterMatches += newJoin.Length;
            (long, bool, long, long) Metrics(IEnumerable<(long? Lot, string? Kind, long Area, int Pieces)> rows)
            {
                // DefaultIfEmpty represents LEFT JOIN's null-extension; every CASE then returns zero.
                var joined = rows.DefaultIfEmpty().ToArray();
                return (id, joined.Max(row => IsKind(row.Kind, "Оплата партии") ? 1 : 0) == 1,
                    joined.Sum(row => IsKind(row.Kind, "Получение партии") ? row.Area : 0L),
                    joined.Sum(row => IsKind(row.Kind, "Получение партии") ? (long)row.Pieces : 0L));
            }
            oldRows.Add(Metrics(oldJoin));
            newRows.Add(Metrics(newJoin));
        }
        Assert.Equal(oldRows.ToArray(), newRows.ToArray());
        Assert.Equal(new (long, bool, long, long)[]
        {
            (1, false, 0, 0), (2, false, 0, 0), (3, true, 0, 0),
            (4, true, 150, 3), (5, false, 0, 0),
            (6, false, ignoreCase ? 42 : 0, ignoreCase ? 1 : 0)
        }, newRows.ToArray());
        Assert.Equal(12, beforeMatches);
        Assert.Equal(ignoreCase ? 5 : 4, afterMatches);
    }

    [Fact]
    public void EmptyRevisionCannotPublishWritableWarehouseSnapshot()
    {
        var sql = Source("GmcSmeta.Core/Db/SqlServerMetalWarehouse.Reads.cs");
        Assert.Contains("if (string.IsNullOrWhiteSpace(revision))", sql);
    }

    [Fact]
    public void ReportUsesKeysetAndChecksRevisionAfterStaging()
    {
        var code = Source("GmcSmeta.App/MetalWarehouseReport.cs");
        Assert.Contains("source.ReadJournalBefore(beforeId,1000)", code);
        Assert.Contains("beforeId = batch[^1].Id;", code);
        var start = code.IndexOf("using var prepared = ExportFilePublication.Stage", StringComparison.Ordinal);
        var check = code.IndexOf("RequireSameRevision(source, snapshot);", start, StringComparison.Ordinal);
        var publish = code.IndexOf("prepared.Publish();", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && check > start && publish > check);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("", "  0,5 ")]
    [InlineData("Бухты", "оцинк")]
    [InlineData("Листы", "Бухты")]
    [InlineData("Бухты", "нет совпадений")]
    public void StockSearchMatchesFormerProjectionAndCheckedTotals(string category, string query)
    {
        var stock = Enumerable.Range(0, 25000).Select(i => new MetalStockView(
            i, i % 2 == 0 ? "Бухты" : "Листы", i % 3 == 0 ? "ОЦИНК 0,5" : "Сталь 0.7",
            i % 31 - 15, 0, i % 11 - 5, 0, i % 23, 0, 0, 0, i % 13)).ToArray();
        var normalized = query.Trim().Replace(',', '.');
        var expected = stock.Where(s => (category.Length == 0 || category == s.Category) &&
            (s.Category + " " + s.Material).Replace(',', '.')
                .Contains(normalized, StringComparison.OrdinalIgnoreCase)).ToArray();
        var search = new MetalStockSearch(stock);
        var actual = search.Filter(category, query);
        Assert.Equal(expected, actual.Rows.ToArray());
        Assert.Equal(expected.Sum(x => x.Ours + x.Supplier), actual.Owned);
        Assert.Equal(expected.Sum(x => x.Ours), actual.Ours);
        Assert.Equal(expected.Sum(x => x.Supplier), actual.Supplier);
        Assert.Equal(expected.Sum(x => x.RemainingDemand), actual.Need);
        Assert.Equal(expected.Sum(x => x.Deficit), actual.Deficit);
        Assert.Equal(stock, search.Filter("", "").Rows.ToArray());
    }

    [Fact]
    public void StockSearchRetainsCheckedOverflowAndEmptyTotals()
    {
        var row = new MetalStockView(1, "Листы", "0,5", long.MaxValue, 0, 1, 0, 0, 0, 0, 0, 0);
        var search = new MetalStockSearch(new[] { row });
        Assert.Throws<OverflowException>(() => search.Filter("", ""));
        var empty = search.Filter("", "missing");
        Assert.Empty(empty.Rows);
        Assert.Equal(0L, empty.Owned);
    }

    [Fact]
    public void ReportWritesBothJournalSheetsInOnePagedTraversal()
    {
        var code = Source("GmcSmeta.App/MetalWarehouseReport.cs");
        Assert.DoesNotContain("new List<MetalMovement>", code);
        Assert.Contains("foreach (var x in batch)", code);
        Assert.Contains("AppendRow(movementSheet, movementRow++", code);
        Assert.Contains("AppendRow(issuedSheet, issuedRow++", code);
        Assert.Contains("movementRow > 1048576", code);
        Assert.Contains("movementRow-2", code);
        Assert.Contains("x.Kind==\"Возврат\"?-x.Area:x.Area", code);
        var window = Source("GmcSmeta.App/MetalWarehouseWindow.xaml.cs");
        Assert.Contains("Search: new MetalStockSearch(snapshot.Stock)", window);
        Assert.Contains("search.Filter(category, StockSearch.Text)", window);
        Assert.Contains("StockGrid.ItemsSource = null;", window);
    }
}

using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class PilotCatalogReadCases
{
    internal static void Run(PilotRunner p)
    {
        // Own fixture only. Direct SQL builds independent expected data, not business writes.
        var marker = "CatalogQA" + Guid.NewGuid().ToString("N");
        var obj = SqlServerWorkspace.CreateObject(p.PilotConnection,
            new ObjectProperties(marker, "", "", "", "", ""), p.Revision());
        var doc = SqlServerWorkspace.CreateEmptyContract(p.PilotConnection, obj,
            new SqlServerWorkspace.NewContractData("main", "7", "01.11.2026", "ОВ",
                null, null), p.Revision());
        using var conn = p.Conn();
        p.RequireOwned(conn);

        var system = PilotRunner.Long(conn,
            "INSERT dbo.systems(contract_id,name,[order],heading,source_num) " +
            "OUTPUT inserted.id VALUES(@doc,N'ПВ1',0,N'',N'')", ("@doc", doc));
        long Item(string suffix) => PilotRunner.Long(conn,
            "INSERT dbo.catalog_items([key],name,unit) OUTPUT inserted.id VALUES(@key,@name,N'шт')",
            ("@key", marker + suffix), ("@name", marker + suffix));
        var valve = Item("Valve");
        var empty = Item("Empty");
        var nullablePurchase = Item("NullPurchase");

        long Position(long item, decimal qty, decimal price, decimal? purchase, decimal work) =>
            PilotRunner.Long(conn,
                "INSERT dbo.positions(system_id,catalog_item_id,name,qty,price,purchase_price,work_price) " +
                "OUTPUT inserted.id VALUES(@sys,@item,N'QA',@qty,@price,@purchase,@work)",
                ("@sys", system), ("@item", item), ("@qty", qty), ("@price", price),
                ("@purchase", (object?)purchase ?? DBNull.Value), ("@work", work));

        var first = Position(valve, 2m, 180m, 120m, 25m);
        var latestPriced = Position(valve, 3m, 90m, 60m, 10m);
        var newest = Position(valve, 4m, 0m, 5m, 40m);
        Position(nullablePurchase, 1m, 15m, 7m, 0m);
        Position(nullablePurchase, 1m, 20m, null, 0m);

        var revision = p.Revision();
        var snapshot = SqlServerWorkspaceNavigation.CatalogSnapshot(
            p.PilotConnection, marker, 0, 10, revision);
        PilotRunner.Check(snapshot.Revision == revision && snapshot.Rows.Count == 3,
            "Catalog scope or revision mismatch");
        var priced = snapshot.Rows.Single(x => x.Id == valve);
        PilotRunner.Check(priced.Price == 90m && priced.PurchasePrice == 60m && priced.Uses == 3,
            "Latest positive customer price must retain purchase price from the same row");
        var unused = snapshot.Rows.Single(x => x.Id == empty);
        PilotRunner.Check(unused.Price == 0m && unused.PurchasePrice == 0m && unused.Uses == 0,
            "Unused item must remain visible with zero-valued SQL UI projection");
        var missing = snapshot.Rows.Single(x => x.Id == nullablePurchase);
        PilotRunner.Check(missing.Price == 20m && missing.PurchasePrice == 0m && missing.Uses == 2,
            "Null purchase price must not fall back to an older row");

        var page = SqlServerWorkspaceNavigation.CatalogSnapshot(
            p.PilotConnection, marker, 1, 1, revision, includeUsageCount: false);
        PilotRunner.Check(page.Rows.Count == 1 && page.Rows[0].Id == snapshot.Rows[1].Id &&
            page.Rows[0].Price == snapshot.Rows[1].Price &&
            page.Rows[0].PurchasePrice == snapshot.Rows[1].PurchasePrice && page.Rows[0].Uses == 0,
            "Picker pagination or price projection differs from management catalog");

        var history = SqlServerWorkspaceNavigation.PriceHistory(p.PilotConnection, valve, revision);
        PilotRunner.Check(history.Select(x => x.Id).SequenceEqual(new[] { newest, latestPriced, first }),
            "Price history must include zero-priced rows in descending position ID order");
        PilotRunner.Check(history[0].Qty == 4m && history[0].Price == 0m &&
            history[0].PurchasePrice == 5m && history[1].Qty == 3m &&
            history[1].Price == 90m && history[1].PurchasePrice == 60m,
            "Price history numeric values differ from fixture");
        PilotRunner.Check(history.All(x => x.Object == marker && x.Contract == "Договор № 7 — ОВ" &&
            x.Date == "01.11.2026" && x.System == "ПВ1"), "Price history metadata mismatch");
        PilotRunner.Check(SqlServerWorkspaceNavigation.PriceHistory(
            p.PilotConnection, empty, revision).Count == 0, "Unused item has history");

        ExpectStale(() => SqlServerWorkspaceNavigation.CatalogSnapshot(
            p.PilotConnection, marker, 0, 10, revision + "-stale"));
        ExpectStale(() => SqlServerWorkspaceNavigation.PriceHistory(
            p.PilotConnection, valve, revision + "-stale"));
        PilotRunner.Check(p.Revision() == revision, "Catalog read changed database revision");
    }

    private static void ExpectStale(Action read)
    {
        try { read(); }
        catch (DBConcurrencyException) { return; }
        throw new InvalidOperationException("Catalog accepted an obsolete revision");
    }
}

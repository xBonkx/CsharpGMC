using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class PilotCatalogRenameAcceptance
{
    private static string State(PilotRunner p)
    {
        using var c = p.Conn();
        return string.Join("|", new[] { "catalog_items", "price_history", "positions", "meta", "change_log" }
            .Select(t => PilotRunner.Text(c, "SELECT * FROM dbo.[" + t + "] ORDER BY " +
                (t == "meta" ? "[key]" : "id") + " FOR JSON PATH, INCLUDE_NULL_VALUES")));
    }

    internal static void Run(PilotRunner p)
    {
        var cs = p.PilotConnection;
        long source, target;
        using (var c = p.Conn())
        {
            source = PilotRunner.Long(c, "INSERT dbo.catalog_items([key],name,unit) OUTPUT inserted.id VALUES(@key,N'Source',N'шт')",
                ("@key", Catalog.Key("Source", "шт")));
            target = PilotRunner.Long(c, "INSERT dbo.catalog_items([key],name,unit) OUTPUT inserted.id VALUES(@key,N'Target',N'м')",
                ("@key", Catalog.Key("Target", "м")));
            PilotRunner.Execute(c, "UPDATE dbo.positions SET catalog_item_id=@source WHERE id=@position;" +
                "INSERT dbo.price_history(item_id,contract_id,price,purchase_price,[date]) VALUES" +
                "(@source,@contract,123.45,67.89,N'01.11.2026'),(@source,@contract,200,NULL,N'02.11.2026')," +
                "(@target,@contract,999,800,N'03.11.2026')",
                ("@source", source), ("@target", target), ("@position", p.FirstPosition), ("@contract", p.SmallContract));
        }
        foreach (var (name, unit) in new[] { ("   ", "шт"), ("Source", new string('я', 33)) })
        {
            var before = State(p);
            var rejected = false;
            try { SqlServerCatalog.UpdateCatalogItem(cs, source, name, unit, p.Revision(), 1); }
            catch (ArgumentException) { rejected = true; }
            PilotRunner.Check(rejected && State(p) == before, "Invalid name/unit must not write");
        }
        var unchanged = State(p);
        PilotRunner.Check(SqlServerCatalog.UpdateCatalogItem(cs, source, " Source ", " шт ", p.Revision(), 1) == source &&
            State(p) == unchanged, "Trimmed no-op preserves revision and journal");
        var renameBefore = State(p);
        using (var c = p.Conn())
            PilotRunner.Execute(c, "CREATE TRIGGER dbo.qa_catalog_rename_postimage ON dbo.catalog_items AFTER UPDATE AS BEGIN " +
                "IF TRIGGER_NESTLEVEL()=1 AND UPDATE(name) " +
                "UPDATE dbo.catalog_items SET name=name+N' ' WHERE id=" +
                source.ToString(System.Globalization.CultureInfo.InvariantCulture) + "; END");
        try
        {
            var rejected = false;
            try { SqlServerCatalog.UpdateCatalogItem(cs, source, "Renamed", "шт", p.Revision(), 1); }
            catch (DBConcurrencyException) { rejected = true; }
            PilotRunner.Check(rejected && State(p) == renameBefore, "Catalog rename trailing-space trigger rolls back completely");
        }
        finally
        {
            using var c = p.Conn();
            PilotRunner.Execute(c, "DROP TRIGGER dbo.qa_catalog_rename_postimage");
        }
        var revision = p.Revision();
        var unit32 = new string('я', 32);
        PilotRunner.Check(SqlServerCatalog.UpdateCatalogItem(cs, source, " Renamed ", unit32, revision, 1) == source &&
            p.Revision() != revision, "Ordinary rename commits");
        using (var c = p.Conn())
        {
            PilotRunner.Check(PilotRunner.Text(c, "SELECT name FROM dbo.catalog_items WHERE id=@id", ("@id", source)) == "Renamed" &&
                PilotRunner.Text(c, "SELECT unit FROM dbo.catalog_items WHERE id=@id", ("@id", source)) == unit32 &&
                PilotRunner.Text(c, "SELECT [key] FROM dbo.catalog_items WHERE id=@id", ("@id", source)) == Catalog.Key("Renamed", unit32),
                "Saved key/name/unit agree at 32-character boundary");
        }
        string prices;
        using (var c = p.Conn()) prices = PilotRunner.Text(c,
            "SELECT id,contract_id,price,purchase_price,[date],created_at FROM dbo.price_history ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES");
        // Reattach a just-detached source position to the wrong catalog ID
        // after the business audit. The original source root will still disappear.
        var deleteBefore = State(p);
        using (var c = p.Conn())
            PilotRunner.Execute(c, "CREATE TRIGGER dbo.qa_catalog_delete_postimage ON dbo.change_log AFTER INSERT AS BEGIN " +
                "IF EXISTS(SELECT 1 FROM inserted WHERE entity=N'catalog' AND action=N'delete' AND entity_id=" +
                source.ToString(System.Globalization.CultureInfo.InvariantCulture) + ") " +
                "UPDATE dbo.positions SET catalog_item_id=" +
                target.ToString(System.Globalization.CultureInfo.InvariantCulture) + " WHERE id=" +
                p.FirstPosition.ToString(System.Globalization.CultureInfo.InvariantCulture) + "; END");
        try
        {
            var rejected = false;
            try { SqlServerCatalog.DeleteCatalogItem(cs, source, p.Revision(), 1); }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51007) { rejected = true; }
            PilotRunner.Check(rejected && State(p) == deleteBefore, "Catalog delete post-audit fault rolls back completely");
        }
        finally
        {
            using var c = p.Conn();
            PilotRunner.Execute(c, "DROP TRIGGER dbo.qa_catalog_delete_postimage");
        }
        // Audit triggers run after the redirect. Neither correct affected
        // counts nor absence of the old FK alone proves the final postimage.
        foreach (var mutation in new[]
        {
            "UPDATE dbo.positions SET catalog_item_id=NULL WHERE catalog_item_id=@target;",
            "UPDATE dbo.price_history SET purchase_price=12 WHERE item_id=@target AND purchase_price IS NULL;",
            "UPDATE dbo.catalog_items SET name=name+N' ' WHERE id=@target;"
        })
        {
            var before = State(p);
            using (var c = p.Conn())
                PilotRunner.Execute(c, "CREATE TRIGGER dbo.qa_catalog_merge_postimage ON dbo.change_log AFTER INSERT AS BEGIN " +
                    "IF EXISTS(SELECT 1 FROM inserted WHERE entity=N'catalog' AND action=N'merge' AND entity_id=" +
                    source.ToString(System.Globalization.CultureInfo.InvariantCulture) + ") BEGIN " +
                    mutation.Replace("@target", target.ToString(System.Globalization.CultureInfo.InvariantCulture)) + " END END");
            try
            {
                var faultPreview = SqlServerCatalog.PreviewMerge(cs, source, "Target", "м", p.Revision(), 1);
                var rejected = false;
                try { SqlServerCatalog.UpdateCatalogItem(cs, source, "Target", "м", p.Revision(), 1, faultPreview); }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 51007) { rejected = true; }
                PilotRunner.Check(rejected && State(p) == before, "Catalog merge post-audit fault rolls back completely");
            }
            finally
            {
                using var c = p.Conn();
                PilotRunner.Execute(c, "DROP TRIGGER dbo.qa_catalog_merge_postimage");
            }
        }
        var preview = SqlServerCatalog.PreviewMerge(cs, source, "Target", "м", p.Revision(), 1);
        PilotRunner.Check(preview.Target?.Id == target, "Merge preview destination");
        PilotRunner.Check(SqlServerCatalog.UpdateCatalogItem(cs, source, "Target", "м", p.Revision(), 1, preview) == target,
            "Merge returns exact target");
        using var verify = p.Conn();
        PilotRunner.Check(PilotRunner.Long(verify, "SELECT COUNT_BIG(*) FROM dbo.catalog_items WHERE id=@id", ("@id", source)) == 0 &&
            PilotRunner.Long(verify, "SELECT catalog_item_id FROM dbo.positions WHERE id=@id", ("@id", p.FirstPosition)) == target &&
            PilotRunner.Long(verify, "SELECT COUNT_BIG(*) FROM dbo.price_history WHERE item_id=@id", ("@id", target)) == 3 &&
            prices == PilotRunner.Text(verify,
                "SELECT id,contract_id,price,purchase_price,[date],created_at FROM dbo.price_history ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES"),
            "Merge preserves every history row/value/date and redirects usage");
        unchanged = State(p);
        SqlServerCatalog.UpdateCatalogItem(cs, target, "Target", "м", p.Revision(), 1);
        PilotRunner.Check(State(p) == unchanged, "Post-merge no-op");
    }
}

using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Addressed SQL regression for the measured single selling-price defect.</summary>
internal static class F61NetworkPriceChecks
{
    internal static void Run(string cs, int doc, long row, string directory, Action ensureBudget)
    {
        using var c = SqlServerDatabase.Open(cs);
        string Rev() => SqlServerDatabase.Revision(c);
        CellWriteBaseline Baseline()
        {
            using var tx = c.BeginTransaction(IsolationLevel.Serializable);
            using (var guard = new SqlCommand("SELECT [value] FROM dbo.meta WITH(UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'", c, tx) { CommandTimeout = 5 }) guard.ExecuteScalar();
            var result = SqlServerDatabase.ReadCellWriteBaseline(c, tx, doc)!; tx.Commit(); return result;
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Check(bool ok, string label) {
            if (!ok) throw new InvalidOperationException(label);
            ensureBudget();
            if (clock.Elapsed.TotalSeconds > 30) throw new TimeoutException("Price regression budget");
            Console.WriteLine("PASS price: " + label);
        }
        decimal Value(string field)
        {
            using var cmd = new SqlCommand($"SELECT [{field}] FROM dbo.positions WHERE id=@id", c) { CommandTimeout = 5 };
            cmd.Parameters.AddWithValue("@id", row); return Convert.ToDecimal(cmd.ExecuteScalar());
        }
        var original = Baseline(); var originalRev = Rev();
        var foreign = SqlServerCostSummary.SaveSummaryCells(cs, doc, [(row, "201")], "purchase_price", originalRev, purchaseBaseline: original);
        Check(foreign.Saved, "foreign purchase");
        var first = SqlServerCostSummary.SaveSummaryCells(cs, doc, [(row, "101")], "price", originalRev, documentBaseline: original);
        Check(first.Saved && Value("price") == 101 && Value("purchase_price") == 201 &&
            first.CommittedDocumentBaseline?.MatchesDocument(Baseline()) == true,
            "independent price after foreign purchase, exact committed receipt");
        var second = SqlServerCostSummary.SaveSummaryCells(cs, doc, [(row, "102")], "price", first.Revision, documentBaseline: first.CellBaseline);
        Check(second.Saved && Value("price") == 102 && Value("purchase_price") == 201 &&
            second.CommittedDocumentBaseline?.MatchesDocument(Baseline()) == true,
            "second queued price advances own cell, exact committed receipt");
        Check(!SqlServerCostSummary.SaveSummaryCells(cs, doc, [(row, "303")], "price", originalRev, documentBaseline: original).Saved && Value("price") == 102, "real stale selling-price conflict");
        Check(!SqlServerCostSummary.SaveSummaryCells(cs, doc, [(row, "202")], "purchase_price", second.Revision, purchaseBaseline: second.CellBaseline).Saved && Value("purchase_price") == 201, "receipt never blesses foreign purchase");
        var undo = SqlServerUndo.ApplyLocal(cs, doc, second.CellBefore!, second.CellAfter!, true);
        Check(undo.Status == UndoApplyStatus.Applied && Value("price") == 101 && Value("purchase_price") == 201, "selective Undo preserves colleague purchase");
        var redo = SqlServerUndo.ApplyLocal(cs, doc, second.CellAfter!, second.CellBefore!, false);
        Check(redo.Status == UndoApplyStatus.Applied && Value("price") == 102 && Value("purchase_price") == 201, "selective Redo");
        var baseline = Baseline(); var rev = Rev();
        var other = SqlServerCostSummary.SaveSummaryCells(cs, doc, [(row + 1, "103")], "price", rev, documentBaseline: original);
        Check(other.Saved, "another row uses its original cell baseline");
        using (var trigger = new SqlCommand("CREATE TRIGGER dbo.f61_price_fault ON dbo.meta AFTER UPDATE AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') THROW 51037,'Synthetic price rollback',1; END", c) { CommandTimeout = 5 }) trigger.ExecuteNonQuery();
        var failed = false;
        try { var result = SqlServerCostSummary.SaveSummaryCells(cs, doc, [(row, "777")], "price", rev, documentBaseline: baseline); failed = !result.Saved; }
        catch (SqlException ex) when (ex.Number == 51037) { failed = true; }
        finally { using var drop = new SqlCommand("DROP TRIGGER dbo.f61_price_fault", c) { CommandTimeout = 5 }; drop.ExecuteNonQuery(); }
        Check(failed && Value("price") == 102 && Value("purchase_price") == 201, "transaction rollback");
        baseline = Baseline(); rev = Rev();
        var rename = SqlServerDatabase.SaveCell(cs, row, "name", "Changed synthetic identity", rev, doc, baseline);
        Check(rename.Saved && !SqlServerCostSummary.SaveSummaryCells(cs, doc, [(row, "104")], "price", rev, documentBaseline: baseline).Saved && Value("price") == 102, "changed identity rejects stale price");
        File.WriteAllText(Path.Combine(directory, "price-regression.json"), "{\"Status\":\"PASS\",\"Checks\":10,\"PhysicalCommitBreak\":false}");
    }
}

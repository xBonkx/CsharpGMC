using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentFixAtomicSourceTests
{
    [Fact]
    public void RemovalUsesSequentialBoundedTerminalTextProof()
    {
        const string file = "SqlServerShipments.WholeScope.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var path = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file);
        var source = File.ReadAllText(path);
        var terminal = source[source.IndexOf("private static void RequireShipmentRemovalTerminal", StringComparison.Ordinal)..];
        Assert.Contains("ExecuteReader(CommandBehavior.SequentialAccess)", terminal);
        Assert.Contains("reader.GetTextReader(", terminal);
        Assert.DoesNotContain("GetString(", terminal);
    }

    [Fact]
    public void FixUsesSequentialNativeLongTextProof()
    {
        const string file = "SqlServerShipments.WholeScope.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
        var start = source.IndexOf("private static void RequireFixedShipmentTerminal", StringComparison.Ordinal);
        var end = source.IndexOf("internal sealed record ShipmentRemovalWitness", start, StringComparison.Ordinal);
        var proof = source[start..end];
        Assert.Contains("ExecuteReader(CommandBehavior.SequentialAccess)", proof);
        Assert.Contains("MatchesSequentialShipmentText(reader, 4, native.Note.Value, textBuffer)", proof);
        Assert.Contains("MatchesSequentialShipmentText(reader, 5, recipient, textBuffer)", proof);
        Assert.DoesNotContain("GetValue(4)", proof);
    }

    [Fact]
    public void FixConfirmsTerminalLedgerAfterEveryWriteAndBeforeCommit()
    {
        const string file = "SqlServerShipments.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
        var start = source.IndexOf("public static SqlServerDatabase.SaveResult Fix(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("public static SqlServerDatabase.SaveResult Unfix(", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var method = source[start..end];
        var mark = method.IndexOf("SqlDmlCount.Execute(mark) != 1", StringComparison.Ordinal);
        var audit = method.IndexOf("SqlDmlCount.Execute(log) != 1", StringComparison.Ordinal);
        var bump = method.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var proof = method.IndexOf("RequireFixedShipmentTerminal(conn, tx, shipmentId, objectId, expected, date, doc, recipient, user, header);", StringComparison.Ordinal);
        var commit = method.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(mark >= 0 && audit > mark && bump > audit && proof > bump && commit > proof);
        Assert.Contains("FixHeaderSet+\" \"+FixHeaderWhere", method[..mark]);
        Assert.Contains("WHERE id=@id AND object_id=@object AND fixed=0", source[..start]);
        Assert.Contains("BitConverter.DoubleToInt64Bits(row.NativeQty)", method[..audit]);
        Assert.Contains("header = ReadNativeRow(r, ShipmentHeaderCount)", method[..mark]);
        Assert.DoesNotContain("SELECT COUNT_BIG(*) FROM dbo.shipment_lines sl", method);
        Assert.Contains("CASE WHEN c.object_id=@obj AND c.kind IN", method[..mark]);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("wrong-header")]
    [InlineData("unfixed")]
    [InlineData("extra-line")]
    [InlineData("duplicate-line")]
    [InlineData("wrong-line-float")]
    [InlineData("wrong-line-owner")]
    [InlineData("missing-movement")]
    [InlineData("extra-movement")]
    [InlineData("duplicate-movement")]
    [InlineData("wrong-kind")]
    [InlineData("wrong-movement-float")]
    [InlineData("wrong-physical-line")]
    [InlineData("wrong-line-note")]
    [InlineData("long-exact")]
    [InlineData("last-line-tail")]
    [InlineData("last-line-extra-tail")]
    [InlineData("last-line-short-tail")]
    [InlineData("last-line-null-vs-empty")]
    [InlineData("last-line-empty-vs-null")]
    [InlineData("wrong-system")]
    [InlineData("wrong-contract")]
    [InlineData("wrong-fixed-user")]
    [InlineData("missing-fixed-at")]
    [InlineData("wrong-header-number")]
    [InlineData("wrong-header-null-date")]
    [InlineData("wrong-header-recipient")]
    [InlineData("wrong-header-note")]
    [InlineData("wrong-header-issuer")]
    [InlineData("wrong-header-created")]
    [InlineData("wrong-movement-date")]
    [InlineData("wrong-movement-doc")]
    [InlineData("wrong-movement-note")]
    [InlineData("wrong-movement-user")]
    [InlineData("extra-result")]
    public void TerminalProofRequiresExactHeaderAndFullNativeLedgers(string change)
    {
        const double parameter = 0.1d;
        var rawDraft = Math.BitIncrement(parameter);
        var date = new DateTime(2026, 12, 15);
        const string doc = "doc", recipient = "recipient ", user = "user";
        var longNote = new string('я', 4095) + "😀 ";
        object? lastNote = change switch
        {
            "long-exact" or "last-line-tail" or "last-line-extra-tail" or "last-line-short-tail" => longNote,
            "last-line-empty-vs-null" => "",
            _ => null
        };
        var expected = new Dictionary<long, SqlServerShipments.FixedShipmentLineExpectation>
        {
            [7] = new(70, BitConverter.DoubleToInt64Bits(rawDraft), BitConverter.DoubleToInt64Bits(parameter), SqlWriteValue.From("note "), 11, 12),
            [9] = new(90, BitConverter.DoubleToInt64Bits(2d), BitConverter.DoubleToInt64Bits(2d), SqlWriteValue.From(lastNote), 11, 12)
        };
        var header = new DataTable();
        header.Columns.Add("object_id", typeof(long));
        header.Columns.Add("fixed", typeof(bool));
        header.Columns.Add("fixed_at", typeof(DateTime));
        header.Columns.Add("fixed_by", typeof(string));
        header.Columns.Add("number", typeof(string));
        header.Columns.Add("date", typeof(DateTime));
        header.Columns.Add("recipient", typeof(string));
        header.Columns.Add("issued_by", typeof(string));
        header.Columns.Add("note", typeof(string));
        header.Columns.Add("created_at", typeof(DateTime));
        var expectedHeader = new object?[] { 10L, true, null, user, "1", null, recipient, "issuer", "note ", date }
            .Select(value => SqlWriteValue.From(value)).ToArray();
        header.Rows.Add(change == "wrong-header" ? 11L : 10L, change != "unfixed",
            change == "missing-fixed-at" ? DBNull.Value : date, change == "wrong-fixed-user" ? "USER" : user,
            change == "wrong-header-number" ? "2" : "1", change == "wrong-header-null-date" ? date : DBNull.Value,
            change == "wrong-header-recipient" ? "recipient" : recipient,
            change == "wrong-header-issuer" ? "ISSUER" : "issuer", change == "wrong-header-note" ? "note" : "note ",
            change == "wrong-header-created" ? date.AddTicks(1) : date);

        var lines = new DataTable();
        lines.Columns.Add("position_id", typeof(long));
        lines.Columns.Add("qty", typeof(double));
        lines.Columns.Add("in_owner_scope", typeof(bool));
        lines.Columns.Add("line_id", typeof(long));
        lines.Columns.Add("note", typeof(string));
        lines.Columns.Add("system_id", typeof(long));
        lines.Columns.Add("contract_id", typeof(long));
        lines.Rows.Add(7L, change == "wrong-line-float" ? parameter : rawDraft, change != "wrong-line-owner",
            change == "wrong-physical-line" ? 71L : 70L, change == "wrong-line-note" ? "note" : "note ",
            change == "wrong-system" ? 13L : 11L, change == "wrong-contract" ? 14L : 12L);
        lines.Rows.Add(9L, 2d, true, 90L, change switch
        {
            "long-exact" => longNote,
            "last-line-tail" => longNote[..^1] + "!",
            "last-line-extra-tail" => longNote + " ",
            "last-line-short-tail" => longNote[..^1],
            "last-line-null-vs-empty" => "",
            _ => (object)DBNull.Value
        }, 11L, 12L);
        if (change == "extra-line") lines.Rows.Add(99L, 1d, false, 99L, "", 11L, 12L);
        if (change == "duplicate-line") lines.Rows.Add(7L, rawDraft, true, 70L, "note ", 11L, 12L);

        var movements = new DataTable();
        movements.Columns.Add("position_id", typeof(long));
        movements.Columns.Add("kind", typeof(string));
        movements.Columns.Add("qty", typeof(double));
        movements.Columns.Add("date", typeof(DateTime));
        movements.Columns.Add("doc", typeof(string));
        movements.Columns.Add("note", typeof(string));
        movements.Columns.Add("user", typeof(string));
        if (change != "missing-movement") movements.Rows.Add(9L, "out", 2d, date, doc, recipient, user);
        movements.Rows.Add(7L, change == "wrong-kind" ? "OUT" : "out",
            change == "wrong-movement-float" ? rawDraft : parameter, change == "wrong-movement-date" ? date.AddDays(1) : date,
            change == "wrong-movement-doc" ? "DOC" : doc, change == "wrong-movement-note" ? "recipient" : recipient,
            change == "wrong-movement-user" ? "USER" : user);
        if (change == "extra-movement") movements.Rows.Add(99L, "out", 1d, date, doc, recipient, user);
        if (change == "duplicate-movement") movements.Rows.Add(7L, "out", parameter, date, doc, recipient, user);

        using var reader = new DataTableReader(change == "extra-result"
            ? new[] { header, lines, movements, header } : new[] { header, lines, movements });
        if (change is "exact" or "long-exact")
            SqlServerShipments.RequireFixedShipmentTerminal(reader, 10, expected, date, doc, recipient, user, expectedHeader);
        else
            Assert.Throws<DBConcurrencyException>(() =>
                SqlServerShipments.RequireFixedShipmentTerminal(reader, 10, expected, date, doc, recipient, user, expectedHeader));
    }

    [Theory]
    [InlineData("RemoveRowsBatch")]
    [InlineData("Unfix")]
    public void RemovalChecksTerminalAfterAuditAndRevision(string route)
    {
        const string file = "SqlServerShipments.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
        var start = source.IndexOf("public static SqlServerDatabase.SaveResult " + route + "(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("public static SqlServerDatabase.SaveResult ", start + 1, StringComparison.Ordinal);
        Assert.True(end > start);
        var method = source[start..end];
        var capture = method.IndexOf("ReadShipmentRemovalWitness(conn, tx", StringComparison.Ordinal);
        var audit = method.IndexOf("log.ExecuteNonQuery();", StringComparison.Ordinal);
        var bump = method.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var proof = method.IndexOf("RequireShipmentRemovalTerminal(conn, tx, shipmentId, terminal);", StringComparison.Ordinal);
        var commit = method.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(capture >= 0 && audit > capture && bump > audit && proof > bump && commit > proof);
        if (route == "Unfix")
        {
            Assert.Contains("SqlDmlCount.Execute(delete) != terminal.RemovedMovements", method);
            Assert.Contains("SqlDmlCount.Execute(unmark) != 1", method);
        }
        else
            Assert.Contains("positionIds = positionIds.ToArray()", method[..capture]);
    }

    [Theory]
    [InlineData(false, "exact")]
    [InlineData(true, "exact")]
    [InlineData(false, "extra-line")]
    [InlineData(false, "line-id")]
    [InlineData(false, "line-float")]
    [InlineData(false, "line-note")]
    [InlineData(false, "line-owner")]
    [InlineData(false, "extra-movement")]
    [InlineData(false, "movement-id")]
    [InlineData(false, "movement-note")]
    [InlineData(false, "header")]
    [InlineData(true, "header")]
    [InlineData(true, "line-id")]
    [InlineData(true, "extra-movement")]
    [InlineData(true, "wrong-fixed-at")]
    [InlineData(true, "wrong-fixed-by")]
    [InlineData(true, "extra-result")]
    [InlineData(false, "draft-exact")]
    [InlineData(false, "draft-extra-movement")]
    [InlineData(false, "draft-header")]
    [InlineData(false, "removed-line-still-exists")]
    [InlineData(false, "removed-movement-still-exists")]
    [InlineData(true, "removed-movement-still-exists")]
    [InlineData(false, "missing-absence")]
    [InlineData(true, "duplicate-absence")]
    [InlineData(true, "wrong-absence-shape")]
    [InlineData(false, "long-tail-change")]
    [InlineData(false, "long-extra-tail")]
    [InlineData(false, "long-short-tail")]
    [InlineData(false, "null-vs-empty")]
    [InlineData(false, "empty-vs-null")]
    [InlineData(false, "empty-exact")]
    [InlineData(false, "long-exact")]
    public void RemovalRequiresExactSurvivorsAndExpectedHeader(bool unfix, string change)
    {
        var stamp = new DateTime(2026, 12, 15, 12, 0, 0);
        var qty = Math.BitIncrement(0.1d);
        var draft = change.StartsWith("draft-", StringComparison.Ordinal);
        DataTable[] Tables(bool terminal)
        {
            var header = new DataTable();
            foreach (var type in new[] { typeof(long), typeof(bool), typeof(DateTime), typeof(string),
                         typeof(string), typeof(DateTime), typeof(string), typeof(string), typeof(string), typeof(DateTime) })
                header.Columns.Add("c" + header.Columns.Count, type);
            var cleared = draft || terminal && unfix;
            header.Rows.Add(10L, !cleared,
                cleared && change != "wrong-fixed-at" ? DBNull.Value : stamp,
                cleared && change != "wrong-fixed-by" ? "" : "owner",
                terminal && change is ("header" or "draft-header") ? "2" : "1", stamp, "recipient", "issuer", "note ", stamp);

            var lines = new DataTable();
            foreach (var type in new[] { typeof(long), typeof(long), typeof(double), typeof(string),
                         typeof(long), typeof(long), typeof(long), typeof(string) })
                lines.Columns.Add("c" + lines.Columns.Count, type);
            if (!terminal || unfix || change == "extra-line")
                lines.Rows.Add(7L, 70L, 2d, "removed", 11L, 12L, 10L, "main");
            var longNote = new string('я', 4095) + "😀 ";
            object note = change switch
            {
                "long-tail-change" when terminal => longNote[..^1] + "!",
                "long-extra-tail" when terminal => longNote + " ",
                "long-short-tail" when terminal => longNote[..^1],
                "long-tail-change" or "long-extra-tail" or "long-short-tail" or "long-exact" => longNote,
                "null-vs-empty" => terminal ? "" : DBNull.Value,
                "empty-vs-null" => terminal ? DBNull.Value : "",
                "empty-exact" => "",
                "line-note" when terminal => "note",
                _ => "note "
            };
            lines.Rows.Add(9L, terminal && change == "line-id" ? 91L : 90L,
                terminal && change == "line-float" ? 0.1d : qty,
                note,
                terminal && change == "line-owner" ? 99L : 11L, 12L, 10L, "main");

            var moves = new DataTable();
            foreach (var type in new[] { typeof(long), typeof(long), typeof(string), typeof(double),
                         typeof(DateTime), typeof(string), typeof(string), typeof(string), typeof(DateTime) })
                moves.Columns.Add("c" + moves.Columns.Count, type);
            if (!draft && !terminal || terminal && change is ("extra-movement" or "draft-extra-movement"))
                moves.Rows.Add(7L, 700L, "out", 2d, stamp, "doc", "note", "user", stamp);
            if (!draft && (!terminal || !unfix))
                moves.Rows.Add(9L, terminal && change == "movement-id" ? 901L : 900L, "out", qty, stamp,
                    "doc", terminal && change == "movement-note" ? "note" : "note ", "user", stamp);
            if (!terminal || change == "missing-absence") return new[] { header, lines, moves };
            var absence = new DataTable();
            absence.Columns.Add("line_exists", typeof(int));
            if (change == "wrong-absence-shape")
            {
                absence.Rows.Add(0);
                return new[] { header, lines, moves, absence };
            }
            absence.Columns.Add("movement_exists", typeof(int));
            absence.Rows.Add(change == "removed-line-still-exists" ? 1 : 0,
                change == "removed-movement-still-exists" ? 1 : 0);
            if (change == "duplicate-absence") absence.Rows.Add(0, 0);
            return change == "extra-result"
                ? new[] { header, lines, moves, absence, header } : new[] { header, lines, moves, absence };
        }

        using var before = new DataTableReader(Tables(terminal: false));
        var expected = SqlServerShipments.CaptureShipmentRemovalWitness(before, 10, !draft,
            unfix ? null : new HashSet<long> { 7 });
        Assert.Equal(draft ? 0 : unfix ? 2 : 1, expected.RemovedMovements);
        Assert.Equal(unfix ? Array.Empty<long>() : new[] { 70L }, expected.RemovedLineIds);
        Assert.Equal(draft ? Array.Empty<long>() : unfix ? new[] { 700L, 900L } : new[] { 700L },
            expected.RemovedMovementIds);
        var ids = System.Xml.Linq.XElement.Parse(SqlServerShipments.ShipmentRemovalIdsXml(expected));
        Assert.Equal(expected.RemovedLineIds, ids.Elements("l").Select(e => (long)e.Attribute("id")!));
        Assert.Equal(expected.RemovedMovementIds, ids.Elements("m").Select(e => (long)e.Attribute("id")!));
        using var after = new DataTableReader(Tables(terminal: true));
        if (change is ("exact" or "draft-exact" or "empty-exact" or "long-exact"))
            SqlServerShipments.RequireShipmentRemovalTerminal(after, expected);
        else
            Assert.Throws<DBConcurrencyException>(() =>
                SqlServerShipments.RequireShipmentRemovalTerminal(after, expected));
    }
}

using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentDraftDetailsTerminalTests
{
    private static readonly DateTime Day = new(2026, 12, 21);

    [Theory]
    [InlineData(-1)]
    [InlineData(0)] // another active object
    [InlineData(1)] // unexpectedly fixed
    [InlineData(2)] // fixing metadata changed
    [InlineData(3)]
    [InlineData(4)] // number/dates/names must match exactly
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)] // original creation timestamp
    public void DraftDetailsRequireNativeValuesAndUnchangedOwnerAndFixation(int changed)
    {
        using var original = Header(Edited("9", Day.AddDays(-1), "Старый", "Склад")).CreateDataReader();
        Assert.True(original.Read());
        var inputDate = DateTime.SpecifyKind(Day.AddHours(15), DateTimeKind.Local);
        var expected = SqlServerShipments.ReadExpectedDraftDetails(original, "10", inputDate, "Прораб", "Выдал");
        var actual = Edited("10", Day, "Прораб", "Выдал");
        if (changed >= 0)
            actual[changed] = changed switch
            {
                0 => 43L,
                1 => true,
                2 => Day,
                3 => "",
                4 => "10 ",
                5 => Day.AddDays(1),
                6 => "прораб",
                7 => DBNull.Value,
                _ => Day.AddHours(1)
            };
        using var terminal = Header(actual).CreateDataReader();
        if (changed < 0) SqlServerShipments.RequireDraftDetailsTerminal(terminal, expected);
        else Assert.Throws<DBConcurrencyException>(() => SqlServerShipments.RequireDraftDetailsTerminal(terminal, expected));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void DraftDetailsCannotBeConfirmedWithoutExactlyOneRow(int count)
    {
        var row = Edited("10", Day, "", "");
        using var original = Header(row).CreateDataReader();
        Assert.True(original.Read());
        var expected = SqlServerShipments.ReadExpectedDraftDetails(original, "10", Day, "", "");
        using var terminal = Header(Enumerable.Repeat(row, count).ToArray()).CreateDataReader();
        Assert.Throws<DBConcurrencyException>(() => SqlServerShipments.RequireDraftDetailsTerminal(terminal, expected));
    }

    [Fact]
    public void DraftDetailsReadbackIsAfterAuditAndRevisionChangeButBeforeCommit()
    {
        const string file = "SqlServerShipments.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file));
        var entry = source.IndexOf("public static SqlServerDatabase.SaveResult SaveDetails(", StringComparison.Ordinal);
        var end = source.IndexOf("internal static Dictionary<long, decimal> ReadLinkedLineQuantities(", entry, StringComparison.Ordinal);
        var write = source[entry..end];
        var preimage = write.IndexOf("ReadExpectedDraftDetails", StringComparison.Ordinal);
        var update = write.IndexOf("UPDATE dbo.shipments", StringComparison.Ordinal);
        var audit = write.IndexOf("INSERT INTO dbo.change_log", StringComparison.Ordinal);
        var revision = write.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var terminal = write.IndexOf("RequireDraftDetailsTerminal(terminal, expectedDraft)", StringComparison.Ordinal);
        var commit = write.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(preimage >= 0 && update > preimage && audit > update && revision > audit && terminal > revision && commit > terminal);
        Assert.Contains("if (!expectedFixed) expectedDraft", write);
        Assert.Contains("RequirePilotWrite(connectionString);", write);
    }

    private static object[] Edited(string number, DateTime date, string recipient, string issued) =>
        [42L, false, DBNull.Value, DBNull.Value, number, date, recipient, issued, Day];

    private static DataTable Header(params object[][] rows)
    {
        var table = new DataTable();
        Type[] types = [typeof(long), typeof(bool), typeof(DateTime), typeof(string), typeof(string),
            typeof(DateTime), typeof(string), typeof(string), typeof(DateTime)];
        for (var i = 0; i < types.Length; i++) table.Columns.Add("c" + i, types[i]);
        foreach (var row in rows) table.Rows.Add(row);
        return table;
    }
}

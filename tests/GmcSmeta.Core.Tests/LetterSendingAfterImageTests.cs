using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class LetterSendingAfterImageTests
{
    [Theory]
    [InlineData("exact", true)]
    [InlineData("empty", false)]
    [InlineData("duplicate", false)]
    [InlineData("wrong-day", false)]
    [InlineData("case", false)]
    [InlineData("trailing-space", false)]
    [InlineData("different-release", false)]
    [InlineData("null", false)]
    [InlineData("wrong-column", false)]
    [InlineData("wrong-type", false)]
    [InlineData("other-letter", false)]
    [InlineData("file-key", false)]
    [InlineData("null-key", false)]
    public void TerminalSendingRequiresOneExactNativeRow(string shape, bool matches)
    {
        var letter = Guid.NewGuid();
        var sent = new LetterSending { Date = "17.12.2026", Channel = "Mail",
            Destination = "Бюро 📨", Release = "exports/17" };
        using var rows = new DataTable();
        rows.Columns.Add("date_sent", typeof(DateTime));
        rows.Columns.Add("channel", typeof(string));
        rows.Columns.Add("destination", typeof(string));
        rows.Columns.Add(shape == "wrong-column" ? "unrelated" : "release_path",
            shape == "wrong-type" ? typeof(int) : typeof(string));
        rows.Columns.Add(shape == "file-key" ? "file_id" : "sending_id", typeof(Guid));
        object[] row = [new DateTime(2026, 12, shape == "wrong-day" ? 16 : 17),
            shape == "case" ? "mail" : sent.Channel,
            shape == "null" ? DBNull.Value : shape == "trailing-space" ? sent.Destination + " " : sent.Destination,
            shape == "wrong-type" ? 123 : shape == "different-release" ? "exports/18" : sent.Release,
            shape == "null-key" ? DBNull.Value : shape == "other-letter" ? Guid.NewGuid() : letter];
        if (shape != "empty") rows.Rows.Add(row);
        if (shape == "duplicate") rows.Rows.Add(row);
        using var reader = rows.CreateDataReader();
        Assert.Equal(matches, SqlServerLetters.HasExactSendingAfterImage(reader, letter, sent));
    }
}

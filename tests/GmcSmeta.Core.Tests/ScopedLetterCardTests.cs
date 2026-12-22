using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedLetterCardTests
{
    [Fact]
    public void MissingPhysicalHeaderIsRejectedBeforeOpeningAnyConnection()
    {
        var row = new SqlServerLetters.ObjectLetterHeader("1","01.01.2026","Тема","Адресат","Черновик");
        var cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 2, 1, 123);
        Assert.Throws<SqlWriteDependencyException>(() => {
            _ = SqlServerLetters.ObjectLetterCardAsync("", "", cursor, row, default);
        });
    }

    [Theory]
    [InlineData("same", true)]
    [InlineData("contract-only", true)]
    [InlineData("other-id", false)]
    [InlineData("other-owner", false)]
    [InlineData("other-contract", false)]
    [InlineData("lost-explicit-owner", false)]
    [InlineData("changed-subject", false)]
    [InlineData("changed-native-name", false)]
    [InlineData("wrong-document-filter", false)]
    public void OnlyTheSelectedNativeIdentityAndFieldsCanEnterTheForm(string shape, bool matches)
    {
        var d = new LetterDocument { ObjectId = 7, ContractId = 22, Object = "Объект", Subject = "Тема" };
        if (shape == "contract-only") d.ObjectId = null;
        var header = new SqlServerLetters.ObjectLetterHeader(d.Number,d.Date,d.Subject,d.Recipient,d.Status)
        { Key = new(d.Id,31,7,shape == "wrong-document-filter" ? 23 : 22,d.ObjectId,d.ContractId) };
        if (shape == "other-id") d.Id = Guid.NewGuid();
        if (shape == "other-owner") d.ObjectId++;
        if (shape == "other-contract") d.ContractId++;
        if (shape == "lost-explicit-owner") d.ObjectId = null;
        if (shape == "changed-subject") d.Subject += " ";
        var json = JsonSerializer.Serialize(d, LettersRules.Json);
        LetterDocument Read() => SqlServerLetters.ReadCard(json, header, shape == "changed-native-name" ? "" : d.Object);
        if (matches) Assert.Equal(31L, Read().Revision);
        else Assert.Throws<SqlWriteDependencyException>(() => Read());
    }

    [Theory]
    [InlineData("sent", true)]
    [InlineData("draft", true)]
    [InlineData("additional-file", false)]
    [InlineData("missing-file", false)]
    [InlineData("wrong-hash", false)]
    [InlineData("wrong-order", false)]
    [InlineData("extra-release", false)]
    [InlineData("duplicate-release", false)]
    [InlineData("unregistered-release", false)]
    [InlineData("different-destination", false)]
    [InlineData("undeclared-sending", false)]
    public void DisplayedFilesReleasesAndSendingMustMatchNativeRows(string shape, bool matches)
    {
        var d = new LetterDocument();
        var f = new LetterAttachment { Pages = 2, Path = "files/one.pdf", Title = "Письмо", Sha256 = new('a',64) };
        d.Files.Add(f);
        const string release = "exports/17";
        if (shape != "draft") d.Releases.Add(release);
        var sent = new LetterSending { Date = "12.04.2026", Channel = "ЭДО", Destination = "Адресат", Release = release };
        if (shape is not ("draft" or "undeclared-sending")) d.Sent = sent;

        using var files = new DataTable();
        foreach (var t in new[] { typeof(Guid),typeof(string),typeof(string),typeof(string),typeof(int),
                typeof(string),typeof(bool),typeof(int) }) files.Columns.Add("", t);
        object[] file = [f.Id,f.Title,f.Kind,f.Path,f.Pages,shape == "wrong-hash" ? new string('b',64) : f.Sha256,
            f.Included,shape == "wrong-order" ? 1 : 0];
        if (shape != "missing-file") files.Rows.Add(file);
        if (shape == "additional-file") files.Rows.Add(file);
        using var releases = new DataTable();
        releases.Columns.Add("relative_path",typeof(string));
        if (shape is not ("draft" or "unregistered-release")) releases.Rows.Add(release);
        if (shape == "duplicate-release") releases.Rows.Add(release);
        if (shape == "extra-release") releases.Rows.Add("exports/18");
        using var delivery = new DataTable();
        foreach (var (name,type) in new[]{("date_sent",typeof(DateTime)),("channel",typeof(string)),
                ("destination",typeof(string)),("release_path",typeof(string))}) delivery.Columns.Add(name,type);
        if (shape != "draft") delivery.Rows.Add(LettersRules.ParseDate(sent.Date),sent.Channel,
            shape == "different-destination" ? sent.Destination + " " : sent.Destination,release);
        using var r = new DataTableReader([files,releases,delivery]);
        Assert.Equal(matches, SqlServerLetters.CardChildrenMatch(r, d));
    }
}

using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AgreementPdfRecoveryReadbackTests
{
    private static readonly Guid Epoch = Guid.NewGuid();
    private static readonly SqlServerAgreementFiles.ScopedOriginal Original =
        new(11, 12, "folder", new(Epoch, 100, 90, 2));
    private static readonly SqlServerAgreementFiles.PublishedPdf Pdf =
        new("a.pdf", "folder/a.pdf", "AABB");
    private static readonly SqlServerAgreementFiles.SignedFile Exact =
        new(20, Pdf.Name, Pdf.Path, DateTime.UnixEpoch) { Hash = Pdf.Hash };
    private static SqlServerAgreementFiles.ScopedOriginal Current() =>
        Original with { Cursor = new(Epoch, 101, 90, 2) };

    [Theory]
    [InlineData("exact", true)]
    [InlineData("id", false)]
    [InlineData("agreement", false)]
    [InlineData("role", false)]
    [InlineData("signed", false)]
    [InlineData("name", false)]
    [InlineData("path", false)]
    [InlineData("hash", false)]
    [InlineData("created", false)]
    [InlineData("missing", false)]
    [InlineData("extra", false)]
    public void TerminalProofOnlyAcceptsExactNativeRegisteredRow(string drift, bool expected)
    {
        var original = Exact with { Hash = new string('A', 64) };
        using var rows = new DataTable();
        rows.Columns.Add("id", typeof(long));
        rows.Columns.Add("original_name", typeof(string));
        rows.Columns.Add("file_address", typeof(string));
        rows.Columns.Add("created_utc", typeof(DateTime));
        rows.Columns.Add("sha256", typeof(byte[]));
        rows.Columns.Add("agreement_id", typeof(long));
        rows.Columns.Add("role", typeof(string));
        rows.Columns.Add("signed", typeof(bool));
        if (drift != "missing")
            rows.Rows.Add(drift == "id" ? 21L : original.Id, drift == "name" ? original.Name + " " : original.Name,
                drift == "path" ? original.Path.ToUpperInvariant() : original.Path,
                drift == "created" ? original.CreatedUtc.AddTicks(1) : original.CreatedUtc,
                Convert.FromHexString(drift == "hash" ? new string('B', 64) : original.Hash!),
                drift == "agreement" ? 99L : Original.AgreementId,
                drift == "role" ? "signed_contract " : "signed_contract", drift != "signed");
        if (drift == "extra")
            rows.Rows.Add(original.Id, original.Name, original.Path, original.CreatedUtc,
                Convert.FromHexString(original.Hash!), Original.AgreementId, "signed_contract", true);
        using var reader = rows.CreateDataReader();
        Assert.Equal(expected, SqlServerAgreementFiles.MatchesRegisteredPdf(reader, original, Original.AgreementId));
    }

    [Fact]
    public void SameOwnerExactPdfSurvivesAdditionalPeerVersion()
    {
        var peer = Exact with { Id = 21, Path = "folder/peer.pdf" };
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.Exact,
            SqlAgreementPdfRegisterCommand.AssessReadback(Original, Current(), Pdf, [peer, Exact], out var exact));
        Assert.Same(Exact, exact);
    }

    [Fact]
    public void FreshSameOwnerListCanBeShownWithoutCertifyingOldOrChangedReceipt()
    {
        var restarted = Current() with { Cursor = new(Guid.NewGuid(), 101, 90, 2) };
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.DifferentHistory,
            SqlAgreementPdfRegisterCommand.AssessReadback(Original, restarted, Pdf, [Exact], out var stale));
        Assert.Null(stale);
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.CurrentListDiffers,
            SqlAgreementPdfRegisterCommand.AssessReadback(Original, Current(), Pdf, [], out var missing));
        Assert.Null(missing);
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.CurrentListDiffers,
            SqlAgreementPdfRegisterCommand.AssessReadback(Original, Current(), Pdf, [Exact, Exact with { Id = 21 }], out _));
    }

    [Fact]
    public void MissingDifferentOrPartialOwnerCannotRetirePendingReceipt()
    {
        var partial = Original with { Cursor = new(Epoch, 100, 90, 2, 102, 101, Guid.NewGuid()) };
        foreach (var invalid in new SqlServerAgreementFiles.ScopedOriginal?[] {
            null, Current() with { ObjectId = 99 }, Current() with { AgreementId = 99 }, partial })
            Assert.Throws<SqlWriteDependencyException>(() =>
                SqlAgreementPdfRegisterCommand.AssessReadback(Original, invalid, Pdf, [Exact], out _));
    }
}

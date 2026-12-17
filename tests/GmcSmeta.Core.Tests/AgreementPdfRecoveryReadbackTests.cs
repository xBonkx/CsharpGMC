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
            SqlAgreementPdfRegisterCommand.AssessReadback(Original, Current(), Pdf, Exact, [peer, Exact], out var exact));
        Assert.Same(Exact, exact);
    }

    [Fact]
    public void FreshSameOwnerListCanBeShownWithoutCertifyingOldOrChangedReceipt()
    {
        var restarted = Current() with { Cursor = new(Guid.NewGuid(), 101, 90, 2) };
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.DifferentHistory,
            SqlAgreementPdfRegisterCommand.AssessReadback(Original, restarted, Pdf, Exact, [Exact], out var stale));
        Assert.Null(stale);
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.CurrentListDiffers,
            SqlAgreementPdfRegisterCommand.AssessReadback(Original, Current(), Pdf, Exact, [], out var missing));
        Assert.Null(missing);
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.CurrentListDiffers,
            SqlAgreementPdfRegisterCommand.AssessReadback(Original, Current(), Pdf, Exact, [Exact, Exact with { Id = 21 }], out _));
    }

    [Fact]
    public void MissingDifferentOrPartialOwnerCannotRetirePendingReceipt()
    {
        var partial = Original with { Cursor = new(Epoch, 100, 90, 2, 102, 101, Guid.NewGuid()) };
        foreach (var invalid in new SqlServerAgreementFiles.ScopedOriginal?[] {
            null, Current() with { ObjectId = 99 }, Current() with { AgreementId = 99 }, partial })
            Assert.Throws<SqlWriteDependencyException>(() =>
                SqlAgreementPdfRegisterCommand.AssessReadback(Original, invalid, Pdf, Exact, [Exact], out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SameHashAndPathCannotCertifyAReplacementPhysicalRow(bool differentId)
    {
        var replacement = differentId ? Exact with { Id = Exact.Id + 1 } :
            Exact with { CreatedUtc = Exact.CreatedUtc.AddTicks(1) };
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.CurrentListDiffers,
            SqlAgreementPdfRegisterCommand.AssessReadback(Original, Current(), Pdf, Exact, [replacement], out var exact));
        Assert.Null(exact);
    }

    [Fact]
    public void DirectAckAndJournalRecoveryUseTheSameOwnTerminalPhysicalWitness()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";
        var basis = Original with { Folder = Path.Combine(Path.GetTempPath(), "s1-pdf-owner-"+Guid.NewGuid().ToString("N")) };
        var pdf = new SqlServerAgreementFiles.PublishedPdf("our.pdf",
            Path.Combine(SqlServerAgreementFiles.OwnedSignedFolder(cs, nonce, basis), "copy.pdf"), new string('A', 64));
        var op = Guid.NewGuid();
        var owner = Guid.NewGuid();
        SqlAgreementPdfRegisterCommand Command() => SqlAgreementPdfRegisterCommand.Create(cs, nonce, basis, pdf, op, owner);
        var command = Command();
        var registered = new SqlServerAgreementFiles.SignedFile(20, pdf.Name, pdf.Path, DateTime.UnixEpoch) { Hash = pdf.Hash };
        SqlServerWorkspace.AgreementCardSnapshot Card(params SqlServerAgreementFiles.SignedFile[] rows) =>
            new(default!, default!, null, "", [], "") {
                ScopedPdfHistory = new(basis with { Cursor = new(Epoch, 101, 90, 2) }, rows), SignedLegalFiles = rows
            };
        var receipt = new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var direct = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        var recovered = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt), command.Intent), alreadyRecorded: true);

        // Drive the same private witness setter used only after terminal SQL;
        // the transaction and its ordering are guarded by the source regression.
        var remember = typeof(SqlAgreementPdfRegisterCommand).GetMethod("RememberTerminalRegistration",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(remember);
        remember.Invoke(command, [registered]);
        remember.Invoke(command, [registered with { }]); // same native witness is idempotent.
        var replaced = registered with { Id = 21 };
        var duplicate = Assert.Throws<System.Reflection.TargetInvocationException>(() => remember.Invoke(command, [replaced]));
        Assert.IsType<SqlWriteDependencyException>(duplicate.InnerException);
        Assert.Same(registered, command.RequireReadback(Card(registered), direct));
        Assert.Same(registered, command.RequireReadback(Card(registered), recovered));
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.CurrentListDiffers,
            command.AssessConfirmedReadback(Card(replaced), recovered));
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.CurrentListDiffers,
            command.AssessConfirmedReadback(Card(registered, replaced), recovered));
        Assert.Equal(SqlAgreementPdfRegisterCommand.PdfReadback.PhysicalIdentityUnproven,
            Command().AssessConfirmedReadback(Card(registered), recovered));
        foreach (var state in new[] { SqlWriteExecutionState.ConfirmedFenced, SqlWriteExecutionState.Rejected,
                     SqlWriteExecutionState.Unconfirmed })
            Assert.Throws<InvalidOperationException>(() => command.AssessConfirmedReadback(Card(registered), new(state)));
        Assert.False(Directory.Exists(basis.Folder));
    }
}

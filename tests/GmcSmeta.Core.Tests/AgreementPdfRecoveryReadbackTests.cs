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

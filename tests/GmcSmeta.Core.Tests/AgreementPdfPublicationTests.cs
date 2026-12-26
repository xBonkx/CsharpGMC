using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AgreementPdfPublicationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnavailableSourceDoesNotCreateArchiveOrSubmit(bool locked)
    {
        var root = Directory.CreateTempSubdirectory("gmc-agr-pdf-");
        try
        {
            var source = Path.Combine(root.FullName, "signed.pdf");
            var archive = Path.Combine(root.FullName, "archive");
            using var held = locked ? new FileStream(source, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None) : null;
            var submitted = false;
            var error = Assert.ThrowsAny<IOException>(() => SqlServerAgreementFiles.PublishPdf(7, source, archive,
                _ => submitted = true));
            if (!locked) Assert.Equal(source, Assert.IsType<FileNotFoundException>(error).FileName);
            Assert.False(submitted);
            Assert.False(Directory.Exists(archive));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("registered", true)]
    [InlineData("unconfirmed", true)]
    [InlineData("fenced", true)]
    [InlineData("rejected", false)]
    public void CopyIsHeldForRegistrationButSourceIsReleased(string outcome, bool keep)
    {
        var root = Directory.CreateTempSubdirectory("gmc-agr-pdf-");
        try
        {
            var source = Path.Combine(root.FullName, "signed.pdf");
            var archive = Path.Combine(root.FullName, "archive");
            var bytes = "%PDF-1.7\nsynthetic archive fixture"u8.ToArray();
            File.WriteAllBytes(source, bytes);
            string? copy = null;
            var submissions = 0;
            void Register(SqlServerAgreementFiles.PublishedPdf pdf)
            {
                submissions++;
                copy = pdf.Path;
                Assert.Equal("signed.pdf", pdf.Name);
                Assert.Equal(archive, Path.GetDirectoryName(copy));
                Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), pdf.Hash);
                // No archive destination may be modified between hashing and registration.
                Assert.ThrowsAny<IOException>(() => File.Open(copy, FileMode.Open, FileAccess.Write, FileShare.None).Dispose());
                using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                if (outcome == "unconfirmed") throw new SqlServerAgreementFiles.RegistrationUnconfirmedException(copy, new IOException());
                if (outcome == "fenced") throw new SqlServerAgreementFiles.RegistrationFencedException(copy);
                if (outcome == "rejected") throw new InvalidOperationException("direct rejection");
            }
            var error = Record.Exception(() => SqlServerAgreementFiles.PublishPdf(7, source, archive, Register));
            switch (outcome)
            {
                case "registered": Assert.Null(error); break;
                case "unconfirmed": Assert.IsType<SqlServerAgreementFiles.RegistrationUnconfirmedException>(error); break;
                case "fenced": Assert.IsType<SqlServerAgreementFiles.RegistrationFencedException>(error); break;
                default: Assert.IsType<InvalidOperationException>(error); break;
            }
            Assert.Equal(1, submissions);
            Assert.NotNull(copy);
            Assert.Equal(keep, File.Exists(copy));
            if (keep) Assert.Equal(bytes, File.ReadAllBytes(copy!));
            Assert.Equal(bytes, File.ReadAllBytes(source));
        }
        finally { root.Delete(recursive: true); }
    }
}

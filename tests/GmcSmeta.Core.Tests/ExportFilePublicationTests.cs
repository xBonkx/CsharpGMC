using System.Text;
using GmcSmeta.Core;

namespace GmcSmeta.Core.Tests;

public sealed class ExportFilePublicationTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("gmc-export-test-").FullName;

    [Theory]
    [InlineData(".xlsx")]
    [InlineData(".pdf")]
    public void ReplacesOnlyAfterCompleteRender(string extension)
    {
        var path = Path.Combine(_folder, "report" + extension);
        File.WriteAllText(path, "old");
        ExportFilePublication.Write(path, stream =>
        {
            stream.Write(Encoding.UTF8.GetBytes("new"));
            Assert.Equal("old", File.ReadAllText(path));
        });
        Assert.Equal("new", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartialRenderFailurePreservesDestination(bool existing)
    {
        var path = Path.Combine(_folder, "report.xlsx");
        if (existing) File.WriteAllText(path, "old");
        Assert.Throws<IOException>(() => ExportFilePublication.Write(path, stream =>
        {
            stream.WriteByte(42);
            throw new IOException("injected renderer error");
        }));
        Assert.Equal(existing, File.Exists(path));
        if (existing) Assert.Equal("old", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_folder, ".gmc-export-*"));
    }

    [Fact]
    public void EmptyRenderCannotReplaceFile()
    {
        var path = Path.Combine(_folder, "report.pdf");
        File.WriteAllText(path, "old");
        Assert.Throws<InvalidDataException>(() => ExportFilePublication.WriteBytes(path, Array.Empty<byte>()));
        Assert.Equal("old", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void CanPublishNewFile()
    {
        var path = Path.Combine(_folder, "новый отчёт.xlsx");
        byte[] expected = [1, 2, 3];
        ExportFilePublication.WriteBytes(path, expected);
        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void PublicationFailureDoesNotDeleteExistingDirectory()
    {
        var path = Directory.CreateDirectory(Path.Combine(_folder, "report.xlsx")).FullName;
        var marker = Path.Combine(path, "keep.txt");
        File.WriteAllText(marker, "keep");
        var error = Record.Exception(() => ExportFilePublication.WriteBytes(path, [1, 2, 3]));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.Equal("keep", File.ReadAllText(marker));
        Assert.Empty(Directory.GetFiles(_folder, ".gmc-export-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AbandonedStageNeverPublishes(bool existing)
    {
        var path = Path.Combine(_folder, "report.xlsx");
        if (existing) File.WriteAllText(path, "old");
        using (var prepared = ExportFilePublication.Stage(path, stream => stream.WriteByte(42)))
        {
            Assert.Equal(existing, File.Exists(path));
            if (existing) Assert.Equal("old", File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(_folder, ".gmc-export-*"));
        }
        Assert.Equal(existing, File.Exists(path));
        if (existing) Assert.Equal("old", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_folder, ".gmc-export-*"));
    }

    [Fact]
    public void StagePublishesOnceAndDisposeIsIdempotent()
    {
        var path = Path.Combine(_folder, "report.pdf");
        File.WriteAllText(path, "old");
        using var prepared = ExportFilePublication.Stage(path, stream => stream.WriteByte(42));
        Assert.Equal("old", File.ReadAllText(path));
        prepared.Publish();
        Assert.Throws<ObjectDisposedException>(prepared.Publish);
        prepared.Dispose();
        prepared.Dispose();
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void DisposedStageCannotPublish()
    {
        var path = Path.Combine(_folder, "report.xlsx");
        using var prepared = ExportFilePublication.Stage(path, stream => stream.WriteByte(42));
        prepared.Dispose();
        Assert.Throws<ObjectDisposedException>(prepared.Publish);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void CreateNewPublicationPreservesConcurrentDestination()
    {
        var path = Path.Combine(_folder, "backup.zip");
        using (var prepared = ExportFilePublication.Stage(path, stream => stream.WriteByte(42)))
        {
            File.WriteAllText(path, "other backup");
            Assert.Throws<IOException>(() => prepared.Publish(overwrite: false));
        }
        Assert.Equal("other backup", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData(".xlsx")]
    [InlineData(".pdf")]
    public void LockedWindowsDestinationPreservesOldBytes(string extension)
    {
        // POSIX rename semantics differ from Windows sharing restrictions.
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_folder, "locked" + extension);
        byte[] old = [1, 2, 3, 4];
        byte[] next = [5, 6, 7];
        File.WriteAllBytes(path, old);
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Record.Exception(() => ExportFilePublication.WriteBytes(path, next));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            Assert.Equal(old, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(_folder, ".gmc-export-*"));
        }
        ExportFilePublication.WriteBytes(path, next);
        Assert.Equal(next, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Theory]
    [InlineData(".xlsx")]
    [InlineData(".pdf")]
    public void CancellationAfterPartialRenderKeepsPreviousOutput(string extension)
    {
        var path = Path.Combine(_folder, "cancelled" + extension);
        byte[] old = [8, 9];
        File.WriteAllBytes(path, old);
        Assert.Throws<OperationCanceledException>(() => ExportFilePublication.Write(path, stream =>
        {
            stream.WriteByte(42);
            throw new OperationCanceledException("Synthetic renderer cancellation");
        }));
        Assert.Equal(old, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(_folder));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void IsolatedExportDoesNotReplaceExistingExternalFile()
    {
        var profile = Path.Combine(_folder, "demo");
        Directory.CreateDirectory(profile);
        var external = Path.Combine(_folder, "office.xlsx");
        File.WriteAllText(external, "office");
        Assert.Throws<IOException>(() =>
            ExportFilePublication.StageForIsolatedProfile(profile, external, s => s.WriteByte(1)));
        Assert.Equal("office", File.ReadAllText(external));
        Assert.Empty(Directory.GetFiles(_folder, ".gmc-export-*"));
    }

    [Fact]
    public void IsolatedExportCreatesNewExternalFileButRejectsLateCollision()
    {
        var profile = Path.Combine(_folder, "demo");
        Directory.CreateDirectory(profile);
        var created = Path.Combine(_folder, "new.xlsx");
        using (var prepared = ExportFilePublication.StageForIsolatedProfile(profile, created, s => s.WriteByte(42)))
            prepared.Publish();
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(created));

        var collision = Path.Combine(_folder, "collision.xlsx");
        using (var prepared = ExportFilePublication.StageForIsolatedProfile(profile, collision, s => s.WriteByte(1)))
        {
            File.WriteAllText(collision, "other");
            Assert.Throws<IOException>(prepared.Publish);
        }
        Assert.Equal("other", File.ReadAllText(collision));
        Assert.Empty(Directory.GetFiles(_folder, ".gmc-export-*"));
    }

    [Fact]
    public void IsolatedExportCanReplaceOwnUnredirectedFile()
    {
        var profile = Path.Combine(_folder, "demo");
        Directory.CreateDirectory(profile);
        var path = Path.Combine(profile, "own.xlsx");
        File.WriteAllText(path, "old");
        using (var prepared = ExportFilePublication.StageForIsolatedProfile(profile, path, s => s.WriteByte(42)))
            prepared.Publish();
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("GMC-Smeta-Next")]
    [InlineData("GMC-Smeta")]
    [InlineData("other-demo-profile")]
    public void IsolatedExportRejectsNewFilesInProtectedDataRootBeforeRendering(string child)
    {
        var data = Directory.CreateDirectory(Path.Combine(_folder, "local-data")).FullName;
        var profile = Directory.CreateDirectory(Path.Combine(data, "demo")).FullName;
        var protectedFolder = Directory.CreateDirectory(Path.Combine(data, child)).FullName;
        var target = Path.Combine(protectedFolder, "new.xlsx");
        var rendered = false;
        Assert.Throws<InvalidOperationException>(() =>
            ExportFilePublication.StageForIsolatedProfile(profile, target, s =>
            {
                rendered = true;
                s.WriteByte(42);
            }, data));
        Assert.False(rendered);
        Assert.Empty(Directory.GetFiles(protectedFolder));
    }

    [Fact]
    public void IsolatedExportAllowsOwnProfileWithinProtectedRootAndOrdinaryExternalFolder()
    {
        var data = Directory.CreateDirectory(Path.Combine(_folder, "local-data")).FullName;
        var roaming = Directory.CreateDirectory(Path.Combine(_folder, "roaming-data")).FullName;
        var profile = Directory.CreateDirectory(Path.Combine(data, "demo")).FullName;
        var own = Path.Combine(profile, "own.xlsx");
        File.WriteAllText(own, "old");
        using (var prepared = ExportFilePublication.StageForIsolatedProfile(profile, own,
            s => s.WriteByte(42), data, roaming))
            prepared.Publish();
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(own));

        var ordinary = Directory.CreateDirectory(Path.Combine(_folder, "local-data-documents")).FullName;
        var external = Path.Combine(ordinary, "new.xlsx");
        using (var prepared = ExportFilePublication.StageForIsolatedProfile(profile, external,
            s => s.WriteByte(7), data, roaming))
            prepared.Publish();
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(external));

        Assert.Throws<InvalidOperationException>(() =>
            ExportFilePublication.StageForIsolatedProfile(profile, Path.Combine(roaming, "new.xlsx"),
                s => s.WriteByte(1), data, roaming));
        Assert.Empty(Directory.GetFiles(roaming));
    }

    [Fact]
    public void IsolatedExportRejectsRelativeProtectedRootBeforeRendering()
    {
        var profile = Directory.CreateDirectory(Path.Combine(_folder, "demo")).FullName;
        var target = Path.Combine(_folder, "new.xlsx");
        Assert.Throws<ArgumentException>(() =>
            ExportFilePublication.StageForIsolatedProfile(profile, target, s => s.WriteByte(1), "relative"));
        Assert.False(File.Exists(target));
        Assert.Empty(Directory.GetFiles(_folder, ".gmc-export-*"));
    }

    [Fact]
    public void IsolatedExportRejectsRedirectedExternalAndInternalTargets()
    {
        if (OperatingSystem.IsWindows()) return; // Windows junction fixture requires local acceptance.
        var profile = Path.Combine(_folder, "demo");
        var office = Path.Combine(_folder, "office");
        Directory.CreateDirectory(profile);
        Directory.CreateDirectory(office);
        foreach (var link in new[] { Path.Combine(profile, "redirect"), Path.Combine(_folder, "redirect") })
        {
            Directory.CreateSymbolicLink(link, office);
            Assert.Throws<InvalidOperationException>(() =>
                ExportFilePublication.StageForIsolatedProfile(profile, Path.Combine(link, "new.xlsx"), s => s.WriteByte(1)));
        }
        Assert.Empty(Directory.GetFiles(office));
    }

}

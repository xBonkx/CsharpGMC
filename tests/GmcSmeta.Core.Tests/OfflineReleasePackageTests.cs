using System.IO.Compression;
using System.Security.Cryptography;
using GmcSmeta.Launcher;

namespace GmcSmeta.Core.Tests;

public sealed class OfflineReleasePackageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gmc-offline-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(_root, "source");
    private string Apps => Path.Combine(_root, "apps");
    public OfflineReleasePackageTests()
    {
        Directory.CreateDirectory(Source);
        Directory.CreateDirectory(Apps);
    }

    private void Bundle(string name, string version = "1.28.0", bool valid = true, bool includeSchema = true)
    {
        var path = Path.Combine(Source, name);
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Entry(string file, string value)
            {
                using var writer = new StreamWriter(zip.CreateEntry(file).Open());
                writer.Write(value);
            }
            Entry("GMC-Smeta-Next.exe", "test fixture, not executable");
            Entry(PackageIntegrity.VersionFile, version);
            if (includeSchema) Entry(PackageIntegrity.SchemaFile, "32");
        }
        var hash = valid ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) : new string('0', 64);
        File.AppendAllText(Path.Combine(Source, OfflineReleasePackage.Checksums), hash + "  " + name + "\n");
    }

    [Theory]
    [InlineData(true, "fx")]
    [InlineData(false, "sc")]
    public void InstallsVerifiedBundleWithoutNetwork(bool runtime, string expectedFlavor)
    {
        Bundle(OfflineReleasePackage.Framework);
        Bundle(OfflineReleasePackage.SelfContained);
        var app = OfflineReleasePackage.Install(Source, Apps, runtime, "0.1.6");
        Assert.Equal(expectedFlavor, app.Flavor);
        Assert.Equal("1.28.0", app.Version);
        Assert.True(PackageIntegrity.Verify(app.Directory, app.Version, 32, app.ManifestHash));
        var state = Path.Combine(_root, "installed.txt");
        app.Publish(Apps, state, Path.Combine(_root, "previous-installed.txt"));
        Assert.Equal(app.Exe, InstalledApp.Read(Apps, state)!.Exe);
        Assert.Single(Directory.GetDirectories(Apps));
    }

    [Fact]
    public void MissingRuntimeDoesNotInstallFrameworkOnlyBundle()
    {
        Bundle(OfflineReleasePackage.Framework);
        Assert.Throws<InvalidOperationException>(() => OfflineReleasePackage.Install(Source, Apps, false));
        Assert.Empty(Directory.GetFileSystemEntries(Apps));
    }

    [Fact]
    public void RuntimeCanUseSelfContainedBundle()
    {
        Bundle(OfflineReleasePackage.SelfContained);
        Assert.Equal("sc", OfflineReleasePackage.Install(Source, Apps, true).Flavor);
    }

    [Fact]
    public void DamagedArchiveIsRejected()
    {
        Bundle(OfflineReleasePackage.SelfContained, valid: false);
        Assert.Throws<InvalidOperationException>(() => OfflineReleasePackage.Install(Source, Apps, false));
        Assert.Empty(Directory.GetFileSystemEntries(Apps));
    }

    [Fact]
    public void MissingSchemaIsRejected()
    {
        Bundle(OfflineReleasePackage.SelfContained, includeSchema: false);
        Assert.ThrowsAny<IOException>(() => OfflineReleasePackage.Install(Source, Apps, false));
        Assert.Empty(Directory.GetFileSystemEntries(Apps));
    }

    [Fact]
    public void OlderOfficeReleaseIsRejected()
    {
        Bundle(OfflineReleasePackage.SelfContained, "0.1.5");
        Assert.Throws<InvalidOperationException>(() => OfflineReleasePackage.Install(Source, Apps, false, "0.1.6"));
        Assert.Empty(Directory.GetFileSystemEntries(Apps));
    }

    [Fact]
    public void AmbiguousChecksumIsRejected()
    {
        var hash = new string('a', 64);
        var line = hash + "  " + OfflineReleasePackage.SelfContained + "\n";
        Assert.Null(OfflineReleasePackage.FindUniqueChecksum(line + line, OfflineReleasePackage.SelfContained));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}

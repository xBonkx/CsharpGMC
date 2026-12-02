using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace GmcSmeta.Launcher;

/// <summary>First installation from an explicitly distributed local release bundle.
/// The supplied checksum detects damage; the bundle must come from a trusted source.</summary>
internal static class OfflineReleasePackage
{
    internal const string SelfContained = "GMC-Smeta-Next-win-x64.zip";
    internal const string Framework = "GMC-Smeta-Next-win-x64-fx.zip";
    internal const string Checksums = "SHA256SUMS.txt";

    internal static bool HasBundleFiles(string source) =>
        File.Exists(Path.Combine(source, Checksums)) ||
        File.Exists(Path.Combine(source, SelfContained)) ||
        File.Exists(Path.Combine(source, Framework));

    internal static InstalledApp Install(string source, string apps, bool hasRuntime, string? minimumVersion = null)
    {
        PackageIntegrity.RequirePackageRoot(source);
        PackageIntegrity.RequirePackageRoot(apps);
        var flavor = hasRuntime && File.Exists(Path.Combine(source, Framework)) ? "fx" : "sc";
        var archive = flavor == "fx" ? Framework : SelfContained;
        var archivePath = Path.Combine(source, archive);
        var sumsPath = Path.Combine(source, Checksums);
        if (!File.Exists(archivePath) || !File.Exists(sumsPath))
            throw new InvalidOperationException("Для установки без интернета нужны " + archive + " и SHA256SUMS.txt из одного выпуска.");
        if ((File.GetAttributes(archivePath) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidOperationException("Архив выпуска должен быть обычным файлом.");
        var expected = FindUniqueChecksum(PackageIntegrity.ReadRegularText(sumsPath), archive);
        if (expected is null)
            throw new InvalidOperationException("В локальном комплекте нет однозначной контрольной суммы архива.");

        var staging = Path.Combine(apps, Guid.NewGuid().ToString("N") + ".staging");
        try
        {
            // Hash and extract the same open stream, not a second potentially replaced file.
            using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var actual = Convert.ToHexString(SHA256.HashData(stream));
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Контрольная сумма локального архива не совпадает. Установка отменена.");
            stream.Position = 0;
            Directory.CreateDirectory(staging);
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
                zip.ExtractToDirectory(staging);
            var version = PackageIntegrity.ReadRegularText(Path.Combine(staging, PackageIntegrity.VersionFile)).Trim();
            if (!AppVersion.CanOfferRelease(minimumVersion, version))
                throw new InvalidOperationException("Некорректная или неподдерживаемая версия локального выпуска.");
            var seal = PackageIntegrity.Seal(staging, version);
            if (seal.Schema is not int || !PackageIntegrity.IsHash(seal.ManifestHash))
                throw new InvalidOperationException("В локальном выпуске отсутствуют проверяемые метаданные.");
            var target = InstallDirectoryPublisher.Publish(staging, Path.Combine(apps, version + "-" + flavor), DateTime.UtcNow);
            return new InstalledApp
            {
                Version = version, Flavor = flavor, Directory = target,
                Exe = Path.Combine(target, "GMC-Smeta-Next.exe"), Sha256 = actual,
                PackageSchema = seal.Schema, ManifestHash = seal.ManifestHash,
                InstalledUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
            };
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static string? FindUniqueChecksum(string sums, string archive)
    {
        string? found = null;
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            var separator = line.IndexOf(' ');
            if (separator <= 0 ||
                !string.Equals(line[(separator + 1)..].Trim().TrimStart('*'), archive, StringComparison.OrdinalIgnoreCase))
                continue;
            var hash = line[..separator];
            if (found is not null || !PackageIntegrity.IsHash(hash)) return null;
            found = hash;
        }
        return found;
    }
}

using System.Diagnostics;
using System.IO.Compression;
using GmcSmeta.Core;

namespace GmcSmeta.Launcher;

/// <summary>Установленная рядом с пользователем копия WPF-программы.</summary>
internal sealed partial record InstalledApp
{
    public void Launch(string? connectionString = null, bool autoRestart = false, OfficeRuntimeLaunch? runtime = null,
        bool office=false)
    {
        var start = CreateStartInfo(connectionString, autoRestart, runtime,office);
        StartupTrace.Mark(Flavor == "fx" ? "launcher_app_flavor_fx" : "launcher_app_flavor_sc");
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить установленный EXE.");
        if (StartupTrace.Enabled)
            StartupTrace.Sample("launcher_child_pid", child.Id);
    }
}

/// <summary>Скачивание, распаковка и запуск версии из GitHub Releases.</summary>
internal sealed class AppInstaller
{
    public const string AssetSelfContained = "GMC-Smeta-Next-win-x64.zip";
    public const string AssetFramework = "GMC-Smeta-Next-win-x64-fx.zip";
    public const string AssetLauncher = "GmcSmeta.Launcher.exe";
    public const string AppExeName = "GMC-Smeta-Next.exe";

    private readonly GitHubReleases _releases;
    private readonly AppPaths _paths;
    private readonly ConsoleUi _ui;

    public AppInstaller(GitHubReleases releases, AppPaths paths, ConsoleUi ui)
    {
        _releases = releases;
        _paths = paths;
        _ui = ui;
    }

    public string PreferredFlavor => RuntimeProbe.HasDesktopRuntime10() ? "fx" : "sc";

    public InstalledApp Install(ReleaseInfo release, Action<string>? validateCandidate = null,
        bool allowFramework = true, string? releaseChecksums = null)
    {
        if (!AppVersion.CanOfferRelease(null, release.Version))
            throw new InvalidOperationException("Некорректная версия выпуска.");
        if (_paths.IsDemo) DemoReleasePolicy.RequireSmokeValidator(validateCandidate);
        var preferred = allowFramework ? PreferredFlavor : "sc";
        var asset = release.Assets.FirstOrDefault(a =>
            string.Equals(a.Name, AssetNameFor(preferred), StringComparison.OrdinalIgnoreCase));
        var flavor = preferred;
        if (asset is null)
        {
            // Framework-dependent Win-x64 must never be a fallback without
            // a compatible runtime and (ordinary launcher) verified bootstrap.
            if (preferred != "fx")
                throw new InvalidOperationException("Автономный пакет не найден; запуск неподдерживаемой FX версии запрещён.");
            flavor = "sc";
            asset = release.Assets.FirstOrDefault(a =>
                string.Equals(a.Name, AssetNameFor(flavor), StringComparison.OrdinalIgnoreCase));
            if (asset is null)
                throw new InvalidOperationException(
                    $"в релизе {release.Tag} нет архива программы ({AssetSelfContained} или {AssetFramework}).");
            if (flavor == "sc") _ui.Info("Используется автономный пакет программы.");
            else _ui.Warn($"Сборка «{AssetNameFor(preferred)}» не опубликована — скачиваю «{asset.Name}».");
        }

        string? checksums;
        using (StartupTrace.MeasureElapsed("launcher_checksum_manifest"))
            checksums = releaseChecksums ?? _releases.TryGetChecksums(release);
        var expected = GitHubReleases.FindChecksum(checksums, asset.Name);
        if (!PackageIntegrity.IsHash(expected))
            throw new InvalidOperationException("В выпуске нет SHA-256 для " + asset.Name + ".");
        // Each attempt owns its files; a failed retry must not touch a live
        // installation or another attempt's temporary files.
        var attempt = Guid.NewGuid().ToString("N");
        // A verified release hash identifies an immutable package. Ordinary
        // launches serialize access with the update mutex; demo attempts retain
        // their separate temporary files and validation flow.
        var resume = !_paths.IsDemo && asset.Size > 0;
        var zip = Path.Combine(_paths.Downloads, resume
            ? expected!.ToUpperInvariant() + "-" + flavor + ".partial.zip"
            : attempt + "-" + asset.Name);
        var published = false;
        var target = Path.Combine(_paths.Apps, $"{release.Version}-{flavor}");
        var staging = target + "." + attempt + ".staging";
        try
        {
            _ui.Info($"Файл: {asset.Name}" + (asset.Size > 0 ? $", {asset.Size / 1048576.0:0.0} МБ" : ""));
            string hash;
            using (StartupTrace.MeasureElapsed("launcher_archive_download"))
                hash = _releases.Download(asset, zip, expected, resume);
            _ui.Cancellation.ThrowIfCancellationRequested();

            Directory.CreateDirectory(staging);
            _ui.UpdatePhase($"Подготавливаем версию {release.Version}", "Распаковываем проверенный пакет.");
            _ui.Info("Распаковываю…");
            try
            {
                using (StartupTrace.Measure("launcher_archive_extract"))
                    ZipFile.ExtractToDirectory(zip, staging);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidOperationException("архив повреждён: " + ex.Message);
            }

            if (!File.Exists(Path.Combine(staging, AppExeName)))
                throw new InvalidOperationException($"в архиве нет {AppExeName}.");

            // Establish the seal from the downloaded archive before running a
            // candidate. A smoke process must not redefine the trusted package.
            (int? Schema, string? ManifestHash) seal;
            if (validateCandidate is not null)
            {
                using (StartupTrace.MeasureElapsed("launcher_candidate_validation"))
                    seal = PackageIntegrity.SealAndValidateCandidate(staging, release.Version, validateCandidate);
            }
            else
            {
                using (StartupTrace.MeasureElapsed("launcher_package_seal"))
                    seal = PackageIntegrity.Seal(staging, release.Version);
            }

            _ui.Cancellation.ThrowIfCancellationRequested();
            // Move only to a previously unused folder, then publish the pointer.
            // Never recursively delete an installed version: even a failed
            // deletion can remove DLLs that a running process has not loaded yet.
            using (StartupTrace.Measure("launcher_install_directory_publish"))
                target = InstallDirectoryPublisher.Publish(staging, target, DateTime.UtcNow);
            var installed = new InstalledApp
            {
                Version = release.Version,
                Flavor = flavor,
                Directory = target,
                Exe = Path.Combine(target, AppExeName),
                Sha256 = hash,
                PackageSchema = seal.Schema,
                ManifestHash = seal.ManifestHash,
                InstalledUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
            };
            using (StartupTrace.Measure("launcher_install_pointer_publish"))
            {
                if (_paths.IsDemo)
                    DemoReleasePolicy.PublishVerifiedCandidate(installed, _paths.Apps,
                        _paths.StateFile, _paths.PreviousStateFile);
                else
                    installed.Save(_paths);
            }
            published = true;
            return installed;
        }
        finally
        {
            // Only temporary paths owned by this attempt. Published versions
            // are retained for running sessions and rollback; offline cleanup
            // is intentionally separate from updating.
            TryDeleteDirectory(staging);
            try { if (!resume || published) File.Delete(zip); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static string AssetNameFor(string flavor) =>
        flavor == "fx" ? AssetFramework : AssetSelfContained;

    private static void TryDeleteDirectory(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Обновление самого запускающего EXE проверенным файлом.</summary>
internal static class LauncherSelfUpdate
{
    // Inspect the actual stable executable, never the source stamp of the
    // managed host that it happened to start. Office self-update is bounded
    // to the same standard installation/shortcut used by the bootstrap.
    private static string? SelfPath(AppPaths paths)
    {
        var self = Environment.GetEnvironmentVariable("GMC_SMETA_BOOTSTRAP_PATH")
            ?? Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(self) || !Path.IsPathFullyQualified(self)) return null;
        self = Path.GetFullPath(self);
        if (paths.IsOffice && !string.Equals(self, Path.Combine(paths.Root, OfficeLauncher.FileName), StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.Equals(Path.GetExtension(self), ".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(self) ||
            (File.GetAttributes(self) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
        return self;
    }

    internal static bool CanAdoptFramework(AppPaths paths, string? requiredSourceHash, bool runtimeAvailable)
    {
        if (!runtimeAvailable) return false;
        try
        {
            var self = SelfPath(paths);
            return self is not null && new FileInfo(self).Length < 100 * 1024 &&
                LauncherUpdatePolicy.CanAdoptFramework(true, FileVersionInfo.GetVersionInfo(self).ProductVersion, requiredSourceHash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            System.Security.SecurityException or System.ComponentModel.Win32Exception) { return false; }
    }

    public static bool TryUpdate(GitHubReleases releases, ReleaseInfo release, ConsoleUi ui, AppPaths paths, string? checksums)
    {
        if (Environment.GetEnvironmentVariable("GMC_SMETA_NO_SELF_UPDATE") == "1") return true;
        var asset = release.Assets.FirstOrDefault(a =>
            string.Equals(a.Name, AppInstaller.AssetLauncher, StringComparison.OrdinalIgnoreCase));
        if (asset is null) return true;
        try
        {
            var self = SelfPath(paths);
            if (self is null) return false;
            var actual = FileVersionInfo.GetVersionInfo(self);
            if (!LauncherUpdatePolicy.NeedsDownload(actual.FileVersion,
                    LauncherUpdatePolicy.BootstrapSourceHash(actual.ProductVersion), release.Version, checksums))
            {
                ui.Info("Лаунчер не изменился — повторная загрузка не нужна.");
                return true;
            }
            ui.UpdatePhase("Обновляем лаунчер", $"Версия {release.Version}");
            ui.Step($"Обновляю запускающий EXE до {release.Version}…");
            var expected = GitHubReleases.FindChecksum(checksums, asset.Name);
            // Executables must always have a published checksum, including
            // the non-office launcher.
            if (expected is null)
                throw new InvalidOperationException("В выпуске нет SHA-256 для " + asset.Name + ".");
            var download = self + "." + Guid.NewGuid().ToString("N") + ".new";
            try
            {
                releases.Download(asset, download, expected);
                LauncherBinaryPublisher.Replace(download, self);
            }
            finally
            {
                try { File.Delete(download); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            ui.Info("Запускающий EXE обновлён — новый файл вступит в силу сразу, повторно скачивать не нужно.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            ui.Warn("Не удалось обновить запускающий EXE: " + ex.Message);
            ui.Warn("Программа всё равно запустится; EXE можно обновить позже вручную.");
            return false;
        }
    }

    /// <summary>Убирает файл, оставшийся от прошлого обновления самого себя.</summary>
    public static void CleanupOld(AppPaths paths)
    {
        try
        {
            var self = SelfPath(paths);
            if (string.IsNullOrWhiteSpace(self)) return;
            var backup = Path.GetFullPath(self) + ".old";
            if (File.Exists(backup)) File.Delete(backup);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

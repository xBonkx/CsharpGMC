using System.Diagnostics;
using GmcSmeta.Launcher;
using GmcSmeta.Core;

// A reserved offline release check, before any installation.
// Invalid or mixed arguments cannot fall through to a real application launch.
if (args.Any(a => a.StartsWith(OfficeRuntimePackageCheck.Switch, StringComparison.OrdinalIgnoreCase)))
{
    if (args is not [OfficeRuntimePackageCheck.Switch, var packageDirectory, var bindingSha256])
    {
        Environment.ExitCode = 2;
        return;
    }
    Environment.ExitCode = OfficeRuntimePackageCheck.Run(packageDirectory,bindingSha256);
    return;
}
// The test executable must never fall through into the ordinary launcher.
if (string.Equals(Path.GetFileName(Environment.ProcessPath), "GMC-Smeta-CSharp-Test.exe", StringComparison.OrdinalIgnoreCase) ||
    args.Any(a => a.Equals("--demo-launch", StringComparison.OrdinalIgnoreCase) ||
                  a.Equals("--demo", StringComparison.OrdinalIgnoreCase)))
{
    Environment.ExitCode = 2;
    return;
}

StartupTrace.Mark("launcher_start");
StartupTrace.MarkBuild();

// Скачивает готовую WPF-сборку из GitHub Releases и запускает её.
// Если релиза нет или GitHub недоступен — собирает локальный git-клон (запасной путь).
var options = LaunchOptions.Parse(args);
using var ui = new ConsoleUi(options);

try
{
    if (options.Help)
    {
        LaunchOptions.PrintHelp();
        return;
    }

    var office = OfficeLauncher.IsOfficeExecutable;
    var paths = AppPaths.Create(office);
    if (office && OfficeLauncher.InstallLauncher(paths.Root, args))
        return;
    // Select once for this launch, from the exact standard installation only.
    // Update-only/diagnostic modes still work if the operator must repair config.
    var runtime = OfficeRuntimeLaunch.Read(office && !options.UpdateOnly && !options.Check && !options.Dev, paths.Root);
    void LaunchInstalled(InstalledApp app, bool autoRestart = false) =>
        app.Launch(office && runtime is null ? OfficeLauncher.ConnectionString : null, autoRestart, runtime,office);
    bool FrameworkReady(string? sourceHash) => LauncherSelfUpdate.CanAdoptFramework(paths, sourceHash, RuntimeProbe.HasDesktopRuntime10());
    InstalledApp? LaunchCandidate(InstalledApp? current, string? sourceHash = null) =>
        InstalledApp.SelectLaunchable(current, paths.Apps, paths.PreviousStateFile,
            current?.Flavor != "fx" || FrameworkReady(sourceHash ?? AppVersion.CurrentLauncherSourceHash()), runtime,office);
    var installed = InstalledApp.Load(paths);
    StartupTrace.Mark("launcher_installed_state_read");

    if (options.Rollback)
    {
        if (options.Dev || options.UpdateOnly || options.Check)
            throw new InvalidOperationException("--rollback несовместим с --dev, --update-only и --check.");
        using var rollbackLock = LauncherUpdateLock.TryAcquire();
        if (rollbackLock is null) throw new InvalidOperationException("Обновление уже выполняется.");
        var restored = InstalledApp.Rollback(paths.Apps, paths.StateFile, paths.PreviousStateFile, runtime);
        ui.Done($"Возвращена версия {restored.Version}. Запустите программу с ярлыка. База данных не изменялась.");
        return;
    }

    if (options.Check)
    {
        Console.WriteLine("Запускающий EXE:      " + AppVersion.CurrentLauncher());
        Console.WriteLine("Установленная версия: " + (installed is null ? "нет" : installed.Version + " (" + installed.Flavor + ")"));
        Console.WriteLine("Сборка для этого ПК:  " + (RuntimeProbe.HasDesktopRuntime10() ? "fx — .NET 10 Desktop найден" : "sc — автономная"));
        Console.WriteLine("Каталог установки:    " + paths.Apps);
        return;
    }

    if (options.Dev)
    {
        if (office) throw new InvalidOperationException("Рабочий запуск использует сборки GitHub Releases.");
        RunDevBuild();
        return;
    }

    // Fast path must precede credential resolution, GitHub and runtime probing.
    // The installed version is already validated by InstalledApp.Load.
    if (options.NoUpdate)
    {
        if (options.UpdateOnly)
            throw new InvalidOperationException("--no-update несовместим с --update-only.");
        if (installed is null)
            throw new InvalidOperationException("Программа ещё не установлена. Запустите лаунчер без --no-update для установки.");
        var candidate = LaunchCandidate(installed) ?? throw new InvalidOperationException("FX версия недоступна. Запустите --update-only.");
        ui.Info("Запускаю установленную версию " + candidate.Version + " без проверки GitHub.");
        StartupTrace.Mark("launcher_app_launch_begin");
        LaunchInstalled(candidate);
        StartupTrace.Mark("launcher_app_launch_returned");
        return;
    }

    // The installed build must not wait for GitHub or GCM; only FX needs local runtime probing.
    // A detached worker prepares the next release without restarting this process.
    if (!options.UpdateOnly && LaunchCandidate(installed) is { } fastCandidate)
    {
        if (!ReferenceEquals(fastCandidate, installed))
            ui.Warn("FX версия недоступна; временно запускаю проверенную автономную версию.");
        ui.Info("Запускаю установленную версию " + fastCandidate.Version + "; обновления проверятся в фоне.");
        StartupTrace.Mark("launcher_app_launch_begin");
        LaunchInstalled(fastCandidate, autoRestart: true);
        StartupTrace.Mark("launcher_app_launch_returned");
        if (!TryStartBackgroundUpdate())
            ui.Warn("Фоновая проверка не запущена. Проверка повторится при следующем запуске.");
        return;
    }

    // Never let two workers publish the same installation. A short handoff
    // covers the race between cancelling an old worker and reopening the EXE.
    // The installed application has already been launched on the fast path.
    using var updateLock = LauncherUpdateLock.TryAcquire(TimeSpan.FromSeconds(1));
    installed = InstalledApp.Load(paths);
    if (!options.UpdateOnly && LaunchCandidate(installed) is { } lockedCandidate)
    {
        LaunchInstalled(lockedCandidate, autoRestart: true);
        return;
    }
    if (updateLock is null)
    {
        StartupTrace.Mark("launcher_update_already_running");
        // The original updater is still responsible; no duplicate download,
        // no modal error and no two-minute startup wait.
        if (options.UpdateOnly && !options.BackgroundUpdate)
        {
            ui.Info("Обновление уже выполняется.");
            Environment.ExitCode = 2; // The requested independent check did not run.
        }
        return;
    }

    // A detached updater is never responsible for a first installation.
    if (options.BackgroundUpdate && installed is null) return;

    // A trusted release bundle can be copied to a computer without internet.
    // Never use it to replace an existing or damaged installation pointer.
    if (installed is null && !options.UpdateOnly &&
        !File.Exists(paths.StateFile) && !Directory.Exists(paths.StateFile) &&
        !File.Exists(paths.PreviousStateFile) && !Directory.Exists(paths.PreviousStateFile))
    {
        var source = options.OfflinePackageDirectory ?? Path.GetDirectoryName(Environment.ProcessPath);
        if (source is not null && OfflineReleasePackage.HasBundleFiles(source))
        {
            ui.ShowUpdate("Устанавливаем программу без интернета", "Проверяем локальный комплект выпуска.");
            var packageSourceHash = LauncherUpdatePolicy.SourceHash(PackageIntegrity.ReadRegularText(Path.Combine(source, OfflineReleasePackage.Checksums)));
            installed = OfflineReleasePackage.Install(source, paths.Apps,
                FrameworkReady(packageSourceHash), office ? "0.1.6" : null);
            installed.Save(paths);
            StartupTrace.Mark("launcher_offline_install_end");
            ui.ShowUpdate("Открываем программу", $"Версия {installed.Version}");
            var offlineCandidate = LaunchCandidate(installed, packageSourceHash) ?? throw new InvalidOperationException("FX среда недоступна; запуск отменён.");
            LaunchInstalled(offlineCandidate, autoRestart: true);
            return;
        }
    }

    LauncherSelfUpdate.CleanupOld(paths);

    var repository = Environment.GetEnvironmentVariable("GMC_SMETA_RELEASES");
    if (office || string.IsNullOrWhiteSpace(repository)) repository = GitHubReleases.DefaultRepository;

    // Cache only successful processing of an exact installed state. No credentials or asset URLs are stored.
    var cachePath = Path.Combine(paths.Root, "release-check.json");
    string preferredFlavor;
    using (StartupTrace.Measure("launcher_runtime_probe"))
        preferredFlavor = FrameworkReady(AppVersion.CurrentLauncherSourceHash()) ? "fx" : "sc";
    ReleaseCheckKey Key(InstalledApp app) => new(repository!, app.Version, app.Flavor, app.Exe,
        app.InstalledUtc, AppVersion.CurrentLauncher(), preferredFlavor,
        Environment.GetEnvironmentVariable("GMC_SMETA_NO_SELF_UPDATE") == "1");
    var cached = options.BackgroundUpdate && installed is not null
        ? ReleaseCheckCache.Load(cachePath, Key(installed)) : null;
    // Every launch revalidates the release in the background. The cache supplies
    // only an ETag; it must not hide a release published seconds after the last check.

    StartupTrace.Mark("launcher_auth_begin");
    var tokenSource = "";
    var token = office ? null : GitHubAuth.Resolve(out tokenSource);
    StartupTrace.Mark("launcher_auth_end");
    if (token is not null)
        ui.Info("Доступ к GitHub: " + tokenSource);

    using var releases = new GitHubReleases(repository, token, ui);
    ReleaseInfo? release = null;
    string? updateError = null;
    string? responseEtag = null;
    if (!options.NoUpdate)
    {
        if (installed is null)
            ui.ShowUpdate("Проверяем доступность программы", "Получаем сведения о выпуске.");
        ui.Step($"1/3  Проверяю обновления на GitHub ({repository})…");
        StartupTrace.Mark("launcher_release_check_begin");
        release = releases.TryGetLatest(cached?.ETag, out responseEtag, out var notModified, out updateError);
        ui.Cancellation.ThrowIfCancellationRequested();
        StartupTrace.Mark("launcher_release_check_end");
        if (updateError is not null) StartupTrace.Mark("launcher_release_check_failed");
        if (notModified && cached is not null && installed is not null)
        {
            ReleaseCheckCache.Save(cachePath, Key(installed), responseEtag, DateTimeOffset.UtcNow);
            StartupTrace.Mark("launcher_release_check_not_modified");
            return;
        }
    }

    if (release is not null && !AppVersion.CanOfferRelease(installed?.Version, release.Version))
    {
        updateError = $"Версия выпуска {release.Version} некорректна или старше установленной версии {installed?.Version ?? "—"}. Установка отменена.";
        release = null;
    }

    if (options.BackgroundUpdate && release is not null && installed?.IsBlockedRelease(release.Version) == true)
    {
        // Explicit --update-only can retry; unattended checks wait for a newer release.
        ReleaseCheckCache.Save(cachePath, Key(installed), responseEtag, DateTimeOffset.UtcNow);
        ui.Info("Автообновление пропущено: ранее выполнен возврат версии.");
        return;
    }

    string? selectedReleaseSourceHash = null;
    if (options.UpdateOnly && release is null && updateError is not null)
        throw new InvalidOperationException("Не удалось проверить обновления: " + updateError);

    if (release is not null)
    {
        if (office && !OfficeLauncher.SupportsOfficeRelease(release.Version))
            throw new InvalidOperationException("Рабочая сборка ожидает опубликованный выпуск v0.1.6 или новее.");
        // A legacy tiny bootstrap does not understand an FX pointer. Update
        // that actual executable first and verify its source stamp before FX.
        var releaseChecksums = releases.TryGetChecksums(release);
        selectedReleaseSourceHash = LauncherUpdatePolicy.SourceHash(releaseChecksums);
        StartupTrace.Mark("launcher_self_update_begin");
        ui.Cancellation.ThrowIfCancellationRequested();
        var launcherReady = LauncherSelfUpdate.TryUpdate(releases, release, ui, paths, releaseChecksums);
        ui.Cancellation.ThrowIfCancellationRequested();
        StartupTrace.Mark("launcher_self_update_end");
        var allowFramework = launcherReady && FrameworkReady(selectedReleaseSourceHash);
        preferredFlavor = allowFramework ? "fx" : "sc";
        var installer = new AppInstaller(releases, paths, ui);
        var preferredAsset = AppInstaller.AssetNameFor(preferredFlavor);
        var flavorMismatch = release.Assets.Any(a =>
                string.Equals(a.Name, preferredAsset, StringComparison.OrdinalIgnoreCase)) &&
            installed is not null &&
            !string.Equals(installed.Flavor, preferredFlavor, StringComparison.OrdinalIgnoreCase);
        var appUpdated = installed is null ||
            AppVersion.IsOlder(installed.Version, release.Version) ||
            flavorMismatch ||
            !File.Exists(installed.Exe);
        if (appUpdated)
        {
            ui.ShowUpdate($"Загружаем версию {release.Version}", options.BackgroundUpdate
                ? "Программа продолжит работать до завершения загрузки и текущих операций."
                : "Проверяем пакет обновления.");
            ui.Step($"2/3  Устанавливаю версию {release.Version}…");
            StartupTrace.Mark("launcher_install_begin");
            installed = installer.Install(release, allowFramework: allowFramework, releaseChecksums: releaseChecksums);
            StartupTrace.Mark("launcher_install_end");
            ui.Info("Установлено в " + installed.Directory);
        }
        else
        {
            ui.Step($"2/3  Установлена последняя версия {release.Version}.");
        }

        if (launcherReady && installed is not null)
            ReleaseCheckCache.Save(cachePath, Key(installed), responseEtag, DateTimeOffset.UtcNow);
        if (options.BackgroundUpdate && appUpdated)
            ui.FinishUpdate($"Версия {release.Version} готова", "Новый запуск откроет обновление. Автоперезапуск используется только в режиме, где он безопасен.");
    }
    else if (installed is not null)
    {
        ui.Warn("Обновление не проверено: " + (options.NoUpdate ? "проверка отключена (--no-update)" : updateError));
        ui.Warn("Запускаю установленную версию " + installed.Version + ".");
    }

    if (installed is not null && File.Exists(installed.Exe))
    {
        if (options.UpdateOnly)
        {
            ui.Done($"Готово — установлена версия {installed.Version}. Запуск пропущен (--update-only).");
            return;
        }
        var finalCandidate = LaunchCandidate(installed, selectedReleaseSourceHash) ??
            throw new InvalidOperationException("FX версия недоступна; нет проверенного автономного пакета. Запуск отменён.");
        ui.ShowUpdate("Открываем программу", $"Версия {finalCandidate.Version}");
        ui.Step("3/3  Запускаю программу…");
        StartupTrace.Mark("launcher_app_launch_begin");
        LaunchInstalled(finalCandidate, autoRestart: true);
        StartupTrace.Mark("launcher_app_launch_returned");
        Console.WriteLine();
        ui.Done($"Готово — версия {finalCandidate.Version} запущена. Это окно можно закрыть.");
        return;
    }

    // Ни релиза, ни установленной копии — пробуем локальную сборку.
    if (office || options.UpdateOnly)
        throw new InvalidOperationException("На этом компьютере нет установленной версии ГМЦ-Сметы. " +
            "Для первого запуска без интернета скопируйте рядом с актуальным лаунчером архив программы и SHA256SUMS.txt из одного выпуска. " +
            (updateError ?? "GitHub Releases не вернул подходящий выпуск."));
    ui.Warn("Готовой сборки нет. Пробую собрать локальный git-клон.");
    RunDevBuild();
}
catch (Exception) when (ui.Cancellation.IsCancellationRequested)
{
    StartupTrace.Mark("launcher_update_cancelled");
    // The next launch can take the lock and reuse the partial archive.
}
catch (Exception ex)
{
    StartupTrace.Mark("launcher_error");
    ui.Failure(ex.Message);
    Environment.ExitCode = 1;
}
return;

void RunDevBuild()
{
    var repo = DevBuild.FindRepository();
    if (repo is null)
        throw new InvalidOperationException(
            "Не найден ни релиз на GitHub, ни локальный репозиторий с GmcSmeta.slnx. " +
            "Проверьте интернет и токен GitHub либо запустите EXE из папки репозитория.");
    ui.Info("Токен и GitHub не используются: сборка из " + repo);
    DevBuild.Run(ui, repo);
    Console.WriteLine();
    ui.Done("Готово — программа запущена из локальной сборки. Это окно можно закрыть.");
    Thread.Sleep(1200);
}

bool TryStartBackgroundUpdate()
{
    var executable = Environment.ProcessPath;
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        return false;
    try
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        start.ArgumentList.Add("--background-update");
        using var worker = Process.Start(start);
        return worker is not null;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
    {
        return false;
    }
}

internal sealed class LaunchOptions
{
    public bool NoUpdate { get; private init; }
    public bool Dev { get; private init; }
    public bool Check { get; private init; }
    public bool Help { get; private init; }
    public bool UpdateOnly { get; private init; }
    public bool BackgroundUpdate { get; private init; }
    public bool Rollback { get; private init; }
    public string? OfflinePackageDirectory { get; private init; }

    public static LaunchOptions Parse(string[] args)
    {
        var noUpdate = Environment.GetEnvironmentVariable("GMC_SMETA_NO_UPDATE") == "1";
        var dev = false;
        var check = false;
        var help = false;
        var updateOnly = false;
        var backgroundUpdate = false;
        var rollback = false;
        string? offlinePackageDirectory = null;
        foreach (var argument in args)
        {
            if (argument.StartsWith("--offline-package-dir=", StringComparison.OrdinalIgnoreCase))
            {
                offlinePackageDirectory = Path.GetFullPath(argument["--offline-package-dir=".Length..]);
                continue;
            }
            switch (argument.Trim().ToLowerInvariant())
            {
                case "--no-update":
                case "-n":
                    noUpdate = true;
                    break;
                case "--rollback":
                    rollback = true;
                    break;
                case "--update-only":
                    updateOnly = true;
                    break;
                case "--background-update":
                    updateOnly = true;
                    backgroundUpdate = true;
                    break;
                case "--dev":
                    dev = true;
                    break;
                case "--check":
                    check = true;
                    break;
                case "--help":
                case "-h":
                case "/?":
                    help = true;
                    break;
            }
        }
        return new LaunchOptions { NoUpdate = noUpdate, Dev = dev, Check = check, Help = help, UpdateOnly = updateOnly, BackgroundUpdate = backgroundUpdate, Rollback = rollback, OfflinePackageDirectory = offlinePackageDirectory };
    }

    public static void PrintHelp()
    {
        Console.WriteLine("ГМЦ-Смета — обновление и запуск");
        Console.WriteLine();
        Console.WriteLine("Без параметров: сразу запускает установленную версию, а обновление готовит в фоне.");
        Console.WriteLine("Если программа не установлена, использует локальный комплект выпуска или скачивает релиз GitHub Releases.");
        Console.WriteLine();
        Console.WriteLine("  --check       показать версии и ничего не запускать");
        Console.WriteLine("  --no-update   запустить уже установленную версию без обращения к GitHub");
        Console.WriteLine("  --update-only скачать/обновить версию и не запускать программу");
        Console.WriteLine("  --rollback    вернуть предыдущую проверенную версию с той же схемой БД, без запуска");
        Console.WriteLine("  --dev         собрать локальный git-клон через .NET SDK вместо релиза");
        Console.WriteLine("  --help        эта справка");
        Console.WriteLine();
        Console.WriteLine("Переменные среды:");
        Console.WriteLine("  GMC_SMETA_RELEASES=owner/repo  источник релизов (по умолчанию xBonkx/CsharpGMC)");
        Console.WriteLine("  GMC_SMETA_TOKEN=...            токен GitHub для закрытого репозитория");
        Console.WriteLine("  GMC_SMETA_NO_UPDATE=1          не проверять обновления");
        Console.WriteLine("  GMC_SMETA_NO_SELF_UPDATE=1     не обновлять сам запускающий EXE");
        Console.WriteLine("  GMC_SMETA_STARTUP_TRACE_DIR=...  каталог CSV замеров запуска (необязательно)");
    }
}

internal sealed class LauncherUpdateLock : IDisposable
{
    private readonly Mutex _mutex;
    private LauncherUpdateLock(Mutex mutex) => _mutex = mutex;

    public static LauncherUpdateLock? TryAcquire(TimeSpan? timeout = null)
    {
        var mutex = new Mutex(false, @"Local\GmcSmetaNextLauncherUpdate");
        bool acquired;
        try { acquired = mutex.WaitOne(timeout ?? TimeSpan.Zero); }
        catch (AbandonedMutexException) { acquired = true; }
        catch
        {
            mutex.Dispose();
            throw;
        }
        if (!acquired)
        {
            mutex.Dispose();
            return null;
        }
        return new LauncherUpdateLock(mutex);
    }

    public void Dispose()
    {
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}

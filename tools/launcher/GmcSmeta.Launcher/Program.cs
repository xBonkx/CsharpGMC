using System.Diagnostics;
using GmcSmeta.Launcher;
using GmcSmeta.Core;

// The test executable must never fall through into the ordinary launcher.
if (DemoReleasePolicy.IsDemoEntry(args, Path.GetFileName(Environment.ProcessPath)))
{
    Environment.ExitCode = DemoLauncher.Run(args);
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
    var installed = InstalledApp.Load(paths);
    StartupTrace.Mark("launcher_installed_state_read");

    if (options.Rollback)
    {
        if (options.Dev || options.UpdateOnly || options.Check)
            throw new InvalidOperationException("--rollback несовместим с --dev, --update-only и --check.");
        using var rollbackLock = LauncherUpdateLock.TryAcquire();
        if (rollbackLock is null) throw new InvalidOperationException("Обновление уже выполняется.");
        var restored = InstalledApp.Rollback(paths.Apps, paths.StateFile, paths.PreviousStateFile);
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
        ui.Info("Запускаю установленную версию " + installed.Version + " без проверки GitHub.");
        StartupTrace.Mark("launcher_app_launch_begin");
        installed.Launch(office ? OfficeLauncher.ConnectionString : null);
        StartupTrace.Mark("launcher_app_launch_returned");
        return;
    }

    // The installed, validated build must not wait for GitHub, GCM, or runtime probing.
    // A detached worker prepares the next release without restarting this process.
    if (installed is not null && !options.UpdateOnly)
    {
        ui.Info("Запускаю установленную версию " + installed.Version + "; обновления проверятся в фоне.");
        StartupTrace.Mark("launcher_app_launch_begin");
        installed.Launch(office ? OfficeLauncher.ConnectionString : null, autoRestart: true);
        StartupTrace.Mark("launcher_app_launch_returned");
        if (!TryStartBackgroundUpdate())
            ui.Warn("Фоновая проверка не запущена. Проверка повторится при следующем запуске.");
        return;
    }

    // Install/state files must never be modified by two launcher instances at once.
    // Contention is normal: duplicate background checks are discarded, and a
    // foreground first launch can join the installation already in progress.
    using var immediateLock = LauncherUpdateLock.TryAcquire();
    if (immediateLock is null && options.BackgroundUpdate) return;

    if (immediateLock is null && !options.UpdateOnly)
        ui.ShowUpdate("Подготавливаем программу", "Другой запуск уже устанавливает программу. Дожидаемся завершения установки.");

    using var waitedLock = immediateLock is null
        ? LauncherUpdateLock.TryAcquire(TimeSpan.FromMinutes(2))
        : null;

    // Another worker may have finished between the fast-path state read
    // and lock acquisition. Never make install decisions using that old state.
    installed = InstalledApp.Load(paths);

    // A validated package is safe to launch even if the updater is still
    // finishing its work; packages are installed side-by-side.
    if (!options.UpdateOnly && installed is not null)
    {
        ui.ShowUpdate("Открываем программу", $"Версия {installed.Version}");
        StartupTrace.Mark("launcher_app_launch_begin");
        installed.Launch(office ? OfficeLauncher.ConnectionString : null, autoRestart: true);
        StartupTrace.Mark("launcher_app_launch_returned");
        return;
    }

    if (immediateLock is null && waitedLock is null)
    {
        StartupTrace.Mark("launcher_update_lock_timeout");
        if (options.UpdateOnly)
        {
            ui.Warn("Другая проверка обновлений ещё выполняется. Повторная проверка не запущена.");
            Environment.ExitCode = 2;
            return;
        }
        // The original foreground installer owns the first launch. Do not
        // display a second error or run a partially extracted package.
        ui.Warn("Установка продолжается в другом окне. Повторный запуск пропущен.");
        Environment.ExitCode = 2;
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
            installed = OfflineReleasePackage.Install(source, paths.Apps,
                RuntimeProbe.HasDesktopRuntime10(), office ? "0.1.6" : null);
            installed.Save(paths);
            StartupTrace.Mark("launcher_offline_install_end");
            ui.ShowUpdate("Открываем программу", $"Версия {installed.Version}");
            installed.Launch(office ? OfficeLauncher.ConnectionString : null, autoRestart: true);
            return;
        }
    }

    LauncherSelfUpdate.CleanupOld();

    var repository = Environment.GetEnvironmentVariable("GMC_SMETA_RELEASES");
    if (office || string.IsNullOrWhiteSpace(repository)) repository = GitHubReleases.DefaultRepository;

    // Cache only successful processing of an exact installed state. No credentials or asset URLs are stored.
    var cachePath = Path.Combine(paths.Root, "release-check.json");
    string preferredFlavor;
    using (StartupTrace.Measure("launcher_runtime_probe"))
        preferredFlavor = RuntimeProbe.HasDesktopRuntime10() ? "fx" : "sc";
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

    if (options.UpdateOnly && release is null && updateError is not null)
        throw new InvalidOperationException("Не удалось проверить обновления: " + updateError);

    if (release is not null)
    {
        if (office && !OfficeLauncher.SupportsOfficeRelease(release.Version))
            throw new InvalidOperationException("Рабочая сборка ожидает опубликованный выпуск v0.1.6 или новее.");
        var installer = new AppInstaller(releases, paths, ui);
        var preferredAsset = AppInstaller.AssetNameFor(installer.PreferredFlavor);
        var flavorMismatch = release.Assets.Any(a =>
                string.Equals(a.Name, preferredAsset, StringComparison.OrdinalIgnoreCase)) &&
            installed is not null &&
            !string.Equals(installed.Flavor, installer.PreferredFlavor, StringComparison.OrdinalIgnoreCase);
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
            installed = installer.Install(release);
            StartupTrace.Mark("launcher_install_end");
            ui.Info("Установлено в " + installed.Directory);
        }
        else
        {
            ui.Step($"2/3  Установлена последняя версия {release.Version}.");
        }

        StartupTrace.Mark("launcher_self_update_begin");
        var launcherReady = LauncherSelfUpdate.TryUpdate(releases, release, ui);
        StartupTrace.Mark("launcher_self_update_end");
        if (launcherReady && installed is not null)
            ReleaseCheckCache.Save(cachePath, Key(installed), responseEtag, DateTimeOffset.UtcNow);
        if (options.BackgroundUpdate && appUpdated)
            ui.FinishUpdate($"Версия {release.Version} готова", "Программа с поддержкой автоперезапуска откроет новую версию автоматически после завершения операций.");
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
        ui.ShowUpdate("Открываем программу", $"Версия {installed.Version}");
        ui.Step("3/3  Запускаю программу…");
        StartupTrace.Mark("launcher_app_launch_begin");
        installed.Launch(office ? OfficeLauncher.ConnectionString : null, autoRestart: true);
        StartupTrace.Mark("launcher_app_launch_returned");
        Console.WriteLine();
        ui.Done($"Готово — версия {installed.Version} запущена. Это окно можно закрыть.");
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

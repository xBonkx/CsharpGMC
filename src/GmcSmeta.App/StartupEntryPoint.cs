using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Demo;
using GmcSmeta.RuntimeLaunch;

namespace GmcSmeta.App;

/// <summary>Same WPF Application startup sequence as the generated entry point,
/// with opt-in measurements around resources loaded before OnStartup.</summary>
internal static class StartupEntryPoint
{
    [STAThread]
    public static int Main()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).ToArray();
#if S01_STRICT_TEST
        const bool strict = true;
#else
        var strict = Environment.GetEnvironmentVariable(SqlStrictMetaRevGuard.Switch) == "1";
#endif
        IDisposable? strictGuard;
        try { strictGuard = CreateStrictGuard(args, strict); }
        catch
        {
            Console.Error.WriteLine("S01_STRICT_META_REV: invalid owned test target; startup rejected.");
            return 2;
        }
        using var strictLifetime = strictGuard;
        if (strict && strictGuard is null)
        {
            Console.Error.WriteLine("S01_STRICT_META_REV requires an explicit owned S01 launch; legacy launch rejected.");
            return 2;
        }
        if (SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested(args))
        {
            if (SqlRuntimeAdmission.TryParse(args, out var deployment, out var runtimeEpoch,out var contractVersion))
                return RunRuntimeApplication(deployment!, runtimeEpoch,contractVersion);
            if (SqlWorkspaceStartupAdmission.TryParseOwnedLaunch(args, out var nonce, out var epoch))
                return RunOwnedApplication(nonce!, epoch);
            return OwnedWorkspaceStartupProbe.Run(args);
        }
        var demo = DemoMode.IsRequested(args);
        var smoke = DemoMode.IsSmokeRequested(args);
        try
        {
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            RequireExplicitHomeRuntimeLaunch();
            // Old Office launcher starts the new executable without runtime args.
            // Never use inherited legacy connection settings for a released S-01 app.
            if (!demo && TryReadOfficeReleaseProfile(args, localData) is { } profile)
            {
                // The old application may already have closed for a background
                // updater restart. Wait for that exact process before any SQL
                // admission; no inherited legacy connection or retry is used.
                if (!UpdateRestartCoordinator.WaitForPreviousProcess(args))
                    throw new InvalidOperationException("Предыдущий процесс не завершился. Откройте программу с ярлыка после его закрытия.");
                profile.ApplyEnvironment((key, value) => Environment.SetEnvironmentVariable(key, value));
                var runtimeArgs = profile.Arguments;
                if (!SqlRuntimeAdmission.TryParse(runtimeArgs, out var deployment, out var epoch, out var version))
                    throw new InvalidOperationException("Некорректная настройка запуска S-01.");
                // The owned shell intentionally starts at its admitted home;
                // the old optional --open ID is not a trusted navigation lease.
                return RunRuntimeApplication(deployment!, epoch, version, runtimeArgs, args);
            }
            DemoMode.RequireNotOwnedShellInstallation(localData, Environment.ProcessPath, AppContext.BaseDirectory);
            DemoMode.RequireExplicitLaunch(args, localData, Environment.ProcessPath);
            if (demo)
            {
                DemoMode.ConfigureProcess(args);
                if (smoke) DemoMode.ResetSmokeReport();
            }
        }
        catch (Exception ex)
        {
            if (smoke) DemoMode.ReportSmokeFailure("configure-demo", ex);
            else MessageBox.Show(ex.Message, "ГМЦ-Смета — ТЕСТ", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
        return RunApplication();
    }

    // The home updater deliberately produces ordinary Release binaries, but
    // publishes them with a unique installation manifest for the explicit
    // S-01 runtime launcher. Opening one directly must not become legacy.
    // These are only refusal markers, never a source of runtime credentials.
    private static void RequireExplicitHomeRuntimeLaunch()
    {
        var directory=Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        var marker=Path.Combine(directory,"gmc-s01-build.json");
        var programData=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var home=string.IsNullOrWhiteSpace(programData)?null:Path.Combine(programData,"GmcSmetaS01Home");
        bool Same(string? left,string? right)=>string.Equals(left,right,StringComparison.OrdinalIgnoreCase);
        var installed=home is not null && (Same(directory,home) || Same(directory,Path.Combine(home,"app")) ||
            Same(Path.GetDirectoryName(directory),Path.Combine(home,"versions")));
        // A copied home build retains its marker. Even a damaged marker
        // cannot authorize fallback to the old writer.
        if(installed || File.Exists(marker) || Directory.Exists(marker))
            throw new InvalidOperationException("Эта сборка предназначена для S-01. Запустите ярлык «ГМЦ-Смета S01», а не EXE из папки сборки. Обычный режим не запущен.");
    }

    private static OfficeRuntimeLaunchProfile? TryReadOfficeReleaseProfile(string[] args, string localData)
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        var marker = Path.Combine(directory, OfficeRuntimeLaunchProfile.RequiredFile);
        static bool Present(string path)
        {
            try { _ = File.GetAttributes(path); return true; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }
#if S01_OFFICE_RELEASE
        const bool required = true;
#else
        var required = Present(marker) || Present(Path.Combine(directory, "GmcSmeta.RuntimeSetup.exe"));
#endif
        if (!required) return null;
        const string message = "Для рабочей версии S-01 нужна одобренная настройка runtime-launch.json в рабочем лаунчере. Старый режим не запущен.";
        if (!OfficeRuntimeLaunchProfile.IsOfficeTransitionArguments(args) || string.IsNullOrWhiteSpace(localData))
            throw new InvalidOperationException(message);
        var office = Path.Combine(Path.GetFullPath(localData), "GMC-Smeta-Office");
        var apps = Path.Combine(office, "apps");
        if (!string.Equals(Path.GetDirectoryName(directory), apps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(message);
        try
        {
            OfficeRuntimeLaunchProfile.RequireOrdinaryDirectory(office);
            OfficeRuntimeLaunchProfile.RequireOrdinaryDirectory(apps);
            OfficeRuntimeLaunchProfile.RequireOrdinaryDirectory(directory);
            var attributes = File.GetAttributes(marker);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                new FileInfo(marker).Length is <= 0 or > 256 ||
                !string.Equals(File.ReadAllText(marker).Trim(), OfficeRuntimeLaunchProfile.RequiredMarker, StringComparison.Ordinal))
                throw new InvalidOperationException(message);
            return OfficeRuntimeLaunchProfile.Read(office) ?? throw new InvalidOperationException(message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or NotSupportedException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static IDisposable? CreateStrictGuard(string[] args, bool enabled)
    {
        if (!enabled) return null;
        string? nonce;
        var interactive = SqlWorkspaceStartupAdmission.TryParseOwnedLaunch(args, out nonce, out _);
        if (!interactive && !SqlWorkspaceStartupAdmission.TryParseOwnedProbe(args, out nonce, out _)) return null;
        Action<SqlStrictMetaRevGuard.BlockReport>? notify = null;
#if S01_STRICT_TEST
        if (interactive)
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var shown = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            notify = report =>
            {
                if (dispatcher.HasShutdownStarted || !shown.TryAdd(report.Id, 0)) return;
                _ = dispatcher.BeginInvoke(new Action(() =>
                {
                    if (dispatcher.HasShutdownStarted) return;
                    var message = SqlStrictMetaRevGuard.Error + "\n\nID: " + report.Id +
                        "\n" + report.Site + "\nПричина: " + report.Reason +
                        "\n\nПодробности сохранены в отчёте S-01.";
                    if (Application.Current?.MainWindow is { IsVisible: true } owner)
                        MessageBox.Show(owner, message, "S-01 — SQL заблокирован", MessageBoxButton.OK, MessageBoxImage.Warning);
                    else
                        MessageBox.Show(message, "S-01 — SQL заблокирован", MessageBoxButton.OK, MessageBoxImage.Warning);
                }));
            };
        }
#endif
        return SqlStrictMetaRevGuard.BeginOwned(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")
            ?? throw new InvalidOperationException("Explicit owned S01 fixture required."), nonce!, notify);
    }

    private static int RunOwnedApplication(string nonce, Guid epoch)
    {
        try
        {
            var connectionString = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")
                ?? throw new InvalidOperationException("An explicit owned fixture connection is required.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease = SqlWorkspaceStartupAdmission.OwnedStartupLease
                .ReadForLaunchAsync(connectionString, nonce, epoch, timeout.Token).GetAwaiter().GetResult();
            DemoMode.ConfigureOwnedProcess(lease);
            return RunApplication(lease);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Owned S-01 startup rejected: {ex.GetType().Name}");
            return 1;
        }
    }

    private static int RunRuntimeApplication(string deployment, Guid epoch,int contractVersion,
        string[]? officeLaunchArgs = null, string[]? officeInvocationArgs = null)
    {
        try
        {
            var connectionString = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")
                ?? throw new InvalidOperationException("Explicit runtime SQL connection required.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var lease = SqlWorkspaceStartupAdmission.OwnedStartupLease
                .ReadForRuntimeAsync(connectionString, deployment, epoch, timeout.Token,contractVersion).GetAwaiter().GetResult();
            return RunApplication(lease, officeLaunchArgs, officeInvocationArgs);
        }
        catch (SqlRuntimeClientAccess.AccessException)
        {
            MessageBox.Show("Не удалось подтвердить права SQL для S-01. Попросите администратора проверить " +
                "настройку автоматической выдачи прав, членство в роли gmc_s01_client и явные запреты доступа.",
                "ГМЦ-Смета — доступ к базе", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
        catch (Exception ex)
        {
            // Never disclose credentials or raw server text; no legacy retry.
            Console.Error.WriteLine($"S-01 runtime startup rejected: {ex.GetType().Name}");
            MessageBox.Show("Не удалось подтвердить запуск S-01. Проверьте штатный ярлык и права доступа к базе. " +
                "Программа не перешла в старый режим.", "ГМЦ-Смета — запуск S-01", MessageBoxButton.OK, MessageBoxImage.Warning);
            return 1;
        }
    }

    // Do not touch StartupTrace before the isolated profile has removed inherited trace paths.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunApplication(SqlWorkspaceStartupAdmission.OwnedStartupLease? lease = null,
        string[]? officeLaunchArgs = null, string[]? officeInvocationArgs = null)
    {
        PerformanceDiagnostics.Initialize();
        using var startupEvidence = WpfStartupEvidence.Begin();
        StartupTrace.Mark("app_process_entry");
        StartupTrace.Mark("app_application_ctor_begin");
        App app;
        using (StartupTrace.Measure("app_application_ctor"))
        {
            if (lease is null) app = new App();
            else app = new App(lease, officeLaunchArgs, officeInvocationArgs);
        }
        StartupTrace.Mark("app_application_ctor_end");
        StartupTrace.Mark("app_application_initialize_begin");
        using (StartupTrace.Measure("app_application_initialize"))
            app.InitializeComponent();
        StartupTrace.Mark("app_application_initialize_end");
        if (StartupTrace.Enabled)
            StartupTrace.Sample("app_resource_dictionary_counts",
                app.Resources.Count, app.Resources.MergedDictionaries.Count);
        StartupTrace.Mark("app_run_begin");
        StartupTrace.LiveMark("live_ui_session_start");
        return app.Run();
    }
}

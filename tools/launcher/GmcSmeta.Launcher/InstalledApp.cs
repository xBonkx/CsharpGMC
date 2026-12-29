using System.IO;
using System.Diagnostics;
using System.Text;

namespace GmcSmeta.Launcher;

/// <summary>Atomically published installation pointer. Legacy states can launch,
/// but only a verified package with known schema is eligible for rollback.</summary>
internal sealed partial record InstalledApp
{
    public required string Version { get; init; }
    public required string Flavor { get; init; }
    public required string Directory { get; init; }
    public required string Exe { get; init; }
    public string? Sha256 { get; init; }
    public string InstalledUtc { get; init; } = "";
    public int? PackageSchema { get; init; }
    public string? ManifestHash { get; init; }
    public string? SkipRelease { get; init; }

    public static InstalledApp? Load(AppPaths paths) => Read(paths.Apps, paths.StateFile, allowDemoSeed: paths.IsDemo);

    // Same exact process contract for offline, fast/background and first-install paths.
    internal ProcessStartInfo CreateStartInfo(string? connectionString, bool autoRestart, OfficeRuntimeLaunch? runtime = null,
        bool office = false)
    {
        RequireOfficeBinding(office,runtime);
        runtime?.RequireCompatiblePackage(this);
        var start = new ProcessStartInfo(Exe) { WorkingDirectory = Directory, UseShellExecute = false };
        if (runtime is not null)
            runtime.Apply(start);
        else
        {
            if (connectionString is not null)
                start.Environment["GMC_SMETA_SQL_CONNECTION"] = connectionString;
            start.Environment["GMC_SMETA_AUTO_RESTART"] = autoRestart ? "1" : "0";
        }
        return start;
    }

    // Distinguish the new required Office release from earlier packages
    // that only advertised optional runtime compatibility.
    internal const string OfficeRuntimeRequiredFile=GmcSmeta.RuntimeLaunch.OfficeRuntimeLaunchProfile.RequiredFile;
    internal const string OfficeRuntimeRequiredMarker=GmcSmeta.RuntimeLaunch.OfficeRuntimeLaunchProfile.RequiredMarker;
    internal void RequireOfficeBinding(bool office,OfficeRuntimeLaunch? runtime)
    {
        if(!office)return;
        var marker=Path.Combine(Directory,OfficeRuntimeRequiredFile);
        var setup=Path.Combine(Directory,"GmcSmeta.RuntimeSetup.exe");
        bool Present(string path)
        {
            try{_ = File.GetAttributes(path);return true;}
            catch(FileNotFoundException){return false;}
            catch(DirectoryNotFoundException){return false;}
        }
        const string damaged="Повреждён пакет обязательного запуска S-01. Обновите программу; старый режим не запущен.";
        // The sealed administrative tool is also a transition witness if
        // the required marker is damaged. Do not inspect or run that tool.
        bool required;
        try
        {
            required=Present(marker) || Present(setup);
            if(!required && PackageSchema is int knownSchema && PackageIntegrity.IsHash(ManifestHash))
                required=PackageIntegrity.IsFileInSeal(Directory,Version,knownSchema,ManifestHash,OfficeRuntimeRequiredFile)
                    ?? throw new InvalidOperationException(damaged);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {throw new InvalidOperationException(damaged);}
        if(!required)return;
        if(runtime is null)
            throw new InvalidOperationException("Для рабочей версии S-01 нужна одобренная настройка runtime-launch.json. " +
                "Администратор должен подготовить доступ к базе; старый режим не запущен.");
        try
        {
            if(PackageSchema is not int schema ||
                !PackageIntegrity.VerifySelectedFiles(Directory,Version,schema,ManifestHash,[OfficeRuntimeRequiredFile]) ||
                PackageIntegrity.ReadRegularText(marker).Trim()!=OfficeRuntimeRequiredMarker)
                throw new InvalidOperationException(damaged);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {throw new InvalidOperationException(damaged);}
    }

    internal static InstalledApp? SelectLaunchable(InstalledApp? current, string apps, string previousStateFile,
        bool frameworkReady, OfficeRuntimeLaunch? runtime,bool office=false)
    {
        current?.RequireOfficeBinding(office,runtime);
        if (current is null || current.Flavor != "fx" || frameworkReady) return current;
        // The installed pointer is retained. A previously verified autonomous
        // package may launch while the ordinary updater prepares a usable SC
        // package. Never confuse this with an automatic rollback or legacy mode.
        var previous = Read(apps, previousStateFile);
        if (previous is not { Flavor: "sc" } || current.PackageSchema is not int schema ||
            previous.PackageSchema != schema || !PackageIntegrity.IsHash(previous.Sha256) ||
            !PackageIntegrity.Verify(previous.Directory, previous.Version, schema, previous.ManifestHash)) return null;
        try { runtime?.RequireCompatiblePackage(previous); }
        catch (InvalidOperationException) { return null; }
        return previous;
    }
    internal static InstalledApp? Read(string apps, string stateFile, bool requireExe = true, bool allowDemoSeed = false)
    {
        try
        {
            if (IsUnsafeStateFile(stateFile) || !File.Exists(stateFile)) return null;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var stream = new FileStream(stateFile, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } raw)
            {
                var index = raw.IndexOf('=');
                if (index <= 0) continue;
                if (!values.TryAdd(raw[..index].Trim(), raw[(index + 1)..].Trim())) return null;
            }
            if (!values.TryGetValue("version", out var version) ||
                !AppVersion.CanOfferRelease(null, version) ||
                !values.TryGetValue("flavor", out var flavor) || flavor is not ("fx" or "sc") ||
                !values.TryGetValue("directory", out var directory) ||
                !values.TryGetValue("exe", out var exe) ||
                !Path.IsPathFullyQualified(directory) || !Path.IsPathFullyQualified(exe))
                return null;
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(apps));
            directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            exe = Path.GetFullPath(exe);
            var expected = version + "-" + flavor;
            var folder = Path.GetFileName(directory);
            var suffixed = folder.StartsWith(expected + "-", StringComparison.OrdinalIgnoreCase) &&
                folder.Length == expected.Length + 7 && folder[(expected.Length + 1)..].All(char.IsAsciiDigit);
            var demoSeed = allowDemoSeed && version == "0.0.0" && flavor == "sc" &&
                DemoReleasePolicy.IsSeedFolder(folder);
            if (!Same(Path.GetDirectoryName(directory), root) ||
                !(Same(folder, expected) || suffixed || demoSeed) ||
                !Same(exe, Path.Combine(directory, "GMC-Smeta-Next.exe")) ||
                (requireExe && !File.Exists(exe)) ||
                (System.IO.Directory.Exists(directory) && IsReparse(directory)) ||
                (File.Exists(exe) && IsReparse(exe)))
                return null;
            var sha = values.GetValueOrDefault("sha256");
            var manifest = values.GetValueOrDefault("manifestHash");
            var schemaText = values.GetValueOrDefault("packageSchema");
            var skip = values.GetValueOrDefault("skipRelease");
            int? schema = null;
            if (!string.IsNullOrEmpty(schemaText))
            {
                if (!int.TryParse(schemaText, out var number) || number <= 0) return null;
                schema = number;
            }
            if (demoSeed && (!string.IsNullOrEmpty(sha) || !string.IsNullOrEmpty(manifest) ||
                schema.HasValue || !string.IsNullOrEmpty(skip))) return null;
            if ((!string.IsNullOrEmpty(sha) && !PackageIntegrity.IsHash(sha)) ||
                (!string.IsNullOrEmpty(manifest) && !PackageIntegrity.IsHash(manifest)) ||
                (!string.IsNullOrEmpty(skip) && !AppVersion.CanOfferRelease(null, skip)) ||
                (schema.HasValue != !string.IsNullOrEmpty(manifest))) return null;
            return new InstalledApp
            {
                Version = version, Flavor = flavor, Directory = directory, Exe = exe,
                Sha256 = sha, InstalledUtc = values.GetValueOrDefault("installedUtc") ?? "",
                PackageSchema = schema, ManifestHash = manifest, SkipRelease = skip
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public void Save(AppPaths paths) => Publish(paths.Apps, paths.StateFile, paths.PreviousStateFile, paths.IsDemo);

    internal void Publish(string apps, string stateFile, string previousStateFile, bool allowDemoSeed = false)
    {
        // Validate both destinations before changing either pointer. A known
        // invalid current/previous path must not destroy the rollback history.
        RequireDistinctStatePaths(stateFile, previousStateFile);
        var old = Read(apps, stateFile, allowDemoSeed: allowDemoSeed);
        // Keep the previous pointer before switching. If either write fails,
        // the old current pointer remains usable. Never remove its files.
        if (old is not null && !Same(old.Exe, Exe)) old.Write(previousStateFile);
        Write(stateFile);
    }

    // DEMO recovery is confined to the same apps root and schema. Never publish
    // a damaged current pointer over the verified previous pointer.
    internal static InstalledApp RecoverDemoPrevious(string apps, string stateFile, string previousStateFile,
        string? failedExe = null)
    {
        RequireDistinctStatePaths(stateFile, previousStateFile);
        var previous = Read(apps, previousStateFile, allowDemoSeed: true)
            ?? throw new InvalidOperationException("Нет предыдущей тестовой сборки для восстановления.");
        if (failedExe is not null && Same(previous.Exe, failedExe))
            throw new InvalidOperationException("Предыдущий указатель ведёт к той же тестовой сборке, запуск которой не удался.");
        DemoReleasePolicy.RequireInstalledIntegrity(previous, verifyFiles: true);
        previous.Write(stateFile);
        return previous;
    }

    internal static InstalledApp Rollback(string apps, string stateFile, string previousStateFile, OfficeRuntimeLaunch? runtime = null)
    {
        RequireDistinctStatePaths(stateFile, previousStateFile);
        // The current EXE may have disappeared, but its recorded schema must
        // still be known. An unknown or different schema is not safe to roll back.
        var current = Read(apps, stateFile, requireExe: false);
        var previous = Read(apps, previousStateFile);
        if (current is null || previous is null || Same(current.Exe, previous.Exe) ||
            current.PackageSchema is not int schema || previous.PackageSchema != schema ||
            !AppVersion.CanOfferRelease(previous.Version, current.Version) ||
            !PackageIntegrity.IsHash(previous.Sha256) ||
            !PackageIntegrity.Verify(previous.Directory, previous.Version, schema, previous.ManifestHash))
            throw new InvalidOperationException("Нет проверенной предыдущей версии с той же схемой БД. Возврат отменён.");
        runtime?.RequireCompatiblePackage(previous);
        var rollback = previous with
        {
            SkipRelease = current.Version,
            InstalledUtc = DateTime.UtcNow.ToString("O")
        };
        // One atomic pointer write includes the rejected release, so a detached
        // worker cannot immediately undo a successful rollback.
        rollback.Write(stateFile);
        return rollback;
    }

    internal bool IsBlockedRelease(string offered) =>
        !string.IsNullOrEmpty(SkipRelease) &&
        AppVersion.TryParse(SkipRelease, out var blocked) &&
        AppVersion.TryParse(offered, out var candidate) && candidate <= blocked;

    private void Write(string path)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (IsUnsafeStateFile(path))
            throw new InvalidOperationException("Файл состояния лаунчера не может быть каталогом или перенаправленным путём.");
        var lines = new[]
        {
            "version=" + Version, "flavor=" + Flavor, "directory=" + Directory, "exe=" + Exe,
            "sha256=" + (Sha256 ?? ""), "installedUtc=" + InstalledUtc,
            "packageSchema=" + (PackageSchema?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ""),
            "manifestHash=" + (ManifestHash ?? ""), "skipRelease=" + (SkipRelease ?? "")
        };
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                foreach (var line in lines) writer.WriteLine(line);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            if (IsUnsafeStateFile(path))
                throw new InvalidOperationException("Файл состояния лаунчера изменился на перенаправленный путь.");
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void RequireDistinctStatePaths(string stateFile, string previousStateFile)
    {
        if (Same(Path.GetFullPath(stateFile), Path.GetFullPath(previousStateFile)) ||
            IsUnsafeStateFile(stateFile) || IsUnsafeStateFile(previousStateFile))
            throw new InvalidOperationException("Некорректные пути указателей установки. Операция отменена.");
    }

    private static bool IsUnsafeStateFile(string path)
    {
        try
        {
            return (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool IsReparse(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

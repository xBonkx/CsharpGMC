using System.Diagnostics;
using GmcSmeta.RuntimeLaunch;

namespace GmcSmeta.Launcher;

/// <summary>Launcher package verification and explicit S-01 selection.</summary>
internal sealed class OfficeRuntimeLaunch
{
    internal const string ConfigName = OfficeRuntimeLaunchProfile.ConfigName;
    private readonly OfficeRuntimeLaunchProfile _profile;
    private OfficeRuntimeLaunch(OfficeRuntimeLaunchProfile profile) => _profile = profile;

    internal static OfficeRuntimeLaunch? Read(bool office, string installationRoot) =>
        office && OfficeRuntimeLaunchProfile.Read(installationRoot) is { } profile
            ? new OfficeRuntimeLaunch(profile) : null;

    internal const string CapabilityFile = "s01-runtime-capability.txt";
    internal void RequireCompatiblePackage(InstalledApp app)
    {
        const string message = "Установленная версия не подтверждает S-01. Обновите программу через --update-only; обычный режим не запущен.";
        try
        {
            if (app.PackageSchema != 32 || !PackageIntegrity.IsHash(app.Sha256) ||
                !string.Equals(app.Exe, Path.Combine(app.Directory, "GMC-Smeta-Next.exe"), StringComparison.OrdinalIgnoreCase) ||
                !PackageIntegrity.VerifySelectedFiles(app.Directory, app.Version, 32, app.ManifestHash,
                    [CapabilityFile, PackageIntegrity.VersionFile, PackageIntegrity.SchemaFile, "GMC-Smeta-Next.exe",
                     "GMC-Smeta-Next.dll", "GmcSmeta.Core.dll", "GMC-Smeta-Next.deps.json", "GMC-Smeta-Next.runtimeconfig.json"]))
                throw new InvalidOperationException(message);
            var capability = PackageIntegrity.ReadRegularText(Path.Combine(app.Directory, CapabilityFile))
                .Trim().Replace("\r\n", "\n", StringComparison.Ordinal);
            if (!string.Equals(capability, "GMC-S01-RUNTIME-1\nschema=32\ncontracts=1,2", StringComparison.Ordinal))
                throw new InvalidOperationException(message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(message);
        }
    }
    internal void Apply(ProcessStartInfo start)
    {
        _profile.ApplyEnvironment((key, value) =>
        {
            if (value is null) start.Environment.Remove(key);
            else start.Environment[key] = value;
        });
        foreach (var argument in _profile.Arguments) start.ArgumentList.Add(argument);
    }
}

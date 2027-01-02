using System.Diagnostics;
using System.IO;
using System.Reflection;
using GmcSmeta.Core;
using GmcSmeta.Core.Isolation;

namespace GmcSmeta.App;

/// <summary>Local, explicit opt-in to the existing bounded performance CSV.
/// No database, user credentials or launcher changes. Independent of settings.json
/// so rolling back a client does not invalidate its existing preferences.</summary>
internal static class PerformanceDiagnostics
{
    private static string Root => EstimateUiSettings.CheckProfileDirectory is { } isolated
        ? Path.Combine(isolated, "PerformanceDiagnostics")
        : Path.Combine(IsolatedProfile.LocalData, "GMC-Smeta-Next", "Diagnostics");
    private static string Preference => IsolatedProfile.ProfilePath(Path.Combine(Root, "recording.enabled"));
    internal static string LogDirectory => StartupTrace.LiveInputDirectory ?? IsolatedProfile.ProfilePath(Root);
    internal static bool IsEnabled => StartupTrace.LiveInputEnabled;
    internal static bool HasWriteError => StartupTrace.LiveInputFailed;

    internal static string? SourceCommit(string? version)
    {
        if (version is null) return null;
        var index = version.LastIndexOf('+');
        var commit = index < 0 ? "" : version[(index + 1)..];
        return commit.Length == 40 && commit.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
            ? commit : null;
    }

    private static string? BuildCommit => SourceCommit(typeof(StartupTrace).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    // Called after the real startup path has established its local/isolated profile.
    // Older explicit diagnostic launchers still opt in through the existing env.
    internal static void Initialize()
    {
        try
        {
            if (StartupTrace.LiveInputEnabled || StartupTrace.LiveInputDirectory is not null) return;
            if (File.Exists(Preference) && File.ReadAllText(Preference) == "1" && BuildCommit is { } sha)
                StartupTrace.EnableLiveInput(IsolatedProfile.ProfilePath(Root), sha, retainRecentFiles: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // Diagnostics must not prevent startup.
        }
    }

    internal static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            // Stop even if saving the opt-out subsequently fails.
            StartupTrace.LiveMark("live_ui_session_stop");
            _ = StartupTrace.DisableLiveInput();
            SavePreference(false);
            return;
        }
        var sha = BuildCommit ?? throw new InvalidOperationException("Не удалось определить точную сборку программы.");
        var directory = IsolatedProfile.EnsureProfileDirectory(Root);
        SavePreference(true);
        if (!StartupTrace.EnableLiveInput(directory, sha, retainRecentFiles: true))
            throw new InvalidOperationException("Не удалось включить локальную диагностику.");
        StartupTrace.LiveMark("live_ui_session_start");
    }

    private static void SavePreference(bool enabled)
    {
        var path = Preference;
        var dir = IsolatedProfile.EnsureProfileDirectory(Root);
        var temporary = IsolatedProfile.ProfilePath(Path.Combine(dir, ".recording-" + Guid.NewGuid().ToString("N") + ".tmp"));
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.WriteByte(enabled ? (byte)'1' : (byte)'0');
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static void OpenLogDirectory()
    {
        var directory = IsolatedProfile.EnsureProfileDirectory(LogDirectory);
        using var process = Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
    }
}
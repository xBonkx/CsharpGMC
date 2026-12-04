using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GmcSmeta.Launcher;

internal static class OfficeLauncher
{
    public const string FileName = "GMC-Smeta-CSharp-Start.exe";
    private const string OfficeDatabase = "GmcSmetaPilot_Cutover_20261125";

    public static bool IsOfficeExecutable =>
        string.Equals(Path.GetFileName(Environment.ProcessPath), FileName, StringComparison.OrdinalIgnoreCase);

    private const string NetworkIp = "tcp:192.168.1.46,1433";
    private const string NetworkDns = "tcp:DIMA,1433";

    public static string ConnectionString =>
        string.Equals(Environment.MachineName, "DIMA", StringComparison.OrdinalIgnoreCase)
            ? $@"Server=.\SQLEXPRESS;Database={OfficeDatabase};Integrated Security=true;Encrypt=false;"
            : $"Server={NetworkServer()};Database={OfficeDatabase};Integrated Security=true;Encrypt=true;TrustServerCertificate=false;";

    // Prefer the certificate name where it resolves. The IP endpoint remains
    // the fallback for isolated machines without the DIMA DNS/NetBIOS record.
    private static string NetworkServer()
    {
        try
        {
            if (System.Net.Dns.GetHostAddresses("DIMA").Length > 0) return NetworkDns;
        }
        catch (System.Net.Sockets.SocketException) { }
        catch (ArgumentException) { }
        return NetworkIp;
    }

    public static bool SupportsOfficeRelease(string tag) =>
        Version.TryParse(tag.TrimStart('v'), out var version) && version >= new Version(0, 1, 6);

    public static bool InstallLauncher(string root, string[] arguments)
    {
        // The small Framework entry point owns its stable copy and shortcut.
        // This app-local host must retain its DLLs and shared runtime beside it.
        if (Environment.GetEnvironmentVariable("GMC_SMETA_BUNDLE_HOST") == "1") return false;
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Не найден запускающий EXE.");
        var local = Path.GetFullPath(Path.Combine(root, FileName));
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
            (File.Exists(local) && (File.GetAttributes(local) & FileAttributes.ReparsePoint) != 0))
            throw new InvalidOperationException("Рабочий лаунчер не может использовать перенаправленный путь.");
        if (string.Equals(Path.GetFullPath(executable), local, StringComparison.OrdinalIgnoreCase))
            return false;

        // A fresh download must not replace a launcher that has already updated itself.
        if (!File.Exists(local))
        {
            var temporary = Path.Combine(root, Guid.NewGuid() + ".tmp");
            try
            {
                File.Copy(executable, temporary);
                try { File.Move(temporary, local); }
                catch (IOException) when (File.Exists(local)) { }
            }
            finally { File.Delete(temporary); }
        }

        // Recheck the target after installation, before executing it.
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(local) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Рабочий лаунчер не может использовать перенаправленный путь.");

        var start = new ProcessStartInfo(local)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(local)!
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        // Keep the distribution folder when the launcher copies itself to LocalAppData.
        var source = Path.GetDirectoryName(Path.GetFullPath(executable))!;
        if (!arguments.Any(a => a.StartsWith("--offline-package-dir=", StringComparison.OrdinalIgnoreCase)) &&
            OfflineReleasePackage.HasBundleFiles(source))
            start.ArgumentList.Add("--offline-package-dir=" + source);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Локальный запуск не удался.");
        CreateDesktopShortcut(local);
        return true;
    }

    private static void CreateDesktopShortcut(string launcher)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return;
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!Directory.Exists(desktop)) return;
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            try
            {
                dynamic shortcut = shell.CreateShortcut(Path.Combine(desktop, "ГМЦ-Смета C# (рабочая).lnk"));
                try
                {
                    shortcut.TargetPath = launcher;
                    shortcut.WorkingDirectory = Path.GetDirectoryName(launcher);
                    shortcut.IconLocation = launcher + ",0";
                    shortcut.Save();
                }
                finally { Marshal.FinalReleaseComObject(shortcut); }
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
        {
            Console.WriteLine("Ярлык не создан: " + ex.Message);
        }
    }
}

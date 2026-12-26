// Compiled with the Windows .NET Framework compiler. No .NET 10 installation required.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Bootstrap
{
    private const string Archive = "GMC-Smeta-Next-win-x64.zip";
    private const string Sums = "SHA256SUMS.txt";
    private const string OfficeExe = "GMC-Smeta-CSharp-Start.exe";

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--bootstrap-test")
            {
                SelfTest(args[1]);
                return 0;
            }
            var self = Assembly.GetExecutingAssembly().Location;
            var office = string.Equals(Path.GetFileName(self), OfficeExe, StringComparison.OrdinalIgnoreCase);
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                office ? "GMC-Smeta-Office" : "GMC-Smeta-Next");
            SafeDirectory(root);
            var forwarded = args.ToList();
            var host = InstalledHost(root, office) ?? InstalledHost(root, office, "previous-installed.txt");
            if (host == null)
            {
                var source = Path.GetDirectoryName(self);
                var explicitSource = args.FirstOrDefault(a => a.StartsWith("--offline-package-dir=", StringComparison.OrdinalIgnoreCase));
                if (explicitSource != null) source = explicitSource.Substring("--offline-package-dir=".Length);
                if (!File.Exists(Path.Combine(source, Archive)) || !File.Exists(Path.Combine(source, Sums)))
                {
                    source = Path.Combine(root, "cache", "bootstrap-" + Guid.NewGuid().ToString("N"));
                    SafeDirectory(source);
                    DownloadBundle(source);
                }
                var folder = Path.Combine(root, "bundle-hosts", Guid.NewGuid().ToString("N"));
                ExtractVerified(source, folder);
                host = Path.Combine(folder, office ? OfficeExe : "GmcSmeta.Launcher.exe");
                if (explicitSource == null) forwarded.Add("--offline-package-dir=" + source);
            }
            // Install only this small stable entry point; the host and runtime stay together.
            if (office)
            {
                var local = Path.Combine(root, OfficeExe);
                if (File.Exists(local)) Regular(local);
                if (!string.Equals(Path.GetFullPath(self), local, StringComparison.OrdinalIgnoreCase))
                {
                    Version current;
                    var replace = !File.Exists(local) || !Version.TryParse(FileVersionInfo.GetVersionInfo(local).FileVersion, out current) ||
                        current < Assembly.GetExecutingAssembly().GetName().Version;
                    if (replace)
                    {
                        var temporary = local + "." + Guid.NewGuid().ToString("N") + ".new";
                        File.Copy(self, temporary);
                        if (File.Exists(local)) File.Replace(temporary, local, null);
                        else File.Move(temporary, local);
                    }
                }
                try { Shortcut(local); }
                catch (System.Runtime.InteropServices.COMException) { }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            var start = new ProcessStartInfo(host, string.Join(" ", forwarded.Select(Quote)))
                { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(host) };
            start.EnvironmentVariables["GMC_SMETA_BUNDLE_HOST"] = "1";
            start.EnvironmentVariables["GMC_SMETA_BOOTSTRAP_PATH"] = office ? Path.Combine(root, OfficeExe) : self;
            // A stable parent serializes its lifetime with the child. Background update-only
            // invocations retain their arguments and never start the working application here.
            using (var child = Process.Start(start))
            {
                child.WaitForExit();
                return child.ExitCode;
            }
        }
        catch (Exception ex)
        {
            if (args.Length > 0 && args[0] == "--bootstrap-test")
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
            MessageBox.Show("Не удалось подготовить запуск.\n" + ex.Message, "ГМЦ-Смета", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    private static string InstalledHost(string root, bool office, string stateName = "installed.txt", Func<bool> desktopRuntime = null)
    {
        var state = Path.Combine(root, stateName);
        if (!File.Exists(state)) return null;
        Regular(state);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadAllLines(state))
        {
            var index = line.IndexOf('=');
            if (index <= 0) continue;
            var key = line.Substring(0, index).Trim();
            if (values.ContainsKey(key)) return null;
            values.Add(key, line.Substring(index + 1).Trim());
        }
        string directory, version, flavor;
        Version parsed;
        if (!values.TryGetValue("directory", out directory) || !Path.IsPathRooted(directory) ||
            !values.TryGetValue("version", out version) || !Version.TryParse(version, out parsed) ||
            !values.TryGetValue("flavor", out flavor) || (flavor != "sc" && flavor != "fx")) return null;
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        if (!string.Equals(Path.GetDirectoryName(directory), Path.Combine(root, "apps"), StringComparison.OrdinalIgnoreCase)) return null;
        var name = Path.GetFileName(directory);
        var expected = version + "-" + flavor;
        if (name != expected && !(name.StartsWith(expected + "-", StringComparison.Ordinal) &&
            name.Length == expected.Length + 7 && name.Substring(expected.Length + 1).All(char.IsDigit))) return null;
        SafeExistingPath(directory);
        var host = Path.Combine(directory, office ? OfficeExe : "GmcSmeta.Launcher.exe");
        if (flavor == "sc")
        {
            foreach (var required in new[] { host, Path.Combine(directory, "GmcSmeta.Launcher.dll"), Path.Combine(directory, "hostfxr.dll") })
            {
                if (!File.Exists(required)) return null;
                Regular(required);
            }
            return host;
        }

        // Framework-dependent hosts do not contain hostfxr.dll. Use the same
        // x64 Desktop 10 runtime probe as the app installer, not an x86 or
        // directory-name-only check. Only fixture tests inject the probe.
        if (!(desktopRuntime ?? new Func<bool>(GmcSmeta.Launcher.RuntimeProbe.HasDesktopRuntime10))()) return null;
        return VerifiedFrameworkHost(directory, host, version, values) ? host : null;
    }

    private static bool IsHash(string value)
    {
        return value != null && value.Length == 64 && value.All(Uri.IsHexDigit);
    }

    private static string HashFile(string path)
    {
        Regular(path);
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    // The WPF launcher verifies all sealed files on explicit rollback. Avoid
    // rehashing the entire app on ordinary start: verify the sealed manifest
    // and the precise code/configuration needed to start its launcher.
    private static bool VerifiedFrameworkHost(string directory, string host, string version, Dictionary<string, string> values)
    {
        try
        {
            string schema, manifestHash, archiveHash, exe;
            int schemaNumber;
            if (!values.TryGetValue("packageSchema", out schema) || !int.TryParse(schema, out schemaNumber) || schemaNumber <= 0 ||
                !values.TryGetValue("manifestHash", out manifestHash) || !IsHash(manifestHash) ||
                !values.TryGetValue("sha256", out archiveHash) || !IsHash(archiveHash) ||
                !values.TryGetValue("exe", out exe) || !Path.IsPathRooted(exe) ||
                !string.Equals(Path.GetFullPath(exe), Path.Combine(directory, "GMC-Smeta-Next.exe"), StringComparison.OrdinalIgnoreCase))
                return false;
            var manifest = Path.Combine(directory, "gmc-install-files.json");
            Regular(manifest);
            byte[] bytes;
            using (var stream = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                // A normal manifest has hundreds of short entries.
                if (stream.Length > 4 * 1024 * 1024) return false;
                using (var memory = new MemoryStream()) { stream.CopyTo(memory); bytes = memory.ToArray(); }
            }
            using (var sha = SHA256.Create())
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""), manifestHash,
                    StringComparison.OrdinalIgnoreCase)) return false;
            var hashes = new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(bytes));
            if (hashes == null) return false;
            foreach (var name in new[] { Path.GetFileName(host), "GmcSmeta.Launcher.dll", "GmcSmeta.Launcher.deps.json",
                "GmcSmeta.Launcher.runtimeconfig.json", "GMC-Smeta-Next.exe", "gmc-package-version.txt", "gmc-package-schema.txt", "s01-runtime-capability.txt" })
            {
                string expected;
                if (!hashes.TryGetValue(name, out expected) || !IsHash(expected) ||
                    !string.Equals(HashFile(Path.Combine(directory, name)), expected, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return string.Equals(File.ReadAllText(Path.Combine(directory, "gmc-package-version.txt")).Trim(), version, StringComparison.Ordinal) &&
                string.Equals(File.ReadAllText(Path.Combine(directory, "gmc-package-schema.txt")).Trim(), schema, StringComparison.Ordinal);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.Security.SecurityException) { return false; }
    }

    private static void DownloadBundle(string destination)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        using (var client = new WebClient())
        {
            client.Headers[HttpRequestHeader.UserAgent] = "GMC-Smeta-Bootstrap";
            client.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
            var token = new[] { "GMC_SMETA_TOKEN", "GITHUB_TOKEN", "GH_TOKEN" }
                .Select(Environment.GetEnvironmentVariable).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            var tokenFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GMC-Smeta-Next", "github-token.txt");
            if (token == null && File.Exists(tokenFile)) token = File.ReadAllText(tokenFile).Trim();
            if (!string.IsNullOrWhiteSpace(token)) client.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            var json = new JavaScriptSerializer().DeserializeObject(client.DownloadString("https://api.github.com/repos/xBonkx/CsharpGMC/releases/latest"));
            var release = (Dictionary<string, object>)json;
            var assets = ((object[])release["assets"]).Cast<Dictionary<string, object>>().ToArray();
            foreach (var name in new[] { Sums, Archive })
            {
                var asset = assets.Single(a => (string)a["name"] == name);
                client.Headers[HttpRequestHeader.Accept] = "application/octet-stream";
                client.DownloadFile((string)asset["url"], Path.Combine(destination, name));
            }
        }
    }

    internal static void ExtractVerified(string source, string destination)
    {
        SafeExistingPath(source);
        var archive = Path.Combine(source, Archive);
        Regular(archive);
        Regular(Path.Combine(source, Sums));
        var hashes = File.ReadAllLines(Path.Combine(source, Sums)).Select(l => l.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length == 2 && p[1].TrimStart('*') == Archive).ToArray();
        if (hashes.Length != 1 || hashes[0][0].Length != 64) throw new InvalidDataException("Нет однозначной контрольной суммы архива.");
        using (var file = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var sha = SHA256.Create())
        {
            var actual = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
            if (!string.Equals(actual, hashes[0][0], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Контрольная сумма архива не совпадает.");
            file.Position = 0;
            SafeDirectory(destination);
            using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                foreach (var entry in zip.Entries)
                {
                    var target = Path.GetFullPath(Path.Combine(destination, entry.FullName));
                    if (!target.StartsWith(Path.GetFullPath(destination).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Недопустимый путь в архиве.");
                    if (entry.Name.Length == 0) { SafeDirectory(target); continue; }
                    SafeDirectory(Path.GetDirectoryName(target));
                    entry.ExtractToFile(target, false);
                }
        }
        foreach (var required in new[] { "GmcSmeta.Launcher.exe", OfficeExe, "GmcSmeta.Launcher.dll", "hostfxr.dll", "GMC-Smeta-Next.exe" })
            Regular(Path.Combine(destination, required));
    }

    private static void SafeExistingPath(string path)
    {
        for (var item = new DirectoryInfo(Path.GetFullPath(path)); item != null; item = item.Parent)
            if (item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Перенаправленный путь запуска запрещён.");
    }
    private static void SafeDirectory(string path) { SafeExistingPath(path); Directory.CreateDirectory(path); SafeExistingPath(path); }
    private static void Regular(string path)
    {
        if (!File.Exists(path) || (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("Не найден обычный файл: " + Path.GetFileName(path));
    }
    private static string Quote(string value)
    {
        var text = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in value)
        {
            if (c == '\\') { slashes++; continue; }
            text.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
            text.Append(c); slashes = 0;
        }
        return text.Append('\\', slashes * 2).Append('"').ToString();
    }
    private static void Shortcut(string launcher)
    {
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic shortcut = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
            new object[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "ГМЦ-Смета C# (рабочая).lnk") });
        try { shortcut.TargetPath = launcher; shortcut.WorkingDirectory = Path.GetDirectoryName(launcher); shortcut.Save(); }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut); System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }

    private static void SelfTest(string root)
    {
        // Explicit fixture-only entry: no network, application, shortcut or installed files.
        var result = Path.Combine(root, "test-result.txt");
        var target = Path.Combine(root, "extracted");
        ExtractVerified(root, target);
        var pointerRoot = Path.Combine(root, "state-test");
        SafeDirectory(pointerRoot);
        File.WriteAllText(Path.Combine(pointerRoot, "installed.txt"), "version=1.2.3\nflavor=sc\ndirectory=" + target);
        if (InstalledHost(pointerRoot, false) != null) throw new Exception("External state path accepted.");
        var installed = Path.Combine(pointerRoot, "apps", "1.2.3-sc");
        SafeDirectory(installed);
        foreach (var file in Directory.GetFiles(target)) File.Copy(file, Path.Combine(installed, Path.GetFileName(file)));
        File.WriteAllText(Path.Combine(pointerRoot, "installed.txt"), "version=1.2.3\nflavor=sc\ndirectory=" + installed);
        if (InstalledHost(pointerRoot, false) != Path.Combine(installed, "GmcSmeta.Launcher.exe") ||
            InstalledHost(pointerRoot, true) != Path.Combine(installed, OfficeExe)) throw new Exception("Installed host resolution failed.");
        File.AppendAllText(Path.Combine(pointerRoot, "installed.txt"), "\nversion=1.2.4");
        if (InstalledHost(pointerRoot, false) != null) throw new Exception("Duplicate state key accepted.");
        File.WriteAllText(Path.Combine(pointerRoot, "previous-installed.txt"), "version=1.2.3\nflavor=sc\ndirectory=" + installed);
        if (InstalledHost(pointerRoot, false, "previous-installed.txt") == null) throw new Exception("Rollback host fallback failed.");
        var fx = Path.Combine(pointerRoot, "apps", "1.2.4-fx");
        SafeDirectory(fx);
        var hashes = new Dictionary<string, string>();
        foreach (var name in new[] { "GmcSmeta.Launcher.exe", OfficeExe, "GmcSmeta.Launcher.dll", "GmcSmeta.Launcher.deps.json",
            "GmcSmeta.Launcher.runtimeconfig.json", "GMC-Smeta-Next.exe", "gmc-package-version.txt", "gmc-package-schema.txt", "s01-runtime-capability.txt" })
        {
            var content = name == "gmc-package-version.txt" ? "1.2.4" : name == "gmc-package-schema.txt" ? "32" : "fixture";
            var file = Path.Combine(fx, name);
            File.WriteAllText(file, content);
            hashes.Add(name, HashFile(file));
        }
        var manifest = Path.Combine(fx, "gmc-install-files.json");
        File.WriteAllText(manifest, new JavaScriptSerializer().Serialize(hashes));
        var statePath = Path.Combine(pointerRoot, "installed.txt");
        var fxState = "version=1.2.4\nflavor=fx\ndirectory=" + fx + "\nexe=" + Path.Combine(fx, "GMC-Smeta-Next.exe") +
            "\npackageSchema=32\nmanifestHash=" + HashFile(manifest) + "\nsha256=" + new string('A', 64);
        File.WriteAllText(statePath, fxState);
        Func<bool> runtimePresent = () => true;
        Func<bool> runtimeMissing = () => false;
        if (InstalledHost(pointerRoot, false, "installed.txt", runtimePresent) != Path.Combine(fx, "GmcSmeta.Launcher.exe") ||
            InstalledHost(pointerRoot, true, "installed.txt", runtimePresent) != Path.Combine(fx, OfficeExe))
            throw new Exception("Installed FX host resolution failed without bundled runtime.");
        if (InstalledHost(pointerRoot, false, "installed.txt", runtimeMissing) != null ||
            InstalledHost(pointerRoot, false, "previous-installed.txt", runtimeMissing) != Path.Combine(installed, "GmcSmeta.Launcher.exe"))
            throw new Exception("Missing Desktop Runtime did not fall back to SC.");
        File.WriteAllText(statePath, fxState.Replace("directory=" + fx, "directory=" + target));
        if (InstalledHost(pointerRoot, false, "installed.txt", runtimePresent) != null) throw new Exception("External FX state path accepted.");
        File.WriteAllText(statePath, fxState);
        var runtimeConfig = Path.Combine(fx, "GmcSmeta.Launcher.runtimeconfig.json");
        File.WriteAllText(runtimeConfig, "tampered");
        if (InstalledHost(pointerRoot, false, "installed.txt", runtimePresent) != null) throw new Exception("Damaged FX configuration accepted.");
        File.Delete(runtimeConfig);
        if (InstalledHost(pointerRoot, false, "installed.txt", runtimePresent) != null) throw new Exception("Missing FX runtime config accepted.");
        File.WriteAllText(runtimeConfig, "fixture");
        File.AppendAllText(manifest, " ");
        if (InstalledHost(pointerRoot, false, "installed.txt", runtimePresent) != null) throw new Exception("Damaged FX manifest accepted.");
        File.WriteAllText(result, "PASS verified extraction, SC/FX installed host resolution, missing runtime fallback, hash checks, duplicate/external state rejection; no network/UI/install.");
    }
}

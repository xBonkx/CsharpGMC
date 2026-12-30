using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.Text;

namespace GmcSmeta.DevIndex;

internal sealed record SourceFile(string Path, string Sha256);

internal sealed class RepoSnapshot
{
    internal const string Core = "src/GmcSmeta.Core/GmcSmeta.Core.csproj";
    internal const string App = "src/GmcSmeta.App/GmcSmeta.App.csproj";
    internal const string Targets = "src/Directory.Build.targets";
    internal const string Link = "tools/launcher/GmcSmeta.Launcher/OfficeRuntimeLaunchProfile.cs";
    internal required string Root { get; init; }
    internal required string Sha { get; init; }
    internal string Fingerprint { get; private set; } = "";
    internal required List<SourceFile> Files { get; init; }
    internal Dictionary<string, SourceText> Sources { get; } = new(StringComparer.Ordinal);
    internal Dictionary<string, XDocument> Projects { get; } = new(StringComparer.Ordinal);

    internal static string Git(string root, params string[] args)
    {
        var si = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        si.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        foreach (var a in args) si.ArgumentList.Add(a);
        using var p = Process.Start(si) ?? throw new IOException("Cannot run git.");
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new IOException("git failed: " + error.GetAwaiter().GetResult().Trim());
        return output;
    }

    private static bool Included(string p) => p == Core || p == App || p == Targets || p == Link ||
        ((p.StartsWith("src/GmcSmeta.App/", StringComparison.Ordinal) || p.StartsWith("src/GmcSmeta.Core/", StringComparison.Ordinal)) &&
         p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !p.Split('/').Any(x => x.Equals("bin", StringComparison.OrdinalIgnoreCase) || x.Equals("obj", StringComparison.OrdinalIgnoreCase)));

    internal static RepoSnapshot Capture(string repo, bool readSources)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repo));
        PathSafety.RequireLocalPath(root);
        if (!string.Equals(root, Path.GetFullPath(Git(root, "rev-parse", "--show-toplevel").Trim()), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("--repo must name the checkout root.");
        var sha = Git(root, "rev-parse", "--verify", "HEAD").Trim();
        var paths = Git(root, "ls-files", "-z", "--", "src/GmcSmeta.Core", "src/GmcSmeta.App", Targets, Link).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(Included).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (new[] { Core, App, Targets, Link }.Except(paths, StringComparer.Ordinal).Any()) throw new IOException("Incomplete tracked GMC project inputs.");
        var untracked = Git(root, "ls-files", "-z", "--others", "--exclude-standard", "--", "src/GmcSmeta.Core", "src/GmcSmeta.App", Targets, Link).Split('\0',StringSplitOptions.RemoveEmptyEntries);
        if (untracked.Any(Included)) throw new IOException("Untracked indexed source present; include intended sources in Git before indexing.");
        var snapshot = new RepoSnapshot { Root = root, Sha = sha, Files = [] };
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in paths)
        {
            var localPath = Path.Combine(root,path);
            PathSafety.RequireLocalPath(localPath);
            var bytes = File.ReadAllBytes(localPath);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
            snapshot.Files.Add(new(path, hash));
            hasher.AppendData(Encoding.UTF8.GetBytes(path + "\0" + hash + "\n"));
            if (readSources || path.EndsWith(".csproj",StringComparison.Ordinal))
            {
                using var stream = new MemoryStream(bytes, false);
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) snapshot.Sources.Add(path, SourceText.From(stream, encoding: Encoding.UTF8, canBeEmbedded: false));
                else if (path.EndsWith(".csproj", StringComparison.Ordinal)) snapshot.Projects.Add(path, XDocument.Load(stream));
            }
        }
        snapshot.Fingerprint = Convert.ToHexStringLower(hasher.GetHashAndReset());
        return snapshot;
    }
}

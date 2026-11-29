using System.Text.RegularExpressions;
using System.Xml.Linq;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class RuntimeSqlProviderBoundaryTests
{
    private static string SourceRoot()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "GmcSmeta.Core.csproj")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src");
    }

    [Fact]
    public void RuntimeSourcesHaveNoFileDatabaseProviderOrHistoricalOpeners()
    {
        var root = SourceRoot();
        var forbidden = new Regex(
            @"Microsoft\.Data\.Sqlite|System\.Data\.SQLite|\bSqlite(?:Connection|Command|Transaction|DataReader|Exception|ConnectionStringBuilder)\b|\b(?:Database\.(?:OpenBase|EnsureSchema)|RowWriter\.|LegacyDbPath\(|DefaultDbPath\(|AppConfig\.DbPath\()",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var violations = new List<string>();
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, path);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part =>
                part.Equals("bin", StringComparison.OrdinalIgnoreCase) || part.Equals("obj", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (forbidden.IsMatch(File.ReadAllText(path))) violations.Add(relative);
        }
        Assert.True(violations.Count == 0, "Historical runtime references: " + string.Join(", ", violations));
    }

    [Fact]
    public void AllRuntimeProjectsInheritProviderGuardAndKeepTestsSeparate()
    {
        var root = SourceRoot();
        var guard = Path.Combine(root, "Directory.Build.targets");
        var doc = XDocument.Load(guard);
        var targets = doc.Root!.Elements("Target").ToDictionary(t => (string)t.Attribute("Name")!);
        Assert.Equal("CollectPackageReferences", (string?)targets["GmcRequireSqlServerPackages"].Attribute("BeforeTargets"));
        Assert.Equal("ResolveReferences", (string?)targets["GmcRequireSqlServerReferences"].Attribute("AfterTargets"));
        Assert.Equal("ComputeFilesToPublish", (string?)targets["GmcRequireSqlServerPublishAssets"].Attribute("AfterTargets"));
        foreach (var target in targets.Values)
            Assert.NotNull(target.Element("Error"));
        var projects = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(p => !Path.GetRelativePath(root, p).Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .ToArray();
        Assert.Equal(3, projects.Length);
        foreach (var project in projects)
        {
            var xml = XDocument.Load(project);
            Assert.DoesNotContain(xml.Descendants("PackageReference"), p =>
                ((string?)p.Attribute("Include") ?? "").Contains("sqlite", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(xml.Descendants("ProjectReference"), p =>
                ((string?)p.Attribute("Include") ?? "").Contains("Tests", StringComparison.OrdinalIgnoreCase));
            for (var dir = new DirectoryInfo(Path.GetDirectoryName(project)!);
                 !string.Equals(dir.FullName, root, StringComparison.OrdinalIgnoreCase); dir = dir.Parent!)
                Assert.False(File.Exists(Path.Combine(dir.FullName, "Directory.Build.targets")),
                    "Nested targets override the shared runtime guard: " + dir.FullName);
        }
    }

    [Fact]
    public void RuntimeCoreAssemblyHasNoFileDatabaseOpenersOrProviderReference()
    {
        Assert.DoesNotContain(typeof(SqlServerDatabase).Assembly.GetReferencedAssemblies(),
            a => a.Name?.Contains("sqlite", StringComparison.OrdinalIgnoreCase) == true);
        foreach (var method in new[] { "LegacyDbPath", "DefaultDbPath", "DbPath" })
            Assert.Null(typeof(AppConfig).GetMethod(method));
    }
}

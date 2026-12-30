using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NuGet.Frameworks;

namespace GmcSmeta.DevIndex;

internal sealed record GraphProject(CSharpCompilation Compilation, List<SyntaxTree> SourceTrees, string Target, string[] DeclaredPackages, string[] MissingPackages);

internal static class Projects
{
    internal static GraphProject[] Load(RepoSnapshot repo)
    {
        var core = LoadOne(repo, RepoSnapshot.Core, null);
        return [core, LoadOne(repo, RepoSnapshot.App, core)];
    }

    private static GraphProject LoadOne(RepoSnapshot repo, string path, GraphProject? core)
    {
        var xml = repo.Projects[path];
        var wpf = core is not null;
        var target = xml.Descendants("TargetFramework").Single().Value;
        if (target != (wpf ? "net10.0-windows" : "net10.0") ||
            (wpf && !xml.Descendants("UseWPF").Any(x => x.Value == "true")))
            throw new NotSupportedException($"Unsupported project shape: {path} TFM={target}");
        var dir = path[..(path.LastIndexOf('/') + 1)];
        string Resolve(string include) => Path.GetRelativePath(repo.Root, Path.GetFullPath(include.Replace('\\', Path.DirectorySeparatorChar), Path.Combine(repo.Root, dir))).Replace('\\', '/');
        var linked = xml.Descendants("Compile").Select(x => (string?)x.Attribute("Include")).Where(x => x != null).Select(x => Resolve(x!)).ToHashSet(StringComparer.Ordinal);
        if (!linked.SetEquals(wpf ? [RepoSnapshot.Link] : Array.Empty<string>()) ||
            xml.Descendants("Compile").Any(x => x.Attribute("Remove") != null || x.Attribute("Condition") != null) ||
            !xml.Descendants("ProjectReference").Select(x => Resolve((string)x.Attribute("Include")!)).ToHashSet(StringComparer.Ordinal).SetEquals(wpf ? [RepoSnapshot.Core] : Array.Empty<string>()))
            throw new NotSupportedException("Project source membership changed. Update the scoped graph before indexing.");
        var asm = xml.Descendants("AssemblyName").Select(x => x.Value).FirstOrDefault() ?? Path.GetFileNameWithoutExtension(path);
        var defines = new List<string>{"TRACE","NET","NET10_0","NETCOREAPP","NETCOREAPP1_0_OR_GREATER","NETCOREAPP1_1_OR_GREATER","NETCOREAPP2_0_OR_GREATER","NETCOREAPP2_1_OR_GREATER","NETCOREAPP2_2_OR_GREATER","NETCOREAPP3_0_OR_GREATER","NETCOREAPP3_1_OR_GREATER"};
        defines.AddRange(Enumerable.Range(5, 6).Select(i => "NET" + i + "_0_OR_GREATER"));
        if (wpf) defines.AddRange(["WINDOWS","WINDOWS7_0","WINDOWS7_0_OR_GREATER"]);
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14, DocumentationMode.Parse, preprocessorSymbols: defines);
        var trees = repo.Sources.Where(p => p.Key.StartsWith(dir, StringComparison.Ordinal) || linked.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => CSharpSyntaxTree.ParseText(p.Value, parse, p.Key)).ToList();
        var generated = new List<string>();
        if (xml.Descendants("ImplicitUsings").Any(x => x.Value is "enable" or "true"))
        {
            var usings = new List<string>{"System","System.Collections.Generic","System.Linq","System.Threading","System.Threading.Tasks"};
            if (!wpf) usings.AddRange(["System.IO","System.Net.Http"]);
            generated.AddRange(usings.Select(x => "global using global::" + x + ";"));
        }
        foreach (var friend in xml.Descendants("InternalsVisibleTo"))
            generated.Add("[assembly: global::System.Runtime.CompilerServices.InternalsVisibleTo(" + SymbolDisplay.FormatLiteral((string)friend.Attribute("Include")!, true) + ")]");
        var generatedTree = CSharpSyntaxTree.ParseText(string.Join("\n", generated), parse, "__devindex_sdk_attributes_and_usings__.g.cs");
        var refPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var home = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory()).Parent!.Parent!.Parent!.FullName;
        AddPack(refPaths, home, "Microsoft.NETCore.App.Ref", false);
        if (wpf) AddPack(refPaths, home, "Microsoft.WindowsDesktop.App.Ref", true);

        var cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var targetFx = NuGetFramework.ParseFolder(wpf ? "net10.0-windows7.0" : target);
        var pkgs = (wpf ? repo.Projects[RepoSnapshot.Core].Descendants("PackageReference") : []).Concat(xml.Descendants("PackageReference"))
            .Select(x => (Name: (string)x.Attribute("Include")!, Version: (string)x.Attribute("Version")!)).Distinct().OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
        var missing = new List<string>();
        foreach (var p in pkgs)
        {
            var packageRoot = Path.Combine(cache, p.Name.ToLowerInvariant(), p.Version.ToLowerInvariant());
            var usable = false;
            foreach (var kind in new[]{"ref","lib"})
            {
                var assetDir = Path.Combine(packageRoot, kind);
                if (!Directory.Exists(assetDir)) continue;
                var folders = Directory.GetDirectories(assetDir).Order(StringComparer.Ordinal).Select(d => (Path:d,Fx:NuGetFramework.ParseFolder(Path.GetFileName(d)))).Where(x => !x.Fx.IsUnsupported).ToList();
                var nearest = new FrameworkReducer().GetNearest(targetFx, folders.Select(x => x.Fx));
                if (nearest is null) continue;
                var selected = folders.First(x => x.Fx.Equals(nearest)).Path;
                foreach (var dll in Directory.GetFiles(selected, "*.dll").Order(StringComparer.Ordinal)) refPaths.TryAdd(Path.GetFileName(dll), dll);
                usable = Directory.GetFiles(selected, "*.dll").Length > 0 || File.Exists(Path.Combine(selected, "_._"));
                break;
            }
            if (!usable) missing.Add(p.Name + "@" + p.Version);
        }
        var references = refPaths.Values.Order(StringComparer.Ordinal).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        if (core != null) references.Add(core.Compilation.ToMetadataReference());
        var compilation = CSharpCompilation.Create(asm, trees.Append(generatedTree), references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, concurrentBuild:false, deterministic:true, optimizationLevel:OptimizationLevel.Release, nullableContextOptions:NullableContextOptions.Enable));
        return new(compilation, trees, target, pkgs.Select(p => p.Name + "@" + p.Version).ToArray(), missing.ToArray());
    }

    private static void AddPack(Dictionary<string, string> refs, string home, string name, bool wpf)
    {
        var pack = Directory.GetDirectories(Path.Combine(home, "packs", name))
            .Select(d => (Dir:d, Version:Version.TryParse(Path.GetFileName(d), out var v) ? v : null)).Where(x => x.Version?.Major == 10)
            .OrderByDescending(x => x.Version).FirstOrDefault().Dir ?? throw new DirectoryNotFoundException(name + " 10.x");
        var manifest = XDocument.Load(Path.Combine(pack, "data", "FrameworkList.xml"));
        foreach (var file in manifest.Descendants("File").Where(x => (string?)x.Attribute("Type") == "Managed" && (!wpf || ((string?)x.Attribute("Profile"))?.Split(';').Contains("WPF") == true)))
        {
            var asset = (string)file.Attribute("Path")!;
            if (asset.StartsWith("ref/net10.0/", StringComparison.Ordinal) && asset.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                refs[Path.GetFileName(asset)] = Path.Combine(pack, asset);
        }
    }
}
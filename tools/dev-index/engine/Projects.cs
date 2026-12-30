using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NuGet.Frameworks;

namespace GmcSmeta.DevIndex;

internal sealed record GraphProject(CSharpCompilation Compilation, List<SyntaxTree> SourceTrees, string Target, string[] DeclaredPackages, string[] MissingPackages);

internal sealed record ProjectPlan(string Assembly,string Target,string? ProjectReference,string[] SourcePaths,string[] Defines,string GeneratedSource,
    string[] References,string[] SelectionInputs,string[] PackageChoices,string[] DeclaredPackages,string[] MissingPackages);

internal static class Projects
{
    internal static ProjectPlan[] Plan(RepoSnapshot repo)
    {
        var core=PlanOne(repo,RepoSnapshot.Core,null);
        return [core,PlanOne(repo,RepoSnapshot.App,core.Assembly)];
    }

    internal static GraphProject[] Load(RepoSnapshot repo, ProjectPlan[] plans)
    {
        var core=Compile(repo,plans[0],null);
        return [core,Compile(repo,plans[1],core)];
    }

    private static GraphProject Compile(RepoSnapshot repo,ProjectPlan plan,GraphProject? core)
    {
        var parse = new CSharpParseOptions(LanguageVersion.CSharp14, DocumentationMode.Parse, preprocessorSymbols: plan.Defines);
        var trees=plan.SourcePaths.Select(p=>CSharpSyntaxTree.ParseText(repo.Sources[p],parse,p)).ToList();
        var generatedTree=CSharpSyntaxTree.ParseText(plan.GeneratedSource,parse,"__devindex_sdk_attributes_and_usings__.g.cs");
        var references=plan.References.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();
        if (core != null) references.Add(core.Compilation.ToMetadataReference());
        var compilation=CSharpCompilation.Create(plan.Assembly,trees.Append(generatedTree),references,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, concurrentBuild:false, deterministic:true, optimizationLevel:OptimizationLevel.Release, nullableContextOptions:NullableContextOptions.Enable));
        return new(compilation,trees,plan.Target,plan.DeclaredPackages,plan.MissingPackages);
    }

    private static ProjectPlan PlanOne(RepoSnapshot repo,string path,string? projectReference)
    {
        var xml=repo.Projects[path];
        var wpf=projectReference is not null;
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
        var sourcePaths=repo.Files.Select(f=>f.Path).Where(p=>p.EndsWith(".cs",StringComparison.OrdinalIgnoreCase) && (p.StartsWith(dir,StringComparison.Ordinal)||linked.Contains(p))).Order(StringComparer.Ordinal).ToArray();
        var generated = new List<string>();
        if (xml.Descendants("ImplicitUsings").Any(x => x.Value is "enable" or "true"))
        {
            var usings = new List<string>{"System","System.Collections.Generic","System.Linq","System.Threading","System.Threading.Tasks"};
            if (!wpf) usings.AddRange(["System.IO","System.Net.Http"]);
            generated.AddRange(usings.Select(x => "global using global::" + x + ";"));
        }
        foreach (var friend in xml.Descendants("InternalsVisibleTo"))
            generated.Add("[assembly: global::System.Runtime.CompilerServices.InternalsVisibleTo(" + SymbolDisplay.FormatLiteral((string)friend.Attribute("Include")!, true) + ")]");
        var refPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var selectionInputs=new List<string>();
        var choices=new List<string>();
        var home = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory()).Parent!.Parent!.Parent!.FullName;
        AddPack(refPaths,selectionInputs, home, "Microsoft.NETCore.App.Ref", false);
        if (wpf) AddPack(refPaths,selectionInputs, home, "Microsoft.WindowsDesktop.App.Ref", true);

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
                var selectedDlls=Directory.GetFiles(selected,"*.dll").Order(StringComparer.Ordinal).ToArray();
                foreach (var dll in selectedDlls) refPaths.TryAdd(Path.GetFileName(dll),dll);
                selectionInputs.AddRange(selectedDlls);
                var emptyAsset=Path.Combine(selected,"_._");
                if(File.Exists(emptyAsset))selectionInputs.Add(emptyAsset);
                choices.Add(p.Name+"@"+p.Version+"="+selected);
                usable = selectedDlls.Length > 0 || File.Exists(emptyAsset);
                break;
            }
            if (!usable)
            {
                missing.Add(p.Name + "@" + p.Version);
                choices.Add(p.Name+"@"+p.Version+"=missing");
            }
        }
        return new(asm,target,projectReference,sourcePaths,defines.ToArray(),string.Join("\n",generated),refPaths.Values.Order(StringComparer.Ordinal).ToArray(),
            selectionInputs.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray(),choices.ToArray(),pkgs.Select(p=>p.Name+"@"+p.Version).ToArray(),missing.ToArray());
    }

    private static void AddPack(Dictionary<string, string> refs,List<string> selectionInputs, string home, string name, bool wpf)
    {
        var pack = Directory.GetDirectories(Path.Combine(home, "packs", name))
            .Select(d => (Dir:d, Version:Version.TryParse(Path.GetFileName(d), out var v) ? v : null)).Where(x => x.Version?.Major == 10)
            .OrderByDescending(x => x.Version).FirstOrDefault().Dir ?? throw new DirectoryNotFoundException(name + " 10.x");
        var manifestPath=Path.Combine(pack,"data","FrameworkList.xml");
        selectionInputs.Add(manifestPath);
        PathSafety.RequireLocalPath(manifestPath);
        var manifest = XDocument.Load(manifestPath);
        foreach (var file in manifest.Descendants("File").Where(x => (string?)x.Attribute("Type") == "Managed" && (!wpf || ((string?)x.Attribute("Profile"))?.Split(';').Contains("WPF") == true)))
        {
            var asset = (string)file.Attribute("Path")!;
            if (asset.StartsWith("ref/net10.0/", StringComparison.Ordinal) && asset.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                refs[Path.GetFileName(asset)] = Path.Combine(pack, asset);
        }
    }
}
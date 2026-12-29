using System.Text.Json;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using GmcSmeta.RuntimeLaunch;

namespace GmcSmeta.Launcher;

/// <summary>Offline acceptance of the compiled ordinary launcher and actual
/// release assets. No application start, SQL, network or installation profile.</summary>
internal static class OfficeRuntimePackageCheck
{
    internal const string Switch = "--office-runtime-package-check";
    private const string Prefix = "gmc-office-runtime-package-check-";
    private const string Connection = "Server=tcp:release-contract.invalid,1433;Database=ReviewedTest;Integrated Security=true;Encrypt=true;TrustServerCertificate=false";
    private const string Deployment = "abcdef1234567890abcdef1234567890";
    private const string Epoch = "1234567890abcdef1234567890abcdef";

    internal static int Run(string packageDirectory, string bindingSha256)
    {
        string? ownedRoot = null;
        int result = 1;
        try
        {
            if (!PackageIntegrity.IsHash(bindingSha256)) throw new InvalidDataException("Approved binding hash required.");
            var source = RequireLocalDirectory(packageDirectory);
            var temp = RequireLocalDirectory(Path.GetTempPath());
            // Both flavors are now supplied by the release pipeline. Do not silently
            // test a fallback archive and report that the compact package passed.
            if (!File.Exists(Path.Combine(source, OfflineReleasePackage.Framework)) ||
                !File.Exists(Path.Combine(source, OfflineReleasePackage.SelfContained)))
                throw new InvalidDataException("Both release archive flavors are required.");
            var candidate = Path.Combine(temp, Prefix + Guid.NewGuid().ToString("N"));
            if (File.Exists(candidate) || Directory.Exists(candidate)) throw new IOException("Unique QA path required.");
            Directory.CreateDirectory(candidate);
            ownedRoot = candidate;
            var config = Path.Combine(ownedRoot, OfficeRuntimeLaunch.ConfigName);
            foreach (var (flavor, hasRuntime) in new[] { ("sc", false), ("fx", true) })
            {
                var apps = Path.Combine(ownedRoot, "apps-" + flavor);
                Directory.CreateDirectory(apps);
                // The exact production offline installer verifies the archive SHA,
                // extracts safely, and seals it. It creates no app/office shortcut.
                var installed = OfflineReleasePackage.Install(source, apps, hasRuntime);
                if (installed.Flavor != flavor) throw new InvalidDataException("Wrong archive flavor.");
                // The exact admin tool is delivered by the same archive seal.
                // This check reads metadata only; never execute its SQL modes.
                if (installed.PackageSchema is not int schema ||
                    !PackageIntegrity.VerifySelectedFiles(installed.Directory,installed.Version,schema,installed.ManifestHash,
                        ["GmcSmeta.RuntimeSetup.exe","GmcSmeta.RuntimeSetup.dll","GmcSmeta.RuntimeSetup.deps.json",
                         "GmcSmeta.RuntimeSetup.runtimeconfig.json","GmcSmeta.Core.dll","OFFICE-LAUNCH-CONFIG.md",InstalledApp.OfficeRuntimeRequiredFile,
                         "GMC-Smeta-Next.dll","GmcSmeta.Launcher.dll"]) ||
                    System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(installed.Directory,"GmcSmeta.RuntimeSetup.dll"))
                        is not {Name:"GmcSmeta.RuntimeSetup",Version:{} setupVersion} || setupVersion.ToString(3)!=installed.Version)
                    throw new InvalidDataException("RuntimeSetup is absent or not the exact sealed release tool.");
                var appBinding = ReadBinding(Path.Combine(installed.Directory,"GMC-Smeta-Next.dll"));
                var launcherBinding = ReadBinding(Path.Combine(installed.Directory,"GmcSmeta.Launcher.dll"));
                if (!appBinding.AsSpan().SequenceEqual(launcherBinding) ||
                    !string.Equals(Convert.ToHexString(SHA256.HashData(appBinding)),bindingSha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Embedded approved binding differs from the release input.");
                var expectedProfile = OfficeRuntimeLaunchProfile.ReadApprovedBytes(appBinding);
                foreach (var generation in new[] { 1, 2 })
                {
                    File.WriteAllText(config, JsonSerializer.Serialize(new
                    { ConnectionString = Connection, Deployment, Epoch, ContractVersion = generation }));
                    var runtime = OfficeRuntimeLaunch.Read(true, ownedRoot) ?? throw new InvalidOperationException("Missing runtime configuration.");
                    var start = installed.CreateStartInfo("unused legacy connection", true, runtime,office:true);
                    if (start.UseShellExecute || start.FileName != installed.Exe || start.WorkingDirectory != installed.Directory ||
                        !start.ArgumentList.SequenceEqual(new[] { generation == 2 ? "--s01-runtime-guid" : "--s01-runtime", Deployment, Epoch }) ||
                        start.Environment["GMC_SMETA_SQL_CONNECTION"] != Connection ||
                        start.Environment["GMC_SMETA_AUTO_RESTART"] != "0" ||
                        start.Environment.ContainsKey("GMC_S01_STRICT_META_REV") ||
                        start.Environment.ContainsKey("GMC_SMETA_DEMO") ||
                        start.Environment.ContainsKey("GMC_SMETA_STARTUP_TRACE_DIR") ||
                        start.Environment.ContainsKey("GMC_SMETA_TEST_DIAGNOSTICS_DIR") ||
                        start.Environment.ContainsKey("GMC_SMETA_TEST_DIAGNOSTICS_SHA"))
                        throw new InvalidOperationException("Wrong explicit runtime process contract.");
                }
                File.Delete(config);
                var embedded = OfficeRuntimeLaunch.Read(true,ownedRoot) ?? throw new InvalidOperationException("Approved embedded Office profile missing.");
                var expectedEnvironment = new Dictionary<string,string?>();
                expectedProfile.ApplyEnvironment((key,value)=>expectedEnvironment[key]=value);
                var embeddedStart = installed.CreateStartInfo("unused legacy connection",true,embedded,office:true);
                if(!embeddedStart.ArgumentList.SequenceEqual(expectedProfile.Arguments) ||
                    expectedEnvironment.Any(x=>x.Value is null ? embeddedStart.Environment.ContainsKey(x.Key) :
                        !embeddedStart.Environment.TryGetValue(x.Key,out var value) || value!=x.Value))
                    throw new InvalidOperationException("Missing local profile did not select the approved embedded binding.");
                if (OfficeRuntimeLaunch.Read(false,ownedRoot) is not null || installed.CreateStartInfo("synthetic legacy", true).ArgumentList.Count != 0)
                    throw new InvalidOperationException("Foreign/non-Office launch contract changed.");
                var missingOfficeRefused=false;
                try { _ = installed.CreateStartInfo("synthetic legacy",true,office:true); }
                catch(InvalidOperationException) { missingOfficeRefused=true; }
                if(!missingOfficeRefused)throw new InvalidOperationException("Missing Office runtime binding fell through to legacy.");
                // Even an incompatible FX runtime cannot select the previous
                // legacy package solely because the required binding is absent.
                missingOfficeRefused=false;
                try { _ = InstalledApp.SelectLaunchable(installed,apps,Path.Combine(ownedRoot,"missing-previous.txt"),
                    frameworkReady:false,runtime:null,office:true); }
                catch(InvalidOperationException) { missingOfficeRefused=true; }
                if(!missingOfficeRefused)throw new InvalidOperationException("Missing Office runtime binding bypassed selection.");
                File.WriteAllText(config, "{");
                var refused = false;
                try { _ = OfficeRuntimeLaunch.Read(true, ownedRoot); }
                catch (InvalidOperationException) { refused = true; }
                if (!refused) throw new InvalidOperationException("Malformed runtime config was not refused.");
                if (OfficeRuntimeLaunch.Read(false, ownedRoot) is not null)
                    throw new InvalidOperationException("Foreign launcher profile read office config.");
                File.Delete(config);
                Console.WriteLine("PASS ordinary package " + flavor + ": sealed admin tool, explicit runtime v1/v2 process contracts and Office refusal");
            }
            result = 0;
        }
        catch (Exception ex)
        {
            // Do not emit a connection string or an arbitrary path from an input.
            Console.Error.WriteLine("Office runtime package check failed: " + ex.GetType().Name);
        }
        finally
        {
            if (ownedRoot is not null)
            {
                try
                {
                    var full = RequireLocalDirectory(ownedRoot);
                    var temp = RequireLocalDirectory(Path.GetTempPath());
                    if (!string.Equals(Path.GetDirectoryName(full), temp, StringComparison.OrdinalIgnoreCase) ||
                        !Path.GetFileName(full).StartsWith(Prefix, StringComparison.Ordinal) ||
                        !Guid.TryParseExact(Path.GetFileName(full)[Prefix.Length..], "N", out _))
                        throw new IOException("Unsafe QA cleanup path.");
                    PackageIntegrity.RequireUnredirectedTree(full);
                    Directory.Delete(full, recursive: true);
                }
                catch (Exception ex)
                {
                    result = 1;
                    Console.Error.WriteLine("Office runtime package cleanup refused: " + ex.GetType().Name);
                }
            }
        }
        return result;
    }

    private static byte[] ReadBinding(string assemblyPath)
    {
        using var stream=File.OpenRead(assemblyPath);
        using var pe=new PEReader(stream);
        var metadata=pe.GetMetadataReader();
        var resources=pe.PEHeaders.CorHeader?.ResourcesDirectory ?? throw new InvalidDataException("No managed resources.");
        var matches=metadata.ManifestResources.Select(metadata.GetManifestResource).Where(x=>
            metadata.GetString(x.Name)==OfficeRuntimeLaunchProfile.ApprovedResource).ToArray();
        if(resources.Size<4 || matches.Length!=1 || !matches[0].Implementation.IsNil || matches[0].Offset>resources.Size-4)
            throw new InvalidDataException("Missing or external approved resource.");
        var offset=checked((int)matches[0].Offset);
        var reader=pe.GetSectionData(resources.RelativeVirtualAddress).GetReader();
        reader.Offset=offset;
        var size=reader.ReadInt32();
        if(size is <=0 or >OfficeRuntimeLaunchProfile.MaxConfigBytes || size>reader.RemainingBytes || size>resources.Size-offset-4)
            throw new InvalidDataException("Invalid approved resource size.");
        return reader.ReadBytes(size);
    }

    private static string RequireLocalDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("Explicit local QA path required.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var drive = Path.GetPathRoot(full);
        if (drive is not { Length: 3 } || drive[1] != ':' || new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Ram))
            throw new IOException("Network or indirect QA path refused.");
        for (DirectoryInfo? part = new(full); part is not null; part = part.Parent)
            PackageIntegrity.RequirePackageRoot(part.FullName);
        return full;
    }
}

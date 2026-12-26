using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GmcSmeta.Launcher
{
    // Shared by the .NET 10 launcher and the .NET Framework bootstrap. Keep
    // this file compatible with the Framework csc.exe compiler.
    internal static class RuntimeProbe
    {
        public static bool HasDesktopRuntime10()
        {
            return HasDesktopRuntime10(Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"),
                Environment.GetEnvironmentVariable("DOTNET_ROOT"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        }

        internal static bool HasDesktopRuntime10(string explicitX64Root, string explicitRoot, string programFiles)
        {
            // A win-x64 apphost can be redirected by an explicit runtime root.
            // Do not call another installation a compatible runtime if that root
            // is x86/incomplete. Never probe ProgramFilesX86 or DOTNET_ROOT(x86).
            var root = !string.IsNullOrEmpty(explicitX64Root) ? explicitX64Root : explicitRoot;
            if (!string.IsNullOrEmpty(root)) return HasDesktopRuntime10AtRoot(root);
            return !string.IsNullOrWhiteSpace(programFiles) &&
                HasDesktopRuntime10AtRoot(Path.Combine(programFiles, "dotnet"));
        }

        internal static bool HasDesktopRuntime10AtRoot(string root)
        {
            try
            {
                if (!IsLocalUnredirectedDirectory(root) || !IsX64Pe(Path.Combine(root, "dotnet.exe"))) return false;
                if (!StableVersionFolders(Path.Combine(root, "host", "fxr"), true)
                    .Any(folder => IsX64Pe(Path.Combine(folder, "hostfxr.dll")))) return false;
                var cores = StableVersionFolders(Path.Combine(root, "shared", "Microsoft.NETCore.App"), false)
                    .Where(folder => IsX64Pe(Path.Combine(folder, "coreclr.dll")) && IsX64Pe(Path.Combine(folder, "hostpolicy.dll")) &&
                        IsRegularFile(Path.Combine(folder, "System.Private.CoreLib.dll")) &&
                        IsRegularFile(Path.Combine(folder, "Microsoft.NETCore.App.deps.json")))
                    .Select(folder => Version.Parse(Path.GetFileName(folder))).ToArray();
                foreach (var desktop in StableVersionFolders(Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App"), false))
                {
                    if (cores.Any(version => version >= Version.Parse(Path.GetFileName(desktop))) &&
                        IsX64Pe(Path.Combine(desktop, "PresentationNative_cor3.dll")) &&
                        IsX64Pe(Path.Combine(desktop, "wpfgfx_cor3.dll")) &&
                        IsRegularFile(Path.Combine(desktop, "PresentationFramework.dll")) &&
                        IsRegularFile(Path.Combine(desktop, "Microsoft.WindowsDesktop.App.deps.json"))) return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                    ex is NotSupportedException || ex is System.Security.SecurityException) return false;
                throw;
            }
        }

        private static IEnumerable<string> StableVersionFolders(string directory, bool laterMajor)
        {
            if (!IsLocalUnredirectedDirectory(directory)) yield break;
            foreach (var folder in Directory.EnumerateDirectories(directory))
            {
                Version version;
                if (Version.TryParse(Path.GetFileName(folder), out version) && version.Build >= 0 &&
                    (laterMajor ? version.Major >= 10 : version.Major == 10 && version.Minor == 0) &&
                    IsLocalUnredirectedDirectory(folder)) yield return folder;
            }
        }

        private static bool IsLocalUnredirectedDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory)) return false;
            var full = Path.GetFullPath(directory);
            var drive = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(drive) || drive.Length != 3 || drive[1] != ':' || drive[2] != Path.DirectorySeparatorChar) return false;
            var type = new DriveInfo(drive).DriveType;
            if (type != DriveType.Fixed && type != DriveType.Ram) return false;
            for (var part = new DirectoryInfo(full); part != null; part = part.Parent)
            {
                if (!part.Exists || (part.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            }
            return true;
        }

        private static bool IsRegularFile(string path)
        {
            return File.Exists(path) &&
                (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
        }

        internal static bool IsX64Pe(string path)
        {
            if (!IsRegularFile(path)) return false;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(file))
            {
                if (file.Length < 70 || reader.ReadUInt16() != 0x5a4d) return false;
                file.Position = 0x3c;
                var offset = reader.ReadInt32();
                if (offset < 64 || offset > Math.Min(file.Length - 6, 1024L * 1024L)) return false;
                file.Position = offset;
                return reader.ReadUInt32() == 0x00004550 && reader.ReadUInt16() == 0x8664;
            }
        }
    }
}

namespace GmcSmeta.DevIndex;

internal static class PathSafety
{
    // Do not follow links/junctions from a tracked source path or a user-selected cache.
    // Scope: ordinary local checkouts on a trusted machine, not a sandbox against racing writers.
    internal static void RequireLocalPath(string path, bool allowMissing = false)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() && full.StartsWith(@"\\",StringComparison.Ordinal))
            throw new IOException("Network or device paths are not supported.");
        var here = Path.GetPathRoot(full)!;
        Check(here);
        foreach (var component in full[here.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries))
        {
            here = Path.Combine(here,component);
            try { Check(here); }
            catch (FileNotFoundException) when (allowMissing) { return; }
            catch (DirectoryNotFoundException) when (allowMissing) { return; }
        }
        static void Check(string part)
        {
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Reparse points (symbolic links and junctions) are not supported in index paths.");
        }
    }
}
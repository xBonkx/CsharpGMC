namespace GmcSmeta.Launcher;

/// <summary>Application releases do not require a new launcher when its build inputs are unchanged.</summary>
internal static class LauncherUpdatePolicy
{
    internal const string SourceMarker = "# launcher-source-sha256: ";

    internal static string? SourceHash(string? checksums)
    {
        string? found = null;
        foreach (var raw in (checksums ?? "").Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (!line.StartsWith(SourceMarker, StringComparison.Ordinal)) continue;
            var hash = line[SourceMarker.Length..];
            // Ambiguous or malformed metadata falls back to the legacy version rule.
            if (found is not null || !ValidHash(hash)) return null;
            found = hash;
        }
        return found;
    }

    internal static bool NeedsDownload(string? currentVersion, string? currentSourceHash,
        string availableVersion, string? checksums)
    {
        if (!AppVersion.IsOlder(currentVersion, availableVersion)) return false;
        var availableHash = SourceHash(checksums);
        return !ValidHash(currentSourceHash) || availableHash is null ||
            !string.Equals(currentSourceHash, availableHash, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ValidHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
}

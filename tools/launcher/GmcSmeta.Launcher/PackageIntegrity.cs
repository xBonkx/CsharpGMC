using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace GmcSmeta.Launcher;

/// <summary>Package metadata is inside the hash-verified archive. Seal the
/// extracted files once and recheck all of them only on an explicit rollback.</summary>
internal static class PackageIntegrity
{
    internal const string VersionFile = "gmc-package-version.txt";
    internal const string SchemaFile = "gmc-package-schema.txt";
    internal const string ManifestFile = "gmc-install-files.json";

    internal static bool IsHash(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    internal static (int? Schema, string? ManifestHash) Seal(string directory, string version)
    {
        RequirePackageRoot(directory);
        var versionFile = Path.Combine(directory, VersionFile);
        var schemaFile = Path.Combine(directory, SchemaFile);
        var manifest = Path.Combine(directory, ManifestFile);
        if (PathEntryExists(manifest)) throw new InvalidOperationException("Архив содержит служебный локальный манифест.");
        // Older published packages remain installable; they cannot be rollback targets.
        if (!PathEntryExists(versionFile) && !PathEntryExists(schemaFile)) return (null, null);
        var schema = ReadSchema(directory, version);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(HashFiles(directory));
        using (var stream = new FileStream(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        return (schema, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    internal static (int? Schema, string? ManifestHash) SealAndValidateCandidate(
        string directory, string version, Action<string> validateCandidate)
    {
        var seal = Seal(directory, version);
        if (seal.Schema is not int schema || !IsHash(seal.ManifestHash))
            throw new InvalidOperationException("Кандидат не содержит проверяемые метаданные пакета.");
        validateCandidate(directory);
        if (!Verify(directory, version, schema, seal.ManifestHash))
            throw new InvalidOperationException("Файлы кандидата изменились во время проверки. Установка отменена.");
        return seal;
    }

    internal static bool Verify(string directory, string version, int schema, string? manifestHash)
    {
        if (!IsHash(manifestHash)) return false;
        try
        {
            if (ReadSchema(directory, version) != schema) return false;
            var manifest = Path.Combine(directory, ManifestFile);
            RequireRegularFile(manifest);
            var bytes = File.ReadAllBytes(manifest);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), manifestHash,
                    StringComparison.OrdinalIgnoreCase)) return false;
            var actual = JsonSerializer.SerializeToUtf8Bytes(HashFiles(directory));
            return bytes.AsSpan().SequenceEqual(actual);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or System.Security.SecurityException)
        {
            return false;
        }
    }

    // Runtime selection must not launch an older/unknown app which might ignore
    // its reserved arguments. Verify the capability and the executable contract
    // against the existing installation seal without hashing the entire runtime.
    internal static bool VerifySelectedFiles(string directory, string version, int schema,
        string? manifestHash, IReadOnlyList<string> files)
    {
        if (!IsHash(manifestHash) || files.Count == 0) return false;
        try
        {
            if (ReadSealedHashes(directory,version,schema,manifestHash!) is not {} hashes) return false;
            foreach (var name in files)
            {
                if (string.IsNullOrEmpty(name) || name is "." or ".." ||
                    Path.GetFileName(name) != name || Path.IsPathRooted(name) || !hashes.TryGetValue(name, out var expected))
                    return false;
                var path = Path.Combine(directory, name);
                RequireRegularFile(path);
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(file)), expected, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }
    // Distinguish an authentic older package from a damaged required
    // release even when both transition witness files have been removed.
    // Unknown/corrupt metadata must not turn a required Office build legacy.
    internal static bool? IsFileInSeal(string directory,string version,int schema,string? manifestHash,string name)
    {
        if(!IsHash(manifestHash))return null;
        try{return ReadSealedHashes(directory,version,schema,manifestHash!)?.ContainsKey(name);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {return null;}
    }

    private static Dictionary<string,string>? ReadSealedHashes(string directory,string version,int schema,string manifestHash)
    {
        if (ReadSchema(directory, version) != schema) return null;
        var manifest = Path.Combine(directory, ManifestFile);
        RequireRegularFile(manifest);
        using var stream = new FileStream(manifest, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > 1024 * 1024) return null;
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1 || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)),
            manifestHash, StringComparison.OrdinalIgnoreCase)) return null;
        using var json = JsonDocument.Parse(bytes);
        if (json.RootElement.ValueKind != JsonValueKind.Object) return null;
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in json.RootElement.EnumerateObject())
            if (entry.Value.ValueKind != JsonValueKind.String || entry.Value.GetString() is not { } expected ||
                !IsHash(expected) || !hashes.TryAdd(entry.Name, expected)) return null;
        return hashes;
    }

    private static int ReadSchema(string directory, string version)
    {
        RequirePackageRoot(directory);
        var declared = ReadRegularText(Path.Combine(directory, VersionFile)).Trim();
        if (!string.Equals(declared, version, StringComparison.Ordinal) ||
            !int.TryParse(ReadRegularText(Path.Combine(directory, SchemaFile)).Trim(), out var schema) || schema <= 0)
            throw new InvalidOperationException("Версия или схема в архиве не соответствует выпуску.");
        return schema;
    }

    // The local installer seed has no release hash, but must never resolve
    // executables, DLLs or resources through a redirected file or directory.
    internal static void RequireUnredirectedTree(string directory)
    {
        foreach (var _ in EnumerateUnredirectedFiles(directory)) { }
    }

    internal static string ReadRegularText(string path)
    {
        RequireRegularFile(path);
        return File.ReadAllText(path);
    }

    private static void RequireRegularFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidOperationException("Метаданные пакета должны быть обычным файлом.");
    }

    private static bool PathEntryExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static void RequirePackageRoot(string directory)
    {
        var rootAttributes = File.GetAttributes(directory);
        if ((rootAttributes & FileAttributes.ReparsePoint) != 0 ||
            (rootAttributes & FileAttributes.Directory) == 0)
            throw new InvalidOperationException("Корень пакета должен быть обычным каталогом.");
    }

    private static IEnumerable<string> EnumerateUnredirectedFiles(string directory)
    {
        RequirePackageRoot(directory);
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("В пакете найден перенаправленный путь.");
                if ((attributes & FileAttributes.Directory) != 0)
                    pending.Push(entry);
                else
                    yield return entry;
            }
        }
    }

    private static SortedDictionary<string, string> HashFiles(string directory)
    {
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in EnumerateUnredirectedFiles(directory))
        {
            var relative = Path.GetRelativePath(directory, entry).Replace(Path.DirectorySeparatorChar, '/');
            if (relative == ManifestFile) continue;
            using var stream = File.OpenRead(entry);
            hashes.Add(relative, Convert.ToHexString(SHA256.HashData(stream)));
        }
        if (!hashes.ContainsKey("GMC-Smeta-Next.exe"))
            throw new InvalidOperationException("В пакете отсутствует EXE программы.");
        return hashes;
    }
}

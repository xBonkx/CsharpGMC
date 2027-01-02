using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace GmcSmeta.Core.Isolation;

/// <summary>Conservative Windows filename policy for the isolated profile.
/// This is not a security sandbox: path checks cannot lock ancestors against
/// concurrent replacement by another process.</summary>
internal static class IsolatedWindowsPaths
{
    internal static void Validate(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        // Reject alternate Win32 namespaces and network paths before normalizing.
        // Ordinary absolute drive paths only; do not allow drive-relative names.
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path[2] is not ('\\' or '/'))
            throw new InvalidOperationException("Тестовый путь должен быть локальным абсолютным путём Windows.");
        foreach (var component in path[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (component is "." or ".." || component.EndsWith('.') || component.EndsWith(' ') ||
                component.IndexOfAny([':', '<', '>', '"', '|', '?', '*']) >= 0 ||
                component.Any(char.IsControl))
                throw new InvalidOperationException("Недопустимый компонент тестового пути: " + component);
            // DOS device aliases remain reserved even with an extension.
            var stem = component.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                    stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                    "123456789¹²³".Contains(stem[3])))
                throw new InvalidOperationException("Имя устройства Windows недопустимо: " + component);
        }
    }

    internal static void RequireLocalDrive(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        var drive = Path.GetPathRoot(path)!;
        // Fixed/removable/RAM disks only. In particular, mapped network drives
        // must not masquerade as an ordinary drive-letter path.
        if (GetDriveType(drive) is not (2 or 3 or 6))
            throw new InvalidOperationException("Тестовые файлы разрешены только на локальном диске.");
        var target = new StringBuilder(32768);
        if (QueryDosDevice(drive[..2], target, target.Capacity) == 0)
            throw new IOException("Не удалось проверить локальный диск.",
                new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        // SUBST/DOS aliases point to a different DOS path, not a local device.
        if (!target.ToString().StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Подставные буквы дисков в тестовом режиме запрещены.");
    }

    internal static void RequireExactRootPrefix(string root, string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        // Windows also supports case-sensitive directories. Do not equate
        // different root spellings merely because OrdinalIgnoreCase matches.
        static string Normal(string value)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
            return char.ToUpperInvariant(full[0]) + full[1..];
        }
        var parent = Normal(root);
        var candidate = Normal(path);
        var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        if (!candidate.Equals(parent, StringComparison.Ordinal) &&
            !candidate.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException("Регистр границы тестового каталога не совпадает.");
    }

    internal static void RequireCanonicalComponent(string path, bool directory)
    {
        if (!OperatingSystem.IsWindows()) return;
        // FILE_READ_ATTRIBUTES, all sharing, OPEN_EXISTING, BACKUP_SEMANTICS
        // (required for directories); no file data is changed.
        using var handle = CreateFile(path, 0x80, 7, IntPtr.Zero, 3,
            directory ? 0x02000000u : 0u, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new IOException("Не удалось открыть компонент тестового пути.",
                new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        var actual = new StringBuilder(512);
        var size = GetFinalPathNameByHandle(handle, actual, (uint)actual.Capacity, 0);
        if (size >= (uint)actual.Capacity)
        {
            actual = new StringBuilder(checked((int)size + 1));
            size = GetFinalPathNameByHandle(handle, actual, (uint)actual.Capacity, 0);
        }
        if (size == 0 || size >= (uint)actual.Capacity)
            throw new IOException("Не удалось разрешить тестовый путь.",
                new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        var resolved = actual.ToString();
        if (!resolved.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(resolved[4..]),
                Path.TrimEndingDirectorySeparator(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Альтернативное имя или перенаправление тестового пути запрещено: " + path);
        if (!directory) RequireSingleLink(handle, path);
    }

    private static void RequireSingleLink(SafeFileHandle handle, string path)
    {
        // Use the same handle as canonical name verification.
        if (!GetFileInformationByHandle(handle, out var information))
            throw new IOException("Не удалось проверить ссылки тестового файла.",
                new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
        if (information.NumberOfLinks != 1)
            throw new InvalidOperationException("Жёсткие ссылки тестовых файлов запрещены: " + path);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetDriveTypeW", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveType(string root);

    [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string device, StringBuilder target, int capacity);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path,
        uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}

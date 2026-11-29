using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace GmcSmeta.Core.Demo;

/// <summary>Conservative Windows filename policy for the isolated DEMO profile.
/// This is not a security sandbox: path checks cannot lock ancestors against
/// concurrent replacement by another process.</summary>
internal static class DemoWindowsPaths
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

    internal static void RequireSingleLink(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        // An existing regular file may have another name outside the profile.
        // Query metadata through a handle without writing its contents.
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}

using System.Runtime.InteropServices;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Read Win32 clipboard metadata without requesting the OLE data object
/// or rendering delayed formats. An Excel/RDP clipboard provider is not called
/// while constructing the context menu. Payload is read on explicit execution only.</summary>
internal static class ClipboardMenuMetadata
{
    private const uint UnicodeText = 13;

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterClipboardFormatW(string format);

    internal static uint Sequence => GetClipboardSequenceNumber();

    internal static ClipboardMenuAvailability Read(string ownerFormat, bool localCopy, uint copiedSequence)
    {
        var before = Sequence;
        var marker = RegisterClipboardFormatW(ownerFormat);
        var text = IsClipboardFormatAvailable(UnicodeText);
        var marked = marker != 0 && IsClipboardFormatAvailable(marker);
        var after = Sequence;
        // A failed format registration cannot authorize an "external" label.
        return marker == 0 ? new(0, ClipboardMenuKind.Unavailable) :
            ClipboardMenuAvailability.FromMetadata(before, after, text, marked, localCopy, copiedSequence);
    }
}

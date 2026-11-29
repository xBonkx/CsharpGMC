namespace GmcSmeta.Core.Domain;

/// <summary>Clipboard format metadata is a presentation hint, never permission to write.</summary>
public enum ClipboardMenuKind { Unavailable, InternalHint, ExternalHint, UnknownText }

public readonly record struct ClipboardMenuAvailability(uint Sequence, ClipboardMenuKind Kind)
{
    public static ClipboardMenuAvailability FromMetadata(uint before, uint after, bool textAvailable,
        bool markerAvailable, bool localCopy, uint copiedSequence)
    {
        if (before == 0 || before != after || !textAvailable)
            return new(0, ClipboardMenuKind.Unavailable);
        if (!markerAvailable) return new(before, ClipboardMenuKind.ExternalHint);
        return new(before, localCopy && copiedSequence == before
            ? ClipboardMenuKind.InternalHint : ClipboardMenuKind.UnknownText);
    }

    public bool MatchesSequence(uint current) => Sequence != 0 && current == Sequence &&
        Kind != ClipboardMenuKind.Unavailable;

    // Real text + private token are checked by the existing ownership policy on click.
    public bool AcceptsActual(bool owned, bool hasText) => hasText && (Kind switch
    {
        ClipboardMenuKind.InternalHint => owned,
        ClipboardMenuKind.ExternalHint => !owned,
        ClipboardMenuKind.UnknownText => true,
        _ => false
    });
}

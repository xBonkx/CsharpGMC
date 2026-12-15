namespace GmcSmeta.Core.Domain;

/// <summary>The selection and displayed AttachmentWindow originals behind a user action.</summary>
public readonly record struct AttachmentSelectionStamp(
    long Generation, object Rows, object? OwnedSnapshot, string Revision)
{
    public bool Matches(AttachmentSelectionStamp current) =>
        Generation == current.Generation &&
        ReferenceEquals(Rows, current.Rows) &&
        ReferenceEquals(OwnedSnapshot, current.OwnedSnapshot) &&
        string.Equals(Revision, current.Revision, StringComparison.Ordinal);
}

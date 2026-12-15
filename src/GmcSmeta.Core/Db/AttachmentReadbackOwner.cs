namespace GmcSmeta.Core.Db;

/// <summary>Identifies the owner and journal of a confirmed attachment intent.</summary>
internal readonly record struct AttachmentReadbackOwner(long ContractId, long ObjectId, SqlWriteFeedCursor Cursor)
{
    internal enum Relation { SameHistory, DifferentHistory, OtherOwner }

    internal Relation Classify(long contractId, long objectId, SqlWriteFeedCursor current)
    {
        if (current.IsPartial)
            throw new SqlWriteDependencyException("Снимок вложений не завершён.");
        if (ContractId != contractId || ObjectId != objectId)
            return Relation.OtherOwner;
        return current.IsCompletedContinuationOf(Cursor) ? Relation.SameHistory : Relation.DifferentHistory;
    }
}

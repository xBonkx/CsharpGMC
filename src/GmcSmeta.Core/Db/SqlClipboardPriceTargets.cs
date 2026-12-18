using System.Data;

namespace GmcSmeta.Core.Db;

/// <summary>Exact physical root targets of one displayed estimate clipboard price package.</summary>
internal sealed class SqlClipboardPriceTargets
{
    internal readonly record struct Member(long Position, long System, long Contract, long Object)
    {
        internal static Member From(SqlNoteWriteBaseline identity) =>
            new(identity.PositionId, identity.SystemId, identity.ContractId, identity.ObjectId);

        internal static Member FromNative(IDataRecord reader, long position, int firstOwnerOrdinal) =>
            new(position, SqlInteger.ReadInt64(reader, firstOwnerOrdinal),
                SqlInteger.ReadInt64(reader, firstOwnerOrdinal + 1), SqlInteger.ReadInt64(reader, firstOwnerOrdinal + 2));
    }

    private readonly int count;
    internal SqlWriteExpectation Evidence { get; }

    internal SqlClipboardPriceTargets(IReadOnlyList<SqlScopedNumericCell> rows)
    {
        if (rows.Count is < 2 or > SqlServerDatabase.MaxAtomicNumericPasteRows ||
            rows.Any(row => row is null || row.Field != SqlPositionNumericField.SalePrice ||
                row.Identity is not { Schema32Fixture: true, ParentId: null, ComponentNumeric: false, StageSourceId: null }) ||
            rows.Select(row => row.PositionId).Distinct().Count() != rows.Count ||
            rows.Select(row => (row.ContractId, row.Identity.ObjectId, row.Identity.ProtocolEpoch)).Distinct().Count() != 1)
            throw new ArgumentException("Exact ordinary estimate clipboard price targets required.");
        count = rows.Count;
        var members = rows.Select(row => Member.From(row.Identity)).OrderBy(row => row.Position).ToArray();
        Evidence = new(new(SqlWriteEntity.Contract, rows[0].ContractId, "clipboard_price_targets"), Digest(members));
    }

    // Only stable physical owners and IDs are hashed. Scalar and formula
    // CAS live in the regular changes so the same dependency survives reversal.
    internal void RequireCurrent(IReadOnlyList<Member> members)
    {
        if (members.Count != count || !Evidence.Expected.Equals(Digest(members)))
            throw new InvalidDataException("Точные строки вставки цен КП не подтверждены.");
    }

    private static SqlWriteValue Digest(IReadOnlyList<Member> members) =>
        SqlWriteValue.From(SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            writer.Write(members.Count);
            foreach (var member in members)
            {
                writer.Write(member.Position);
                writer.Write(member.System);
                writer.Write(member.Contract);
                writer.Write(member.Object);
            }
        }));
}

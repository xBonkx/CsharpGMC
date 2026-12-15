using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Limits materialized text across a whole scoped projection, including
/// every batch of a large bootstrap. This counts UTF-16 payload, not managed heap.</summary>
internal sealed class SqlFeedProjectionBudget
{
    internal long Bytes { get; private set; }

    internal void Charge(long characters)
    {
        if (characters < 0 || characters > SqlWriteBinaryCodec.MaxTextLength ||
            characters > (SqlWriteBinaryCodec.MaxPayloadBytes - Bytes) / 2)
            throw new SqlWriteDependencyException("Scoped projection text budget exceeded.");
        Bytes += characters * 2;
    }

    internal void Charge(IDataRecord reader, int ordinal)
    {
        if (!reader.IsDBNull(ordinal)) Charge(reader.GetChars(ordinal, 0, null, 0, 0));
    }

    internal void ChargeIdentity(SqlDataReader reader)
    {
        // Shared position identity: name, unit, contract/system names, form.
        Charge(reader, 3);
        Charge(reader, 4);
        Charge(reader, 7);
        Charge(reader, 8);
        Charge(reader, 9);
    }
}

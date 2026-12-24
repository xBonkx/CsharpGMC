using System.Security.Cryptography;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlAreaBySystemCommand
{
    // V2 area artifact in the already immutable generated_identity slot.
    // The existing ID envelope still owns operation/session/epoch/hash/nonce
    // and the independent section namespace. Append the exact typed source
    // evidence once; never try to recover a missing original from V1 IDs.
    private sealed class ProtectedOriginal
    {
        private const int Version = 2;
        private const int HeaderSize = 2 * sizeof(int);
        private readonly byte[] bytes;
        private readonly Dictionary<long, (long SystemId, int Order, string? ExtraJson)> nativeRows;
        internal string Digest { get; }

        private ProtectedOriginal(byte[] bytes, Dictionary<long, (long SystemId, int Order, string? ExtraJson)> nativeRows)
        {
            this.bytes = bytes;
            this.nativeRows = nativeRows;
            Digest = Convert.ToHexString(SHA256.HashData(bytes));
        }

        internal int PayloadSize(int idCount) =>
            SqlWriteBinaryCodec.AddPayloadSize(HeaderSize + SqlWriteGeneratedIds.PayloadBytes(idCount), bytes.Length);

        internal static ProtectedOriginal Capture(Original original, string imageFingerprint, int idCount)
        {
            var rows = original.Image.Snapshot.Rows("positions").ToDictionary(r => SqlInteger.RequireInt64(r["id"]));
            var nativeRows = original.Groups.SelectMany(group => group.Rows).ToDictionary(child => child.Id,
                child => (child.SystemId, child.Order, ExtraJson: (string?)rows[child.Id]["extra_json"]));
            var existing = SqlWriteValue.From(original.ExistingWholeSystemId);
            var order = SqlWriteValue.From(original.NewWholeSystemOrder);
            try
            {
                var size = 2 * sizeof(long) + sizeof(int);
                Add(SqlWriteBinaryCodec.TextSize(imageFingerprint));
                Add(SqlWriteBinaryCodec.TextSize(original.Mode));
                Add(SqlWriteBinaryCodec.ScalarSize(existing));
                Add(SqlWriteBinaryCodec.ScalarSize(order));
                foreach (var group in original.Groups)
                {
                    Add(SqlWriteBinaryCodec.ScalarSize(SqlWriteValue.From(group.OriginalSystemId)));
                    Add(SqlWriteBinaryCodec.TextSize(group.Key));
                    Add(SqlWriteBinaryCodec.TextSize(group.Title));
                    Add(sizeof(int));
                    foreach (var child in group.Rows)
                    {
                        Add(2 * sizeof(long) + sizeof(int));
                        Add(SqlWriteBinaryCodec.ScalarSize(SqlWriteValue.From(Raw(child.Id))));
                    }
                }
                // Refuse an oversized durable witness before any business DML.
                _ = SqlWriteBinaryCodec.AddPayloadSize(HeaderSize + SqlWriteGeneratedIds.PayloadBytes(idCount), size);
                var native = new byte[size];
                using var buffer = new MemoryStream(native, writable: true);
                using var writer = new BinaryWriter(buffer);
                writer.Write(original.Identity.ContractId);
                writer.Write(original.Identity.ObjectId);
                SqlWriteBinaryCodec.Text(writer, imageFingerprint);
                SqlWriteBinaryCodec.Text(writer, original.Mode);
                SqlWriteBinaryCodec.Scalar(writer, existing);
                SqlWriteBinaryCodec.Scalar(writer, order);
                writer.Write(original.Groups.Count);
                foreach (var group in original.Groups)
                {
                    SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(group.OriginalSystemId));
                    SqlWriteBinaryCodec.Text(writer, group.Key);
                    SqlWriteBinaryCodec.Text(writer, group.Title);
                    writer.Write(group.Rows.Count);
                    foreach (var child in group.Rows)
                    {
                        writer.Write(child.Id);
                        writer.Write(child.SystemId);
                        writer.Write(child.Order);
                        // Raw native NULL/string and UTF-16 code units, not
                        // CollapsedMetadata/RestoredMetadata's normalized JSON.
                        SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(Raw(child.Id)));
                    }
                }
                if (buffer.Position != native.Length)
                    throw new InvalidDataException("Неверный размер защищённого исходного состава м².");
                return new(native, nativeRows);

                void Add(int additional) => size = SqlWriteBinaryCodec.AddPayloadSize(size, additional);
                string? Raw(long id) => nativeRows[id].ExtraJson;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                throw new SqlWriteDependencyException("Точный исходный состав м² превышает объём защищённой квитанции.");
            }
        }

        // A live Original holds the rows used by the existing projection and
        // SQL kernel. Make sure that image still agrees with the raw values
        // frozen in the protected terminal evidence, even where normalized
        // collapsed metadata would hide an original NULL/empty difference.
        internal void RequireNativeRows(Original original)
        {
            var matched = 0;
            foreach (var row in original.Image.Snapshot.Rows("positions"))
            {
                if (!nativeRows.TryGetValue(SqlInteger.RequireInt64(row["id"]), out var saved)) continue;
                if (row["parent_id"] is not null || SqlInteger.RequireInt64(row["system_id"]) != saved.SystemId ||
                    SqlInteger.RequireInt64(row["order"]) != saved.Order ||
                    !StringComparer.Ordinal.Equals((string?)row["extra_json"], saved.ExtraJson))
                    throw new SqlWriteDependencyException("Изменился исходный снимок позиции м².");
                matched++;
            }
            if (matched != nativeRows.Count) throw new SqlWriteDependencyException("Нет полного исходного состава м².");
        }

        internal string? RequireMetadata(long id, string? original) =>
            nativeRows.TryGetValue(id, out var saved) && StringComparer.Ordinal.Equals(saved.ExtraJson, original)
                ? saved.ExtraJson : throw new SqlWriteDependencyException("Не подтверждены точные исходные метаданные м².");

        internal byte[] Encode(SqlWriteIntent intent, string nonce, IReadOnlyList<long> wireIds, int count,
            bool independentParent)
        {
            if (wireIds.Count != count) throw new InvalidDataException("Неполный набор ID свёртки м².");
            var ids = SqlWriteGeneratedIds.Encode(intent, nonce, wireIds, independentParent);
            var payload = new byte[PayloadSize(count)];
            using var buffer = new MemoryStream(payload, writable: true);
            using var writer = new BinaryWriter(buffer);
            writer.Write(Version);
            writer.Write(ids.Length);
            writer.Write(ids);
            writer.Write(bytes);
            return payload;
        }

        internal long[] Decode(byte[] payload, SqlWriteGeneratedIds.RequestIdentity identity,
            string nonce, int count, bool independentParent)
        {
            var size = SqlWriteGeneratedIds.PayloadBytes(count);
            if (payload.Length != PayloadSize(count))
                throw new InvalidDataException("Нет полного защищённого исходного состава м².");
            using var buffer = new MemoryStream(payload, writable: false);
            using var reader = new BinaryReader(buffer);
            if (reader.ReadInt32() != Version || reader.ReadInt32() != size ||
                !payload.AsSpan(HeaderSize + size).SequenceEqual(bytes))
                throw new InvalidDataException("Защищённые исходные позиции м² изменились.");
            return SqlWriteGeneratedIds.Decode(reader.ReadBytes(size), identity, nonce, count, independentParent);
        }
    }
}

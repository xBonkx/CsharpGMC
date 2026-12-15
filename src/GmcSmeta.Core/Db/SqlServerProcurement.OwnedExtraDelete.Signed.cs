using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    // Signed act history is the retained act/line content, not the live list
    // of unrelated out-of-KP procurement rows. The signature command's full
    // sheet digest guards the signing transaction; it is not a stored
    // historical sheet. Capture all local act headers/lines (including peer
    // quantities), section metadata, contract settings and the native retained
    // root/act-position fields used by ActSheet and KS print. Ignore only the
    // selected independent extras and the raw position order: ReadExtraOrders
    // separately proves the precise relative order and terminal renumber.
    // NumberRows skips unclosed extra rows for both ordinary and extra numbers.
    internal static SqlCommand BuildSignedExtraDeletionProofQuery(int contract, IReadOnlyList<long> ids)
    {
        if (contract <= 0 || ids.Count is < 1 or > 2500 || ids.Distinct().Count() != ids.Count)
            throw new SqlWriteDependencyException("Требуется точный состав удаления вне подписанных КС.");
        var selected = ExtraIdList(ids);
        var command = new SqlCommand("""
            SELECT TOP(2) c.* FROM dbo.contracts c WHERE c.id=@id;
            SELECT TOP(@limit) a.* FROM dbo.acts a WHERE a.contract_id=@id ORDER BY a.id;
            SELECT TOP(@limit) al.* FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
            WHERE a.contract_id=@id ORDER BY al.act_id,al.id;
            SELECT TOP(@limit) sy.* FROM dbo.systems sy WHERE sy.contract_id=@id ORDER BY sy.[order],sy.id;
            SELECT TOP(@limit) p.id,p.system_id,p.parent_id,p.stage_src,p.num,p.name,p.unit,
                p.qty,p.price,p.work_price,p.out_of_kp,p.basis,p.extra_json
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id=@id AND p.id NOT IN (
            """ + selected + """
            ) AND (p.parent_id IS NULL OR EXISTS(
                SELECT 1 FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
                WHERE a.contract_id=@id AND al.position_id=p.id))
            ORDER BY sy.[order],sy.id,p.[order],p.id;
            """);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        command.Parameters.Add("@limit", SqlDbType.Int).Value = SqlWriteBinaryCodec.MaxItems + 1;
        return command;
    }

    private static string ReadSignedExtraDeletionProof(SqlConnection conn, SqlTransaction tx, int contract,
        IReadOnlyList<long> ids, CancellationToken token)
    {
        using var command = BuildSignedExtraDeletionProofQuery(contract, ids);
        command.Connection = conn;
        command.Transaction = tx;
        using var cancellation = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        var budget = new SqlFeedProjectionBudget();
        var rows = 0;
        var signed = false;
        try
        {
            return SqlWriteFingerprint.ComputeEvidence(writer =>
            {
                SqlWriteBinaryCodec.Text(writer, "extra-deletion-signed-history-v1");
                writer.Write(contract);
                for (var set = 0; set < 5; set++)
                {
                    token.ThrowIfCancellationRequested();
                    if (set != 0 && !reader.NextResult())
                        throw new InvalidDataException("Неполный состав подписанных КС.");
                    if (reader.FieldCount <= 0)
                        throw new InvalidDataException("Нет состава подписанных КС.");
                    writer.Write(set);
                    writer.Write(reader.FieldCount);
                    for (var column = 0; column < reader.FieldCount; column++)
                        SqlWriteBinaryCodec.Text(writer, reader.GetName(column));
                    var signedOrdinal = set == 1 ? reader.GetOrdinal("signed") : -1;
                    var count = 0;
                    while (reader.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if (++rows > SqlWriteBinaryCodec.MaxItems)
                            throw new SqlWriteDependencyException("Состав подписанных КС превышает предел атомарного пакета.");
                        count++;
                        if (signedOrdinal >= 0 && !reader.IsDBNull(signedOrdinal) && SqlFlag.Read(reader, signedOrdinal))
                            signed = true;
                        writer.Write(true);
                        for (var column = 0; column < reader.FieldCount; column++)
                        {
                            if (reader.GetFieldType(column) == typeof(string))
                                budget.Charge(reader, column);
                            if (reader.GetFieldType(column) == typeof(byte[]) && !reader.IsDBNull(column) &&
                                reader.GetBytes(column, 0, null, 0, 0) > SqlWriteBinaryCodec.MaxPayloadBytes)
                                throw new SqlWriteDependencyException("Нативные данные подписанной КС превышают предел пакета.");
                            var value = reader.IsDBNull(column) ? null : reader.GetValue(column);
                            writer.Write(value is byte[]);
                            if (value is byte[] bytes) { writer.Write(bytes.Length); writer.Write(bytes); }
                            else SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(value));
                        }
                    }
                    writer.Write(false);
                    if (set == 0 && count != 1 || set == 1 && !signed)
                        throw new SqlWriteDependencyException("Изменились владелец или подписанные КС.");
                }
                if (reader.NextResult())
                    throw new InvalidDataException("Неоднозначный состав подписанных КС.");
                token.ThrowIfCancellationRequested();
            });
        }
        catch (ArgumentException)
        {
            throw new SqlWriteDependencyException("Точные данные подписанных КС превышают допустимый формат операции.");
        }
    }
}

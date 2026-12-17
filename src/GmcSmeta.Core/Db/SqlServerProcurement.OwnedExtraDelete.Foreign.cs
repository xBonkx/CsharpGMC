using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    // The only cross-owner KS lines admitted by independent extra deletion
    // belong to an exact parent<->direct physical-stage pair involving the
    // selected document. Keep both ownerships and the foreign stage's native
    // positional order in one bounded transaction-local witness; the affected
    // retained position order is independently proved by
    // ReadExtraOrders/VerifyTerminalDeletion.
    internal static SqlCommand BuildForeignExtraDeletionProofQuery(int contract, IReadOnlyList<long> ids)
    {
        if (contract <= 0 || ids.Count is < 1 or > 2500 || ids.Distinct().Count() != ids.Count)
            throw new SqlWriteDependencyException("Требуется точный состав удаления вне чужих КС.");
        var selected = ExtraIdList(ids);
        const string group = "(SELECT id FROM dbo.contracts WHERE id=@id OR stage_of=@id " +
            "OR id=(SELECT stage_of FROM dbo.contracts WHERE id=@id))";
        var command = new SqlCommand("""
            SELECT TOP(@limit) g.* FROM dbo.contracts g
            WHERE g.id=@id OR g.stage_of=@id OR g.id=(SELECT stage_of FROM dbo.contracts WHERE id=@id)
            ORDER BY g.id;
            SELECT TOP(@limit) sy.* FROM dbo.systems sy
            WHERE sy.contract_id IN
        """ + group + """
            ORDER BY sy.contract_id,sy.[order],sy.id;
            SELECT TOP(@limit) a.* FROM dbo.acts a
            WHERE a.contract_id IN
        """ + group + """
            ORDER BY a.id;
            SELECT TOP(@limit) al.* FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
            WHERE a.contract_id IN
        """ + group + """
            ORDER BY al.act_id,al.id;
            SELECT TOP(@limit) CONVERT(bit,CASE WHEN sy.contract_id=@id THEN 0 ELSE 1 END) AS gmc_foreign_contract,p.*
            FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE sy.contract_id IN
        """ + group + """
              AND p.id NOT IN (
        """ + selected + """
            )
            ORDER BY sy.contract_id,sy.[order],sy.id,p.[order],p.id;
            """);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        command.Parameters.Add("@limit", SqlDbType.Int).Value = SqlWriteBinaryCodec.MaxItems + 1;
        return command;
    }

    private static string ReadForeignExtraDeletionProof(SqlConnection conn, SqlTransaction tx, int contract,
        IReadOnlyList<long> ids, CancellationToken token)
    {
        using var command = BuildForeignExtraDeletionProofQuery(contract, ids);
        command.Connection = conn;
        command.Transaction = tx;
        using var cancellation = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        var budget = new SqlFeedProjectionBudget();
        var rows = 0;
        try
        {
            return SqlWriteFingerprint.ComputeEvidence(writer =>
            {
                SqlWriteBinaryCodec.Text(writer, "extra-deletion-foreign-history-v1");
                writer.Write(contract);
                for (var set = 0; set < 5; set++)
                {
                    token.ThrowIfCancellationRequested();
                    if (set != 0 && !reader.NextResult())
                        throw new InvalidDataException("Неполный состав связанных строк КС.");
                    if (reader.FieldCount <= 0)
                        throw new InvalidDataException("Нет состава связанных строк КС.");
                    writer.Write(set);
                    writer.Write(reader.FieldCount);
                    for (var column = 0; column < reader.FieldCount; column++)
                        SqlWriteBinaryCodec.Text(writer, reader.GetName(column));
                    var count = 0;
                    while (reader.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if (++rows > SqlWriteBinaryCodec.MaxItems)
                            throw new SqlWriteDependencyException("Состав связанных строк КС превышает предел атомарного пакета.");
                        count++;
                        var localOrder = set == 4 && !reader.IsDBNull(0) && !reader.GetBoolean(0);
                        writer.Write(true);
                        for (var column = 0; column < reader.FieldCount; column++)
                        {
                            if (localOrder && reader.GetName(column) == "order")
                            {
                                writer.Write(false);
                                continue;
                            }
                            if (reader.GetFieldType(column) == typeof(string))
                                budget.Charge(reader, column);
                            if (reader.GetFieldType(column) == typeof(byte[]) && !reader.IsDBNull(column) &&
                                reader.GetBytes(column, 0, null, 0, 0) > SqlWriteBinaryCodec.MaxPayloadBytes)
                                throw new SqlWriteDependencyException("Нативные данные связанных строк КС превышают предел пакета.");
                            var value = reader.IsDBNull(column) ? null : reader.GetValue(column);
                            writer.Write(value is byte[]);
                            if (value is byte[] bytes) { writer.Write(bytes.Length); writer.Write(bytes); }
                            else SqlWriteBinaryCodec.Scalar(writer, SqlWriteValue.From(value));
                        }
                    }
                    writer.Write(false);
                    if (set == 0 && count < 1)
                        throw new SqlWriteDependencyException("Не подтверждены владельцы связанных строк КС.");
                }
                if (reader.NextResult())
                    throw new InvalidDataException("Неоднозначный состав связанных строк КС.");
                token.ThrowIfCancellationRequested();
            });
        }
        catch (ArgumentException)
        {
            throw new SqlWriteDependencyException("Точные данные связанных строк КС превышают допустимый формат операции.");
        }
    }
}

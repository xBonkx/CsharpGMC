using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerStages
{
    // Prove the derived graph once in the dialog snapshot. Under Serializable
    // compare the same physical inputs, including the saved remainder links.
    internal static string RestCopyDigest(SqlConnection conn, SqlTransaction tx, int fullId, long restId,
        CancellationToken token)
    {
        var snapshot = tx.IsolationLevel == IsolationLevel.Snapshot;
        if (!ReferenceEquals(tx.Connection, conn) || !snapshot && tx.IsolationLevel != IsolationLevel.Serializable ||
            fullId <= 0 || fullId == restId)
            throw new SqlWriteDependencyException("Не подтверждён источник остатка.");
        IReadOnlyList<StageTableRow>? rows = null;
        if (snapshot)
        {
            var distribution = ReadStageDistributionCore(conn, fullId, tx, token);
            if (distribution.Remaining?.Id != restId)
                throw new SqlWriteDependencyException("Изменился документ остатка.");
            rows = distribution.Rows;
        }

        using var cmd = new SqlCommand((snapshot ? StageGraphSql + "\n" : "") + """
            IF NOT EXISTS (SELECT 1 FROM dbo.contracts c JOIN dbo.contracts r ON r.stage_of=c.id
                WHERE c.id=@full AND r.id=@stage AND c.object_id=r.object_id AND c.kind=N'kp'
                    AND c.stage_of IS NULL AND c.stage_rest=0 AND c.base_contract_id IS NULL
                    AND c.agreement_id IS NULL AND NOT
            """ + " " + SqlServerWorkspace.KpArchiveExistsInSnapshotSql + """
                )
                OR EXISTS (SELECT 1 FROM dbo.contracts s JOIN dbo.contracts f ON f.id=s.stage_of
                    WHERE f.id=@full AND (s.object_id<>f.object_id OR s.kind<>N'kp' OR s.base_contract_id IS NOT NULL
                        OR s.agreement_id IS NOT NULL OR (s.stage_rest=1 AND s.id<>@stage)))
                OR EXISTS (SELECT 1 FROM dbo.systems sy JOIN dbo.positions p ON p.system_id=sy.id
                    WHERE sy.contract_id=@full AND p.parent_id IS NOT NULL AND p.out_of_kp=0
                    AND NOT EXISTS (SELECT 1 FROM dbo.positions root WHERE root.id=p.parent_id
                        AND root.system_id=sy.id AND root.parent_id IS NULL AND root.out_of_kp=0))
                THROW 51007,N'Изменился состав этапов полного КП.',1;
            SELECT id,object_id,stage_of,stage_no,stage_rest,locked,stage_sum,form,smr_mode,smr_percent,
                smr_amount,transport_amount,pnr_amount FROM dbo.contracts
                WHERE id=@full OR stage_of=@full ORDER BY id;
            -- The ordinary source witness already binds the full saved payload.
            -- Only stage links and the inputs to the distribution are additional.
            SELECT sy.id,sy.stage_sys_src FROM dbo.systems sy WHERE sy.contract_id=@stage ORDER BY sy.id;
            SELECT p.id,p.stage_src,p.source_row FROM dbo.systems sy JOIN dbo.positions p ON p.system_id=sy.id
                WHERE sy.contract_id=@stage ORDER BY p.id;
            SELECT sy.id,sy.parent_id,sy.name,sy.heading,sy.[order] FROM dbo.systems sy
                WHERE sy.contract_id=@full ORDER BY sy.id;
            SELECT p.id,p.system_id,p.parent_id,p.qty FROM dbo.systems sy JOIN dbo.positions p ON p.system_id=sy.id
                WHERE sy.contract_id=@full AND p.out_of_kp=0 ORDER BY p.id;
            SELECT s.id,p.id,p.stage_src,p.qty FROM dbo.contracts s JOIN dbo.systems sy ON sy.contract_id=s.id
                JOIN dbo.positions p ON p.system_id=sy.id WHERE s.stage_of=@full AND s.stage_rest=0
                AND p.parent_id IS NULL AND p.out_of_kp=0 ORDER BY s.id,p.id;
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = fullId;
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = restId;
        cmd.Parameters.Add("@rest", SqlDbType.Bit).Value = true;
        cmd.Parameters.Add("@existingCopy", SqlDbType.Bit).Value = true;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (snapshot)
        {
            VerifyStageGraph(reader, true, rows, existingCopy: true, token);
            if (!reader.NextResult()) throw new InvalidDataException("Нет состава этапов.");
        }
        return SqlStageCreationCommand.ReadRestDigestResults(reader, token);
    }
}

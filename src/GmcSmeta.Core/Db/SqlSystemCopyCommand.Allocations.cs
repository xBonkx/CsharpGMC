using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlSystemCopyCommand
{
    // Copying creates unallocated positions. No stage row, target amount or
    // existing distribution may change, including through a late trigger.
    private void RequireAllocations(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        if (original.Allocations != ReadAllocations(conn, tx, original.Owner, OtherContract, token))
            throw new SqlWriteDependencyException("Изменилось распределение по этапам. Обновите КП.");
    }

    private static string ReadAllocations(SqlConnection conn, SqlTransaction tx, SqlSectionIdentity owner,
        long? destination, CancellationToken token)
    {
        var full = owner.StageOf ?? owner.ContractId;
        if (owner.StageOf.HasValue)
        {
            var parent = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, full, token);
            if (!SqlSectionCreateCommand.Supports(parent) || parent.ObjectId != owner.ObjectId ||
                parent.ProtocolEpoch != owner.ProtocolEpoch || parent.CompanyId != owner.CompanyId) throw Changed();
        }
        using var cmd = new SqlCommand { Connection=conn, Transaction=tx };
        AppendAllocationsRead(cmd, owner, destination);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        return SqlStageCreationCommand.ReadRestDigestResults(reader, token);
    }

    // Same native allocation projection as system copy. A position reorder
    // owns only its selected physical stage, not its independent siblings.
    // Append it to the caller's existing before/terminal reader.
    internal static void AppendAllocationsRead(SqlCommand cmd, SqlSectionIdentity owner,
        long? destination = null, bool selectedStageOnly = false)
    {
        if (selectedStageOnly && (owner.StageOf is not > 0 || destination is not null))
            throw new ArgumentException("Expected one physical stage.");
        var full = owner.StageOf ?? owner.ContractId;
        var hint = cmd.Transaction!.IsolationLevel == IsolationLevel.Snapshot ? "" : "WITH (HOLDLOCK)";
        cmd.CommandText += "\n" + $"""
            DECLARE @stages TABLE(id bigint PRIMARY KEY,full_id bigint NOT NULL);
            INSERT @stages SELECT id,stage_of FROM dbo.contracts {hint} WHERE stage_of IN (@full,@other){(selectedStageOnly ? " AND id=@stage" : "")};
            IF @stage IS NOT NULL AND NOT EXISTS(SELECT 1 FROM @stages WHERE id=@stage AND full_id=@full)
                THROW 51007,N'Изменился родитель этапа',1;
            SELECT c.id,c.stage_of,c.object_id,c.locked,c.stage_rest,c.stage_sum
                FROM @stages g JOIN dbo.contracts c {hint} ON c.id=g.id ORDER BY c.id;
            SELECT s.contract_id,s.id,s.parent_id,s.stage_sys_src,s.[order]
                FROM @stages g JOIN dbo.systems s {hint} ON s.contract_id=g.id ORDER BY s.id;
            SELECT s.contract_id,p.id,p.system_id,p.parent_id,p.stage_src,p.qty,p.out_of_kp,
                   src.system_id,src.parent_id,src.qty,src.out_of_kp
                FROM @stages g JOIN dbo.systems s {hint} ON s.contract_id=g.id
                JOIN dbo.positions p {hint} ON p.system_id=s.id
                LEFT JOIN dbo.positions src {hint} ON src.id=p.stage_src ORDER BY p.id;
            """;
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = full;
        cmd.Parameters.Add("@other", SqlDbType.BigInt).Value = destination ?? full;
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = owner.StageOf.HasValue ? (object)owner.ContractId : DBNull.Value;
    }
}

using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// A foreign act isn't merely "not selected": the list, earlier amounts and
// KS-3 report can depend on other documents in the same legal object.
internal static class SqlKsForeignFeed
{
    private const int MaxProofActs = 128;

    internal static bool CanReuse(SqlConnection conn, SqlTransaction tx, long document, long? agreement,
        SqlWriteFeedCursor basis, SqlWriteFeedPage page, CancellationToken token) =>
        CanReuse(basis, page, acts => ProvesForeignActs(conn, tx, document, agreement, acts, token));

    internal static bool CanReuse(SqlWriteFeedCursor basis, SqlWriteFeedPage page,
        Func<IReadOnlySet<long>, bool> proveForeignActs)
    {
        var acts = new HashSet<long>();
        if (!SqlWriteNotificationFeed.CanReuseUnchangedProjection(basis, page, target =>
        {
            if (SqlTrashForgetCommand.IsTrashOnlyTarget(target)) return true;
            // Only independent scalar charges have been reviewed here. A mixed
            // operation, identity/attributes, group metadata, and line edits
            // (including shared extras) use the ordinary complete reread.
            if (target.Entity != SqlWriteEntity.Act ||
                target.Field is not ("smr_amount" or "transport_amount" or "pnr_amount"))
                return false;
            acts.Add(target.Id);
            return acts.Count <= MaxProofActs;
        })) return false;
        return acts.Count == 0 || proveForeignActs(acts);
    }

    private static bool ProvesForeignActs(SqlConnection conn, SqlTransaction tx, long document, long? agreement,
        IReadOnlySet<long> acts, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        using var command = new SqlCommand { Connection = conn, Transaction = tx, CommandTimeout = 5 };
        var parameters = acts.Select((id, i) =>
        {
            var name = "@act" + i;
            command.Parameters.Add(name, SqlDbType.BigInt).Value = id;
            return name;
        }).ToArray();
        command.CommandText = """
            SELECT COUNT_BIG(*)
            FROM dbo.acts a
            JOIN dbo.contracts candidate ON candidate.id=a.contract_id
            JOIN dbo.agreements candidate_agreement ON candidate_agreement.id=candidate.agreement_id
                AND candidate_agreement.object_id=candidate.object_id AND candidate_agreement.archived=0
            JOIN dbo.contracts displayed ON displayed.id=@document
            JOIN dbo.agreements displayed_agreement ON displayed_agreement.id=displayed.agreement_id
                AND displayed_agreement.object_id=displayed.object_id AND displayed_agreement.archived=0
            WHERE candidate.id<>displayed.id AND candidate.object_id<>displayed.object_id
                AND candidate.agreement_id<>displayed.agreement_id
                AND candidate.id<>ISNULL(displayed.base_contract_id,0)
                AND displayed.id<>ISNULL(candidate.base_contract_id,0)
                AND candidate.stage_of IS NULL AND displayed.stage_of IS NULL
                AND candidate.stage_rest=0 AND displayed.stage_rest=0
                AND candidate.kind IN (N'main',N'dop') AND displayed.kind IN (N'main',N'dop')
                AND (@agreement IS NULL OR displayed.agreement_id=@agreement)
                AND a.id IN (
            """ + string.Join(",", parameters) + ");";
        command.Parameters.Add("@document", SqlDbType.BigInt).Value = document;
        command.Parameters.Add("@agreement", SqlDbType.BigInt).Value = (object?)agreement ?? DBNull.Value;
        using var cancel = SqlReadCancellation.Register(command, token);
        // Missing/deleted, local, related or ambiguous targets are not proof.
        return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(command, token)) == acts.Count;
    }
}

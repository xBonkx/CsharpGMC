using System.Data;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Legal-agreement-scoped manual net opening. Uses existing meta
/// storage; revision, audit and data are written in one transaction.</summary>
public static class SqlServerKsInitialCosts
{
    private static string Key(long agreementId) => $"ks3_initial_net:v1:{agreementId}";

    internal static Ks3InitialCosts? Read(SqlConnection conn, SqlTransaction? tx, long agreementId,
        CancellationToken token = default)
    {
        using var cmd = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=@key", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = Key(agreementId);
        var value = SqlReadCancellation.Scalar(cmd, token);
        if (value is null || value is DBNull) return null;
        var json = Convert.ToString(value, CultureInfo.InvariantCulture);
        var costs = JsonSerializer.Deserialize<Ks3InitialCosts>(json ?? "")
            ?? throw new InvalidOperationException("Не удалось прочитать начальные стоимости КС-3.");
        costs.Validate();
        return costs;
    }

    public static SqlServerDatabase.SaveResult Save(string connectionString, long documentId,
        string firstKey, decimal targetStart, decimal targetYear, string expectedRevision)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        if (!SqlServerAgreements.Enabled(conn))
            return SqlServerDatabase.SaveResult.Fail("Для корректировки КС-3 нужна схема 32.", expectedRevision);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrWhiteSpace(rev) || rev != expectedRevision)
            return SqlServerDatabase.SaveResult.Fail("КС изменились. Обновите список.", rev ?? expectedRevision);
        if (SqlServerKsExplicitGroups.AgreementId(conn, tx, documentId) is not long agreementId)
            return SqlServerDatabase.SaveResult.Fail("Нет действующего юридического договора.", rev);
        var scope = SqlServerKsContractScope.Read(conn, documentId, rehearsalSchema: 31, transaction: tx);
        var ownership = SqlServerKsContractScope.ReadLegalOwnership(conn, scope, transaction: tx)
            ?? throw new InvalidOperationException("Нет юридической привязки.");
        KsLegalScopePolicy.RequireOverview(scope, ownership);
        var correction = Ks3InitialCosts.FromTargets(scope, firstKey, targetStart, targetYear);
        // All future KS-3 are affected, so check the entire agreement, not only
        // the document from which the user opened the overview.
        foreach (var document in scope.Documents)
        {
            using var guard = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
                "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
                "JOIN dbo.agreements ag WITH (HOLDLOCK) ON ag.id=c.agreement_id AND ag.object_id=o.id " +
                "WHERE c.id=@doc AND ag.id=@agreement AND ag.archived=0 AND c.locked=0 " +
                "AND ISNULL(c.stage_rest,0)=0 AND ISNULL(o.archived,0)=0", conn, tx);
            guard.Parameters.Add("@doc", SqlDbType.BigInt).Value = document.Id;
            guard.Parameters.Add("@agreement", SqlDbType.BigInt).Value = agreementId;
            if (SqlInteger.RequireInt64(guard.ExecuteScalar()) != 1)
                return SqlServerDatabase.SaveResult.Fail("Одно из приложений договора заблокировано или архивировано.", rev);
        }
        // Zero correction means reset to the ordinary cumulative calculation.
        var reset = correction.StartNet == 0m && correction.YearNet == 0m;
        using (var write = new SqlCommand(reset ? "DELETE FROM dbo.meta WHERE [key]=@key"
            : "UPDATE dbo.meta SET [value]=@value WHERE [key]=@key; " +
              "IF @@ROWCOUNT=0 INSERT dbo.meta ([key],[value]) VALUES (@key,@value);", conn, tx))
        {
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = Key(agreementId);
            if (!reset) write.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(correction);
            write.ExecuteNonQuery();
        }
        var first = KsWorkspaceProjection.Build(scope.Acts).First();
        using (var log = new SqlCommand("INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@ts,@user,N'act',@id,N'ks3_initial_net',@details,@doc)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", first.Acts[0].Id);
            log.Parameters.AddWithValue("@doc", documentId);
            log.Parameters.AddWithValue("@details",
                $"КС-3 № {firstKey}, договор ID {agreementId}; начальная стоимость без НДС: {correction.StartNet:F2}; " +
                $"в том числе за {correction.Year} год: {correction.YearNet:F2}; " +
                $"прежняя корректировка: {scope.InitialCosts?.StartNet ?? 0m:F2}/{scope.InitialCosts?.YearNet ?? 0m:F2}");
            log.ExecuteNonQuery();
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated);
    }
}

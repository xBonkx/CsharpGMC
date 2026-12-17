using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerExcelExistingUpdate
{
    // OUTPUT identifies the rows written by this operation. It is not proof
    // of what a later audit or revision trigger leaves behind.
    private const string ExcelAuditStagingSql = """
        CREATE TABLE #excel_audit(
            slot int NOT NULL PRIMARY KEY, id bigint NOT NULL, ts datetime2 NOT NULL);
        """;

    // The pre-COMMIT and recovery checks must use the same physical identity and bytes.
    private const string ExactExcelAuditRow = """
        l.id=own.id AND l.ts=own.ts
        AND l.entity_id=@contract AND l.contract_id=@contract AND l.object_id=@obj
        AND DATALENGTH(l.entity)=DATALENGTH(N'contract')
        AND CONVERT(varbinary(max),l.entity)=CONVERT(varbinary(max),N'contract')
        AND DATALENGTH(l.action)=DATALENGTH(wanted.action)
        AND CONVERT(varbinary(max),l.action)=CONVERT(varbinary(max),wanted.action)
        AND DATALENGTH(l.[user])=DATALENGTH(@user)
        AND CONVERT(varbinary(max),l.[user])=CONVERT(varbinary(max),@user)
        AND DATALENGTH(l.details)=DATALENGTH(wanted.details)
        AND CONVERT(varbinary(max),l.details)=CONVERT(varbinary(max),wanted.details)
        """;

    // Read only those generated PKs in the existing terminal batch; no LOB readback.
    private static string ExcelAuditProofSql(bool undo)
    {
        var expected = undo ? "(1,N'excel_undo_v1',@details)"
            : "(1,N'excel_safe_update',@commitDetails),(2,N'excel_snapshot_v1',@details)";
        var second = undo ? "" :
            "SELECT @auditId2=id,@auditTs2=ts FROM #excel_audit WHERE slot=2;";
        return $$"""
            IF EXISTS (
                SELECT 1 FROM (VALUES {{expected}}) wanted(slot,action,details)
                LEFT JOIN #excel_audit own ON own.slot=wanted.slot
                WHERE NOT EXISTS (
                    SELECT 1 FROM dbo.change_log l
                    WHERE {{ExactExcelAuditRow}}
                )
            ) THROW 51007,'Exact Excel operation journal did not persist',1;
            SELECT @auditId1=id,@auditTs1=ts FROM #excel_audit WHERE slot=1;
            {{second}}
            """;
    }

    private static void AddExcelAuditOutputs(SqlCommand cmd, bool undo)
    {
        for (var slot = 1; slot <= (undo ? 1 : 2); slot++)
        {
            cmd.Parameters.Add("@auditId" + slot, SqlDbType.BigInt).Direction = ParameterDirection.Output;
            var timestamp = cmd.Parameters.Add("@auditTs" + slot, SqlDbType.DateTime2);
            timestamp.Scale = 7;
            timestamp.Direction = ParameterDirection.Output;
        }
    }

    internal sealed record ExcelAuditAnchor(long Id, DateTime Timestamp, string Details);

    // In-memory proof of THIS attempt only. Never reconstructed from a historic operation ID.
    internal sealed record ExcelAuditRecovery((string? Server, string Database) Target,
        long ContractId, long ObjectId, string User, SqlServerDatabase.SaveResult Result,
        ExcelAuditAnchor First, ExcelAuditAnchor? Second);

    private static ExcelAuditRecovery CaptureExcelAuditRecovery(SqlCommand cmd,
        (string? Server, string Database) target, SqlServerDatabase.SaveResult result, bool undo)
    {
        ExcelAuditAnchor Read(int slot, string payload)
        {
            if (cmd.Parameters["@auditId" + slot].Value is not long id || id <= 0 ||
                cmd.Parameters["@auditTs" + slot].Value is not DateTime timestamp)
                throw new DBConcurrencyException("Не получен ID собственной записи аудита Excel.");
            return new(id, timestamp, (string)cmd.Parameters[payload].Value);
        }

        return new(target, (long)cmd.Parameters["@contract"].Value, (long)cmd.Parameters["@obj"].Value,
            (string)cmd.Parameters["@user"].Value, result,
            Read(1, undo ? "@details" : "@commitDetails"), undo ? null : Read(2, "@details"));
    }

    internal static SqlServerDatabase.SaveResult? TryReconcileCommit(
        string connectionString, long contractId, ExcelExistingCommitUncertainException uncertain) =>
        TryReconcileExcelAudit(connectionString, contractId, uncertain.Audit, undo: false);

    internal static SqlServerDatabase.SaveResult? TryReconcileUndoCommit(
        string connectionString, long contractId, ExcelExistingUndoCommitUncertainException uncertain) =>
        TryReconcileExcelAudit(connectionString, contractId, uncertain.Audit, undo: true);

    private static SqlServerDatabase.SaveResult? TryReconcileExcelAudit(string connectionString,
        long contractId, ExcelAuditRecovery? proof, bool undo)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (proof is null || proof.ContractId != contractId || proof.Target.Server is null ||
            undo != (proof.Second is null) || proof.First.Id == proof.Second?.Id)
            return null;
        using var conn = SqlServerDatabase.Open(connectionString);
        if (VerifyConnectedWritableTarget(conn, connectionString) != proof.Target)
            return null;
        using var command = BuildExcelAuditRecoveryCommand(conn, proof);
        // Missing/mismatching evidence does not establish rollback. No write or retry.
        // On success return only the revision observed by the original transaction.
        return command.ExecuteScalar() is true ? proof.Result : null;
    }

    internal static SqlCommand BuildExcelAuditRecoveryCommand(SqlConnection conn, ExcelAuditRecovery proof)
    {
        var second = proof.Second;
        var anchors = second is null ? "(@auditId1,@auditTs1,N'excel_undo_v1',@auditDetails1)" :
            "(@auditId1,@auditTs1,N'excel_safe_update',@auditDetails1),(@auditId2,@auditTs2,N'excel_snapshot_v1',@auditDetails2)";
        var cmd = new SqlCommand($$"""
            SELECT CONVERT(bit, CASE WHEN EXISTS (
                SELECT 1 FROM (VALUES {{anchors}}) wanted(id,ts,action,details)
                CROSS APPLY (SELECT wanted.id,wanted.ts) own
                WHERE NOT EXISTS (
                    SELECT 1 FROM dbo.change_log l WITH (READCOMMITTEDLOCK,FORCESEEK)
                    WHERE {{ExactExcelAuditRow}}
                )
            ) THEN 0 ELSE 1 END);
            """, conn);
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = proof.User;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = proof.ContractId;
        cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = proof.ObjectId;
        void Bind(int slot, ExcelAuditAnchor anchor)
        {
            cmd.Parameters.Add("@auditId" + slot, SqlDbType.BigInt).Value = anchor.Id;
            var timestamp = cmd.Parameters.Add("@auditTs" + slot, SqlDbType.DateTime2);
            timestamp.Scale = 7;
            timestamp.Value = anchor.Timestamp;
            cmd.Parameters.Add("@auditDetails" + slot, SqlDbType.NVarChar, -1).Value = anchor.Details;
        }
        Bind(1, proof.First);
        if (second is not null) Bind(2, second);
        return cmd;
    }
}

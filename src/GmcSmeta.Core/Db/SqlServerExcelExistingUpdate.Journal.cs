namespace GmcSmeta.Core.Db;

public static partial class SqlServerExcelExistingUpdate
{
    // OUTPUT identifies the rows written by this operation. It is not proof
    // of what a later audit or revision trigger leaves behind.
    private const string ExcelAuditStagingSql = """
        CREATE TABLE #excel_audit(
            slot int NOT NULL PRIMARY KEY, id bigint NOT NULL, ts datetime2 NOT NULL);
        """;

    // Read only those generated PKs and compare the existing bound payloads
    // directly in SQL (no second command and no snapshot LOB transfer).
    private static string ExcelAuditProofSql(bool undo)
    {
        var expected = undo ? "(1,N'excel_undo_v1',@details)"
            : "(1,N'excel_safe_update',@commitDetails),(2,N'excel_snapshot_v1',@details)";
        return $$"""
            IF EXISTS (
                SELECT 1 FROM (VALUES {{expected}}) wanted(slot,action,details)
                LEFT JOIN #excel_audit own ON own.slot=wanted.slot
                WHERE NOT EXISTS (
                    SELECT 1 FROM dbo.change_log l
                    WHERE l.id=own.id AND l.ts=own.ts
                      AND l.entity_id=@contract AND l.contract_id=@contract AND l.object_id=@obj
                      AND DATALENGTH(l.entity)=DATALENGTH(N'contract')
                      AND CONVERT(varbinary(max),l.entity)=CONVERT(varbinary(max),N'contract')
                      AND DATALENGTH(l.action)=DATALENGTH(wanted.action)
                      AND CONVERT(varbinary(max),l.action)=CONVERT(varbinary(max),wanted.action)
                      AND DATALENGTH(l.[user])=DATALENGTH(@user)
                      AND CONVERT(varbinary(max),l.[user])=CONVERT(varbinary(max),@user)
                      AND DATALENGTH(l.details)=DATALENGTH(wanted.details)
                      AND CONVERT(varbinary(max),l.details)=CONVERT(varbinary(max),wanted.details)
                )
            ) THROW 51007,'Exact Excel operation journal did not persist',1;
            """;
    }
}

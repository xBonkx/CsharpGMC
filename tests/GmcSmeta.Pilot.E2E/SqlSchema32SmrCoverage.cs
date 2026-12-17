using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static partial class SqlSchema32StructuralChecks
{
    // Called inside the existing kp/main/dop × ordinary/DNS/R4 fixture.
    // Both a full document and its child use the same old aggregate/DML.
    // No COMMIT, fake ACK, installed program or production connection.
    private static void RunSmrCoverage(SqlConnection conn, SqlTransaction tx, string nonce, Guid session,
        long full, long stage, long act, Action<bool, string> check)
    {
        foreach (var target in new[] { full, stage })
        {
            tx.Save("smr_coverage");
            using (var seed = new SqlCommand("""
                UPDATE dbo.contracts SET stage_sum=NULL,smr_mode=N'percent',smr_percent=15.123456
                    WHERE id=@full OR stage_of=@full;
                DECLARE @systems TABLE(id bigint PRIMARY KEY);
                WITH n AS (SELECT TOP(513) ROW_NUMBER() OVER(ORDER BY a.object_id,b.object_id) AS n
                    FROM sys.all_objects a CROSS JOIN sys.all_objects b)
                INSERT dbo.systems(contract_id,name,[order],smr_amount,heading,source_num)
                    OUTPUT inserted.id INTO @systems SELECT @target,N'R10 bulk',n,NULL,N'',N'' FROM n;
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,work_sell,[order],out_of_kp)
                    SELECT id,N'R10 source',N'шт',2,3,4,12.345,0,0 FROM @systems;
                """, conn, tx))
            {
                seed.Parameters.Add("@full", SqlDbType.BigInt).Value = full;
                seed.Parameters.Add("@target", SqlDbType.BigInt).Value = target;
                seed.ExecuteNonQuery();
            }
            var original = SqlSystemSmrTransferOriginal.Read(conn, tx, target, schema32Fixture: true);
            check(original.Systems >= 513, "SMR capture still uses the DML chunk as an operation limit.");
            var command = SqlSystemSmrTransferCommand.CreateOwnedSchema32(nonce, original,
                Guid.NewGuid(), session, Guid.NewGuid());
            Prepare(command);
            var receipt = command.ApplyAndRecordBulk(conn, tx, command.Intent);
            var after = SqlSystemSmrTransferOriginal.Read(conn, tx, target, schema32Fixture: true);
            check(after.Identity.SmrMode.Equals(SqlWriteValue.From("systems")) && original.SameSource(after),
                "SMR transfer lost native source or mode.");
            check(receipt.Changes.Count == original.Systems + 1 && after.Entries.All(entry =>
                receipt.Changes.Single(c => c.Target.Entity == SqlWriteEntity.System && c.Target.Id == entry.Id)
                    .After.Equals(entry.Original)), "SMR transfer lost exact native targets across chunks.");
            var directOriginal = SqlSystemSmrTransferOriginal.Read(conn, tx, target, schema32Fixture: true,
                directSystemId: after.Entries[0].Id, legalDirect: target == full && original.Identity.LegalOwner!.Kind != "kp");
            var direct = SqlSystemSmrTransferCommand.CreateOwnedDirect(nonce, directOriginal,
                Guid.NewGuid(), session, 38.751234m);
            Prepare(direct);
            var directReceipt = direct.ApplyAndRecordDirect(conn, tx, direct.Intent);
            check(directReceipt.Changes.Single().After.Equals(SqlWriteValue.From(38.751234d)),
                "Direct legal/stage system amount lost precision.");

            var reset = SqlSystemSmrTransferCommand.CreateOwnedSchema32(nonce,
                SqlSystemSmrTransferOriginal.Read(conn, tx, target, schema32Fixture: true),
                Guid.NewGuid(), session, Guid.NewGuid());
            Prepare(reset);
            _ = reset.ApplyAndRecordBulk(conn, tx, reset.Intent);
            var noop = SqlSystemSmrTransferCommand.CreateOwnedSchema32(nonce,
                SqlSystemSmrTransferOriginal.Read(conn, tx, target, schema32Fixture: true),
                Guid.NewGuid(), session, Guid.NewGuid());
            Prepare(noop);
            using (var trigger = new SqlCommand($$"""
                CREATE TRIGGER dbo.qa_s01_r10_peers ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{{noop.Intent.OperationId:D}}')
                        UPDATE dbo.acts SET note=note+N' ' WHERE id={{act}};
                END;
                """, conn, tx)) trigger.ExecuteNonQuery();
            var denied = false;
            try { _ = noop.ApplyAndRecordBulk(conn, tx, noop.Intent); }
            catch (SqlWriteDependencyException) { denied = true; }
            check(denied, "Journal trigger changed a saved peer act without rejecting SMR.");
            tx.Rollback("smr_coverage");
        }

        void Prepare(SqlSystemSmrTransferCommand command)
        {
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            check(SqlWritePreparation.Read(conn, tx, prepared.ExecutionScope, prepared.Intent,
                admitMissing: true, schema32FixtureNonce: nonce).State == SqlWriteJournalState.NotRecorded,
                "SMR fixture requires a fresh operation.");
        }
    }
}

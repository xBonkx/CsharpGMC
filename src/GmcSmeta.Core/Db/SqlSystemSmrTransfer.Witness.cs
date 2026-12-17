using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static partial class SqlSystemSmrTransfer
{
    internal static string ReadPeerProof(SqlConnection conn, SqlTransaction tx, SqlTotalsArticleOriginal owner)
    {
        // A stage's own number is not the legal opening-balance key. Bind
        // the existing witness using the full document's actual owner.
        var full = owner.LegalOwner!.StageOf is long parent
            ? SqlTotalsArticleOriginal.Read(conn, tx, parent, schema32Fixture: true, smrOwner: true) : owner;
        return SqlStageTargetCommand.ReadArticleFinancialWitness(conn, tx, full.ContractId, full.LegalOwner!, []);
    }

    // The rounded aggregate is not an exact source original: two native
    // work_sell/qty changes can cancel. Preserve their identity and values.
    internal static string ReadSourceProof(SqlConnection conn, SqlTransaction tx, long contract,
        CancellationToken token)
    {
        var hint = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH (HOLDLOCK)" : "";
        using var cmd = new SqlCommand("SELECT p.id,p.system_id,p.parent_id,p.out_of_kp,p.qty,p.work_sell,p.stage_src " +
            "FROM dbo.systems s JOIN dbo.positions p" + hint + " ON p.system_id=s.id " +
            "WHERE s.contract_id=@id AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0 " +
            "ORDER BY p.id;", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token, CommandBehavior.SequentialAccess);
        return ReadNativeProof(reader, [7], token);
    }

    // These are transaction-local preservation values, never displayed CAS
    // or an Undo snapshot. Only the exact receipt targets are masked. The
    // existing shared KS witness separately proves acts, lines and metadata.
    internal static string ReadRetainedProof(SqlConnection conn, SqlTransaction tx,
        SqlTotalsArticleOriginal owner, long? directSystem)
    {
        using var cmd = new SqlCommand("""
            DECLARE @owners TABLE(id bigint PRIMARY KEY);
            INSERT INTO @owners SELECT c.id FROM dbo.contracts c WITH (HOLDLOCK)
            WHERE c.id=@full OR c.stage_of=@full OR c.id=@id OR c.base_contract_id=@full
                OR c.id=(SELECT base_contract_id FROM dbo.contracts WHERE id=@full);
            SELECT c.id,c.stage_of,c.stage_sum,c.stage_rest,c.locked,
                CASE WHEN c.id=@id AND @system IS NULL THEN NULL ELSE c.smr_mode END,
                c.smr_amount,c.smr_percent,c.transport_amount,c.pnr_amount,c.discount_percent,c.vat_rate,
                c.pnr_cost,c.transport_cost,c.consumables_cost,c.other_cost,c.reserve_cost,c.transport_note,
                c.kind,c.form,c.company_id,c.agreement_id,c.base_contract_id,c.number,c.annex_number
            FROM @owners o JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=o.id ORDER BY c.id;
            SELECT s.id,s.contract_id,s.parent_id,s.stage_sys_src,s.[order],s.name,s.heading,s.source_num,
                CASE WHEN s.contract_id=@id AND (@system IS NULL OR s.id=@system) THEN NULL ELSE s.smr_amount END
            FROM @owners o JOIN dbo.systems s WITH (HOLDLOCK) ON s.contract_id=o.id
            WHERE @system IS NULL OR s.id=@system ORDER BY s.id;
            SELECT p.id,p.system_id,p.parent_id,p.stage_src,p.out_of_kp,p.qty,p.price,p.work_price,p.work_sell,p.formulas
            FROM @owners o JOIN dbo.systems s ON s.contract_id=o.id
                JOIN dbo.positions p WITH (HOLDLOCK) ON p.system_id=s.id
            WHERE @system IS NULL OR s.id=@system ORDER BY p.id;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = owner.ContractId;
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = owner.LegalOwner!.StageOf ?? owner.ContractId;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = (object?)directSystem ?? DBNull.Value;
        using var reader = cmd.ExecuteReader(CommandBehavior.SequentialAccess);
        return ReadNativeProof(reader, [25, 9, 10]);
    }

    internal static string ReadNativeProof(DbDataReader reader, int[] columns, CancellationToken token = default) =>
        SqlWriteFingerprint.ComputeEvidence(writer =>
        {
            SqlWriteBinaryCodec.Text(writer, "smr-native-v1");
            for (var set = 0; set < columns.Length; set++)
            {
                if (reader.FieldCount != columns[set]) throw new InvalidDataException("Неполное свидетельство СМР.");
                writer.Write(columns[set]);
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    writer.Write(true);
                    for (var col = 0; col < columns[set]; col++)
                        SqlNativeValueWitness.WriteEvidence(writer, reader, col, token);
                }
                writer.Write(false);
                if (reader.NextResult() != (set + 1 < columns.Length))
                    throw new InvalidDataException("Неоднозначное свидетельство СМР.");
            }
        });
}

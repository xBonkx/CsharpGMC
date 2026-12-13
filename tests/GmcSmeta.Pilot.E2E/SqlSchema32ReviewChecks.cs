using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Isolated synthetic shape review, not a production migration.
/// All synthetic v31/v32 additions and membership changes roll back.</summary>
internal static class SqlSchema32ReviewChecks
{
    internal static string[] Run(string cs, string nonce, int contract, long row, string output)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        var before = SqlWriteSchemaReview.CaptureOwned(cs, nonce);
        var results = new List<string>();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        if (before.Environment.Schema != "28" || before.Environment.ProtocolFootprint ||
            !before.Blockers.Any(b => b.Contains("schema32", StringComparison.Ordinal)))
            throw new InvalidOperationException("Expected unmodified schema28 fixture.");
        Pass("s1_schema_review_schema28_does_not_claim_schema32");
        using var conn = SqlServerDatabase.Open(cs);
        SqlWriteSchemaReview.Report shape;
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            void Execute(string sql)
            {
                using var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = 30 };
                cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract;
                cmd.ExecuteNonQuery();
            }
            // Synthetic minimum review shape only: do not label it an actual
            // schema32 copy. PilotSchema already has simplified agreement
            // tables; the real migration must be rehearsed separately.
            Execute("""
                ALTER TABLE dbo.contracts ADD discount_percent float NOT NULL DEFAULT(0),
                    agreement_id bigint NULL, annex_number nvarchar(200) NOT NULL DEFAULT N'';
                ALTER TABLE dbo.acts ADD discount_percent float NOT NULL DEFAULT(0),
                    section_amounts_json nvarchar(max) NOT NULL DEFAULT N'',
                    discount_override bit NOT NULL DEFAULT(0), manual_total_cents bigint NOT NULL DEFAULT(-1);
                ALTER TABLE dbo.agreements ADD row_version rowversion NOT NULL;
                ALTER TABLE dbo.agreements ADD CONSTRAINT UQ_s1_review_agreement_object UNIQUE(id,object_id);
                ALTER TABLE dbo.contracts ADD CONSTRAINT FK_s1_review_contract_agreement_object
                    FOREIGN KEY(agreement_id,object_id) REFERENCES dbo.agreements(id,object_id);
                CREATE TABLE dbo.agreement_migration_links(document_id bigint NOT NULL PRIMARY KEY,agreement_id bigint NOT NULL);
                INSERT dbo.meta([key],[value]) VALUES(N'agr10_schema_manifest',N'AGR10-expand-1');
                UPDATE dbo.meta SET [value]=N'32' WHERE [key]=N'schema_version';
                """);
            shape = SqlWriteSchemaReview.Capture(conn, tx, nonce);
            if (shape.Environment.Schema != "32" || shape.Environment.AgreementManifest != "AGR10-expand-1" ||
                shape.Blockers.Any(b => b.StartsWith("Missing or incompatible column:", StringComparison.Ordinal) ||
                    b.StartsWith("Unreviewed length/nullability:", StringComparison.Ordinal) ||
                    b.StartsWith("Unreviewed text capacity:", StringComparison.Ordinal) ||
                    b.StartsWith("Missing trusted composite", StringComparison.Ordinal)))
                throw new InvalidOperationException("Synthetic review shape did not match the narrow schema32 checks.");
            if (!shape.Blockers.Any(b => b.StartsWith("Schema report is not writer admission", StringComparison.Ordinal)))
                throw new InvalidOperationException("Diagnostic must never grant writer admission.");
            Pass("s1_schema32_shape_review_requires_separate_writer_proof");

            var targets = new[] { ((long)contract, row), ((long)contract, row + 1), ((long)contract + 100000, row + 2) };
            void Expect(params long[] expected)
            {
                var actual = SqlPlainPositionRead.ReviewSchema32NoteTargets(conn, tx, nonce, targets);
                if (!actual.SequenceEqual(expected))
                    throw new InvalidOperationException("Schema32 note target classification mismatch.");
            }
            Expect(row, row + 1);
            Execute("UPDATE dbo.contracts SET annex_number=N' ' WHERE id=@contract;");
            Expect();
            Execute("UPDATE dbo.contracts SET annex_number=N'' WHERE id=@contract;");
            Expect(row,row+1);
            Execute("""
                INSERT dbo.agreements(object_id) SELECT object_id FROM dbo.contracts WHERE id=@contract;
                UPDATE dbo.contracts SET agreement_id=CONVERT(bigint,SCOPE_IDENTITY()) WHERE id=@contract;
                """);
            Expect();
            Execute("UPDATE dbo.contracts SET agreement_id=NULL WHERE id=@contract;");
            Expect(row,row+1);
            Execute("""
                INSERT dbo.agreement_migration_links(document_id,agreement_id)
                    SELECT @contract,MIN(id) FROM dbo.agreements;
                """);
            Expect();
            Execute("DELETE dbo.agreement_migration_links WHERE document_id=@contract;");
            Expect(row,row+1);
            Execute("UPDATE dbo.contracts SET locked=1 WHERE id=@contract;");
            Expect();
            Execute("UPDATE dbo.contracts SET locked=0 WHERE id=@contract;");
            Expect(row,row+1);
            Pass("s1_schema32_readonly_note_review_refuses_linked_annex_mapped_locked_foreign_targets");

            // Deliberately roll back every shape and eligibility experiment.
            tx.Rollback();
        }
        var after = SqlWriteSchemaReview.CaptureOwned(cs, nonce);
        if (after.Environment != before.Environment ||
            !after.Columns.SequenceEqual(before.Columns) ||
            !after.ForeignKeys.SequenceEqual(before.ForeignKeys) ||
            !after.Indexes.SequenceEqual(before.Indexes) ||
            !after.Triggers.SequenceEqual(before.Triggers))
            throw new InvalidOperationException("Synthetic review rollback changed the original metadata shape.");
        Pass("s1_schema32_review_rolls_back_synthetic_extensions");
        File.WriteAllText(Path.Combine(output, "schema32-review.json"), JsonSerializer.Serialize(
            new { Scope = "Synthetic shape only; not admission or actual schema32 migration",
                Before = before, SyntheticShape = shape, AfterRollback = after, Outcomes = results },
            new JsonSerializerOptions { WriteIndented = true }));
        return results.ToArray();
    }
}

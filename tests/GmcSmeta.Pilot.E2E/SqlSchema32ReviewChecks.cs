using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Isolated synthetic shape review, not a production migration.
/// All synthetic v31/v32 additions and membership changes roll back.</summary>
internal static class SqlSchema32ReviewChecks
{
    // Same minimum synthetic shape for review and writer rehearsal. Not the
    // real AGR10 migration, and never applied to a restored/working database.
    internal const string SyntheticShapeDdl = """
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
                -- Short leading owner keys only; nvarchar(max) paths are not index keys.
                -- Synthetic evidence, not a migration or a physical-lock guarantee.
                CREATE INDEX IX_s1_attachments_owner ON dbo.attachments(contract_id,is_primary,id);
                CREATE INDEX IX_s1_agreement_files_hash ON dbo.agreement_files(agreement_id,role,sha256);
                CREATE INDEX IX_s1_agreement_files_history ON dbo.agreement_files(agreement_id,role,signed,id);
                INSERT dbo.meta([key],[value]) VALUES(N'agr10_schema_manifest',N'AGR10-expand-1');
                UPDATE dbo.meta SET [value]=N'32' WHERE [key]=N'schema_version';
                """;

    // Separate explicitly approved read-only copy; never use the application's
    // normal connection string or attempt to provision/restore the database.
    internal static int RunRestoredCopy(string outputFile)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("GMC_S1_SCHEMA_REVIEW_APPROVED") != "1")
                throw new InvalidOperationException("Explicit read-only copy review approval required.");
            var cs = Environment.GetEnvironmentVariable("GMC_S1_SCHEMA_REVIEW_CS")
                ?? throw new InvalidOperationException("Dedicated review connection required.");
            var nonce = Environment.GetEnvironmentVariable("GMC_S1_SCHEMA_REVIEW_NONCE")
                ?? throw new InvalidOperationException("Dedicated review copy nonce required.");
            var path = Path.GetFullPath(outputFile);
            if (File.Exists(path)) throw new InvalidOperationException("Choose a new evidence file.");
            var report = SqlWriteSchemaReview.CaptureRestoredReviewCopy(cs, nonce);
            // CreateNew avoids overwriting a previous evidence artifact, including
            // when another reviewer races this invocation.
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, new { Scope = "Read-only restored copy metadata; not writer admission", Report = report },
                new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine("Schema review report written. No migration or writer admission.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Schema review failed: " + ex.GetType().Name);
            return 1;
        }
    }

    internal static string[] Run(string cs, string nonce, int contract, long row, string output)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        var before = SqlWriteSchemaReview.CaptureOwned(cs, nonce);
        var results = new List<string>();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        if (before.Environment.Schema != "28" || before.Environment.ProtocolFootprint ||
            !before.Blockers.Any(b => b.Contains("schema32", StringComparison.Ordinal)))
            throw new InvalidOperationException("Expected unmodified schema28 fixture.");
        if (before.Environment.RuntimeDatabasePrivilegesRestricted != false ||
            !before.Blockers.Any(b => b.StartsWith("Restricted runtime database privileges not established", StringComparison.Ordinal)))
            throw new InvalidOperationException("Fixture administrator must not be reported as a restricted runtime writer.");
        Pass("s1_schema_review_schema28_does_not_claim_schema32");
        using var conn = SqlServerDatabase.Open(cs);
        if (before.Environment.RuntimeServerPrivilegeScreenPassed is not bool serverScreen ||
            (!serverScreen) != before.Blockers.Any(b => b.StartsWith(
                "Restricted runtime server privileges not established", StringComparison.Ordinal)))
            throw new InvalidOperationException("Server privilege screen and diagnostic must agree.");
        using (var serverControl = new SqlCommand("SELECT HAS_PERMS_BY_NAME(NULL,NULL,N'CONTROL SERVER');", conn))
            if (Equals(serverControl.ExecuteScalar(), 1) && serverScreen)
                throw new InvalidOperationException("Server administrator must not pass the runtime privilege screen.");
        Pass("s1_schema_review_reports_actual_server_privilege_screen");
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
            Execute(SyntheticShapeDdl);
            shape = SqlWriteSchemaReview.Capture(conn, tx, nonce);
            if (shape.Environment.Schema != "32" || shape.Environment.AgreementManifest != "AGR10-expand-1" ||
                shape.Blockers.Any(b => b.StartsWith("Missing or incompatible column:", StringComparison.Ordinal) ||
                    b.StartsWith("Unreviewed length/nullability:", StringComparison.Ordinal) ||
                    b.StartsWith("Unreviewed text capacity:", StringComparison.Ordinal) ||
                    b.StartsWith("Unreviewed numeric storage:", StringComparison.Ordinal) ||
                    b.StartsWith("Missing unfiltered unique procurement position identity", StringComparison.Ordinal) ||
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

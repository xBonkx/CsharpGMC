using GmcSmeta.Core.Db;
using static GmcSmeta.Core.Db.SqlWriteSchemaReview;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteSchemaReviewTests
{
    [Fact]
    public void RuntimeStoragePlanPreservesStrictAdmissionAndAcceptsOnlyReviewedLegacyWidths()
    {
        var columns=Columns().Select(c=>c.Table is "systems" or "positions" && c.Name=="order"
            ?c with {Type="bigint",Length=8,Precision=19}:c.Table=="contracts"&&c.Name=="locked_at"
            ?c with {Scale=6,Precision=26}:c).ToArray();
        var report=new Report(Healthy(),columns,Composite(),Keys(),[],[]);
        Assert.Throws<InvalidOperationException>(()=>RequireRuntimeInstallShape(report,true));
        var planned=SqlRuntimeSchemaPreparation.PlannedShape(report);
        RequireRuntimeInstallShape(planned,true);
        Assert.Equal("bigint",report.Columns.Single(c=>c.Table=="systems"&&c.Name=="order").Type);
        Assert.Equal("int",planned.Columns.Single(c=>c.Table=="systems"&&c.Name=="order").Type);
        var unknown=report with {Columns=columns.Select(c=>c.Table=="contracts"&&c.Name=="locked_at"?c with {Scale=5,Precision=25}:c).ToArray()};
        Assert.Throws<InvalidOperationException>(()=>SqlRuntimeSchemaPreparation.PlannedShape(unknown));
    }

    [Fact]
    public void RestoredCopyJsonNamesRequiredPhysicalRangesWithoutClaimingLockProof()
    {
        ForeignKey[] ownershipAndCatalogFks =
        [
            new("positions", "synthetic_position_catalog_fk", "catalog_item_id", "dbo", "catalog_items", "id",
                1, "SET_NULL", "NO_ACTION", false, false),
            new("price_history", "synthetic_price_catalog_fk", "item_id", "dbo", "catalog_items", "id",
                1, "CASCADE", "NO_ACTION", false, false),
            new("systems", "fk_system_contract", "contract_id", "dbo", "contracts", "id",
                1, "NO_ACTION", "NO_ACTION", false, false),
            new("spec_revisions", "fk_revision_contract", "contract_id", "dbo", "contracts", "id",
                1, "NO_ACTION", "NO_ACTION", false, true)
        ];
        var report = new Report(Healthy(), Columns(), [.. Composite(), .. ownershipAndCatalogFks], Keys(), [], []);
        using var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new { Report = report }));
        var reported = json.RootElement.GetProperty("Report");
        Assert.Empty(reported.GetProperty("MovementShape").GetProperty("PositionIdOrderCandidates").EnumerateArray());
        var ranges = reported.GetProperty("PhysicalRanges");
        Assert.Equal(10, ranges.GetArrayLength());
        Assert.Equal(
            new[] { "positions.parent_id", "positions.stage_src", "act_lines.position_id", "shipment_lines.position_id",
                "systems.parent_id", "systems.stage_sys_src", "positions.catalog_item_id", "price_history.item_id",
                "systems.contract_id", "spec_revisions.contract_id" },
            ranges.EnumerateArray().Select(range => range.GetProperty("Table").GetString() + "." + range.GetProperty("Column").GetString()));
        Assert.All(ranges.EnumerateArray(), range =>
            Assert.Equal("MissingOrUnusable", range.GetProperty("Status").GetString()));
        // Catalog FK actions are separate evidence and cannot substitute for either child index.
        Assert.Equal(new[] { "SET_NULL", "CASCADE" }, reported.GetProperty("ForeignKeys").EnumerateArray()
            .Where(fk => fk.GetProperty("ReferencedTable").GetString() == "catalog_items")
            .Select(fk => fk.GetProperty("DeleteAction").GetString()));
    }

    [Theory]
    [InlineData("positions", "parent_id", true, "MissingOrUnusable")]
    [InlineData("positions", "parent_id", false, "MetadataVisibilityUnverified")]
    [InlineData("positions", "catalog_item_id", true, "MissingOrUnusable")]
    [InlineData("positions", "catalog_item_id", false, "MetadataVisibilityUnverified")]
    [InlineData("price_history", "item_id", true, "MissingOrUnusable")]
    [InlineData("price_history", "item_id", false, "MetadataVisibilityUnverified")]
    [InlineData("systems", "contract_id", true, "MissingOrUnusable")]
    [InlineData("systems", "contract_id", false, "MetadataVisibilityUnverified")]
    [InlineData("spec_revisions", "contract_id", true, "MissingOrUnusable")]
    [InlineData("spec_revisions", "contract_id", false, "MetadataVisibilityUnverified")]
    public void PhysicalRangeEvidenceRequiresEligibleLeadingKeys(string table, string edge,
        bool metadataVisible, string missingStatus)
    {
        IndexColumn Index(string name, string? column = null, int ordinal = 1, bool rowstore = true,
            bool disabled = false, bool filtered = false, bool included = false, bool hypothetical = false) =>
            new(table, name, column ?? edge, ordinal, false, false, disabled, filtered, included)
                { DiskBasedRowstore = rowstore, Hypothetical = hypothetical };

        IndexColumn[] indexes =
        [
            Index("candidate_z"), Index("candidate_a"), Index("candidate_a", "id", ordinal: 2),
            Index("non_rowstore", rowstore: false), Index("disabled", disabled: true),
            Index("filtered", filtered: true), Index("included", included: true),
            Index("hypothetical", hypothetical: true), Index("non_leading", ordinal: 2),
            Index("wrong_table") with { Table = "other" },
            Index("catalog_unique_key", "key") with { Table = "catalog_items", Unique = true }
        ];
        var report = new Report(Healthy() with { MetadataVisible = metadataVisible }, Columns(), Composite(), indexes, [], []);
        var ranges = report.PhysicalRanges;
        var range = Assert.Single(ranges, r => r.Table == table && r.Column == edge);
        Assert.Equal("CandidateLeadingKeys", range.Status);
        Assert.Equal(new[] { "candidate_a", "candidate_z" }, range.CandidateIndexes);
        Assert.All(ranges.Where(r => r != range), other =>
        {
            Assert.Equal(missingStatus, other.Status);
            Assert.Empty(other.CandidateIndexes);
        });
    }

    [Theory]
    [InlineData("bigint", 8)]
    [InlineData("int", 4)]
    public void MovementReviewSeparatesPilotLeadingSeekFromExplicitOrderedRange(string idType, int idLength)
    {
        var report = MovementReport(idType, idLength);
        var evidence = report.MovementShape;
        Assert.Empty(evidence.Blockers);
        Assert.Equal(new[] { "IX_pilot_movements_position" }, evidence.PositionSeekCandidates);
        Assert.Empty(evidence.PositionIdOrderCandidates);
        var ordered = report with { Indexes = report.Indexes.Append(
            MovementKey("IX_pilot_movements_position", "id", 2)).Where(
                i => i.Column != "kind").ToArray() };
        Assert.Equal(new[] { "IX_pilot_movements_position" }, ordered.MovementShape.PositionIdOrderCandidates);
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("filtered")]
    [InlineData("hypothetical")]
    [InlineData("included")]
    [InlineData("non-rowstore")]
    [InlineData("non-leading")]
    public void MovementReviewRejectsUnusableRangeCandidates(string flaw)
    {
        var report = MovementReport();
        var key = report.Indexes[1];
        key = flaw switch
        {
            "disabled" => key with { Disabled = true },
            "filtered" => key with { Filtered = true },
            "hypothetical" => key with { Hypothetical = true },
            "included" => key with { Included = true },
            "non-rowstore" => key with { DiskBasedRowstore = false },
            _ => key with { Ordinal = 3 }
        };
        report = report with { Indexes = [report.Indexes[0], key, report.Indexes[2]] };
        Assert.Empty(report.MovementShape.PositionSeekCandidates);
        Assert.Empty(report.MovementShape.PositionIdOrderCandidates);
        Assert.Contains(report.MovementShape.Blockers, x => x.Contains("position_id seek"));
    }

    [Fact]
    public void MovementReviewDoesNotCertifyHiddenMetadataOrAlterOtherAdapterAdmission()
    {
        var report = MovementReport();
        var broken = report with
        {
            Environment = report.Environment with { MetadataVisible = false },
            Columns = report.Columns.Select(c => c.Name == "qty" ? c with { Precision = 24 } : c).ToArray(),
            ForeignKeys = [report.ForeignKeys[0] with { Untrusted = true }],
            Indexes = report.Indexes.Select(i => i.Column == "id" ? i with { IgnoreDuplicateKey = true } : i).ToArray()
        };
        Assert.Contains(broken.MovementShape.Blockers, x => x.Contains("visibility"));
        Assert.Empty(broken.MovementShape.PositionSeekCandidates);
        var shape = (broken with { Environment = report.Environment }).MovementShape;
        Assert.Contains(shape.Blockers, x => x.Contains("float(53)"));
        Assert.Contains(shape.Blockers, x => x.Contains("ownership FK"));
        Assert.Contains(shape.Blockers, x => x.Contains("unique movement identity"));
        Assert.DoesNotContain(Assess(Healthy(), Columns(), Composite(), Keys(), []),
            x => x.Contains("movement identity") || x.Contains("position_id seek") || x.Contains("movement position ownership"));
    }

    private static IndexColumn MovementKey(string name, string column, int ordinal, bool primary = false)
        => new("movements", name, column, ordinal, primary, primary, false, false, false) { DiskBasedRowstore = true };

    private static Report MovementReport(string idType = "bigint", int idLength = 8) =>
        new(Healthy(), [
            new("movements", "id", idType, idLength, idLength == 8 ? 19 : 10, 0, false, true, false, null, false),
            new("movements", "position_id", "bigint", 8, 19, 0, false, false, false, null, false),
            new("positions", "id", "bigint", 8, 19, 0, false, true, false, null, false),
            new("movements", "qty", "float", 8, 53, 0, false, false, false, null, false)
        ], [
            new("movements", "FK_PilotMovementPosition", "position_id", "dbo", "positions", "id", 1,
                "NO_ACTION", "NO_ACTION", false, false)
        ], [
            MovementKey("PK_movements", "id", 1, primary: true),
            MovementKey("IX_pilot_movements_position", "position_id", 1),
            MovementKey("IX_pilot_movements_position", "kind", 2)
        ], [], []);

    private static Header Healthy() => new("16.0.1000.6", 160, 1, true, true, "32", "AGR10-expand-1", false)
        { RuntimeDatabasePrivilegesRestricted = true, RuntimeServerPrivilegeScreenPassed = true };

    private static Column[] Columns()
    {
        return Required32.Select(c =>
        {
            var generatedId = c.Column=="id" && c.Type=="bigint";
            var shape = generatedId ? (8,false) : (c.Table,c.Column) switch
            {
                ("meta","key") => (128,false),
                ("objects","archived") or ("contracts","stage_rest") or ("agreements","archived") => (1,false),
                ("contracts","object_id") or ("systems","contract_id") or ("positions","system_id") or
                    ("agreements","object_id") or ("companies","id") or
                    ("agreement_migration_links","document_id") or ("agreement_migration_links","agreement_id") => (8,false),
                ("contracts","company_id") or ("contracts","base_contract_id") or ("contracts","stage_of") or
                    ("positions","parent_id") or ("positions","stage_src") or ("positions","catalog_item_id") or
                    ("agreements","company_id") => (8,true),
                ("companies","name") => (510,false),
                ("contracts","agreement_id") => (8,true),
                ("contracts","locked") => (1,false),
                ("contracts","locked_by") => (128,false),
                ("contracts","locked_at") => (8,true),
                ("contracts","annex_number") => (400,false),
                ("contracts","discount_percent") or ("acts","discount_percent") or
                    ("acts","manual_total_cents") or ("agreements","row_version") => (8,false),
                ("acts","discount_override") or ("positions","out_of_kp") => (1,false),
                ("positions","qty") or ("positions","price") or
                    ("shipment_lines","qty") or ("movements","qty") or
                    ("shipment_lines","position_id") or ("movements","position_id") => (8,false),
                ("positions","source_row") => (8,true),
                ("positions","num") or ("positions","unit") or ("systems","source_num") or ("contracts","date") => (64,false),
                ("positions","basis") => (128,false),
                ("positions","cost_color") => (32,false),
                ("systems","heading") or ("contracts","name") or ("contracts","ks_site_part") => (510,false),
                ("contracts","kp_phase") => (48,false),
                ("contracts","m2_mode") => (16,false),
                ("positions","purchase_price") or ("positions","work_price") or
                    ("positions","work_cost") or ("positions","work_sell") => (8,true),
                ("procurement","id") or ("procurement","position_id") => (8,false),
                ("procurement","supplier_id") => (8,true),
                ("procurement","order_ref") or ("procurement","invoice_ref") => (256,false),
                ("procurement","due_date") or ("procurement","paid_date") => (3,true),
                ("objects","archived_on") => (3,true),
                ("procurement","stage") => (32,false),
                ("procurement","source") or ("contracts","smr_mode") => (16,false),
                ("procurement","updated_by") => (128,false),
                ("suppliers","name") or ("systems","name") => (510,false),
                ("systems","order") or ("positions","order") => (4,false),
                ("systems","stage_sys_src") or ("systems","parent_id") => (8,true),
                ("acts","id") or ("acts","contract_id") or ("acts","gross_adjustment_cents") => (8,false),
                ("acts","signed") or ("acts","smr_by_system") or ("acts","rows_exact") => (1,false),
                ("acts","number") or ("contracts","form") => (64,false),
                ("acts","date") or ("acts","period_from") or ("acts","period_to") => (3,true),
                ("acts","pnr_amount") or ("acts","transport_amount") or ("acts","smr_amount") => (8,false),
                ("contracts","number") => (128,false),
                ("contracts","kind") => (32,false),
                ("act_lines","qty_formula") => (-1,false),
                ("objects","name") or ("objects","customer") or ("objects","address") or
                    ("attachments","name") or ("agreement_files","original_name") => (510,false),
                ("objects","folder") => (1000,false),
                ("objects","form") or ("tags","key") or ("attachments","role") or
                    ("agreement_files","role") or ("change_log","entity") or ("change_log","action") => (64,false),
                ("tags","name") => (240,false),
                ("trash","kind") => (32,false),
                ("trash","deleted_by") or ("attachments","added_by") or ("change_log","user") => (128,false),
                ("tags","id") or ("trash","id") or ("trash","rows") or ("attachments","id") or
                    ("attachments","contract_id") or ("attachments","size") or ("agreement_files","id") or
                    ("agreement_files","agreement_id") or ("change_log","id") => (8,false),
                ("attachments","is_primary") or ("agreement_files","signed") => (1,false),
                ("agreement_files","file_address") => (4000,false),
                ("agreement_files","sha256") => (32,false),
                ("agreement_files","created_utc") or ("attachments","added_at") or ("trash","deleted_at") or
                    ("change_log","ts") or ("procurement","updated_at") => (8,false),
                ("change_log","entity_id") or ("change_log","contract_id") or ("change_log","object_id") => (8,true),
                _ when c.Table=="act_lines" => (8,false),
                _ when c.Type == "float" => (8,true),
                _ => (-1,false)
            };
            return new Column(c.Table,c.Column,c.Type,shape.Item1,c.Type=="float"?53:0,c.Type=="datetime2" ? 7 : 0,shape.Item2,generatedId,false,null,false);
        }).ToArray();
    }

    private static ForeignKey[] Composite() =>
    [
        new("contracts","fk","agreement_id","dbo","agreements","id",1,"NO_ACTION","NO_ACTION",false,false),
        new("contracts","fk","object_id","dbo","agreements","object_id",2,"NO_ACTION","NO_ACTION",false,false),
        new("attachments","fk_attachment","contract_id","dbo","contracts","id",1,"CASCADE","NO_ACTION",false,false),
        new("agreement_files","fk_file","agreement_id","dbo","agreements","id",1,"NO_ACTION","NO_ACTION",false,false)
    ];

    private static IndexColumn[] Keys() =>
        new[] { "objects", "contracts", "systems", "positions", "agreements", "companies", "procurement", "suppliers", "acts", "act_lines",
            "tags", "trash", "attachments", "agreement_files", "change_log" }
            .Select(t => new IndexColumn(t,"pk","id",1,true,true,false,false,false) { DiskBasedRowstore = true })
            .Concat(new[]
            {
                new IndexColumn("meta","pk","key",1,true,true,false,false,false),
                new IndexColumn("agreement_migration_links","pk","document_id",1,true,true,false,false,false),
                new IndexColumn("procurement","uq_position","position_id",1,false,true,false,false,false),
                new IndexColumn("suppliers","uq_name","name",1,false,true,false,false,false),
                new IndexColumn("tags","uq_key","key",1,false,true,false,false,false)
            }.Select(i => i with { DiskBasedRowstore = true })).ToArray();

    [Theory]
    [InlineData("missing", "Missing or incompatible column")]
    [InlineData("computed", "Missing or incompatible column")]
    [InlineData("wrong-type", "Missing or incompatible column")]
    [InlineData("wrong-width", "Unreviewed length/nullability")]
    [InlineData("not-null", "Unreviewed length/nullability")]
    public void ObjectHeaderReviewRequiresNativeNullableArchiveDate(string defect, string message)
    {
        var native = new Column("objects","archived_on","date",3,10,0,true,false,false,null,false);
        var columns = Columns().Where(c => (c.Table,c.Name)!=("objects","archived_on")).ToList();
        if (defect != "missing")
            columns.Add(defect switch
            {
                "computed" => native with { Computed=true },
                "wrong-type" => native with { Type="datetime2" },
                "wrong-width" => native with { Length=8 },
                "not-null" => native with { Nullable=false },
                _ => throw new ArgumentOutOfRangeException(nameof(defect))
            });

        Assert.Contains(message + ": objects.archived_on", Assess(Healthy(),columns,Composite(),Keys(),[]));
        Assert.Throws<InvalidOperationException>(() =>
            RequireSyntheticInstallShape(new Report(Healthy(),columns,Composite(),Keys(),[],[])));
    }

    [Theory]
    [InlineData(true, 7, 8, "Unreviewed length/nullability")]
    [InlineData(false, 6, 8, "Unreviewed datetime2 precision")]
    [InlineData(false, 4, 7, "Unreviewed length/nullability")]
    public void SignedAgreementFileReviewRequiresExactCreatedUtcShape(bool nullable, int scale, int length, string message)
    {
        var columns = Columns().Select(c => (c.Table,c.Name) == ("agreement_files","created_utc")
            ? c with { Nullable = nullable, Scale = scale, Length = length } : c).ToArray();

        Assert.Contains(message + ": agreement_files.created_utc", Assess(Healthy(), columns, Composite(), Keys(), []));
        Assert.Throws<InvalidOperationException>(() =>
            RequireSyntheticInstallShape(new Report(Healthy(), columns, Composite(), Keys(), [], [])));
    }

    [Theory]
    [InlineData("meta","key",126,false,0)]
    [InlineData("meta","key",-1,false,0)]
    [InlineData("meta","key",128,true,0)]
    [InlineData("meta","value",256,false,0)]
    [InlineData("contracts","object_id",8,true,0)]
    [InlineData("positions","parent_id",8,false,0)]
    [InlineData("agreements","archived",1,true,0)]
    [InlineData("agreement_migration_links","document_id",8,true,0)]
    [InlineData("attachments","added_at",8,false,6)]
    [InlineData("trash","deleted_at",8,false,5)]
    [InlineData("change_log","ts",8,true,7)]
    [InlineData("procurement","updated_at",8,false,6)]
    public void StructuralAndServiceOriginalsRequireNativeStorage(string table, string name, int length, bool nullable, int scale)
    {
        var report = new Report(Healthy(), Columns(), Composite(), Keys(), [], []);
        RequireSyntheticInstallShape(report);
        var invalid = report.Columns.Select(c => c.Table == table && c.Name == name
            ? c with { Length=length, Nullable=nullable, Scale=scale } : c).ToArray();
        Assert.Contains(Assess(report.Environment, invalid, report.ForeignKeys, report.Indexes, report.Triggers),
            b => b.StartsWith("Unreviewed", StringComparison.Ordinal) && b.EndsWith(table+"."+name, StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Columns=invalid }));
    }

    [Theory]
    [InlineData("meta","key","metadata key identity")]
    [InlineData("agreement_migration_links","document_id","agreement migration document identity")]
    [InlineData("suppliers","name","supplier name identity")]
    [InlineData("companies","id","primary identity: companies")]
    public void ServiceIdentityRequiresAnEnforcedDiskBasedSingleColumnKey(string table, string column, string reason)
    {
        var report = new Report(Healthy(), Columns(), Composite(), Keys(), [], []);
        RequireSyntheticInstallShape(report);
        bool Target(IndexColumn i) => i.Table == table && i.Column == column;
        var target = Assert.Single(report.Indexes.Where(Target));
        foreach (var invalid in new[]
        {
            report.Indexes.Where(i => !Target(i)).ToArray(),
            report.Indexes.Select(i => Target(i) ? i with { DiskBasedRowstore=false } : i).ToArray(),
            report.Indexes.Select(i => Target(i) ? i with { Disabled=true } : i).ToArray(),
            report.Indexes.Select(i => Target(i) ? i with { Filtered=true } : i).ToArray(),
            report.Indexes.Select(i => Target(i) ? i with { Hypothetical=true } : i).ToArray(),
            report.Indexes.Append(target with { Column="other", Ordinal=2 }).ToArray(),
            report.Indexes.Select(i => Target(i) ? i with { Included=true } : i).ToArray()
        })
        {
            Assert.Contains(Assess(report.Environment, report.Columns, report.ForeignKeys, invalid, report.Triggers),
                b => b.Contains(reason, StringComparison.Ordinal));
            Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Indexes=invalid }));
        }
        // INCLUDE columns are not part of uniqueness. Neither is the wider
        // nvarchar key capacity an incompatibility for a bounded input.
        RequireSyntheticInstallShape(report with
        {
            Indexes=report.Indexes.Append(target with { Column="included", Ordinal=0, Included=true }).ToArray(),
            Columns=report.Columns.Select(c => (c.Table,c.Name)==("meta","key") ? c with { Length=512 } : c).ToArray()
        });
    }

    [Fact]
    public void NativeGeneratedIdsAndExplicitMigrationLinksAreSeparateFromUniqueKeys()
    {
        var report = new Report(Healthy(), Columns(), Composite(), Keys(), [], []);
        RequireSyntheticInstallShape(report);
        // Keep the entire reviewed generated-ID surface covered, including
        // audit rows and attachments as well as root/structural inserts.
        var generated = report.Indexes.Where(i => i.Primary && i.Column=="id").ToArray();
        Assert.Equal(15, generated.Length);
        foreach (var key in generated)
        {
            var id = Assert.Single(report.Columns.Where(c => c.Table==key.Table && c.Name=="id"));
            Assert.True(id.Identity);
            foreach (var invalidId in new[]
            {
                id with { Identity=false },
                id with { Identity=false, HasDefault=true },
                id with { Length=4 },
                id with { Nullable=true }
            })
            {
                var invalid = report.Columns.Select(c => c==id ? invalidId : c).ToArray();
                Assert.Contains("Unreviewed generated identity: " + key.Table + ".id",
                    Assess(report.Environment, invalid, report.ForeignKeys, report.Indexes, report.Triggers));
                Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Columns=invalid }));
            }
        }
        foreach (var name in new[] { "document_id", "agreement_id" })
        {
            var link = Assert.Single(report.Columns.Where(c => c.Table=="agreement_migration_links" && c.Name==name));
            var invalid = report.Columns.Select(c => c==link ? c with { Identity=true } : c).ToArray();
            Assert.Contains("Unreviewed generated migration link: agreement_migration_links." + name,
                Assess(report.Environment, invalid, report.ForeignKeys, report.Indexes, report.Triggers));
            Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Columns=invalid }));
        }
    }

    [Fact]
    public void EvenCompatibleSyntheticMetadataCannotAuthorizeWriter()
    {
        var issues = Assess(Healthy(), Columns(), Composite(), Keys(), []);
        Assert.Single(issues);
        Assert.Contains("not writer admission", issues[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void PrivilegedOrUnknownRuntimeDatabasePrincipalIsReportedWithoutAuthorizingWrites(bool? restricted)
    {
        var header = Healthy() with { RuntimeDatabasePrivilegesRestricted = restricted };
        var issues = Assess(header, Columns(), Composite(), Keys(), []);
        Assert.Contains(issues,b => b.StartsWith("Restricted runtime database privileges not established", StringComparison.Ordinal));
        Assert.Contains(issues,b => b.Contains("not writer admission", StringComparison.Ordinal));
        Assert.Contains("N'ALTER ANY ROLE'", RuntimeDatabasePrivilegesPredicate);
        Assert.Contains("N'ALTER ANY APPLICATION ROLE'", RuntimeDatabasePrivilegesPredicate);
        Assert.Contains("N'ALTER ANY DATABASE DDL TRIGGER'", RuntimeDatabasePrivilegesPredicate);
        Assert.Contains("IS_ROLEMEMBER(N'db_datawriter')=0", RuntimeDatabasePrivilegesPredicate);
        Assert.Contains("HAS_PERMS_BY_NAME(N'dbo',N'SCHEMA',N'UPDATE')=0", RuntimeDatabasePrivilegesPredicate);
        Assert.Contains("N'TAKE OWNERSHIP'", RuntimeDatabasePrivilegesPredicate);
        Assert.Contains("N'gmc_write_operations'", RuntimeDatabasePrivilegesPredicate);
        Assert.Contains("N'UPDATE',c.name,N'COLUMN'", RuntimeDatabasePrivilegesPredicate);
        // Owner rights are necessary for the installer, not a positive
        // runtime-role claim. Structural validation must remain separate.
        RequireSyntheticInstallShape(new Report(header, Columns(), Composite(), Keys(), [], issues));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void RuntimeServerPrivilegeScreenIsIndependentAndNeverGrantsWriterAdmission(bool? screenPassed)
    {
        var header = Healthy() with { RuntimeServerPrivilegeScreenPassed = screenPassed };
        var issues = Assess(header, Columns(), Composite(), Keys(), []);
        Assert.Equal(screenPassed != true, issues.Any(b => b.StartsWith(
            "Restricted runtime server privileges not established", StringComparison.Ordinal)));
        Assert.DoesNotContain(issues, b => b.StartsWith(
            "Restricted runtime database privileges not established", StringComparison.Ordinal));
        Assert.Contains(issues, b => b.Contains("not writer admission", StringComparison.Ordinal));
        RequireSyntheticInstallShape(new Report(header, Columns(), Composite(), Keys(), [], issues));
        var predicate = RuntimeServerPrivilegeScreenPredicate;
        Assert.Contains("DATALENGTH(SUSER_SNAME())=DATALENGTH(ORIGINAL_LOGIN())", predicate);
        Assert.Contains("CONVERT(varbinary(256),SUSER_SNAME())=CONVERT(varbinary(256),ORIGINAL_LOGIN())", predicate);
        Assert.Contains("tok.sid=SUSER_SID()", predicate);
        Assert.Contains("tok.usage=N'GRANT OR DENY'", predicate);
        foreach (var role in new[] { "sysadmin", "securityadmin", "serveradmin", "dbcreator",
            "bulkadmin", "setupadmin", "diskadmin", "processadmin" })
            Assert.Contains("N'" + role + "'", predicate);
        foreach (var permission in new[] { "CONTROL SERVER", "ALTER ANY LOGIN", "ALTER ANY SERVER ROLE",
            "IMPERSONATE ANY LOGIN", "ALTER ANY DATABASE", "CREATE ANY DATABASE", "ALTER SETTINGS",
            "ALTER ANY LINKED SERVER", "ADMINISTER BULK OPERATIONS" })
            Assert.Contains("N'" + permission + "'", predicate);
        Assert.Contains("ISNULL(HAS_PERMS_BY_NAME(NULL,NULL,elevated.permission_name),1)<>0", predicate);
        Assert.Contains("p.class=101 AND p.state IN(N'G',N'W')", predicate);
        Assert.Contains("p.permission_name IN(N'IMPERSONATE',N'CONTROL',N'ALTER')", predicate);
    }

    [Fact]
    public void MissingMetadataAndOldServerAreExplicitBlockers()
    {
        var header = Healthy() with { ProductVersion = "11.0.7001.0", Compatibility = 110,
            SnapshotState = 0, Tracking = false, MetadataVisible = false, Schema = "28",
            AgreementManifest = "", ProtocolFootprint = true };
        var issues = Assess(header, [], [], [], []);
        Assert.Contains(issues,b => b.Contains("SQL Server 2016"));
        Assert.Contains(issues,b => b.Contains("Compatibility level"));
        Assert.Contains(issues,b => b.Contains("visibility"));
        Assert.Contains(issues,b => b.Contains("Snapshot isolation"));
        Assert.Contains(issues,b => b.Contains("change tracking"));
        Assert.Contains(issues,b => b.Contains("protocol footprint"));
        Assert.Contains(issues,b => b.Contains("schema32"));
        Assert.Contains(issues,b => b.Contains("contracts.agreement_id"));
        Assert.Contains(issues,b => b.Contains("primary identity: positions"));
    }

    [Fact]
    public void SeparateOrUntrustedForeignKeysCannotProveAgreementObjectMembership()
    {
        var fk = Composite();
        foreach (var invalid in new[] {
            new[] { fk[0], fk[1] with { Name = "different" } },
            new[] { fk[0], fk[1] with { Untrusted = true } },
            new[] { fk[0], fk[1] with { Disabled = true } },
            new[] { fk[0], fk[1] with { DeleteAction = "CASCADE" } }
        })
            Assert.Contains(Assess(Healthy(),Columns(),invalid,Keys(),[]),
                b => b.Contains("composite contract/agreement"));
    }

    [Fact]
    public void IncorrectColumnShapeTriggerAndIdentityRemainBlockers()
    {
        var columns = Columns().Select(c => (c.Table,c.Name) switch
        {
            ("contracts","agreement_id") => c with { Nullable = false },
            ("contracts","annex_number") => c with { Length = 200 },
            ("positions","note") => c with { Length = 200 },
            ("positions","qty") => c with { Type = "nvarchar" },
            _ => c
        }).ToArray();
        var keys = Keys().Select(k => k.Table == "positions" ? k with { Disabled = true } : k).ToArray();
        var issues = Assess(Healthy(),columns,Composite(),keys,[new("positions","extra",false,false,true)]);
        Assert.Contains(issues,b => b.Contains("length/nullability: contracts.agreement_id"));
        Assert.Contains(issues,b => b.Contains("length/nullability: contracts.annex_number"));
        Assert.Contains(issues,b => b.Contains("text capacity: positions.note"));
        Assert.Contains(issues,b => b.Contains("incompatible column: positions.qty"));
        Assert.Contains(issues,b => b.Contains("identity: positions"));
        Assert.Contains(issues,b => b.Contains("positions.extra"));
    }

    [Fact]
    public void NumericShapeRequiresEightByteFloatAndPlanningMembershipFlag()
    {
        var columns = Columns().Where(c=>c.Name!="out_of_kp").Select(c=>
            c.Table=="positions" && c.Name=="work_cost" ? c with { Length=4, Precision=24 } : c).ToArray();
        var issues = Assess(Healthy(),columns,Composite(),Keys(),[]);
        Assert.Contains(issues,b=>b.Contains("incompatible column: positions.out_of_kp"));
        Assert.Contains(issues,b=>b.Contains("numeric storage: positions.work_cost"));
    }

    [Fact]
    public void FinancialShapeRefusesTruncatedReferencesLossyAmountsAndFilteredProcurementIdentity()
    {
        var columns = Columns().Select(c => (c.Table,c.Name) switch
        {
            ("procurement","order_ref") => c with { Length=128 },
            ("contracts","transport_cost") => c with { Length=4, Precision=24 },
            _ => c
        }).ToArray();
        var keys = Keys().Select(k=>k.Index=="uq_position"?k with { Filtered=true }:k).ToArray();
        var issues = Assess(Healthy(),columns,Composite(),keys,[]);
        Assert.Contains(issues,b=>b.Contains("length/nullability: procurement.order_ref"));
        Assert.Contains(issues,b=>b.Contains("numeric storage: contracts.transport_cost"));
        Assert.Contains(issues,b=>b.Contains("unique procurement position identity"));
    }

    [Fact]
    public void NativeRootSystemAndContractHeaderStorageMatchesTheirReviewedWriteSurface()
    {
        var report = new Report(Healthy(), Columns(), Composite(), Keys(), [], []);
        RequireSyntheticInstallShape(report);
        foreach (var field in new[] { ("systems","heading"), ("positions","source_row"),
            ("contracts","note"), ("contracts","transport_note") })
        {
            var missing = report.Columns.Where(c => (c.Table,c.Name)!=field).ToArray();
            Assert.Contains("Missing or incompatible column: " + field.Item1 + "." + field.Item2,
                Assess(report.Environment, missing, report.ForeignKeys, report.Indexes, report.Triggers));
            Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Columns=missing }));
        }

        foreach (var field in new[] { ("positions","num"), ("positions","basis"), ("positions","name"),
            ("positions","unit"), ("positions","note"), ("positions","formulas"), ("positions","extra_json"),
            ("positions","cost_note"), ("positions","cost_color"), ("systems","heading"), ("systems","source_num"),
            ("contracts","name"), ("contracts","date"), ("contracts","ks_site_part"), ("contracts","kp_phase"),
            ("contracts","m2_mode"), ("contracts","note"), ("contracts","transport_note") })
        {
            var text = Assert.Single(report.Columns.Where(c => (c.Table,c.Name)==field));
            var truncated = report.Columns.Select(c => c==text
                ? c with { Length=2 } : c).ToArray();
            Assert.Contains("Unreviewed text capacity: " + field.Item1 + "." + field.Item2,
                Assess(report.Environment, truncated, report.ForeignKeys, report.Indexes, report.Triggers));
            Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Columns=truncated }));
            // The native readers deliberately distinguish historic NULL text
            // from empty text; this capacity check must not reject nullable text.
            RequireSyntheticInstallShape(report with { Columns=report.Columns.Select(c => c==text
                ? c with { Nullable=true } : c).ToArray() });
        }

        foreach (var field in new[] { ("positions","source_row"), ("positions","area_manual"),
            ("positions","purchase_price"), ("positions","work_price"), ("positions","work_sell"),
            ("positions","work_cost"), ("systems","smr_amount"), ("positions","qty"), ("positions","price"),
            ("shipment_lines","position_id"), ("movements","position_id") })
        {
            var native = Assert.Single(report.Columns.Where(c => (c.Table,c.Name)==field));
            var invalid = report.Columns.Select(c => c==native ? c with { Nullable=!c.Nullable } : c).ToArray();
            Assert.Contains("Unreviewed length/nullability: " + field.Item1 + "." + field.Item2,
                Assess(report.Environment, invalid, report.ForeignKeys, report.Indexes, report.Triggers));
            Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Columns=invalid }));
        }
    }

    [Fact]
    public void StructuralAndAggregateMetadataRejectsLossyAmountsAndWrongSectionNameWidth()
    {
        var columns = Columns().Where(c=>!(c.Table=="tags" && c.Name=="rules") &&
            !(c.Table=="change_log" && c.Name=="action")).Select(c=>
            (c.Table,c.Name) switch
            {
                ("systems","name") => c with { Length=128 },
                ("systems","smr_amount") => c with { Length=4, Precision=24 },
                ("trash","data") => c with { Length=200 },
                ("attachments","path") => c with { Length=1000 },
                ("agreement_files","sha256") => c with { Length=16 },
                ("objects","folder") => c with { Nullable=true },
                _ => c
            }).ToArray();
        var keys = Keys().Where(k=>k.Table!="attachments")
            .Select(k=>k.Index=="uq_key"?k with { Filtered=true }:k).ToArray();
        var links = Composite().Select(f=>f.Table=="attachments"?f with { Untrusted=true }:f)
            .Where(f=>f.Table!="agreement_files").ToArray();
        var issues = Assess(Healthy(),columns,links,keys,[]);
        Assert.Contains(issues,b=>b.Contains("incompatible column: tags.rules"));
        Assert.Contains(issues,b=>b.Contains("trusted file ownership FK: attachments.contract_id"));
        Assert.Contains(issues,b=>b.Contains("trusted file ownership FK: agreement_files.agreement_id"));
        Assert.Contains(issues,b=>b.Contains("incompatible column: change_log.action"));
        Assert.Contains(issues,b=>b.Contains("length/nullability: trash.data"));
        Assert.Contains(issues,b=>b.Contains("length/nullability: attachments.path"));
        Assert.Contains(issues,b=>b.Contains("length/nullability: agreement_files.sha256"));
        Assert.Contains(issues,b=>b.Contains("length/nullability: objects.folder"));
        Assert.Contains(issues,b=>b.Contains("primary identity: attachments"));
        Assert.Contains(issues,b=>b.Contains("unique tag key identity"));
        Assert.Contains(issues,b=>b.Contains("length/nullability: systems.name"));
        Assert.Contains(issues,b=>b.Contains("numeric storage: systems.smr_amount"));
    }

    [Fact]
    public void KsChargeShapeRejectsLossyAmountsMissingLineIdentityAndDateStorage()
    {
        var columns=Columns().Select(c=>(c.Table,c.Name) switch
        {
            ("acts","pnr_amount")=>c with { Length=4,Precision=24 },
            ("acts","period_from")=>c with { Type="datetime2" },
            ("act_lines","qty")=>c with { Length=4,Precision=24 },
            _=>c
        }).ToArray();
        var issues=Assess(Healthy(),columns,Composite(),Keys().Where(k=>k.Table!="act_lines").ToArray(),[]);
        Assert.Contains(issues,b=>b.Contains("numeric storage: acts.pnr_amount"));
        Assert.Contains(issues,b=>b.Contains("incompatible column: acts.period_from"));
        Assert.Contains(issues,b=>b.Contains("numeric storage: act_lines.qty"));
        Assert.Contains(issues,b=>b.Contains("primary identity: act_lines"));
    }

    [Fact]
    public void ReviewRefusesUnownedTargetBeforeNetwork()
    {
        Assert.Throws<InvalidOperationException>(() => CaptureOwned(
            "Server=localhost;Database=GmcSmetaPilot_Synthetic;Integrated Security=True", Guid.NewGuid().ToString("N")));
    }
    [Fact]
    public void RestoredCopyReviewRejectsOrdinaryTargetsAndRequiresExactDedicatedName()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        const string server = @"(localdb)\GmcSqlConcur_1234abcd";
        const string catalog = "GmcSmetaPilot_S1Review_abcdef012345";
        string Cs(string dataSource, string database, bool integrated = true) =>
            new Microsoft.Data.SqlClient.SqlConnectionStringBuilder
            { DataSource = dataSource, InitialCatalog = database, IntegratedSecurity = integrated }.ConnectionString;
        RequireRestoredReviewTarget(Cs(server,catalog),nonce); // shape only, no connection
        Assert.Throws<InvalidOperationException>(() => RequireRestoredReviewTarget(Cs("localhost",catalog),nonce));
        Assert.Throws<InvalidOperationException>(() => RequireRestoredReviewTarget(Cs(server,"GmcSmetaPilot_Test_Agreement_01"),nonce));
        Assert.Throws<InvalidOperationException>(() => RequireRestoredReviewTarget(Cs(server,"GmcSmetaPilot_SqlConcur_abcdef012345"),nonce));
        Assert.Throws<InvalidOperationException>(() => RequireRestoredReviewTarget(Cs(server,catalog,false),nonce));
        Assert.Throws<InvalidOperationException>(() => RequireRestoredReviewTarget(Cs(server,catalog),Guid.NewGuid().ToString("N")));
    }

    [Fact]
    public void CancelledRestoredReviewDoesNotOpenSql()
    {
        const string cs = @"Data Source=(localdb)\GmcSqlConcur_1234abcd;Initial Catalog=GmcSmetaPilot_S1Review_abcdef012345;Integrated Security=True";
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => CaptureRestoredReviewCopy(cs,
            "abcdef0123456789abcdef0123456789",cts.Token));
    }

    [Fact]
    public void CapturedDatabaseDdlTriggersReachTheExistingStructuralBlocker()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        var relative = Path.Combine("src", "GmcSmeta.Core", "Db", "SqlWriteSchemaReview.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, relative));
        Assert.Contains("CASE WHEN tr.parent_class=0 THEN N'(database)' ELSE t.name END", source);
        Assert.Contains("FROM sys.triggers tr LEFT JOIN sys.tables t ON tr.parent_class=1 AND t.object_id=tr.parent_id", source);
        Assert.Contains("AND (tr.parent_class=0 OR (tr.parent_class=1 AND SCHEMA_NAME(t.schema_id)=N'dbo'))", source);

        var ddl = new Trigger("(database)", "ddl_review_fixture", false, false, false);
        var header = Healthy();
        var report = new Report(header, Columns(), Composite(), Keys(), [ddl], []);
        Assert.Contains("Enabled trigger requires individual review: (database).ddl_review_fixture",
            Assess(header, report.Columns, report.ForeignKeys, report.Indexes, report.Triggers));
        Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report));
        RequireSyntheticInstallShape(report with { Triggers = [ddl with { Disabled = true }] });
    }

    [Theory]
    [InlineData("shipment_lines", "missing", "Missing or incompatible column")]
    [InlineData("movements", "missing", "Missing or incompatible column")]
    [InlineData("shipment_lines", "real", "Missing or incompatible column")]
    [InlineData("movements", "real", "Missing or incompatible column")]
    [InlineData("shipment_lines", "low-precision", "Unreviewed numeric storage")]
    [InlineData("movements", "low-precision", "Unreviewed numeric storage")]
    [InlineData("shipment_lines", "nullable", "Unreviewed length/nullability")]
    [InlineData("movements", "nullable", "Unreviewed length/nullability")]
    public void ShipmentTerminalProofRequiresNativeLedgerQuantityShape(string table, string fault, string reason)
    {
        // Model the fixture DDL explicitly; the invalid cases must also fail
        // when a column is entirely absent from the preflight metadata.
        var valid = Columns().Where(c => c.Name != "qty" || c.Table is not ("shipment_lines" or "movements"))
            .Concat(new[]
            {
                new Column("shipment_lines","qty","float",8,53,0,false,false,false,null,false),
                new Column("movements","qty","float",8,53,0,false,false,false,null,false)
            }).ToArray();
        var report = new Report(Healthy(), valid, Composite(), Keys(), [], []);
        RequireSyntheticInstallShape(report);
        bool Target(Column c) => c.Table == table && c.Name == "qty";
        var invalid = fault == "missing" ? valid.Where(c => !Target(c)).ToArray()
            : valid.Select(c => !Target(c) ? c : fault switch
            {
                "real" => c with { Type = "real", Length = 4, Precision = 24 },
                "low-precision" => c with { Length = 4, Precision = 24 },
                "nullable" => c with { Nullable = true },
                _ => throw new ArgumentOutOfRangeException(nameof(fault))
            }).ToArray();
        Assert.Contains(reason + ": " + table + ".qty",
            Assess(report.Environment, invalid, report.ForeignKeys, report.Indexes, report.Triggers));
        Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Columns = invalid }));
    }

    [Theory]
    [InlineData("positions", "pk", "primary identity: positions")]
    [InlineData("procurement", "uq_position", "unique procurement position identity")]
    [InlineData("tags", "uq_key", "unique tag key identity")]
    public void HypotheticalIndexesDoNotEstablishEnforcedIdentity(string table, string index, string reason)
    {
        var report = new Report(Healthy(), Columns(), Composite(), Keys(), [], []);
        RequireSyntheticInstallShape(report);
        var invalid = report.Indexes.Select(i => i.Table == table && i.Index == index
            ? i with { Hypothetical = true } : i).ToArray();
        Assert.Contains(Assess(report.Environment, report.Columns, report.ForeignKeys, invalid, report.Triggers),
            b => b.Contains(reason, StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Indexes = invalid }));
    }

    [Fact]
    public void EnabledUniqueIndexCannotSilentlySkipConflictingInsert()
    {
        var report = new Report(Healthy(), Columns(), Composite(), Keys(), [], []);
        var extra = new IndexColumn("tags","extra_unique","name",1,false,true,false,false,false)
            { IgnoreDuplicateKey = true };
        var invalid = report.Indexes.Append(extra).ToArray();
        Assert.Contains("Unreviewed IGNORE_DUP_KEY: tags.extra_unique",
            Assess(report.Environment, report.Columns, report.ForeignKeys, invalid, report.Triggers));
        Assert.Throws<InvalidOperationException>(() => RequireSyntheticInstallShape(report with { Indexes = invalid }));
        RequireSyntheticInstallShape(report with { Indexes = report.Indexes.Append(extra with { Disabled = true }).ToArray() });
        RequireSyntheticInstallShape(report with { Indexes = report.Indexes.Append(extra with { Hypothetical = true }).ToArray() });
    }

    [Fact]
    public void SyntheticInstallerChecksStructureWithoutTrustingDiagnosticText()
    {
        var header = Healthy() with { ProtocolFootprint = true };
        var shape = new Report(header, Columns(), Composite(), Keys(), [],
            ["arbitrary report text"]);
        RequireSyntheticInstallShape(shape); // structural check only, no database admission
        Assert.Throws<InvalidOperationException>(() =>
            RequireSyntheticInstallShape(shape with { ForeignKeys = [] }));
        Assert.Throws<InvalidOperationException>(() =>
            RequireSyntheticInstallShape(shape with { Environment = header with { MetadataVisible = false } }));
    }

}

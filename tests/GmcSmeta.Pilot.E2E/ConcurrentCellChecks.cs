using System.Data;
using System.Diagnostics;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class ConcurrentCellChecks
{
    internal static int Run(bool wpf)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var database = "GmcSmetaPilot_E2E_" + nonce[..12];
        var admin = new SqlConnectionStringBuilder { DataSource = @".\SQLEXPRESS", InitialCatalog = "master",
            IntegratedSecurity = true, Encrypt = false, ConnectTimeout = 15, ApplicationName = "BUG-F61 synthetic check" };
        // Release checks must be able to use a private LocalDB instead of the
        // office's shared SQLEXPRESS. The override cannot target a remote server
        // or an existing business database, even if an inherited env var is wrong.
        if (Environment.GetEnvironmentVariable("GMC_F61_ADMIN") is { Length: > 0 } isolated)
        {
            var candidate = new SqlConnectionStringBuilder(isolated);
            if (!System.Text.RegularExpressions.Regex.IsMatch(candidate.DataSource,
                @"\A\(localdb\)\\GmcRelease\d+_[0-9a-f]{8}\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
                !string.Equals(candidate.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase) ||
                !candidate.IntegratedSecurity)
                throw new InvalidOperationException("Concurrent release checks require an owned GmcRelease LocalDB master.");
            admin = candidate;
        }
        var cs = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database }.ConnectionString;
        using var master = new SqlConnection(admin.ConnectionString);
        var created = false;
        try
        {
            master.Open();
            using (var create = new SqlCommand($"CREATE DATABASE [{database}]", master)) create.ExecuteNonQuery();
            created = true;
            using var sql = new SqlConnection(cs);
            sql.Open();
            void Execute(string text) { using var cmd = new SqlCommand(text, sql); cmd.CommandTimeout = 60; cmd.ExecuteNonQuery(); }
            long Scalar(string text) { using var cmd = new SqlCommand(text, sql); return Convert.ToInt64(cmd.ExecuteScalar()); }
            string Rev() => SqlServerDatabase.Revision(sql);
            Execute(PilotSchema.Ddl);
            Execute($"INSERT dbo.__pilot_provenance(token,database_name,server_name) VALUES(N'{nonce}',N'{database}',@@SERVERNAME)");
            var obj = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("BUG-F61 synthetic"), Rev());
            int Create(string name) => checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
                new("kp", name, "08.12.2026", name, null, null), Rev()));
            var doc = Create("2501 rows");
            var other = Create("Independent document");
            var system = SqlServerDatabase.AddSection(cs, doc, "Rows", false, null, Rev()).SystemId!.Value;
            var otherSystem = SqlServerDatabase.AddSection(cs, other, "Rows", false, null, Rev()).SystemId!.Value;
            Execute($";WITH n AS(SELECT TOP(2501) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b) INSERT dbo.positions(system_id,name,qty,price,[order]) SELECT {system},N'Row '+CONVERT(nvarchar(16),i),2,17.5,i FROM n");
            var id = Scalar($"SELECT MIN(id) FROM dbo.positions WHERE system_id={system}");
            var id2 = id + 1;
            var otherId = SqlServerDatabase.AddPosition(cs, other, otherSystem, null, null, Rev()).PositionId!.Value;
            CellWriteBaseline Baseline(int contract = 0)
            {
                using var c = SqlServerDatabase.Open(cs);
                using var tx = c.BeginTransaction(IsolationLevel.Serializable);
                using (var fence = new SqlCommand("SELECT [value] FROM dbo.meta WITH(UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'", c, tx)) fence.ExecuteScalar();
                var b = SqlServerDatabase.ReadCellWriteBaseline(c, tx, contract == 0 ? doc : contract)!;
                tx.Commit(); return b;
            }
            SqlServerDatabase.SaveResult Save(long row, string field, string input, string rev, CellWriteBaseline? b = null, int contract = 0) =>
                SqlServerDatabase.SaveCell(cs, row, field, input, rev, contract == 0 ? doc : contract, b);
            void Saved(SqlServerDatabase.SaveResult result) => Require(result.Saved, result.Error ?? "Missing SQL receipt");
            void Refused(SqlServerDatabase.SaveResult result, string label)
            {
                Require(!result.Saved, label + " must reject");
                Console.WriteLine("PASS guard: " + label);
            }

            // Card edits share only the object and selected legal/print scope.
            {
                var cardObject = checked((int)SqlServerWorkspace.CreateObject(cs,
                    new ObjectProperties("F61 agreement card"), Rev()));
                var agreement = SqlServerWorkspace.ReadAgreementCard(cs, cardObject, 0);
                if (agreement.LegalEnabled)
                {
                    var newLegal = new SqlServerAgreements.Values(0, cardObject, "F61 card", "", null,
                        "", "", "", "", "", "", agreement.Print);
                    var savedId = SqlServerWorkspace.SaveAgreementCard(cs, cardObject, agreement.Properties,
                        agreement.Print, agreement.Revision, newLegal, agreement);
                    agreement = SqlServerWorkspace.ReadAgreementCard(cs, cardObject, savedId);
                }
                var submitted = agreement.Print with { SiteFull = "F61 original site" };
                var legal = agreement.SelectedLegal is { } chosen ? chosen with { Print = submitted } : null;
                Saved(Save(otherId, "note", "before independent agreement card edit", Rev(), contract: other));
                SqlServerWorkspace.SaveAgreementCard(cs, cardObject, agreement.Properties, submitted,
                    agreement.Revision, legal, agreement);
                var after = SqlServerWorkspace.ReadAgreementCard(cs, cardObject, agreement.SelectedLegal?.Id);
                Require(after.Print.SiteFull == submitted.SiteFull, "F61 card accepts unrelated revision");
                var unchanged = Rev(); var rejected = false;
                try
                {
                    SqlServerWorkspace.SaveAgreementCard(cs, cardObject, agreement.Properties, agreement.Print,
                        agreement.Revision, agreement.SelectedLegal, agreement);
                }
                catch (DBConcurrencyException) { rejected = true; }
                Require(rejected && Rev() == unchanged, "F61 stale card cannot overwrite shared site");
                SqlServerWorkspace.UpdateObject(cs, cardObject, after.Properties with { Note = "colleague card note" }, Rev());
                rejected = false;
                try
                {
                    SqlServerWorkspace.SaveAgreementCard(cs, cardObject, after.Properties, after.Print,
                        after.Revision, after.SelectedLegal, after);
                }
                catch (DBConcurrencyException) { rejected = true; }
                Require(rejected && SqlServerWorkspace.ReadObject(sql, cardObject).Note == "colleague card note",
                    "F61 card preserves colleague's object properties");
                SqlServerWorkspace.SetObjectArchived(cs, cardObject, true, Rev());
                rejected = false;
                try
                {
                    SqlServerWorkspace.SaveAgreementCard(cs, cardObject, after.Properties, after.Print,
                        after.Revision, after.SelectedLegal, after);
                }
                catch (InvalidOperationException) { rejected = true; }
                Require(rejected, "F61 archived card rejected");
            }

            // Object / ordinary document headers and KP archive use captured metadata.
            {
                var headerObject = checked((int)SqlServerWorkspace.CreateObject(cs,
                    new ObjectProperties("F61 header object"), Rev()));
                var headerId = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, headerObject,
                    new("kp", "F61", "", "Header", null, null), Rev()));
                var properties = SqlServerWorkspace.ReadObject(sql, headerObject);
                var objectScope = new SqlServerWorkspace.ObjectHeaderScope(headerObject, Rev(),
                    properties, SqlServerWorkspace.ObjectTags(sql, properties.Form));
                Saved(Save(otherId, "note", "before object header", Rev(), contract: other));
                Require(SqlServerWorkspace.UpdateObject(cs, headerObject, properties with { Note = "Local" },
                    objectScope.Revision, objectScope), "F61 independent object header");
                var rejected = false;
                try { SqlServerWorkspace.UpdateObject(cs, headerObject, properties with { Note = "Stale" },
                    objectScope.Revision, objectScope); }
                catch (DBConcurrencyException) { rejected = true; }
                Require(rejected && SqlServerWorkspace.ReadObject(sql, headerObject).Note == "Local", "F61 stale object header");
                var info = SqlServerWorkspace.ReadContract(sql, headerId);
                var docScope = new SqlServerWorkspace.ContractHeaderScope(Rev(), info,
                    Workspace.ReadDocumentMetadata(sql, headerId)!, SqlServerWorkspace.ObjectTags(sql, info.Form),
                    SqlServerAgreements.DocumentAgreementId(sql, headerId), SqlServerAgreements.AnnexNumber(sql, headerId));
                var proposed = new ContractProperties(info.Kind, info.Number, info.Date, info.Name,
                    info.CompanyId, info.BaseContractId, (decimal)info.VatRate, "Local document note", info.Form);
                Saved(Save(otherId, "note", "before document header", Rev(), contract: other));
                Require(SqlServerWorkspace.UpdateContract(cs, headerId, proposed, docScope.Revision, docScope),
                    "F61 ordinary header accepts unrelated revision");
                rejected = false;
                try { SqlServerWorkspace.UpdateContract(cs, headerId, proposed with { Note = "Stale" }, docScope.Revision, docScope); }
                catch (DBConcurrencyException) { rejected = true; }
                Require(rejected && SqlServerWorkspace.ReadContract(sql, headerId).Note == proposed.Note, "F61 stale document header");
                var archiveDoc = Workspace.ReadDocumentMetadata(sql, headerId)!;
                var archiveRev = Rev();
                Saved(Save(otherId, "note", "before KP archive", Rev(), contract: other));
                Require(SqlServerWorkspace.SetKpArchived(cs, headerId, true, archiveRev, new SqlServerWorkspace.KpArchiveScope(archiveRev, archiveDoc)),
                    "F61 archive accepts unrelated revision");
                rejected = false;
                try { SqlServerWorkspace.SetKpArchived(cs, headerId, false, archiveRev, new SqlServerWorkspace.KpArchiveScope(archiveRev, archiveDoc)); }
                catch (DBConcurrencyException) { rejected = true; }
                Require(rejected && Workspace.ReadDocumentMetadata(sql, headerId)!.IsKpArchived, "F61 stale restore rejected");
                var restoreDoc = Workspace.ReadDocumentMetadata(sql, headerId)!;
                var restoreRev = Rev();
                Saved(Save(otherId, "note", "before KP restore", Rev(), contract: other));
                Require(SqlServerWorkspace.SetKpArchived(cs, headerId, false, restoreRev, new SqlServerWorkspace.KpArchiveScope(restoreRev, restoreDoc)),
                    "F61 restore accepts unrelated revision");
            }

            // A read-only SNAPSHOT on the owned disposable fixture stays
            // coherent while another connection commits. The app itself
            // never enables or changes database options.
            {
                var snapshotDoc = Create("F61 snapshot readback");
                var snapshotSystem = SqlServerDatabase.AddSection(cs, snapshotDoc, "Snapshot", false, null, Rev()).SystemId!.Value;
                var snapshotRow = SqlServerDatabase.AddPosition(cs, snapshotDoc, snapshotSystem, null, null, Rev()).PositionId!.Value;
                Saved(Save(snapshotRow, "note", "before snapshot", Rev(), contract: snapshotDoc));
                using (var enableSnapshot = new SqlCommand($"ALTER DATABASE [{database}] SET ALLOW_SNAPSHOT_ISOLATION ON", master))
                    enableSnapshot.ExecuteNonQuery();
                try
                {
                    using var read = SqlServerDatabase.Open(cs);
                    using var snapshot = SqlServerDatabase.TryBeginSnapshotReadAsync(read, CancellationToken.None).GetAwaiter().GetResult()
                        ?? throw new InvalidOperationException("F61 snapshot mode not enabled in synthetic fixture");
                    var beforeRev = SqlServerDatabase.RevisionAsync(read, CancellationToken.None, snapshot).GetAwaiter().GetResult();
                    var beforeBaseline = SqlServerDatabase.ReadCellWriteBaseline(read, snapshot, snapshotDoc)!;
                    // Independent document and the same document both change
                    // while the snapshot is open. No lock on meta.rev is taken by the reader.
                    Saved(Save(otherId, "note", "during snapshot read", beforeRev, contract: other));
                    Saved(Save(snapshotRow, "note", "after snapshot", Rev(), contract: snapshotDoc));
                    var estimate = EstimateReader.LoadSqlAsync(read, snapshotDoc, CancellationToken.None, snapshot).GetAwaiter().GetResult();
                    var metadata = Workspace.ReadDocumentMetadata(read, snapshotDoc, transaction: snapshot);
                    _ = SqlServerSpecUpdate.LatestRevision(read, snapshot, snapshotDoc);
                    var afterBaseline = SqlServerDatabase.ReadCellWriteBaseline(read, snapshot, snapshotDoc);
                    var afterRev = SqlServerDatabase.RevisionAsync(read, CancellationToken.None, snapshot).GetAwaiter().GetResult();
                    Require(beforeRev == afterRev && afterRev != Rev() && beforeBaseline.MatchesDocument(afterBaseline) &&
                        metadata?.Id == snapshotDoc && estimate.Rows.Single(row => row.Kind == RowKind.Position && row.Id == snapshotRow).Note == "before snapshot",
                        "F61 coherent readback while another connection writes");
                    snapshot.Commit();
                    Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE id={snapshotRow} AND note=N'after snapshot'") == 1,
                        "F61 read-only snapshot does not overwrite later writes");
                }
                finally
                {
                    using var disableSnapshot = new SqlCommand($"ALTER DATABASE [{database}] SET ALLOW_SNAPSHOT_ISOLATION OFF", master);
                    disableSnapshot.ExecuteNonQuery();
                    // BeginTransaction(Snapshot) leaves the session isolation level on
                    // the pooled connection. This fixture turns snapshot isolation off
                    // again, so discard pooled sessions instead of reusing one.
                    SqlConnection.ClearAllPools();
                }
            }

            // Structural section commands use the original document, not a fresh global revision.
            var sectionDoc = Create("F61 section changes");
            var sectionOther = Create("F61 section unrelated");
            var sectionBase = Baseline(sectionDoc); var sectionRev = Rev();
            Require(SqlServerDatabase.AddSection(cs, sectionOther, "Other", false, null, Rev()).Saved, "Unrelated section");
            var sectionAdded = SqlServerDatabase.AddSection(cs, sectionDoc, "Original", false, null, sectionRev, sectionBase);
            Require(sectionAdded.Saved && sectionAdded.SystemId.HasValue &&
                sectionAdded.WriteReceipt is { MergedConcurrentChanges: true, CellBefore: not null, CellAfter: not null },
                "F61 section add ignores unrelated revision and returns receipt");
            var sectionId = sectionAdded.SystemId!.Value;
            var renameBase = Baseline(sectionDoc); var renameRev = Rev();
            Require(SqlServerDatabase.AddSection(cs, sectionOther, "Other 2", false, null, Rev()).Saved, "Unrelated section 2");
            var sectionRenamed = SqlServerDatabase.RenameSection(cs, sectionDoc, sectionId, "Renamed", renameRev, renameBase);
            Saved(sectionRenamed);
            Require(sectionRenamed.MergedConcurrentChanges && sectionRenamed.CellBefore is not null &&
                sectionRenamed.CellAfter is not null, "F61 rename receipt");
            Refused(SqlServerDatabase.RenameSection(cs, sectionDoc, sectionId, "Stale", renameRev, renameBase), "stale section rename");
            Require(!SqlServerDatabase.AddSection(cs, sectionDoc, "Stale", false, null, renameRev, renameBase).Saved,
                "F61 stale section add rejected");
            var sectionNoopRev = Rev();
            var noopBase = Baseline(sectionDoc);
            Saved(Save(otherId, "note", "before unchanged rename", sectionNoopRev, contract: other));
            var noopCurrentRev = Rev();
            var noopReceipt = SqlServerDatabase.RenameSection(cs, sectionDoc, sectionId, "Renamed", sectionNoopRev, noopBase);
            Saved(noopReceipt);
            Require(noopReceipt.MergedConcurrentChanges && noopReceipt.CellBefore is not null &&
                ReferenceEquals(noopReceipt.CellBefore, noopReceipt.CellAfter) &&
                noopReceipt.CommittedDocumentBaseline is not null,
                "S1 proven no-op reuses exact fenced snapshot and returns merge receipt");
            Require(Rev() == noopCurrentRev && Scalar($"SELECT COUNT(*) FROM dbo.systems WHERE id={sectionId} AND name=N'Renamed'") == 1,
                "F61 rename no-op leaves revision and name unchanged");
            Refused(SqlServerDatabase.RenameSection(cs, sectionDoc, sectionId, "Wrong", Rev(), Baseline(sectionOther)), "wrong section baseline");

            // Whole-system copy checks source and destination independently of global rev.
            {
                var copyRow = SqlServerDatabase.AddPosition(cs, sectionDoc, sectionId, null, null, Rev());
                Require(copyRow.Saved && copyRow.PositionId.HasValue, "F61 copy source fixture");
                Saved(Save(copyRow.PositionId!.Value, "name", "F61 copied row", Rev(), contract: sectionDoc));
                var sourceBase = Baseline(sectionDoc); var copyRevision = Rev();
                Saved(Save(otherId, "note", "before same-document copy", copyRevision, contract: other));
                var copy = SqlServerSystemCopy.CopySystemTo(cs, sectionDoc, sectionId, sectionDoc, "Same copy", copyRevision, sourceBase);
                Require(copy.Save.Saved && copy.SystemId.HasValue && copy.Save.MergedConcurrentChanges &&
                    copy.Save.CellBefore is not null && copy.Save.CellAfter is not null &&
                    Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE system_id={copy.SystemId} AND name=N'F61 copied row'") == 1,
                    "F61 same-document copy / receipt");
                Refused(SqlServerSystemCopy.CopySystemTo(cs, sectionDoc, sectionId, sectionDoc, "Stale", copyRevision, sourceBase).Save,
                    "stale same-document copy");
                var destination = Create("F61 system copy destination");
                sourceBase = Baseline(sectionDoc); var destinationBase = Baseline(destination); copyRevision = Rev();
                Saved(Save(otherId, "note", "before cross-document copy", copyRevision, contract: other));
                Refused(SqlServerSystemCopy.CopySystemTo(cs, sectionDoc, sectionId, destination, "Missing baseline", copyRevision, sourceBase).Save,
                    "missing destination baseline");
                copy = SqlServerSystemCopy.CopySystemTo(cs, sectionDoc, sectionId, destination, "Cross copy", copyRevision, sourceBase, destinationBase);
                Require(copy.Save.Saved && copy.SystemId.HasValue && copy.Save.CommittedDocumentBaseline?.ContractId == destination &&
                    Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE system_id={copy.SystemId} AND name=N'F61 copied row'") == 1,
                    "F61 cross-document copy receipt belongs to destination");
                Refused(SqlServerSystemCopy.CopySystemTo(cs, sectionDoc, sectionId, destination, "Stale target", copyRevision, sourceBase, destinationBase).Save,
                    "stale destination copy");
                destinationBase = Baseline(destination);
                Saved(Save(copyRow.PositionId!.Value, "note", "changed source", Rev(), contract: sectionDoc));
                Refused(SqlServerSystemCopy.CopySystemTo(cs, sectionDoc, sectionId, destination, "Stale source", copyRevision, sourceBase, destinationBase).Save,
                    "stale source copy");
                Require(SqlServerWorkspace.SetKpArchived(cs, destination, true, Rev()), "F61 copy archive fixture");
                Refused(SqlServerSystemCopy.CopySystemTo(cs, sectionDoc, sectionId, destination, "Archived", Rev(), Baseline(sectionDoc), Baseline(destination)).Save,
                    "archived destination copy");
                Require(Scalar($"SELECT COUNT(*) FROM dbo.systems WHERE contract_id={destination}") == 1,
                    "F61 refused copies leave target unchanged");
            }

            // Same-document root and subsection copies retain the legacy receipt, but must
            // reject an audit trigger that changes their exact new physical graph.
            {
                var copyDoc = Create("S1 same-document copy proof");
                var original = SqlServerDatabase.AddSection(cs, copyDoc, "Source", false, null, Rev()).SystemId!.Value;
                var subsection = SqlServerDatabase.AddSection(cs, copyDoc, "Source subsection", true, original, Rev()).SystemId!.Value;
                Execute($"INSERT dbo.positions(system_id,name,formulas,[order]) VALUES({subsection},N'Original root',N'{{}} ',1)");
                var originalPosition = Scalar($"SELECT id FROM dbo.positions WHERE system_id={subsection}");
                Execute($"INSERT dbo.positions(system_id,parent_id,name,formulas,[order]) VALUES({subsection},{originalPosition},N'Original child',N'',2)");
                foreach (var (sourceSection, name, copyingRoot) in new[]
                {
                    (original, "Complete root copy", true), (subsection, "Just a subsection", false)
                })
                {
                    var copy = SqlServerSystemCopy.CopySystemTo(cs, copyDoc, sourceSection, copyDoc, name, Rev(), Baseline(copyDoc));
                    Require(copy.Save.Saved && copy.SystemId.HasValue && copy.PositionMap is null &&
                        copy.Save.CellBefore is not null && copy.Save.CellAfter is not null, "S1 same-document copy retains native ID and legacy undo image");
                    var generated = copy.SystemId!.Value;
                    var targetSubsection = copyingRoot
                        ? Scalar($"SELECT id FROM dbo.systems WHERE parent_id={generated}") : generated;
                    Require(Scalar($"SELECT parent_id FROM dbo.systems WHERE id={targetSubsection}") ==
                        (copyingRoot ? generated : original), "S1 nested copy has exact expected parent section");
                    Require(Scalar($"SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.positions root ON root.id=p.parent_id WHERE p.system_id={targetSubsection} AND root.system_id={targetSubsection} AND root.id<>{originalPosition} AND DATALENGTH(p.formulas)=0 AND DATALENGTH(root.formulas)=DATALENGTH(N'{{}} ') AND CONVERT(varbinary(max),root.formulas)=CONVERT(varbinary(max),N'{{}} ')") == 1,
                        "S1 same-document child follows new root and formula bytes/empty survive");
                }

                var priorRevision = Rev();
                var priorBaseline = Baseline(copyDoc);
                var auditCount = Scalar($"SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id={copyDoc}");
                var systemCount = Scalar($"SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id={copyDoc}");
                var positionCount = Scalar($"SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={copyDoc}");
                var originalOrder = Scalar($"SELECT [order] FROM dbo.systems WHERE id={original}");
                foreach (var mutation in new[]
                {
                    "UPDATE p SET parent_id=" + originalPosition + " FROM dbo.positions p JOIN inserted a ON a.entity_id=p.system_id WHERE p.name=N'Original child';",
                    "UPDATE p SET formulas=N' ' FROM dbo.positions p JOIN inserted a ON a.entity_id=p.system_id WHERE p.name=N'Original child';",
                    $"UPDATE dbo.systems SET [order]=[order]+999 WHERE contract_id={copyDoc} AND id={original};",
                    // The generated row alone or both images changing together must still refuse.
                    "UPDATE p SET qty=42,price=99,note=N'bad' FROM dbo.positions p JOIN inserted a ON a.entity_id=p.system_id WHERE p.name=N'Original child';",
                    $"UPDATE p SET extra_json=N'{{}} ' FROM dbo.positions p JOIN inserted a ON a.entity_id=p.system_id OR p.id={originalPosition} WHERE p.name=N'Original root';",
                    "UPDATE d SET name=N'Unexpected',smr_amount=42 FROM dbo.systems d JOIN inserted a ON a.entity_id=d.id;"
                })
                {
                    Execute($"""
                        CREATE TRIGGER dbo.qa_f61_same_copy_map ON dbo.change_log AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            IF EXISTS(SELECT 1 FROM inserted WHERE contract_id={copyDoc} AND entity=N'system' AND action=N'copy')
                            BEGIN
                                {mutation}
                            END
                        END
                        """);
                    try
                    {
                        var rejected = SqlServerSystemCopy.CopySystemTo(cs, copyDoc, subsection, copyDoc,
                            "Corrupted copy", priorRevision, priorBaseline);
                        Require(!rejected.Save.Saved && rejected.Save.Error == "Скопированные строки или подразделы изменились при сохранении." &&
                            rejected.SystemId is null && rejected.PositionMap is null && rejected.Save.CellBefore is null &&
                            rejected.Save.CellAfter is null && rejected.Save.Revision == priorRevision && Rev() == priorRevision &&
                            Scalar($"SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id={copyDoc}") == auditCount &&
                            Scalar($"SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id={copyDoc}") == systemCount &&
                            Scalar($"SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={copyDoc}") == positionCount &&
                            Scalar($"SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id={subsection} AND parent_id={originalPosition} AND DATALENGTH(formulas)=0") == 1,
                            "S1 same-document copy rolls back tampered native payload, structure, audit and revision");
                        Require(Scalar($"SELECT [order] FROM dbo.systems WHERE id={original}") == originalOrder,
                            "S1 rejected copy restores the original section order");
                    }
                    finally { Execute("DROP TRIGGER dbo.qa_f61_same_copy_map"); }
                }
            }

            // Exercise the new bounded copy across root and component batches.
            {
                var bulkDoc = Create("S1 bulk copy");
                var bulkSystem = SqlServerDatabase.AddSection(cs, bulkDoc, "Source", false, null, Rev()).SystemId!.Value;
                Execute($";WITH n AS(SELECT TOP(129) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i FROM sys.all_objects a CROSS JOIN sys.all_objects b) INSERT dbo.positions(system_id,name,qty,price,[order]) SELECT {bulkSystem},N'S1 root '+CONVERT(nvarchar(16),i),2,17.5,2*i FROM n");
                Execute($"INSERT dbo.positions(system_id,parent_id,name,qty,[order]) SELECT {bulkSystem},id,N'child '+name,3,[order]+1 FROM dbo.positions WHERE system_id={bulkSystem} AND parent_id IS NULL");
                Execute($"INSERT dbo.positions(system_id,name,out_of_kp,[order]) VALUES({bulkSystem},N'S1 purchase only',1,9999)");
                var extra = Scalar($"SELECT id FROM dbo.positions WHERE system_id={bulkSystem} AND out_of_kp=1");
                Execute($"INSERT dbo.positions(system_id,parent_id,name,[order]) VALUES({bulkSystem},{extra},N'S1 excluded child',10000)");
                var beforeCopy = Baseline(bulkDoc);
                var result = SqlServerSystemCopy.CopySystemTo(cs, bulkDoc, bulkSystem, bulkDoc, "Copy", Rev(), beforeCopy);
                Require(result.Save.Saved && result.SystemId.HasValue && result.Save.CellAfter is not null,
                    "S1 multi-batch copy returns confirmed document receipt");
                var destinationSystem = result.SystemId!.Value;
                Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE system_id={destinationSystem}") == 258,
                    "S1 roots and components copied across batch boundaries");
                Require(Scalar($"SELECT COUNT(*) FROM dbo.positions ch JOIN dbo.positions root ON root.id=ch.parent_id WHERE ch.system_id={destinationSystem} AND root.system_id={destinationSystem} AND ch.name=N'child '+root.name AND root.parent_id IS NULL AND root.qty=2 AND root.price=17.5 AND ch.qty=3") == 129,
                    "S1 exact source-to-new-parent mapping and values");
                Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE system_id={destinationSystem} AND (out_of_kp=1 OR name=N'S1 excluded child')") == 0,
                    "S1 purchase-only root and child excluded");
            }

            // Base Pilot has no contracts.agreement_id. Ordinary transfer must keep
            // exactly the moved application, its supplement and their unchanged header.
            {
                var moveFrom = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("S1 transfer source"), Rev());
                var moveTo = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("S1 transfer destination"), Rev());
                var app = SqlServerWorkspace.CreateEmptyContract(cs, moveFrom,
                    new("main", "S1-42", "08.12.2026", "Transfer main", null, null), Rev());
                var movedSupplement = SqlServerWorkspace.CreateEmptyContract(cs, moveFrom,
                    new("dop", "S1-42A", "09.12.2026", "Transfer supplement", null, app), Rev());
                Execute($"UPDATE dbo.contracts SET [date]=N'09.12.2026 ',vat_rate=19.375,locked_by=N'QA  ' WHERE id={movedSupplement}");
                var preview = SqlServerWorkspace.DescribeContractTransfer(cs, app);
                Require(preview.SourceId == moveFrom && preview.DocumentIds.SequenceEqual(new[] { app, movedSupplement }) &&
                    preview.LegalCaption.Length == 0, "S1 transfer preview must retain the pre-legal member graph");
                SqlServerWorkspace.TransferContract(cs, app, moveFrom, moveTo, preview.DocumentIds, preview.Revision);
                Require(Scalar($"SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id IN({app},{movedSupplement}) AND object_id={moveTo}") == 2 &&
                    Scalar($"SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id={movedSupplement} AND base_contract_id={app} AND company_id IS NULL AND vat_rate=19.375 AND locked=0 AND locked_at IS NULL AND CONVERT(varbinary(max),[date])=CONVERT(varbinary(max),N'09.12.2026 ') AND CONVERT(varbinary(max),locked_by)=CONVERT(varbinary(max),N'QA  ')") == 1,
                    "S1 pre-legal move preserves native header, exact supplement link and original IDs");
            }

            // First insertion and section deletion compare their own original document.
            var structuralDoc = Create("F61 structural receipts");
            var firstInsertBase = Baseline(structuralDoc); var firstInsertRev = Rev();
            Saved(Save(otherId, "note", "before first insert", firstInsertRev, contract: other));
            var firstInsert = SqlServerDatabase.AddFirstPosition(cs, structuralDoc, firstInsertRev, firstInsertBase);
            Require(firstInsert.Saved && firstInsert.PositionId.HasValue &&
                firstInsert.WriteReceipt is { MergedConcurrentChanges: true, CellBefore: not null, CellAfter: not null },
                "F61 first insertion receipt");
            Require(!SqlServerDatabase.AddFirstPosition(cs, structuralDoc, firstInsertRev, firstInsertBase).Saved,
                "F61 stale first insertion rejected");
            var structuralSystem = Scalar($"SELECT system_id FROM dbo.positions WHERE id={firstInsert.PositionId!.Value}");
            var structuralRowBase = Baseline(structuralDoc); var structuralRowRev = Rev();
            Saved(Save(otherId, "note", "before scoped row insert", structuralRowRev, contract: other));
            var structuralRow = SqlServerDatabase.AddPosition(cs, structuralDoc, structuralSystem,
                firstInsert.PositionId, null, structuralRowRev, structuralRowBase);
            Require(structuralRow.Saved && structuralRow.WriteReceipt?.MergedConcurrentChanges == true,
                "F61 scoped row insert API");
            var singleBase = Baseline(structuralDoc); var singleRev = Rev();
            Saved(Save(otherId, "note", "before single delete", singleRev, contract: other));
            var singleDeleted = SqlServerDatabase.DeletePosition(cs, structuralDoc, structuralSystem,
                structuralRow.PositionId!.Value, singleRev, singleBase);
            Saved(singleDeleted);
            Require(singleDeleted.MergedConcurrentChanges && singleDeleted.CellAfter is not null,
                "F61 legacy single delete receipt");
            Refused(SqlServerDatabase.DeleteSection(cs, structuralDoc, structuralSystem, singleRev, singleBase),
                "F61 stale section deletion");
            Require(SqlServerWorkspace.SetKpArchived(cs, structuralDoc, true, Rev()), "Structural archive fixture");
            Refused(SqlServerDatabase.DeleteSection(cs, structuralDoc, structuralSystem, Rev(), Baseline(structuralDoc)),
                "F61 archived section deletion");
            Require(!SqlServerDatabase.AddPosition(cs, structuralDoc, structuralSystem, null, null,
                Rev(), Baseline(structuralDoc)).Saved, "F61 archived insertion");
            Require(SqlServerWorkspace.SetKpArchived(cs, structuralDoc, false, Rev()), "Structural unarchive fixture");
            var sectionDeleteBase = Baseline(structuralDoc); var sectionDeleteRev = Rev();
            Saved(Save(otherId, "note", "before section delete", sectionDeleteRev, contract: other));
            var sectionDeleted = SqlServerDatabase.DeleteSection(cs, structuralDoc, structuralSystem,
                sectionDeleteRev, sectionDeleteBase);
            Saved(sectionDeleted);
            Require(sectionDeleted.MergedConcurrentChanges && sectionDeleted.CellBefore is not null &&
                sectionDeleted.CellAfter is not null && Scalar($"SELECT COUNT(*) FROM dbo.systems WHERE id={structuralSystem}") == 0,
                "F61 scoped section deletion receipt");

            // Section deletion is a closure, not just an affected-row count.
            // Audit triggers run after the DELETEs and final renumber.
            var deletionRoot = SqlServerDatabase.AddSection(cs, structuralDoc, "Delete root", false, null, Rev()).SystemId!.Value;
            var deletionChild = SqlServerDatabase.AddSection(cs, structuralDoc, "Delete child", true, deletionRoot, Rev()).SystemId!.Value;
            var retainedSection = SqlServerDatabase.AddSection(cs, structuralDoc, "Retained", false, null, Rev()).SystemId!.Value;
            var deletionPosition = SqlServerDatabase.AddPosition(cs, structuralDoc, deletionRoot, null, null, Rev()).PositionId!.Value;
            var childPosition = SqlServerDatabase.AddPosition(cs, structuralDoc, deletionChild, null, null, Rev()).PositionId!.Value;
            var retainedPosition = SqlServerDatabase.AddPosition(cs, structuralDoc, retainedSection, null, null, Rev()).PositionId!.Value;
            Execute($"INSERT dbo.procurement(position_id,source) VALUES({childPosition},N'buy')");
            var closureRevision = Rev();
            var closureBaseline = Baseline(structuralDoc);
            var closureAuditCount = Scalar($"SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id={structuralDoc}");
            Execute($"""
                CREATE TRIGGER dbo.qa_f61_section_delete_audit ON dbo.change_log AFTER INSERT AS
                BEGIN
                    IF EXISTS(SELECT 1 FROM inserted WHERE contract_id={structuralDoc} AND entity=N'system' AND action=N'delete')
                        UPDATE dbo.systems SET name=name+N' ' WHERE id={retainedSection};
                END
                """);
            try
            {
                var closureRejected = false;
                try { SqlServerDatabase.DeleteSection(cs, structuralDoc, deletionRoot, closureRevision, closureBaseline); }
                catch (DBConcurrencyException ex) when (ex.Message.Contains("точный результат удаления раздела", StringComparison.Ordinal))
                { closureRejected = true; }
                Require(closureRejected && Rev() == closureRevision &&
                    Scalar($"SELECT COUNT_BIG(*) FROM dbo.systems WHERE id IN({deletionRoot},{deletionChild},{retainedSection})") == 3 &&
                    Scalar($"SELECT COUNT_BIG(*) FROM dbo.positions WHERE id IN({deletionPosition},{childPosition},{retainedPosition})") == 3 &&
                    Scalar($"SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id={childPosition}") == 1 &&
                    Scalar($"SELECT COUNT_BIG(*) FROM dbo.systems WHERE id={retainedSection} AND DATALENGTH(name)=DATALENGTH(N'Retained')") == 1 &&
                    Scalar($"SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id={structuralDoc}") == closureAuditCount,
                    "S1 section deletion audit drift rolls back closure and revision");
            }
            finally { Execute("DROP TRIGGER dbo.qa_f61_section_delete_audit"); }
            // Late drift in the audit itself must not be masked by a
            // correct surviving tree or by another audit for the same document.
            var auditTarget = $"WHERE contract_id={structuralDoc} AND entity=N'system' AND action=N'delete' AND entity_id={deletionRoot}";
            foreach (var drift in new[]
            {
                $"UPDATE dbo.change_log SET ts=DATEADD(second,1,ts) {auditTarget}",
                $"UPDATE dbo.change_log SET [user]=N'QA other audit user' {auditTarget}",
                $"DELETE dbo.change_log {auditTarget}"
            })
            {
                Execute($"""
                    CREATE TRIGGER dbo.qa_f61_section_delete_terminal_audit ON dbo.meta AFTER UPDATE AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF EXISTS(SELECT 1 FROM inserted WHERE [key]=N'rev') {drift};
                    END
                    """);
                try
                {
                    var rejected = false;
                    try { SqlServerDatabase.DeleteSection(cs, structuralDoc, deletionRoot, closureRevision, closureBaseline); }
                    catch (DBConcurrencyException ex) when (ex.Message.Contains("точный аудит удаления раздела", StringComparison.Ordinal))
                    { rejected = true; }
                    Require(rejected && Rev() == closureRevision &&
                        Scalar($"SELECT COUNT_BIG(*) FROM dbo.systems WHERE id IN({deletionRoot},{deletionChild},{retainedSection})") == 3 &&
                        Scalar($"SELECT COUNT_BIG(*) FROM dbo.positions WHERE id IN({deletionPosition},{childPosition},{retainedPosition})") == 3 &&
                        Scalar($"SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id={childPosition}") == 1 &&
                        Scalar($"SELECT COUNT_BIG(*) FROM dbo.change_log WHERE contract_id={structuralDoc}") == closureAuditCount,
                        "Late drift of the section deletion audit did not roll back its own write.");
                }
                finally { Execute("DROP TRIGGER dbo.qa_f61_section_delete_terminal_audit"); }
            }
            // Subsection deletion must preserve the parent and unrelated root.
            Saved(SqlServerDatabase.DeleteSection(cs, structuralDoc, deletionChild, Rev(), Baseline(structuralDoc)));
            Require(Scalar($"SELECT COUNT_BIG(*) FROM dbo.systems WHERE id={deletionChild}") == 0 &&
                Scalar($"SELECT COUNT_BIG(*) FROM dbo.positions WHERE id={childPosition}") == 0 &&
                Scalar($"SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id={childPosition}") == 0 &&
                Scalar($"SELECT COUNT_BIG(*) FROM dbo.systems WHERE id IN({deletionRoot},{retainedSection})") == 2,
                "S1 subsection exact closure and retained parent");
            // Root deletion must include all remaining direct subsections.
            var anotherChild = SqlServerDatabase.AddSection(cs, structuralDoc, "Second child", true, deletionRoot, Rev()).SystemId!.Value;
            var anotherChildPosition = SqlServerDatabase.AddPosition(cs, structuralDoc, anotherChild, null, null, Rev()).PositionId!.Value;
            Saved(SqlServerDatabase.DeleteSection(cs, structuralDoc, deletionRoot, Rev(), Baseline(structuralDoc)));
            Require(Scalar($"SELECT COUNT_BIG(*) FROM dbo.systems WHERE id IN({deletionRoot},{anotherChild})") == 0 &&
                Scalar($"SELECT COUNT_BIG(*) FROM dbo.positions WHERE id IN({deletionPosition},{anotherChildPosition})") == 0 &&
                Scalar($"SELECT COUNT_BIG(*) FROM dbo.systems WHERE id={retainedSection} AND [order]=0") == 1 &&
                Scalar($"SELECT COUNT_BIG(*) FROM dbo.positions WHERE id={retainedPosition} AND system_id={retainedSection}") == 1,
                "S1 system exact closure and retained root");

            // A local draft insertion and each buffered cell advance only the
            // acknowledged chain. The next insert may merge an unrelated rev,
            // but not a colleague's unaccepted change in the same document.
            var draftChainDoc = Create("F61 rapid draft receipts");
            var draftChainSystem = SqlServerDatabase.AddSection(cs, draftChainDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var draftChainBase = Baseline(draftChainDoc); var draftChainRev = Rev();
            Saved(Save(otherId, "note", "before rapid draft chain", draftChainRev, contract: other));
            var draftChainInsert = SqlServerDatabase.AddPosition(cs, draftChainDoc, draftChainSystem, null, null,
                draftChainRev, draftChainBase);
            Require(draftChainInsert.Saved && draftChainInsert.WriteReceipt?.CellBaseline is not null,
                "F61 rapid draft has scoped receipt");
            var draftChainId = draftChainInsert.PositionId!.Value;
            draftChainBase = draftChainInsert.WriteReceipt!.CellBaseline!; draftChainRev = draftChainInsert.Revision;
            for (var draftIndex = 0; draftIndex < 20; draftIndex++)
            {
                if (draftIndex % 5 == 0)
                    Saved(Save(otherId, "note", $"draft-chain-other-{draftIndex}", draftChainRev, contract: other));
                var draftCell = Save(draftChainId, "qty", (draftIndex + 2).ToString(),
                    draftChainRev, draftChainBase, draftChainDoc);
                Saved(draftCell);
                Require(draftCell.CellBaseline is not null, "F61 buffered edit receipt");
                draftChainBase = draftCell.CellBaseline!; draftChainRev = draftCell.Revision;
            }
            Require(Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.positions WHERE id={draftChainId}") == 21,
                "F61 twenty buffered values saved");
            Saved(Save(otherId, "note", "before second rapid draft", draftChainRev, contract: other));
            var draftChainSecond = SqlServerDatabase.AddPosition(cs, draftChainDoc, draftChainSystem,
                draftChainId, null, draftChainRev, draftChainBase);
            Require(draftChainSecond.Saved && draftChainSecond.WriteReceipt?.MergedConcurrentChanges == true,
                "F61 subsequent insertion merges unrelated revision");
            var draftChainSecondId = draftChainSecond.PositionId!.Value;
            var draftChainSecondBase = draftChainSecond.WriteReceipt!.CellBaseline!;
            var draftChainSecondRev = draftChainSecond.Revision;
            Saved(Save(otherId, "note", "before draft deletion", draftChainSecondRev, contract: other));
            var draftChainDelete = SqlServerDatabase.DeletePositions(cs, draftChainDoc, [draftChainSecondId],
                draftChainSecondRev, draftChainSecondBase);
            Saved(draftChainDelete);
            Require(draftChainDelete.CellAfter is not null && draftChainDelete.MergedConcurrentChanges,
                "F61 mapped draft deletion returns own receipt");
            Saved(Save(draftChainId, "note", "colleague", Rev(), contract: draftChainDoc));
            Require(!SqlServerDatabase.AddPosition(cs, draftChainDoc, draftChainSystem, draftChainId, null,
                draftChainDelete.Revision, draftChainDelete.CellBaseline).Saved,
                "F61 draft insert rejects unaccepted colleague change");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE system_id={draftChainSystem}") == 1,
                "F61 no duplicated draft after refusal");

            // Batch insert preserves the original scope and the exact OUTPUT
            // mapping for roots and components, even when another document saves.
            var batchScopeDoc = Create("F61 copied and pasted batches");
            var batchScopeSystem = SqlServerDatabase.AddSection(cs, batchScopeDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var batchScopeBase = Baseline(batchScopeDoc); var batchScopeRev = Rev();
            Saved(Save(otherId, "note", "before scoped batch", batchScopeRev, contract: other));
            var batchScopeCopy = SqlServerDatabase.InsertCopiedRows(cs, batchScopeDoc, batchScopeSystem, null,
                [new CopiedRow("F61 batch root", "шт", 2m, 45m, 21m, "", "",
                    [new CopiedChild("F61 batch child", "шт", 3m, "")])], batchScopeRev, batchScopeBase);
            Saved(batchScopeCopy);
            Require(batchScopeCopy.MergedConcurrentChanges && batchScopeCopy.InsertedPositionIds.Count == 2 &&
                batchScopeCopy.CellBefore is not null && batchScopeCopy.CellAfter is not null &&
                batchScopeCopy.CellBaseline!.MatchesDocument(Baseline(batchScopeDoc)), "F61 copy receipt");
            var batchScopeRoot = batchScopeCopy.InsertedPositionIds[0];
            var batchScopeChild = batchScopeCopy.InsertedPositionIds[1];
            Require(Scalar($"SELECT parent_id FROM dbo.positions WHERE id={batchScopeChild}") == batchScopeRoot,
                "F61 exact child mapping");
            Saved(Save(otherId, "note", "before copied draft edit", batchScopeCopy.Revision, contract: other));
            var batchScopeEdit = Save(batchScopeRoot, "qty", "7", batchScopeCopy.Revision, batchScopeCopy.CellBaseline, batchScopeDoc);
            Saved(batchScopeEdit);
            Saved(Save(otherId, "note", "before Excel paste", batchScopeEdit.Revision, contract: other));
            var batchScopePaste = SqlServerDatabase.PastePositions(cs, batchScopeDoc, batchScopeSystem, batchScopeRoot,
                [new PastedPosition("F61 pasted row", "шт", 1m, 9m, null, "")],
                batchScopeEdit.Revision, batchScopeEdit.CellBaseline);
            Saved(batchScopePaste);
            Require(batchScopePaste.MergedConcurrentChanges && batchScopePaste.InsertedPositionIds.Count == 1 &&
                batchScopePaste.CellBaseline!.MatchesDocument(Baseline(batchScopeDoc)), "F61 pasted receipt");
            Saved(Save(batchScopeRoot, "note", "colleague", Rev(), contract: batchScopeDoc));
            Refused(SqlServerDatabase.PastePositions(cs, batchScopeDoc, batchScopeSystem, batchScopeRoot,
                [new PastedPosition("F61 stale", "шт", 1m, 0m, null, "")], batchScopePaste.Revision, batchScopePaste.CellBaseline),
                "F61 stale batch scope");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE system_id={batchScopeSystem}") == 3,
                "F61 stale batch creates no extra positions");
            Require(SqlServerWorkspace.SetKpArchived(cs, batchScopeDoc, true, Rev()), "Batch archive fixture");
            Refused(SqlServerDatabase.InsertCopiedRows(cs, batchScopeDoc, batchScopeSystem, null,
                [new CopiedRow("F61 blocked copy", "шт", 1m, 0m, null, "", "", null)], Rev(), Baseline(batchScopeDoc)),
                "F61 archived copy");
            Refused(SqlServerDatabase.PastePositions(cs, batchScopeDoc, batchScopeSystem, null,
                [new PastedPosition("F61 blocked paste", "шт", 1m, 0m, null, "")], Rev(), Baseline(batchScopeDoc)),
                "F61 archived paste");

            // Structured append and clipboard replacement must not return a
            // revision from a later unrelated writer, or erase untouched prices.
            var replaceScopeDoc = Create("F61 replace and structured append");
            var replaceScopeSystem = SqlServerDatabase.AddSection(cs, replaceScopeDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var replaceScopeRow = SqlServerDatabase.AddPosition(cs, replaceScopeDoc, replaceScopeSystem, null, null, Rev()).PositionId!.Value;
            Saved(Save(replaceScopeRow, "price", "350", Rev(), contract: replaceScopeDoc));
            Saved(Save(replaceScopeRow, "purchase_price", "170", Rev(), contract: replaceScopeDoc));
            var replaceScopeBase = Baseline(replaceScopeDoc); var replaceScopeRev = Rev();
            Saved(Save(otherId, "note", "before scoped replace", replaceScopeRev, contract: other));
            var replaceScopeSaved = SqlServerDatabase.ReplaceRows(cs, replaceScopeDoc,
                [new SqlServerDatabase.ReplaceUpdate(replaceScopeRow, "F61 renamed", null, null, null, null)],
                [], [], replaceScopeRev, replaceScopeBase);
            Saved(replaceScopeSaved);
            Require(replaceScopeSaved.MergedConcurrentChanges && replaceScopeSaved.CellAfter is not null &&
                Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE id={replaceScopeRow} AND price=350 AND purchase_price=170") == 1,
                "F61 replace preserves prices outside selected fields");
            var replaceScopeNoop = SqlServerDatabase.ReplaceRows(cs, replaceScopeDoc,
                [new SqlServerDatabase.ReplaceUpdate(replaceScopeRow, "F61 renamed", null, null, null, null)],
                [], [], replaceScopeSaved.Revision, replaceScopeSaved.CellBaseline);
            Saved(replaceScopeNoop);
            Require(replaceScopeNoop.Revision == replaceScopeSaved.Revision, "F61 replace no-op");
            Refused(SqlServerDatabase.ReplaceRows(cs, replaceScopeDoc,
                [new SqlServerDatabase.ReplaceUpdate(replaceScopeRow, "Stale", null, null, null, null)],
                [], [], replaceScopeRev, replaceScopeBase), "F61 stale replace");
            var appendScopeBlock = new ExcelImportBlock { Sheet = "F61", FirstRow = 1, LastRow = 5 };
            var appendScopeSection = new ExcelImportSection { Name = "F61 appended" };
            appendScopeSection.Positions.Add(new ExcelImportPosition { Name = "F61 append", Unit = "шт", Quantity = 2m, Price = 100m });
            appendScopeBlock.Sections.Add(appendScopeSection);
            var appendScopeRev = Rev(); var appendScopeBase = Baseline(replaceScopeDoc);
            Saved(Save(otherId, "note", "before structured append", appendScopeRev, contract: other));
            var appendScopeSaved = SqlServerExcelAppend.Append(cs, replaceScopeDoc, "f61-scope.xlsx",
                [appendScopeBlock], appendScopeRev, documentBaseline: appendScopeBase);
            Saved(appendScopeSaved);
            Require(appendScopeSaved.MergedConcurrentChanges && appendScopeSaved.CellAfter is not null &&
                appendScopeSaved.CellBaseline!.MatchesDocument(Baseline(replaceScopeDoc)) &&
                appendScopeSaved.Revision == Rev(), "F61 append own receipt");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE id={replaceScopeRow} AND price=350 AND purchase_price=170") == 1,
                "F61 append preserves old rows");
            Require(SqlServerWorkspace.SetKpArchived(cs, replaceScopeDoc, true, Rev()), "F61 replace archive fixture");
            Refused(SqlServerDatabase.ReplaceRows(cs, replaceScopeDoc,
                [new SqlServerDatabase.ReplaceUpdate(replaceScopeRow, "Archived", null, null, null, null)],
                [], [], Rev(), Baseline(replaceScopeDoc)), "F61 archived replace");

            // Shipment row CAS uses only original material/line/header evidence.
            var shipmentScopeObject = SqlServerWorkspace.CreateObject(cs, new ObjectProperties("F61 shipment scope"), Rev());
            var shipmentScopeDoc = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, shipmentScopeObject,
                new("main", "F61-ISSUE", "10.12.2026", "F61 shipment", null, null), Rev()));
            var shipmentScopeSystem = SqlServerDatabase.AddSection(cs, shipmentScopeDoc, "Materials", false, null, Rev()).SystemId!.Value;
            var shipmentScopeA = SqlServerDatabase.AddPosition(cs, shipmentScopeDoc, shipmentScopeSystem, null, null, Rev()).PositionId!.Value;
            var shipmentScopeB = SqlServerDatabase.AddPosition(cs, shipmentScopeDoc, shipmentScopeSystem, shipmentScopeA, null, Rev()).PositionId!.Value;
            Saved(Save(shipmentScopeA, "name", "F61 material A", Rev(), contract: shipmentScopeDoc));
            Saved(Save(shipmentScopeB, "name", "F61 material B", Rev(), contract: shipmentScopeDoc));
            Saved(Save(shipmentScopeA, "qty", "10", Rev(), contract: shipmentScopeDoc));
            Saved(Save(shipmentScopeB, "qty", "10", Rev(), contract: shipmentScopeDoc));
            var shipmentScopeId = SqlServerShipments.Create(cs, shipmentScopeObject, Rev());
            SqlServerShipments.RowWriteScope ShipmentEvidence(params long[] ids)
            {
                var header = SqlServerShipments.ShipmentsOf(sql, shipmentScopeObject, shipmentScopeId).Single();
                var candidates = SqlServerShipments.IssuableRows(sql, shipmentScopeObject, ids);
                var lines = SqlServerShipments.LinesOf(sql, shipmentScopeId, ids).ToDictionary(r => r.PositionId);
                return new(shipmentScopeObject, header, candidates.Select(r =>
                    new SqlServerShipments.RowWriteEvidence(r, lines.GetValueOrDefault(r.PositionId))).ToArray());
            }
            var shipmentScopeRev = Rev(); var shipmentScopeBefore = ShipmentEvidence(shipmentScopeA);
            Saved(Save(otherId, "note", "before shipment add", shipmentScopeRev, contract: other));
            var shipmentScopeAdd = SqlServerShipments.AddRowsBatch(cs, shipmentScopeId,
                [(shipmentScopeA, 2m)], shipmentScopeRev, false, shipmentScopeObject, shipmentScopeBefore);
            Saved(shipmentScopeAdd);
            Require(shipmentScopeAdd.MergedConcurrentChanges, "F61 shipment add merges unrelated revision");
            var shipmentScopeARev = Rev(); var shipmentScopeABefore = ShipmentEvidence(shipmentScopeA);
            Saved(SqlServerShipments.SetQty(cs, shipmentScopeId, shipmentScopeB, 3m, false, Rev(), false, shipmentScopeObject));
            var shipmentScopeEdit = SqlServerShipments.SetQty(cs, shipmentScopeId, shipmentScopeA, 4m,
                false, shipmentScopeARev, false, shipmentScopeObject, shipmentScopeABefore);
            Saved(shipmentScopeEdit);
            Require(shipmentScopeEdit.MergedConcurrentChanges, "F61 independent row in same shipment");
            Refused(SqlServerShipments.SetQty(cs, shipmentScopeId, shipmentScopeA, 5m,
                false, shipmentScopeARev, false, shipmentScopeObject, shipmentScopeABefore), "F61 stale shipment row");
            var shipmentScopeRemoveRev = Rev(); var shipmentScopeRemoveBefore = ShipmentEvidence(shipmentScopeA);
            Saved(Save(otherId, "note", "before shipment remove", shipmentScopeRemoveRev, contract: other));
            var shipmentScopeRemove = SqlServerShipments.RemoveRowsBatch(cs, shipmentScopeId,
                [shipmentScopeA], shipmentScopeRemoveRev, false, shipmentScopeObject, shipmentScopeRemoveBefore);
            Saved(shipmentScopeRemove);
            Require(shipmentScopeRemove.MergedConcurrentChanges &&
                Scalar($"SELECT COUNT(*) FROM dbo.shipment_lines WHERE shipment_id={shipmentScopeId} AND position_id={shipmentScopeB} AND qty=3") == 1,
                "F61 shipment removal leaves colleague row intact");
            var shipmentScopeStaleRev = Rev(); var shipmentScopeStale = ShipmentEvidence(shipmentScopeB);
            Saved(Save(shipmentScopeB, "qty", "8", Rev(), contract: shipmentScopeDoc));
            Refused(SqlServerShipments.SetQty(cs, shipmentScopeId, shipmentScopeB, 4m,
                false, shipmentScopeStaleRev, false, shipmentScopeObject, shipmentScopeStale), "F61 changed planned quantity");

            // Whole-shipment actions compare the original membership and header.
            {
                var currentHeader = SqlServerShipments.ShipmentsOf(sql, shipmentScopeObject, shipmentScopeId).Single();
                var headerScope = new SqlServerShipments.RowWriteScope(shipmentScopeObject, currentHeader, []);
                var revision = Rev();
                Saved(Save(otherId, "note", "before shipment header", revision, contract: other));
                var details = SqlServerShipments.SaveDetails(cs, shipmentScopeId, currentHeader.Number,
                    currentHeader.Date, "F61 recipient", "F61 issuer", false, revision, shipmentScopeObject, headerScope);
                Saved(details);
                Require(details.MergedConcurrentChanges, "F61 header accepts unrelated revision");
                Refused(SqlServerShipments.SaveDetails(cs, shipmentScopeId, currentHeader.Number,
                    currentHeader.Date, "stale", "stale", false, revision, shipmentScopeObject, headerScope),
                    "F61 stale header");
                var original = ShipmentEvidence(shipmentScopeB);
                revision = Rev();
                Saved(Save(otherId, "note", "before shipment fix", revision, contract: other));
                var fixedResult = SqlServerShipments.Fix(cs, shipmentScopeId, revision, shipmentScopeObject, original);
                Saved(fixedResult);
                Require(fixedResult.MergedConcurrentChanges &&
                    Scalar($"SELECT COUNT(*) FROM dbo.movements WHERE shipment_id={shipmentScopeId} AND kind=N'out'") == 1,
                    "F61 fix writes one movement");
                Refused(SqlServerShipments.Fix(cs, shipmentScopeId, revision, shipmentScopeObject, original),
                    "F61 stale fix must not repeat");
                original = ShipmentEvidence(shipmentScopeB);
                revision = Rev();
                Saved(Save(otherId, "note", "before shipment unfix", revision, contract: other));
                Saved(SqlServerShipments.Unfix(cs, shipmentScopeId, revision, shipmentScopeObject, original));
                Require(Scalar($"SELECT COUNT(*) FROM dbo.movements WHERE shipment_id={shipmentScopeId}") == 0,
                    "F61 unfix removes exactly its own movement");
                original = ShipmentEvidence(shipmentScopeB);
                revision = Rev();
                Saved(SqlServerShipments.SetQty(cs, shipmentScopeId, shipmentScopeA, 1m, false, Rev(), false, shipmentScopeObject));
                Refused(SqlServerShipments.DeleteList(cs, shipmentScopeId, revision, shipmentScopeObject, original),
                    "F61 delete stale composition");
                original = ShipmentEvidence(shipmentScopeA, shipmentScopeB);
                revision = Rev();
                Saved(Save(otherId, "note", "before shipment delete", revision, contract: other));
                Saved(SqlServerShipments.DeleteList(cs, shipmentScopeId, revision, shipmentScopeObject, original));
                Require(Scalar($"SELECT COUNT(*) FROM dbo.shipments WHERE id={shipmentScopeId}") == 0,
                    "F61 delete accepted exact draft");
                var list = SqlServerShipments.ShipmentsOf(sql, shipmentScopeObject).ToArray();
                revision = Rev();
                Saved(Save(otherId, "note", "before shipment create", revision, contract: other));
                Require(SqlServerShipments.Create(cs, shipmentScopeObject, revision, list) > 0,
                    "F61 create independent document");
                var refused = false;
                try { SqlServerShipments.Create(cs, shipmentScopeObject, revision, list); }
                catch (DBConcurrencyException) { refused = true; }
                Require(refused, "F61 stale list cannot allocate a new shipment");
            }

            // Grouped edits retain their original scope, even when waiting
            // behind a different document's write. No partial group writes.
            var estimateGroupDoc = Create("F61 grouped rows");
            var estimateGroupSystem = SqlServerDatabase.AddSection(cs, estimateGroupDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var estimateGroupA = SqlServerDatabase.AddPosition(cs, estimateGroupDoc, estimateGroupSystem, null, null, Rev()).PositionId!.Value;
            var estimateGroupB = SqlServerDatabase.AddPosition(cs, estimateGroupDoc, estimateGroupSystem, null, null, Rev()).PositionId!.Value;
            Execute($"UPDATE dbo.positions SET name=N'F61 group',unit=N'шт',price=10 WHERE id IN ({estimateGroupA},{estimateGroupB})");
            var estimateGroupKey = EstimateGroups.Key("F61 group", "шт");
            var estimateGroupBase = Baseline(estimateGroupDoc); var estimateGroupRev = Rev();
            Saved(Save(otherId, "note", "F61 other document", estimateGroupRev, contract: other));
            var estimateGroupSaved = SqlServerDatabase.SaveGroup(cs, estimateGroupDoc, estimateGroupKey, [estimateGroupA, estimateGroupB],
                "price", "51", estimateGroupRev, estimateGroupBase);
            Require(estimateGroupSaved.Saved && estimateGroupSaved.Changed == 2 &&
                estimateGroupSaved.WriteReceipt?.MergedConcurrentChanges == true &&
                estimateGroupSaved.WriteReceipt.CellBefore is not null &&
                estimateGroupSaved.WriteReceipt.CommittedDocumentBaseline!.MatchesDocument(Baseline(estimateGroupDoc)),
                "Group accepts unrelated revision and returns actual receipt");
            Saved(Save(estimateGroupA, "price", "52", Rev(), contract: estimateGroupDoc));
            var staleEstimateGroup = SqlServerDatabase.SaveGroup(cs, estimateGroupDoc, estimateGroupKey, [estimateGroupA, estimateGroupB],
                "price", "99", estimateGroupSaved.Revision, estimateGroupSaved.WriteReceipt!.CellBaseline);
            Require(!staleEstimateGroup.Saved &&
                Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE (id={estimateGroupA} AND price=52) OR (id={estimateGroupB} AND price=51)") == 2,
                "Stale group rejects all rows and preserves colleague");
            var changedEstimateGroup = SqlServerDatabase.SaveGroup(cs, estimateGroupDoc, estimateGroupKey, [estimateGroupA,estimateGroupB],
                "price", "51", Rev(), Baseline(estimateGroupDoc));
            Require(changedEstimateGroup.Saved && changedEstimateGroup.Changed == 1, "Group only changes differing values");
            var stableEstimateGroupRev = Rev();
            var repeatEstimateGroup = SqlServerDatabase.SaveGroup(cs, estimateGroupDoc, estimateGroupKey, [estimateGroupA,estimateGroupB],
                "price", "51", stableEstimateGroupRev, Baseline(estimateGroupDoc));
            Require(repeatEstimateGroup.Saved && repeatEstimateGroup.Changed == 0 && Rev() == stableEstimateGroupRev &&
                repeatEstimateGroup.WriteReceipt!.CellBefore!.Equals(repeatEstimateGroup.WriteReceipt.CellAfter),
                "No-op group does not advance revision or create Undo delta");
            Console.WriteLine("PASS grouped edit original scope / stale rejection / receipts / no-op");

            // The batched baseline must still contain every context result,
            // including object metadata absent from the ordinary Undo snapshot.
            var originalContext = Baseline();
            Require(originalContext.MatchesDocument(Baseline()), "Repeated batched baseline must match");
            Execute($"UPDATE dbo.objects SET archived=1 WHERE id={obj}");
            Require(!originalContext.MatchesDocument(Baseline()), "Batched baseline includes object archive");
            Execute($"UPDATE dbo.objects SET archived=0 WHERE id={obj}");
            Require(originalContext.MatchesDocument(Baseline()), "Restored object context must match");
            Require(SqlServerDatabase.ReadCellWriteBaseline(sql, null, int.MaxValue) is null,
                "Missing document must not produce a baseline");
            // Actual SQL receipt parity: isolated synthetic document with two rows.
            // A stale caller may retain its own pending input, but the committed
            // before/after images must contain the colleague's current value.
            var receiptDoc = Create("Single row receipt");
            var receiptSystem = SqlServerDatabase.AddSection(cs, receiptDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var receiptRow = SqlServerDatabase.AddPosition(cs, receiptDoc, receiptSystem, null, null, Rev()).PositionId!.Value;
            var receiptOther = SqlServerDatabase.AddPosition(cs, receiptDoc, receiptSystem, null, null, Rev()).PositionId!.Value;
            var receiptBase = Baseline(receiptDoc);
            var receiptRev = Rev();
            Saved(Save(receiptOther, "price", "321", receiptRev, contract: receiptDoc));
            var receiptBefore = SqlServerUndo.Snapshot(sql, null, receiptDoc);
            var noteReceipt = Save(receiptRow, "note", "local note", receiptRev, receiptBase, receiptDoc);
            Saved(noteReceipt);
            Require(noteReceipt.CellBefore!.Equals(receiptBefore), "Actual before image includes colleague");
            Require(noteReceipt.CommittedDocumentBaseline!.MatchesDocument(Baseline(receiptDoc)),
                "Single-row note receipt equals full SQL baseline");
            Require(ReferenceEquals(noteReceipt.CellBefore.Rows("systems")[0], noteReceipt.CellAfter!.Rows("systems")[0]),
                "Note used single-row projection");
            Refused(Save(receiptOther, "price", "999", noteReceipt.Revision, noteReceipt.CellBaseline, receiptDoc),
                "Projected receipt must not bless stale queued price");
            var purchaseReceipt = Save(receiptRow, "purchase_price", "=3*25", Rev(), Baseline(receiptDoc), receiptDoc);
            Saved(purchaseReceipt);
            Require(purchaseReceipt.CommittedDocumentBaseline!.MatchesDocument(Baseline(receiptDoc)),
                "Single-row purchase receipt equals full SQL baseline");
            Require(ReferenceEquals(purchaseReceipt.CellBefore!.Rows("systems")[0], purchaseReceipt.CellAfter!.Rows("systems")[0]),
                "Purchase price used single-row projection");
            var clearReceipt = Save(receiptRow, "purchase_price", "", Rev(), purchaseReceipt.CellBaseline, receiptDoc);
            Saved(clearReceipt);
            Require(clearReceipt.CommittedDocumentBaseline!.MatchesDocument(Baseline(receiptDoc)),
                "Nullable purchase receipt equals full SQL baseline");

            foreach (var (field, value) in new[] { ("qty", "=2*11"), ("price", "43"), ("work_price", "51") })
            {
                var numericReceipt = Save(receiptRow, field, value, Rev(), Baseline(receiptDoc), receiptDoc);
                Saved(numericReceipt);
                Require(numericReceipt.CommittedDocumentBaseline!.MatchesDocument(Baseline(receiptDoc)),
                    "Numeric leaf receipt equals full SQL baseline: " + field);
                Require(ReferenceEquals(numericReceipt.CellBefore!.Rows("systems")[0],
                    numericReceipt.CellAfter!.Rows("systems")[0]), "Numeric leaf uses narrow projection: " + field);
            }

            // Even a zero-row act_lines UPDATE can execute a trigger. The
            // numeric leaf optimization must fall back when such SQL exists.
            Execute($"""
                CREATE TRIGGER dbo.F61_empty_act_update ON dbo.act_lines AFTER UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.positions SET note=N'empty act trigger' WHERE id={receiptOther};
                END
                """);
            try
            {
                var numericTriggered = Save(receiptRow, "price", "44", Rev(), Baseline(receiptDoc), receiptDoc);
                Saved(numericTriggered);
                Require(numericTriggered.CommittedDocumentBaseline!.MatchesDocument(Baseline(receiptDoc)),
                    "Zero-row UPDATE trigger side effect is captured");
                Require(!ReferenceEquals(numericTriggered.CellBefore!.Rows("systems")[0],
                    numericTriggered.CellAfter!.Rows("systems")[0]), "Act trigger forces full readback");
                Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE id={receiptOther} AND note=N'empty act trigger'") == 1,
                    "Zero-row act trigger executed");
            }
            finally { Execute("DROP TRIGGER dbo.F61_empty_act_update"); }

            // A test-only trigger in the owned disposable Pilot fixture forces
            // full readback, proving a nonstandard side effect is not hidden.
            Execute($"""
                CREATE TRIGGER dbo.F61_receipt_test ON dbo.positions AFTER UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF UPDATE(note) AND EXISTS(SELECT 1 FROM inserted WHERE id={receiptRow})
                        UPDATE dbo.positions SET note=N'trigger side effect' WHERE id={receiptOther};
                END
                """);
            try
            {
                var triggered = Save(receiptRow, "note", "trigger test", Rev(), Baseline(receiptDoc), receiptDoc);
                Saved(triggered);
                Require(triggered.CommittedDocumentBaseline!.MatchesDocument(Baseline(receiptDoc)),
                    "Triggered receipt includes actual side effect");
                Require(!ReferenceEquals(triggered.CellBefore!.Rows("systems")[0], triggered.CellAfter!.Rows("systems")[0]),
                    "Nonstandard trigger forces full readback");
                Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE id={receiptOther} AND note=N'trigger side effect'") == 1,
                    "Trigger side effect actually ran");
            }
            finally { Execute("DROP TRIGGER dbo.F61_receipt_test"); }
            Console.WriteLine("PASS single-row receipts / stale queued price / full readback fallback");

            // Isolated numeric conflicts: preserve the first stale value and
            // allow other queued leaf cells only under their original baseline.
            var fifoDoc = Create("Independent FIFO numeric");
            var fifoSystem = SqlServerDatabase.AddSection(cs, fifoDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var fifoFirst = SqlServerDatabase.AddPosition(cs, fifoDoc, fifoSystem, null, null, Rev()).PositionId!.Value;
            var fifoSecond = SqlServerDatabase.AddPosition(cs, fifoDoc, fifoSystem, null, null, Rev()).PositionId!.Value;
            var fifoThird = SqlServerDatabase.AddPosition(cs, fifoDoc, fifoSystem, null, null, Rev()).PositionId!.Value;
            var fifoBase = Baseline(fifoDoc); var fifoRev = Rev();
            Saved(Save(fifoFirst, "qty", "41", fifoRev, contract: fifoDoc));
            var fifoConflict = Save(fifoFirst, "qty", "42", fifoRev, fifoBase, fifoDoc);
            Refused(fifoConflict, "numeric FIFO initiating conflict");
            Require(fifoConflict.IsolatedCellConflict, "Unlinked quantity must authorize continuation");
            var fifoPrice = SqlServerDatabase.SaveCell(cs, fifoSecond, "price", "=5*6", fifoRev,
                fifoDoc, fifoBase, afterIsolatedConflict: true);
            Saved(fifoPrice);
            var fifoWork = SqlServerDatabase.SaveCell(cs, fifoThird, "work_price", "17", fifoPrice.Revision,
                fifoDoc, fifoPrice.CellBaseline, afterIsolatedConflict: true);
            Saved(fifoWork);
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE (id={fifoFirst} AND qty=41) OR (id={fifoSecond} AND price=30) OR (id={fifoThird} AND work_price=17)") == 3,
                "Numeric FIFO preserves colleague and both independent rows");
            var child = SqlServerDatabase.AddPosition(cs, fifoDoc, fifoSystem, null, fifoSecond, Rev()).PositionId!.Value;
            var childBase = Baseline(fifoDoc); var childRev = Rev();
            var dependent = SqlServerDatabase.SaveCell(cs, child, "qty", "9", childRev,
                fifoDoc, childBase, afterIsolatedConflict: true);
            Refused(dependent, "numeric FIFO must stop for component");
            Require(Rev() == childRev && !dependent.IsolatedCellConflict, "Dependent rejection is pre-write hard stop");
            Console.WriteLine("PASS numeric FIFO scope / preserved colleague / dependent component stop");

            // Group conflict must roll back every member and may be followed
            // by a different group using only the original comparison data.
            var groupDoc = Create("Materials FIFO groups");
            var groupSystem = SqlServerDatabase.AddSection(cs, groupDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var groupA = SqlServerDatabase.AddPosition(cs, groupDoc, groupSystem, null, null, Rev()).PositionId!.Value;
            var groupB = SqlServerDatabase.AddPosition(cs, groupDoc, groupSystem, null, null, Rev()).PositionId!.Value;
            var groupC = SqlServerDatabase.AddPosition(cs, groupDoc, groupSystem, null, null, Rev()).PositionId!.Value;
            var groupD = SqlServerDatabase.AddPosition(cs, groupDoc, groupSystem, null, null, Rev()).PositionId!.Value;
            var groupBase = Baseline(groupDoc); var groupRev = Rev();
            Saved(Save(groupB, "purchase_price", "51", groupRev, contract: groupDoc));
            var conflictGroup = SqlServerCostSummary.SaveSummaryCells(cs, groupDoc,
                [(groupA, "70"), (groupB, "70")], "purchase_price", groupRev, purchaseBaseline: groupBase);
            Refused(conflictGroup, "purchase FIFO group conflict");
            Require(conflictGroup.IsolatedCellConflict, "Purchase group conflict classified before write");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE id={groupA} AND purchase_price=70") == 0,
                "No partial write in rejected purchase group");
            var nextGroup = SqlServerCostSummary.SaveSummaryCells(cs, groupDoc,
                [(groupC, "80"), (groupD, "=4*20")], "purchase_price", groupRev,
                purchaseBaseline: groupBase, afterIsolatedConflict: true);
            Saved(nextGroup);
            Require(nextGroup.CommittedDocumentBaseline!.MatchesDocument(Baseline(groupDoc)),
                "Projected purchase batch receipt equals the full SQL image");
            Require(ReferenceEquals(nextGroup.CellBefore!.Rows("systems")[0],
                nextGroup.CellAfter!.Rows("systems")[0]), "Purchase group used the bounded after-image");
            Require(nextGroup.CellBefore.Rows("positions").Any(row =>
                Convert.ToInt64(row["id"]) == groupB && Convert.ToDecimal(row["purchase_price"]) == 51m),
                "Actual before-image preserves the colleague's purchase");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE (id={groupB} AND purchase_price=51) OR (id IN ({groupC},{groupD}) AND purchase_price=80)") == 3,
                "Independent group saved, colleague kept");
            Refused(SqlServerCostSummary.SaveSummaryCells(cs, groupDoc, [(groupB, "90")], "purchase_price",
                nextGroup.Revision, purchaseBaseline: nextGroup.CellBaseline, afterIsolatedConflict: true),
                "Continuation must not bless conflicting value");
            Console.WriteLine("PASS material purchase group FIFO atomic conflict / independent group / original baseline");

            // Existing procurement note/due-date edits use exact independent
            // values; later queued input retains its original comparisons.
            var buyQueueDoc = Create("Procurement inline FIFO");
            var buyQueueSystem = SqlServerDatabase.AddSection(cs, buyQueueDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var buyQueueA = SqlServerDatabase.AddPosition(cs, buyQueueDoc, buyQueueSystem, null, null, Rev()).PositionId!.Value;
            var buyQueueB = SqlServerDatabase.AddPosition(cs, buyQueueDoc, buyQueueSystem, null, null, Rev()).PositionId!.Value;
            Saved(SqlServerProcurement.SetProc(cs, buyQueueDoc, [buyQueueA, buyQueueB], null, null,
                null, null, 12.34m, null, null, "original", null, Rev()));
            var buyQueueBase = Baseline(buyQueueDoc); var buyQueueRev = Rev();
            SqlServerProcurement.InlineChange BuyNote(long row, string value) =>
                SqlServerProcurement.InlineChange.Create(row, "note", value, null, null, "");
            Saved(SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc, BuyNote(buyQueueA, "colleague"),
                buyQueueRev, buyQueueBase));
            var buyQueueConflict = SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc,
                BuyNote(buyQueueA, "mine"), buyQueueRev, buyQueueBase);
            Refused(buyQueueConflict, "procurement inline note conflict");
            Require(buyQueueConflict.IsolatedCellConflict, "Known procurement note conflict");
            var buyQueueDue = SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc,
                SqlServerProcurement.InlineChange.Create(buyQueueB, "due_date", "10.12.2026", null,
                    new DateTime(2026, 12, 10), ""), buyQueueRev, buyQueueBase, afterIsolatedConflict: true);
            Saved(buyQueueDue);
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE (position_id={buyQueueA} AND note=N'colleague') OR (position_id={buyQueueB} AND due_date='20261210' AND note=N'original' AND cost_price=12.34)") == 2,
                "Procurement continuation preserves colleague, note and fact price");
            Refused(SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc, BuyNote(buyQueueA, "still stale"),
                buyQueueDue.Revision, buyQueueDue.CellBaseline, afterIsolatedConflict: true),
                "Procurement baseline must not bless colleague note");
            var buyQueueUndo = SqlServerUndo.ApplyLocal(cs, buyQueueDoc, buyQueueDue.CellBefore!, buyQueueDue.CellAfter!, true);
            Require(buyQueueUndo.Status == UndoApplyStatus.Applied, "Procurement due-date receipt supports local undo");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE (position_id={buyQueueA} AND note=N'colleague') OR (position_id={buyQueueB} AND due_date IS NULL)") == 2,
                "Undo preserves colleague procurement note");
            Console.WriteLine("PASS procurement inline FIFO / original baseline / local undo");

            // Same row: supplier/source/stage/cost remain a dependency group.
            // Other rows can continue with their original comparison evidence.
            var buyCostBase = Baseline(buyQueueDoc); var buyCostRev = Rev();
            SqlServerProcurement.InlineChange BuyCost(long row, decimal? cost) =>
                SqlServerProcurement.InlineChange.Create(row, "cost_price", cost?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    cost, null, "");
            SqlServerProcurement.InlineChange BuyStage(long row, string stage) =>
                SqlServerProcurement.InlineChange.Create(row, "stage", stage, null, null, "");
            Saved(SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc, BuyCost(buyQueueA, 45.6789m),
                buyCostRev, buyCostBase));
            var buyCostConflict = SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc,
                BuyCost(buyQueueA, 90m), buyCostRev, buyCostBase);
            Refused(buyCostConflict, "procurement exact cost conflict");
            Require(buyCostConflict.IsolatedCellConflict, "Exact cost conflict is known before write");
            var buyShop = SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc,
                BuyStage(buyQueueB, "shop_queued"), buyCostRev, buyCostBase, afterIsolatedConflict: true);
            Saved(buyShop);
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE (position_id={buyQueueA} AND cost_price=45.6789 AND note=N'colleague') OR (position_id={buyQueueB} AND stage=N'shop_queued' AND source=N'shop' AND cost_price=12.34)") == 2,
                "Independent stage/source receipt preserves exact costs and colleague note");
            var staleGroup = SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc,
                BuyCost(buyQueueB, 100m), buyCostRev, buyCostBase, afterIsolatedConflict: true);
            Refused(staleGroup, "same-row stale stage/source/cost group");
            Require(!staleGroup.IsolatedCellConflict, "Dependent group change is a hard stop");
            var buyShopUndo = SqlServerUndo.ApplyLocal(cs, buyQueueDoc, buyShop.CellBefore!, buyShop.CellAfter!, true);
            Require(buyShopUndo.Status == UndoApplyStatus.Applied, "Stage/source receipt supports Undo");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE (position_id={buyQueueA} AND cost_price=45.6789) OR (position_id={buyQueueB} AND source=N'buy' AND stage=N'' AND cost_price=12.34)") == 2,
                "Local Undo restores own stage/source and keeps exact foreign cost");
            var buyClear = SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc,
                BuyCost(buyQueueB, null), Rev(), Baseline(buyQueueDoc));
            Saved(buyClear);
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE position_id={buyQueueB} AND cost_price IS NULL") == 1,
                "Explicit clear remains SQL NULL");
            Console.WriteLine("PASS procurement cost/stage dependency groups / precise values / Undo / clear");

            // Order reference + implicit stage, supplier-only update, exact
            // existing cost and no duplicate supplier under the shared lock.
            SqlServerProcurement.InlineChange BuyOrder(long row, string order, string stage) =>
                SqlServerProcurement.InlineChange.Create(row, "order_ref", order, null, null, stage);
            var orderBase = Baseline(buyQueueDoc); var orderRev = Rev();
            Saved(SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc, BuyOrder(buyQueueA, "A-10", ""), orderRev, orderBase));
            var orderConflict = SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc,
                BuyOrder(buyQueueA, "A-20", ""), orderRev, orderBase);
            Refused(orderConflict, "stale implicit stage/order group");
            Require(orderConflict.IsolatedCellConflict, "Reference and its implicit stage are a known row conflict");
            var orderOther = SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc,
                BuyOrder(buyQueueB, "B-10", ""), orderRev, orderBase, afterIsolatedConflict: true);
            Saved(orderOther);
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE (position_id={buyQueueA} AND order_ref=N'A-10' AND stage=N'ordered') OR (position_id={buyQueueB} AND order_ref=N'B-10' AND stage=N'ordered')") == 2,
                "Both independent order references and implicit stages preserved");
            Saved(SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc, BuyNote(buyQueueA, "later colleague"),
                Rev(), Baseline(buyQueueDoc)));
            var orderUndo = SqlServerUndo.ApplyLocal(cs, buyQueueDoc, orderOther.CellBefore!, orderOther.CellAfter!, true);
            Require(orderUndo.Status == UndoApplyStatus.Applied, "Selective Undo of order and implicit stage");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE (position_id={buyQueueA} AND order_ref=N'A-10' AND note=N'later colleague') OR (position_id={buyQueueB} AND order_ref=N'' AND stage=N'')") == 2,
                "Order Undo keeps later colleague note");
            var supplierBase = Baseline(buyQueueDoc); var supplierRev = Rev();
            var supplierChange = SqlServerProcurement.InlineChange.Create(buyQueueA, "supplier", "F61 exact supplier", null, null, "ordered");
            var supplierReceipt = SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc, supplierChange, supplierRev, supplierBase);
            Saved(supplierReceipt);
            Require(SqlServerProcurement.IsExistingInlineReceipt(supplierChange, supplierReceipt.CellBefore!, supplierReceipt.CellAfter!),
                "Existing supplier receipt is selective");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE position_id={buyQueueA} AND cost_price=45.6789 AND note=N'later colleague' AND order_ref=N'A-10'") == 1,
                "Supplier-only change does not round or rewrite fact cost");
            Saved(SqlServerProcurement.SaveInlineChange(cs, buyQueueDoc,
                SqlServerProcurement.InlineChange.Create(buyQueueB, "supplier", "F61 exact supplier", null, null, ""),
                Rev(), Baseline(buyQueueDoc)));
            Require(Scalar("SELECT COUNT(*) FROM dbo.suppliers WHERE name=N'F61 exact supplier'") == 1,
                "Existing supplier reused rather than duplicated");
            var supplierUndo = SqlServerUndo.ApplyLocal(cs, buyQueueDoc, supplierReceipt.CellBefore!, supplierReceipt.CellAfter!, true);
            Require(supplierUndo.Status == UndoApplyStatus.Applied, "Supplier Undo restores only own row");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE (position_id={buyQueueA} AND supplier_id IS NULL AND cost_price=45.6789) OR (position_id={buyQueueB} AND supplier_id IS NOT NULL)") == 2,
                "Supplier Undo does not delete shared supplier or colleague assignment");
            Console.WriteLine("PASS procurement orders / implicit stage / exact supplier-only update / selective Undo");

            // A bulk status/reference change must preserve every unedited
            // raw cost, including a NULL, as well as a colleague's note.
            var procBulkBase = Baseline(buyQueueDoc); var procBulkRev = Rev();
            Saved(Save(otherId, "price", "781", procBulkRev, contract: other));
            var procBulkOrder = SqlServerProcurement.SetProc(cs, buyQueueDoc, [buyQueueA, buyQueueB],
                null, "ordered", "F61 bulk order", null, null, null, null, null, null,
                procBulkRev, documentBaseline: procBulkBase);
            Saved(procBulkOrder);
            Require(procBulkOrder.CellBefore is not null && procBulkOrder.CellAfter is not null &&
                procBulkOrder.MergedConcurrentChanges, "Bulk order has confirmed receipt across unrelated revision");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE (position_id={buyQueueA} AND cost_price=45.6789 AND note=N'later colleague') OR (position_id={buyQueueB} AND cost_price IS NULL AND supplier_id IS NOT NULL)") == 2,
                "Bulk status/order never rewrites another field");
            var procNoChangeRev = Rev();
            var procBulkNoChange = SqlServerProcurement.SetProc(cs, buyQueueDoc, [buyQueueA, buyQueueB],
                null, "ordered", "F61 bulk order", null, null, null, null, null, null,
                procNoChangeRev, documentBaseline: Baseline(buyQueueDoc));
            Saved(procBulkNoChange);
            Require(procBulkNoChange.Revision == procNoChangeRev, "Unchanged bulk input does not bump revision");
            var procPreciseCost = SqlServerProcurement.SetProc(cs, buyQueueDoc, [buyQueueA],
                null, null, null, null, 45.68m, null, null, null, null,
                Rev(), documentBaseline: Baseline(buyQueueDoc));
            Saved(procPreciseCost);
            Require(Scalar($"SELECT COUNT(*) FROM dbo.procurement WHERE position_id={buyQueueA} AND cost_price=45.68") == 1,
                "Explicit cost equal to rounded display still changes the raw value");
            Console.WriteLine("PASS bulk procurement exact field updates / unrelated document / no-op / explicit precise cost");

            // Numeric paste uses the original full document baseline and
            // captures actual transaction images, rather than a later read.
            var pasteDoc = Create("F61 numeric paste");
            var pasteSystem = SqlServerDatabase.AddSection(cs, pasteDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var pasteRowA = SqlServerDatabase.AddPosition(cs, pasteDoc, pasteSystem, null, null, Rev()).PositionId!.Value;
            var pasteRowB = SqlServerDatabase.AddPosition(cs, pasteDoc, pasteSystem, null, null, Rev()).PositionId!.Value;
            var pasteBaseline = Baseline(pasteDoc); var pasteRevision = Rev();
            Saved(Save(otherId, "price", "782", pasteRevision, contract: other));
            var pasteResult = SqlServerDatabase.SaveNumericPasteAtomic(cs, pasteDoc, "price",
                [new(pasteRowA, 100m), new(pasteRowB, 200m)], pasteRevision, pasteBaseline);
            Require(pasteResult.Saved && pasteResult.WriteReceipt?.MergedConcurrentChanges == true &&
                pasteResult.WriteReceipt.CellBefore is not null && pasteResult.WriteReceipt.CellAfter is not null,
                "Numeric paste confirmed across unrelated revision");
            Saved(Save(pasteRowA, "note", "foreign note", Rev(), contract: pasteDoc));
            Require(!SqlServerDatabase.SaveNumericPasteAtomic(cs, pasteDoc, "price",
                [new(pasteRowA, 999m), new(pasteRowB, 999m)], pasteRevision, pasteBaseline).Saved,
                "Stale bulk baseline rejects all values");
            var pasteUndo = SqlServerUndo.ApplyLocal(cs, pasteDoc, pasteResult.WriteReceipt!.CellBefore!,
                pasteResult.WriteReceipt.CellAfter!, true);
            Require(pasteUndo.Status == UndoApplyStatus.Applied, "Numeric paste selective local undo");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE id={pasteRowA} AND note=N'foreign note'") == 1,
                "Numeric paste Undo preserves colleague note");
            Console.WriteLine("PASS numeric paste document scope / atomic receipt / stale rejection / local undo");

            var initial = Baseline(); var head = Rev();
            Saved(Save(otherId, "qty", "7", head, contract: other));
            Refused(Save(id, "qty", "25", head), "legacy strict revision");
            var first = Save(id, "qty", "25", head, initial); Saved(first);
            Require(first.MergedConcurrentChanges, "Different contract must merge");
            Console.WriteLine("PASS independent contracts / legacy compatibility / 2501 rows");

            var a = Baseline(); var b = Baseline(); head = Rev();
            var pair = Task.WhenAll(Task.Run(() => Save(id, "price", "=10+10", head, a)),
                Task.Run(() => Save(id, "qty", "=5*6", head, b))).GetAwaiter().GetResult();
            foreach (var r in pair) Saved(r);
            Require(Scalar($"SELECT CONVERT(bigint,qty*price) FROM dbo.positions WHERE id={id}") == 600,
                "Exact independent quantity/price result");
            Execute($"IF NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id={id} AND JSON_VALUE(formulas,'$.price')=N'=10+10' AND JSON_VALUE(formulas,'$.qty')=N'=5*6') THROW 51000,'Lost formula',1");
            Console.WriteLine("PASS two independent SQL connections / simultaneous fields / formulas / exact total");

            a = Baseline(); head = Rev();
            Saved(Save(id2, "qty", "40", head));
            Saved(Save(id, "note", "kept", head, a));
            Console.WriteLine("PASS different rows");
            a = Baseline(); head = Rev();
            Saved(Save(id, "qty", "31", head));
            var conflict = Save(id, "qty", "=5*5", head, a);
            Refused(conflict, "same cell");
            Require(conflict.Error!.Contains("30") && conflict.Error.Contains("31") && conflict.Error.Contains("=5*5"), "Three-way conflict diagnostic");

            // After a safe merge of our quantity, the next queued price must
            // still compare with its original price, not the colleague's price.
            a = Baseline(); head = Rev();
            Saved(Save(id, "price", "123", head));
            var merged = Save(id, "qty", "32", head, a); Saved(merged);
            Refused(Save(id, "price", "150", merged.Revision, merged.CellBaseline), "queued stale second cell");
            var undo = SqlServerUndo.Apply(cs, doc, merged.CellBefore!, merged.CellAfter!, true);
            Require(undo.Status == UndoApplyStatus.Applied, "Undo of merged own edit");
            Require(Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.positions WHERE id={id}") == 31 &&
                Scalar($"SELECT CONVERT(bigint,price) FROM dbo.positions WHERE id={id}") == 123, "Undo must preserve colleague");
            var redo = SqlServerUndo.Apply(cs, doc, merged.CellAfter!, undo.Restored, false);
            Require(redo.Status == UndoApplyStatus.Applied, "Redo");
            Console.WriteLine("PASS queued input baseline / Undo/Redo preserves colleague");

            foreach (var (mutation, restore, label) in new[]
            {
                ($"UPDATE dbo.contracts SET locked=1 WHERE id={doc}", $"UPDATE dbo.contracts SET locked=0 WHERE id={doc}", "signature"),
                ($"UPDATE dbo.objects SET archived=1 WHERE id={obj}", $"UPDATE dbo.objects SET archived=0 WHERE id={obj}", "archive"),
                ($"UPDATE dbo.positions SET system_id={otherSystem} WHERE id={id}", $"UPDATE dbo.positions SET system_id={system} WHERE id={id}", "move"),
                ($"UPDATE dbo.positions SET extra_json=N'{{\"area_summary\":true}}' WHERE id={id}", $"UPDATE dbo.positions SET extra_json=N'' WHERE id={id}", "area dependency"),
                ($"INSERT dbo.procurement(position_id,source) VALUES({id},N'buy')", $"DELETE dbo.procurement WHERE position_id={id}", "procurement"),
                ($"INSERT dbo.acts(contract_id) VALUES({doc})", $"DELETE dbo.acts WHERE contract_id={doc}", "KS dependency"),
                ($"UPDATE dbo.contracts SET stage_of={doc} WHERE id={other}", $"UPDATE dbo.contracts SET stage_of=NULL WHERE id={other}", "stage relationship")
            })
            {
                a = Baseline(); head = Rev(); Execute(mutation);
                Refused(Save(id, "qty", "999", head, a), label); // even a legacy writer that did not bump rev
                Require(Rev() == head, label + " rejection changed revision"); Execute(restore);
            }
            a = Baseline(); head = Rev(); Execute($"DELETE dbo.positions WHERE id={id2}");
            Refused(Save(id2, "qty", "999", head, a), "deleted row");
            Execute("CREATE TRIGGER dbo.qa_f61_rollback ON dbo.change_log AFTER INSERT AS THROW 51000,'synthetic precommit rejection',1");
            a = Baseline(); head = Rev();
            try { Save(id, "qty", "888", head, a); throw new Exception("Expected trigger rejection"); }
            catch (SqlException ex) when (ex.Number == 51000) { }
            Require(Rev() == head && Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.positions WHERE id={id}") == 32, "Failed transaction must roll back cell and revision");
            Execute("DROP TRIGGER dbo.qa_f61_rollback");
            Console.WriteLine("PASS rollback before COMMIT");

            // Lost acknowledgement after a real commit: the queue must stop,
            // retain the input, and never repeat this write or later queued input.
            var calls = 0; a = Baseline(); head = Rev();
            var queue = new ContractCellSaveQueue(edit =>
            {
                calls++; Saved(Save(edit.PositionId, edit.Field, edit.Input, head, a));
                throw new IOException("synthetic lost COMMIT acknowledgement");
            }, TimeSpan.Zero);
            var unknown = queue.Enqueue(new(id, "qty", "33")).GetAwaiter().GetResult();
            var later = queue.Enqueue(new(id, "qty", "34")).GetAwaiter().GetResult();
            Require(!unknown.Saved && unknown.UnknownCommit && !later.Saved && calls == 1 &&
                Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.positions WHERE id={id}") == 33, "Unknown COMMIT must not replay");
            using (var reopen = SqlServerDatabase.Open(cs))
                Require(SqlServerDatabase.Revision(reopen) == Rev(), "Fresh connection receipt readback");
            Console.WriteLine("PASS lost acknowledgement after actual COMMIT / queue stop / fresh readback");
            // Actual user scenario: a colleague edits a completely different
            // estimate (even on the same object) while the KS editor remains open.
            var ksDoc = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
                new("main", "Independent KS", "10.12.2026", "Independent KS", null, null), Rev()));
            var foreignDoc = Create("Foreign estimate for KS check");
            var ksSystem = SqlServerDatabase.AddSection(cs, ksDoc, "KS rows", false, null, Rev()).SystemId!.Value;
            var foreignSystem = SqlServerDatabase.AddSection(cs, foreignDoc, "Foreign rows", false, null, Rev()).SystemId!.Value;
            var ksPos = SqlServerDatabase.AddPosition(cs, ksDoc, ksSystem, null, null, Rev()).PositionId!.Value;
            var foreignPos = SqlServerDatabase.AddPosition(cs, foreignDoc, foreignSystem, null, null, Rev()).PositionId!.Value;
            Saved(Save(ksPos, "qty", "10", Rev(), contract: ksDoc));
            Saved(Save(ksPos, "price", "100", Rev(), contract: ksDoc));
            var actId = SqlServerActs.Create(cs, ksDoc, Rev());
            var ksBase = Baseline(ksDoc); head = Rev();
            Saved(Save(foreignPos, "qty", "7", head, contract: foreignDoc));
            Refused(SqlServerActs.SetQtyWithFormula(cs, actId, ksPos, 3m, "", head, expectedContractId: ksDoc),
                "legacy KS global revision");
            var ksSaved = SqlServerActs.SetQtyWithFormula(cs, actId, ksPos, 3m, "", head,
                expectedContractId: ksDoc, documentBaseline: ksBase);
            Saved(ksSaved);
            Require(ksSaved.CellBaseline is not null && Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.act_lines WHERE act_id={actId} AND position_id={ksPos}") == 3,
                "KS quantity must survive independent estimate edit");
            head = ksSaved.Revision;
            Saved(Save(foreignPos, "qty", "8", head, contract: foreignDoc));
            var batchKs = SqlServerActs.SetQuantitiesBatch(cs, actId, [(ksPos, 4m)], head,
                ksDoc, ksSaved.CellBaseline);
            Saved(batchKs);
            Require(Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.act_lines WHERE act_id={actId} AND position_id={ksPos}") == 4,
                "KS FIFO/batch must preserve independent estimate");
            head = batchKs.Revision;
            Saved(Save(ksPos, "qty", "5", head, contract: ksDoc));
            Refused(SqlServerActs.SetQtyWithFormula(cs, actId, ksPos, 6m, "", head,
                expectedContractId: ksDoc, documentBaseline: batchKs.CellBaseline), "local KS quantity dependency");
            Require(Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.act_lines WHERE act_id={actId} AND position_id={ksPos}") == 4,
                "Local KS conflict must not alter act line");
            Console.WriteLine("PASS KS quantities and batch across independent estimates / local dependency guard");

            // New owned act with >250 rows tests two DML batches, identity
            // preservation, inserts/deletes and a late rejected overrun.
            var batchDoc = checked((int)SqlServerWorkspace.CreateEmptyContract(cs, obj,
                new("main", "S1 KS batch", "10.12.2026", "S1 KS batch", null, null), Rev()));
            var batchSystem = SqlServerDatabase.AddSection(cs, batchDoc, "S1 KS", false, null, Rev()).SystemId!.Value;
            Execute($"""
                ;WITH n AS(SELECT TOP(257) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) i
                    FROM sys.all_objects a CROSS JOIN sys.all_objects b)
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                SELECT {batchSystem},N'S1 KS row',10,100,2,i FROM n;
                UPDATE dbo.contracts SET smr_mode=N'pos' WHERE id={batchDoc};
                """);
            List<long> BatchIds()
            {
                using var conn = SqlServerDatabase.Open(cs);
                using var cmd = new SqlCommand($"SELECT id FROM dbo.positions WHERE system_id={batchSystem} ORDER BY [order],id", conn);
                using var reader = cmd.ExecuteReader();
                var result = new List<long>();
                while (reader.Read()) result.Add(SqlInteger.ReadInt64(reader, 0));
                return result;
            }
            var batchIds = BatchIds();
            Require(batchIds.Count == 257, "S1 KS batch fixture");
            var batchAct = SqlServerActs.Create(cs, batchDoc, Rev());
            Saved(SqlServerActs.SetQuantitiesBatch(cs, batchAct, batchIds.Take(256).Select(id => (id, 3m)).ToArray(), Rev(), batchDoc));
            var retainedLine = Scalar($"SELECT id FROM dbo.act_lines WHERE act_id={batchAct} AND position_id={batchIds[1]}");
            var batchRevision = Rev();
            var invalid = batchIds.Select((id, i) => (id, i == 256 ? 11m : 4m)).ToArray();
            Refused(SqlServerActs.SetQuantitiesBatch(cs, batchAct, invalid, batchRevision, batchDoc), "S1 KS late overrun");
            Require(Rev() == batchRevision && Scalar($"SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE act_id={batchAct} AND qty=3") == 256,
                "S1 KS rejected batch changed rows/revision");
            Saved(SqlServerActs.SetQuantitiesBatch(cs, batchAct,
                batchIds.Select((id, i) => (id, i == 0 ? 0m : 4m)).ToArray(), Rev(), batchDoc));
            Require(Scalar($"SELECT COUNT_BIG(*) FROM dbo.act_lines WHERE act_id={batchAct} AND qty=4 AND price=100 AND work_price=2") == 256 &&
                Scalar($"SELECT id FROM dbo.act_lines WHERE act_id={batchAct} AND position_id={batchIds[1]}") == retainedLine &&
                Scalar($"SELECT CONVERT(bigint,smr_amount) FROM dbo.acts WHERE id={batchAct}") == 2048,
                "S1 KS batch mixed insert/delete/update, IDs and positional SMR");
            // A stored dependency forces the original formula path. Its
            // dependent quantity must follow the direct edit, not stay stale.
            Saved(SqlServerActs.SetQtyWithFormula(cs, batchAct, batchIds[2], 4m, $"=@{batchIds[1]}", Rev(), expectedContractId: batchDoc));
            Saved(SqlServerActs.SetQuantitiesBatch(cs, batchAct, [(batchIds[1], 5m), (batchIds[3], 6m)], Rev(), batchDoc));
            Require(Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.act_lines WHERE act_id={batchAct} AND position_id={batchIds[2]}") == 5,
                "S1 KS formula fallback did not recalculate dependent row");

            // Mixed edits in a single materials session must use their own
            // confirmed state, even as the independent KS document is saved.
            var materialsBase = Baseline(foreignDoc); head = Rev();
            Saved(Save(ksPos, "price", "101", head, contract: ksDoc));
            var supplier = SqlServerCostOperations.SetSupplierBatch(cs, foreignDoc, [foreignPos],
                "Synthetic supplier F61", head, includeComponents: true, documentBaseline: materialsBase);
            var supplierGoodsReceipt = supplier.WriteReceipt!;
            Saved(supplierGoodsReceipt);
            Require(supplierGoodsReceipt.CellBaseline?.MatchesDocument(Baseline(foreignDoc)) == true,
                "Supplier receipt must acknowledge actual own state");
            Saved(Save(ksPos, "price", "102", supplierGoodsReceipt.Revision, contract: ksDoc));
            var purchase = SqlServerCostSummary.SaveSummaryCells(cs, foreignDoc, [(foreignPos, "77")],
                "purchase_price", supplierGoodsReceipt.Revision, purchaseBaseline: supplierGoodsReceipt.CellBaseline);
            Saved(purchase);
            Require(purchase.CellBaseline?.MatchesDocument(Baseline(foreignDoc)) == true,
                "Own purchase must preserve exact confirmed snapshot");
            var fact = SqlServerProcurement.SetProc(cs, foreignDoc, [foreignPos], null, null, null, null, 80m,
                null, null, null, null, purchase.Revision, documentBaseline: purchase.CellBaseline);
            Saved(fact);
            var note = SqlServerCostOperations.SetCostFormatting(cs, foreignDoc, [foreignPos], "cost_note",
                "F61 checked", fact.Revision, fact.CellBaseline).WriteReceipt!;
            Saved(note);
            Require(note.CommittedDocumentBaseline?.MatchesDocument(Baseline(foreignDoc)) == true,
                "Confirmed material readback evidence");
            var special = SqlServerDatabase.SaveSpecialCell(cs, foreignPos, "area_manual", "2",
                note.Revision, foreignDoc, note.CellBaseline);
            Saved(special);
            Saved(Save(foreignPos, "qty", "9", special.Revision, special.CellBaseline, foreignDoc));
            Require(Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.positions WHERE id={foreignPos}") == 9 &&
                Scalar($"SELECT CONVERT(bigint,purchase_price) FROM dbo.positions WHERE id={foreignPos}") == 77 &&
                Scalar($"SELECT CONVERT(bigint,cost_price) FROM dbo.procurement WHERE position_id={foreignPos}") == 80,
                "Mixed own and independent document writes lost a value");
            Console.WriteLine("PASS mixed materials and special cells / own receipts / independent document");
            // Summary markup, transfer and totals must retain the transaction's
            // confirmed document snapshot, without depending on a foreign revision.
            var financialBase = Baseline(foreignDoc); head = Rev();
            Saved(Save(ksPos, "price", "103", head, contract: ksDoc));
            var work = SqlServerCostSummary.SaveSummaryCells(cs, foreignDoc, [(foreignPos, "20")],
                "work_cost", head, documentBaseline: financialBase);
            Saved(work);
            Saved(Save(ksPos, "price", "104", work.Revision, contract: ksDoc));
            var markup = SqlServerCostSummary.ApplySmrMarkupWithRevision(cs, foreignDoc, [foreignPos],
                50m, work.Revision, work.CellBaseline).WriteReceipt!;
            Saved(markup);
            Require(Scalar($"SELECT CONVERT(bigint,work_sell) FROM dbo.positions WHERE id={foreignPos}") == 30,
                "Markup must preserve intended result");
            Saved(Save(ksPos, "price", "105", markup.Revision, contract: ksDoc));
            var transfer = SqlServerCostSummary.TransferSmrToSystemsWithOutcome(cs, foreignDoc,
                markup.Revision, markup.CellBaseline);
            Require(transfer.Changed, "Independent document must not block transfer");
            var transferReceipt = transfer.WriteReceipt!;
            Saved(transferReceipt);
            var repeat = SqlServerCostSummary.TransferSmrToSystemsWithOutcome(cs, foreignDoc,
                transferReceipt.Revision, transferReceipt.CellBaseline);
            Require(!repeat.Changed && repeat.Revision == transferReceipt.Revision, "Transfer no-op must not bump revision");
            var last = repeat.WriteReceipt!;
            Saved(last);
            var summaryTransport = SqlServerCostSummary.SaveSummaryCell(cs, foreignDoc, 0,
                "transport_cost", "111", last.Revision, last.CellBaseline);
            Saved(summaryTransport);
            last = summaryTransport;
            for (var i = 1; i <= 100; i++)
            {
                if (i % 10 == 0) Saved(Save(ksPos, "price", (200 + i).ToString(), last.Revision, contract: ksDoc));
                var field = i % 2 == 0 ? "transport_amount" : "pnr_cost";
                last = SqlServerCostTotals.SaveTotalsField(cs, foreignDoc, field, i,
                    last.Revision, last.CellBaseline);
                Saved(last);
                Require(last.CellBaseline is not null, "Sequential totals receipt is missing");
            }
            Require(last.CommittedDocumentBaseline?.MatchesDocument(Baseline(foreignDoc)) == true &&
                Scalar($"SELECT CONVERT(bigint,transport_amount) FROM dbo.contracts WHERE id={foreignDoc}") == 100 &&
                Scalar($"SELECT CONVERT(bigint,pnr_cost) FROM dbo.contracts WHERE id={foreignDoc}") == 99 &&
                Scalar($"SELECT CONVERT(bigint,transport_cost) FROM dbo.contracts WHERE id={foreignDoc}") == 111,
                "Sequential financial writes must preserve own and independent values");
            Saved(SqlServerCostTotals.SaveTotalsField(cs, foreignDoc, "transport_amount", 120m, Rev()));
            Refused(SqlServerCostTotals.SaveTotalsField(cs, foreignDoc, "transport_amount", 130m,
                last.Revision, last.CellBaseline), "real local totals conflict");
            Require(Scalar($"SELECT CONVERT(bigint,transport_amount) FROM dbo.contracts WHERE id={foreignDoc}") == 120,
                "Real conflict must preserve colleague's amount");
            Console.WriteLine("PASS summary/transfer/no-op/100 sequential totals writes with independent estimate and local conflict");
            // Procurement starts with the published buy rows, not a freshly
            // invented revision after another user changes the database.
            var buy = SqlServerProcurement.ReadBuySnapshotIfChanged(cs, foreignDoc, "", null,
                captureWriteBaseline: true)!;
            Require(buy.CanWrite && buy.WriteBaseline is not null, "Writable procurement snapshot lacks baseline");
            Saved(Save(ksPos, "price", "401", buy.Revision, contract: ksDoc));
            var request = ProcurementRequestPlanner.ReadReport(cs, foreignDoc,
                ProcurementRequestPlanner.ReportKind.Supplier, buy.Revision,
                documentBaseline: buy.WriteBaseline);
            Require(request.Rows.Any(row => row.PositionId == foreignPos), "Unrelated revision blocked request report");
            var supplierEdit = SqlServerProcurement.InlineChange.Create(foreignPos,
                "supplier", "F61 procurement supplier", null, null, "");
            var buyLast = SqlServerProcurement.SaveInlineChange(cs, foreignDoc, supplierEdit,
                buy.Revision, buy.WriteBaseline);
            Saved(buyLast);
            for (var n = 1; n <= 20; n++)
            {
                if (n % 5 == 0) Saved(Save(ksPos, "price", (410+n).ToString(), buyLast.Revision, contract: ksDoc));
                var change = SqlServerProcurement.InlineChange.Create(foreignPos,
                    "cost_price", n.ToString(), n, null, "");
                buyLast = SqlServerProcurement.SaveInlineChange(cs, foreignDoc, change,
                    buyLast.Revision, buyLast.CellBaseline);
                Saved(buyLast);
                Require(buyLast.CellBaseline is not null, "Procurement FIFO lost its receipt");
            }
            var ordered = SqlServerProcurement.SetProc(cs, foreignDoc, [foreignPos], null, "ordered",
                "F61 order", null, null, null, null, null, null, buyLast.Revision,
                documentBaseline: buyLast.CellBaseline);
            Saved(ordered);
            Require(ordered.CommittedDocumentBaseline?.MatchesDocument(Baseline(foreignDoc)) == true &&
                Scalar($"SELECT CONVERT(bigint,cost_price) FROM dbo.procurement WHERE position_id={foreignPos}") == 20,
                "Procurement actual price or confirmed baseline mismatch");
            var external = SqlServerProcurement.SetProc(cs, foreignDoc, [foreignPos], null, null,
                null, null, 25m, null, null, null, null, Rev());
            Saved(external);
            Refused(SqlServerProcurement.SaveInlineChange(cs, foreignDoc,
                SqlServerProcurement.InlineChange.Create(foreignPos, "cost_price", "30", 30m, null, "ordered"),
                ordered.Revision, ordered.CellBaseline), "real procurement conflict");
            Require(Scalar($"SELECT CONVERT(bigint,cost_price) FROM dbo.procurement WHERE position_id={foreignPos}") == 25,
                "Procurement conflict must preserve colleague's price");
            Console.WriteLine("PASS procurement report / inline FIFO / bulk order / independent document / local conflict");
            // Receipts, corrections and fixed issues must not conflict with
            // unrelated estimate changes, nor replay an already applied batch.
            var movementBase = Baseline(ksDoc); head = Rev();
            Saved(Save(foreignPos, "price", "501", head, contract: foreignDoc));
            var receiptRows = new[] { new SqlServerProcurement.MovementInput(ksPos, 3m) };
            var received = SqlServerProcurement.AddMovements(cs, ksDoc, receiptRows, "in",
                DateTime.Today, "F61 receipt", "", head, movementBase);
            Saved(received);
            Refused(SqlServerProcurement.AddMovements(cs, ksDoc, receiptRows, "in",
                DateTime.Today, "F61 receipt", "", head, movementBase), "stale movement replay");
            var inbound = SqlServerProcurement.MovementsForPosition(cs, ksDoc, ksPos)
                .Single(row => row.Kind == "in");
            Saved(Save(foreignPos, "price", "502", received.Revision, contract: foreignDoc));
            var corrected = SqlServerProcurement.EditMovement(cs, ksDoc, ksPos, inbound.Id,
                4m, DateTime.Today, "F61 corrected", "", received.Revision, received.CellBaseline);
            Saved(corrected);
            Saved(Save(foreignPos, "price", "503", corrected.Revision, contract: foreignDoc));
            var issueRows = new[] { new SqlServerProcurement.MovementInput(ksPos, 2m) };
            var issue = SqlServerProcurement.IssueViaListBatch(cs, ksDoc, issueRows,
                DateTime.Today, "F61 recipient", false, corrected.Revision, corrected.CellBaseline);
            Saved(issue.Receipt);
            var duplicateRejected = false;
            try
            {
                _ = SqlServerProcurement.IssueViaListBatch(cs, ksDoc, issueRows,
                    DateTime.Today, "F61 recipient", false, corrected.Revision, corrected.CellBaseline);
            }
            catch (DBConcurrencyException) { duplicateRejected = true; }
            Require(duplicateRejected, "Stale fixed issue replay must reject");
            var linked = SqlServerProcurement.MovementsForPosition(cs, ksDoc, ksPos)
                .Single(row => row.ShipmentId == issue.ShipmentId);
            Require(linked.Qty == 2m, "Issue must not be duplicated");
            Refused(SqlServerProcurement.DeleteMovement(cs, ksDoc, ksPos, linked.Id,
                issue.Receipt.Revision, issue.Receipt.CellBaseline), "fixed movement protection");
            Saved(Save(foreignPos, "price", "504", issue.Receipt.Revision, contract: foreignDoc));
            var removed = SqlServerProcurement.DeleteMovement(cs, ksDoc, ksPos, inbound.Id,
                issue.Receipt.Revision, issue.Receipt.CellBaseline);
            Saved(removed);
            Require(removed.CommittedDocumentBaseline?.MatchesDocument(Baseline(ksDoc)) == true &&
                SqlServerProcurement.MovementsForPosition(cs, ksDoc, ksPos).Single().Id == linked.Id &&
                Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.shipment_lines WHERE shipment_id={issue.ShipmentId} AND position_id={ksPos}") == 2,
                "Movement correction/deletion must preserve fixed ledger");
            Console.WriteLine("PASS movement receipt/correction/issue/deletion / independent estimate / stale replay guard");
            // The full KP and all stages are the write scope, not the global
            // database revision or the selected stage alone.
            var stageFull = Create("F61 independent stage family");
            var stageSystem = SqlServerDatabase.AddSection(cs, stageFull, "Stage rows", false, null, Rev()).SystemId!.Value;
            var stageSource = SqlServerDatabase.AddPosition(cs, stageFull, stageSystem, null, null, Rev()).PositionId!.Value;
            Saved(Save(stageSource, "qty", "10", Rev(), contract: stageFull));
            Saved(Save(stageSource, "price", "100", Rev(), contract: stageFull));
            var stageA = SqlServerStages.CreateStage(cs, stageFull, Rev());
            var stageB = SqlServerStages.CreateStage(cs, stageFull, Rev());
            _ = SqlServerStages.CreateRest(cs, stageFull, Rev());
            var stageBase = Baseline(stageFull); head = Rev();
            Saved(Save(foreignPos, "price", "601", head, contract: foreignDoc));
            var stageFirst = SqlServerStages.SetStageQty(cs, stageA, stageSource, 3m, head,
                0m, 10m, "=1+2", stageBase);
            Saved(stageFirst);
            Require(stageFirst.CellBaseline?.MatchesDocument(Baseline(stageFull)) == true,
                "Stage receipt must cover its own allocation and remainder");
            Saved(Save(foreignPos, "price", "602", stageFirst.Revision, contract: foreignDoc));
            var stageNext = SqlServerStages.SetStageQty(cs, stageA, stageSource, 4m,
                stageFirst.Revision, 3m, 7m, "=2+2", stageFirst.CellBaseline);
            Saved(stageNext);
            Saved(Save(foreignPos, "price", "603", stageNext.Revision, contract: foreignDoc));
            var stageBatch = SqlServerStages.ChangeSelectedStageRows(cs, stageFull, stageB,
                [stageSource], true, stageNext.Revision, stageNext.CellBaseline);
            Saved(stageBatch.Result);
            Require(stageBatch.Rows == 1, "Selected stage remainder was not transferred");
            Require(Scalar($"SELECT CONVERT(bigint,SUM(p.qty)) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id IN ({stageA},{stageB}) AND p.stage_src={stageSource}") == 10,
                "Stage allocations must total source quantity");
            Saved(SqlServerStages.SetStageQty(cs, stageB, stageSource, 5m, Rev()));
            Refused(SqlServerStages.ClearStage(cs, stageFull, stageB,
                stageBatch.Result.Revision, stageBatch.Result.CellBaseline), "real stage family conflict");
            Require(Scalar($"SELECT CONVERT(bigint,p.qty) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={stageB} AND p.stage_src={stageSource}") == 5,
                "Stage conflict must preserve colleague's allocation");
            stageBase = Baseline(stageFull); head = Rev();
            Saved(Save(foreignPos, "price", "604", head, contract: foreignDoc));
            var stageClear = SqlServerStages.ClearStage(cs, stageFull, stageB, head, stageBase);
            Saved(stageClear);
            Saved(Save(foreignPos, "price", "605", stageClear.Revision, contract: foreignDoc));
            var stageFill = SqlServerStages.PutRest(cs, stageFull, stageA,
                stageClear.Revision, stageClear.CellBaseline);
            Saved(stageFill.Result);
            Require(stageFill.Result.CommittedDocumentBaseline?.MatchesDocument(Baseline(stageFull)) == true &&
                Scalar($"SELECT CONVERT(bigint,p.qty) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id={stageA} AND p.stage_src={stageSource}") == 10 &&
                Scalar($"SELECT CONVERT(bigint,qty) FROM dbo.positions WHERE id={stageSource}") == 10,
                "Full KP quantities and confirmed allocation must remain intact");
            var lifecycleBase = stageFill.Result.CellBaseline!;
            Saved(Save(foreignPos, "price", "606", stageFill.Result.Revision, contract: foreignDoc));
            var stageC = SqlServerStages.CreateStage(cs, stageFull, stageFill.Result.Revision, lifecycleBase);
            lifecycleBase = Baseline(stageFull); head = Rev();
            Saved(Save(foreignPos, "price", "607", head, contract: foreignDoc));
            SqlServerStages.RenameStage(cs, stageFull, stageC, "F61 renamed", head, lifecycleBase);
            Require(SqlServerStages.ReadStageMoney(cs, stageC).Name.Contains("F61 renamed"), "Stage rename was lost");
            lifecycleBase = Baseline(stageFull); head = Rev();
            Saved(Save(foreignPos, "price", "608", head, contract: foreignDoc));
            SqlServerStages.DeleteStage(cs, stageC, head, stageFull, lifecycleBase);
            Require(Scalar($"SELECT COUNT(*) FROM dbo.contracts WHERE id={stageC}") == 0, "Stage deletion was blocked by unrelated write");
            lifecycleBase = Baseline(stageFull); head = Rev();
            Saved(Save(foreignPos, "price", "609", head, contract: foreignDoc));
            using (var financeRead = SqlServerDatabase.Open(cs))
            {
                var stageReadHead = SqlServerStages.CheckStageReadRevision(financeRead, stageFull, head, lifecycleBase);
                Require(stageReadHead == Rev(), "Stage finance read did not accept independent revision");
            }
            SqlServerStages.SaveStageMoney(cs, stageFull, stageA, 10m, 20m, 1234m, head, lifecycleBase);
            Require(SqlServerStages.ReadStageMoney(cs, stageA).ContractTarget == 1234m,
                "Stage contract target did not persist");
            Console.WriteLine("PASS stage lifecycle / financial properties across independent estimate");
            Console.WriteLine("PASS stage FIFO / selected and whole remainder / local stage family conflict / independent estimate");
            // Lifecycle commands on a KS source must survive another estimate
            // changing the global revision, but never a changed local act/group.
            var createScope = SqlServerKsContractScope.ReadOverview(cs, ksDoc);
            var createBase = Baseline(ksDoc); head = Rev();
            Saved(Save(foreignPos, "price", "701", head, contract: foreignDoc));
            var newAct = SqlServerActs.Create(cs, ksDoc, head,
                documentBaseline: createBase, originalScope: createScope);
            Require(Scalar($"SELECT COUNT(*) FROM dbo.acts WHERE id={newAct} AND contract_id={ksDoc}") == 1,
                "KS create after independent estimate");
            var signBase = Baseline(ksDoc); head = Rev();
            Saved(Save(foreignPos, "price", "702", head, contract: foreignDoc));
            var signedAct = SqlServerActs.ToggleSigned(cs, newAct, true, head, ksDoc, signBase);
            Saved(signedAct);
            Require(Scalar($"SELECT CONVERT(bigint,signed) FROM dbo.acts WHERE id={newAct}") == 1,
                "Signing must survive another estimate");
            var signedScope = SqlServerKsContractScope.ReadOverview(cs, ksDoc);
            Refused(SqlServerActs.Delete(cs, newAct, signedAct.Revision, ksDoc, true,
                signedAct.CellBaseline, signedScope), "signed act deletion");
            Saved(Save(foreignPos, "price", "703", signedAct.Revision, contract: foreignDoc));
            var unsignedAct = SqlServerActs.ToggleSigned(cs, newAct, false,
                signedAct.Revision, ksDoc, signedAct.CellBaseline);
            Saved(unsignedAct);
            Refused(SqlServerActs.Delete(cs, newAct, unsignedAct.Revision, ksDoc, true,
                unsignedAct.CellBaseline, signedScope), "stale agreement scope on delete");
            var deleteScope = SqlServerKsContractScope.ReadOverview(cs, ksDoc);
            Saved(Save(foreignPos, "price", "704", unsignedAct.Revision, contract: foreignDoc));
            Saved(SqlServerActs.Delete(cs, newAct, unsignedAct.Revision, ksDoc, true,
                unsignedAct.CellBaseline, deleteScope));
            Require(Scalar($"SELECT COUNT(*) FROM dbo.acts WHERE id={newAct}") == 0,
                "Act deletion must survive another estimate");
            Console.WriteLine("PASS KS2 creation/sign/unsign/deletion / independent estimate / stale agreement guard");
            // Undo history must keep more than one own edit even when another
            // estimate changes before each write/readback and after Ctrl+Z.
            var undoDoc = Create("F61 undo chain");
            var undoSystem = SqlServerDatabase.AddSection(cs, undoDoc, "Undo rows", false, null, Rev()).SystemId!.Value;
            var undoRow = SqlServerDatabase.AddPosition(cs, undoDoc, undoSystem, null, null, Rev()).PositionId!.Value;
            Saved(Save(undoRow, "qty", "2", Rev(), contract: undoDoc));
            Saved(Save(undoRow, "price", "10", Rev(), contract: undoDoc));
            var undoBase = Baseline(undoDoc);
            var undoManager = new UndoManager(_ => SqlServerUndo.ReadConsistent(cs, undoDoc),
                (cid, target, expected, undoing) => SqlServerUndo.Apply(cs, cid, target, expected, undoing));
            undoManager.Checkpoint(undoDoc);
            head = Rev();
            Saved(Save(otherId, "price", "801", head, contract: other));
            var undoFirst = Save(undoRow, "qty", "3", head, undoBase, undoDoc);
            Saved(undoFirst);
            undoManager.RecordChange(undoDoc, undoFirst.CellBefore!, undoFirst.CellAfter!);
            Saved(Save(otherId, "price", "802", undoFirst.Revision, contract: other));
            Require(undoManager.ReconcilePublishedDocument(undoDoc, Baseline(undoDoc)), "Foreign readback cleared Undo");
            var undoSecond = Save(undoRow, "price", "20", undoFirst.Revision, undoFirst.CellBaseline, undoDoc);
            Saved(undoSecond);
            undoManager.RecordChange(undoDoc, undoSecond.CellBefore!, undoSecond.CellAfter!);
            Saved(Save(otherId, "price", "803", undoSecond.Revision, contract: other));
            Require(undoManager.ReconcilePublishedDocument(undoDoc, Baseline(undoDoc)), "Second foreign readback cleared Undo");
            Require(undoManager.DoUndo(undoDoc, out var firstUndoRev) == UndoManager.ApplyStatus.Applied, "Undo second step");
            Require(Scalar($"SELECT CONVERT(bigint,qty*price) FROM dbo.positions WHERE id={undoRow}") == 30, "Undo price");
            Saved(Save(otherId, "price", "804", firstUndoRev!, contract: other));
            Require(undoManager.ReconcilePublishedDocument(undoDoc, Baseline(undoDoc)), "Foreign revision cleared Redo");
            Require(undoManager.DoUndo(undoDoc) == UndoManager.ApplyStatus.Applied, "Undo first step");
            Require(Scalar($"SELECT CONVERT(bigint,qty*price) FROM dbo.positions WHERE id={undoRow}") == 20, "Undo quantity");
            Require(undoManager.DoRedo(undoDoc) == UndoManager.ApplyStatus.Applied, "Redo first step");
            Require(undoManager.DoRedo(undoDoc) == UndoManager.ApplyStatus.Applied, "Redo second step");
            Require(Scalar($"SELECT CONVERT(bigint,qty*price) FROM dbo.positions WHERE id={undoRow}") == 60 &&
                Scalar($"SELECT CONVERT(bigint,price) FROM dbo.positions WHERE id={otherId}") == 804,
                "Undo/Redo changed the independent estimate");
            Saved(Save(undoRow, "price", "25", Rev(), contract: undoDoc));
            Require(!undoManager.ReconcilePublishedDocument(undoDoc, Baseline(undoDoc)) &&
                undoManager.DoUndo(undoDoc) == UndoManager.ApplyStatus.Nothing &&
                Scalar($"SELECT CONVERT(bigint,price) FROM dbo.positions WHERE id={undoRow}") == 25,
                "Undo must not roll back a colleague's local document change");
            Console.WriteLine("PASS multi-step Undo/Redo / independent revision / local history invalidation");
            // Actual editor route: undo just our own cell, including its
            // formula, after a second connection writes the same document.
            var localUndo = new UndoManager(_ => SqlServerUndo.ReadConsistent(cs, undoDoc),
                (cid, target, expected, undoing) => SqlServerUndo.Apply(cs, cid, target, expected, undoing),
                (cid, target, expected, undoing) => SqlServerUndo.ApplyLocal(cs, cid, target, expected, undoing));
            localUndo.Checkpoint(undoDoc);
            var localQty = Save(undoRow, "qty", "=2+2", Rev(), Baseline(undoDoc), undoDoc);
            Saved(localQty);
            localUndo.RecordChange(undoDoc, localQty.CellBefore!, localQty.CellAfter!);
            Saved(Save(undoRow, "price", "=35*2", Rev(), contract: undoDoc));
            localUndo.ReconcilePublishedDocument(undoDoc, Baseline(undoDoc));
            Require(localUndo.CanUndo(undoDoc), "Same document colleague edit must retain local delta");
            Require(localUndo.DoUndo(undoDoc) == UndoManager.ApplyStatus.Applied, "Selective quantity Undo");
            Require(Scalar($"SELECT CONVERT(bigint,qty*price) FROM dbo.positions WHERE id={undoRow}") == 210,
                "Undo must preserve colleague's price");
            Execute($"IF NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id={undoRow} AND JSON_VALUE(formulas,'$.price')=N'=35*2' AND JSON_VALUE(formulas,'$.qty') IS NULL) THROW 51000,'Undo lost colleague formula',1");
            Saved(Save(undoRow, "price", "=40*2", Rev(), contract: undoDoc));
            localUndo.ReconcilePublishedDocument(undoDoc, Baseline(undoDoc));
            Require(localUndo.DoRedo(undoDoc) == UndoManager.ApplyStatus.Applied, "Selective quantity Redo");
            Require(Scalar($"SELECT CONVERT(bigint,qty*price) FROM dbo.positions WHERE id={undoRow}") == 320,
                "Redo must preserve newer colleague price");
            Execute($"IF NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id={undoRow} AND JSON_VALUE(formulas,'$.qty')=N'=2+2' AND JSON_VALUE(formulas,'$.price')=N'=40*2') THROW 51000,'Redo lost formula',1");
            var localNote = Save(undoRow, "note", "my note", Rev(), Baseline(undoDoc), undoDoc);
            Saved(localNote);
            localUndo.RecordChange(undoDoc, localNote.CellBefore!, localNote.CellAfter!);
            Saved(Save(undoRow, "note", "colleague note", Rev(), contract: undoDoc));
            localUndo.ReconcilePublishedDocument(undoDoc, Baseline(undoDoc));
            Require(localUndo.DoUndo(undoDoc) == UndoManager.ApplyStatus.Moved &&
                localUndo.CanUndo(undoDoc), "Same cell conflict must reject only that action");
            Require(localUndo.DoUndo(undoDoc) == UndoManager.ApplyStatus.Applied, "Older independent action must still undo");
            Require(Scalar($"SELECT CONVERT(bigint,qty*price) FROM dbo.positions WHERE id={undoRow}")==240,
                "Older action changed colleague price");
            Execute($"IF NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id={undoRow} AND note=N'colleague note' AND JSON_VALUE(formulas,'$.price')=N'=40*2') THROW 51000,'Colleague value lost',1");
            Console.WriteLine("PASS selective local Undo/Redo / same estimate / formulas / same cell conflict / older action");
            // Own financial article can be undone after another article or
            // position price changes in the very same document.
            var financeUndoDoc = Create("F61 own financial undo");
            var financeUndo = new UndoManager(_ => SqlServerUndo.ReadConsistent(cs, financeUndoDoc),
                (cid, target, expected, undoing) => SqlServerUndo.Apply(cs, cid, target, expected, undoing),
                (cid, target, expected, undoing) => SqlServerUndo.ApplyLocal(cs, cid, target, expected, undoing));
            Saved(SqlServerCostTotals.SaveTotalsField(cs, financeUndoDoc, "transport_cost", 100m, Rev()));
            var ownExpense = SqlServerCostTotals.SaveTotalsField(cs, financeUndoDoc, "transport_cost",
                200m, Rev(), Baseline(financeUndoDoc));
            Saved(ownExpense);
            financeUndo.RecordChange(financeUndoDoc, ownExpense.CellBefore!, ownExpense.CellAfter!);
            Saved(SqlServerCostTotals.SaveTotalsField(cs, financeUndoDoc, "pnr_cost", 777m, Rev()));
            financeUndo.ReconcilePublishedDocument(financeUndoDoc, Baseline(financeUndoDoc));
            Require(financeUndo.DoUndo(financeUndoDoc) == UndoManager.ApplyStatus.Applied, "Undo own transport");
            Require(Scalar($"SELECT CONVERT(bigint,transport_cost) FROM dbo.contracts WHERE id={financeUndoDoc}") == 100 &&
                Scalar($"SELECT CONVERT(bigint,pnr_cost) FROM dbo.contracts WHERE id={financeUndoDoc}") == 777,
                "Undo must preserve colleague's PNR");
            Saved(SqlServerCostTotals.SaveTotalsField(cs, financeUndoDoc, "pnr_cost", 888m, Rev()));
            financeUndo.ReconcilePublishedDocument(financeUndoDoc, Baseline(financeUndoDoc));
            Require(financeUndo.DoRedo(financeUndoDoc) == UndoManager.ApplyStatus.Applied, "Redo own transport");
            Require(Scalar($"SELECT CONVERT(bigint,transport_cost) FROM dbo.contracts WHERE id={financeUndoDoc}") == 200 &&
                Scalar($"SELECT CONVERT(bigint,pnr_cost) FROM dbo.contracts WHERE id={financeUndoDoc}") == 888,
                "Redo must preserve newer PNR");
            Saved(SqlServerCostTotals.SaveTotalsField(cs, financeUndoDoc, "transport_cost", 300m, Rev()));
            Require(financeUndo.DoUndo(financeUndoDoc) == UndoManager.ApplyStatus.Moved &&
                Scalar($"SELECT CONVERT(bigint,transport_cost) FROM dbo.contracts WHERE id={financeUndoDoc}") == 300,
                "Undo same article conflict must preserve colleague's expense");
            Console.WriteLine("PASS selective totals Undo/Redo / independent expense / same article conflict");

            // Cost-only edits have their own transactional receipts. Undoing
            // the owner's work cost or color must not restore a stale price.
            var costUndo = new UndoManager(_ => SqlServerUndo.ReadConsistent(cs, undoDoc),
                (cid, target, expected, undoing) => SqlServerUndo.Apply(cs, cid, target, expected, undoing),
                (cid, target, expected, undoing) => SqlServerUndo.ApplyLocal(cs, cid, target, expected, undoing));
            Saved(SqlServerCostSummary.SaveSummaryCell(cs, undoDoc, undoRow, "work_cost", "", Rev()));
            Saved(SqlServerCostOperations.SetCostFormatting(cs, undoDoc, [undoRow],
                "cost_color", "", Rev(), Baseline(undoDoc)).WriteReceipt!);
            var ownWork = SqlServerCostSummary.SaveSummaryCell(cs, undoDoc, undoRow,
                "work_cost", "20", Rev(), Baseline(undoDoc));
            Saved(ownWork);
            costUndo.RecordChange(undoDoc, ownWork.CellBefore!, ownWork.CellAfter!);
            var ownColor = SqlServerCostOperations.SetCostFormatting(cs, undoDoc, [undoRow],
                "cost_color", "#112233", Rev(), Baseline(undoDoc)).WriteReceipt!;
            Saved(ownColor);
            costUndo.RecordChange(undoDoc, ownColor.CellBefore!, ownColor.CellAfter!);
            Saved(SqlServerCostSummary.SaveSummaryCell(cs, undoDoc, undoRow, "work_sell", "30", Rev()));
            Saved(Save(undoRow, "price", "=45*2", Rev(), contract: undoDoc));
            costUndo.ReconcilePublishedDocument(undoDoc, Baseline(undoDoc));
            Require(costUndo.DoUndo(undoDoc) == UndoManager.ApplyStatus.Applied &&
                costUndo.DoUndo(undoDoc) == UndoManager.ApplyStatus.Applied, "Selective cost Undo");
            Execute($"IF NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id={undoRow} AND work_cost IS NULL AND ISNULL(cost_color,N'')=N'' AND work_sell=30 AND price=90 AND JSON_VALUE(formulas,'$.price')=N'=45*2') THROW 51000,'Cost Undo lost colleague cells',1");
            Require(costUndo.DoRedo(undoDoc) == UndoManager.ApplyStatus.Applied &&
                costUndo.DoRedo(undoDoc) == UndoManager.ApplyStatus.Applied, "Selective cost Redo");
            Execute($"IF NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id={undoRow} AND work_cost=20 AND cost_color=N'#112233' AND work_sell=30 AND price=90) THROW 51000,'Cost Redo lost colleague cells',1");
            Saved(SqlServerCostOperations.SetCostFormatting(cs, undoDoc, [undoRow],
                "cost_color", "#445566", Rev(), Baseline(undoDoc)).WriteReceipt!);
            Require(costUndo.DoUndo(undoDoc) == UndoManager.ApplyStatus.Moved &&
                costUndo.DoUndo(undoDoc) == UndoManager.ApplyStatus.Applied,
                "Conflicting color must reject just that action");
            Execute($"IF NOT EXISTS(SELECT 1 FROM dbo.positions WHERE id={undoRow} AND cost_color=N'#445566' AND work_cost IS NULL AND work_sell=30 AND price=90) THROW 51000,'Cost conflict lost colleague cells',1");
            Console.WriteLine("PASS selective cost Undo/Redo / own work cost and color / colleague sale and price");

            // Existing procurement row: supplier and cost are one dependency
            // group. Other local fields and colleague estimate price survive.
            var buyUndo = new UndoManager(_ => SqlServerUndo.ReadConsistent(cs, undoDoc),
                (cid, target, expected, undoing) => SqlServerUndo.Apply(cs, cid, target, expected, undoing),
                (cid, target, expected, undoing) => SqlServerUndo.ApplyLocal(cs, cid, target, expected, undoing));
            SqlServerDatabase.SaveResult BuyEdit(string? supplier = null, decimal? cost = null,
                string? memo = null, string? order = null, bool clear = false) =>
                SqlServerProcurement.SetProc(cs, undoDoc, [undoRow], supplier, null, order, null,
                    cost, null, null, memo, null, Rev(), clearCostPrice: clear,
                    documentBaseline: Baseline(undoDoc));
            Saved(BuyEdit(supplier: "F61 undo supplier A", clear: true));
            var supplierA = Scalar($"SELECT supplier_id FROM dbo.procurement WHERE position_id={undoRow}");
            var ownBuy = BuyEdit(supplier: "F61 undo supplier B", cost: 20m);
            Saved(ownBuy);
            var supplierB = Scalar($"SELECT supplier_id FROM dbo.procurement WHERE position_id={undoRow}");
            Require(supplierA != supplierB, "Distinct suppliers required");
            buyUndo.RecordChange(undoDoc, ownBuy.CellBefore!, ownBuy.CellAfter!);
            Saved(BuyEdit(memo: "colleague memo", order: "A-10"));
            Saved(Save(undoRow, "price", "=50*2", Rev(), contract: undoDoc));
            buyUndo.ReconcilePublishedDocument(undoDoc, Baseline(undoDoc));
            Require(buyUndo.DoUndo(undoDoc) == UndoManager.ApplyStatus.Applied, "Selective procurement Undo");
            Execute($"IF NOT EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id={undoRow} AND supplier_id={supplierA} AND cost_price IS NULL AND note=N'colleague memo' AND order_ref=N'A-10') THROW 51000,'Procurement Undo lost colleague fields',1");
            Require(buyUndo.DoRedo(undoDoc) == UndoManager.ApplyStatus.Applied, "Selective procurement Redo");
            Execute($"IF NOT EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id={undoRow} AND supplier_id={supplierB} AND cost_price=20 AND note=N'colleague memo' AND order_ref=N'A-10') THROW 51000,'Procurement Redo lost colleague fields',1");
            Require(Scalar($"SELECT CONVERT(bigint,price) FROM dbo.positions WHERE id={undoRow}") == 100,
                "Procurement undo changed colleague customer price");
            Saved(BuyEdit(cost: 99m));
            Require(buyUndo.DoUndo(undoDoc) == UndoManager.ApplyStatus.Moved &&
                Scalar($"SELECT CONVERT(bigint,cost_price) FROM dbo.procurement WHERE position_id={undoRow}") == 99,
                "Procurement dependency conflict overwrote colleague cost");
            Console.WriteLine("PASS selective procurement Undo/Redo / existing row / supplier-cost dependency / colleague fields");

            var moveDoc = Create("F61 own order undo");
            var moveSystem = SqlServerDatabase.AddSection(cs, moveDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var moveOtherSystem = SqlServerDatabase.AddSection(cs, moveDoc, "Other", false, null, Rev()).SystemId!.Value;
            var moveFirst = SqlServerDatabase.AddPosition(cs, moveDoc, moveSystem, null, null, Rev()).PositionId!.Value;
            var moveSecond = SqlServerDatabase.AddPosition(cs, moveDoc, moveSystem, moveFirst, null, Rev()).PositionId!.Value;
            var moveUndo = new UndoManager(_ => SqlServerUndo.ReadConsistent(cs, moveDoc),
                (cid, target, expected, undoing) => SqlServerUndo.Apply(cs, cid, target, expected, undoing),
                (cid, target, expected, undoing) => SqlServerUndo.ApplyLocal(cs, cid, target, expected, undoing));
            var moveBase = Baseline(moveDoc); head = Rev();
            Saved(Save(foreignPos, "price", "905", head, contract: foreignDoc));
            var ownMove = SqlServerDatabase.DragPositions(cs, moveDoc, [moveSecond], moveSystem, null, head, moveBase);
            Saved(ownMove);
            Require(ownMove.MergedConcurrentChanges && ownMove.CellBefore is not null && ownMove.CellAfter is not null,
                "Independent estimate must not invalidate move receipt");
            moveUndo.RecordChange(moveDoc, ownMove.CellBefore!, ownMove.CellAfter!);
            var ownSectionMove = SqlServerDatabase.DragSystem(cs, moveDoc, moveOtherSystem, null,
                ownMove.Revision, ownMove.CellBaseline);
            Saved(ownSectionMove);
            moveUndo.RecordChange(moveDoc, ownSectionMove.CellBefore!, ownSectionMove.CellAfter!);
            Saved(Save(moveFirst, "price", "700", Rev(), contract: moveDoc));
            moveUndo.ReconcilePublishedDocument(moveDoc, Baseline(moveDoc));
            Require(moveUndo.DoUndo(moveDoc) == UndoManager.ApplyStatus.Applied &&
                moveUndo.DoUndo(moveDoc) == UndoManager.ApplyStatus.Applied, "Selective section and row Undo");
            Require(Scalar($"SELECT TOP(1) id FROM dbo.positions WHERE system_id={moveSystem} ORDER BY [order],id") == moveFirst &&
                Scalar($"SELECT TOP(1) id FROM dbo.systems WHERE contract_id={moveDoc} ORDER BY [order],id") == moveSystem &&
                Scalar($"SELECT CONVERT(bigint,price) FROM dbo.positions WHERE id={moveFirst}") == 700,
                "Undo must restore only order");
            Require(moveUndo.DoRedo(moveDoc) == UndoManager.ApplyStatus.Applied &&
                moveUndo.DoRedo(moveDoc) == UndoManager.ApplyStatus.Applied, "Selective section and row Redo");
            Require(Scalar($"SELECT TOP(1) id FROM dbo.positions WHERE system_id={moveSystem} ORDER BY [order],id") == moveSecond &&
                Scalar($"SELECT TOP(1) id FROM dbo.systems WHERE contract_id={moveDoc} ORDER BY [order],id") == moveOtherSystem,
                "Redo must restore own order");
            Saved(SqlServerDatabase.DragSystem(cs, moveDoc, moveSystem, null, Rev()));
            Require(moveUndo.DoUndo(moveDoc) == UndoManager.ApplyStatus.Moved,
                "Foreign order change must reject old structural undo");
            Console.WriteLine("PASS scoped move receipt and selective row/section order Undo/Redo");

            // Delete queue chains only its own receipts; unrelated global
            // revisions are harmless, same-document changes are not.
            var deleteDoc = Create("F61 delete receipt");
            var deleteSystem = SqlServerDatabase.AddSection(cs, deleteDoc, "Rows", false, null, Rev()).SystemId!.Value;
            var deleteFirst = SqlServerDatabase.AddPosition(cs, deleteDoc, deleteSystem, null, null, Rev()).PositionId!.Value;
            var deleteSecond = SqlServerDatabase.AddPosition(cs, deleteDoc, deleteSystem, deleteFirst, null, Rev()).PositionId!.Value;
            var deleteBase = Baseline(deleteDoc); var deleteRev = Rev();
            Saved(Save(foreignPos, "price", "906", deleteRev, contract: foreignDoc));
            var deletion = SqlServerDatabase.DeletePositions(cs, deleteDoc, [deleteFirst], deleteRev, deleteBase);
            Saved(deletion);
            Require(deletion.MergedConcurrentChanges && deletion.CellBefore is not null &&
                deletion.CellAfter is not null && deletion.CellBaseline!.MatchesDocument(Baseline(deleteDoc)),
                "Deletion confirms its own scope despite unrelated revision");
            Saved(Save(deleteSecond, "note", "colleague", Rev(), contract: deleteDoc));
            Refused(SqlServerDatabase.DeletePositions(cs, deleteDoc, [deleteSecond],
                deletion.Revision, deletion.CellBaseline), "Queued deletion cannot inherit colleague data");
            Require(Scalar($"SELECT COUNT(*) FROM dbo.positions WHERE id={deleteSecond} AND note=N'colleague'") == 1,
                "Stale deletion retains colleague row");
            var deleteBeforeArchive = Baseline(deleteDoc);
            Require(SqlServerWorkspace.SetKpArchived(cs, deleteDoc, true, Rev()), "Archive fixture");
            Require(!deleteBeforeArchive.MatchesDocument(Baseline(deleteDoc)), "Separate KP archive participates in CAS");
            Refused(SqlServerDatabase.DeletePositions(cs, deleteDoc, [deleteSecond], Rev(), Baseline(deleteDoc)),
                "Archived KP deletion");
            var archiveHead = Rev();
            var archiveBaseline = Baseline(deleteDoc);
            Refused(Save(deleteSecond, "qty", "123", archiveHead, archiveBaseline, deleteDoc),
                "Archived KP ordinary cell");
            Refused(SqlServerDatabase.SaveSpecialCell(cs, deleteSecond, "area_manual", "2",
                archiveHead, deleteDoc, archiveBaseline), "Archived KP special cell");
            var archivePaste = SqlServerDatabase.SaveNumericPasteAtomic(cs, deleteDoc, "price",
                [new(deleteSecond, 123m)], archiveHead, archiveBaseline);
            Require(!archivePaste.Saved && Rev() == archiveHead, "Archived KP bulk write rejected without revision change");
            Require(SqlServerWorkspace.SetKpArchived(cs, deleteDoc, false, Rev()), "Unarchive fixture");
            var confirmedDelete = SqlServerDatabase.DeletePositions(cs, deleteDoc, [deleteSecond], Rev(), Baseline(deleteDoc));
            Saved(confirmedDelete);
            Require(SqlServerWorkspace.SetKpArchived(cs, deleteDoc, true, Rev()), "Archive after deletion");
            Require(SqlServerUndo.Apply(cs, deleteDoc, confirmedDelete.CellBefore!, confirmedDelete.CellAfter, true).Status
                == UndoApplyStatus.Failed, "Archived KP Undo blocked");
            Console.WriteLine("PASS scoped delete / stale group / separate archive / Undo guard");

            // Extra KS rows use the original act document across independent writes.
            var extraAct = SqlServerActs.Create(cs, ksDoc, Rev());
            var extraBase = Baseline(ksDoc); head = Rev();
            Saved(Save(foreignPos, "price", "901", head, contract: foreignDoc));
            var extraPosition = SqlServerActs.AddExtraLine(cs, extraAct, ksSystem, "F61 extra", "шт",
                2m, 100m, head, ksDoc, extraBase);
            extraBase = Baseline(ksDoc); head = Rev();
            Saved(Save(foreignPos, "price", "902", head, contract: foreignDoc));
            var editedExtra = SqlServerActs.UpdateExtraLine(cs, extraAct, extraPosition, "F61 extra edited", "шт",
                125m, head, ksDoc, extraBase);
            Require(editedExtra == extraPosition && Scalar($"SELECT CONVERT(bigint,price) FROM dbo.act_lines WHERE act_id={extraAct} AND position_id={extraPosition}") == 125,
                "Independent estimate must not block extra edit");
            extraBase = Baseline(ksDoc); head = Rev();
            Saved(Save(foreignPos, "price", "903", head, contract: foreignDoc));
            var movedExtra = SqlServerActs.MoveExtraLine(cs, extraAct, extraPosition, -1, head,
                expectedContractId: ksDoc, documentBaseline: extraBase);
            Saved(movedExtra);
            Require(Scalar($"SELECT [order] FROM dbo.positions WHERE id={extraPosition}") <
                Scalar($"SELECT [order] FROM dbo.positions WHERE id={ksPos}"), "Extra move above main row");
            extraBase = Baseline(ksDoc); head = Rev();
            _ = SqlServerActs.UpdateExtraLine(cs, extraAct, extraPosition, "Colleague extra", "шт", 150m, head, ksDoc);
            Refused(SqlServerActs.DeleteExtraLine(cs, extraAct, extraPosition, head, ksDoc, extraBase), "stale extra delete");
            extraBase = Baseline(ksDoc); head = Rev();
            Saved(Save(foreignPos, "price", "904", head, contract: foreignDoc));
            Saved(SqlServerActs.DeleteExtraLine(cs, extraAct, extraPosition, head, ksDoc, extraBase));
            Require(Scalar($"SELECT COUNT(*) FROM dbo.act_lines WHERE act_id={extraAct} AND position_id={extraPosition}") == 0,
                "Extra deletion must survive independent estimate");
            Console.WriteLine("PASS scoped KS extra add/edit/move/delete / stale local guard");
            if (wpf) RunWpf(cs, nonce, doc, id, other, otherId);
            Console.WriteLine("PASS BUG-F61 targeted SQL acceptance");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
        finally
        {
            if (created)
            {
                SqlConnection.ClearAllPools();
                Require(database == "GmcSmetaPilot_E2E_" + nonce[..12], "Unsafe cleanup name");
                using var owner = new SqlCommand($"SELECT COUNT(*) FROM [{database}].dbo.__pilot_provenance WHERE token=@token AND database_name=@db AND server_name=@@SERVERNAME", master);
                owner.Parameters.AddWithValue("@token", nonce); owner.Parameters.AddWithValue("@db", database);
                Require(Convert.ToInt32(owner.ExecuteScalar()) == 1, "Cleanup ownership");
                using var drop = new SqlCommand($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]", master);
                drop.ExecuteNonQuery(); Console.WriteLine("PASS owned synthetic database removed");
            }
        }
    }

    private static void RunWpf(string cs, string nonce, int doc, long id, int other, long otherId)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(root!.FullName, "tools/local-qa/Invoke-IsolatedWpf.ps1"), "-Mode", "--concurrent-cell-check", "-Log", "bug-f61-wpf.log" })
            start.ArgumentList.Add(arg);
        foreach (var pair in new Dictionary<string, string> { ["GMC_F61_CONNECTION"] = cs, ["GMC_F61_NONCE"] = nonce,
            ["GMC_F61_DOCUMENT"] = doc.ToString(), ["GMC_F61_POSITION"] = id.ToString(),
            ["GMC_F61_OTHER_DOCUMENT"] = other.ToString(), ["GMC_F61_OTHER_POSITION"] = otherId.ToString() })
            start.Environment[pair.Key] = pair.Value;
        start.Environment["GMC_F61_ROLE"] = "a";
        using var first = Process.Start(start)!;
        start.Environment["GMC_F61_ROLE"] = "b";
        // Each process writes its own log; no shared desktop or app-level lock.
        start.ArgumentList[start.ArgumentList.Count - 1] = "bug-f61-wpf-b.log";
        using var second = Process.Start(start)!;
        Require(first.WaitForExit(180000) && second.WaitForExit(180000) && first.ExitCode == 0 && second.ExitCode == 0,
            "Two WPF clients acceptance");
    }

    private static void Require(bool ok, string error) { if (!ok) throw new Exception(error); }
}

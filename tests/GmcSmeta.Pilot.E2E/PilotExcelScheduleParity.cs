using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class PilotExcelScheduleParity
{
    internal static void Run(PilotRunner p)
    {
        using var conn = p.Conn();
        p.RequireOwned(conn);
        var company = PilotRunner.Long(conn, "INSERT dbo.companies(name) OUTPUT inserted.id VALUES(N'QA only')");
        var catalog = PilotRunner.Long(conn, "INSERT dbo.catalog_items([key],name,unit) OUTPUT inserted.id VALUES(@key,@name,N'м')",
            ("@key", Catalog.Key("Воздуховод 200x100", "м")), ("@name", "Воздуховод 200x100"));
        PilotRunner.Execute(conn, "INSERT dbo.price_history(item_id,price,purchase_price,created_at) VALUES(@id,100,60,'2026-01-01'),(@id,200,80,'2026-02-01'),(@id,0,0,'2026-03-01')", ("@id", catalog));
        var block = new ExcelImportBlock { Sheet = "Спецификация", Title = "Объёмы из Ревита", VolumesOnly = true };
        for (var section = 0; section < 2; section++)
        {
            var system = new ExcelImportSection { Name = "П" + (section + 1) };
            for (var index = 0; index < (section == 0 ? 1250 : 1251); index++)
            {
                var position = new ExcelImportPosition { Name = "Воздуховод 200x100", Unit = "м", Quantity = 1, SourceRow = index + 3 };
                position.Extra["src"] = position.Name;
                system.Positions.Add(position);
            }
            block.Sections.Add(system);
        }
        block.Checks.Add(new(true, "2501 synthetic schedule rows"));
        foreach (var mode in new[] { "", "sys", "all" })
        {
            var choice = new ExcelImportChoice(block, "kp", "", "", "QA schedule") { M2Mode = mode };
            var stale = p.Revision();
            var saved = SqlServerExcelImport.Import(p.PilotConnection, null, "QA " + mode,
                "synthetic.xlsx", [choice], stale);
            var document = saved.ContractIds.Single();
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT company_id FROM dbo.contracts WHERE id=@id", ("@id", document)) == company, "Company not assigned");
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND p.unit=N'м' AND p.price=0 AND p.purchase_price IS NULL", ("@id", document)) == 2501,
                "Quantities-only import unexpectedly filled prices from catalog history");
            var summaries = mode == "" ? 0 : mode == "sys" ? 2 : 1;
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND p.unit=N'м2'", ("@id", document)) == summaries, "Wrong area grouping");
            if (summaries > 0)
            {
                var area = Convert.ToDecimal(PilotRunner.Scalar(conn, "SELECT SUM(p.qty) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND p.unit=N'м2'", ("@id", document)));
                PilotRunner.Check(area == 1500.6m, "Area differs from Python perimeter * quantity");
            }
            // The input preview must remain unchanged after catalog fill/collapse.
            PilotRunner.Check(block.MaterialSum == 0 && block.PositionCount == 2501, "Import mutated preview data");
            try
            {
                SqlServerExcelImport.Import(p.PilotConnection, null, "stale", "stale.xlsx", [choice], stale);
                throw new InvalidOperationException("Stale second client was accepted");
            }
            catch (System.Data.DBConcurrencyException) { }
            PilotRunner.Execute(conn, "UPDATE dbo.contracts SET company_id=9223372036854775806 WHERE id=@id", ("@id", document));
            try
            {
                SqlServerWorkspace.PrepareContractDelete(p.PilotConnection, document, saved.ObjectId, p.Revision());
                throw new Exception("Missing directory entry was accepted");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Отсутствует организация")) { }
            PilotRunner.Execute(conn, "UPDATE dbo.contracts SET company_id=@company WHERE id=@id", ("@id", document), ("@company", company));
            var preview = SqlServerWorkspace.PrepareContractDelete(p.PilotConnection, document, saved.ObjectId, p.Revision());
            PilotRunner.Check(preview.Acts == 0 && preview.Movements == 0, "Unexpected protected dependencies");
            SqlServerWorkspace.DeleteContract(p.PilotConnection, document, p.Revision());
            var trash = SqlServerTrash.List(p.PilotConnection).First();
            var restored = SqlServerTrash.Restore(p.PilotConnection, trash.Id, p.Revision());
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT company_id FROM dbo.contracts WHERE id=@id", ("@id", restored.Id)) == company, "Restored company changed");
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND p.catalog_item_id=@catalog", ("@id", restored.Id), ("@catalog", catalog)) == 2501, "Restored catalog references changed");
            if (mode.Length > 0)
            {
                var expanded = SqlServerDatabase.ExpandArea(p.PilotConnection, restored.Id, null, p.Revision());
                PilotRunner.Check(expanded.Saved && expanded.Rows == 2501, "Original rows did not expand after restore: " + expanded.Error);
            }
        }
        foreach (var mode in new[] { "sys_rect", "all_rect" })
        {
            CheckRectangularMode(p, mode, roundOnly: false);
            CheckRectangularMode(p, mode, roundOnly: true);
        }
        // An ordinary estimate still imports the exact Excel prices. The
        // history for this same catalog key must neither replace nor clear them.
        var priced = new ExcelImportBlock { Sheet = "КП", Title = "Priced Excel" };
        var pricedSection = new ExcelImportSection { Name = "П1" };
        pricedSection.Positions.Add(new ExcelImportPosition { Name = "Воздуховод 200x100", Unit = "м",
            Quantity = 2m, Price = 123m, PurchasePrice = 45m });
        priced.Sections.Add(pricedSection);
        var pricedSaved = SqlServerExcelImport.Import(p.PilotConnection, null, "QA priced", "priced.xlsx",
            [new(priced, "kp", "", "", "QA priced")], p.Revision());
        PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND p.price=123 AND p.purchase_price=45", ("@id", pricedSaved.ContractIds.Single())) == 1,
            "Explicit Excel prices were altered");
        CheckCrossSheetArea(conn, pricedSaved.ObjectId);
        CheckExplicitAnnexSeam(conn, pricedSaved.ObjectId, company);
        CheckFirstDsSeam(conn, pricedSaved.ObjectId, company);
        CheckMappedBatch(p, conn, pricedSaved.ContractIds.Single());
        CheckRecreatedEmptySection(p, conn, pricedSaved.ContractIds.Single());
        var count = PilotRunner.Long(conn, "SELECT COUNT(*) FROM dbo.contracts");
        PilotRunner.Execute(conn, "CREATE TRIGGER dbo.qa_excel_mode_failure ON dbo.contracts AFTER UPDATE AS BEGIN IF UPDATE(m2_mode) THROW 51000,'QA collapse failure',1; END");
        try
        {
            try
            {
                SqlServerExcelImport.Import(p.PilotConnection, null, "rollback", "rollback.xlsx",
                    [new(block, "kp", "", "", "rollback") { M2Mode = "sys" }], p.Revision());
                throw new InvalidOperationException("Injected failure was ignored");
            }
            catch (SqlException) { }
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT(*) FROM dbo.contracts") == count, "Failed collapse left a partial import");
        }
        finally { PilotRunner.Execute(conn, "DROP TRIGGER dbo.qa_excel_mode_failure"); }

        // A non-throwing trigger may alter a source row only when it is
        // moved under its m² summary. Initial insertion proof cannot see it.
        var oldRevision = p.Revision();
        var oldObjects = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.objects");
        var oldPositions = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.positions");
        var oldSystems = PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.systems");
        PilotRunner.Execute(conn, """
            CREATE TRIGGER dbo.qa_excel_area_after_image ON dbo.positions AFTER UPDATE AS
            BEGIN
                SET NOCOUNT ON;
                IF UPDATE(parent_id)
                    UPDATE p SET note=N'QA altered after collapse'
                    FROM dbo.positions p JOIN inserted i ON i.id=p.id
                    WHERE i.parent_id IS NOT NULL AND i.name=N'Воздуховод 200x100';
            END
            """);
        try
        {
            try
            {
                SqlServerExcelImport.Import(p.PilotConnection, null, "QA area fault", "area-fault.xlsx",
                    [new(block, "kp", "", "", "QA area fault") { M2Mode = "all" }], oldRevision);
                throw new InvalidOperationException("Altered Excel source after area collapse was accepted");
            }
            catch (SqlException ex) when (ex.Number == 51007) { }
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.objects") == oldObjects &&
                PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.contracts") == count &&
                PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.systems") == oldSystems &&
                PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.positions") == oldPositions &&
                p.Revision() == oldRevision, "Rejected final area graph left a partial Excel import");
        }
        finally { PilotRunner.Execute(conn, "DROP TRIGGER dbo.qa_excel_area_after_image"); }
    }

    // Transactional seam only; neither attempt commits or simulates an owned ACK.
    private static void CheckCrossSheetArea(SqlConnection conn, long objectId)
    {
        const string file = "qa-r44-cross-sheet.xlsx";
        ExcelImportChoice Sheet(string name, string mode)
        {
            var block = new ExcelImportBlock { Sheet = name };
            var system = new ExcelImportSection { Name = "QA П1" };
            var row = new ExcelImportPosition { Name = "Воздуховод 200x100", Unit = "м",
                Quantity = 2m, Price = 12.30m, PurchasePrice = null, SourceRow = 5 };
            row.Extra["probe"] = name + " ";
            system.Positions.Add(row); block.Sections.Add(system);
            return new(block, "kp", "", "", name) { M2Mode = mode };
        }
        ExcelImportChoice[] choices = [Sheet("QA-A", "sys"), Sheet("QA-B", "all")];
        SqlServerExcelImport.ValidateInput(objectId, "", file, choices, default);
        foreach (bool corrupt in new[] { false, true })
        {
            using var tx = conn.BeginTransaction(System.Data.IsolationLevel.Serializable);
            try
            {
                if (corrupt)
                {
                    using var install = new SqlCommand("""
                        CREATE TRIGGER dbo.qa_r44_cross_sheet ON dbo.positions AFTER UPDATE AS
                        BEGIN
                          SET NOCOUNT ON;
                          IF NOT UPDATE(parent_id) RETURN;
                          UPDATE nextRow SET extra_json=N'{"probe":"foreign"}'
                          FROM inserted i JOIN deleted d ON d.id=i.id
                          JOIN dbo.systems a ON a.id=i.system_id JOIN dbo.contracts ca ON ca.id=a.contract_id
                          JOIN dbo.contracts cb ON cb.object_id=ca.object_id AND cb.source_file=ca.source_file
                          JOIN dbo.systems b ON b.contract_id=cb.id JOIN dbo.positions nextRow ON nextRow.system_id=b.id
                          WHERE ca.source_file=N'qa-r44-cross-sheet.xlsx' AND ca.source_sheet=N'QA-A'
                            AND cb.source_sheet=N'QA-B' AND i.parent_id IS NOT NULL AND d.parent_id IS NULL;
                        END
                        """, conn, tx);
                    install.ExecuteNonQuery();
                }

                var applied = SqlServerExcelImport.ApplyInTransaction(conn, tx, objectId, "", file, choices, default);
                SqlServerExcelPositionBatch.Verify(conn, tx, default, completeContracts: true);
                SqlServerExcelImport.VerifyApplied(conn, tx, applied, default);
                PilotRunner.Check(!corrupt && applied.ContractIds.Count == 2, "Cross-sheet metadata drift accepted");
                for (int i = 0; i < choices.Length; i++)
                {
                    using var cmd = new SqlCommand("""
                        SELECT p.extra_json,src.id,p.[order],s.qty,s.price,s.purchase_price
                        FROM dbo.positions p JOIN dbo.positions s ON s.id=p.parent_id
                        JOIN dbo.systems dst ON dst.id=s.system_id JOIN dbo.systems src ON src.contract_id=dst.contract_id
                        WHERE src.name=N'QA П1' AND dst.contract_id=@id AND p.source_row=5
                        """, conn, tx);
                    cmd.Parameters.Add("@id", System.Data.SqlDbType.BigInt).Value = applied.ContractIds[i];
                    using var reader = cmd.ExecuteReader();
                    PilotRunner.Check(reader.Read(), "Missing cross-sheet detail");
                    var json = reader.GetString(0);
                    using var meta = System.Text.Json.JsonDocument.Parse(json);
                    PilotRunner.Check(meta.RootElement.GetProperty("probe").GetString() == choices[i].Block.Sheet + " " &&
                        AreaCollapsePlan.OriginalLocation(json) == (SqlInteger.ReadInt64(reader, 1), 0) &&
                        SqlInteger.ReadInt32(reader, 2) == 0 && Convert.ToDecimal(reader.GetValue(3)) == 1.2m &&
                        Convert.ToDecimal(reader.GetValue(4)) == 20.5m && reader.IsDBNull(5) && !reader.Read(),
                        "Cross-sheet source metadata, physical order or summary financials changed");
                }
            }
            catch (System.Data.DBConcurrencyException ex) when (corrupt &&
                ex.Message.Contains("Состав исходных позиций изменился.", StringComparison.Ordinal)) { }
            finally { tx.Rollback(); }
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.contracts WHERE object_id=@id AND source_file=@f",
                ("@id", objectId), ("@f", file)) == 0, "Cross-sheet fixture leaked documents");
        }
    }

    // Existing disposable Pilot database, shared transaction seam only. The
    // owned adapter and its fixture-only agreement indexes are not simulated.
    private static void CheckExplicitAnnexSeam(SqlConnection conn, long objectId, long company)
    {
        using var tx = conn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        try
        {
            using var card = new SqlCommand("""
                INSERT dbo.agreements(object_id,number,agreement_date,company_id,subject)
                OUTPUT inserted.id VALUES(@owner,N'QA-ANNEX','2026-03-01',@company,N'Предмет ');
                """, conn, tx);
            card.Parameters.Add("@owner", System.Data.SqlDbType.BigInt).Value = objectId;
            card.Parameters.Add("@company", System.Data.SqlDbType.BigInt).Value = company;
            var agreement = SqlInteger.RequireInt64(card.ExecuteScalar());
            var block = new ExcelImportBlock { Sheet = "Приложение" };
            var system = new ExcelImportSection { Name = "QA раздел" };
            system.Positions.Add(new ExcelImportPosition { Name = "QA приложение", Unit = "шт", Quantity = 2m, Price = 3m });
            block.Sections.Add(system);
            ExcelImportChoice[] choices = [new(block, "main", "QA-ANNEX", "01.03.2026", "QA приложение")
                { AgreementId = agreement, CompanyId = company }];
            const string file = "qa-explicit-existing-annex.xlsx";
            SqlServerExcelImport.ValidateInput(objectId, "", file, choices, default);
            var result = SqlServerExcelImport.ApplyInTransaction(conn, tx, objectId, "", file, choices, default);
            SqlServerExcelPositionBatch.Verify(conn, tx, default, completeContracts: true);
            SqlServerExcelImport.VerifyApplied(conn, tx, result, default);
            using var check = new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.contracts c JOIN dbo.agreements a ON a.id=c.agreement_id
                WHERE c.id=@doc AND a.id=@agreement AND c.company_id=@company AND c.kind=N'main'
                  AND c.object_id=a.object_id AND DATALENGTH(a.subject)=DATALENGTH(N'Предмет ');
                """, conn, tx);
            check.Parameters.Add("@doc", System.Data.SqlDbType.BigInt).Value = result.ContractIds.Single();
            check.Parameters.Add("@agreement", System.Data.SqlDbType.BigInt).Value = agreement;
            check.Parameters.Add("@company", System.Data.SqlDbType.BigInt).Value = company;
            PilotRunner.Check(SqlInteger.RequireInt64(check.ExecuteScalar()) == 1, "Explicit existing card was not preserved.");
        }
        finally { tx.Rollback(); }
    }

    // Existing disposable schema32 fixture, no provision changes. This proves
    // the shared caller-owned import/rollback seam, not an owned ACK or live WPF.
    private static void CheckFirstDsSeam(SqlConnection conn, long objectId, long company)
    {
        using var tx = conn.BeginTransaction(System.Data.IsolationLevel.Serializable);
        try
        {
            using var seed = new SqlCommand("""
                INSERT dbo.agreements(object_id,number,agreement_date,company_id)
                VALUES(@owner,N'QA-FIRST-DS','2026-03-01',@company);
                DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,company_id,smr_mode,smr_percent,note,kp_phase,stage_rest,
                    form,m2_mode,pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                VALUES(@owner,N'main',N'QA ДС основание',N'',N'QA-FIRST-DS',N'01.03.2026',22,0,0,
                    N'',N'',2,SYSUTCDATETIME(),@company,N'sum',0,N'',N'',0,N'',N'',0,N'',1,N'QA',@agreement,N'');
                SELECT CONVERT(bigint,SCOPE_IDENTITY());
                """, conn, tx);
            seed.Parameters.Add("@owner", System.Data.SqlDbType.BigInt).Value = objectId;
            seed.Parameters.Add("@company", System.Data.SqlDbType.BigInt).Value = company;
            var parent = SqlInteger.RequireInt64(seed.ExecuteScalar());
            var block = new ExcelImportBlock { Sheet = "Допсоглашение" };
            var system = new ExcelImportSection { Name = "QA раздел ДС" };
            system.Positions.Add(new ExcelImportPosition { Name = "QA first supplemental work", Unit = "шт", Quantity = 2m, Price = 3m });
            block.Sections.Add(system);
            ExcelImportChoice[] choices = [new(block, "dop", "QA-DS-1", "02.03.2026", "QA ДС")
                { BaseContractId = parent, CompanyId = company }];
            const string file = "qa-first-ds.xlsx";
            SqlServerExcelImport.ValidateInput(objectId, "", file, choices, default);
            var result = SqlServerExcelImport.ApplyInTransaction(conn, tx, objectId, "", file, choices, default);
            SqlServerExcelPositionBatch.Verify(conn, tx, default, completeContracts: true);
            SqlServerExcelImport.VerifyApplied(conn, tx, result, default);
            using var check = new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.contracts c JOIN dbo.contracts p ON p.id=c.base_contract_id
                WHERE c.id=@doc AND p.id=@parent AND p.agreement_id=c.agreement_id
                  AND p.company_id=c.company_id AND p.object_id=c.object_id AND c.kind=N'dop' AND p.locked=1;
                """, conn, tx);
            check.Parameters.Add("@doc", System.Data.SqlDbType.BigInt).Value = result.ContractIds.Single();
            check.Parameters.Add("@parent", System.Data.SqlDbType.BigInt).Value = parent;
            PilotRunner.Check(SqlInteger.RequireInt64(check.ExecuteScalar()) == 1, "First DS did not inherit exact legal base.");
            using var fault = new SqlCommand("UPDATE dbo.contracts SET company_id=NULL WHERE id=@parent;", conn, tx);
            fault.Parameters.Add("@parent", System.Data.SqlDbType.BigInt).Value = parent;
            fault.ExecuteNonQuery();
            try
            {
                SqlServerExcelImport.VerifyApplied(conn, tx, result, default);
                throw new InvalidOperationException("Parent company drift was accepted.");
            }
            catch (SqlException ex) when (ex.Number == 51007) { }
        }
        finally { tx.Rollback(); }
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.contracts WHERE object_id=@id AND source_file=N'qa-first-ds.xlsx';",
            ("@id", objectId)) == 0, "First DS fixture leaked rows after rollback.");
    }

    private static void CheckRecreatedEmptySection(PilotRunner p, SqlConnection conn, long contract)
    {
        const string sectionName = "QA composition target";
        var section = SqlServerDatabase.AddSection(p.PilotConnection, contract, sectionName, false, null, p.Revision());
        PilotRunner.Check(section.Saved && section.SystemId.HasValue, "Empty section fixture: " + section.Error);
        var originalId = section.SystemId!.Value;
        var snapshot = SqlServerExcelExistingUpdate.Read(p.PilotConnection, contract);
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "QA replaced empty section");
            var incoming = new ExcelExistingSourceRow(1, null, sectionName, "", "", "QA new position",
                "шт", 1, 10, null, null, "", 123, null);
            var plan = ExcelExistingUpdatePlan.Build(contract, snapshot.Revision,
                SqlServerExcelExistingUpdate.FileFingerprint(file), snapshot.Rows, [incoming],
                snapshot.UniqueSystems, snapshot.Protected, "recreated-section",
                additionBlocker: snapshot.AdditionBlocker, composition: snapshot.Composition);
            var difference = plan.Differences.Single(d => d.Source is not null);
            PilotRunner.Check(difference.SafeToApply, "Empty section insertion selectable: " + difference.Explanation);
            difference.Apply = true;
            // Deliberately bypass the legacy revision in the owned QA database.
            var replacementId = PilotRunner.Long(conn, """
                SET NOCOUNT ON;
                DECLARE @ord int=(SELECT [order] FROM dbo.systems WHERE id=@old AND contract_id=@contract);
                DELETE dbo.systems WHERE id=@old AND contract_id=@contract;
                INSERT dbo.systems(contract_id,name,[order],parent_id,smr_amount,heading,source_num,stage_sys_src)
                OUTPUT inserted.id VALUES(@contract,@name,@ord,NULL,NULL,N'',N'',NULL);
                """, ("@old", originalId), ("@contract", contract), ("@name", sectionName));
            PilotRunner.Check(replacementId != originalId && p.Revision() == snapshot.Revision,
                "Fixture must replace the physical section without changing meta.rev");
            try
            {
                SqlServerExcelExistingUpdate.Apply(p.PilotConnection, file, plan);
                throw new InvalidOperationException("Recreated empty section accepted stale Excel plan");
            }
            catch (System.Data.DBConcurrencyException ex) when (ex.Message.Contains("Исходный состав КП изменился")) { }
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@id",
                    ("@id", replacementId)) == 0 && p.Revision() == snapshot.Revision &&
                !SqlServerExcelExistingUpdate.WasCommitted(p.PilotConnection, contract, plan.OperationId()),
                "Rejected stale plan left a position, receipt or revision change");
        }
        finally { File.Delete(file); }
    }

    private static void CheckMappedBatch(PilotRunner p, SqlConnection conn, long appendTarget)
    {
        var block = new ExcelImportBlock { Sheet = "QA map", FirstRow = 1, LastRow = 4 };
        var group = new ExcelImportSection { Name = "QA map group" };
        var system = new ExcelImportSection { Name = "QA map system", Parent = group.Name, Smr = 7m };
        var root = new ExcelImportPosition { Name = "QA map root", Unit = "шт", Quantity = 2m,
            Price = 10m, WorkPrice = 0m, SourceRow = 3 };
        root.Children.Add(new ExcelImportPosition { Name = "QA map child", Unit = "шт",
            Quantity = 1.25m, Price = 2.5m, PurchasePrice = 0m, Note = "QA note ", SourceRow = 4 });
        system.Positions.Add(root);
        block.Sections.Add(group);
        block.Sections.Add(system);
        var choice = new ExcelImportChoice(block, "kp", "", "", "QA map");
        void CheckMap(long contract, bool newImport)
        {
            PilotRunner.Check(PilotRunner.Long(conn, """
                SELECT COUNT_BIG(*) FROM dbo.positions r JOIN dbo.positions k ON k.parent_id=r.id AND k.system_id=r.system_id
                JOIN dbo.systems s ON s.id=r.system_id JOIN dbo.systems g ON g.id=s.parent_id AND g.contract_id=s.contract_id
                WHERE s.contract_id=@contract AND s.name=N'QA map system' AND g.name=N'QA map group'
                  AND r.name=N'QA map root' AND r.parent_id IS NULL AND r.[order]=0 AND r.source_row=3
                  AND r.qty=2 AND r.price=10 AND r.purchase_price IS NULL AND r.work_price=0
                  AND k.name=N'QA map child' AND k.[order]=1 AND k.source_row=4
                  AND k.qty=1.25 AND k.price=2.5 AND k.purchase_price=0 AND k.work_price IS NULL
                  AND DATALENGTH(k.note)=DATALENGTH(N'QA note ') AND k.note=N'QA note '
                  AND ((@new=1 AND s.smr_amount=7) OR (@new=0 AND s.smr_amount IS NULL))
                """, ("@contract", contract), ("@new", newImport ? 1 : 0)) == 1,
                "Excel map lost hierarchy, row order, nullable values or section financial policy");
        }
        var made = SqlServerExcelImport.Import(p.PilotConnection, null, "QA map", "map.xlsx", [choice], p.Revision());
        CheckMap(made.ContractIds.Single(), true);
        var appended = SqlServerExcelAppend.Append(p.PilotConnection, appendTarget, "map-append.xlsx",
            [block], p.Revision(), documentBaseline: SqlServerDatabase.ReadCellWriteBaseline(conn, null, checked((int)appendTarget)));
        PilotRunner.Check(appended.Saved, "Mapped append failed: " + appended.Error);
        CheckMap(appendTarget, false);
        PilotRunner.Check(PilotRunner.Long(conn,
            "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id AND p.price=123 AND p.purchase_price=45",
            ("@id", appendTarget)) == 1, "Append changed the original priced position");

        long[] Counts() => new[] { "objects", "contracts", "systems", "positions", "catalog_items", "change_log" }
            .Select(table => PilotRunner.Long(conn, "SELECT COUNT_BIG(*) FROM dbo." + table)).ToArray();
        var before = Counts();
        var revision = p.Revision();
        PilotRunner.Execute(conn, """
            CREATE TRIGGER dbo.qa_excel_after_image ON dbo.positions AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE p SET note=N'QA altered' FROM dbo.positions p JOIN inserted i ON i.id=p.id
                WHERE i.name=N'QA map child';
            END
            """);
        try
        {
            foreach (var append in new[] { false, true })
            {
                try
                {
                    if (append)
                        SqlServerExcelAppend.Append(p.PilotConnection, appendTarget, "map-fault.xlsx", [block], revision,
                            documentBaseline: SqlServerDatabase.ReadCellWriteBaseline(conn, null, checked((int)appendTarget)));
                    else
                        SqlServerExcelImport.Import(p.PilotConnection, null, "QA map fault", "map-fault.xlsx", [choice], revision);
                    throw new InvalidOperationException("Altered Excel after-image was accepted");
                }
                catch (SqlException ex) when (ex.Number == 51007) { }
                PilotRunner.Check(before.SequenceEqual(Counts()) && p.Revision() == revision,
                    "Rejected Excel after-image left a partial batch");
            }
        }
        finally { PilotRunner.Execute(conn, "DROP TRIGGER dbo.qa_excel_after_image"); }
    }

    // Exercise both new modes on mixed source rows, including a document
    // with no initially eligible rows. No production connection is used.
    private static void CheckRectangularMode(PilotRunner p, string mode, bool roundOnly)
    {
        var block = new ExcelImportBlock { Sheet = "Спецификация", Title = "QA mixed", VolumesOnly = true };
        var section = new ExcelImportSection { Name = "П1" };
        section.Positions.Add(new ExcelImportPosition { Name = "Воздуховод Ø160 b=0.5",
            Unit = "м", Quantity = 4, SourceRow = 11 });
        if (!roundOnly)
            section.Positions.Add(new ExcelImportPosition { Name = "Воздуховод 200x100 b=0.5",
                Unit = "м", Quantity = 5, SourceRow = 12 });
        block.Sections.Add(section);
        var saved = SqlServerExcelImport.Import(p.PilotConnection, null, "QA rect " + mode + roundOnly,
            "mixed.xlsx", [new(block, "kp", "", "", "QA mixed") { M2Mode = mode }], p.Revision());
        var id = saved.ContractIds.Single();
        using var conn = p.Conn();
        PilotRunner.Check(Convert.ToString(PilotRunner.Scalar(conn,
            "SELECT m2_mode FROM dbo.contracts WHERE id=@id", ("@id", id))) == mode,
            "Rectangular mode persisted even with no eligible rows");
        var snapshot = SqlServerExcelExistingUpdate.Read(p.PilotConnection, id);
        var round = snapshot.Rows.Single(r => r.Name == "Воздуховод Ø160 b=0.5");
        PilotRunner.Check(round.ParentId is null && !round.AreaMember && round.Quantity == 4,
            "Initial circular duct must stay a source row");
        if (!roundOnly)
            PilotRunner.Check(snapshot.Rows.Single(r => r.Name == "Воздуховод 200x100 b=0.5").AreaMember,
                "Initial rectangular duct should be grouped");

        // A priced, supplier-assigned circular row must remain editable
        // through a quantity-only reconciliation, with all rates intact.
        var supplier = PilotRunner.Long(conn,
            "INSERT dbo.suppliers(name,note) OUTPUT inserted.id VALUES(@name,N'')",
            ("@name", "QA circular " + mode + roundOnly));
        PilotRunner.Execute(conn, "UPDATE dbo.positions SET price=321,purchase_price=123,work_price=45,note=N'QA manual note' WHERE id=@id; " +
            "INSERT dbo.procurement(position_id,supplier_id,source,stage) VALUES(@id,@supplier,N'buy',N'plan')",
            ("@id", round.Id), ("@supplier", supplier));
        snapshot = SqlServerExcelExistingUpdate.Read(p.PilotConnection, id);
        round = snapshot.Rows.Single(r => r.Id == round.Id);

        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "QA mixed rectangular update " + mode + roundOnly);
            var incoming = new ExcelExistingSourceRow(1, null, "П1", "", "", round.Name,
                round.Unit, 6, 111, 55, null, "", 11, null);
            var rectangular = incoming with { Ordinal = 2, Name = "Воздуховод 250x100 b=0.5",
                Quantity = 2, SourceRow = 12 };
            var circular = incoming with { Ordinal = 3, Name = "Воздуховод Ø200 b=0.5",
                Quantity = 3, SourceRow = 13 };
            var source = new[] { incoming, rectangular, circular };
            ExcelExistingUpdatePlan Plan()
            {
                var current = SqlServerExcelExistingUpdate.Read(p.PilotConnection, id);
                return ExcelExistingUpdatePlan.Build(id, current.Revision,
                    SqlServerExcelExistingUpdate.FileFingerprint(file), current.Rows,
                    source, current.UniqueSystems, current.Protected, "rectangular-mode",
                    additionBlocker: current.AdditionBlocker, composition: current.Composition);
            }

            var plan = Plan();
            foreach (var d in plan.Differences.Where(d => d.Source is not null))
            {
                PilotRunner.Check(d.SafeToApply, "Mixed source update selectable: " + d.Explanation);
                d.Apply = true;
            }
            var applied = SqlServerExcelExistingUpdate.Apply(p.PilotConnection, file, plan);
            PilotRunner.Check(applied.Saved, "Mixed update: " + applied.Error);
            var after = SqlServerExcelExistingUpdate.Read(p.PilotConnection, id);
            var oldRound = after.Rows.Single(r => r.Id == round.Id);
            var newRound = after.Rows.Single(r => r.Name == circular.Name);
            var newRect = after.Rows.Single(r => r.Name == rectangular.Name);
            PilotRunner.Check(oldRound.ParentId is null && oldRound.Quantity == 6 &&
                oldRound.Price == round.Price && oldRound.PurchasePrice == round.PurchasePrice &&
                newRound.ParentId is null && newRound.Quantity == 3 && !newRound.AreaMember &&
                newRect.ParentId is not null && newRect.AreaMember && newRect.Quantity == 2,
                "Circular roots and rectangular detail remain separate after update");
            PilotRunner.Check(Plan().Differences.Where(d => d.Source is not null)
                .All(d => d.Existing is not null && !d.SafeToApply), "Mixed update must not duplicate rows");
            PilotRunner.Check(PilotRunner.Long(conn,
                "SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.procurement q ON q.position_id=p.id " +
                "WHERE p.id=@id AND p.qty=6 AND p.price=321 AND p.purchase_price=123 AND p.work_price=45 " +
                "AND p.note=N'QA manual note' AND q.supplier_id=@supplier",
                ("@id", round.Id), ("@supplier", supplier)) == 1, "Circular prices, note and supplier preserved");

            var newRectOrigin = AreaCollapsePlan.OriginalLocation(newRect.ExtraJson);
            var newRoundOrder = PilotRunner.Long(conn, "SELECT [order] FROM dbo.positions WHERE id=@id",
                ("@id", newRound.Id));
            PilotRunner.Check(newRectOrigin is not null && newRectOrigin.Value.Order < newRoundOrder,
                "New circular and rectangular source rows retain distinct sequential orders");
            if (!roundOnly)
            {
                var oldRect = after.Rows.Single(r => r.Name == "Воздуховод 200x100 b=0.5");
                var oldOrigin = AreaCollapsePlan.OriginalLocation(oldRect.ExtraJson);
                PilotRunner.Check(oldOrigin is not null && newRectOrigin!.Value.Order > oldOrigin.Value.Order,
                    "New details follow previously collapsed original orders");
            }

            var copy = SqlServerWorkspace.CopyContract(p.PilotConnection, id,
                new SqlServerWorkspace.NewContractData("kp", "", "", "QA copy mixed rectangular", null, null),
                p.Revision());
            PilotRunner.Check(Convert.ToString(PilotRunner.Scalar(conn,
                "SELECT m2_mode FROM dbo.contracts WHERE id=@id", ("@id", copy))) == mode,
                "Copy preserves rectangular collapse policy");
            var copied = SqlServerExcelExistingUpdate.Read(p.PilotConnection, copy);
            var copiedRound = copied.Rows.Single(r => r.Name == circular.Name);
            var copiedRect = copied.Rows.Single(r => r.Name == rectangular.Name);
            PilotRunner.Check(copiedRound.Id != newRound.Id && copiedRound.ParentId is null &&
                copiedRect.Id != newRect.Id && copiedRect.AreaMember && copiedRect.SectionPath == "П1" &&
                copiedRect.ParentId != newRect.ParentId, "Copy preserves shape policy and remaps original IDs");

            var changed = SqlServerDatabase.CollapseArea(p.PilotConnection, id,
                Area.IsWholeCollapseMode(mode), p.Revision());
            PilotRunner.Check(!changed.Saved, "Changing an existing collapse policy requires expansion");
            var expandRevision = p.Revision();
            var expandBaseline = SqlServerDatabase.ReadCellWriteBaseline(conn, null, checked((int)id))!;
            var expanded = SqlServerDatabase.ExpandArea(p.PilotConnection, id, null, expandRevision, expandBaseline);
            PilotRunner.Check(expanded.WriteReceipt?.CellBefore is not null && expanded.WriteReceipt.CellAfter is not null,
                "Area expansion captures own transactional Undo evidence");
            PilotRunner.Check(expanded.Saved && expanded.Rows == (roundOnly ? 1 : 2),
                "Only rectangular rows should be expanded");
            var final = SqlServerExcelExistingUpdate.Read(p.PilotConnection, id);
            PilotRunner.Check(final.Rows.All(r => r.ParentId is null) &&
                final.Rows.Single(r => r.Id == round.Id).Quantity == 6,
                "Original rows survive expansion");
            PilotRunner.Check(PilotRunner.Long(conn, "SELECT [order] FROM dbo.positions WHERE id=@id",
                ("@id", newRect.Id)) < PilotRunner.Long(conn, "SELECT [order] FROM dbo.positions WHERE id=@id",
                ("@id", newRound.Id)), "Expanded rows retain source order");
            PilotRunner.Check(Convert.ToString(PilotRunner.Scalar(conn,
                "SELECT m2_mode FROM dbo.contracts WHERE id=@id", ("@id", id))) == "",
                "Full expansion resets collapse policy");
        }
        finally { File.Delete(file); }
    }
}

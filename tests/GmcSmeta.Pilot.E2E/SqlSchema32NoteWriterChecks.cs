using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>First real write-path rehearsal on a synthetic schema32-shaped
/// fixture. Never uses the actual AGR10 migration or a restored database.</summary>
internal static class SqlSchema32NoteWriterChecks
{
    internal static string[] Run(string cs, string nonce, int contract, long row, int otherContract, long otherRow,
        int signedContract, long signedRow, int percentContract, int structuralContract, long structuralRow, int reorderContract, long reorderRow,
        int ksContract,long ksRow,int signedKsContract,long signedKsRow,
        long? noteObservationRow=null, Action<SqlR66NoteObservation.Series>? reportNoteObservation=null, Action<string?>? setNoteTracePhase=null, bool archivedAttachmentReadOnly=false)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        const string historicalKpMarker = "2026-12-01 historical archive marker with padding ";
        var agreementSubjectFixture = SqlSchema32AgreementSubjectChecks.Enabled;
        SqlSchema32AgreementSubjectChecks.Fixture? agreementSubjectObject = null;
        if (agreementSubjectFixture && (SqlSchema32ContractHeaderChecks.Enabled || SqlSchema32SystemCreateChecks.Enabled ||
            SqlSchema32MaterialSupplierCreateChecks.Enabled || noteObservationRow is not null ||
            Environment.GetEnvironmentVariable("GMC_S01_KP_ARCHIVE_FIXTURE") == "1"))
            throw new InvalidOperationException("Run the agreement subject fixture profile by itself.");
        var kpArchiveFixture = Environment.GetEnvironmentVariable("GMC_S01_KP_ARCHIVE_FIXTURE") == "1";
        if (kpArchiveFixture && (SqlSchema32ContractHeaderChecks.Enabled || SqlSchema32SystemCreateChecks.Enabled ||
            SqlSchema32MaterialSupplierCreateChecks.Enabled || noteObservationRow is not null ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE"))))
            throw new InvalidOperationException("Run the KP archive fixture profile by itself.");
        var objectArchiveFixture = Environment.GetEnvironmentVariable("GMC_S01_OBJECT_ARCHIVE_FIXTURE") == "1";
        if (objectArchiveFixture && (agreementSubjectFixture || kpArchiveFixture || SqlSchema32ContractHeaderChecks.Enabled ||
            SqlSchema32SystemCreateChecks.Enabled || SqlSchema32MaterialSupplierCreateChecks.Enabled ||
            noteObservationRow is not null || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE"))))
            throw new InvalidOperationException("Run the object archive fixture profile by itself.");
        var materialUnitFixture = SqlSchema32MaterialComponentUnitChecks.Enabled;
        if (materialUnitFixture && (agreementSubjectFixture || objectArchiveFixture || kpArchiveFixture ||
            SqlSchema32ContractHeaderChecks.Enabled || SqlSchema32SystemCreateChecks.Enabled ||
            SqlSchema32MaterialSupplierCreateChecks.Enabled || noteObservationRow is not null ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE"))))
            throw new InvalidOperationException("Run the component unit fixture profile by itself.");
        var firstReceiptFixture = SqlSchema32FirstReceiptChecks.Enabled;
        if (firstReceiptFixture && (agreementSubjectFixture || objectArchiveFixture || kpArchiveFixture || materialUnitFixture ||
            SqlSchema32ContractHeaderChecks.Enabled || SqlSchema32SystemCreateChecks.Enabled ||
            SqlSchema32MaterialSupplierCreateChecks.Enabled || noteObservationRow is not null ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE"))))
            throw new InvalidOperationException("Run the first receipt fixture profile by itself.");
        var stagedWorkbookFixture = SqlSummaryWorkbookStageChecks.Enabled;
        if (stagedWorkbookFixture && (agreementSubjectFixture || objectArchiveFixture || kpArchiveFixture || materialUnitFixture ||
            firstReceiptFixture || SqlSchema32ContractHeaderChecks.Enabled || SqlSchema32SystemCreateChecks.Enabled ||
            SqlSchema32MaterialSupplierCreateChecks.Enabled || noteObservationRow is not null ||
            Environment.GetEnvironmentVariable("GMC_S01_STAGE_TRASH_FIXTURE") == "1" ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE"))))
            throw new InvalidOperationException("Run the staged Summary workbook fixture profile by itself.");
        SqlSummaryWorkbookStageChecks.Seed? stagedWorkbookSeed = null;
        SqlSchema32FirstReceiptChecks.Seed? firstReceiptSeed = null;
        SqlSchema32MaterialSupplierCreateChecks.CompanySeed? companySupplierSeed = null;
        SqlSchema32AgreementSubjectChecks.Fixture? objectArchiveSeed = null;
        var stageTrashFixture=Environment.GetEnvironmentVariable(SqlSchema32StageTrashChecks.Flag)=="1";
        var bulkResponsibleFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.Flag)=="1";
        var bulkInvoiceFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.InvoiceFlag)=="1";
        var bulkOrderFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.OrderFlag)=="1";
        var bulkNoteFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.NoteFlag)=="1";
        var bulkReplacementFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.ReplacementFlag)=="1";
        var bulkSheetPairFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.SheetPairFlag)=="1";
        var bulkSameSheetFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.SheetSamePairFlag)=="1";
        var bulkDueSheetFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.SheetDuePairFlag)=="1";
        var bulkNoteSheetFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.SheetNotePairFlag)=="1";
        var bulkCostSheetFixture=Environment.GetEnvironmentVariable(SqlSchema32BulkResponsibleFixture.SheetCostPairFlag)=="1";
        if(new[]{bulkResponsibleFixture,bulkInvoiceFixture,bulkOrderFixture,bulkNoteFixture,bulkReplacementFixture,bulkSheetPairFixture,bulkSameSheetFixture,bulkDueSheetFixture,bulkNoteSheetFixture,bulkCostSheetFixture}.Count(x=>x)>1)
            throw new InvalidOperationException("Run one direct text fixture profile only.");
        bulkSheetPairFixture|=bulkSameSheetFixture||bulkDueSheetFixture||bulkNoteSheetFixture||bulkCostSheetFixture;
        var bulkTextField=bulkReplacementFixture?SqlProcurementField.Replacement:bulkCostSheetFixture?SqlProcurementField.FactCost:bulkDueSheetFixture?SqlProcurementField.DueDate:bulkNoteFixture||bulkNoteSheetFixture?SqlProcurementField.Note:bulkOrderFixture||bulkSheetPairFixture?SqlProcurementField.OrderRef:
            bulkInvoiceFixture?SqlProcurementField.InvoiceRef:SqlProcurementField.Responsible;
        bulkResponsibleFixture|=bulkInvoiceFixture||bulkOrderFixture||bulkNoteFixture||bulkReplacementFixture||bulkSheetPairFixture;
        if(bulkResponsibleFixture&&(agreementSubjectFixture||objectArchiveFixture||kpArchiveFixture||materialUnitFixture||
            firstReceiptFixture||stagedWorkbookFixture||stageTrashFixture||archivedAttachmentReadOnly||
            SqlSchema32ContractHeaderChecks.Enabled||SqlSchema32SystemCreateChecks.Enabled||SqlSchema32MaterialSupplierCreateChecks.Enabled||
            noteObservationRow is not null||Environment.GetEnvironmentVariable("GMC_S01_SCHEMA32_NOTE_NO_EDGE_INDEXES")=="1"||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE"))))
            throw new InvalidOperationException("Run the bulk responsible fixture profile by itself.");
        SqlSchema32BulkResponsibleFixture.Seed? responsibleSeed=null;
        if(stageTrashFixture&&(agreementSubjectFixture||objectArchiveFixture||kpArchiveFixture||materialUnitFixture||firstReceiptFixture||
            SqlSchema32ContractHeaderChecks.Enabled||SqlSchema32SystemCreateChecks.Enabled||SqlSchema32MaterialSupplierCreateChecks.Enabled||
            noteObservationRow is not null||Environment.GetEnvironmentVariable("GMC_S01_STAGED_SUMMARY_WORKBOOK_FIXTURE")=="1"||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE"))))
            throw new InvalidOperationException("Run the stage trash fixture profile by itself.");
        if (archivedAttachmentReadOnly && (agreementSubjectFixture || objectArchiveFixture || kpArchiveFixture ||
            materialUnitFixture || firstReceiptFixture || stagedWorkbookFixture || stageTrashFixture ||
            SqlSchema32ContractHeaderChecks.Enabled || SqlSchema32SystemCreateChecks.Enabled ||
            SqlSchema32MaterialSupplierCreateChecks.Enabled || noteObservationRow is not null ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE"))))
            throw new InvalidOperationException("Run the archived attachment read-only fixture profile by itself.");
        SqlSchema32StageTrashChecks.Fixture? stageTrashSeed=null;
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        var results = new List<string>();
        void Pass(string name) { results.Add(name); Console.WriteLine("PASS " + name); }
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        void Exec(string sql, SqlTransaction? tx = null)
        {
            using var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = 30 };
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = otherContract;
            cmd.ExecuteNonQuery();
        }
        object? Scalar(string sql)
        {
            using var cmd = new SqlCommand(sql, conn);
            cmd.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
            return cmd.ExecuteScalar();
        }
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            tx.Rollback();
        }
        var noEdgeIndexes = Environment.GetEnvironmentVariable("GMC_S01_SCHEMA32_NOTE_NO_EDGE_INDEXES") == "1";
        if (noEdgeIndexes && (agreementSubjectFixture || objectArchiveFixture || kpArchiveFixture || materialUnitFixture ||
            firstReceiptFixture || stageTrashFixture || archivedAttachmentReadOnly || stagedWorkbookFixture ||
            SqlSchema32ContractHeaderChecks.Enabled || SqlSchema32SystemCreateChecks.Enabled || SqlSchema32MaterialSupplierCreateChecks.Enabled ||
            noteObservationRow is not null || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE"))))
            throw new InvalidOperationException("Run the isolated note edge-index diagnostic by itself.");
        var filesFixture = SqlSchema32FileChecks.SeedBeforeSchema32(cs,nonce,conn);
        // Database options are fixture-only and must be applied outside a
        // transaction. The exact catalog name was checked above.
        var catalog = conn.Database;
        using (var master = new SqlConnection(new SqlConnectionStringBuilder(cs)
            { InitialCatalog = "master", Pooling = false }.ConnectionString))
        {
            master.Open();
            using var cmd = new SqlCommand("ALTER DATABASE [" + catalog + "] SET ALLOW_SNAPSHOT_ISOLATION ON; " +
                "ALTER DATABASE [" + catalog + "] SET CHANGE_TRACKING = ON (CHANGE_RETENTION=2 DAYS,AUTO_CLEANUP=ON);", master);
            cmd.ExecuteNonQuery();
        }
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            Exec(SqlSchema32ReviewChecks.SyntheticShapeDdl, tx);
            // Synthetic concurrency fixture only: the reviewed runtime copy has
            // these two leading edge indexes. The original pilot schema lacks
            // them; its post-journal eligibility scan can deadlock on an adjacent
            // writer's clustered page (observed SQL Server 1205). Keep a separate
            // explicit no-index diagnostic; it checks refusal, not successful writes on that shape.
            if (!noEdgeIndexes)
                Exec("CREATE INDEX ix_positions_parent_id ON dbo.positions(parent_id); " +
                    "CREATE INDEX ix_positions_stage_src ON dbo.positions(stage_src);", tx);
            Console.WriteLine(noEdgeIndexes ? "NOTE schema32 synthetic no-index diagnostic: incoming position edges unindexed" :
                "NOTE schema32 synthetic indexed fixture: parent_id and stage_src leading keys");
            if (firstReceiptFixture) firstReceiptSeed = SqlSchema32FirstReceiptChecks.SeedBeforeGuards(conn, tx, nonce);
            if(bulkResponsibleFixture)responsibleSeed=SqlSchema32BulkResponsibleFixture.SeedBeforeGuards(conn,tx,nonce,bulkTextField,bulkSheetPairFixture,bulkSameSheetFixture);
            if (SqlSchema32MaterialSupplierCreateChecks.Enabled)
                companySupplierSeed = SqlSchema32MaterialSupplierCreateChecks.SeedCompanyBeforeGuards(conn, tx, nonce);
            if (agreementSubjectFixture) agreementSubjectObject = SqlSchema32AgreementSubjectChecks.Seed(conn, tx, nonce);
            if (objectArchiveFixture)
            {
                objectArchiveSeed = SqlSchema32AgreementSubjectChecks.Seed(conn, tx, nonce);
                using var family = new SqlCommand("""
                    INSERT dbo.tags([key],name,rules) VALUES(N'qa_archive_form',N'QA archive special',N'{"vat_top":true,"round_rows":true}');
                    UPDATE dbo.contracts SET locked=1,locked_by=N'S-01 signer',locked_at=SYSUTCDATETIME(),
                        form=N'qa_archive_form',ks_site_part=N'Site A',declared_total=1234.125,annex_number=N'A-01'
                    WHERE object_id=@owner AND kind=N'main';
                    INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                        source_file,source_sheet,[order],created_at,company_id,base_contract_id,smr_mode,smr_percent,
                        note,kp_phase,stage_rest,form,m2_mode,pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                    SELECT object_id,N'dop',N'QA child',N'',CONCAT(N'QA-DS-',v.n),N'',vat_rate,0,0,
                        N'',N'',v.n+1,SYSUTCDATETIME(),company_id,id,N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',agreement_id,N''
                    FROM dbo.contracts CROSS JOIN (VALUES(1),(2)) v(n) WHERE object_id=@owner AND kind=N'main';
                    UPDATE dbo.contracts SET locked=1,locked_by=N'S-01 DS signer',locked_at=SYSUTCDATETIME()
                    WHERE object_id=@owner AND number=N'QA-DS-1';
                    DECLARE @annex bigint=(SELECT id FROM dbo.contracts WHERE object_id=@owner AND kind=N'main');
                    DECLARE @agreement bigint=(SELECT agreement_id FROM dbo.contracts WHERE id=@annex);
                    INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@annex,N'QA signed section',1,N'',N'');
                    DECLARE @system bigint=CONVERT(bigint,SCOPE_IDENTITY());
                    INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@system,N'QA signed position',2,123.125,7.25,1);
                    DECLARE @position bigint=CONVERT(bigint,SCOPE_IDENTITY());
                    INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed,smr_amount)
                    VALUES(@annex,N'QA-KS2','20261218','20261201','20261218',1,12.25);
                    DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
                    INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                    VALUES(@act,@position,2,123.125,7.25);
                    INSERT dbo.agreement_files(agreement_id,role,original_name,file_address,sha256,signed)
                    VALUES(@agreement,N'signed_contract',N'QA-signed.pdf',N'QA archive fixture',
                        HASHBYTES('SHA2_256',N'QA isolated signed file evidence'),1);
                    INSERT dbo.meta([key],[value])
                    VALUES(N'ks3_initial_net:v1:'+CONVERT(nvarchar(32),@agreement),
                        N'{"Year":2026,"StartNet":101.24,"YearNet":1.02}');
                    """, conn, tx);
                family.Parameters.Add("@owner", SqlDbType.BigInt).Value = objectArchiveSeed.ObjectId;
                family.ExecuteNonQuery();
            }
            filesFixture.SeedAgreements(conn,tx);
            if (stagedWorkbookFixture) stagedWorkbookSeed=SqlSummaryWorkbookStageChecks.SeedBeforeGuards(conn,tx,nonce);
            SqlSchema32EmptyAgreementCreateChecks.SeedBeforeGuards(conn,tx,nonce);
            SqlSchema32RootPositionInsertChecks.SeedBeforeGuards(conn,tx,nonce);
            // The other contract is deliberately linked. It must not be
            // admitted merely because its row has an otherwise valid identity.
            Exec("""
                INSERT dbo.agreements(object_id) SELECT object_id FROM dbo.contracts WHERE id=@contract;
                UPDATE dbo.contracts SET agreement_id=CONVERT(bigint,SCOPE_IDENTITY()) WHERE id=@contract;
                """, tx);
            if (kpArchiveFixture)
            {
                // Same bounded relationship indexes as the normal runtime.
                Exec(SqlRuntimeInstaller.LegalIndexDdl, tx);
                // A historical standalone KP with existing legal/base links.
                // Keep the admitted native metadata shape NOT NULL. The
                // old nullable shape is deliberately refused by schema review;
                // stale/terminal marker drift is exercised with exact values.
                using var historical = new SqlCommand("""
                    UPDATE dbo.contracts SET base_contract_id=@base WHERE id=@historical;
                    INSERT dbo.meta ([key],[value])
                    VALUES (N'gmc_kp_archived:'+CONVERT(nvarchar(32),@historical),@marker);
                    """, conn, tx);
                historical.Parameters.Add("@historical", SqlDbType.BigInt).Value = otherContract;
                historical.Parameters.Add("@base", SqlDbType.BigInt).Value = structuralContract;
                historical.Parameters.Add("@marker", SqlDbType.NVarChar, 100).Value = historicalKpMarker;
                historical.ExecuteNonQuery();
            }
            // Seed signature and excluded planning row only on the owned
            // synthetic fixture, before business guards are installed.
            using (var state = new SqlCommand("""
                UPDATE dbo.contracts SET locked=1 WHERE id=@signed;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing signed fixture',1;
                UPDATE dbo.positions SET out_of_kp=1 WHERE id=@excluded;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing excluded fixture row',1;
                """,conn,tx))
            {
                state.Parameters.Add("@signed",SqlDbType.BigInt).Value=signedContract;
                state.Parameters.Add("@excluded",SqlDbType.BigInt).Value=row+210;
                state.ExecuteNonQuery();
            }
            // Existing procurement identity and directory entries only. Seed
            // before guards on the owned synthetic catalog, never via new writers.
            using (var financeSeed = new SqlCommand("""
                UPDATE dbo.contracts SET smr_mode=N'sum',discount_percent=7.5,
                    transport_note=N'{"pct":1.25} ' WHERE id=@main;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing main fixture',1;
                UPDATE dbo.contracts SET smr_mode=N'percent' WHERE id=@percent;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing percent fixture',1;
                UPDATE dbo.contracts SET smr_mode=N'sum',smr_amount=0 WHERE id=@structural;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing structural fixture',1;
                INSERT dbo.suppliers(name) VALUES(N'S1 fixture supplier'),(N'Цех S1 fixture');
                INSERT dbo.procurement(position_id,stage)
                  SELECT id,N'plan' FROM dbo.positions WHERE id BETWEEN @first AND @last
                  OR id IN (@linked,@signed);
                IF @@ROWCOUNT<>98 THROW 51007,'Missing procurement fixture rows',1;
                -- Reuse the independent percent document for a two-chunk
                -- read-only procurement probe. Do not change its positions,
                -- financial values or the main fixture's 96 procurement IDs.
                INSERT dbo.procurement(position_id,stage)
                  SELECT TOP(257) p.id,N'plan' FROM dbo.positions p
                  JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@percent
                  ORDER BY p.id;
                IF @@ROWCOUNT<>257 THROW 51007,'Missing multi-chunk procurement read fixture',1;
                """,conn,tx))
            {
                financeSeed.Parameters.Add("@main",SqlDbType.BigInt).Value=contract;
                financeSeed.Parameters.Add("@percent",SqlDbType.BigInt).Value=percentContract;
                financeSeed.Parameters.Add("@structural",SqlDbType.BigInt).Value=structuralContract;
                financeSeed.Parameters.Add("@first",SqlDbType.BigInt).Value=row+400;
                financeSeed.Parameters.Add("@last",SqlDbType.BigInt).Value=row+495;
                financeSeed.Parameters.Add("@linked",SqlDbType.BigInt).Value=otherRow+400;
                financeSeed.Parameters.Add("@signed",SqlDbType.BigInt).Value=signedRow+400;
                financeSeed.ExecuteNonQuery();
            }
            // PilotSchema declares note NOT NULL. Exercise the explicitly
            // supported nullable note variant only on this fresh synthetic
            // fixture; do not claim this is the restored actual schema32.
            Exec("ALTER TABLE dbo.positions ALTER COLUMN note nvarchar(max) NULL;",tx);
            // Separate document for the order rehearsal: the original SMR
            // fixture must retain one system and its existing expectations.
            using (var order = new SqlCommand("""
                DECLARE @root bigint=(SELECT MIN(id) FROM dbo.systems WHERE contract_id=@doc);
                UPDATE dbo.systems SET [order]=10 WHERE id=@root AND contract_id=@doc;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing reorder root',1;
                INSERT dbo.systems(contract_id,name,[order],parent_id,heading,source_num)
                VALUES(@doc,N'Order child A',20,@root,N'',N''),(@doc,N'Order child B',30,@root,N'',N''),
                      (@doc,N'Order root B',40,NULL,N'',N'');
                IF @@ROWCOUNT<>3 THROW 51007,'Incomplete reorder seed',1;
                DECLARE @section bigint=(SELECT id FROM dbo.systems WHERE contract_id=@doc AND name=N'Order root B');
                INSERT dbo.positions(system_id,name,[order]) VALUES(@section,N'Position root A',10);
                DECLARE @position bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,[order],parent_id)
                    VALUES(@section,N'Position child A',20,@position),(@section,N'Position child B',30,@position),
                          (@section,N'Position root B',40,NULL);
                IF @@ROWCOUNT<>3 THROW 51007,'Incomplete position reorder seed',1;
                """,conn,tx))
            {
                order.Parameters.Add("@doc",SqlDbType.BigInt).Value=reorderContract;
                order.ExecuteNonQuery();
            }
            // Two separately owned legal main documents on different objects.
            // The first has a selected draft, a signed prior act and a peer
            // draft sharing the same ordinary position; the other is signed.
            using (var ks = new SqlCommand("""
                INSERT dbo.agreements(object_id,number) SELECT object_id,number FROM dbo.contracts WHERE id IN (@draft,@signed);
                IF @@ROWCOUNT<>2 THROW 51007,'Missing legal KS fixture',1;
                UPDATE c SET kind=N'main',form=N'',agreement_id=g.id,smr_mode=N'sum'
                FROM dbo.contracts c JOIN dbo.agreements g ON g.object_id=c.object_id AND g.number=c.number
                WHERE c.id IN (@draft,@signed);
                IF @@ROWCOUNT<>2 THROW 51007,'Incomplete legal KS fixture',1;
                UPDATE dbo.contracts SET smr_amount=120,transport_amount=60,pnr_amount=40 WHERE id=@draft;
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                    SELECT id,N'1',CONVERT(date,'20261214'),CONVERT(date,'20261201'),CONVERT(date,'20261214'),
                        CONVERT(bit,CASE WHEN id=@signed THEN 1 ELSE 0 END)
                    FROM dbo.contracts WHERE id IN (@draft,@signed);
                IF @@ROWCOUNT<>2 THROW 51007,'Incomplete KS act fixture',1;
                UPDATE dbo.positions SET qty=10,price=17.5,work_price=0 WHERE id IN (@draftRow,@signedRow);
                IF @@ROWCOUNT<>2 THROW 51007,'Missing KS quantity limit seed',1;
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                    SELECT id,CASE WHEN contract_id=@signed THEN @signedRow ELSE @draftRow END,1,17.5,0
                    FROM dbo.acts WHERE contract_id IN (@draft,@signed);
                IF @@ROWCOUNT<>2 THROW 51007,'Incomplete KS line fixture',1;
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                    VALUES(@draft,N'0',CONVERT(date,'20261130'),CONVERT(date,'20261101'),CONVERT(date,'20261130'),1),
                          (@draft,N'2',CONVERT(date,'20261228'),CONVERT(date,'20261215'),CONVERT(date,'20261228'),0);
                IF @@ROWCOUNT<>2 THROW 51007,'Incomplete multi-act fixture',1;
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                    SELECT id,@draftRow,CASE WHEN number=N'0' THEN 3 ELSE 2 END,17.5,0
                    FROM dbo.acts WHERE contract_id=@draft AND number IN (N'0',N'2');
                IF @@ROWCOUNT<>2 THROW 51007,'Incomplete multi-act quantity fixture',1;
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    SELECT system_id,N'S1 ordinary missing KS line',4,17.5,0,999 FROM dbo.positions WHERE id=@draftRow;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing ordinary unclosed line fixture',1;
                -- A separate ordinary positional document with signed history.
                UPDATE dbo.contracts SET smr_mode=N'pos' WHERE id=@signed;
                UPDATE dbo.positions SET work_price=3.75 WHERE id=@signedRow;
                UPDATE dbo.act_lines SET work_price=3.75 WHERE position_id=@signedRow;
                UPDATE dbo.acts SET smr_amount=3.75 WHERE contract_id=@signed AND number=N'1';
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed,smr_amount)
                    VALUES(@signed,N'2',CONVERT(date,'20261228'),CONVERT(date,'20261215'),CONVERT(date,'20261228'),0,7.5);
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                    SELECT id,@signedRow,2,17.5,3.75 FROM dbo.acts WHERE contract_id=@signed AND number=N'2';
                IF @@ROWCOUNT<>1 THROW 51007,'Missing positional KS fixture',1;
                -- Exercise a graph above the old 32-root limit. These roots
                -- are absent from the editable act, but closed partly in its
                -- signed predecessor; their exact native evidence remains.
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    SELECT p.system_id,N'S1 positional graph '+CONVERT(nvarchar(8),n.i),10,1,0,1000+n.i
                    FROM dbo.positions p CROSS JOIN
                    (SELECT a.i+10*b.i+1 i FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) a(i)
                        CROSS JOIN (VALUES(0),(1),(2),(3),(4)) b(i)) n
                    WHERE p.id=@signedRow;
                IF @@ROWCOUNT<>50 THROW 51007,'Missing larger positional graph fixture',1;
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                    SELECT a.id,p.id,1,1,0 FROM dbo.acts a
                    JOIN dbo.systems s ON s.contract_id=a.contract_id
                    JOIN dbo.positions p ON p.system_id=s.id AND p.name LIKE N'S1 positional graph %'
                    WHERE a.contract_id=@signed AND a.number=N'1';
                IF @@ROWCOUNT<>50 THROW 51007,'Missing signed graph evidence',1;
                """,conn,tx))
            {
                ks.Parameters.Add("@draft",SqlDbType.BigInt).Value=ksContract;
                ks.Parameters.Add("@signed",SqlDbType.BigInt).Value=signedKsContract;
                ks.Parameters.Add("@draftRow",SqlDbType.BigInt).Value=ksRow;
                ks.Parameters.Add("@signedRow",SqlDbType.BigInt).Value=signedKsRow;
                ks.ExecuteNonQuery();
            }
            // Separate linked legal documents: never alter either isolated
            // quantity fixture or the existing rejected linked estimate.
            using(var linkedKs=new SqlCommand("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 linked KS object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.agreements(object_id,number) VALUES(@obj,N'S1-LINKED');
                DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                    VALUES(@obj,N'main',N'S1 linked KS main',N'',N'S1-LINKED',N'14.12.2026',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'');
                DECLARE @main bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,base_contract_id)
                    VALUES(@obj,N'dop',N'S1 linked KS annex',N'',N'1',N'14.12.2026',22,0,0,N'',N'',1,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'1',@main);
                DECLARE @annex bigint=CONVERT(bigint,SCOPE_IDENTITY());
                -- Exercise both non-positional contract calculation modes
                -- with manual act SMR, using the existing linked scenario.
                UPDATE dbo.contracts SET smr_mode=N'systems' WHERE id=@main;
                UPDATE dbo.contracts SET smr_mode=N'percent',smr_percent=20,smr_amount=0,
                    transport_amount=20,pnr_amount=50 WHERE id=@annex;
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@main,N'Linked KS main system',0,N'',N'');
                DECLARE @mainSystem bigint=CONVERT(bigint,SCOPE_IDENTITY());
                UPDATE dbo.systems SET smr_amount=30 WHERE id=@mainSystem;
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@mainSystem,N'Linked KS main root',8,30,0,0);
                DECLARE @mainPos bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@annex,N'Linked KS system',0,N'',N'');
                DECLARE @system bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@system,N'Linked KS root',10,20,0,0);
                DECLARE @pos bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@system,N'Linked KS missing root',4,10,0,1);
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed,pnr_amount)
                    VALUES(@main,N'1.1','20261214','20261201','20261214',0,10),
                          (@annex,N'1.2','20261214','20261201','20261214',0,20),
                          (@annex,N'0','20261130','20261101','20261130',1,5);
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                    SELECT id,@pos,CASE WHEN number=N'0' THEN 3 ELSE 1 END,20,0
                    FROM dbo.acts WHERE contract_id=@annex AND number IN (N'0',N'1.2');
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                    SELECT id,@mainPos,2,30,0 FROM dbo.acts WHERE contract_id=@main AND number=N'1.1';
                """,conn,tx))
                linkedKs.ExecuteNonQuery();
            // Separate existing-row procurement legal main/annex, before guards.
            // Keep the act and ordinary KP fixtures unchanged.
            Exec("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 procurement legal object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.agreements(object_id,number) VALUES(@obj,N'S1-PROC-LEGAL');
                DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                    VALUES(@obj,N'main',N'S1 procurement main',N'',N'S1-PROC-LEGAL',N'14.12.2026',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'');
                DECLARE @main bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,base_contract_id)
                    VALUES(@obj,N'dop',N'S1 procurement annex',N'',N'1',N'14.12.2026',22,0,0,N'',N'',1,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'1',@main);
                DECLARE @annex bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@main,N'Procurement main system',0,N'',N''),(@annex,N'Procurement annex system',0,N'',N'');
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    SELECT id,N'Procurement legal equipment',4,10,0,0 FROM dbo.systems WHERE contract_id IN(@main,@annex);
                INSERT dbo.procurement(position_id,stage)
                    SELECT p.id,N'plan' FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id IN(@main,@annex);
                IF @@ROWCOUNT<>2 THROW 51007,'Missing legal procurement fixtures',1;
                DECLARE @procSystem bigint=(SELECT id FROM dbo.systems WHERE contract_id=@main);
                DECLARE @procRoot bigint=(SELECT id FROM dbo.positions WHERE system_id=@procSystem);
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],parent_id)
                    VALUES(@procSystem,N'Procurement legal component',1,2,0,1,@procRoot);
                DECLARE @component bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],out_of_kp)
                    VALUES(@procSystem,N'Procurement legal extra',1,3,0,2,1);
                DECLARE @extra bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,stage) VALUES(@component,N'plan'),(@extra,N'plan');
                -- Dedicated signed legal main fixture with a root and component.
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 locked legal object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @lockedLegalObj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.agreements(object_id,number) VALUES(@lockedLegalObj,N'S1-PROC-LEGAL-LOCKED');
                DECLARE @lockedAgreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,locked_at,agreement_id,annex_number)
                    VALUES(@lockedLegalObj,N'main',N'S1 locked procurement main',N'',N'S1-PROC-LEGAL-LOCKED',N'14.12.2026',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',1,N'S1 signer',CONVERT(datetime2(7),'2026-12-16T10:00:00'),@lockedAgreement,N'');
                DECLARE @lockedLegalMain bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@lockedLegalMain,N'Locked procurement main system',0,N'',N'');
                DECLARE @lockedLegalSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@lockedLegalSys,N'Locked procurement legal equipment',4,10,0,0);
                DECLARE @lockedLegalRoot bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],parent_id)
                    VALUES(@lockedLegalSys,N'Locked procurement legal component',1,2,0,1,@lockedLegalRoot);
                INSERT dbo.procurement(position_id,supplier_id,source,stage)
                    SELECT p.id,s.id,N'buy',N'plan' FROM dbo.positions p CROSS JOIN dbo.suppliers s
                    WHERE p.system_id=@lockedLegalSys AND s.name=N'S1 fixture supplier';
                IF @@ROWCOUNT<>2 THROW 51007,'Missing locked legal procurement fixture',1;
                """,tx);
            // Dedicated ordinary KP supplier-clear fixture. The two roots
            // and explicit component share a group key but only roots are
            // members of the displayed aggregate; no other fixture is changed.
            Exec("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 material clear object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by)
                    VALUES(@obj,N'kp',N'S1 material clear KP',N'',N'',N'',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'');
                DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@doc,N'S1 material clear section',0,N'',N'');
                DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                    VALUES(@sys,N'S1 clear material',N'шт',1,10,0,0);
                DECLARE @root bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],parent_id)
                    VALUES(@sys,N'S1 clear material',N'шт',1,2,0,1,@root),
                          (@sys,N'S1 clear material',N'шт',1,10,0,2,NULL);
                INSERT dbo.procurement(position_id,supplier_id,source,stage)
                    SELECT p.id,s.id,CASE WHEN p.parent_id IS NULL THEN N'buy' ELSE N'shop' END,N'plan'
                    FROM dbo.positions p CROSS JOIN dbo.suppliers s
                    WHERE p.system_id=@sys AND s.name=N'S1 fixture supplier';
                IF @@ROWCOUNT<>3 THROW 51007,'Missing exact material supplier fixture',1;
                -- Dedicated ordinary position with no procurement row for the
                -- exact absence/no-op supplier clear scenario.
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 absent material supplier object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @absentObj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by)
                    VALUES(@absentObj,N'kp',N'S1 absent material supplier KP',N'',N'',N'',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'');
                DECLARE @absentDoc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@absentDoc,N'S1 absent material supplier section',0,N'',N'');
                DECLARE @absentSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                    VALUES(@absentSys,N'S1 absent material clear',N'шт',1,10,0,0);
                -- Dedicated signed/locked supplier-clear fixture with roots,
                -- a component and an absent procurement row.
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 locked material supplier object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @lockedObj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,locked_at)
                    VALUES(@lockedObj,N'kp',N'S1 locked material clear KP',N'',N'',N'',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',1,N'S1 signer',CONVERT(datetime2(7),'2026-12-16T10:00:00'));
                DECLARE @lockedDoc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@lockedDoc,N'S1 locked material clear section',0,N'',N'');
                DECLARE @lockedSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                    VALUES(@lockedSys,N'S1 locked clear material',N'шт',1,10,0,0);
                DECLARE @lockedRoot bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],parent_id)
                    VALUES(@lockedSys,N'S1 locked clear material',N'шт',1,2,0,1,@lockedRoot),
                          (@lockedSys,N'S1 locked clear material',N'шт',1,10,0,2,NULL),
                          (@lockedSys,N'S1 locked absent material clear',N'шт',1,10,0,3,NULL);
                INSERT dbo.procurement(position_id,supplier_id,source,stage)
                    SELECT p.id,s.id,CASE WHEN p.parent_id IS NULL THEN N'buy' ELSE N'shop' END,N'plan'
                    FROM dbo.positions p CROSS JOIN dbo.suppliers s
                    WHERE p.system_id=@lockedSys AND p.name=N'S1 locked clear material' AND s.name=N'S1 fixture supplier';
                IF @@ROWCOUNT<>3 THROW 51007,'Missing exact locked material supplier fixture',1;
                """,tx);
            // A legal procurement source may have ordinary/rest stage copies.
            // Separate from the unstaged legal financial/act fixtures.
            Exec("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 procurement linked object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.agreements(object_id,number) VALUES(@obj,N'S1-PROC-STAGE');
                DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                    VALUES(@obj,N'main',N'S1 procurement linked main',N'',N'S1-PROC-STAGE',N'14.12.2026',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'');
                DECLARE @main bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,stage_of,stage_no,stage_sum)
                    VALUES(@obj,N'kp',N'S1 procurement linked stage',N'',N'',N'',22,0,0,N'',N'',1,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',NULL,N'',@main,1,NULL);
                DECLARE @stage bigint=CONVERT(bigint,SCOPE_IDENTITY());
                -- AGR10 mapped main/dop only; an old stage can retain NULL.
                INSERT dbo.agreement_migration_links(document_id,agreement_id) VALUES(@main,@agreement);
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@main,N'Procurement linked source system',0,N'',N'');
                DECLARE @sourceSystem bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@sourceSystem,N'Procurement linked valid root',4,10,0,0);
                DECLARE @root bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],parent_id)
                    VALUES(@sourceSystem,N'Procurement linked valid component',1,2,0,1,@root);
                DECLARE @component bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@sourceSystem,N'Procurement linked invalid root',4,10,0,2);
                DECLARE @bad bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,stage) VALUES(@root,N'plan'),(@component,N'plan'),(@bad,N'plan');
                INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                    VALUES(@stage,N'Procurement linked stage system',0,N'',N'',@sourceSystem);
                DECLARE @stageSystem bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],stage_src)
                    VALUES(@stageSystem,N'Procurement linked valid root',2,10,0,0,@root);
                DECLARE @copy bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],parent_id,stage_src)
                    VALUES(@stageSystem,N'Procurement linked valid component',1,2,0,1,@copy,@component);
                INSERT dbo.procurement(position_id,stage) VALUES(@copy,N'plan');
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@stage,N'Procurement wrong stage system',1,N'',N'');
                DECLARE @wrong bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],stage_src)
                    VALUES(@wrong,N'Procurement linked invalid root',2,10,0,0,@bad);

                -- AGR10 preserved multiple applications, blank original
                -- metadata and historic DS with a missing or independent KP base.
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                    VALUES(@obj,N'main',N'S1 procurement AGR10 application',N'',N'',N'',22,0,0,N'',N'',2,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'2');
                DECLARE @application bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by)
                    VALUES(@obj,N'kp',N'S1 procurement AGR10 base KP',N'',N'',N'',22,0,0,N'',N'',3,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'');
                DECLARE @kp bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number,base_contract_id)
                    VALUES(@obj,N'dop',N'S1 procurement AGR10 DS without base',N'',N'',N'',22,0,0,N'',N'',4,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'',NULL),
                    (@obj,N'dop',N'S1 procurement AGR10 DS with KP base',N'',N'3',N'',22,0,0,N'',N'',5,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'',@kp),
                    (@obj,N'dop',N'S1 procurement AGR10 unproved DS',N'',N'4',N'',22,0,0,N'',N'',6,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'',@kp);
                INSERT dbo.agreement_migration_links(document_id,agreement_id)
                    SELECT id,@agreement FROM dbo.contracts WHERE id=@application OR
                    (object_id=@obj AND name IN(N'S1 procurement AGR10 DS without base',N'S1 procurement AGR10 DS with KP base'));
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    SELECT id,N'AGR10 procurement system',0,N'',N'' FROM dbo.contracts
                    WHERE object_id=@obj AND name LIKE N'S1 procurement AGR10%' AND kind<>N'kp';
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    SELECT id,N'AGR10 existing procurement',1,10,0,0 FROM dbo.systems WHERE name=N'AGR10 procurement system';
                INSERT dbo.procurement(position_id,stage)
                    SELECT id,N'plan' FROM dbo.positions WHERE name=N'AGR10 existing procurement';
                """,tx);
            // Material supplier stage-copy fixtures: local scalar clear on derived
            // stage documents and their genuine source rows (KP and legal forms).
            Exec("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 stage supplier KP object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N''),
                          (N'S1 stage supplier legal object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N''),
                          (N'S1 stage supplier invalid object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @kpObj bigint=(SELECT id FROM dbo.objects WHERE name=N'S1 stage supplier KP object');
                DECLARE @legalObj bigint=(SELECT id FROM dbo.objects WHERE name=N'S1 stage supplier legal object');
                DECLARE @badObj bigint=(SELECT id FROM dbo.objects WHERE name=N'S1 stage supplier invalid object');
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by)
                    VALUES(@kpObj,N'kp',N'S1 stage supplier KP',N'',N'',N'',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'');
                DECLARE @kpFull bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@kpFull,N'S1 stage supplier KP system',0,N'',N'');
                DECLARE @kpSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                    VALUES(@kpSys,N'S1 stage supplier root',N'шт',10,2,0,0);
                DECLARE @kpRoot bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],parent_id)
                    VALUES(@kpSys,N'S1 stage supplier root',N'шт',1,1,0,1,@kpRoot);
                DECLARE @kpComp bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,supplier_id,source,stage)
                    SELECT p.id,s.id,CASE WHEN p.parent_id IS NULL THEN N'buy' ELSE N'shop' END,N'plan'
                    FROM dbo.positions p CROSS JOIN dbo.suppliers s
                    WHERE p.id IN(@kpRoot,@kpComp) AND s.name=N'S1 fixture supplier';
                IF @@ROWCOUNT<>2 THROW 51007,'Missing KP stage supplier source procurement',1;
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,stage_of,stage_no,stage_sum)
                    VALUES(@kpObj,N'kp',N'S1 stage supplier KP copy',N'',N'',N'',22,0,0,N'',N'',1,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@kpFull,1,NULL);
                DECLARE @kpStage bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                    VALUES(@kpStage,N'S1 stage supplier KP system',0,N'',N'',@kpSys);
                DECLARE @kpStageSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],stage_src)
                    VALUES(@kpStageSys,N'S1 stage supplier root',N'шт',2,2,0,0,@kpRoot);
                DECLARE @kpStageRoot bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],parent_id,stage_src)
                    VALUES(@kpStageSys,N'S1 stage supplier root',N'шт',1,1,0,1,@kpStageRoot,@kpComp);
                DECLARE @kpStageComp bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,supplier_id,source,stage)
                    SELECT p.id,s.id,CASE WHEN p.parent_id IS NULL THEN N'buy' ELSE N'shop' END,N'plan'
                    FROM dbo.positions p CROSS JOIN dbo.suppliers s
                    WHERE p.id IN(@kpStageRoot,@kpStageComp) AND s.name=N'S1 fixture supplier';
                IF @@ROWCOUNT<>2 THROW 51007,'Missing KP stage supplier copy procurement',1;
                INSERT dbo.agreements(object_id,number) VALUES(@legalObj,N'S1-STAGE-SUPPLIER');
                DECLARE @legalAgreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                    VALUES(@legalObj,N'main',N'S1 stage supplier legal main',N'',N'S1-STAGE-SUPPLIER',N'14.12.2026',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@legalAgreement,N'');
                DECLARE @legalMain bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.agreement_migration_links(document_id,agreement_id) VALUES(@legalMain,@legalAgreement);
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,locked_at,agreement_id,annex_number,stage_of,stage_no,stage_sum)
                    VALUES(@legalObj,N'kp',N'S1 stage supplier legal copy',N'',N'',N'',22,0,0,N'',N'',1,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',1,N'S1 signer',CONVERT(datetime2(7),'2026-12-16T10:00:00'),
                    @legalAgreement,N'',@legalMain,1,NULL);
                DECLARE @legalStage bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@legalMain,N'S1 stage supplier legal system',0,N'',N'');
                DECLARE @legalSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                    VALUES(@legalSys,N'S1 stage supplier legal root',N'шт',10,2,0,0);
                DECLARE @legalRoot bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],parent_id)
                    VALUES(@legalSys,N'S1 stage supplier legal root',N'шт',1,1,0,1,@legalRoot);
                DECLARE @legalComp bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,supplier_id,source,stage)
                    SELECT p.id,s.id,CASE WHEN p.parent_id IS NULL THEN N'buy' ELSE N'shop' END,N'plan'
                    FROM dbo.positions p CROSS JOIN dbo.suppliers s
                    WHERE p.id IN(@legalRoot,@legalComp) AND s.name=N'S1 fixture supplier';
                IF @@ROWCOUNT<>2 THROW 51007,'Missing legal stage supplier source procurement',1;
                INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                    VALUES(@legalStage,N'S1 stage supplier legal system',0,N'',N'',@legalSys);
                DECLARE @legalStageSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],stage_src)
                    VALUES(@legalStageSys,N'S1 stage supplier legal root',N'шт',2,2,0,0,@legalRoot);
                DECLARE @legalStageRoot bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],parent_id,stage_src)
                    VALUES(@legalStageSys,N'S1 stage supplier legal root',N'шт',1,1,0,1,@legalStageRoot,@legalComp);
                DECLARE @legalStageComp bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,supplier_id,source,stage)
                    SELECT p.id,s.id,CASE WHEN p.parent_id IS NULL THEN N'buy' ELSE N'shop' END,N'plan'
                    FROM dbo.positions p CROSS JOIN dbo.suppliers s
                    WHERE p.id IN(@legalStageRoot,@legalStageComp) AND s.name=N'S1 fixture supplier';
                IF @@ROWCOUNT<>2 THROW 51007,'Missing legal stage supplier copy procurement',1;
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by)
                    VALUES(@badObj,N'kp',N'S1 stage supplier invalid KP',N'',N'',N'',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'');
                DECLARE @badFull bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@badFull,N'S1 stage supplier invalid system',0,N'',N'');
                DECLARE @badSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                    VALUES(@badSys,N'S1 stage supplier invalid root',N'шт',10,2,0,0);
                DECLARE @badSrc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,supplier_id,source,stage)
                    SELECT @badSrc,s.id,N'buy',N'plan' FROM dbo.suppliers s WHERE s.name=N'S1 fixture supplier';
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,stage_of,stage_no,stage_sum)
                    VALUES(@badObj,N'kp',N'S1 stage supplier wrong copy',N'',N'',N'',22,0,0,N'',N'',1,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@badFull,1,NULL);
                DECLARE @wrongStage bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@wrongStage,N'S1 stage supplier wrong system',0,N'',N'');
                DECLARE @wrongSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order],stage_src)
                    VALUES(@wrongSys,N'S1 stage supplier wrong root',N'шт',2,2,0,0,@badSrc);
                DECLARE @wrongCopy bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,supplier_id,source,stage)
                    SELECT @wrongCopy,s.id,N'buy',N'plan' FROM dbo.suppliers s WHERE s.name=N'S1 fixture supplier';
                """,tx);
            // Independent stage group, before business guards. No changes to
            // existing ordinary estimate or legal KS fixture identities.
            Exec("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 stage object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by)
                    VALUES(@obj,N'kp',N'S1 stage parent',N'',N'',N'',22,7,8,N'',N'',0,
                    SYSUTCDATETIME(),N'percent',5,N'',N'',0,N'',N'',0,N'',0,N'');
                DECLARE @full bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,stage_of,stage_no,stage_sum)
                    VALUES
                    (@obj,N'kp',N'S1 stage parent — One',N'',N'',N'',22,10,2,N'',N'',1,SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@full,1,NULL),
                    (@obj,N'kp',N'S1 stage parent — Two',N'',N'',N'',22,20,3,N'',N'',2,SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@full,2,NULL),
                    (@obj,N'kp',N'S1 stage parent — Locked',N'',N'',N'',22,30,4,N'',N'',3,SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',1,N'',@full,3,NULL),
                    (@obj,N'kp',N'Остаток',N'',N'',N'',22,40,5,N'',N'',4,SYSUTCDATETIME(),N'sum',0,N'',N'',1,N'',N'',0,N'',0,N'',@full,4,NULL);
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@full,N'S1 stage system',0,N'',N'');
                DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@sys,N'S1 stage source',10,2,0,0);
                DECLARE @src bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num,stage_sys_src)
                    SELECT id,N'S1 stage system',0,N'',N'',@sys FROM dbo.contracts
                    WHERE stage_of=@full AND stage_no IN (1,2,4);
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order],stage_src)
                    SELECT sy.id,N'S1 stage source',CASE s.stage_no WHEN 1 THEN 2 WHEN 2 THEN 3 ELSE 5 END,2,0,0,@src
                    FROM dbo.systems sy JOIN dbo.contracts s ON s.id=sy.contract_id
                    WHERE s.stage_of=@full AND sy.stage_sys_src=@sys;
                IF @@ROWCOUNT<>3 THROW 51007,'Missing stage allocation evidence',1;
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by)
                    VALUES(@obj,N'kp',N'S1 creation parent',N'',N'',N'',22,100,20,N'',N'',5,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',10,N'',0,N'');
                DECLARE @create bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@create,N'S1 creation system',0,N'',N'');
                DECLARE @createSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@createSys,N'S1 creation source',10,2,0,0);
                DECLARE @createSrc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,parent_id,name,qty,price,work_price,[order])
                    VALUES(@createSys,@createSrc,N'S1 creation component',4,1,0,1);
                """, tx);
            if (kpArchiveFixture)
            {
                // Use the ordinary stage/remainder creation kernels before the
                // synthetic fixture installs guards, not invented rest rows.
                using var rootRead = new SqlCommand("SELECT id FROM dbo.contracts WHERE name=N'S1 creation parent';", conn, tx);
                var archiveRestRoot = SqlInteger.RequireInt64(rootRead.ExecuteScalar()!);
                _ = SqlServerStages.ApplyCreateStage(conn, tx, archiveRestRoot);
                _ = SqlServerStages.ApplyCreateRest(conn, tx, archiveRestRoot);
            }
            // Exact text originals for the owned history rehearsal, before guards.
            using (var notes = new SqlCommand("""
                UPDATE dbo.positions SET note=CASE id
                    WHEN @first THEN N'  original '+NCHAR(9)+NCHAR(13)+NCHAR(10)
                    WHEN @second THEN N'' ELSE NULL END
                WHERE id IN (@first,@second,@third);
                """,conn,tx))
            {
                notes.Parameters.Add("@first",SqlDbType.BigInt).Value=row+20;
                notes.Parameters.Add("@second",SqlDbType.BigInt).Value=row+21;
                notes.Parameters.Add("@third",SqlDbType.BigInt).Value=row+22;
                Check(notes.ExecuteNonQuery()==3,"Missing exact history seed rows.");
            }
            // Isolated form-rule dependency fixture. Keep ordinary and stage documents unchanged.
            Exec("""
                INSERT dbo.tags([key],name,rules) VALUES(N'kp',N'S1 basis form',N'{"basis":true}');
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 basis object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'kp',N'');
                DECLARE @basisObject bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by)
                    VALUES(@basisObject,N'kp',N'S1 basis document',N'',N'',N'',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'kp',N'',0,N'',0,N'');
                DECLARE @basisDocument bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@basisDocument,N'S1 basis section',0,N'',N'');
                DECLARE @basisSystem bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,qty,price,work_price,[order])
                    VALUES(@basisSystem,N'S1 basis row',1,2,0,0);
                """,tx);
            // History predates the protocol. Seed before guard installation,
            // in a dedicated legal draft rather than modifying another case.
            using (var history=new SqlCommand("""
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,
                    archived,form,works_start)
                    VALUES(N'S1 exact extra object',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @obj bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.agreements(object_id,number) VALUES(@obj,N'S1-EXTRA-NATIVE');
                DECLARE @agreement bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,agreement_id,annex_number)
                    VALUES(@obj,N'main',N'S1 exact extra history',N'',N'S1-EXTRA-NATIVE',N'14.12.2026',22,0,0,N'',N'',0,
                    SYSUTCDATETIME(),N'sum',0,N'',N'',0,N'',N'',0,N'',0,N'',@agreement,N'');
                DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                    VALUES(@doc,N'S1 extra history section',0,N'',N'');
                DECLARE @system bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.acts(contract_id,number,[date],period_from,period_to,signed)
                    VALUES(@doc,N'1',CONVERT(date,'20261214'),CONVERT(date,'20261201'),CONVERT(date,'20261214'),0);
                DECLARE @act bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,[order],out_of_kp)
                    VALUES(@system,N'  S1 historical  ',N' шт ',2,@positionPrice,0,1);
                DECLARE @pos bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.act_lines(act_id,position_id,qty,price,work_price)
                    VALUES(@act,@pos,2,@linePrice,0);
                """,conn,tx))
            {
                history.Parameters.Add("@positionPrice",SqlDbType.Float).Value=Math.BitIncrement(12.5d);
                history.Parameters.Add("@linePrice",SqlDbType.Float).Value=Math.BitIncrement(11.25d);
                history.ExecuteNonQuery();
            }
            if(stageTrashFixture) stageTrashSeed=SqlSchema32StageTrashChecks.Seed(conn,tx,nonce);
            Exec(SqlWriteProtocolSchema.JournalDdl, tx);
            Exec("ALTER TABLE dbo.gmc_write_operations ENABLE CHANGE_TRACKING;", tx);
            tx.Commit();
        }
        // The journal table itself establishes a protocol footprint. The legacy
        // revision API must refuse it, even before adapters are installed.
        // On this disposable, nonce-bound fixture only, observe the existing
        // revision sentinel to prove scoped writers never change it. This is
        // not an admission/preflight for business operations.
        string ReadLegacyRevisionWitness()
        {
            using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            using var cmd = new SqlCommand(SqlServerDatabase.RevisionSql, conn, tx);
            var witness = cmd.ExecuteScalar();
            tx.Rollback();
            return witness as string ?? throw new InvalidOperationException("Missing native legacy revision fixture sentinel.");
        }
        var rev = ReadLegacyRevisionWitness();
        var materialSupplierFixture = SqlSchema32MaterialSupplierCreateChecks.Enabled || stagedWorkbookFixture;
        var systemCreateFixture = stageTrashFixture || materialUnitFixture || materialSupplierFixture || SqlSchema32SystemCreateChecks.Enabled;
        var contractHeaderFixture = SqlSchema32ContractHeaderChecks.Enabled;
        var epoch = firstReceiptFixture
            ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32FirstReceiptFixture(cs, nonce)
            : materialUnitFixture
            ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32MaterialComponentUnitFixture(cs, nonce)
            : objectArchiveFixture
            ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32ObjectArchiveFixture(cs, nonce)
            : kpArchiveFixture
            ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32KpArchiveFixture(cs, nonce)
            : materialSupplierFixture
            ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32MaterialSupplierCreateFixture(cs, nonce)
            : systemCreateFixture
                ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32SystemCreateFixture(cs, nonce)
            : contractHeaderFixture
                ? SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32ContractHeaderFixture(cs, nonce)
                : SqlWriteProtocolFixtureInstaller.InstallOwnedSchema32Fixture(cs, nonce);
        Check(Equals(Scalar("SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE enabled=1"),0),
            "Fixture installer must leave note admission disabled.");
        using (var installed = new SqlCommand("SELECT kind FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=0", conn))
        using (var reader = installed.ExecuteReader())
        {
            var actual = new HashSet<string>(StringComparer.Ordinal);
            while (reader.Read()) Check(actual.Add(reader.GetString(0)), "Duplicate installed fixture kind.");
            var expected = SqlWriteProtocolAdmission.Fixture32Kinds;
            if (firstReceiptFixture)
                expected = expected.Append(SqlServerProcurement.OwnedFirstReceipt.FixtureKind);
            if (contractHeaderFixture || systemCreateFixture)
                expected = expected.Append(SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind);
            if (systemCreateFixture)
                expected = expected.Append(SqlSectionCreateCommand.FixtureKind);
            if (materialUnitFixture)
                expected = expected.Append(SqlMaterialComponentUnitCommand.FixtureKind);
            if (materialSupplierFixture)
                expected = expected.Append(SqlMaterialSupplierCreateCommand.FixtureKind);
            if (kpArchiveFixture)
                expected = expected.Append(SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind);
            if (objectArchiveFixture)
                expected = expected.Append(SqlServerWorkspace.SqlObjectArchiveCommand.FixtureKind);
            Check(actual.SetEquals(expected), "Installed fixture kind set does not match executor admission.");
        }
        if (archivedAttachmentReadOnly)
            return [SqlSchema32FileChecks.RunArchivedReadOnly(cs,nonce,filesFixture,requireEmptyJournal:true)];
        if (agreementSubjectObject is { } subjectObject)
            return [SqlSchema32AgreementSubjectChecks.Run(cs, nonce, conn, subjectObject)];
        var legacyRefused = false;
        try { SqlWriteClientAdmission.RequireLegacyWorkspace(conn); }
        catch (InvalidOperationException) { legacyRefused = true; }
        Check(legacyRefused, "Legacy startup admitted the schema32 protocol.");
        try
        {
            using var legacy = SqlServerDatabase.Open(cs);
            throw new Exception("Ordinary schema32 opener accepted the synthetic catalog.");
        }
        catch (InvalidOperationException) { }
        // A direct legacy UPDATE must also be refused by server guards,
        // even if an old executable never performs the new startup check.
        try
        {
            using var raw = new SqlCommand("UPDATE dbo.positions SET note=N'legacy bypass' WHERE id=@row;", conn);
            raw.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
            raw.ExecuteNonQuery();
            throw new Exception("Server guard admitted a legacy write.");
        }
        catch (SqlException ex) when (ex.Number == 51005) { }
        Pass("s1_schema32_note_fixture_installs_disabled_and_refuses_legacy_startup_and_dml");
        if(responsibleSeed is {} responsible)
        {
            Pass(SqlSchema32BulkResponsibleFixture.EnableAndVerify(conn,nonce,epoch,responsible));
            Check(ReadLegacyRevisionWitness()==rev,"Responsible fixture preparation changed legacy sentinel.");
            return results.ToArray();
        }
        if (firstReceiptSeed is { } firstReceipt)
        {
            foreach (var scenario in SqlSchema32FirstReceiptChecks.Run(cs, nonce, firstReceipt)) Pass(scenario);
            return results.ToArray();
        }

        if(stageTrashSeed is { } stageTrash)
        {
            foreach(var scenario in SqlSchema32StageTrashChecks.Run(cs,nonce,epoch,stageTrash)) Pass(scenario);
            return results.ToArray();
        }

        if (stagedWorkbookSeed is { } stagedWorkbook)
        {
            foreach (var scenario in SqlSummaryWorkbookStageChecks.Run(cs,nonce,conn,stagedWorkbook)) results.Add(scenario);
            return results.ToArray();
        }

        if (objectArchiveSeed is { } folder)
        {
            var owner = Guid.NewGuid();
            var id = folder.ObjectId;
            var kind = SqlServerWorkspace.SqlObjectArchiveCommand.FixtureKind;
            (SqlWriteFeedCursor Cursor, GmcSmeta.Core.Domain.ObjectRow Object,
                List<GmcSmeta.Core.Domain.DocRow> Documents) Read() =>
                SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, t, token) =>
                {
                    var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(c, t, token);
                    var current = GmcSmeta.Core.Domain.Workspace.ReadOwnedNavigationProjection(c, t, token);
                    return (Cursor: cursor, Object: current.Objects.Single(o => o.Id == id),
                        Documents: current.Documents.Where(d => d.ObjectId == id).OrderBy(d => d.Id).ToList());
                }, default).GetAwaiter().GetResult();

            SqlServerWorkspace.SqlObjectArchiveCommand CaptureObjectArchive(SqlServerWorkspace.SqlObjectArchiveCommand.Action action, int? year = null)
            {
                var current = Read();
                var basis = SqlServerWorkspace.SqlObjectArchiveCommand.CaptureAsync(cs, nonce, current.Cursor, current.Object)
                    .GetAwaiter().GetResult();
                return new(nonce, basis, action, year, Guid.NewGuid(), owner);
            }

            var before = Read();
            var annex = before.Documents.Single(d => d.Kind == "main");
            var ds = before.Documents.Where(d => d.Kind == "dop").ToArray();
            Check(annex.Locked && annex.LegalIdentity is { AgreementId: > 0, AnnexNumber: "A-01" } &&
                ds.Length == 2 && ds.Count(d => d.Locked) == 1 && ds.All(d => d.BaseContractId == annex.Id &&
                    d.LegalIdentity?.AgreementId == annex.LegalIdentity?.AgreementId) &&
                before.Documents.Any(d => d.Kind == "kp"), "Missing signed appendix/DS pair or unrelated KP.");
            var legalCard = annex.LegalIdentity?.AgreementId ?? throw new InvalidOperationException("Missing archive legal owner.");
            var protectedGroup = SqlObjectArchiveFamilyChecks.ReadProtectedGroup(conn, nonce, id, folder.OtherObjectId, legalCard);
            void RequireGroupUnchanged() => Check(protectedGroup.SequenceEqual(
                SqlObjectArchiveFamilyChecks.ReadProtectedGroup(conn, nonce, id, folder.OtherObjectId, legalCard)),
                "Archive changed native protected documents, KS, legal/file evidence or a foreign object.");
            Exec("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=N'" + kind + "';");
            try
            {
                var archive = CaptureObjectArchive(SqlServerWorkspace.SqlObjectArchiveCommand.Action.Archive);
                var staleObjectArchive = CaptureObjectArchive(SqlServerWorkspace.SqlObjectArchiveCommand.Action.Archive);
                SqlObjectArchiveFamilyChecks.RequireTerminalRollback(conn, nonce, archive, annex.Id);
                RequireGroupUnchanged();
                Pass("s1_schema32_object_archive_signed_special_annex_terminal_rollback");
                var archived = SqlWriteExecutor.Execute(cs, archive.Intent, archive);
                _ = SqlWriteReceipt.RequireConfirmed(owner, archive.Intent, archived);
                Check(Read().Object.Archived && Read().Documents.SequenceEqual(before.Documents),
                    "Folder archive changed member data or failed to hide the owner.");
                RequireGroupUnchanged();
                Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, archive.Intent).AlreadyRecorded &&
                    SqlWriteExecutor.Execute(cs, staleObjectArchive.Intent, staleObjectArchive).State == SqlWriteExecutionState.Rejected,
                    "Unknown-result journal proof or competing archive was not exact.");
                var year = CaptureObjectArchive(SqlServerWorkspace.SqlObjectArchiveCommand.Action.Year, archive.PlannedDate!.Value.Year - 1);
                _ = SqlWriteReceipt.RequireConfirmed(owner, year.Intent, SqlWriteExecutor.Execute(cs, year.Intent, year));
                Check(Read().Object.ArchivedOn.StartsWith(year.PlannedDate!.Value.Year.ToString(
                    System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal), "Archive year was not published.");
                RequireGroupUnchanged();
                var restore = CaptureObjectArchive(SqlServerWorkspace.SqlObjectArchiveCommand.Action.Restore);
                var restoredAck = SqlWriteExecutor.Execute(cs, restore.Intent, restore);
                _ = SqlWriteReceipt.RequireConfirmed(owner, restore.Intent, restoredAck);
                Check(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, t, token) =>
                    restore.IsPublished(c, t, owner, restoredAck, token), default).GetAwaiter().GetResult(),
                    "Object archive restore did not prove native SQL NULL.");
                var restoredObjectArchive = Read();
                Check(!restoredObjectArchive.Object.Archived && restoredObjectArchive.Object.ArchivedOn == "" &&
                    restoredObjectArchive.Documents.SequenceEqual(before.Documents) && ReadLegacyRevisionWitness() == rev,
                    "Object restore changed document data or the legacy revision.");
                RequireGroupUnchanged();
                Pass("s1_schema32_object_archive_year_restore_signed_child_and_journal");
                Pass("s1_schema32_object_archive_signed_special_annex_paired_ds_preserved");
            }
            finally { Exec("UPDATE dbo.gmc_write_adapters SET enabled=0 WHERE kind=N'" + kind + "';"); }
            return results.ToArray();
        }

        if (kpArchiveFixture)
        {
            var owner = Guid.NewGuid();
            var staleWriterSession = Guid.NewGuid();
            var archiveOriginal = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, t, token) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(c, t, token);
                var document = GmcSmeta.Core.Domain.Workspace.ReadDocumentMetadata(c, contract, token, t)
                    ?? throw new InvalidOperationException("Missing ordinary KP fixture.");
                return (Cursor: cursor, Document: document);
            }, default).GetAwaiter().GetResult();
            var basis = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(contract, row)])[0];
            var note = SqlSchema32NoteCommand.Create(nonce, basis, Guid.NewGuid(), staleWriterSession, "Must not edit archived KP");
            Exec("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind IN(N'" +
                SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind + "',N'" + SqlSchema32NoteCommand.CommandKind + "');");
            try
            {
                void CheckMarkerWriteWithNoCount(SqlServerWorkspace.SqlKpArchiveCommand command)
                {
                    var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
                    using var originalSetting = new SqlCommand("SELECT @@OPTIONS & 512;", conn);
                    var noCount = SqlInteger.RequireInt32(originalSetting.ExecuteScalar()) != 0;
                    using var trial = conn.BeginTransaction(IsolationLevel.ReadCommitted);
                    try
                    {
                        SqlWriteClientAdmission.RequireOwnedFixture(conn, trial, nonce);
                        var prior = SqlWritePreparation.Read(conn, trial, prepared.ExecutionScope, command.Intent,
                            admitMissing: true, schema32FixtureNonce: nonce);
                        Check(prior.State == SqlWriteJournalState.NotRecorded, "Trial marker operation already existed.");
                        Exec("SET NOCOUNT ON;", trial);
                        var receipt = command.ApplyAndRecord(conn, trial, command.Intent);
                        Check(receipt.Changes.Single().After.Equals(command.Intent.Changes.Single().Desired) &&
                            SqlWriteReceiptStore.Lookup(conn, trial, command.Intent).State == SqlWriteJournalState.Recorded,
                            "NOCOUNT suppressed exact marker proof or provisional receipt.");
                    }
                    finally
                    {
                        trial.Rollback();
                        Exec(noCount ? "SET NOCOUNT ON;" : "SET NOCOUNT OFF;");
                    }
                }
                var archive = SqlServerWorkspace.SqlKpArchiveCommand.CaptureAsync(cs, nonce, archiveOriginal.Cursor,
                    archiveOriginal.Document, Guid.NewGuid(), owner).GetAwaiter().GetResult();
                // A peer/native marker insertion must refuse the captured
                // absent marker without overwriting the intervening owner.
                using (var drift = conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    var prepared = SqlWriteExecutor.Prepare(archive.Intent, archive);
                    SqlWriteClientAdmission.RequireOwnedFixture(conn, drift, nonce);
                    _ = SqlWritePreparation.Read(conn, drift, prepared.ExecutionScope, archive.Intent,
                        admitMissing: true, schema32FixtureNonce: nonce);
                    using var insertPeer = new SqlCommand("INSERT dbo.meta ([key],[value]) VALUES (@key,@marker);", conn, drift);
                    insertPeer.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value =
                        "gmc_kp_archived:" + archive.DocumentId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    insertPeer.Parameters.Add("@marker", SqlDbType.NVarChar, 32).Value = "2026-12-24 peer";
                    insertPeer.ExecuteNonQuery();
                    try
                    {
                        _ = archive.ApplyAndRecord(conn, drift, archive.Intent);
                        throw new InvalidOperationException("Archive accepted an intervening native marker.");
                    }
                    catch (SqlWriteDependencyException)
                    {
                        Check(SqlWriteReceiptStore.Lookup(conn, drift, archive.Intent).State == SqlWriteJournalState.NotRecorded,
                            "Archive with a stale marker wrote a receipt before aborting.");
                    }
                    finally { drift.Rollback(); }
                }
                CheckMarkerWriteWithNoCount(archive);
                var result = SqlWriteExecutor.Execute(cs, archive.Intent, archive);
                _ = SqlWriteReceipt.RequireConfirmed(owner, archive.Intent, result);
                var exactMarker = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, t, token) =>
                    archive.IsPublishedMarker(c, t, GmcSmeta.Core.Domain.Workspace.ReadDocumentMetadata(c, contract, token, t),
                        owner, result, token), default).GetAwaiter().GetResult();
                Check(exactMarker, "Archived KP marker did not read back exactly.");
                Check(SqlWriteExecutor.Execute(cs, note.Intent, note).State == SqlWriteExecutionState.Rejected,
                    "A prepared peer note wrote to an archived KP.");
                Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, archive.Intent).AlreadyRecorded,
                    "Archive confirmation did not reconcile by journal.");
                Check(ReadLegacyRevisionWitness() == rev, "Archive changed the global revision.");
                GmcSmeta.Core.Domain.DocRow? ReadHistorical(SqlConnection c, SqlTransaction t, CancellationToken token) =>
                    GmcSmeta.Core.Domain.Workspace.ReadDocumentMetadata(c, otherContract, token, t);
                var historical = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, t, token) =>
                    (Cursor: SqlFeedSnapshot.CaptureSchema32ReadCursor(c, t, token),
                     Document: ReadHistorical(c, t, token) ?? throw new InvalidOperationException("Missing linked archived KP."),
                     Parent: GmcSmeta.Core.Domain.Workspace.ReadDocumentMetadata(c, structuralContract, token, t)
                        ?? throw new InvalidOperationException("Missing linked archived KP parent.")),
                    default).GetAwaiter().GetResult();
                Check(historical.Document.IsKpArchived && historical.Document.BaseContractId == structuralContract &&
                    historical.Document.KpArchivedOn == historicalKpMarker[..32],
                    "Historical restore fixture is not the expected linked archived KP.");
                var selectedHistorical = SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(
                    historical.Document, [historical.Document, historical.Parent]);
                Check(selectedHistorical is { Length: 0 }, "UI gate refused the valid native historical owner.");
                SqlServerWorkspace.SqlKpArchiveCommand CaptureRestore(Guid session)
                {
                    try
                    {
                        return SqlServerWorkspace.SqlKpArchiveCommand.CaptureAsync(cs, nonce, historical.Cursor,
                            historical.Document, Guid.NewGuid(), session, stages: selectedHistorical).GetAwaiter().GetResult();
                    }
                    catch (SqlWriteDependencyException error) when (error.Data["HistoricalLinkGuard"] is string)
                    {
                        Console.Error.WriteLine("Historical link guard: " + (string)error.Data["HistoricalLinkGuard"]!);
                        throw;
                    }
                }
                var restore = CaptureRestore(owner);
                var staleRestore = CaptureRestore(staleWriterSession);
                SqlKpHistoricalArchiveChecks.CheckStaleOwners(conn, nonce, restore, historical.Parent.Id, contract,
                    historical.Document.LegalIdentity?.AgreementId ?? throw new InvalidOperationException("Missing legal owner."));
                Pass("s1_schema32_kp_historical_link_stale_native_parent_card_refusal");
                CheckMarkerWriteWithNoCount(restore);
                using (var faultTx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    var prepared = SqlWriteExecutor.Prepare(restore.Intent, restore);
                    SqlWriteClientAdmission.RequireOwnedFixture(conn, faultTx, nonce);
                    _ = SqlWritePreparation.Read(conn, faultTx, prepared.ExecutionScope, restore.Intent,
                        admitMissing: true, schema32FixtureNonce: nonce);
                    using var fault = new SqlCommand($"""
                        CREATE TRIGGER dbo.s1_fixture_kp_restore_journal_fault
                        ON dbo.gmc_write_operations AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            INSERT dbo.meta ([key],[value])
                            VALUES (N'gmc_kp_archived:{otherContract.ToString(System.Globalization.CultureInfo.InvariantCulture)}',N'2026-12-25 late peer');
                        END;
                        """, conn, faultTx);
                    fault.ExecuteNonQuery();
                    try
                    {
                        _ = restore.ApplyAndRecord(conn, faultTx, restore.Intent);
                        throw new InvalidOperationException("Restore accepted a re-created native marker.");
                    }
                    catch (DBConcurrencyException)
                    {
                        Check(SqlWriteReceiptStore.Lookup(conn, faultTx, restore.Intent).State == SqlWriteJournalState.Recorded,
                            "Restore fault was not caught after recording the provisional receipt.");
                    }
                    catch (SqlException error) when (error.Number == 51005 &&
                        error.Message.Contains("Missing operation ownership or terminal operation", StringComparison.Ordinal))
                    { } // The exact terminal business guard can refuse before the postimage read.
                    finally { faultTx.Rollback(); }
                }
                var restoreAck = SqlWriteExecutor.Execute(cs, restore.Intent, restore);
                var confirmed = SqlWriteReceipt.RequireConfirmed(owner, restore.Intent, restoreAck);
                Check(Equals(confirmed.Changes.Single().Before.Value, historicalKpMarker) &&
                    confirmed.Changes.Single().After.Value is null, "Restore lost exact historical marker bytes.");
                Check(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, t, token) =>
                {
                    var current = ReadHistorical(c, t, token);
                    return current == (historical.Document with { KpArchivedOn = "" }) &&
                        GmcSmeta.Core.Domain.Workspace.ReadDocumentMetadata(c, structuralContract, token, t) == historical.Parent &&
                        restore.IsPublishedMarker(c, t, current, owner, restoreAck, token);
                }, default).GetAwaiter().GetResult(), "Restore did not remove the marker and preserve the original document.");
                Check(SqlWriteExecutor.Execute(cs, staleRestore.Intent, staleRestore).State == SqlWriteExecutionState.Rejected,
                    "A stale second restore was accepted after physical deletion.");
                Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, restore.Intent).AlreadyRecorded &&
                    ReadLegacyRevisionWitness() == rev, "Restore did not reconcile by journal without changing meta.rev.");
                Pass("s1_schema32_kp_restore_historical_link_exact_marker_terminal_absence_and_stale_peer");
                Pass("s1_schema32_kp_archive_exact_marker_receipt_and_stale_peer_refusal");
                Pass("s1_schema32_kp_archive_restore_nocount_provisional_rollback");
                foreach (var withRest in new[] { false, true })
                {
                    var groupRoot = SqlInteger.RequireInt32(Scalar(withRest
                        ? "SELECT id FROM dbo.contracts WHERE name=N'S1 creation parent';"
                        : "SELECT id FROM dbo.contracts WHERE name=N'S1 stage supplier KP';")!);
                    var groupStage = SqlInteger.RequireInt32(Scalar(
                        $"SELECT id FROM dbo.contracts WHERE stage_of={groupRoot} AND stage_rest=0;")!);
                    var groupRest = withRest ? SqlInteger.RequireInt32(Scalar(
                        $"SELECT id FROM dbo.contracts WHERE stage_of={groupRoot} AND stage_rest=1;")!) : (int?)null;
                    var groupIds = new[] { groupRoot, groupStage }.Concat(groupRest is int restId ? [restId] : []).Order().ToArray();
                    (SqlWriteFeedCursor Cursor, GmcSmeta.Core.Domain.DocRow[] Rows) ReadArchiveGroup() =>
                        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, t, token) =>
                            (SqlFeedSnapshot.CaptureSchema32ReadCursor(c, t, token),
                             groupIds.Select(id => GmcSmeta.Core.Domain.Workspace.ReadDocumentMetadata(c, id, token, t)
                                ?? throw new InvalidOperationException("Missing KP/stage fixture.")).ToArray()),
                            default).GetAwaiter().GetResult();
                    SqlServerWorkspace.SqlKpArchiveCommand CaptureGroup(
                        (SqlWriteFeedCursor Cursor, GmcSmeta.Core.Domain.DocRow[] Rows) value, Guid session) =>
                        SqlServerWorkspace.SqlKpArchiveCommand.CaptureAsync(cs, nonce, value.Cursor,
                            value.Rows.Single(d => d.Id == groupRoot), Guid.NewGuid(), session,
                            stages: value.Rows.Where(d => d.Id != groupRoot).ToArray()).GetAwaiter().GetResult();
                    var groupBefore = ReadArchiveGroup();
                    var groupArchive = CaptureGroup(groupBefore, owner);
                    var peerArchive = CaptureGroup(groupBefore, staleWriterSession);
                    Check(groupArchive.IsGroup && groupArchive.DocumentIds.SequenceEqual(groupIds) &&
                        groupArchive.Intent.Changes.Count == groupIds.Length, "The complete KP/stage group was not pinned.");
                    Check(groupArchive.Intent.Expectations.Any(e => e.Target.Field == "kp_archive_rest_original") == withRest,
                        "The automatic remainder must carry an exact native derivation witness.");
                    Check(!withRest || groupBefore.Rows.Single(d => d.Id == groupRest) is { StageRest: true, Locked: true },
                        "Remainder fixture must remain the genuine read-only calculated document.");
                    foreach (var id in groupIds)
                        Check(groupArchive.PrepareScope(groupArchive.Intent).TryGetMode(
                            new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.State), out var mode) &&
                            mode == SqlWriteLockMode.Exclusive, "Archive missed a group member's state scope.");
                    // An after-journal fault that suppresses one marker must abort
                    // the entire archive, not acknowledge a partially archived tree.
                    void CheckGroupFault(string mutation)
                    {
                        using var fault = conn.BeginTransaction(IsolationLevel.ReadCommitted);
                        var prepared = SqlWriteExecutor.Prepare(groupArchive.Intent, groupArchive);
                        SqlWriteClientAdmission.RequireOwnedFixture(conn, fault, nonce);
                        _ = SqlWritePreparation.Read(conn, fault, prepared.ExecutionScope, groupArchive.Intent,
                            admitMissing: true, schema32FixtureNonce: nonce);
                        // CREATE TRIGGER is its own DDL batch, not the normal
                        // fixture Exec helper which binds @contract to DML.
                        using (var trigger = new SqlCommand($"""
                            CREATE TRIGGER dbo.s1_fixture_kp_group_archive_fault
                            ON dbo.gmc_write_operations AFTER INSERT AS
                            BEGIN
                                SET NOCOUNT ON;
                                IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{groupArchive.Intent.OperationId:D}')
                                BEGIN
                                    {mutation}
                                END;
                            END;
                            """, conn, fault))
                        {
                            try { trigger.ExecuteNonQuery(); }
                            catch (SqlException error)
                            {
                                Console.Error.WriteLine("KP group fault trigger DDL SQL: " + error.Number);
                                throw;
                            }
                        }
                        var failed = false;
                        try { _ = groupArchive.ApplyAndRecord(conn, fault, groupArchive.Intent); }
                        catch (Exception ex) when (ex is SqlWriteDependencyException or DBConcurrencyException or InvalidDataException)
                        {
                            failed = true;
                            Check(SqlWriteReceiptStore.Lookup(conn, fault, groupArchive.Intent).State == SqlWriteJournalState.Recorded,
                                "Group fault did not reach the after-journal proof.");
                        }
                        catch (SqlException error) when (error.Number == 51005 &&
                            error.Message.Contains("Missing operation ownership or terminal operation", StringComparison.Ordinal))
                        { failed = true; } // The exact terminal guard can refuse the injected DML first.
                        finally { fault.Rollback(); }
                        Check(failed, "Archive accepted a partial marker/derived remainder fault.");
                        Check(ReadArchiveGroup().Rows.SequenceEqual(groupBefore.Rows), "Fault left partial archive state.");
                        using var observationConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
                        using var observation = observationConn.BeginTransaction(IsolationLevel.ReadCommitted);
                        SqlWriteClientAdmission.RequireOwnedFixture(observationConn, observation, nonce);
                        SqlWriteScopeLocks.Acquire(observationConn, observation, new SqlWriteScopePlan(
                            prepared.ExecutionScope.Requests.Take(SqlWriteScopeLocks.ReservedExecutorRequests)));
                        Check(SqlWriteReceiptStore.Lookup(observationConn, observation, groupArchive.Intent).State == SqlWriteJournalState.NotRecorded,
                            "Fault left a durable group archive receipt.");
                        observation.Rollback();
                    }
                    CheckGroupFault($"DELETE dbo.meta WHERE [key]=N'gmc_kp_archived:{groupRest ?? groupStage}';");
                    if (groupRest is int computed)
                        CheckGroupFault($"UPDATE p SET qty=qty+1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
                            $"WHERE sy.contract_id={computed} AND p.parent_id IS NULL;");
                    var groupAck = SqlWriteExecutor.Execute(cs, groupArchive.Intent, groupArchive);
                    var groupReceipt = SqlWriteReceipt.RequireConfirmed(owner, groupArchive.Intent, groupAck);
                    Check(groupReceipt.Changes.Count == groupIds.Length && groupReceipt.Changes.All(c => c.Before.Value is null &&
                        c.After.Equals(groupReceipt.Changes[0].After)), "Incomplete group archive receipt.");
                    var groupArchived = ReadArchiveGroup();
                    Check(groupArchived.Rows.All(d => d.IsKpArchived) &&
                        groupArchived.Rows.Select(d => d with { KpArchivedOn = "" }).SequenceEqual(groupBefore.Rows),
                        "Group archive changed member data or failed to hide a stage.");
                    Check(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, t, token) =>
                        groupArchive.ArePublishedMarkers(c, t, groupArchived.Rows, owner, groupAck, token),
                        default).GetAwaiter().GetResult(), "Group archive did not publish every native marker.");
                    Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, groupArchive.Intent).AlreadyRecorded &&
                        SqlWriteExecutor.Execute(cs, peerArchive.Intent, peerArchive).State == SqlWriteExecutionState.Rejected,
                        "Group archive peer or unknown-COMMIT protection failed.");
                    var rootOnlyRefused = false;
                    try
                    {
                        _ = SqlServerWorkspace.SqlKpArchiveCommand.CaptureAsync(cs, nonce, groupArchived.Cursor,
                            groupArchived.Rows.Single(d => d.Id == groupRoot), Guid.NewGuid(), owner).GetAwaiter().GetResult();
                    }
                    catch (SqlWriteDependencyException) { rootOnlyRefused = true; }
                    Check(rootOnlyRefused, "Group root could be restored separately.");
                    var groupRestore = CaptureGroup(groupArchived, owner);
                    var peerRestore = CaptureGroup(groupArchived, staleWriterSession);
                    var groupRestoreAck = SqlWriteExecutor.Execute(cs, groupRestore.Intent, groupRestore);
                    var groupRestoreReceipt = SqlWriteReceipt.RequireConfirmed(owner, groupRestore.Intent, groupRestoreAck);
                    Check(groupRestoreReceipt.Changes.Count == groupIds.Length && groupRestoreReceipt.Changes.All(c => c.After.Value is null) &&
                        ReadArchiveGroup().Rows.SequenceEqual(groupBefore.Rows), "Group restore lost an exact native member.");
                    Check(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (c, t, token) =>
                        groupRestore.ArePublishedMarkers(c, t, groupBefore.Rows, owner, groupRestoreAck, token),
                        default).GetAwaiter().GetResult(), "Group restore did not prove physical marker absence.");
                    Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs, nonce, groupRestore.Intent).AlreadyRecorded &&
                        SqlWriteExecutor.Execute(cs, peerRestore.Intent, peerRestore).State == SqlWriteExecutionState.Rejected &&
                        ReadLegacyRevisionWitness() == rev, "Group restore peer/receipt or global revision guard failed.");
                    Pass(withRest ? "s1_schema32_kp_archive_stage_group_locked_remainder_exact_derivation_restore" :
                        "s1_schema32_kp_archive_complete_stage_group_atomic_receipt_restore_peer_fault");
                }
            }
            finally
            {
                Exec("UPDATE dbo.gmc_write_adapters SET enabled=0 WHERE kind IN(N'" +
                    SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind + "',N'" + SqlSchema32NoteCommand.CommandKind + "');");
            }
            return results.ToArray();
        }

        if (materialUnitFixture)
        {
            Pass(SqlSchema32MaterialComponentUnitChecks.Run(cs, nonce, reorderContract));
            return results.ToArray();
        }

        if (materialSupplierFixture)
        {
            Pass(SqlSchema32MaterialSupplierCreateChecks.Run(cs, nonce, companySupplierSeed ??
                throw new InvalidOperationException("Missing pre-guard company supplier fixture.")));
            return results.ToArray();
        }

        if (systemCreateFixture)
        {
            // The generic suite intentionally tests the older fixture before
            // and after installing the protected identity slot. This explicit
            // profile starts with that slot and runs only the system case.
            Pass(SqlSchema32SystemCreateChecks.Run(cs, nonce));
            return results.ToArray();
        }

        void EnableFixtureNotes()
        {
            using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            Exec("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind=N'fixture32_position_note' AND protocol_version=2;",tx);
            tx.Commit();
        }
        if (noEdgeIndexes)
        {
            EnableFixtureNotes();
            try { SqlSchema32NoteEdgeChecks.Run(cs, nonce, contract, row, epoch, conn, Pass); }
            finally { SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(cs, nonce, epoch); }
            Check(ReadLegacyRevisionWitness() == rev, "Edge diagnostic changed the legacy revision.");
            return results.ToArray();
        }

        // A form rule used to validate an editable field must remain stable
        // through the write transaction, but not lock out other writers
        // during the ordinary read-only Snapshot capture.
        long basisDocument, basisRow;
        using (var identify = new SqlCommand("""
            SELECT c.id,p.id FROM dbo.contracts c JOIN dbo.systems s ON s.contract_id=c.id
            JOIN dbo.positions p ON p.system_id=s.id
            WHERE c.name=N'S1 basis document' AND p.name=N'S1 basis row'
            """,conn))
        using (var reader = identify.ExecuteReader())
        {
            Check(reader.Read(),"Missing isolated basis fixture.");
            basisDocument=SqlInteger.ReadInt64(reader,0);
            basisRow=SqlInteger.ReadInt64(reader,1);
            Check(!reader.Read() && !reader.NextResult(),"Ambiguous basis fixture.");
        }
        using (var rulePeer = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        {
            using (var timeout = new SqlCommand("SET LOCK_TIMEOUT 0",rulePeer)) timeout.ExecuteNonQuery();
            void RequireRuleLock(bool blocked)
            {
                using var peerTx=rulePeer.BeginTransaction(IsolationLevel.ReadCommitted);
                using var probe=new SqlCommand(
                    "SELECT rules FROM dbo.tags WITH (XLOCK,HOLDLOCK) WHERE [key]=N'kp'",rulePeer,peerTx);
                var actualBlocked=false;
                try { Check(Equals(probe.ExecuteScalar(),"{\"basis\":true}"),"Missing basis rule."); }
                catch(SqlException ex) when(ex.Number==1222) { actualBlocked=true; }
                Check(actualBlocked==blocked,"Unexpected concurrent rule lock outcome.");
                peerTx.Rollback();
            }
            foreach (var scalarOnly in new[] { false, true })
            {
                using (var capture=conn.BeginTransaction(IsolationLevel.Snapshot))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,capture,nonce);
                    Check(SqlPlainPositionRead.ReadSchema32Notes(conn,capture,[(basisDocument,basisRow)],field:"basis",estimateScalarOnly:scalarOnly).Count==1,
                        "Basis Snapshot not admitted.");
                    RequireRuleLock(false);
                    capture.Rollback();
                }
                using (var write=conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,write,nonce);
                    Check(SqlPlainPositionRead.ReadSchema32Notes(conn,write,[(basisDocument,basisRow)],field:"basis",estimateScalarOnly:scalarOnly).Count==1,
                        "Basis validation not admitted.");
                    RequireRuleLock(true);
                    write.Rollback();
                }
                RequireRuleLock(false);
            }
            using (var ordinary=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                Check(SqlPlainPositionRead.ReadSchema32Notes(conn,ordinary,[(basisDocument,basisRow)]).Count==1,
                    "Ordinary note validation not admitted.");
                RequireRuleLock(false);
                ordinary.Rollback();
            }
        }
        Pass("s1_schema32_basis_rule_stable_until_rollback_without_locking_snapshot_or_note");

        // A self-consistent manifest for an older guard must not admit writes
        // or a new authoritative read. Alter only a fresh owned fixture inside
        // a rolled-back transaction; do not make a lasting guard downgrade.
        var positionTableId = (int)(Scalar("SELECT OBJECT_ID(N'dbo.positions',N'U')") ??
            throw new InvalidOperationException("Missing position table."));
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            var older = SqlWriteProtocolSchema.GuardDdl("positions",positionTableId)
                .Replace("CREATE TRIGGER","ALTER TRIGGER",StringComparison.Ordinal)
                .Replace(SqlWriteProtocolSchema.BusinessGuardGeneration,"GMC_SQL_WRITE_GUARD_V2",StringComparison.Ordinal);
            using (var alter = new SqlCommand(older,conn,tx)) alter.ExecuteNonQuery();
            using (var refreshHash = new SqlCommand("""
                UPDATE dbo.gmc_write_guard_manifest
                SET definition_hash=HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(trigger_object_id)))
                WHERE table_object_id=@table;
                """,conn,tx))
            {
                refreshHash.Parameters.Add("@table",SqlDbType.Int).Value=positionTableId;
                Check(refreshHash.ExecuteNonQuery()==1,"Missing fixture guard manifest row.");
            }
            using (var check = new SqlCommand("SELECT CASE WHEN " +
                SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate + " THEN 1 ELSE 0 END;",conn,tx))
                Check(Equals(check.ExecuteScalar(),0),"Older self-consistent guard generation was admitted.");
            tx.Rollback();
        }
        Check(Equals(Scalar("SELECT CASE WHEN " + SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate +
            " THEN 1 ELSE 0 END;"),1),"Rollback did not restore the exact current guard generation.");
        Pass("s1_schema32_old_guard_generation_rejected_even_with_matching_hash");

        // Test the same runtime predicates used by startup and writers.
        // All deliberate metadata corruption remains in rolled-back owned
        // transactions; no business data or actual database permissions change.
        foreach (var corruptManifest in new[] {
            "DELETE dbo.gmc_write_adapters WHERE kind=N'fixture32_position_note';",
            "UPDATE dbo.gmc_write_adapters SET protocol_version=1 WHERE kind=N'fixture32_position_note';",
            "UPDATE dbo.gmc_write_adapters SET kind=UPPER(kind) WHERE kind=N'fixture32_position_note';",
            "UPDATE dbo.gmc_write_adapters SET kind=kind+N' ' WHERE kind=N'fixture32_position_note';",
            "INSERT dbo.gmc_write_adapters VALUES(N'fixture32_unknown_disabled',2,0);",
            // All rows still match; a value-only manifest misses this drift.
            "ALTER TABLE dbo.gmc_write_adapters ALTER COLUMN protocol_version smallint NOT NULL;",
            "ALTER TABLE dbo.gmc_write_adapters ALTER COLUMN enabled bit NULL;" })
        {
            using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            Exec(corruptManifest,tx);
            using var check = new SqlCommand { Connection=conn, Transaction=tx };
            check.CommandText="SELECT CASE WHEN "+
                SqlWriteProtocolAdmission.BindAdapterManifest(check,SqlWriteProtocolAdmission.Fixture32Kinds.ToArray(),requireDisabled:false)+
                " THEN 1 ELSE 0 END;";
            Check(Equals(check.ExecuteScalar(),0),"Incomplete, aliased or non-native adapter manifest was admitted.");
            tx.Rollback();
        }
        using (var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            Exec("INSERT dbo.gmc_write_guard_manifest VALUES(-1,-1,CONVERT(binary(32),0x));",tx);
            using var check=new SqlCommand("SELECT CASE WHEN "+
                SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate+" THEN 1 ELSE 0 END;",conn,tx);
            Check(Equals(check.ExecuteScalar(),0),"Orphan guard manifest row was admitted.");
            tx.Rollback();
        }
        using (var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            Check(SqlFeedSnapshot.IsSchema32ReadAdmitted(conn,tx,default),"Exact manifest was not restored after rollback.");
            tx.Rollback();
        }
        // A manifest check must reject case/padding aliases even on the
        // fixture's usual case-insensitive SQL collation.
        Check(SqlWriteProtocolAdmission.Fixture32SchemaPredicate.Contains("COLLATE Latin1_General_100_BIN2",StringComparison.Ordinal)
            && SqlWriteProtocolAdmission.Fixture32SchemaPredicate.Contains("DATALENGTH",StringComparison.Ordinal),
            "Schema markers are not compared exactly.");
        Pass("s1_schema32_exact_adapter_and_guard_manifest_refuses_incomplete_or_aliased_evidence");

        var session = Guid.NewGuid();
        var peer = Guid.NewGuid();
        SqlNoteWriteBaseline Capture(long target) => SqlSchema32NoteCommand.CaptureOwned(cs, nonce, [(contract,target)])[0];
        SqlSchema32NoteCommand Make(SqlNoteWriteBaseline basis, Guid owner, string value) =>
            SqlSchema32NoteCommand.Create(nonce,basis,Guid.NewGuid(),owner,value);
        SqlWriteExecutionResult Execute(SqlSchema32NoteCommand c) => SqlWriteExecutor.Execute(cs,c.Intent,c);
        var original = Capture(row);
        Check(original.ProtocolEpoch == epoch && original.Schema32Fixture, "Incorrect schema32 original.");
        var disabled = Make(original,session,"disabled");
        Check(Execute(disabled).State == SqlWriteExecutionState.Rejected,
            "Disabled fixture adapter accepted a new operation.");
        try
        {
            _ = SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(otherContract,otherRow)]);
            throw new Exception("Linked agreement contract admitted a note original.");
        }
        catch (SqlWriteDependencyException) { }
        Pass("s1_schema32_note_refuses_disabled_adapter_and_linked_contract");

        // Explicit enable of the single reviewed test adapter, not an installer
        // feature and never a production route.
        EnableFixtureNotes();
        // Exercise the full-owner basis receipt and its exact native inverse.
        SqlNoteWriteBaseline CaptureBasis() => SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            [(basisDocument,basisRow)],field:"basis",estimateScalarOnly:true).Single();
        var originalBasis=CaptureBasis();
        var basisEdit=Make(originalBasis,session," S1 basis receipt ");
        var basisAck=Execute(basisEdit);
        Check(SqlWriteReceipt.IsConfirmed(session,basisEdit.Intent,basisAck) &&
            Equals(CaptureBasis().OriginalNote.Value,"S1 basis receipt"),
            "Owned basis mutation or final rule receipt failed.");
        var basisUndo=basisEdit.CreateInverse(session,basisAck,Guid.NewGuid());
        var basisUndoAck=Execute(basisUndo);
        Check(SqlWriteReceipt.IsConfirmed(session,basisUndo.Intent,basisUndoAck) &&
            CaptureBasis().OriginalNote.Equals(originalBasis.OriginalNote),
            "Owned basis inverse did not restore native original.");
        var basisRedo=basisUndo.CreateInverse(session,basisUndoAck,Guid.NewGuid());
        var basisRedoAck=Execute(basisRedo);
        Check(SqlWriteReceipt.IsConfirmed(session,basisRedo.Intent,basisRedoAck) &&
            Equals(CaptureBasis().OriginalNote.Value,"S1 basis receipt"),
            "Owned basis redo failed.");
        var basisRestore=basisRedo.CreateInverse(session,basisRedoAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,basisRestore.Intent,Execute(basisRestore)) &&
            CaptureBasis().OriginalNote.Equals(originalBasis.OriginalNote),
            "Owned basis restore failed.");
        Pass("s1_schema32_owned_basis_exact_receipt_undo_redo");
        // Excluded planning rows cannot enter the ordinary estimate note writer.
        try
        {
            _ = Capture(row+210);
            throw new Exception("Excluded estimate row admitted a note original.");
        }
        catch (SqlWriteDependencyException) { }
        using (var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var eligible=SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,tx,nonce,
                [((long)contract,row),((long)contract,row+210)]);
            Check(eligible.SequenceEqual(new[]{row}),"Excluded estimate row appeared in note review.");
            try
            {
                _ = SqlPositionFeedProjection.Read(conn,tx,contract,[(row+210,SqlPositionFeedFields.Note)],
                    schema32Fixture:true);
                throw new Exception("Excluded estimate row admitted a note projection.");
            }
            catch (SqlWriteDependencyException) { }
            tx.Commit();
        }
        Pass("s1_schema32_excluded_row_refuses_note_capture_review_and_projection");

        // A customer's note does not own prices, procurement or allocation.
        // Permit the actual note-only KP route without widening numeric capture.
        var purchasedId = row+400;
        SqlNoteWriteBaseline CaptureEstimateNote(long id) =>
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(contract,id)],estimateScalarOnly:true).Single();
        var purchasedNote = CaptureEstimateNote(purchasedId);
        Check(purchasedNote.EstimateScalarOnly && purchasedNote.ParentId is null,
            "Purchased position missing estimate-note identity.");
        try
        {
            _=Capture(purchasedId);
            throw new Exception("Narrow plain capture unexpectedly admitted procurement.");
        }
        catch(SqlWriteDependencyException) { }
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var notes=SqlPlainPositionRead.ReadSchema32Notes(conn,tx,
                [(contract,purchasedId),(contract,row+210),(otherContract,row)],
                estimateScalarOnly:true,allowIneligible:true);
            Check(notes.Count==1 && notes[0].PositionId==purchasedId &&
                notes[0].OriginalNote.Equals(purchasedNote.OriginalNote),
                "Estimate note projection admitted excluded/foreign row.");
            tx.Commit();
        }
        var purchasedWrite=Make(purchasedNote,session,"Purchased position note");
        var purchasedAck=Execute(purchasedWrite);
        Check(SqlWriteReceipt.IsConfirmed(session,purchasedWrite.Intent,purchasedAck),
            "Note-only purchase-linked write was not confirmed.");
        var clearPurchased=Make(CaptureEstimateNote(purchasedId),session,"");
        var clearPurchasedAck=Execute(clearPurchased);
        Check(SqlWriteReceipt.IsConfirmed(session,clearPurchased.Intent,clearPurchasedAck) &&
            Equals(CaptureEstimateNote(purchasedId).OriginalNote.Value,""),
            "Note-only purchase-linked clear failed.");
        var undoPurchasedClear=clearPurchased.CreateInverse(session,clearPurchasedAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoPurchasedClear.Intent,Execute(undoPurchasedClear)),
            "Note-only clear inverse failed.");
        var undoPurchasedWrite=purchasedWrite.CreateInverse(session,purchasedAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoPurchasedWrite.Intent,Execute(undoPurchasedWrite)) &&
            CaptureEstimateNote(purchasedId).OriginalNote.Equals(purchasedNote.OriginalNote),
            "Note-only original native value not restored.");
        // The same owned scalar identity admits only the selected color,
        // never the financial cells that procurement-linked roots excluded.
        SqlNoteWriteBaseline PurchasedColor() => SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            [(contract,purchasedId)],field:"cost_color",estimateScalarOnly:true).Single();
        var originalPurchasedColor=PurchasedColor();
        var purchasedColorEdit=Make(originalPurchasedColor,session,"#E8F0FE");
        var purchasedColorAck=Execute(purchasedColorEdit);
        Check(SqlWriteReceipt.IsConfirmed(session,purchasedColorEdit.Intent,purchasedColorAck) &&
            Equals(PurchasedColor().OriginalNote.Value,"#E8F0FE") &&
            CaptureEstimateNote(purchasedId).OriginalNote.Equals(purchasedNote.OriginalNote),
            "Purchase-linked color changed customer note or was not confirmed.");
        var purchasedColorUndo=purchasedColorEdit.CreateInverse(session,purchasedColorAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,purchasedColorUndo.Intent,Execute(purchasedColorUndo)) &&
            PurchasedColor().OriginalNote.Equals(originalPurchasedColor.OriginalNote),
            "Purchase-linked color inverse lost native evidence.");
        Pass("s1_schema32_estimate_note_purchase_linked_capture_clear_undo");

        SqlNoteWriteBaseline[] CaptureKpColors(int doc,params long[] ids)
        {
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var colors=SqlPlainPositionRead.ReadSchema32Notes(conn,tx,ids.Select(id=>((long)doc,id)).ToArray(),
                field:"cost_color",requireUnsignedColor:true).ToArray();
            tx.Commit();
            return colors;
        }
        var purchasedColor=CaptureKpColors(contract,purchasedId).Single();
        var purchasedPaint=SqlSchema32NoteCommand.Create(nonce,purchasedColor,Guid.NewGuid(),session,
            "#ABCDEF",requireUnsignedColor:true);
        var purchasedPaintAck=Execute(purchasedPaint);
        Check(SqlWriteReceipt.IsConfirmed(session,purchasedPaint.Intent,purchasedPaintAck) &&
            Equals(CaptureKpColors(contract,purchasedId).Single().OriginalNote.Value,"#ABCDEF"),
            "Independent procurement row could not be colored in KP.");
        var purchasedPaintUndo=purchasedPaint.CreateInverse(session,purchasedPaintAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,purchasedPaintUndo.Intent,Execute(purchasedPaintUndo)) &&
            CaptureKpColors(contract,purchasedId).Single().OriginalNote.Equals(purchasedColor.OriginalNote) &&
            CaptureEstimateNote(purchasedId).OriginalNote.Equals(purchasedNote.OriginalNote),
            "KP procurement color inverse changed note or native color.");

        // A legal document's note is independent of historical act prices
        // and quantities. It still owns the exact agreement and document.
        SqlNoteWriteBaseline LegalNote(long id) =>
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(ksContract,id)],estimateScalarOnly:true).Single();
        var legalNoteOriginal=LegalNote(ksRow);
        Check(legalNoteOriginal.NoteOwner is { Kind:"main", AgreementId: not null, Locked:false },
            "Legal note did not capture its exact document/agreement.");
        try
        {
            _=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(signedContract,signedRow)],estimateScalarOnly:true);
            throw new Exception("Signed document note admitted.");
        }
        catch(SqlWriteDependencyException) { }
        string LegalNoteActEvidence()
        {
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            using var cmd=new SqlCommand("""
                SELECT (SELECT a.id,a.signed,a.smr_amount,a.transport_amount,a.pnr_amount
                    FROM dbo.acts a WHERE a.contract_id=@doc ORDER BY a.id FOR JSON PATH,INCLUDE_NULL_VALUES),
                    (SELECT al.act_id,al.position_id,al.qty,al.price,al.work_price
                    FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
                    WHERE a.contract_id=@doc ORDER BY al.act_id,al.position_id FOR JSON PATH,INCLUDE_NULL_VALUES);
                """,conn,tx);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=ksContract;
            string evidence;
            using(var reader=cmd.ExecuteReader())
            {
                Check(reader.Read(),"Missing historical act evidence.");
                evidence=reader.GetString(0)+"|"+reader.GetString(1);
            }
            tx.Commit();
            return evidence;
        }
        var legalActsBefore=LegalNoteActEvidence();
        var legalNoteEdit=Make(legalNoteOriginal,session,"Legal document note");
        var legalNoteAck=Execute(legalNoteEdit);
        Check(SqlWriteReceipt.IsConfirmed(session,legalNoteEdit.Intent,legalNoteAck) &&
            LegalNoteActEvidence()==legalActsBefore &&
            Equals(LegalNote(ksRow).OriginalNote.Value,"Legal document note"),
            "Legal note did not preserve draft/signed act evidence.");
        var legalNoteClear=Make(LegalNote(ksRow),session,"");
        var legalNoteClearAck=Execute(legalNoteClear);
        Check(SqlWriteReceipt.IsConfirmed(session,legalNoteClear.Intent,legalNoteClearAck) &&
            Equals(LegalNote(ksRow).OriginalNote.Value,""),"Legal note clear failed.");
        var legalUndoClear=legalNoteClear.CreateInverse(session,legalNoteClearAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,legalUndoClear.Intent,Execute(legalUndoClear)),"Legal note clear Undo failed.");
        var legalUndoEdit=legalNoteEdit.CreateInverse(session,legalNoteAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,legalUndoEdit.Intent,Execute(legalUndoEdit)) &&
            LegalNote(ksRow).OriginalNote.Equals(legalNoteOriginal.OriginalNote) &&
            LegalNoteActEvidence()==legalActsBefore && ReadLegacyRevisionWitness()==rev,
            "Legal note inverse changed historical acts or lost native evidence.");
        SqlNoteWriteBaseline LegalColor() => SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            [(ksContract,ksRow)],field:"cost_color",estimateScalarOnly:true).Single();
        var legalColorOriginal=LegalColor();
        var legalColorEdit=Make(legalColorOriginal,session,"#ABCDEF");
        var legalColorAck=Execute(legalColorEdit);
        Check(SqlWriteReceipt.IsConfirmed(session,legalColorEdit.Intent,legalColorAck) &&
            Equals(LegalColor().OriginalNote.Value,"#ABCDEF") && LegalNoteActEvidence()==legalActsBefore,
            "Legal color did not preserve draft/signed act evidence.");
        var legalColorUndo=legalColorEdit.CreateInverse(session,legalColorAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,legalColorUndo.Intent,Execute(legalColorUndo)) &&
            LegalColor().OriginalNote.Equals(legalColorOriginal.OriginalNote) && LegalNoteActEvidence()==legalActsBefore,
            "Legal color inverse changed historical acts or lost native evidence.");
        try
        {
            _=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(signedContract,signedRow)],
                field:"cost_color",estimateScalarOnly:true);
            throw new Exception("Signed estimate color admitted.");
        }
        catch(SqlWriteDependencyException) { }
        Pass("s1_schema32_estimate_note_legal_owner_signed_draft_act_isolation");

        // A component and its parent share the exact owner/system, but each
        // note has its own field scope. Do not copy the wider identity into
        // a price/formula command or change the component's parent.
        long childId, parentId;
        using (var componentTx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,componentTx,nonce);
            using (var componentQuery=new SqlCommand("""
                SELECT p.id,p.parent_id FROM dbo.positions p
                JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE sy.contract_id=@doc AND p.name=N'Position child A';
                """,conn,componentTx))
            {
                componentQuery.Parameters.Add("@doc",SqlDbType.BigInt).Value=reorderContract;
                using var componentReader=componentQuery.ExecuteReader();
                Check(componentReader.Read(),"Missing existing component fixture.");
                childId=SqlInteger.ReadInt64(componentReader,0);
                parentId=SqlInteger.ReadInt64(componentReader,1);
                Check(!componentReader.Read(),"Ambiguous component fixture.");
            }
            componentTx.Commit();
        }
        SqlNoteWriteBaseline ComponentNote(long id) =>
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(reorderContract,id)],estimateScalarOnly:true).Single();
        var childOriginal=ComponentNote(childId);
        var parentOriginal=ComponentNote(parentId);
        Check(childOriginal.ParentId==parentId && parentOriginal.ParentId is null &&
            childOriginal.SystemId==parentOriginal.SystemId,
            "Component note did not capture its exact parent and system.");
        try
        {
            _=new SqlScopedNumericCell(childOriginal,SqlPositionNumericField.Quantity,
                SqlWriteValue.From(1d),SqlWriteValue.From(null));
            throw new Exception("Component note evidence admitted a numeric cell.");
        }
        catch(ArgumentException) { }
        var componentWrite=Make(childOriginal,session,"Component note");
        var parentWrite=Make(parentOriginal,peer,"Parent note");
        Check(!componentWrite.PrepareScope(componentWrite.Intent).ConflictsWith(parentWrite.PrepareScope(parentWrite.Intent)),
            "Independent component/parent notes acquired conflicting logical scopes.");
        var componentAck=Execute(componentWrite);
        var parentAck=Execute(parentWrite);
        Check(SqlWriteReceipt.IsConfirmed(session,componentWrite.Intent,componentAck) &&
            SqlWriteReceipt.IsConfirmed(peer,parentWrite.Intent,parentAck) &&
            ComponentNote(childId).ParentId==parentId,
            "Independent component/parent note edits failed.");
        var undoComponent=componentWrite.CreateInverse(session,componentAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoComponent.Intent,Execute(undoComponent)) &&
            ComponentNote(childId).OriginalNote.Equals(childOriginal.OriginalNote) &&
            Equals(ComponentNote(parentId).OriginalNote.Value,"Parent note"),
            "Component inverse modified the parent's peer note.");
        var undoParent=parentWrite.CreateInverse(peer,parentAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,undoParent.Intent,Execute(undoParent)) &&
            ComponentNote(parentId).OriginalNote.Equals(parentOriginal.OriginalNote) &&
            ReadLegacyRevisionWitness()==rev,
            "Note-only component or parent changed unrelated state/revision.");
        var componentColors=CaptureKpColors(reorderContract,parentId,childId);
        Check(componentColors.Length==2 && componentColors[0].ParentId is null &&
            componentColors[1].ParentId==parentId, "KP color did not capture root and direct component.");
        var paintComponents=SqlSchema32NoteCommand.CreateGroup(nonce,componentColors,Guid.NewGuid(),session,
            componentColors.ToDictionary(o=>o.PositionId,_=>"#E8F0FE"),Guid.NewGuid(),requireUnsignedColor:true);
        var paintComponentsAck=Execute(paintComponents);
        Check(SqlWriteReceipt.IsConfirmed(session,paintComponents.Intent,paintComponentsAck) &&
            CaptureKpColors(reorderContract,parentId,childId).All(o=>Equals(o.OriginalNote.Value,"#E8F0FE")),
            "Root and component color did not commit atomically.");
        var undoComponentColors=paintComponents.CreateInverse(session,paintComponentsAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoComponentColors.Intent,Execute(undoComponentColors)) &&
            CaptureKpColors(reorderContract,parentId,childId).Select(o=>o.OriginalNote)
                .SequenceEqual(componentColors.Select(o=>o.OriginalNote)) &&
            ComponentNote(childId).OriginalNote.Equals(childOriginal.OriginalNote) &&
            ComponentNote(parentId).OriginalNote.Equals(parentOriginal.OriginalNote),
            "KP root/component color inverse lost native originals or changed notes.");
        var sectionId=componentColors[0].SystemId;
        SqlNoteWriteBaseline[] sectionColors;
        using(var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var ids=new List<long>();
            using(var query=new SqlCommand("""
                SELECT id FROM dbo.positions WHERE system_id=@system AND parent_id IS NULL
                  AND ISNULL(out_of_kp,0)=0 ORDER BY id;
                """,conn,tx))
            {
                query.Parameters.Add("@system",SqlDbType.BigInt).Value=sectionId;
                using var reader=query.ExecuteReader();
                while(reader.Read()) ids.Add(SqlInteger.ReadInt64(reader,0));
            }
            Check(ids.Count==2 && ids.Contains(parentId),"Missing exact section color fixture.");
            sectionColors=SqlPlainPositionRead.ReadSchema32Notes(conn,tx,
                ids.Select(id=>((long)reorderContract,id)).ToArray(),field:"cost_color",requireUnsignedColor:true).ToArray();
            tx.Commit();
        }
        SqlSchema32NoteCommand SectionPaint(SqlNoteWriteBaseline[] originals)
        {
            var proof=SqlCostGroupOriginal.FromOwnedEstimateColors(originals,[],[sectionId]);
            return SqlSchema32NoteCommand.CreateGroup(nonce,originals,Guid.NewGuid(),session,
                originals.ToDictionary(o=>o.PositionId,_=>"#ABCDEF"),Guid.NewGuid(),proof,requireUnsignedColor:true);
        }
        var incompleteSection=SectionPaint([sectionColors[0]]);
        Check(Execute(incompleteSection).State==SqlWriteExecutionState.Rejected,
            "Incomplete singleton section selector accepted an undisplayed root.");
        var sectionPaint=SectionPaint(sectionColors);
        var sectionAck=Execute(sectionPaint);
        Check(SqlWriteReceipt.IsConfirmed(session,sectionPaint.Intent,sectionAck) &&
            CaptureKpColors(reorderContract,sectionColors.Select(o=>o.PositionId).ToArray())
                .All(o=>Equals(o.OriginalNote.Value,"#ABCDEF")) &&
            CaptureKpColors(reorderContract,childId).Single().OriginalNote.Equals(componentColors[1].OriginalNote),
            "Complete section color changed the component or missed a root.");
        var sectionUndo=sectionPaint.CreateInverse(session,sectionAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,sectionUndo.Intent,Execute(sectionUndo)) &&
            CaptureKpColors(reorderContract,sectionColors.Select(o=>o.PositionId).ToArray())
                .Select(o=>o.OriginalNote).SequenceEqual(sectionColors.Select(o=>o.OriginalNote)),
            "Section color inverse lost native originals.");
        Pass("s1_schema32_kp_color_root_component_procurement_exact_inverse");
        // Material formatting is a separate capability: capture both fields
        // in one Snapshot, keep the exact parent and use the same local inverse.
        (SqlNoteWriteBaseline Note, SqlNoteWriteBaseline Color) ComponentCostTexts() =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(connection,transaction,token) =>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(connection,transaction,token);
                var pair=SqlPlainPositionRead.ReadSchema32CostTexts(connection,transaction,
                    [(reorderContract,childId)],token,new SqlFeedProjectionBudget()).Single();
                Check(pair.Note.ParentId==parentId && pair.Color.ParentId==parentId &&
                    pair.Note.ProtocolEpoch==cursor.ProtocolEpoch && pair.Color.ProtocolEpoch==cursor.ProtocolEpoch,
                    "Component cost text lost its exact displayed identity.");
                return pair;
            },default).GetAwaiter().GetResult();
        var originalFormatting=ComponentCostTexts();
        Check(originalFormatting.Note.Field=="cost_note" && originalFormatting.Color.Field=="cost_color",
            "Component cost text fields were conflated.");
        try
        {
            _=new SqlScopedNumericCell(originalFormatting.Note,SqlPositionNumericField.Quantity,
                SqlWriteValue.From(1d),SqlWriteValue.From(null));
            throw new Exception("Component cost text evidence admitted a numeric cell.");
        }
        catch(ArgumentException) { }
        var componentCostWrite=Make(originalFormatting.Note,session,"Внутренняя пометка комплектующего");
        var componentColorWrite=Make(originalFormatting.Color,peer,"#E8F0FE");
        var parentMutationScope=new SqlWriteScopePlan([
            new(new(SqlWriteEntity.Position,parentId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Position,parentId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)]);
        Check(componentCostWrite.PrepareScope(componentCostWrite.Intent).ConflictsWith(parentMutationScope) &&
            componentColorWrite.PrepareScope(componentColorWrite.Intent).ConflictsWith(parentMutationScope),
            "Narrow component formatting must conflict with a structural change of its parent.");
        Check(!componentCostWrite.PrepareScope(componentCostWrite.Intent).ConflictsWith(
            componentColorWrite.PrepareScope(componentColorWrite.Intent)),
            "Independent component text and color acquired conflicting scopes.");
        var componentCostAck=Execute(componentCostWrite);
        var componentColorAck=Execute(componentColorWrite);
        Check(SqlWriteReceipt.IsConfirmed(session,componentCostWrite.Intent,componentCostAck) &&
            SqlWriteReceipt.IsConfirmed(peer,componentColorWrite.Intent,componentColorAck),
            "Component material formatting failed.");
        var savedFormatting=ComponentCostTexts();
        Check(Equals(savedFormatting.Note.OriginalNote.Value,"Внутренняя пометка комплектующего") &&
            Equals(savedFormatting.Color.OriginalNote.Value,"#E8F0FE"),
            "Component formatting readback was incomplete.");
        var staleComponentCost=Make(originalFormatting.Note,peer,"Устаревшая пометка");
        Check(Execute(staleComponentCost).State==SqlWriteExecutionState.Rejected,
            "Stale component formatting overwrote an independent edit.");
        var undoComponentCost=componentCostWrite.CreateInverse(session,componentCostAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoComponentCost.Intent,Execute(undoComponentCost)) &&
            ComponentCostTexts().Color.OriginalNote.Equals(savedFormatting.Color.OriginalNote),
            "Component note inverse modified the peer color.");
        var undoComponentColor=componentColorWrite.CreateInverse(peer,componentColorAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,undoComponentColor.Intent,Execute(undoComponentColor)),
            "Component color inverse failed.");
        var restoredFormatting=ComponentCostTexts();
        Check(restoredFormatting.Note.OriginalNote.Equals(originalFormatting.Note.OriginalNote) &&
            restoredFormatting.Color.OriginalNote.Equals(originalFormatting.Color.OriginalNote) &&
            ComponentNote(childId).OriginalNote.Equals(childOriginal.OriginalNote) &&
            ComponentNote(parentId).OriginalNote.Equals(parentOriginal.OriginalNote) &&
            ReadLegacyRevisionWitness()==rev,
            "Component formatting inverse lost native originals or changed customer notes/revision.");
        // A selected parent and its component use the same material-note
        // batch while retaining both exact native histories.
        SqlPlainPositionRead.ComponentValues[] MaterialParentAndChild() =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(connection,transaction,token) =>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(connection,transaction,token);
                var captured=SqlPlainPositionRead.ReadSchema32ComponentValues(connection,transaction,
                    [(reorderContract,parentId),(reorderContract,childId)],token,new SqlFeedProjectionBudget(),
                    includeQuantity:false,includeNumeric:false).ToArray();
                Check(captured.Length==2 && captured[0].Note.PositionId==parentId && captured[0].Note.ParentId is null &&
                    captured[0].Color is null && captured[0].Numbers.Count==0 && captured[1].Note.ParentId==parentId &&
                    captured.All(o=>o.Note.ProtocolEpoch==cursor.ProtocolEpoch),"Missing exact root and component material notes.");
                return captured;
            },default).GetAwaiter().GetResult();
        var materialTreeBefore=MaterialParentAndChild().Select(o=>o.Note).ToArray();
        var rootNoteWrite=Make(materialTreeBefore[0],session,"Пометка родителя");
        var rootNoteAck=Execute(rootNoteWrite);
        Check(SqlWriteReceipt.IsConfirmed(session,rootNoteWrite.Intent,rootNoteAck),"Root material note did not confirm.");
        var materialTree=MaterialParentAndChild().Select(o=>o.Note).ToArray();
        var clearTree=SqlSchema32NoteCommand.CreateGroup(nonce,materialTree,Guid.NewGuid(),session,
            materialTree.ToDictionary(o=>o.PositionId,_=>""),Guid.NewGuid());
        var clearTreeAck=Execute(clearTree);
        var recoveredTree=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,clearTree.Intent);
        Check(SqlWriteReceipt.IsConfirmed(session,clearTree.Intent,clearTreeAck) &&
            SqlWriteReceipt.IsConfirmed(session,clearTree.Intent,recoveredTree) &&
            clearTreeAck.Receipt!.Changes.SequenceEqual(recoveredTree.Receipt!.Changes) &&
            MaterialParentAndChild().All(o=>Equals(o.Note.OriginalNote.Value,"")),
            "Root/component clear did not persist or recover its exact receipt.");
        var restoreTree=clearTree.CreateInverse(session,clearTreeAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,restoreTree.Intent,Execute(restoreTree)) &&
            MaterialParentAndChild().Select(o=>o.Note.OriginalNote).SequenceEqual(materialTree.Select(o=>o.OriginalNote)),
            "Root/component clear inverse collapsed the native originals.");
        var undoRootNote=rootNoteWrite.CreateInverse(session,rootNoteAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoRootNote.Intent,Execute(undoRootNote)) &&
            MaterialParentAndChild().Select(o=>o.Note.OriginalNote).SequenceEqual(materialTreeBefore.Select(o=>o.OriginalNote)) &&
            ComponentCostTexts().Color.OriginalNote.Equals(originalFormatting.Color.OriginalNote) &&
            ReadLegacyRevisionWitness()==rev,"Root note inverse altered another field or legacy revision.");
        Pass("s1_schema32_material_root_component_clear_recovery_and_exact_inverse");

        // Explicit parent/component palette selection is one atomic group;
        // it must not reuse customer-note originals or a numeric admission.
        SqlNoteWriteBaseline[] ComponentColors() => SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            [(reorderContract,parentId),(reorderContract,childId)],field:"cost_color",estimateScalarOnly:true).ToArray();
        var componentColorOriginals=ComponentColors();
        // The paired projection preserves native originals and shares one
        // decoded owner; an unrequested note is not a fabricated SQL NULL.
        var pairedComponents=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (connection,transaction,token)=>SqlPlainPositionRead.ReadSchema32EstimateColors(
                connection,transaction,[(reorderContract,parentId),(reorderContract,childId)],
                new HashSet<long>{childId},new SqlFeedProjectionBudget(),token),default).GetAwaiter().GetResult();
        Check(pairedComponents.Count==2 && pairedComponents[0].Note is null &&
            pairedComponents[1].Note is { } pairedChild &&
            ReferenceEquals(pairedChild.NoteOwner,pairedComponents[1].Color.NoteOwner) &&
            SqlPlainPositionRead.SameIdentity(childOriginal,pairedChild) &&
            pairedChild.OriginalNote.Equals(childOriginal.OriginalNote) &&
            pairedComponents.Select(p=>p.Color.OriginalNote).SequenceEqual(componentColorOriginals.Select(o=>o.OriginalNote)),
            "Paired palette projection altered native note/color evidence.");
        // Existing reorder fixture's other top-level sibling belongs to the
        // same system. A partial selection cannot masquerade as a full system.
        var incompleteSystem=SqlSchema32NoteCommand.CreateEstimateColor(nonce,componentColorOriginals,
            Guid.NewGuid(),session,"#E8F0FE",Guid.NewGuid(),[],[childOriginal.SystemId]);
        Check(Execute(incompleteSystem).State==SqlWriteExecutionState.Rejected &&
            ComponentColors().Select(o=>o.OriginalNote).SequenceEqual(componentColorOriginals.Select(o=>o.OriginalNote)),
            "Palette accepted incomplete system membership.");
        var completeColorIds=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(connection,transaction,token)=>
        {
            using var command=new SqlCommand("""
                SELECT id FROM dbo.positions WHERE system_id=@system AND parent_id IS NULL
                    AND ISNULL(out_of_kp,0)=0 ORDER BY id;
                """,connection,transaction);
            command.Parameters.Add("@system",SqlDbType.BigInt).Value=childOriginal.SystemId;
            using var reader=command.ExecuteReader();
            var ids=new List<long>();
            while(reader.Read()) ids.Add(SqlInteger.ReadInt64(reader,0));
            return ids.Append(childId).ToArray();
        },default).GetAwaiter().GetResult();
        var fullSystemColors=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            completeColorIds.Select(id=>((long)reorderContract,id)),field:"cost_color",estimateScalarOnly:true).ToArray();
        var fullSystemPaint=SqlSchema32NoteCommand.CreateEstimateColor(nonce,fullSystemColors,
            Guid.NewGuid(),session,"#ABCDEF",Guid.NewGuid(),[],[childOriginal.SystemId]);
        var fullSystemAck=Execute(fullSystemPaint);
        Check(SqlWriteReceipt.IsConfirmed(session,fullSystemPaint.Intent,fullSystemAck) &&
            fullSystemAck.Receipt!.Changes.Count==completeColorIds.Length,"Full system palette failed.");
        var fullSystemUndo=fullSystemPaint.CreateInverse(session,fullSystemAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,fullSystemUndo.Intent,Execute(fullSystemUndo)) &&
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,completeColorIds.Select(id=>((long)reorderContract,id)),
                field:"cost_color",estimateScalarOnly:true).Select(o=>o.OriginalNote)
                .SequenceEqual(fullSystemColors.Select(o=>o.OriginalNote)),
            "Full system palette inverse lost original values.");
        Check(componentColorOriginals.All(o=>o.Field=="cost_color" && o.EstimateScalarOnly) &&
            componentColorOriginals.Single(o=>o.PositionId==childId).ParentId==parentId,
            "Component color missing exact selected parent identity.");
        try
        {
            _=new SqlScopedNumericCell(componentColorOriginals[0],SqlPositionNumericField.Quantity,
                SqlWriteValue.From(1d),SqlWriteValue.From(null));
            throw new Exception("Component color evidence admitted a numeric cell.");
        }
        catch(ArgumentException) { }
        SqlSchema32NoteCommand ComponentColorGroup(SqlNoteWriteBaseline[] originals,string color)=>
            SqlSchema32NoteCommand.CreateGroup(nonce,originals,Guid.NewGuid(),session,
                originals.ToDictionary(o=>o.PositionId,_=>color),Guid.NewGuid());
        var componentPaint=ComponentColorGroup(componentColorOriginals,"#E8F0FE");
        var componentPaintAck=Execute(componentPaint);
        Check(SqlWriteReceipt.IsConfirmed(session,componentPaint.Intent,componentPaintAck) &&
            ComponentColors().All(o=>Equals(o.OriginalNote.Value,"#E8F0FE")),
            "Component color group was not confirmed atomically.");
        var componentClear=ComponentColorGroup(ComponentColors(),"");
        var componentPeer=Make(ComponentColors()[1],peer,"#ABCDEF");
        var componentPeerAck=Execute(componentPeer);
        Check(SqlWriteReceipt.IsConfirmed(peer,componentPeer.Intent,componentPeerAck) &&
            Execute(componentClear).State==SqlWriteExecutionState.Rejected &&
            Equals(ComponentColors()[0].OriginalNote.Value,"#E8F0FE"),
            "Component color conflict changed an independent selected row.");
        var componentPeerUndo=componentPeer.CreateInverse(peer,componentPeerAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,componentPeerUndo.Intent,Execute(componentPeerUndo)),
            "Component peer color inverse failed.");
        var componentPaintUndo=componentPaint.CreateInverse(session,componentPaintAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,componentPaintUndo.Intent,Execute(componentPaintUndo)) &&
            ComponentColors().Select(o=>o.OriginalNote).SequenceEqual(componentColorOriginals.Select(o=>o.OriginalNote)) &&
            ComponentNote(childId).OriginalNote.Equals(childOriginal.OriginalNote) &&
            ComponentNote(parentId).OriginalNote.Equals(parentOriginal.OriginalNote) &&
            ReadLegacyRevisionWitness()==rev,"Component color inverse changed note or global revision.");
        Pass("s1_schema32_estimate_note_component_parent_independent_history");

        // One admitted Snapshot across the whole large eligibility selection.
        // Compare with the previous per-chunk selection, including the
        // excluded row, foreign contract and an eligible row past the boundary.
        var largeTargets=Enumerable.Range(0,300).Select(i =>
            (ContractId: (long)(i==260 ? otherContract : contract), PositionId: row+i)).ToArray();
        using (var tx=conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            var oldChunks=largeTargets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)
                .SelectMany(chunk=>SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,tx,nonce,chunk)).ToArray();
            var reviewed=SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,tx,nonce,largeTargets);
            Check(reviewed.SequenceEqual(oldChunks) && reviewed.Contains(row) &&
                reviewed.Contains(row+299) && !reviewed.Contains(row+210) && !reviewed.Contains(row+260),
                "Large eligibility review changed membership or order across chunks.");
            var duplicateTargets=largeTargets.Append(largeTargets[0]).ToArray();
            try
            {
                _=SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,tx,nonce,duplicateTargets);
                throw new Exception("Duplicate position across review chunks was admitted.");
            }
            catch (ArgumentException) { }
            tx.Commit();
        }
        using (var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                _=SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,tx,nonce,largeTargets);
                throw new Exception("Large review outside Snapshot was admitted.");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Snapshot",StringComparison.Ordinal)) { }
            tx.Rollback();
        }
        Pass("s1_schema32_large_note_review_preserves_order_membership_and_snapshot");

        // A caller holding only an operation lock cannot bypass the shared
        // barrier used by freeze, even with apparently valid session context.
        void RequireRawGuardRefusal(bool sharedProtocol, string kind)
        {
            using var raw = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
            using var tx = raw.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(raw, tx, nonce);
            var operation = Guid.NewGuid();
            var requests = new List<SqlWriteScopeRequest>
            {
                new(SqlWriteScopeKey.ForOperation(operation), SqlWriteLockMode.Exclusive)
            };
            if (sharedProtocol) requests.Add(new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared));
            SqlWriteScopeLocks.Acquire(raw, tx, new(requests));
            using var cmd = new SqlCommand("""
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Protocol',@value=2;
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Operation',@value=@operation;
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Session',@value=@session;
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Epoch',@value=@epoch;
                EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Kind',@value=@kind;
                UPDATE dbo.positions SET note=N'raw bypass must never persist' WHERE id=@row;
                """, raw, tx);
            cmd.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = operation;
            cmd.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = session;
            cmd.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
            cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = kind;
            cmd.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
            try
            {
                cmd.ExecuteNonQuery();
                throw new Exception("Raw mutation bypassed protocol barrier or adapter admission.");
            }
            catch (SqlException ex) when (ex.Number == 51005) { }
            // Never commit; disposal rolls back if the trigger did not already do so.
            // Non-pooled owned transport cannot retain this deliberately constructed context.
        }
        RequireRawGuardRefusal(false, SqlSchema32NoteCommand.CommandKind);
        RequireRawGuardRefusal(true, "unregistered_fixture_kind");
        Check(Equals(Capture(row).OriginalNote,original.OriginalNote),
            "Raw guard refusal changed the original note.");
        Pass("s1_schema32_guard_requires_shared_protocol_and_registered_adapter");

        // A live shared owner must prevent an exclusive freeze; a timed-out
        // attempt may not change the enabled set or epoch.
        using (var held = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using (var tx = held.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(held,tx,nonce);
            SqlWriteScopeLocks.Acquire(held,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Shared)]));
            try
            {
                SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(cs,nonce,epoch,0);
                throw new Exception("Freeze succeeded before a shared owner drained.");
            }
            catch (SqlWriteScopeLockException) { }
            Check(Equals(Scalar("SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE enabled=1"),1) &&
                Equals(Scalar("SELECT epoch FROM dbo.gmc_write_protocol WHERE id=1"),epoch),
                "Timed-out freeze changed adapter admission or epoch.");
            tx.Rollback();
        }
        Pass("s1_schema32_freeze_waits_for_shared_protocol_owner");
        if(reportNoteObservation is not null)
        {
            var observationRow=noteObservationRow ?? throw new InvalidOperationException("Missing exact R66 fixture row.");
            reportNoteObservation(SqlR66NoteObservation.ObserveSeries("scoped",()=>
            {
                var basis=Capture(observationRow);
                return (basis,basis.OriginalNote.Value as string);
            },(basis,value)=>
            {
                var command=Make(basis,session,value);
                var outcome=Execute(command);
                return !outcome.AlreadyRecorded && SqlWriteReceipt.IsConfirmed(session,command.Intent,outcome);
            },()=>Capture(observationRow).OriginalNote.Value as string,setNoteTracePhase));
        }
        var originals = SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(contract,row),(contract,row+1)]);
        var left = Make(originals[0],session,"schema32 left");
        var right = Make(originals[1],peer,"schema32 right");
        // Preserve the same existing FIFO and exact prepared commands.
        var leftGate = new OrderedWriteGate(); var rightGate = new OrderedWriteGate();
        var leftQueue = new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs,c))));
        var rightQueue = new ContractCellSaveQueue(new SqlWriteQueueMode(peer,epoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs,c))));
        var first = leftQueue.EnqueueScoped(SqlWriteExecutor.Prepare(left.Intent,left),leftGate.Reserve());
        var second = rightQueue.EnqueueScoped(SqlWriteExecutor.Prepare(right.Intent,right),rightGate.Reserve());
        var resultsPair = Task.WhenAll(first,second).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(resultsPair.All(r => r.Saved) && Equals(Capture(row).OriginalNote.Value,"schema32 left") &&
            Equals(Capture(row+1).OriginalNote.Value,"schema32 right"),"Independent schema32 writes failed.");
        Pass("s1_schema32_note_two_independent_fifo_sessions_commit");

        var stale = Make(originals[0],peer,"stale peer");
        var rejected = Execute(stale);
        Check(rejected.State == SqlWriteExecutionState.Rejected &&
            Equals(Capture(row).OriginalNote.Value,"schema32 left"),"Overlapping write overwrote confirmed note.");
        var prior = SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,left.Intent);
        Check(SqlWriteReceipt.IsConfirmed(session,left.Intent,prior) && prior.AlreadyRecorded,
            "Exact schema32 acknowledgement was lost.");
        var missing = Make(Capture(row),session,"must never replay");
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,missing.Intent).State == SqlWriteExecutionState.ConfirmedFenced &&
            Execute(missing).State == SqlWriteExecutionState.ConfirmedFenced,"Fenced schema32 operation replayed.");
        Check(ReadLegacyRevisionWitness() == rev, "Scoped notes touched the global revision.");
        Check(Equals(Scalar("SELECT note FROM dbo.positions WHERE id=@row"),"schema32 left"),"Authoritative note changed.");
        Pass("s1_schema32_note_overlap_ack_reconciliation_and_fence_preserve_meta_rev");

        // Rollback-only fault injection after admission, on the owned fixture.
        // An AFTER trigger can change identity without changing the note receipt.
        // Test both the changed member and an otherwise unchanged group member.
        foreach (var faultId in new[] { row, row+1 })
        {
            var faultOriginals = new[] { Capture(row), Capture(row+1) };
            var fault = SqlSchema32NoteCommand.CreateGroup(nonce,faultOriginals,Guid.NewGuid(),session,
                new Dictionary<long,string> { [row]="S01 identity fault probe",
                    [row+1]=(string?)faultOriginals[1].OriginalNote.Value ?? "" },Guid.NewGuid());
            var preparedFault = SqlWriteExecutor.Prepare(fault.Intent,fault);
            using (var faultConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using (var faultTx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(faultConn,faultTx,nonce);
                var journal = SqlWritePreparation.Read(faultConn,faultTx,preparedFault.ExecutionScope,
                    fault.Intent,admitMissing:true,schema32FixtureNonce:nonce);
                Check(journal.State == SqlWriteJournalState.NotRecorded,"Fault operation must be fresh.");
                fault.Validate(faultConn,faultTx,fault.Intent);
                using (var inject = new SqlCommand(
                    "CREATE TRIGGER dbo.s01_note_identity_fault ON dbo.positions AFTER UPDATE AS " +
                    "BEGIN SET NOCOUNT ON; IF NOT UPDATE(note) RETURN; " +
                    "IF NOT EXISTS(SELECT 1 FROM inserted WHERE note=N'S01 identity fault probe') RETURN; " +
                    "UPDATE dbo.positions SET unit=N'S01 injected identity' WHERE id=" +
                    faultId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "; END;",
                    faultConn,faultTx))
                    inject.ExecuteNonQuery();
                var refused = false;
                try { _ = fault.Apply(faultConn,faultTx,fault.Intent); }
                catch (InvalidOperationException ex) when (ex.Message == "Incomplete actual receipt.") { refused = true; }
                Check(refused,"Note receipt accepted post-trigger identity drift.");
                faultTx.Rollback();
            }
            foreach (var faultOriginal in faultOriginals)
            {
                var restoredFaultNote = Capture(faultOriginal.PositionId);
                Check(restoredFaultNote.Unit.Equals(faultOriginal.Unit) && restoredFaultNote.OriginalNote.Equals(faultOriginal.OriginalNote),
                    "Rollback did not restore note and identity.");
            }
        }
        Check(ReadLegacyRevisionWitness() == rev,"Fault probe touched global revision.");
        Pass("s1_schema32_note_post_trigger_changed_and_noop_identity_rollback");

        // Simulate drift after obtaining the provisional receipt but before the
        // terminal journal row makes further business DML illegal. The terminal
        // proof must refuse that stale receipt, even with SQL-collation-equal text.
        // Test a changed note AND a no-op inside a rollback-only transaction.
        foreach (var estimateInput in new[] { "S01 direct terminal", "schema32 left" })
        {
            var estimateOriginal = Capture(row);
            var estimateFault = Make(estimateOriginal, session, estimateInput);
            var preparedEstimate = SqlWriteExecutor.Prepare(estimateFault.Intent, estimateFault);
            using (var faultConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
            using (var faultTx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(faultConn, faultTx, nonce);
                var priorEstimate = SqlWritePreparation.Read(faultConn, faultTx, preparedEstimate.ExecutionScope,
                    estimateFault.Intent, admitMissing: true, schema32FixtureNonce: nonce);
                Check(priorEstimate.State == SqlWriteJournalState.NotRecorded, "Expected a new estimate operation.");
                estimateFault.Validate(faultConn, faultTx, estimateFault.Intent);
                var actual = estimateFault.Apply(faultConn, faultTx, estimateFault.Intent);
                estimateFault.VerifyTerminalEstimateText(faultConn, faultTx, actual);
                using var perturb = new SqlCommand("UPDATE dbo.positions SET note=note+N' ' WHERE id=@row;", faultConn, faultTx);
                perturb.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
                perturb.ExecuteNonQuery();
                SqlWriteReceiptStore.Record(faultConn, faultTx, estimateFault.Intent, actual);
                try
                {
                    estimateFault.VerifyTerminalEstimateText(faultConn, faultTx, actual);
                    throw new InvalidOperationException("Post-journal native text drift escaped the estimate proof.");
                }
                catch (SqlWriteDependencyException) { faultTx.Rollback(); }
            }
            using var evidence = new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_operations WHERE operation_id=@op;", conn);
            evidence.Parameters.Add("@op", SqlDbType.UniqueIdentifier).Value = estimateFault.Intent.OperationId;
            Check(Equals(evidence.ExecuteScalar(), 0) && Capture(row).OriginalNote.Equals(estimateOriginal.OriginalNote),
                "Rejected estimate text operation left changes or a receipt.");
        }
        Pass("s1_schema32_estimate_text_post_journal_changed_and_noop_native_rollback");

        // In a separate fresh intent, prove the actual terminal DML barrier.
        // This is distinct from the stale-receipt proof above and must not
        // be retried if the SQL trigger refuses the statement.
        var terminalOriginal = Capture(row);
        var terminalProbe = Make(terminalOriginal, session, "S01 terminal guard probe");
        var terminalPrepared = SqlWriteExecutor.Prepare(terminalProbe.Intent, terminalProbe);
        using (var guardConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
        using (var guardTx = guardConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(guardConn, guardTx, nonce);
            var terminalPrior = SqlWritePreparation.Read(guardConn, guardTx, terminalPrepared.ExecutionScope,
                terminalProbe.Intent, admitMissing: true, schema32FixtureNonce: nonce);
            Check(terminalPrior.State == SqlWriteJournalState.NotRecorded, "Terminal guard probe must be fresh.");
            terminalProbe.Validate(guardConn, guardTx, terminalProbe.Intent);
            var receipt = terminalProbe.Apply(guardConn, guardTx, terminalProbe.Intent);
            SqlWriteReceiptStore.Record(guardConn, guardTx, terminalProbe.Intent, receipt);
            terminalProbe.VerifyTerminalEstimateText(guardConn, guardTx, receipt);
            using var forbidden = new SqlCommand("UPDATE dbo.positions SET note=note+N' ' WHERE id=@row;", guardConn, guardTx);
            forbidden.Parameters.Add("@row", SqlDbType.BigInt).Value = row;
            var refused = false;
            try { forbidden.ExecuteNonQuery(); }
            catch (SqlException error) when (error.Number == 51005 &&
                error.Message.Contains("Missing operation ownership or terminal operation", StringComparison.Ordinal))
            { refused = true; }
            finally { if (guardTx.Connection is not null) guardTx.Rollback(); }
            Check(refused, "Terminal journal failed to prohibit subsequent business DML.");
        }
        using (var evidence = new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_operations WHERE operation_id=@op;", conn))
        {
            evidence.Parameters.Add("@op", SqlDbType.UniqueIdentifier).Value = terminalProbe.Intent.OperationId;
            Check(Equals(evidence.ExecuteScalar(), 0) && Capture(row).OriginalNote.Equals(terminalOriginal.OriginalNote),
                "Terminal guard probe left changes or a durable receipt.");
        }
        Pass("s1_schema32_estimate_text_terminal_guard_refuses_late_business_dml");


        // A same-length substitution in the final text chunk must fail,
        // not just an oversized value or a changed first character.
        var textOriginals = new[] { Capture(row), Capture(row+1) };
        var longNote = new string('Ж', 4096) + "Y";
        var textFault = SqlSchema32NoteCommand.CreateGroup(nonce,textOriginals,Guid.NewGuid(),session,
            new Dictionary<long,string> { [row]=longNote, [row+1]=(string?)textOriginals[1].OriginalNote.Value ?? "" },
            Guid.NewGuid());
        var textPrepared = SqlWriteExecutor.Prepare(textFault.Intent,textFault);
        using (var faultConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using (var faultTx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(faultConn,faultTx,nonce);
            var priorText=SqlWritePreparation.Read(faultConn,faultTx,textPrepared.ExecutionScope,textFault.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(priorText.State==SqlWriteJournalState.NotRecorded,"Text fault must be fresh.");
            textFault.Validate(faultConn,faultTx,textFault.Intent);
            using (var inject=new SqlCommand(
                "CREATE TRIGGER dbo.s01_note_text_fault ON dbo.change_log AFTER INSERT AS " +
                "BEGIN SET NOCOUNT ON; UPDATE p SET note=REPLICATE(CONVERT(nvarchar(max),N'Ж'),4096)+N'X' " +
                "FROM dbo.positions p WHERE p.id="+row.ToString(System.Globalization.CultureInfo.InvariantCulture)+
                " AND EXISTS(SELECT 1 FROM inserted i WHERE i.entity=N'position' AND i.entity_id=p.id); END;",
                faultConn,faultTx))
                inject.ExecuteNonQuery();
            var refused=false;
            try { _=textFault.Apply(faultConn,faultTx,textFault.Intent); }
            catch (InvalidOperationException ex) when (ex.Message=="Actual receipt does not match the exact submitted command.")
            { refused=true; }
            finally { faultTx.Rollback(); }
            Check(refused,"Note receipt accepted same-length final chunk substitution.");
        }
        foreach(var originalText in textOriginals)
            Check(originalText.OriginalNote.Equals(Capture(originalText.PositionId).OriginalNote),
                "Long-text rollback changed a group member.");
        Pass("s1_schema32_note_final_chunk_exact_after_audit_rollback");

        // Explicit displayed colour selection shares note CAS and history,
        // but never owns or changes the actual note field.
        var colorIds = new[] { row, row+1 };
        SqlNoteWriteBaseline[] Colors() => SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            colorIds.Select(id=>((long)contract,id)),field:"cost_color").ToArray();
        var originalColors = Colors();
        SqlSchema32NoteCommand ColorGroup(SqlNoteWriteBaseline[] originals, string color) =>
            SqlSchema32NoteCommand.CreateGroup(nonce,originals,Guid.NewGuid(),session,
                colorIds.ToDictionary(id=>id,_=>color),Guid.NewGuid());
        var paint = ColorGroup(originalColors,"#E8F0FE");
        var paintAck = Execute(paint);
        Check(SqlWriteReceipt.IsConfirmed(session,paint.Intent,paintAck) &&
            Colors().All(o=>Equals(o.OriginalNote.Value,"#E8F0FE")),"Atomic color group failed.");
        var clear = ColorGroup(Colors(),"");
        var clearAck = Execute(clear);
        Check(SqlWriteReceipt.IsConfirmed(session,clear.Intent,clearAck) &&
            Colors().All(o=>Equals(o.OriginalNote.Value,"")),"Color clear failed.");
        var undoClear = clear.CreateInverse(session,clearAck,Guid.NewGuid());
        var undoClearAck = Execute(undoClear);
        Check(SqlWriteReceipt.IsConfirmed(session,undoClear.Intent,undoClearAck) &&
            Colors().All(o=>Equals(o.OriginalNote.Value,"#E8F0FE")),"Color Undo failed.");
        var redoClear = undoClear.CreateInverse(session,undoClearAck,Guid.NewGuid());
        var redoClearAck = Execute(redoClear);
        Check(SqlWriteReceipt.IsConfirmed(session,redoClear.Intent,redoClearAck) &&
            Colors().All(o=>Equals(o.OriginalNote.Value,"")),"Color Redo failed.");
        var undoRedoClear = redoClear.CreateInverse(session,redoClearAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoRedoClear.Intent,Execute(undoRedoClear)) &&
            Colors().All(o=>Equals(o.OriginalNote.Value,"#E8F0FE")),"Color inverse after Redo failed.");
        var staleColor = ColorGroup(Colors(),"#FFFF00");
        var foreignColor = SqlSchema32NoteCommand.Create(nonce,Colors()[1],Guid.NewGuid(),peer,"#ABCDEF");
        var foreignAck = Execute(foreignColor);
        Check(SqlWriteReceipt.IsConfirmed(peer,foreignColor.Intent,foreignAck) &&
            Execute(staleColor).State==SqlWriteExecutionState.Rejected &&
            Equals(Colors()[0].OriginalNote.Value,"#E8F0FE"),"Color conflict did not roll back whole group.");
        var undoForeign = foreignColor.CreateInverse(peer,foreignAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,undoForeign.Intent,Execute(undoForeign)),"Foreign color Undo failed.");
        var undoPaint = paint.CreateInverse(session,paintAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoPaint.Intent,Execute(undoPaint)) &&
            Colors().Select(o=>o.OriginalNote).SequenceEqual(originalColors.Select(o=>o.OriginalNote)) &&
            Equals(Capture(row).OriginalNote.Value,"schema32 left") && ReadLegacyRevisionWitness()==rev,
            "Color inverse did not preserve original SQL values, note or revision.");
        // Exercise the real supported 2500-row limit using the existing
        // independent percent fixture (including procurement-linked rows),
        // rather than adding a second fixture or another suite. Capture
        // the complete native selector in one owned Snapshot.
        SqlNoteWriteBaseline[] LargeColors() => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (connection,transaction,token) =>
            {
                using var command = new SqlCommand("""
                    SELECT p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                    WHERE sy.contract_id=@doc AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0 ORDER BY p.id;
                    """,connection,transaction);
                command.Parameters.Add("@doc",SqlDbType.BigInt).Value=percentContract;
                var ids=new List<long>();
                using (var reader=command.ExecuteReader())
                    while(reader.Read()) ids.Add(SqlInteger.ReadInt64(reader,0));
                Check(ids.Count==2500,"Missing exact 2500-row palette fixture.");
                var budget = new SqlFeedProjectionBudget();
                return ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)
                    .SelectMany(batch => SqlPlainPositionRead.ReadSchema32EstimateColors(connection,transaction,
                        batch.Select(id => ((long)percentContract,id)).ToArray(),new HashSet<long>(),budget,token)
                        .Select(pair=>pair.Color)).ToArray();
            },
            default).GetAwaiter().GetResult();
        // A narrow material color capture may legitimately describe a signed
        // KP, but cannot authorize the distinct unsigned estimate palette.
        var signedMaterialColor=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            [(signedContract,signedRow)],field:"cost_color").Single();
        var signedPalette=SqlSchema32NoteCommand.CreateEstimateColor(nonce,[signedMaterialColor],
            Guid.NewGuid(),session,"#E8F0FE",Guid.NewGuid(),[],[]);
        Check(signedPalette.Intent.Expectations.Any(x=>x.Target==
            new SqlWriteTarget(SqlWriteEntity.Contract,signedContract,"locked") &&
            x.Expected.Equals(SqlWriteValue.From(false))) &&
            Execute(signedPalette).State==SqlWriteExecutionState.Rejected &&
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(signedContract,signedRow)],field:"cost_color")
                .Single().OriginalNote.Equals(signedMaterialColor.OriginalNote),
            "Signed material color original authorized the estimate palette.");
        var largeColorOriginals=LargeColors();
        Check(largeColorOriginals.Length==2500 &&
            largeColorOriginals.Select(o=>o.SystemId).Distinct().Count()==1,"Incomplete full-system palette fixture.");
        var largeColorIds=largeColorOriginals.Select(o=>o.PositionId).ToArray();
        SqlSchema32NoteCommand LargePalette(SqlNoteWriteBaseline[] selected,string color) =>
            SqlSchema32NoteCommand.CreateEstimateColor(nonce,selected,Guid.NewGuid(),session,color,Guid.NewGuid(),[],
                [largeColorOriginals[0].SystemId]);
        var largePaint=LargePalette(largeColorOriginals,"#E8F0FE");
        // Factored evidence must match the former complete per-row
        // canonical evidence exactly, including owner and system originals.
        var submitted = largePaint.Intent;
        var unfactored = new SqlWriteIntent(submitted.OperationId,submitted.ClientSessionId,submitted.Kind,submitted.Changes,
            largeColorOriginals.SelectMany(o=>o.Dependencies(requireInEstimate:true,requireUnsignedColor:true))
                .Concat(submitted.Expectations.Where(e=>e.Target.Field=="display_group")),
            submitted.AtomicGroupId,submitted.ProtocolEpoch);
        Check(unfactored.RequestFingerprint==submitted.RequestFingerprint,
            "Factored palette changed canonical dependency evidence.");
        var largePrepared=SqlWriteExecutor.Prepare(largePaint.Intent,largePaint);
        Check(largePrepared.DomainScope.Requests.Count>SqlWriteScopeLocks.MaxDomainRequests &&
            largePrepared.DomainScope.IsEstimateColorSelection,"Large palette did not use exact expanded scopes.");
        var largePaintAck=Execute(largePaint);
        Check(SqlWriteReceipt.IsConfirmed(session,largePaint.Intent,largePaintAck) &&
            largePaintAck.Receipt!.Changes.Count==largeColorIds.Length &&
            LargeColors().All(o=>Equals(o.OriginalNote.Value,"#E8F0FE")),
            "large estimate palette lost atomic members.");
        // The admitted S-01 server is SQL Server 2016+ (R62.02).
        // Exercise the common journal digest on a genuinely large feed event.
        // Never dispatch the mutation again to recover it.
        _ = SqlWriteNotificationCodec.Digest(largePaintAck.Receipt!,largePaint.Intent.ProtocolEpoch,out var notificationBytes);
        Check(notificationBytes>8000,"Large palette did not cross the small notification range.");
        var largeRecovered=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,largePaint.Intent);
        Check(SqlWriteReceipt.IsConfirmed(session,largePaint.Intent,largeRecovered) &&
            largeRecovered.Receipt!.Changes.SequenceEqual(largePaintAck.Receipt!.Changes),
            "Large palette journal recovery lost its exact receipt.");
        var largeClear=LargePalette(LargeColors(),"");
        var largePeer=Make(LargeColors()[^1],peer,"#ABCDEF");
        var largePeerAck=Execute(largePeer);
        Check(SqlWriteReceipt.IsConfirmed(peer,largePeer.Intent,largePeerAck) &&
            Execute(largeClear).State==SqlWriteExecutionState.Rejected &&
            LargeColors().Take(largeColorIds.Length-1).All(o=>Equals(o.OriginalNote.Value,"#E8F0FE")),
            "Stale large palette partially changed its selection.");
        var largePeerUndo=largePeer.CreateInverse(peer,largePeerAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,largePeerUndo.Intent,Execute(largePeerUndo)),
            "large palette peer inverse failed.");
        var largePaintUndo=largePaint.CreateInverse(session,largePaintAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,largePaintUndo.Intent,Execute(largePaintUndo)) &&
            LargeColors().Select(o=>o.OriginalNote).SequenceEqual(largeColorOriginals.Select(o=>o.OriginalNote)),
            "large palette inverse lost native originals.");
        Pass("s1_schema32_color_atomic_clear_history_peer_guard");

        // Materials use a distinct SQL column from the customer's note.
        // Capture both from the same existing bounded projection (including
        // the additional-fields ordinal layout used by estimate receipt readback).
        SqlNoteWriteBaseline MaterialNote() => SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            [(contract,row)],field:"cost_note")[0];
        SqlNoteWriteBaseline ProjectMaterialNote(bool estimateFields) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(connection,transaction,token) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(connection,transaction,token);
                var projected = SqlPositionFeedProjection.Read(connection,transaction,contract,
                    [(row,SqlPositionFeedFields.Note)],token,schema32Fixture:true,
                    includeEstimateFields:estimateFields,includeCostNote:true);
                var note = projected.AdditionalText.Single(n=>n.Field=="cost_note");
                Check(note.ProtocolEpoch==cursor.ProtocolEpoch &&
                    projected.Notes.Single().Field=="note","Materials text projection identity changed.");
                return note;
            },default).GetAwaiter().GetResult();
        var materialOriginal = ProjectMaterialNote(false);
        var customerOriginal = Capture(row).OriginalNote;
        Check(materialOriginal.OriginalNote.Equals(MaterialNote().OriginalNote) &&
            ProjectMaterialNote(true).OriginalNote.Equals(materialOriginal.OriginalNote),
            "Native material note differs between display and receipt layouts.");
        var ownMaterial = Make(materialOriginal,session,"  Внутренняя пометка  ");
        var ownMaterialAck = Execute(ownMaterial);
        Check(SqlWriteReceipt.IsConfirmed(session,ownMaterial.Intent,ownMaterialAck) &&
            Equals(ProjectMaterialNote(true).OriginalNote.Value,"Внутренняя пометка"),
            "Material note write/readback lost its normalized text.");
        var staleMaterial = Make(materialOriginal,peer,"Чужая устаревшая пометка");
        Check(Execute(staleMaterial).State==SqlWriteExecutionState.Rejected,
            "Stale material note overwrote confirmed text.");
        var clearMaterial = Make(MaterialNote(),session,"");
        var clearMaterialAck = Execute(clearMaterial);
        Check(SqlWriteReceipt.IsConfirmed(session,clearMaterial.Intent,clearMaterialAck) &&
            Equals(MaterialNote().OriginalNote.Value,""),"Material note clear failed.");
        var restoreMaterial = clearMaterial.CreateInverse(session,clearMaterialAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,restoreMaterial.Intent,Execute(restoreMaterial)),
            "Material note clear inverse failed.");
        var undoMaterial = ownMaterial.CreateInverse(session,ownMaterialAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoMaterial.Intent,Execute(undoMaterial)) &&
            MaterialNote().OriginalNote.Equals(materialOriginal.OriginalNote) &&
            Capture(row).OriginalNote.Equals(customerOriginal) && ReadLegacyRevisionWitness()==rev,
            "Material note inverse changed native original, customer note or legacy revision.");
        Pass("s1_schema32_material_note_display_clear_conflict_and_exact_own_history");

        // The procurement row already exists in this isolated fixture. A
        // scalar internal note must not grant any financial or color original.
        var procurementNoteRow = row + 400;
        SqlNoteWriteBaseline ProcurementNote() => SqlSchema32NoteCommand.CaptureOwned(cs, nonce,
            [(contract, procurementNoteRow)], field: "cost_note")[0];
        object[] ProcurementWitness()
        {
            using var cmd = new SqlCommand("""
                SELECT id,position_id,supplier_id,cost_price,source,stage
                FROM dbo.procurement WHERE position_id=@id;
                """, conn);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = procurementNoteRow;
            using var reader = cmd.ExecuteReader();
            Check(reader.Read(), "Missing procurement note fixture.");
            var values = new object[reader.FieldCount];
            reader.GetValues(values);
            if (values[3] is double cost) values[3] = BitConverter.DoubleToInt64Bits(cost);
            Check(!reader.Read() && !reader.NextResult(), "Ambiguous procurement note fixture.");
            return values;
        }
        var procurementBefore = ProcurementWitness();
        var procurementOriginal = ProcurementNote();
        var faultNote = Make(procurementOriginal, session, "Terminal note fault");
        var preparedNote = SqlWriteExecutor.Prepare(faultNote.Intent, faultNote);
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            var priorMaterialFault = SqlWritePreparation.Read(conn, tx, preparedNote.ExecutionScope, preparedNote.Intent,
                admitMissing: true, schema32FixtureNonce: nonce);
            Check(priorMaterialFault.State == SqlWriteJournalState.NotRecorded, "Fresh fault note had terminal evidence.");
            faultNote.Validate(conn, tx, faultNote.Intent);
            // The terminal DML barrier separately forbids journal-trigger
            // writes. To exercise the terminal proof itself, perturb the exact
            // material note after Apply and before its terminal receipt.
            var receipt = faultNote.Apply(conn, tx, faultNote.Intent);
            faultNote.VerifyTerminalMaterialNote(conn, tx, receipt);
            using var fault = new SqlCommand(
                "UPDATE dbo.positions SET cost_note=N'Journal changed note' WHERE id=@position;", conn, tx);
            fault.Parameters.Add("@position", SqlDbType.BigInt).Value = procurementNoteRow;
            fault.ExecuteNonQuery();
            SqlWriteReceiptStore.Record(conn, tx, faultNote.Intent, receipt);
            try
            {
                faultNote.VerifyTerminalMaterialNote(conn, tx, receipt);
                throw new InvalidOperationException("Journal fault escaped terminal material-note proof.");
            }
            catch (SqlWriteDependencyException)
            {
                Check(SqlWriteReceiptStore.Lookup(conn, tx, faultNote.Intent).State == SqlWriteJournalState.Recorded,
                    "Material note fault was not detected after journal insertion.");
            }
            finally { tx.Rollback(); }
        }
        Check(ProcurementNote().OriginalNote.Equals(procurementOriginal.OriginalNote),
            "Terminal note fault left partial changes.");
        var onlyNote = Make(procurementOriginal, session, "Пометка закупки");
        var noteAck = Execute(onlyNote);
        Check(SqlWriteReceipt.IsConfirmed(session, onlyNote.Intent, noteAck) &&
            Equals(ProcurementNote().OriginalNote.Value, "Пометка закупки"), "Procurement material note failed.");
        Check(Execute(Make(procurementOriginal, peer, "Устаревшая пометка")).State == SqlWriteExecutionState.Rejected,
            "Stale procurement note overwrote confirmed value.");
        var clearProcurementNote = Make(ProcurementNote(), session, "");
        var clearProcurementAck = Execute(clearProcurementNote);
        Check(SqlWriteReceipt.IsConfirmed(session, clearProcurementNote.Intent, clearProcurementAck) &&
            Equals(ProcurementNote().OriginalNote.Value, ""), "Procurement note clear failed.");
        var restoreProcurementNote = clearProcurementNote.CreateInverse(session, clearProcurementAck, Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session, restoreProcurementNote.Intent, Execute(restoreProcurementNote)),
            "Procurement note clear inverse failed.");
        var undoProcurementNote = onlyNote.CreateInverse(session, noteAck, Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session, undoProcurementNote.Intent, Execute(undoProcurementNote)) &&
            ProcurementNote().OriginalNote.Equals(procurementOriginal.OriginalNote) &&
            ProcurementWitness().SequenceEqual(procurementBefore) && ReadLegacyRevisionWitness() == rev,
            "Procurement note history changed procurement or legacy revision.");
        var unrelated = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (connection, transaction, token) =>
            SqlPlainPositionRead.ReadSchema32ComponentValues(connection, transaction,
                [(contract, procurementNoteRow)], token, new SqlFeedProjectionBudget(), includeQuantity: true),
            default).GetAwaiter().GetResult();
        Check(unrelated.Count == 0, "Procurement note unlocked the component/color/numeric projection.");
        Pass("s1_schema32_procurement_material_note_scalar_only_exact_history");

        // Reuse the isolated supplier-clear fixture without changing its suppliers,
        // group membership or any lasting note values. The component shares the
        // display key but is not a root member of the aggregate.
        {
            var materialGroupIds = new List<(long ContractId, long PositionId)>();
            using (var groupRead = new SqlCommand("""
                SELECT c.id,p.id FROM dbo.positions p
                JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.contracts c ON c.id=sy.contract_id
                WHERE c.name=N'S1 material clear KP' AND p.name=N'S1 clear material'
                ORDER BY p.id;
                """, conn))
            using (var groupReader = groupRead.ExecuteReader())
                while (groupReader.Read())
                    materialGroupIds.Add((groupReader.GetInt64(0), groupReader.GetInt64(1)));
            Check(materialGroupIds.Count == 3, "Missing procurement note group fixture.");
            var materialGroupBefore = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, materialGroupIds, field: "cost_note");
            var materialGroupRoots = materialGroupBefore.Where(o => o.ParentId is null).ToArray();
            var materialGroupChild = materialGroupBefore.Single(o => o.ParentId is not null);
            Check(materialGroupRoots.Length == 2, "Incorrect material note root membership.");
            var materialGroupSelector = SqlCostGroupOriginal.FromOwnedMaterialNotes(materialGroupRoots, "S1 clear material", "шт");
            var materialGroupEdit = SqlSchema32NoteCommand.CreateGroup(nonce, materialGroupRoots, Guid.NewGuid(), session,
                materialGroupRoots.ToDictionary(o => o.PositionId, _ => "Групповая пометка закупки"),
                Guid.NewGuid(), materialGroupSelector);
            var materialGroupAck = Execute(materialGroupEdit);
            Check(SqlWriteReceipt.IsConfirmed(session, materialGroupEdit.Intent, materialGroupAck),
                "Procurement note group was not confirmed.");
            var materialGroupAfter = SqlSchema32NoteCommand.CaptureOwned(cs, nonce, materialGroupIds, field: "cost_note");
            Check(materialGroupAfter.Where(o => o.ParentId is null).All(o => Equals(o.OriginalNote.Value, "Групповая пометка закупки")) &&
                materialGroupAfter.Single(o => o.PositionId == materialGroupChild.PositionId).OriginalNote.Equals(materialGroupChild.OriginalNote),
                "Procurement note group escaped its exact root membership.");
            var staleMaterialGroup = SqlSchema32NoteCommand.CreateGroup(nonce, materialGroupRoots, Guid.NewGuid(), peer,
                materialGroupRoots.ToDictionary(o => o.PositionId, _ => "stale group"), Guid.NewGuid(), materialGroupSelector);
            Check(Execute(staleMaterialGroup).State == SqlWriteExecutionState.Rejected,
                "Stale procurement note group was accepted.");
            var materialGroupUndo = materialGroupEdit.CreateInverse(session, materialGroupAck, Guid.NewGuid());
            Check(SqlWriteReceipt.IsConfirmed(session, materialGroupUndo.Intent, Execute(materialGroupUndo)) &&
                SqlSchema32NoteCommand.CaptureOwned(cs, nonce, materialGroupIds, field: "cost_note")
                    .Zip(materialGroupBefore).All(pair => pair.First.PositionId == pair.Second.PositionId &&
                        pair.First.OriginalNote.Equals(pair.Second.OriginalNote)) &&
                ReadLegacyRevisionWitness() == rev, "Procurement note group inverse changed native originals.");
        }
        Pass("s1_schema32_procurement_material_note_group_roots_and_exact_inverse");

        // A 32-row atomic group and exact local history through the same
        // existing FIFO. Separate rows used by the earlier checks remain intact.
        var groupTargets = Enumerable.Range(20,32).Select(i => ((long)contract,row+i)).ToArray();
        // A second view captures original notes and the notification cursor
        // in one Snapshot before the group commits.
        var bootstrap = SqlPositionFeedBootstrap.CaptureOwnedSchema32NotesAsync(cs,nonce,contract,
            groupTargets.Select(t=>t.Item2)).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var groupOriginals = bootstrap.Notes;
        var publication = new SqlNoteFeedPublicationGate(bootstrap.View,bootstrap.Cursor);
        publication.SetPending(row+20,true);
        SqlNoteFeedRefreshResult Poll(SqlNoteFeedReadTicket ticket) =>
            SqlNoteFeedReadback.ReadOwnedSchema32Async(cs,nonce,ticket)
                .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        IReadOnlyList<SqlNoteWriteBaseline> ReadGroup() =>
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,groupTargets);
        bool MatchesForward() => ReadGroup().Zip(groupOriginals).All(pair=>
            pair.First.PositionId==pair.Second.PositionId &&
            Equals(pair.First.OriginalNote.Value,"group "+pair.Second.PositionId));
        Check(Equals(groupOriginals[0].OriginalNote.Value,"  original \t\r\n") &&
            Equals(groupOriginals[1].OriginalNote.Value,"") && groupOriginals[2].OriginalNote.Value is null,
            "Missing exact history originals.");
        var inputs = groupOriginals.ToDictionary(o=>o.PositionId,o=>"group "+o.PositionId);
        var group = SqlSchema32NoteCommand.CreateGroup(nonce,groupOriginals,Guid.NewGuid(),session,inputs,Guid.NewGuid());
        SqlWriteExecutionResult Dispatch(SqlSchema32NoteCommand command)
        {
            var queued = leftQueue.EnqueueScoped(SqlWriteExecutor.Prepare(command.Intent,command),leftGate.Reserve())
                .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
            if (!queued.Saved || queued.ScopedResult is not { } result ||
                !SqlWriteReceipt.IsConfirmed(session,command.Intent,result))
                throw new InvalidOperationException("Owned history FIFO did not confirm exact receipt.");
            return result;
        }
        foreach (var before in groupOriginals.Take(3))
        {
            var clearNote=Make(before,session," \t ");
            var expectedNote=before.OriginalNote.Value is null ? before.OriginalNote : SqlWriteValue.From("");
            var confirmedClear=Dispatch(clearNote);
            var clearReceipt=confirmedClear.Receipt!.Changes.Single();
            Check(clearReceipt.Before.Equals(before.OriginalNote) && clearReceipt.After.Equals(expectedNote) &&
                Capture(before.PositionId).OriginalNote.Equals(expectedNote),
                "Single note clear did not preserve exact NULL/empty evidence.");
            if (!before.OriginalNote.Equals(expectedNote))
            {
                var inverseNote=clearNote.CreateInverse(session,confirmedClear,Guid.NewGuid());
                _=Dispatch(inverseNote);
                Check(Capture(before.PositionId).OriginalNote.Equals(before.OriginalNote),
                    "Single note clear inverse lost exact original whitespace.");
            }
        }
        Check(ReadLegacyRevisionWitness()==rev,"Single note clear changed the global revision.");
        Pass("s1_schema32_single_note_clear_exact_null_empty_whitespace_and_inverse");

        var appliedGroup = Dispatch(group);
        Check(appliedGroup.Receipt?.Changes.Count==32 &&
            MatchesForward(),"Atomic schema32 note group incomplete.");
        var duplicate = Execute(group);
        Check(duplicate.AlreadyRecorded && SqlWriteReceipt.IsConfirmed(session,group.Intent,duplicate),
            "Group duplicate did not return its recorded receipt.");
        Pass("s1_schema32_atomic32_group_and_duplicate_ack");

        var pendingTicket = publication.TryBegin()!;
        var deferred = Poll(pendingTicket);
        Check(deferred.State==SqlNoteFeedRefreshState.DeferredPendingInput && deferred.Originals.Count==0 &&
            publication.Reject(deferred) && ReferenceEquals(publication.Cursor,bootstrap.Cursor),
            "Feed advanced across a pending editor.");
        publication.SetPending(row+20,false);
        var ready = Poll(publication.TryBegin()!);
        Check(ready.State==SqlNoteFeedRefreshState.Ready && ready.Originals.Count==32 &&
            ready.Originals.All(o=>Equals(o.OriginalNote.Value,inputs[o.PositionId]) && o.Schema32Fixture) &&
            publication.CanPublish(ready),"Schema32 feed failed to converge to the confirmed group.");
        // Simulate publication on the owner thread, then acknowledge its exact cursor.
        var displayed = groupOriginals.ToDictionary(o=>o.PositionId);
        foreach (var note in ready.Originals) displayed[note.PositionId]=note;
        Check(publication.ConfirmPublished(ready) && !publication.ConfirmPublished(ready),
            "Feed cursor did not advance exactly once.");
        Pass("s1_schema32_feed_pending_input_defers_group_then_publishes_exact_notes");

        // Refuse a foreign owner, unknown outcome and operation ID reuse.
        void InverseMustRefuse(Guid owner, SqlWriteExecutionResult result, Guid operation)
        {
            try
            {
                _ = group.CreateInverse(owner,result,operation);
                throw new Exception("Invalid inverse evidence accepted.");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        }
        InverseMustRefuse(peer,appliedGroup,Guid.NewGuid());
        InverseMustRefuse(session,new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid());
        InverseMustRefuse(session,appliedGroup,group.Intent.OperationId);
        var undo = group.CreateInverse(session,appliedGroup,Guid.NewGuid());
        // A foreign confirmed note on another row cannot be overwritten by Undo.
        var peerOutside = Make(Capture(row+100),peer,"peer outside group");
        Check(Execute(peerOutside).State==SqlWriteExecutionState.ConfirmedApplied,"Peer outside group failed.");
        var undone = Dispatch(undo);
        var restored = SqlSchema32NoteCommand.CaptureOwned(cs,nonce,groupTargets);
        Check(restored.Zip(groupOriginals).All(pair=>pair.First.OriginalNote.Equals(pair.Second.OriginalNote)) &&
            Equals(Capture(row+100).OriginalNote.Value,"peer outside group"),"Undo lost exact originals or peer note.");
        var redo = undo.CreateInverse(session,undone,Guid.NewGuid());
        var redone = Dispatch(redo);
        Check(redone.Receipt?.Changes.Count==32 &&
            MatchesForward(),"Redo did not restore exact own group.");
        Pass("s1_schema32_fifo_group_undo_redo_exact_null_empty_whitespace_and_peer_preservation");

        var staleUndo = redo.CreateInverse(session,redone,Guid.NewGuid());
        var peerInside = Make(Capture(row+20),peer,"peer inside group");
        Check(Execute(peerInside).State==SqlWriteExecutionState.ConfirmedApplied,"Peer inside group failed.");
        var refusedUndo = Execute(staleUndo);
        Check(refusedUndo.State==SqlWriteExecutionState.Rejected &&
            refusedUndo.Conflict is { Isolated:true } && Equals(refusedUndo.Conflict.Current.Value,"peer inside group") &&
            refusedUndo.Conflict.Entered.Equals(groupOriginals[0].OriginalNote) &&
            ReadGroup().Skip(1).All(o=>Equals(o.OriginalNote.Value,inputs[o.PositionId])),
            "Stale inverse overwrote a peer or partially applied the group.");
        Check(Equals(Capture(row+20).OriginalNote.Value,"peer inside group") &&
            ReadLegacyRevisionWitness()==rev,"Stale inverse changed peer or global revision.");
        Pass("s1_schema32_group_inverse_refuses_whole_group_after_peer_overlap");

        // Several own/peer operations since the last poll collapse to the
        // current exact row values; no stale undo value is replayed to the view.
        var converged = Poll(publication.TryBegin()!);
        Check(converged.State==SqlNoteFeedRefreshState.Ready && converged.Originals.Count==32 &&
            converged.Originals.All(o=>Equals(o.OriginalNote.Value,
                o.PositionId==row+20 ? "peer inside group" : inputs[o.PositionId])),
            "Feed did not coalesce undo, redo and peer edits to current SQL.");
        foreach (var note in converged.Originals) displayed[note.PositionId]=note;
        Check(publication.ConfirmPublished(converged) &&
            Equals(displayed[row+20].OriginalNote.Value,"peer inside group"),
            "Peer note was not published.");
        Pass("s1_schema32_feed_coalesces_history_and_peer_write_to_current_values");

        // Run direct numeric candidates only after the note-only rehearsal.
        // The helper explicitly admits the second fixture kind and drains its
        // own existing FIFO before returning. Both kinds remain enabled for freeze.
        var numeric = SqlSchema32NumericChecks.Run(cs,nonce,epoch,session,peer,contract,row,
            otherContract,otherRow,signedContract,signedRow);
        results.AddRange(numeric.Outcomes);
        // Reuse the already seeded ordinary component and the now enabled
        // numeric kind; both edits start from the same displayed Snapshot.
        SqlScopedNumericCell[] ComponentNumbers() =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(connection,transaction,token) =>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(connection,transaction,token);
                var projected=SqlPlainPositionRead.ReadSchema32ComponentValues(connection,transaction,
                    [(reorderContract,childId)],token,new SqlFeedProjectionBudget(),includeQuantity:true).Single();
                var cells=SqlScopedNumericCell.FromProjection(projected.Numbers,token);
                Check(cells.Length==2 && cells.All(c=>c.Identity.ComponentNumeric &&
                    c.Identity.ParentId==parentId && c.Identity.ProtocolEpoch==cursor.ProtocolEpoch),
                    "Component numeric originals lost parent, field or epoch.");
                return cells;
            },default).GetAwaiter().GetResult();
        var componentNumbers=ComponentNumbers();
        var componentQuantity=componentNumbers.Single(c=>c.Field==SqlPositionNumericField.Quantity);
        var componentPurchase=componentNumbers.Single(c=>c.Field==SqlPositionNumericField.PurchasePrice);
        var componentQuantityWrite=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,componentQuantity,
            Guid.NewGuid(),session,"3*7",requireInEstimate:true);
        var componentPurchaseWrite=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,componentPurchase,
            Guid.NewGuid(),peer,"123.45",requireInEstimate:true);
        try
        {
            _=SqlSchema32NoteCommand.Create(nonce,componentQuantity.Identity,Guid.NewGuid(),session,"Not a note");
            throw new Exception("Component numeric identity admitted a text write.");
        }
        catch(ArgumentException) { }
        try
        {
            _=new SqlScopedNumericCell(componentQuantity.Identity,SqlPositionNumericField.SalePrice,
                SqlWriteValue.From(1d),SqlWriteValue.From(null));
            throw new Exception("Component numeric identity admitted a selling price.");
        }
        catch(ArgumentException) { }
        SqlWriteExecutionResult ExecuteComponent(SqlPurchasePriceKeyCommand c) => SqlWriteExecutor.Execute(cs,c.Intent,c);
        var quantityAck=ExecuteComponent(componentQuantityWrite);
        var purchaseAck=ExecuteComponent(componentPurchaseWrite);
        Check(SqlWriteReceipt.IsConfirmed(session,componentQuantityWrite.Intent,quantityAck) &&
            SqlWriteReceipt.IsConfirmed(peer,componentPurchaseWrite.Intent,purchaseAck),
            "Independent component quantity/purchase fields did not confirm.");
        var componentReadback=ComponentNumbers().ToDictionary(c=>(c.PositionId,SqlPositionNumericPolicy.Column(c.Field)));
        Check(componentQuantityWrite.MatchesOwnedReadback(quantityAck.Receipt!,componentReadback) &&
            componentPurchaseWrite.MatchesOwnedReadback(purchaseAck.Receipt!,componentReadback),
            "Component native readback lost a peer formula or exact identity.");
        var staleComponentNumber=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,componentQuantity,
            Guid.NewGuid(),peer,"99",requireInEstimate:true);
        Check(ExecuteComponent(staleComponentNumber).State==SqlWriteExecutionState.Rejected,
            "Stale component quantity overwrote the confirmed value.");
        var quantityInverse=componentQuantityWrite.CreateInverse(session,quantityAck,Guid.NewGuid());
        var quantityUndo=ExecuteComponent(quantityInverse);
        Check(SqlWriteReceipt.IsConfirmed(session,quantityInverse.Intent,quantityUndo) &&
            componentPurchaseWrite.MatchesOwnedReadback(purchaseAck.Receipt!,
                ComponentNumbers().ToDictionary(c=>(c.PositionId,SqlPositionNumericPolicy.Column(c.Field)))),
            "Component quantity undo changed peer purchase price.");
        var purchaseInverse=componentPurchaseWrite.CreateInverse(peer,purchaseAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,purchaseInverse.Intent,ExecuteComponent(purchaseInverse)),
            "Component purchase inverse failed.");
        var restoredNumbers=ComponentNumbers().ToDictionary(c=>c.Field);
        Check(componentNumbers.All(c=>c.Value.Equals(restoredNumbers[c.Field].Value) &&
            c.FormulaEvidence.Equals(restoredNumbers[c.Field].FormulaEvidence)) &&
            ReadLegacyRevisionWitness()==rev,"Component numeric inverse lost exact original or global revision.");
        Pass("s1_schema32_material_component_numeric_formula_peer_and_inverse");

        // A non-summary component has independent manual area, unlike a
        // child of an m² summary whose root quantity is a derived write.
        SqlScopedNumericCell ComponentArea() =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(connection,transaction,token) =>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(connection,transaction,token);
                var captured=SqlPurchasePriceOriginal.ReadSchema32ComponentAreas(connection,transaction,
                    [(reorderContract,childId)],token,new SqlFeedProjectionBudget()).Single();
                Check(captured.Identity.ParentId==parentId && captured.Identity.ComponentNumeric &&
                    captured.ProtocolEpoch==cursor.ProtocolEpoch,"Component area lost native parent or epoch.");
                return SqlScopedNumericCell.From(captured);
            },default).GetAwaiter().GetResult();
        var areaBefore=ComponentArea();
        var parentQty=Scalar(FormattableString.Invariant($"SELECT qty FROM dbo.positions WHERE id={parentId}"));
        SqlPurchasePriceKeyCommand AreaEdit(SqlScopedNumericCell basis,Guid owner,string input) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,basis,Guid.NewGuid(),owner,input,requireInEstimate:true);
        var editArea=AreaEdit(areaBefore,session,"2*1,5");
        var staleArea=AreaEdit(areaBefore,peer,"4");
        var areaAck=ExecuteComponent(editArea);
        var areaAfter=ComponentArea();
        Check(SqlWriteReceipt.IsConfirmed(session,editArea.Intent,areaAck) &&
            areaAfter.Value.Equals(SqlWriteValue.From(3d)) &&
            editArea.MatchesOwnedReadback(areaAck.Receipt!,
                new Dictionary<(long,string),SqlScopedNumericCell>{{(childId,"area_manual"),areaAfter}}),
            "Component manual area failed native publication.");
        Check(ExecuteComponent(staleArea).State==SqlWriteExecutionState.Rejected,
            "Stale component area overwrote another user's confirmed value.");
        var clearArea=AreaEdit(areaAfter,session,"");
        var areaClearAck=ExecuteComponent(clearArea);
        Check(SqlWriteReceipt.IsConfirmed(session,clearArea.Intent,areaClearAck) &&
            ComponentArea().Value.Value is null,"Component manual area clear lost SQL NULL.");
        var undoArea=clearArea.CreateInverse(session,areaClearAck,Guid.NewGuid());
        var undoAreaAck=ExecuteComponent(undoArea);
        Check(SqlWriteReceipt.IsConfirmed(session,undoArea.Intent,undoAreaAck) &&
            ComponentArea().Value.Equals(SqlWriteValue.From(3d)),"Component clear inverse failed.");
        var restoreArea=editArea.CreateInverse(session,areaAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,restoreArea.Intent,ExecuteComponent(restoreArea)) &&
            ComponentArea().Value.Equals(areaBefore.Value) &&
            Equals(Scalar(FormattableString.Invariant($"SELECT qty FROM dbo.positions WHERE id={parentId}")),parentQty) &&
            ComponentNumbers().All(c=>c.Value.Equals(restoredNumbers[c.Field].Value) &&
                c.FormulaEvidence.Equals(restoredNumbers[c.Field].FormulaEvidence)) &&
            ReadLegacyRevisionWitness()==rev,"Component area changed parent/peer values or global revision.");
        Pass("s1_schema32_component_manual_area_native_null_conflict_and_inverse");
        var finance = SqlSchema32FinancialFieldsChecks.Run(cs,nonce,epoch,session,peer,contract,row,
            otherContract,otherRow,signedContract,signedRow,percentContract);
        results.AddRange(finance.Outcomes);
        var aggregates = SqlSchema32FinancialSnapshotChecks.Run(cs,nonce,session,peer,contract,row,otherContract,percentContract);
        results.AddRange(aggregates.Outcomes);
        var structural = SqlSchema32StructuralChecks.Run(cs,nonce,epoch,session,peer,structuralContract,
            structuralRow,contract,row,signedContract,signedRow);
        results.AddRange(structural.Outcomes);
        var mixed = SqlSchema32MixedCellChecks.Run(cs,nonce,session,peer,contract,row,row+400);
        results.AddRange(mixed.Outcomes);
        var sectionOrder = SqlSchema32SectionOrderChecks.Run(cs,nonce,session,peer,reorderContract,reorderRow,contract,row,signedContract,otherContract);
        results.AddRange(sectionOrder.Outcomes);
        var positionOrder = SqlSchema32PositionOrderChecks.Run(cs,nonce,session,peer,reorderContract,reorderRow);
        results.AddRange(positionOrder.Outcomes);
        results.Add(SqlSchema32RootPositionInsertChecks.Run(cs,nonce,session,peer));
        // Estimate signing is a separate lifecycle from signing acts.
        // Exercise the existing linked legal fixture without touching its content.
        var signDoc=Convert.ToInt32(Scalar("SELECT id FROM dbo.contracts WHERE name=N'S1 linked KS main'"));
        Check(signDoc>0,"Missing linked estimate signature fixture.");
        var revBefore=Scalar("SELECT [value] FROM dbo.meta WHERE [key]=N'rev'");
        const string signatureKind=SqlServerWorkspace.SqlContractLockCommand.FixtureKind;
        void SetSignatureAdmission(bool enabled)
        {
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=@kind AND protocol_version=2",conn,tx);
            cmd.Parameters.Add("@enabled",SqlDbType.Bit).Value=enabled;
            cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=signatureKind;
            Check(cmd.ExecuteNonQuery()==1,"Missing estimate signature registration.");
            tx.Commit();
        }
        SqlServerWorkspace.SqlContractLockCommand.Original CaptureSignature() 
        {
            var review=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(c,t,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,t,ct).Cursor;
                var estimate=GmcSmeta.Core.Domain.EstimateReader.LoadSqlAsync(c,signDoc,ct,t,
                    includeDiscount:true,captureNativeSectionOrders:true).GetAwaiter().GetResult();
                var doc=GmcSmeta.Core.Domain.Workspace.ReadDocumentMetadata(c,signDoc,ct,t)
                    ?? throw new InvalidOperationException("Missing signature metadata.");
                return (Estimate:estimate,Doc:doc,Cursor:cursor);
            },default).GetAwaiter().GetResult();
            return SqlServerWorkspace.SqlContractLockCommand.CaptureReviewedAsync(cs,nonce,
                review.Estimate,review.Doc,review.Cursor).GetAwaiter().GetResult();
        }
        Check(Equals(Scalar("SELECT CONVERT(int,enabled) FROM dbo.gmc_write_adapters WHERE kind=N'fixture32_contract_lock'"),0),
            "Estimate signature was enabled by default.");
        SetSignatureAdmission(true);
        try
        {
            var signatureOriginal=CaptureSignature();
            Check(!signatureOriginal.Locked && signatureOriginal.Identity.Kind=="main","Unexpected linked estimate signature state.");
            // A receipt INSERT can itself trigger business DML. Test both a
            // signature field and a customer-price graph mutation in rollback-only transactions.
            foreach (var signatureFieldFault in new[] { true, false })
            {
                var disturbedSignature=SqlServerWorkspace.SqlContractLockCommand.Create(nonce,signatureOriginal,true,
                    Guid.NewGuid(),session,"S1 rollback signer",DateTime.Now);
                var preparedSignature=SqlWriteExecutor.Prepare(disturbedSignature.Intent,disturbedSignature);
                using (var faultSignature=conn.BeginTransaction(IsolationLevel.ReadCommitted))
                {
                    SqlWriteClientAdmission.RequireOwnedFixture(conn,faultSignature,nonce);
                    var priorSignature=SqlWritePreparation.Read(conn,faultSignature,preparedSignature.ExecutionScope,
                        preparedSignature.Intent,admitMissing:true,schema32FixtureNonce:nonce);
                    Check(priorSignature.State==SqlWriteJournalState.NotRecorded,"Signature fault requires a fresh intent.");
                    disturbedSignature.Validate(conn,faultSignature,disturbedSignature.Intent);
                    var idLiteral=signDoc.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var faultDml=signatureFieldFault
                        ? $"UPDATE dbo.contracts SET locked_by=N'wrong late signer' WHERE id={idLiteral};"
                        : $"UPDATE p SET price=price+1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id={idLiteral};";
                    using var triggerSignature=new SqlCommand($"""
                        CREATE TRIGGER dbo.s1_fixture_estimate_signature_journal ON dbo.gmc_write_operations AFTER INSERT AS
                        BEGIN
                            SET NOCOUNT ON;
                            IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{disturbedSignature.Intent.OperationId:D}')
                            BEGIN
                                {faultDml}
                            END;
                        END;
                        """,conn,faultSignature);
                    triggerSignature.ExecuteNonQuery();
                    var refusedSignature=false;
                    try { _=disturbedSignature.ApplyAndRecord(conn,faultSignature,disturbedSignature.Intent); }
                    catch(DBConcurrencyException ex) when(ex.Message=="Подпись или содержание сметы не подтверждены.")
                    {
                        refusedSignature=SqlWriteReceiptStore.Lookup(conn,faultSignature,disturbedSignature.Intent).State==
                            SqlWriteJournalState.Recorded;
                    }
                    // A terminal business guard can reject the journal-trigger
                    // injection before the final native graph proof is reached.
                    catch (SqlException error) when (error.Number == 51005 &&
                        error.Message.Contains("Missing operation ownership or terminal operation", StringComparison.Ordinal))
                    { refusedSignature = true; }
                    finally { if (faultSignature.Connection is not null) faultSignature.Rollback(); }
                    Check(refusedSignature,"Signature accepted a changed native postimage after journal INSERT.");
                }
                using var signatureJournal=new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_operations WHERE operation_id=@operation",conn);
                signatureJournal.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=disturbedSignature.Intent.OperationId;
                Check(CaptureSignature()==signatureOriginal && (int)signatureJournal.ExecuteScalar()! == 0,
                    "Signature rollback leaked changed content or a durable receipt.");
            }
            var sign=SqlServerWorkspace.SqlContractLockCommand.Create(nonce,signatureOriginal,true,Guid.NewGuid(),session,
                "S1 signature owner",new DateTime(2026,12,15,12,0,0).AddTicks(1234567));
            var staleSignature=SqlServerWorkspace.SqlContractLockCommand.Create(nonce,signatureOriginal,true,Guid.NewGuid(),peer,
                "S1 stale signer",new DateTime(2026,12,15,12,0,1));
            _=SqlWriteReceipt.RequireConfirmed(session,sign.Intent,SqlWriteExecutor.Execute(cs,sign.Intent,sign));
            _=SqlWriteReceipt.RequireConfirmed(session,sign.Intent,SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,sign.Intent));
            Check(SqlWriteExecutor.Execute(cs,staleSignature.Intent,staleSignature).State==SqlWriteExecutionState.Rejected,
                "A stale estimate signature overwrote the first signer.");
            var signed=CaptureSignature();
            Check(signed.Locked && signed.LockedBy=="S1 signature owner" &&
                signed.LockedAt==new DateTime(2026,12,15,12,0,0).AddTicks(1234567) &&
                signed.Content==signatureOriginal.Content,"Native estimate signature or reviewed content changed.");
            var unlock=SqlServerWorkspace.SqlContractLockCommand.Create(nonce,signed,false,Guid.NewGuid(),session,
                "S1 signature owner",DateTime.Now);
            _=SqlWriteReceipt.RequireConfirmed(session,unlock.Intent,SqlWriteExecutor.Execute(cs,unlock.Intent,unlock));
            var unlocked=CaptureSignature();
            Check(!unlocked.Locked && unlocked.LockedBy=="" && unlocked.LockedAt is null &&
                unlocked.Content==signatureOriginal.Content && Equals(revBefore,Scalar("SELECT [value] FROM dbo.meta WHERE [key]=N'rev'")),
                "Unlock failed to restore canonical signature state or modified the legacy revision.");
            Pass("s1_schema32_estimate_signature_linked_exact_peer_reject_and_unlock_no_revision");
        }
        finally { SetSignatureAdmission(false); }
        var ksCharge=SqlSchema32ActChargeChecks.Run(cs,nonce,session,peer,ksContract,signedKsContract);
        results.AddRange(ksCharge.Outcomes);
        var files = SqlSchema32FileChecks.Run(cs,nonce,session,peer,filesFixture);
        results.AddRange(files.Outcomes);
        if (SqlSchema32InvoiceImportChecks.LinkedNotePilotEnabled)
        {
            SqlSchema32InvoiceImportChecks.VerifyLinkedNoteAfterSlot(cs, nonce, session, peer);
            Pass("s1_schema32_r31_first_linked_note_protected_receipt_recovery_and_rollback");
        }
        results.Add(SqlSchema32ObjectHeaderChecks.Run(cs,nonce,session,peer,contract));
        if (contractHeaderFixture)
            results.Add(SqlSchema32ContractHeaderChecks.Run(cs,nonce,session,peer,contract));
        results.Add(SqlSchema32EmptyAgreementCreateChecks.Run(cs,nonce,session,peer));
        var wpf = Environment.GetEnvironmentVariable("GMC_S1_WPF_CHECK_EXE");
        if (!string.IsNullOrWhiteSpace(wpf))
        {
            // Different untouched rows; one explicit child process with two
            // independent UI owners, not a regular application startup.
            var supplierId = Convert.ToInt64(Scalar("SELECT id FROM dbo.suppliers WHERE name=N'Цех S1 fixture'"));
            SqlScopedWpfChildCheck.Run(wpf,cs,Guid.ParseExact(nonce,"N"),contract,row+600,row+601,schema32:true,
                procurementRows:[row+430,row+431],supplierId:supplierId,ksContract:ksContract);
            Pass("s1_schema32_wpf_actual_ks_editor_scoped_read_only_binding");
            Pass("s1_schema32_wpf_actual_ks_editor_scoped_charge_quantity_history");
            Pass("s1_schema32_wpf_actual_ks_tree_scoped_group_write");
            Pass("s1_schema32_wpf_note_owner_independent_conflict_pending_readback_and_detach");
            Pass("s1_schema32_wpf_numeric_same_row_formulas_history_and_planning");
            Pass("s1_schema32_wpf_numeric_pending_conflict_and_recovery");
            Pass("s1_schema32_wpf_financial_owner_coherent_amounts_and_selected_cells");
            Pass("s1_schema32_wpf_financial_formula_only_pending_and_amount_reuse");
            Pass("s1_schema32_wpf_procurement_independent_inputs_companions_and_supplier_history");
            Pass("s1_schema32_wpf_procurement_atomic_group_history_and_conflict_recovery");
            Pass("s1_schema32_wpf_numeric_atomic_group_history_preserves_foreign_formula");
            Pass("s1_schema32_wpf_note_atomic_group_conflict_preserves_raw_input");
            Pass("s1_schema32_wpf_mixed_group_publication_history_and_recovery");
        }

        // Seal both existing FIFO owners before the server-side freeze. Do
        // not restore adapter admission or remove guards on this fixture.
        Task.WhenAll(leftQueue.SealScopedAndDrainAsync(),rightQueue.SealScopedAndDrainAsync())
            .WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        var afterStop = Make(Capture(row),session,"must not save after stop");
        var stopped = SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(cs,nonce,epoch);
        Check(stopped.DisabledKinds == SqlWriteProtocolAdmission.Fixture32Kinds.Count() && Equals(Scalar("SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE enabled=1"),0),
            "Schema32 freeze did not close all reviewed writers.");
        foreach (var pair in finance.Recovery)
        {
            var blocked = SqlWriteExecutor.Execute(cs,pair.DelayedIntent,pair.DelayedAdapter);
            Check(blocked.State==SqlWriteExecutionState.Rejected &&
                SqlWriteReceipt.IsConfirmed(session,pair.ConfirmedIntent,
                    SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,pair.ConfirmedIntent)) &&
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,pair.DelayedIntent).State==SqlWriteExecutionState.ConfirmedFenced &&
                SqlWriteExecutor.Execute(cs,pair.DelayedIntent,pair.DelayedAdapter).State==SqlWriteExecutionState.ConfirmedFenced,
                "Frozen financial route lost receipt or admitted replay.");
        }
        Pass("s1_schema32_financial_fields_freeze_preserves_receipts_and_fences_delayed_writes");
        Check(SqlWriteExecutor.Execute(cs,files.Delayed.Intent,files.Delayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,files.Confirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,files.Confirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,files.Delayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,files.Delayed.Intent,files.Delayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen PDF registration lost receipt or admitted replay.");
        Pass("s1_schema32_file_freeze_preserves_receipt_and_fences_delayed_registration");
        foreach (var pair in structural.Recovery)
        {
            var blocked = SqlWriteExecutor.Execute(cs,pair.DelayedIntent,pair.DelayedAdapter);
            Check(blocked.State==SqlWriteExecutionState.Rejected &&
                SqlWriteReceipt.IsConfirmed(session,pair.ConfirmedIntent,
                    SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,pair.ConfirmedIntent)) &&
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,pair.DelayedIntent).State==SqlWriteExecutionState.ConfirmedFenced &&
                SqlWriteExecutor.Execute(cs,pair.DelayedIntent,pair.DelayedAdapter).State==SqlWriteExecutionState.ConfirmedFenced,
                "Frozen structural route lost receipt or admitted replay.");
        }
        Pass("s1_schema32_structural_and_smr_freeze_preserves_receipts");
        Check(SqlWriteExecutor.Execute(cs,sectionOrder.Delayed.Intent,sectionOrder.Delayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,sectionOrder.Confirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,sectionOrder.Confirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,sectionOrder.Delayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,sectionOrder.Delayed.Intent,sectionOrder.Delayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen reorder lost receipt or admitted replay.");
        Pass("s1_schema32_section_order_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,positionOrder.Delayed.Intent,positionOrder.Delayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,positionOrder.Confirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,positionOrder.Confirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,positionOrder.Delayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,positionOrder.Delayed.Intent,positionOrder.Delayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen position reorder lost receipt or admitted replay.");
        Pass("s1_schema32_position_order_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,ksCharge.Delayed.Intent,ksCharge.Delayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,ksCharge.Confirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.Confirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.Delayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,ksCharge.Delayed.Intent,ksCharge.Delayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen KS charge lost receipt or admitted replay.");
        Pass("s1_schema32_act_charge_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,ksCharge.QuantityDelayed.Intent,ksCharge.QuantityDelayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,ksCharge.QuantityConfirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.QuantityConfirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.QuantityDelayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,ksCharge.QuantityDelayed.Intent,ksCharge.QuantityDelayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen KS quantity lost receipt or admitted replay.");
        Pass("s1_schema32_act_quantity_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,ksCharge.SignatureDelayed.Intent,ksCharge.SignatureDelayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,ksCharge.SignatureConfirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.SignatureConfirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.SignatureDelayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,ksCharge.SignatureDelayed.Intent,ksCharge.SignatureDelayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen KS signature lost receipt or admitted replay.");
        Pass("s1_schema32_act_signature_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,ksCharge.LifecycleDelayed.Intent,ksCharge.LifecycleDelayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,ksCharge.LifecycleConfirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.LifecycleConfirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.LifecycleDelayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,ksCharge.LifecycleDelayed.Intent,ksCharge.LifecycleDelayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen KS lifecycle lost receipt or admitted replay.");
        Pass("s1_schema32_act_lifecycle_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,ksCharge.GroupDelayed.Intent,ksCharge.GroupDelayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,ksCharge.GroupConfirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.GroupConfirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.GroupDelayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,ksCharge.GroupDelayed.Intent,ksCharge.GroupDelayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen KS-3 writer lost receipt or admitted replay.");
        Pass("s1_schema32_ks_group_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,ksCharge.PropertiesDelayed.Intent,ksCharge.PropertiesDelayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,ksCharge.PropertiesConfirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.PropertiesConfirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.PropertiesDelayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,ksCharge.PropertiesDelayed.Intent,ksCharge.PropertiesDelayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen KS properties writer lost receipt or admitted replay.");
        Pass("s1_schema32_act_properties_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,ksCharge.AdjustmentDelayed.Intent,ksCharge.AdjustmentDelayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,ksCharge.AdjustmentConfirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.AdjustmentConfirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.AdjustmentDelayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,ksCharge.AdjustmentDelayed.Intent,ksCharge.AdjustmentDelayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen KS adjustment lost receipt or admitted replay.");
        Pass("s1_schema32_act_adjustment_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,ksCharge.ContractDiscountDelayed.Intent,ksCharge.ContractDiscountDelayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,ksCharge.ContractDiscountConfirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.ContractDiscountConfirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,ksCharge.ContractDiscountDelayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,ksCharge.ContractDiscountDelayed.Intent,ksCharge.ContractDiscountDelayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen contract discount lost receipt or admitted replay.");
        Pass("s1_schema32_contract_discount_freeze_and_terminal_evidence");
        Check(SqlWriteExecutor.Execute(cs,mixed.Delayed.Intent,mixed.Delayed).State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,mixed.Confirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,mixed.Confirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,mixed.Delayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,mixed.Delayed.Intent,mixed.Delayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen mixed route lost receipt or admitted replay.");
        Pass("s1_schema32_mixed_freeze_preserves_outer_receipt_and_fences_delayed_group");
        var frozenAggregate = aggregates.Snapshot.ReadNextOwnedSchema32Async(cs,nonce,aggregates.Gate.TryBegin()!)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(frozenAggregate.Next is null && frozenAggregate.Readback.State==SqlNoteFeedRefreshState.RequiresResync &&
            frozenAggregate.Readback.Reason=="Schema32FinancialAdmissionChanged" &&
            aggregates.Gate.Reject(frozenAggregate.Readback) && ReferenceEquals(aggregates.Gate.Cursor,aggregates.Snapshot.Cursor),
            "Frozen aggregate continued publishing or advanced its cursor.");
        aggregates.Gate.Close();
        Pass("s1_schema32_financial_snapshot_freeze_refuses_idle_refresh");
        var numericBlocked = SqlWriteExecutor.Execute(cs,numeric.Delayed.Intent,numeric.Delayed);
        Check(numericBlocked.State==SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,numeric.Confirmed.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,numeric.Confirmed.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,numeric.Delayed.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            SqlWriteExecutor.Execute(cs,numeric.Delayed.Intent,numeric.Delayed).State==SqlWriteExecutionState.ConfirmedFenced,
            "Frozen numeric route lost ACK or allowed delayed replay.");
        Pass("s1_schema32_numeric_freeze_preserves_receipt_and_fences_delayed_operation");
        Check(Execute(afterStop).State == SqlWriteExecutionState.Rejected &&
            SqlWriteReceipt.IsConfirmed(session,left.Intent,SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,left.Intent)) &&
            SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,afterStop.Intent).State == SqlWriteExecutionState.ConfirmedFenced &&
            Execute(afterStop).State == SqlWriteExecutionState.ConfirmedFenced,
            "Freeze did not preserve terminal evidence or block delayed submission.");
        var frozenCursor = publication.Cursor;
        var frozenFeed = Poll(publication.TryBegin()!);
        Check(frozenFeed.State==SqlNoteFeedRefreshState.RequiresResync && frozenFeed.Originals.Count==0 &&
            publication.Reject(frozenFeed) && ReferenceEquals(publication.Cursor,frozenCursor) &&
            publication.TryBegin() is null,"Frozen schema32 feed remained admitted or advanced its cursor.");
        Pass("s1_schema32_feed_freeze_requires_new_bootstrap_without_cursor_advance");
        RequireRawGuardRefusal(true, SqlSchema32NoteCommand.CommandKind);
        var repeatedStop = SqlWriteProtocolFreeze.FreezeOwnedSchema32Fixture(cs,nonce,epoch);
        Check(repeatedStop.DisabledKinds == 0 && repeatedStop.Epoch == epoch,
            "Repeated fixture stop did not preserve the epoch and disabled state.");
        Check(SqlWriteReceipt.IsConfirmed(session,redo.Intent,
                SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,redo.Intent)) &&
            Equals(Capture(row+20).OriginalNote.Value,"peer inside group") &&
            ReadLegacyRevisionWitness() == rev &&
            Equals(Capture(row).OriginalNote.Value,"schema32 left") &&
            Equals(Capture(row+1).OriginalNote.Value,"schema32 right"),
            "Freeze changed confirmed business data.");
        Pass("s1_schema32_note_fifo_drain_freeze_and_receipt_preservation");
        Pass("s1_schema32_frozen_guard_refuses_raw_dml_and_repeat_stop_preserves_epoch");
        return results.ToArray();
    }
}

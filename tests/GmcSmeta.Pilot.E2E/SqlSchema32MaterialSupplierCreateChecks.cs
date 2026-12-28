using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32MaterialSupplierCreateChecks
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("GMC_S01_MATERIAL_SUPPLIER_CREATE_FIXTURE") == "1";

    internal static string Run(string cs, string nonce, CompanySeed companySeed)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var choose = new SqlCommand("""
            SELECT c.id,p.id,s.id FROM dbo.contracts c
            JOIN dbo.systems sy ON sy.contract_id=c.id JOIN dbo.positions p ON p.system_id=sy.id
            CROSS JOIN dbo.suppliers s
            WHERE c.name=N'S1 absent material supplier KP' AND p.name=N'S1 absent material clear'
                AND s.name=N'S1 fixture supplier';
            """, conn);
        long contract, position, supplier;
        using (var rows = choose.ExecuteReader())
        {
            Check(rows.Read(), "Missing supplier creation fixture.");
            contract = SqlInteger.ReadInt64(rows, 0);
            position = SqlInteger.ReadInt64(rows, 1);
            supplier = SqlInteger.ReadInt64(rows, 2);
            Check(!rows.Read() && !rows.NextResult(), "Ambiguous supplier creation fixture.");
        }

        T Snapshot<T>(Func<SqlConnection, SqlTransaction, CancellationToken, T> action) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, action, default).GetAwaiter().GetResult();
        var basis = Snapshot((c, tx, ct) => (SqlProcurementFieldOriginal.ReadMaterialSupplierAbsence(c, tx, contract, [position], ct, projectFirstAssignment: true).Single(),
            SqlSupplierChoice.Capture(c, tx, supplier, ct)));
        var owner = Guid.NewGuid();
        SqlMaterialSupplierCreateCommand Create() => SqlMaterialSupplierCreateCommand.Create(nonce, basis.Item1, basis.Item2, Guid.NewGuid(), owner);
        SqlWriteExecutionResult Execute(SqlMaterialSupplierCreateCommand cmd) => SqlWriteExecutor.Execute(cs, cmd.Intent, cmd);
        bool Confirmed(SqlMaterialSupplierCreateCommand cmd) => Snapshot((c, tx, ct) =>
            cmd.ReadReceiptValues(c, tx, contract, ct)?.Count == 1);
        long? CurrentId()
        {
            using var read = new SqlCommand("SELECT id FROM dbo.procurement WHERE position_id=@position", conn);
            read.Parameters.Add("@position", SqlDbType.BigInt).Value = position;
            return read.ExecuteScalar() is { } value ? SqlInteger.RequireInt64(value) : null;
        }
        Check(Execute(Create()).State == SqlWriteExecutionState.Rejected && CurrentId() is null,
            "The optional adapter was enabled by default.");
        bool mixedHeading = Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_MIXED")=="1";
        using (var enable = new SqlCommand(mixedHeading
            ? "UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind IN (@kind,@fields,@numeric)"
            : "UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind IN (@kind,@fields)", conn))
        {
            enable.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = SqlMaterialSupplierCreateCommand.FixtureKind;
            enable.Parameters.Add("@fields", SqlDbType.NVarChar, 64).Value = SqlProcurementFieldCommand.FixtureKind;
            // The real combined Materials snapshot requires the registered numeric
            // adapter to publish markup/catalog operands for the absent root.
            if(mixedHeading)enable.Parameters.Add("@numeric",SqlDbType.NVarChar,64).Value=SqlPurchasePriceKeyCommand.FixtureKind;
            Check(enable.ExecuteNonQuery() == (mixedHeading?3:2), "Missing supplier creation, procurement field or mixed markup adapter.");
        }
        // Standalone company scenario retains two actual WPF pairs. It is
        // explicitly isolated from unrelated wide Summary fixture cases; the
        // default complete material-supplier suite still exercises all of them.
        if (Environment.GetEnvironmentVariable("GMC_S01_MATERIAL_SUPPLIER_COMPANY_ONLY") == "1")
        {
            Check(basis.Item1.MaterialCompanyId is null, "Ordinary fixture cannot borrow company authority.");
            try { CompanyFirstBatchCheck(cs,nonce,basis.Item2,companySeed); }
            catch (SqlException error)
            {
                Console.WriteLine($"FAIL company fixture SQL number={error.Number} state={error.State} line={error.LineNumber}");
                throw;
            }
            if(Environment.GetEnvironmentVariable("GMC_RETIRED_COMPANY_TOTALS_PEER")=="1")
                SqlSchema32RetiredTotalsPeerFixture.EnableReviewedPeerProfile(cs,nonce);
            return "s1_company_first_material_supplier_exact_owner_and_own_undo";
        }
        WideFirstSummaryCheck(cs,nonce,contract,basis.Item1.SystemId,basis.Item2);
        Check(basis.Item1.MaterialCompanyId is null, "Ordinary fixture cannot borrow company authority.");
        CompanyFirstBatchCheck(cs,nonce,basis.Item2,companySeed);
        var newName = "Поставщик S01 " + Guid.NewGuid().ToString("N");
        SqlMaterialSupplierCreateCommand Typed(string name) =>
            SqlMaterialSupplierCreateCommand.CreateByName(nonce, basis.Item1, name, Guid.NewGuid(), owner);
        long? DirectoryId(string name)
        {
            using var read = new SqlCommand("SELECT id FROM dbo.suppliers WHERE name=@name", conn);
            read.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
            return read.ExecuteScalar() is { } value ? SqlInteger.RequireInt64(value) : null;
        }
        long? AssignedSupplierId()
        {
            using var read = new SqlCommand("SELECT supplier_id FROM dbo.procurement WHERE position_id=@position", conn);
            read.Parameters.Add("@position", SqlDbType.BigInt).Value = position;
            return read.ExecuteScalar() is { } value ? SqlInteger.RequireInt64(value) : null;
        }
        var typed = Typed("  " + newName + "  ");
        var refusedName = newName + " refused";
        var typedResult = Execute(typed);
        var directoryId = DirectoryId(newName);
        Check(SqlWriteReceipt.IsConfirmed(owner, typed.Intent, typedResult) && Confirmed(typed) &&
            directoryId > 0 && AssignedSupplierId() == directoryId, "Typed name did not atomically create and assign.");
        var createdId = CurrentId();
        Check(SqlWriteReceipt.IsConfirmed(owner, typed.Intent, Execute(typed)) && CurrentId() == createdId &&
            DirectoryId(newName) == directoryId, "A confirmed request did not reconcile the same IDs.");
        var refused = Typed(refusedName);
        Check(!SqlWriteReceipt.IsConfirmed(owner, refused.Intent, Execute(refused)) &&
            DirectoryId(refusedName) is null && AssignedSupplierId() == directoryId,
            "An absent-row conflict left a directory row or replaced the assignment.");
        var typedUndo = typed.CreateInverse(owner, typedResult, Guid.NewGuid());
        var typedUndone = Execute(typedUndo);
        Check(SqlWriteReceipt.IsConfirmed(owner, typedUndo.Intent, typedUndone) && Confirmed(typedUndo) &&
            CurrentId() is null && DirectoryId(newName) == directoryId, "Undo removed the retained directory identity.");
        var typedRedo = typedUndo.CreateInverse(owner, typedUndone, Guid.NewGuid());
        var typedRedone = Execute(typedRedo);
        Check(SqlWriteReceipt.IsConfirmed(owner, typedRedo.Intent, typedRedone) && Confirmed(typedRedo) &&
            AssignedSupplierId() == directoryId, "Redo did not use the protected supplier identity.");
        var cleanup = typedRedo.CreateInverse(owner, typedRedone, Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(owner, cleanup.Intent, Execute(cleanup)) && CurrentId() is null,
            "Typed fixture could not restore absent procurement.");
        var reuse = Typed(newName);
        var reused = Execute(reuse);
        Check(SqlWriteReceipt.IsConfirmed(owner, reuse.Intent, reused) && Confirmed(reuse) &&
            AssignedSupplierId() == directoryId, "Typed assignment did not reuse the existing native ID.");
        var undoReuse = reuse.CreateInverse(owner, reused, Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(owner, undoReuse.Intent, Execute(undoReuse)) && CurrentId() is null,
            "Reused fixture could not restore absent procurement.");

        var create = Create();
        var stale = Create();
        var result = Execute(create);
        Check(SqlWriteReceipt.IsConfirmed(owner, create.Intent, result) && Confirmed(create), "Supplier row was not confirmed.");
        var firstId = CurrentId();
        SqlSchema32ProcurementSupplierCreateChecks.Run(cs, nonce, contract, position);
        Check(firstId > 0 && !SqlWriteReceipt.IsConfirmed(owner, stale.Intent, Execute(stale)) && CurrentId() == firstId,
            "A stale absent row replaced the real procurement.");
        var undo = create.CreateInverse(owner, result, Guid.NewGuid());
        var undone = Execute(undo);
        Check(SqlWriteReceipt.IsConfirmed(owner, undo.Intent, undone) && Confirmed(undo) && CurrentId() is null,
            "Undo did not restore exact absence.");
        var redo = undo.CreateInverse(owner, undone, Guid.NewGuid());
        var redone = Execute(redo);
        Check(SqlWriteReceipt.IsConfirmed(owner, redo.Intent, redone) && Confirmed(redo) &&
            CurrentId() is long fresh && fresh != firstId, "Redo did not create a fresh exact row.");

        // The note is the same again, but a different client has used this exact row.
        var peer = Guid.NewGuid();
        void EditPeerNote(string note)
        {
            var prior = Snapshot((c, tx, ct) => SqlProcurementFeedProjection.CaptureEligibleOwned(c, tx,
                contract, [position], ct, new SqlFeedProjectionBudget(), SqlPositionFeedFields.ProcurementNote).Single());
            var edit = SqlProcurementFieldCommand.CreateOwnedSchema32(nonce, prior, Guid.NewGuid(), peer, note, DateTime.Today);
            Check(SqlWriteReceipt.IsConfirmed(peer, edit.Intent, SqlWriteExecutor.Execute(cs, edit.Intent, edit)),
                "Peer procurement edit was not confirmed.");
        }
        var secondId = CurrentId();
        EditPeerNote("peer touch witness");
        EditPeerNote("");
        var staleUndo = redo.CreateInverse(owner, redone, Guid.NewGuid());
        Check(!SqlWriteReceipt.IsConfirmed(owner, staleUndo.Intent, Execute(staleUndo)) && CurrentId() == secondId,
            "Undo removed a procurement row used by a peer.");
        // Reuse the ordinary direct component already seeded by the suite.
        var component = Snapshot((c, tx, ct) =>
        {
            using var select = new SqlCommand("""
                SELECT sy.contract_id,p.id,p.parent_id FROM dbo.positions p
                JOIN dbo.systems sy ON sy.id=p.system_id WHERE p.name=N'Position child A';
                """, c, tx);
            using var reader = SqlReadCancellation.ExecuteReader(select, ct);
            Check(reader.Read(), "Missing ordinary supplier component.");
            var target = (Contract: SqlInteger.ReadInt64(reader, 0), Position: SqlInteger.ReadInt64(reader, 1),
                Parent: SqlInteger.ReadInt64(reader, 2));
            Check(!reader.Read(), "Ambiguous supplier component.");
            return target;
        });
        var componentBasis = Snapshot((c, tx, ct) =>
            SqlProcurementFieldOriginal.ReadMaterialSupplierAbsence(c, tx, component.Contract, [component.Position], ct,
                projectFirstAssignment: true, projectFirstComponentAssignment: true).Single());
        Check(componentBasis.ParentId == component.Parent && componentBasis.OrdinaryRootForm is not null,
            "Missing exact component first-assignment proof.");
        bool ComponentConfirmed(SqlMaterialSupplierCreateCommand cmd) => Snapshot((c, tx, ct) =>
            cmd.ReadReceiptValues(c, tx, component.Contract, ct)?.Count == 1);
        var childChoice = SqlMaterialSupplierCreateCommand.CreateComponent(nonce, componentBasis, basis.Item2, Guid.NewGuid(), owner);
        var childChoiceAck = Execute(childChoice);
        Check(SqlWriteReceipt.IsConfirmed(owner, childChoice.Intent, childChoiceAck) && ComponentConfirmed(childChoice),
            "Existing supplier was not assigned to the exact component.");
        var childNewName = "Поставщик компонента " + Guid.NewGuid().ToString("N");
        SqlMaterialSupplierCreateCommand TypedComponent() =>
            SqlMaterialSupplierCreateCommand.CreateComponentByName(nonce, componentBasis, childNewName, Guid.NewGuid(), owner);
        var staleComponent = TypedComponent();
        Check(Execute(staleComponent).State == SqlWriteExecutionState.Rejected && DirectoryId(childNewName) is null,
            "Stale component created an unrelated supplier.");
        var childChoiceUndo = childChoice.CreateInverse(owner, childChoiceAck, Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(owner, childChoiceUndo.Intent, Execute(childChoiceUndo)) &&
            ComponentConfirmed(childChoiceUndo), "Existing-supplier Undo did not restore child absence.");
        var childTyped = TypedComponent();
        var childTypedAck = Execute(childTyped);
        var nativeChildSupplier = DirectoryId(childNewName);
        Check(nativeChildSupplier is > 0 && SqlWriteReceipt.IsConfirmed(owner, childTyped.Intent, childTypedAck) &&
            ComponentConfirmed(childTyped), "Typed component supplier was not confirmed.");
        var childUndo = childTyped.CreateInverse(owner, childTypedAck, Guid.NewGuid());
        var childUndoAck = Execute(childUndo);
        Check(SqlWriteReceipt.IsConfirmed(owner, childUndo.Intent, childUndoAck) && ComponentConfirmed(childUndo) &&
            DirectoryId(childNewName) == nativeChildSupplier, "Component Undo removed the supplier directory entry.");
        var childRedo = childUndo.CreateInverse(owner, childUndoAck, Guid.NewGuid());
        var childRedoAck = Execute(childRedo);
        Check(SqlWriteReceipt.IsConfirmed(owner, childRedo.Intent, childRedoAck) && ComponentConfirmed(childRedo) &&
            DirectoryId(childNewName) == nativeChildSupplier, "Component Redo did not reuse the supplier identity.");
        var childCleanup = childRedo.CreateInverse(owner, childRedoAck, Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(owner, childCleanup.Intent, Execute(childCleanup)) && ComponentConfirmed(childCleanup),
            "Component fixture did not restore absence.");
        return "s1_material_supplier_create_exact_absence_owner_undo_redo";
    }

    // Dedicated disposable company fixture, not a change to any existing KP.
    internal sealed record HeadingSeed(long Doc,long A,long B,long Peer);
    internal sealed record ComponentBatchSeed(long Doc,long A,long B,long Peer,long Absent,
        long LinkedDoc,long LinkedA,long LinkedB,long[] Additional);
    internal sealed record CompanySeed(long Company,long Other,long Doc,long System,long A,long B,long Peer,
        long BlockedDoc,long BlockedSystem,long BlockedA,long BlockedB,long ExistingDoc,long ExistingA,long ExistingB,
        HeadingSeed CompanyHeading,HeadingSeed OrdinaryHeading,HeadingSeed? NewNameHeading=null,HeadingSeed? MixedHeading=null,
        ComponentBatchSeed? ComponentBatch=null);

    // Only the fresh synthetic fixture installer can seed real business rows.
    // All operations after guard installation use the registered typed writer.
    internal static CompanySeed SeedCompanyBeforeGuards(SqlConnection conn,SqlTransaction tx,string nonce)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var seed=new SqlCommand("""
                INSERT dbo.companies(name) VALUES(N'S1 first supplier company');
                DECLARE @company bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.companies(name) VALUES(N'S1 first supplier foreign company');
                DECLARE @other bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.objects(name,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,form,works_start)
                VALUES(N'S1 company supplier fixture',N'',N'',N'',N'',SYSUTCDATETIME(),N'',N'',N'',N'',N'',N'',N'',N'',N'',N'',0,N'',N'');
                DECLARE @object bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number)
                VALUES(@object,N'kp',N'S1 independent company KP',N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',@company,NULL,N'');
                DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num) VALUES(@doc,N'S1 company material roots',0,N'',N'');
                DECLARE @sys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order]) VALUES(@sys,N'S1 company supplier A',N'ea',3,20,0,0);
                DECLARE @a bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order]) VALUES(@sys,N'S1 company supplier B',N'ea',4,30,0,1);
                DECLARE @b bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order]) VALUES(@sys,N'S1 company untouched peer',N'ea',5,40,0,2);
                DECLARE @peer bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number)
                VALUES(@object,N'kp',N'S1 blocked incoming-base KP',N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',@company,NULL,N'');
                DECLARE @blocked bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num) VALUES(@blocked,N'S1 blocked material roots',0,N'',N'');
                DECLARE @blockedSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order]) VALUES(@blockedSys,N'S1 blocked supplier A',N'ea',3,20,0,0);
                DECLARE @blockedA bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order]) VALUES(@blockedSys,N'S1 blocked supplier B',N'ea',4,30,0,1);
                DECLARE @blockedB bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number,base_contract_id)
                VALUES(@object,N'kp',N'S1 incoming base edge',N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',@company,NULL,N'',@blocked);
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number)
                VALUES(@object,N'kp',N'S1 existing company supplier KP',N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',@company,NULL,N'');
                DECLARE @existingDoc bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.systems(contract_id,name,[order],heading,source_num) VALUES(@existingDoc,N'S1 existing company material roots',0,N'',N'');
                DECLARE @existingSys bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order]) VALUES(@existingSys,N'S1 existing company supplier A',N'ea',3,20,0,0);
                DECLARE @existingA bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order]) VALUES(@existingSys,N'S1 existing company supplier B',N'ea',4,30,0,1);
                DECLARE @existingB bigint=CONVERT(bigint,SCOPE_IDENTITY());
                -- Separate heading cases: two selected material roots plus an unselected existing peer.
                DECLARE @heads TABLE(id bigint NOT NULL, company_id bigint NULL);
                INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                    source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                    pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number)
                OUTPUT inserted.id,inserted.company_id INTO @heads
                VALUES(@object,N'kp',N'S1 existing company heading supplier KP',N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',@company,NULL,N''),
                    (@object,N'kp',N'S1 existing ordinary heading supplier KP',N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',NULL,NULL,N'');
                DECLARE @headSystems TABLE(id bigint NOT NULL,doc bigint NOT NULL);
                INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                OUTPUT inserted.id,inserted.contract_id INTO @headSystems
                SELECT id,N'S1 independent heading material roots',0,N'',N'' FROM @heads;
                DECLARE @headRows TABLE(id bigint NOT NULL,sys bigint NOT NULL,n int NOT NULL);
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                OUTPUT inserted.id,inserted.system_id,inserted.[order] INTO @headRows
                SELECT hs.id,v.name,N'ea',v.qty,v.price,0,v.n FROM @headSystems hs
                CROSS JOIN (VALUES(N'S1 heading supplier A',3,20,0),(N'S1 heading supplier B',4,30,1),
                    (N'S1 untouched heading peer',5,40,2)) v(name,qty,price,n);
                SELECT @company,@other,@doc,@sys,@a,@b,@peer,@blocked,@blockedSys,@blockedA,@blockedB,
                    @existingDoc,@existingA,@existingB,
                    h.id,(SELECT r.id FROM @headRows r WHERE r.sys=hs.id AND r.n=0),
                    (SELECT r.id FROM @headRows r WHERE r.sys=hs.id AND r.n=1),
                    (SELECT r.id FROM @headRows r WHERE r.sys=hs.id AND r.n=2),
                    oh.id,(SELECT r.id FROM @headRows r WHERE r.sys=os.id AND r.n=0),
                    (SELECT r.id FROM @headRows r WHERE r.sys=os.id AND r.n=1),
                    (SELECT r.id FROM @headRows r WHERE r.sys=os.id AND r.n=2)
                FROM @heads h JOIN @headSystems hs ON hs.doc=h.id
                CROSS JOIN @heads oh JOIN @headSystems os ON os.doc=oh.id
                WHERE h.company_id=@company AND oh.company_id IS NULL;
                """,conn,tx);
        using var r=seed.ExecuteReader();
        Check(r.Read(),"Company fixture seed missing.");
        long L(int i)=>SqlInteger.ReadInt64(r,i);
        var result=new CompanySeed(L(0),L(1),L(2),L(3),L(4),L(5),L(6),L(7),L(8),L(9),L(10),L(11),L(12),L(13),
            new(L(14),L(15),L(16),L(17)),new(L(18),L(19),L(20),L(21)));
        Check(!r.Read()&&!r.NextResult(),"Ambiguous company fixture seed.");
        r.Close();
        if(Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_NEW_NAME")=="1")
            result=result with {NewNameHeading=SeedNewNameHeading(conn,tx,nonce,result)};
        if(Environment.GetEnvironmentVariable("GMC_RETIRED_COMPANY_TOTALS_PEER")=="1")
            SqlSchema32RetiredTotalsPeerFixture.SeedBeforeGuards(conn,tx,nonce);
        if(Environment.GetEnvironmentVariable("GMC_COMPANY_SUPPLIER_MIXED")=="1")
            result=result with {MixedHeading=SeedMixedHeading(conn,tx,nonce,result)};
        if(Environment.GetEnvironmentVariable("GMC_MATERIAL_COMPONENT_SUPPLIER_BATCH")=="1")
        {
            try { result=result with {ComponentBatch=SeedComponentBatch(conn,tx,nonce,result)}; }
            catch(SqlException error)
            {
                Console.WriteLine($"FAIL component fixture phase=preguard_seed sql_number={error.Number} state={error.State} line={error.LineNumber}");
                throw;
            }
        }
        return result;
    }

    // Only the typed WPF first-by-name scenario may consume this extra KP.
    // No earlier company batch, Undo or directory insert uses its three rows.
    private static HeadingSeed SeedNewNameHeading(SqlConnection conn,SqlTransaction tx,string nonce,CompanySeed seed)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            DECLARE @object bigint=(SELECT object_id FROM dbo.contracts WHERE id=@source
                AND company_id=@company AND kind=N'kp' AND locked=0 AND stage_of IS NULL AND base_contract_id IS NULL);
            IF @object IS NULL THROW 51007,'Missing exact company fixture owner',1;
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number)
                VALUES(@object,N'kp',@title,N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',@company,NULL,N'');
            DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                VALUES(@doc,N'S1 new name material roots',0,N'',N'');
            DECLARE @system bigint=CONVERT(bigint,SCOPE_IDENTITY());
            DECLARE @rows TABLE(id bigint NOT NULL,n int NOT NULL);
            INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                OUTPUT inserted.id,inserted.[order] INTO @rows
                SELECT @system,v.name,N'ea',v.qty,v.price,0,v.n
                FROM (VALUES(N'S1 new-name supplier A',3,20,0),(N'S1 new-name supplier B',4,30,1),
                    (N'S1 new-name untouched peer',5,40,2)) v(name,qty,price,n);
            SELECT @doc,(SELECT id FROM @rows WHERE n=0),(SELECT id FROM @rows WHERE n=1),(SELECT id FROM @rows WHERE n=2);
            """,conn,tx);
        cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=seed.Doc;
        cmd.Parameters.Add("@company",SqlDbType.BigInt).Value=seed.Company;
        cmd.Parameters.Add("@title",SqlDbType.NVarChar,100).Value="S1 company new name supplier KP "+nonce;
        using var r=cmd.ExecuteReader();
        Check(r.Read()&&r.FieldCount==4,"New name heading fixture seed missing.");
        var result=new HeadingSeed(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1),
            SqlInteger.ReadInt64(r,2),SqlInteger.ReadInt64(r,3));
        Check(!r.Read()&&!r.NextResult(),"Ambiguous new name heading fixture seed.");
        return result;
    }

    // Independent ordinary KP with an exact real catalog witness on the
    // absent root. Seed only before native business guards are installed.
    private static HeadingSeed SeedMixedHeading(SqlConnection conn,SqlTransaction tx,string nonce,CompanySeed seed)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            DECLARE @object bigint=(SELECT object_id FROM dbo.contracts WHERE id=@source
                AND company_id IS NULL AND kind=N'kp' AND locked=0 AND stage_of IS NULL AND base_contract_id IS NULL);
            IF @object IS NULL THROW 51007,'Missing exact ordinary fixture owner',1;
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number)
                VALUES(@object,N'kp',@title,N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',NULL,NULL,N'');
            DECLARE @doc bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.systems(contract_id,name,[order],heading,source_num) VALUES(@doc,N'S1 mixed material roots',0,N'',N'');
            DECLARE @system bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.catalog_items([key],name,unit) VALUES(@catalogKey,@absentName,N'ea');
            DECLARE @catalog bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,work_price,[order])
                VALUES(@system,N'S1 mixed existing root',N'ea',3,20,7.25,0,0);
            DECLARE @a bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,work_price,[order],catalog_item_id)
                VALUES(@system,@absentName,N'ea',4,30,8.75,0,1,@catalog);
            DECLARE @b bigint=CONVERT(bigint,SCOPE_IDENTITY());
            INSERT dbo.positions(system_id,name,unit,qty,price,purchase_price,work_price,[order])
                VALUES(@system,N'S1 mixed untouched peer',N'ea',5,40,9.25,0,2);
            SELECT @doc,@a,@b,CONVERT(bigint,SCOPE_IDENTITY());
            """,conn,tx);
        cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=seed.OrdinaryHeading.Doc;
        cmd.Parameters.Add("@title",SqlDbType.NVarChar,100).Value="S1 ordinary mixed heading supplier KP "+nonce;
        const string absentName="S1 mixed absent root";
        cmd.Parameters.Add("@absentName",SqlDbType.NVarChar,100).Value=absentName;
        cmd.Parameters.Add("@catalogKey",SqlDbType.NVarChar,600).Value=Catalog.Key(absentName,"ea");
        using var r=cmd.ExecuteReader();
        Check(r.Read()&&r.FieldCount==4,"Mixed heading fixture seed missing.");
        var result=new HeadingSeed(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1),
            SqlInteger.ReadInt64(r,2),SqlInteger.ReadInt64(r,3));
        Check(!r.Read()&&!r.NextResult(),"Ambiguous mixed heading fixture seed.");
        return result;
    }

    // Two independent direct families with a native existing supplier on each
    // selected child, an existing peer, and an absent child for the menu
    // exclusions. A separate base/linked family never touches the positive KP.
    // All business rows are seeded before the fixture business guards.
    private static ComponentBatchSeed SeedComponentBatch(SqlConnection conn,SqlTransaction tx,string nonce,CompanySeed seed)
    {
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        var additional=Environment.GetEnvironmentVariable("GMC_MATERIAL_COMPONENT_SUPPLIER_LARGE_BATCH")=="1" ? 31 : 0;
        using var cmd=new SqlCommand("""
            DECLARE @object bigint=(SELECT object_id FROM dbo.contracts WHERE id=@source
                AND company_id IS NULL AND kind=N'kp' AND locked=0 AND stage_of IS NULL AND base_contract_id IS NULL);
            IF @object IS NULL THROW 51007,'Missing exact component fixture owner',1;
            -- This opt-in seed runs before the surrounding fixture seeds its
            -- common supplier directory. Create one distinct known original
            -- supplier now, before all business guards and before WPF.
            INSERT dbo.suppliers(name) VALUES(@supplierName);
            DECLARE @supplier bigint=CONVERT(bigint,SCOPE_IDENTITY());
            DECLARE @docs TABLE(id bigint NOT NULL,name nvarchar(255) NOT NULL);
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number)
                OUTPUT inserted.id,inserted.name INTO @docs
                SELECT @object,N'kp',v.name,N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',NULL,NULL,N''
                FROM (VALUES(@title),(@baseTitle)) v(name);
            DECLARE @doc bigint=(SELECT id FROM @docs WHERE name=@title),@base bigint=(SELECT id FROM @docs WHERE name=@baseTitle);
            INSERT dbo.contracts(object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,transport_amount,
                source_file,source_sheet,[order],created_at,smr_mode,smr_percent,note,kp_phase,stage_rest,form,m2_mode,
                pnr_amount,transport_note,locked,locked_by,company_id,agreement_id,annex_number,base_contract_id)
                VALUES(@object,N'kp',@linkedTitle,N'',N'',N'',22,0,0,N'',N'',0,SYSUTCDATETIME(),N'sum',0,N'',N'volumes',0,N'kp',N'',0,N'',0,N'',NULL,NULL,N'',@base);
            DECLARE @linked bigint=CONVERT(bigint,SCOPE_IDENTITY());
            DECLARE @systems TABLE(id bigint NOT NULL,doc bigint NOT NULL);
            INSERT dbo.systems(contract_id,name,[order],heading,source_num)
                OUTPUT inserted.id,inserted.contract_id INTO @systems
                SELECT v.doc,N'S1 component supplier section',0,N'',N'' FROM (VALUES(@doc),(@linked)) v(doc);
            DECLARE @parents TABLE(id bigint NOT NULL,sys bigint NOT NULL,n int NOT NULL);
            INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order])
                OUTPUT inserted.id,inserted.system_id,inserted.[order] INTO @parents
                SELECT s.id,v.name,N'ea',1,20,NULL,v.n FROM @systems s
                CROSS JOIN (VALUES(N'S1 component parent A',0),(N'S1 component parent B',3)) v(name,n);
            DECLARE @children TABLE(id bigint NOT NULL,sys bigint NOT NULL,n int NOT NULL);
            INSERT dbo.positions(system_id,parent_id,name,unit,qty,price,purchase_price,work_price,[order])
                OUTPUT inserted.id,inserted.system_id,inserted.[order] INTO @children
                SELECT s.id,r.id,v.name,N'ea',v.qty,0,v.[plan],NULL,v.n FROM @systems s
                CROSS JOIN (VALUES(N'S1 supplier component A',2,5.25,1,0),(N'S1 supplier component peer',4,7.25,2,0),
                    (N'S1 supplier component B',3,6.25,4,3),(N'S1 absent supplier component',5,8.25,5,3)) v(name,qty,[plan],n,parentOrder)
                JOIN @parents r ON r.sys=s.id AND r.n=v.parentOrder;
            -- The optional 33-target case has exactly 31 additional direct
            -- physical children in the standalone owner, never the linked one.
            INSERT dbo.positions(system_id,parent_id,name,unit,qty,price,purchase_price,work_price,[order])
                OUTPUT inserted.id,inserted.system_id,inserted.[order] INTO @children
                SELECT s.id,r.id,CONCAT(N'S1 supplier component extra ',RIGHT(CONCAT(N'00',n.i),2)),
                    N'ea',n.i+1,0,10.25+n.i,NULL,n.i+5
                FROM @systems s CROSS JOIN (VALUES(0),(1),(2),(3)) a(i)
                CROSS JOIN (VALUES(1),(2),(3),(4),(5),(6),(7),(8)) b(i)
                CROSS APPLY (VALUES(a.i*8+b.i)) n(i)
                JOIN @parents r ON r.sys=s.id AND r.n=CASE WHEN n.i%2=0 THEN 0 ELSE 3 END
                WHERE s.doc=@doc AND n.i<=@additional;
            INSERT dbo.procurement(position_id,supplier_id,source,stage,buy_name,note,updated_by)
                SELECT p.id,@supplier,N'buy',N'plan',p.name,
                    CASE WHEN c.n=2 THEN N'unchanged peer cost note' ELSE N'' END,N'S1 native component fixture'
                FROM @children c JOIN dbo.positions p ON p.id=c.id WHERE c.n IN(1,2,4) OR c.n>=6
                UNION ALL
                SELECT p.id,@supplier,N'buy',N'plan',p.name,N'',N'S1 native component fixture'
                FROM @parents r JOIN dbo.positions p ON p.id=r.id WHERE r.n=0;
            SELECT @doc,(SELECT c.id FROM @children c WHERE c.sys=s.id AND c.n=1),
                (SELECT c.id FROM @children c WHERE c.sys=s.id AND c.n=4),(SELECT c.id FROM @children c WHERE c.sys=s.id AND c.n=2),
                (SELECT c.id FROM @children c WHERE c.sys=s.id AND c.n=5),@linked,
                (SELECT c.id FROM @children c WHERE c.sys=l.id AND c.n=1),(SELECT c.id FROM @children c WHERE c.sys=l.id AND c.n=4)
                FROM @systems s CROSS JOIN @systems l WHERE s.doc=@doc AND l.doc=@linked;
            SELECT c.id FROM @children c JOIN @systems s ON s.id=c.sys
                WHERE s.doc=@doc AND c.n>=6 ORDER BY c.id;
            """,conn,tx);
        cmd.Parameters.Add("@additional",SqlDbType.Int).Value=additional;
        cmd.Parameters.Add("@source",SqlDbType.BigInt).Value=seed.OrdinaryHeading.Doc;
        cmd.Parameters.Add("@supplierName",SqlDbType.NVarChar,255).Value="S1 component fixture supplier "+nonce;
        cmd.Parameters.Add("@title",SqlDbType.NVarChar,100).Value=
            (additional>0 ? "S1 ordinary large component supplier KP " : "S1 ordinary component supplier KP ")+nonce;
        cmd.Parameters.Add("@baseTitle",SqlDbType.NVarChar,100).Value="S1 linked component base KP "+nonce;
        cmd.Parameters.Add("@linkedTitle",SqlDbType.NVarChar,100).Value="S1 linked component supplier KP "+nonce;
        using var r=cmd.ExecuteReader();
        Check(r.Read()&&r.FieldCount==8,"Component batch fixture seed missing.");
        long L(int i)=>SqlInteger.ReadInt64(r,i);
        var result=new ComponentBatchSeed(L(0),L(1),L(2),L(3),L(4),L(5),L(6),L(7),[]);
        Check(!r.Read()&&r.NextResult()&&r.FieldCount==1,"Missing exact additional component IDs.");
        var extra=new List<long>();
        while(r.Read()) extra.Add(L(0));
        Check(!r.NextResult()&&extra.Count==additional&&extra.All(id=>id>0&&id!=result.A&&id!=result.B&&id!=result.Peer&&id!=result.Absent)
            &&extra.Distinct().Count()==additional,"Ambiguous additional component fixture.");
        return result with {Additional=extra.ToArray()};
    }

    private static void CompanyFirstBatchCheck(string cs, string nonce, SqlSupplierChoice choice,CompanySeed seed)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        var (company,other,doc,system,a,b,_,blockedDoc,blockedSystem,blockedA,blockedB,existingDoc,existingA,existingB,companyHeading,ordinaryHeading,newNameHeading,_,_)=seed;
        long[] ids=[a,b]; var owner=Guid.NewGuid();
        T Snapshot<T>(Func<SqlConnection,SqlTransaction,CancellationToken,T> action) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,action,default).GetAwaiter().GetResult();
        IReadOnlyList<SqlMaterialSupplierAbsence> Capture(bool companyProjection) => Snapshot((c,tx,ct)=>
            SqlPlainPositionRead.ReadMaterialSupplierAbsence(c,tx,doc,ids,ct,projectFirstAssignment:true,projectFirstCompanyAssignment:companyProjection));
        SqlMaterialSupplierCreateCommand Prepare(IReadOnlyList<SqlMaterialSupplierAbsence> rows)=>
            SqlMaterialSupplierCreateCommand.CreateBatch(nonce,rows.ToArray(),choice,Guid.NewGuid(),owner);
        SqlWriteExecutionResult Execute(SqlMaterialSupplierCreateCommand c)=>SqlWriteExecutor.Execute(cs,c.Intent,c);
        void Confirm(SqlMaterialSupplierCreateCommand command,SqlWriteExecutionResult result)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(owner,command.Intent,result);
            Check(receipt.Changes.Count==2 && receipt.GeneratedIdentity is not null && Snapshot((c,tx,ct)=>
                command.ReadReceiptValues(c,tx,doc,ct)?.Count)==2,"Company batch receipt/native terminal proof missing.");
        }
        (long Position,long? Id,long? Supplier,double Qty,double Price)[] Native(long? section = null)
        {
            using var read=new SqlCommand("SELECT p.id,pr.id,pr.supplier_id,p.qty,p.price FROM dbo.positions p LEFT JOIN dbo.procurement pr ON pr.position_id=p.id WHERE p.system_id=@sys ORDER BY p.id",conn);
            read.Parameters.Add("@sys",SqlDbType.BigInt).Value=section??system;
            using var r=read.ExecuteReader();var result=new List<(long,long?,long?,double,double)>();
            while(r.Read())result.Add((SqlInteger.ReadInt64(r,0),r.IsDBNull(1)?null:SqlInteger.ReadInt64(r,1),
                r.IsDBNull(2)?null:SqlInteger.ReadInt64(r,2),Convert.ToDouble(r.GetValue(3)),Convert.ToDouble(r.GetValue(4))));
            return result.ToArray();
        }
        var before=Native();Check(before.Length==3 && before.All(r=>r.Id is null),"Initial company procurement was not absent.");
        Check(Capture(false).All(r=>r.MaterialCompanyId is null && r.OrdinaryRootForm is null),"Ordinary projection exposed company creation.");
        var basis=Capture(true);
        Check(basis.Count==2 && basis.All(r=>r.MaterialCompanyId==company && r.ParentId is null && r.OrdinaryRootForm=="kp"),"Company projection missed independent root evidence.");
        // A forged stale company expectation cannot authorize any business DML.
        var stale=Prepare(basis.Select(r=>r with {MaterialCompanyId=other}).ToArray());
        Check(Execute(stale).State==SqlWriteExecutionState.Rejected && Native().SequenceEqual(before),"Wrong company owner admitted stale creation.");
        var forward=Prepare(basis);var saved=Execute(forward);Confirm(forward,saved);
        var after=Native();Check(after.Length==3 && after.Take(2).All(r=>r.Id>0 && r.Supplier==choice.Id) &&
            after[0].Id!=after[1].Id && after[2]==before[2] && after.Select(r=>(r.Qty,r.Price)).SequenceEqual(before.Select(r=>(r.Qty,r.Price))),
            "Company batch changed untouched position or failed exact native assignment.");
        var inverse=forward.CreateInverse(owner,saved,Guid.NewGuid());Confirm(inverse,Execute(inverse));
        Check(Native().SequenceEqual(before),"Company inverse failed to restore exact preimage.");
        // Independent, pre-seeded incoming base edge: neither projection nor
        // a forged frozen absence can authorize creation on its two roots.
        var blockedBefore=Native(blockedSystem);
        var blocked=Snapshot((c,tx,ct)=>SqlPlainPositionRead.ReadMaterialSupplierAbsence(c,tx,blockedDoc,[blockedA,blockedB],ct,
            projectFirstAssignment:true,projectFirstCompanyAssignment:true));
        var incomingStale=Prepare([basis[0] with {ContractId=blockedDoc,SystemId=blockedSystem,PositionId=blockedA,Name="S1 blocked supplier A"},
            basis[1] with {ContractId=blockedDoc,SystemId=blockedSystem,PositionId=blockedB,Name="S1 blocked supplier B"}]);
        Check(blockedBefore.Length==2 && blocked.All(r=>r.MaterialCompanyId is null || r.OrdinaryRootForm is null) &&
            Execute(incomingStale).State==SqlWriteExecutionState.Rejected && Native(blockedSystem).SequenceEqual(blockedBefore),"Incoming base edge admitted creation.");
        Check(Capture(true).Count==2 && Native().SequenceEqual(before),"Retained company WPF roots not eligible.");
        Console.WriteLine($"PASS company first supplier fixture doc={doc} roots={a},{b}");
        // Separate native existing-procurement company pair for WPF history.
        var retained=Snapshot((c,tx,ct)=>SqlPlainPositionRead.ReadMaterialSupplierAbsence(c,tx,existingDoc,[existingA,existingB],ct,
            projectFirstAssignment:true,projectFirstCompanyAssignment:true));
        Check(retained.Count==2 && retained.All(r=>r.MaterialCompanyId==company),"Missing existing company fixture originals.");
        var initialize=Prepare(retained);var initialized=Execute(initialize);
        var initializedReceipt=SqlWriteReceipt.RequireConfirmed(owner,initialize.Intent,initialized);
        Check(initializedReceipt.Changes.Count==2 && initializedReceipt.GeneratedIdentity is not null && Snapshot((c,tx,ct)=>
            initialize.ReadReceiptValues(c,tx,existingDoc,ct)?.Count)==2,"Existing-company fixture initialization not proved.");
        Console.WriteLine($"PASS company existing supplier fixture doc={existingDoc} roots={existingA},{existingB}");
        InitializeHeading(companyHeading,company,"company");
        InitializeHeading(ordinaryHeading,null,"ordinary");
        if(seed.ComponentBatch is { } components)
            Console.WriteLine($"PASS ordinary component batch supplier fixture doc={components.Doc} roots={string.Join(",",new[]{components.A,components.B}.Concat(components.Additional).Order())} peer={components.Peer} absent={components.Absent} linked_doc={components.LinkedDoc} linked_rows={components.LinkedA},{components.LinkedB}");
        if(newNameHeading is { } fresh)
        {
            var originals=Snapshot((c,tx,ct)=>SqlPlainPositionRead.ReadMaterialSupplierAbsence(c,tx,fresh.Doc,
                [fresh.A,fresh.B,fresh.Peer],ct,projectFirstAssignment:true,projectFirstCompanyAssignment:true));
            Check(originals.Count==3&&originals.All(r=>r.MaterialCompanyId==company&&r.ParentId is null&&r.OrdinaryRootForm=="kp"),
                "Fresh named supplier fixture must retain all three absent standalone roots.");
            Console.WriteLine($"PASS company new-name heading supplier fixture doc={fresh.Doc} roots={fresh.A},{fresh.B} peer={fresh.Peer}");
        }

        if(seed.MixedHeading is {} mixed)
        {
            // Initialize the existing target and peer with the admitted batch,
            // deliberately leaving the catalog-bearing root absent for WPF.
            var originals=Snapshot((c,tx,ct)=>SqlPlainPositionRead.ReadMaterialSupplierAbsence(c,tx,mixed.Doc,
                [mixed.A,mixed.B,mixed.Peer],ct,projectFirstAssignment:true));
            Check(originals.Count==3&&originals.All(r=>r.MaterialCompanyId is null&&(r.OrdinaryRootForm is "" or "kp")),
                "Mixed heading fixture missing ordinary absent roots.");
            var command=Prepare(originals.Where(r=>r.PositionId!=mixed.B).ToArray());
            var result=Execute(command);var receipt=SqlWriteReceipt.RequireConfirmed(owner,command.Intent,result);
            Check(receipt.Changes.Count==2&&receipt.GeneratedIdentity is not null&&Snapshot((c,tx,ct)=>
                command.ReadReceiptValues(c,tx,mixed.Doc,ct)?.Count)==2,"Mixed existing pair initialization not proved.");
            Check(Snapshot((c,tx,ct)=>SqlPlainPositionRead.ReadMaterialSupplierAbsence(c,tx,mixed.Doc,[mixed.B],ct,
                projectFirstAssignment:true).Count)==1,"Mixed target already has procurement.");
            Console.WriteLine($"PASS ordinary mixed heading supplier fixture doc={mixed.Doc} roots={mixed.A},{mixed.B} peer={mixed.Peer}");
        }

        void InitializeHeading(HeadingSeed heading,long? expectedCompany,string ownerType)
        {
            var originals=Snapshot((c,tx,ct)=>SqlPlainPositionRead.ReadMaterialSupplierAbsence(c,tx,heading.Doc,
                [heading.A,heading.B,heading.Peer],ct,projectFirstAssignment:true,projectFirstCompanyAssignment:expectedCompany is not null));
            Check(originals.Count==3&&originals.All(r=>r.MaterialCompanyId==expectedCompany&&r.OrdinaryRootForm is "" or "kp"),
                "Heading fixture missing exact standalone roots.");
            var command=Prepare(originals);var result=Execute(command);
            var receipt=SqlWriteReceipt.RequireConfirmed(owner,command.Intent,result);
            Check(receipt.Changes.Count==3&&receipt.GeneratedIdentity is not null&&Snapshot((c,tx,ct)=>
                command.ReadReceiptValues(c,tx,heading.Doc,ct)?.Count)==3,"Heading fixture initialization not proved.");
            Console.WriteLine($"PASS {ownerType} existing heading supplier fixture doc={heading.Doc} roots={heading.A},{heading.B} peer={heading.Peer}");
        }
    }

    // Exercise the first real chunk boundary on this disposable owner only.
    private static void WideFirstSummaryCheck(string cs,string nonce,long contract,long system,SqlSupplierChoice choice)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        var ids=new List<long>();
        using(var setup=conn.BeginTransaction())
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,setup,nonce);
            using var seed=new SqlCommand("""
                DECLARE @created TABLE(id bigint NOT NULL);
                ;WITH n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<33)
                INSERT dbo.positions(system_id,name,unit,qty,price,work_price,[order]) OUTPUT inserted.id INTO @created
                  SELECT @sys,CONCAT(N'S1 wide summary ',i),N'шт',1,10,0,i FROM n
                  WHERE EXISTS(SELECT 1 FROM dbo.systems WHERE id=@sys AND contract_id=@contract);
                SELECT id FROM @created ORDER BY id;
                """,conn,setup);
            seed.Parameters.Add("@sys",SqlDbType.BigInt).Value=system;
            seed.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;
            using(var rows=seed.ExecuteReader()) while(rows.Read()) ids.Add(SqlInteger.ReadInt64(rows,0));
            Check(ids.Count==33,"Missing exact synthetic positions.");setup.Commit();
        }
        var owner=Guid.NewGuid();
        var rowsBefore=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(c,tx,ct)=>
            SqlPlainPositionRead.ReadMaterialSupplierAbsence(c,tx,contract,ids,ct,projectFirstAssignment:true),default).GetAwaiter().GetResult();
        var selected=rowsBefore.Select(row=>(row,(long?)null)).ToArray();
        SqlMaterialSupplierCreateCommand Create()=>SqlMaterialSupplierCreateCommand.CreateSummaryBatch(nonce,selected,choice,choice.Name,Guid.NewGuid(),owner);
        void Confirm(SqlMaterialSupplierCreateCommand command,SqlWriteExecutionResult result)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(owner,command.Intent,result);
            Check(receipt.Changes.Count==ids.Count && SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(c,tx,ct)=>
                command.ReadReceiptValues(c,tx,contract,ct)?.Count,default).GetAwaiter().GetResult()==ids.Count,"Incomplete wide supplier proof.");
        }
        void Audit(string value)
        {
            using var log=new SqlCommand("",conn);
            var positions=ids.Select((id,i)=>{var key="@id"+i;log.Parameters.Add(key,SqlDbType.BigInt).Value=id;return key;}).ToArray();
            log.Parameters.Add("@details",SqlDbType.NVarChar,-1).Value="поставщик → "+value;
            log.CommandText="SELECT entity_id FROM dbo.change_log WHERE entity=N'procurement' AND action=N'update'"+
                " AND DATALENGTH(details)=DATALENGTH(@details) AND CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@details)"+
                " AND entity_id IN ("+string.Join(",",positions)+") ORDER BY entity_id;";
            using var r=log.ExecuteReader();var audited=new List<long>();
            while(r.Read()) audited.Add(SqlInteger.ReadInt64(r,0));
            Check(audited.SequenceEqual(ids),"Per-position audit missing, repeated or outside the selected wide scope.");
        }
        var peer=Guid.NewGuid();
        var last=SqlMaterialSupplierCreateCommand.Create(nonce,rowsBefore[^1],choice,Guid.NewGuid(),peer);
        var lastSaved=SqlWriteExecutor.Execute(cs,last.Intent,last);
        Check(SqlWriteReceipt.IsConfirmed(peer,last.Intent,lastSaved),"Could not occupy the final physical position.");
        var blocked=Create();
        Check(SqlWriteExecutor.Execute(cs,blocked.Intent,blocked).State==SqlWriteExecutionState.Rejected &&
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(c,tx,ct)=>
                SqlPlainPositionRead.ReadMaterialSupplierAbsence(c,tx,contract,ids.Take(32).ToArray(),ct,
                    projectFirstAssignment:true).Count,default).GetAwaiter().GetResult()==32,"Second-chunk conflict partially assigned the first 32.");
        var lastUndo=last.CreateInverse(peer,lastSaved,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(peer,lastUndo.Intent,SqlWriteExecutor.Execute(cs,lastUndo.Intent,lastUndo)),
            "Batch replaced an exact final-row owner.");
        var edit=Create();var stale=Create();var saved=SqlWriteExecutor.Execute(cs,edit.Intent,edit);Confirm(edit,saved);Audit(choice.Name);
        Check(SqlWriteExecutor.Execute(cs,stale.Intent,stale).State==SqlWriteExecutionState.Rejected,"Stale batch overwrote purchases.");
        var undo=edit.CreateInverse(owner,SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,edit.Intent),Guid.NewGuid());
        Confirm(undo,SqlWriteExecutor.Execute(cs,undo.Intent,undo));Audit("");
        using var cleanup=conn.BeginTransaction();
        SqlWriteClientAdmission.RequireOwnedFixture(conn,cleanup,nonce);
        using var remove=new SqlCommand("",conn,cleanup);
        var keys=ids.Select((id,i)=>{var key="@id"+i;remove.Parameters.Add(key,SqlDbType.BigInt).Value=id;return key;}).ToArray();
        remove.Parameters.Add("@sys",SqlDbType.BigInt).Value=system;
        remove.CommandText="DELETE p FROM dbo.positions p WHERE system_id=@sys AND id IN ("+string.Join(",",keys)+
            ") AND NOT EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id=p.id); SELECT @@ROWCOUNT;";
        Check(SqlInteger.RequireInt32(remove.ExecuteScalar())==ids.Count,"Synthetic positions were not restored to absence.");
        cleanup.Commit();
    }

    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }
}

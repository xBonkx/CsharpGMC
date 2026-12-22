using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlSchema32MaterialSupplierCreateChecks
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("GMC_S01_MATERIAL_SUPPLIER_CREATE_FIXTURE") == "1";

    internal static string Run(string cs, string nonce)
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
        using (var enable = new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE kind IN (@kind,@fields)", conn))
        {
            enable.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = SqlMaterialSupplierCreateCommand.FixtureKind;
            enable.Parameters.Add("@fields", SqlDbType.NVarChar, 64).Value = SqlProcurementFieldCommand.FixtureKind;
            Check(enable.ExecuteNonQuery() == 2, "Missing supplier creation or procurement field adapter.");
        }
        WideFirstSummaryCheck(cs,nonce,contract,basis.Item1.SystemId,basis.Item2);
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

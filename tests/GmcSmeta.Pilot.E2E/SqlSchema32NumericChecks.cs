using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Direct logical numeric writes on the same owned synthetic schema32
/// fixture as notes. Not linked financial/KS propagation or real AGR10 admission.</summary>
internal static class SqlSchema32NumericChecks
{
    internal sealed record Result(string[] Outcomes, SqlPurchasePriceKeyCommand Confirmed,
        SqlPurchasePriceKeyCommand Delayed);

    internal static Result Run(string cs, string nonce, Guid epoch, Guid session, Guid peer,
        int contract, long row, int linkedContract, long linkedRow, int signedContract, long signedRow)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS "+name); }
        void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        SqlPurchasePriceOriginal Read(long id, SqlPositionNumericField field, int? document = null) =>
            SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,[((long)(document ?? contract),id)],field)[0];
        SqlPurchasePriceKeyCommand Make(SqlPurchasePriceOriginal original, string input, Guid? actor = null) =>
            SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),actor ?? session,input);
        SqlWriteExecutionResult Execute(SqlPurchasePriceKeyCommand command) =>
            SqlWriteExecutor.Execute(cs,command.Intent,command);
        SqlWriteExecutionResult Applied(SqlPurchasePriceKeyCommand command)
        {
            var result=Execute(command);
            Check(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId,command.Intent,result),
                "Numeric operation failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        void Value(long id, SqlPositionNumericField field, double expected, string? formula = null, int? document = null)
        {
            var actual=Read(id,field,document);
            Check(actual.Price.Equals(SqlWriteValue.From(expected)) &&
                (!SqlPositionNumericPolicy.HasFormula(field) || FormulaEquals(actual,formula)),
                "Numeric original or formula mismatch: "+field);
        }
        // Logical evidence is a canonical JSON string token, not raw formula text.
        bool FormulaEquals(SqlPurchasePriceOriginal original, string? formula) =>
            Equals(original.FormulaEvidence.Value, formula is null ? null : System.Text.Json.JsonSerializer.Serialize(formula,
                new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        void Refuse<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception("Ineligible numeric operation was accepted.");
        }

        var id=row+200;
        var original=Read(id,SqlPositionNumericField.PurchasePrice);
        var disabled=Make(original,"101");
        Check(Execute(disabled).State==SqlWriteExecutionState.Rejected,"Disabled numeric kind accepted a write.");
        Refuse<ArgumentException>(()=>SqlPurchasePriceKeyCommand.Create(original,Guid.NewGuid(),session,"101"));
        Refuse<ArgumentException>(()=>SqlPurchasePriceWriteCommand.Create(original,Guid.NewGuid(),session,"101"));
        Refuse<InvalidOperationException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedSchema32("bad",original,Guid.NewGuid(),session,"101"));
        Refuse<SqlWriteDependencyException>(()=>Read(linkedRow,SqlPositionNumericField.PurchasePrice,linkedContract));
        Refuse<SqlWriteDependencyException>(()=>Read(row+210,SqlPositionNumericField.WorkCost));
        Refuse<SqlWriteDependencyException>(()=>Read(row+210,SqlPositionNumericField.WorkSell));
        Pass("s1_schema32_numeric_disabled_legacy_linked_and_excluded_routes_refused");

        using (var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using (var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("""
                UPDATE dbo.gmc_write_adapters SET enabled=1
                WHERE kind=N'fixture32_position_numeric' AND protocol_version=2 AND enabled=0;
                """,conn,tx);
            Check(enable.ExecuteNonQuery()==1,"Exact numeric fixture enable failed.");
            tx.Commit();
        }

        // Admit the exact operation first; inject each fault only in a
        // rollback-only transaction. This exercises the writer, not a
        // manifest rejection caused by adding a trigger to the fixture.
        void RejectPostTrigger(SqlWriteIntent intent, ISqlWriteAdapter adapter, string triggerSql,
            Func<Exception,bool> expected, bool formulaJournalFault = false, bool procurementJournalFault = false)
        {
            var prepared=SqlWriteExecutor.Prepare(intent,adapter);
            using var faultConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var fault=faultConn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(faultConn,fault,nonce);
            var journal=SqlWritePreparation.Read(faultConn,fault,prepared.ExecutionScope,prepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(journal.State==SqlWriteJournalState.NotRecorded,"Fault test required a new exact cell operation.");
            adapter.Validate(faultConn,fault,intent);
            if (formulaJournalFault || procurementJournalFault)
            {
                // Normal journal guards prohibit this injected collateral write.
                // Disarm exactly the reviewed fault target's guard after admission,
                // only inside this rollback-only transaction.
                using var disarm = new SqlCommand("""
                    DECLARE @id int=OBJECT_ID(@table,N'U');
                    IF @id IS NULL THROW 51007,'Missing journal fault target',1;
                    DECLARE @ddl nvarchar(max)=N'DISABLE TRIGGER dbo.'+
                      QUOTENAME(N'gmc_v2_guard_'+CONVERT(nvarchar(16),@id))+N' ON '+@table;
                    EXEC sys.sp_executesql @ddl;
                    """,faultConn,fault);
                disarm.Parameters.Add("@table",SqlDbType.NVarChar,40).Value =
                    procurementJournalFault ? "dbo.procurement" : "dbo.positions";
                disarm.ExecuteNonQuery();
            }
            using var trigger=new SqlCommand(triggerSql,faultConn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try
            {
                _=adapter is SqlPurchasePriceKeyCommand purchase &&
                    (purchase.RequiresOwnedEstimatePriceLikeJournalProof || purchase.RequiresOwnedFormulaCreationJournalProof ||
                        purchase.RequiresOwnedMaterialsJournalProof || purchase.RequiresOwnedAreaClearJournalProof)
                    ? purchase.ApplyAndRecordOwnedPurchaseGroup(faultConn,fault,intent)
                    : adapter.Apply(faultConn,fault,intent);
            }
            catch(Exception ex) when(expected(ex))
            {
                if (formulaJournalFault || procurementJournalFault)
                    Check(SqlWriteReceiptStore.Lookup(faultConn,fault,intent).State==SqlWriteJournalState.Recorded,
                        "Fault was rejected before the provisional journal rather than at terminal proof.");
                refused=true;
            }
            finally { fault.Rollback(); }
            Check(refused,"Cell adapter accepted post-trigger values.");
        }

        // Test a text change that differs only by a trailing space and a
        // numeric edit whose unrelated physical formula key was rewritten.
        // The row and audit must be unchanged after rolling back either fault.
        var faultNote=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(contract,id)])[0];
        var faultNoteCommand=SqlSchema32NoteCommand.Create(nonce,faultNote,Guid.NewGuid(),session,"S1 trigger note");
        RejectPostTrigger(faultNoteCommand.Intent,faultNoteCommand,"""
            CREATE TRIGGER dbo.s1_fixture_note_after_audit ON dbo.change_log AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE p SET note=N'S1 trigger note '
                FROM dbo.positions p JOIN inserted i ON i.entity_id=p.id
                WHERE i.entity=N'position' AND p.note=N'S1 trigger note';
            END;
            """,ex=>ex is InvalidOperationException &&
                ex.Message=="Actual receipt does not match the exact submitted command.");
        Check(SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(contract,id)])[0].OriginalNote.Equals(faultNote.OriginalNote),
            "Rollback retained a faulted note.");
        var faultNumber=Make(original,"5*7");
        RejectPostTrigger(faultNumber.Intent,faultNumber,"""
            CREATE TRIGGER dbo.s1_fixture_numeric_after_audit ON dbo.change_log AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE p SET formulas=N'{"purchase_price":"=5*7","price":"=123"}'
                FROM dbo.positions p JOIN inserted i ON i.entity_id=p.id
                WHERE i.entity=N'position' AND p.purchase_price=35;
            END;
            """,ex=>ex is InvalidDataException && ex.Message=="Physical numeric evidence mismatch.");
        var restoredNumber=Read(id,SqlPositionNumericField.PurchasePrice);
        Check(restoredNumber.Price.Equals(original.Price) && restoredNumber.FormulaEvidence.Equals(original.FormulaEvidence),
            "Rollback retained a faulted numeric cell.");
        Pass("s1_schema32_cells_reject_post_audit_native_value_and_formula_mutation");

        // A numeric receipt must still own its original row after audit DML.
        // Test a native identity change and loss of displayed KP membership.
        var guardedNumber=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,
            SqlScopedNumericCell.From(original),Guid.NewGuid(),session,"5*7",requireInEstimate:true);
        foreach (var injected in new[] { "unit=N'S1 numeric identity fault'", "out_of_kp=1" })
        {
            RejectPostTrigger(guardedNumber.Intent,guardedNumber,
                "CREATE TRIGGER dbo.s1_fixture_numeric_identity_fault ON dbo.change_log AFTER INSERT AS " +
                "BEGIN SET NOCOUNT ON; UPDATE p SET "+injected+
                " FROM dbo.positions p JOIN inserted i ON i.entity_id=p.id "+
                "WHERE i.entity=N'position' AND p.purchase_price=35; END;",
                ex=>ex is InvalidDataException && ex.Message=="Unexpected numeric evidence.");
            var restoredIdentity=Read(id,SqlPositionNumericField.PurchasePrice);
            Check(restoredIdentity.Identity.Unit.Equals(original.Identity.Unit) &&
                restoredIdentity.Price.Equals(original.Price) && restoredIdentity.Formulas.Equals(original.Formulas),
                "Numeric identity fault did not roll back.");
            using var ownershipConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var ownershipTx=ownershipConn.BeginTransaction(IsolationLevel.Snapshot);
            SqlWriteClientAdmission.RequireOwnedFixture(ownershipConn,ownershipTx,nonce);
            Check(SqlPurchasePriceOriginal.ReadCurrentSchema32(ownershipConn,ownershipTx,
                [(contract,id)],SqlPositionNumericField.PurchasePrice,requireInEstimate:true).Count==1,
                "Numeric membership fault did not roll back.");
            ownershipTx.Rollback();
        }
        Pass("s1_schema32_numeric_post_audit_identity_and_membership_rollback");

        // A displayed logical cell carries no physical map. Advance only
        // exact own receipt, even when a peer changes a different formula key.
        var logicalId=row+230;
        var logical=SqlScopedNumericCell.From(Read(logicalId,SqlPositionNumericField.Quantity));
        var logicalCommand=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,logical,Guid.NewGuid(),session,"2*3",requireInEstimate:true,
            formulaCreationFromEstimateEditor:true);
        Check(logicalCommand.RequiresOwnedFormulaCreationJournalProof,"New direct estimate formula skipped journal proof.");
        void RejectFormulaJournal(SqlPurchasePriceKeyCommand edit, string setClause, long? exactPosition = null)
        {
            RejectPostTrigger(edit.Intent,edit,FormattableString.Invariant($"""
                CREATE TRIGGER dbo.s1_fixture_direct_formula_journal_fault ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.positions SET {setClause} WHERE id={exactPosition ?? logicalId}
                        AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{edit.Intent.OperationId:D}');
                END;
                """),ex=>ex is InvalidDataException && ex.Message=="Physical numeric evidence mismatch.", formulaJournalFault:true);
        }
        RejectFormulaJournal(logicalCommand,"""formulas=N'{"qty":"=1*6"}'""");
        var restoredCreatedFormula=Read(logicalId,SqlPositionNumericField.Quantity);
        Check(restoredCreatedFormula.Price.Equals(logical.Value) && restoredCreatedFormula.FormulaEvidence.Equals(logical.FormulaEvidence),
            "Rollback retained a faulted formula creation.");
        var logicalAck=Applied(logicalCommand);
        Check(!logicalAck.AlreadyRecorded,"Formula fault left a durable creation receipt.");
        var undoLogical=logicalCommand.CreateInverse(session,logicalAck,Guid.NewGuid());
        Check(undoLogical.RequiresOwnedFormulaCreationJournalProof,"Formula Undo skipped journal proof.");
        RejectFormulaJournal(undoLogical,"qty=999");
        Value(logicalId,SqlPositionNumericField.Quantity,6d,"=2*3");
        var undoLogicalAck=Applied(undoLogical);
        Check(!undoLogicalAck.AlreadyRecorded,"Formula fault left a durable Undo receipt.");
        var undoneLogical=Read(logicalId,SqlPositionNumericField.Quantity);
        Check(undoneLogical.Price.Equals(logical.Value) && undoneLogical.FormulaEvidence.Equals(logical.FormulaEvidence),
            "Formula Undo did not restore the exact original.");
        var redoLogical=undoLogical.CreateInverse(session,undoLogicalAck,Guid.NewGuid());
        Check(redoLogical.RequiresOwnedFormulaCreationJournalProof,"Formula Redo skipped journal proof.");
        RejectFormulaJournal(redoLogical,"qty=999");
        var redoLogicalAck=Applied(redoLogical);
        Check(!redoLogicalAck.AlreadyRecorded,"Formula fault left a durable Redo receipt.");
        Value(logicalId,SqlPositionNumericField.Quantity,6d,"=2*3");
        Pass("s1_schema32_direct_formula_create_undo_redo_verify_after_journal");

        // Reuse a seeded nonsummary component; do not modify fixture schema.
        var componentTarget = SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var select=new SqlCommand("""
                SELECT sy.contract_id,p.id,p.parent_id,parent.qty
                FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.positions parent ON parent.id=p.parent_id
                WHERE p.name=N'Position child A';
                """,conn,tx);
            using var r=SqlReadCancellation.ExecuteReader(select,ct);
            Check(r.Read(),"Missing ordinary quantity component.");
            var saved=(Contract:SqlInteger.ReadInt64(r,0), Position:SqlInteger.ReadInt64(r,1),
                Parent:SqlInteger.ReadInt64(r,2), Quantity:r.GetDouble(3));
            Check(!r.Read(),"Ambiguous ordinary quantity component.");
            return saved;
        },default).GetAwaiter().GetResult();
        SqlScopedNumericCell EstimateComponentQty() =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
                var originals=SqlPurchasePriceOriginal.ReadSchema32ComponentAreas(conn,tx,
                    [(componentTarget.Contract,componentTarget.Position)],ct,new SqlFeedProjectionBudget(),includeQuantity:true);
                var qty=originals.Single(o=>o.Field==SqlPositionNumericField.Quantity);
                Check(qty.Identity.ComponentNumeric && qty.Identity.ParentId==componentTarget.Parent &&
                    qty.ProtocolEpoch==cursor.ProtocolEpoch,"Estimate child quantity lost exact parent or epoch.");
                return SqlScopedNumericCell.From(qty);
            },default).GetAwaiter().GetResult();
        SqlPurchasePriceKeyCommand EstimateChildEdit(SqlScopedNumericCell basis,string text,Guid actor) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,basis,Guid.NewGuid(),actor,text,
                requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        var originalChildQty=EstimateComponentQty();
        var childQtyEdit=EstimateChildEdit(originalChildQty,"2*11",session);
        var staleChildQty=EstimateChildEdit(originalChildQty,"27",peer);
        Check(childQtyEdit.RequiresOwnedFormulaCreationJournalProof,"Direct Estimate component quantity skipped journal proof.");
        var childQtyAck=Applied(childQtyEdit);
        var afterChildQty=EstimateComponentQty();
        Check(afterChildQty.Value.Equals(SqlWriteValue.From(22d)) && afterChildQty.InputText=="=2*11",
            "Estimate child quantity or formula was not published.");
        Check(Execute(staleChildQty).State==SqlWriteExecutionState.Rejected &&
            EstimateComponentQty().FormulaEvidence.Equals(afterChildQty.FormulaEvidence),
            "Stale quantity interfered with a peer's confirmed formula.");
        var noOpChildQty=EstimateChildEdit(afterChildQty,afterChildQty.InputText,session);
        var noOpChildAck=Applied(noOpChildQty);
        Check(noOpChildQty.RequiresOwnedFormulaCreationJournalProof &&
            noOpChildAck.Receipt!.Changes.All(c=>c.Before.Equals(c.After)),"Child quantity no-op changed values or skipped terminal proof.");
        Refuse<InvalidOperationException>(()=>noOpChildQty.CreateInverse(session,noOpChildAck,Guid.NewGuid()));
        var childQtyUndo=childQtyEdit.CreateInverse(session,childQtyAck,Guid.NewGuid());
        var childQtyUndoAck=Applied(childQtyUndo);
        var undoneChildQty=EstimateComponentQty();
        Check(undoneChildQty.Value.Equals(originalChildQty.Value) &&
            undoneChildQty.FormulaEvidence.Equals(originalChildQty.FormulaEvidence),"Child Undo lost native original.");
        var childQtyRedo=childQtyUndo.CreateInverse(session,childQtyUndoAck,Guid.NewGuid());
        var childQtyRedoAck=Applied(childQtyRedo);
        Check(EstimateComponentQty().FormulaEvidence.Equals(afterChildQty.FormulaEvidence),"Child Redo lost exact formula.");
        Applied(childQtyRedo.CreateInverse(session,childQtyRedoAck,Guid.NewGuid()));
        var childParentAfter=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var get=new SqlCommand("SELECT qty FROM dbo.positions WHERE id=@parent",conn,tx);
            get.Parameters.Add("@parent",SqlDbType.BigInt).Value=componentTarget.Parent;
            return SqlReadCancellation.Scalar(get,ct);
        },default).GetAwaiter().GetResult();
        Check(Equals(childParentAfter,componentTarget.Quantity) &&
            EstimateComponentQty().Value.Equals(originalChildQty.Value),"Child Qty changed its parent or left fixture drift.");
        Pass("s1_schema32_team_estimate_child_qty_undo_redo_noop_and_stale_refusal");

        SqlScopedNumericCell EstimateComponentArea() =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                SqlScopedNumericCell.From(SqlPurchasePriceOriginal.ReadSchema32ComponentAreas(conn,tx,
                    [(componentTarget.Contract,componentTarget.Position)],ct,new SqlFeedProjectionBudget())
                    .Single(o=>o.Field==SqlPositionNumericField.ManualArea)),default).GetAwaiter().GetResult();
        var originalChildArea = EstimateComponentArea();
        var childAreaEntry = EstimateChildEdit(originalChildArea, "0", session);
        var childAreaEntryAck = Applied(childAreaEntry);
        var zeroChildArea = EstimateComponentArea();
        Check(zeroChildArea.Value.Equals(SqlWriteValue.From(0d)), "Manual zero became automatic child area.");
        var childAreaClear = EstimateChildEdit(zeroChildArea, "", session);
        Check(childAreaClear.RequiresOwnedAreaClearJournalProof, "Component clear bypassed the journal proof.");
        var childAreaClearAck = Applied(childAreaClear);
        Check(EstimateComponentArea().Value.Value is null &&
            Execute(EstimateChildEdit(zeroChildArea, "7", peer)).State == SqlWriteExecutionState.Rejected,
            "Component SQL NULL did not survive a stale peer write.");
        var childAreaUndo = childAreaClear.CreateInverse(session, childAreaClearAck, Guid.NewGuid());
        var childAreaUndoAck = Applied(childAreaUndo);
        var childAreaRedo = childAreaUndo.CreateInverse(session, childAreaUndoAck, Guid.NewGuid());
        Check(childAreaUndo.RequiresOwnedAreaClearJournalProof && childAreaRedo.RequiresOwnedAreaClearJournalProof &&
            EstimateComponentArea().Value.Equals(zeroChildArea.Value),
            "Exact component area and journal proof did not survive Undo/Redo.");
        var childAreaRedoAck = Applied(childAreaRedo);
        Check(EstimateComponentArea().Value.Value is null, "Child-area Redo did not restore native NULL.");
        // Restore the original captured area before the following checks.
        Applied(childAreaRedo.CreateInverse(session, childAreaRedoAck, Guid.NewGuid()));
        if (!childAreaEntryAck.Receipt!.Changes.All(c=>c.Before.Equals(c.After)))
            Applied(childAreaEntry.CreateInverse(session, childAreaEntryAck, Guid.NewGuid()));
        Check(EstimateComponentArea().Value.Equals(originalChildArea.Value),
            "Component area fixture was not restored.");
        Pass("s1_schema32_estimate_component_clear_exact_null_stale_peer_and_own_history");

        SqlScopedNumericCell MaterialsComponentQuantity() =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                SqlScopedNumericCell.From(SqlPlainPositionRead.ReadSchema32ComponentValues(conn,tx,
                    [(componentTarget.Contract,componentTarget.Position)],ct,new SqlFeedProjectionBudget(),includeQuantity:true)
                    .Single().Numbers.Single(o=>o.Field==SqlPositionNumericField.Quantity)),
                default).GetAwaiter().GetResult();
        var materialChildBefore=MaterialsComponentQuantity();
        var materialChild=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,materialChildBefore,
            Guid.NewGuid(),session,"3*11",requireInEstimate:true); // Same entry as Materials; no Estimate flag.
        RejectFormulaJournal(materialChild,"qty=999",componentTarget.Position);
        var materialChildRolledBack=MaterialsComponentQuantity();
        Check(materialChildRolledBack.Value.Equals(materialChildBefore.Value) &&
            materialChildRolledBack.FormulaEvidence.Equals(materialChildBefore.FormulaEvidence),
            "Materials component quantity journal fault retained edited values.");
        var materialChildAck=Applied(materialChild);
        Check(!materialChildAck.AlreadyRecorded,"Materials component fault left a durable receipt.");
        Applied(materialChild.CreateInverse(session,materialChildAck,Guid.NewGuid()));
        Pass("s1_schema32_material_component_qty_terminal_journal_fault_and_inverse");

        SqlScopedNumericCell MaterialsComponentPlan() =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                SqlScopedNumericCell.From(SqlPlainPositionRead.ReadSchema32ComponentValues(conn,tx,
                    [(componentTarget.Contract,componentTarget.Position)],ct,new SqlFeedProjectionBudget(),includeQuantity:false)
                    .Single().Numbers.Single(o=>o.Field==SqlPositionNumericField.PurchasePrice)),
                default).GetAwaiter().GetResult();
        SqlPurchasePriceKeyCommand EditMaterialChildPlan(SqlScopedNumericCell basis, Guid actor, string input) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,basis,Guid.NewGuid(),actor,input,requireInEstimate:true);
        var originalMaterialChildPlan = MaterialsComponentPlan();
        var materialChildPlanFormula = originalMaterialChildPlan.Value.Equals(SqlWriteValue.From(221d)) ? "17*14" : "17*13";
        var materialChildPlan = EditMaterialChildPlan(originalMaterialChildPlan, session, materialChildPlanFormula);
        var materialChildPlanAck = Applied(materialChildPlan);
        Check(materialChildPlan.RequiresOwnedFormulaCreationJournalProof, "Component plan skipped journal proof.");
        var editedMaterialChildPlan = MaterialsComponentPlan();
        Check(editedMaterialChildPlan.Identity.ParentId == componentTarget.Parent &&
            editedMaterialChildPlan.FormulaEvidence.Equals(SqlFormulaKeyEvidence.FromInput("purchase_price", materialChildPlanFormula)),
            "Component plan lost its parent or exact formula.");
        var noOpMaterialChildPlan = EditMaterialChildPlan(editedMaterialChildPlan, session, materialChildPlanFormula);
        var noOpMaterialChildPlanAck = Applied(noOpMaterialChildPlan);
        Check(noOpMaterialChildPlan.RequiresOwnedFormulaCreationJournalProof &&
            noOpMaterialChildPlanAck.Receipt!.Changes.All(c=>c.Before.Equals(c.After)),
            "Component plan no-op missed journal proof or changed a value.");
        Check(Execute(EditMaterialChildPlan(originalMaterialChildPlan, peer, "7")).State == SqlWriteExecutionState.Rejected,
            "Stale component plan overwrote the new native value.");
        var materialChildPlanUndo = materialChildPlan.CreateInverse(session, materialChildPlanAck, Guid.NewGuid());
        var materialChildPlanUndoAck = Applied(materialChildPlanUndo);
        var restoredMaterialChildPlan = MaterialsComponentPlan();
        Check(restoredMaterialChildPlan.Value.Equals(originalMaterialChildPlan.Value) &&
            restoredMaterialChildPlan.FormulaEvidence.Equals(originalMaterialChildPlan.FormulaEvidence),
            "Component plan Undo lost original native value or key.");
        var materialChildPlanRedo = materialChildPlanUndo.CreateInverse(session, materialChildPlanUndoAck, Guid.NewGuid());
        Check(materialChildPlanUndo.RequiresOwnedFormulaCreationJournalProof &&
            materialChildPlanRedo.RequiresOwnedFormulaCreationJournalProof, "Component plan history skipped terminal proof.");
        var materialChildPlanRedoAck = Applied(materialChildPlanRedo);
        Check(MaterialsComponentPlan().Value.Equals(editedMaterialChildPlan.Value) &&
            MaterialsComponentQuantity().FormulaEvidence.Equals(materialChildBefore.FormulaEvidence),
            "Component plan Redo lost value or overwrote the other logical key.");
        Applied(materialChildPlanRedo.CreateInverse(session, materialChildPlanRedoAck, Guid.NewGuid()));
        Pass("s1_schema32_material_component_plan_exact_noop_peer_conflict_and_own_history");
        var next=redoLogical.AdvanceOwnedLogical(session,redoLogicalAck);
        Check(Equals(next.Value.Value,6d) && next.InputText=="=2*3","Logical ACK did not preserve formula.");
        Applied(Make(Read(logicalId,SqlPositionNumericField.SalePrice),"7*8",peer));
        var nextCommand=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,next,Guid.NewGuid(),session,"3*4",
            requireInEstimate:true,formulaCreationFromEstimateEditor:true);
        Check(nextCommand.Intent.Expectations.Any(e=>e.Target.Field=="out_of_kp" &&
            e.Equals(new SqlWriteExpectation(new(SqlWriteEntity.Position,logicalId,"out_of_kp"),SqlWriteValue.From(false)))),"Repeated KP cell lost exact membership.");
        // The target key and value still match; a journal trigger changed only the peer key.
        RejectFormulaJournal(nextCommand,"""formulas=N'{"qty":"=3*4","price":"=8*7"}'""");
        Value(logicalId,SqlPositionNumericField.Quantity,6d,"=2*3");
        Value(logicalId,SqlPositionNumericField.SalePrice,56d,"=7*8");
        var nextAck=Applied(nextCommand);
        Check(!nextAck.AlreadyRecorded && nextCommand.AdvanceOwnedLogical(session,nextAck).InputText=="=3*4",
            "Next logical edit retained a faulted receipt or lost exact formula.");
        var peerFormula=Make(Read(logicalId,SqlPositionNumericField.Quantity),"4*3",peer);
        var peerFormulaAck=Applied(peerFormula);
        var staleUndo=Execute(nextCommand.CreateInverse(session,nextAck,Guid.NewGuid()));
        Check(staleUndo.State==SqlWriteExecutionState.Rejected &&
            staleUndo.Conflict is { Target.Field: "formula_qty", Isolated: true },
            "Undo missed a peer formula conflict with the same numeric value.");
        Value(logicalId,SqlPositionNumericField.Quantity,12d,"=4*3");
        Applied(peerFormula.CreateInverse(peer,peerFormulaAck,Guid.NewGuid()));
        var undoEdit=nextCommand.CreateInverse(session,nextAck,Guid.NewGuid());
        RejectFormulaJournal(undoEdit,"qty=999");
        var undoEditAck=Applied(undoEdit);
        Value(logicalId,SqlPositionNumericField.Quantity,6d,"=2*3");
        var redoEdit=undoEdit.CreateInverse(session,undoEditAck,Guid.NewGuid());
        RejectFormulaJournal(redoEdit,"qty=999");
        Check(!Applied(redoEdit).AlreadyRecorded,"Formula edit fault retained a Redo receipt.");
        Value(logicalId,SqlPositionNumericField.Quantity,12d,"=3*4");
        Value(logicalId,SqlPositionNumericField.SalePrice,56d,"=7*8");
        Pass("s1_schema32_direct_formula_edit_undo_redo_verify_after_journal_and_peer_conflict");
        var planSetup=Make(Read(logicalId,SqlPositionNumericField.PurchasePrice),"50*2");
        var planSetupAck=Applied(planSetup);
        SqlPurchasePriceKeyCommand PlannedMarkup() => SqlPurchasePriceKeyCommand.CreateOwnedMaterialPlanMarkup(nonce,
            SqlScopedNumericCell.From(Read(logicalId,SqlPositionNumericField.SalePrice)),
            SqlScopedNumericCell.From(Read(logicalId,SqlPositionNumericField.PurchasePrice)),
            Guid.NewGuid(),session,20m);
        void RejectPlanJournal(SqlPurchasePriceKeyCommand action, bool insertProcurement)
        {
            var mutation=insertProcurement
                ? $"INSERT dbo.procurement(position_id,source) VALUES({logicalId},N'buy');"
                : $"UPDATE dbo.positions SET purchase_price=101 WHERE id={logicalId};";
            RejectPostTrigger(action.Intent,action,FormattableString.Invariant($"""
                CREATE TRIGGER dbo.s1_fixture_material_plan_journal_fault ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    IF EXISTS(SELECT 1 FROM inserted WHERE operation_id='{action.Intent.OperationId:D}')
                    BEGIN
                        {mutation}
                    END;
                END;
                """),ex=>ex is InvalidDataException && ex.Message==(insertProcurement
                    ? "Unexpected numeric evidence." : "Physical numeric evidence mismatch."),
                formulaJournalFault:!insertProcurement,procurementJournalFault:insertProcurement);
        }
        var stalePlan=PlannedMarkup();
        var peerPlan=Make(Read(logicalId,SqlPositionNumericField.PurchasePrice),"25*4",peer);
        var peerPlanAck=Applied(peerPlan);
        Check(!SqlWriteReceipt.IsConfirmed(session,stalePlan.Intent,Execute(stalePlan)),
            "Planned markup accepted a different plan formula with the same displayed price.");
        Value(logicalId,SqlPositionNumericField.SalePrice,56d,"=7*8");
        var markupPlan=PlannedMarkup();
        RejectPlanJournal(markupPlan,false);
        RejectPlanJournal(markupPlan,true); // NULL cost still means a physical procurement row.
        Value(logicalId,SqlPositionNumericField.PurchasePrice,100d,"=25*4");
        var markupAck=Applied(markupPlan);
        Check(!markupAck.AlreadyRecorded,"Planned markup fault left a durable receipt.");
        Value(logicalId,SqlPositionNumericField.SalePrice,120d);
        var undoPlan=markupPlan.CreateInverse(session,markupAck,Guid.NewGuid());
        RejectPlanJournal(undoPlan,true);
        var undonePlan=Applied(undoPlan);
        Value(logicalId,SqlPositionNumericField.SalePrice,56d,"=7*8");
        var redoPlan=undoPlan.CreateInverse(session,undonePlan,Guid.NewGuid());
        RejectPlanJournal(redoPlan,false);
        Applied(redoPlan);
        Value(logicalId,SqlPositionNumericField.SalePrice,120d);
        Value(logicalId,SqlPositionNumericField.PurchasePrice,100d,"=25*4");
        // Preserve the established fixture state for later independent checks.
        Applied(Make(Read(logicalId,SqlPositionNumericField.SalePrice),"7*8",peer));
        Applied(peerPlan.CreateInverse(peer,peerPlanAck,Guid.NewGuid()));
        Applied(planSetup.CreateInverse(session,planSetupAck,Guid.NewGuid()));
        Pass("s1_schema32_single_material_planned_markup_verify_plan_and_absence_after_journal_through_history");

        IReadOnlyDictionary<(long,string),SqlScopedNumericCell> LatestLogicalReadback() =>
            new Dictionary<(long,string),SqlScopedNumericCell>
            { [(logicalId,"qty")]=SqlScopedNumericCell.From(Read(logicalId,SqlPositionNumericField.Quantity)) };
        Check(nextCommand.MatchesOwnedReadback(nextAck.Receipt!,LatestLogicalReadback()) &&
            !logicalCommand.MatchesOwnedReadback(logicalAck.Receipt!,LatestLogicalReadback()),
            "Only the latest logical receipt may prove a repeated same-cell burst.");
        var committedIdentity=Read(logicalId,SqlPositionNumericField.Quantity).Identity;
        try
        {
            SetIdentity(logicalId,committedIdentity.Name.Value,"S1 peer unit after ACK");
            Value(logicalId,SqlPositionNumericField.Quantity,12d,"=3*4");
            Check(!nextCommand.MatchesOwnedReadback(nextAck.Receipt!,LatestLogicalReadback()),
                "Unchanged numeric value and formula concealed a changed row identity after ACK.");
        }
        finally { SetIdentity(logicalId,committedIdentity.Name.Value,committedIdentity.Unit.Value); }
        Check(nextCommand.MatchesOwnedReadback(nextAck.Receipt!,LatestLogicalReadback()),
            "Exact restored identity did not match the latest logical receipt.");
        Refuse<InvalidOperationException>(()=>logicalCommand.AdvanceOwnedLogical(peer,logicalAck));
        Pass("s1_schema32_logical_numeric_ack_reuses_only_own_key_and_preserves_peer");

        // Clear an actual formula through the same displayed logical route
        // used by the KP editor. Restore the fixture afterwards.
        foreach (var field in new[] { SqlPositionNumericField.Quantity, SqlPositionNumericField.PurchasePrice,
            SqlPositionNumericField.SalePrice, SqlPositionNumericField.WorkPrice })
        {
            var before=SqlScopedNumericCell.From(Read(logicalId,field));
            var setFormula=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,before,Guid.NewGuid(),session,
                "13*17",requireInEstimate:true);
            var setAck=Applied(setFormula);
            var displayed=setFormula.AdvanceOwnedLogical(session,setAck);
            var peerField=field==SqlPositionNumericField.Quantity
                ? SqlPositionNumericField.PurchasePrice : SqlPositionNumericField.Quantity;
            var peerOriginal=Read(logicalId,peerField);
            var peerChange=Make(peerOriginal,Equals(peerOriginal.Price.Value,72d) ? "8*11" : "8*9",peer);
            var formulaPeerAck=Applied(peerChange);
            var peerAfter=Read(logicalId,peerField);
            var clearInput=field==SqlPositionNumericField.PurchasePrice ? "" : "221";
            var clearFormula=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,displayed,Guid.NewGuid(),session,
                clearInput,requireInEstimate:true);
            var clearAck=Applied(clearFormula);
            var cleared=Read(logicalId,field);
            Check(cleared.FormulaEvidence.Value is null &&
                cleared.Price.Equals(SqlWriteValue.From(clearInput.Length==0 ? null : (object)221d)),
                "Formula clear lost the required scalar or left a formula key: "+field);
            Check(clearFormula.MatchesOwnedReadback(clearAck.Receipt!,
                new Dictionary<(long,string),SqlScopedNumericCell>
                { [(logicalId,SqlPositionNumericPolicy.Column(field))]=SqlScopedNumericCell.From(cleared) }),
                "Formula clear did not match authoritative readback.");
            var staleClear=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,displayed,Guid.NewGuid(),peer,
                "0",requireInEstimate:true);
            Check(Execute(staleClear).State==SqlWriteExecutionState.Rejected,
                "Formula clear accepted a stale same-key original.");
            var undoClear=clearFormula.CreateInverse(session,clearAck,Guid.NewGuid());
            var formulaClearUndoAck=Applied(undoClear);
            Value(logicalId,field,221d,"=13*17");
            var redoClear=undoClear.CreateInverse(session,formulaClearUndoAck,Guid.NewGuid());
            var redoAck=Applied(redoClear);
            Check(Read(logicalId,field).FormulaEvidence.Value is null,"Redo did not remove the formula.");
            Applied(redoClear.CreateInverse(session,redoAck,Guid.NewGuid()));
            Applied(setFormula.CreateInverse(session,setAck,Guid.NewGuid()));
            var restoredFormula=Read(logicalId,field);
            var peerStill=Read(logicalId,peerField);
            Check(restoredFormula.Price.Equals(before.Value) && restoredFormula.FormulaEvidence.Equals(before.FormulaEvidence) &&
                peerStill.Price.Equals(peerAfter.Price) && peerStill.FormulaEvidence.Equals(peerAfter.FormulaEvidence),
                "Formula history lost the original or changed the peer key.");
            Applied(peerChange.CreateInverse(peer,formulaPeerAck,Guid.NewGuid()));
        }
        Pass("s1_schema32_kp_formula_clear_four_fields_peer_key_and_exact_history");

        // The embedded Summary submits the same single-position logical
        // adapter for all five editable numeric columns. Exercise the exact
        // original and inverse, not a second capture just before dispatch.
        foreach (var field in new[] { SqlPositionNumericField.Quantity, SqlPositionNumericField.PurchasePrice,
            SqlPositionNumericField.SalePrice, SqlPositionNumericField.WorkCost, SqlPositionNumericField.WorkSell })
        {
            var displayed=SqlScopedNumericCell.From(Read(logicalId,field));
            var desired=Equals(displayed.Value.Value,123.456d) ? "234.567" : "123.456";
            var expected=desired=="123.456" ? 123.456d : 234.567d;
            var command=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,displayed,Guid.NewGuid(),session,
                desired,requireInEstimate:true);
            var staleSummaryCell=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,displayed,Guid.NewGuid(),peer,
                "345.678",requireInEstimate:true);
            var applied=Applied(command);
            Value(logicalId,field,expected);
            Check(Execute(staleSummaryCell).State==SqlWriteExecutionState.Rejected,
                "Single Summary numeric edit accepted an outdated displayed original: "+field);
            Value(logicalId,field,expected);
            Applied(command.CreateInverse(session,applied,Guid.NewGuid()));
            var restoredSummaryCell=Read(logicalId,field);
            Check(restoredSummaryCell.Price.Equals(displayed.Value) && restoredSummaryCell.FormulaEvidence.Equals(displayed.FormulaEvidence),
                "Single Summary numeric inverse lost exact original: "+field);
        }
        Pass("s1_schema32_summary_single_inline_five_fields_conflict_and_inverse");

        var logicalGroupRows=new[]{logicalId+1,logicalId+2};
        var logicalGroupOriginals=logicalGroupRows.Select(position=>SqlScopedNumericCell.From(
            Read(position,SqlPositionNumericField.PurchasePrice))).ToArray();
        var logicalGroup=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,logicalGroupOriginals,Guid.NewGuid(),session,
            logicalGroupRows.ToDictionary(position=>position,_=>"3*7"),Guid.NewGuid());
        var logicalGroupAck=Applied(logicalGroup);
        Check(logicalGroup.AdvanceOwnedLogicalCells(session,logicalGroupAck).All(cell=>cell.InputText=="=3*7"),
            "Logical group ACK did not advance all exact values.");
        Applied(Make(Read(logicalGroupRows[0],SqlPositionNumericField.Quantity),"7*9",peer));
        var logicalUndo=logicalGroup.CreateInverse(session,logicalGroupAck,Guid.NewGuid());
        var logicalUndone=Applied(logicalUndo);
        var restoredLogical=logicalUndo.AdvanceOwnedLogicalCells(session,logicalUndone);
        Check(restoredLogical.Length==2 && restoredLogical.Zip(logicalGroupOriginals).All(pair=>
            pair.First.Value.Equals(pair.Second.Value) && pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)),
            "Logical group exact originals not restored.");
        Value(logicalGroupRows[0],SqlPositionNumericField.Quantity,63d,"=7*9");
        Pass("s1_schema32_logical_numeric_group_exact_ack_and_own_history");

        // KP group key differs from MaterialsMerge. A new matching peer must
        // reject the whole operation, rather than silently expanding the group.
        var kpIds = new[] { logicalGroupRows[0], logicalGroupRows[1], logicalId+3 };
        var names = kpIds.Select(position => Read(position, SqlPositionNumericField.PurchasePrice).Identity).ToArray();
        var tag = "S1 KP " + Guid.NewGuid().ToString("N");
        void SetIdentity(long position, object? name, object? unit)
        {
            // A real peer edit must use the same guarded adapter as an ordinary
            // name/unit edit, with its exact displayed original and receipt.
            foreach (var (field, requested) in new[] { ("name", name), ("unit", unit) })
            {
                var original = SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,position)],field:field).Single();
                var exact = SqlWriteValue.From(requested);
                if (original.OriginalNote.Equals(exact)) continue;
                Check(requested is string, "Peer identity writer cannot create a raw SQL NULL: " + field);
                var command = SqlSchema32NoteCommand.Create(nonce,original,Guid.NewGuid(),peer,(string)requested!);
                var change = command.Intent.Changes.Single();
                Check(change.Target == new SqlWriteTarget(SqlWriteEntity.Position,position,field) &&
                    change.Expected.Equals(original.OriginalNote) && change.Desired.Equals(exact),
                    "Peer identity writer cannot produce the exact raw fixture value: " + field);
                var result = SqlWriteExecutor.Execute(cs,command.Intent,command);
                Check(SqlWriteReceipt.IsConfirmed(peer,command.Intent,result),
                    "Peer identity write failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
                var current = SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,position)],field:field).Single();
                Check(current.OriginalNote.Equals(exact) && command.MatchesEstimateTextReadback(result.Receipt!,current),
                    "Peer identity write lost its exact receipt/current postimage: " + field);
            }
        }
        SetIdentity(kpIds[0],tag+" Ё","м²");
        SetIdentity(kpIds[1],tag+" Е","м2.");
        var kpOriginals = logicalGroupRows.Select(position => SqlScopedNumericCell.From(
            Read(position,SqlPositionNumericField.PurchasePrice))).ToArray();
        var kpKey = GmcSmeta.Core.Domain.EstimateGroups.Key(tag+" Е","м2");
        var kpGroup = SqlCostGroupOriginal.FromOwnedEstimate(kpOriginals,kpKey);
        Refuse<SqlWriteDependencyException>(()=>SqlCostGroupOriginal.FromOwnedEstimate(kpOriginals,kpKey+"x"));
        SqlPurchasePriceKeyCommand MakeKp(string input) => SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            nonce,kpOriginals,Guid.NewGuid(),session,logicalGroupRows.ToDictionary(position=>position,_=>input),
            Guid.NewGuid(),kpGroup);
        var kpCommand=MakeKp("23*2");
        var kpAck=Applied(kpCommand);
        foreach(var position in logicalGroupRows) Value(position,SqlPositionNumericField.PurchasePrice,46d,"=23*2");
        Applied(kpCommand.CreateInverse(session,kpAck,Guid.NewGuid()));
        var kpStale=MakeKp("87");
        SetIdentity(kpIds[2],tag+" Е","м2");
        Check(Execute(kpStale).State==SqlWriteExecutionState.Rejected,
            "KP group accepted a new peer member.");
        Check(logicalGroupRows.Select(position=>SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.PurchasePrice)))
            .Zip(kpOriginals).All(pair=>pair.First.Value.Equals(pair.Second.Value) &&
                pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)),"Rejected KP group changed a member.");
        // Catalog-key price-like group: source and already-equal price must
        // survive without clearing their formulas. Their changes fence Undo.
        foreach(var position in kpIds) SetIdentity(position,tag+" price-like","шт");
        var seeds=kpIds.Select((position,index)=>Make(Read(position,SqlPositionNumericField.PurchasePrice),
            index==0 ? "43*2" : index==1 ? "40+46" : "10+1")).ToArray();
        var seedAcks=seeds.Select(Applied).ToArray();
        var priceRows=kpIds.Select(position=>SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.PurchasePrice))).ToArray();
        var catalogKey=GmcSmeta.Core.Domain.Catalog.Key(tag+" price-like","шт");
        var expectedPrice=new GmcSmeta.Core.Domain.PriceLikeBatchPlan.Plan(86m,[kpIds[2]]);
        SqlPurchasePriceKeyCommand MakePriceLike()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalPriceLike(
            nonce,priceRows,kpIds[0],catalogKey,expectedPrice,Guid.NewGuid(),session,Guid.NewGuid());
        var stalePriceLike=MakePriceLike();
        var peerSource=Make(Read(kpIds[0],SqlPositionNumericField.PurchasePrice),"99",peer);
        var peerSourceAck=Applied(peerSource);
        Check(Execute(stalePriceLike).State==SqlWriteExecutionState.Rejected,"Price-like used a stale source.");
        Value(kpIds[2],SqlPositionNumericField.PurchasePrice,11d,"=10+1");
        Applied(peerSource.CreateInverse(peer,peerSourceAck,Guid.NewGuid()));
        // The source is an exact no-op witness, but must still be in the
        // displayed KP after audit. A purchase-price group also requires the
        // contract to remain unsigned, unlike an individual purchase edit.
        var priceLike=MakePriceLike();
        Check(priceLike.Intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,contract,"locked") &&
            Equals(e.Expected.Value,false)), "Price-like unsigned permission is missing.");
        Check(kpIds.All(position=>priceLike.Intent.Expectations.Any(e=>
            e.Target==new SqlWriteTarget(SqlWriteEntity.Position,position,"out_of_kp") &&
            Equals(e.Expected.Value,false))), "Price-like estimate membership is missing.");
        foreach (var faultSql in new[] {
            $"UPDATE dbo.positions SET out_of_kp=1 WHERE id={kpIds[0]};",
            $"UPDATE dbo.contracts SET locked=1 WHERE id={contract};" })
        {
            RejectPostTrigger(priceLike.Intent,priceLike,
                "CREATE TRIGGER dbo.s1_fixture_price_like_after_audit ON dbo.change_log AFTER INSERT AS " +
                "BEGIN SET NOCOUNT ON; "+faultSql+" END;",
                ex=>ex is InvalidDataException && ex.Message is
                    ("Unexpected numeric evidence." or "Unexpected numeric row or order."));
            Value(kpIds[0],SqlPositionNumericField.PurchasePrice,86d,"=43*2");
            Value(kpIds[1],SqlPositionNumericField.PurchasePrice,86d,"=40+46");
            Value(kpIds[2],SqlPositionNumericField.PurchasePrice,11d,"=10+1");
        }
        void RejectPriceLikeJournalMembership(SqlPurchasePriceKeyCommand edit, bool requireProvisionalJournal = false)
        {
            var before = edit.PositionIds.Append(id).Distinct().Select(position => Read(position,SqlPositionNumericField.PurchasePrice)).ToArray();
            var mutation = FormattableString.Invariant($"""
                UPDATE p SET name=s.name,unit=s.unit
                FROM dbo.positions p CROSS JOIN dbo.positions s
                WHERE p.id={id} AND s.id={kpIds[0]};
                IF @@ROWCOUNT<>1 THROW 51007,'Missing exact membership fault target',1;
                """);
            var prepared = SqlWriteExecutor.Prepare(edit.Intent,edit);
            var unchanged = edit.Intent.Changes.All(c=>c.Expected.Equals(c.Desired));
            Check(!requireProvisionalJournal || unchanged,"Expected an exact no-op group witness.");
            void RequireRollback()
            {
                using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
                using var evidence = new SqlCommand("SELECT COUNT(*) FROM dbo.gmc_write_operations WHERE operation_id=@op;",conn);
                evidence.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=edit.Intent.OperationId;
                Check(Equals(evidence.ExecuteScalar(),0),"Membership fault left a durable terminal receipt.");
                foreach(var original in before)
                {
                    var current=Read(original.PositionId,SqlPositionNumericField.PurchasePrice);
                    Check(SqlPlainPositionRead.SameIdentity(original.Identity,current.Identity) &&
                        original.Price.Equals(current.Price) && original.Formulas.Equals(current.Formulas),
                        "Membership fault retained a changed native row or formula map.");
                }
            }
            using (var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using (var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Membership drift test requires an unrecorded intent.");
                edit.Validate(conn,tx,edit.Intent);
                // A changed edit can induce drift after actual DML/audit, before
                // recording; a no-op has no audit INSERT and injects after validation.
                using var inject=new SqlCommand(unchanged ? mutation :
                    "CREATE TRIGGER dbo.s1_fixture_price_like_before_journal ON dbo.change_log AFTER INSERT AS BEGIN SET NOCOUNT ON; " +
                    mutation+" END;",conn,tx);
                inject.ExecuteNonQuery();
                var refused=false;
                try { edit.ApplyAndRecordOwnedPurchaseGroup(conn,tx,edit.Intent); }
                catch(SqlWriteDependencyException ex) when(ex.Message=="Displayed cost group membership changed.")
                {
                    Check(SqlWriteReceiptStore.Lookup(conn,tx,edit.Intent).State==
                        (unchanged ? SqlWriteJournalState.NotRecorded : SqlWriteJournalState.Recorded),
                        "Membership drift was rejected at an unexpected phase.");
                    refused=true;
                }
                finally { if(tx.Connection is not null) tx.Rollback(); }
                Check(refused,"Group admitted a fourth root entering after validation.");
            }
            RequireRollback();
            // Separately prove the real terminal barrier with a known rollback,
            // not a disabled guard or a retry of an uncertain COMMIT.
            using (var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            using (var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Terminal membership probe requires an unrecorded intent.");
                edit.Validate(conn,tx,edit.Intent);
                edit.ApplyAndRecordOwnedPurchaseGroup(conn,tx,edit.Intent);
                Check(SqlWriteReceiptStore.Lookup(conn,tx,edit.Intent).State==SqlWriteJournalState.Recorded,
                    "Terminal membership probe did not record its receipt.");
                using var forbidden=new SqlCommand(mutation,conn,tx);
                var refused=false;
                try { forbidden.ExecuteNonQuery(); }
                catch(SqlException ex) when(ex.Number==51005 &&
                    ex.Message.Contains("Missing operation ownership or terminal operation",StringComparison.Ordinal))
                { refused=true; }
                finally { if(tx.Connection is not null) tx.Rollback(); }
                Check(refused,"Terminal journal did not prohibit membership DML.");
            }
            RequireRollback();
        }
        RejectPriceLikeJournalMembership(priceLike);
        Value(kpIds[2],SqlPositionNumericField.PurchasePrice,11d,"=10+1");
        var priceAck=Applied(priceLike);
        Check(!priceAck.AlreadyRecorded,"Faulted price-like transfer left a durable receipt.");
        Value(kpIds[0],SqlPositionNumericField.PurchasePrice,86d,"=43*2");
        Value(kpIds[1],SqlPositionNumericField.PurchasePrice,86d,"=40+46");
        Value(kpIds[2],SqlPositionNumericField.PurchasePrice,86d);
        Check(priceAck.Receipt!.Changes.Count(c=>!c.Before.Equals(c.After))==2,"Price-like modified a witness.");
        var inversePrice=priceLike.CreateInverse(session,priceAck,Guid.NewGuid());
        RejectPriceLikeJournalMembership(inversePrice);
        Value(kpIds[2],SqlPositionNumericField.PurchasePrice,86d);
        var peerWitness=Make(Read(kpIds[1],SqlPositionNumericField.PurchasePrice),"87",peer);
        var peerAck=Applied(peerWitness);
        Check(Execute(inversePrice).State==SqlWriteExecutionState.Rejected,"Price-like inverse ignored peer witness.");
        Value(kpIds[2],SqlPositionNumericField.PurchasePrice,86d);
        Applied(peerWitness.CreateInverse(peer,peerAck,Guid.NewGuid()));
        Applied(priceLike.CreateInverse(session,priceAck,Guid.NewGuid()));
        Value(kpIds[2],SqlPositionNumericField.PurchasePrice,11d,"=10+1");
        for(var i=0;i<seeds.Length;i++) Applied(seeds[i].CreateInverse(session,seedAcks[i],Guid.NewGuid()));
        // Material identity is trim/case invariant, not the KP/catalog key.
        SetIdentity(kpIds[0],tag+" Ё","шт");
        SetIdentity(kpIds[1]," "+tag.ToUpperInvariant()+" ё "," ШТ ");
        SetIdentity(kpIds[2],tag+" Е","шт");
        var materialOriginals = logicalGroupRows.Select(position => SqlScopedNumericCell.From(
            Read(position,SqlPositionNumericField.PurchasePrice))).ToArray();
        var materialGroup = SqlCostGroupOriginal.FromOwnedMaterials(materialOriginals,tag+" Ё","шт");
        Refuse<SqlWriteDependencyException>(()=>SqlCostGroupOriginal.FromOwnedMaterials(materialOriginals,tag+" Е","шт"));
        SqlPurchasePriceKeyCommand MakeMaterial(string input) => SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            nonce,materialOriginals,Guid.NewGuid(),session,logicalGroupRows.ToDictionary(position=>position,_=>input),
            Guid.NewGuid(),materialGroup);
        var materialCommand=MakeMaterial("73");
        var materialAck=Applied(materialCommand);
        foreach(var position in logicalGroupRows) Value(position,SqlPositionNumericField.PurchasePrice,73d);
        var materialNoopOriginals=logicalGroupRows.Select(position=>SqlScopedNumericCell.From(
            Read(position,SqlPositionNumericField.PurchasePrice))).ToArray();
        var materialNoop=SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,materialNoopOriginals,
            Guid.NewGuid(),session,logicalGroupRows.ToDictionary(position=>position,_=>"73"),Guid.NewGuid(),
            SqlCostGroupOriginal.FromOwnedMaterials(materialNoopOriginals,tag+" Ё","шт"),requireInEstimate:true);
        Check(materialNoop.Intent.Changes.All(c=>c.Expected.Equals(c.Desired)),
            "Materials group fault probe requires a wholly unchanged purchase price and formula map.");
        RejectPriceLikeJournalMembership(materialNoop,requireProvisionalJournal:true);
        var materialNoopAck=Applied(materialNoop);
        Check(!materialNoopAck.AlreadyRecorded && materialNoopAck.Receipt!.Changes.All(c=>c.Before.Equals(c.After)),
            "Faulted no-op Materials group left a durable receipt or changed a member.");
        Pass("s1_schema32_material_noop_purchase_hidden_members_terminal_journal_fault");
        Applied(materialCommand.CreateInverse(session,materialAck,Guid.NewGuid()));
        var materialStale=MakeMaterial("81");
        SetIdentity(kpIds[2],tag+" Ё","шт");
        Check(Execute(materialStale).State==SqlWriteExecutionState.Rejected,
            "Material group accepted an undisplayed entering member.");
        Check(logicalGroupRows.Select(position=>SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.PurchasePrice)))
            .Zip(materialOriginals).All(pair=>pair.First.Value.Equals(pair.Second.Value) &&
                pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)), "Rejected material group changed a member.");
        SetIdentity(kpIds[2],tag+" Е","шт");

        // A departure is a different failure from an extra entering member.
        // Equal cardinality with an ID replacement must fail as well.
        SetIdentity(kpIds[0],tag+" Е","шт");
        Check(Execute(MakeMaterial("81")).State==SqlWriteExecutionState.Rejected,
            "Material group accepted a missing displayed member.");
        SetIdentity(kpIds[2],tag+" Ё","шт");
        Check(Execute(MakeMaterial("81")).State==SqlWriteExecutionState.Rejected,
            "Material group accepted an equal-count ID substitution.");
        Check(logicalGroupRows.Select(position=>SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.PurchasePrice)))
            .Zip(materialOriginals).All(pair=>pair.First.Value.Equals(pair.Second.Value) &&
                pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)),
            "Departed or substituted group member caused a partial numeric write.");
        SetIdentity(kpIds[0],tag+" Ё","шт");
        SetIdentity(kpIds[2],tag+" Е","шт");

        // The same material group can change the customer price, not the plan.
        // Keep the exact native value/formula, group ownership and inclusion
        // for the original edit, a rejected stale edit and own undo/redo.
        var materialSales=logicalGroupRows.Select(position=>SqlScopedNumericCell.From(
            Read(position,SqlPositionNumericField.SalePrice))).ToArray();
        var materialSaleProof=SqlCostGroupOriginal.FromOwnedMaterials(materialSales,tag+" Ё","шт");
        SqlPurchasePriceKeyCommand MakeMaterialSale(string input, Guid writerSession) =>
            SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,materialSales,Guid.NewGuid(),writerSession,
                logicalGroupRows.ToDictionary(position=>position,_=>input),Guid.NewGuid(),
                materialSaleProof,requireInEstimate:true);
        var materialSale=MakeMaterialSale("74.25",session);
        var materialSaleAck=Applied(materialSale);
        foreach(var position in logicalGroupRows) Value(position,SqlPositionNumericField.SalePrice,74.25d);
        Check(Execute(MakeMaterialSale("75",peer)).State==SqlWriteExecutionState.Rejected,
            "Stale displayed customer price overwrote a confirmed material group.");
        foreach(var position in logicalGroupRows) Value(position,SqlPositionNumericField.SalePrice,74.25d);
        var materialSaleUndo=materialSale.CreateInverse(session,materialSaleAck,Guid.NewGuid());
        var materialSaleUndoAck=Applied(materialSaleUndo);
        Check(logicalGroupRows.Select(position=>SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.SalePrice)))
            .Zip(materialSales).All(pair=>pair.First.Value.Equals(pair.Second.Value) &&
                pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)),
            "Customer price inverse lost the native material value or formula.");
        var materialSaleRedo=materialSaleUndo.CreateInverse(session,materialSaleUndoAck,Guid.NewGuid());
        var materialSaleRedoAck=Applied(materialSaleRedo);
        foreach(var position in logicalGroupRows) Value(position,SqlPositionNumericField.SalePrice,74.25d);
        Applied(materialSaleRedo.CreateInverse(session,materialSaleRedoAck,Guid.NewGuid()));
        SetIdentity(kpIds[2],tag+" Ё","шт");
        Check(Execute(MakeMaterialSale("75",session)).State==SqlWriteExecutionState.Rejected,
            "Customer price group accepted an undisplayed entering material.");
        SetIdentity(kpIds[2],tag+" Е","шт");
        Check(logicalGroupRows.Select(position=>SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.SalePrice)))
            .Zip(materialSales).All(pair=>pair.First.Value.Equals(pair.Second.Value) &&
                pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)) &&
            logicalGroupRows.Select(position=>SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.PurchasePrice)))
            .Zip(materialOriginals).All(pair=>pair.First.Value.Equals(pair.Second.Value) &&
                pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)),
            "Customer price history or rejection changed a material value, formula or purchase plan.");
        foreach (var directMaterialsField in new[] { SqlPositionNumericField.SalePrice, SqlPositionNumericField.PurchasePrice })
        {
            var directMaterialsId = kpIds[2];
            var shownPrice = SqlScopedNumericCell.From(Read(directMaterialsId, directMaterialsField));
            SqlPurchasePriceKeyCommand DirectMaterials(SqlScopedNumericCell basis, Guid actor, string input) =>
                SqlPurchasePriceKeyCommand.CreateOwnedMaterialsRootPrice(nonce,basis,Guid.NewGuid(),actor,input);
            var directWrite = DirectMaterials(shownPrice,session,"97.25");
            var directAck = Applied(directWrite);
            Value(directMaterialsId,directMaterialsField,97.25d);
            Check(Execute(DirectMaterials(shownPrice,peer,"97.5")).State==SqlWriteExecutionState.Rejected,
                "A stale ordinary Materials editor replaced the confirmed price.");
            var directNoop = DirectMaterials(SqlScopedNumericCell.From(Read(directMaterialsId,directMaterialsField)),
                session,"97.25");
            var directNoopAck = Applied(directNoop);
            Check(directNoopAck.Receipt!.Changes.All(c=>c.Before.Equals(c.After)),
                "Ordinary same-value Materials input changed its native price or formula.");
            var directUndo = directWrite.CreateInverse(session,directAck,Guid.NewGuid());
            var directUndoAck = Applied(directUndo);
            void CheckDirectRestored()
            {
                var restored = SqlScopedNumericCell.From(Read(directMaterialsId,directMaterialsField));
                Check(restored.Value.Equals(shownPrice.Value) && restored.FormulaEvidence.Equals(shownPrice.FormulaEvidence),
                    "Ordinary Materials inverse lost the original native price or formula.");
            }
            CheckDirectRestored();
            var directRedo = directUndo.CreateInverse(session,directUndoAck,Guid.NewGuid());
            var directRedoAck = Applied(directRedo);
            Value(directMaterialsId,directMaterialsField,97.25d);
            Applied(directRedo.CreateInverse(session,directRedoAck,Guid.NewGuid()));
            CheckDirectRestored();
        }
        Pass("s1_schema32_direct_material_prices_exact_noop_conflict_own_undo_redo");

        // Summary planning values are native scalars, including NULL, and
        // use the same normalized full selector rather than a partial ID list.
        var summaryPlanning = logicalGroupRows.Select(position => SqlScopedNumericCell.From(
            Read(position,SqlPositionNumericField.WorkCost))).ToArray();
        var summarySelector = SqlCostGroupOriginal.FromOwnedSummary(summaryPlanning,SqlCostGroupMode.Same,
            name:tag+" Ё",unit:"шт");
        Check(!summarySelector.RequiresUnsigned,"Work cost group lost signed permission.");
        Check(summarySelector.Evidence.Equals(SqlCostGroupOriginal.FromOwnedSummary(summaryPlanning,
            SqlCostGroupMode.Same,name:tag+" Ё",unit:"шт",fullGroupIds:logicalGroupRows.Reverse()).Evidence),
            "Complete Summary group changed its existing evidence encoding.");
        Refuse<SqlWriteDependencyException>(()=>SqlCostGroupOriginal.FromOwnedSummary(summaryPlanning,
            SqlCostGroupMode.Same,name:tag+" Ё",unit:"шт",fullGroupIds:logicalGroupRows.Append(logicalGroupRows[0])));
        Refuse<SqlWriteDependencyException>(()=>SqlCostGroupOriginal.FromOwnedSummary(summaryPlanning,
            SqlCostGroupMode.Same,name:tag+" Е",unit:"шт"));
        Refuse<SqlWriteDependencyException>(()=>SqlCostGroupOriginal.FromOwnedSummary(summaryPlanning,
            SqlCostGroupMode.Supplier,supplier:"Not a plain row supplier"));
        SqlPurchasePriceKeyCommand MakeSummaryPlanning()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            nonce,summaryPlanning,Guid.NewGuid(),session,logicalGroupRows.ToDictionary(position=>position,_=>"-45.25"),
            Guid.NewGuid(),summarySelector,requireInEstimate:true);
        var summaryPlanningCommand=MakeSummaryPlanning();
        var summaryPlanningAck=Applied(summaryPlanningCommand);
        foreach(var position in logicalGroupRows) Value(position,SqlPositionNumericField.WorkCost,-45.25);
        var planningUndo=summaryPlanningCommand.CreateInverse(session,summaryPlanningAck,Guid.NewGuid());
        SetIdentity(kpIds[2],tag+" Ё","шт");
        Check(Execute(planningUndo).State==SqlWriteExecutionState.Rejected,
            "Summary planning inverse accepted an undisplayed entering member.");
        foreach(var position in logicalGroupRows) Value(position,SqlPositionNumericField.WorkCost,-45.25);
        SetIdentity(kpIds[2],tag+" Е","шт");
        Applied(summaryPlanningCommand.CreateInverse(session,summaryPlanningAck,Guid.NewGuid()));
        Check(logicalGroupRows.Select(position=>Read(position,SqlPositionNumericField.WorkCost).Price)
            .SequenceEqual(summaryPlanning.Select(cell=>cell.Value)),"Summary planning inverse lost a native original.");
        // A filtered Summary row describes only the visible subset. Freeze
        // the complete membership but neither update nor undo hidden targets.
        var filteredOriginal=summaryPlanning[0];
        var hiddenOriginal=summaryPlanning[1];
        var fullIds=logicalGroupRows;
        Refuse<SqlWriteDependencyException>(()=>SqlCostGroupOriginal.FromOwnedSummary([filteredOriginal],
            SqlCostGroupMode.Same,name:tag+" Ё",unit:"шт",fullGroupIds:[hiddenOriginal.PositionId]));
        var filteredProof=SqlCostGroupOriginal.FromOwnedSummary([filteredOriginal],SqlCostGroupMode.Same,
            name:tag+" Ё",unit:"шт",fullGroupIds:fullIds);
        Check(filteredProof.PositionIds.SequenceEqual([filteredOriginal.PositionId]),"Filtered Summary widened write targets.");
        var filteredAmount=filteredOriginal.Value.Equals(SqlWriteValue.From(-62.75d)) ? -63.75d : -62.75d;
        SqlPurchasePriceKeyCommand MakeFiltered()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            nonce,[filteredOriginal],Guid.NewGuid(),session,
            new Dictionary<long,string>{{filteredOriginal.PositionId,filteredAmount.ToString(System.Globalization.CultureInfo.InvariantCulture)}},
            Guid.NewGuid(),filteredProof,requireInEstimate:true);
        var filteredStale=MakeFiltered();
        SetIdentity(kpIds[2],tag+" Ё","шт");
        Check(Execute(filteredStale).State==SqlWriteExecutionState.Rejected,
            "Filtered Summary accepted an entering group member.");
        SetIdentity(kpIds[2],tag+" Е","шт");
        var filteredCommand=MakeFiltered();
        var filteredAck=Applied(filteredCommand);
        Value(filteredOriginal.PositionId,SqlPositionNumericField.WorkCost,filteredAmount);
        Check(Read(hiddenOriginal.PositionId,SqlPositionNumericField.WorkCost).Price.Equals(hiddenOriginal.Value),
            "Filtered Summary changed a hidden target.");
        var hiddenAmount=hiddenOriginal.Value.Equals(SqlWriteValue.From(93.5d)) ? 94.5d : 93.5d;
        var hiddenPeer=Make(Read(hiddenOriginal.PositionId,SqlPositionNumericField.WorkCost),
            hiddenAmount.ToString(System.Globalization.CultureInfo.InvariantCulture),peer);
        var hiddenAck=Applied(hiddenPeer);
        Applied(filteredCommand.CreateInverse(session,filteredAck,Guid.NewGuid()));
        Check(Read(filteredOriginal.PositionId,SqlPositionNumericField.WorkCost).Price.Equals(filteredOriginal.Value),
            "Filtered Summary inverse lost original.");
        Value(hiddenOriginal.PositionId,SqlPositionNumericField.WorkCost,hiddenAmount);
        Applied(hiddenPeer.CreateInverse(peer,hiddenAck,Guid.NewGuid()));
        // Customer-price Summary edits share the exact same-group selector.
        // Unlike Materials, this is the filtered mounted Summary route.
        var sameSaleVisible=filteredOriginal.PositionId;
        var sameSaleHidden=hiddenOriginal.PositionId;
        var sameSaleOriginal=SqlScopedNumericCell.From(Read(sameSaleVisible,SqlPositionNumericField.SalePrice));
        var sameSaleHiddenPrice=Read(sameSaleHidden,SqlPositionNumericField.SalePrice).Price;
        SqlPurchasePriceKeyCommand MakeSameSale(SqlScopedNumericCell original,string input)=>
            SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce,[original],Guid.NewGuid(),session,
                new Dictionary<long,string>{{original.PositionId,input}},Guid.NewGuid(),
                SqlCostGroupOriginal.FromOwnedSummary([original],SqlCostGroupMode.Same,name:tag+" Ё",unit:"шт",fullGroupIds:fullIds),
                requireInEstimate:true);
        var staleSameSale=MakeSameSale(sameSaleOriginal,"53.25");
        // Unlike the older raw setup helper, use the admitted ordinary name
        // command to change the hidden group membership, and its own inverse.
        var hiddenName=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,sameSaleHidden)],field:"name").Single();
        var hiddenRename=SqlSchema32NoteCommand.Create(nonce,hiddenName,Guid.NewGuid(),peer,tag+" Е");
        var hiddenRenamed=SqlWriteExecutor.Execute(cs,hiddenRename.Intent,hiddenRename);
        Check(SqlWriteReceipt.IsConfirmed(peer,hiddenRename.Intent,hiddenRenamed),"Summary sale fixture peer rename failed.");
        try { Check(Execute(staleSameSale).State==SqlWriteExecutionState.Rejected,"Summary sale accepted a hidden member leaving."); }
        finally
        {
            var restoreName=hiddenRename.CreateInverse(peer,hiddenRenamed,Guid.NewGuid());
            Check(SqlWriteReceipt.IsConfirmed(peer,restoreName.Intent,SqlWriteExecutor.Execute(cs,restoreName.Intent,restoreName)),
                "Summary sale fixture did not restore the hidden member's exact name.");
        }
        var sameSale=MakeSameSale(sameSaleOriginal,"53.25");
        var sameSaleAck=Applied(sameSale);
        Check(sameSale.RequiresOwnedSummarySaleJournalProof && sameSale.PositionIds.SequenceEqual([sameSaleVisible]) &&
            sameSaleAck.Receipt!.Changes.All(c=>c.Target.Id==sameSaleVisible),"Summary sale receipt includes a hidden target.");
        Value(sameSaleVisible,SqlPositionNumericField.SalePrice,53.25d);
        Check(Read(sameSaleHidden,SqlPositionNumericField.SalePrice).Price.Equals(sameSaleHiddenPrice),"Summary sale overwrote a hidden price.");
        var saleNoOp=MakeSameSale(SqlScopedNumericCell.From(Read(sameSaleVisible,SqlPositionNumericField.SalePrice)),"53.25");
        Check(saleNoOp.RequiresOwnedSummarySaleJournalProof &&
            Applied(saleNoOp).Receipt!.Changes.All(c=>c.Before.Equals(c.After)),"Summary sale no-op lost terminal evidence.");
        var sameSalePeerQty=Make(Read(sameSaleVisible,SqlPositionNumericField.Quantity),"8.625",peer);
        var sameSalePeerQtyAck=Applied(sameSalePeerQty);
        var sameSalePeerHidden=Make(Read(sameSaleHidden,SqlPositionNumericField.SalePrice),"71.25",peer);
        var sameSalePeerHiddenAck=Applied(sameSalePeerHidden);
        try
        {
            var ownSaleInverse=sameSale.CreateInverse(session,sameSaleAck,Guid.NewGuid());
            var ownUnchangedMembersAck=Applied(ownSaleInverse);
            var priceAfterOwnInverse=SqlScopedNumericCell.From(Read(sameSaleVisible,SqlPositionNumericField.SalePrice));
            Check(ownSaleInverse.RequiresOwnedSummarySaleJournalProof && priceAfterOwnInverse.Value.Equals(sameSaleOriginal.Value) &&
                priceAfterOwnInverse.FormulaEvidence.Equals(sameSaleOriginal.FormulaEvidence),"Summary sale Undo lost the native original or formula.");
            Value(sameSaleVisible,SqlPositionNumericField.Quantity,8.625d);
            Value(sameSaleHidden,SqlPositionNumericField.SalePrice,71.25d);
            var ownSaleRedo=ownSaleInverse.CreateInverse(session,ownUnchangedMembersAck,Guid.NewGuid());
            var ownSaleRedone=Applied(ownSaleRedo);
            Value(sameSaleVisible,SqlPositionNumericField.SalePrice,53.25d);
            Applied(ownSaleRedo.CreateInverse(session,ownSaleRedone,Guid.NewGuid()));
        }
        finally
        {
            Applied(sameSalePeerHidden.CreateInverse(peer,sameSalePeerHiddenAck,Guid.NewGuid()));
            Applied(sameSalePeerQty.CreateInverse(peer,sameSalePeerQtyAck,Guid.NewGuid()));
        }
        var singleton=SqlScopedNumericCell.From(Read(kpIds[2],SqlPositionNumericField.Quantity));
        var singletonSelector=SqlCostGroupOriginal.FromOwnedSummary([singleton],SqlCostGroupMode.Same,name:tag+" Е",unit:"шт");
        SqlPurchasePriceKeyCommand MakeSingleton()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            nonce,[singleton],Guid.NewGuid(),session,new Dictionary<long,string>{{singleton.PositionId,"123.456"}},
            Guid.NewGuid(),singletonSelector,requireInEstimate:true);
        var staleSingleton=MakeSingleton();
        SetIdentity(kpIds[0],tag+" Е","шт");
        Check(Execute(staleSingleton).State==SqlWriteExecutionState.Rejected,
            "Singleton Summary selector silently expanded.");
        SetIdentity(kpIds[0],tag+" Ё","шт");
        var singletonCommand=MakeSingleton();
        var singletonAck=Applied(singletonCommand);
        Value(singleton.PositionId,SqlPositionNumericField.Quantity,123.456);
        Applied(singletonCommand.CreateInverse(session,singletonAck,Guid.NewGuid()));
        var singletonAfter=Read(singleton.PositionId,SqlPositionNumericField.Quantity);
        Check(singletonAfter.Price.Equals(singleton.Value) && singletonAfter.FormulaEvidence.Equals(singleton.FormulaEvidence),
            "Singleton Summary inverse lost native quantity/formula.");
        Pass("s1_schema32_summary_group_planning_and_singleton_exact_membership");
        // Markup owns work_sell, but the displayed work_cost remains an exact
        // read-only dependency, including SQL NULL and every member's identity.
        var markupSeeds=logicalGroupRows.Select((position,index)=>Make(
            Read(position,SqlPositionNumericField.WorkCost),index==0 ? "2.625" : "")).ToArray();
        var markupSeedAcks=markupSeeds.Select(Applied).ToArray();
        var markupPairs=logicalGroupRows.Select(position=>(
            Sell:SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.WorkSell)),
            Cost:SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.WorkCost)))).ToArray();
        var markupSelector=SqlCostGroupOriginal.FromOwnedSummary(markupPairs.Select(pair=>pair.Sell).ToArray(),
            SqlCostGroupMode.Same,name:tag+" Ё",unit:"шт");
        SqlPurchasePriceKeyCommand MakeSummaryMarkup()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(
            nonce,markupPairs,Guid.NewGuid(),session,20m,Guid.NewGuid(),markupSelector);
        Refuse<ArgumentException>(()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(nonce,
            [(markupPairs[0].Sell,markupPairs[1].Cost)],Guid.NewGuid(),session,20m,Guid.NewGuid()));
        var markupStale=MakeSummaryMarkup();
        var peerMarkupCost=Make(Read(logicalGroupRows[0],SqlPositionNumericField.WorkCost),"101",peer);
        var peerMarkupAck=Applied(peerMarkupCost);
        Check(Execute(markupStale).State==SqlWriteExecutionState.Rejected,
            "Markup accepted a changed source cost.");
        Check(logicalGroupRows.Select(position=>Read(position,SqlPositionNumericField.WorkSell).Price)
            .SequenceEqual(markupPairs.Select(pair=>pair.Sell.Value)),"Rejected markup changed a target.");
        Applied(peerMarkupCost.CreateInverse(peer,peerMarkupAck,Guid.NewGuid()));
        // Fault after business/audit DML must not silently change a source.
        // Force a real sell update even if the fixture already has 5.25.
        var markupFault=SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(nonce,markupPairs,Guid.NewGuid(),
            session,markupPairs[0].Sell.Value.Equals(SqlWriteValue.From(5.25d)) ? 300m : 100m,Guid.NewGuid(),markupSelector);
        RejectPostTrigger(markupFault.Intent,markupFault,"""
            CREATE TRIGGER dbo.s1_fixture_markup_after_audit ON dbo.change_log AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE p SET work_cost=999 FROM dbo.positions p JOIN inserted i ON i.entity_id=p.id
                WHERE i.entity=N'position' AND p.work_cost=2.625;
            END;
            """,ex=>ex is InvalidDataException && ex.Message=="Physical numeric evidence mismatch.");
        Check(logicalGroupRows.Select(position=>Read(position,SqlPositionNumericField.WorkCost).Price)
            .SequenceEqual(markupPairs.Select(pair=>pair.Cost.Value)) &&
            logicalGroupRows.Select(position=>Read(position,SqlPositionNumericField.WorkSell).Price)
                .SequenceEqual(markupPairs.Select(pair=>pair.Sell.Value)), "Faulted markup was not rolled back.");
        // A non-target entering the full group after audit must roll back the
        // same atomic markup, even though all targeted price/identity evidence matches.
        var outside = kpIds[2];
        var outsideBefore = Read(outside, SqlPositionNumericField.WorkSell);
        RejectPostTrigger(markupFault.Intent, markupFault, $"""
            CREATE TRIGGER dbo.s1_fixture_markup_membership_after_audit ON dbo.change_log AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE p SET name=(SELECT name FROM dbo.positions WHERE id={logicalGroupRows[0]})
                FROM dbo.positions p WHERE p.id={outside}
                AND EXISTS(SELECT 1 FROM inserted WHERE entity=N'position' AND entity_id={logicalGroupRows[0]});
            END;
            """, ex => ex is SqlWriteDependencyException && ex.Message=="Displayed cost group membership changed.");
        var outsideAfter = Read(outside, SqlPositionNumericField.WorkSell);
        Check(outsideAfter.Identity.Name.Equals(outsideBefore.Identity.Name) && outsideAfter.Price.Equals(outsideBefore.Price) &&
            logicalGroupRows.Select(position=>Read(position,SqlPositionNumericField.WorkSell).Price)
                .SequenceEqual(markupPairs.Select(pair=>pair.Sell.Value)), "Markup membership fault did not roll back.");
        // Both exact binary midpoints exercise Python ties-to-even (SQL ROUND differs).
        // Choose a non-no-op result so the exact inverse is always available.
        var markupPercent=markupPairs[0].Sell.Value.Equals(SqlWriteValue.From(2.62d)) ? 200m : 0m;
        var roundedMarkup=markupPercent==0m ? 2.62d : 7.88d;
        var summaryMarkup=SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(nonce,markupPairs,Guid.NewGuid(),
            session,markupPercent,Guid.NewGuid(),markupSelector);
        var summaryMarkupAck=Applied(summaryMarkup);
        IReadOnlyDictionary<(long Id,string Field),SqlScopedNumericCell> MarkupReadback() =>
            logicalGroupRows.SelectMany(position => new[] { SqlPositionNumericField.WorkSell, SqlPositionNumericField.WorkCost }
                .Select(field => SqlScopedNumericCell.From(Read(position,field))))
                .ToDictionary(cell => (cell.PositionId,SqlPositionNumericPolicy.Column(cell.Field)));
        Check(summaryMarkup.MatchesOwnedReadback(summaryMarkupAck.Receipt!,MarkupReadback()),
            "Summary markup native readback rejected its own exact values.");
        Value(logicalGroupRows[0],SqlPositionNumericField.WorkSell,roundedMarkup);
        Check(Read(logicalGroupRows[1],SqlPositionNumericField.WorkSell).Price.Equals(markupPairs[1].Sell.Value),
            "Markup modified a NULL-cost target.");
        var summaryMarkupUndo=summaryMarkup.CreateInverse(session,summaryMarkupAck,Guid.NewGuid());
        var nextMarkupPeer=Make(Read(logicalGroupRows[0],SqlPositionNumericField.WorkCost),"102",peer);
        var nextMarkupPeerAck=Applied(nextMarkupPeer);
        Check(!summaryMarkup.MatchesOwnedReadback(summaryMarkupAck.Receipt!,MarkupReadback()),
            "Summary markup readback accepted a changed source cost.");
        Check(Execute(summaryMarkupUndo).State==SqlWriteExecutionState.Rejected,"Markup inverse ignored changed cost.");
        Applied(nextMarkupPeer.CreateInverse(peer,nextMarkupPeerAck,Guid.NewGuid()));
        Check(summaryMarkup.MatchesOwnedReadback(summaryMarkupAck.Receipt!,MarkupReadback()),
            "Summary markup native readback rejected restored source cost.");
        SetIdentity(logicalGroupRows[0],tag+" renamed","шт");
        Check(!summaryMarkup.MatchesOwnedReadback(summaryMarkupAck.Receipt!,MarkupReadback()),
            "Summary markup readback accepted a renamed native owner.");
        SetIdentity(logicalGroupRows[0],tag+" Ё","шт");
        var roundedUndo=summaryMarkup.CreateInverse(session,summaryMarkupAck,Guid.NewGuid());
        var roundedUndoAck=Applied(roundedUndo);
        Check(logicalGroupRows.Select(position=>Read(position,SqlPositionNumericField.WorkSell).Price)
            .SequenceEqual(markupPairs.Select(pair=>pair.Sell.Value)), "Markup inverse lost native sell values.");
        var roundedRedo=roundedUndo.CreateInverse(session,roundedUndoAck,Guid.NewGuid());
        var roundedRedoAck=Applied(roundedRedo);
        Value(logicalGroupRows[0],SqlPositionNumericField.WorkSell,roundedMarkup);
        Check(Read(logicalGroupRows[1],SqlPositionNumericField.WorkSell).Price.Equals(markupPairs[1].Sell.Value),
            "Markup redo modified a NULL-cost target.");
        Applied(roundedRedo.CreateInverse(session,roundedRedoAck,Guid.NewGuid()));
        Check(logicalGroupRows.Select(position=>Read(position,SqlPositionNumericField.WorkSell).Price)
            .SequenceEqual(markupPairs.Select(pair=>pair.Sell.Value)), "Markup redo cleanup lost native sell values.");
        for(var i=0;i<markupSeeds.Length;i++)
            if(markupSeedAcks[i].Receipt!.Changes.Any(change=>!change.Before.Equals(change.After)))
                Applied(markupSeeds[i].CreateInverse(session,markupSeedAcks[i],Guid.NewGuid()));
        Pass("s1_schema32_summary_markup_exact_cost_dependency_and_post_trigger_rollback");
        // A union includes singleton groups; the full all-row selector cannot
        // be treated as an explicit subset, even when every supplied row is valid.
        var markupSelection=kpIds.Select(position=>SqlScopedNumericCell.From(
            Read(position,SqlPositionNumericField.WorkSell))).ToArray();
        var selectionKeys=new[]{(tag+" Ё","шт"),(tag+" Е","шт")};
        var selectionProof=SqlCostGroupOriginal.FromOwnedSummarySameSelection(markupSelection,selectionKeys);
        Check(selectionProof.Evidence.Equals(SqlCostGroupOriginal.FromOwnedSummarySameSelection(
            markupSelection,selectionKeys.Reverse()).Evidence),"Summary group selector order changed evidence.");
        Refuse<SqlWriteDependencyException>(()=>SqlCostGroupOriginal.FromOwnedSummarySameSelection(markupSelection,
            [(tag+" Ё","шт")]));
        var filteredSelection=new[]{markupSelection[0],markupSelection[2]};
        var filteredUnion=SqlCostGroupOriginal.FromOwnedSummarySameSelection(filteredSelection,selectionKeys,fullGroupIds:kpIds);
        Check(filteredUnion.PositionIds.SequenceEqual(filteredSelection.Select(cell=>cell.PositionId).Order()),
            "Filtered Summary multi-group selector widened target set.");
        Check(filteredUnion.Evidence.Equals(SqlCostGroupOriginal.FromOwnedSummarySameSelection(
            filteredSelection.Reverse().ToArray(),selectionKeys.Reverse(),fullGroupIds:kpIds.Reverse()).Evidence),
            "Filtered Summary multi-group evidence is not canonical.");
        using (var membershipConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using (var membershipTx=membershipConn.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(membershipConn,membershipTx,nonce);
            Check(filteredUnion.RequireCurrent(membershipConn,membershipTx)==epoch,
                "Filtered Summary multi-group membership proof rejected its own snapshot.");
            membershipTx.Rollback();
        }
        var incompleteAll=SqlCostGroupOriginal.FromOwnedSummary(markupSelection,SqlCostGroupMode.SummaryAll);
        var allPairs=markupSelection.Select(cell=>(cell,SqlScopedNumericCell.From(
            Read(cell.PositionId,SqlPositionNumericField.WorkCost)))).ToArray();
        var partialAllCommand=SqlPurchasePriceKeyCommand.CreateOwnedLogicalMarkup(nonce,allPairs,Guid.NewGuid(),
            session,20m,Guid.NewGuid(),incompleteAll);
        Check(Execute(partialAllCommand).State==SqlWriteExecutionState.Rejected,
            "All-row Summary selector accepted an incomplete displayed set.");
        Pass("s1_schema32_summary_markup_multiple_full_groups_and_incomplete_all_rejected");
        var materialNotes = SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            logicalGroupRows.Select(position=>((long)contract,position)),field:"cost_note").ToArray();
        var noteGroup = SqlCostGroupOriginal.FromOwnedMaterialNotes(materialNotes,tag+" Ё","шт");
        SqlSchema32NoteCommand MakeMaterialNotes(string input) => SqlSchema32NoteCommand.CreateGroup(
            nonce,materialNotes,Guid.NewGuid(),session,logicalGroupRows.ToDictionary(position=>position,_=>input),
            Guid.NewGuid(),noteGroup);
        SqlWriteExecutionResult ExecuteNote(SqlSchema32NoteCommand command) => SqlWriteExecutor.Execute(cs,command.Intent,command);
        var noteCommand=MakeMaterialNotes("Группа материалов");
        var noteAck=ExecuteNote(noteCommand);
        Check(SqlWriteReceipt.IsConfirmed(session,noteCommand.Intent,noteAck),"Material note group did not commit.");
        // Clear the visible material note group through the same writer.
        // Confirm exact empty native text without losing the previous values
        // or turning the clear into a new unrelated history operation.
        var clearOriginals=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            logicalGroupRows.Select(position=>((long)contract,position)),field:"cost_note").ToArray();
        var clearNotes=SqlSchema32NoteCommand.CreateGroup(nonce,clearOriginals,Guid.NewGuid(),session,
            logicalGroupRows.ToDictionary(position=>position,_=>""),Guid.NewGuid(),
            SqlCostGroupOriginal.FromOwnedMaterialNotes(clearOriginals,tag+" Ё","шт"));
        var clearedNotes=ExecuteNote(clearNotes);
        Check(SqlWriteReceipt.IsConfirmed(session,clearNotes.Intent,clearedNotes) &&
            clearedNotes.Receipt!.Changes.All(change=>Equals(change.After.Value,"")),
            "Material note group clear did not preserve the exact empty text.");
        var undoClearNotes=clearNotes.CreateInverse(session,clearedNotes,Guid.NewGuid());
        var undoneClear=ExecuteNote(undoClearNotes);
        Check(SqlWriteReceipt.IsConfirmed(session,undoClearNotes.Intent,undoneClear) &&
            undoneClear.Receipt!.Changes.All(change=>Equals(change.After.Value,"Группа материалов")),
            "Material note group clear inverse lost the confirmed text.");
        var redoClearNotes=undoClearNotes.CreateInverse(session,undoneClear,Guid.NewGuid());
        var redoneClear=ExecuteNote(redoClearNotes);
        Check(SqlWriteReceipt.IsConfirmed(session,redoClearNotes.Intent,redoneClear) &&
            redoneClear.Receipt!.Changes.All(change=>Equals(change.After.Value,"")),
            "Material note group clear redo lost the exact empty value.");
        var restoreClearNotes=redoClearNotes.CreateInverse(session,redoneClear,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,restoreClearNotes.Intent,ExecuteNote(restoreClearNotes)),
            "Could not restore note state for the membership regression.");
        var noteInverse=noteCommand.CreateInverse(session,noteAck,Guid.NewGuid());
        SetIdentity(kpIds[2],tag+" Ё","шт");
        Check(ExecuteNote(noteInverse).State==SqlWriteExecutionState.Rejected,
            "Material note group inverse ignored an entering member.");
        SetIdentity(kpIds[2],tag+" Е","шт");
        var noteRestore=noteCommand.CreateInverse(session,noteAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,noteRestore.Intent,ExecuteNote(noteRestore)) &&
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,logicalGroupRows.Select(position=>((long)contract,position)),field:"cost_note")
                .Select(o=>o.OriginalNote).SequenceEqual(materialNotes.Select(o=>o.OriginalNote)),
            "Material note group inverse lost exact original text or NULL.");
        var staleMaterialNotes=MakeMaterialNotes("Не должно сохраниться");
        SetIdentity(kpIds[2],tag+" Ё","шт");
        Check(ExecuteNote(staleMaterialNotes).State==SqlWriteExecutionState.Rejected &&
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,logicalGroupRows.Select(position=>((long)contract,position)),field:"cost_note")
                .Select(o=>o.OriginalNote).SequenceEqual(materialNotes.Select(o=>o.OriginalNote)),
            "Stale material note group changed a member.");
        var secondIdentity=Read(logicalId,SqlPositionNumericField.PurchasePrice).Identity;
        var explicitIdentity=Read(id,SqlPositionNumericField.PurchasePrice).Identity;
        SetIdentity(kpIds[2],tag+" В","шт");
        SetIdentity(logicalId,tag+" В","шт");
        SetIdentity(id,tag+" explicit","шт");
        var selectedGroups=new[]{(tag+" Ё","шт"),(tag+" В","шт")};
        var selectedIds=kpIds.Append(logicalId).Order().ToArray();
        var selectedOriginals=selectedIds.Select(position=>SqlScopedNumericCell.From(
            Read(position,SqlPositionNumericField.PurchasePrice))).ToArray();
        var selectedProof=SqlCostGroupOriginal.FromOwnedMaterials(selectedOriginals,selectedGroups);
        Check(selectedProof.Evidence.Equals(SqlCostGroupOriginal.FromOwnedMaterials(selectedOriginals,selectedGroups.Reverse()).Evidence),
            "Group selection ordering changed canonical proof.");
        SqlPurchasePriceKeyCommand MakeSelection()=>SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(
            nonce,selectedOriginals,Guid.NewGuid(),session,selectedIds.ToDictionary(position=>position,_=>"137"),
            Guid.NewGuid(),selectedProof,requireInEstimate:true);
        var selectedCommand=MakeSelection();
        var selectedAck=Applied(selectedCommand);
        foreach(var position in selectedIds) Value(position,SqlPositionNumericField.PurchasePrice,137d);
        var selectedUndo=selectedCommand.CreateInverse(session,selectedAck,Guid.NewGuid());
        SetIdentity(id,tag+" В","шт");
        Check(Execute(selectedUndo).State==SqlWriteExecutionState.Rejected,
            "Multi-group inverse accepted a new member of the second group.");
        foreach(var position in selectedIds) Value(position,SqlPositionNumericField.PurchasePrice,137d);
        SetIdentity(id,tag+" explicit","шт");
        Applied(selectedCommand.CreateInverse(session,selectedAck,Guid.NewGuid()));
        var staleSelection=MakeSelection();
        SetIdentity(id,tag+" Ё","шт");
        Check(Execute(staleSelection).State==SqlWriteExecutionState.Rejected,
            "Multi-group write accepted a new member of the first group.");
        Check(selectedIds.Select(position=>SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.PurchasePrice)))
            .Zip(selectedOriginals).All(pair=>pair.First.Value.Equals(pair.Second.Value) &&
                pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)),
            "Rejected multi-group write changed an original.");
        SetIdentity(id,tag+" explicit","шт");

        // Both keys and the union of IDs are unchanged when members swap
        // groups. The exact native per-target identities must still refuse it.
        SetIdentity(kpIds[0],tag+" В","шт");
        SetIdentity(kpIds[2],tag+" Ё","шт");
        Check(Execute(MakeSelection()).State==SqlWriteExecutionState.Rejected,
            "Multi-group write accepted members exchanged between selected groups.");
        Check(selectedIds.Select(position=>SqlScopedNumericCell.From(Read(position,SqlPositionNumericField.PurchasePrice)))
            .Zip(selectedOriginals).All(pair=>pair.First.Value.Equals(pair.Second.Value) &&
                pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)),
            "Same-union membership change caused a partial numeric write.");
        SetIdentity(kpIds[0],tag+" Ё","шт");
        SetIdentity(kpIds[2],tag+" В","шт");

        var mixedIds=selectedIds.Append(id).Order().ToArray();
        var mixedNotes=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            mixedIds.Select(position=>((long)contract,position)),field:"cost_note").ToArray();
        var mixedProof=SqlCostGroupOriginal.FromOwnedMaterialNotes(mixedNotes,selectedGroups);
        var mixedCommand=SqlSchema32NoteCommand.CreateGroup(nonce,mixedNotes,Guid.NewGuid(),session,
            mixedIds.ToDictionary(position=>position,_=>"Несколько групп"),Guid.NewGuid(),mixedProof);
        // The extra explicit target is already in the selected ID set,
        // but is not part of either frozen group. It must not join one silently.
        var staleMixedCommand=SqlSchema32NoteCommand.CreateGroup(nonce,mixedNotes,Guid.NewGuid(),session,
            mixedIds.ToDictionary(position=>position,_=>"Не должно сохраниться"),Guid.NewGuid(),mixedProof);
        SetIdentity(id,tag+" В","шт");
        Check(ExecuteNote(staleMixedCommand).State==SqlWriteExecutionState.Rejected &&
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,mixedIds.Select(position=>((long)contract,position)),field:"cost_note")
                .Select(o=>o.OriginalNote).SequenceEqual(mixedNotes.Select(o=>o.OriginalNote)),
            "An explicit selected row entering a group caused a partial note write.");
        SetIdentity(id,tag+" explicit","шт");
        var mixedAck=ExecuteNote(mixedCommand);
        Check(SqlWriteReceipt.IsConfirmed(session,mixedCommand.Intent,mixedAck),
            "Two groups and explicit row did not commit atomically.");
        var mixedInverse=mixedCommand.CreateInverse(session,mixedAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,mixedInverse.Intent,ExecuteNote(mixedInverse)) &&
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,mixedIds.Select(position=>((long)contract,position)),field:"cost_note")
                .Select(o=>o.OriginalNote).SequenceEqual(mixedNotes.Select(o=>o.OriginalNote)),
            "Mixed material selection inverse lost text or NULL.");
        var kpColorKeys=new[]{GmcSmeta.Core.Domain.EstimateGroups.Key(tag+" Ё","шт"),
            GmcSmeta.Core.Domain.EstimateGroups.Key(tag+" В","шт")};
        SqlNoteWriteBaseline[] KpColors()=>SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            selectedIds.Select(position=>((long)contract,position)),field:"cost_color").ToArray();
        var kpColors=KpColors();
        SqlSchema32NoteCommand MakeKpColors(SqlNoteWriteBaseline[] before,string value)
        {
            var proof=SqlCostGroupOriginal.FromOwnedEstimateColors(before,kpColorKeys,[]);
            return SqlSchema32NoteCommand.CreateGroup(nonce,before,Guid.NewGuid(),session,
                selectedIds.ToDictionary(position=>position,_=>value),Guid.NewGuid(),proof,requireUnsignedColor:true);
        }
        var paintKp=MakeKpColors(kpColors,"#E8F0FE");
        Check(paintKp.Intent.Expectations.Any(e=>e.Target.Entity==SqlWriteEntity.Contract &&
            e.Target.Field=="locked" && Equals(e.Expected.Value,false)),
            "KP color omitted unsigned state dependency.");
        SetIdentity(id,tag+" В","шт");
        Check(ExecuteNote(paintKp).State==SqlWriteExecutionState.Rejected &&
            KpColors().Select(o=>o.OriginalNote).SequenceEqual(kpColors.Select(o=>o.OriginalNote)),
            "KP color admitted an entering group member or changed part of the selection.");
        SetIdentity(id,tag+" explicit","шт");
        var freshPaintKp=MakeKpColors(kpColors,"#E8F0FE");
        var paintKpAck=ExecuteNote(freshPaintKp);
        Check(SqlWriteReceipt.IsConfirmed(session,freshPaintKp.Intent,paintKpAck) &&
            KpColors().All(o=>Equals(o.OriginalNote.Value,"#E8F0FE")), "KP group color failed.");
        var clearKp=MakeKpColors(KpColors(),"");
        var clearKpAck=ExecuteNote(clearKp);
        Check(SqlWriteReceipt.IsConfirmed(session,clearKp.Intent,clearKpAck) &&
            KpColors().All(o=>Equals(o.OriginalNote.Value,"")), "KP group color removal failed.");
        var undoKpClear=clearKp.CreateInverse(session,clearKpAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoKpClear.Intent,ExecuteNote(undoKpClear)),
            "KP group color removal Undo failed.");
        var undoKpPaint=freshPaintKp.CreateInverse(session,paintKpAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,undoKpPaint.Intent,ExecuteNote(undoKpPaint)) &&
            KpColors().Select(o=>o.OriginalNote).SequenceEqual(kpColors.Select(o=>o.OriginalNote)),
            "KP group color inverse lost native originals.");
        var signedColor=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(signedContract,signedRow)],field:"cost_color")[0];
        var deniedSignedColor=SqlSchema32NoteCommand.Create(nonce,signedColor,Guid.NewGuid(),session,
            "#ABCDEF",requireUnsignedColor:true);
        Check(ExecuteNote(deniedSignedColor).State==SqlWriteExecutionState.Rejected &&
            SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[(signedContract,signedRow)],field:"cost_color")[0]
                .OriginalNote.Equals(signedColor.OriginalNote), "Signed KP color changed a locked document.");
        Pass("s1_schema32_kp_color_group_clear_inverse_and_signed_guard");
        SetIdentity(logicalId,secondIdentity.Name.Value,secondIdentity.Unit.Value);
        SetIdentity(id,explicitIdentity.Name.Value,explicitIdentity.Unit.Value);
        for(var i=0;i<kpIds.Length;i++) SetIdentity(kpIds[i],names[i].Name.Value,names[i].Unit.Value);
        Pass("s1_schema32_material_same_group_normalization_atomic_history_and_membership");
        Pass("s1_schema32_material_multi_group_atomic_history_and_membership");


        Pass("s1_schema32_kp_group_selector_normalization_atomic_history_and_membership");

        // Separate signed plain KP: preserve exactly the existing two planning/
        // purchase exceptions, without admitting linked or unsigned-only fields.
        Applied(Make(Read(signedRow,SqlPositionNumericField.PurchasePrice,signedContract),"123"));
        Applied(Make(Read(signedRow,SqlPositionNumericField.WorkCost,signedContract),"45"));
        Value(signedRow,SqlPositionNumericField.PurchasePrice,123,document:signedContract);
        Value(signedRow,SqlPositionNumericField.WorkCost,45,document:signedContract);
        foreach (var field in new[]{SqlPositionNumericField.Quantity,SqlPositionNumericField.SalePrice,
            SqlPositionNumericField.WorkPrice,SqlPositionNumericField.WorkSell})
            Refuse<SqlWriteDependencyException>(()=>Read(signedRow,field,signedContract));
        var signedProjection=SqlPositionFeedBootstrap.CaptureOwnedSchema32Async(cs,nonce,signedContract,[signedRow],
            SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.WorkCost)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(signedProjection.Notes.Count==0 && signedProjection.NumericOriginals.Count==2,
            "Signed projection did not preserve the narrow allowed fields.");
        Refuse<SqlWriteDependencyException>(()=>SqlPositionFeedBootstrap.CaptureOwnedSchema32Async(cs,nonce,signedContract,[signedRow],
            SqlPositionFeedFields.All).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult());
        Pass("s1_schema32_numeric_signed_purchase_and_cost_exceptions_only");
        // Actual Materials signed display uses the shared eligibility and
        // narrow purchase projection. No unsigned text/retail originals.
        var signedMaterial = SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            var ids=SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,tx,nonce,
                [((long)signedContract,signedRow)],ct,allowSignedPurchase:true);
            Check(ids.SequenceEqual(new[]{signedRow}),"Signed material purchase eligibility changed.");
            var projection=SqlPositionFeedProjection.Read(conn,tx,signedContract,
                [(signedRow,SqlPositionFeedFields.PurchasePrice)],ct,schema32Fixture:true,includeCostNote:true);
            Check(projection.Notes.Count==0 && projection.AdditionalText.Count==2 &&
                projection.AdditionalText.All(o=>(o.Field is "cost_note" or "cost_color") && o.ProtocolEpoch==cursor.ProtocolEpoch) &&
                projection.Numbers.Single().ProtocolEpoch==cursor.ProtocolEpoch,
                "Signed material projection included unsigned fields or wrong epoch.");
            return (Number:SqlScopedNumericCell.From(projection.Numbers.Single()), Formatting:projection.AdditionalText);
        },default).GetAwaiter().GetResult();
        var signedMaterialEdit=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,signedMaterial.Number,
            Guid.NewGuid(),session,"124",requireInEstimate:true);
        var signedMaterialAck=Applied(signedMaterialEdit);
        Value(signedRow,SqlPositionNumericField.PurchasePrice,124,document:signedContract);
        var staleSignedPlan=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,signedMaterial.Number,
            Guid.NewGuid(),peer,"125",requireInEstimate:true);
        Check(Execute(staleSignedPlan).State==SqlWriteExecutionState.Rejected,
            "Stale displayed signed material plan overwrote the confirmed value.");
        var clearSignedPlan=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,
            signedMaterialEdit.AdvanceOwnedLogical(session,signedMaterialAck),
            Guid.NewGuid(),session,"",requireInEstimate:true);
        var clearSignedAck=Applied(clearSignedPlan);
        var clearedSignedPlan=Read(signedRow,SqlPositionNumericField.PurchasePrice,signedContract);
        Check(clearedSignedPlan.Price.Value is null && clearedSignedPlan.FormulaEvidence.Value is null,
            "Cleared signed material plan lost native NULL semantics.");
        Applied(clearSignedPlan.CreateInverse(session,clearSignedAck,Guid.NewGuid()));
        Value(signedRow,SqlPositionNumericField.PurchasePrice,124,document:signedContract);
        Applied(signedMaterialEdit.CreateInverse(session,signedMaterialAck,Guid.NewGuid()));
        Value(signedRow,SqlPositionNumericField.PurchasePrice,123,document:signedContract);
        foreach(var originalText in signedMaterial.Formatting)
        {
            var inputText=originalText.Field=="cost_note" ? "Внутренняя пометка подписанного КП" : "#FFDDB3";
            var textCommand=SqlSchema32NoteCommand.Create(nonce,originalText,Guid.NewGuid(),session,inputText);
            var textAck=ExecuteNote(textCommand);
            Check(SqlWriteReceipt.IsConfirmed(session,textCommand.Intent,textAck),"Signed material formatting failed.");
            var undoText=textCommand.CreateInverse(session,textAck,Guid.NewGuid());
            Check(SqlWriteReceipt.IsConfirmed(session,undoText.Intent,ExecuteNote(undoText)) &&
                SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)signedContract,signedRow)],field:originalText.Field)
                    .Single().OriginalNote.Equals(originalText.OriginalNote),"Signed material formatting inverse changed exact original.");
        }
        Refuse<SqlWriteDependencyException>(()=>SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            [((long)signedContract,signedRow)],field:"note"));
        Pass("s1_schema32_signed_material_purchase_and_formatting_projection_exact_inverse");

        var materialLeaf=SqlScopedNumericCell.From(Read(logicalGroupRows[0],SqlPositionNumericField.PurchasePrice));
        var staleMaterialLeaf=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,materialLeaf,
            Guid.NewGuid(),session,"191",requireInEstimate:true);
        void SetOutside(bool outside)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            using var update=new SqlCommand("UPDATE dbo.positions SET out_of_kp=@outside WHERE id=@id",conn,tx);
            update.Parameters.Add("@outside",SqlDbType.Bit).Value=outside;
            update.Parameters.Add("@id",SqlDbType.BigInt).Value=materialLeaf.PositionId;
            Check(update.ExecuteNonQuery()==1,"Missing material fixture member.");
            tx.Commit();
        }
        SetOutside(true);
        try
        {
            Check(Execute(staleMaterialLeaf).State==SqlWriteExecutionState.Rejected,
                "Material leaf write accepted a position moved outside KP.");
        }
        finally { SetOutside(false); }
        var restoredMaterialLeaf=SqlScopedNumericCell.From(Read(materialLeaf.PositionId,SqlPositionNumericField.PurchasePrice));
        Check(restoredMaterialLeaf.Value.Equals(materialLeaf.Value) &&
            restoredMaterialLeaf.FormulaEvidence.Equals(materialLeaf.FormulaEvidence),"Rejected material leaf changed its price.");
        Pass("s1_schema32_material_leaf_refuses_outside_kp_after_display");


        // Capture separate logical field originals before either edit. The
        // physical JSON lock serializes short patches, not all document writes.
        var quantity=Make(Read(id,SqlPositionNumericField.Quantity),"2*3");
        var sale=Make(Read(id,SqlPositionNumericField.SalePrice),"7*8",peer);
        Applied(sale);
        var quantityAck=Applied(quantity);
        Applied(Make(Read(id,SqlPositionNumericField.WorkPrice),"5*6",peer));
        Applied(Make(original,"11*9",peer));
        Applied(Make(Read(id,SqlPositionNumericField.WorkCost),"-20"));
        Applied(Make(Read(id,SqlPositionNumericField.WorkSell),"80"));
        Value(id,SqlPositionNumericField.Quantity,6,"=2*3");
        Value(id,SqlPositionNumericField.SalePrice,56,"=7*8");
        Value(id,SqlPositionNumericField.WorkPrice,30,"=5*6");
        Value(id,SqlPositionNumericField.PurchasePrice,99,"=11*9");
        Value(id,SqlPositionNumericField.WorkCost,-20);
        Value(id,SqlPositionNumericField.WorkSell,80);
        var undo=quantity.CreateInverse(session,quantityAck,Guid.NewGuid());
        var undoAck=Applied(undo);
        Value(id,SqlPositionNumericField.Quantity,2);
        Value(id,SqlPositionNumericField.SalePrice,56,"=7*8");
        Value(id,SqlPositionNumericField.PurchasePrice,99,"=11*9");
        Value(id,SqlPositionNumericField.WorkPrice,30,"=5*6");
        var redo=undo.CreateInverse(session,undoAck,Guid.NewGuid());
        Applied(redo);
        Value(id,SqlPositionNumericField.Quantity,6,"=2*3");
        Pass("s1_schema32_six_numeric_fields_logical_formula_undo_redo_preserve_peer");

        // Manual area uses the same scalar CAS and own receipt, with no
        // physical formula-map write or parent/summary side effects.
        var areaOriginal = Read(id, SqlPositionNumericField.ManualArea);
        // Pure command construction only: synthetic historical FLOAT evidence
        // is not a displayed original and must never be dispatched to SQL.
        // Old imported values may exceed decimal's range or have sub-decimal precision.
        foreach (var historical in new[] { 1e30, 1e-40, 3.1234567890123457 })
        {
            var historicalValue = SqlWriteValue.From(historical);
            var historicalArea = areaOriginal.WithConfirmedValues(historicalValue, SqlWriteValue.From(null));
            var historicalClear = Make(historicalArea, "");
            Check(historicalClear.Intent.Changes.Count == 1 &&
                historicalClear.Intent.Changes[0].Expected.Equals(historicalValue) &&
                historicalClear.Intent.Changes[0].Desired.Value is null,
                "Manual area command lost exact historical FLOAT or NULL.");
        }
        var faultArea = Make(areaOriginal, "17");
        RejectPostTrigger(faultArea.Intent,faultArea,"""
            CREATE TRIGGER dbo.s1_fixture_area_after_audit ON dbo.change_log AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE p SET extra_json=N'{"m2":true}'
                FROM dbo.positions p JOIN inserted i ON i.entity_id=p.id
                WHERE i.entity=N'position' AND p.area_manual=17;
            END;
            """,ex=>ex is InvalidDataException && ex.Message=="Manual area row became a summary.");
        Check(Read(id, SqlPositionNumericField.ManualArea).Price.Equals(areaOriginal.Price),
            "Faulted area or summary metadata survived rollback.");
        // A post-audit dependency can invalidate the plain area contract even
        // while the edited row itself retains its identity and exact value.
        var areaPeerId = logicalGroupRows[0];
        var areaPeerOriginal = Read(areaPeerId, SqlPositionNumericField.Quantity);
        RejectPostTrigger(faultArea.Intent,faultArea,FormattableString.Invariant($"""
            CREATE TRIGGER dbo.s1_fixture_area_child_after_audit ON dbo.change_log AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                UPDATE child SET parent_id=p.id
                FROM dbo.positions child CROSS JOIN dbo.positions p
                JOIN inserted i ON i.entity_id=p.id
                WHERE child.id={areaPeerId} AND i.entity=N'position' AND p.area_manual=17;
            END;
            """),ex=>ex is InvalidDataException && ex.Message=="Unexpected numeric evidence.");
        Check(Read(id,SqlPositionNumericField.ManualArea).Price.Equals(areaOriginal.Price) &&
            Read(areaPeerId,SqlPositionNumericField.Quantity).Price.Equals(areaPeerOriginal.Price),
            "Faulted area or child dependency survived rollback.");
        var areaCommand = Make(areaOriginal, "2*1,5");
        var areaAck = Applied(areaCommand);
        Value(id, SqlPositionNumericField.ManualArea, 3d);
        void RejectAreaJournal(SqlPurchasePriceKeyCommand action, string setClause, string error = "Physical numeric evidence mismatch.")
        {
            Check(action.RequiresOwnedAreaClearJournalProof, "Area clear history missed the post-journal native proof.");
            RejectPostTrigger(action.Intent,action,FormattableString.Invariant($"""
                CREATE TRIGGER dbo.s1_fixture_area_journal_fault ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.positions SET {setClause} WHERE id={id}
                        AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{action.Intent.OperationId:D}');
                END;
                """),ex=>ex is InvalidDataException && ex.Message==error,formulaJournalFault:true);
        }
        var clearArea = Make(Read(id, SqlPositionNumericField.ManualArea), "");
        RejectAreaJournal(clearArea,"area_manual=0");
        RejectAreaJournal(clearArea,"""extra_json=N'{"m2":true}'""","Manual area row became a summary.");
        Value(id, SqlPositionNumericField.ManualArea, 3d);
        var clearAreaAck = Applied(clearArea);
        Check(!clearAreaAck.AlreadyRecorded && Read(id, SqlPositionNumericField.ManualArea).Price.Value is null,
            "Manual area clear must retain SQL NULL and roll back failed journal receipts.");
        // A manual zero is not automatic area (SQL NULL). Both transitions
        // must be exact and inverse must restore the previous nullable value.
        var zeroArea = Make(Read(id, SqlPositionNumericField.ManualArea), "0");
        var zeroAreaAck = Applied(zeroArea);
        Value(id, SqlPositionNumericField.ManualArea, 0d);
        var staleClearUndo = Execute(clearArea.CreateInverse(session,clearAreaAck,Guid.NewGuid()));
        Check(staleClearUndo.State==SqlWriteExecutionState.Rejected &&
            staleClearUndo.Conflict is { Target.Field: "area_manual", Expected.Value: null, Current.Value: 0d },
            "Manual area Undo missed the exact NULL-to-zero conflict.");
        var zeroAreaUndo = zeroArea.CreateInverse(session,zeroAreaAck,Guid.NewGuid());
        Check(!zeroAreaUndo.RequiresOwnedAreaClearJournalProof,"Undo of ordinary area input joined the clear-history path.");
        Applied(zeroAreaUndo);
        Check(Read(id, SqlPositionNumericField.ManualArea).Price.Value is null,
            "Undo of manual zero must restore automatic area (SQL NULL).");
        var areaUndo = clearArea.CreateInverse(session,clearAreaAck,Guid.NewGuid());
        RejectAreaJournal(areaUndo,"area_manual=NULL");
        Check(Read(id, SqlPositionNumericField.ManualArea).Price.Value is null,"Failed Area Undo did not roll back.");
        var areaUndoAck = Applied(areaUndo);
        Check(!areaUndoAck.AlreadyRecorded,"Failed Area Undo retained its journal receipt.");
        Value(id, SqlPositionNumericField.ManualArea, 3d);
        var areaRedo = areaUndo.CreateInverse(session,areaUndoAck,Guid.NewGuid());
        RejectAreaJournal(areaRedo,"area_manual=0");
        Value(id, SqlPositionNumericField.ManualArea, 3d);
        Check(!Applied(areaRedo).AlreadyRecorded,"Failed Area Redo retained its journal receipt.");
        Check(Read(id, SqlPositionNumericField.ManualArea).Price.Value is null,"Manual area redo failed.");
        Applied(Make(Read(id,SqlPositionNumericField.ManualArea),"3"));
        var staleArea = Make(Read(id,SqlPositionNumericField.ManualArea),"4");
        var peerArea = Make(Read(id,SqlPositionNumericField.ManualArea),"5",peer);
        var peerAreaAck = Applied(peerArea);
        Check(Execute(staleArea).State==SqlWriteExecutionState.Rejected,"Manual area overwrote peer.");
        Applied(peerArea.CreateInverse(peer,peerAreaAck,Guid.NewGuid()));
        Applied(areaCommand.CreateInverse(session,areaAck,Guid.NewGuid()));
        Check(Read(id,SqlPositionNumericField.ManualArea).Price.Equals(areaOriginal.Price),"Manual area exact original not restored.");
        Value(id,SqlPositionNumericField.Quantity,6d,"=2*3");
        Refuse<SqlWriteDependencyException>(()=>Read(signedRow,SqlPositionNumericField.ManualArea,signedContract));
        Pass("s1_schema32_manual_area_native_null_history_and_peer_guard");

        // Mixed projection uses one shared physical formula map for the fields
        // it actually reads. Pending quantity must not block unrelated changes.
        var bootstrap=SqlPositionFeedBootstrap.CaptureOwnedSchema32Async(cs,nonce,contract,[id],
            SqlPositionFeedFields.All).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(bootstrap.Notes.Count==1 && bootstrap.Notes[0].Schema32Fixture &&
            bootstrap.NumericOriginals.Count==6 && bootstrap.NumericOriginals.All(o=>o.Identity.Schema32Fixture),
            "Mixed schema32 bootstrap lost original identity.");
        var gate=new SqlNoteFeedPublicationGate(bootstrap.View,bootstrap.Cursor);
        gate.SetPending(id,SqlPositionFeedFields.Quantity,true);
        var note=SqlSchema32NoteCommand.Create(nonce,bootstrap.Notes[0],Guid.NewGuid(),peer,"peer note");
        Check(SqlWriteExecutor.Execute(cs,note.Intent,note).State==SqlWriteExecutionState.ConfirmedApplied,"Peer note failed.");
        Applied(Make(Read(id,SqlPositionNumericField.SalePrice),"9*9",peer));
        Applied(Make(Read(id,SqlPositionNumericField.WorkPrice),"7*9",peer));
        SqlNoteFeedRefreshResult Poll() => SqlNoteFeedReadback.ReadOwnedSchema32Async(cs,nonce,gate.TryBegin()!)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var refresh=Poll();
        Check(refresh.State==SqlNoteFeedRefreshState.Ready && refresh.Originals.Count==1 &&
            Equals(refresh.Originals[0].OriginalNote.Value,"peer note") && refresh.NumericOriginals.Count==2 &&
            refresh.NumericOriginals.All(o=>o.Field!=SqlPositionNumericField.Quantity &&
                ReferenceEquals(o.Formulas,refresh.NumericOriginals[0].Formulas)) &&
            gate.ConfirmPublished(refresh),"Mixed feed overwrote pending quantity or duplicated physical map.");
        var peerQuantity=Make(Read(id,SqlPositionNumericField.Quantity),"12",peer);
        Applied(peerQuantity);
        var cursor=gate.Cursor;
        var deferred=Poll();
        Check(deferred.State==SqlNoteFeedRefreshState.DeferredPendingInput && gate.Reject(deferred) &&
            ReferenceEquals(cursor,gate.Cursor),"Feed advanced across pending quantity.");
        gate.SetPending(id,SqlPositionFeedFields.Quantity,false);
        var afterPending=Poll();
        Check(afterPending.State==SqlNoteFeedRefreshState.Ready && afterPending.NumericOriginals.Count==1 &&
            afterPending.NumericOriginals[0].Price.Equals(SqlWriteValue.From(12d)) &&
            gate.ConfirmPublished(afterPending),"Feed failed to converge after pending editor cleared.");
        gate.Close();
        Pass("s1_schema32_mixed_note_numeric_feed_preserves_pending_formula_key");

        // Proven same-field conflict may drain a previously reserved independent
        // logical field through the same FIFO, never a blind retry.
        var staleOriginal=Read(id,SqlPositionNumericField.Quantity);
        var stale=Make(staleOriginal,"13");
        var independent=Make(Read(id,SqlPositionNumericField.SalePrice),"90");
        Applied(Make(staleOriginal,"14",peer));
        var order=new OrderedWriteGate();
        using var hold=order.Reserve();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,
            command=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs,command))));
        var first=queue.EnqueueScoped(SqlWriteExecutor.Prepare(stale.Intent,stale),order.Reserve());
        var second=queue.EnqueueScoped(SqlWriteExecutor.Prepare(independent.Intent,independent),order.Reserve());
        hold.Dispose();
        var receipts=Task.WhenAll(first,second).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        queue.SealScopedAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        Check(receipts[0].IsolatedConflict && receipts[1].Saved && queue.Blocked,
            "Numeric FIFO failed to drain independent reserved input after conflict.");
        Value(id,SqlPositionNumericField.Quantity,14);
        Value(id,SqlPositionNumericField.SalePrice,90);
        Pass("s1_schema32_numeric_fifo_drains_independent_key_after_conflict");

        // Reciprocal direction: a confirmed note conflict must also allow
        // a previously reserved independent numeric edit, with no second FIFO.
        var staleNoteOriginal=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,id)])[0];
        var staleNote=SqlSchema32NoteCommand.Create(nonce,staleNoteOriginal,Guid.NewGuid(),session,"stale input");
        var peerNote=SqlSchema32NoteCommand.Create(nonce,staleNoteOriginal,Guid.NewGuid(),peer,"peer wins");
        var ownCost=Make(Read(id,SqlPositionNumericField.WorkCost),"25");
        Check(SqlWriteExecutor.Execute(cs,peerNote.Intent,peerNote).State==SqlWriteExecutionState.ConfirmedApplied,
            "Peer note setup failed.");
        var sharedOrder=new OrderedWriteGate();
        using var sharedHold=sharedOrder.Reserve();
        var sharedQueue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,
            command=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs,command))));
        var failedNote=sharedQueue.EnqueueScoped(SqlWriteExecutor.Prepare(staleNote.Intent,staleNote),sharedOrder.Reserve());
        var savedCost=sharedQueue.EnqueueScoped(SqlWriteExecutor.Prepare(ownCost.Intent,ownCost),sharedOrder.Reserve());
        sharedHold.Dispose();
        var sharedReceipts=Task.WhenAll(failedNote,savedCost).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        sharedQueue.SealScopedAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        Check(sharedReceipts[0].IsolatedConflict && sharedReceipts[1].Saved &&
            Equals(SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,id)])[0].OriginalNote.Value,"peer wins"),
            "Common FIFO lost peer note or independent cost.");
        Value(id,SqlPositionNumericField.WorkCost,25);
        Pass("s1_schema32_note_conflict_preserves_peer_and_drains_independent_numeric");

        // Group32 exact atomicity and receipt-owned history. A peer changes one
        // target after redo; the whole inverse must refuse with no partial DML.
        var targets=Enumerable.Range(250,32).Select(i=>((long)contract,row+i)).ToArray();
        var originals=SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,targets,SqlPositionNumericField.SalePrice);
        var group=SqlPurchasePriceKeyCommand.CreateOwnedSchema32Group(nonce,originals,Guid.NewGuid(),session,
            originals.ToDictionary(o=>o.PositionId,o=>"3*11"),Guid.NewGuid());
        var groupAck=Applied(group);
        Check(groupAck.Receipt?.Changes.Count==64 && Execute(group).AlreadyRecorded,"Atomic numeric group receipt missing.");
        var groupUndo=group.CreateInverse(session,groupAck,Guid.NewGuid());
        var groupUndoAck=Applied(groupUndo);
        var restored=SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,targets,SqlPositionNumericField.SalePrice);
        Check(restored.Zip(originals).All(pair=>pair.First.Price.Equals(pair.Second.Price) &&
            pair.First.FormulaEvidence.Equals(pair.Second.FormulaEvidence)),"Numeric group undo lost originals.");
        var groupRedo=groupUndo.CreateInverse(session,groupUndoAck,Guid.NewGuid());
        var groupRedoAck=Applied(groupRedo);
        var inverse=groupRedo.CreateInverse(session,groupRedoAck,Guid.NewGuid());
        Applied(Make(Read(row+250,SqlPositionNumericField.SalePrice),"34",peer));
        var failed=Execute(inverse);
        var afterConflict=SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,targets,SqlPositionNumericField.SalePrice);
        Check(failed.State==SqlWriteExecutionState.Rejected && afterConflict[0].Price.Equals(SqlWriteValue.From(34d)) &&
            afterConflict.Skip(1).All(o=>o.Price.Equals(SqlWriteValue.From(33d)) && FormulaEquals(o,"=3*11")),
            "Numeric group inverse partially overwrote foreign changes.");
        Pass("s1_schema32_numeric_atomic32_history_and_whole_group_conflict");

        // Filtered embedded Summary supplier group: the hidden procurement is
        // proof of membership only, never a DML/receipt or inverse target.
        var supplierName = tag + " supplier";
        var vendorTargets = logicalGroupRows.Select(position => ((long)contract, position)).ToArray();
        using (var vendorConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
        using (var vendorTx = vendorConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(vendorConn, vendorTx, nonce);
            using var seed = new SqlCommand("""
                INSERT dbo.suppliers(name) VALUES(@name);
                DECLARE @supplier bigint=CONVERT(bigint,SCOPE_IDENTITY());
                INSERT dbo.procurement(position_id,supplier_id,source) VALUES(@first,@supplier,N'buy'),(@second,@supplier,N'buy');
                """, vendorConn, vendorTx);
            seed.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = supplierName;
            seed.Parameters.Add("@first", SqlDbType.BigInt).Value = vendorTargets[0].position;
            seed.Parameters.Add("@second", SqlDbType.BigInt).Value = vendorTargets[1].position;
            seed.ExecuteNonQuery();
            vendorTx.Commit();
        }
        VerifySupplierWorkScalar(SqlPositionNumericField.WorkCost);
        VerifySupplierWorkScalar(SqlPositionNumericField.WorkSell);

        void VerifySupplierWorkScalar(SqlPositionNumericField supplierField)
        {
            var (vendorNumbers, vendorMembers) = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
            {
                var witnesses = new Dictionary<long, SqlServerCostSummary.SummarySupplierWitness>();
                var displayedSummary = SqlServerCostSummary.Summary(conn, contract, out _, out _, ct,
                    transaction: tx, rehearsalSchema: 32, supplierWitnesses: witnesses);
                var members = displayedSummary.Rows.Where(r => r.Supplier == supplierName).ToDictionary(r => r.Id, r =>
                {
                    var witness = witnesses[r.Id];
                    return new SqlCostGroupOriginal.SummarySupplierMember(witness.ProcurementId, witness.SupplierId!.Value, witness.Source);
                });
                return (SqlPlainPositionRead.ReadSummarySupplierWork(conn, tx, vendorTargets, ct,
                    new SqlFeedProjectionBudget(), supplierField), members);
            }, CancellationToken.None).GetAwaiter().GetResult();
            var vendorVisible = SqlScopedNumericCell.From(vendorNumbers[0]);
            var vendorProof = SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost([vendorVisible], supplierName, vendorMembers);
            Refuse<SqlWriteDependencyException>(() => SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost([vendorVisible], supplierName,
                vendorMembers.ToDictionary(p => p.Key, p => p.Key == vendorVisible.PositionId ? p.Value : p.Value with { SupplierId = p.Value.SupplierId + 1 })));
            var vendorEdit = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, [vendorVisible], Guid.NewGuid(), session,
                new Dictionary<long,string> { [vendorVisible.PositionId] = "-119.25" }, Guid.NewGuid(), vendorProof, requireInEstimate:true);
            // Inject the fault only AFTER exact admission in a transaction which
            // is always rolled back. The normal manifest forbids such triggers.
            var vendorPrepared = SqlWriteExecutor.Prepare(vendorEdit.Intent, vendorEdit);
            using (var faultConn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
            using (var faultTx = faultConn.BeginTransaction(IsolationLevel.ReadCommitted))
            {
                SqlWriteClientAdmission.RequireOwnedFixture(faultConn, faultTx, nonce);
                var prior = SqlWritePreparation.Read(faultConn, faultTx, vendorPrepared.ExecutionScope,
                    vendorEdit.Intent, admitMissing: true, schema32FixtureNonce: nonce);
                Check(prior.State == SqlWriteJournalState.NotRecorded, "Supplier work scalar fault needs a fresh operation.");
                vendorEdit.Validate(faultConn, faultTx, vendorEdit.Intent);
                using var trigger = new SqlCommand(FormattableString.Invariant($"""
                    CREATE TRIGGER dbo.s1_fixture_summary_supplier_journal_fault ON dbo.gmc_write_operations AFTER INSERT AS
                    BEGIN
                        SET NOCOUNT ON;
                        UPDATE dbo.procurement SET source=N'shop' WHERE position_id={vendorTargets[1].position}
                            AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{vendorEdit.Intent.OperationId:D}');
                    END;
                    """), faultConn, faultTx);
                trigger.ExecuteNonQuery();
                var refused = false;
                try { _ = vendorEdit.ApplyAndRecordOwnedSummarySupplier(faultConn, faultTx, vendorEdit.Intent); }
                catch (SqlWriteDependencyException ex) when (ex.Message == "Displayed native supplier evidence changed.")
                {
                    refused = SqlWriteReceiptStore.Lookup(faultConn, faultTx, vendorEdit.Intent).State == SqlWriteJournalState.Recorded;
                }
                finally { faultTx.Rollback(); }
                Check(refused, "Supplier work scalar accepted changed native source after provisional journal insert.");
            }
            var vendorAck = Applied(vendorEdit);
            Check(!vendorAck.AlreadyRecorded, "Faulted supplier work scalar left a durable receipt.");
            Check(vendorAck.Receipt!.Changes.Single().Target == new SqlWriteTarget(SqlWriteEntity.Position, vendorVisible.PositionId, SqlPositionNumericPolicy.Column(supplierField)),
                "Filtered Summary supplier receipt included a hidden member.");
            Check(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
                vendorEdit.MatchesSummarySupplierWorkCostReadback(conn, tx, vendorAck.Receipt!, ct), CancellationToken.None).GetAwaiter().GetResult(),
                "Filtered Summary supplier did not reconcile authoritative native work scalar.");
            void SetHiddenSource(string source)
            {
                using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
                using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
                SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
                using var change = new SqlCommand("UPDATE dbo.procurement SET source=@source WHERE position_id=@id", conn, tx);
                change.Parameters.Add("@source", SqlDbType.NVarChar, 8).Value = source;
                change.Parameters.Add("@id", SqlDbType.BigInt).Value = vendorTargets[1].position;
                Check(change.ExecuteNonQuery() == 1, "Missing hidden supplier fixture member.");
                tx.Commit();
            }
            SetHiddenSource("shop");
            Check(Execute(vendorEdit.CreateInverse(session, vendorAck, Guid.NewGuid())).State == SqlWriteExecutionState.Rejected,
                "Filtered Summary supplier inverse ignored a hidden native source change.");
            SetHiddenSource("buy");
            var vendorUndo = vendorEdit.CreateInverse(session, vendorAck, Guid.NewGuid());
            var vendorUndoAck = Applied(vendorUndo);
            Check(vendorUndoAck.Receipt!.Changes.Single().After.Equals(vendorVisible.Value),
                "Filtered Summary supplier inverse lost the original native work scalar.");
            Check(SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
                SqlPlainPositionRead.ReadSummarySupplierWork(conn, tx, vendorTargets, ct, new SqlFeedProjectionBudget(), supplierField)[1].Price, CancellationToken.None)
                .GetAwaiter().GetResult().Equals(vendorNumbers[1].Price), "Hidden supplier member was overwritten.");
            Pass("s1_schema32_summary_supplier_" + SqlPositionNumericPolicy.Column(supplierField) + "_filtered_receipt_readback_and_inverse");
        }

        var delayed=Make(Read(id,SqlPositionNumericField.WorkSell),"81");
        return new(outcomes.ToArray(),groupRedo,delayed);
    }
}

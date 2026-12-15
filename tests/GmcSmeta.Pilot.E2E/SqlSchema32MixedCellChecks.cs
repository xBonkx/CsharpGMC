using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>One outer receipt and transaction for mixed existing fields on the
/// exact owned synthetic schema32. Never split the requested atomic paste.</summary>
internal static class SqlSchema32MixedCellChecks
{
    internal sealed record Result(string[] Outcomes, SqlMixedCellWriteCommand Confirmed, SqlMixedCellWriteCommand Delayed);

    internal static Result Run(string cs,string nonce,Guid session,Guid peer,int contract,long row,long procurementRow)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes=new List<string>();
        var id=row+550;
        void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS "+name); }
        T Await<T>(Task<T> t)=>t.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlNoteWriteBaseline Note(long target)=>SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,target)])[0];
        SqlPurchasePriceOriginal Number(long target,SqlPositionNumericField field)=>
            SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,target)],field)[0];
        SqlProcurementFieldOriginal Procurement(SqlProcurementField field)=>
            SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,procurementRow)],field)[0];
        SqlWriteExecutionResult Execute(SqlMixedCellWriteCommand cmd)=>SqlWriteExecutor.Execute(cs,cmd.Intent,cmd);
        SqlWriteExecutionResult Applied(SqlWriteIntent intent,ISqlWriteAdapter adapter)
        {
            var result=SqlWriteExecutor.Execute(cs,intent,adapter);
            Check(SqlWriteReceipt.IsConfirmed(intent.ClientSessionId,intent,result),
                "Mixed operation failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        void PeerNumber(SqlPositionNumericField field,string input)
        {
            var cmd=SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce,Number(id,field),Guid.NewGuid(),peer,input);
            Applied(cmd.Intent,cmd);
        }
        void PeerNote(string input)
        {
            var cmd=SqlSchema32NoteCommand.Create(nonce,Note(id),Guid.NewGuid(),peer,input);
            Applied(cmd.Intent,cmd);
        }
        void Enable(string kind,bool enabled)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=@kind AND protocol_version=2",conn,tx);
            cmd.Parameters.Add("@enabled",SqlDbType.Bit).Value=enabled;
            cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=kind;
            Check(cmd.ExecuteNonQuery()==1,"Exact fixture kind missing.");
            tx.Commit();
        }
        long Journal(Guid operation)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations WHERE operation_id=@op",conn,tx);
            cmd.Parameters.Add("@op",SqlDbType.UniqueIdentifier).Value=operation;
            return (long)cmd.ExecuteScalar()!;
        },default));
        long Audit()=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.change_log WHERE entity=N'position' AND entity_id=@id",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            return (long)cmd.ExecuteScalar()!;
        },default));

        // One common Snapshot for displayed inputs, including the cursor.
        var basis=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlWriteNotificationFeed.CaptureCursor(conn,tx,ct,requireCompleteGuardCoverage:true);
            var positions=SqlPositionFeedProjection.Read(conn,tx,contract,[(id,SqlPositionFeedFields.Note|SqlPositionFeedFields.PurchasePrice)],ct,schema32Fixture:true);
            var cost=SqlProcurementFieldOriginal.ReadCurrent(conn,tx,[((long)contract,procurementRow)],SqlProcurementField.FactCost,schema32Fixture:true)[0];
            return (Cursor:cursor,Note:positions.Notes.Single(),Price:positions.Numbers.Single(),Cost:cost);
        },default));
        SqlMixedCellWriteCommand Initial()=>SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            [new(basis.Note,"mixed schema32")],[new(basis.Price,"12*3")],[new(basis.Cost,"789.5")]);
        // Read-only preparation probes: the first excess canonical payload
        // must win over the deliberately invalid later input, before SQL.
        // Each constituent is individually valid up to the shared outer cap.
        var largeText=" "+new string('Ж',SqlWriteBinaryCodec.MaxTextLength)+" ";
        var noteBudgetRows=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,
            Enumerable.Range(0,10).Select(i=>((long)contract,id+i))).OrderBy(o=>o.PositionId).ToArray();
        var procBudgetRows=SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,
            Enumerable.Range(0,10).Select(i=>((long)contract,procurementRow+i)),SqlProcurementField.Note)
            .OrderBy(o=>o.ProcurementId).ToArray();
        void ExpectBudget(Action prepare)
        {
            try { prepare(); }
            catch(ArgumentException error) when(error.Message.Contains("Submitted command payload budget exceeded",StringComparison.Ordinal))
            { return; }
            throw new InvalidOperationException("Preparation did not stop at the canonical payload budget.");
        }
        var noteBudgetOp=Guid.NewGuid();
        var noteBudgetInputs=noteBudgetRows.ToDictionary(o=>o.PositionId,o=>
            o.PositionId==noteBudgetRows[^1].PositionId?null!:largeText);
        ExpectBudget(()=>SqlSchema32NoteCommand.CreateGroup(nonce,noteBudgetRows,noteBudgetOp,session,noteBudgetInputs,Guid.NewGuid()));
        var procBudgetOp=Guid.NewGuid();
        var procBudgetInputs=procBudgetRows.ToDictionary(o=>o.PositionId,o=>
            o.PositionId==procBudgetRows[^1].PositionId?null!:largeText);
        ExpectBudget(()=>SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,procBudgetRows,procBudgetOp,session,
            procBudgetInputs,DateTime.Today,Guid.NewGuid()));
        var mixedBudgetOp=Guid.NewGuid();
        ExpectBudget(()=>SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,mixedBudgetOp,session,Guid.NewGuid(),
            notes:noteBudgetRows.Take(8).Select(o=>new SqlMixedCellWriteCommand.NoteEdit(o,largeText)),
            procurements:[new(Procurement(SqlProcurementField.Note),largeText),
                new(Procurement(SqlProcurementField.OrderRef),new string('x',129))]));
        Check(Journal(noteBudgetOp)==0 && Journal(procBudgetOp)==0 && Journal(mixedBudgetOp)==0,
            "Rejected preparation created a journal entry.");
        Pass("s1_schema32_cell_preparation_stops_at_canonical_payload_budget");
        var disabled=Initial();
        Check(Execute(disabled).State==SqlWriteExecutionState.Rejected && Journal(disabled.Intent.OperationId)==0,
            "Disabled outer kind accepted mixed paste.");
        Enable(SqlMixedCellWriteCommand.FixtureKind,true);
        // Full buy screen native details use the existing mixed executor.
        var buy=Await(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,contract));
        var detailFields=new[]{SqlProcurementField.Replacement,SqlProcurementField.Responsible,SqlProcurementField.DirectToSite};
        var detailOriginals=detailFields.Select(field=>buy.Originals[(procurementRow,field)]).ToArray();
        // Compare real adapter plans, not a synthetic pair of lock keys. These
        // commands are prepared only: no extra write, journal or fixture mutation.
        SqlWriteScopePlan ExactCellScope(SqlWriteIntent intent,ISqlWriteAdapter adapter)
        {
            var plan=adapter.PrepareScope(intent);
            foreach(var e in intent.Expectations)
                Check(plan.TryGetMode(new(e.Target.Entity,e.Target.Id,SqlWriteScopeRole.Field,e.Target.Field),out _),
                    "Missing exact expectation scope: "+e.Target.Field);
            foreach(var change in intent.Changes)
                Check(plan.TryGetMode(new(change.Target.Entity,change.Target.Id,SqlWriteScopeRole.Field,change.Target.Field),
                    out var mode) && mode==SqlWriteLockMode.Exclusive,"Missing exclusive exact cell scope: "+change.Target.Field);
            Check(plan.Requests.All(r=>r.Mode==SqlWriteLockMode.Shared ||
                r.Key.Resource.Contains("/Field/",StringComparison.Ordinal)),
                "Independent scalar command acquired an exclusive ancestor scope.");
            return plan;
        }
        var noteScopeCommand=SqlSchema32NoteCommand.Create(nonce,basis.Note,Guid.NewGuid(),session,"scope note");
        var otherNoteScopeCommand=SqlSchema32NoteCommand.Create(nonce,Note(id+1),Guid.NewGuid(),peer,"scope other note");
        var priceScopeCommand=SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce,basis.Price,Guid.NewGuid(),session,"12*3");
        var quantityScopeCommand=SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce,Number(id,SqlPositionNumericField.Quantity),
            Guid.NewGuid(),peer,"4");
        var otherQuantityScopeCommand=SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce,
            Number(id+1,SqlPositionNumericField.Quantity),Guid.NewGuid(),peer,"4");
        var factScopeCommand=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,basis.Cost,Guid.NewGuid(),session,"789.5",DateTime.Today);
        var detailScopeCommand=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,detailOriginals[1],Guid.NewGuid(),peer,
            "scope responsible",DateTime.Today);
        var noteScope=ExactCellScope(noteScopeCommand.Intent,noteScopeCommand);
        var otherNoteScope=ExactCellScope(otherNoteScopeCommand.Intent,otherNoteScopeCommand);
        var priceScope=ExactCellScope(priceScopeCommand.Intent,priceScopeCommand);
        var quantityScope=ExactCellScope(quantityScopeCommand.Intent,quantityScopeCommand);
        var otherQuantityScope=ExactCellScope(otherQuantityScopeCommand.Intent,otherQuantityScopeCommand);
        var factScope=ExactCellScope(factScopeCommand.Intent,factScopeCommand);
        var detailScope=ExactCellScope(detailScopeCommand.Intent,detailScopeCommand);
        var combinedScope=ExactCellScope(disabled.Intent,disabled);
        var expectedScope=new SqlWriteScopePlan(noteScope.Requests.Concat(priceScope.Requests).Concat(factScope.Requests));
        Check(combinedScope.Requests.SequenceEqual(expectedScope.Requests),
            "Mixed plan did not preserve the exact union of constituent scopes.");
        Check(noteScope.ConflictsWith(noteScope) && !noteScope.ConflictsWith(otherNoteScope) &&
            !noteScope.ConflictsWith(priceScope) && !priceScope.ConflictsWith(noteScope) &&
            priceScope.ConflictsWith(quantityScope) && !priceScope.ConflictsWith(otherQuantityScope) &&
            !factScope.ConflictsWith(detailScope) && combinedScope.ConflictsWith(noteScope) &&
            combinedScope.ConflictsWith(priceScope) && combinedScope.ConflictsWith(factScope) &&
            !combinedScope.ConflictsWith(otherNoteScope) && !combinedScope.ConflictsWith(otherQuantityScope) &&
            !combinedScope.ConflictsWith(detailScope),
            "Cell scope boundaries or physical formula serialization are incorrect.");

        var inputs=new[]{"fixture replacement","fixture responsible","1"};
        SqlMixedCellWriteCommand Details()=>SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            procurements:detailOriginals.Select((o,i)=>new SqlMixedCellWriteCommand.ProcurementEdit(o,inputs[i])));
        var staleDetails=Details();
        var peerDetail=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,detailOriginals[1],Guid.NewGuid(),peer,"peer responsible",DateTime.Today);
        var peerDetailAck=Applied(peerDetail.Intent,peerDetail);
        Check(Execute(staleDetails).State==SqlWriteExecutionState.Rejected &&
            Procurement(SqlProcurementField.Replacement).Value.Equals(detailOriginals[0].Value) &&
            Procurement(SqlProcurementField.DirectToSite).Value.Equals(detailOriginals[2].Value),
            "Stale detail group partially wrote.");
        var peerInverse=peerDetail.CreateInverse(peer,peerDetailAck,Guid.NewGuid());
        Applied(peerInverse.Intent,peerInverse);
        var details=Details();
        var detailAck=Applied(details.Intent,details);
        Check(detailAck.Receipt?.Changes.Count==3 &&
            details.AdvanceOwnedLogical(session,detailAck).Procurements.All(o=>o.SameEvidence(Procurement(o.Field))),
            "Detail mixed receipt lost exact native values.");
        var detailInverse=details.CreateInverse(session,detailAck,Guid.NewGuid());
        Applied(detailInverse.Intent,detailInverse);
        Check(detailOriginals.All(o=>o.SameEvidence(Procurement(o.Field))),"Detail inverse did not restore exact original.");
        Pass("s1_schema32_procurement_details_atomic_conflict_receipt_and_inverse");
        var group=Initial();
        Enable(SqlPurchasePriceKeyCommand.FixtureKind,false);
        try
        {
            Check(Execute(group).State==SqlWriteExecutionState.Rejected && Journal(group.Intent.OperationId)==0 &&
                Note(id).OriginalNote.Equals(basis.Note.OriginalNote),"Disabled constituent admitted mixed paste.");
        }
        finally { Enable(SqlPurchasePriceKeyCommand.FixtureKind,true); }
        group=Initial(); // new explicit operation, not retrying the rejected one
        var ack=Applied(group.Intent,group);
        Check(ack.Receipt?.Changes.Count==4 && Journal(group.Intent.OperationId)==1 && Execute(group).AlreadyRecorded &&
            Equals(Note(id).OriginalNote.Value,"mixed schema32") && Equals(Number(id,SqlPositionNumericField.PurchasePrice).Price.Value,36d) &&
            Equals(Procurement(SqlProcurementField.FactCost).Value.Value,789.5d),"Mixed group receipt or values mismatch.");
        var page=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            SqlWriteNotificationFeed.ReadCompleteWindow(conn,tx,basis.Cursor,token:ct),default));
        Check(!page.RequiresResync && page.Notifications.Count==1 && page.Notifications[0].OperationId==group.Intent.OperationId,
            "Mixed write did not publish one outer notification.");
        Pass("s1_schema32_mixed_outer_and_constituent_admission_one_receipt_and_notification");

        PeerNumber(SqlPositionNumericField.Quantity,"8*9");
        var undo=group.CreateInverse(session,ack,Guid.NewGuid());
        var undone=Applied(undo.Intent,undo);
        var restored=Number(id,SqlPositionNumericField.PurchasePrice);
        Check(Note(id).OriginalNote.Equals(basis.Note.OriginalNote) && restored.Price.Equals(basis.Price.Price) &&
            restored.FormulaEvidence.Equals(basis.Price.FormulaEvidence) && Procurement(SqlProcurementField.FactCost).Value.Equals(basis.Cost.Value) &&
            Equals(Number(id,SqlPositionNumericField.Quantity).Price.Value,72d),"Mixed inverse lost own originals or peer formula.");
        var redo=undo.CreateInverse(session,undone,Guid.NewGuid());
        Applied(redo.Intent,redo);
        Pass("s1_schema32_mixed_own_undo_redo_preserves_peer_formula");

        SqlMixedCellWriteCommand Two(string note,string price)=>SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,
            Guid.NewGuid(),session,Guid.NewGuid(),[new(Note(id),note)],[new(Number(id,SqlPositionNumericField.PurchasePrice),price)]);
        var stale=Two("must roll back","44");
        PeerNumber(SqlPositionNumericField.PurchasePrice,"55");
        var audit=Audit();
        var rejected=Execute(stale);
        Check(rejected.State==SqlWriteExecutionState.Rejected && rejected.Conflict is { Isolated:false } &&
            Journal(stale.Intent.OperationId)==0 && Audit()==audit && Equals(Note(id).OriginalNote.Value,"mixed schema32"),
            "Mixed conflict leaked earlier note or audit.");
        Check(SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,stale.Intent).State==SqlWriteExecutionState.ConfirmedFenced &&
            Execute(stale).State==SqlWriteExecutionState.ConfirmedFenced,"Mixed rejected operation replayed.");
        Pass("s1_schema32_mixed_late_conflict_rolls_back_audit_and_fences");

        var unchanged=Two("mixed schema32","66");
        var unchangedAck=Applied(unchanged.Intent,unchanged);
        var inverse=unchanged.CreateInverse(session,unchangedAck,Guid.NewGuid());
        PeerNote("peer guard");
        Check(Execute(inverse).State==SqlWriteExecutionState.Rejected &&
            Equals(Number(id,SqlPositionNumericField.PurchasePrice).Price.Value,66d) &&
            Equals(Note(id).OriginalNote.Value,"peer guard"),"Mixed inverse lost unchanged constituent guard.");
        Pass("s1_schema32_mixed_unchanged_note_remains_inverse_guard");

        // Several distinct numeric field groups share a fixture kind but
        // still require that kind to be enabled; physical overlap is refused.
        var numeric=SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            numbers:[new(Number(id,SqlPositionNumericField.Quantity),"4"),new(Number(id+1,SqlPositionNumericField.SalePrice),"17")]);
        Check(numeric.RequiredKinds.Count==1,"Numeric groups should use one admitted fixture kind.");
        Applied(numeric.Intent,numeric);
        try
        {
            _=SqlMixedCellWriteCommand.CreateOwnedSchema32(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
                numbers:[new(Number(id,SqlPositionNumericField.Quantity),"5"),new(Number(id,SqlPositionNumericField.SalePrice),"18")]);
            throw new Exception("Mixed physical formula overlap admitted.");
        }
        catch(ArgumentException) { }
        Pass("s1_schema32_mixed_single_constituent_kind_and_physical_overlap");
        // Explicit order dialog differs from inline order: a paid date forces
        // paid, and source overrides supplier/stage-derived source.
        var orderFields = new[] { SqlProcurementField.OrderRef, SqlProcurementField.Supplier,
            SqlProcurementField.InvoiceRef, SqlProcurementField.PaidDate };
        var orderRows = new[] { procurementRow, procurementRow+1 };
        var day = new DateTime(2026,12,14);
        var choice=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT id FROM dbo.suppliers WHERE name=N'S1 fixture supplier'",conn,tx);
            return SqlSupplierChoice.Capture(conn,tx,Convert.ToInt64(cmd.ExecuteScalar()));
        },default));
        SqlProcurementFieldOriginal P(long position,SqlProcurementField field) =>
            SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,position)],field)[0];
        void PeerProc(long position,SqlProcurementField field,string input)
        {
            var cmd=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,P(position,field),Guid.NewGuid(),peer,input,day);
            Applied(cmd.Intent,cmd);
        }
        Dictionary<SqlProcurementField,SqlProcurementFieldOriginal[]> OrderBasis()
        {
            var displayed=Await(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,contract));
            return orderFields.ToDictionary(f=>f,f=>orderRows.Select(p=>displayed.Originals[(p,f)]).ToArray());
        }
        SqlSchema32InvoiceImportChecks.Verify(cs,nonce,contract,orderRows[0],orderRows[1],session,peer);
        Pass("s1_schema32_excel_invoice_atomic_undo_and_rollback");
        var orderBasis=OrderBasis();
        var dialogCommand=SqlMixedCellWriteCommand.CreateOwnedOrder(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            orderBasis,true,choice,"ordered","explicit order","invoice 42",day,false,"shop",day)!;
        var dialogAck=Applied(dialogCommand.Intent,dialogCommand.Adapter);
        var dialogMixed=(SqlMixedCellWriteCommand)dialogCommand.Adapter;
        var dialogReceipt=dialogMixed.AdvanceOwnedLogical(session,dialogAck).Procurements;
        Check(dialogReceipt.Length==8 && dialogReceipt.All(o=>o.SameEvidence(P(o.PositionId,o.Field))) &&
            orderRows.All(p=>Equals(P(p,SqlProcurementField.OrderRef).Stage?.Value,"paid") &&
                Equals(P(p,SqlProcurementField.Supplier).Companion?.Value,"shop") &&
                Equals(P(p,SqlProcurementField.InvoiceRef).Value.Value,"invoice 42") &&
                Equals(P(p,SqlProcurementField.PaidDate).Value.Value,day)),
            "Explicit multi-row order/payment receipt or source precedence lost.");
        PeerProc(procurementRow,SqlProcurementField.Note,"peer after explicit payment");
        var dialogUndo=dialogMixed.CreateInverse(session,dialogAck,Guid.NewGuid());
        var dialogUndoAck=Applied(dialogUndo.Intent,dialogUndo);
        Check(SqlWriteReceipt.IsConfirmed(session,dialogUndo.Intent,dialogUndoAck) &&
            orderBasis.Values.SelectMany(o=>o).All(o=>o.SameEvidence(P(o.PositionId,o.Field))) &&
            Equals(P(procurementRow,SqlProcurementField.Note).Value.Value,"peer after explicit payment"),
            "Order/payment inverse lost original DATE/NULL or unrelated note.");
        var dialogStale=SqlMixedCellWriteCommand.CreateOwnedOrder(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            OrderBasis(),true,choice,"invoice","stale order","stale invoice",day,false,"buy",day)!;
        PeerProc(procurementRow+1,SqlProcurementField.InvoiceRef,"peer invoice during dialog");
        var dialogConflict=SqlWriteExecutor.Execute(cs,dialogStale.Intent,dialogStale.Adapter);
        Check(dialogConflict.State==SqlWriteExecutionState.Rejected &&
            orderBasis[SqlProcurementField.OrderRef].All(o=>o.SameEvidence(P(o.PositionId,o.Field))) &&
            orderBasis[SqlProcurementField.PaidDate].All(o=>o.SameEvidence(P(o.PositionId,o.Field))) &&
            Equals(P(procurementRow+1,SqlProcurementField.InvoiceRef).Value.Value,"peer invoice during dialog"),
            "Stale order dialog partially applied.");
        // Fault injection is transaction-local, AFTER real admission and
        // validation. Roll back the trigger, DML and audit together.
        var faultBasis=OrderBasis();
        var faultPosition=procurementRow.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var scalarFault=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,
            faultBasis[SqlProcurementField.OrderRef][0],Guid.NewGuid(),session,"native fault order",day);
        var scalarPrepared=SqlWriteExecutor.Prepare(scalarFault.Intent,scalarFault);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,scalarPrepared.ExecutionScope,scalarPrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Scalar order fault requires fresh admission.");
            scalarFault.Validate(conn,fault,scalarFault.Intent);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_procurement_after_audit ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE p SET order_ref=N'native fault order '
                    FROM dbo.procurement p WHERE p.position_id={faultPosition}
                        AND EXISTS(SELECT 1 FROM inserted i WHERE i.entity=N'procurement' AND i.entity_id=p.position_id);
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=scalarFault.Apply(conn,fault,scalarFault.Intent); }
            catch(InvalidOperationException ex) when(ex.Message=="Actual receipt does not match the exact submitted command.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Scalar procurement accepted a post-audit text substitution.");
        }
        Check(Journal(scalarFault.Intent.OperationId)==0 &&
            faultBasis.Values.SelectMany(o=>o).All(o=>o.SameEvidence(P(o.PositionId,o.Field))),
            "Scalar order fault changed persisted data or recorded an operation.");
        var outerFault=SqlMixedCellWriteCommand.CreateOwnedOrder(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            faultBasis,false,null,"ordered","outer fault order","outer fault invoice",null,false,null,day)!;
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,outerFault.ExecutionScope,outerFault.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Outer order fault requires fresh admission.");
            outerFault.Adapter.Validate(conn,fault,outerFault.Intent);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_order_cross_part ON dbo.procurement AFTER UPDATE AS
                BEGIN
                    SET NOCOUNT ON;
                    IF TRIGGER_NESTLEVEL()>1 OR NOT UPDATE(invoice_ref) RETURN;
                    UPDATE p SET order_ref=N'outer fault order '
                    FROM dbo.procurement p JOIN inserted i ON i.id=p.id WHERE p.position_id={faultPosition};
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=outerFault.Adapter.Apply(conn,fault,outerFault.Intent); }
            catch(InvalidDataException ex) when(ex.Message=="Сохранённые реквизиты заказа / оплаты отличаются от операции.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Outer order receipt accepted a later part's change to an earlier target.");
        }
        Check(Journal(outerFault.Intent.OperationId)==0 &&
            faultBasis.Values.SelectMany(o=>o).All(o=>o.SameEvidence(P(o.PositionId,o.Field))),
            "Outer order fault changed persisted data or recorded an operation.");
        Pass("s1_schema32_procurement_native_after_audit_and_outer_readback");
        var shopBasis=OrderBasis();
        var shopCommand=SqlMixedCellWriteCommand.CreateOwnedOrder(nonce,Guid.NewGuid(),session,Guid.NewGuid(),
            shopBasis,true,choice,"shop_queued",null,null,null,false,null,day)!;
        var shopAck=Applied(shopCommand.Intent,shopCommand.Adapter);
        Check(SqlWriteReceipt.IsConfirmed(session,shopCommand.Intent,shopAck) &&
            orderRows.All(p=>Equals(P(p,SqlProcurementField.OrderRef).Stage?.Value,"shop_queued") &&
                Equals(P(p,SqlProcurementField.Supplier).Companion?.Value,"shop")) &&
            shopBasis[SqlProcurementField.OrderRef].All(o=>o.Value.Equals(P(o.PositionId,o.Field).Value)) &&
            shopBasis[SqlProcurementField.InvoiceRef].All(o=>o.SameEvidence(P(o.PositionId,o.Field))) &&
            shopBasis[SqlProcurementField.PaidDate].All(o=>o.SameEvidence(P(o.PositionId,o.Field))),
            "Workshop dispatch changed an omitted reference, invoice or payment date.");
        // A non-workshop supplier must not normalize the existing workshop
        // source when selected from Materials rather than the Buy pane.
        var shopMaterialOriginals=orderRows.Select(id=>P(id,SqlProcurementField.Supplier)).ToArray();
        var shopClear=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,shopMaterialOriginals,
            Guid.NewGuid(),session,null,Guid.NewGuid(),[]);
        var shopClearAck=Applied(shopClear.Intent,shopClear);
        Check(RequestReadback(shopClear,shopClearAck) && orderRows.All(id=>
            P(id,SqlProcurementField.Supplier).Value.Value is null &&
            Equals(P(id,SqlProcurementField.Supplier).Companion?.Value,"shop")),
            "Clearing a workshop material supplier changed source.");
        var shopAssign=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            orderRows.Select(id=>P(id,SqlProcurementField.Supplier)),Guid.NewGuid(),session,choice,Guid.NewGuid(),[]);
        var shopAssignAck=Applied(shopAssign.Intent,shopAssign);
        Check(RequestReadback(shopAssign,shopAssignAck) && shopMaterialOriginals.All(o=>o.SameEvidence(P(o.PositionId,o.Field))),
            "Selecting a material supplier normalized workshop source.");
        var shopInverse=((SqlMixedCellWriteCommand)shopCommand.Adapter).CreateInverse(session,shopAck,Guid.NewGuid());
        Check(SqlWriteReceipt.IsConfirmed(session,shopInverse.Intent,Applied(shopInverse.Intent,shopInverse)) &&
            shopBasis.Values.SelectMany(o=>o).All(o=>o.SameEvidence(P(o.PositionId,o.Field))),
            "Workshop dispatch inverse did not restore original stage/source.");
        Pass("s1_schema32_procurement_explicit_order_payment_atomic_inverse");
        // Request preview uses the same native owned projection and existing
        // scalar order writer; a peer change to the request source must refuse.
        var requestSupplier=SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce,
            OrderBasis()[SqlProcurementField.Supplier],Guid.NewGuid(),session,choice,Guid.NewGuid());
        var supplierAck=Applied(requestSupplier.Intent,requestSupplier);
        var requestBasis=Await(SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,contract));
        var requestReport=ProcurementRequestPlanner.ReadOwnedReportOnWorker(cs,nonce,contract,
            ProcurementRequestPlanner.ReportKind.Supplier,requestBasis.Cursor,captureRequestOriginals:true);
        var requestRows=requestReport.Rows.Where(r=>orderRows.Contains(r.PositionId)).ToArray();
        Check(requestRows.Length==2 && requestRows.All(r=>r.RequestValues?.SupplierId==choice.Id),
            "Supplier request preview lost native source identity.");
        SqlProcurementFieldCommand Request()=>SqlProcurementFieldCommand.CreateOwnedSupplierRequest(nonce,
            requestBasis,requestRows,Guid.NewGuid(),session,Guid.NewGuid(),"fixture request");
        var buyRequest=Request();
        Check(requestReport.RequestBasis is { } && requestReport.RequestBasis.Cursor.IsCompletedContinuationOf(requestBasis.Cursor),
            "Materials preview did not capture its exact original request fields.");
        var requestCommand=SqlProcurementFieldCommand.CreateOwnedSupplierRequest(nonce,requestReport.RequestBasis!,
            requestRows,buyRequest.Intent.OperationId,session,buyRequest.Intent.AtomicGroupId!.Value,"fixture request");
        Check(requestCommand.Intent.RequestFingerprint==buyRequest.Intent.RequestFingerprint,
            "Materials and procurement request owners produced different write evidence.");
        bool RequestReadback(SqlProcurementFieldCommand command,SqlWriteExecutionResult result)=>
            Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var values=command.ReadRequestReceiptValues(conn,tx,contract,ct);
                return values.Count==result.Receipt!.Changes.Count &&
                    result.Receipt.Changes.All(change=>values.TryGetValue(change.Target,out var value) && change.After.Equals(value));
            },default));
        // Materials use the same supplier adapter but retain the native source,
        // even when the Buy pane's supplier rule would change it.
        var materialOriginals=orderRows.Select(id=>P(id,SqlProcurementField.Supplier)).ToArray();
        var clearMaterial=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,materialOriginals,
            Guid.NewGuid(),session,null,Guid.NewGuid(),[]);
        var materialAck=Applied(clearMaterial.Intent,clearMaterial);
        Check(RequestReadback(clearMaterial,materialAck) && orderRows.All(id=>
            P(id,SqlProcurementField.Supplier).Value.Value is null &&
            Equals(P(id,SqlProcurementField.Supplier).Companion,materialOriginals.Single(o=>o.PositionId==id).Companion)),
            "Material supplier clear changed source or lost native readback.");
        var restoreMaterial=clearMaterial.CreateInverse(session,materialAck,Guid.NewGuid());
        var restoreMaterialAck=Applied(restoreMaterial.Intent,restoreMaterial);
        Check(RequestReadback(restoreMaterial,restoreMaterialAck) &&
            materialOriginals.All(o=>o.SameEvidence(P(o.PositionId,SqlProcurementField.Supplier))),
            "Material supplier inverse lost exact source or supplier.");
        var sameMaterial=SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,materialOriginals,
            Guid.NewGuid(),session,choice,Guid.NewGuid(),[]);
        Check(sameMaterial.Intent.Changes.All(change=>change.Expected.Equals(change.Desired)),
            "Selecting the same material supplier must not normalize source.");
        Pass("s1_schema32_material_supplier_preserves_native_source_and_own_inverse");
        var requestAck=Applied(requestCommand.Intent,requestCommand);
        Check(RequestReadback(requestCommand,requestAck),"Materials request authoritative ACK differs from receipt.");
        Check(orderRows.All(p=>Equals(P(p,SqlProcurementField.OrderRef).Value.Value,"Заявка №fixture request") &&
            Equals(P(p,SqlProcurementField.OrderRef).Stage?.Value,"ordered")),
            "Supplier request did not mark the exact rows.");
        var requestInverse=requestCommand.CreateInverse(session,requestAck,Guid.NewGuid());
        var requestUndoAck=Applied(requestInverse.Intent,requestInverse);
        Check(RequestReadback(requestInverse,requestUndoAck),"Materials request inverse ACK differs from receipt.");
        Check(requestBasis.Originals.Where(x=>orderRows.Contains(x.Key.PositionId) &&
            x.Key.Field==SqlProcurementField.OrderRef).All(x=>x.Value.SameEvidence(P(x.Key.PositionId,x.Key.Field))),
            "Supplier request inverse lost the original order/status.");
        var staleRequest=SqlProcurementFieldCommand.CreateOwnedSupplierRequest(nonce,requestReport.RequestBasis!,
            requestRows,Guid.NewGuid(),session,Guid.NewGuid(),"fixture request");
        var requestNote=P(procurementRow,SqlProcurementField.Note);
        PeerProc(procurementRow,SqlProcurementField.Note,"changed request source note");
        Check(SqlWriteExecutor.Execute(cs,staleRequest.Intent,staleRequest).State==SqlWriteExecutionState.Rejected &&
            requestBasis.Originals.Where(x=>orderRows.Contains(x.Key.PositionId) &&
                x.Key.Field==SqlProcurementField.OrderRef).All(x=>x.Value.SameEvidence(P(x.Key.PositionId,x.Key.Field))),
            "Stale request source was marked or partially changed.");
        PeerProc(procurementRow,SqlProcurementField.Note,(string)requestNote.Value.Value!);
        if(requestSupplier.Intent.Changes.Any(c=>!c.Expected.Equals(c.Desired)))
        {
            var supplierInverse=requestSupplier.CreateInverse(session,supplierAck,Guid.NewGuid());
            Applied(supplierInverse.Intent,supplierInverse);
        }
        Pass("s1_schema32_supplier_request_native_source_and_inverse");
        return new(outcomes.ToArray(),redo,Two("delayed note","77"));
    }
}

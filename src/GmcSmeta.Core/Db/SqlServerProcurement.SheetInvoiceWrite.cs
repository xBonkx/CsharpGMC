using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    // Only the exact owned fixture adapter can enter the journal. Ordinary
    // procurement and legacy whole-sheet routes remain separate.
    internal sealed class OwnedSheetInvoiceWrite : ISqlWriteAdapter
    {
        private readonly OwnedSheetPlan? displayed;
        private readonly int contractId;
        private readonly SqlProcurementFieldCommand writer;
        private readonly SqlProcurementFieldCommand? pairedInvoice;
        internal bool HasPairedInvoice => pairedInvoice is not null;
        private readonly HashSet<long> ids;
        private readonly IReadOnlySet<long> reviewedIds;
        private readonly HashSet<long>? pairedInvoiceIds;
        internal IReadOnlySet<long> WrittenIds { get; }
        internal const string FixtureKind="fixture32_procurement_excel_invoice";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind=>FixtureKind;
        private SqlWriteScopePlan Scope { get; }
        internal IEnumerable<long> PositionIds=>WrittenIds;
        internal SqlProcurementField Field=>writer.Field;

        internal OwnedSheetInvoiceWrite(string nonce,OwnedSheetPlan displayed,SqlProcurementFieldCommand writer,
            IReadOnlyDictionary<long,string> inputs,SqlProcurementFieldCommand? pairedInvoice=null)
            : this(nonce,displayed,writer,displayed.NativeTargetProof,pairedInvoice)
        {
            if(!ids.SetEquals(inputs.Keys)) throw new SqlWriteDependencyException("Изменился состав счетов импорта.");
        }

        private OwnedSheetInvoiceWrite(string nonce,OwnedSheetPlan? displayed,SqlProcurementFieldCommand writer,string provenance,
            SqlProcurementFieldCommand? pairedInvoice=null)
        {
            FixtureNonce=nonce;
            this.displayed=displayed;
            this.writer=writer;
            contractId=checked((int)writer.ContractId);
            if(Field is not (SqlProcurementField.InvoiceRef or SqlProcurementField.DueDate or SqlProcurementField.Note or
                SqlProcurementField.Replacement or SqlProcurementField.FactCost or SqlProcurementField.OrderRef or SqlProcurementField.Stage or SqlProcurementField.Supplier))
                throw new SqlWriteDependencyException("Недопустимое поле импорта.");
            if (Field==SqlProcurementField.OrderRef && writer.Intent.Changes.Any(c=>
                c.Target.Field=="stage" && !c.Expected.Equals(c.Desired)))
                throw new SqlWriteDependencyException("Импорт номеров заявок не должен менять статус.");
            ids=writer.PositionIds.ToHashSet();
            this.pairedInvoice=pairedInvoice;
            pairedInvoiceIds=pairedInvoice?.PositionIds.ToHashSet();
            if(pairedInvoice is { } second && (!CanPairSheetInvoice(Field) ||
                second.Field!=SqlProcurementField.InvoiceRef ||
                !writer.ReadbackKeys().Where(k=>pairedInvoiceIds!.Contains(k.PositionId))
                    .SequenceEqual(second.ReadbackKeys().Where(k=>ids.Contains(k.PositionId))) ||
                second.ContractId!=contractId || second.FixtureNonce!=nonce || writer.FixtureNonce!=nonce ||
                second.Intent.OperationId!=writer.Intent.OperationId || second.Intent.ClientSessionId!=writer.Intent.ClientSessionId ||
                second.Intent.ProtocolEpoch!=writer.Intent.ProtocolEpoch || second.Intent.AtomicGroupId!=writer.Intent.AtomicGroupId))
                throw new SqlWriteDependencyException("Сопутствующие реквизиты счёта должны относиться к тем же позициям в одной операции.");
            WrittenIds=pairedInvoiceIds is null ? ids : ids.Concat(pairedInvoiceIds).ToHashSet();
            // The forward operation also witnesses untouched rows. Its inverse
            // only owns the exact fields of the rows actually written.
            reviewedIds=displayed is null ? WrittenIds : displayed.Targets.Select(row=>row.Id).ToHashSet();
            if(!WrittenIds.IsSubsetOf(reviewedIds))
                throw new SqlWriteDependencyException("Изменился состав строк импорта.");
            // The exact sheet witness is part of the outer immutable request.
            // Matching field writes cannot replay a different reviewed preimage.
            var inner=writer.Intent;
            Intent=new(inner.OperationId,inner.ClientSessionId,FixtureKind,inner.Changes.Concat(pairedInvoice?.Intent.Changes.AsEnumerable() ?? []),
                inner.Expectations.Concat(pairedInvoice?.Intent.Expectations.AsEnumerable() ?? []).Append(new SqlWriteExpectation(
                    new(SqlWriteEntity.Contract,contractId,"excel_invoice_source"),
                    SqlWriteValue.From(provenance))),
                inner.AtomicGroupId,inner.ProtocolEpoch);
            Scope=new(writer.PrepareScope(inner).Requests.Concat(pairedInvoice?.PrepareScope(pairedInvoice.Intent).Requests.AsEnumerable() ?? []).Append(
                new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,contractId,
                    SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)));
            SqlWriteScopeLocks.RequireDomainBudget(Scope);
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if(intent.RequestFingerprint!=Intent.RequestFingerprint)
                throw new SqlWriteDependencyException("Требуется исходное намерение импорта.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireIntent(intent);
            return Scope;
        }

        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireIntent(intent);
            if(tx.Connection!=conn || tx.IsolationLevel!=IsolationLevel.ReadCommitted)
                throw new SqlWriteDependencyException("Требуется штатная транзакция импорта.");
            RequireInvoiceImportAdmitted(conn,tx,default);
            // Undo/Redo uses its own exact confirmed invoice evidence, not the
            // old blank-sheet preimage. Other fields are witnessed in Apply.
            if(displayed is { } preview)
            {
                var latest=CaptureOwnedSheetPlan(conn,tx,contractId,preview.Cursor,preview.Rows,default,
                    expectedInvoiceTargets:reviewedIds,
                    requiredLegacyFillParity:WrittenIds);
                RequireSameInvoiceSheet(preview,latest);
            }
            try
            {
                writer.Validate(conn,tx,writer.Intent);
                pairedInvoice?.Validate(conn,tx,pairedInvoice.Intent);
            }
            catch(SqlWriteConflictException conflict) when(HasPairedInvoice)
            {
                throw new SqlWriteConflictException(conflict.Conflict with { Isolated=false });
            }
        }

        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
            ApplyCore(conn,tx,intent,recordReceipt:false);

        // Only the executor's fresh-operation branch records this outer receipt.
        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
            ApplyCore(conn,tx,intent,recordReceipt:true);

        private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool recordReceipt)
        {
            RequireIntent(intent);
            CancellationToken token=default;
            var protectedBefore=ReadOwnedSheetNativeProof(conn,tx,contractId,reviewedIds,token,
                preserveOthersOnly:true,invoiceWrites:ids,field:Field,pairedInvoiceWrites:pairedInvoiceIds,
                requiredLegacyFillParity:displayed is not null ? WrittenIds : null);
            var applied=writer.Apply(conn,tx,writer.Intent);
            var secondary=pairedInvoice?.Apply(conn,tx,pairedInvoice.Intent);
            var receipt=new SqlWriteReceipt(Intent,applied.Changes.Concat(secondary?.Changes.AsEnumerable() ?? []));
            if(recordReceipt) SqlWriteReceiptStore.Record(conn,tx,Intent,receipt);
            // OUTPUT precedes triggers. In the executor the SAME existing proof
            // runs after business audit AND journal INSERT, before the sole COMMIT.
            // A journal-side mutation therefore rolls back with the receipt.
            if(pairedInvoice is not null) pairedInvoice.VerifyTerminalOwnedFields(conn,tx);
            if(Field==SqlProcurementField.Supplier)
                writer.VerifyTerminalOwnedFields(conn,tx);
            else
            {
                var values=ReadSheetWriteOriginals(conn,tx,contractId,ids,Field);
                if(values.Count!=ids.Count || values.Any(row=>row.ProtocolEpoch!=Intent.ProtocolEpoch) ||
                    !MatchesInvoiceAfterImage(writer.Intent,values.SelectMany(row=>row.Dependencies().Append(
                        new SqlWriteExpectation(row.Target(SqlProcurementFieldPolicy.Column(Field)),row.Value))
                        .Concat(row.Companion is { } companion ? [new SqlWriteExpectation(
                            row.Target(SqlProcurementFieldPolicy.CompanionColumn(Field)!),companion)] : []))))
                    throw new InvalidDataException("Сохранённые реквизиты отличаются от операции импорта.");
            }
            if(!string.Equals(protectedBefore,ReadOwnedSheetNativeProof(conn,tx,contractId,reviewedIds,token,
                    preserveOthersOnly:true,invoiceWrites:ids,field:Field,pairedInvoiceWrites:pairedInvoiceIds),StringComparison.Ordinal))
                throw new InvalidDataException("Сохранённые реквизиты или соседние поля отличаются от операции импорта.");
            return receipt;
        }

        private SqlWriteExecutionResult ConfirmInner(Guid owner,SqlWriteExecutionResult result,SqlProcurementFieldCommand part)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
            return new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(part.Intent,HasPairedInvoice ?
                    receipt.Changes.Where(c=>SqlWriteReceipt.FindTarget(part.Intent,c.Target)>=0) : receipt.Changes),result.AlreadyRecorded);
        }

        internal IReadOnlyList<SqlProcurementFieldOriginal> AdvanceConfirmed(Guid owner,SqlWriteExecutionResult result) =>
            pairedInvoice is null ? writer.AdvanceConfirmed(owner,ConfirmInner(owner,result,writer)) :
                writer.AdvanceConfirmed(owner,ConfirmInner(owner,result,writer)).Concat(
                    pairedInvoice.AdvanceConfirmed(owner,ConfirmInner(owner,result,pairedInvoice))).ToArray();

        internal OwnedSheetInvoiceWrite CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
        {
            var inverse=writer.CreateInverse(owner,ConfirmInner(owner,result,writer),operation);
            if(pairedInvoice is not null)
                return new(FixtureNonce,null,inverse,Intent.RequestFingerprint,
                    pairedInvoice.CreateInverse(owner,ConfirmInner(owner,result,pairedInvoice),operation));
            return new(FixtureNonce,null,inverse,Intent.RequestFingerprint);
        }
    }

    // Canonical intent includes preimages for written fields. Only those
    // addresses advance; every other native dependency remains exact. Shared
    // dependencies can be repeated by selected rows but cannot disagree.
    internal static bool MatchesInvoiceAfterImage(SqlWriteIntent inner, IEnumerable<SqlWriteExpectation> native)
    {
        var expected=inner.Expectations.ToDictionary(witness=>witness.Target,witness=>witness.Expected);
        foreach(var change in inner.Changes) expected[change.Target]=change.Desired;
        var seen=new HashSet<SqlWriteTarget>();
        foreach(var witness in native)
        {
            if(!expected.TryGetValue(witness.Target,out var value) || !value.Equals(witness.Expected)) return false;
            seen.Add(witness.Target);
        }
        return seen.Count==expected.Count;
    }

    internal static Task<OwnedSheetInvoiceWrite> PrepareOwnedSheetInvoicesAsync(string cs,string nonce,
        OwnedSheetPlan displayed,Guid operation,Guid session,Guid group,CancellationToken token=default)
    {
        displayed=displayed with
        {
            Rows=Array.AsReadOnly(displayed.Rows.Take(MaxOwnedSheetInvoiceRows+1).ToArray()),
            Decisions=Array.AsReadOnly(displayed.Decisions.Take(MaxOwnedSheetInvoiceRows+1).ToArray()),
            Targets=Array.AsReadOnly(displayed.Targets.Take(MaxOwnedSheetInvoiceRows+1).ToArray()),
            Suppliers=Array.AsReadOnly(displayed.Suppliers.Take(2).ToArray())
        };
        var field=ClassifyOwnedSheetFill(displayed);
        var pair=ReviewPairedInvoice(displayed,field);
        var inputs=pair?.Primary ?? RequireOwnedSheetFillInputs(displayed,field);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed.Cursor);
            RequireInvoiceImportAdmitted(conn,tx,ct);
            // Validate the actual canonical lock scope first. The workbook limit
            // also serves read-only preview and does not imply write admission.
            var originals=ReadSheetWriteOriginals(conn,tx,displayed.ContractId,inputs.Keys,field);
            if(originals.Count!=inputs.Count || originals.Any(o=>o.ProtocolEpoch!=displayed.Cursor.ProtocolEpoch ||
                (field is SqlProcurementField.DueDate or SqlProcurementField.FactCost or SqlProcurementField.Supplier ? o.Value.Value is not null :
                    o.Value.Value is not string rawText || (field==SqlProcurementField.Stage || field==SqlProcurementField.OrderRef && pair is not null
                        ? rawText.Length!=0 : !string.IsNullOrWhiteSpace(rawText))) ||
                ((field is SqlProcurementField.Note or SqlProcurementField.Replacement or SqlProcurementField.FactCost) &&
                    !IsOwnedSheetIndependentRoot(o))))
                throw new SqlWriteDependencyException(field switch
                {
                    SqlProcurementField.DueDate => "Нужны существующие закупочные строки без срока поставки.",
                    SqlProcurementField.Note => "Нужны существующие самостоятельные строки КП с пустым примечанием.",
                    SqlProcurementField.Replacement => "Нужны существующие самостоятельные позиции с пустой заменой.",
                    SqlProcurementField.FactCost => "Нужны существующие строки самостоятельного КП без закупочной цены.",
                    SqlProcurementField.OrderRef => "Нужны существующие закупочные строки с пустым номером заявки.",
                    SqlProcurementField.Stage => "Нужны существующие закупочные строки с пустым статусом.",
                    SqlProcurementField.Supplier => "Нужны существующие закупочные строки без поставщика.",
                    _ => "Нужны существующие закупочные строки с пустым счётом."
                });
            // Blank text may include whitespace, as in PlanSheet. Keep the
            // exact SQL original for CAS, the receipt and inverse; NULL is not text.
            var command=field==SqlProcurementField.Supplier
                ? PrepareSheetSupplier(conn,tx,ct,nonce,displayed,originals,operation,session,group)
                : SqlProcurementFieldCommand.CreateOwnedSchema32Group(
                    nonce,originals,operation,session,inputs,default,group,preserveSheetOrderStage:field==SqlProcurementField.OrderRef);
            SqlProcurementFieldCommand? pairedInvoice=null;
            if(pair is { } refs)
            {
                var invoiceOriginals=ReadSheetWriteOriginals(conn,tx,displayed.ContractId,refs.Invoices.Keys,SqlProcurementField.InvoiceRef);
                if(invoiceOriginals.Count!=refs.Invoices.Count || invoiceOriginals.Any(o=>o.ProtocolEpoch!=displayed.Cursor.ProtocolEpoch ||
                    o.Value.Value is not string native || native.Length!=0))
                    throw new SqlWriteDependencyException("Номер счёта уже изменился.");
                pairedInvoice=SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,invoiceOriginals,
                    operation,session,refs.Invoices,default,group);
            }
            var prepared=new OwnedSheetInvoiceWrite(nonce,displayed,command,inputs,pairedInvoice);
            var latest=CaptureOwnedSheetPlan(conn,tx,displayed.ContractId,cursor,displayed.Rows,ct,
                expectedInvoiceTargets:displayed.Targets.Select(row=>row.Id).ToHashSet(),
                requiredLegacyFillParity:prepared.WrittenIds);
            RequireSameInvoiceSheet(displayed,latest);
            return prepared;
        },token);
    }

    private static SqlProcurementFieldCommand PrepareSheetSupplier(SqlConnection conn,SqlTransaction tx,CancellationToken token,
        string nonce,OwnedSheetPlan displayed,IReadOnlyList<SqlProcurementFieldOriginal> originals,
        Guid operation,Guid session,Guid group)
    {
        var named=displayed.Suppliers.Single();
        var supplier=SqlSupplierChoice.Capture(conn,tx,named.Id,token);
        if(supplier.Name!=named.Name || supplier.ProtocolEpoch!=displayed.Cursor.ProtocolEpoch)
            throw new SqlWriteDependencyException("Укажите точное имя поставщика из справочника.");
        return SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce,originals,operation,session,supplier,group);
    }

    // Owned procurement now publishes a legal identity even for a standalone КП.
    // The existing scalar writer preserves this identity in CAS/receipt/Undo.
    internal static bool IsOwnedSheetIndependentRoot(SqlProcurementFieldOriginal row) =>
        row.Identity.Schema32Fixture && row.Identity.ParentId is null && row.NativeParentId is null &&
        row.LegalOutOfKp == false && row.LegalOwner is { Schema32Fixture: true, Locked: false, StageOf: null } owner &&
        (row.Field switch
        {
            SqlProcurementField.Note or SqlProcurementField.FactCost => owner is { Kind: "kp", BaseContractId: null, AgreementId: null },
            SqlProcurementField.Replacement => owner.Kind is "kp" or "main" or "dop",
            _ => false
        });

    private static void RequireInvoiceImportAdmitted(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        using var cmd=new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters
            WHERE protocol_version=2 AND enabled=1 AND kind IN(@sheet,@field)
            """,conn,tx);
        cmd.Parameters.Add("@sheet",SqlDbType.NVarChar,64).Value=OwnedSheetInvoiceWrite.FixtureKind;
        cmd.Parameters.Add("@field",SqlDbType.NVarChar,64).Value=SqlProcurementFieldCommand.FixtureKind;
        if(!Equals(SqlReadCancellation.Scalar(cmd,token),2L))
            throw new SqlWriteDependencyException("Запись закупок из Excel не допущена; доступен только предпросмотр.");
    }

    // Same row bound as preview and the shared owned procurement writer.
    // The full canonical scope is still bounded before the operation is offered.
    private const int MaxOwnedSheetInvoiceRows=MaxOwnedSheetRows;

    internal static long[] RequireInvoiceCandidateIds(IReadOnlyList<SheetRow> rows,IReadOnlySet<long> admitted)
    {
        if(rows.Count is <1 or >MaxOwnedSheetInvoiceRows || admitted.Count!=rows.Count ||
            rows.Any(row=>row.PositionId is not >0) ||
            !admitted.SetEquals(rows.Select(row=>row.PositionId!.Value)))
            throw new SqlWriteDependencyException("Для ограниченной проверки счетов нужны точные ID всех строк.");
        return admitted.OrderBy(id=>id).ToArray();
    }

    internal static Dictionary<long,string> RequireOwnedInvoiceInputs(OwnedSheetPlan plan)
    {
        if(plan.Rows.Count is <1 or >MaxOwnedSheetInvoiceRows || plan.Decisions.Count!=plan.Rows.Count ||
            plan.Targets.Count!=plan.Rows.Count || plan.Suppliers.Count!=0 ||
            plan.ContractId<=0 || plan.NativeTargetProof.Length!=64 ||
            !plan.NativeTargetProof.All(Uri.IsHexDigit))
            throw new SqlWriteDependencyException("Импорт счёта требует ограниченный точный предпросмотр.");
        var targets=plan.Targets.ToDictionary(x=>x.Id);
        var inputs=new Dictionary<long,string>(plan.Rows.Count);
        var reviewed=new HashSet<long>();
        IReadOnlyList<SheetDecision>? otherFieldReview=null;
        for(var i=0;i<plan.Rows.Count;i++)
        {
            var row=plan.Rows[i];
            var preview=plan.Decisions[i];
            var invoice=row.InvoiceRef.Trim();
            // Own the exact reviewed existing row, resolved by the original
            // PlanSheet matcher. A supplied ID may never fall back to a key.
            // Never split the sheet, skip a warning, create rows or set other fields.
            if(preview.PositionId is not long id || id<=0 || preview.RowNumber!=i+2 ||
                (row.PositionId is long suppliedId && suppliedId!=id) ||
                !targets.TryGetValue(id,out var target) || target.Linked || !reviewed.Add(id) ||
                SheetKey(row.System,row.Name,row.Unit,row.Quantity)!=SheetKey(target.System,target.Name,target.Unit,target.Quantity) ||
                row.InvoiceRef.Length>128 || SheetConflicts(row.InvoiceRef,target.InvoiceRef))
                throw new SqlWriteDependencyException("Разрешено только заполнение пустых счетов по точным ID всех строк.");
            // PlanSheet marks rows with no missing invoice as UNCHANGED.
            // Retain their full reviewed evidence, not a no-op write or Undo.
            var ready=invoice.Length!=0 && string.IsNullOrWhiteSpace(target.InvoiceRef);
            if(preview.State!=(ready ? "READY" : "UNCHANGED"))
                throw new SqlWriteDependencyException("Изменился исходный состав счетов импорта.");
            var hasOtherInputs=!string.IsNullOrWhiteSpace(row.Supplier) ||
                !string.IsNullOrWhiteSpace(row.Stage) || !string.IsNullOrWhiteSpace(row.OrderRef) ||
                row.CostPrice.HasValue || row.DueDate.HasValue || !string.IsNullOrWhiteSpace(row.Replacement) ||
                !string.IsNullOrWhiteSpace(row.Note);
            if(hasOtherInputs)
            {
                // A full exported row can repeat already-matching fields.
                // Ask the legacy planner whether anything OTHER than invoice
                // would change. Do not copy its normalization/conflict rules.
                // Prepare/Validate still replan the full SQL candidate set.
                otherFieldReview ??= PlanSheet(plan.Rows.Select(r=>r with { InvoiceRef="" }).ToArray(),
                    plan.Targets,contractLocked:false);
                if(otherFieldReview[i].State!="UNCHANGED" || otherFieldReview[i].PositionId!=id)
                    throw new SqlWriteDependencyException("Строка содержит новые или конфликтующие реквизиты кроме счёта.");
            }
            // UNCHANGED rows perform no legacy UPDATE. For all READY rows,
            // even an invoice-only workbook, compare what its UPDATE would
            // write to collateral fields (not just what PlanSheet calls new).
            if(!ready) continue;
            var stage=SheetStage(target.Stage,row.Stage);
            if(stage!=target.Stage || FillSheetText(target.OrderRef,row.OrderRef)!=target.OrderRef ||
                FillSheetText(target.Replacement,row.Replacement)!=target.Replacement ||
                FillSheetText(target.Note,row.Note)!=target.Note || target.DueDate?.Date!=target.DueDate ||
                SheetSource(stage,row.Supplier)=="shop" && target.NativeSource!="shop")
                throw new SqlWriteDependencyException("Прежний импорт изменил бы соседние поля; доступен только предпросмотр.");
            inputs.Add(id,FillSheetText(target.InvoiceRef,row.InvoiceRef));
        }
        if(inputs.Count==0)
            throw new SqlWriteDependencyException("Данных для изменения нет.");
        return inputs;
    }

    internal static SqlProcurementField ClassifyOwnedSheetFill(OwnedSheetPlan plan)
    {
        var withoutDue=plan.Targets.Where(row=>row.DueDate is null).Select(row=>row.Id).ToHashSet();
        for(var i=0;i<Math.Min(plan.Rows.Count,plan.Decisions.Count);i++)
            if(plan.Rows[i].DueDate.HasValue && plan.Decisions[i].PositionId is long id && withoutDue.Contains(id))
                return SqlProcurementField.DueDate;
        if(plan.Rows.Any(row=>!string.IsNullOrWhiteSpace(row.Note)))
        {
            var blankNotes=plan.Targets.Where(row=>string.IsNullOrWhiteSpace(row.Note)).Select(row=>row.Id).ToHashSet();
            for(var i=0;i<Math.Min(plan.Rows.Count,plan.Decisions.Count);i++)
                if(!string.IsNullOrWhiteSpace(plan.Rows[i].Note) && plan.Decisions[i].PositionId is long id && blankNotes.Contains(id))
                    return SqlProcurementField.Note;
        }
        if(plan.Rows.Any(row=>!string.IsNullOrWhiteSpace(row.Replacement)))
        {
            var blanks=plan.Targets.Where(row=>string.IsNullOrWhiteSpace(row.Replacement)).Select(row=>row.Id).ToHashSet();
            for(var i=0;i<Math.Min(plan.Rows.Count,plan.Decisions.Count);i++)
                if(!string.IsNullOrWhiteSpace(plan.Rows[i].Replacement) && plan.Decisions[i].PositionId is long id && blanks.Contains(id))
                    return SqlProcurementField.Replacement;
        }
        if(plan.Rows.Any(row=>row.CostPrice.HasValue))
        {
            var blanks=plan.Targets.Where(row=>row.CostPrice is null).Select(row=>row.Id).ToHashSet();
            for(var i=0;i<Math.Min(plan.Rows.Count,plan.Decisions.Count);i++)
                if(plan.Rows[i].CostPrice.HasValue && plan.Decisions[i].PositionId is long id && blanks.Contains(id))
                    return SqlProcurementField.FactCost;
        }
        if(plan.Rows.Any(row=>!string.IsNullOrWhiteSpace(row.OrderRef)))
        {
            var blanks=plan.Targets.Where(row=>string.IsNullOrWhiteSpace(row.OrderRef)).Select(row=>row.Id).ToHashSet();
            for(var i=0;i<Math.Min(plan.Rows.Count,plan.Decisions.Count);i++)
                if(!string.IsNullOrWhiteSpace(plan.Rows[i].OrderRef) && plan.Decisions[i].PositionId is long id && blanks.Contains(id))
                    return SqlProcurementField.OrderRef;
        }
        if(plan.Rows.Any(row=>!string.IsNullOrWhiteSpace(row.Stage)))
        {
            var blanks=plan.Targets.Where(row=>row.Stage.Length==0).Select(row=>row.Id).ToHashSet();
            for(var i=0;i<Math.Min(plan.Rows.Count,plan.Decisions.Count);i++)
                if(!string.IsNullOrWhiteSpace(plan.Rows[i].Stage) && plan.Decisions[i].PositionId is long id && blanks.Contains(id))
                    return SqlProcurementField.Stage;
        }
        return plan.Suppliers.Count>0 ? SqlProcurementField.Supplier : SqlProcurementField.InvoiceRef;
    }

    private static bool CanPairSheetInvoice(SqlProcurementField field) =>
        field is SqlProcurementField.OrderRef or SqlProcurementField.DueDate or SqlProcurementField.Note or
            SqlProcurementField.FactCost or SqlProcurementField.Replacement or SqlProcurementField.Stage;

    // Two distinct workbook columns; each can fill a different exact set of rows.
    // Reuse both scalar reviewers by projecting away only the other proposed fill;
    // the full, unprojected displayed sheet is still revalidated in the transaction.
    internal static (Dictionary<long,string> Primary,Dictionary<long,string> Invoices)? ReviewPairedInvoice(
        OwnedSheetPlan plan, SqlProcurementField field)
    {
        if(!CanPairSheetInvoice(field)) return null;
        var targets=plan.Targets.ToDictionary(t=>t.Id);
        if(!plan.Rows.Any(r=>r.PositionId is long id && targets.TryGetValue(id,out var t) &&
            !string.IsNullOrWhiteSpace(r.InvoiceRef) && string.IsNullOrWhiteSpace(t.InvoiceRef))) return null;
        if(plan.Rows.Count is <1 or >32 || plan.Rows.Any(r=>r.PositionId is null) ||
            !plan.Decisions.SequenceEqual(PlanSheet(plan.Rows,plan.Targets,false)))
            throw new SqlWriteDependencyException("Проверьте точные строки и реквизиты листа.");
        OwnedSheetPlan Without(bool primary)
        {
            var rows=plan.Rows.Select(r=>!primary ? r with { InvoiceRef="" } :
                field switch
                {
                    SqlProcurementField.OrderRef => r with { OrderRef="" },
                    SqlProcurementField.Stage => r with { Stage="" },
                    SqlProcurementField.Note => r with { Note="" },
                    SqlProcurementField.FactCost => r with { CostPrice=null },
                    SqlProcurementField.Replacement => r with { Replacement="" },
                    _ => r with { DueDate=null }
                }).ToArray();
            return plan with { Rows=rows,Decisions=PlanSheet(rows,plan.Targets,false) };
        }
        var inputs=RequireOwnedSheetSingleFillInputs(Without(false),field);
        var invoices=RequireOwnedInvoiceInputs(Without(true));
        if(!inputs.Keys.Concat(invoices.Keys).ToHashSet()
                .SetEquals(plan.Decisions.Where(d=>d.State=="READY").Select(d=>d.PositionId!.Value)) ||
            field==SqlProcurementField.OrderRef && inputs.Keys.Any(id=>targets[id].OrderRef!="") ||
            field==SqlProcurementField.Note && inputs.Keys.Any(id=>targets[id].DueDate?.Date!=targets[id].DueDate) ||
            invoices.Keys.Any(id=>targets[id].InvoiceRef!="") ||
            plan.Decisions.Any(d=>d.State is not ("READY" or "UNCHANGED")))
            throw new SqlWriteDependencyException("Заполнить реквизиты можно только в точных строках с пустыми значениями.");
        return (inputs,invoices);
    }

    internal static Dictionary<long,string> RequireOwnedSheetFillInputs(OwnedSheetPlan plan, SqlProcurementField field) => field switch
    {
        SqlProcurementField.InvoiceRef => RequireOwnedInvoiceInputs(plan),
        SqlProcurementField.DueDate or SqlProcurementField.Note or SqlProcurementField.Replacement or
            SqlProcurementField.FactCost or SqlProcurementField.OrderRef or SqlProcurementField.Stage or SqlProcurementField.Supplier => RequireOwnedSheetSingleFillInputs(plan,field),
        _ => throw new SqlWriteDependencyException("Недопустимое поле импорта.")
    };

    internal static Dictionary<long,string> RequireOwnedSheetDueDateInputs(OwnedSheetPlan plan) =>
        RequireOwnedSheetSingleFillInputs(plan,SqlProcurementField.DueDate);

    private static Dictionary<long,string> RequireOwnedSheetSingleFillInputs(OwnedSheetPlan plan,SqlProcurementField field)
    {
        var note=field==SqlProcurementField.Note;
        var replacement=field==SqlProcurementField.Replacement;
        var cost=field==SqlProcurementField.FactCost;
        var order=field==SqlProcurementField.OrderRef;
        var stageOnly=field==SqlProcurementField.Stage;
        var supplier=field==SqlProcurementField.Supplier;
        var label=field switch
        {
            SqlProcurementField.Note => "примечаний",
            SqlProcurementField.Replacement => "замен",
            SqlProcurementField.FactCost => "закупочных цен",
            SqlProcurementField.OrderRef => "номеров заявок",
            SqlProcurementField.Stage => "статусов закупки",
            SqlProcurementField.Supplier => "поставщиков",
            _ => "сроков поставки"
        };
        // Only a homogeneous independently locked cohort; larger or mixed
        // sheets stay preview-only, with their original planner decisions.
        const int maxRows=32;
        if(plan.Rows.Count is <1 or >maxRows || plan.Decisions.Count!=plan.Rows.Count ||
            plan.Targets.Count!=plan.Rows.Count ||
            plan.ContractId<=0 || plan.NativeTargetProof.Length!=64 ||
            !plan.NativeTargetProof.All(Uri.IsHexDigit))
            throw new SqlWriteDependencyException($"Импорт {label} доступен для листа до 32 точных строк.");
        if(plan.Suppliers.Count!=(supplier ? 1 : 0))
            throw new SqlWriteDependencyException("Для заполнения поставщика в листе нужен один существующий поставщик; смешанные изменения не применяются.");
        var targets=plan.Targets.ToDictionary(row=>row.Id);
        var full=PlanSheet(plan.Rows,plan.Targets,contractLocked:false);
        var other=PlanSheet(plan.Rows.Select(row=>note ? row with { Note="" } :
                order ? row with { OrderRef="" } : replacement ? row with { Replacement="" } : cost ? row with { CostPrice=null } :
                    stageOnly ? row with { Stage="" } : supplier ? row with { Supplier="" } : row with { DueDate=null }).ToArray(),
            plan.Targets,contractLocked:false);
        var inputs=new Dictionary<long,string>();
        for(var i=0;i<plan.Rows.Count;i++)
        {
            var row=plan.Rows[i];
            var preview=plan.Decisions[i];
            if(preview.RowNumber!=i+2 || preview.PositionId is not long id || id<=0 ||
                !targets.TryGetValue(id,out var target) || target.Linked || ((replacement || cost || order || stageOnly || supplier) && row.PositionId!=id) ||
                full[i].PositionId!=id || full[i].State!=preview.State ||
                other[i].PositionId!=id || other[i].State!="UNCHANGED")
                throw new SqlWriteDependencyException("Лист меняет другие поля закупки или содержит неоднозначные строки.");
            if(preview.State=="UNCHANGED") continue;
            if(preview.State!="READY" || (note
                ? string.IsNullOrWhiteSpace(row.Note) || !string.IsNullOrWhiteSpace(target.Note)
                : supplier ? target.SupplierId is not null || !string.IsNullOrWhiteSpace(target.Supplier) ||
                    row.Supplier.Trim()!=plan.Suppliers[0].Name
                : stageOnly ? string.IsNullOrWhiteSpace(row.Stage) || target.Stage.Length!=0
                : order ? string.IsNullOrWhiteSpace(row.OrderRef) || !string.IsNullOrWhiteSpace(target.OrderRef)
                : replacement ? string.IsNullOrWhiteSpace(row.Replacement) || !string.IsNullOrWhiteSpace(target.Replacement)
                : cost ? row.CostPrice is null || target.CostPrice is not null
                : row.DueDate is null || target.DueDate is not null))
                throw new SqlWriteDependencyException($"Разрешено только заполнение пустых {label}.");
            // Legacy fills every writable text column on READY, even if the
            // planner saw no requested change there. Reject any such drift.
            var stage=SheetStage(target.Stage,row.Stage);
            if((!stageOnly && stage!=target.Stage) || (!order && FillSheetText(target.OrderRef,row.OrderRef)!=target.OrderRef) ||
                FillSheetText(target.InvoiceRef,row.InvoiceRef)!=target.InvoiceRef ||
                (!replacement && FillSheetText(target.Replacement,row.Replacement)!=target.Replacement) ||
                ((replacement || cost || order || stageOnly || supplier) && target.DueDate?.Date!=target.DueDate) ||
                (!note && FillSheetText(target.Note,row.Note)!=target.Note) ||
                !stageOnly && !supplier && SheetSource(stage,row.Supplier)=="shop" && target.NativeSource!="shop")
                throw new SqlWriteDependencyException("Прежний импорт изменил бы соседние поля; доступен только предпросмотр.");
            if(stageOnly) RequireOwnedSheetStage(stage,row.Supplier,target.NativeSource);
            if(supplier)
            {
                var native=target.NativeSource;
                var choice=plan.Suppliers[0];
                if(native is not ("buy" or "shop") ||
                    !SqlProcurementFieldPolicy.DesiredCompanion(SqlProcurementField.Supplier,SqlWriteValue.From(native),
                        SqlWriteValue.From(choice.Id),choice.Name).Equals(
                            SqlWriteValue.From(SheetSource(stage,row.Supplier)=="shop" ? "shop" : native)))
                    throw new SqlWriteDependencyException("Назначение меняло бы источник иначе, чем прежний импорт; доступен только предпросмотр.");
            }
            inputs.Add(id,supplier ? plan.Suppliers[0].Name : stageOnly ? stage : order ? FillSheetText(target.OrderRef,row.OrderRef) : note ? FillSheetText(target.Note,row.Note) :
                replacement ? FillSheetText(target.Replacement,row.Replacement) :
                cost ? row.CostPrice!.Value.ToString(CultureInfo.InvariantCulture) :
                row.DueDate!.Value.Date.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture));
        }
        if(inputs.Count==0)
            throw new SqlWriteDependencyException($"Нет пустых {label} для заполнения.");
        return inputs;
    }

    private static void RequireOwnedSheetStage(string stage,string supplier,string? nativeSource)
    {
        SqlWriteValue desired;
        try { desired=SqlProcurementFieldPolicy.Prepare(SqlProcurementField.Stage,stage,default); }
        catch(ArgumentException)
        {
            throw new SqlWriteDependencyException("Этот статус нельзя поставить из Excel без отдельной операции.");
        }
        // The inline writer treats «none» as blank; do not silently change
        // the legacy exact value. Movement-derived statuses are not inputs.
        if(desired.Value is not string saved || saved.Length==0 || saved!=stage || nativeSource is not ("buy" or "shop"))
            throw new SqlWriteDependencyException("Этот статус нельзя поставить из Excel без отдельной операции.");
        var source=SqlProcurementFieldPolicy.DesiredCompanion(SqlProcurementField.Stage,SqlWriteValue.From(nativeSource),desired);
        if(!source.Equals(SqlWriteValue.From(SheetSource(stage,supplier)=="shop" ? "shop" : nativeSource)))
            throw new SqlWriteDependencyException("Строка изменила бы источник поставки; доступен только предпросмотр.");
    }

    private static void RequireSameInvoiceSheet(OwnedSheetPlan displayed,OwnedSheetPlan latest)
    {
        if(displayed.ContractId!=latest.ContractId || displayed.Cursor.ProtocolEpoch!=latest.Cursor.ProtocolEpoch ||
            !displayed.Rows.SequenceEqual(latest.Rows) || !displayed.Decisions.SequenceEqual(latest.Decisions) ||
            !displayed.Targets.SequenceEqual(latest.Targets) || !displayed.Suppliers.SequenceEqual(latest.Suppliers) ||
            !string.Equals(displayed.NativeTargetProof,latest.NativeTargetProof,StringComparison.Ordinal))
            throw new SqlWriteDependencyException("Исходные значения или состав закупок изменились. Повторите предпросмотр.");
    }

    private static IReadOnlyList<SqlProcurementFieldOriginal> ReadSheetWriteOriginals(
        SqlConnection conn,SqlTransaction tx,int contract,IEnumerable<long> ids,SqlProcurementField field) =>
        SqlProcurementFieldOriginal.ReadCurrent(conn,tx,ids.OrderBy(x=>x).Select(x=>((long)contract,x)).ToArray(),
            field,schema32Fixture:true);
}

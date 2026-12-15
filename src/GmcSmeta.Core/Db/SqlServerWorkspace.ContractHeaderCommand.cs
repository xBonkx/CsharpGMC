using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // One opt-in properties shape: existing independent, unsigned parent KP.
    // Agreement, finance, form, and stage mutations remain outside this owner.
    internal sealed class SqlContractHeaderCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_contract_header";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        internal sealed record Owner(long ObjectId, string Number, string Date, long? CompanyId,
            double VatRate, string? Form, string? AnnexNumber, string? NativeNumber = null, string? NativeDate = null)
        {
            internal bool SameNative(Owner other) => this == other &&
                BitConverter.DoubleToInt64Bits(VatRate) == BitConverter.DoubleToInt64Bits(other.VatRate);
        }
        // Transaction-local collateral, not a stale displayed CAS on another
        // user's financial edits. Keep native NULLs, exact FLOAT and datetime2.
        internal sealed record NativeControls(string? SmrMode, string? M2Mode, string? TransportNote, string? KsSitePart,
            SqlWriteValue Discount, SqlWriteValue DeclaredMaterial, SqlWriteValue DeclaredTotal, SqlWriteValue StageSum,
            SqlWriteValue PnrCost, SqlWriteValue ConsumablesCost, SqlWriteValue OtherCost, SqlWriteValue ReserveCost,
            string? KpPhase, string? SourceFile, string? SourceSheet, SqlWriteValue Order, SqlWriteValue CreatedAt,
            SqlWriteValue StageNo, string? LockedBy, SqlWriteValue LockedAt);
        internal sealed record Basis(Guid Epoch, long Id, Owner Identity, ContractPropertiesRow Row,
            NativeControls? Controls = null);
        private readonly Basis original;

        private SqlContractHeaderCommand(string nonce, Basis basis, Guid operation, Guid session,
            IEnumerable<SqlWriteChange> changes) : this(nonce, basis,
                new SqlWriteIntent(operation, session, FixtureKind, changes,
                    [new(Target(basis.Id, "header_owner"), SqlWriteValue.From(SqlActSignatureCommand.Digest(basis.Identity)))],
                    protocolEpoch: basis.Epoch)) { }

        private SqlContractHeaderCommand(string nonce, Basis basis, SqlWriteIntent intent)
        {
            if (!Guid.TryParseExact(nonce, "N", out _) || basis.Epoch == Guid.Empty)
                throw new SqlWriteDependencyException("Снимок свойств КП не допущен.");
            FixtureNonce = nonce;
            original = basis;
            Intent = intent;
        }

        private static SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Contract, id, field);

        internal static SqlContractHeaderCommand? Create(string nonce, Basis basis, ContractProperties input,
            Guid operation, Guid session)
        {
            var owner = basis.Identity;
            // Do not normalize compound inputs into an apparently ordinary change.
            if (input.Kind != "kp" || input.BaseContractId.HasValue || input.AgreementId.HasValue ||
                !string.IsNullOrEmpty(input.AnnexNumber) || input.Number != owner.Number ||
                input.Date != owner.Date || input.CompanyId != owner.CompanyId ||
                input.VatRate is decimal vat && (double)vat != owner.VatRate ||
                input.Form != (owner.Form ?? ""))
                throw new SqlWriteDependencyException("Для этого режима доступны только название и примечание КП.");
            var value = NormalizeContractProperties(basis.Id, input);
            var changes = new List<SqlWriteChange>(2);
            void Add(string field, string? before, string? after)
            {
                if (!StringComparer.Ordinal.Equals(before, after))
                    changes.Add(new(Target(basis.Id, field), SqlWriteValue.From(before), SqlWriteValue.From(after)));
            }
            Add("name", basis.Row.Name, ResolveOrdinaryContractName(basis.Row.Name, value.Name));
            Add("note", basis.Row.Note, value.Note == basis.Row.Display.Note ? basis.Row.Note : value.Note);
            return changes.Count == 0 ? null : new(nonce, basis, operation, session, changes);
        }

        internal SqlContractHeaderCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation) =>
            new(FixtureNonce, original, SqlWriteUndoStep.FromConfirmed(session, Intent, result)
                .CreateInverse(operation, FixtureKind));

        internal static Basis ReadInSnapshot(SqlConnection conn, SqlTransaction tx, long id, long objectId,
            Guid epoch, CancellationToken token) =>
            Read(conn, tx, id, objectId, epoch, false, token);

        private static Basis Read(SqlConnection conn, SqlTransaction tx, long id, long objectId,
            Guid epoch, bool write, CancellationToken token)
        {
            using var cmd = new SqlCommand(
                "SELECT id FROM dbo.objects" + (write ? " WITH(HOLDLOCK)" : "") +
                " WHERE id=@object AND archived=0;" +
                "SELECT annex_number,number,[date],smr_mode,m2_mode,transport_note,ks_site_part," +
                "discount_percent,declared_material,declared_total,stage_sum,pnr_cost,consumables_cost,other_cost,reserve_cost," +
                "kp_phase,source_file,source_sheet,[order],created_at,stage_no,locked_by,locked_at FROM dbo.contracts" +
                (write ? " WITH(UPDLOCK,HOLDLOCK)" : "") +
                " WHERE id=@id AND object_id=@object AND kind=N'kp' AND locked=0 AND stage_rest=0 " +
                "AND stage_of IS NULL AND base_contract_id IS NULL AND agreement_id IS NULL " +
                "AND (annex_number IS NULL OR DATALENGTH(annex_number)=0) " +
                "AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links" +
                (write ? " WITH(HOLDLOCK)" : "") + " WHERE document_id=@id)" +
                " AND NOT EXISTS(SELECT 1 FROM dbo.meta" + (write ? " WITH(HOLDLOCK)" : "") +
                " WHERE [key]=@archive AND [value] IS NOT NULL);", conn, tx);
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@archive", SqlDbType.NVarChar, 512).Value = KpArchiveKey(id);
            string? annex, number, date;
            NativeControls controls;
            using (var cancellation = SqlReadCancellation.Register(cmd, token))
            using (var reader = SqlReadCancellation.ExecuteReader(cmd, token))
            {
                if (!reader.Read() || !reader.NextResult() || !reader.Read())
                    throw new SqlWriteDependencyException("КП или его юридическая принадлежность изменились.");
                string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
                annex = Text(0);
                number = Text(1);
                date = Text(2);
                SqlWriteValue Scalar(int i) => SqlWriteValue.From(reader.IsDBNull(i) ? null : reader.GetValue(i));
                controls = new(Text(3), Text(4), Text(5), Text(6),
                    Scalar(7), Scalar(8), Scalar(9), Scalar(10), Scalar(11), Scalar(12), Scalar(13), Scalar(14),
                    Text(15), Text(16), Text(17), Scalar(18), Scalar(19), Scalar(20), Text(21), Scalar(22));
                if (reader.Read() || reader.NextResult())
                    throw new InvalidDataException("Unexpected contract header ownership result.");
            }
            var row = ReadContractPropertiesRow(conn, tx, id, lockForWrite: write);
            if (row.Display.Id != id || row.Display.ObjectId != objectId ||
                row.Display.Kind != "kp" || row.Display.Locked || row.Display.StageOf.HasValue ||
                row.Display.BaseContractId.HasValue)
                throw new SqlWriteDependencyException("Изменился исходный владелец реквизитов КП.");
            return new(epoch, id, new(objectId, row.Display.Number, row.Display.Date,
                row.Display.CompanyId, row.Display.VatRate, row.Form, annex, number, date), row, controls);
        }

        private void RequireExact(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new ArgumentException("Expected exact contract properties intent.", nameof(intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            var scopes = new List<SqlWriteScopeRequest>();
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
            {
                scopes.Add(new(new(SqlWriteEntity.Object, original.Identity.ObjectId, role), SqlWriteLockMode.Shared));
                scopes.Add(new(new(SqlWriteEntity.Contract, original.Id, role), SqlWriteLockMode.Shared));
            }
            return new(scopes.Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);

        internal bool MatchesReadback(Basis basis, SqlWriteReceipt receipt) =>
            receipt.OperationId == Intent.OperationId && receipt.ClientSessionId == Intent.ClientSessionId &&
            receipt.RequestFingerprint == Intent.RequestFingerprint &&
            basis.Epoch == original.Epoch && basis.Id == original.Id && basis.Identity.SameNative(original.Identity) &&
            receipt.Changes.All(c => c.After.Equals(ReadField(basis, c.Target.Field)));

        internal long ObjectId => original.Identity.ObjectId;

        private static SqlWriteValue ReadField(Basis basis, string field) => SqlWriteValue.From(field switch
        {
            "name" => basis.Row.Name,
            "note" => basis.Row.Note,
            _ => throw new ArgumentException("Unexpected contract header field.", nameof(field))
        });

        internal static bool SameUnchangedDisplay(ContractInfo before, ContractInfo after)
        {
            static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);
            static long? NullableBits(double? value) => value.HasValue ? Bits(value.Value) : null;
            return (after with { Name = before.Name, Note = before.Note }) == before &&
                Bits(before.VatRate) == Bits(after.VatRate) &&
                Bits(before.SmrPercent) == Bits(after.SmrPercent) &&
                Bits(before.SmrAmount) == Bits(after.SmrAmount) &&
                Bits(before.TransportAmount) == Bits(after.TransportAmount) &&
                Bits(before.PnrAmount) == Bits(after.PnrAmount) &&
                NullableBits(before.TransportCost) == NullableBits(after.TransportCost);
        }

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: false);

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: true);

        private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
        {
            RequireExact(intent);
            var before = Read(conn, tx, original.Id, original.Identity.ObjectId, original.Epoch, true, default);
            if (!before.Identity.SameNative(original.Identity))
                throw new SqlWriteDependencyException("Исходные реквизиты КП изменились.");
            foreach (var change in intent.Changes)
            {
                var current = ReadField(before, change.Target.Field);
                if (!current.Equals(change.Expected))
                    throw new SqlWriteConflictException(new(change.Target, change.Expected, current, change.Desired, Isolated: false));
            }
            WriteContractHeaderFields(conn, tx, original.Id,
                intent.Changes.ToDictionary(c => c.Target.Field, c => c.Desired.Value, StringComparer.Ordinal));
            Log(conn, tx, "contract", original.Id, "update",
                string.Join("; ", intent.Changes.Select(c =>
                    $"{c.Target.Field}: «{c.Expected.Value ?? ""}» → «{c.Desired.Value ?? ""}»")),
                original.Id, original.Identity.ObjectId);
            // The journal payload is provisional until the exact native readback
            // also sees any effects of the journal's INSERT triggers.
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, ReadField(before, c.Target.Field), c.Desired)));
            if (record)
                SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            var after = Read(conn, tx, original.Id, original.Identity.ObjectId, original.Epoch, true, default);
            if (!after.Identity.SameNative(before.Identity) || after.Controls != before.Controls ||
                !SameUnchangedDisplay(before.Row.Display, after.Row.Display) ||
                new[] { "name", "note" }.Any(field =>
                !ReadField(after, field).Equals(intent.Changes.SingleOrDefault(c => c.Target.Field == field)?.Desired ??
                    ReadField(before, field))))
                throw new DBConcurrencyException("Проверка реквизитов КП после записи не совпала. Изменения отменены.");
            return receipt;
        }
    }
}

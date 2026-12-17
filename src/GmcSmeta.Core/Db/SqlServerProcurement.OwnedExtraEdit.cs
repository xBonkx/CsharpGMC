using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    internal sealed record ExtraEditValues(string Name, string Unit, SqlWriteValue Quantity)
    {
        internal static ExtraEditValues? FromDisplayed(BuyRow row) =>
            row.OutOfKp && row.ParentPositionId is null && row.NativeExtraQuantity is double qty
                ? new(row.Name, row.Unit, SqlWriteValue.From(qty)) : null;
    }

    internal sealed record ExtraEditOriginal(SqlWriteFeedCursor Cursor, SqlSectionIdentity Identity,
        long PositionId, long SystemId, ExtraEditValues Values);

    internal static Task<ExtraEditOriginal> CaptureOwnedExtraEditAsync(string cs, string nonce,
        ScopedBuySnapshot displayed, long position, CancellationToken token = default)
    {
        if (!displayed.WriteScope || !displayed.ProjectionAdmitted || displayed.Snapshot.Day != DateTime.Today)
            throw new SqlWriteDependencyException("Нет актуального исходного снимка закупок.");
        var row = displayed.Snapshot.Rows.SingleOrDefault(r => r.PositionId == position);
        if (row is null || row.Work || ExtraEditValues.FromDisplayed(row) is not { } expected)
            throw new SqlWriteDependencyException("Выберите корневую дополнительную закупку.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed.Cursor);
            using (var admission = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1", conn, tx))
            {
                admission.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = OwnedExtraEdit.FixtureKind;
                if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(admission, ct)) != 1)
                    throw new SqlWriteDependencyException("Изменение дополнительных закупок ещё не допущено.");
            }
            var identity = ReadExtraDeleteOwner(conn, tx, displayed.ContractId, ct);
            if (!cursor.IsCompletedContinuationOf(displayed.Cursor) || identity.ProtocolEpoch != cursor.ProtocolEpoch ||
                ReadExtraEditValues(conn, tx, displayed.ContractId, position, row.SystemId, ct) != expected)
                throw new SqlWriteDependencyException("Строка изменилась. Обновите закупки перед редактированием.");
            // The native values were proved equal to the displayed original.
            // Retain its full-list cursor: a later sparse ACK advances only the
            // observed watermark, never the untouched rows of that list.
            return new ExtraEditOriginal(displayed.Cursor, identity, position, row.SystemId, expected);
        }, token);
    }

    internal sealed record ExtraEditSideEvidence(SqlWriteValue Price, SqlWriteValue PurchasePrice,
        SqlWriteValue WorkPrice, SqlWriteValue WorkSell, SqlWriteValue WorkCost,
        SqlWriteValue CatalogId, SqlWriteValue Order);

    internal static ExtraEditSideEvidence ReadExtraEditSideEvidence(System.Data.Common.DbDataReader reader, int ordinal)
    {
        if (reader.FieldCount != ordinal + 7) throw new InvalidDataException("Нет точных реквизитов закупки.");
        SqlWriteValue Native(int offset) => SqlWriteValue.From(
            reader.IsDBNull(ordinal + offset) ? null : reader.GetValue(ordinal + offset));
        return new(Native(0), Native(1), Native(2), Native(3), Native(4), Native(5), Native(6));
    }

    private static ExtraEditValues ReadExtraEditValues(SqlConnection conn, SqlTransaction tx, int contract,
        long position, long system, CancellationToken token) =>
        ReadExtraEditRow(conn, tx, contract, position, system, token, captureSide: false).Values;

    private static (ExtraEditValues Values, ExtraEditSideEvidence? Side) ReadExtraEditRow(
        SqlConnection conn, SqlTransaction tx, int contract, long position, long system, CancellationToken token,
        bool captureSide)
    {
        var hint = tx.IsolationLevel == IsolationLevel.Snapshot ? "" : " WITH(UPDLOCK,HOLDLOCK)";
        var columns = captureSide ? ",p.price,p.purchase_price,p.work_price,p.work_sell,p.work_cost,p.catalog_item_id,p.[order]" : "";
        using var cmd = new SqlCommand("SELECT p.name,p.unit,p.qty" + columns + " FROM dbo.positions p" + hint + " " + """
            JOIN dbo.systems sy ON sy.id=p.system_id
            WHERE p.id=@position AND p.system_id=@system AND sy.contract_id=@contract
              AND p.out_of_kp=1 AND p.parent_id IS NULL AND p.stage_src IS NULL
              AND sy.stage_sys_src IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a WHERE a.position_id=p.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines a JOIN dbo.positions ch ON ch.id=a.position_id WHERE ch.parent_id=p.id)
            """, conn, tx);
        cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = position;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = system;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1) ||
            reader.GetValue(2) is not double quantity || !double.IsFinite(quantity))
            throw new SqlWriteDependencyException("Докупленная строка отсутствует, связана с КС/этапом или не имеет точных исходных данных.");
        var values = new ExtraEditValues(reader.GetString(0), reader.GetString(1), SqlWriteValue.From(quantity));
        var side = captureSide ? ReadExtraEditSideEvidence(reader, 3) : null;
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Неоднозначная исходная строка закупок.");
        return (values, side);
    }

    internal sealed class OwnedExtraEdit : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_procurement_extra_edit";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        internal long PositionId => original.PositionId;
        private readonly ExtraEditOriginal original;
        private readonly ExtraEditValues desired;
        // This is a witness of the transaction's surviving fields, not part
        // of the UI intent. The journal check consumes it once for that same
        // transaction; rollback must not retain its connection in Undo history.
        private readonly ConditionalWeakTable<SqlTransaction, ExtraEditSideEvidence> _sideEvidence = new();

        internal static OwnedExtraEdit Create(string nonce, ExtraEditOriginal original,
            string name, string unit, decimal quantity, decimal displayedQuantity, Guid operation, Guid session)
        {
            if (ValidateExtra(name, unit, quantity) is { } problem) throw new ArgumentException(problem);
            // The dialog returns trimmed text and can show a rounded quantity.
            // Keep the native original when that editor value has not changed.
            static string KeepNativeDefault(string input, string native)
            {
                var trimmed = input.Trim();
                return string.Equals(trimmed, native.Trim(), StringComparison.Ordinal) ? native : trimmed;
            }

            var values = new ExtraEditValues(KeepNativeDefault(name, original.Values.Name),
                KeepNativeDefault(unit, original.Values.Unit),
                quantity == displayedQuantity ? original.Values.Quantity : SqlWriteValue.From((double)quantity));
            return new(nonce, original, values, operation, session);
        }

        private OwnedExtraEdit(string nonce, ExtraEditOriginal original, ExtraEditValues desired, Guid operation, Guid session)
        {
            if (!Guid.TryParseExact(nonce, "N", out _) || original.Cursor.IsPartial ||
                original.Identity.ProtocolEpoch != original.Cursor.ProtocolEpoch || !original.Identity.Schema32Fixture ||
                original.Identity.Locked || original.Identity.StageOf is not null || original.PositionId <= 0 ||
                original.SystemId <= 0 || !Valid(original.Values) || !Valid(desired))
                throw new SqlWriteDependencyException("Не подтверждён точный исходный состав изменения закупки.");
            FixtureNonce = nonce;
            this.original = original;
            this.desired = desired;
            SqlWriteTarget Target(string field) => new(SqlWriteEntity.Position, original.PositionId, field);
            Intent = new(operation, session, Kind, [
                new(Target("name"), SqlWriteValue.From(original.Values.Name), SqlWriteValue.From(desired.Name)),
                new(Target("unit"), SqlWriteValue.From(original.Values.Unit), SqlWriteValue.From(desired.Unit)),
                new(Target("qty"), original.Values.Quantity, desired.Quantity)
            ], original.Identity.Dependencies().Concat([
                new SqlWriteExpectation(Target("system_id"), SqlWriteValue.From(original.SystemId)),
                new SqlWriteExpectation(Target("out_of_kp"), SqlWriteValue.From(true)),
                new SqlWriteExpectation(Target("parent_id"), SqlWriteValue.From(null)),
                new SqlWriteExpectation(Target("stage_src"), SqlWriteValue.From(null))
            ]), protocolEpoch: original.Cursor.ProtocolEpoch);
        }

        private static bool Valid(ExtraEditValues values) =>
            values.Name.Length <= 255 && values.Unit.Length <= 32 &&
            values.Quantity.Value is double quantity && double.IsFinite(quantity);

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new SqlWriteDependencyException("Требуется исходное намерение изменения закупки.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireIntent(intent);
            // Structural owners use exclusive contract fences; this local edit
            // uses the same fences shared and an exclusive position state.
            return new(original.Identity.IdentityScopes(exclusiveContract: false)
                .Append(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, original.Identity.ContractId,
                    SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared))
                .Append(new SqlWriteScopeRequest(new(SqlWriteEntity.System, original.SystemId,
                    SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared))
                .Concat(new[] { SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership }
                    .Select(role => new SqlWriteScopeRequest(new(SqlWriteEntity.Position, PositionId, role), SqlWriteLockMode.Shared)))
                .Append(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, PositionId,
                    SqlWriteScopeRole.Identity), intent.Changes.Any(c => c.Target.Field is "name" or "unit" &&
                        !c.Expected.Equals(c.Desired)) ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared))
                .Append(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, PositionId,
                    SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive))
                .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target,
                    c.Expected.Equals(c.Desired) ? SqlWriteLockMode.Shared : SqlWriteLockMode.Exclusive))));
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireIntent(intent);
            var contract = checked((int)original.Identity.ContractId);
            if (ReadExtraDeleteOwner(conn, tx, contract, default) != original.Identity)
                throw new SqlWriteDependencyException("Исходные значения или принадлежность закупки изменились.");
            var before = ReadExtraEditRow(conn, tx, contract, PositionId, original.SystemId, default, captureSide: true);
            if (before.Values != original.Values || before.Side is null)
                throw new SqlWriteDependencyException("Исходные значения или принадлежность закупки изменились.");
            _sideEvidence.Add(tx, before.Side);
            var changed = intent.Changes.Where(c => !c.Expected.Equals(c.Desired)).Select(c => c.Target.Field).ToHashSet();
            if (changed.Count != 0 && !ApplyEditExtra(conn, tx, contract, PositionId, desired.Name, desired.Unit,
                (double)desired.Quantity.Value!, ((double)desired.Quantity.Value!).ToString("R", CultureInfo.InvariantCulture), changed))
                throw new SqlWriteDependencyException("Изменение закупки не выполнено.");
            return new(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        }

        // Reuse the existing final reads after the journal INSERT, which can run
        // its own triggers. A mismatch must roll back both the edit and receipt.
        internal void VerifyTerminalEdit(SqlConnection conn, SqlTransaction tx)
        {
            if (!_sideEvidence.Remove(tx, out var before))
                throw new InvalidDataException("Нет исходных реквизитов той же транзакции.");
            var contract = checked((int)original.Identity.ContractId);
            var after = ReadExtraEditRow(conn, tx, contract, PositionId, original.SystemId, default, captureSide: true);
            if (after.Values != desired || after.Side != before ||
                ReadExtraDeleteOwner(conn, tx, contract, default) != original.Identity)
                throw new InvalidDataException("Фактические значения изменённой закупки не подтверждены.");
        }

        internal bool MatchesReadback(ScopedBuySnapshot current, Guid owner, SqlWriteExecutionResult result)
        {
            SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
            if (current.ContractId != original.Identity.ContractId || !current.Cursor.IsCompletedContinuationOf(original.Cursor))
                return false;
            var row = current.Snapshot.Rows.SingleOrDefault(r => r.PositionId == PositionId);
            return row is not null && row.SystemId == original.SystemId && ExtraEditValues.FromDisplayed(row) == desired;
        }

        internal OwnedExtraEdit CreateInverse(Guid owner, SqlWriteExecutionResult result, Guid operation)
        {
            SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
            return new(FixtureNonce, original with { Values = desired }, original.Values, operation, owner);
        }
    }
}

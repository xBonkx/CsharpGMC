using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlAreaBySystemCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_area_by_system";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal bool RectangularOnly => original.RectangularOnly;
    private readonly Original original;
    private readonly CellWriteBaseline before;
    private readonly Inverse? inverse;

    private sealed record Inverse(SqlWriteGeneratedIds.RequestIdentity Source, long[] Ids);

    private SqlAreaBySystemCommand(string nonce, Original original, Guid operation, Guid owner, Inverse? inverse)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce))
            throw new ArgumentException("Требуется привязка к S-01.", nameof(nonce));
        FixtureNonce = nonce;
        this.original = original;
        this.inverse = inverse;
        before = inverse is null ? original.Image : original.ProjectCollapsed(inverse.Ids);
        var target = new SqlWriteTarget(SqlWriteEntity.Contract, original.Identity.ContractId, "m2_mode");
        Intent = new SqlWriteIntent(operation, owner, FixtureKind,
            [new(target, SqlWriteValue.From(inverse is null ? "" : original.Mode),
                SqlWriteValue.From(inverse is null ? original.Mode : ""))],
            original.Identity.Dependencies().Append(new(
                new(SqlWriteEntity.Contract, original.Identity.ContractId, "m2_document_image"),
                SqlWriteValue.From(before.DocumentFingerprintV1()))), protocolEpoch: original.Identity.ProtocolEpoch);
    }

    internal static SqlAreaBySystemCommand Prepare(string nonce, Original original, Guid operation, Guid owner) =>
        new(nonce, original, operation, owner, null);

    internal SqlAreaBySystemCommand PrepareOwnExpand(SqlWriteExecutionResult result, Guid operation, Guid owner)
    {
        if (inverse is not null) throw new InvalidOperationException("Сначала требуется подтверждённое сворачивание.");
        if (operation == Intent.OperationId) throw new ArgumentException("Для отмены нужен новый ID операции.", nameof(operation));
        var receipt = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        var ids = ReadOwnIds(receipt.GeneratedIdentity, new(Intent));
        return new(FixtureNonce, original, operation, owner, new(new(Intent), ids));
    }

    internal SqlAreaBySystemCommand PrepareOwnRedo(SqlWriteExecutionResult result, Guid operation, Guid owner)
    {
        if (inverse is null) throw new InvalidOperationException("Сначала требуется подтверждённое разворачивание.");
        if (operation == Intent.OperationId || operation == inverse.Source.OperationId)
            throw new ArgumentException("Для повтора нужен новый ID операции.", nameof(operation));
        _ = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        // Recreate only if the exact original preimage still matches. New ID
        // values become the next protected receipt, not a restored old guess.
        return new(FixtureNonce, original, operation, owner, null);
    }

    // Existing journal resolution returns the generic receipt without its
    // generated evidence. Recover from the immutable slot, never run DML again.
    internal SqlWriteExecutionResult AttachCommittedIds(SqlConnection conn, SqlTransaction tx,
        SqlWriteExecutionResult confirmed, CancellationToken token)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, confirmed);
        if (inverse is not null) return confirmed;
        var evidence = SqlWriteGeneratedIds.Read(conn, tx, Intent, original.Groups.Count, token);
        _ = ReadOwnIds(evidence, new(Intent));
        if (receipt.GeneratedIdentity is { } emitted && !emitted.AsSpan().SequenceEqual(evidence))
            throw new SqlWriteDependencyException("Изменились подтверждённые ID м².");
        var withIds = new SqlWriteReceipt(Intent, receipt.Changes) { GeneratedIdentity = evidence };
        return new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, withIds, confirmed.AlreadyRecorded);
    }

    private long[] ReadOwnIds(byte[]? artifact, SqlWriteGeneratedIds.RequestIdentity source) =>
        SqlWriteGeneratedIds.Decode(artifact ?? throw new InvalidDataException("Нет защищённых ID свёртки м²."),
            source, FixtureNonce, original.Groups.Count);

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new(original.Identity.IdentityScopes());
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (!ReferenceEquals(Intent, intent))
            throw new ArgumentException("Требуется точная команда м².", nameof(intent));
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default))
            throw new SqlWriteDependencyException("В этой базе нет защищённого журнала состава м².");
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Свёртка м² требует точного терминального журнала состава.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent);

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        RequireCurrent(conn, tx, before);
        byte[]? created = null;
        CellWriteBaseline expected;
        if (inverse is null)
        {
            var ids = new List<long>();
            var result = SqlServerDatabase.CollapseAreaInTransaction(conn, tx, original.Identity.ContractId,
                wholeContract: false, "", original.Identity.ObjectId, original.Title,
                rectangularOnly: original.RectangularOnly, onCreatedSummary: ids.Add);
            if (!result.Saved || !result.ModeChanged || result.Groups != original.Groups.Count ||
                result.Rows != original.Groups.Sum(group => group.Rows.Count) || ids.Count != result.Groups)
                throw new SqlWriteDependencyException("Изменился исходный состав свёртки м².");
            expected = original.ProjectCollapsed(ids);
            created = SqlWriteGeneratedIds.Encode(intent, FixtureNonce, ids);
        }
        else
        {
            // Bind the inverse to the same owner's protected, acknowledged IDs.
            using var journal = new SqlCommand(SqlWriteGeneratedIds.ReadPayloadSql, conn, tx);
            var length = SqlWriteGeneratedIds.PayloadBytes(inverse.Ids.Length);
            SqlWriteGeneratedIds.BindPayloadRead(journal, inverse.Source, length);
            using (var reader = journal.ExecuteReader())
            {
                var payload = SqlWriteGeneratedIds.DecodePayloadRow(reader, length);
                if (reader.NextResult() || !ReadOwnIds(payload, inverse.Source).SequenceEqual(inverse.Ids))
                    throw new SqlWriteDependencyException("Состав собственной свёртки м² не подтверждён журналом.");
            }
            SqlServerDatabase.ExpandOwnAreaBySystemInTransaction(conn, tx, original, inverse.Ids);
            expected = original.Image;
        }

        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(x =>
            new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))) { GeneratedIdentity = created };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        RequireCurrent(conn, tx, expected);
        if (created is not null)
        {
            var stored = SqlWriteGeneratedIds.Read(conn, tx, intent, original.Groups.Count, default);
            if (stored is null || !stored.AsSpan().SequenceEqual(created))
                throw new SqlWriteDependencyException("Журнал не подтвердил точные ID м².");
        }
        return receipt;
    }

    private void RequireCurrent(SqlConnection conn, SqlTransaction tx, CellWriteBaseline expected)
    {
        var current = Original.ReadOwned(conn, tx, original.Identity.ContractId, default);
        if (current.Identity != original.Identity || !Original.MatchesImage(expected, current.Image))
            throw new SqlWriteDependencyException("КП или состав м² изменились. Обновите смету.");
    }

    internal bool MatchesReadback(Inspection observed, SqlWriteExecutionResult confirmed)
    {
        if (observed.Identity != original.Identity ||
            !SqlWriteReceipt.IsConfirmed(Intent.ClientSessionId, Intent, confirmed)) return false;
        if (inverse is not null) return Original.MatchesImage(original.Image, observed.Image);
        return Original.MatchesImage(
            original.ProjectCollapsed(ReadOwnIds(confirmed.Receipt!.GeneratedIdentity, new(Intent))), observed.Image);
    }
}

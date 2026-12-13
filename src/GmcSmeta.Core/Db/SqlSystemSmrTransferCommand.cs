using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact transfer preview for an ordinary unsigned schema28 KP.
/// Only systems with eligible work_sell rows are selected. This is not a
/// general system amount editor or permission to change financial mode.</summary>
public sealed class SqlSystemSmrTransferOriginal
{
    internal SqlTotalsArticleOriginal Identity { get; }
    internal IReadOnlyList<SqlSystemSmrTransfer.Entry> Entries { get; }
    public long ContractId => Identity.ContractId;
    public Guid ProtocolEpoch => Identity.ProtocolEpoch;
    public int Systems => Entries.Count;
    public decimal Total => decimal.Round(Entries.Sum(e => e.Amount), 2);

    private SqlSystemSmrTransferOriginal(SqlTotalsArticleOriginal identity, IReadOnlyList<SqlSystemSmrTransfer.Entry> entries)
    {
        Identity = identity;
        Entries = Array.AsReadOnly(entries.OrderBy(e => e.Id).ToArray());
    }

    internal static SqlSystemSmrTransferOriginal Read(SqlConnection conn, SqlTransaction tx,
        long contractId, CancellationToken token = default)
    {
        var (identity, entries) = SqlSystemSmrTransfer.ReadScoped(conn, tx, contractId, token);
        return new(identity, entries);
    }

    public static SqlSystemSmrTransferOriginal Capture(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        return Read(conn, tx, contractId, token);
    }

    public static Task<SqlSystemSmrTransferOriginal> CaptureAsync(string connectionString, long contractId,
        CancellationToken token = default) =>
        SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) => Capture(conn, tx, contractId, ct), token);

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach (var dependency in Identity.Dependencies([])) yield return dependency;
        yield return new(new(SqlWriteEntity.Contract, ContractId, "locked"), Identity.Locked);
        foreach (var entry in Entries)
            yield return new(new(SqlWriteEntity.System, entry.Id, "smr_transfer_amount"), SqlWriteValue.From(entry.Amount));
    }

    internal bool SameSource(SqlSystemSmrTransferOriginal other)
    {
        if (!Identity.SameIdentity(other.Identity) || Entries.Count != other.Entries.Count) return false;
        for (var i = 0; i < Entries.Count; i++)
            if (Entries[i].Id != other.Entries[i].Id || Entries[i].Amount != other.Entries[i].Amount)
                return false;
        return true;
    }
}

/// <summary>Atomic transfer of calculated work_sell sums to systems and mode.
/// Reuses the existing transfer arithmetic, common executor, FIFO and receipt
/// inverse. Same-document input is excluded while the aggregate is rechecked;
/// independent documents do not share an exclusive logical lock.</summary>
public sealed class SqlSystemSmrTransferCommand : ISqlWriteAdapter
{
    public const string CommandKind = "smr_system_transfer";
    public const string HistoryKind = "smr_system_transfer_history";
    private readonly SqlSystemSmrTransferOriginal original;
    private readonly SqlWriteScopePlan scope;
    public SqlWriteIntent Intent { get; }
    public string Kind => Intent.Kind;

    private SqlSystemSmrTransferCommand(SqlSystemSmrTransferOriginal original, SqlWriteIntent intent)
    {
        this.original = original;
        Intent = intent;
        scope = new(original.Identity.IdentityScopes().Select(s =>
            s.Key == new SqlWriteScopeKey(SqlWriteEntity.Object, original.Identity.ObjectId, SqlWriteScopeRole.State)
                ? s : s with { Mode = SqlWriteLockMode.Exclusive })
            .Concat(original.Entries.Select(e =>
                new SqlWriteScopeRequest(new(SqlWriteEntity.System, e.Id, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared)))
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    public static SqlSystemSmrTransferCommand Create(SqlSystemSmrTransferOriginal original,
        Guid operationId, Guid session, Guid atomicGroupId)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Entries.Count == 0) throw new SqlWriteDependencyException("В «Сводной» нет рассчитанных цен СМР для переноса.");
        var noOp = original.Identity.SmrMode.Equals(SqlWriteValue.From("systems")) &&
            original.Entries.All(SqlSystemSmrTransfer.LegacyUnchanged);
        var changes = original.Entries.Select(e => new SqlWriteChange(
            new(SqlWriteEntity.System, e.Id, "smr_amount"), e.Original,
            noOp ? e.Original : SqlWriteValue.From((double)e.Amount)))
            .Append(new(new(SqlWriteEntity.Contract, original.ContractId, "smr_mode"),
                original.Identity.SmrMode, SqlWriteValue.From("systems")));
        return new(original, new(operationId, session, CommandKind, changes, original.Dependencies(),
            atomicGroupId, original.ProtocolEpoch));
    }

    public SqlSystemSmrTransferCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
        => new(original, SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result).CreateInverse(operationId, HistoryKind));

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (Intent.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Exact prepared system transfer intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current = SqlSystemSmrTransferOriginal.Read(conn, tx, original.ContractId);
        if (!original.SameSource(current))
            throw new SqlWriteDependencyException("Calculated system SMR or membership changed; refresh preview.");
        var amounts = current.Entries.ToDictionary(e => e.Id, e => e.Original);
        var mode = intent.Changes.Single(c => c.Target.Entity == SqlWriteEntity.Contract);
        if (!current.Identity.SmrMode.Equals(mode.Expected))
            throw new SqlWriteConflictException(new(mode.Target, mode.Expected, current.Identity.SmrMode, mode.Desired, false));
        var writes = new List<SqlSystemSmrTransfer.Change>(amounts.Count);
        var actual = new List<SqlWriteAppliedChange>(intent.Changes.Count);
        foreach (var change in intent.Changes.Where(c => c.Target.Entity == SqlWriteEntity.System))
        {
            if (!amounts.TryGetValue(change.Target.Id, out var before))
                throw new SqlWriteDependencyException("Transfer system membership changed.");
            if (!before.Equals(change.Expected))
                throw new SqlWriteConflictException(new(change.Target, change.Expected, before, change.Desired, false));
            if (before.Equals(change.Desired)) actual.Add(new(change.Target, before, before));
            else writes.Add(new(change.Target.Id, before, change.Desired));
        }
        if (writes.Count != 0) actual.AddRange(SqlSystemSmrTransfer.Apply(conn, tx, original.ContractId, writes));
        if (mode.Expected.Equals(mode.Desired))
            actual.Add(new(mode.Target, mode.Expected, mode.Expected));
        else
            actual.Add(ApplyMode(conn, tx, mode));
        if (writes.Count != 0 || !mode.Expected.Equals(mode.Desired))
            Audit(conn, tx, intent);
        return new(intent, actual);
    }

    private SqlWriteAppliedChange ApplyMode(SqlConnection conn, SqlTransaction tx, SqlWriteChange mode)
    {
        using var cmd = new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @actual TABLE(before_mode nvarchar(8),after_mode nvarchar(8));
            UPDATE dbo.contracts SET smr_mode=@mode
                OUTPUT deleted.smr_mode,inserted.smr_mode INTO @actual
                WHERE id=@id AND object_id=@object AND locked=0 AND smr_mode=@old;
            IF @@ROWCOUNT<>1 THROW 51007,'System transfer mode changed',1;
            SELECT before_mode,after_mode FROM @actual;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
        cmd.Parameters.Add("@old", SqlDbType.NVarChar, 8).Value = mode.Expected.Value!;
        cmd.Parameters.Add("@mode", SqlDbType.NVarChar, 8).Value = mode.Desired.Value!;
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new InvalidDataException("Missing transfer mode receipt.");
        var actual = new SqlWriteAppliedChange(mode.Target, SqlWriteValue.From(r.GetString(0)), SqlWriteValue.From(r.GetString(1)));
        if (r.Read() || r.NextResult()) throw new InvalidDataException("Ambiguous transfer mode receipt.");
        return actual;
    }

    private void Audit(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        using var cmd = new SqlCommand("""
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                VALUES(@ts,@user,N'contract',@id,N'update',@details,@id,@object);
            IF @@ROWCOUNT<>1 THROW 51007,'System transfer audit incomplete',1;
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
        cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
            "SMR system transfer (" + original.Systems + "); " + intent.Kind + "; op=" + intent.OperationId.ToString("N");
        cmd.ExecuteNonQuery();
    }
}

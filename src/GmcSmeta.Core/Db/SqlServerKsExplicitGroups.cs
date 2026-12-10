using System.Data;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Persist membership in existing SQL meta storage, scoped by stable
/// agreement ID. Data, audit and global revision commit together. No DDL.</summary>
public static class SqlServerKsExplicitGroups
{
    private static string Key(long agreementId) => $"ks3_explicit:v1:{agreementId}";

    private static string OrderKey(long agreementId) => $"ks3_act_order:v1:{agreementId}";

    internal static Dictionary<string, long[]> ReadActOrder(SqlConnection conn, SqlTransaction? tx,
        long agreementId, CancellationToken token = default)
    {
        using var cmd = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=@key", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = OrderKey(agreementId);
        var raw = SqlReadCancellation.Scalar(cmd, token);
        if (raw is null or DBNull) return new Dictionary<string, long[]>(StringComparer.Ordinal);
        return JsonSerializer.Deserialize<Dictionary<string, long[]>>(Convert.ToString(raw, CultureInfo.InvariantCulture)!)
            ?? throw new InvalidOperationException("Не удалось прочитать порядок КС-2.");
    }

    public static SqlServerDatabase.SaveResult SaveActOrder(string connectionString, long documentId,
        string number, long[] ids, string expectedRevision, SqlServerKsContractScope.Scope? originalScope = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrWhiteSpace(rev) || (rev != expectedRevision && originalScope is null))
            return SqlServerDatabase.SaveResult.Fail("КС изменились. Обновите список.", rev ?? expectedRevision);
        if (AgreementId(conn, tx, documentId) is not long agreementId)
            return SqlServerDatabase.SaveResult.Fail("Нет действующего юридического договора.", rev);
        var scope = SqlServerKsContractScope.Read(conn, documentId, rehearsalSchema: 31, transaction: tx);
        if (originalScope is not null &&
            (originalScope.Revision != expectedRevision || originalScope.SelectedDocumentId != documentId ||
             (rev != expectedRevision && !SqlServerKsContractScope.MatchesGroupWrite(originalScope, scope))))
            return SqlServerDatabase.SaveResult.Fail("Изменились КС или связанные документы именно этого договора. Обновите список.", rev);
        var ownership = SqlServerKsContractScope.ReadLegalOwnership(conn, scope, transaction: tx)
            ?? throw new InvalidOperationException("Нет юридической привязки.");
        KsLegalScopePolicy.RequireOverview(scope, ownership);
        var group = KsWorkspaceProjection.Build(scope.Acts).SingleOrDefault(g => g.Key == number);
        if (group is null || ids.Length < 2 || ids.Length != group.Acts.Count ||
            ids.Distinct().Count() != ids.Length || !group.Acts.Select(a => a.Id).ToHashSet().SetEquals(ids))
            return SqlServerDatabase.SaveResult.Fail("Состав КС-3 изменился.", rev);
        if (ValidateMembers(conn, tx, agreementId, group.Acts) is { } error)
            return SqlServerDatabase.SaveResult.Fail(error, rev);
        var stored = ReadActOrder(conn, tx, agreementId);
        stored[number] = ids.ToArray();
        using (var write = new SqlCommand("UPDATE dbo.meta SET [value]=@value WHERE [key]=@key; " +
            "IF @@ROWCOUNT=0 INSERT dbo.meta ([key],[value]) VALUES (@key,@value);", conn, tx))
        {
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = OrderKey(agreementId);
            write.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(stored);
            write.ExecuteNonQuery();
        }
        using (var log = new SqlCommand("INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@ts,@user,N'act',@id,N'ks3_order',@details,@doc)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", ids[0]);
            log.Parameters.AddWithValue("@doc", documentId);
            log.Parameters.AddWithValue("@details", $"Порядок КС-2 в КС-3 № {number}: {string.Join(", ", ids)}");
            log.ExecuteNonQuery();
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated);
    }

    private static string OptionalDeductionsKey(long agreementId) => $"ks3_optional_deductions:v1:{agreementId}";

    // Only acts created with the new policy default to no deductions on R4.
    // The marker is independent of group membership and never renumbers an act.
    internal static HashSet<long> ReadOptionalDeductionsActIds(SqlConnection conn, SqlTransaction? tx,
        long agreementId, CancellationToken token = default)
    {
        using var cmd = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=@key", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = OptionalDeductionsKey(agreementId);
        var raw = SqlReadCancellation.Scalar(cmd, token);
        if (raw is null or DBNull) return new HashSet<long>();
        var ids = JsonSerializer.Deserialize<HashSet<long>>(Convert.ToString(raw, CultureInfo.InvariantCulture)!)
            ?? throw new InvalidOperationException("Не удалось прочитать настройки удержаний КС-3.");
        if (ids.Any(id => id <= 0))
            throw new InvalidOperationException("Повреждены настройки удержаний КС-3.");
        return ids;
    }

    internal static void MarkOptionalDeductionsAct(SqlConnection conn, SqlTransaction tx, long contractId, long actId)
    {
        if (AgreementId(conn, tx, contractId) is not long agreementId) return;
        var ids = ReadOptionalDeductionsActIds(conn, tx, agreementId);
        if (!ids.Add(actId)) return;
        using var cmd = new SqlCommand("UPDATE dbo.meta SET [value]=@value WHERE [key]=@key; " +
            "IF @@ROWCOUNT=0 INSERT dbo.meta ([key],[value]) VALUES (@key,@value);", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = OptionalDeductionsKey(agreementId);
        cmd.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(ids.OrderBy(id => id).ToArray());
        cmd.ExecuteNonQuery();
    }

    internal static long? AgreementId(SqlConnection conn, SqlTransaction? tx, long contractId,
        CancellationToken token = default)
    {
        if (!SqlServerAgreements.Enabled(conn, tx, token)) return null;
        using var cmd = new SqlCommand("SELECT a.id FROM dbo.contracts c JOIN dbo.agreements a " +
            "ON a.id=c.agreement_id AND a.object_id=c.object_id AND a.archived=0 WHERE c.id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        var value = SqlReadCancellation.Scalar(cmd, token);
        return value is null || value is DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    internal static KsExplicitGroups Read(SqlConnection conn, SqlTransaction? tx, long agreementId,
        CancellationToken token = default)
    {
        using var cmd = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=@key", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = Key(agreementId);
        var value = SqlReadCancellation.Scalar(cmd, token);
        if (value is null || value is DBNull) return KsExplicitGroups.Empty;
        var json = Convert.ToString(value, CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(json))
            throw new InvalidOperationException("Пустая запись состава КС-3.");
        return JsonSerializer.Deserialize<KsExplicitGroups>(json)
            ?? throw new InvalidOperationException("Не удалось прочитать состав КС-3.");
    }

    internal static KsExplicitGroups ForDocument(SqlConnection conn, SqlTransaction tx, long contractId) =>
        SqlServerAgreements.DocumentAgreementId(conn, contractId, tx) is long id
            ? Read(conn, tx, id) : KsExplicitGroups.Empty;

    internal static void RequireDocumentCanBeRemoved(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        if (ForDocument(conn, tx, contractId).Groups.Any(g => g.Members.Any(m => m.ContractId == contractId)))
            throw new InvalidOperationException("Документ содержит КС-2 сохранённой КС-3. Сначала разъедините группу.");
    }

    public static SqlServerDatabase.SaveResult Save(string connectionString, long documentId,
        IReadOnlyCollection<long> selectedIds, string number, string expectedRevision,
        SqlServerKsContractScope.Scope? originalScope = null) =>
        Write(connectionString, documentId, selectedIds, number, expectedRevision, dissolve: false, originalScope: originalScope);

    public static SqlServerDatabase.SaveResult Dissolve(string connectionString, long documentId,
        IReadOnlyCollection<long> selectedIds, string number, string expectedRevision,
        SqlServerKsContractScope.Scope? originalScope = null) =>
        Write(connectionString, documentId, selectedIds, number, expectedRevision, dissolve: true, originalScope: originalScope);

    public static SqlServerDatabase.SaveResult Reassign(string connectionString, long documentId,
        IReadOnlyCollection<long> selectedIds, string from, string to, bool rename, string expectedRevision, DateTime? date = null,
        SqlServerKsContractScope.Scope? originalScope = null) =>
        Write(connectionString, documentId, selectedIds, to, expectedRevision,
            dissolve: false, from: from, rename: rename, date: date, originalScope: originalScope);

    private static SqlServerDatabase.SaveResult Write(string connectionString, long documentId,
        IReadOnlyCollection<long> selectedIds, string number, string expectedRevision, bool dissolve, string? from = null, bool rename = false, DateTime? date = null,
        SqlServerKsContractScope.Scope? originalScope = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        // Detect compatibility before a local transaction starts.
        if (!SqlServerAgreements.Enabled(conn))
            return SqlServerDatabase.SaveResult.Fail("Для постоянной КС-3 нужна схема с юридическими договорами (32).", expectedRevision);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrWhiteSpace(rev) || (rev != expectedRevision && originalScope is null))
            return SqlServerDatabase.SaveResult.Fail("КС изменились. Обновите список.", rev ?? expectedRevision);
        if (AgreementId(conn, tx, documentId) is not long agreementId)
            return SqlServerDatabase.SaveResult.Fail("Нет действующего юридического договора.", rev);
        var scope = SqlServerKsContractScope.Read(conn, documentId, rehearsalSchema: 31, transaction: tx);
        if (originalScope is not null &&
            (originalScope.Revision != expectedRevision || originalScope.SelectedDocumentId != documentId ||
             (rev != expectedRevision && !SqlServerKsContractScope.MatchesGroupWrite(originalScope, scope))))
            return SqlServerDatabase.SaveResult.Fail("Изменились КС или связанные документы именно этого договора. Обновите список.", rev);
        var ownership = SqlServerKsContractScope.ReadLegalOwnership(conn, scope, transaction: tx)
            ?? throw new InvalidOperationException("Нет юридической привязки.");
        KsLegalScopePolicy.RequireOverview(scope, ownership);
        var ids = selectedIds.ToArray();
        var proposed = from is not null ? scope.ExplicitGroups.Reassign(scope, from, number, ids, rename, date)
            : dissolve ? scope.ExplicitGroups.Dissolve(scope, ids, number)
            : scope.ExplicitGroups.Merge(scope, ids, number);
        // Validate every member under the transaction, including locks and
        // archived objects. The global revision serializes other C# writes.
        var selected = scope.Acts.Where(a => ids.Contains(a.Id) ||
            (from is not null && (KsWorkspaceProjection.GroupKey(a) == from ||
                KsWorkspaceProjection.GroupKey(a) == number))).ToArray();
        if (ValidateMembers(conn, tx, agreementId, selected) is { } error)
            return SqlServerDatabase.SaveResult.Fail(error, rev);
        WriteLedger(conn, tx, agreementId, proposed);
        using (var log = new SqlCommand("INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@ts,@user,N'act',@id,N'ks3_group',@details,@doc)", conn, tx))
        {
            log.Parameters.AddWithValue("@ts", DateTime.Now);
            log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id", selected[0].Id);
            log.Parameters.AddWithValue("@doc", documentId);
            log.Parameters.AddWithValue("@details", $"{(from is not null ? $"Перенос/переименование из КС-3 № {from}" : dissolve ? "Разъединение" : "Объединение")} КС-3 № {number}: КС-2 ID {string.Join(", ", ids)}; договор ID {agreementId}");
            log.ExecuteNonQuery();
        }
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit(); // on uncertain outcome the caller must read back, never retry
        return new SqlServerDatabase.SaveResult(true, null, updated);
    }

    public static SqlServerDatabase.SaveResult SaveDeductions(string connectionString, long documentId,
        string number, IReadOnlyCollection<long> ids, Ks3Deductions deductions, string expectedRevision,
        SqlServerKsContractScope.Scope? originalScope = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrWhiteSpace(rev) || (rev != expectedRevision && originalScope is null))
            return SqlServerDatabase.SaveResult.Fail("КС изменились. Обновите список.", rev ?? expectedRevision);
        if (AgreementId(conn, tx, documentId) is not long agreementId)
            return SqlServerDatabase.SaveResult.Fail("Нет действующего юридического договора.", rev);
        var scope = SqlServerKsContractScope.Read(conn, documentId, rehearsalSchema: 31, transaction: tx);
        if (originalScope is not null &&
            (originalScope.Revision != expectedRevision || originalScope.SelectedDocumentId != documentId ||
             (rev != expectedRevision && !SqlServerKsContractScope.MatchesGroupWrite(originalScope, scope))))
            return SqlServerDatabase.SaveResult.Fail("Изменились КС или связанные документы именно этого договора. Обновите список.", rev);
        var ownership = SqlServerKsContractScope.ReadLegalOwnership(conn, scope, transaction: tx)
            ?? throw new InvalidOperationException("Нет юридической привязки.");
        KsLegalScopePolicy.RequireOverview(scope, ownership);
        var proposed = scope.ExplicitGroups.WithDeductions(scope, number, ids, deductions);
        var selected = scope.Acts.Where(a => ids.Contains(a.Id)).ToArray();
        if (ValidateMembers(conn, tx, agreementId, selected) is { } error)
            return SqlServerDatabase.SaveResult.Fail(error, rev);
        WriteLedger(conn, tx, agreementId, proposed);
        using var log = new SqlCommand("INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@ts,@user,N'act',@id,N'ks3_deductions',@details,@doc)", conn, tx);
        log.Parameters.AddWithValue("@ts", DateTime.Now);
        log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
        log.Parameters.AddWithValue("@id", selected[0].Id);
        log.Parameters.AddWithValue("@doc", documentId);
        log.Parameters.AddWithValue("@details", $"КС-3 № {number}: аванс {deductions.Advance:0.00}; гарантия {deductions.Warranty:0.00}");
        log.ExecuteNonQuery();
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated);
    }

    private static string? ValidateMembers(SqlConnection conn, SqlTransaction tx, long agreementId,
        IEnumerable<SqlServerActs.ActInfo> selected)
    {
        foreach (var act in selected)
        {
            using var guard = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK) " +
                "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id " +
                "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
                "JOIN dbo.agreements ag WITH (HOLDLOCK) ON ag.id=c.agreement_id AND ag.object_id=o.id " +
                "WHERE a.id=@act AND c.id=@doc AND ag.id=@agreement AND ag.archived=0 " +
                "AND a.signed=0 AND ISNULL(c.stage_rest,0)=0 AND ISNULL(o.archived,0)=0", conn, tx);
            guard.Parameters.Add("@act", SqlDbType.BigInt).Value = act.Id;
            guard.Parameters.Add("@doc", SqlDbType.BigInt).Value = act.ContractId;
            guard.Parameters.Add("@agreement", SqlDbType.BigInt).Value = agreementId;
            if (SqlInteger.RequireInt64(guard.ExecuteScalar()) != 1)
                return "Один из актов подписан, заблокирован или относится к другому договору.";
            if (!SqlServerActs.ActLinesMatchContract(conn, tx, act.Id, act.ContractId))
                return "В акте есть чужие или повторяющиеся позиции.";
        }
        return null;
    }

    private static void WriteLedger(SqlConnection conn, SqlTransaction tx, long agreementId, KsExplicitGroups proposed)
    {
        using (var write = new SqlCommand("UPDATE dbo.meta SET [value]=@value WHERE [key]=@key; " +
            "IF @@ROWCOUNT=0 INSERT dbo.meta ([key],[value]) VALUES (@key,@value);", conn, tx))
        {
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = Key(agreementId);
            write.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(proposed);
            write.ExecuteNonQuery();
        }
    }

    internal sealed record DraftDeletionPlan(long AgreementId, SqlServerKsContractScope.Scope Before,
        KsExplicitGroups Proposed);

    internal static DraftDeletionPlan PrepareDraftDeletion(SqlConnection conn, SqlTransaction tx,
        long contractId, long actId)
    {
        if (AgreementId(conn, tx, contractId) is not long agreementId)
            throw new InvalidOperationException("Нет действующего юридического договора.");
        var scope = SqlServerKsContractScope.Read(conn, contractId, rehearsalSchema: 31, transaction: tx);
        var ownership = SqlServerKsContractScope.ReadLegalOwnership(conn, scope, transaction: tx)
            ?? throw new InvalidOperationException("Нет юридической привязки.");
        KsLegalScopePolicy.RequireOverview(scope, ownership);
        var group = scope.ExplicitGroups.Groups.SingleOrDefault(g =>
            g.Members.Any(m => m.ActId == actId && m.ContractId == contractId))
            ?? throw new InvalidOperationException("Состав КС-3 изменился.");
        var selected = scope.Acts.Where(a => group.Members.Any(m => m.ActId == a.Id)).ToArray();
        if (ValidateMembers(conn, tx, agreementId, selected) is { } error)
            throw new InvalidOperationException(error);
        return new DraftDeletionPlan(agreementId, scope, scope.ExplicitGroups.RemoveDraft(scope, actId, contractId));
    }

    internal static void PersistDraftDeletion(SqlConnection conn, SqlTransaction tx,
        long contractId, long actId, DraftDeletionPlan plan)
    {
        WriteLedger(conn, tx, plan.AgreementId, plan.Proposed);
        var order = ReadActOrder(conn, tx, plan.AgreementId);
        var changed = false;
        foreach (var key in order.Keys.ToArray())
        {
            if (order[key] is not { } ids || !ids.Contains(actId)) continue;
            var remaining = ids.Where(id => id != actId).ToArray();
            if (remaining.Length < 2) order.Remove(key);
            else order[key] = remaining;
            changed = true;
        }
        if (changed)
        {
            using var write = new SqlCommand("UPDATE dbo.meta SET [value]=@value WHERE [key]=@key", conn, tx);
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = OrderKey(plan.AgreementId);
            write.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(order);
            write.ExecuteNonQuery();
        }
        var optional = ReadOptionalDeductionsActIds(conn, tx, plan.AgreementId);
        if (optional.Remove(actId))
        {
            using var write = new SqlCommand("UPDATE dbo.meta SET [value]=@value WHERE [key]=@key", conn, tx);
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = OptionalDeductionsKey(plan.AgreementId);
            write.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(optional.OrderBy(id => id).ToArray());
            write.ExecuteNonQuery();
        }
        var after = SqlServerKsContractScope.Read(conn, contractId, rehearsalSchema: 31, transaction: tx);
        if (after.Acts.Any(a => a.Id == actId) ||
            !plan.Before.Acts.Where(a => a.Id != actId).Select(a => a.Id).ToHashSet().SetEquals(after.Acts.Select(a => a.Id)))
            throw new InvalidOperationException("Состав актов после удаления не подтверждён.");
        KsExplicitGroups.RequireSignedHistoryUnchanged(plan.Before, after);
    }

    internal sealed record DraftTransferPlan(long AgreementId, SqlServerKsContractScope.Scope Before,
        KsExplicitGroups Proposed);

    internal static DraftTransferPlan PrepareDraftTransfer(SqlConnection conn, SqlTransaction tx,
        long contractId, long actId, SqlServerActs.ActDraftEdit edit)
    {
        if (AgreementId(conn, tx, contractId) is not long agreementId)
            throw new InvalidOperationException("Для привязки КС-3 нужен юридический договор.");
        var scope = SqlServerKsContractScope.Read(conn, contractId, rehearsalSchema: 31, transaction: tx);
        var ownership = SqlServerKsContractScope.ReadLegalOwnership(conn, scope, transaction: tx)
            ?? throw new InvalidOperationException("Нет юридической привязки.");
        KsLegalScopePolicy.RequireOverview(scope, ownership);
        if (!scope.Acts.Any(a => a.Id == actId && a.ContractId == contractId))
            throw new InvalidOperationException("КС-2 относится к другому документу.");
        var move = edit.GroupTransfer!;
        var proposed = scope.ExplicitGroups.PlanDraftTransfer(scope, actId, edit);
        var selected = scope.Acts.Where(a => KsWorkspaceProjection.GroupKey(a) == move.From ||
            KsWorkspaceProjection.GroupKey(a) == move.To);
        if (ValidateMembers(conn, tx, agreementId, selected) is { } error)
            throw new InvalidOperationException(error);
        return new DraftTransferPlan(agreementId, scope, proposed);
    }

    internal static void PersistDraftTransfer(SqlConnection conn, SqlTransaction tx,
        long contractId, long actId, SqlServerActs.Ks3Transfer move, DraftTransferPlan plan)
    {
        WriteLedger(conn, tx, plan.AgreementId, plan.Proposed);
        var after = SqlServerKsContractScope.Read(conn, contractId, rehearsalSchema: 31, transaction: tx);
        if (!after.Acts.Any(a => a.Id == actId && a.ContractId == contractId &&
            KsWorkspaceProjection.GroupKey(a) == move.To))
            throw new InvalidOperationException("Привязка КС-3 не подтверждена.");
        KsExplicitGroups.RequireSignedHistoryUnchanged(plan.Before, after);
        using var log = new SqlCommand("INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@ts,@user,N'act',@id,N'ks3_group',@details,@doc)", conn, tx);
        log.Parameters.AddWithValue("@ts", DateTime.Now);
        log.Parameters.AddWithValue("@user", ChangeLog.CurrentUser);
        log.Parameters.AddWithValue("@id", actId);
        log.Parameters.AddWithValue("@doc", contractId);
        log.Parameters.AddWithValue("@details", $"КС-2 ID {actId}: КС-3 № {move.From} → № {move.To}");
        log.ExecuteNonQuery();
    }
}

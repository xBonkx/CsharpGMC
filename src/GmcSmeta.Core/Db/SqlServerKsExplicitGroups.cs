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
    internal static string Key(long agreementId) => $"ks3_explicit:v1:{agreementId}";

    internal static string OrderKey(long agreementId) => $"ks3_act_order:v1:{agreementId}";

    internal static Dictionary<string, long[]> ReadActOrder(SqlConnection conn, SqlTransaction? tx,
        long agreementId, CancellationToken token = default)
    {
        return ParseOrder(ReadMeta(conn,tx,OrderKey(agreementId),token));
    }

    internal static Dictionary<string,long[]> ParseOrder(string? json) => json is null
        ? new(StringComparer.Ordinal)
        : JsonSerializer.Deserialize<Dictionary<string,long[]>>(json)
          ?? throw new InvalidOperationException("Не удалось прочитать порядок КС-2.");

    internal static string? ReadMeta(SqlConnection conn,SqlTransaction? tx,string key,CancellationToken token=default)
    {
        using var cmd=new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=@key",conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,512).Value=key;
        var raw=SqlReadCancellation.Scalar(cmd,token);
        return raw is null or DBNull ? null : Convert.ToString(raw,CultureInfo.InvariantCulture);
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
        GroupPlan plan;
        try { plan=Plan(scope,GroupOperation.Order,number,ids,order:ParseOrder(scope.Storage?.Order)); }
        catch(InvalidOperationException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message,rev); }
        if(ApplyPlan(conn,tx,agreementId,documentId,plan) is { } error)
            return SqlServerDatabase.SaveResult.Fail(error,rev);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated);
    }

    internal static string OptionalDeductionsKey(long agreementId) => $"ks3_optional_deductions:v1:{agreementId}";

    // Only acts created with the new policy default to no deductions on R4.
    // The marker is independent of group membership and never renumbers an act.
    internal static HashSet<long> ReadOptionalDeductionsActIds(SqlConnection conn, SqlTransaction? tx,
        long agreementId, CancellationToken token = default) =>
        ParseOptionalDeductions(ReadMeta(conn, tx, OptionalDeductionsKey(agreementId), token));

    // The caller may already hold the exact raw meta value; parse it without
    // a second query and keep the original text for the storage witness.
    internal static HashSet<long> ParseOptionalDeductions(string? raw)
    {
        if (raw is null) return new HashSet<long>();
        var ids = JsonSerializer.Deserialize<HashSet<long>>(raw)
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
        CancellationToken token = default) =>
        ParseLedger(ReadMeta(conn,tx,Key(agreementId),token));

    internal static KsExplicitGroups ParseLedger(string? json)
    {
        if(json is null) return KsExplicitGroups.Empty;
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
        var plan=Plan(scope,from is not null ? GroupOperation.Reassign :
            dissolve ? GroupOperation.Dissolve : GroupOperation.Merge,number,selectedIds,from,rename,date);
        if(ApplyPlan(conn,tx,agreementId,documentId,plan) is { } error)
            return SqlServerDatabase.SaveResult.Fail(error,rev);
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
        var plan=Plan(scope,GroupOperation.Deductions,number,ids,deductions:deductions);
        if(ApplyPlan(conn,tx,agreementId,documentId,plan) is { } error)
            return SqlServerDatabase.SaveResult.Fail(error,rev);
        var updated = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, updated);
    }

    internal enum GroupOperation { Merge,Dissolve,Reassign,Order,Deductions }
    internal sealed record GroupPlan(string Key,string Field,string Json,
        SqlServerActs.ActInfo[] Members,string Action,string Details);

    // One business planner for the legacy and scoped paths. The caller
    // supplies the original, coherent legal projection and stored order.
    internal static GroupPlan Plan(SqlServerKsContractScope.Scope scope,GroupOperation operation,
        string number,IReadOnlyCollection<long> ids,string? from=null,bool rename=false,DateTime? date=null,
        Ks3Deductions? deductions=null,Dictionary<string,long[]>? order=null)
    {
        var agreementId=scope.LegalAgreementId ?? throw new InvalidOperationException("Нет юридической привязки.");
        var selectedIds=ids.ToArray();
        if(selectedIds.Length==0 || selectedIds.Distinct().Count()!=selectedIds.Length)
            throw new InvalidOperationException("Состав КС-3 изменился.");
        var set=selectedIds.ToHashSet();
        var selected=scope.Acts.Where(a=>set.Contains(a.Id) ||
            operation==GroupOperation.Reassign &&
            (KsWorkspaceProjection.GroupKey(a)==from || KsWorkspaceProjection.GroupKey(a)==number)).ToArray();
        if(operation==GroupOperation.Order)
        {
            var group=KsWorkspaceProjection.Build(scope.Acts).SingleOrDefault(g=>g.Key==number);
            if(group is null || selectedIds.Length<2 || selectedIds.Length!=group.Acts.Count ||
                group.Acts.Any(a=>a.Signed) ||
                !group.Acts.Select(a=>a.Id).ToHashSet().SetEquals(set))
                throw new InvalidOperationException("КС-3 подписана или её состав изменился.");
            scope.ExplicitGroups.RequireExactProjectedMembership(group.Acts.ToArray());
            var stored=new Dictionary<string,long[]>(order ?? throw new ArgumentNullException(nameof(order)),
                StringComparer.Ordinal) { [number]=selectedIds };
            var byId=group.Acts.ToDictionary(a=>a.Id);
            return new(OrderKey(agreementId),"ks3_act_order",JsonSerializer.Serialize(stored),
                selectedIds.Select(id=>byId[id]).ToArray(),"ks3_order",
                $"Порядок КС-2 в КС-3 № {number}: {string.Join(", ",selectedIds)}");
        }
        var proposed=operation switch
        {
            GroupOperation.Merge=>scope.ExplicitGroups.Merge(scope,selectedIds,number),
            GroupOperation.Dissolve=>scope.ExplicitGroups.Dissolve(scope,selectedIds,number),
            GroupOperation.Reassign=>scope.ExplicitGroups.Reassign(scope,
                from ?? throw new ArgumentNullException(nameof(from)),number,selectedIds,rename,date),
            GroupOperation.Deductions=>scope.ExplicitGroups.WithDeductions(scope,number,selectedIds,
                deductions ?? throw new ArgumentNullException(nameof(deductions))),
            _=>throw new ArgumentOutOfRangeException(nameof(operation))
        };
        var description=operation switch
        {
            GroupOperation.Reassign=>$"Перенос/переименование из КС-3 № {from}",
            GroupOperation.Dissolve=>"Разъединение",
            _=>"Объединение"
        };
        var detail=operation==GroupOperation.Deductions
            ? $"КС-3 № {number}: аванс {deductions!.Advance:0.00}; гарантия {deductions.Warranty:0.00}"
            : $"{description} КС-3 № {number}: КС-2 ID {string.Join(", ",selectedIds)}; договор ID {agreementId}";
        return new(Key(agreementId),"ks3_explicit",JsonSerializer.Serialize(proposed),selected,
            operation==GroupOperation.Deductions?"ks3_deductions":"ks3_group",detail);
    }

    internal static string? ApplyPlan(SqlConnection conn,SqlTransaction tx,long agreementId,long documentId,GroupPlan plan)
    {
        if(plan.Members.Length==0) throw new InvalidOperationException("Нет участников КС-3.");
        if(ValidateMembers(conn,tx,agreementId,plan.Members) is { } error) return error;
        WriteMeta(conn,tx,plan.Key,plan.Json);
        WriteGroupAudit(conn,tx,documentId,plan.Members[0].Id,plan.Action,plan.Details);
        return null;
    }

    internal static void WriteGroupAudit(SqlConnection conn,SqlTransaction tx,long documentId,long actId,string action,string details)
    {
        using var log=new SqlCommand("INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) "+
            "VALUES (@ts,@user,N'act',@id,@action,@details,@doc)",conn,tx);
        log.Parameters.AddWithValue("@ts",DateTime.Now);
        log.Parameters.AddWithValue("@user",ChangeLog.CurrentUser);
        log.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
        log.Parameters.Add("@doc",SqlDbType.BigInt).Value=documentId;
        log.Parameters.Add("@action",SqlDbType.NVarChar,32).Value=action;
        log.Parameters.Add("@details",SqlDbType.NVarChar,-1).Value=details;
        if(SqlDmlCount.Execute(log)!=1) throw new InvalidDataException("Журнал КС-3 не подтверждён.");
    }

    private static string? ValidateMembers(SqlConnection conn, SqlTransaction tx, long agreementId,
        IEnumerable<SqlServerActs.ActInfo> selected)
    {
        // Validate the same member/line predicates in bounded sets, not two
        // round trips per act. Existing row locks and exact membership remain.
        foreach(var batch in selected.OrderBy(a=>a.Id).Chunk(128))
        {
            var values=string.Join(",",batch.Select((_,i)=>$"(@act{i},@doc{i})"));
            var invalid=SqlServerActs.InvalidActLinesPredicate.Replace("@act","a.id",StringComparison.Ordinal)
                .Replace("@cid","a.contract_id",StringComparison.Ordinal);
            using var guard=new SqlCommand("SELECT COUNT_BIG(*) FROM (VALUES "+values+") wanted(act_id,doc_id) "+
                "JOIN dbo.acts a WITH (UPDLOCK,HOLDLOCK) ON a.id=wanted.act_id AND a.contract_id=wanted.doc_id "+
                "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id "+
                "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id "+
                "JOIN dbo.agreements ag WITH (HOLDLOCK) ON ag.id=c.agreement_id AND ag.object_id=o.id "+
                "WHERE ag.id=@agreement AND ag.archived=0 AND a.signed=0 AND ISNULL(c.stage_rest,0)=0 "+
                "AND ISNULL(o.archived,0)=0 AND NOT ("+invalid+")",conn,tx);
            guard.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreementId;
            for(var i=0;i<batch.Length;i++)
            {
                guard.Parameters.Add("@act"+i,SqlDbType.BigInt).Value=batch[i].Id;
                guard.Parameters.Add("@doc"+i,SqlDbType.BigInt).Value=batch[i].ContractId;
            }
            if(SqlInteger.RequireInt64(guard.ExecuteScalar())!=batch.Length)
                return "Один из актов подписан, заблокирован, содержит чужие/повторяющиеся позиции или относится к другому договору.";
        }
        return null;
    }

    private static void WriteLedger(SqlConnection conn,SqlTransaction tx,long agreementId,KsExplicitGroups proposed) =>
        WriteMeta(conn,tx,Key(agreementId),JsonSerializer.Serialize(proposed));

    // The existing per-agreement metadata, not meta.rev. Exact DML evidence
    // works with the installed NOCOUNT guard triggers, including absent keys.
    internal static void WriteMeta(SqlConnection conn,SqlTransaction tx,string key,string? json)
    {
        using var write=new SqlCommand(json is null ? "DELETE FROM dbo.meta WHERE [key]=@key; SELECT CONVERT(int,@@ROWCOUNT);" :
            "UPDATE dbo.meta SET [value]=@value WHERE [key]=@key; DECLARE @n int=@@ROWCOUNT; "+
            "IF @n=0 BEGIN INSERT dbo.meta ([key],[value]) VALUES (@key,@value); SET @n=@@ROWCOUNT; END; SELECT @n;",conn,tx);
        write.Parameters.Add("@key",SqlDbType.NVarChar,512).Value=key;
        if(json is not null) write.Parameters.Add("@value",SqlDbType.NVarChar,-1).Value=json;
        var count=SqlInteger.RequireInt32(write.ExecuteScalar());
        if(json is null ? count is <0 or >1 : count!=1)
            throw new InvalidDataException("Запись данных КС-3 не подтверждена.");
    }

    internal sealed record DraftDeletionPlan(long AgreementId, SqlServerKsContractScope.Scope Before,
        KsExplicitGroups Proposed,bool RemoveMembership=true)
    {
        internal string? LedgerJson=>RemoveMembership ? JsonSerializer.Serialize(Proposed) : Before.Storage!.Ledger;
        internal (bool Changed,string? Json) OrderAfter(long actId)
        {
            var order=ParseOrder(Before.Storage?.Order);
            var changed=false;
            foreach(var key in order.Keys.ToArray())
            {
                if(order[key] is not { } ids || !ids.Contains(actId)) continue;
                var remaining=ids.Where(id=>id!=actId).ToArray();
                if(remaining.Length<2) order.Remove(key);
                else order[key]=remaining;
                changed=true;
            }
            return (changed,changed?JsonSerializer.Serialize(order):Before.Storage?.Order);
        }
    }

    internal static DraftDeletionPlan PlanDraftDeletion(SqlServerKsContractScope.Scope scope,long contractId,long actId)
    {
        var agreementId=scope.LegalAgreementId ?? throw new InvalidOperationException("Нет действующего юридического договора.");
        if(scope.SelectedDocumentId!=contractId || scope.Storage is null)
            throw new InvalidOperationException("Нет точного исходного состава КС-3.");
        if(scope.ExplicitGroups.Contains(actId))
            return new(agreementId,scope,scope.ExplicitGroups.RemoveDraft(scope,actId,contractId));
        // A natural group can have a saved display order without an explicit
        // membership ledger. Remove just this ID from that existing order.
        var orderOnly=new DraftDeletionPlan(agreementId,scope,scope.ExplicitGroups,RemoveMembership:false);
        if(!scope.Acts.Any(a=>a.Id==actId && a.ContractId==contractId && !a.Signed) ||
            !orderOnly.OrderAfter(actId).Changed && !scope.OptionalDeductionsActIds.Contains(actId))
            throw new InvalidOperationException("Нет проверенного порядка удаляемой КС-2.");
        return orderOnly;
    }

    internal static DraftDeletionPlan PrepareDraftDeletion(SqlConnection conn, SqlTransaction tx,
        long contractId, long actId,int rehearsalSchema=31,SqlServerKsContractScope.Scope? original=null)
    {
        var scope=SqlServerKsContractScope.Read(conn,contractId,rehearsalSchema,transaction:tx,requireOverview:true);
        if(original is not null && !SqlServerKsContractScope.MatchesGroupWrite(original,scope))
            throw new SqlWriteDependencyException("Состав или суммы КС-3 изменились после подтверждения удаления.");
        var agreementId=scope.LegalAgreementId ?? throw new InvalidOperationException("Нет действующего юридического договора.");
        var plan=PlanDraftDeletion(scope,contractId,actId);
        var group = scope.ExplicitGroups.Groups.SingleOrDefault(g =>
            g.Members.Any(m => m.ActId == actId && m.ContractId == contractId));
        var selected = group is not null
            ? scope.Acts.Where(a => group.Members.Any(m => m.ActId == a.Id)).ToArray()
            : scope.Acts.Where(a=>a.Id==actId && a.ContractId==contractId).ToArray();
        if (ValidateMembers(conn, tx, agreementId, selected) is { } error)
            throw new InvalidOperationException(error);
        return plan;
    }

    internal static void PersistDraftDeletion(SqlConnection conn, SqlTransaction tx,
        long contractId, long actId, DraftDeletionPlan plan,int rehearsalSchema=31,bool verifyAfter=true)
    {
        if(plan.RemoveMembership) WriteMeta(conn,tx,Key(plan.AgreementId),plan.LedgerJson);
        var order=plan.OrderAfter(actId);
        if(order.Changed) WriteMeta(conn,tx,OrderKey(plan.AgreementId),order.Json);
        var optional = ReadOptionalDeductionsActIds(conn, tx, plan.AgreementId);
        if (optional.Remove(actId))
        {
            using var write = new SqlCommand("UPDATE dbo.meta SET [value]=@value WHERE [key]=@key", conn, tx);
            write.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = OptionalDeductionsKey(plan.AgreementId);
            write.Parameters.Add("@value", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(optional.OrderBy(id => id).ToArray());
            write.ExecuteNonQuery();
        }
        if(verifyAfter)
            VerifyDraftDeletion(plan,actId,
                SqlServerKsContractScope.Read(conn,contractId,rehearsalSchema:rehearsalSchema,transaction:tx,requireOverview:true));
    }

    // Scoped lifecycle calls this after its final audit write, so it need
    // not reread the same legal overview before and after the audit.
    internal static void VerifyDraftDeletion(DraftDeletionPlan plan,long actId,SqlServerKsContractScope.Scope after)
    {
        if(after.Acts.Any(a=>a.Id==actId) ||
            !plan.Before.Acts.Where(a=>a.Id!=actId).Select(a=>a.Id).ToHashSet().SetEquals(after.Acts.Select(a=>a.Id)))
            throw new InvalidOperationException("Состав актов после удаления не подтверждён.");
        if(after.Storage?.Ledger!=plan.LedgerJson || after.Storage?.Order!=plan.OrderAfter(actId).Json)
            throw new InvalidDataException("Состав и порядок КС-3 после удаления не подтверждены.");
        KsExplicitGroups.RequireSignedHistoryUnchanged(plan.Before,after);
    }

    internal sealed record DraftTransferPlan(long AgreementId, SqlServerKsContractScope.Scope Before,
        KsExplicitGroups Proposed);

    internal static DraftTransferPlan PrepareDraftTransfer(SqlConnection conn, SqlTransaction tx,
        long contractId, long actId, SqlServerActs.ActDraftEdit edit,
        int rehearsalSchema=31,SqlServerKsContractScope.Scope? currentScope=null)
    {
        var scope=currentScope ?? SqlServerKsContractScope.Read(conn,contractId,rehearsalSchema,
            transaction:tx,requireOverview:true);
        if(scope.SelectedDocumentId!=contractId || scope.LegalAgreementId is not long agreementId)
            throw new InvalidOperationException("Для привязки КС-3 нужен юридический договор.");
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
        long contractId, long actId, SqlServerActs.Ks3Transfer move, DraftTransferPlan plan,int rehearsalSchema=31)
    {
        WriteLedger(conn, tx, plan.AgreementId, plan.Proposed);
        var after = SqlServerKsContractScope.Read(conn, contractId, rehearsalSchema: rehearsalSchema,
            transaction: tx,requireOverview:true);
        if (!after.Acts.Any(a => a.Id == actId && a.ContractId == contractId &&
            KsWorkspaceProjection.GroupKey(a) == move.To))
            throw new InvalidOperationException("Привязка КС-3 не подтверждена.");
        KsExplicitGroups.RequireSignedHistoryUnchanged(plan.Before, after);
        WriteGroupAudit(conn,tx,contractId,actId,"ks3_group",$"КС-2 ID {actId}: КС-3 № {move.From} → № {move.To}");
    }
}

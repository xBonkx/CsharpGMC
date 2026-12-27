using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// KS-specific draft metadata/charges. Separate from estimate, stage and cost editors.
/// Every write holds the SQL Server revision lock, validates the legal document
/// and appends an audit entry before committing one atomic transaction.
/// </summary>
public static partial class SqlServerActs
{
    public sealed record ActDetails(
        long Id, long ContractId, string Number, DateTime Date,
        DateTime PeriodFrom, DateTime PeriodTo, bool Signed, bool ContractLocked,
        decimal Smr, decimal Transport, decimal Pnr, bool SmrBySystem, string SmrMode,
        string DsNo = "", string DsDate = "", string DsExtra = "", string SectionAmountsJson = "",
        decimal DiscountPercent = 0m, bool DiscountOverride = false, long ManualTotalCents = -1,
        bool SupportsAdjustment = false);

    public sealed record Ks3Transfer(string From, string To, bool IsNew, DateTime? NewDate = null);

    public sealed record ActDraftEdit(
        string Number, DateTime Date, DateTime PeriodFrom, DateTime PeriodTo,
        decimal Smr, decimal Transport, decimal Pnr, bool SmrBySystem,
        string DsNo = "", string DsDate = "", string DsExtra = "")
    {
        public Ks3Transfer? GroupTransfer { get; init; }
    }

    public static ActDetails ReadDetails(string connectionString, long actId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return ReadDetails(conn, actId);
    }

    public static ActDetails ReadDetails(SqlConnection conn, long actId, CancellationToken token = default,
        SqlTransaction? transaction = null, int? rehearsalSchema = null, long? expectedContractId = null)
    {
        token.ThrowIfCancellationRequested();
        if (expectedContractId is long expected) RequireActDetailsSnapshot(conn, transaction, rehearsalSchema, expected);
        var schema31 = rehearsalSchema is int version ? version >= 31 : SqlSchemaCompatibility.HasPreviewColumns(conn);
        using var cmd = new SqlCommand(ActDetailsQuery(schema31, expectedContractId.HasValue),conn,transaction);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        if (expectedContractId is long owner) cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=owner;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadActDetailsResult(r, schema31, expectedContractId, token);
    }

    private static void RequireActDetailsSnapshot(SqlConnection conn, SqlTransaction? transaction, int? schema, long expected)
    {
        if (expected <= 0 || transaction is null || schema != 32)
            throw new SqlWriteDependencyException("Exact act read requires an owned schema32 snapshot.");
        SqlFeedSnapshot.RequireSnapshot(conn,transaction);
    }

    private static string ActDetailsQuery(bool schema31, bool exact) =>
            "SELECT a.id,a.contract_id,a.number,a.[date],a.period_from,a.period_to," +
            "a.signed,CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END,ISNULL(a.smr_amount,0),ISNULL(a.transport_amount,0)," +
            "ISNULL(a.pnr_amount,0),ISNULL(a.smr_by_system,0),ISNULL(c.smr_mode,N'')," +
            "ISNULL(a.ds_no,N''),ISNULL(a.ds_date,N''),ISNULL(a.ds_extra,N'')" +
            (schema31 ? ",a.section_amounts_json,a.discount_percent,a.discount_override,a.manual_total_cents,c.form,o.name,t.rules " : " ") +
            "FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id JOIN dbo.objects o ON o.id=c.object_id "+
            (schema31 ? "LEFT JOIN dbo.tags t ON t.[key]=c.form " : "")+
            "WHERE a.id=@act" + (exact ?
                " AND a.contract_id=@cid AND NOT (" + InvalidActLinesPredicate + ") " +
                ExactStageActReadPredicate : "");

    private static ActDetails ReadActDetailsResult(DbDataReader r, bool schema31, long? expectedContractId, CancellationToken token)
    {
        var found = r.Read();
        token.ThrowIfCancellationRequested();
        if (!found)
        {
            if (expectedContractId.HasValue)
                throw new SqlWriteDependencyException("Акт или его строки не принадлежат выбранному документу либо нарушена связь этапа.");
            throw new InvalidOperationException("Акт не найден.");
        }
        decimal D(int i) => r.IsDBNull(i) ? 0m :
            Money.FromDouble(Convert.ToDouble(r.GetValue(i),CultureInfo.InvariantCulture));
        var date = r.IsDBNull(3) ? DateTime.Today : r.GetDateTime(3);
        string S(int i)=>r.IsDBNull(i)?"":Convert.ToString(r.GetValue(i),CultureInfo.InvariantCulture)??"";
        var details = new ActDetails(
            Convert.ToInt64(r.GetValue(0),CultureInfo.InvariantCulture),Convert.ToInt64(r.GetValue(1),CultureInfo.InvariantCulture),r.IsDBNull(2) ? "" : r.GetString(2),
            date,r.IsDBNull(4) ? date : r.GetDateTime(4),
            r.IsDBNull(5) ? date : r.GetDateTime(5),
            !r.IsDBNull(6) && SqlFlag.Read(r, 6),
            !r.IsDBNull(7) && SqlFlag.Read(r, 7), D(8),D(9),D(10),
            !r.IsDBNull(11) && SqlFlag.Read(r, 11),
            r.IsDBNull(12) ? "" : r.GetString(12),
            r.IsDBNull(13) ? "" : r.GetString(13),
            r.IsDBNull(14) ? "" : r.GetString(14),
            r.IsDBNull(15) ? "" : r.GetString(15),
            schema31 && !r.IsDBNull(16) ? r.GetString(16) : "",
            schema31 ? DiscountPolicy.ReadPercent(r, 17) : 0m,
            schema31 && !r.IsDBNull(18) && Convert.ToBoolean(r.GetValue(18)),
            schema31 && !r.IsDBNull(19) ? Convert.ToInt64(r.GetValue(19)) : -1L,
            schema31 && DiscountPolicy.SupportsDiscount(KsFinancialPolicy.HasRule(S(22),"vat_top"),
                KsFinancialPolicy.HasRule(S(22),"ks_dns"),S(20),S(21)));
        if (expectedContractId.HasValue && r.Read())
            throw new SqlWriteDependencyException("Неоднозначные реквизиты акта.");
        token.ThrowIfCancellationRequested();
        return details;
    }

    // Stage copies are read under the same snapshot as the act and its totals.
    // Unlinked manual/extra rows remain readable; a declared source must be exact.
    private const string ExactStageActReadPredicate = """
        AND (c.stage_of IS NULL OR (
            EXISTS (SELECT 1 FROM dbo.contracts parent
                WHERE parent.id=c.stage_of AND parent.id<>c.id AND parent.object_id=c.object_id
                    AND parent.stage_of IS NULL AND ISNULL(parent.stage_rest,0)=0
                    AND (parent.agreement_id=c.agreement_id OR
                        (parent.agreement_id IS NULL AND c.agreement_id IS NULL)))
            AND NOT EXISTS (
                SELECT 1 FROM dbo.act_lines al
                JOIN dbo.positions p ON p.id=al.position_id
                JOIN dbo.systems sy ON sy.id=p.system_id
                WHERE al.act_id=@act AND (
                    (p.stage_src IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM dbo.positions src
                        JOIN dbo.systems ss ON ss.id=src.system_id
                        WHERE src.id=p.stage_src AND src.parent_id IS NULL
                            AND ss.contract_id=c.stage_of AND sy.stage_sys_src=ss.id
                            AND ISNULL(src.out_of_kp,0)=0
                    ))
                    OR (p.stage_src IS NULL AND sy.stage_sys_src IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM dbo.systems ss
                        WHERE ss.id=sy.stage_sys_src AND ss.contract_id=c.stage_of
                    ))
                )
            )
        ))
        """;

    /// <summary>Validate before opening a SQL transaction; includes Python's date normalization.</summary>
    public static ActDraftEdit NormalizeDraft(ActDraftEdit edit)
    {
        var header = ActCommandPolicy.NormalizeDraftHeader(edit.Number, edit.Date,
            edit.PeriodFrom, edit.PeriodTo, edit.Smr, edit.Transport, edit.Pnr);
        return edit with { Number=header.Number, Date=header.Date, PeriodFrom=header.From, PeriodTo=header.To };
    }

    /// <summary>
    /// Save draft headers and charges in one revision-checked unit.
    /// Signed acts, archived objects and computed remainder documents are never modified. Estimate signature does not lock KS.
    /// In 'pos' mode SMR derives from row work prices, and manual overrides are rejected.
    /// </summary>
    public static SqlServerDatabase.SaveResult SaveDraft(string connectionString,
        long actId, ActDraftEdit edit, string expectedRevision, long? expectedContractId = null,
        CellWriteBaseline? documentBaseline = null, SqlServerKsContractScope.Scope? originalGroupScope = null)
        => SaveDraftCore(connectionString, actId, NormalizeDraft(edit), expectedRevision, expectedContractId,
            documentBaseline, originalGroupScope, null, 0m);

    // Direct charge edits use exactly the same legacy transaction, document
    // guard and audit as draft edits, but never rewrite the other header fields.
    public static SqlServerDatabase.SaveResult SaveCharge(string connectionString, long actId, long contractId,
        string charge, decimal amount, string expectedRevision, CellWriteBaseline? documentBaseline = null)
    {
        if (actId <= 0 || contractId <= 0 || !ActCommandPolicy.ValidCharges(null,0m,amount) ||
            charge is not ("Smr" or "Transport" or "Pnr"))
            return SqlServerDatabase.SaveResult.Fail("Недопустимая сумма КС.", expectedRevision);
        return SaveDraftCore(connectionString, actId, null, expectedRevision, contractId,
            documentBaseline, null, charge, amount);
    }

    internal static string ChargeColumn(string charge) => charge switch
    {
        "Smr" => "smr_amount",
        "Transport" => "transport_amount",
        "Pnr" => "pnr_amount",
        _ => throw new ArgumentOutOfRangeException(nameof(charge))
    };

    private static SqlServerDatabase.SaveResult SaveDraftCore(string connectionString, long actId,
        ActDraftEdit? edit, string expectedRevision, long? expectedContractId,
        CellWriteBaseline? documentBaseline, SqlServerKsContractScope.Scope? originalGroupScope,
        string? changedCharge, decimal chargeAmount)
    {
        RequirePilotWrite(connectionString);
        using var conn=SqlServerDatabase.Open(connectionString);
        using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
        var rev=SqlServerDatabase.LockRevision(conn,tx);
        if (rev is null)
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.",expectedRevision);
        var conflict = CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) return conflict;
        var merged = rev != expectedRevision;
        if (originalGroupScope is not null && (originalGroupScope.Revision != expectedRevision ||
            originalGroupScope.SelectedDocumentId != expectedContractId))
            return SqlServerDatabase.SaveResult.Fail("Исходный список КС-3 не соответствует документу.", rev);
        if (merged && originalGroupScope is not null)
        {
            var currentScope = SqlServerKsContractScope.Read(conn, originalGroupScope.SelectedDocumentId, transaction: tx);
            var ownership = SqlServerKsContractScope.ReadLegalOwnership(conn, currentScope, transaction: tx);
            if (ownership is not null) KsLegalScopePolicy.RequireOverview(currentScope, ownership);
            if (!SqlServerKsContractScope.MatchesGroupWrite(originalGroupScope, currentScope))
                return SqlServerDatabase.SaveResult.Fail("Изменились КС именно этого договора. Обновите список.", rev);
        }
        if (changedCharge is not null || (merged && originalGroupScope is null))
        {
            var actual = ReadDetails(conn, actId, transaction: tx);
            if (changedCharge is not null)
            {
                if (!ActCommandPolicy.CanEditCharge(changedCharge, actual.SmrMode,
                    !string.IsNullOrEmpty(actual.SectionAmountsJson)))
                    return SqlServerDatabase.SaveResult.Fail("Режим расчёта изменился.", rev);
                // Only the intended charge comes from the queued input; all
                // other fields are read under this transaction's lock.
                edit = NormalizeDraft(new ActDraftEdit(actual.Number, actual.Date, actual.PeriodFrom,
                    actual.PeriodTo, changedCharge == "Smr" ? chargeAmount : actual.Smr,
                    changedCharge == "Transport" ? chargeAmount : actual.Transport,
                    changedCharge == "Pnr" ? chargeAmount : actual.Pnr, actual.SmrBySystem,
                    actual.DsNo, actual.DsDate, actual.DsExtra));
            }
            else if (edit!.GroupTransfer is not null || edit.Number != actual.Number ||
                edit.Date.Date != actual.Date.Date)
                return SqlServerDatabase.SaveResult.Fail("Для изменения номера или даты нужен актуальный список КС-3.", rev);
        }

        if (edit is null) throw new InvalidOperationException("Missing draft or charge command.");
        long contractId;
        bool signed,locked;
        string smrMode;
        decimal oldSmr,oldTransport=0m;
        bool oldBySystem=false,manualSections=false;
        var schema31=SqlSchemaCompatibility.HasPreviewColumns(conn);
        using (var read=new SqlCommand(
            "SELECT a.contract_id,a.signed,CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END,ISNULL(c.smr_mode,N''),ISNULL(a.smr_amount,0) " +
            (schema31?",a.transport_amount,a.smr_by_system,a.section_amounts_json ":"")+
            "FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "WHERE a.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0",conn,tx))
        {
            read.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
            using var r=read.ExecuteReader();
            if (!r.Read()) return SqlServerDatabase.SaveResult.Fail("Акт не найден.",rev);
            contractId=Convert.ToInt64(r.GetValue(0),CultureInfo.InvariantCulture);
            signed=SqlFlag.Read(r, 1);
            locked=SqlFlag.Read(r, 2);
            smrMode=r.IsDBNull(3) ? "" : r.GetString(3);
            oldSmr=Money.FromDouble(Convert.ToDouble(r.GetValue(4),CultureInfo.InvariantCulture));
            if(schema31)
            {
                oldTransport=Money.FromDouble(Convert.ToDouble(r.GetValue(5),CultureInfo.InvariantCulture));
                oldBySystem=Convert.ToBoolean(r.GetValue(6));
                manualSections=!r.IsDBNull(7)&&!string.IsNullOrEmpty(r.GetString(7));
            }
        }
        if (expectedContractId.HasValue && expectedContractId.Value != contractId)
            return SqlServerDatabase.SaveResult.Fail("Акт относится к другому договору.",rev);
        if (signed || locked)
            return SqlServerDatabase.SaveResult.Fail("Подписанный акт или недоступный документ изменять нельзя.",rev);
        var explicitGroups = SqlServerKsExplicitGroups.ForDocument(conn, tx, contractId);
        // Reuse the same revision-checked group planner for date changes in an
        // existing explicit group; preserve the KS-3 date, members and deductions.
        if (edit.GroupTransfer is null && explicitGroups.Contains(actId))
        {
            using var original = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.acts WHERE id=@id AND [date]=@date", conn, tx);
            original.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
            original.Parameters.Add("@date", SqlDbType.Date).Value = edit.Date;
            if (SqlInteger.RequireInt64(original.ExecuteScalar()) != 1)
            {
                var group = explicitGroups.Groups.Single(g => g.Members.Any(m => m.ActId == actId));
                edit = edit with { GroupTransfer = new Ks3Transfer(group.Number, group.Number, false) };
            }
        }
        SqlServerKsExplicitGroups.DraftTransferPlan? groupPlan = null;
        if (edit.GroupTransfer is not null)
        {
            try { groupPlan = SqlServerKsExplicitGroups.PrepareDraftTransfer(conn, tx, contractId, actId, edit); }
            catch (InvalidOperationException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
        }
        else if (!explicitGroups.Contains(actId) && explicitGroups.Reserves(KsWorkspaceProjection.GroupKey(edit.Number)))
            return SqlServerDatabase.SaveResult.Fail("Номер занят сохранённой КС-3.", rev);
        if (!ActLinesMatchContract(conn, tx, actId, contractId))
            return SqlServerDatabase.SaveResult.Fail("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.", rev);

        if (smrMode=="pos" && edit.Smr!=oldSmr)
            return SqlServerDatabase.SaveResult.Fail("СМР «по позициям» вычисляются по строкам, ручной ввод запрещён.",rev);

        if(manualSections&&(edit.Smr!=oldSmr||edit.Transport!=oldTransport||edit.SmrBySystem!=oldBySystem))
            return SqlServerDatabase.SaveResult.Fail("Суммы с ручной разбивкой меняются через «СМР и транспорт по разделам».",rev);

        if (changedCharge is not null)
        {
            // A direct charge must not implicitly move a KS-3 group or
            // normalize another field while saving a scalar.
            if (groupPlan is not null)
                return SqlServerDatabase.SaveResult.Fail("Сначала обновите реквизиты КС-3.", rev);
            using var update = new SqlCommand(
                "UPDATE dbo.acts SET [" + ChargeColumn(changedCharge) + "]=@next " +
                "WHERE id=@id AND contract_id=@cid AND signed=0", conn, tx);
            update.Parameters.Add("@next", SqlDbType.Float).Value = (double)chargeAmount;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
            update.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            if (SqlDmlCount.Execute(update) != 1)
                return SqlServerDatabase.SaveResult.Fail("Акт изменён или удалён другим сотрудником.", rev);
        }
        else if(!ApplyDraftFields(conn,tx,actId,contractId,edit))
            return SqlServerDatabase.SaveResult.Fail("Акт изменён или удалён другим сотрудником.",rev);
        if (groupPlan is not null && edit.GroupTransfer is { } move)
        {
            try { SqlServerKsExplicitGroups.PersistDraftTransfer(conn, tx, contractId, actId, move, groupPlan); }
            catch (InvalidOperationException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message, rev); }
        }
        LogDraftEdit(conn,tx,actId,contractId,edit);
        var updated=SqlServerDatabase.BumpPositionRevision(conn,tx);
        var receipt = QuantityDocumentReceipt(conn, tx, contractId, updated, documentBaseline);
        // A failed/unknown COMMIT is deliberately propagated; the caller must reload, not retry blindly.
        tx.Commit();
        return receipt;
    }

    // Common SQL implementation; the properties dialog never writes amounts.
    // The legacy full draft route preserves its existing financial behavior.
    internal static bool ApplyDraftFields(SqlConnection conn,SqlTransaction tx,long actId,long contractId,
        ActDraftEdit edit,bool propertiesOnly=false,IReadOnlyList<SqlWriteChange>? dsTextChanges=null)
    {
        var no=dsTextChanges?.FirstOrDefault(c=>c.Target.Field=="ds_no");
        var extra=dsTextChanges?.FirstOrDefault(c=>c.Target.Field=="ds_extra");
        if(dsTextChanges is not null && (!propertiesOnly || dsTextChanges.Count is <1 or >2 ||
            dsTextChanges.Count!=(no is null?0:1)+(extra is null?0:1) ||
            dsTextChanges.Any(c=>c.Target.Entity!=SqlWriteEntity.Act || c.Target.Id!=actId ||
                c.Expected.Value is not string || c.Desired.Value is not string || c.Expected.Equals(c.Desired)) ||
            no is not null && !no.Desired.Equals(SqlWriteValue.From(edit.DsNo)) ||
            extra is not null && !extra.Desired.Equals(SqlWriteValue.From(edit.DsExtra))))
            throw new SqlWriteDependencyException("Нет точного изменения текста реквизитов ДС.");
        var assignments=dsTextChanges is null
            ? "number=@number,[date]=@date,period_from=@from,period_to=@to," +
              (propertiesOnly ? "" : "smr_amount=@smr,transport_amount=@tr,pnr_amount=@pnr,smr_by_system=@bySystem,") +
              "ds_no=@dsNo,ds_date=@dsDate,ds_extra=@dsExtra"
            : no is not null && extra is not null ? "ds_no=@dsNo,ds_extra=@dsExtra" :
              no is not null ? "ds_no=@dsNo" : "ds_extra=@dsExtra";
        // The narrow operation must not touch the act's structural fields or
        // another table through a schema-specific cascading text key. Compare
        // the actual native bytes, not a collation/padded text equality.
        var textGuard=dsTextChanges is null ? "" :
            (no is null ? "" : " AND DATALENGTH(ds_no)=DATALENGTH(@oldDsNo) AND CONVERT(varbinary(max),ds_no)=CONVERT(varbinary(max),@oldDsNo)") +
            (extra is null ? "" : " AND DATALENGTH(ds_extra)=DATALENGTH(@oldDsExtra) AND CONVERT(varbinary(max),ds_extra)=CONVERT(varbinary(max),@oldDsExtra)") +
            " AND NOT EXISTS(SELECT 1 FROM sys.foreign_keys fk JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id=fk.object_id" +
            " JOIN sys.columns k ON k.object_id=fkc.referenced_object_id AND k.column_id=fkc.referenced_column_id" +
            " WHERE fk.is_disabled=0 AND fk.update_referential_action<>0 AND fkc.referenced_object_id=OBJECT_ID(N'dbo.acts',N'U') AND (k.is_computed=1 OR k.name IN (" +
            (no is not null && extra is not null ? "N'ds_no',N'ds_extra'" : no is not null ? "N'ds_no'" : "N'ds_extra'") + ")))";
        using (var update=new SqlCommand(
            "UPDATE dbo.acts SET "+assignments+" WHERE id=@id AND contract_id=@cid AND signed=0"+textGuard,conn,tx))
        {
            if(dsTextChanges is null)
            {
                update.Parameters.Add("@number",SqlDbType.NVarChar,32).Value=edit.Number;
                update.Parameters.Add("@date",SqlDbType.Date).Value=edit.Date;
                update.Parameters.Add("@from",SqlDbType.Date).Value=edit.PeriodFrom;
                update.Parameters.Add("@to",SqlDbType.Date).Value=edit.PeriodTo;
                if(!propertiesOnly)
                {
                    update.Parameters.Add("@smr",SqlDbType.Float).Value=(double)edit.Smr;
                    update.Parameters.Add("@tr",SqlDbType.Float).Value=(double)edit.Transport;
                    update.Parameters.Add("@pnr",SqlDbType.Float).Value=(double)edit.Pnr;
                    update.Parameters.Add("@bySystem",SqlDbType.Bit).Value=edit.SmrBySystem;
                }
                update.Parameters.Add("@dsDate",SqlDbType.NVarChar,16).Value=edit.DsDate ?? "";
            }
            if(dsTextChanges is null || no is not null)update.Parameters.Add("@dsNo",SqlDbType.NVarChar,dsTextChanges is null?32:-1).Value=edit.DsNo ?? "";
            if(dsTextChanges is null || extra is not null)update.Parameters.Add("@dsExtra",SqlDbType.NVarChar,-1).Value=edit.DsExtra ?? "";
            if(no is not null)update.Parameters.Add("@oldDsNo",SqlDbType.NVarChar,-1).Value=no.Expected.Value!;
            if(extra is not null)update.Parameters.Add("@oldDsExtra",SqlDbType.NVarChar,-1).Value=extra.Expected.Value!;
            update.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
            update.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
            return SqlDmlCount.Execute(update)==1;
        }
    }

    // Scoped flag-only route for the existing ordinary draft checkbox.
    // Sums and allocation stay untouched; audit and change log stay in the
    // same transaction as the single native column update.
    internal static bool ApplySmrBySystem(SqlConnection conn,SqlTransaction tx,long actId,long contractId,bool bySystem)
    {
        // Only the flag changes. Nonempty/special forms are admitted only
        // through the exact tag/rules identity checked by the caller before
        // and after this DML; the legacy draft writer keeps its own guard.
        using(var update=new SqlCommand(
            "UPDATE a SET a.smr_by_system=@bySystem "+
            "FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id "+
            "WHERE a.id=@id AND a.contract_id=@cid AND a.signed=0",conn,tx))
        {
            update.Parameters.Add("@bySystem",SqlDbType.Bit).Value=bySystem;
            update.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
            update.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
            if(SqlDmlCount.Execute(update)!=1) return false;
        }
        using(var log=new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) "+
            "VALUES (@ts,@user,N'act',@id,N'edit',@details,@contract)",conn,tx))
        {
            log.Parameters.AddWithValue("@ts",DateTime.Now);
            log.Parameters.AddWithValue("@user",ChangeLog.CurrentUser);
            log.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
            log.Parameters.Add("@details",SqlDbType.NVarChar,-1).Value=
                "СМР по системам: "+(bySystem?"включено":"выключено");
            log.Parameters.Add("@contract",SqlDbType.BigInt).Value=contractId;
            if(SqlDmlCount.Execute(log)!=1)
                throw new InvalidDataException("Запись журнала признака СМР по системам не подтверждена.");
        }
        return true;
    }

    internal static void LogDraftEdit(SqlConnection conn,SqlTransaction tx,long actId,long contractId,ActDraftEdit edit)
    {
        using (var log=new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@ts,@user,N'act',@id,N'edit',@details,@contract)",conn,tx))
        {
            log.Parameters.AddWithValue("@ts",DateTime.Now);
            log.Parameters.AddWithValue("@user",ChangeLog.CurrentUser);
            log.Parameters.AddWithValue("@id",actId);
            log.Parameters.AddWithValue("@details",
                $"КС-2 № {edit.Number}: дата/период, СМР={edit.Smr:0.00}, транспорт={edit.Transport:0.00}, ПНР={edit.Pnr:0.00}");
            log.Parameters.AddWithValue("@contract",contractId);
            if(SqlDmlCount.Execute(log)!=1)
                throw new InvalidDataException("Запись журнала свойств КС-2 не подтверждена.");
        }
    }

    /// <summary>Allocate KS-2 SMR to systems as acts.smr_by_system() in Python.</summary>
    public static IReadOnlyDictionary<long,decimal> SmrBySystem(string connectionString,long actId)
    {
        using var conn=SqlServerDatabase.Open(connectionString);
        decimal smr;
        long contractId;
        string mode, form, sectionJson;
        var schema31 = SqlSchemaCompatibility.HasPreviewColumns(conn);
        using (var read=new SqlCommand(
            "SELECT ISNULL(a.smr_amount,0),ISNULL(c.smr_mode,N''),ISNULL(c.form,N''),a.contract_id" +
            (schema31 ? ",a.section_amounts_json " : " ") +
            "FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id WHERE a.id=@id",conn))
        {
            read.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
            using var r=read.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("Акт не найден.");
            smr=Money.FromDouble(Convert.ToDouble(r.GetValue(0),CultureInfo.InvariantCulture));
            mode=r.IsDBNull(1) ? "" : r.GetString(1);
            form=r.IsDBNull(2) ? "" : r.GetString(2);
            contractId=Convert.ToInt64(r.GetValue(3),CultureInfo.InvariantCulture);
            sectionJson=schema31 && !r.IsDBNull(4) ? r.GetString(4) : "";
        }
        if (mode != "pos" && KsActAllocation.ReadManual(sectionJson) is { } saved)
        {
            var valid = new HashSet<long>();
            using var systems = new SqlCommand("SELECT id FROM dbo.systems WHERE contract_id=@id", conn);
            systems.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
            using var rows = systems.ExecuteReader();
            while (rows.Read()) valid.Add(Convert.ToInt64(rows.GetValue(0),CultureInfo.InvariantCulture));
            return saved.Smr.Where(x => x.Key != 0 && valid.Contains(x.Key))
                .ToDictionary(x=>x.Key,x=>x.Value);
        }
        string? rules=null;
        using (var tag = new SqlCommand("SELECT rules FROM dbo.tags WHERE [key]=@key", conn))
        {
            tag.Parameters.Add("@key", SqlDbType.NVarChar, 255).Value=form;
            rules=Convert.ToString(tag.ExecuteScalar(),CultureInfo.InvariantCulture);
        }
        var lines=new List<KsActAllocation.Line>();
        using (var read=new SqlCommand(
            "SELECT sy.id,al.qty,al.price,al.work_price FROM dbo.act_lines al " +
            "JOIN dbo.acts a ON a.id=al.act_id " +
            "JOIN dbo.positions p ON p.id=al.position_id " +
            "JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=a.contract_id " +
            "WHERE al.act_id=@id ORDER BY sy.[order],sy.id,p.[order],p.id",conn))
        {
            read.Parameters.Add("@id",SqlDbType.BigInt).Value=actId;
            using var r=read.ExecuteReader();
            while (r.Read())
                lines.Add(new KsActAllocation.Line(
                    Convert.ToInt64(r.GetValue(0),CultureInfo.InvariantCulture),
                    Money.FromDouble(Convert.ToDouble(r.GetValue(1),CultureInfo.InvariantCulture)),
                    Money.FromDouble(Convert.ToDouble(r.GetValue(2),CultureInfo.InvariantCulture)),
                    Money.FromDouble(Convert.ToDouble(r.GetValue(3),CultureInfo.InvariantCulture))));
        }
        return KsActAllocation.Split(lines,smr,mode=="pos",
            KsFinancialPolicy.HasRule(rules,"round_rows"));
    }
}

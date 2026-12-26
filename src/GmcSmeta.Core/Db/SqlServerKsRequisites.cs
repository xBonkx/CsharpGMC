using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>Shared object signatory details and contract KS site part. SQL Server only.</summary>
public static class SqlServerKsRequisites
{
    public sealed record Values(long ObjectId, string ObjectName, string CustomerFull,
        string SiteFull, string CustomerOrganization, string CustomerPosition,
        string CustomerName, string SecondRole, string SecondOrganization,
        string SecondPosition, string SecondName, string WorkTitle,
        string WorksStart, string SitePart);

    public static Values Read(string connectionString, long contractId)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        return Read(conn, contractId);
    }

    public static (Values Data, string Revision) ReadSnapshot(string connectionString, long contractId, CancellationToken token = default)
    {
        using var conn = SqlReadCancellation.Open(connectionString, token);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
            var data = Read(conn, contractId, token);
            if (!string.IsNullOrWhiteSpace(before) && before == SqlWriteClientAdmission.ReadLegacyRevision(conn, token))
                return (data, before);
        }
        throw new InvalidOperationException("Реквизиты изменились во время чтения. Откройте окно повторно.");
    }

    // S-01 uses the actual print requisites, not an agreement-card editor.
    // The launcher-provided owner and complete journal floor are proved in
    // the same Snapshot as the existing document/legal print projection.
    internal static Task<(Values Data, SqlWriteFeedCursor Cursor)> ReadOwnedSnapshotAsync(
        string connectionString, string nonce, long contractId, long expectedObjectId, long expectedAgreementId,
        SqlWriteFeedCursor floor, CancellationToken token = default)
    {
        if (contractId <= 0 || expectedObjectId <= 0 || expectedAgreementId <= 0 || floor is not { IsPartial: false })
            throw new SqlWriteDependencyException("Нет подтверждённого договора для просмотра реквизитов КС.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, floor);
            var data = Read(conn, contractId, ct, tx, (expectedObjectId, expectedAgreementId));
            return (data, cursor);
        }, token);
    }

    internal static Task<(Values Data, SqlWriteFeedCursor Cursor, SqlKsSitePartCommand.Basis? Editable,
        SqlKsCustomerSignerCommand.Basis? SignerEditable, SqlKsCustomerSignerCommand.ReadOnlyReason SignerStatus)>
        ReadOwnedEditableSnapshotAsync(
        string connectionString, string nonce, long contractId, long expectedObjectId, long expectedAgreementId,
        SqlWriteFeedCursor floor, CancellationToken token = default)
    {
        if (contractId <= 0 || expectedObjectId <= 0 || expectedAgreementId <= 0 || floor is not { IsPartial:false })
            throw new SqlWriteDependencyException("Нет выбранного приложения договора.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn,tx,ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, floor);
            var data = Read(conn, contractId, ct, tx, (expectedObjectId, expectedAgreementId));
            var kinds = SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, ct);
            var editable = kinds.Contains(SqlKsSitePartCommand.HeaderKind)
                ? SqlKsSitePartCommand.Capture(conn,tx,cursor.ProtocolEpoch,contractId,expectedObjectId,expectedAgreementId,ct)
                : null;
            var (signer, signerStatus) = kinds.Contains(SqlKsCustomerSignerCommand.FixtureKind)
                ? SqlKsCustomerSignerCommand.Capture(conn, tx, cursor.ProtocolEpoch, contractId, expectedObjectId,
                    expectedAgreementId, data, ct)
                : (null, SqlKsCustomerSignerCommand.ReadOnlyReason.AdapterNotEnabled);
            return (data, cursor, editable, signer, signerStatus);
        },token);
    }

    // Read-only, revision-checked default for the first KS-2 or a backdated act.
    public static (DateTime? Start, string Revision) ReadCreationStartSnapshot(
        string connectionString, long contractId, string? expectedRevision = null,
        CellWriteBaseline? documentBaseline = null)
    {
        using var conn = SqlServerDatabase.Open(connectionString);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = SqlWriteClientAdmission.ReadLegacyRevision(conn);
            if (documentBaseline is not null && documentBaseline.ContractId != contractId)
                throw new InvalidOperationException("Исходный снимок относится к другому договору.");
            if (expectedRevision is not null && before != expectedRevision)
            {
                var current = documentBaseline is null ? null :
                    SqlServerDatabase.ReadCellWriteBaseline(conn, null, documentBaseline.ContractId);
                if (documentBaseline?.MatchesDocument(current) != true)
                    throw new InvalidOperationException("Данные этого договора изменились. Обновите КС.");
                if (before != SqlWriteClientAdmission.ReadLegacyRevision(conn)) continue;
            }
            var start = ReadCreationStart(conn,contractId);
            if (!string.IsNullOrWhiteSpace(before) && before == SqlWriteClientAdmission.ReadLegacyRevision(conn))
                return (start, expectedRevision ?? before);
        }
        throw new InvalidOperationException("Реквизиты договора изменились. Обновите КС.");
    }

    internal static DateTime? ReadCreationStart(SqlConnection conn,long contractId,
        CancellationToken token=default,SqlTransaction? transaction=null)
    {
        var legal=SqlServerAgreements.ForDocument(conn,contractId,token,transaction);
        var workStart=legal?.Print.WorksStart ?? Read(conn,contractId,token,transaction).WorksStart;
        DateTime? Parse(string? value) =>
            DateTime.TryParseExact(value,new[] { "d.M.yyyy", "yyyy-MM-dd" },
                CultureInfo.InvariantCulture,DateTimeStyles.None,out var parsed) ? parsed.Date : null;
        return Parse(workStart) ?? Parse(legal?.Date);
    }

    internal static Values Read(SqlConnection conn, long contractId, CancellationToken token = default,
        SqlTransaction? transaction = null, (long ObjectId, long AgreementId)? owned = null)
    {
        token.ThrowIfCancellationRequested();
        using var command = new SqlCommand(
            "SELECT c.object_id, o.name, o.customer_full, o.site_full, " +
            "o.cust_org, o.cust_post, o.cust_name, o.second_role, o.second_org, " +
            "o.second_post, o.second_name, o.work_title, o.works_start, c.ks_site_part " +
            "FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id " +
            "WHERE c.id=@id" + (owned is null ? "" :
                " AND c.object_id=@object AND c.agreement_id=@agreement AND o.archived=0" +
                " AND c.kind IN (N'main',N'dop') AND c.stage_of IS NULL AND c.stage_rest=0"), conn, transaction);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        if (owned is { } expected)
        {
            command.Parameters.Add("@object", SqlDbType.BigInt).Value = expected.ObjectId;
            command.Parameters.Add("@agreement", SqlDbType.BigInt).Value = expected.AgreementId;
        }
        using var registration = SqlReadCancellation.Register(command, token);
        using var reader = SqlReadCancellation.ExecuteReader(command, token);
        var found = reader.Read();
        token.ThrowIfCancellationRequested();
        if (!found) throw new InvalidOperationException(owned is null ? "Договор не найден." :
            "Реквизиты больше не относятся к открытому договору.");
        string S(int i) => reader.IsDBNull(i) ? "" :
            Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        var result = new Values(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
            S(1), S(2), S(3), S(4), S(5), S(6), S(7), S(8), S(9),
            S(10), S(11), S(12), S(13));
        if (owned is not null && (reader.Read() || reader.NextResult()))
            throw new SqlWriteDependencyException("Неоднозначный владелец реквизитов КС.");
        reader.Close();
        token.ThrowIfCancellationRequested();
        var legal = SqlServerAgreements.ForDocument(conn, contractId, token, transaction);
        return ResolvePrintValues(result, legal, owned);
    }

    internal static Values ResolvePrintValues(Values stored, SqlServerAgreements.Values? legal,
        (long ObjectId, long AgreementId)? owned)
    {
        if (owned is { } expected &&
            (legal is null || legal.Id != expected.AgreementId || legal.ObjectId != expected.ObjectId ||
             stored.ObjectId != expected.ObjectId || legal.Print.ObjectId != expected.ObjectId))
            throw new SqlWriteDependencyException("Изменилась юридическая принадлежность реквизитов КС.");
        // The only document-local print field is the part of the site. Never
        // take it from a different annex or replace legal signers with defaults.
        return legal is null ? stored : legal.Print with { SitePart = stored.SitePart };
    }

    // Card-level editor does not require an arbitrary annex to exist.
    internal static Values ReadShared(SqlConnection conn, long objectId, SqlTransaction? tx = null)
    {
        using var command = new SqlCommand(
            "SELECT id,name,customer_full,site_full,cust_org,cust_post,cust_name," +
            "second_role,second_org,second_post,second_name,work_title,works_start " +
            "FROM dbo.objects WHERE id=@id", conn, tx);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        using var reader = command.ExecuteReader();
        if (!reader.Read()) throw new InvalidOperationException("Карточка договора не найдена.");
        string S(int i) => reader.IsDBNull(i) ? "" :
            Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        return new Values(SqlInteger.ReadInt64(reader, 0), S(1), S(2), S(3), S(4), S(5), S(6),
            S(7), S(8), S(9), S(10), S(11), S(12), "");
    }

    public static SqlServerDatabase.SaveResult Save(
        string connectionString, long contractId, Values data, string expectedRevision)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        // Reject oversized text before touching any database rows.
        foreach (var value in new[] { data.CustomerFull, data.SiteFull, data.CustomerOrganization,
            data.CustomerPosition, data.CustomerName, data.SecondRole, data.SecondOrganization,
            data.SecondPosition, data.SecondName, data.WorkTitle, data.WorksStart, data.SitePart })
            if ((value ?? "").Length > 2000)
                return SqlServerDatabase.SaveResult.Fail("Реквизиты превышают ограничение 2000 символов.", expectedRevision);

        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        // The shared legacy writer gate checks protocol admission before
        // locking meta.rev, retaining it until this transaction ends.
        var revision = SqlServerDatabase.LockRevision(conn, tx);
        if (revision is null)
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (!string.Equals(revision, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail("Реквизиты уже изменены другим сотрудником. Обновите окно.", revision);

        long objectId;
        string kind;
        long? legalId;
        var readLegal = SqlServerAgreements.Enabled(conn, tx);
        using (var ownership = new SqlCommand(
            "SELECT c.object_id,c.kind,o.archived" + (readLegal ? ",c.agreement_id" : "") +
            " FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.objects o WITH (UPDLOCK,HOLDLOCK) ON o.id=c.object_id WHERE c.id=@id", conn, tx))
        {
            ownership.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            using var reader = ownership.ExecuteReader();
            if (!reader.Read())
                return SqlServerDatabase.SaveResult.Fail("Договор больше не существует.", revision);
            objectId = SqlInteger.ReadInt64(reader, 0);
            kind = reader.GetString(1);
            legalId = !readLegal || reader.IsDBNull(3) ? null : SqlInteger.ReadInt64(reader, 3);
            if (SqlFlag.Read(reader, 2))
                return SqlServerDatabase.SaveResult.Fail("Объект в архиве. Реквизиты не изменены.", revision);
        }
        if (objectId != data.ObjectId)
            return SqlServerDatabase.SaveResult.Fail("Реквизиты относятся к другому объекту.", revision);

        SqlServerAgreements.Values? legal = null;
        if (readLegal)
        {
            if (legalId is long selected)
                legal = SqlServerAgreements.ReadEnabled(conn, objectId, tx, agreementId: selected)
                    .SingleOrDefault(a => a.Id == selected);
            if (legal is null && (legalId.HasValue || kind is "main" or "dop"))
                return SqlServerDatabase.SaveResult.Fail("Нет действующей привязки юридического договора. Реквизиты не изменены.", revision);
        }
        SqlServerWorkspace.ValidateSharedPrint(objectId, data with { SitePart = "" });

        // Site text is intentionally object-wide. Legal signatories and work
        // requisites belong to the selected legal card, not the legacy fallback.
        if (legal is not null)
        {
            using var site = new SqlCommand("UPDATE dbo.objects SET site_full=@site WHERE id=@id", conn, tx);
            site.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            site.Parameters.Add("@site", SqlDbType.NVarChar, -1).Value = data.SiteFull ?? "";
            if (site.ExecuteNonQuery() != 1)
                return SqlServerDatabase.SaveResult.Fail("Объект больше не существует.", revision);
        }
        else
        using (var update = new SqlCommand(
            "UPDATE dbo.objects SET customer_full=@customer,site_full=@site, " +
            "cust_org=@cust_org,cust_post=@cust_post,cust_name=@cust_name, " +
            "second_role=@second_role,second_org=@second_org, " +
            "second_post=@second_post,second_name=@second_name, " +
            "work_title=@work_title,works_start=@works_start WHERE id=@id", conn, tx))
        {
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            void Set(string parameter, string value) =>
                update.Parameters.Add(parameter, SqlDbType.NVarChar, -1).Value = value ?? "";
            Set("@customer", data.CustomerFull);
            Set("@site", data.SiteFull);
            Set("@cust_org", data.CustomerOrganization);
            Set("@cust_post", data.CustomerPosition);
            Set("@cust_name", data.CustomerName);
            Set("@second_role", data.SecondRole);
            Set("@second_org", data.SecondOrganization);
            Set("@second_post", data.SecondPosition);
            Set("@second_name", data.SecondName);
            Set("@work_title", data.WorkTitle);
            Set("@works_start", data.WorksStart);
            if (update.ExecuteNonQuery() != 1)
                return SqlServerDatabase.SaveResult.Fail("Объект больше не существует.", revision);
        }
        using (var update = new SqlCommand(
            "UPDATE dbo.contracts SET ks_site_part=@part WHERE id=@id AND object_id=@obj", conn, tx))
        {
            update.Parameters.Add("@part", SqlDbType.NVarChar, -1).Value = data.SitePart ?? "";
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            update.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            if (update.ExecuteNonQuery() != 1)
                return SqlServerDatabase.SaveResult.Fail("Договор был изменён.", revision);
        }
        using (var log = new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (SYSDATETIME(),@user,N'object',@obj,N'ks_requisites',@details,@cid)", conn, tx))
        {
            log.Parameters.Add("@user", SqlDbType.NVarChar, 255).Value = ChangeLog.CurrentUser;
            log.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            log.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                "Обновлены реквизиты для КС-2 / КС-3";
            log.ExecuteNonQuery();
        }

        if (legal is not null)
            SqlServerAgreements.Save(conn, tx, legal with { Print = data with { SitePart = "" } });
        var savedRevision = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return new SqlServerDatabase.SaveResult(true, null, savedRevision);
    }
}

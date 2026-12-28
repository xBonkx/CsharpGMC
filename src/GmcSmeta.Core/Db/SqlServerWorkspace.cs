using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// SQL Server-only workspace operations. Never accepts the legacy file backend.
/// Writes are deliberately restricted to isolated GmcSmetaPilot_* databases until
/// SQL Server integration tests and an explicit production cutover are complete.
/// </summary>
public static partial class SqlServerWorkspace
{
    public sealed record NewContractData(string Kind, string Number, string Date, string Name,
        long? CompanyId, long? BaseContractId)
    {
        public long? AgreementId { get; init; }
        public string AnnexNumber { get; init; } = "";
    }

    public static void RequirePilotDatabase(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString ?? "");
        if (SqlRuntimeAdmission.Active)
        {
            SqlRuntimeAdmission.RequireTarget(builder);
            return;
        }
        if (!SqlSchemaCompatibility.IsWritablePilot(builder.InitialCatalog, builder.DataSource))
            throw new InvalidOperationException(
                "Запись C# разрешена только в отдельную тестовую базу GmcSmetaPilot_*. Рабочая база не изменена.");
    }

    /// <summary>
    /// Подпись подключения для строки состояния: «сервер · база».
    /// Никогда не включает логин, пароль или другие секреты строки подключения.
    /// </summary>
    public static string DescribeConnection(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString ?? "");
        var server = string.IsNullOrWhiteSpace(builder.DataSource) ? "SQL Server" : builder.DataSource;
        return string.IsNullOrWhiteSpace(builder.InitialCatalog)
            ? server
            : server + " · " + builder.InitialCatalog;
    }

    public static ObjectProperties ValidateObject(ObjectProperties values) =>
        WorkspaceInputPolicy.ValidateObject(values);

    public static NewContractData ValidateContract(NewContractData input) =>
        WorkspaceInputPolicy.ValidateContract(input);

    public static ObjectProperties ReadObject(SqlConnection conn, long objectId, SqlTransaction? transaction = null)
    {
        using var cmd = new SqlCommand(
            "SELECT name,customer,address,folder,note,form FROM dbo.objects WHERE id=@id", conn, transaction);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new ArgumentException("Объект не найден.");
        string Get(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        return new ObjectProperties(Get(0), Get(1), Get(2), Get(3), Get(4), Get(5));
    }

    public static IReadOnlyList<ObjectTag> ObjectTags(SqlConnection conn, string current = "", SqlTransaction? transaction = null)
    {
        using var cmd = new SqlCommand("SELECT [key],name FROM dbo.tags ORDER BY name,[key]", conn, transaction);
        using var r = cmd.ExecuteReader();
        var tags = new List<ObjectTag> { new("", "— обычный") };
        while (r.Read())
        {
            var key = Convert.ToString(r.GetValue(0), CultureInfo.InvariantCulture) ?? "";
            var name = r.IsDBNull(1) ? key : r.GetString(1);
            if (key.Length > 0) tags.Add(new ObjectTag(key, name));
        }
        if (!string.IsNullOrWhiteSpace(current) && tags.All(t => t.Key != current))
            tags.Add(new ObjectTag(current, current));
        return tags;
    }

    public static IReadOnlyList<CompanyInfo> Companies(SqlConnection conn, CancellationToken token = default) =>
        ReadNativeCompanies(conn, null, token).Select(c => c.Display).ToArray();

    internal sealed record NativeCompany(CompanyInfo Display, double? Vat)
    {
        internal long? VatBits => Vat.HasValue ? BitConverter.DoubleToInt64Bits(Vat.Value) : null;
    }

    internal static IReadOnlyList<NativeCompany> ReadNativeCompanies(SqlConnection conn,
        SqlTransaction? transaction, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(
            "SELECT id,name,vat_rate FROM dbo.companies ORDER BY [order],id", conn, transaction);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var list = new List<NativeCompany>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var value = r.IsDBNull(2) ? null : r.GetValue(2);
            list.Add(new NativeCompany(new CompanyInfo(
                Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                r.IsDBNull(1) ? "" : r.GetString(1),
                value is null ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture)),
                value is double d ? d : null));
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    public static long? LastCompanyId(SqlConnection conn, long objectId)
    {
        using var cmd = new SqlCommand(
            "SELECT TOP(1) company_id FROM dbo.contracts " +
            "WHERE object_id=@id AND company_id IS NOT NULL ORDER BY [order] DESC,id DESC", conn);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? null : Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    public static long CreateObject(string connectionString, ObjectProperties values, string expectedRevision)
    {
        var v = ValidateObject(values);
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);

        var (id, _) = InsertObject(conn, tx, v);
        Log(conn, tx, "object", id, "create", v.Name, null, id);
        BumpRevision(conn, tx);
        tx.Commit();
        return id;
    }

    private static (long Id, DateTime CreatedAt) InsertObject(SqlConnection conn, SqlTransaction tx, ObjectProperties v)
    {
        // SQLAlchemy defaults are client-side: populate every NOT NULL column explicitly.
        using var insert = new SqlCommand(
            @"DECLARE @made TABLE(id bigint NOT NULL, created_at datetime2 NOT NULL); INSERT dbo.objects
              (name,customer,address,folder,note,created_at,customer_full,site_full,
               cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,
               work_title,archived,form,archived_on,works_start)
              OUTPUT INSERTED.id,INSERTED.created_at INTO @made
              VALUES (@name,@customer,@address,@folder,@note,SYSDATETIME(),N'',N'',
                      N'',N'',N'',N'',N'',N'',N'',N'Монтаж системы вентиляции',0,@form,NULL,N''); SELECT id,created_at FROM @made;",
            conn, tx);
        AddObjectFields(insert, v);
        using var reader = insert.ExecuteReader();
        if (!reader.Read() || reader.FieldCount != 2 || reader.IsDBNull(1))
            throw new DBConcurrencyException("Не получен ID созданного объекта.");
        var id = SqlInteger.ReadInt64(reader, 0);
        var created = reader.GetDateTime(1);
        if (id <= 0 || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("Не подтверждён единственный ID нового объекта.");
        return (id, created);
    }

    public static bool UpdateObject(string connectionString, long objectId,
        ObjectProperties values, string expectedRevision, ObjectHeaderScope? original = null)
    {
        var v = ValidateObject(values);
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        if (original is null) CheckRevision(conn, tx, expectedRevision);
        else LockHeaderRevision(conn, tx, expectedRevision, original.Revision);

        using var previous = new SqlCommand(
            "SELECT name,customer,address,folder,note,form,archived FROM dbo.objects " +
            "WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx);
        previous.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        ObjectProperties old;
        using (var r = previous.ExecuteReader())
        {
            if (!r.Read()) throw new ArgumentException("Объект не найден.");
            string Get(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            if (!r.IsDBNull(6) && Convert.ToBoolean(r.GetValue(6), CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Архивный объект нельзя изменять.");
            old = new ObjectProperties(Get(0), Get(1), Get(2), Get(3), Get(4), Get(5));
        }
        if (original is not null)
        {
            if (original.ObjectId != objectId || original.Properties != old)
                throw new DBConcurrencyException("Свойства этого объекта изменились. Откройте их заново.");
            RequireOriginalTags(conn, tx, old.Form, v.Form, original.Tags);
        }
        if (old == v) return false;

        using var update = new SqlCommand(
            SqlObjectHeaderCommand.UpdateSql, conn, tx);
        AddObjectFields(update, v);
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        if (update.ExecuteNonQuery() != 1) throw new DBConcurrencyException("Объект был удалён.");
        Log(conn, tx, "object", objectId, "update", $"«{old.Name}» → «{v.Name}»", null, objectId);
        BumpRevision(conn, tx);
        tx.Commit();
        return true;
    }

    public static long CreateEmptyContract(string connectionString, long objectId,
        NewContractData data, string expectedRevision)
    {
        var v = ValidateContract(data);
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);

        string objName, form;
        using (var obj = new SqlCommand(
            "SELECT name,form,archived FROM dbo.objects WITH (UPDLOCK,HOLDLOCK) WHERE id=@id",
            conn, tx))
        {
            obj.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            using var r = obj.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Объект не найден.");
            objName = r.GetString(0);
            form = r.IsDBNull(1) ? "" : r.GetString(1);
            if (Convert.ToBoolean(r.GetValue(2), CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Архивный объект нельзя изменять.");
        }

        decimal vat = 22m;
        if (v.CompanyId is long company)
        {
            using var c = new SqlCommand(
                "SELECT vat_rate FROM dbo.companies WITH (HOLDLOCK) WHERE id=@id", conn, tx);
            c.Parameters.Add("@id", SqlDbType.BigInt).Value = company;
            var value = c.ExecuteScalar();
            if (value is null or DBNull) throw new ArgumentException("Организация не найдена.");
            vat = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }
        if (v.BaseContractId is long parentId)
        {
            using var baseDoc = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.contracts WITH (HOLDLOCK) " +
                "WHERE id=@id AND object_id=@obj AND kind IN (N'main',N'kp') AND stage_of IS NULL",
                conn, tx);
            baseDoc.Parameters.Add("@id", SqlDbType.BigInt).Value = parentId;
            baseDoc.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            if (SqlInteger.RequireInt64(baseDoc.ExecuteScalar()) != 1)
                throw new ArgumentException("Исходный договор не найден в этом объекте.");
        }

        var created = InsertEmptyContract(conn, tx, objectId, v, vat, form);
        var agreementId = SqlServerAgreements.AttachNewDocument(conn, tx, created.Id, v.AgreementId, validateNewAnnex: true);
        SqlServerAgreements.SetAnnexNumber(conn, tx, created.Id, v.AnnexNumber);
        LogCreatedEmptyContract(conn, tx, created.Id, objectId, objName, v);
        BumpRevision(conn, tx);
        VerifyCreatedContract(conn, tx, created, objectId, v, (double)vat, form, agreementId);
        tx.Commit();
        return created.Id;
    }

    internal static CreatedContractEvidence InsertEmptyContract(SqlConnection conn, SqlTransaction tx,
        long objectId, NewContractData v, decimal vat, string form, int? verifiedOrder = null)
    {
        const string legacyOrder = "(SELECT COALESCE(MAX([order]),0)+1 FROM dbo.contracts WHERE object_id=@obj)";
        using var insert = new SqlCommand(
            @"DECLARE @created table(id bigint NOT NULL,created_order bigint NOT NULL,created_bytes varbinary(max) NOT NULL);
              INSERT dbo.contracts
              (object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,
               transport_amount,source_file,source_sheet,[order],created_at,
               company_id,base_contract_id,smr_mode,smr_percent,note,kp_phase,
               stage_rest,form,m2_mode,pnr_amount,transport_note,locked,locked_by)
              OUTPUT INSERTED.id,INSERTED.[order],CONVERT(varbinary(max),INSERTED.created_at) INTO @created
              VALUES (@obj,@kind,@name,N'',@number,@date,@vat,0,
                      0,N'',N'',"+(verifiedOrder.HasValue ? "@verifiedOrder" : legacyOrder)+@",
                      SYSDATETIME(),@company,@base,N'sum',0,N'',@phase,0,@form,N'',0,N'',0,N'');
              SELECT id,created_order,created_bytes FROM @created;",
            conn, tx);
        if (verifiedOrder is int order) insert.Parameters.Add("@verifiedOrder", SqlDbType.Int).Value = order;
        insert.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
        insert.Parameters.Add("@kind", SqlDbType.NVarChar, 16).Value = v.Kind;
        insert.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = v.Name;
        insert.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = v.Number;
        insert.Parameters.Add("@date", SqlDbType.NVarChar, 32).Value = v.Date;
        insert.Parameters.Add("@vat", SqlDbType.Float).Value = (double)vat;
        insert.Parameters.Add("@company", SqlDbType.BigInt).Value = v.CompanyId is null ? DBNull.Value : v.CompanyId.Value;
        insert.Parameters.Add("@base", SqlDbType.BigInt).Value = v.BaseContractId is null ? DBNull.Value : v.BaseContractId.Value;
        insert.Parameters.Add("@phase", SqlDbType.NVarChar, 24).Value = v.Kind == "kp" ? "volumes" : "";
        insert.Parameters.Add("@form", SqlDbType.NVarChar, 32).Value = form;
        using var reader = insert.ExecuteReader();
        return ReadCreatedContractEvidence(reader);
    }

    internal static WorkspaceAuditEvidence? LogCreatedEmptyContract(SqlConnection conn, SqlTransaction tx,
        long id, long objectId, string objectName, NewContractData value, bool captureExact = false) =>
        Log(conn, tx, "contract", id, "create",
            objectName + ": " + Documents.ContractTitleText(value.Kind, value.Number, value.Date, value.Name),
            id, objectId, captureExact);

    internal sealed record CreatedContractEvidence(long Id, long Order, byte[] CreatedAt);

    internal static CreatedContractEvidence ReadCreatedContractEvidence(DbDataReader row)
    {
        if (row.FieldCount != 3 || !row.Read() || row.GetValue(2) is not byte[] createdAt || createdAt.Length == 0)
            throw new DBConcurrencyException("Не получены исходные порядок и время создания договора.");
        var id = SqlInteger.ReadInt64(row, 0);
        var order = SqlInteger.ReadInt64(row, 1);
        if (id <= 0 || row.Read() || row.NextResult())
            throw new DBConcurrencyException("Неоднозначный результат создания договора.");
        return new(id, order, createdAt);
    }

    internal static void VerifyCreatedContract(SqlConnection conn, SqlTransaction tx, CreatedContractEvidence created, long objectId,
        NewContractData value, double vat, string form, long? agreementId)
    {
        var legalEnabled = SqlServerAgreements.Enabled(conn, tx);
        // Pre-legal schemas still create contracts, but have no link or annex columns.
        var legal = legalEnabled
            ? """
              ,c.agreement_id,c.annex_number,CASE
                WHEN c.agreement_id IS NULL THEN CONVERT(bit,1)
                WHEN a.id IS NOT NULL AND (c.kind<>N'dop' OR EXISTS(
                  SELECT 1 FROM dbo.contracts p
                  WHERE p.id=c.base_contract_id AND p.object_id=c.object_id
                    AND p.kind IN (N'main',N'kp') AND p.stage_of IS NULL
                    AND p.agreement_id=c.agreement_id
                    AND (p.company_id=c.company_id OR (p.company_id IS NULL AND c.company_id IS NULL))
                )) THEN CONVERT(bit,1) ELSE CONVERT(bit,0) END
              ,a.number,a.agreement_date,a.company_id
              """
            : ",CONVERT(bigint,NULL),N'',CONVERT(bit,1),CONVERT(nvarchar(200),NULL),CONVERT(date,NULL),CONVERT(bigint,NULL)";
        var legalJoin = legalEnabled
            ? " LEFT JOIN dbo.agreements a ON a.id=c.agreement_id AND a.object_id=c.object_id AND a.archived=0"
            : "";
        using var proof = new SqlCommand("""
            SELECT c.id,c.object_id,c.kind,c.name,c.number,c.[date],c.vat_rate,c.company_id,c.base_contract_id,
              c.kp_phase,c.form,c.stage_of,c.stage_rest,c.locked,c.smr_mode,c.smr_percent,c.smr_amount,
              c.transport_amount,c.pnr_amount
            """ + legal + """
              ,c.[order],CONVERT(varbinary(max),c.created_at)
             FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id AND o.archived=0
            """ + legalJoin + " WHERE c.id=@id;", conn, tx);
        proof.Parameters.Add("@id", SqlDbType.BigInt).Value = created.Id;
        using var reader = proof.ExecuteReader();
        RequireCreatedContract(reader, created, objectId, value, vat, form, agreementId, legalEnabled);
    }

    internal static void RequireCreatedContract(DbDataReader row, CreatedContractEvidence created, long objectId,
        NewContractData expected, double vat, string form, long? agreementId, bool legalEnabled)
    {
        string? Text(int i) => row.IsDBNull(i) ? null : row.GetString(i);
        long? OptionalId(int i) => row.IsDBNull(i) ? null : SqlInteger.ReadInt64(row, i);
        double Number(int i) => Convert.ToDouble(row.GetValue(i), CultureInfo.InvariantCulture);
        string phase = expected.Kind == "kp" ? "volumes" : "";
        if (row.FieldCount != 27 || !row.Read() || created.Id <= 0 ||
            SqlInteger.ReadInt64(row, 0) != created.Id || SqlInteger.ReadInt64(row, 1) != objectId ||
            Text(2) != expected.Kind || Text(3) != expected.Name || Text(4) != expected.Number ||
            Text(5) != expected.Date || Number(6) != vat || OptionalId(7) != expected.CompanyId ||
            OptionalId(8) != expected.BaseContractId || Text(9) != phase || Text(10) != form ||
            !row.IsDBNull(11) || SqlFlag.Read(row, 12) || SqlFlag.Read(row, 13) || Text(14) != "sum" ||
            Number(15) != 0d || Number(16) != 0d || Number(17) != 0d || Number(18) != 0d ||
            OptionalId(19) != agreementId || Text(20) != (legalEnabled ? expected.AnnexNumber : "") ||
            !SqlFlag.Read(row, 21) ||
            (legalEnabled && expected.Kind == "dop" && agreementId is null) ||
            (legalEnabled && expected.Kind == "main" &&
                (agreementId is null || (Text(22) ?? "") != expected.Number ||
                 (row.IsDBNull(23) ? (DateTime?)null : row.GetDateTime(23)) != SqlServerAgreements.Date(expected.Date) ||
                 OptionalId(24) != expected.CompanyId)) ||
            SqlInteger.ReadInt64(row, 25) != created.Order || row.GetValue(26) is not byte[] createdAt ||
            !created.CreatedAt.AsSpan().SequenceEqual(createdAt) || row.Read() || row.NextResult())
            throw new DBConcurrencyException("Созданный документ или его юридическая привязка не подтверждены.");
    }

    /// <summary>
    /// Копия документа (builder.copy_contract): реквизиты, режимы СМР/транспорта/м², ПНР,
    /// участок КС, форма и — если <paramref name="withPositions"/> — разделы с подчинённостью,
    /// позиции со всеми полями и комплектующими. Акты, выдачи, закупки и строки «вне КП»
    /// не копируются. Организация берётся из диалога, НДС — по организации (как в Python UI),
    /// иначе остаются источник. Журнал: «create» от create_contract, затем «copy».
    /// </summary>
    public static long CopyContract(string connectionString, long sourceId,
        NewContractData data, string expectedRevision, bool withPositions = true)
    {
        var v = ValidateContract(data);
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);
        long id = CopyContractInTransaction(conn, tx, sourceId, v, withPositions,
            _ => BumpRevision(conn, tx));
        tx.Commit();
        return id;
    }

    // The caller owns authorization, selected-input validation and its one
    // transaction. Its revision/journal write runs before both terminal proofs.
    internal static long CopyContractInTransaction(SqlConnection conn, SqlTransaction tx, long sourceId,
        NewContractData v, bool withPositions, Action<long> afterCopy, long? verifiedOrder = null, Action? beforeStructure = null)
    {
        ArgumentNullException.ThrowIfNull(afterCopy);
        // Existing copy reads rely on serializable range protection; owned
        // read-committed callers cannot use this core without reviewed fences.
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Serializable)
            throw new InvalidOperationException("Копирование требует активной Serializable-транзакции вызывающего кода.");
        using var headerTiming = StartupTrace.LiveMeasure("s01_sql_kp_copy_header");
        RequireKpActive(conn, tx, sourceId);

        var src = ReadSourceContract(conn, tx, sourceId, SqlSchemaCompatibility.HasPreviewColumns(conn));
        var (objName, archived) = ReadObjectName(conn, tx, src.ObjectId);
        if (archived)
            throw new InvalidOperationException("Архивный объект нельзя изменять.");
        if (v.BaseContractId is long parentId)
            EnsureBaseContract(conn, tx, parentId, src.ObjectId);

        // Организация из диалога, НДС — по организации; без неё остаются реквизиты источника.
        // A selected legal card may explicitly have no company; copying
        // positions must not restore the source's unrelated organization.
        var company = v.Kind == "main" && v.AgreementId.HasValue ? v.CompanyId : v.CompanyId ?? src.CompanyId;
        var vat = v.CompanyId is long dialogCompany && CompanyVat(conn, tx, dialogCompany) is double rate
            ? rate : src.VatRate;

        string phase = v.Kind == "kp" ? "volumes" : "";
        // Scoped owner already proved its bounded physical destination membership.
        // Keep the old MAX on the unchanged legacy caller only.
        var orderSql = verifiedOrder.HasValue ? "@verifiedOrder"
            : "(SELECT COALESCE(MAX([order]),0)+1 FROM dbo.contracts WHERE object_id=@obj)";
        long? createdAgreementId;
        using (var insert = new SqlCommand(
            @"DECLARE @created table(id bigint NOT NULL,created_order bigint NOT NULL,created_bytes varbinary(max) NOT NULL);
              INSERT dbo.contracts
              (object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,
               transport_amount,source_file,source_sheet,[order],created_at,
               company_id,base_contract_id,smr_mode,smr_percent,note,kp_phase,
               stage_rest,form,m2_mode,pnr_amount,transport_note,transport_cost,locked,locked_by)
              OUTPUT INSERTED.id,INSERTED.[order],CONVERT(varbinary(max),INSERTED.created_at) INTO @created
              VALUES (@obj,@kind,@name,@ksPart,@number,@date,@vat,@smrAmount,
                      @transportAmount,N'',N'',
                      " + orderSql + @",
                      SYSDATETIME(),@company,@base,@smrMode,@smrPercent,N'',@phase,
                      0,@form,@m2Mode,@pnrAmount,@transportNote,@transportCost,0,N'');
              SELECT id,created_order,created_bytes FROM @created;", conn, tx))
        {
            insert.Parameters.Add("@obj", SqlDbType.BigInt).Value = src.ObjectId;
            if (verifiedOrder is long order)
                insert.Parameters.Add("@verifiedOrder", SqlDbType.BigInt).Value = order;
            insert.Parameters.Add("@kind", SqlDbType.NVarChar, 16).Value = v.Kind;
            insert.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = v.Name;
            insert.Parameters.Add("@ksPart", SqlDbType.NVarChar, 255).Value = src.KsSitePart;
            insert.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = v.Number;
            insert.Parameters.Add("@date", SqlDbType.NVarChar, 32).Value = v.Date;
            insert.Parameters.Add("@vat", SqlDbType.Float).Value = vat;
            insert.Parameters.Add("@smrAmount", SqlDbType.Float).Value = src.SmrAmount;
            insert.Parameters.Add("@transportAmount", SqlDbType.Float).Value = src.TransportAmount;
            insert.Parameters.Add("@company", SqlDbType.BigInt).Value = company is null ? DBNull.Value : company.Value;
            insert.Parameters.Add("@base", SqlDbType.BigInt).Value = v.BaseContractId is null ? DBNull.Value : v.BaseContractId.Value;
            insert.Parameters.Add("@smrMode", SqlDbType.NVarChar, 8).Value = src.SmrMode;
            insert.Parameters.Add("@smrPercent", SqlDbType.Float).Value = src.SmrPercent;
            insert.Parameters.Add("@phase", SqlDbType.NVarChar, 24).Value = phase;
            insert.Parameters.Add("@form", SqlDbType.NVarChar, 32).Value = src.Form;
            insert.Parameters.Add("@m2Mode", SqlDbType.NVarChar, 8).Value = src.M2Mode;
            insert.Parameters.Add("@pnrAmount", SqlDbType.Float).Value = src.PnrAmount;
            insert.Parameters.Add("@transportNote", SqlDbType.NVarChar, -1).Value = src.TransportNote;
            insert.Parameters.Add("@transportCost", SqlDbType.Float).Value =
                src.TransportCost is double cost ? cost : DBNull.Value;
            CreatedContractEvidence createdEvidence;
            using (var created = insert.ExecuteReader())
                createdEvidence = ReadCreatedContractEvidence(created);
            long id = createdEvidence.Id;
            if (id == sourceId || verifiedOrder.HasValue && createdEvidence.Order != verifiedOrder.Value)
                throw new DBConcurrencyException("Неоднозначный ID скопированного договора.");

            var agreementId = SqlServerAgreements.AttachNewDocument(conn, tx, id,
                out createdAgreementId, v.AgreementId, sourceId, validateNewAnnex: true);
            SqlServerAgreements.SetAnnexNumber(conn, tx, id, v.AnnexNumber);
            Log(conn, tx, "contract", id, "create",
                objName + ": " + Documents.ContractTitleText(v.Kind, v.Number, v.Date, v.Name), id, src.ObjectId);
            Log(conn, tx, "contract", id, "copy", "из «" + src.Title + "»", id, src.ObjectId);

            if (src.DiscountPercent is not null)
            {
                using var discount = new SqlCommand("""
                    UPDATE dst SET discount_percent=src.discount_percent
                    FROM dbo.contracts dst CROSS JOIN dbo.contracts src
                    WHERE dst.id=@dst AND src.id=@src
                    """, conn, tx);
                discount.Parameters.Add("@dst", SqlDbType.BigInt).Value=id;
                discount.Parameters.Add("@src", SqlDbType.BigInt).Value=sourceId;
                if(discount.ExecuteNonQuery()!=1)
                    throw new DBConcurrencyException("Не удалось скопировать итоговую скидку договора.");
            }
            headerTiming?.Dispose();
            beforeStructure?.Invoke();
            using (StartupTrace.LiveMeasure("s01_sql_kp_copy_create_output_maps"))
                SqlPositionCopy.BeginCrossDocumentMap(conn, tx);
            if (withPositions)
                CopyStructure(conn, tx, sourceId, id);
            afterCopy(id);
            using (StartupTrace.LiveMeasure("s01_sql_kp_copy_terminal_header"))
                VerifyCopiedTarget(createdEvidence, agreementId);
            using (StartupTrace.LiveMeasure("s01_sql_kp_copy_terminal_output_compare"))
                SqlPositionCopy.VerifyContractMap(conn, tx, sourceId, id, withPositions);
            return id;
        }

        void VerifyCopiedTarget(CreatedContractEvidence created, long? agreementId)
        {
            int initialStart = src.DiscountPercent is null ? 22 : 24;
            var legalEnabled = SqlServerAgreements.Enabled(conn, tx);
            if (createdAgreementId is not null && (!legalEnabled || agreementId != createdAgreementId))
                throw new DBConcurrencyException("Не подтверждена юридическая карточка, созданная при копировании.");
            var legalColumns = legalEnabled
                ? ",d.agreement_id,d.annex_number"
                : ",CONVERT(bigint,NULL),N''";
            // Only a card inserted by this copy belongs to its generated graph. Reuse the
            // existing legal PK probe; a selected or inherited card is not a copied postimage.
            var generatedLegalFence = createdAgreementId is null ? "" : """
                        AND a.id=@createdAgreement AND NOT EXISTS(
                            SELECT DATALENGTH(d.number),CONVERT(varbinary(max),d.number),@legalDate,d.company_id
                            EXCEPT SELECT DATALENGTH(a.number),CONVERT(varbinary(max),a.number),a.agreement_date,a.company_id)
                """;
            var legalFence = legalEnabled ? """
                AND (d.agreement_id IS NULL OR EXISTS(
                    SELECT 1 FROM dbo.agreements a WHERE a.id=d.agreement_id AND a.object_id=d.object_id AND a.archived=0
                """ + "\n" + generatedLegalFence + """
                    ))
                AND (d.base_contract_id IS NULL OR EXISTS(
                    SELECT 1 FROM dbo.contracts p WHERE p.id=d.base_contract_id
                        AND (p.agreement_id=d.agreement_id OR (p.agreement_id IS NULL AND d.agreement_id IS NULL))))
                """ : "";
            using var proof = new SqlCommand("""
                SELECT d.id,d.object_id,d.[order],d.kind,d.name,d.number,d.[date],d.company_id,d.base_contract_id,
                    d.vat_rate,d.form,d.ks_site_part,d.smr_mode,d.smr_percent,d.smr_amount,d.transport_amount,
                    d.m2_mode,d.pnr_amount,d.transport_note,d.transport_cost
                """ + legalColumns + (src.DiscountPercent is null ? "" : ",s.discount_percent,d.discount_percent") + """
                    ,CONVERT(varbinary(max),d.created_at),d.kp_phase,d.note,d.source_file,d.source_sheet,d.locked_by
                 FROM dbo.contracts d JOIN dbo.objects o ON o.id=d.object_id AND o.archived=0
                 JOIN dbo.contracts s ON s.id=@source AND s.object_id=d.object_id
                 WHERE d.id=@id AND d.stage_of IS NULL AND d.stage_rest=0 AND d.locked=0
                    AND (d.base_contract_id IS NULL OR EXISTS(
                        SELECT 1 FROM dbo.contracts p WHERE p.id=d.base_contract_id AND p.object_id=d.object_id
                            AND p.kind IN (N'main',N'kp') AND p.stage_of IS NULL))
                """ + "\n" + legalFence, conn, tx);
            proof.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceId;
            proof.Parameters.Add("@id", SqlDbType.BigInt).Value = created.Id;
            if (createdAgreementId is long legalId)
            {
                proof.Parameters.Add("@createdAgreement", SqlDbType.BigInt).Value = legalId;
                proof.Parameters.Add("@legalDate", SqlDbType.Date).Value =
                    (object?)SqlServerAgreements.Date(v.Date) ?? DBNull.Value;
            }
            using var actual = proof.ExecuteReader();
            string? Text(int i) => actual.IsDBNull(i) ? null : actual.GetString(i);
            long? OptionalId(int i) => actual.IsDBNull(i) ? null : SqlInteger.ReadInt64(actual, i);
            double Number(int i) => Convert.ToDouble(actual.GetValue(i), CultureInfo.InvariantCulture);
            double? OptionalNumber(int i) => actual.IsDBNull(i) ? null : Number(i);
            if (actual.FieldCount != initialStart + 6 || !actual.Read() ||
                SqlInteger.ReadInt64(actual, 0) != created.Id || SqlInteger.ReadInt64(actual, 1) != src.ObjectId ||
                SqlInteger.ReadInt64(actual, 2) != created.Order || Text(3) != v.Kind || Text(4) != v.Name ||
                Text(5) != v.Number || Text(6) != v.Date || OptionalId(7) != company ||
                OptionalId(8) != v.BaseContractId ||
                (verifiedOrder.HasValue ? !MatchesScopedCopyVat(actual.GetValue(9), vat) : Number(9) != vat) ||
                Text(10) != src.Form ||
                Text(11) != src.KsSitePart || Text(12) != src.SmrMode || Number(13) != src.SmrPercent ||
                Number(14) != src.SmrAmount || Number(15) != src.TransportAmount || Text(16) != src.M2Mode ||
                Number(17) != src.PnrAmount || Text(18) != src.TransportNote || OptionalNumber(19) != src.TransportCost ||
                OptionalId(20) != agreementId || (legalEnabled && v.Kind == "main" && Text(21) != v.AnnexNumber) ||
                (src.DiscountPercent is { } discount && !MatchesCopiedContractDiscount(actual, 22, discount)) ||
                !MatchesCopiedContractInitialValues(actual, initialStart, created.CreatedAt, phase) ||
                actual.Read() || actual.NextResult())
                throw new DBConcurrencyException("Не подтверждены реквизиты или связи скопированного договора.");
        }
    }

    // The reviewed S-01 copy must certify the native FLOAT stored after
    // the journal, rather than a decimal conversion or numeric equality.
    internal static bool MatchesScopedCopyVat(object? actual, double expected) =>
        actual is double native && BitConverter.DoubleToInt64Bits(native) == BitConverter.DoubleToInt64Bits(expected);

    // ---------------------------------------------------------------- внутреннее копирование

    internal static bool MatchesCopiedContractInitialValues(DbDataReader actual, int first,
        byte[] expectedCreatedAt, string expectedPhase)
    {
        if (actual.GetValue(first) is not byte[] createdAt || !expectedCreatedAt.AsSpan().SequenceEqual(createdAt) ||
            actual.GetValue(first + 1) is not string phase || phase != expectedPhase)
            return false;
        // The copy INSERT explicitly resets note, file, sheet and lock author
        // to empty text; NULL or a space is not the value that was written.
        for (int i = first + 2; i < first + 6; i++)
            if (actual.GetValue(i) is not string { Length: 0 })
                return false;
        return true;
    }

    internal static bool MatchesCopiedContractDiscount(DbDataReader actual, int sourceOrdinal, SqlWriteValue original)
    {
        // Agreement between source and copy alone is insufficient if an
        // earlier business trigger changed the value both ended up sharing.
        var witness = new SqlNativeValueWitness();
        return witness.Matches(actual, sourceOrdinal, original) && witness.Matches(actual, sourceOrdinal + 1, original);
    }

    private sealed record SourceContract(long ObjectId, long? CompanyId, double VatRate,
        string Kind, string Number, string Date, string Name, string Title,
        string SmrMode, double SmrPercent, double SmrAmount, double TransportAmount,
        string M2Mode, double PnrAmount, double? TransportCost, string TransportNote,
        string KsSitePart, string Form, SqlWriteValue? DiscountPercent);

    private static SourceContract ReadSourceContract(SqlConnection conn, SqlTransaction tx, long id, bool captureDiscount)
    {
        using var cmd = new SqlCommand(
            "SELECT object_id,company_id,vat_rate,kind,number,[date],name,smr_mode,smr_percent," +
            "smr_amount,transport_amount,m2_mode,pnr_amount,transport_cost,transport_note," +
            "ks_site_part,form" + (captureDiscount ? ",discount_percent" : "") +
            " FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new ArgumentException("Документ не найден.");
        string Text(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        double Dbl(int i) => Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture);
        var kind = Text(3);
        var number = Text(4);
        var date = Text(5);
        var name = Text(6);
        return new SourceContract(
            Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
            r.IsDBNull(1) ? null : Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture),
            Dbl(2), kind, number, date, name,
            Documents.ContractTitleText(kind, number, date, name),
            Text(7), Dbl(8), Dbl(9), Dbl(10), Text(11), Dbl(12),
            r.IsDBNull(13) ? null : Dbl(13), Text(14), Text(15), Text(16),
            captureDiscount ? SqlWriteValue.From(r.IsDBNull(17) ? null : r.GetValue(17)) : null);
    }

    private static (string Name, bool Archived) ReadObjectName(SqlConnection conn, SqlTransaction tx, long objectId)
    {
        using var cmd = new SqlCommand(
            "SELECT name,archived FROM dbo.objects WITH (HOLDLOCK) WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        using var r = cmd.ExecuteReader();
        if (!r.Read()) throw new ArgumentException("Объект не найден.");
        return (r.GetString(0), Convert.ToBoolean(r.GetValue(1), CultureInfo.InvariantCulture));
    }

    private static void EnsureBaseContract(SqlConnection conn, SqlTransaction tx, long baseId, long objectId)
    {
        using var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.contracts WITH (HOLDLOCK) " +
            "WHERE id=@id AND object_id=@obj AND kind IN (N'main',N'kp') AND stage_of IS NULL", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = baseId;
        cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
        if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 1)
            throw new ArgumentException("Исходный договор не найден в этом объекте.");
    }

    // Preserve the legacy dialog's explicit decimal rate, the native rate
    // of a newly selected company when no explicit rate was submitted, and
    // the existing fallback for clear, same-company, or missing directory rate.
    internal static double ResolveContractCompanyVat(long? oldCompany, long? company, double oldVat,
        decimal? submittedVat, Func<long, double?> readCompanyVat)
    {
        var vat = (double)(submittedVat ?? (decimal)oldVat);
        return submittedVat is null && company != oldCompany &&
            company is long selected && readCompanyVat(selected) is double native
            ? native : vat;
    }

    private static double? CompanyVat(SqlConnection conn, SqlTransaction tx, long companyId)
    {
        using var cmd = new SqlCommand(
            "SELECT vat_rate FROM dbo.companies WITH (HOLDLOCK) WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = companyId;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToDouble(value, CultureInfo.InvariantCulture);
    }

    private sealed record SystemCopy(long Id, long? ParentId, long Order, string Name,
        string Heading, double? SmrAmount, string SourceNum);

    /// <summary>Разделы источника в порядке показа; подразделы остаются за своим разделом.</summary>
    private static List<SystemCopy> LoadSystemCopies(SqlConnection conn, SqlTransaction tx, long contractId)
    {
        var list = new List<SystemCopy>();
        using var cmd = new SqlCommand(
            "SELECT id,parent_id,[order],name,heading,smr_amount,source_num " +
            "FROM dbo.systems WITH (HOLDLOCK) WHERE contract_id=@id ORDER BY [order],id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new SystemCopy(
                Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture),
                r.IsDBNull(1) ? null : Convert.ToInt64(r.GetValue(1), CultureInfo.InvariantCulture),
                Convert.ToInt64(r.GetValue(2), CultureInfo.InvariantCulture),
                r.GetString(3),
                r.IsDBNull(4) ? "" : r.GetString(4),
                r.IsDBNull(5) ? null : Convert.ToDouble(r.GetValue(5), CultureInfo.InvariantCulture),
                r.IsDBNull(6) ? "" : r.GetString(6)));
        return list;
    }

    private static void CopyStructure(SqlConnection conn, SqlTransaction tx, long sourceId, long targetId)
    {
        using var sectionsTiming=StartupTrace.LiveMeasure("s01_sql_kp_copy_sections");
        var made = new Dictionary<long, long>();
        var systems = LoadSystemCopies(conn, tx, sourceId);
        // Keep legacy source order and parent resolution (only earlier sections can
        // supply a parent), but send bounded statement-preserving batches.
        foreach (var chunk in systems.Chunk(SqlPositionCopy.BatchSize))
        {
            using var insert = new SqlCommand { Connection = conn, Transaction = tx };
            insert.Parameters.Add("@contract", SqlDbType.BigInt).Value = targetId;
            var sql = new System.Text.StringBuilder(
                """
                SET NOCOUNT ON;
                DECLARE @made TABLE(src bigint PRIMARY KEY,dst bigint NOT NULL UNIQUE,src_parent bigint NULL,
                    dst_order bigint NOT NULL,dst_name varbinary(max) NULL,dst_heading varbinary(max) NULL,
                    dst_source_num varbinary(max) NULL,dst_smr_amount varbinary(max) NULL,dst_parent bigint NULL);
                """);
            var expected = new HashSet<long>();
            for (var index = 0; index < chunk.Length; index++)
            {
                var sy = chunk[index];
                if (made.ContainsKey(sy.Id) || !expected.Add(sy.Id))
                    throw new DBConcurrencyException("Повтор исходного раздела при копировании.");
                var suffix = index.ToString(CultureInfo.InvariantCulture);
                var source = "@src" + suffix;
                var originalParent = "@srcParent" + suffix;
                var parent = "NULL";
                insert.Parameters.Add(source, SqlDbType.BigInt).Value = sy.Id;
                insert.Parameters.Add(originalParent, SqlDbType.BigInt).Value = (object?)sy.ParentId ?? DBNull.Value;
                if (sy.ParentId is long parentId && parentId != sy.Id)
                {
                    if (made.TryGetValue(parentId, out var mapped))
                    {
                        parent = "@parent" + suffix;
                        insert.Parameters.Add(parent, SqlDbType.BigInt).Value = mapped;
                    }
                    else if (expected.Contains(parentId))
                    {
                        var oldParent = "@oldParent" + suffix;
                        insert.Parameters.Add(oldParent, SqlDbType.BigInt).Value = parentId;
                        sql.Append("IF NOT EXISTS(SELECT 1 FROM @made WHERE src=").Append(oldParent)
                            .Append(") THROW 51007,'Missing exact copied section parent',1;");
                        parent = "(SELECT dst FROM @made WHERE src=" + oldParent + ")";
                    }
                }
                var name = "@name" + suffix;
                var order = "@order" + suffix;
                var amount = "@smrAmount" + suffix;
                var heading = "@heading" + suffix;
                var sourceNum = "@sourceNum" + suffix;
                insert.Parameters.Add(name, SqlDbType.NVarChar, 255).Value = sy.Name;
                insert.Parameters.Add(order, SqlDbType.BigInt).Value = sy.Order;
                insert.Parameters.Add(amount, SqlDbType.Float).Value =
                    sy.SmrAmount is double value ? value : DBNull.Value;
                insert.Parameters.Add(heading, SqlDbType.NVarChar, 255).Value = sy.Heading;
                insert.Parameters.Add(sourceNum, SqlDbType.NVarChar, 32).Value = sy.SourceNum;
                sql.Append($"""
                    INSERT dbo.systems (contract_id,parent_id,name,[order],smr_amount,heading,source_num)
                    OUTPUT {source},inserted.id,{originalParent},
                        inserted.[order],CONVERT(varbinary(max),inserted.name),CONVERT(varbinary(max),inserted.heading),
                        CONVERT(varbinary(max),inserted.source_num),CONVERT(varbinary(max),inserted.smr_amount),
                        inserted.parent_id INTO @made
                    VALUES (@contract,{parent},{name},{order},{amount},{heading},{sourceNum});
                    IF @@ROWCOUNT<>1 THROW 51007,'Section copy insert count changed',1;
                    """);
            }
            // The keyed OUTPUT is the pre-trigger target postimage; keep exact native bytes for the final proof.
            const string map = "src,dst,src_parent,dst_parent,dst_order,dst_name,dst_heading,dst_source_num,dst_smr_amount";
            sql.Append("INSERT #cross_copy_sections(").Append(map).Append(") SELECT ").Append(map).Append(" FROM @made;");
            sql.Append("SELECT src,dst FROM @made;");
            insert.CommandText = sql.ToString();
            using var result = insert.ExecuteReader();
            while (result.Read())
            {
                var source = SqlInteger.ReadInt64(result, 0);
                var target = SqlInteger.ReadInt64(result, 1);
                if (!expected.Remove(source) || target <= 0 || !made.TryAdd(source, target))
                    throw new DBConcurrencyException("Неоднозначный результат копирования раздела.");
            }
            if (result.NextResult() || expected.Count != 0)
                throw new DBConcurrencyException("Не все исходные разделы скопированы.");
        }
        sectionsTiming?.Dispose();
        // Every source system is mapped before one contract-wide position projection.
        // Bounded inserts may span systems while m² metadata sees the complete map.
        SqlPositionCopy.CopyContract(conn, tx, sourceId, made,
            extra => AreaCollapsePlan.RemapOriginalLocation(extra, made));
    }

    /// <summary>Реквизиты документа для диалога свойств (та же запись, что и в SQLite-линии).</summary>
    public static ContractInfo ReadContract(SqlConnection conn, long id) =>
        ReadContractPropertiesRow(conn, null, id).Display;

    // Preserve native editable text beside the familiar empty-string display.
    // The row identity lives in Display; neither the SQL reader nor decoder
    // establishes write admission on its own.
    internal readonly record struct ContractPropertiesRow(ContractInfo Display,
        string? Name, string? Note, string? Form);

    private static ContractPropertiesRow ReadContractPropertiesRow(SqlConnection conn,
        SqlTransaction? tx, long id, bool lockForWrite = false)
    {
        if (lockForWrite && tx is null)
            throw new ArgumentNullException(nameof(tx));
        using var cmd = new SqlCommand(
            "SELECT id,object_id,kind,number,[date],name,company_id,base_contract_id,vat_rate,note,form," +
            "locked,stage_of,smr_mode,smr_percent,smr_amount,transport_amount,m2_mode,pnr_amount," +
            "transport_cost,transport_note,ks_site_part FROM dbo.contracts " +
            (lockForWrite ? "WITH (UPDLOCK,HOLDLOCK) " : "") + "WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var reader = cmd.ExecuteReader();
        return DecodeContractPropertiesRow(reader);
    }

    internal static ContractPropertiesRow DecodeContractPropertiesRow(DbDataReader r)
    {
        if (!r.Read()) throw new ArgumentException("Документ не найден.");
        string? NativeText(int i) => r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);
        string Text(int i) => NativeText(i) ?? "";
        double Dbl(int i) => Convert.ToDouble(r.GetValue(i), CultureInfo.InvariantCulture);
        long? Id(int i) => r.IsDBNull(i) ? null : Convert.ToInt64(r.GetValue(i), CultureInfo.InvariantCulture);
        var name = NativeText(5);
        var note = NativeText(9);
        var form = NativeText(10);
        var display = new ContractInfo(
            Id(0)!.Value, Id(1)!.Value, Text(2), Text(3), Text(4), name ?? "",
            Id(6), Id(7), Dbl(8), note ?? "", form ?? "",
            Convert.ToBoolean(r.GetValue(11), CultureInfo.InvariantCulture), Id(12),
            Text(13), Dbl(14), Dbl(15), Dbl(16), Text(17), Dbl(18),
            r.IsDBNull(19) ? null : Dbl(19), Text(20), Text(21));
        return new(display, name, note, form);
    }

    /// <summary>
    /// Реквизиты документа (services.update_contract / UpdateContract SQLite-линии): меняются
    /// только реально изменившиеся поля, журнал одной записью с перечислением; подписанные
    /// документы и этапы не меняются. При смене организации без явного НДС он берётся
    /// по организации. Возвращает true, если что-то изменилось.
    /// </summary>
    public static bool UpdateContract(string connectionString, long id,
        ContractProperties properties, string expectedRevision, ContractHeaderScope? original = null)
    {
        var value = NormalizeContractProperties(id, properties);
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        // Only ordinary title/note/tag edits have a narrow scope. Changes
        // to legal/financial identity retain the strict global guard.
        var scoped = original is not null && IsOrdinaryContractHeaderEdit(original, value);
        if (scoped) LockHeaderRevision(conn, tx, expectedRevision, original!.Revision);
        else CheckRevision(conn, tx, expectedRevision);
        if (original is not null && original.Revision != expectedRevision)
            throw new DBConcurrencyException("Свойства этого документа изменились. Откройте их заново.");
        if (!ApplyContractProperties(conn, tx, id, value, original, out _)) return false;
        BumpRevision(conn, tx);
        tx.Commit();
        return true;
    }

    private static ContractProperties NormalizeContractProperties(long id, ContractProperties properties)
    {
        if (properties is null) throw new ArgumentNullException(nameof(properties));
        if (properties.Kind is not ("kp" or "main" or "dop"))
            throw new ArgumentException("Недопустимый тип документа.");
        var value = properties.Normalize();
        if (value.AgreementId is <= 0 || value.Kind != "main" && value.AgreementId.HasValue)
            throw new ArgumentException("Юридический договор выбирается только для приложения.");
        if (value.BaseContractId == id || value.BaseContractId is <= 0)
            throw new ArgumentException("Некорректная привязка исходного договора.");
        if (!Documents.IsValidDocumentDate(value.Date) || value.Number.Length > 64 ||
            value.Date.Length > 32 || value.Name.Length > 255 || value.Form.Length > 32 ||
            value.VatRate is < 0m or > 100m)
            throw new ArgumentException("Некорректные реквизиты документа.");
        return value;
    }

    // The dialog always trims its title on submit, even when only another
    // field was edited. Keep the original native value for that round trip.
    internal static string? ResolveOrdinaryContractName(string? nativeName,string submittedName) =>
        StringComparer.Ordinal.Equals(nativeName?.Trim() ?? "",submittedName) ? nativeName : submittedName;

    // The caller supplies admission, a transaction and normalized values. Keep
    // dependency checks, DML and audit in this transaction; no protocol or commit.
    private static bool ApplyContractProperties(SqlConnection conn, SqlTransaction tx, long id,
        ContractProperties value, ContractHeaderScope? original, out WorkspaceAuditEvidence? audit, bool captureAudit = false)
    {
        audit = null;
        RequireKpActive(conn, tx, id);

        var current = ReadContractPropertiesRow(conn, tx, id, lockForWrite: true);
        var old = current.Display;
        if (old.Locked)
            throw new InvalidOperationException("Документ подписан. Изменение реквизитов недоступно.");
        if (old.StageOf is not null)
            throw new InvalidOperationException("Это этап другого документа. Реквизиты меняются у полного КП.");
        if (ReadObjectName(conn, tx, old.ObjectId).Archived)
            throw new InvalidOperationException("Архивный объект нельзя изменять.");

        if (original is not null)
        {
            if (original.Info != old ||
                original.Document.Id != id || original.Document.ObjectId != old.ObjectId)
                throw new DBConcurrencyException("Свойства этого документа изменились. Откройте их заново.");
            RequireOriginalDocumentMetadata(conn, tx, original.Document);
            RequireOriginalTags(conn, tx, old.Form, value.Form, original.Tags);
        }

        // Preserve legacy unlinked DS when editing unrelated properties, but
        // never create a new broken link or change an existing link to null.
        var linkChanged = old.Kind != value.Kind || old.BaseContractId != value.BaseContractId;
        if (linkChanged && value.Kind == "dop")
        {
            if (value.BaseContractId is not long parentId)
                throw new ArgumentException("Для допсоглашения выбери исходный договор.");
            EnsureBaseContract(conn, tx, parentId, old.ObjectId);
        }
        if (old.Kind != "dop" && value.Kind == "dop")
        {
            using var children = new SqlCommand(
                "SELECT TOP(1) id FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) " +
                "WHERE base_contract_id=@id OR stage_of=@id", conn, tx);
            children.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (children.ExecuteScalar() is not null)
                throw new InvalidOperationException("У документа есть дочерние документы. Сначала проверь связи.");
        }
        var legalEnabled = SqlServerAgreements.Enabled(conn, tx);
        var previousLegal = legalEnabled ? SqlServerAgreements.DocumentAgreementId(conn, id, tx) : null;
        var requestedLegal = legalEnabled
            ? AgreementEditPolicy.ResolveRequested(value.Kind, old.Kind, previousLegal, value.AgreementId,
                linkChanged, value.BaseContractId is long legalBase
                    ? SqlServerAgreements.DocumentAgreementId(conn, legalBase, tx) : null)
            : null;
        var legalChanged = legalEnabled && previousLegal != requestedLegal;
        if ((linkChanged || legalChanged || old.Number != value.Number) &&
            (previousLegal is long fromLegal && SqlServerKsExplicitGroups.Read(conn, tx, fromLegal).Groups.Length != 0 ||
             requestedLegal is long toLegal && SqlServerKsExplicitGroups.Read(conn, tx, toLegal).Groups.Length != 0))
            throw new InvalidOperationException("Юридический договор содержит сохранённую КС-3. Изменение состава или номера договора требует разъединения.");

        if (legalEnabled && (legalChanged || old.Kind != value.Kind))
        {
            using var children = new SqlCommand(
                "SELECT TOP(1) id FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) " +
                "WHERE base_contract_id=@id OR stage_of=@id", conn, tx);
            children.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (children.ExecuteScalar() is not null)
                throw new InvalidOperationException("У документа есть дочерние документы. Перепривязка юридического договора запрещена.");
        }
        if (linkChanged || legalChanged)
        {
            using var signed = new SqlCommand(
                "SELECT TOP(1) id FROM dbo.acts WITH (UPDLOCK,HOLDLOCK) WHERE contract_id=@id AND signed=1", conn, tx);
            signed.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (signed.ExecuteScalar() is not null)
                throw new InvalidOperationException("Документ содержит подписанные КС-2. Изменение типа или привязки запрещено.");
        }

        var changes = new Dictionary<string, object?>();
        var details = new List<string>();
        // Формат деталей — как services.update_contract в Python-эталоне: «поле»: «старое» → «новое».
        void Compare(string field, object? before, object? after)
        {
            var same = before is null ? after is null : before.Equals(after);
            if (same) return;
            changes[field] = after;
            details.Add($"{field}: «{before ?? ""}» → «{after ?? ""}»");
        }

        Compare("kind", old.Kind, value.Kind);
        Compare("number", old.Number, value.Number);
        Compare("date", old.Date, value.Date);
        if (original is not null && IsOrdinaryContractHeaderEdit(original, value))
            Compare("name", current.Name, ResolveOrdinaryContractName(current.Name, value.Name));
        else Compare("name", old.Name, value.Name);
        Compare("company_id", old.CompanyId, value.CompanyId);
        Compare("base_contract_id", old.BaseContractId, value.BaseContractId);

        var vat = ResolveContractCompanyVat(old.CompanyId, value.CompanyId, old.VatRate, value.VatRate,
            newCompany => CompanyVat(conn, tx, newCompany));
        Compare("vat_rate", old.VatRate, vat);

        Compare("note", old.Note, value.Note);
        Compare("form", old.Form, value.Form);

        if (legalEnabled)
        {
            if (requestedLegal is long chosen &&
                SqlServerAgreements.Read(conn, old.ObjectId, tx).All(a => a.Id != chosen))
                throw new ArgumentException("Выбранный договор относится к другому объекту или архивирован.");
            Compare("agreement_id", previousLegal, requestedLegal);
            if (value.AnnexNumber is not null && value.Kind == "main")
            {
                if(value.AnnexNumber.Length>200)throw new ArgumentException("Номер приложения превышает 200 символов.");
                Compare("annex_number",SqlServerAgreements.AnnexNumber(conn,id,tx),value.AnnexNumber.Trim());
            }
            else if (old.Kind == "main" && value.Kind != "main")
                Compare("annex_number", SqlServerAgreements.AnnexNumber(conn,id,tx), "");
        }
        if (changes.Count == 0) return false;

        WriteContractHeaderFields(conn, tx, id, changes);
        if (legalEnabled && (linkChanged || legalChanged))
            SqlServerAgreements.AttachNewDocument(conn, tx, id, requestedLegal,
                validateNewAnnex: old.Kind != "main" && value.Kind == "main" ||
                    linkChanged && value.Kind == "dop");
        audit = Log(conn, tx, "contract", id, "update", string.Join("; ", details), id, old.ObjectId, captureExact: captureAudit);
        RequireUnchangedSignedHeaderMoney(conn, tx, id, changes.Keys);
        return true;
    }

    // Signed act lines store the price and quantity but their totals still
    // read vat_rate and form from the owning document. Guard changes to
    // precisely those fields (including auto-VAT from a new company).
    private static void RequireUnchangedSignedHeaderMoney(SqlConnection conn, SqlTransaction tx,
        long id, IEnumerable<string> fields)
    {
        if (!fields.Any(field => field is "vat_rate" or "form")) return;
        using var signed = new SqlCommand("""
            SELECT TOP(1) id FROM dbo.acts WITH (UPDLOCK,HOLDLOCK)
            WHERE contract_id=@id AND (signed IS NULL OR signed<>0);
            """, conn, tx);
        signed.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        if (signed.ExecuteScalar() is not null)
            throw new InvalidOperationException("Документ содержит подписанные КС-2. Изменение НДС и формы запрещено.");
    }

    private static void WriteContractHeaderFields(SqlConnection conn, SqlTransaction tx, long id,
        IReadOnlyDictionary<string, object?> changes)
    {
        RequireUnchangedSignedHeaderMoney(conn, tx, id, changes.Keys);
        var set = string.Join(", ", changes.Keys.Select(c => $"[{c}]=@{c}"));
        using var update = new SqlCommand($"UPDATE dbo.contracts SET {set} WHERE id=@id", conn, tx);
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        foreach (var (field, after) in changes)
        {
            if (after is null) update.Parameters.AddWithValue($"@{field}", DBNull.Value);
            else if (after is double d) update.Parameters.AddWithValue($"@{field}", d);
            else if (after is long l) update.Parameters.AddWithValue($"@{field}", l);
            else update.Parameters.AddWithValue($"@{field}", after);
        }
        if (SqlDmlCount.Execute(update) != 1) throw new DBConcurrencyException("Документ был удалён.");
    }

    /// <summary>
    /// Этап подготовки КП (kp_workflow.set_phase эталона): только родительское КП,
    /// без этапов и блокировки; журнал — «Подготовка КП: старый → новый».
    /// </summary>
    public static bool SetKpPhase(string connectionString, long id, string phase, string expectedRevision)
    {
        RequirePilotDatabase(connectionString);
        if (!string.IsNullOrEmpty(phase) &&
            !KpWorkflowPhases.ContainsKey(phase))
            throw new ArgumentException("Неизвестный этап подготовки.");
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);
        RequireKpActive(conn, tx, id);

        string oldPhase = "", kind = "";
        long objectId = 0;
        bool locked = false;
        int? stageOf = null;
        using (var read = new SqlCommand(
            "SELECT kind, ISNULL(kp_phase,''), object_id, locked, stage_of " +
            "FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Документ не найден.");
            kind = r.IsDBNull(0) ? "" : r.GetString(0);
            oldPhase = r.IsDBNull(1) ? "" : r.GetString(1);
            objectId = Convert.ToInt64(r.GetValue(2), CultureInfo.InvariantCulture);
            locked = !r.IsDBNull(3) && Convert.ToBoolean(r.GetValue(3), CultureInfo.InvariantCulture);
            stageOf = r.IsDBNull(4) ? null : Convert.ToInt32(r.GetValue(4), CultureInfo.InvariantCulture);
        }
        if (kind != "kp" || stageOf is not null)
            throw new InvalidOperationException("Этап подготовки задаётся для родительского КП.");
        if (locked) throw new InvalidOperationException("Документ подписан — этап не меняется.");
        if (ReadObjectName(conn, tx, objectId).Archived)
            throw new InvalidOperationException("Архивный объект нельзя изменять.");
        if ((oldPhase ?? "") == (phase ?? "")) return false;

        using (var update = new SqlCommand(
            "UPDATE dbo.contracts SET kp_phase=@phase WHERE id=@id", conn, tx))
        {
            update.Parameters.Add("@phase", SqlDbType.NVarChar, 32).Value = (object?)phase ?? DBNull.Value;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (update.ExecuteNonQuery() != 1) throw new DBConcurrencyException("Документ был удалён.");
        }
        var oldTitle = PhaseTitle(oldPhase);
        var newTitle = PhaseTitle(phase);
        Log(conn, tx, "contract", id, "update", $"Подготовка КП: {oldTitle} → {newTitle}", id, objectId);
        BumpRevision(conn, tx);
        tx.Commit();
        return true;
    }

    /// <summary>kp_workflow.PHASES: ключ → заголовок для журнала и кнопки.</summary>
    public static readonly IReadOnlyDictionary<string, string> KpWorkflowPhases =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["volumes"] = "Объёмы · Дима",
            ["prices"] = "Цены · Наташа",
            ["review"] = "СМР и проверка · Андрей Викторович",
            ["ready"] = "Готово к отправке",
            ["sent"] = "Отправлено заказчику",
        };

    public static string PhaseTitle(string? phase) =>
        phase is not null && KpWorkflowPhases.TryGetValue(phase, out var title)
            ? title : "Этап подготовки не указан";

    /// <summary>
    /// Заблокировать / разблокировать смету (toggle_lock эталона): подписанные цены
    /// и строки не меняются случайно. locked_by = текущий пользователь Windows.
    /// </summary>
    public static bool SetContractLocked(string connectionString, long id, bool locked, string expectedRevision)
    {
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);
        var changed = ApplyContractLocked(conn, tx, id, locked);
        if (changed is null) return false;
        BumpRevision(conn, tx);
        VerifyContractLocked(conn, tx, id, changed);
        tx.Commit();
        return true;
    }

    private sealed record ContractLockState(long ObjectId, string Kind, string Number, string Name,
        bool Locked, string? LockedBy, DateTime? LockedAt);

    // Transaction-local business operation: no revision, commit or connection ownership.
    private static ContractLockState? ApplyContractLocked(SqlConnection conn, SqlTransaction tx, long id, bool locked,
        string? confirmedUser = null, DateTime? confirmedAt = null)
    {
        RequireKpActive(conn, tx, id);

        long objectId = 0;
        string title = "";
        bool wasLocked = false;
        string kind, number, name;
        using (var read = new SqlCommand(
            "SELECT object_id, kind, ISNULL(number,''), ISNULL(name,''), ISNULL(locked,0), ISNULL(stage_rest,0) " +
            "FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var r = read.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Документ не найден.");
            objectId = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
            kind = r.IsDBNull(1) ? "" : r.GetString(1);
            number = r.GetString(2);
            name = r.GetString(3);
            title = KindTitle(kind) + (number.Length == 0 ? "" : $" № {number}") +
                    (name.Length == 0 ? "" : $" — {name}");
            wasLocked = !r.IsDBNull(4) && Convert.ToBoolean(r.GetValue(4), CultureInfo.InvariantCulture);
            if (Convert.ToBoolean(r.GetValue(5), CultureInfo.InvariantCulture))
                throw new InvalidOperationException("Расчётный остаток нельзя разблокировать или подписать.");
        }
        if (ReadObjectName(conn, tx, objectId).Archived)
            throw new InvalidOperationException("Архивный объект нельзя изменять.");
        if (wasLocked == locked) return null;
        var user = confirmedUser ?? Environment.UserName;
        ContractLockState changed;
        using (var update = new SqlCommand(
            "DECLARE @changed TABLE(id bigint,locked bit,locked_by nvarchar(64),locked_at datetime2(7)); " +
            "UPDATE dbo.contracts SET locked=@locked, locked_by=@who, locked_at=@at " +
            "OUTPUT INSERTED.id,INSERTED.locked,INSERTED.locked_by,INSERTED.locked_at INTO @changed WHERE id=@id; " +
            "SELECT id,locked,locked_by,locked_at FROM @changed;", conn, tx))
        {
            update.Parameters.Add("@locked", SqlDbType.Bit).Value = locked;
            // locked_by NOT NULL по схеме (schema_reference, Pilot): разблокировка пишет
            // пустую строку — каноническое значение неподписанного документа
            // (CreateEmptyContract), а не NULL: NULL ронял UPDATE и откатывал запись.
            update.Parameters.Add("@who", SqlDbType.NVarChar, 64).Value = locked ? user : "";
            var at = update.Parameters.Add("@at", SqlDbType.DateTime2);
            at.Scale = 7;
            at.Value = locked ? confirmedAt ?? DateTime.Now : (object)DBNull.Value;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var reader = update.ExecuteReader();
            if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != id ||
                reader.IsDBNull(1) || reader.GetBoolean(1) != locked ||
                reader.IsDBNull(2) || reader.GetString(2) != (locked ? user : "") ||
                reader.IsDBNull(3) == locked)
                throw new DBConcurrencyException("Изменение блокировки не подтверждено.");
            changed = new(objectId, kind, number, name, locked, reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetDateTime(3));
            if (reader.Read() || reader.NextResult())
                throw new DBConcurrencyException("Неоднозначный результат изменения блокировки.");
        }
        Log(conn, tx, "contract", id, "update",
            locked ? $"{title}: смета подписана — заблокирована" : $"{title}: блокировка снята",
            id, objectId);
        return changed;
    }

    // OUTPUT precedes AFTER triggers; verify the persisted values after audit/revision DML.
    private static void VerifyContractLocked(SqlConnection conn, SqlTransaction tx, long id, ContractLockState expected)
    {
        RequireKpActive(conn, tx, id);
        using var command = new SqlCommand(
            "SELECT c.object_id,c.kind,ISNULL(c.number,''),ISNULL(c.name,''),c.locked,c.locked_by,c.locked_at " +
            "FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id " +
            "WHERE c.id=@id AND ISNULL(c.stage_rest,0)=0 AND o.archived=0", conn, tx);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.IsDBNull(4))
            throw new DBConcurrencyException("Документ недоступен после изменения блокировки.");
        var actual = new ContractLockState(SqlInteger.ReadInt64(reader, 0),
            reader.IsDBNull(1) ? "" : reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.GetBoolean(4), reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetDateTime(6));
        if (actual != expected || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("Сохранённая блокировка не соответствует результату записи.");
    }

    private static string KindTitle(string kind) => kind switch
    {
        "main" => "Договор",
        "dop" => "Допсоглашение",
        _ => "КП"
    };

    /// <summary>Завершить объект (в архив) или вернуть в работу — finish_object эталона.</summary>
    public static void SetObjectArchived(string connectionString, long objectId, bool archived, string expectedRevision)
    {
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);

        string name;
        using (var current = new SqlCommand(
            "SELECT name,archived FROM dbo.objects WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            current.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            using var reader = current.ExecuteReader();
            if (!reader.Read()) throw new ArgumentException("Объект не найден.");
            name = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "";
            var wasArchived = !reader.IsDBNull(1) && Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
            if (wasArchived == archived) return; // preserve the original archive date/year
        }

        ApplyObjectArchiveCore(conn, tx, objectId, archived, archived ? DateTime.Today.Date : null,
            archived ? "archive" : "unarchive", name);
        BumpRevision(conn, tx);
        tx.Commit();
    }

    /// <summary>Изменить год в архиве (change_archive_year эталона). 29 февраля переносится на 28-е.</summary>
    public static void ChangeArchiveYear(string connectionString, long objectId, int year, string expectedRevision)
    {
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);

        string name; bool archived; DateTime archivedOn = DateTime.Today;
        using (var current = new SqlCommand(
            "SELECT name,archived,archived_on FROM dbo.objects WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            current.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            using var r = current.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Объект не найден.");
            name = r.GetString(0);
            archived = Convert.ToBoolean(r.GetValue(1), CultureInfo.InvariantCulture);
            if (!r.IsDBNull(2)) archivedOn = Convert.ToDateTime(r.GetValue(2), CultureInfo.InvariantCulture);
        }
        if (!archived) throw new InvalidOperationException("Объект не в архиве.");

        var currentYear = archivedOn.Year;
        var target = ObjectArchiveDateInYear(archivedOn, year);
        ApplyObjectArchiveCore(conn, tx, objectId, null, target, "archive_year", $"{name}: {currentYear} → {year}");
        BumpRevision(conn, tx);
        tx.Commit();
    }

    // ---------------------------------------------------------------- удаление и корзина

    /// <summary>
    /// Удалить объект: полная копия в корзину, журнал до удаления и явное удаление зависимых
    /// записей детьми первыми (на ON DELETE CASCADE не полагаемся) — одна транзакция
    /// (services.delete_object). Связи без каскада (metal_entries, price_history) очищаются.
    /// </summary>
    public static void DeleteObject(string connectionString, long objectId, string expectedRevision,
        IReadOnlyList<long>? expectedDocuments = null) =>
        DeleteObject(connectionString, objectId, expectedRevision, expectedDocuments, null);

    internal static void DeleteObject(string connectionString, long objectId, string expectedRevision,
        IReadOnlyList<long>? expectedDocuments, string? reviewedSnapshot)
    {
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);
        var info = DescribeObjectForDelete(conn, tx, objectId);
        var documentIds = ReadDeletionDocumentIds(conn, tx, objectId);
        if (expectedDocuments is not null && !documentIds.SequenceEqual(expectedDocuments.OrderBy(id => id)))
            throw new DBConcurrencyException("Состав документов изменился после подтверждения.");
        foreach (var documentId in documentIds)
            SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved(conn, tx, documentId);
        SqlServerTrash.KeepObject(conn, tx, objectId, reviewedSnapshot);
        // Журнал до удаления: после DELETE владелец уже не определяется.
        Log(conn, tx, "object", objectId, "delete", info.Name, null, objectId);

        // Порядок как в Python delete_sql_document_tree: строки актов раньше позиций
        // (FK NO ACTION), дети раньше родителей.
        Execute(conn, tx, "UPDATE dbo.metal_entries SET object_id=NULL WHERE object_id=@id", objectId);
        Execute(conn, tx, "UPDATE dbo.price_history SET contract_id=NULL WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)", objectId);
        Execute(conn, tx, "DELETE dbo.act_lines WHERE act_id IN " +
            "(SELECT id FROM dbo.acts WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id))", objectId);
        Execute(conn, tx, "DELETE dbo.shipment_lines WHERE shipment_id IN " +
            "(SELECT id FROM dbo.shipments WHERE object_id=@id)", objectId);
        Execute(conn, tx, "DELETE dbo.shipment_lines WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)))", objectId);
        Execute(conn, tx, "DELETE dbo.procurement WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)))", objectId);
        Execute(conn, tx, "DELETE dbo.movements WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)))", objectId);
        Execute(conn, tx, "DELETE dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id))", objectId);
        Execute(conn, tx, "DELETE dbo.systems WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)", objectId);
        Execute(conn, tx, "DELETE dbo.acts WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)", objectId);
        Execute(conn, tx, "DELETE dbo.smr_costs WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)", objectId);
        Execute(conn, tx, "DELETE dbo.attachments WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)", objectId);
        Execute(conn, tx, "DELETE dbo.spec_revisions WHERE contract_id IN " +
            "(SELECT id FROM dbo.contracts WHERE object_id=@id)", objectId);
        Execute(conn, tx, "DELETE dbo.contracts WHERE object_id=@id", objectId);
        Execute(conn, tx, "DELETE dbo.access_lists WHERE object_id=@id", objectId);
        Execute(conn, tx, "DELETE dbo.shipments WHERE object_id=@id", objectId);
        if (SqlServerAgreements.Enabled(conn, tx))
        {
            Execute(conn, tx, "DELETE dbo.agreement_files WHERE agreement_id IN (SELECT id FROM dbo.agreements WHERE object_id=@id)", objectId);
            Execute(conn, tx, "DELETE dbo.agreements WHERE object_id=@id", objectId);
        }
        ClearEmptyObjectMode(conn, tx, objectId);
        RequireSingleDeletion(conn, tx, "objects", objectId);
        BumpRevision(conn, tx);
        RequireEmptyObjectModeCleared(conn, tx, objectId);
        CommitDeletion(tx);
    }

    /// <summary>Удалить документ: полная копия в корзину, журнал и явное удаление зависимых записей — одна транзакция (services.delete_contract).</summary>
    public static void DeleteContract(string connectionString, long contractId, string expectedRevision,
        long? expectedObjectId = null, string? confirmedDiscard = null)
    {
        RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        CheckRevision(conn, tx, expectedRevision);
        RequireKpActive(conn, tx, contractId);
        var info = DescribeContractForDelete(conn, tx, contractId);
        if (expectedObjectId is long expectedOwner && expectedOwner != info.ObjectId)
            throw new DBConcurrencyException("Документ больше не принадлежит выбранной карточке.");
        SqlServerKsExplicitGroups.RequireDocumentCanBeRemoved(conn, tx, contractId);
        CaptureContractDeletionKeys(conn, tx, contractId);
        var (trashId, trashPayload, sourceLinks) = SqlServerTrash.KeepContractWithPayload(conn, tx, contractId,
            expectedObjectId: expectedObjectId, confirmedDiscard: confirmedDiscard);
        SqlServerTrash.DetachCapturedContractKpSourceLinks(conn, tx, contractId, info.ObjectId, sourceLinks);
        Log(conn, tx, "contract", contractId, "delete", $"{info.ObjectName}: {info.Title}", contractId, null);

        // Порядок как в Python delete_sql_document_tree: строки актов раньше позиций
        // (FK NO ACTION), дети раньше родителей.
        Execute(conn, tx, "UPDATE dbo.price_history SET contract_id=NULL WHERE contract_id=@id", contractId);
        Execute(conn, tx, "DELETE dbo.act_lines WHERE act_id IN " +
            "(SELECT id FROM dbo.acts WHERE contract_id=@id)", contractId);
        Execute(conn, tx, "DELETE dbo.shipment_lines WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id))", contractId);
        Execute(conn, tx, "DELETE dbo.procurement WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id))", contractId);
        Execute(conn, tx, "DELETE dbo.movements WHERE position_id IN " +
            "(SELECT id FROM dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id))", contractId);
        Execute(conn, tx, "DELETE dbo.positions WHERE system_id IN " +
            "(SELECT id FROM dbo.systems WHERE contract_id=@id)", contractId);
        Execute(conn, tx, "DELETE dbo.systems WHERE contract_id=@id", contractId);
        Execute(conn, tx, "DELETE dbo.acts WHERE contract_id=@id", contractId);
        Execute(conn, tx, "DELETE dbo.smr_costs WHERE contract_id=@id", contractId);
        Execute(conn, tx, "DELETE dbo.attachments WHERE contract_id=@id", contractId);
        Execute(conn, tx, "DELETE dbo.spec_revisions WHERE contract_id=@id", contractId);
        RequireSingleDeletion(conn, tx, "contracts", contractId);
        BumpRevision(conn, tx);
        VerifyContractDeletion(conn, tx, contractId, trashId, trashPayload, info);
        CommitDeletion(tx);
    }

    private static void Execute(SqlConnection conn, SqlTransaction tx, string sql, long id)
    {
        using var cmd = new SqlCommand(sql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.ExecuteNonQuery();
    }

    private static void AddObjectFields(SqlCommand cmd, ObjectProperties v)
    {
        cmd.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = v.Name;
        cmd.Parameters.Add("@customer", SqlDbType.NVarChar, 255).Value = v.Customer;
        cmd.Parameters.Add("@address", SqlDbType.NVarChar, 255).Value = v.Address;
        cmd.Parameters.Add("@folder", SqlDbType.NVarChar, 500).Value = v.Folder;
        cmd.Parameters.Add("@note", SqlDbType.NVarChar, -1).Value = v.Note;
        cmd.Parameters.Add("@form", SqlDbType.NVarChar, 32).Value = v.Form;
    }

    internal static void CheckRevision(SqlConnection conn, SqlTransaction tx, string expected)
    {
        var actual = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrWhiteSpace(actual) || string.IsNullOrWhiteSpace(expected))
            throw new InvalidOperationException("На сервере отсутствует корректная meta.rev или снимок устарел.");
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
            throw new DBConcurrencyException("Данные изменены другим пользователем. Обнови список.");
    }

    internal static void BumpRevision(SqlConnection conn, SqlTransaction tx)
    {
        var newRevision = Guid.NewGuid().ToString("N");
        using var cmd = new SqlCommand(
            "UPDATE dbo.meta SET [value]=@new WHERE [key]=N'rev'", conn, tx);
        cmd.Parameters.Add("@new", SqlDbType.NVarChar, -1).Value = newRevision;
        if (cmd.ExecuteNonQuery() != 1)
            throw new DBConcurrencyException("Не удалось обновить meta.rev.");
    }

    internal sealed record WorkspaceAuditEvidence(long AuditId, DateTime Timestamp, string User,
        string Entity, long EntityId, string Action, string Details, long? ContractId, long? ObjectId);

    private static WorkspaceAuditEvidence? Log(SqlConnection conn, SqlTransaction tx,
        string entity, long id, string action, string details, long? contractId, long? objectId,
        bool captureExact = false)
    {
        var user = Environment.UserName;
        user = user[..Math.Min(64, user.Length)];
        using var cmd = new SqlCommand(
            (captureExact ? "DECLARE @audit table (id bigint NOT NULL,ts datetime2 NOT NULL); " : "") +
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            (captureExact ? "OUTPUT INSERTED.id,INSERTED.ts INTO @audit " : "") +
            "VALUES (@ts,@user,@entity,@id,@action,@details,@contract,@obj)" +
            (captureExact ? "; SELECT id,ts FROM @audit;" : ""), conn, tx);
        cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = user;
        cmd.Parameters.Add("@entity", SqlDbType.NVarChar, 32).Value = entity;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = action;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId is null ? DBNull.Value : contractId.Value;
        cmd.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId is null ? DBNull.Value : objectId.Value;
        if (!captureExact)
        {
            cmd.ExecuteNonQuery();
            return null;
        }
        // OUTPUT is pre-trigger evidence: retain only the identity and native
        // timestamp for the caller's terminal proof after its last write.
        using var reader = cmd.ExecuteReader();
        if (reader.FieldCount != 2 || reader.GetFieldType(0) != typeof(long) ||
            reader.GetFieldType(1) != typeof(DateTime) || !reader.Read() ||
            reader.IsDBNull(0) || reader.IsDBNull(1))
            throw new DBConcurrencyException("Не получен ID собственной записи аудита.");
        var auditId = reader.GetInt64(0);
        var timestamp = reader.GetDateTime(1);
        if (auditId <= 0 || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("Неоднозначный ID собственной записи аудита.");
        return new(auditId, timestamp, user, entity, id, action, details, contractId, objectId);
    }

    internal static void RequireExactWorkspaceAudit(DbDataReader reader, WorkspaceAuditEvidence expected)
    {
        var witness = new SqlNativeValueWitness(bufferedSqlText: true);
        if (reader.FieldCount != 8 || reader.GetFieldType(0) != typeof(long) ||
            !reader.Read() || reader.IsDBNull(0) || reader.GetInt64(0) != expected.AuditId ||
            !witness.Matches(reader, 1, SqlWriteValue.From(expected.User)) ||
            !witness.Matches(reader, 2, SqlWriteValue.From(expected.Entity)) ||
            !witness.Matches(reader, 3, SqlWriteValue.From(expected.EntityId)) ||
            !witness.Matches(reader, 4, SqlWriteValue.From(expected.Action)) ||
            !witness.Matches(reader, 5, SqlWriteValue.From(expected.Details)) ||
            !witness.Matches(reader, 6, SqlWriteValue.From(expected.ContractId)) ||
            !witness.Matches(reader, 7, SqlWriteValue.From(expected.ObjectId)) ||
            reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("Не подтверждена собственная запись аудита.");
    }
}

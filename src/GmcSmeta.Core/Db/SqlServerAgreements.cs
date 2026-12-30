using System.Data;
using System.Data.Common;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Independent legal agreements. Global revision and all writes stay transactional.</summary>
public static class SqlServerAgreements
{
    public sealed record Values(long Id, long ObjectId, string Number, string Date, long? CompanyId,
        string Subject, string WorksEnd, string CustomerAddress, string ContractorFull,
        string ContractorPosition, string ContractorName, SqlServerKsRequisites.Values Print)
    {
        public string Caption => string.IsNullOrWhiteSpace(Number) ? "Новый договор / реквизиты не заполнены" :
            "№ " + Number + (Date.Length == 0 ? "" : " от " + Date);
        public string SelectionCaption => WorkspaceSearchPolicy.AgreementSelectionTitle(Id, Number, Date);
    }
    public sealed record Company(long Id, string Name, string FullName, string Position, string Signer);

    internal static bool Enabled(SqlConnection conn, SqlTransaction? tx = null, CancellationToken token = default)
    {
        using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.agreements',N'U') IS NOT NULL AND COL_LENGTH(N'dbo.contracts',N'agreement_id') IS NOT NULL THEN 1 ELSE 0 END", conn, tx);
        token.ThrowIfCancellationRequested();
        var value = token.CanBeCanceled ? cmd.ExecuteScalarAsync(token).GetAwaiter().GetResult() : cmd.ExecuteScalar();
        token.ThrowIfCancellationRequested();
        return Convert.ToInt32(value, CultureInfo.InvariantCulture) == 1;
    }

    public static IReadOnlyList<Values> Read(SqlConnection conn, long objectId, SqlTransaction? tx = null, CancellationToken token = default)
    {
        if (!Enabled(conn, tx, token)) return Array.Empty<Values>();
        return ReadEnabled(conn, objectId, tx, token);
    }

    // Both legal reads use exactly the same ordered columns and mapper.
    private const string AgreementValuesColumns =
        "a.id,a.number,a.agreement_date,a.company_id,a.subject,a.works_end," +
        "a.customer_address,a.contractor_full,a.contractor_post,a.contractor_name,a.customer_full,o.name,o.site_full," +
        "a.cust_org,a.cust_post,a.cust_name,a.second_role,a.second_org,a.second_post,a.second_name,a.work_title,a.works_start";

    internal const string DocumentAgreementReadSql =
        "SELECT " + AgreementValuesColumns + ",c.object_id " +
        "FROM dbo.contracts c LEFT JOIN dbo.objects o ON o.id=c.object_id " +
        "LEFT JOIN dbo.agreements a ON a.id=c.agreement_id AND a.object_id=o.id AND a.archived=0 " +
        "WHERE c.id=@id";

    // Only for callers that have just checked Enabled on this connection.
    // No persistent schema cache and no change to the public guarded route.
    internal static IReadOnlyList<Values> ReadEnabled(SqlConnection conn, long objectId,
        SqlTransaction? tx = null, CancellationToken token = default, long? agreementId = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand("SELECT " + AgreementValuesColumns + " " +
            "FROM dbo.agreements a JOIN dbo.objects o ON o.id=a.object_id WHERE a.object_id=@id AND a.archived=0" +
            (agreementId.HasValue ? " AND a.id=@agreement" : "") + " ORDER BY a.id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        if (agreementId is long legalId) cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = legalId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<Values>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            rows.Add(MapAgreementValues(r, objectId));
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }

    private static Values MapAgreementValues(DbDataReader r, long objectId)
    {
        string S(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
        string D(int i) => r.IsDBNull(i) ? "" : Convert.ToDateTime(r.GetValue(i), CultureInfo.InvariantCulture).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        var print = new SqlServerKsRequisites.Values(objectId, S(11), S(10), S(12), S(13), S(14), S(15), S(16), S(17), S(18), S(19), S(20), D(21), "");
        return new(SqlInteger.ReadInt64(r, 0), objectId, S(1), D(2), r.IsDBNull(3) ? null : SqlInteger.ReadInt64(r, 3), S(4), D(5), S(6), S(7), S(8), S(9), print);
    }

    // One scoped row even if its legal link is empty, foreign, archived or
    // missing. A missing document itself must still fail, not fall back.
    internal static Values? ReadDocumentAgreementRow(DbDataReader r, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var found = r.Read();
        token.ThrowIfCancellationRequested();
        if (!found) throw new InvalidOperationException("Документ не найден.");
        var result = r.IsDBNull(0) ? null : MapAgreementValues(r, SqlInteger.ReadInt64(r, 22));
        var duplicate = r.Read();
        token.ThrowIfCancellationRequested();
        if (duplicate) throw new InvalidOperationException("Неоднозначная юридическая привязка документа.");
        return result;
    }

    private const int CompanyScopeLimit = 512;

    // Legal print reads only companies referenced by the complete active card
    // map already obtained in the same revision-fenced or owned Snapshot.
    // Above the bound keep the existing single full-directory command.
    internal static long[]? LegalCompanyScope(IEnumerable<Values> cards)
    {
        var ids = cards.Select(card => card.CompanyId).OfType<long>().Distinct()
            .Take(CompanyScopeLimit + 1).ToArray();
        return ids.Length > CompanyScopeLimit ? null : ids;
    }

    internal static IReadOnlyList<Company> CompaniesForLegalCards(SqlConnection conn, SqlTransaction? tx,
        IEnumerable<Values> cards, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ids = LegalCompanyScope(cards);
        token.ThrowIfCancellationRequested();
        return ids is { Length: 0 } ? Array.Empty<Company>() : Companies(conn, tx, token, companyIds: ids);
    }

    internal static SqlCommand CreateCompanyReadCommand(SqlConnection conn, SqlTransaction? tx,
        long? lockCompany = null, bool sortByName = false, IReadOnlyList<long>? companyIds = null)
    {
        if (companyIds is not null && (lockCompany.HasValue || companyIds.Count is < 1 or > CompanyScopeLimit ||
            companyIds.Distinct().Count() != companyIds.Count))
            throw new ArgumentException("Invalid company read scope.", nameof(companyIds));
        var names = companyIds is null ? Array.Empty<string>() : Enumerable.Range(0, companyIds.Count)
            .Select(i => "@company" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        var cmd = new SqlCommand("SELECT id,name,legal_full,signer_post,signer_name FROM dbo.companies " +
            (lockCompany.HasValue ? "WITH(HOLDLOCK) WHERE id=@company" :
                (companyIds is null ? "" : "WHERE id IN (" + string.Join(",", names) + ") ") +
                (sortByName ? "ORDER BY name,id" : "ORDER BY [order],id")), conn, tx);
        if (lockCompany is long id) cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = id;
        if (companyIds is not null)
            for (var i = 0; i < names.Length; i++)
                cmd.Parameters.Add(names[i], SqlDbType.BigInt).Value = companyIds[i];
        return cmd;
    }

    internal static IReadOnlyList<Company> Companies(SqlConnection conn, SqlTransaction? tx = null,
        CancellationToken token = default, long? lockCompany = null, bool sortByName = false,
        IReadOnlyList<long>? companyIds = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = CreateCompanyReadCommand(conn, tx, lockCompany, sortByName, companyIds);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<Company>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            string S(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            rows.Add(new(SqlInteger.ReadInt64(r, 0), S(1), S(2), S(3), S(4)));
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }

    public static Values Validate(Values value)
    {
        if (value.Id < 0 || value.ObjectId <= 0 || value.CompanyId is <= 0)
            throw new ArgumentException("Неверная принадлежность договора или подрядчик.");
        foreach (var text in new[] { value.Number, value.Date, value.Subject, value.WorksEnd, value.CustomerAddress,
            value.ContractorFull, value.ContractorPosition, value.ContractorName })
            if (text is null || text.Length > 2000) throw new ArgumentException("Реквизиты превышают ограничение 2000 символов.");
        if (value.Number.Length > 200) throw new ArgumentException("Номер договора превышает 200 символов.");
        SqlServerWorkspace.ValidateSharedPrint(value.ObjectId, value.Print);
        var date = Date(value.Date); var start = Date(value.Print.WorksStart); var end = Date(value.WorksEnd);
        if (start.HasValue && end.HasValue && end < start) throw new ArgumentException("Дата окончания работ раньше даты начала.");
        return value with { Number = value.Number.Trim(), Date = Format(date), WorksEnd = Format(end) };
    }

    internal static long Save(SqlConnection conn, SqlTransaction tx, Values raw, bool captureWithTrigger = false)
    {
        if (!Enabled(conn, tx)) throw new InvalidOperationException("Нужно согласованное расширение схемы договоров.");
        var v = Validate(raw);
        if (v.CompanyId.HasValue)
        {
            using var company = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.companies WITH(HOLDLOCK) WHERE id=@id", conn, tx);
            company.Parameters.Add("@id", SqlDbType.BigInt).Value = v.CompanyId.Value;
            if (SqlInteger.RequireInt64(company.ExecuteScalar()) != 1) throw new ArgumentException("Подрядчик больше не существует.");
        }
        var output = captureWithTrigger ? "OUTPUT INSERTED.id INTO @created " : "OUTPUT INSERTED.id ";
        var writeSql = v.Id == 0
            ? "INSERT dbo.agreements(object_id,number,agreement_date,company_id,subject,works_start,works_end,customer_address," +
              "contractor_full,contractor_post,contractor_name,customer_full,cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title) " +
              output + "VALUES(@object,@number,@date,@company,@subject,@start,@end,@address,@contractor,@post,@name,@customer,@custorg,@custpost,@custname,@role,@secondorg,@secondpost,@secondname,@work)"
            : "UPDATE dbo.agreements SET number=@number,agreement_date=@date,company_id=@company,subject=@subject,works_start=@start,works_end=@end," +
              "customer_address=@address,contractor_full=@contractor,contractor_post=@post,contractor_name=@name,customer_full=@customer," +
              "cust_org=@custorg,cust_post=@custpost,cust_name=@custname,second_role=@role,second_org=@secondorg,second_post=@secondpost,second_name=@secondname,work_title=@work " +
              output + "WHERE id=@id AND object_id=@object AND archived=0";
        using var cmd = new SqlCommand(captureWithTrigger
            ? "SET NOCOUNT ON; DECLARE @created table(id bigint NOT NULL); " + writeSql + "; SELECT id FROM @created;"
            : writeSql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = v.Id;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = v.ObjectId;
        void Text(string key, string value) => cmd.Parameters.Add(key, SqlDbType.NVarChar, key == "@number" ? 200 : 2000).Value = value;
        void Day(string key, string value) => cmd.Parameters.Add(key, SqlDbType.Date).Value = Date(value) is { } day ? day : DBNull.Value;
        Text("@number", v.Number); Day("@date", v.Date); Day("@start", v.Print.WorksStart); Day("@end", v.WorksEnd);
        cmd.Parameters.Add("@company", SqlDbType.BigInt).Value = v.CompanyId is long companyId ? companyId : DBNull.Value;
        Text("@subject", v.Subject); Text("@address", v.CustomerAddress); Text("@contractor", v.ContractorFull);
        Text("@post", v.ContractorPosition); Text("@name", v.ContractorName); Text("@customer", v.Print.CustomerFull);
        Text("@custorg", v.Print.CustomerOrganization); Text("@custpost", v.Print.CustomerPosition); Text("@custname", v.Print.CustomerName);
        Text("@role", v.Print.SecondRole); Text("@secondorg", v.Print.SecondOrganization); Text("@secondpost", v.Print.SecondPosition);
        Text("@secondname", v.Print.SecondName); Text("@work", v.Print.WorkTitle);
        var result = cmd.ExecuteScalar();
        if (result is null or DBNull) throw new DBConcurrencyException("Договор удалён, архивирован или относится к другому объекту.");
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    internal static DateTime? Date(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!AgreementPresentation.TryDate(value, out var date)) throw new ArgumentException("Дата должна быть в формате дд.мм.гггг.");
        return date;
    }
    private static string Format(DateTime? date) => date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "";

    public static long? DocumentAgreementId(SqlConnection conn, long documentId, SqlTransaction? tx = null)
    {
        if (!Enabled(conn, tx)) return null;
        using var cmd = new SqlCommand("SELECT agreement_id FROM dbo.contracts WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? null : Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    public static string AnnexNumber(SqlConnection conn,long documentId,SqlTransaction? tx=null)
    {
        if(!Enabled(conn,tx))return "";
        using var cmd=new SqlCommand("SELECT annex_number FROM dbo.contracts WHERE id=@id",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=documentId;
        return cmd.ExecuteScalar() as string??"";
    }

    internal static void SetAnnexNumber(SqlConnection conn,SqlTransaction tx,long documentId,string number)
    {
        if(!Enabled(conn,tx))return;
        if(number.Length>200)throw new ArgumentException("Номер приложения превышает 200 символов.");
        using var cmd=new SqlCommand("UPDATE dbo.contracts SET annex_number=@number WHERE id=@id AND kind=N'main'",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=documentId;
        cmd.Parameters.Add("@number",SqlDbType.NVarChar,200).Value=number.Trim();
        cmd.ExecuteNonQuery();
    }

    internal static long? AttachNewDocument(SqlConnection conn, SqlTransaction tx, long documentId, long? preferred = null, long? sourceId = null, bool validateNewAnnex = false) =>
        AttachNewDocument(conn, tx, documentId, out _, preferred, sourceId, validateNewAnnex);

    internal static long? AttachNewDocument(SqlConnection conn, SqlTransaction tx, long documentId,
        out long? createdAgreementId, long? preferred = null, long? sourceId = null, bool validateNewAnnex = false)
    {
        createdAgreementId = null;
        if (!Enabled(conn, tx))
        {
            if (preferred.HasValue) throw new InvalidOperationException("Схема базы не поддерживает юридические договоры.");
            return null;
        }
        long objectId; string kind; long? stageOf, baseId, companyIdForDocument;
        using (var cmd = new SqlCommand("SELECT object_id,kind,stage_of,base_contract_id,company_id FROM dbo.contracts WITH(UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("Документ не найден.");
            objectId = SqlInteger.ReadInt64(r, 0); kind = r.GetString(1);
            stageOf = r.IsDBNull(2) ? null : SqlInteger.ReadInt64(r, 2);
            baseId = r.IsDBNull(3) ? null : SqlInteger.ReadInt64(r, 3);
            companyIdForDocument = r.IsDBNull(4) ? null : SqlInteger.ReadInt64(r, 4);
        }
        var actualParent = stageOf ?? (kind == "dop" ? baseId : null);
        if (actualParent is long parentId)
        {
            // Stages use kind=kp in storage. Their parent relation, not kind,
            // controls legal identity. A truly unlinked base stays unlinked.
            long? parentLegal, parentCompany;
            using (var parent = new SqlCommand(
                "SELECT agreement_id,company_id FROM dbo.contracts WITH(UPDLOCK,HOLDLOCK) WHERE id=@parent AND object_id=@object AND stage_of IS NULL", conn, tx))
            {
                parent.Parameters.Add("@parent", SqlDbType.BigInt).Value = parentId;
                parent.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
                using var reader = parent.ExecuteReader();
                if (!reader.Read()) throw new InvalidOperationException("Основание или полное КП не найдено в этом объекте.");
                parentLegal = reader.IsDBNull(0) ? null : SqlInteger.ReadInt64(reader, 0);
                parentCompany = reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader, 1);
            }
            if (validateNewAnnex && kind == "dop" && stageOf is null)
                AgreementEditPolicy.ValidateNewDsParent(parentLegal, parentCompany, companyIdForDocument);
            var inheritedId = AgreementEditPolicy.InheritParent(preferred, parentLegal);
            if (inheritedId.HasValue && Read(conn, objectId, tx).All(a => a.Id != inheritedId.Value))
                throw new InvalidOperationException("Юридический договор основания архивирован или недоступен.");
            WriteDocumentAgreement(conn, tx, documentId, objectId, inheritedId);
            return inheritedId;
        }
        if (kind == "kp") return null;
        if (kind == "dop")
            throw new InvalidOperationException("Для ДС необходимо действующее основание.");
        // A copy source is not a legal parent. A newly created annex never
        // guesses a target from the source document or the only active card.
        var cards = Read(conn, objectId, tx);
        var id = preferred;
        if (id is null)
        {
            using var count = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.agreements WITH(UPDLOCK,HOLDLOCK) WHERE object_id=@object", conn, tx);
            count.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            id = AgreementEditPolicy.ResolveNewAnnexTarget(null, checked((int)SqlInteger.RequireInt64(count.ExecuteScalar())));
        }
        if (id is null && cards.Count == 0)
        {
            using var source = new SqlCommand("SELECT number,[date],company_id FROM dbo.contracts WHERE id=@id", conn, tx);
            source.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
            string number, date; long? companyId;
            using (var r=source.ExecuteReader())
            {
                if (!r.Read()) throw new InvalidOperationException("Документ не найден.");
                number=kind=="main" && !r.IsDBNull(0)?r.GetString(0):"";
                date=kind=="main" && !r.IsDBNull(1)?Convert.ToString(r.GetValue(1),CultureInfo.InvariantCulture)??"":"";
                companyId=r.IsDBNull(2)?null:SqlInteger.ReadInt64(r, 2);
            }
            var company=Companies(conn,tx).FirstOrDefault(c=>c.Id==companyId);
            var print=SqlServerKsRequisites.ReadShared(conn,objectId,tx);
            var draft=new Values(0,objectId,number,date,companyId,"","","",company?.FullName??"",company?.Position??"",company?.Signer??"",print);
            id=Save(conn,tx,draft);
            createdAgreementId = id;
            cards=new[]{draft with{Id=id.Value}};
        }
        var selected = cards.SingleOrDefault(a => a.Id == id)
            ?? throw new ArgumentException("Выбранный договор относится к другому объекту или архивирован.");
        if (validateNewAnnex && kind == "main")
        {
            using var check = new SqlCommand("SELECT number,[date],company_id FROM dbo.contracts WHERE id=@id", conn, tx);
            check.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
            using var r = check.ExecuteReader();
            if (!r.Read()) throw new DBConcurrencyException("Документ изменился.");
            var number = r.IsDBNull(0) ? "" : r.GetString(0);
            var date = r.IsDBNull(1) ? "" : Convert.ToString(r.GetValue(1), CultureInfo.InvariantCulture) ?? "";
            var company = r.IsDBNull(2) ? (long?)null : SqlInteger.ReadInt64(r, 2);
            if (!string.Equals(number, selected.Number, StringComparison.Ordinal) ||
                Date(date) != Date(selected.Date) || company != selected.CompanyId)
                throw new InvalidOperationException("Реквизиты нового приложения не совпадают с юридическим договором.");
        }
        WriteDocumentAgreement(conn, tx, documentId, objectId, selected.Id);
        return selected.Id;
    }

    // A row count alone cannot show what an AFTER trigger left in the document.
    internal const string DocumentAgreementPostimage =
        "SELECT 1 FROM dbo.contracts c WHERE c.id=@id AND c.object_id=@object AND " +
        "((@agreement IS NULL AND c.agreement_id IS NULL) OR " +
        "(c.agreement_id=@agreement AND EXISTS (SELECT 1 FROM dbo.agreements a " +
        "WHERE a.id=@agreement AND a.object_id=@object AND a.archived=0)))";

    private static void WriteDocumentAgreement(SqlConnection conn, SqlTransaction tx, long documentId, long objectId, long? legalId)
    {
        using var update = new SqlCommand("UPDATE dbo.contracts SET agreement_id=@agreement WHERE id=@id AND object_id=@object", conn, tx);
        update.Parameters.Add("@agreement", SqlDbType.BigInt).Value = legalId is long id ? id : DBNull.Value;
        update.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
        update.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        const string verify = " IF NOT EXISTS (" + DocumentAgreementPostimage +
            ") THROW 51005,'Document agreement changed after update',1;";
        if (SqlDmlCount.Execute(update, verify) != 1) throw new DBConcurrencyException("Документ изменился.");
    }

    internal static Values? ForDocument(SqlConnection conn, long documentId, CancellationToken token = default,
        SqlTransaction? transaction = null)
    {
        if (!Enabled(conn, transaction, token)) return null;
        // The schema probe remains uncached for compatibility. The linked
        // read now needs one scoped command instead of rechecking schema
        // and materializing every active legal card of the object.
        using var cmd = new SqlCommand(DocumentAgreementReadSql, conn, transaction);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = documentId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadDocumentAgreementRow(r, token);
    }

    // The existing command moves an annex group, not a legal agreement or
    // its signed files. Reassigning to an existing legal ID requires a
    // separately agreed mapping workflow, even when numbers look identical.
    public static void ValidateTransferDestination(int activeAgreementCount,bool sourceHasFiles)
    {
        if(activeAgreementCount!=0)
            throw new InvalidOperationException("В объекте назначения уже есть юридические договоры. Автоматическая перепривязка приложения запрещена.");
        if(sourceHasFiles)
            throw new InvalidOperationException("К исходному юридическому договору прикреплены файлы. Перенос без согласованного переноса юридического контекста запрещён.");
    }

    internal static long TransferTarget(SqlConnection conn, SqlTransaction tx, Values source, long targetObject, out IReadOnlyList<SqlWriteValue> original,
        IReadOnlyList<SqlWriteValue>? ownedNative = null)
    {
        // Count archived cards as well: a new clone must not obscure a previous
        // legal context, and no existing agreement may be silently substituted.
        using var target=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.agreements WITH(UPDLOCK,HOLDLOCK) WHERE object_id=@id",conn,tx);
        target.Parameters.Add("@id",SqlDbType.BigInt).Value=targetObject;
        var count=SqlInteger.RequireInt64(target.ExecuteScalar());
        using (var guard = new SqlCommand($$"""
            SELECT {{SqlEmptyObjectAgreementCreate.NativeColumns}},CASE WHEN EXISTS(SELECT 1 FROM dbo.agreement_files WITH(UPDLOCK,HOLDLOCK)
                WHERE agreement_id=a.id) THEN 1 ELSE 0 END
            FROM dbo.agreements a WITH(UPDLOCK,HOLDLOCK) WHERE a.id=@id AND a.object_id=@source AND a.archived=0
            """,conn,tx))
        {
            guard.Parameters.Add("@id",SqlDbType.BigInt).Value=source.Id;
            guard.Parameters.Add("@source",SqlDbType.BigInt).Value=source.ObjectId;
            using var row=guard.ExecuteReader();
            if(!row.Read())
                throw new DBConcurrencyException("Исходный юридический договор изменился.");
            original=SqlEmptyObjectAgreementCreate.ReadNativeValues(row,0);
            SqlServerWorkspace.RequireTransferSource(original,source);
            if (ownedNative is not null && !original.SequenceEqual(ownedNative))
                throw new DBConcurrencyException("Реквизиты исходного договора изменились до переноса.");
            ValidateTransferDestination(count==0?0:1,SqlFlag.Read(row,original.Count));
        }
        var print=source.Print with{ObjectId=targetObject};
        return Save(conn,tx,source with{Id=0,ObjectId=targetObject,Print=print},captureWithTrigger:true);
    }
}

using System.Data;
using System.Data.SqlTypes;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Transactional reference updates; no production writes or silent document reassignment.</summary>
public static class SqlServerWorkspaceReferenceWrites
{
    public static string NormalizeRules(string? json) => WorkspaceReferencePolicy.NormalizeRules(json);

    public static string TagKey(string name) => WorkspaceReferencePolicy.TagKey(name);

    public static long SaveCompany(string connectionString,
        SqlServerWorkspaceNavigation.CompanyEntry company, string expectedRevision) =>
        SaveCompany(connectionString, company, expectedRevision, null);

    internal static long SaveCompany(string connectionString,
        SqlServerWorkspaceNavigation.CompanyEntry company, string expectedRevision, SqlDouble? originalVat)
    {
        WorkspaceReferencePolicy.ValidateCompany(company);
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        var id = ApplyCompanySave(conn, tx, company, savedId =>
        {
            Log(conn, tx, "company", savedId, company.Id == 0 ? "create" : "update", company.Name);
            SqlServerWorkspace.BumpRevision(conn, tx);
        }, originalVat);
        tx.Commit();
        return id;
    }

    // The caller owns authorization, transaction and journal. Legacy and scoped
    // writers must use the same typed parameters and post-trigger confirmation.
    internal static long ApplyCompanySave(SqlConnection conn, SqlTransaction tx,
        SqlServerWorkspaceNavigation.CompanyEntry company, Action<long>? afterWrite = null,
        SqlDouble? originalVat = null,SqlCompanyContactCommand.NativeRow? nativeForm=null)
    {
        WorkspaceReferencePolicy.ValidateCompany(company);
        if (company.Id < 0 || (company.Id == 0 && originalVat.HasValue) ||
            nativeForm is not null && (company.Id<=0 || nativeForm.Id!=company.Id || nativeForm.Form is null ||
                originalVat.HasValue || nativeForm.Form.LogoDigest!=SqlCompanyContactCommand.LogoDigest(company.Logo)))
            throw new ArgumentOutOfRangeException(nameof(company));
        var form=nativeForm?.Form;
        const string fields = "name,address,inn_kpp,phone,email,vat_rate,legal_full,signer_post,signer_name,[order],logo";
        const string values = "@name,@address,@inn,@phone,@email,@vat,@legal,@post,@signer,@order,@logo";
        // Exact text/binary equality, including length and NULL, rather than
        // collation-based equality (which can ignore case/trailing spaces).
        static string Exact(string column, string parameter) =>
            $"((c.{column} IS NULL AND {parameter} IS NULL) OR " +
            $"(DATALENGTH(c.{column})=DATALENGTH({parameter}) AND " +
            $"CONVERT(varbinary(max),c.{column})=CONVERT(varbinary(max),{parameter})))";
        var exact = string.Join(" AND ", new (string Column, string Parameter)[]
        {
            ("name","@name"),("address","@address"),("inn_kpp","@inn"),("phone","@phone"),
            ("email","@email"),("legal_full","@legal"),("signer_post","@post"),
            ("signer_name","@signer"),("logo","@logo")
        }.Select(p => Exact(p.Column,p.Parameter)));
        var exactVat = Exact("vat_rate","@vat");
        var exactOrder=form is null?"c.[order]=@order":"((c.[order] IS NULL AND @order IS NULL) OR c.[order]=@order)";
        var dml = company.Id == 0
            ? "INSERT dbo.companies("+fields+") OUTPUT INSERTED.id INTO @changed VALUES("+values+");"
            : "UPDATE c SET name=@name,address=@address,inn_kpp=@inn,phone=@phone,email=@email," +
              "vat_rate=@vat,legal_full=@legal,signer_post=@post,signer_name=@signer,[order]=@order,logo=@logo " +
              "OUTPUT INSERTED.id INTO @changed FROM dbo.companies c WHERE c.id=@id" +
              (originalVat.HasValue ? " AND " + exactVat : "") + ";";
        using var cmd = new SqlCommand("SET NOCOUNT ON; DECLARE @changed TABLE(id bigint NOT NULL); " +
            dml + " SELECT c.id FROM dbo.companies c JOIN @changed a ON a.id=c.id WHERE " +
            exact + " AND " + exactVat + " AND " + exactOrder + ";", conn, tx);
        cmd.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = nativeForm?.Name ?? company.Name.Trim();
        cmd.Parameters.Add("@address", SqlDbType.NVarChar, -1).Value = (object?)(form is null?company.Address:form.Address)??DBNull.Value;
        cmd.Parameters.Add("@inn", SqlDbType.NVarChar, 255).Value = (object?)(form is null?company.InnKpp:form.InnKpp)??DBNull.Value;
        BindCompanyContact(cmd,"phone",nativeForm is null?company.Phone:nativeForm.Phone);
        BindCompanyContact(cmd,"email",nativeForm is null?company.Email:nativeForm.Email);
        cmd.Parameters.Add("@vat", SqlDbType.Float).Value = form is not null
            ? form.Vat.Value??DBNull.Value
            : originalVat is { } nativeVat
                ? nativeVat.IsNull ? DBNull.Value : nativeVat.Value
                : (double)company.VatRate;
        cmd.Parameters.Add("@legal", SqlDbType.NVarChar, -1).Value = (object?)(form is null?company.LegalFull:form.LegalFull)??DBNull.Value;
        cmd.Parameters.Add("@post", SqlDbType.NVarChar, 128).Value = (object?)(form is null?company.SignerPost:form.SignerPost)??DBNull.Value;
        cmd.Parameters.Add("@signer", SqlDbType.NVarChar, 128).Value = (object?)(form is null?company.SignerName:form.SignerName)??DBNull.Value;
        cmd.Parameters.Add("@order",form?.Order.Value is long?SqlDbType.BigInt:SqlDbType.Int).Value =
            form is null?company.Order:form.Order.Value??DBNull.Value;
        cmd.Parameters.Add("@logo", SqlDbType.VarBinary, -1).Value = (object?)company.Logo ?? DBNull.Value;
        if (company.Id != 0) cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = company.Id;
        var id = ReadConfirmedCompanyId(cmd, company.Id);
        if (afterWrite is not null)
        {
            // Keep the exact same typed values for the final post-audit proof.
            afterWrite(id);
            if (company.Id == 0) cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.CommandText = "SELECT c.id FROM dbo.companies c WHERE c.id=@id AND " +
                exact + " AND " + exactVat + " AND " + exactOrder + ";";
            ReadConfirmedCompanyId(cmd, id);
        }
        return id;
    }

    // The existing directory uses raw, untrimmed contact text, up to 255
    // characters. A scoped inverse can also restore a native SQL NULL.
    private static void BindCompanyContact(SqlCommand cmd,string field,string? value)
    {
        if(field is not ("phone" or "email") || value?.Length>255)
            throw new ArgumentException("Недопустимый контакт организации.");
        cmd.Parameters.Add("@"+field,SqlDbType.NVarChar,255).Value=(object?)value??DBNull.Value;
    }

    internal static void ApplyCompanyContacts(SqlConnection conn,SqlTransaction tx,long id,string name,
        IReadOnlyList<SqlWriteChange> changes)
    {
        if(id<=0 || changes.Count is <1 or >2 ||
            changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Company || c.Target.Id!=id ||
                c.Target.Field is not ("phone" or "email") || c.Desired.Value is not (null or string)) ||
            changes.Select(c=>c.Target.Field).Distinct().Count()!=changes.Count)
            throw new ArgumentException("Только точные контакты одной организации.");
        var set=string.Join(",",changes.Select(c=>c.Target.Field+"=@"+c.Target.Field));
        using var cmd=new SqlCommand("UPDATE dbo.companies SET "+set+" WHERE id=@id;",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        foreach(var change in changes) BindCompanyContact(cmd,change.Target.Field,(string?)change.Desired.Value);
        if(SqlDmlCount.Execute(cmd)!=1) throw new DBConcurrencyException("Организация изменилась.");
        Log(conn,tx,"company",id,"update",name);
    }

    internal static void RecordSupplierCreation(SqlConnection conn,SqlTransaction tx,long id,string name)=>
        Log(conn,tx,"supplier",id,"create",name);
    internal static void RecordCompanyCreation(SqlConnection conn,SqlTransaction tx,long id,string name)=>
        Log(conn,tx,"company",id,"create",name);
    internal static void RecordCompanyDeletion(SqlConnection conn,SqlTransaction tx,long id,string name)=>
        Log(conn,tx,"company",id,"delete",name);
    internal static void RecordCompanyMetadata(SqlConnection conn,SqlTransaction tx,long id,string name)=>
        Log(conn,tx,"company",id,"update",name);

    private static long ReadConfirmedCompanyId(SqlCommand cmd, long expectedId)
    {
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw new DBConcurrencyException("SQL не подтвердил точные реквизиты организации.");
        var id = SqlInteger.ReadInt64(reader, 0);
        if (id <= 0 || (expectedId != 0 && id != expectedId) || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("SQL не подтвердил единственный ID организации.");
        return id;
    }

    public static void DeleteCompany(string connectionString, long id, string expectedRevision)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        string name;
        using (var cmd = new SqlCommand(
            "SELECT name FROM dbo.companies WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            name = cmd.ExecuteScalar() as string ??
                throw new DBConcurrencyException("Организация не найдена.");
        }
        ApplyCompanyDelete(conn,tx,id, () =>
        {
            Log(conn, tx, "company", id, "delete", name);
            SqlServerWorkspace.BumpRevision(conn, tx);
        });
        tx.Commit();
    }

    // Reference checks and deletion remain in the caller's single transaction.
    internal static void ApplyCompanyDelete(SqlConnection conn,SqlTransaction tx,long id, Action? afterWrite = null,
        IReadOnlyDictionary<int,string>? references = null)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        var agreementsEnabled=false;
        if(references is not null)
            SqlCompanyReferenceRanges.RequireDeletionAbsence(conn,tx,references,id);
        else
        {
            using (var check = new SqlCommand(
                "SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE company_id=@id) THEN 1 ELSE 0 END", conn, tx))
            {
                check.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                if (SqlInteger.RequireInt64(check.ExecuteScalar()) > 0)
                    throw new InvalidOperationException("Организация используется документами. Сначала переназначьте их вручную.");
            }
            // Legal agreements can exist without any annex and still own the
            // company reference. Archived agreements are historical references too.
            agreementsEnabled = SqlServerAgreements.Enabled(conn, tx);
            if (agreementsEnabled)
            {
                using var check = new SqlCommand(
                    "SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.agreements WITH (UPDLOCK,HOLDLOCK) WHERE company_id=@id) THEN 1 ELSE 0 END", conn, tx);
                check.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                if (SqlInteger.RequireInt64(check.ExecuteScalar()) > 0)
                    throw new InvalidOperationException("Организация используется юридическими договорами. Удаление запрещено.");
            }
        }
        using var cmd = new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @removed TABLE(id bigint NOT NULL);
            DELETE dbo.companies OUTPUT DELETED.id INTO @removed WHERE id=@id;
            """,conn,tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        // OUTPUT precedes AFTER triggers. Confirm the deleted physical ID and
        // absence of both kinds of references in the same drained DML batch.
        var absenceFailure = references is not null
            ? "EXISTS(SELECT 1 FROM dbo.companies WITH(HOLDLOCK,ROWLOCK,FORCESEEK) WHERE id=@id) OR "+
                SqlCompanyReferenceRanges.DeletionPresencePredicate(references)
            : "EXISTS(SELECT 1 FROM dbo.companies WHERE id=@id)" +
                " OR EXISTS(SELECT 1 FROM dbo.contracts WHERE company_id=@id)" +
                (agreementsEnabled ? " OR EXISTS(SELECT 1 FROM dbo.agreements WHERE company_id=@id)" : "");
        var postcondition = " IF (SELECT COUNT_BIG(*) FROM @removed WHERE id=@id)<>1 OR " +
            absenceFailure + " THROW 51005,'Company deletion or reference postcondition failed',1;";
        if (SqlDmlCount.Execute(cmd, postcondition) != 1)
            throw new DBConcurrencyException("SQL не подтвердил удаление организации.");
        if (afterWrite is not null)
        {
            afterWrite();
            cmd.CommandText = "SELECT @id WHERE NOT (" + absenceFailure + ");";
            ReadConfirmedCompanyId(cmd, id);
        }
    }

    public static long SaveTag(string connectionString,
        SqlServerWorkspaceNavigation.TagEntry tag, string expectedRevision)
    {
        var rules = WorkspaceReferencePolicy.PrepareTag(tag);
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        long id;
        if (tag.Id == 0)
        {
            id = ApplyTagCreate(conn,tx,new TagValues(0,"",tag.Name.Trim(),rules,tag.Note)).Id;
        }
        else
        {
            var before = ReadTagForWrite(conn, tx, tag.Id);
            var desired = before with { Name = tag.Name.Trim(), Rules = rules, Note = tag.Note };
            ApplyTagUpdate(conn, tx, before, desired);
            id = tag.Id;
        }
        Log(conn, tx, "tag", id, tag.Id == 0 ? "create" : "update", tag.Name);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
        return id;
    }

    // Native row evidence, not the display counts or normalized rule projection.
    internal sealed record TagValues(long Id, string Key, string Name, string? Rules, string? Note)
    {
        internal static TagValues FromDisplayed(SqlServerWorkspaceNavigation.TagEntry row) =>
            new(row.Id,row.Key,row.Name,row.Rules,row.Note);
    }

    internal static TagValues ReadTagForWrite(SqlConnection conn, SqlTransaction tx, long id,
        bool forWrite = true,CancellationToken token = default)
    {
        var hint=forWrite ? " WITH (UPDLOCK,HOLDLOCK)" : "";
        using var cmd = new SqlCommand(
            "SELECT id,[key],name,rules,note FROM dbo.tags"+hint+" WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader= (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        if (!reader.Read()) throw new DBConcurrencyException("Тег больше не существует.");
        var row = ReadTagValues(reader);
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Неоднозначный тег.");
        return row;
    }

    private static TagValues ReadTagValues(SqlDataReader reader) => new(
        SqlInteger.ReadInt64(reader,0),reader.GetString(1),reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4));

    // One SQL implementation for legacy and scoped editing; the caller owns
    // transaction, exact original and journal. No writes for unchanged columns.
    internal static TagValues ApplyTagUpdate(SqlConnection conn, SqlTransaction tx, TagValues before, TagValues desired)
    {
        if (before.Id != desired.Id || before.Key != desired.Key)
            throw new ArgumentException("Изменение идентификатора тега запрещено.");
        RequireUnchangedSignedTagRules(conn, tx, before, desired);
        var changes = new List<string>(3);
        using var cmd = new SqlCommand { Connection=conn, Transaction=tx };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value=before.Id;
        if (before.Name != desired.Name)
        {
            changes.Add("name=@name");
            cmd.Parameters.Add("@name",SqlDbType.NVarChar,120).Value=desired.Name;
        }
        if (before.Rules != desired.Rules)
        {
            changes.Add("rules=@rules");
            cmd.Parameters.Add("@rules",SqlDbType.NVarChar,-1).Value=(object?)desired.Rules??DBNull.Value;
        }
        if (before.Note != desired.Note)
        {
            changes.Add("note=@note");
            cmd.Parameters.Add("@note",SqlDbType.NVarChar,-1).Value=(object?)desired.Note??DBNull.Value;
        }
        if (changes.Count==0) return before;
        cmd.CommandText="SET NOCOUNT ON; DECLARE @changed TABLE(id bigint NOT NULL); UPDATE dbo.tags SET "+
            string.Join(",",changes)+" OUTPUT INSERTED.id INTO @changed WHERE id=@id; "+
            "SELECT t.id,t.[key],t.name,t.rules,t.note FROM dbo.tags t JOIN @changed c ON c.id=t.id;";
        using var reader=cmd.ExecuteReader();
        if (!reader.Read()) throw new DBConcurrencyException("Тег больше не существует.");
        var actual=ReadTagValues(reader);
        if (actual != desired || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("SQL не подтвердил точные значения тега.");
        return actual;
    }

    internal static bool ChangesTagRuleSemantics(string? before, string? desired)
    {
        if (string.Equals(before, desired, StringComparison.Ordinal)) return false;
        if (!string.Equals(NormalizeRules(before ?? "{}"), desired, StringComparison.Ordinal)) return true;
        // The legacy normalize shortcut uses the last occurrence in a JSON
        // dictionary. Finance TagRules instead includes any true occurrence.
        // Normalizing a conflicting duplicate could therefore change money.
        using var doc = JsonDocument.Parse(before ?? "{}");
        return doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.EnumerateObject().GroupBy(p => p.Name, StringComparer.Ordinal)
                .Any(group => group.Any(p => p.Value.ValueKind == JsonValueKind.True) &&
                    group.Last().Value.ValueKind != JsonValueKind.True);
    }

    internal static void RequireUnchangedSignedTagRules(SqlConnection conn, SqlTransaction tx,
        TagValues before, TagValues desired)
    {
        if (!ChangesTagRuleSemantics(before.Rules, desired.Rules)) return;
        // Both the document and its independently signed KS-2 depend on live
        // form rules. Hold native ranges through COMMIT so a peer cannot sign
        // an old calculation before these rules become visible.
        using var check = new SqlCommand("""
            SELECT CASE WHEN EXISTS(
                SELECT 1 FROM dbo.contracts c WITH (UPDLOCK,HOLDLOCK)
                WHERE c.form=@key AND (c.locked=1 OR EXISTS(
                    SELECT 1 FROM dbo.acts a WITH (UPDLOCK,HOLDLOCK)
                    WHERE a.contract_id=c.id AND (a.signed IS NULL OR a.signed<>0)))
            ) THEN 1 ELSE 0 END;
            """, conn, tx);
        check.Parameters.Add("@key", SqlDbType.NVarChar, 32).Value = before.Key;
        if (SqlInteger.RequireInt64(check.ExecuteScalar()) > 0)
            throw new InvalidOperationException(
                "Правила тега используются подписанным КП или КС-2. Нельзя менять подписанные расчёты.");
    }

    internal static void LogTagUpdate(SqlConnection conn,SqlTransaction tx,TagValues tag) =>
        Log(conn,tx,"tag",tag.Id,"update",tag.Name);

    // Generated key selection is the existing business rule; the short
    // transaction protects candidate keys under SQL's own collation.
    internal static TagValues ApplyTagCreate(SqlConnection conn,SqlTransaction tx,TagValues desired)
    {
        if(desired.Id!=0 || desired.Key!="") throw new ArgumentException("Ожидается новый тег.");
        var basis=TagKey(desired.Name);
        var key=basis;
        for(var n=2; ; n=checked(n+1))
        {
            using var check=new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.tags WITH (UPDLOCK,HOLDLOCK) WHERE [key]=@key",conn,tx);
            check.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=key;
            if(SqlInteger.RequireInt64(check.ExecuteScalar())==0) break;
            key=WorkspaceReferencePolicy.CollisionKey(basis,n);
        }
        using var cmd=new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @created TABLE(id bigint NOT NULL);
            INSERT dbo.tags([key],name,rules,note) OUTPUT INSERTED.id INTO @created VALUES(@key,@name,@rules,@note);
            SELECT t.id,t.[key],t.name,t.rules,t.note FROM dbo.tags t JOIN @created c ON c.id=t.id;
            """,conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=key;
        cmd.Parameters.Add("@name",SqlDbType.NVarChar,120).Value=desired.Name;
        cmd.Parameters.Add("@rules",SqlDbType.NVarChar,-1).Value=(object?)desired.Rules??DBNull.Value;
        cmd.Parameters.Add("@note",SqlDbType.NVarChar,-1).Value=(object?)desired.Note??DBNull.Value;
        using var reader=cmd.ExecuteReader();
        if(!reader.Read()) throw new DBConcurrencyException("Тег не создан.");
        var actual=ReadTagValues(reader);
        if(actual.Id<=0 || actual!=(desired with { Id=actual.Id,Key=key }) || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("SQL не подтвердил точный новый тег.");
        return actual;
    }

    internal sealed record TagObject(long Id,string Form);

    internal static TagObject[] ReadTagObjects(SqlConnection conn,SqlTransaction tx,string key,
        bool forWrite,CancellationToken token=default,int? expectedCount=null)
    {
        if (expectedCount is < 0) throw new ArgumentOutOfRangeException(nameof(expectedCount));
        var hint=forWrite ? " WITH (UPDLOCK,HOLDLOCK)" : "";
        // A displayed count is only a bound, never proof of membership.
        // On the write path preserve the full range predicate and its locks.
        var boundedRead=!forWrite && expectedCount.HasValue;
        using var cmd=new SqlCommand("SELECT "+(boundedRead ? "TOP (@limit) " : "")+
            "id,form FROM dbo.objects"+hint+" WHERE form=@key ORDER BY id",conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=key;
        if(boundedRead) cmd.Parameters.Add("@limit",SqlDbType.Int).Value=checked(expectedCount!.Value+1);
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var rows=new List<TagObject>();
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if(expectedCount.HasValue && rows.Count==expectedCount.Value)
                throw new SqlWriteDependencyException("Состав объектов с тегом изменился. Обновите список.");
            rows.Add(new(SqlInteger.ReadInt64(reader,0),reader.GetString(1)));
        }
        if(reader.NextResult()) throw new InvalidDataException("Лишний результат списка объектов.");
        if(expectedCount.HasValue && rows.Count!=expectedCount.Value)
            throw new SqlWriteDependencyException("Состав объектов с тегом изменился. Обновите список.");
        return rows.ToArray();
    }

    internal static void RequireNoTagDocuments(SqlConnection conn,SqlTransaction tx,string key,
        bool forWrite,CancellationToken token=default)
    {
        var hint=forWrite ? " WITH (UPDLOCK,HOLDLOCK)" : "";
        using var cmd=new SqlCommand("SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts"+hint+" WHERE form=@key) THEN 1 ELSE 0 END",conn,tx);
        cmd.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=key;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        if(SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,token))!=0)
            throw new InvalidOperationException("Тег используется документами. Сначала измените свойства этих документов.");
    }

    // One transaction, no per-object DML; the exact pre-image and final SQL
    // values must match the confirmed affected set before deleting the tag.
    internal static void ApplyTagDelete(SqlConnection conn,SqlTransaction tx,TagValues tag,
        IReadOnlyList<TagObject>? confirmed)
    {
        RequireNoTagDocuments(conn,tx,tag.Key,true);
        var expected=ReadTagObjects(conn,tx,tag.Key,true,expectedCount:confirmed?.Count);
        if(confirmed is not null && !confirmed.SequenceEqual(expected))
            throw new SqlWriteDependencyException("Состав объектов с тегом изменился. Подтвердите удаление заново.");
        if(expected.Length>0)
        {
            using var cmd=new SqlCommand("""
                SET NOCOUNT ON;
                DECLARE @affected TABLE(id bigint NOT NULL,old_form nvarchar(32) NOT NULL);
                UPDATE dbo.objects SET form=N'' OUTPUT DELETED.id,DELETED.form INTO @affected WHERE form=@key;
                SELECT a.id,a.old_form,o.form FROM @affected a JOIN dbo.objects o ON o.id=a.id ORDER BY a.id;
                """,conn,tx);
            cmd.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=tag.Key;
            using var reader=cmd.ExecuteReader();
            for(var index=0;index<expected.Length;index++)
            {
                if(!reader.Read()) throw new DBConcurrencyException("Не все объекты обновлены.");
                var actual=new TagObject(SqlInteger.ReadInt64(reader,0),reader.GetString(1));
                if(actual != expected[index] || reader.IsDBNull(2) || reader.GetString(2)!="")
                    throw new DBConcurrencyException("SQL не подтвердил точное снятие тега с объекта.");
            }
            if(reader.Read() || reader.NextResult()) throw new DBConcurrencyException("Изменены лишние объекты.");
        }
        using var delete=new SqlCommand("""
            SET NOCOUNT ON;
            DECLARE @removed TABLE(id bigint NOT NULL);
            DELETE dbo.tags OUTPUT DELETED.id INTO @removed WHERE id=@id;
            SELECT COUNT_BIG(*) FROM @removed WHERE id=@id AND NOT EXISTS(SELECT 1 FROM dbo.tags WHERE id=@id);
            """,conn,tx);
        delete.Parameters.Add("@id",SqlDbType.BigInt).Value=tag.Id;
        if(SqlInteger.RequireInt64(delete.ExecuteScalar())!=1)
            throw new DBConcurrencyException("SQL не подтвердил удаление тега.");
    }

    internal static void LogTagLifecycle(SqlConnection conn,SqlTransaction tx,TagValues tag,string action,string details) =>
        Log(conn,tx,"tag",tag.Id,action,details);

    internal static long ReadCreatedTagId(SqlConnection conn,SqlTransaction tx,string details,
        CancellationToken token=default)
    {
        using var cmd=new SqlCommand("""
            SELECT entity_id FROM dbo.change_log
            WHERE entity=N'tag' AND action=N'create'
              AND CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@details);
            """,conn,tx);
        cmd.Parameters.Add("@details",SqlDbType.NVarChar,256).Value=details;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read()) throw new SqlWriteDependencyException("Нет журнала создания тега.");
        var id=SqlInteger.ReadInt64(reader,0);
        if(id<=0 || reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначный журнал создания тега.");
        return id;
    }

    public static void DeleteTag(string connectionString, long id, string expectedRevision)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        var tag=ReadTagForWrite(conn,tx,id);
        ApplyTagDelete(conn,tx,tag,null);
        Log(conn,tx,"tag",id,"delete",tag.Name);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
    }

    private static void Log(SqlConnection conn, SqlTransaction tx, string entity,
        long id, string action, string details)
    {
        using var cmd = new SqlCommand(
            "INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES(SYSDATETIME(),@user,@entity,@id,@action,@details,NULL,NULL)", conn, tx);
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value =
            Environment.UserName[..Math.Min(Environment.UserName.Length, 64)];
        cmd.Parameters.Add("@entity", SqlDbType.NVarChar, 32).Value = entity;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = action;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        cmd.ExecuteNonQuery();
    }
}

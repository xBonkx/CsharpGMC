using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Transactional reference updates; no production writes or silent document reassignment.</summary>
public static class SqlServerWorkspaceReferenceWrites
{
    public static string NormalizeRules(string? json) => WorkspaceReferencePolicy.NormalizeRules(json);

    public static string TagKey(string name) => WorkspaceReferencePolicy.TagKey(name);

    public static long SaveCompany(string connectionString,
        SqlServerWorkspaceNavigation.CompanyEntry company, string expectedRevision)
    {
        WorkspaceReferencePolicy.ValidateCompany(company);
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        long id;
        using (var cmd = new SqlCommand(company.Id == 0
            ? "INSERT dbo.companies(name,address,inn_kpp,phone,email,vat_rate,legal_full,signer_post,signer_name,[order],logo) " +
              "OUTPUT INSERTED.id VALUES(@name,@address,@inn,@phone,@email,@vat,@legal,@post,@signer,@order,@logo)"
            : "UPDATE dbo.companies SET name=@name,address=@address,inn_kpp=@inn,phone=@phone,email=@email," +
              "vat_rate=@vat,legal_full=@legal,signer_post=@post,signer_name=@signer,[order]=@order,logo=@logo WHERE id=@id", conn, tx))
        {
            cmd.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = company.Name.Trim();
            cmd.Parameters.Add("@address", SqlDbType.NVarChar, -1).Value = company.Address;
            cmd.Parameters.Add("@inn", SqlDbType.NVarChar, 255).Value = company.InnKpp;
            cmd.Parameters.Add("@phone", SqlDbType.NVarChar, 255).Value = company.Phone;
            cmd.Parameters.Add("@email", SqlDbType.NVarChar, 255).Value = company.Email;
            cmd.Parameters.Add("@vat", SqlDbType.Float).Value = (double)company.VatRate;
            cmd.Parameters.Add("@legal", SqlDbType.NVarChar, -1).Value = company.LegalFull;
            cmd.Parameters.Add("@post", SqlDbType.NVarChar, 128).Value = company.SignerPost;
            cmd.Parameters.Add("@signer", SqlDbType.NVarChar, 128).Value = company.SignerName;
            cmd.Parameters.Add("@order", SqlDbType.Int).Value = company.Order;
            cmd.Parameters.Add("@logo", SqlDbType.VarBinary, -1).Value =
                company.Logo is null ? DBNull.Value : company.Logo;
            if (company.Id == 0)
                id = SqlInteger.RequireInt64(cmd.ExecuteScalar());
            else
            {
                cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = company.Id;
                if (cmd.ExecuteNonQuery() != 1)
                    throw new DBConcurrencyException("Организация больше не существует.");
                id = company.Id;
            }
        }
        Log(conn, tx, "company", id, company.Id == 0 ? "create" : "update", company.Name);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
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
            name = Convert.ToString(cmd.ExecuteScalar()) ??
                throw new ArgumentException("Организация не найдена.");
        }
        using (var check = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE company_id=@id", conn, tx))
        {
            check.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (SqlInteger.RequireInt64(check.ExecuteScalar()) > 0)
                throw new InvalidOperationException("Организация используется документами. Сначала переназначьте их вручную.");
        }
        // Legal agreements can exist without any annex and still own the
        // company reference. Archived agreements are historical references too.
        if (SqlServerAgreements.Enabled(conn, tx))
        {
            using var check = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.agreements WITH (UPDLOCK,HOLDLOCK) WHERE company_id=@id", conn, tx);
            check.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (SqlInteger.RequireInt64(check.ExecuteScalar()) > 0)
                throw new InvalidOperationException("Организация используется юридическими договорами. Удаление запрещено.");
        }
        using (var cmd = new SqlCommand("DELETE dbo.companies WHERE id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (cmd.ExecuteNonQuery() != 1) throw new DBConcurrencyException("Организация уже удалена.");
        }
        Log(conn, tx, "company", id, "delete", name);
        SqlServerWorkspace.BumpRevision(conn, tx);
        tx.Commit();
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
            var basis = TagKey(tag.Name);
            var key = basis;
            for (var n = 2; ; n++)
            {
                using var check = new SqlCommand(
                    "SELECT COUNT_BIG(*) FROM dbo.tags WITH (UPDLOCK,HOLDLOCK) WHERE [key]=@key", conn, tx);
                check.Parameters.Add("@key", SqlDbType.NVarChar, 32).Value = key;
                if (SqlInteger.RequireInt64(check.ExecuteScalar()) == 0) break;
                key = WorkspaceReferencePolicy.CollisionKey(basis, n);
            }
            using var cmd = new SqlCommand(
                "INSERT dbo.tags([key],name,rules,note) OUTPUT INSERTED.id VALUES(@key,@name,@rules,@note)", conn, tx);
            cmd.Parameters.Add("@key", SqlDbType.NVarChar, 32).Value = key;
            cmd.Parameters.Add("@name", SqlDbType.NVarChar, 120).Value = tag.Name.Trim();
            cmd.Parameters.Add("@rules", SqlDbType.NVarChar, -1).Value = rules;
            cmd.Parameters.Add("@note", SqlDbType.NVarChar, -1).Value = tag.Note;
            id = SqlInteger.RequireInt64(cmd.ExecuteScalar());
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

    internal static TagValues ReadTagForWrite(SqlConnection conn, SqlTransaction tx, long id)
    {
        using var cmd = new SqlCommand(
            "SELECT id,[key],name,rules,note FROM dbo.tags WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var reader = cmd.ExecuteReader();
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
        if (!string.Equals(NormalizeRules(before.Rules ?? "{}"), desired.Rules, StringComparison.Ordinal))
        {
            // Rules affect financial forms. Preserve the existing signed-document
            // predicate and transaction-duration range protection.
            using var check = new SqlCommand(
                "SELECT COUNT_BIG(*) FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE form=@key AND locked=1", conn, tx);
            check.Parameters.Add("@key", SqlDbType.NVarChar, 32).Value = before.Key;
            if (SqlInteger.RequireInt64(check.ExecuteScalar()) > 0)
                throw new InvalidOperationException(
                    "Правила тега используются подписанными документами. Нельзя менять расчёты подписанного КП.");
        }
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

    internal static void LogTagUpdate(SqlConnection conn,SqlTransaction tx,TagValues tag) =>
        Log(conn,tx,"tag",tag.Id,"update",tag.Name);

    public static void DeleteTag(string connectionString, long id, string expectedRevision)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        string key;
        string name;
        using (var cmd = new SqlCommand(
            "SELECT [key],name FROM dbo.tags WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var r = cmd.ExecuteReader();
            if (!r.Read()) throw new ArgumentException("Тег не найден.");
            key = r.GetString(0);
            name = r.GetString(1);
        }
        using (var cmd = new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE form=@key", conn, tx))
        {
            cmd.Parameters.Add("@key", SqlDbType.NVarChar, 32).Value = key;
            if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) != 0)
                throw new InvalidOperationException("Тег используется документами. Сначала измените свойства этих документов.");
        }
        using (var cmd = new SqlCommand("UPDATE dbo.objects SET form=N'' WHERE form=@key", conn, tx))
        {
            cmd.Parameters.Add("@key", SqlDbType.NVarChar, 32).Value = key;
            cmd.ExecuteNonQuery();
        }
        using (var cmd = new SqlCommand("DELETE dbo.tags WHERE id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            if (cmd.ExecuteNonQuery() != 1) throw new DBConcurrencyException("Тег уже удалён.");
        }
        Log(conn, tx, "tag", id, "delete", name);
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

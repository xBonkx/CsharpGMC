using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerExcelImport
{
    internal sealed record ImportedLegalBasis(string Number, DateTime? Date, long? CompanyId);

    internal sealed record ImportedHeader(ExcelImportChoice Choice, long ObjectId, string SourceFile,
        long? CompanyId, decimal CompanyVat, string SmrMode, int Order)
    {
        internal long Id { get; init; }
        internal long? AgreementId { get; init; }
        internal ImportedLegalBasis? LegalBasis { get; init; }
    }

    private static ImportedHeader ImportHeader(ExcelImportChoice choice, long objectId, string file,
        long? company, decimal vat, int order)
    {
        var b = choice.Block;
        var mode = b.HasWork ? "pos" : b.Sections.Any(s => s.Smr.HasValue) &&
            (b.Smr is null || Math.Abs(b.Sections.Sum(s => s.Smr ?? 0m) - b.Smr.Value) <= 1m) ? "systems" : "sum";
        return new(choice, objectId, Path.GetFileName(file), company, vat, mode, order);
    }

    internal static bool MatchesFirstMainHeader(SqlConnection conn, SqlTransaction tx, long main, long objectId,
        long agreement, string file, ExcelImportChoice choice, decimal vat, int order = 1, ExcelImportChoice? basis = null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var header = ImportHeader(choice, objectId, file, choice.CompanyId, vat, order) with
        {
            Id = main, AgreementId = agreement,
            LegalBasis = new((basis ?? choice).Number.Trim(), SqlServerAgreements.Date((basis ?? choice).Date), choice.CompanyId)
        };
        try { VerifyContract(conn, tx, header, legalSchema: true); return true; }
        catch (SqlException error) when (error.Number == 51007) { return false; }
    }

    // The caller must run this after its final DML (including revision/marker)
    // so an AFTER trigger cannot invalidate a previously verified postimage.
    internal static void VerifyApplied(SqlConnection conn, SqlTransaction tx, Applied applied,
        CancellationToken cancellationToken)
    {
        foreach (var header in applied.Headers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VerifyContract(conn, tx, header, applied.LegalSchema);
        }
        VerifyObject(conn, tx, applied.ObjectId, applied.NewObjectName,
            applied.NewObjectName is null ? null : applied.ContractIds.Count, applied.OwnedObject, applied.LegalSchema, applied.NewAgreement?.Id);
        if (applied.NewAgreement is { } draft)
        {
            var main = applied.Headers[0];
            if (main.AgreementId != draft.Id || main.Choice.Kind != "main" ||
                SqlExcelCreateCommand.ReadLegal(conn, tx, applied.ObjectId, draft.Id, locked: true, cancellationToken) is not [var current] ||
                current.Native != applied.NewAgreementNative)
                throw new DBConcurrencyException("Приложение Excel не ссылается на созданный договор.");
            SqlEmptyObjectAgreementCreate.VerifyCreated(conn, tx, applied.ObjectId, draft.Id, draft, linkedMain: main.Id, documents: applied.ContractIds);
            if (applied.Headers.Count == 1 && !SqlExcelCreateCommand.ReadDsBases(conn, tx, applied.ObjectId, main.Id, null, cancellationToken,
                    requireUnlocked: true).ContainsKey(main.Id))
                throw new DBConcurrencyException("В созданном приложении Excel обнаружена посторонняя связь.");
        }
    }

    private static long ReadCreatedIdentity(SqlCommand command)
    {
        using var reader = command.ExecuteReader();
        if (reader.FieldCount != 1 || !reader.Read() || reader.IsDBNull(0))
            throw new DBConcurrencyException("Не получен ID созданного объекта Excel.");
        var id = SqlInteger.ReadInt64(reader, 0);
        if (id <= 0 || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException("Неоднозначный ID созданного объекта Excel.");
        return id;
    }

    private static void BindHeader(SqlCommand command, ImportedHeader header)
    {
        var choice = header.Choice;
        var objectId = header.ObjectId;
        var sourceFile = header.SourceFile;
        var companyId = header.CompanyId;
        var companyVat = header.CompanyVat;
        var smrMode = header.SmrMode;
        var order = header.Order;
        var b = choice.Block;
        command.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
        command.Parameters.Add("@kind", SqlDbType.NVarChar, 16).Value = choice.Kind;
        command.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = choice.Name.Trim();
        command.Parameters.Add("@number", SqlDbType.NVarChar, 64).Value = choice.Number.Trim();
        command.Parameters.Add("@date", SqlDbType.NVarChar, 32).Value = choice.Date.Trim();
        command.Parameters.Add("@vat", SqlDbType.Float).Value = (double)(b.Form == "dns" ? b.VatRate : companyVat);
        command.Parameters.Add("@smr", SqlDbType.Float).Value = (double)(b.Smr ?? 0m);
        command.Parameters.Add("@transport", SqlDbType.Float).Value = (double)(b.Transport ?? 0m);
        command.Parameters.Add("@declmat", SqlDbType.Float).Value = b.DeclaredMaterial is decimal mat ? (double)mat : DBNull.Value;
        command.Parameters.Add("@decltotal", SqlDbType.Float).Value = b.DeclaredTotal is decimal total ? (double)total : DBNull.Value;
        command.Parameters.Add("@source", SqlDbType.NVarChar, 500).Value = sourceFile;
        command.Parameters.Add("@sheet", SqlDbType.NVarChar, 255).Value = b.Sheet;
        command.Parameters.Add("@order", SqlDbType.Int).Value = order;
        command.Parameters.Add("@company", SqlDbType.BigInt).Value = companyId is long co ? co : DBNull.Value;
        command.Parameters.Add("@base", SqlDbType.BigInt).Value = choice.BaseContractId is long parent ? parent : DBNull.Value;
        command.Parameters.Add("@mode", SqlDbType.NVarChar, 8).Value = smrMode;
        command.Parameters.Add("@phase", SqlDbType.NVarChar, 24).Value = choice.Kind == "kp" ? "volumes" : "";
        command.Parameters.Add("@form", SqlDbType.NVarChar, 32).Value = b.Form;
        command.Parameters.Add("@pnr", SqlDbType.Float).Value = (double)(b.Pnr ?? 0m);
    }

    private static long InsertContract(SqlConnection conn, SqlTransaction tx, ImportedHeader header)
    {
        using var command = new SqlCommand(
                @"DECLARE @made TABLE(id bigint NOT NULL PRIMARY KEY); INSERT dbo.contracts
                  (object_id,kind,name,ks_site_part,number,[date],vat_rate,smr_amount,
                   transport_amount,declared_material,declared_total,source_file,source_sheet,
                   [order],created_at,company_id,base_contract_id,smr_mode,smr_percent,note,
                   kp_phase,stage_rest,form,m2_mode,pnr_amount,transport_note,locked,locked_by)
                  OUTPUT INSERTED.id INTO @made
                  VALUES (@obj,@kind,@name,N'',@number,@date,@vat,@smr,
                          @transport,@declmat,@decltotal,@source,@sheet,@order,SYSDATETIME(),
                          @company,@base,@mode,0,N'',@phase,0,@form,N'',@pnr,N'',0,N''); SELECT id FROM @made;", conn, tx);
        BindHeader(command, header);
        return ReadCreatedIdentity(command);
    }

    // OUTPUT establishes a generated identity, not its final native values.
    // The same expected parameters drive INSERT and this post-DML comparison.
    private static void VerifyContract(SqlConnection conn, SqlTransaction tx, ImportedHeader header, bool legalSchema)
    {
        if (legalSchema && ((header.Choice.Kind is "main" or "dop") != header.AgreementId.HasValue ||
                            header.AgreementId.HasValue != (header.LegalBasis is not null)))
            throw new DBConcurrencyException("Нет точного юридического основания импортированного документа.");
        using var command = new SqlCommand("""
            IF NOT EXISTS (
                SELECT 1 FROM dbo.contracts c WHERE c.id=@id
                  AND c.stage_no IS NULL AND c.stage_sum IS NULL AND c.locked_at IS NULL
                  AND c.transport_cost IS NULL AND c.pnr_cost IS NULL AND c.consumables_cost IS NULL
                  AND c.other_cost IS NULL AND c.reserve_cost IS NULL
                  AND NOT EXISTS (
                    SELECT c.object_id,c.company_id,c.base_contract_id,c.[order],c.vat_rate,c.smr_amount,
                           c.transport_amount,c.pnr_amount,c.declared_material,c.declared_total,
                           c.smr_percent,c.locked,c.stage_rest,c.stage_of,
                           DATALENGTH(c.ks_site_part),DATALENGTH(c.note),DATALENGTH(c.transport_note),DATALENGTH(c.locked_by),
                           CONVERT(varbinary(max),CONVERT(nvarchar(max),c.kind)),DATALENGTH(CONVERT(nvarchar(max),c.kind)),
                       CONVERT(varbinary(max),CONVERT(nvarchar(max),c.name)),DATALENGTH(CONVERT(nvarchar(max),c.name)),
                       CONVERT(varbinary(max),CONVERT(nvarchar(max),c.number)),DATALENGTH(CONVERT(nvarchar(max),c.number)),
                       CONVERT(varbinary(max),CONVERT(nvarchar(max),c.[date])),DATALENGTH(CONVERT(nvarchar(max),c.[date])),
                       CONVERT(varbinary(max),CONVERT(nvarchar(max),c.source_file)),DATALENGTH(CONVERT(nvarchar(max),c.source_file)),
                       CONVERT(varbinary(max),CONVERT(nvarchar(max),c.source_sheet)),DATALENGTH(CONVERT(nvarchar(max),c.source_sheet)),
                       CONVERT(varbinary(max),CONVERT(nvarchar(max),c.smr_mode)),DATALENGTH(CONVERT(nvarchar(max),c.smr_mode)),
                       CONVERT(varbinary(max),CONVERT(nvarchar(max),c.kp_phase)),DATALENGTH(CONVERT(nvarchar(max),c.kp_phase)),
                       CONVERT(varbinary(max),CONVERT(nvarchar(max),c.form)),DATALENGTH(CONVERT(nvarchar(max),c.form)),
                       CONVERT(varbinary(max),CONVERT(nvarchar(max),c.m2_mode)),DATALENGTH(CONVERT(nvarchar(max),c.m2_mode))
                    EXCEPT
                    SELECT @obj,@company,@base,@order,@vat,@smr,@transport,@pnr,@declmat,@decltotal,
                           0,0,0,NULL,0,0,0,0,
                           CONVERT(varbinary(max),@kind),DATALENGTH(@kind),
                       CONVERT(varbinary(max),@name),DATALENGTH(@name),
                       CONVERT(varbinary(max),@number),DATALENGTH(@number),
                       CONVERT(varbinary(max),@date),DATALENGTH(@date),
                       CONVERT(varbinary(max),@source),DATALENGTH(@source),
                       CONVERT(varbinary(max),@sheet),DATALENGTH(@sheet),
                       CONVERT(varbinary(max),@mode),DATALENGTH(@mode),
                       CONVERT(varbinary(max),@phase),DATALENGTH(@phase),
                       CONVERT(varbinary(max),@form),DATALENGTH(@form),
                       CONVERT(varbinary(max),@finalMode),DATALENGTH(@finalMode)
                  )
            ) THROW 51007,'Excel document header differs from the submitted values',1;
            IF @base IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM dbo.contracts p WHERE p.id=@base AND p.object_id=@obj
                  AND p.kind IN(N'main',N'kp') AND p.stage_of IS NULL AND p.company_id=@company)
                THROW 51007,'Excel base document lost its expected membership',1;
            """ + (legalSchema ? """
            IF NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=@id
                AND (agreement_id=@agreement OR (agreement_id IS NULL AND @agreement IS NULL))
                AND DATALENGTH(annex_number)=0)
                THROW 51007,'Excel legal document link differs from its selected identity',1;
            IF @agreement IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM dbo.agreements a WHERE a.id=@agreement AND a.object_id=@obj AND a.archived=0
                  AND CONVERT(varbinary(max),CONVERT(nvarchar(max),a.number))=CONVERT(varbinary(max),@legalNumber)
                  AND DATALENGTH(CONVERT(nvarchar(max),a.number))=DATALENGTH(@legalNumber)
                  AND (a.agreement_date=@legalDate OR (a.agreement_date IS NULL AND @legalDate IS NULL))
                  AND (a.company_id=@legalCompany OR (a.company_id IS NULL AND @legalCompany IS NULL)))
                THROW 51007,'Excel legal agreement lost its expected membership',1;
            IF @base IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM dbo.contracts p WHERE p.id=@base AND p.agreement_id=@agreement)
                THROW 51007,'Excel base document lost its expected legal link',1;
            """ : ""), conn, tx);
        BindHeader(command, header);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = header.Id;
        command.Parameters.Add("@finalMode", SqlDbType.NVarChar, 8).Value = header.Choice.M2Mode;
        if (legalSchema)
        {
            command.Parameters.Add("@agreement", SqlDbType.BigInt).Value = header.AgreementId is long id ? id : DBNull.Value;
            command.Parameters.Add("@legalNumber", SqlDbType.NVarChar, 200).Value = (object?)header.LegalBasis?.Number ?? DBNull.Value;
            command.Parameters.Add("@legalDate", SqlDbType.Date).Value = header.LegalBasis?.Date is DateTime date ? date : DBNull.Value;
            command.Parameters.Add("@legalCompany", SqlDbType.BigInt).Value = header.LegalBasis?.CompanyId is long company ? company : DBNull.Value;
        }
        command.ExecuteNonQuery();
    }

    // A trusted owner FK cannot link a peer's rows to the object we just
    // inserted until our transaction commits. The terminal owner scans may
    // therefore stay READ COMMITTED; no index or table-range lock is required.
    private const string OwnedObjectForeignKeys = """
        NOT EXISTS(SELECT 1 FROM
            (VALUES(N'contracts'),(N'agreements')) required(table_name)
            WHERE (required.table_name=N'contracts' OR @legal=1) AND NOT EXISTS(
                SELECT 1 FROM sys.foreign_keys fk
                JOIN sys.foreign_key_columns f ON f.constraint_object_id=fk.object_id
                JOIN sys.columns child ON child.object_id=f.parent_object_id AND child.column_id=f.parent_column_id
                JOIN sys.columns parent ON parent.object_id=f.referenced_object_id AND parent.column_id=f.referenced_column_id
                WHERE fk.parent_object_id=OBJECT_ID(N'dbo.'+required.table_name,N'U')
                  AND fk.referenced_object_id=OBJECT_ID(N'dbo.objects',N'U')
                  AND fk.is_disabled=0 AND fk.is_not_trusted=0 AND fk.is_not_for_replication=0
                  AND child.name=N'object_id' AND parent.name=N'id'
                  AND f.constraint_column_id=1 AND NOT EXISTS(
                      SELECT 1 FROM sys.foreign_key_columns x
                      WHERE x.constraint_object_id=fk.object_id AND x.constraint_column_id<>1)))
        """;

    internal static bool HasOwnedObjectForeignKeys(SqlConnection conn, SqlTransaction tx)
    {
        using var cmd = new SqlCommand("SELECT CONVERT(bit,CASE WHEN " + OwnedObjectForeignKeys +
            " THEN 1 ELSE 0 END);", conn, tx);
        cmd.Parameters.Add("@legal", SqlDbType.Bit).Value = SqlServerAgreements.Enabled(conn, tx);
        return SqlFlag.Require(cmd.ExecuteScalar());
    }

    internal static void RequireOwnedObjectForeignKeys(SqlConnection conn, SqlTransaction tx)
    {
        if (!HasOwnedObjectForeignKeys(conn, tx))
            throw new SqlWriteDependencyException("Не подтверждены связи документов с новым объектом Excel.");
    }

    private static void VerifyObject(SqlConnection conn, SqlTransaction tx, long objectId, string? newName,
        int? newDocumentCount, SqlServerWorkspace.ExcelObjectEvidence? owned, bool legalSchema, long? newAgreement)
    {
        // Existing object's fields belong to the user/other writers and are
        // not compared against the defaults of a newly imported object.
        using var command = new SqlCommand("""
            IF NOT EXISTS(SELECT 1 FROM dbo.objects WHERE id=@id AND archived=0)
                THROW 51007,'Excel target object disappeared or is archived',1;
            """ + (newName is null ? "" : """
            IF NOT EXISTS(SELECT 1 FROM dbo.objects WHERE id=@id
                AND CONVERT(varbinary(max),CONVERT(nvarchar(max),name))=CONVERT(varbinary(max),@name)
                AND DATALENGTH(CONVERT(nvarchar(max),name))=DATALENGTH(@name)
                AND archived_on IS NULL
                AND DATALENGTH(customer)=0 AND DATALENGTH(address)=0 AND DATALENGTH(folder)=0
                AND DATALENGTH(note)=0 AND DATALENGTH(customer_full)=0 AND DATALENGTH(site_full)=0
                AND DATALENGTH(cust_org)=0 AND DATALENGTH(cust_post)=0 AND DATALENGTH(cust_name)=0
                AND DATALENGTH(second_role)=0 AND DATALENGTH(second_org)=0
                AND DATALENGTH(second_post)=0 AND DATALENGTH(second_name)=0
                AND DATALENGTH(form)=0 AND DATALENGTH(works_start)=0
                AND CONVERT(varbinary(max),CONVERT(nvarchar(max),work_title))=
                    CONVERT(varbinary(max),N'Монтаж системы вентиляции')
                AND DATALENGTH(CONVERT(nvarchar(max),work_title))=DATALENGTH(N'Монтаж системы вентиляции'))
                THROW 51007,'New Excel object differs from the submitted identity',1;
            IF (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE object_id=@id)<>@documents
                THROW 51007,'Unexpected document in newly imported Excel object',1;
            """), conn, tx);
        if (owned is not null)
        {
            if (owned.Id != objectId || newName is null)
                throw new DBConcurrencyException("Объект импорта не соответствует журналу.");
            command.CommandText += " IF NOT (" + OwnedObjectForeignKeys + ") " +
                "THROW 51007,'Excel object ownership is no longer enforced',1; ";
            command.CommandText += """
                IF NOT EXISTS(SELECT 1 FROM dbo.objects WHERE id=@id AND created_at=@created)
                    THROW 51007,'Excel object creation timestamp changed',1;
                """;
            if (legalSchema)
                command.CommandText += """
                    IF EXISTS(SELECT 1 FROM dbo.agreements WHERE object_id=@id AND (@newAgreement IS NULL OR id<>@newAgreement))
                        THROW 51007,'Unexpected agreement in Excel object',1;
                    """;
            command.CommandText += """
                SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                FROM dbo.change_log WHERE id=@audit AND ts=@timestamp;
                """;
            command.Parameters.Add("@newAgreement", SqlDbType.BigInt).Value = (object?)newAgreement ?? DBNull.Value;
            command.Parameters.Add("@legal", SqlDbType.Bit).Value = legalSchema;
            command.Parameters.Add("@created", SqlDbType.DateTime2).Value = owned.CreatedAt;
            command.Parameters.Add("@audit", SqlDbType.BigInt).Value = owned.Audit.AuditId;
            command.Parameters.Add("@timestamp", SqlDbType.DateTime2).Value = owned.Audit.Timestamp;
        }
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
        if (newName is not null)
        {
            command.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = newName;
            command.Parameters.Add("@documents", SqlDbType.Int).Value = newDocumentCount!.Value;
        }
        if (owned is null) command.ExecuteNonQuery();
        else
        {
            using var reader = command.ExecuteReader();
            SqlServerWorkspace.RequireExactWorkspaceAudit(reader, owned.Audit);
        }
    }
}

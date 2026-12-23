using System.Data;
using System.Data.Common;
using System.Globalization;
using System.IO;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed record ExcelImportChoice(ExcelImportBlock Block, string Kind, string Number,
    string Date, string Name, long? BaseContractId = null, long? CompanyId = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseFirstImportedMain { get; init; }
    public long? AgreementId { get; init; }
    public string M2Mode { get; init; } = "";
}

public sealed record ExcelImportSaved(long ObjectId, IReadOnlyList<long> ContractIds, string Revision);

/// <summary>
/// New-document Excel import only. Creates an object (optional), documents, sections,
/// price catalog entries and positions in ONE serializable transaction. No existing
/// document/position is overwritten. Only isolated GmcSmetaPilot_* databases are writable.
/// </summary>
public static partial class SqlServerExcelImport
{
    public static IReadOnlySet<string> AlreadyLoaded(string connectionString, long objectId)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var command = new SqlCommand(
            "SELECT source_file,source_sheet FROM dbo.contracts WHERE object_id=@obj AND source_file<>N''", conn);
        command.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
        using var reader = command.ExecuteReader();
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            var file = reader.IsDBNull(0) ? "" : Path.GetFileName(reader.GetString(0).Replace('\\', '/'));
            var sheet = reader.IsDBNull(1) ? "" : reader.GetString(1);
            result.Add(file + "|" + sheet);
        }
        return result;
    }

    public static ExcelImportSaved Import(string connectionString, long? existingObjectId, string newObjectName,
        string fileName, IReadOnlyList<ExcelImportChoice> choices, string expectedRevision,
        CancellationToken cancellationToken = default)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        ValidateInput(existingObjectId, newObjectName, fileName, choices, cancellationToken);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlServerWorkspace.CheckRevision(conn, tx, expectedRevision);
        var applied = ApplyInTransaction(conn, tx, existingObjectId, newObjectName, fileName, choices, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        SqlServerWorkspace.BumpRevision(conn, tx);
        var revision = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrWhiteSpace(revision))
            throw new DBConcurrencyException("Нет ревизии после импорта Excel.");
        SqlServerExcelPositionBatch.Verify(conn, tx, cancellationToken, completeContracts: true);
        VerifyApplied(conn, tx, applied, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        try { tx.Commit(); }
        catch (Exception ex)
        {
            throw new InvalidOperationException("COMMIT импорта не подтверждён. Перед повтором обновите объект и проверьте список документов.", ex);
        }
        return new ExcelImportSaved(applied.ObjectId, applied.ContractIds, revision);
    }

    internal static void ValidateInput(long? existingObjectId, string newObjectName, string fileName,
        IReadOnlyList<ExcelImportChoice> choices, CancellationToken cancellationToken, bool firstMain = false)
    {
        if (choices is null || choices.Count == 0) throw new ArgumentException("Не выбраны КП.");
        if (existingObjectId is null && string.IsNullOrWhiteSpace(newObjectName))
            throw new ArgumentException("Укажи название нового объекта.");
        if (newObjectName.Length > 255) throw new ArgumentException("Название объекта длиннее 255 символов.");
        if (Path.GetFileName(fileName).Length > 500) throw new ArgumentException("Длинное имя файла.");
        foreach (var c in choices)
        {
            if (!Area.IsCollapseMode(c.M2Mode)) throw new ArgumentException("Неизвестный режим м².");
            if (c.Block.PositionCount == 0) throw new ArgumentException("Пустой блок нельзя импортировать.");
            var pendingMain = firstMain && existingObjectId is null && c.Kind == "dop" && c.BaseContractId is null;
            WorkspaceInputPolicy.ValidateContract(
                new SqlServerWorkspace.NewContractData(c.Kind, c.Number, c.Date, c.Name, c.CompanyId, c.BaseContractId), pendingMain);
            ExcelImportAgreementPolicy.Validate(c, pendingMain);
            if (c.Name.Length > 255 || c.Block.Sheet.Length > 255 || c.Block.Form.Length > 32)
                throw new ArgumentException("Название документа или листа слишком длинное.");
            SqlServerExcelPositionBatch.ValidateBlock(c.Block, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    internal static ExcelImportChoice BindNewMain(ExcelImportChoice choice, long main, long? company)
    {
        if (!choice.UseFirstImportedMain || choice.BaseContractId.HasValue) throw new InvalidOperationException("Основание ДС уже задано.");
        var bound = choice with { BaseContractId = main, UseFirstImportedMain = false };
        ExcelImportAgreementPolicy.Validate(bound);
        ExcelImportAgreementPolicy.ValidateBaseCompany(bound, company);
        return bound;
    }

    internal sealed record OwnedNewObjectCompany(long? CompanyId, decimal Vat, bool CreateFirstMain = false);
    internal sealed record Applied(long ObjectId, IReadOnlyList<long> ContractIds,
        IReadOnlyList<ImportedHeader> Headers, string? NewObjectName, bool LegalSchema)
    {
        internal SqlServerWorkspace.ExcelObjectEvidence? OwnedObject { get; init; }
        internal SqlServerAgreements.Values? NewAgreement { get; init; }
        internal string? NewAgreementNative { get; init; }
    }

    // Caller owns admission, original comparison, transaction, operation journal
    // and COMMIT. The existing public writer is one caller, not a second DML path.
    // ValidateInput must run before opening the transaction. The caller uses
    // the staged graph for a final native proof after its last write.
    internal static Applied ApplyInTransaction(SqlConnection conn, SqlTransaction tx,
        long? existingObjectId, string newObjectName, string fileName,
        IReadOnlyList<ExcelImportChoice> choices, CancellationToken cancellationToken,
        OwnedNewObjectCompany? protectedNewObjectCompany = null)
    {
        if (!ReferenceEquals(tx.Connection, conn))
            throw new InvalidOperationException("Excel import requires an active caller transaction.");
        cancellationToken.ThrowIfCancellationRequested();
        if (protectedNewObjectCompany is not null &&
            (existingObjectId is not null || (protectedNewObjectCompany.CreateFirstMain
                ? !SqlExcelCreateCommand.IsFirstMain(choices, protectedNewObjectCompany.CompanyId)
                : choices.Any(c => c.Kind != "kp" || c.BaseContractId is not null ||
                    c.AgreementId is not null || c.CompanyId is not null))))
            throw new SqlWriteDependencyException("В новый объект доступны только обычные КП.");
        SqlServerWorkspace.ExcelObjectEvidence? ownedObject = null;
        long objectId;
        if (existingObjectId is long id)
        {
            using var check = new SqlCommand(
                "SELECT archived FROM dbo.objects WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx);
            check.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            var state = check.ExecuteScalar();
            if (state is null) throw new ArgumentException("Объект не найден.");
            if (SqlFlag.Require(state))
                throw new InvalidOperationException("Нельзя добавлять КП в архивный объект.");
            objectId = id;
            using var existing = new SqlCommand(
                "SELECT source_file,source_sheet FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) " +
                "WHERE object_id=@obj AND source_file<>N''", conn, tx);
            existing.Parameters.Add("@obj", SqlDbType.BigInt).Value = id;
            var workbookName = Path.GetFileName(fileName);
            using var reader = existing.ExecuteReader();
            if (FindFirstImportedChoice(reader, workbookName, choices) is int duplicate)
                throw new InvalidOperationException(
                    $"«{workbookName}», лист «{choices[duplicate].Block.Sheet}» уже загружен в объект. " +
                    "Повторный импорт заблокирован во избежание дублей.");
        }
        else if (protectedNewObjectCompany is not null)
        {
            ownedObject = SqlServerWorkspace.InsertOwnedExcelObject(conn, tx, newObjectName);
            objectId = ownedObject.Id;
        }
        else
        {
            using var create = new SqlCommand(
                @"DECLARE @made TABLE(id bigint NOT NULL PRIMARY KEY); INSERT dbo.objects
                  (name,customer,address,folder,note,created_at,customer_full,site_full,
                   cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,
                   work_title,archived,form,archived_on,works_start)
                  OUTPUT INSERTED.id INTO @made
                  VALUES (@name,N'',N'',N'',N'',SYSDATETIME(),N'',N'',
                          N'',N'',N'',N'',N'',N'',N'',N'Монтаж системы вентиляции',0,N'',NULL,N''); SELECT id FROM @made;", conn, tx);
            create.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = newObjectName.Trim();
            objectId = ReadCreatedIdentity(create);
            Log(conn, tx, "object", objectId, "create", newObjectName.Trim(), null, objectId);
        }
        // The legal schema uses explicit identities, never a match by number.
        var targetCards = protectedNewObjectCompany is null ? ReadLegalImportTargetsCore(conn, tx, objectId)
            : SqlServerAgreements.Enabled(conn, tx) ? Array.Empty<ExcelImportLegalTarget>() : null;
        if (targetCards is not null)
        {
            var annexes = choices.Where(x => x.Kind == "main").ToArray();
            foreach (var choice in annexes)
                ExcelImportAgreementPolicy.ValidateLegalTarget(choice, targetCards);
            if (targetCards.Count == 0)
                ExcelImportAgreementPolicy.ValidateNewDraftBatch(annexes);
        }
        SqlServerAgreements.Values? newAgreement = null;
        string? newAgreementNative = null;
        if (protectedNewObjectCompany?.CreateFirstMain == true)
        {
            if (targetCards is null || !SqlExcelCreateCommand.NewMainAvailable(conn, tx, cancellationToken))
                throw new SqlWriteDependencyException("Недоступна проверка нового договора Excel.");
            var draft = SqlExcelCreateCommand.FirstMainDraft(objectId, newObjectName, choices[0]);
            var made = SqlEmptyObjectAgreementCreate.Apply(conn, tx, objectId, draft);
            SqlEmptyObjectAgreementCreate.VerifyCreated(conn, tx, objectId, made, draft, requireEmptyObject: true);
            newAgreement = draft with { Id = made };
            var cards = SqlExcelCreateCommand.ReadLegal(conn, tx, objectId, made, locked: true, cancellationToken);
            if (cards is not [var initial]) throw new DBConcurrencyException("Нет созданного договора Excel.");
            newAgreementNative = initial.Native;
        }
        var legalTargetsById = targetCards?.ToDictionary(target => target.Id);
        // Validate every parent and every duplicate before inserting any document.
        var baseAgreementIds = new Dictionary<long, long>();
        foreach (var choice in choices.Where(c => newAgreement is null && c.Kind == "dop"))
        {
            using var check = new SqlCommand(
                "SELECT company_id FROM dbo.contracts WITH (HOLDLOCK) " +
                "WHERE id=@parent AND object_id=@obj AND kind IN (N'main',N'kp') AND stage_of IS NULL", conn, tx);
            check.Parameters.Add("@parent", SqlDbType.BigInt).Value = choice.BaseContractId!.Value;
            check.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            var value = check.ExecuteScalar();
            var parentCompany = value is null or DBNull ? (long?)null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
            ExcelImportAgreementPolicy.ValidateBaseCompany(choice, parentCompany);
            if (targetCards is not null)
            {
                var parentLegal = SqlServerAgreements.DocumentAgreementId(conn, choice.BaseContractId.Value, tx);
                if (parentLegal is null || !targetCards.Any(a => a.Id == parentLegal && !a.Archived))
                    throw new InvalidOperationException("У основания ДС нет действующего юридического договора. Сначала проверьте его реквизиты.");
                baseAgreementIds[choice.BaseContractId.Value] = parentLegal.Value;
            }
        }
        var resolvedCompanies = protectedNewObjectCompany is { } company
            ? choices.Select(_ => (company.CompanyId, company.Vat)).ToArray()
            : ResolveCompanies(conn, tx, choices);
        SqlServerExcelPositionBatch.CreateStaging(conn, tx);
        using var data = SqlServerExcelPositionBatch.NewTable();
        var created = new List<long>();
        var expectedHeaders = new List<ImportedHeader>(choices.Count);
        var addedRoots = 0;
        var nextIndex = 0;
        long bufferedTextChars = 0;
        var nextOrder = 0;
        if (protectedNewObjectCompany is not null) nextOrder = 1;
        else
        {
            using var orderCommand = new SqlCommand(
                "SELECT COALESCE(MAX([order]),0) FROM dbo.contracts WHERE object_id=@obj", conn, tx);
            orderCommand.Parameters.Add("@obj", SqlDbType.BigInt).Value = objectId;
            nextOrder = checked((int)SqlInteger.RequireInt64(orderCommand.ExecuteScalar()) + 1);
        }
        // A batch with identical confirmed metadata and no pre-existing cards
        // may create one first legal card, then reuse the exact returned ID.
        long? createdDraftAgreementId = newAgreement?.Id;
        for (var choiceIndex = 0; choiceIndex < choices.Count; choiceIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var choice = choices[choiceIndex];
            if (newAgreement is not null && choice.Kind == "dop")
            {
                choice = BindNewMain(choice, created[0], choices[0].CompanyId);
                baseAgreementIds[created[0]] = newAgreement.Id;
            }
            var (companyId, companyVat) = resolvedCompanies[choiceIndex];
            var b = choice.Block;
            var header = ImportHeader(choice, objectId, fileName, companyId, companyVat, nextOrder);
            nextOrder = checked(nextOrder + 1);
            var preferredAgreement = choice.BaseContractId is long baseId && baseAgreementIds.TryGetValue(baseId, out var baseAgreement)
                ? baseAgreement
                : choice.AgreementId ?? (choice.Kind == "main" ? createdDraftAgreementId : null);
            // Capture expected legal metadata before the first document DML can change it.
            var legalBasis = newAgreement is not null && choice.Kind == "dop" ? expectedHeaders[0].LegalBasis :
                targetCards is null || choice.Kind == "kp" ? null :
                preferredAgreement is long selected && legalTargetsById!.TryGetValue(selected, out var target)
                    ? new ImportedLegalBasis(target.Number, SqlServerAgreements.Date(target.Date), target.CompanyId)
                    : new ImportedLegalBasis(choice.Number.Trim(), SqlServerAgreements.Date(choice.Date.Trim()), companyId);
            var contractId = InsertContract(conn, tx, header);
            var attached = SqlServerAgreements.AttachNewDocument(conn, tx, contractId, preferredAgreement,
                validateNewAnnex: true);
            if (preferredAgreement is long expectedAgreement && attached != expectedAgreement)
                throw new DBConcurrencyException("Юридическое основание изменилось во время импорта Excel.");
            if (choice.Kind == "main" && targetCards is { Count: 0 })
                createdDraftAgreementId = attached;
            created.Add(contractId);
            expectedHeaders.Add(header with { Id = contractId, AgreementId = attached, LegalBasis = legalBasis });
            var sectionOrder = 0;
            addedRoots = checked(addedRoots + SqlServerExcelPositionBatch.AddSections(
                conn, tx, data, contractId, b, ref sectionOrder, ref nextIndex, ref bufferedTextChars, importSmr: true, cancellationToken));
            Log(conn, tx, "contract", contractId, "import",
                $"{Path.GetFileName(fileName)} / {b.Sheet} / строки {b.FirstRow}–{b.LastRow}: {choice.Name}", contractId, objectId);
        }
        SqlServerExcelPositionBatch.Write(conn, tx, data, nextIndex, addedRoots, cancellationToken);
        var hasArea = choices.Any(choice => choice.M2Mode.Length != 0);
        // Verify the exact original SQL-native graph before applying any area
        // transformations. A noncollapsed import needs only its final proof.
        if (hasArea) SqlServerExcelPositionBatch.Verify(conn, tx, cancellationToken, completeContracts: true);
        using var areaWitness = hasArea ? new SqlExcelAreaWitness(conn, tx, cancellationToken) : null;
        for (var index = 0; index < choices.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var choice = choices[index];
            if (choice.M2Mode.Length == 0) continue;
            var collapsed = SqlServerDatabase.CollapseAreaInTransaction(conn, tx, created[index],
                Area.IsWholeCollapseMode(choice.M2Mode), "", objectId, choice.Name,
                Area.IsRectangularCollapseMode(choice.M2Mode), areaWitness, cancellationToken);
            if (!collapsed.Saved) throw new InvalidOperationException(collapsed.Error);
        }
        areaWitness?.Flush();
        cancellationToken.ThrowIfCancellationRequested();
        return new Applied(objectId, created.AsReadOnly(), expectedHeaders.AsReadOnly(),
            existingObjectId is null ? newObjectName.Trim() : null, targetCards is not null) { OwnedObject = ownedObject, NewAgreement = newAgreement, NewAgreementNative = newAgreementNative };
    }

    internal static int? FindFirstImportedChoice(DbDataReader history, string workbookName,
        IReadOnlyList<ExcelImportChoice> choices)
    {
        // Keep only incoming keys. Full consumption preserves the locked read;
        // the earliest input choice, not SQL history order, determines the error.
        var requested = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < choices.Count; i++)
            requested.TryAdd(workbookName + "|" + choices[i].Block.Sheet, i);

        int? first = null;
        while (history.Read())
        {
            var file = Path.GetFileName(history.GetString(0).Replace('\\', '/'));
            var sheet = history.IsDBNull(1) ? "" : history.GetString(1);
            if (requested.TryGetValue(file + "|" + sheet, out var index) &&
                (first is null || index < first.Value))
                first = index;
        }
        return first;
    }

    // null = legacy schema; empty = legal schema with no cards.
    public static IReadOnlyList<ExcelImportLegalTarget>? ReadLegalImportTargets(SqlConnection conn, SqlTransaction? tx = null) =>
        ReadLegalImportTargetsCore(conn, tx, null);

    private static IReadOnlyList<ExcelImportLegalTarget>? ReadLegalImportTargetsCore(
        SqlConnection conn, SqlTransaction? tx, long? objectId)
    {
        if (!SqlServerAgreements.Enabled(conn, tx)) return null;
        using var cmd = new SqlCommand(
            "SELECT a.id,a.object_id,a.number,CONVERT(nvarchar(10),a.agreement_date,104),a.company_id,a.archived " +
            "FROM dbo.agreements a JOIN dbo.objects o ON o.id=a.object_id WHERE o.archived=0" +
            (objectId is null ? "" : " AND a.object_id=@object") + " ORDER BY a.object_id,a.id", conn, tx);
        if (objectId is long selected) cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = selected;
        using var r = cmd.ExecuteReader();
        var rows = new List<ExcelImportLegalTarget>();
        while (r.Read())
            rows.Add(new(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1),r.GetString(2),
                r.IsDBNull(3) ? "" : r.GetString(3),r.IsDBNull(4) ? null : SqlInteger.ReadInt64(r,4),SqlFlag.Read(r,5)));
        return rows;
    }

    private static (long? CompanyId, decimal Vat)[] ResolveCompanies(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<ExcelImportChoice> choices)
    {
        var companies = new Dictionary<long, decimal>();
        long? defaultCompanyId = null;
        using (var co = new SqlCommand(
            "SELECT id,vat_rate FROM dbo.companies WITH (HOLDLOCK) ORDER BY [order],id", conn, tx))
        using (var r = co.ExecuteReader())
            while (r.Read())
            {
                var directoryCompanyId = Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture);
                defaultCompanyId ??= directoryCompanyId;
                companies.Add(directoryCompanyId, r.IsDBNull(1) ? 22m : Convert.ToDecimal(r.GetValue(1), CultureInfo.InvariantCulture));
            }
        return choices.Select(c => ExcelImportAgreementPolicy.ResolveCompany(c, defaultCompanyId, companies)).ToArray();
    }

    private static void Log(SqlConnection conn, SqlTransaction tx, string entity,
        long id, string action, string details, long? contract, long? obj)
    {
        using var command = new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (SYSDATETIME(),@user,@entity,@id,@action,@details,@contract,@object)", conn, tx);
        command.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName[..Math.Min(64, Environment.UserName.Length)];
        command.Parameters.Add("@entity", SqlDbType.NVarChar, 32).Value = entity;
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        command.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = action;
        command.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        command.Parameters.Add("@contract", SqlDbType.BigInt).Value = contract is long c ? c : DBNull.Value;
        command.Parameters.Add("@object", SqlDbType.BigInt).Value = obj is long o ? o : DBNull.Value;
        if (SqlDmlCount.Execute(command) != 1)
            throw new DBConcurrencyException("Не записано подтверждение импорта Excel.");
    }
}

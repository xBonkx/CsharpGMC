using System.Buffers.Binary;
using System.Data;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// New document in an existing object; the object is the native owner,
// not the generated contract ID and not a lock for the whole database.
internal sealed partial class SqlExcelCreateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_excel_create";
    private sealed class OwnerUnavailableException() : InvalidOperationException("Объект импорта удалён или архивирован.");
    internal sealed record PublishedResult(long ObjectId, int Count, bool Superseded);
    internal sealed record Member(long Id, long? Order, string? File, string? Sheet);
    internal sealed record Basis(long ObjectId, string Name, string ObjectNative,
        long? CompanyId, string? VatNative, IReadOnlyList<Member> Members, SqlWriteFeedCursor Cursor)
    {
        internal IReadOnlyList<LegalChoice> Legal { get; init; } = [];
        internal IReadOnlyList<LegalBase> Bases { get; init; } = [];
        internal decimal VatForCreate { get; init; } = 22m;
        internal string? CompanyName { get; init; }
        internal bool CanCreateFirstMain { get; init; }
        internal Basis ForNewObject() => this with { ObjectId = 0, Name = "", ObjectNative = "", Members = [], Legal = [], Bases = [] };
    }
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Basis original;
    private readonly LegalChoice? legal;
    private readonly LegalBase? dsBase;
    private readonly string fileName;
    private readonly string? newObjectName;
    private readonly bool firstMain;
    private bool NewObject => newObjectName is not null;
    private const byte ObjectIdentityTag = 1;
    private const int ObjectIdentityPrefix = 1 + sizeof(long);
    private readonly ExcelImportChoice[] choices;
    private static readonly JsonSerializerOptions FrozenJson = new()
    {
        IgnoreReadOnlyProperties = true,
        Converters = { new ExactStringConverter() }
    };

    // JSON's replacement of invalid UTF-16 would otherwise describe a different
    // request than the preview. Reject it instead of silently normalizing.
    private sealed class ExactStringConverter : JsonConverter<string>
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, true);
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString();
        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            _ = StrictUtf8.GetByteCount(value);
            writer.WriteStringValue(value);
        }
        public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
        {
            _ = StrictUtf8.GetByteCount(value);
            writer.WritePropertyName(value);
        }
        public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString()!;
    }

    internal static (ExcelImportChoice[] Choices, byte[] Payload) Freeze(IReadOnlyList<ExcelImportChoice> choices)
    {
        var copy = choices.Select(c => c with { Block = CopyBlock(c.Block) }).ToArray();
        return (copy, JsonSerializer.SerializeToUtf8Bytes(copy, FrozenJson));
    }

    private static ExcelImportBlock CopyBlock(ExcelImportBlock source)
    {
        var copy = new ExcelImportBlock
        {
            Sheet = source.Sheet, Form = source.Form, HasWork = source.HasWork,
            DeclaredMaterial = source.DeclaredMaterial, DeclaredTotal = source.DeclaredTotal,
            Transport = source.Transport, Smr = source.Smr, Pnr = source.Pnr, VatRate = source.VatRate,
            FirstRow = source.FirstRow, LastRow = source.LastRow
        };
        foreach (var section in source.Sections)
        {
            var next = new ExcelImportSection
            {
                Name = section.Name, Parent = section.Parent, Heading = section.Heading,
                SourceNumber = section.SourceNumber, Smr = section.Smr
            };
            foreach (var row in section.Positions)
            {
                var root = CopyPosition(row);
                foreach (var child in row.Children) root.Children.Add(CopyPosition(child));
                next.Positions.Add(root);
            }
            copy.Sections.Add(next);
        }
        return copy;
    }

    private static ExcelImportPosition CopyPosition(ExcelImportPosition source)
    {
        var row = new ExcelImportPosition
        {
            Number = source.Number, Name = source.Name, Unit = source.Unit,
            Quantity = source.Quantity, Price = source.Price, PurchasePrice = source.PurchasePrice,
            WorkPrice = source.WorkPrice, Note = source.Note, SourceRow = source.SourceRow
        };
        foreach (var (key, value) in source.Extra) row.Extra.Add(key, value);
        return row;
    }

    internal SqlExcelCreateCommand(string nonce, Basis original, string fileName,
        IReadOnlyList<ExcelImportChoice> choices, Guid operation, Guid owner,
        string? newObjectName = null, string? workbookFingerprint = null)
    {
        this.newObjectName = newObjectName?.Trim();
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            (NewObject ? original.ObjectId != 0 || !Matches(original, original.ForNewObject()) ||
                original.Name.Length != 0 || original.Legal.Count != 0 || original.Bases.Count != 0 ||
                workbookFingerprint is not { Length: 64 } || !workbookFingerprint.All(Uri.IsHexDigit)
                : original.ObjectId <= 0) ||
            original.Cursor.IsPartial || choices.Count < 1 ||
            (long)original.Members.Count + choices.Count > 10_000 ||
            choices.Sum(c => (long)c.Block.PositionCount) > SqlWriteGeneratedIds.MaxCount ||
            choices.Sum(c => (long)c.Block.Sections.Count) > 10_000)
            throw new SqlWriteDependencyException("Требуется обычная смета КП в существующем объекте.");
        firstMain = NewObject && original.CanCreateFirstMain && !string.IsNullOrWhiteSpace(original.CompanyName) &&
            IsFirstMain(choices, original.CompanyId);
        if (!firstMain) RequireCreateShape(choices, SelectLegal(original, choices, out _));
        SqlServerExcelImport.ValidateInput(NewObject ? null : original.ObjectId, this.newObjectName ?? "", fileName, choices, default, firstMain);
        if (this.newObjectName is { } objectName) _ = new UTF8Encoding(false, true).GetByteCount(objectName);
        FixtureNonce = nonce;
        this.original = original with { Members = Array.AsReadOnly(original.Members.ToArray()) };
        this.fileName = Path.GetFileName(fileName);
        // Detach the preview graph before enqueuing. Both fingerprint and DML
        // consume the same frozen values, not the live preview controls.
        (this.choices, var payload) = Freeze(choices);
        SqlServerExcelImport.ValidateInput(NewObject ? null : original.ObjectId, this.newObjectName ?? "", this.fileName, this.choices, default, firstMain);
        legal = SelectLegal(original, this.choices, out dsBase);
        if (firstMain)
        {
            if (!IsFirstMain(this.choices, original.CompanyId))
                throw new SqlWriteDependencyException("Изменился состав нового договорного пакета Excel.");
            _ = FirstMainDraft(1, this.newObjectName!, this.choices[0]);
        }
        else RequireCreateShape(this.choices, legal);
        // Staged metadata and amounts are independent across sheets. Do not
        // widen owned admission until cross-sheet external act/shipment links
        // can also be excluded after the journal without broad table locks.
        if (this.choices.Length > 1 && this.choices.Any(c => c.M2Mode.Length != 0))
            throw new SqlWriteDependencyException("В S-01 выберите одну смету для импорта со свёрткой м².");
        var target = new SqlWriteTarget(SqlWriteEntity.Object, NewObject ? 1 : original.ObjectId,
            NewObject ? "excel_create_object_operation" : "excel_create_operation");
        var dependencies = new List<SqlWriteExpectation>
        {
            new(new(SqlWriteEntity.Object, target.Id, "excel_create_original"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(new { original.ObjectNative, original.CompanyId,
                    original.VatNative, Members = original.Members.Select(m => new {m.Id, m.Order,
                        File = NativeText(m.File), Sheet = NativeText(m.Sheet)}).ToArray() }))),
             new(new(SqlWriteEntity.Object, target.Id, "excel_create_payload"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(new { File = NativeText(this.fileName),
                    Sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)) })))
        };
        if (NewObject)
            dependencies.Add(new(new(SqlWriteEntity.Object, target.Id, "excel_create_new_object"),
                SqlWriteValue.From(SqlActSignatureCommand.Digest(new { Name = NativeText(this.newObjectName),
                    Workbook = workbookFingerprint!.ToUpperInvariant(), original.VatForCreate }))));
        if (firstMain)
            dependencies.Add(new(new(SqlWriteEntity.Object, target.Id, "excel_create_first_main"),
                SqlWriteValue.From(NativeText(original.CompanyName))));
        if (legal is not null)
            dependencies.Add(new(new(SqlWriteEntity.Agreement, legal.Target.Id, "excel_create_legal"),
                SqlWriteValue.From(legal.Native)));
        if (dsBase is not null)
            dependencies.Add(new(new(SqlWriteEntity.Contract, dsBase.Document.Id, "excel_create_ds_base"),
                SqlWriteValue.From(dsBase.Native)));
        Intent = new(operation, owner, FixtureKind,
            [new(target, SqlWriteValue.From(null), SqlWriteValue.From(operation.ToString("N")))],
            dependencies, protocolEpoch: original.Cursor.ProtocolEpoch);
    }

    private static string? NativeText(string? value) => value is null ? null :
        string.Concat(value.Select(c => ((ushort)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));

    private void RequireExact(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Expected exact Excel create intent.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        if (NewObject)
            return new([new(new(SqlWriteEntity.Object, 1, SqlWriteScopeRole.Structure, "object_creation"), SqlWriteLockMode.Exclusive)]);
        var requests = new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive)
        };
        if (legal is not null)
        {
            requests.Add(new(new(SqlWriteEntity.Agreement, legal.Target.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Shared));
            requests.Add(new(new(SqlWriteEntity.Agreement, legal.Target.Id, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
        }
        if (dsBase is not null)
        {
            requests.Add(new(new(SqlWriteEntity.Contract, dsBase.Document.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Shared));
            requests.Add(new(new(SqlWriteEntity.Contract, dsBase.Document.Id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared));
            requests.Add(new(new(SqlWriteEntity.Contract, dsBase.Document.Id, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
        }
        return new(requests);
    }

    internal static Task<Basis> CaptureAsync(string connection, string nonce, long? objectId, SqlWriteFeedCursor displayed) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, token) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, displayed);
            if (cursor.IsPartial || !SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, token).Contains(FixtureKind) ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token))
                throw new SqlWriteDependencyException("Создание сметы Excel не допущено в этой тестовой сессии.");
            var basis = Read(conn, tx, objectId ?? 0, cursor, locked: false, token);
            if (basis.CompanyId is > 0 && !string.IsNullOrWhiteSpace(basis.CompanyName) &&
                NewMainAvailable(conn, tx, token))
                basis = basis with { CanCreateFirstMain = true };
            if (objectId is not long id || !ReviewedLegalShape(conn, tx, token)) return basis;
            var legal = ReadLegal(conn, tx, id, null, locked: false, token);
            return basis with { Legal = legal, Bases = CaptureDsBases(conn, tx, id, legal, token) };
        }, default);

    private static Basis Read(SqlConnection conn, SqlTransaction tx, long id, SqlWriteFeedCursor cursor,
        bool locked, CancellationToken token)
    {
        var hint = locked ? " WITH (HOLDLOCK) " : " ";
        var header = id == 0 ? "SELECT N'',CONVERT(varbinary(max),N''),CONVERT(varbinary(max),NULL);" :
            "SELECT name,CONVERT(varbinary(max),CONVERT(nvarchar(max),name)), " +
            "CONVERT(varbinary(max),CONVERT(nvarchar(max),form)) FROM dbo.objects" + hint + "WHERE id=@id AND archived=0;";
        var membership = id == 0 ? "SELECT TOP(0) id,[order],source_file,source_sheet FROM dbo.contracts;" :
            "SELECT TOP(10001) id,[order],source_file,source_sheet FROM dbo.contracts" + hint + "WHERE object_id=@id ORDER BY id;";
        using var cmd = new SqlCommand(header + "SELECT TOP(1) id,CONVERT(varbinary(32),vat_rate),vat_rate,name FROM dbo.companies" +
            hint + "ORDER BY [order],id;" + membership, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read()) throw new OwnerUnavailableException();
        if (reader.IsDBNull(0) || reader.IsDBNull(1))
            throw new InvalidDataException("Нет точного имени объекта Excel.");
        var name = reader.GetString(0);
        string? Bytes(int i) => reader.IsDBNull(i) ? null : Convert.ToHexString((byte[])reader.GetValue(i));
        var objectNative = id == 0 ? "" : Bytes(1) + "/" + Bytes(2);
        if (reader.Read() || !reader.NextResult()) throw new InvalidDataException("Неоднозначный объект Excel.");
        long? company = null;
        string? vat = null;
        string? companyName = null;
        var effectiveVat = 22m;
        if (reader.Read())
        {
            company = SqlInteger.ReadInt64(reader, 0);
            vat = Bytes(1);
            if (!reader.IsDBNull(3) && reader.GetChars(3, 0, null, 0, 0) <= 255) companyName = reader.GetString(3);
            if (!reader.IsDBNull(2)) effectiveVat = Convert.ToDecimal(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
        }
        if (!reader.NextResult()) throw new InvalidDataException("Нет состава объекта Excel.");
        var members = new List<Member>();
        while (reader.Read())
            members.Add(new(SqlInteger.ReadInt64(reader,0), reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader,1),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        if (members.Count > 10000 || reader.NextResult())
            throw new SqlWriteDependencyException("Нужен полный состав документов одного объекта Excel.");
        return new(id, name, objectNative, company, vat, members.AsReadOnly(), cursor) { VatForCreate = effectiveVat, CompanyName = companyName };
    }

    internal static bool Matches(Basis expected, Basis current, IReadOnlySet<long>? generated = null) =>
        expected.ObjectId == current.ObjectId && expected.ObjectNative == current.ObjectNative &&
        expected.CompanyId == current.CompanyId && expected.VatNative == current.VatNative &&
        expected.VatForCreate == current.VatForCreate &&
        expected.Members.SequenceEqual(generated is null ? current.Members : current.Members.Where(m => !generated.Contains(m.Id)));

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        var current = Read(conn, tx, original.ObjectId, original.Cursor, locked: true, default);
        if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default) || !Matches(original, current) ||
            firstMain && (!NewMainAvailable(conn, tx, default) || current.CompanyName != original.CompanyName))
            throw new SqlWriteDependencyException("Объект, его документы или компания изменились после предпросмотра.");
        if (NewObject) SqlServerExcelImport.RequireOwnedObjectForeignKeys(conn, tx);
    }

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Excel creation requires protected post-journal verification.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        long[]? legalMembers = null;
        if (legal is not null)
        {
            if (!ReviewedLegalShape(conn, tx, default, ds: dsBase is not null) ||
                !LegalCurrent(conn, tx, locked: true, default) || !DsBaseCurrent(conn, tx, null))
                throw new SqlWriteDependencyException("Реквизиты, организация или основание изменились после предпросмотра Excel.");
            legalMembers = ReadLegalMembers(conn, tx);
        }
        var applied = SqlServerExcelImport.ApplyInTransaction(conn, tx, NewObject ? null : original.ObjectId,
            newObjectName ?? "", fileName, choices, default,
            protectedNewObjectCompany: NewObject ? new(original.CompanyId, original.VatForCreate, firstMain) : null);
        var change = intent.Changes.Single();
        if (firstMain != (applied.NewAgreement is not null))
            throw new SqlWriteDependencyException("Не подтверждён состав нового договора Excel.");
        var generated = firstMain ? EncodeNewObjectIds(intent, FixtureNonce, applied.ObjectId,
                [applied.NewAgreement!.Id, .. applied.ContractIds], withAgreement: true)
            : NewObject ? EncodeNewObjectIds(intent, FixtureNonce, applied.ObjectId, applied.ContractIds)
            : SqlWriteGeneratedIds.Encode(intent, FixtureNonce, applied.ContractIds);
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
            { GeneratedIdentity = generated };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        SqlServerExcelPositionBatch.Verify(conn, tx, default, completeContracts: true);
        SqlServerExcelImport.VerifyApplied(conn, tx, applied, default);
        if (legal is not null && (!LegalCurrent(conn, tx, locked: true, default) ||
                !DsBaseCurrent(conn, tx, applied.ContractIds.Single()) ||
                !legalMembers!.SequenceEqual(ReadLegalMembers(conn, tx, applied.ContractIds.Single()))))
            throw new SqlWriteDependencyException("Реквизиты или состав юридического договора изменились при импорте Excel.");
        var final = Read(conn, tx, original.ObjectId, original.Cursor, locked: true, default);
        if (!Matches(original, final, NewObject ? null : applied.ContractIds.ToHashSet()) ||
            firstMain && (!NewMainAvailable(conn, tx, default) || final.CompanyName != original.CompanyName) ||
            SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent), generated.Length, default) is not { } stored ||
            !generated.AsSpan().SequenceEqual(stored))
            throw new SqlWriteDependencyException("Изменился исходный состав или квитанция импорта Excel.");
        return receipt;
    }

    internal Task<PublishedResult> ReadConfirmedAsync(string connection, Guid owner, SqlWriteExecutionResult result)
    {
        var ack = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        return SqlFeedSnapshot.RunOwnedSchema32Async<PublishedResult>(connection, FixtureNonce, (conn, tx, token) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, original.Cursor);
            if (cursor.IsPartial) throw new SqlWriteDependencyException("Не подтверждён снимок объекта Excel.");
            var payload = SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent),
                SqlWriteGeneratedIds.PayloadBytes(firstMain ? choices.Length + 1 : choices.Length) + (NewObject ? ObjectIdentityPrefix : 0), token);
            var (objectId, ids) = NewObject
                ? ReadNewObjectIds(Intent, FixtureNonce, payload, ack.GeneratedIdentity, firstMain ? choices.Length + 1 : choices.Length, withAgreement: firstMain)
                : (original.ObjectId, ReadContractIds(Intent, FixtureNonce, payload, ack.GeneratedIdentity, choices.Length));
            if (firstMain)
            {
                var draft = FirstMainDraft(objectId, newObjectName!, choices[0]);
                var (agreement, main) = (ids[0], ids[1]);
                try { SqlEmptyObjectAgreementCreate.VerifyCreated(conn, tx, objectId, agreement, draft, linkedMain: main, documents: ids[1..]); }
                catch (DBConcurrencyException) { return new(objectId, choices.Length, Superseded: true); }
                if (choices.Length == 1 && !ReadDsBases(conn, tx, objectId, main, null, token, lockExactParent: false, requireUnlocked: true).ContainsKey(main))
                    return new(objectId, choices.Length, Superseded: true);
                for (int i = 0; i < choices.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var choice = choices[i].UseFirstImportedMain
                        ? SqlServerExcelImport.BindNewMain(choices[i], main, choices[0].CompanyId) : choices[i];
                    if (!SqlServerExcelImport.MatchesFirstMainHeader(conn, tx, ids[i + 1],
                            objectId, agreement, fileName, choice, original.VatForCreate, i + 1, choices[0]))
                        return new(objectId, choices.Length, Superseded: true);
                }
                return new(objectId, choices.Length, Superseded: false);
            }
            // The protected generated IDs are already confirmed. A later legal
            // rebind/archive may suppress publication, never submit new DML.
            if (legal is not null && !LegalCurrent(conn, tx, locked: false, token))
                return new(objectId, ids.Length, Superseded: true);
            var current = NewObject ? ReadPublicationMembers(conn, tx, objectId, ids, token)
                : legal is null ? ReadPublicationMembers(conn, tx, original.ObjectId, ids, token)
                : ReadLegalPublication(conn, tx, ids, token);
            return new(objectId, ids.Length, Superseded: !HasCurrentProvenance(ids, current, fileName,
                choices.Select(c => c.Block.Sheet).ToArray()));
        }, default);
    }

    private static IReadOnlyList<Member> ReadPublicationMembers(SqlConnection conn, SqlTransaction tx,
        long objectId, IReadOnlyList<long> ids, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        // Only the protected generated IDs can be published. Keep the existing
        // archive key/NULL semantics, without the writer's lookup range lock.
        var archive = SqlServerWorkspace.KpArchiveExistsForContractSql
            .Replace(" WITH (HOLDLOCK)", "", StringComparison.Ordinal);
        using var cmd = new SqlCommand("""
            SELECT c.id,c.source_file,c.source_sheet
            FROM @ids.nodes('/ids/i') AS selected(n)
            JOIN dbo.contracts AS c ON c.id=selected.n.value('(@id)[1]','bigint')
            JOIN dbo.objects AS o ON o.id=c.object_id
            WHERE c.object_id=@object AND o.archived=0 AND c.kind=N'kp'
              AND c.stage_of IS NULL AND ISNULL(c.stage_rest,0)=0
              AND NOT
            """ + " " + archive + " ORDER BY c.id;", conn, tx);
        cmd.Parameters.Add("@ids", SqlDbType.Xml).Value = PublicationIdsXml(ids);
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (reader.FieldCount != 3) throw new InvalidDataException("Нет точного состава опубликованных КП.");
        var members = new List<Member>(ids.Count);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (members.Count >= ids.Count) throw new InvalidDataException("Дублирование КП при подтверждении Excel.");
            members.Add(new(SqlInteger.ReadInt64(reader, 0), null,
                reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }
        if (reader.NextResult()) throw new InvalidDataException("Лишний результат подтверждения Excel.");
        return members;
    }

    internal static string PublicationIdsXml(IReadOnlyList<long> ids)
    {
        if (ids.Count is < 1 or > 10_000 || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Count)
            throw new InvalidDataException("Недопустимый список подтверждённых КП Excel.");
        return new System.Xml.Linq.XElement("ids", ids.Select(id =>
            new System.Xml.Linq.XElement("i", new System.Xml.Linq.XAttribute("id", id))))
            .ToString(System.Xml.Linq.SaveOptions.DisableFormatting);
    }

    internal static bool HasCurrentProvenance(IReadOnlyList<long> ids, IReadOnlyList<Member> members,
        string file, IReadOnlyList<string> sheets)
    {
        if (ids.Count != sheets.Count) throw new InvalidDataException("Не совпадает состав квитанции Excel.");
        var byId = members.ToDictionary(m => m.Id);
        for (var i = 0; i < ids.Count; i++)
            if (!byId.TryGetValue(ids[i], out var m) || m.File != file || m.Sheet != sheets[i]) return false;
        return true;
    }

    // Object and contract identities are from different tables. Equal numeric
    // values across those tables are valid; document IDs stay unique.
    internal static byte[] EncodeNewObjectIds(SqlWriteIntent intent, string nonce, long objectId, IReadOnlyList<long> ids, bool withAgreement = false)
    {
        if (objectId is <= 0 or > int.MaxValue) throw InvalidNewObjectIds();
        if (withAgreement && ids.Count < 2) throw InvalidNewObjectIds();
        var contracts = SqlWriteGeneratedIds.Encode(intent, nonce, ids, independentParent: withAgreement);
        var payload = new byte[ObjectIdentityPrefix + contracts.Length];
        payload[0] = withAgreement ? (byte)2 : ObjectIdentityTag;
        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(1), objectId);
        contracts.CopyTo(payload, ObjectIdentityPrefix);
        return payload;
    }

    internal static (long ObjectId, long[] ContractIds) ReadNewObjectIds(SqlWriteIntent intent, string nonce,
        byte[]? stored, byte[]? ack, int count, bool withAgreement = false)
    {
        if (withAgreement && count < 2 || stored is null || stored.Length != ObjectIdentityPrefix + SqlWriteGeneratedIds.PayloadBytes(count) ||
            stored[0] != (withAgreement ? (byte)2 : ObjectIdentityTag) || (ack is not null && !stored.AsSpan().SequenceEqual(ack)))
            throw InvalidNewObjectIds();
        var objectId = BinaryPrimitives.ReadInt64LittleEndian(stored.AsSpan(1));
        if (objectId is <= 0 or > int.MaxValue) throw InvalidNewObjectIds();
        return (objectId, SqlWriteGeneratedIds.Decode(stored[ObjectIdentityPrefix..], new SqlWriteGeneratedIds.RequestIdentity(intent), nonce, count, independentParent: withAgreement));
    }

    private static InvalidDataException InvalidNewObjectIds() =>
        new("Не подтверждены отдельные ID созданного объекта и документов Excel.");

    internal static long[] ReadContractIds(SqlWriteIntent intent, string nonce, byte[]? stored, byte[]? ack, int count)
    {
        if (stored is null || (ack is not null && !stored.AsSpan().SequenceEqual(ack)))
            throw new InvalidDataException("Нет точных сохранённых ID импорта Excel.");
        return SqlWriteGeneratedIds.Decode(stored, intent, nonce, count);
    }
}

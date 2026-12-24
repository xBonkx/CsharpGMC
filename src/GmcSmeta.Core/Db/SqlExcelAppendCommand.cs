using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Owned schema32 append-only candidate for an independent draft KP.
/// Reuses the existing SQL batch and the executor's transaction and journal.</summary>
internal sealed partial class SqlExcelAppendCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_excel_append";
    private const int MaxRows = 100_000;
    private const int MaxSections = 10_000;
    private const int Sha256Bytes = 32;
    private static readonly System.Text.UTF8Encoding StrictUtf8 = new(false, true);
    internal sealed record Original(SqlSectionIdentity Identity, string Digest, bool RequiresProtectedGraph = false);
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Original original;
    private readonly IReadOnlyList<ExcelImportBlock> blocks;
    private readonly IReadOnlyList<string> keys;
    private readonly string payloadDigest;
    private readonly int sectionCount;
    private readonly SqlWriteScopePlan scope;
    private readonly ScopedExcelQuantityBatchEvidence? quantityEvidence;
    private readonly SqlEstimateIdentityCommand? quantityCommand;

    private SqlExcelAppendCommand(string nonce, Original original, string sourceFile,
        IReadOnlyList<ExcelImportBlock> submitted, Guid operation, Guid owner, SpecStep? step = null,ScopedExcelQuantityBatchEvidence? quantity=null)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || !Eligible(original.Identity))
            throw new SqlWriteDependencyException("Требуется исходный снимок независимого черновика КП.");
        this.sourceFile = sourceFile;
        this.spec = step;
        quantityEvidence=quantity;
        if(step?.QuantityProof!=(quantity is null ? null : QuantityProof(quantity)) ||
            quantity is not null && (quantity.Owner!=original.Identity || quantity.Nonce!=nonce))throw Stale();
        if(quantity is not null)
            quantityCommand=SqlEstimateIdentityCommand.CreateExcelQuantityBatch(quantity,operation,owner,inverse:step!.Removing);
        FixtureNonce = nonce;
        this.original = original;
        if (submitted.Count is < 1 or > MaxSections ||
            submitted.Sum(b => (long)b.PositionCount) > MaxRows ||
            submitted.Sum(b => (long)b.Sections.Count) > MaxSections)
            throw new SqlWriteDependencyException("Импорт превышает предел одного атомарного пакета.");
        _ = SqlServerExcelAppend.ValidateInput(sourceFile, submitted, default);
        // Ordinary preview DTOs are mutable. The specification selector already detached
        // its exact subset; only our private command/history constructors share those rows.
        blocks = Array.AsReadOnly(step is null ? submitted.Select(CopyBlock).ToArray() : submitted.ToArray());
        sectionCount = blocks.Sum(b => b.Sections.Count);
        if(step?.ChildParents is { } multi && (multi.Length<2 || step.ChildParent is not null) ||
            HasExternalChildren && (!AddsExistingRoot || RootTargets.Length!=sectionCount ||
                !SqlServerExcelPositionBatch.ValidExternalParents(ExternalParents!,RootTargets.Select(t=>t.Id).ToArray(),allowGaps:!ChildOnly)))throw Stale();
        keys = SqlServerExcelAppend.ValidateInput(sourceFile, blocks, default);
        payloadDigest = SqlActSignatureCommand.Digest(new { Keys = keys, Blocks = blocks });
        var id = original.Identity.ContractId;
        var target = new SqlWriteTarget(SqlWriteEntity.Contract, id, "excel_append_operation");
        var shifts=ChildShifts??[];
        var shiftedSections=shifts.Length==0 ? Array.Empty<long>() : ChildTargetsWithSpans
            .Where(child=>child.Shifts is {Length:>0}).Select(child=>child.Span!.SectionId).Distinct().ToArray();
        var orders=shifts.Select(shift=>new SqlWriteChange(new(SqlWriteEntity.Position,shift.Id,"order"),
            SqlWriteValue.From(step!.Removing ? shift.After : shift.Before),SqlWriteValue.From(step.Removing ? shift.Before : shift.After)));
        Intent = new(operation, owner, FixtureKind,
            new[]{new SqlWriteChange(target,SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")))}
                .Concat(orders).Concat(quantityCommand?.Intent.Changes.AsEnumerable()??Enumerable.Empty<SqlWriteChange>()),
            original.Identity.Dependencies().Concat([
                new(new(SqlWriteEntity.Contract, id, "excel_append_original"), SqlWriteValue.From(original.Digest)),
                new(new(SqlWriteEntity.Contract, id, "excel_append_payload"), SqlWriteValue.From(payloadDigest))
            ]).Concat(original.RequiresProtectedGraph
                ? [new(new(SqlWriteEntity.Contract, id, "excel_append_protected_graph"), SqlWriteValue.From(true))]
                : Array.Empty<SqlWriteExpectation>()).Concat(step is null ? [] :
                new SqlWriteExpectation[] {new(new(SqlWriteEntity.Contract,id,"excel_spec_history"),
                    SqlWriteValue.From(SqlActSignatureCommand.Digest(step)))}).Concat(quantityCommand?.Intent.Expectations.AsEnumerable()??Enumerable.Empty<SqlWriteExpectation>()),
            protocolEpoch: original.Identity.ProtocolEpoch);
        scope = new(original.Identity.IdentityScopes().Concat([
            new(new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive)
        ]).Concat(step is null ? [] : new SqlWriteScopeRequest[] {
            new(new(SqlWriteEntity.Contract,id,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract,id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
        }).Concat(shiftedSections.SelectMany(section=>new SqlWriteScopeRequest[]{
            new(new(SqlWriteEntity.System,section,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.System,section,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)
        })).Concat(quantityCommand?.PrepareScope(quantityCommand.Intent).Requests.AsEnumerable()??Enumerable.Empty<SqlWriteScopeRequest>()));
    }

    private static bool Eligible(SqlSectionIdentity identity) =>
        identity.Schema32Fixture && !identity.Locked && identity.Kind == "kp" &&
        identity.StageOf is null && identity.BaseContractId is null && identity.AgreementId is null;

    internal static SqlExcelAppendCommand CreateOwnedSchema32(string nonce, Original original,
        string sourceFile, IReadOnlyList<ExcelImportBlock> blocks, Guid operation, Guid owner) =>
        new(nonce, original, sourceFile, blocks, operation, owner);

    private static ExcelImportBlock CopyBlock(ExcelImportBlock source)
    {
        var block = new ExcelImportBlock { Sheet = source.Sheet, FirstRow = source.FirstRow, LastRow = source.LastRow };
        foreach (var section in source.Sections)
        {
            var copy = new ExcelImportSection { Name = section.Name, Parent = section.Parent,
                Heading = section.Heading, SourceNumber = section.SourceNumber };
            foreach (var position in section.Positions)
            {
                var root = CopyPosition(position);
                foreach (var child in position.Children) root.Children.Add(CopyPosition(child));
                copy.Positions.Add(root);
            }
            block.Sections.Add(copy);
        }
        return block;
    }

    private static ExcelImportPosition CopyPosition(ExcelImportPosition source)
    {
        var copy = new ExcelImportPosition
        {
            Number = source.Number, Name = source.Name, Unit = source.Unit,
            Quantity = source.Quantity, Price = source.Price, PurchasePrice = source.PurchasePrice,
            WorkPrice = source.WorkPrice, Note = source.Note, SourceRow = source.SourceRow
        };
        foreach (var pair in source.Extra) copy.Extra.Add(pair.Key, pair.Value);
        return copy;
    }

    internal static Original ReadOriginal(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default)
    {
        var identity = ReadIndependentIdentity(conn, tx, contractId, token, out var protectedGraph);
        return OriginalWithDigest(conn,tx,identity,protectedGraph,token);
    }

    private static Original OriginalWithDigest(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity identity,
        bool protectedGraph,CancellationToken token) =>
        new(identity,ExistingDigest(conn,tx,identity.ContractId,excludeAdded:false,token),protectedGraph);

    private static SqlSectionIdentity ReadIndependentIdentity(SqlConnection conn, SqlTransaction tx, long id,
        CancellationToken token, out bool protectedGraph, bool probe = true, SqlServerExcelExistingUpdate.ComparisonSnapshot? comparison = null,string? nonce = null)
    {
        protectedGraph = false;
        var readOwner=comparison?.Require(conn,tx,nonce,id);
        if (readOwner is not null && !probe) throw Stale();
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, id, token);
        using var cmd = new SqlCommand(IndependentIdentitySql(readOwner is null,probe),conn,tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        try
        {
            using var cancel = SqlReadCancellation.Register(cmd, token);
            using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
            var identity = readOwner ?? SqlSectionIdentity.ReadOwned(reader, id, token);
            protectedGraph=ReadIndependentTail(reader,readOwner is null,probe);
            if (!Eligible(identity))
                throw new SqlWriteDependencyException("Добавление Excel пока доступно только для независимого черновика КП.");
            token.ThrowIfCancellationRequested();
            return identity;
        }
        catch (SqlException ex) when (ex.Number == 51007)
        { throw new SqlWriteDependencyException("КП имеет связанные документы или позиции; этот маршрут S-01 пока не допущен."); }
    }

    // Only the leading SELECT varies. Never omit link/permission guards, including when a
    // prior owner read lets the receipt probe arrive as the FIRST result instead of the next.
    internal static string IndependentIdentitySql(bool includeOwner,bool probe) =>
        (includeOwner ? SqlSectionOrderOriginal.OwnedIdentitySql + "\n" : "") + """
            SET NOCOUNT ON;
            DECLARE @excel_refusal nvarchar(2048)=N'Excel append requires an independent unlinked draft';
            IF EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=@id)
              THROW 51007,@excel_refusal,1;
            IF EXISTS(SELECT 1 FROM dbo.contracts WHERE base_contract_id=@id)
              THROW 51007,@excel_refusal,1;
            IF EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@id)
              THROW 51007,@excel_refusal,1;
            -- Freeze the physical positions once. Independent semi-joins preserve
            -- all original refusal predicates without a correlated OR plan
            -- that repeatedly scans unrelated documents.
            DECLARE @excel_owner_positions TABLE (id BIGINT PRIMARY KEY, stage_src BIGINT NULL);
            INSERT @excel_owner_positions SELECT p.id,p.stage_src
              FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@id;
            IF EXISTS(SELECT 1 FROM @excel_owner_positions WHERE stage_src IS NOT NULL)
              THROW 51007,@excel_refusal,1;
            IF EXISTS(SELECT 1 FROM @excel_owner_positions p JOIN dbo.positions child ON child.stage_src=p.id)
              THROW 51007,@excel_refusal,1;
            IF EXISTS(SELECT 1 FROM @excel_owner_positions p JOIN dbo.positions child ON child.parent_id=p.id
                     JOIN dbo.systems sy ON sy.id=child.system_id WHERE sy.contract_id<>@id)
              THROW 51007,@excel_refusal,1;
            IF EXISTS(SELECT 1 FROM @excel_owner_positions p JOIN dbo.act_lines al ON al.position_id=p.id)
              THROW 51007,@excel_refusal,1;
            IF EXISTS(SELECT 1 FROM @excel_owner_positions p JOIN dbo.procurement pr ON pr.position_id=p.id)
              THROW 51007,@excel_refusal,1;
            IF EXISTS(SELECT 1 FROM @excel_owner_positions p JOIN dbo.movements m ON m.position_id=p.id)
              THROW 51007,@excel_refusal,1;
            IF EXISTS(SELECT 1 FROM @excel_owner_positions p JOIN dbo.shipment_lines sl ON sl.position_id=p.id)
              THROW 51007,@excel_refusal,1;
            """ + (probe ? "\n" + SqlWriteGeneratedIds.FixtureColumnProbeSql : "");

    internal static bool ReadIndependentTail(DbDataReader reader,bool afterOwner,bool probe)
    {
        bool graph=false;
        if (probe)
        {
            if (afterOwner && !reader.NextResult() || reader.FieldCount!=1 || !reader.Read())
                throw new SqlWriteDependencyException("Не подтверждён формат защищённой квитанции добавления Excel.");
            try { graph=SqlWriteGeneratedIds.DecodeFixtureColumnState(reader.GetValue(0)); }
            catch (InvalidDataException)
            { throw new SqlWriteDependencyException("Повреждён формат защищённой квитанции добавления Excel."); }
            if (reader.Read()) throw new SqlWriteDependencyException("Неоднозначный формат защищённой квитанции добавления Excel.");
        }
        if (reader.NextResult()) throw new SqlWriteDependencyException("Лишний результат проверки добавления Excel.");
        return graph;
    }

    private static string ExistingDigest(SqlConnection conn, SqlTransaction tx, long id,
        bool excludeAdded, CancellationToken token, string? retainedSections = null, string? retainedRoots = null,
        ChildOrderShift[]? shifts=null,bool restored=false,IReadOnlyList<ScopedExcelQuantityBatchEvidence.Edit>? quantity=null)
    {
        var exclude = excludeAdded ? " AND NOT EXISTS(SELECT 1 FROM #excel_sections n WHERE n.id=s.id)" :
            retainedSections is not null ? " AND NOT EXISTS(SELECT 1 FROM @skip n WHERE n.id=s.id)" : "";
        var skipped = retainedSections is null ? "" : """
            DECLARE @skip TABLE (id bigint PRIMARY KEY);
            INSERT @skip SELECT id FROM OPENJSON(@retained) WITH (id bigint '$');
            """;
        var skippedRoots = retainedRoots is null ? "" : """
            DECLARE @skipRoots TABLE (id bigint PRIMARY KEY);
            INSERT @skipRoots SELECT id FROM OPENJSON(@retainedRoots) WITH (id bigint '$');
            """;
        using var cmd = new SqlCommand(skipped + "\n" + skippedRoots + "\n" + """
            SELECT c.* FROM dbo.contracts c WHERE c.id=@id;
            SELECT s.* FROM dbo.systems s WHERE s.contract_id=@id
            """ + exclude + " ORDER BY s.id; " + """
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            WHERE s.contract_id=@id
            """ + exclude + (retainedRoots is null ? "" : " AND NOT EXISTS(SELECT 1 FROM @skipRoots n WHERE n.id=p.id)") + " ORDER BY p.id;", conn, tx) { CommandTimeout = 180 };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        if (retainedSections is not null) cmd.Parameters.Add("@retained", SqlDbType.NVarChar, -1).Value=retainedSections;
        if (retainedRoots is not null) cmd.Parameters.Add("@retainedRoots",SqlDbType.NVarChar,-1).Value=retainedRoots;
        // The same witness checks the originals before DML and after the journal.
        // Do not let JSON replacement hide a change to an existing SQL text value.
        return DigestRows(cmd,token,shifts,restored,quantity);
    }

    private static string ImportedDigest(SqlConnection conn, SqlTransaction tx, long id,
        string sectionIds, CancellationToken token,string? existingRoots=null)
    {
        using var cmd = new SqlCommand("""
            SELECT s.* FROM dbo.systems s JOIN OPENJSON(@sections) WITH (id bigint '$') n ON n.id=s.id
            WHERE s.contract_id=@id ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id
            """+" "+(existingRoots is null ? """
            JOIN OPENJSON(@sections) WITH (id bigint '$') n ON n.id=s.id
            WHERE s.contract_id=@id ORDER BY p.id;
            """ : """
            WHERE s.contract_id=@id AND (EXISTS(SELECT 1 FROM OPENJSON(@sections) WITH(id bigint '$') n WHERE n.id=s.id)
              OR EXISTS(SELECT 1 FROM OPENJSON(@roots) WITH(id bigint '$') r WHERE r.id=p.id)) ORDER BY p.id;
            """), conn, tx) { CommandTimeout = 180 };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.Parameters.Add("@sections", SqlDbType.NVarChar, -1).Value = sectionIds;
        if(existingRoots is not null)cmd.Parameters.Add("@roots",SqlDbType.NVarChar,-1).Value=existingRoots;
        return DigestRows(cmd, token);
    }

    // Same streaming row framing as the existing stage-rest digest, without
    // retaining a second full Undo snapshot or workbook-sized JSON string.
    private static string DigestRows(SqlCommand cmd,CancellationToken token,ChildOrderShift[]? shifts=null,bool restored=false,
        IReadOnlyList<ScopedExcelQuantityBatchEvidence.Edit>? quantity=null)
    {
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        return DigestRows(reader,token,shifts,restored,quantity);
    }

    internal static string DigestRows(DbDataReader reader,CancellationToken token,ChildOrderShift[]? shifts=null,bool restored=false,
        IReadOnlyList<ScopedExcelQuantityBatchEvidence.Edit>? quantity=null)
    {
        using var sha = SHA256.Create();
        using var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write);
        var count = 0;
        var pending=shifts?.ToDictionary(shift=>shift.Id);
        var pendingQuantity=quantity?.ToDictionary(edit=>edit.Existing.Id);
        int result=0;
        do
        {
            stream.WriteByte(0x1e);
            var fields = new object[reader.FieldCount];
            // ExistingDigest's third result is the complete position graph.
            // Normalize only the exactly witnessed shifted ranks, never other
            // values or an unproved row; all original field bytes still hash.
            bool orderResult=pending is not null && result==2;
            bool quantityResult=pendingQuantity is not null && result==2;
            int idIndex=orderResult || quantityResult ? reader.GetOrdinal("id") : -1;
            int orderIndex=orderResult ? reader.GetOrdinal("order") : -1;
            int qtyIndex=quantityResult ? reader.GetOrdinal("qty") : -1;
            int extraIndex=quantityResult ? reader.GetOrdinal("extra_json") : -1;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count > MaxRows + MaxSections + 1)
                    throw new SqlWriteDependencyException("Исходный состав КП превышает проверенный предел импорта.");
                reader.GetValues(fields);
                if(orderResult && pending!.Remove(SqlInteger.ReadInt64(reader,idIndex),out var shift))
                {
                    if(fields[orderIndex] is not int order || order!=(restored ? shift.Before : shift.After))throw Stale();
                    fields[orderIndex]=shift.Before;
                }
                if(quantityResult && pendingQuantity!.Remove(SqlInteger.ReadInt64(reader,idIndex),out var edit))
                {
                    if(!(restored ? edit.NativeOriginal.Quantity : edit.NextQuantity).MatchesNative(fields[qtyIndex]) ||
                       !(restored ? edit.NativeOriginal.Extra : edit.NextProvenance).MatchesNative(fields[extraIndex]))throw Stale();
                    fields[qtyIndex]=edit.NativeOriginal.Quantity.Value!;
                    fields[extraIndex]=edit.NativeOriginal.Extra.Value!;
                }
                for (var i = 0; i < fields.Length; i++)
                {
                    if (fields[i] is DBNull) fields[i] = null!;
                    // JSON replaces unpaired surrogates. Reject them rather than let two
                    // distinct SQL UTF-16 values justify the same exact digest.
                    else if (fields[i] is string value)
                    {
                        try { _ = StrictUtf8.GetByteCount(value); }
                        catch (System.Text.EncoderFallbackException)
                        { throw new SqlWriteDependencyException("Точная сверка Excel требует корректных строк UTF-16."); }
                    }
                }
                JsonSerializer.Serialize(stream, fields);
                stream.WriteByte(0x0a);
            }
            result++;
        } while (reader.NextResult());
        if(pending is {Count:>0})throw Stale();
        if(pendingQuantity is {Count:>0})throw Stale();
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (!StringComparer.Ordinal.Equals(intent.RequestFingerprint, Intent.RequestFingerprint))
            throw new ArgumentException("Expected exact Excel append intent.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    SqlWriteReceipt ISqlWriteAdapter.Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Excel append requires the executor's terminal journal proof.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var id = original.Identity.ContractId;
        if (spec is not null) return ApplySpecification(conn,tx,intent);
        if (ReadOriginal(conn, tx, id) != original)
            throw new SqlWriteDependencyException("Исходное КП изменилось; повторите импорт после обновления.");
        SqlServerExcelAppend.ApplyInTransaction(conn, tx, id, blocks, keys, default);
        var addedIds = ReadAddedIds(conn, tx);
        var sectionIds = JsonSerializer.Serialize(addedIds);
        var digest = ImportedDigest(conn, tx, id, sectionIds, default);
        WriteMarker(conn, tx, sectionIds, digest);
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, SqlWriteValue.From(null), SqlWriteValue.From(intent.OperationId.ToString("N")))])
        {
            GeneratedIdentity = original.RequiresProtectedGraph ? EncodeProtectedGraph(addedIds, digest) : null
        };
        // The digest is provisional until the existing source and graph checks
        // pass after the journal INSERT. Check the stored payload too: the
        // protected graph is the authority for later readback and own Undo.
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        SqlServerExcelPositionBatch.Verify(conn, tx, default);
        if (ReadIndependentIdentity(conn, tx, id, default, out _, probe: false) != original.Identity ||
            ExistingDigest(conn, tx, id, excludeAdded: true, default) != original.Digest ||
            ReadMarker(conn, tx, default, readProtectedProof: original.RequiresProtectedGraph) != (sectionIds, digest) ||
            ImportedDigest(conn, tx, id, sectionIds, default) != digest)
            throw new DBConcurrencyException("Добавление Excel изменило исходный документ или квитанцию.");
        return receipt;
    }

    private long[] ReadAddedIds(SqlConnection conn, SqlTransaction tx)
    {
        using var cmd = new SqlCommand("SELECT id FROM #excel_sections WHERE contract_id=@id ORDER BY id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Identity.ContractId;
        using var reader = cmd.ExecuteReader();
        var ids = new List<long>();
        while (reader.Read())
        {
            if (ids.Count >= MaxSections) throw new DBConcurrencyException("Слишком много новых разделов.");
            ids.Add(SqlInteger.ReadInt64(reader, 0));
        }
        if (ids.Count != sectionCount || ids.Any(id => id <= 0) || reader.NextResult())
            throw new DBConcurrencyException("Неполная карта новых разделов Excel.");
        return ids.ToArray();
    }

    private string MarkerPrefix(Guid? operation = null) => (ChangedQuantities>0 ? "ExcelQuantityAppendV2|" : HasExternalChildren ? (ChildOnly ? "ExcelChildAppendV2|" : "ExcelMixedChildAppendV2|") : MixedAppend ? "ExcelMixedAppendV2|" : AddsExistingRoot ? "ExcelRootAppendV2|" : "ExcelAppendV2|") +
        (operation ?? Intent.OperationId).ToString("N") + "|" + payloadDigest + "|";

    private void WriteMarker(SqlConnection conn, SqlTransaction tx, string sectionIds, string digest)
    {
        using var cmd = new SqlCommand("""
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
            VALUES(SYSDATETIME(),@user,N'contract',@id,N'excel_append_operation',@details,@id,@object);
            """, conn, tx);
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value =
            Environment.UserName[..Math.Min(64, Environment.UserName.Length)];
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Identity.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = MarkerPrefix() + digest + "|" + sectionIds;
        if (SqlDmlCount.Execute(cmd) != 1) throw new DBConcurrencyException("Не записана квитанция добавления Excel.");
    }

    private (string Sections, string Digest) ReadMarker(SqlConnection conn, SqlTransaction tx, CancellationToken token,
        bool readProtectedProof, Guid? markerOperation = null)
    {
        using var cmd = new SqlCommand("""
            SELECT TOP(2) details
            """ + (original.RequiresProtectedGraph ? ",entity,action" : "") + """
             FROM dbo.change_log
            WHERE entity=N'contract' AND action=N'excel_append_operation'
              AND entity_id=@id AND contract_id=@id AND object_id=@object
              AND LEFT(details,LEN(@prefix)) COLLATE Latin1_General_100_BIN2=@prefix
            ORDER BY id;
            SELECT details,entity_id,object_id,entity,action FROM dbo.change_log
            WHERE contract_id=@id AND entity=N'contract' AND action=N'excel_append';
            """ + (readProtectedProof ? "\n" + SqlWriteGeneratedIds.ReadPayloadSql : ""), conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Identity.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
        cmd.Parameters.Add("@prefix", SqlDbType.NVarChar, 128).Value = MarkerPrefix(markerOperation);
        if (readProtectedProof)
            SqlWriteGeneratedIds.BindPayloadRead(cmd, Intent, ProtectedGraphBytes);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read() || reader.IsDBNull(0))
            throw new SqlWriteDependencyException("Нет квитанции добавления Excel.");
        var markerCount=AddsExistingRoot ? SectionRows : sectionCount;
        if (reader.GetChars(0, 0, null, 0, 0) > (long)markerCount * 22 + 256)
            throw new SqlWriteDependencyException("Слишком большая квитанция добавления Excel.");
        var details = reader.GetString(0);
        if (original.RequiresProtectedGraph &&
            (reader.GetString(1) != "contract" || reader.GetString(2) != "excel_append_operation"))
            throw new SqlWriteDependencyException("Изменён тип квитанции добавления Excel.");
        if (reader.Read() || !reader.NextResult() || !details.StartsWith(MarkerPrefix(markerOperation), StringComparison.Ordinal))
            throw new SqlWriteDependencyException("Неоднозначная квитанция добавления Excel.");
        var tail = details[MarkerPrefix(markerOperation).Length..];
        var separator = tail.IndexOf('|');
        if (separator != 64 || tail[..separator].Any(c => !Uri.IsHexDigit(c)))
            throw new SqlWriteDependencyException("Неверная контрольная сумма добавления Excel.");
        var sections = tail[(separator + 1)..];
        long[]? ids;
        try { ids = JsonSerializer.Deserialize<long[]>(sections); }
        catch (JsonException) { throw new SqlWriteDependencyException("Некорректная карта новых разделов Excel."); }
        if (ids is null || ids.Length != markerCount || ids.Length > SqlWriteGeneratedIds.MaxCount ||
            ids.Any(id => id <= 0) || !ids.SequenceEqual(ids.Distinct().OrderBy(id => id)))
            throw new SqlWriteDependencyException("Неполная карта новых разделов Excel.");
        // The operation marker and the ordinary duplicate-import audit keys
        // must agree after triggers and on later authoritative readback. Keep
        // only submitted keys, not the document's entire import history.
        var expected = keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var maxLength = expected.Max(key => key.Length);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.IsDBNull(0) || reader.GetChars(0, 0, null, 0, 0) > maxLength) continue;
            var detail = reader.GetString(0);
            if (!expected.TryGetValue(detail, out var key)) continue;
            if (!string.Equals(detail, key, StringComparison.Ordinal) || !seen.Add(key) ||
                reader.IsDBNull(1) || SqlInteger.ReadInt64(reader, 1) != original.Identity.ContractId ||
                reader.IsDBNull(2) || SqlInteger.ReadInt64(reader, 2) != original.Identity.ObjectId ||
                reader.IsDBNull(3) || reader.GetString(3) != "contract" ||
                reader.IsDBNull(4) || reader.GetString(4) != "excel_append")
                throw new SqlWriteDependencyException("Изменена или задвоена история добавления Excel.");
        }
        if (seen.Count != expected.Count)
            throw new SqlWriteDependencyException("Неполная история добавления Excel.");
        var digest = tail[..separator];
        if (readProtectedProof)
        {
            try
            {
                if (!reader.NextResult()) throw new InvalidDataException("Missing protected Excel append proof.");
                VerifyProtectedGraph(SqlWriteGeneratedIds.DecodePayloadRow(reader, ProtectedGraphBytes), ids, digest);
            }
            catch (InvalidDataException)
            { throw new SqlWriteDependencyException("Не подтверждён исходный состав добавления Excel."); }
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected Excel append receipt results.");
        return (sections, digest);
    }

    private int ProtectedGraphBytes => SqlWriteGeneratedIds.PayloadBytes(sectionCount) + Sha256Bytes;

    internal byte[] EncodeProtectedGraph(long[] ids, string digest)
    {
        if (ids.Length != sectionCount || digest.Length != 2 * Sha256Bytes)
            throw new InvalidDataException("Invalid protected Excel append graph shape.");
        var payload = SqlWriteGeneratedIds.Encode(Intent, FixtureNonce, ids);
        Array.Resize(ref payload, ProtectedGraphBytes);
        Convert.FromHexString(digest).CopyTo(payload, payload.Length - Sha256Bytes);
        return payload;
    }

    internal void VerifyProtectedGraph(byte[]? payload, long[] ids, string digest)
    {
        if (payload?.Length != ProtectedGraphBytes)
            throw new InvalidDataException("Missing or malformed protected Excel append graph.");
        var savedIds = SqlWriteGeneratedIds.Decode(payload[..^Sha256Bytes], Intent, FixtureNonce, sectionCount);
        if (!ids.AsSpan().SequenceEqual(savedIds) ||
            !string.Equals(digest, Convert.ToHexString(payload.AsSpan()[^Sha256Bytes..]), StringComparison.Ordinal))
            throw new InvalidDataException("Excel append marker differs from the original protected graph.");
    }

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        if (spec is not null) throw Stale(); // use owner-aware protected artifact readback
        var marker = ReadMarker(conn, tx, token, readProtectedProof: original.RequiresProtectedGraph);
        if (ImportedDigest(conn, tx, original.Identity.ContractId, marker.Sections, token) != marker.Digest)
            throw new SqlWriteDependencyException("Записанные разделы Excel уже изменились.");
        return new Dictionary<SqlWriteTarget, SqlWriteValue>
        {
            [Intent.Changes.Single().Target] = SqlWriteValue.From(Intent.OperationId.ToString("N"))
        };
    }
}

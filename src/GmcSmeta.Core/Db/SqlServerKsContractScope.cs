using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// All annexes/DS of one legal agreement. Python contract_no() resolves a DS
/// through base_contract_id, or through the only main contract of the object.
/// Keeps data strictly within the selected object's SQL Server documents.
/// </summary>
public static class SqlServerKsContractScope
{
    public sealed record Document(long Id, long ObjectId, string Kind,
        string Number, string Name, long? BaseContractId, string Form,
        decimal VatRate, string SitePart, string SmrMode = "")
    {
        public string Label => Kind == "dop"
            ? ("ДС " + (string.IsNullOrWhiteSpace(Number) ? Name : "№ " + Number +
                (string.IsNullOrWhiteSpace(Name) ? "" : " · " + Name)))
            : (string.IsNullOrWhiteSpace(Name) ? "Договор № " + Number : Name);
    }

    internal sealed record GroupStorage(string? Ledger,string? Order,string? Initial)
    {
        internal string? Opening { get; init; }
        internal string? OptionalDeductions { get; init; }
    }

    public sealed record Scope(long SelectedDocumentId, string AgreementNumber,
        IReadOnlyList<Document> Documents, IReadOnlyList<SqlServerActs.ActInfo> Acts,
        Ks3OpeningBalance? Opening = null)
    {
        public string? Revision { get; init; }
        public long? LegalAgreementId { get; init; }
        public KsExplicitGroups ExplicitGroups { get; init; } = KsExplicitGroups.Empty;
        public Ks3InitialCosts? InitialCosts { get; init; }
        public IReadOnlySet<long> OptionalDeductionsActIds { get; init; } = new HashSet<long>();
        internal GroupStorage? Storage { get; init; }
    }

    // Group mutations depend on the displayed legal scope, not every estimate
    // in the database. Compare the original scope (including ledger and order)
    // to the current transaction's scope before allowing a stale global revision.
    public static bool MatchesGroupWrite(Scope original, Scope current) =>
        original.SelectedDocumentId == current.SelectedDocumentId &&
        original.LegalAgreementId == current.LegalAgreementId &&
        original.AgreementNumber == current.AgreementNumber &&
        (original.Storage is null || current.Storage is null || original.Storage==current.Storage) &&
        original.Documents.SequenceEqual(current.Documents) &&
        original.Acts.SequenceEqual(current.Acts) &&
        original.OptionalDeductionsActIds.SetEquals(current.OptionalDeductionsActIds) &&
        System.Text.Json.JsonSerializer.Serialize(original.ExplicitGroups) ==
            System.Text.Json.JsonSerializer.Serialize(current.ExplicitGroups) &&
        System.Text.Json.JsonSerializer.Serialize(original.Opening) ==
            System.Text.Json.JsonSerializer.Serialize(current.Opening) &&
        System.Text.Json.JsonSerializer.Serialize(original.InitialCosts) ==
            System.Text.Json.JsonSerializer.Serialize(current.InitialCosts);

    public static string EffectiveNumber(Document doc, IReadOnlyList<Document> documents) =>
        EffectiveNumber(doc,
            id => documents.FirstOrDefault(x => x.Id == id && x.ObjectId == doc.ObjectId),
            () => SingleMainNumber(documents.Where(x => x.ObjectId == doc.ObjectId)));

    // A blank number is valid. Null alone means no unambiguous main number.
    private static string? SingleMainNumber(IEnumerable<Document> documents)
    {
        var mains = documents.Where(x => x.Kind == "main")
            .Select(x => x.Number.Trim()).Distinct(StringComparer.Ordinal).Take(2).ToArray();
        return mains.Length == 1 ? mains[0] : null;
    }

    private static string EffectiveNumber(Document doc, Func<long, Document?> findBase,
        Func<string?> findSingleMain)
    {
        if (doc.Kind != "dop") return doc.Number.Trim();
        if (doc.BaseContractId is long id && findBase(id) is { } main)
            return main.Number.Trim();
        return findSingleMain() ?? doc.Number.Trim();
    }

    public static IReadOnlyList<Document> ResolveDocuments(long currentDocumentId,
        IReadOnlyList<Document> all)
    {
        var selected = all.FirstOrDefault(x => x.Id == currentDocumentId)
            ?? throw new InvalidOperationException("Исходный договор не найден.");
        // Resolve all annexes against the same object-local index. Preserve
        // FirstOrDefault behavior for repeated IDs and the original fallback
        // to a single distinct main number, including a blank number.
        var local = all.Where(d => d.ObjectId == selected.ObjectId).ToArray();
        var byId = new Dictionary<long, Document>(local.Length);
        foreach (var doc in local)
            byId.TryAdd(doc.Id, doc);
        var singleMain = SingleMainNumber(local);
        Func<long, Document?> findBase = id => byId.GetValueOrDefault(id);
        Func<string?> findSingleMain = () => singleMain;
        var number = EffectiveNumber(selected, findBase, findSingleMain);
        if (number.Length == 0 && selected.Kind is not ("main" or "dop"))
            return new[] { selected };
        // Python groups by effective number within the object, including a blank number.
        return local.Where(d => (d.Kind == "main" || d.Kind == "dop") &&
                EffectiveNumber(d, findBase, findSingleMain) == number)
            .OrderBy(d => d.Id).ToList();
    }

    public static Scope Read(string connectionString, long selectedDocumentId, CancellationToken token = default) =>
        ReadConsistent(connectionString, selectedDocumentId, requireOverview: false, token: token);

    // Overview totals cover all documents/acts, unlike an individual KS-3.
    public static Scope ReadOverview(string connectionString, long selectedDocumentId, CancellationToken token = default) =>
        ReadConsistent(connectionString, selectedDocumentId, requireOverview: true, token: token);

    private static Scope ReadConsistent(string connectionString, long selectedDocumentId, bool requireOverview, CancellationToken token)
    {
        using var conn = SqlReadCancellation.Open(connectionString, token);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
            var result = Read(conn, selectedDocumentId, token: token);
            var ownership = requireOverview ? ReadLegalOwnership(conn, result, token) : null;
            if (!string.IsNullOrWhiteSpace(before) && before == SqlWriteClientAdmission.ReadLegacyRevision(conn, token))
            {
                if (ownership is not null)
                    KsLegalScopePolicy.RequireOverview(result, ownership);
                return result with { Revision = before };
            }
        }
        throw new InvalidOperationException("Данные договора изменились во время чтения КС. Повторите обновление.");
    }

    internal static Scope Read(SqlConnection conn, long selectedDocumentId,int? rehearsalSchema=null, CancellationToken token = default, SqlTransaction? transaction = null,
        bool requireOverview=false,bool membershipOnly=false,SqlKsReadModel? readModel=null)
    {
        token.ThrowIfCancellationRequested();
        if(readModel?.FindLegal(conn,transaction,selectedDocumentId,rehearsalSchema,requireOverview,membershipOnly,token) is { } existing)
            return existing;
        var documents = new List<Document>();
        using (var command = new SqlCommand(
            "SELECT id,object_id,kind,number,name,base_contract_id,form,vat_rate,ks_site_part,smr_mode " +
            "FROM dbo.contracts WHERE object_id=(SELECT object_id FROM dbo.contracts WHERE id=@id) " +
            "AND kind IN (N'main',N'dop')", conn, transaction))
        {
            command.Parameters.Add("@id", SqlDbType.BigInt).Value = selectedDocumentId;
            using var cancellation = SqlReadCancellation.Register(command, token);
            using var r = SqlReadCancellation.ExecuteReader(command, token);
            string S(int i) => r.IsDBNull(i) ? "" :
                Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                documents.Add(new Document(
                    SqlInteger.ReadInt64(r, 0),
                    SqlInteger.ReadInt64(r, 1),
                    S(2), S(3), S(4),
                    r.IsDBNull(5) ? null : SqlInteger.ReadInt64(r, 5),
                    S(6),
                    r.IsDBNull(7) ? 0m : Money.FromDouble(Convert.ToDouble(r.GetValue(7), CultureInfo.InvariantCulture)),
                    S(8), S(9)));
            }
        }

        var scopeDocs = ResolveDocuments(selectedDocumentId, documents);
        var sourceDoc = documents.Single(d => d.Id == selectedDocumentId);
        var objectId = sourceDoc.ObjectId;
        var labels = scopeDocs.ToDictionary(d => d.Id, d => d.Label);
        var ids=scopeDocs.Select(d=>d.Id).ToArray();
        // Membership validation needs native IDs, numbers and dates, not the
        // financial projection of every line in every act. Never use these
        // lightweight records for calculations or report/export.
        var acts=membershipOnly ? ReadMembership(conn,transaction,ids,token) :
            readModel?.ReadActs(conn,transaction,selectedDocumentId,rehearsalSchema,ids,token) ??
            SqlServerActs.ActsOfDocuments(conn,ids,rehearsalSchema,token,transaction);
        for (var i = 0; i < acts.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var act = acts[i];
            acts[i] = act with { SourceName = labels[act.ContractId] };
        }
        acts.Sort((left, right) =>
        {
            int d = left.Date.CompareTo(right.Date);
            return d != 0 ? d : left.Id.CompareTo(right.Id);
        });
        var agreementNumber = EffectiveNumber(sourceDoc, documents);
        Ks3OpeningBalance? opening = null;
        // The importer stores a gross opening amount, keyed by object and base contract.
        // Read only: no SQL write or migration, and never include another object's marker.
        var openingJson=SqlServerKsExplicitGroups.ReadMeta(conn,transaction,
            OpeningKey(objectId,agreementNumber),token);
        if (!string.IsNullOrWhiteSpace(openingJson))
            opening = Ks3OpeningBalance.Parse(openingJson);
        var scope = new Scope(selectedDocumentId, agreementNumber, scopeDocs, acts, opening);
        var legalId = SqlServerKsExplicitGroups.AgreementId(conn, transaction, selectedDocumentId, token);
        if (legalId is not long id)
        {
            if(requireOverview) throw new SqlWriteDependencyException("Нет действующего юридического договора КС.");
            return Finish(scope);
        }
        var r4=scopeDocs.Any(d => d.Form.Trim().Equals("r4", StringComparison.OrdinalIgnoreCase));
        var optionalRaw=r4 ? SqlServerKsExplicitGroups.ReadMeta(conn,transaction,
            SqlServerKsExplicitGroups.OptionalDeductionsKey(id),token) : null;
        var storage=ReadGroupStorage(conn,transaction,id,token) with
        { Opening=openingJson, OptionalDeductions=optionalRaw };
        var initialCosts=SqlServerKsInitialCosts.Parse(storage.Initial);
        scope = scope with { LegalAgreementId = id, InitialCosts = initialCosts,Storage=storage,
            OptionalDeductionsActIds = r4 ? SqlServerKsExplicitGroups.ParseOptionalDeductions(optionalRaw)
                : new HashSet<long>() };
        var groups=SqlServerKsExplicitGroups.ParseLedger(storage.Ledger);
        var storedOrder=SqlServerKsExplicitGroups.ParseOrder(storage.Order);
        if (!requireOverview && groups.Groups is { Length: 0 } && groups.Version == 1 && initialCosts is null && storedOrder.Count == 0) return Finish(scope);
        var ownership = ReadLegalOwnership(conn, scope, token, transaction)
            ?? throw new InvalidOperationException("Нет юридической привязки КС-3.");
        KsLegalScopePolicy.RequireOverview(scope, ownership);
        var resolved = groups.Groups is { Length: 0 } && groups.Version == 1 ? scope : groups.Apply(scope);
        return Finish(storedOrder.Count == 0 ? resolved : resolved with
        {
            Acts = KsWorkspaceProjection.ApplyStoredOrder(resolved.Acts, storedOrder)
        });

        Scope Finish(Scope value)
        {
            // A membership-only Scope cannot seed the prepared financial
            // model. Frozen actual rows retain the exact order and operands.
            if(!membershipOnly) value=value with {Acts=KsWorkspaceProjection.FreezeActRows(value.Acts)};
            return readModel?.RememberLegal(value,requireOverview,membershipOnly) ?? value;
        }
    }

    private static List<SqlServerActs.ActInfo> ReadMembership(SqlConnection conn,SqlTransaction? tx,
        long[] ids,CancellationToken token)
    {
        var acts=new List<SqlServerActs.ActInfo>();
        foreach(var batch in ids.Chunk(SqlServerActs.ActDocumentBatchSize))
        {
            using var cmd=new SqlCommand { Connection=conn,Transaction=tx };
            var names=batch.Select((id,i)=>
            {
                var name="@doc"+i;
                cmd.Parameters.Add(name,SqlDbType.BigInt).Value=id;
                return name;
            }).ToArray();
            cmd.CommandText="SELECT id,number,[date],period_from,period_to,signed,contract_id FROM dbo.acts "+
                "WHERE contract_id IN ("+string.Join(",",names)+") ORDER BY [date],id";
            using var registration=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if(reader.IsDBNull(1) || reader.IsDBNull(2) || reader.IsDBNull(5))
                    throw new SqlWriteDependencyException("Неполные реквизиты участника КС-3.");
                acts.Add(new(SqlInteger.ReadInt64(reader,0),reader.GetString(1),reader.GetDateTime(2),
                    reader.IsDBNull(3)?null:reader.GetDateTime(3),reader.IsDBNull(4)?null:reader.GetDateTime(4),
                    SqlFlag.Read(reader,5),0,0m,SqlInteger.ReadInt64(reader,6)));
            }
        }
        return acts;
    }

    // One query for the three exact persisted originals used by both the
    // normal legal overview and the scoped writer; no second JSON readback.
    internal static string OpeningKey(long objectId,string agreementNumber) => $"ks3_opening:{objectId}:{agreementNumber}";

    internal static GroupStorage ReadGroupStorage(SqlConnection conn,SqlTransaction? tx,long id,CancellationToken token)
    {
        var keys=new[]{SqlServerKsExplicitGroups.Key(id),SqlServerKsExplicitGroups.OrderKey(id),SqlServerKsInitialCosts.Key(id)};
        using var cmd=new SqlCommand("SELECT [key],[value] FROM dbo.meta WHERE [key] IN (@ledger,@order,@initial)",conn,tx);
        cmd.Parameters.Add("@ledger",SqlDbType.NVarChar,512).Value=keys[0];
        cmd.Parameters.Add("@order",SqlDbType.NVarChar,512).Value=keys[1];
        cmd.Parameters.Add("@initial",SqlDbType.NVarChar,512).Value=keys[2];
        using var registration=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        var values=ReadStorageValues(reader,token);
        return new(values.GetValueOrDefault(keys[0]),values.GetValueOrDefault(keys[1]),values.GetValueOrDefault(keys[2]));
    }

    // Shared exact raw reader. No parsing/re-serialization of stored group,
    // correction or opening data during an unrelated contract article write.
    internal static Dictionary<string,string?> ReadStorageValues(System.Data.Common.DbDataReader reader,
        CancellationToken token,int? maxValueBytes=null)
    {
        var values=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            // The opt-in projection carries DATALENGTH in column 2 and
            // suppresses oversized LOBs in column 1. Never mistake one for NULL.
            if(maxValueBytes is int limit && !reader.IsDBNull(2) &&
                SqlInteger.ReadInt64(reader,2)>limit)
                throw new SqlWriteDependencyException("Данные КС-3 превышают допустимый размер.");
            if(!values.TryAdd(reader.GetString(0),reader.IsDBNull(1)?null:reader.GetString(1)))
                throw new InvalidDataException("Неоднозначная запись данных КС-3.");
        }
        return values;
    }

    // Null means the legacy schema has no legal IDs; an empty map on schema 32
    // means there are no valid active mappings and must not bypass validation.
    internal static IReadOnlyDictionary<long, long>? ReadLegalOwnership(SqlConnection conn, Scope scope, CancellationToken token = default, SqlTransaction? transaction = null)
    {
        if (!SqlServerAgreements.Enabled(conn, transaction, token)) return null;
        var selected = scope.Documents.Single(d => d.Id == scope.SelectedDocumentId);
        // Include all active main/DS mappings of the object, not just the
        // legacy number group. The completeness guard needs omitted IDs too.
        using var cmd = new SqlCommand(
            "SELECT c.id,a.id FROM dbo.contracts c JOIN dbo.agreements a " +
            "ON a.id=c.agreement_id AND a.object_id=c.object_id AND a.archived=0 " +
            "WHERE c.object_id=@object AND c.kind IN (N'main',N'dop')", conn, transaction);
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = selected.ObjectId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var result = new Dictionary<long, long>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            result.Add(id, Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture));
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    public static KsGroupReport GroupReport(Scope scope, string groupKey) =>
        KsGroupReport.Calculate(scope, groupKey);
}

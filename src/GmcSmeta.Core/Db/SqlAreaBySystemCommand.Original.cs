using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlAreaBySystemCommand
{
    internal sealed record Inspection(SqlSectionIdentity Identity, CellWriteBaseline Image, string? Principal=null);

    internal sealed class Original
    {
        internal SqlSectionIdentity Identity { get; }
        internal CellWriteBaseline Image { get; }
        internal string? Principal { get; }
        internal string? SourceMarker { get; }
        internal string Title => (string)Image.Snapshot.Rows("contract").Single()["name"]!;
        internal IReadOnlyList<AreaCollapsePlan.Group> Groups { get; }
        internal bool RectangularOnly { get; }
        internal long? ExistingWholeSystemId { get; }
        internal int? NewWholeSystemOrder { get; }
        internal bool Whole => ExistingWholeSystemId.HasValue || NewWholeSystemOrder.HasValue;
        internal string Mode => Area.CollapseMode(whole: Whole, rectangularOnly: RectangularOnly);
        internal Original? RectangularVariant { get; }
        internal Original? WholeVariant { get; }
        internal Original? WholeRectangularVariant { get; }

        internal static Original Capture(SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token)
        {
            if (tx.IsolationLevel != IsolationLevel.Snapshot)
                throw new InvalidOperationException("Свёртка м² использует точный снимок показанного КП.");
            var inspected = ReadOwned(conn, tx, contractId, token);
            return ForDisplay(conn,tx,inspected,token);
        }

        internal static Original ForDisplay(SqlConnection conn,SqlTransaction tx,Inspection inspected,CancellationToken token) =>
            new(inspected.Identity, inspected.Image, () =>
            {
                if (!SupportsWholeCreation(conn,tx,token)) return false;
                // The native find uses the database collation (including trailing
                // spaces). Never claim a similarly named pre-existing section.
                using var find = new SqlCommand("SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.systems WHERE contract_id=@contract AND name=@name) THEN 0 ELSE 1 END)",conn,tx);
                find.Parameters.Add("@contract",SqlDbType.BigInt).Value=inspected.Identity.ContractId;
                find.Parameters.Add("@name",SqlDbType.NVarChar,255).Value=Area.AllSystems;
                using var cancel = SqlReadCancellation.Register(find,token);
                return SqlFlag.Require(SqlReadCancellation.Scalar(find,token));
            }, inspected.Principal);

        internal Original(SqlSectionIdentity identity, CellWriteBaseline image,Func<bool>? allowsNewWholeSystem=null, string? principal=null)
        {
            var doc = image.Snapshot.Rows("contract").Single();
            if (identity.Kind != "kp" || identity.StageOf is not null || identity.AgreementId is not null ||
                identity.BaseContractId is not null || !identity.Schema32Fixture || identity.Locked ||
                image.ContractId != identity.ContractId || doc["m2_mode"] is not "")
                throw new SqlWriteDependencyException("В S-01 пока допускается первое сворачивание м² обычного КП.");
            Identity = identity;
            Image = image;
            var rows = image.Snapshot.Rows("positions");
            var systems = image.Snapshot.Rows("systems").ToDictionary(row => SqlInteger.RequireInt64(row["id"]));
            if (rows.Count > AreaCollapsePlan.MaxPositions || systems.Count > AreaCollapsePlan.MaxPositions)
                throw new SqlWriteDependencyException("Состав КП превышает допустимый размер свёртки м².");
            var parents = rows.Where(row => row["parent_id"] is not null)
                .Select(row => SqlInteger.RequireInt64(row["parent_id"])).ToHashSet();
            var roots = new List<AreaCollapsePlan.Position>(rows.Count);
            foreach (var row in rows)
            {
                var json = (string?)row["extra_json"];
                // A moved row keeps its native fields and becomes a component.
                // Only self-contained qty/planned-cost expressions valid in both
                // roles may cross this boundary; never remap references or rewrite JSON.
                if (row["formulas"] is not (null or "" or "{}") &&
                    (row["formulas"] is not string map || !SqlSystemCopyCommand.CopyFormulaValuesMatch(
                        map, true, row["qty"] as double?, null, row["purchase_price"] as double?)))
                    throw new SqlWriteDependencyException($"Позиция {row["id"]}: для свёртки м² допустимы только формулы количества и закупочной цены без ссылок, совпадающие с сохранённым значением.");
                if (Area.IsSummary(json) || AreaCollapsePlan.OriginalLocation(json) is not null)
                    throw new SqlWriteDependencyException("Сначала разверните существующие группы м².");
                var id = SqlInteger.RequireInt64(row["id"]);
                var system = SqlInteger.RequireInt64(row["system_id"]);
                if (row["parent_id"] is not null) continue;
                roots.Add(new(id, system, (string)systems[system]["name"]!, (string)row["name"]!, (string)row["unit"]!,
                    Decimal(row["qty"]), Decimal(row["price"]), NullableDecimal(row["purchase_price"]),
                    (double?)row["area_manual"], checked((int)SqlInteger.RequireInt64(row["order"])), json ?? "",
                    SqlFlag.Require(row["out_of_kp"]), parents.Contains(id), HasDependencies: false));
            }
            Groups = Array.AsReadOnly(AreaCollapsePlan.Build(roots, whole: false).Groups.ToArray());
            if (Groups.Count == 0) throw new SqlWriteDependencyException("В этом КП нет строк для сворачивания по системам.");
            Principal = principal;
            var byId = roots.ToDictionary(row => row.Id);
            foreach (var child in Groups.SelectMany(group => group.Rows))
                _ = AreaCollapsePlan.CollapsedMetadata(byId[child.Id].ExtraJson, child.SystemId, child.Order);

            var rectangular = FilterRectangularGroups(Groups, byId);
            if (rectangular.Count != 0)
                RectangularVariant = new(Identity, Image, rectangular, rectangularOnly: true, principal:Principal);

            // An existing target stays in place on Undo. When there is no target,
            // admit creation only with a proven native shape and a protected ID.
            var targets = systems.Values.Where(row => Equals(row["name"], Area.AllSystems)).Take(2).ToArray();
            long? destination = null;
            int? newOrder = null;
            if (targets.Length == 0)
            {
                if (systems.Count==0 || systems.Count>=AreaCollapsePlan.MaxPositions ||
                    systems.Values.Any(row=>!HasNativeSectionShape(row,identity.ContractId)) ||
                    allowsNewWholeSystem?.Invoke()!=true) return;
                var highest=systems.Values.Max(row=>(int)row["order"]!);
                if (highest==int.MaxValue) return;
                newOrder=highest+1;
            }
            else
            {
                if (targets.Length != 1) return;
                var target = targets[0];
                if (!target.TryGetValue("contract_id", out var owner) || owner is null ||
                    SqlInteger.RequireInt64(owner) != Identity.ContractId ||
                    !target.TryGetValue("parent_id", out var parent) || parent is not null ||
                    !target.TryGetValue("stage_sys_src", out var stage) || stage is not null ||
                    SqlInteger.RequireInt64(target["id"]) is not (> 0 and <= int.MaxValue)) return;
                destination = SqlInteger.RequireInt64(target["id"]);
            }
            WholeVariant = Whole(false);
            WholeRectangularVariant = Whole(true);

            Original? Whole(bool rectangularOnly)
            {
                var groups = AreaCollapsePlan.Build(roots, whole: true, rectangularOnly).Groups;
                return groups.Count == 0 ? null :
                    new(Identity, Image, Array.AsReadOnly(groups.ToArray()), rectangularOnly, destination, newOrder, Principal);
            }
        }

        private Original(SqlSectionIdentity identity, CellWriteBaseline image, IReadOnlyList<AreaCollapsePlan.Group> groups,
            bool rectangularOnly, long? existingWholeSystemId = null, int? newWholeSystemOrder = null,
            string? principal = null, string? marker = null)
        {
            Identity = identity;
            Image = image;
            Groups = groups;
            RectangularOnly = rectangularOnly;
            Principal=principal;
            SourceMarker=marker;
            ExistingWholeSystemId = existingWholeSystemId;
            NewWholeSystemOrder = newWholeSystemOrder;
        }

        internal Original WithMarker(string marker) => new(Identity,Image,Groups,RectangularOnly,
            ExistingWholeSystemId,NewWholeSystemOrder,Principal,marker);

        // A newly appended native section must have a fully predictable nine-column
        // image. Unknown columns/defaults remain on the existing by-system route.
        private static bool HasNativeSectionShape(Dictionary<string,object?> row,long contract) =>
            row.Count==9 && row.TryGetValue("contract_id",out var c) && Equals(c,contract) &&
            row.TryGetValue("order",out var order) && order is int &&
            row.TryGetValue("stage_sys_src",out var stage) && stage is null &&
            row.ContainsKey("id") && row.ContainsKey("name") && row.ContainsKey("parent_id") &&
            row.ContainsKey("heading") && row.ContainsKey("source_num") && row.ContainsKey("smr_amount");

        internal static bool SupportsWholeCreation(SqlConnection conn, SqlTransaction tx, CancellationToken token)
        {
            if (!SqlKpCopyUndoSql.IsSystemSchemaEligible(conn, tx, token)) return false;
            // UndoSnapshot skips binary/hidden columns. Do not delete a section
            // with an unrepresented physical value even if every displayed row looks native.
            using var cmd = new SqlCommand("""
                SELECT CONVERT(bit, CASE WHEN COUNT_BIG(*) = 9 AND
                  COUNT_BIG(CASE WHEN name COLLATE Latin1_General_100_BIN2 IN
                    ('id','contract_id','name','order','parent_id','smr_amount','heading','source_num','stage_sys_src')
                    AND system_type_id=user_type_id AND is_hidden=0 AND is_computed=0 THEN 1 END) = 9
                  THEN 1 ELSE 0 END) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.systems',N'U');
                """, conn, tx);
            using var cancel = SqlReadCancellation.Register(cmd, token);
            return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
        }

        // Rectangular-by-system only removes original candidates with the
        // existing legacy filter. Address, key, title, relative order and
        // rounded area inputs stay the same; discard empty groups.
        internal static IReadOnlyList<AreaCollapsePlan.Group> FilterRectangularGroups(
            IReadOnlyList<AreaCollapsePlan.Group> groups, IReadOnlyDictionary<long, AreaCollapsePlan.Position> byId)
        {
            var selected = new List<AreaCollapsePlan.Group>(groups.Count);
            foreach (var group in groups)
            {
                var rows = group.Rows.Where(child =>
                {
                    var original = byId[child.Id];
                    return !Area.KeepSeparateInRectangularMode(original.Name, original.Unit);
                }).ToArray();
                if (rows.Length != 0)
                    selected.Add(rows.Length == group.Rows.Count ? group : group with { Rows = Array.AsReadOnly(rows) });
            }
            return selected.AsReadOnly();
        }

        private static decimal Decimal(object? raw) => Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
        private static decimal? NullableDecimal(object? raw) => raw is null ? null : Decimal(raw);

        // Project the known SQL insert and move, independent of whatever a
        // trigger (including a journal trigger) might leave in the database.
        internal CellWriteBaseline ProjectCollapsed(IReadOnlyList<long> summaries)
        {
            // The protected wire envelope puts the independent system first. Inside
            // the adapter summaries keep their original group ordinals; the system is last.
            long? made=null;
            if (NewWholeSystemOrder.HasValue)
            {
                if (summaries.Count!=Groups.Count+1 || summaries[^1] is <=0 or >int.MaxValue)
                    throw new InvalidDataException("Нет защищённого ID служебного раздела.");
                made=summaries[^1];
                if (Image.Snapshot.Rows("systems").Any(row=>SqlInteger.RequireInt64(row["id"])==made))
                    throw new InvalidDataException("ID нового раздела уже занят.");
                summaries=summaries.Take(Groups.Count).ToArray();
            }
            if (summaries.Count != Groups.Count || summaries.Any(id => id is <= 0 or > int.MaxValue) ||
                summaries.Distinct().Count() != summaries.Count)
                throw new InvalidDataException("Нет полного состава сводных строк м².");
            var rows = Image.Snapshot.Rows("positions").ToDictionary(row => SqlInteger.RequireInt64(row["id"]));
            var next = rows.Values.GroupBy(r => SqlInteger.RequireInt64(r["system_id"]))
                .ToDictionary(g => g.Key, g => checked(g.Max(r => (int)r["order"]!) + 1));
            var destination=ExistingWholeSystemId ?? made;
            if (destination is long existing) next.TryAdd(existing, 0);
            for (var index = 0; index < summaries.Count; index++)
            {
                var id = summaries[index];
                var group = Groups[index];
                var system = destination ?? group.OriginalSystemId!.Value;
                var values = AreaCollapsePlan.SumSourceRows(group.Rows.Select(child => rows[child.Id]).Select(row =>
                    new AreaCollapsePlan.SummaryComponent((string)row["name"]!, (string)row["unit"]!,
                        Decimal(row["qty"]), Decimal(row["price"]), NullableDecimal(row["purchase_price"]),
                        (double?)row["area_manual"])).ToArray());
                var order = next[system];
                next[system] = checked(order + 1);
                var projected = SqlServerDatabase.ProjectAreaSummary(id, system, order, group, values, SourceMarker);
                var schema = rows[group.Rows[0].Id].Keys;
                if (schema.Count != projected.Count || !schema.All(projected.ContainsKey))
                    throw new SqlWriteDependencyException("Нет точной схемы строки для свёртки м².");
                if (!rows.TryAdd(id, schema.ToDictionary(key => key, key => projected[key], StringComparer.Ordinal)))
                    throw new InvalidDataException("ID сводной строки совпал с исходной позицией.");
                foreach (var child in group.Rows)
                {
                    if (destination is null && child.SystemId != system)
                        throw new InvalidDataException("Свёртка затрагивает чужую систему.");
                    // INSERT computes MAX(order) across all rows in the destination,
                    // including children already moved by preceding whole-KP groups.
                    if (destination.HasValue) next[system] = Math.Max(next[system], checked(child.Order + 1));
                    var native = rows[child.Id];
                    rows[child.Id] = new(native, StringComparer.Ordinal)
                    {
                        ["system_id"] = system,
                        ["parent_id"] = id,
                        ["extra_json"] = AreaCollapsePlan.CollapsedMetadata((string?)native["extra_json"], child.SystemId, child.Order),
                    };
                }
            }
            var basis = Image.Snapshot;
            var tables = basis.TableNames.ToDictionary(key => key, key => basis.Rows(key).ToList());
            if (made is long systemId)
            {
                var native=new Dictionary<string,object?>(StringComparer.Ordinal)
                {
                    ["id"]=systemId, ["contract_id"]=Identity.ContractId, ["name"]=Area.AllSystems,
                    ["order"]=NewWholeSystemOrder!.Value, ["parent_id"]=null, ["smr_amount"]=null,
                    ["heading"]="", ["source_num"]="", ["stage_sys_src"]=null
                };
                tables["systems"].Add(tables["systems"][0].Keys.ToDictionary(k=>k,k=>native[k],StringComparer.Ordinal));
                tables["systems"]=tables["systems"].OrderBy(r=>SqlInteger.RequireInt64(r["id"])).ToList();
            }
            tables["positions"] = rows.OrderBy(r => r.Key).Select(r => r.Value).ToList();
            tables["contract"] = [new(basis.Rows("contract").Single(), StringComparer.Ordinal) { ["m2_mode"] = Mode }];
            return new(new UndoSnapshot(Image.ContractId, tables), Image.Context);
        }

        internal CellWriteBaseline ProjectExpanded(IReadOnlyList<long> summaries, int selected) =>
            ProjectExpanded(summaries, [selected]);

        internal CellWriteBaseline ProjectExpanded(IReadOnlyList<long> summaries, IReadOnlyCollection<int> expanded)
        {
            if (expanded.Distinct().Count() != expanded.Count || expanded.Any(index => index < 0 || index >= Groups.Count))
                throw new InvalidDataException("Нет исходной группы выбранной сводной строки м².");
            var collapsed = ProjectCollapsed(summaries);
            if (expanded.Count == 0) return collapsed;
            if (expanded.Count == Groups.Count) return Image;
            var summaryIds = expanded.Select(index => summaries[index]).ToHashSet();
            var originalIds = expanded.SelectMany(index => Groups[index].Rows).Select(child => child.Id).ToHashSet();
            var restored = Image.Snapshot.Rows("positions").Where(row => originalIds.Contains(SqlInteger.RequireInt64(row["id"])))
                .ToDictionary(row => SqlInteger.RequireInt64(row["id"]));
            var tables = collapsed.Snapshot.TableNames.ToDictionary(key => key, key => collapsed.Snapshot.Rows(key).ToList());
            tables["positions"] = tables["positions"].Where(row => !summaryIds.Contains(SqlInteger.RequireInt64(row["id"])))
                .Select(row => restored.TryGetValue(SqlInteger.RequireInt64(row["id"]), out var original)
                    ? new Dictionary<string, object?>(original, StringComparer.Ordinal) : row).ToList();
            return new(new UndoSnapshot(Image.ContractId, tables), Image.Context);
        }

        internal static bool MatchesImage(CellWriteBaseline expected, CellWriteBaseline actual)
        {
            if (!expected.MatchesDocument(actual)) return false;
            foreach (var table in new[] { "positions", "systems" })
            {
                var observedRows = actual.Snapshot.Rows(table);
                var expectedRows = expected.Snapshot.Rows(table);
                for (var index = 0; index < expectedRows.Count; index++)
                    foreach (var column in expectedRows[index])
                        if (!SqlWriteValue.From(column.Value).MatchesNative(observedRows[index][column.Key])) return false;
            }
            return true;
        }

        internal static Inspection ReadOwned(SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token)
        {
            if (!ReferenceEquals(tx.Connection, conn) ||
                tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))
                throw new SqlWriteDependencyException("Свёртка м² требует допущенную транзакцию S-01.");
            RequireReferencePrerequisites(conn, tx, token);
            var identity = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, contractId, token);
            if (identity.Kind != "kp" || identity.StageOf is not null || identity.BaseContractId is not null ||
                identity.AgreementId is not null || identity.Locked || !identity.Schema32Fixture)
                throw new SqlWriteDependencyException("Свёртка м² S-01 доступна только в обычном неподписанном КП.");
            var write = tx.IsolationLevel == IsolationLevel.ReadCommitted;
            var sql = ExternalReferencesCommand(write);
            using var linked = new SqlCommand(CapturePrincipalSql + sql, conn, tx);
            var sid=linked.Parameters.Add("@areaOwner",SqlDbType.VarChar,178);
            sid.Direction=ParameterDirection.Output;
            linked.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using (SqlReadCancellation.Register(linked, token))
                if (SqlFlag.Require(SqlReadCancellation.Scalar(linked, token)))
                    throw new SqlWriteDependencyException("У КП есть связанные акты, этапы, закупки, движения или чужие строки.");
            var image = SqlServerDatabase.ReadCellWriteBaseline(conn, tx, checked((int)contractId), token)
                ?? throw new SqlWriteDependencyException("Не прочитан точный состав КП для м².");
            return new Inspection(identity, image, sid.Value as string);
        }

        // A missing leading key would turn an absence proof into a
        // serializable table scan. Read-only diagnostics use these same predicates.
        private const string MissingIndexSql = """
            SELECT N'dbo.'+needed.tbl AS owner_name,needed.col AS item_name,N'LEADING_INDEX' AS reason
            FROM (VALUES
                (N'contracts',N'stage_of'),(N'contracts',N'base_contract_id'),
                (N'acts',N'contract_id'),(N'systems',N'contract_id'),
                (N'positions',N'system_id'),(N'positions',N'stage_src'),(N'positions',N'parent_id'),
                (N'act_lines',N'position_id'),(N'procurement',N'position_id'),
                (N'movements',N'position_id'),(N'shipment_lines',N'position_id')
            ) AS needed(tbl,col)
            WHERE NOT EXISTS(
                SELECT 1 FROM sys.indexes i JOIN sys.index_columns ix
                  ON ix.object_id=i.object_id AND ix.index_id=i.index_id AND ix.key_ordinal=1
                JOIN sys.columns c ON c.object_id=ix.object_id AND c.column_id=ix.column_id
                WHERE i.object_id=OBJECT_ID(N'dbo.'+needed.tbl,N'U') AND c.name=needed.col
                  AND c.user_type_id=c.system_type_id AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_computed=0
                  AND i.type IN (1,2) AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                  AND i.allow_row_locks=1)
            """;

        private const string UnsafeForeignKeySql = """
            SELECT OBJECT_SCHEMA_NAME(fk.parent_object_id)+N'.'+OBJECT_NAME(fk.parent_object_id) AS owner_name,
                fk.name AS item_name, problem.reason
            FROM sys.foreign_keys fk
            CROSS APPLY(VALUES(CASE
                WHEN fk.is_disabled=1 THEN N'FK_DISABLED'
                WHEN fk.is_not_trusted=1 THEN N'FK_UNTRUSTED'
                WHEN fk.is_not_for_replication=1 THEN N'FK_REPLICATION'
                WHEN fk.delete_referential_action<>0 THEN N'FK_DELETE_ACTION'
                WHEN (SELECT COUNT(*) FROM sys.foreign_key_columns fkc WHERE fkc.constraint_object_id=fk.object_id)<>1
                    THEN N'FK_COMPOSITE'
                WHEN NOT EXISTS(
                    SELECT 1 FROM sys.foreign_key_columns fkc
                    JOIN sys.tables t ON t.object_id=fkc.parent_object_id AND t.schema_id=SCHEMA_ID(N'dbo')
                    JOIN sys.columns p ON p.object_id=fkc.parent_object_id AND p.column_id=fkc.parent_column_id
                    JOIN sys.columns r ON r.object_id=fkc.referenced_object_id AND r.column_id=fkc.referenced_column_id
                    JOIN (VALUES
                      (N'positions',N'parent_id'),(N'positions',N'stage_src'),(N'act_lines',N'position_id'),
                      (N'procurement',N'position_id'),(N'movements',N'position_id'),(N'shipment_lines',N'position_id')
                    ) AS reviewed(tbl,col) ON reviewed.tbl=t.name AND reviewed.col=p.name
                    WHERE fkc.constraint_object_id=fk.object_id AND r.name=N'id')
                    THEN N'FK_UNREVIEWED'
                END)) AS problem(reason)
            WHERE fk.referenced_object_id=OBJECT_ID(N'dbo.positions',N'U') AND problem.reason IS NOT NULL
            """;

        internal const string ReferencePrerequisiteSql = "SELECT CASE WHEN NOT (" +
            SqlWriteProtocolAdmission.MetadataVisiblePredicate + ") THEN 3 WHEN EXISTS(" +
            MissingIndexSql + ") THEN 1 WHEN EXISTS(" + UnsafeForeignKeySql + ") THEN 4 ELSE 0 END;";

        private const int ReferenceDetailLimit = 8;

        internal static string? ReferenceDetailsSql(int state)
        {
            var query = state switch
            {
                1 => MissingIndexSql,
                4 => UnsafeForeignKeySql,
                _ => null
            };
            // Never disclose partial catalog rows when metadata visibility is unproven.
            return query is null ? null : "SELECT TOP (" + (ReferenceDetailLimit + 1).ToString(CultureInfo.InvariantCulture) +
                ") x.owner_name,x.item_name,x.reason FROM (" + query + ") AS x WHERE " + SqlWriteProtocolAdmission.MetadataVisiblePredicate +
                " ORDER BY x.owner_name,x.item_name,x.reason;";
        }

        internal static void RequireReferencePrerequisites(SqlConnection conn, SqlTransaction tx, CancellationToken token)
        {
            using var command = new SqlCommand(ReferencePrerequisiteSql, conn, tx) { CommandTimeout = 5 };
            using var cancellation = SqlReadCancellation.Register(command, token);
            var state = SqlInteger.RequireInt32(SqlReadCancellation.Scalar(command, token));
            List<string>? details = null;
            // Keep the write and post-journal paths unchanged: the additional read
            // occurs only on a known refusal in the display's existing Snapshot.
            if (tx.IsolationLevel == IsolationLevel.Snapshot && ReferenceDetailsSql(state) is { } sql)
            {
                try
                {
                    using var detail = new SqlCommand(sql, conn, tx) { CommandTimeout = 5 };
                    using var detailCancellation = SqlReadCancellation.Register(detail, token);
                    using var rows = SqlReadCancellation.ExecuteReader(detail, token);
                    details = [];
                    while (rows.Read())
                    {
                        token.ThrowIfCancellationRequested();
                        if (details.Count >= ReferenceDetailLimit)
                        {
                            details.Add("Есть дополнительные причины; показаны первые восемь.");
                            break;
                        }
                        if (!rows.IsDBNull(0) && !rows.IsDBNull(1) && !rows.IsDBNull(2))
                            details.Add(DescribeReferenceBlocker(rows.GetString(0), rows.GetString(1), rows.GetString(2)));
                    }
                }
                catch (SqlException) when (!token.IsCancellationRequested)
                {
                    // The preceding probe already rejected this scope. Never
                    // convert an unavailable supplementary diagnosis into success.
                    details = null;
                }
            }
            RequireReferencePrerequisiteResult(state, details);
        }

        internal static string DescribeReferenceBlocker(string owner, string item, string reason)
        {
            var explanation = reason switch
            {
                "LEADING_INDEX" => "нет пригодного ведущего индекса BIGINT",
                "FK_DISABLED" => "внешний ключ отключён",
                "FK_UNTRUSTED" => "внешний ключ не проверен",
                "FK_REPLICATION" => "особый режим внешнего ключа для репликации",
                "FK_DELETE_ACTION" => "внешний ключ меняет связанные строки при удалении",
                "FK_COMPOSITE" => "составной внешний ключ не проверен",
                "FK_UNREVIEWED" => "неизвестная входящая ссылка на позицию",
                _ => "нет доказательства безопасности"
            };
            // Catalog identifiers are bounded by SQL Server; present them as
            // a single line without allowing names to mimic other blockers.
            static string SingleLine(string value) =>
                new(value.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c).ToArray());
            return $"{SingleLine(owner)} ({SingleLine(item)}): {explanation}.";
        }

        internal static void RequireReferencePrerequisiteResult(object? result, IReadOnlyList<string>? details = null)
        {
            var reason = SqlInteger.RequireInt32(result) switch
            {
                0 => null,
                1 => "Не подтверждены индексы для точной проверки связей м².",
                3 => "Не подтверждена полная видимость схемы для безопасной отмены м².",
                4 => "Не подтверждены безопасные внешние ключи сводных строк м².",
                _ => "Не удалось подтвердить допуск свёртки м²."
            };
            if (reason is not null)
                throw new SqlWriteDependencyException(details is { Count: > 0 } ? reason + "\n" + string.Join("\n", details) : reason);
        }

        // ReadOwned has already proved every required leading key. Snapshot does not
        // need range holds, but must retain seeks for this correlated absence proof.
        internal static string ExternalReferencesCommand(bool write) => write ? ExternalReferencesSql :
            ExternalReferencesSql.Replace(" WITH (HOLDLOCK, FORCESEEK)", " WITH (FORCESEEK)", StringComparison.Ordinal);

        internal const string ExternalReferencesSql = """
            SELECT CONVERT(bit, CASE WHEN EXISTS(
              SELECT 1 FROM dbo.contracts WITH (HOLDLOCK, FORCESEEK) WHERE stage_of=@contract)
            OR EXISTS(SELECT 1 FROM dbo.contracts WITH (HOLDLOCK, FORCESEEK) WHERE base_contract_id=@contract)
            OR EXISTS(SELECT 1 FROM dbo.acts WITH (HOLDLOCK, FORCESEEK) WHERE contract_id=@contract)
            OR EXISTS(
              SELECT 1 FROM dbo.systems sy WITH (HOLDLOCK, FORCESEEK)
              JOIN dbo.positions p WITH (HOLDLOCK, FORCESEEK) ON p.system_id=sy.id
              WHERE sy.contract_id=@contract AND
                (p.stage_src IS NOT NULL
                 OR EXISTS(SELECT 1 FROM dbo.positions x WITH (HOLDLOCK, FORCESEEK) WHERE x.stage_src=p.id)
                 OR EXISTS(SELECT 1 FROM dbo.positions x WITH (HOLDLOCK, FORCESEEK) WHERE x.parent_id=p.id AND x.system_id<>p.system_id)
                 OR EXISTS(SELECT 1 FROM dbo.act_lines a WITH (HOLDLOCK, FORCESEEK) WHERE a.position_id=p.id)
                 OR EXISTS(SELECT 1 FROM dbo.procurement q WITH (HOLDLOCK, FORCESEEK) WHERE q.position_id=p.id)
                 OR EXISTS(SELECT 1 FROM dbo.movements m WITH (HOLDLOCK, FORCESEEK) WHERE m.position_id=p.id)
                 OR EXISTS(SELECT 1 FROM dbo.shipment_lines s WITH (HOLDLOCK, FORCESEEK) WHERE s.position_id=p.id)))
            THEN 1 ELSE 0 END);
            """;
    }
}

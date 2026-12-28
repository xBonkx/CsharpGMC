using System.Data;
using System.Globalization;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One bounded physical copy for both section and contract lifecycle writers.
/// Caller owns admission, frozen scope, transaction and revision. IDs come only from explicit OUTPUT,
/// including a child whose parent was inserted earlier in the same provider command.</summary>
internal static class SqlPositionCopy
{
    private sealed record Source(long Id, long? Parent, bool Outside, long System, string? Extra);
    internal const int BatchSize = 128;

    internal static void CopyContract(SqlConnection connection, SqlTransaction transaction, long sourceContract,
        IReadOnlyDictionary<long, long> systems, Func<string, string> remapExtra) =>
        CopyCore(connection, transaction, sourceContract, systems, wholeContract: true, remapExtra);

    internal static void BeginCrossDocumentMap(SqlConnection conn, SqlTransaction tx)
    {
        // Session-scoped tables: this batch must have no parameters so later SQL sees them.
        using var stage = new SqlCommand("""
            CREATE TABLE #cross_copy_sections(src bigint PRIMARY KEY,dst bigint NOT NULL UNIQUE,
                src_parent bigint NULL,dst_parent bigint NULL,
                dst_order bigint NULL,dst_name varbinary(max) NULL,dst_heading varbinary(max) NULL,
                dst_source_num varbinary(max) NULL,dst_smr_amount varbinary(max) NULL);
            CREATE TABLE #cross_copy_positions(src bigint PRIMARY KEY,dst bigint NOT NULL UNIQUE,
                src_system bigint NOT NULL,dst_system bigint NOT NULL,src_parent bigint NULL,dst_parent bigint NULL,
                [order] bigint NOT NULL,formula varbinary(max) NULL,catalog_item_id bigint NULL,source_row bigint NULL,
                dst_extra_remapped bit NULL,dst_extra varbinary(max) NULL,src_extra varbinary(max) NULL,
                qty_native varbinary(max) NULL,price_native varbinary(max) NULL,purchase_price_native varbinary(max) NULL,
                work_price_native varbinary(max) NULL,work_sell_native varbinary(max) NULL,work_cost_native varbinary(max) NULL,
                num_native varbinary(max) NULL,basis_native varbinary(max) NULL,name_native varbinary(max) NULL,unit_native varbinary(max) NULL,
                note_native varbinary(max) NULL,area_manual_native varbinary(max) NULL,cost_note_native varbinary(max) NULL,cost_color_native varbinary(max) NULL);
            """, conn, tx);
        stage.ExecuteNonQuery();
    }

    internal static void CopyMappedSection(SqlConnection conn, SqlTransaction tx,
        long sourceSystem, long targetSystem, Dictionary<long, long> map) =>
        CopyCore(conn, tx, sourceSystem, new Dictionary<long, long> { [sourceSystem] = targetSystem },
            wholeContract: false, null, map);

    internal static void CopyMappedTree(SqlConnection conn, SqlTransaction tx, long source,
        IReadOnlyDictionary<long, long> systems, Dictionary<long, long> positions, SqlSystemCopyCommand scope)
    {
        // Preserve the target document's collapse preference. A copied group
        // carries its own restore location, even when the target is ungrouped.
        var origins = scope.CopyOrigins(systems);
        CopyCore(conn, tx, source, systems, wholeContract: false,
            extra => AreaCollapsePlan.RemapOriginalLocation(extra, origins), positions);
    }

    internal static void VerifySectionMap(SqlConnection conn, SqlTransaction tx,
        long sourceContract, long targetContract, long objectId, int expectedCount, SqlSystemCopyCommand? scope = null)
    {
        var toObject = objectId;
        if (scope?.CrossObjects is { } pair)
        {
            if (scope.IsUndo || sourceContract != pair.FromContract || objectId != pair.FromObject ||
                targetContract != pair.ToContract || !scope.OwnsHistoryDestination(sourceContract,objectId,targetContract,pair.ToObject))
                throw new SqlWriteDependencyException("Изменились владельцы копии системы.");
            toObject = pair.ToObject;
        }
        using var proof = new SqlCommand("""
            IF NOT EXISTS(
                SELECT 1 FROM dbo.contracts s
                JOIN dbo.contracts d ON d.id=@target AND d.object_id=@toObject
                JOIN dbo.objects targetObject ON targetObject.id=d.object_id AND ISNULL(targetObject.archived,0)=0
                JOIN dbo.objects o ON o.id=s.object_id
                WHERE s.id=@source AND s.object_id=@object AND ISNULL(o.archived,0)=0
                  AND ISNULL(s.stage_rest,0)=0 AND ISNULL(d.locked,0)=0
                  AND d.stage_of IS NULL AND ISNULL(d.stage_rest,0)=0 AND d.kind IN (N'kp',N'main',N'dop'))
               OR EXISTS(SELECT 1 FROM dbo.contracts c WHERE c.id IN (@source,@target) AND
            """ + "\n" + SqlServerWorkspace.KpArchiveExistsForContractSql + """
            )
              THROW 51007,'Section copy owners changed',1;
            -- Inserting the copy also renumbers pre-existing target sections. A late
            -- audit trigger must not be able to change one behind a successful receipt.
            IF EXISTS(SELECT id,ord FROM #new_section_order
                      EXCEPT SELECT id,[order] FROM dbo.systems WHERE contract_id=@target)
               OR EXISTS(SELECT id,[order] FROM dbo.systems WHERE contract_id=@target
                         EXCEPT SELECT id,ord FROM #new_section_order)
              THROW 51007,'Section copy destination order changed',1;
            IF NOT EXISTS(SELECT 1 FROM #cross_copy_sections)
               OR EXISTS(SELECT 1 FROM #cross_copy_sections k
                  LEFT JOIN dbo.systems s ON s.id=k.src
                  LEFT JOIN dbo.systems d ON d.id=k.dst
                  LEFT JOIN #new_section_order expected ON expected.id=k.dst
                  WHERE s.id IS NULL OR d.id IS NULL OR expected.id IS NULL OR EXISTS(
                      SELECT @source,@target,k.src_parent,k.dst_parent,expected.ord,
                          DATALENGTH(k.dst_name),k.dst_name,DATALENGTH(k.dst_heading),k.dst_heading,
                          DATALENGTH(k.dst_source_num),k.dst_source_num,DATALENGTH(k.dst_smr_amount),k.dst_smr_amount
                      EXCEPT SELECT s.contract_id,d.contract_id,s.parent_id,d.parent_id,d.[order],
                          DATALENGTH(d.name),CONVERT(varbinary(max),d.name),DATALENGTH(d.heading),CONVERT(varbinary(max),d.heading),
                          DATALENGTH(d.source_num),CONVERT(varbinary(max),d.source_num),
                          DATALENGTH(d.smr_amount),CONVERT(varbinary(max),d.smr_amount)))
               OR EXISTS(SELECT 1 FROM #cross_copy_sections k
                  JOIN dbo.systems child ON child.parent_id=k.src AND child.contract_id=@source
                  LEFT JOIN #cross_copy_sections c ON c.src=child.id WHERE k.src_parent IS NULL AND c.src IS NULL)
               OR EXISTS(SELECT 1 FROM #cross_copy_sections k
                  JOIN dbo.systems child ON child.parent_id=k.dst
                  LEFT JOIN #cross_copy_sections c ON c.dst=child.id WHERE c.dst IS NULL)
              THROW 51007,'Section copy section map changed',1;
            IF (SELECT COUNT_BIG(*) FROM #cross_copy_positions)<>@expected
               OR EXISTS(SELECT 1 FROM #cross_copy_positions k
                  LEFT JOIN dbo.positions s ON s.id=k.src
                  LEFT JOIN dbo.positions d ON d.id=k.dst
                  LEFT JOIN #cross_copy_sections section ON section.src=k.src_system AND section.dst=k.dst_system
                  LEFT JOIN #cross_copy_positions parent ON parent.src=k.src_parent AND parent.dst=k.dst_parent
                  WHERE s.id IS NULL OR d.id IS NULL OR section.src IS NULL
                     OR (k.src_parent IS NULL AND k.dst_parent IS NOT NULL)
                     OR (k.src_parent IS NOT NULL AND (parent.src IS NULL OR parent.src_parent IS NOT NULL
                        OR parent.src_system<>k.src_system OR parent.dst_system<>k.dst_system))
                     OR EXISTS(
                      SELECT k.src_system,k.dst_system,k.src_parent,k.dst_parent,k.[order],k.[order],
                             DATALENGTH(k.formula),k.formula,DATALENGTH(k.formula),k.formula,0,0,
                             k.catalog_item_id,k.catalog_item_id,k.source_row,k.source_row
                      EXCEPT SELECT s.system_id,d.system_id,s.parent_id,d.parent_id,s.[order],d.[order],
                             DATALENGTH(s.formulas),CONVERT(varbinary(max),s.formulas),
                             DATALENGTH(d.formulas),CONVERT(varbinary(max),d.formulas),ISNULL(s.out_of_kp,0),d.out_of_kp,
                             s.catalog_item_id,d.catalog_item_id,s.source_row,d.source_row)
            """ + "\n" + PositionNativeWitness + """
                  )
               OR EXISTS(SELECT 1 FROM #cross_copy_sections k JOIN dbo.positions d ON d.system_id=k.dst
                  LEFT JOIN #cross_copy_positions p ON p.dst=d.id WHERE p.dst IS NULL)
               OR EXISTS(SELECT 1 FROM #cross_copy_sections k JOIN dbo.positions s ON s.system_id=k.src
                  LEFT JOIN dbo.positions parent ON parent.id=s.parent_id
                  LEFT JOIN #cross_copy_positions p ON p.src=s.id
                  WHERE p.src IS NULL AND ISNULL(s.out_of_kp,0)=0
                    AND (s.parent_id IS NULL OR ISNULL(parent.out_of_kp,0)=0))
              THROW 51007,'Section copy position map or formula changed',1;
            """, conn, tx);
        proof.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceContract;
        proof.Parameters.Add("@target", SqlDbType.BigInt).Value = targetContract;
        proof.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        proof.Parameters.Add("@toObject", SqlDbType.BigInt).Value = toObject;
        proof.Parameters.Add("@expected", SqlDbType.Int).Value = expectedCount;
        proof.ExecuteNonQuery();
    }

    internal static void VerifyContractMap(SqlConnection conn, SqlTransaction tx,
        long sourceContract, long targetContract, bool withPositions)
    {
        // Both temp maps were populated from physical OUTPUT, before triggers.
        // Compare terminal memberships in both directions, including empty copies.
        using var proof = new SqlCommand("""
            IF EXISTS(SELECT 1 FROM dbo.systems d LEFT JOIN #cross_copy_sections k ON k.dst=d.id
                      WHERE d.contract_id=@target AND k.dst IS NULL)
                THROW 51007,'Unexpected section in copied contract',1;
            IF @withPositions=0 RETURN;
            IF EXISTS(SELECT 1 FROM #cross_copy_sections k
                LEFT JOIN dbo.systems s ON s.id=k.src
                LEFT JOIN dbo.systems d ON d.id=k.dst
                LEFT JOIN #cross_copy_sections p ON p.src=k.src_parent AND p.dst=k.dst_parent
                WHERE s.id IS NULL OR d.id IS NULL OR (k.dst_parent IS NOT NULL AND p.dst IS NULL) OR EXISTS(
                    SELECT @source,@target,k.src_parent,k.dst_parent,k.dst_order,
                        DATALENGTH(k.dst_name),k.dst_name,DATALENGTH(k.dst_heading),k.dst_heading,
                        DATALENGTH(k.dst_source_num),k.dst_source_num,DATALENGTH(k.dst_smr_amount),k.dst_smr_amount
                    EXCEPT SELECT s.contract_id,d.contract_id,s.parent_id,d.parent_id,d.[order],
                        DATALENGTH(d.name),CONVERT(varbinary(max),d.name),DATALENGTH(d.heading),CONVERT(varbinary(max),d.heading),
                        DATALENGTH(d.source_num),CONVERT(varbinary(max),d.source_num),
                        DATALENGTH(d.smr_amount),CONVERT(varbinary(max),d.smr_amount)))
               OR EXISTS(SELECT 1 FROM dbo.systems s LEFT JOIN #cross_copy_sections k ON k.src=s.id
                    WHERE s.contract_id=@source AND k.src IS NULL)
                THROW 51007,'Contract copy section map changed',1;
            IF EXISTS(SELECT 1 FROM #cross_copy_positions k
                LEFT JOIN dbo.positions s ON s.id=k.src
                LEFT JOIN dbo.positions d ON d.id=k.dst
                LEFT JOIN #cross_copy_sections sy ON sy.src=k.src_system AND sy.dst=k.dst_system
                LEFT JOIN #cross_copy_positions p ON p.src=k.src_parent AND p.dst=k.dst_parent
                WHERE s.id IS NULL OR d.id IS NULL OR sy.src IS NULL
                    OR (k.src_parent IS NULL AND k.dst_parent IS NOT NULL)
                    OR (k.src_parent IS NOT NULL AND (p.src IS NULL OR p.src_parent IS NOT NULL
                        OR p.src_system<>k.src_system OR p.dst_system<>k.dst_system))
                    OR EXISTS(
                        SELECT k.src_system,k.dst_system,k.src_parent,k.dst_parent,k.[order],k.[order],
                            DATALENGTH(k.formula),k.formula,DATALENGTH(k.formula),k.formula,0,0,
                            k.catalog_item_id,k.catalog_item_id,k.source_row,k.source_row
                        EXCEPT SELECT s.system_id,d.system_id,s.parent_id,d.parent_id,s.[order],d.[order],
                            DATALENGTH(s.formulas),CONVERT(varbinary(max),s.formulas),
                            DATALENGTH(d.formulas),CONVERT(varbinary(max),d.formulas),ISNULL(s.out_of_kp,0),d.out_of_kp,
                            s.catalog_item_id,d.catalog_item_id,s.source_row,d.source_row)
            """ + "\n" + PositionNativeWitness + """
                  )
               OR EXISTS(SELECT 1 FROM #cross_copy_sections sy JOIN dbo.positions d ON d.system_id=sy.dst
                    LEFT JOIN #cross_copy_positions p ON p.dst=d.id WHERE p.dst IS NULL)
               OR EXISTS(SELECT 1 FROM #cross_copy_sections sy JOIN dbo.positions s ON s.system_id=sy.src
                    LEFT JOIN dbo.positions parent ON parent.id=s.parent_id
                    LEFT JOIN #cross_copy_positions p ON p.src=s.id
                    WHERE p.src IS NULL AND ISNULL(s.out_of_kp,0)=0
                        AND (s.parent_id IS NULL OR ISNULL(parent.out_of_kp,0)=0))
                THROW 51007,'Contract copy position map changed',1;
            """, conn, tx);
        proof.Parameters.Add("@source", SqlDbType.BigInt).Value = sourceContract;
        proof.Parameters.Add("@target", SqlDbType.BigInt).Value = targetContract;
        proof.Parameters.Add("@withPositions", SqlDbType.Bit).Value = withPositions;
        proof.ExecuteNonQuery();
    }

    private static void CopyCore(SqlConnection connection, SqlTransaction transaction, long scope,
        IReadOnlyDictionary<long, long> systems, bool wholeContract, Func<string, string>? remapExtra,
        Dictionary<long, long>? crossMap = null)
    {
        if (!ReferenceEquals(transaction.Connection, connection) || scope <= 0 ||
            systems.Any(pair => pair.Key <= 0 || pair.Value <= 0 || systems.ContainsKey(pair.Value)) ||
            systems.Values.Distinct().Count() != systems.Count)
            throw new InvalidOperationException("Distinct source/target systems in the caller's active transaction required.");
        if (systems.Count == 0) return;
        using var readTiming=StartupTrace.LiveMeasure("s01_sql_position_copy_source_selection");
        var rows = new List<Source>();
        using (var read = new SqlCommand("SELECT p.id,p.parent_id,ISNULL(p.out_of_kp,0),p.system_id" +
            (remapExtra is null ? "" : ",p.extra_json") + " FROM dbo.positions p WITH (HOLDLOCK) " +
            (wholeContract
                ? "JOIN dbo.systems sy WITH (HOLDLOCK) ON sy.id=p.system_id WHERE sy.contract_id=@scope ORDER BY sy.[order],sy.id,p.[order],p.id"
                : remapExtra is not null
                    ? "JOIN #cross_copy_sections k ON k.src=p.system_id JOIN dbo.systems sy WITH (HOLDLOCK) ON sy.id=k.src " +
                      "WHERE sy.contract_id=@scope ORDER BY sy.[order],sy.id,p.[order],p.id"
                    : "WHERE p.system_id=@scope ORDER BY p.[order],p.id"), connection, transaction))
        {
            read.Parameters.Add("@scope", SqlDbType.BigInt).Value = scope;
            using var reader = read.ExecuteReader();
            while (reader.Read()) rows.Add(new(SqlInteger.ReadInt64(reader, 0),
                reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader, 1), SqlFlag.Read(reader, 2),
                SqlInteger.ReadInt64(reader, 3), remapExtra is null || reader.IsDBNull(4) ? null : reader.GetString(4)));
        }
        var roots = rows.Where(row => row.Parent is null).ToDictionary(row => row.Id);
        if (rows.Any(row => !systems.ContainsKey(row.System) || row.Parent is long parent &&
            (!roots.TryGetValue(parent, out var root) || root.System != row.System)))
            throw new DBConcurrencyException("Нарушена структура комплектующих исходной системы.");
        // Contract copy keeps system order and interleaves each root/kit. Section copy
        // keeps its previous roots-then-children order. Both use the same mapping/DML.
        IEnumerable<Source> Order(IEnumerable<Source> group)
        {
            var selected = group.Where(row => row.Parent is null && !row.Outside);
            var children = group.Where(row => row.Parent is long parent && !row.Outside && !roots[parent].Outside);
            if (!wholeContract) return selected.Concat(children);
            var byParent = children.ToLookup(row => row.Parent!.Value);
            return Interleave(selected, byParent);
        }
        // The SQL projection is already ordered by system and row. Walk contiguous
        // groups without materializing another contract-wide GroupBy lookup.
        IEnumerable<Source> Range(int start, int end)
        {
            for (var index = start; index < end; index++) yield return rows[index];
        }
        IEnumerable<Source> Ordered()
        {
            for (var start = 0; start < rows.Count;)
            {
                var end = start + 1;
                while (end < rows.Count && rows[end].System == rows[start].System) end++;
                foreach (var row in Order(Range(start, end))) yield return row;
                start = end;
            }
        }
        var ordered = Ordered();
        var made = crossMap ?? new Dictionary<long, long>();
        readTiming?.Dispose();
        using (StartupTrace.LiveMeasure("s01_sql_position_copy_insert_batches"))
            foreach (var chunk in ordered.Chunk(BatchSize))
                InsertBatch(connection, transaction, systems, chunk, made, remapExtra);
    }

    private static IEnumerable<Source> Interleave(IEnumerable<Source> roots, ILookup<long, Source> children)
    {
        foreach (var root in roots)
        {
            yield return root;
            foreach (var child in children[root.Id]) yield return child;
        }
    }

    private static void InsertBatch(SqlConnection connection, SqlTransaction transaction, IReadOnlyDictionary<long, long> systems,
        IReadOnlyList<Source> rows, Dictionary<long, long> made, Func<string, string>? remapExtra)
    {
        using var command = new SqlCommand { Connection = connection, Transaction = transaction };
        var sql = new StringBuilder("SET NOCOUNT ON; DECLARE @made TABLE(src bigint PRIMARY KEY,dst bigint NOT NULL UNIQUE");
        // Keep the witness server-side in the existing temp map. Only a remapped
        // area row needs two JSON images; untouched rows share one native image.
        const string extraColumns = ",dst_extra_remapped,dst_extra,src_extra";
        const string extraDeclaration = ",dst_extra_remapped bit NOT NULL,dst_extra varbinary(max) NULL,src_extra varbinary(max) NULL";
        const string nativeColumns = ",qty_native,price_native,purchase_price_native,work_price_native,work_sell_native,work_cost_native" +
              ",num_native,basis_native,name_native,unit_native,note_native,area_manual_native,cost_note_native,cost_color_native";
        const string nativeDeclaration = ",qty_native varbinary(max) NULL,price_native varbinary(max) NULL,purchase_price_native varbinary(max) NULL," +
              "work_price_native varbinary(max) NULL,work_sell_native varbinary(max) NULL,work_cost_native varbinary(max) NULL," +
              "num_native varbinary(max) NULL,basis_native varbinary(max) NULL,name_native varbinary(max) NULL,unit_native varbinary(max) NULL," +
              "note_native varbinary(max) NULL,area_manual_native varbinary(max) NULL,cost_note_native varbinary(max) NULL,cost_color_native varbinary(max) NULL";
        const string nativeOutput = ",CONVERT(varbinary(max),inserted.qty),CONVERT(varbinary(max),inserted.price),CONVERT(varbinary(max),inserted.purchase_price)," +
              "CONVERT(varbinary(max),inserted.work_price),CONVERT(varbinary(max),inserted.work_sell),CONVERT(varbinary(max),inserted.work_cost)," +
              "CONVERT(varbinary(max),inserted.num),CONVERT(varbinary(max),inserted.basis),CONVERT(varbinary(max),inserted.name)," +
              "CONVERT(varbinary(max),inserted.unit),CONVERT(varbinary(max),inserted.note),CONVERT(varbinary(max),inserted.area_manual)," +
              "CONVERT(varbinary(max),inserted.cost_note),CONVERT(varbinary(max),inserted.cost_color)";
        sql.Append($",src_system bigint NOT NULL,dst_system bigint NOT NULL,src_parent bigint NULL,dst_parent bigint NULL,[order] bigint NOT NULL,formula varbinary(max) NULL{extraDeclaration},catalog_item_id bigint NULL,source_row bigint NULL{nativeDeclaration}");
        sql.Append(");");
        // Compile one physical INSERT per batch. Keep single-row trigger semantics,
        // exact source order and the physical OUTPUT that links each child.
        sql.Append("""
            DECLARE @plan TABLE(seq int PRIMARY KEY,src bigint NOT NULL,src_system bigint NOT NULL,
                dst_system bigint NOT NULL,src_parent bigint NULL,prior_parent bigint NULL,
                remapped bit NOT NULL,new_extra nvarchar(max) NULL,old_extra nvarchar(max) NULL);
            INSERT @plan VALUES
            """);
        var expected = new HashSet<long>();
        var systemParameters = new Dictionary<long, (string Source, string Target)>();
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (expected.Contains(row.Id) || made.ContainsKey(row.Id)) throw new DBConcurrencyException("Повтор исходной позиции при копировании.");
            var suffix = index.ToString(CultureInfo.InvariantCulture);
            var source = "@id" + suffix;
            if (!systemParameters.TryGetValue(row.System, out var bound))
            {
                bound = ("@sourceSystem" + suffix, "@targetSystem" + suffix);
                command.Parameters.Add(bound.Source, SqlDbType.BigInt).Value = row.System;
                command.Parameters.Add(bound.Target, SqlDbType.BigInt).Value = systems[row.System];
                systemParameters.Add(row.System, bound);
            }
            var (sourceSystem, targetSystem) = bound;
            command.Parameters.Add(source, SqlDbType.BigInt).Value = row.Id;
            var parent = "NULL";
            var originalParent = "NULL";
            if (row.Parent is long parentId)
            {
                originalParent = "@oldParent" + suffix;
                command.Parameters.Add(originalParent, SqlDbType.BigInt).Value = parentId;
                if (made.TryGetValue(parentId, out var mapped))
                {
                    parent = "@parent" + suffix;
                    command.Parameters.Add(parent, SqlDbType.BigInt).Value = mapped;
                }
                else if (!expected.Contains(parentId))
                    throw new DBConcurrencyException("Родитель не скопирован перед комплектующим.");
            }
            var extra = "0,NULL,NULL";
            if (remapExtra is not null)
            {
                var originalExtra = row.Extra ?? "";
                var remapped = remapExtra(originalExtra);
                if (!string.Equals(originalExtra, remapped, StringComparison.Ordinal))
                {
                    command.Parameters.Add("@extra" + suffix, SqlDbType.NVarChar, -1).Value = remapped;
                    command.Parameters.Add("@extraBefore" + suffix, SqlDbType.NVarChar, -1).Value = (object?)row.Extra ?? DBNull.Value;
                    extra = $"1,@extra{suffix},@extraBefore{suffix}";
                }
            }
            if (index != 0) sql.Append(',');
            sql.Append($"({suffix},{source},{sourceSystem},{targetSystem},{originalParent},{parent},{extra})");
            expected.Add(row.Id);
        }
        sql.Append($"""
            ;
            DECLARE @i int=0,@count int={rows.Count},@src bigint,@sy bigint,@dstSy bigint,@oldParent bigint,
                @parent bigint,@changed bit,@newExtra nvarchar(max),@oldExtra nvarchar(max);
            WHILE @i<@count
            BEGIN
                SELECT @src=src,@sy=src_system,@dstSy=dst_system,@oldParent=src_parent,@parent=prior_parent,
                    @changed=remapped,@newExtra=new_extra,@oldExtra=old_extra FROM @plan WHERE seq=@i;
                IF @@ROWCOUNT<>1 THROW 51007,'Missing copy plan row',1;
                IF @oldParent IS NOT NULL AND @parent IS NULL
                BEGIN
                    SET @parent=(SELECT dst FROM @made WHERE src=@oldParent);
                    IF @parent IS NULL THROW 51007,'Missing exact copied parent',1;
                END;
                INSERT dbo.positions(system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,
                  purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,area_manual,
                  work_price,cost_note,cost_color,work_sell,work_cost)
                OUTPUT @src,inserted.id,@sy,inserted.system_id,@oldParent,inserted.parent_id,inserted.[order],
                  CONVERT(varbinary(max),inserted.formulas),@changed,CONVERT(varbinary(max),inserted.extra_json),
                  CONVERT(varbinary(max),@oldExtra),inserted.catalog_item_id,inserted.source_row{nativeOutput} INTO @made
                SELECT @dstSy,@parent,p.catalog_item_id,p.num,p.basis,p.name,p.unit,p.qty,p.price,
                  p.purchase_price,p.note,CASE WHEN @changed=1 THEN @newExtra ELSE p.extra_json END,p.source_row,p.[order],0,p.formulas,p.area_manual,
                  p.work_price,p.cost_note,p.cost_color,p.work_sell,p.work_cost
                FROM dbo.positions p WHERE p.id=@src AND p.system_id=@sy AND ISNULL(p.out_of_kp,0)=0
                  AND (p.parent_id=@oldParent OR (p.parent_id IS NULL AND @oldParent IS NULL));
                IF @@ROWCOUNT<>1 THROW 51007,'Source position changed during copy',1;
                SET @i+=1;
            END;
            """);
        sql.Append($"INSERT #cross_copy_positions(src,dst,src_system,dst_system,src_parent,dst_parent,[order]{extraColumns},formula,catalog_item_id,source_row{nativeColumns}) SELECT src,dst,src_system,dst_system,src_parent,dst_parent,[order]{extraColumns},formula,catalog_item_id,source_row{nativeColumns} FROM @made;");
        sql.Append("SELECT src,dst FROM @made;");
        command.CommandText = sql.ToString();
        using var result = command.ExecuteReader();
        while (result.Read())
        {
            var source = SqlInteger.ReadInt64(result, 0);
            var target = SqlInteger.ReadInt64(result, 1);
            if (!expected.Remove(source) || target <= 0 || !made.TryAdd(source, target))
                throw new DBConcurrencyException("Неоднозначный результат копирования позиции.");
        }
        if (result.NextResult() || expected.Count != 0)
            throw new DBConcurrencyException("Не все исходные позиции скопированы.");
    }

    // Common to a section and an entire document. Both maps capture OUTPUT
    // before triggers; terminal comparison runs after audit/receipt hooks.
    internal const string PositionNativeWitness = """
        -- Compare both live rows to physical OUTPUT, not to one another:
        -- a later trigger may alter both values in exactly the same way.
        OR EXISTS(
            SELECT k.qty_native,k.price_native,k.purchase_price_native,k.work_price_native,k.work_sell_native,k.work_cost_native,
                k.qty_native,k.price_native,k.purchase_price_native,k.work_price_native,k.work_sell_native,k.work_cost_native
            EXCEPT SELECT CONVERT(varbinary(max),s.qty),CONVERT(varbinary(max),s.price),CONVERT(varbinary(max),s.purchase_price),
                CONVERT(varbinary(max),s.work_price),CONVERT(varbinary(max),s.work_sell),CONVERT(varbinary(max),s.work_cost),
                CONVERT(varbinary(max),d.qty),CONVERT(varbinary(max),d.price),CONVERT(varbinary(max),d.purchase_price),
                CONVERT(varbinary(max),d.work_price),CONVERT(varbinary(max),d.work_sell),CONVERT(varbinary(max),d.work_cost))
        -- Separate lengths preserve trailing zero bytes under SQL binary comparison.
        OR EXISTS(
            SELECT DATALENGTH(k.num_native),k.num_native,DATALENGTH(k.basis_native),k.basis_native,
                DATALENGTH(k.name_native),k.name_native,DATALENGTH(k.unit_native),k.unit_native,
                DATALENGTH(k.note_native),k.note_native,DATALENGTH(k.area_manual_native),k.area_manual_native,
                DATALENGTH(k.cost_note_native),k.cost_note_native,DATALENGTH(k.cost_color_native),k.cost_color_native,
                DATALENGTH(k.num_native),k.num_native,DATALENGTH(k.basis_native),k.basis_native,
                DATALENGTH(k.name_native),k.name_native,DATALENGTH(k.unit_native),k.unit_native,
                DATALENGTH(k.note_native),k.note_native,DATALENGTH(k.area_manual_native),k.area_manual_native,
                DATALENGTH(k.cost_note_native),k.cost_note_native,DATALENGTH(k.cost_color_native),k.cost_color_native
            EXCEPT SELECT DATALENGTH(s.num),CONVERT(varbinary(max),s.num),DATALENGTH(s.basis),CONVERT(varbinary(max),s.basis),
                DATALENGTH(s.name),CONVERT(varbinary(max),s.name),DATALENGTH(s.unit),CONVERT(varbinary(max),s.unit),
                DATALENGTH(s.note),CONVERT(varbinary(max),s.note),DATALENGTH(s.area_manual),CONVERT(varbinary(max),s.area_manual),
                DATALENGTH(s.cost_note),CONVERT(varbinary(max),s.cost_note),DATALENGTH(s.cost_color),CONVERT(varbinary(max),s.cost_color),
                DATALENGTH(d.num),CONVERT(varbinary(max),d.num),DATALENGTH(d.basis),CONVERT(varbinary(max),d.basis),
                DATALENGTH(d.name),CONVERT(varbinary(max),d.name),DATALENGTH(d.unit),CONVERT(varbinary(max),d.unit),
                DATALENGTH(d.note),CONVERT(varbinary(max),d.note),DATALENGTH(d.area_manual),CONVERT(varbinary(max),d.area_manual),
                DATALENGTH(d.cost_note),CONVERT(varbinary(max),d.cost_note),DATALENGTH(d.cost_color),CONVERT(varbinary(max),d.cost_color))
        OR k.dst_extra_remapped IS NULL
        OR EXISTS(
            SELECT DATALENGTH(k.dst_extra),k.dst_extra
            EXCEPT SELECT DATALENGTH(d.extra_json),CONVERT(varbinary(max),d.extra_json))
        OR EXISTS(
            SELECT DATALENGTH(CASE WHEN k.dst_extra_remapped=1 THEN k.src_extra ELSE k.dst_extra END),
                CASE WHEN k.dst_extra_remapped=1 THEN k.src_extra ELSE k.dst_extra END
            EXCEPT SELECT DATALENGTH(s.extra_json),CONVERT(varbinary(max),s.extra_json))
        """;
}

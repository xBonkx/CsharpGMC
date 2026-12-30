using System.Data;
using Microsoft.Data.SqlClient;
using Section = GmcSmeta.Core.Db.SqlSectionOrderOriginal.Entry;
using Position = GmcSmeta.Core.Db.SqlSystemCopyCommand.Position;

namespace GmcSmeta.Core.Db;

internal static partial class SqlKpCopyUndoSql
{
    private const string SystemCopyHint = " WITH (ROWLOCK,HOLDLOCK,FORCESEEK)";
    private const string SystemShapesSql = MapsSql + SqlSystemCopyCommand.PositionShapeSql + SqlSystemCopyCommand.SectionShapeSql;

    internal static bool IsSystemSchemaEligible(SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted)) return false;
        using var cmd = new SqlCommand(SchemaSql(systemOnly: true), conn, tx);
        using var cancel = SqlReadCancellation.Register(cmd, token);
        return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
    }

    private static string Reject(string probe) =>
        "IF EXISTS(" + probe + ") THROW 51007,N'Копия системы используется или изменилась',1;\n";

    // The reviewed FK list also includes semantic links that may lack a constraint.
    // An internal parent link is permitted only with its original owner and exact child.
    private static string IncomingSystemCopySql(Side target, bool allowChildren)
    {
        return string.Concat(Incoming.Where(e => e.Target == target).Select(e =>
        {
            var own = "";
            if (allowChildren && e.AllowOwnChildren)
                own = target == Side.Position
                    ? " WHERE NOT EXISTS(SELECT 1 FROM @expectedPositions own" +
                      " WHERE own.id=d.id AND own.parent_id=m.id AND own.system_id=d.system_id)"
                    : " WHERE NOT EXISTS(SELECT 1 FROM @expectedSections own" +
                      " WHERE own.id=d.id AND own.parent_id=m.id AND d.contract_id=@doc)";
            return Reject("SELECT 1 FROM dbo." + e.Table + " d" + SystemCopyHint +
                " JOIN @" + Table(target) + " m ON d.[" + e.Column + "]=m.id" + own);
        }));
    }

    private static string PositionsInCopiedSystemsSql(bool allowOwn) =>
        Reject("SELECT 1 FROM @systems m JOIN dbo.positions d" + SystemCopyHint +
            " ON d.system_id=m.id" + (allowOwn ? " WHERE NOT EXISTS(SELECT 1 FROM @expectedPositions own" +
            " WHERE own.id=d.id AND own.system_id=m.id)" : ""));

    // Collapsed rows refer to their native home section through JSON, not
    // a foreign key. Keep the existing section-local seek for readback
    // and use the same probe without an owner filter only during deletion.
    internal static string AreaOriginProbe(string targetSystemsSql,string? documentSql=null,string? allowedOwnSql=null)
    {
        var source=documentSql is null ? "dbo.positions d LEFT JOIN dbo.systems sy ON sy.id=d.system_id" :
            "dbo.systems sy"+SystemCopyHint+" JOIN dbo.positions d"+SystemCopyHint+" ON d.system_id=sy.id";
        return BuildAreaOriginProbe(source,targetSystemsSql,documentSql,allowedOwnSql);
    }

    // Only the ordinary populated live-tree capture which already proved
    // systems.id unique uses this exact correlated-owner variant. For an own
    // position, a matching native system and target owner are still required;
    // missing/NULL/foreign system owners never grant the exemption. Avoid a
    // global LEFT JOIN while keeping the original JSON and target key probe.
    internal static string OrdinaryPopulatedAreaOriginProbe() =>
        BuildAreaOriginProbe("dbo.positions d","SELECT id FROM @systems",null,
            "SELECT 1 FROM @positions own JOIN dbo.systems sy ON sy.id=d.system_id AND sy.contract_id=@target WHERE own.id=d.id");

    private static string BuildAreaOriginProbe(string source,string targetSystemsSql,string? documentSql,string? allowedOwnSql)
    {
        return "SELECT 1 FROM "+source+
            " CROSS APPLY OPENJSON(CASE WHEN ISJSON(d.extra_json)=1 THEN d.extra_json ELSE N'{}' END) j"+
            " JOIN ("+targetSystemsSql+") m ON m.id=TRY_CONVERT(bigint,j.value)"+
            " WHERE j.[key]=N'm2_sys'"+(documentSql is null ? "" : " AND sy.contract_id="+documentSql)+
            (allowedOwnSql is null ? "" : " AND NOT EXISTS("+allowedOwnSql+")");
    }

    private static string AreaOriginSql(bool allowOwn) =>
        Reject(AreaOriginProbe("SELECT id FROM @systems","@doc",allowOwn ?
            "SELECT 1 FROM @expectedPositions own WHERE own.id=d.id AND own.system_id=d.system_id" : null));

    // The native FK/table surface already has exact indexed absence probes.
    // These are the two additional semantic edges (global stable @position
    // references and native m2 home sections) that no FK/index can certify.
    // Call once per actual destructive packet before DML and after journal,
    // never from a UI/read-only snapshot or once per selected row.
    internal static void RequireSemanticDeletionEdges(SqlConnection conn,SqlTransaction tx,long contract,
        IReadOnlyCollection<long> positions,IReadOnlyCollection<long> systems,bool allowOwnedAreaOrigins,
        bool requireSchema,CancellationToken token,bool verifyRetiredPositions=false,bool snapshotPreview=false,bool ordinaryPopulatedAreaCorrelation=false)
    {
        if(contract<=0 || !ReferenceEquals(tx.Connection,conn) ||
            (tx.IsolationLevel is not (IsolationLevel.ReadCommitted or IsolationLevel.Serializable) &&
                !(snapshotPreview && tx.IsolationLevel==IsolationLevel.Snapshot)) ||
            positions.Count+(long)systems.Count>SqlWriteGeneratedIds.MaxCount ||
            positions.Any(id=>id<=0) || systems.Any(id=>id<=0) ||
            positions.Distinct().Count()!=positions.Count || systems.Distinct().Count()!=systems.Count)
            throw SqlSystemCopyCommand.Changed();
        if(ordinaryPopulatedAreaCorrelation && (!allowOwnedAreaOrigins || requireSchema || verifyRetiredPositions || systems.Count==0 ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted)))
            throw new SqlWriteDependencyException("Invalid ordinary populated area-origin capture.");
        var sql=MapsSql+(requireSchema ? SchemaSql(systemOnly:true,requireSeekIndexes:false) : "SELECT CONVERT(bit,1);");
        if(systems.Count!=0)
        {
            var areaProbe=ordinaryPopulatedAreaCorrelation ? OrdinaryPopulatedAreaOriginProbe() :
                AreaOriginProbe("SELECT id FROM @systems",allowedOwnSql:allowOwnedAreaOrigins ?
                    "SELECT 1 FROM @positions own WHERE own.id=d.id AND sy.contract_id=@target" : null);
            sql+="SELECT CONVERT(bit,CASE WHEN EXISTS("+areaProbe+") THEN 0 ELSE 1 END);";
        }
        if(verifyRetiredPositions)
        {
            // Individual area expansion historically checked this only at
            // DELETE. Audit/receipt triggers must not introduce new links.
            var incoming=Incoming.Where(e=>e.Target==Side.Position).Select(e=>(e.Table,e.Column))
                .Append(("positions","id"));
            sql+="SELECT CONVERT(bit,CASE WHEN "+string.Join(" OR ",incoming.Select(e=>
                "EXISTS(SELECT 1 FROM @positions m JOIN dbo."+e.Item1+" d WITH (HOLDLOCK) ON d.["+e.Item2+"]=m.id)"))+
                " THEN 0 ELSE 1 END);";
        }
        if(positions.Count!=0)
            sql+=SqlActExtraCommand.IncomingExtraReferencesQuery("SELECT id FROM @positions");
        using var cmd=BindTargets(conn,tx,contract,systems,positions,sql);
        if(positions.Count!=0)
            cmd.Parameters.Add("@maxOriginalRowsPlusOne",SqlDbType.Int).Value=SqlActExtraCommand.MaxOriginalRows+1;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read() || !SqlFlag.Read(reader,0) || reader.Read())
            throw new SqlWriteDependencyException("Не подтверждены таблицы и входящие связи удаления КП.");
        if(systems.Count!=0 && (!reader.NextResult() || !reader.Read() || !SqlFlag.Read(reader,0) || reader.Read()))
            throw new SqlWriteDependencyException("Сохранившаяся позиция м² ссылается на удаляемый раздел.");
        if(verifyRetiredPositions && (!reader.NextResult() || !reader.Read() || !SqlFlag.Read(reader,0) || reader.Read()))
            throw new SqlWriteDependencyException("После удаления м² появилась входящая связь.");
        if(positions.Count!=0)
            SqlActExtraCommand.RequireNoIncomingExtraReferences(reader,positions.ToHashSet(),token,SqlWriteGeneratedIds.MaxCount);
        if(reader.NextResult()) throw new InvalidDataException("Неоднозначные внешние ссылки удаления КП.");
    }

    internal static string SystemDependencySql(bool removed) => SystemShapesSql + SystemDependencyProbes(removed);

    private static string SystemDependencyProbes(bool removed) =>
        IncomingSystemCopySql(Side.Position, !removed) + IncomingSystemCopySql(Side.System, !removed) +
        PositionsInCopiedSystemsSql(!removed) + AreaOriginSql(!removed) + (removed ?
            Reject("SELECT 1 FROM @systems m JOIN dbo.systems d" + SystemCopyHint + " ON d.id=m.id") +
            Reject("SELECT 1 FROM @positions m JOIN dbo.positions d" + SystemCopyHint + " ON d.id=m.id") : "");

    // Existing exact removed-edge/PK probes also prove trash-only absence of
    // old physical stage rows. There is no generated copy map or DML here.
    internal static string RemovedStageRowsSql=>MapsSql+SystemDependencyProbes(removed:true);
    internal static void RequireRemovedStageRows(SqlConnection conn,SqlTransaction tx,long oldStage,
        IReadOnlyList<long> systems,IReadOnlyList<long> positions,CancellationToken token)
    {
        if(oldStage<=0 || systems.Count==0 || systems.Count+(long)positions.Count>SqlWriteGeneratedIds.MaxCount ||
            systems.Any(id=>id<=0)||positions.Any(id=>id<=0)||systems.Distinct().Count()!=systems.Count||
            positions.Distinct().Count()!=positions.Count||!IsSystemSchemaEligible(conn,tx,token))
            throw new SqlWriteDependencyException("Не подтверждены адресные связи удалённых строк этапа.");
        using var cmd=BindTargets(conn,tx,oldStage,systems,positions,RemovedStageRowsSql);
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=oldStage;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        try { cmd.ExecuteNonQuery(); }
        catch(SqlException ex) when(ex.Number==51007)
        { throw new SqlWriteDependencyException("Сохранённые строки этапа используются или уже существуют. Снимок оставлен в корзине."); }
    }

    internal static void RequireSystemEdgesUnoccupied(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap map,
        IReadOnlyList<Position> positions, IReadOnlyList<Section> copiedSections, long contract, bool removed)
    {
        using var cmd = BindSystemCopy(conn, tx, map, positions, copiedSections, contract, SystemDependencySql(removed));
        cmd.ExecuteNonQuery();
        if(removed) RequireSemanticDeletionEdges(conn,tx,contract,positions.Select(p=>p.Id).ToArray(),
            copiedSections.Select(s=>s.Id).ToArray(),allowOwnedAreaOrigins:false,requireSchema:false,default);
    }

    // DELETE triggers can add a new dependent between the initial proof and a later
    // delete. Recheck the relevant locked edge ranges before each possible cascade.
    internal static string SystemRemovalSql => BuildSystemRemovalSql(flatRoots:false);

    internal const string OwnChildRemovalSql = """
        DELETE p FROM @expectedPositions m JOIN dbo.positions p
            ON p.id=m.id AND p.system_id=m.system_id AND p.parent_id=m.parent_id AND p.[order]=m.ord
            JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@doc
            WHERE m.parent_id IS NOT NULL OPTION(FORCE ORDER,LOOP JOIN);
        IF @@ROWCOUNT<>@childCount THROW 51007,N'Не подтверждено удаление собственных комплектующих',1;
        """;

    internal static string OwnPositionRemovalSql => OwnChildRemovalSql + IncomingSystemCopySql(Side.Position, allowChildren: false) + """
        DELETE p FROM @expectedPositions m JOIN dbo.positions p
            ON p.id=m.id AND p.system_id=m.system_id AND p.[order]=m.ord
            JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=@doc
            WHERE p.parent_id IS NULL AND m.parent_id IS NULL OPTION(FORCE ORDER,LOOP JOIN);
        IF @@ROWCOUNT<>@rootCount THROW 51007,N'Не подтверждено удаление собственных позиций',1;
        """;

    internal static string BuildSystemRemovalSql(bool flatRoots) => SystemShapesSql + OwnPositionRemovalSql +
        PositionsInCopiedSystemsSql(false) + IncomingSystemCopySql(Side.System, allowChildren: true) + """
        DELETE sy FROM @expectedSections m JOIN dbo.systems sy
            ON sy.id=m.id AND sy.parent_id=m.parent_id AND sy.[order]=m.ord
            WHERE m.parent_id=@target AND sy.contract_id=@doc OPTION(FORCE ORDER,LOOP JOIN);
        IF @@ROWCOUNT<>
        """ + (flatRoots ? "0" : "@systemCount-1") + """
         THROW 51007,N'Не подтверждено удаление собственных подразделов',1;
        """ + PositionsInCopiedSystemsSql(false) + IncomingSystemCopySql(Side.System, allowChildren: false) + """
        DELETE sy FROM @expectedSections m JOIN dbo.systems sy
            ON sy.id=m.id AND sy.[order]=m.ord AND (sy.parent_id=m.parent_id OR (sy.parent_id IS NULL AND m.parent_id IS NULL))
            WHERE
        """ + (flatRoots ? " m.parent_id IS NULL" : " m.id=@target") + """
         AND sy.contract_id=@doc OPTION(FORCE ORDER,LOOP JOIN);
        IF @@ROWCOUNT<>
        """ + (flatRoots ? "@systemCount" : "1") + """
         THROW 51007,N'Не подтверждено удаление собственной системы',1;
        UPDATE dbo.systems SET [order]=[order]-@systemCount WHERE contract_id=@doc AND [order]>@lastOrder;
        IF @@ROWCOUNT<>@shifted THROW 51007,N'Не подтверждён восстановленный порядок',1;
        """;

    internal static void RemoveOnlySystemCopy(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap map,
        IReadOnlyList<Position> positions, IReadOnlyList<Section> copiedSections, long contract, int shifted)
    {
        RequireSemanticDeletionEdges(conn,tx,contract,positions.Select(p=>p.Id).ToArray(),
            copiedSections.Select(s=>s.Id).ToArray(),allowOwnedAreaOrigins:true,requireSchema:false,default);
        using var cmd = BindSystemCopy(conn, tx, map, positions, copiedSections, contract, SystemRemovalSql);
        var children = positions.Count(p => p.ParentId is not null);
        cmd.Parameters.Add("@childCount", SqlDbType.Int).Value = children;
        cmd.Parameters.Add("@rootCount", SqlDbType.Int).Value = positions.Count - children;
        cmd.Parameters.Add("@systemCount", SqlDbType.Int).Value = copiedSections.Count;
        cmd.Parameters.Add("@lastOrder", SqlDbType.Int).Value = copiedSections.Max(e => e.Order);
        cmd.Parameters.Add("@shifted", SqlDbType.Int).Value = shifted;
        cmd.ExecuteNonQuery();
    }

    // A set of appended roots has no source graph. The protected input order identifies
    // every root and the exact positions beneath it, including coincident IDs across tables.
    // Parent ordinals are 1-based in imported-position order; zero means root.
    // The writer stages each root followed immediately by its own direct children.
    internal static bool IsAppendedFamilyLayout(int[] counts,int[]? parents)
    {
        if (parents is null) return true;
        if (counts.Length==0 || counts.Any(n=>n<1) || counts.Sum(n=>(long)n)!=parents.Length) return false;
        bool hasChild=false;
        for (int section=0,index=0; section<counts.Length; section++)
        {
            int root=0;
            for (int row=0; row<counts[section]; row++,index++)
            {
                if (parents[index]==0) root=index+1;
                else if (root!=0 && parents[index]==root) hasChild=true;
                else return false; // another section, child of child, forward or stale root
            }
        }
        return hasChild; // an all-root packet always uses its existing encoding
    }

    internal static (Section[] Sections, Position[] Rows) AppendedShape(long[] ids, int firstOrder, int[] rowCounts, int[]? parents=null)
    {
        if (firstOrder < 0 || rowCounts.Length == 0 || rowCounts.Any(count => count <= 0) ||
            ids.Length > SqlWriteGeneratedIds.MaxCount || (long)firstOrder + rowCounts.Length - 1 > int.MaxValue ||
            rowCounts.Sum(count => (long)count) + rowCounts.Length != ids.Length || ids.Any(id => id is <= 0 or > int.MaxValue) ||
            !IsAppendedFamilyLayout(rowCounts,parents))
            throw SqlSystemCopyCommand.Changed();
        var sections = new Section[rowCounts.Length];
        var rows = new Position[ids.Length - sections.Length];
        var sectionIds = new HashSet<long>();
        var positionIds = new HashSet<long>();
        for (int section = 0, index = 0; section < sections.Length; section++)
        {
            long system = ids[section];
            if (!sectionIds.Add(system)) throw SqlSystemCopyCommand.Changed();
            sections[section] = new(system, null, checked(firstOrder + section));
            for (int row = 0; row < rowCounts[section]; row++, index++)
            {
                long id = ids[sections.Length + index];
                if (!positionIds.Add(id)) throw SqlSystemCopyCommand.Changed();
                int parent=parents?[index] ?? 0;
                rows[index] = new(id, parent==0 ? null : ids[sections.Length+parent-1], row, system);
            }
        }
        return (sections,rows);
    }

    internal static void ProveAppendedSections(SqlConnection conn, SqlTransaction tx, long contract,
        long[] ids, int firstOrder, int[] rowCounts, bool absent, bool remove, CancellationToken token, int[]? parents=null)
    {
        if (contract <= 0 || !IsSystemSchemaEligible(conn, tx, token) ||
            remove && (absent || tx.IsolationLevel != IsolationLevel.ReadCommitted))
            throw SqlSystemCopyCommand.Changed();
        var (sections,rows) = AppendedShape(ids, firstOrder, rowCounts, parents);
        void Run(string sql, bool deleting)
        {
            using var cmd = BindTargets(conn,tx,sections[0].Id,sections.Select(s=>s.Id),rows.Select(p=>p.Id),sql);
            cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value = contract;
            SqlSystemCopyCommand.BindPositionShape(cmd, rows);
            SqlSystemCopyCommand.BindSectionShape(cmd, sections);
            if (deleting)
            {
                int children=parents?.Count(n=>n!=0) ?? 0;
                cmd.Parameters.Add("@childCount",SqlDbType.Int).Value=children;
                cmd.Parameters.Add("@rootCount",SqlDbType.Int).Value=rows.Length-children;
                cmd.Parameters.Add("@systemCount",SqlDbType.Int).Value=sections.Length;
                cmd.Parameters.Add("@lastOrder",SqlDbType.Int).Value=sections[^1].Order;
                cmd.Parameters.Add("@shifted",SqlDbType.Int).Value=0;
            }
            using var cancel = SqlReadCancellation.Register(cmd,token);
            cmd.ExecuteNonQuery();
        }
        // The digest covers all native column values; also require the protected
        // ordinal map itself to resolve to these ranks and owners, not only to a set.
        var exact = absent ? "" :
            Reject("SELECT 1 FROM @expectedSections e WHERE NOT EXISTS(SELECT 1 FROM dbo.systems s" + SystemCopyHint +
                " WHERE s.id=e.id AND s.contract_id=@doc AND s.parent_id IS NULL AND s.stage_sys_src IS NULL AND s.[order]=e.ord)") +
            Reject("SELECT 1 FROM @expectedPositions e WHERE NOT EXISTS(SELECT 1 FROM dbo.positions p" + SystemCopyHint +
                " WHERE p.id=e.id AND p.system_id=e.system_id AND (p.parent_id=e.parent_id OR p.parent_id IS NULL AND e.parent_id IS NULL) AND p.stage_src IS NULL AND p.[order]=e.ord)");
        Run(SystemDependencySql(absent) + exact,false);
        if (remove) Run(BuildSystemRemovalSql(flatRoots:true),true);
    }

    internal readonly record struct RootAppendTarget(long Id,int Order);

    internal static Position[] AppendedRootsShape(long section,long[] positions,int order) =>
        AppendedRootsShape([new(section,order)],positions,[positions.Length]);

    internal static Position[] AppendedRootsShape(RootAppendTarget[] targets,long[] positions,int[] counts,int[]? parents=null)
    {
        if(targets.Length<1 || targets.Length!=counts.Length || counts.Any(n=>n<1) ||
            counts.Sum(n=>(long)n)!=positions.Length || (long)positions.Length+targets.Length>SqlWriteGeneratedIds.MaxCount ||
            positions.Any(id=>id is <=0 or >int.MaxValue) || positions.Distinct().Count()!=positions.Length ||
            targets.Select(t=>t.Id).Distinct().Count()!=targets.Length || !IsAppendedFamilyLayout(counts,parents))throw SqlSystemCopyCommand.Changed();
        var shape=new Position[positions.Length];
        for(int section=0,index=0;section<targets.Length;section++)
        {
            var target=targets[section];
            if(target.Id is <=0 or >int.MaxValue || target.Order<0 || (long)target.Order+counts[section]-1>int.MaxValue)
                throw SqlSystemCopyCommand.Changed();
            for(int row=0;row<counts[section];row++,index++)
            {
                int parent=parents?[index]??0;
                shape[index]=new(positions[index],parent==0 ? null : positions[parent-1],checked(target.Order+row),target.Id);
            }
        }
        return shape;
    }

    // Existing section is not owned by an append. Prove only the generated
    // rows, using the shared direct-family shape and child-first deletion when needed.
    internal static Position[] AppendedChildrenShape(RootAppendTarget target,long parent,long[] positions) =>
        AppendedChildrenShape([target],[parent],positions,[positions.Length]);

    internal static Position[] AppendedChildrenShape(RootAppendTarget[] targets,long[] parents,long[] positions,int[] counts)
    {
        if(parents.Length!=targets.Length || counts.Length!=targets.Length || counts.Any(n=>n<1) || counts.Sum(n=>(long)n)!=positions.Length)throw SqlSystemCopyCommand.Changed();
        int index=0;
        var spans=targets.Select((target,i)=>{
            var span=new SqlServerExcelPositionBatch.ExternalParent(target.Id,parents[i],index,counts[i],target.Order);
            index=checked(index+counts[i]);return span;
        }).ToArray();
        return AppendedChildrenShape(spans,positions);
    }

    internal static Position[] AppendedChildrenShape(SqlServerExcelPositionBatch.ExternalParent[] spans,long[] positions)
    {
        if(!SqlServerExcelPositionBatch.ValidExternalParents(spans) || spans.Sum(p=>(long)p.Count)!=positions.Length)throw SqlSystemCopyCommand.Changed();
        var domains=spans.GroupBy(p=>p.SystemId).ToArray();
        return AppendedRootsAndChildrenShape(domains.Select(g=>new RootAppendTarget(g.Key,g.First().Order)).ToArray(),positions,
            domains.Select(g=>g.Sum(p=>p.Count)).ToArray(),null,spans);
    }

    internal static Position[] AppendedRootsAndChildrenShape(RootAppendTarget[] targets,long[] positions,int[] counts,int[]? parents,
        SqlServerExcelPositionBatch.ExternalParent[] spans)
    {
        if(!SqlServerExcelPositionBatch.ValidExternalParents(spans,targets.Select(t=>t.Id).ToArray(),allowGaps:true) ||
            positions.Intersect(spans.Select(p=>p.ParentId)).Any() || targets.Length!=counts.Length)throw SqlSystemCopyCommand.Changed();
        var external=spans.ToLookup(p=>p.SystemId);
        // For external-only sections the source order can differ from physical
        // order. Their exact rank windows below replace the contiguous-root shape.
        var shape=AppendedRootsShape(targets.Select(t=>external.Contains(t.Id) ? t with {Order=0} : t).ToArray(),positions,counts,parents);
        int index=0;
        for(int section=0;section<targets.Length;section++)
        {
            int end=checked(index+counts[section]);
            if(external.Contains(targets[section].Id))
            {
                var domain=external[targets[section].Id];
                foreach(var span in domain)
                {
                    if(span.FirstIndex!=index || (long)index+span.Count>end)throw SqlSystemCopyCommand.Changed();
                    for(int row=0;row<span.Count;row++,index++)
                    {
                        if(shape[index].ParentId is not null)throw SqlSystemCopyCommand.Changed();
                        shape[index]=shape[index] with {ParentId=span.ParentId,Order=checked(span.Order+row)};
                    }
                }
                if(index==end)
                {
                    if(domain.First().Order!=targets[section].Order)throw SqlSystemCopyCommand.Changed();
                }
                else
                {
                    // The rest of this physical section is the newly appended
                    // root tail: it follows every generated external child rank.
                    int start=index,tail=targets[section].Order;
                    if(tail<0 || (long)tail+end-start-1>int.MaxValue || domain.Any(span=>(long)span.Order+span.Count>tail))
                        throw SqlSystemCopyCommand.Changed();
                    for(;index<end;index++)
                    {
                        if(parents is not null && parents[index]>0 && parents[index]<=start)throw SqlSystemCopyCommand.Changed();
                        shape[index]=shape[index] with {Order=checked(tail+(index-start))};
                    }
                }
            }
            else index=end;
        }
        return shape;
    }

    internal static void ProveAppendedRoots(SqlConnection conn,SqlTransaction tx,long contract,
        RootAppendTarget[] targets,long[] positions,int[] counts,bool absent,bool remove,CancellationToken token,int[]? parents=null) =>
        ProveAppendedPositions(conn,tx,contract,AppendedRootsShape(targets,positions,counts,parents),absent,remove,token,ownFamily:parents is not null);

    internal static void ProveAppendedChildren(SqlConnection conn,SqlTransaction tx,long contract,RootAppendTarget[] targets,long[] positions,int[] counts,
        int[]? parents,SqlServerExcelPositionBatch.ExternalParent[] spans,bool absent,bool remove,CancellationToken token) =>
        ProveAppendedPositions(conn,tx,contract,AppendedRootsAndChildrenShape(targets,positions,counts,parents,spans),absent,remove,token,
            ownFamily:parents is not null,externalChildren:true);

    private static void ProveAppendedPositions(SqlConnection conn,SqlTransaction tx,long contract,Position[] shape,
        bool absent,bool remove,CancellationToken token,bool ownFamily=false,bool externalChildren=false)
    {
        if (contract<=0 || !IsSystemSchemaEligible(conn,tx,token) ||
            remove && (absent || tx.IsolationLevel!=IsolationLevel.ReadCommitted))throw SqlSystemCopyCommand.Changed();
        const string exact="""
            p.id=e.id AND p.system_id=e.system_id AND (p.parent_id=e.parent_id OR p.parent_id IS NULL AND e.parent_id IS NULL)
            AND p.stage_src IS NULL AND p.[order]=e.ord
            AND sy.contract_id=@doc AND sy.parent_id IS NULL AND sy.stage_sys_src IS NULL
            """;
        var sql=MapsSql+SqlSystemCopyCommand.PositionShapeSql+IncomingSystemCopySql(Side.Position,allowChildren:ownFamily && !absent)+
            (absent ? Reject("SELECT 1 FROM @positions m JOIN dbo.positions d"+SystemCopyHint+" ON d.id=m.id") :
                Reject("SELECT 1 FROM @expectedPositions e WHERE NOT EXISTS(SELECT 1 FROM dbo.positions p"+SystemCopyHint+
                    " JOIN dbo.systems sy"+SystemCopyHint+" ON sy.id=p.system_id WHERE "+exact+")"));
        if(externalChildren)sql+=Reject("SELECT 1 FROM (SELECT DISTINCT parent_id,system_id FROM @expectedPositions) e WHERE e.parent_id IS NOT NULL AND NOT EXISTS(SELECT 1 FROM @positions own WHERE own.id=e.parent_id) AND NOT EXISTS(SELECT 1 FROM dbo.positions parent"+SystemCopyHint+
            " JOIN dbo.systems sy"+SystemCopyHint+" ON sy.id=parent.system_id WHERE parent.id=e.parent_id AND parent.system_id=e.system_id AND parent.parent_id IS NULL AND parent.stage_src IS NULL AND sy.contract_id=@doc AND sy.parent_id IS NULL AND sy.stage_sys_src IS NULL)");
        if(remove)sql+=externalChildren && shape.All(p=>p.ParentId is not null) ? OwnChildRemovalSql : ownFamily || externalChildren ? OwnPositionRemovalSql :
            "DELETE p FROM @expectedPositions e JOIN dbo.positions p ON p.id=e.id JOIN dbo.systems sy ON sy.id=p.system_id WHERE "+exact+
            " OPTION(FORCE ORDER,LOOP JOIN);\nIF @@ROWCOUNT<>@rootCount THROW 51007,N'Не подтверждено удаление собственных позиций Excel',1;";
        using var cmd=BindTargets(conn,tx,shape[0].SystemId,[],shape.Select(p=>p.Id),sql);
        SqlSystemCopyCommand.BindPositionShape(cmd,shape);
        cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=contract;
        var children=shape.Count(p=>p.ParentId is not null);
        cmd.Parameters.Add("@childCount",SqlDbType.Int).Value=children;
        cmd.Parameters.Add("@rootCount",SqlDbType.Int).Value=shape.Length-children;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        cmd.ExecuteNonQuery();
    }

    private static SqlCommand BindSystemCopy(SqlConnection conn, SqlTransaction tx, SqlKpCopyReceiptMap map,
        IReadOnlyList<Position> positions, IReadOnlyList<Section> copiedSections, long contract, string sql)
    {
        var ids = map.Sections.Select(e => e.Target).ToHashSet();
        var sections = copiedSections.OrderBy(e => e.Order).ToArray();
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.ReadCommitted ||
            contract <= 0 || sections.Length == 0 || sections.Length != ids.Count || !ids.SetEquals(sections.Select(e => e.Id)) ||
            sections[0].Id != map.TargetId || sections[0].Order < 0 ||
            (sections[0].ParentId is long parent && (ids.Contains(parent) || sections.Length != 1)) ||
            sections.Skip(1).Where((e, i) => e.ParentId != map.TargetId || e.Order != (long)sections[0].Order + i + 1).Any() ||
            positions.Count != map.Positions.Count || !map.Positions.Select(e => e.Target).ToHashSet().SetEquals(positions.Select(p => p.Id)) ||
            positions.Any(p => !ids.Contains(p.SystemId)) ||
            positions.GroupBy(p => p.SystemId).Any(g => !SqlSystemCopyCommand.IsDirectPositionGraph(g.ToArray())))
            throw SqlSystemCopyCommand.Changed();
        var cmd = Bind(conn, tx, map, sql);
        SqlSystemCopyCommand.BindPositionShape(cmd, positions);
        SqlSystemCopyCommand.BindSectionShape(cmd, copiedSections);
        cmd.Parameters.Add("@doc", SqlDbType.BigInt).Value = contract;
        return cmd;
    }
}

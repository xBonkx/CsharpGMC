using System.Data;
using System.Text.Json;
using RootTarget = GmcSmeta.Core.Db.SqlKpCopyUndoSql.RootAppendTarget;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Shared Excel row preparation, bulk insert and exact new-row proof.
/// The caller retains admission, section creation, financial policy, audit,
/// receipt and COMMIT. No connection or transaction is opened here.</summary>
internal static class SqlServerExcelPositionBatch
{
    // Range of generated source ordinals, exact existing native parent and
    // insertion ranks. Used by the collision probe, child MERGE and terminal SQL.
    internal readonly record struct ExternalParent(long SystemId,long ParentId,int FirstIndex,int Count,int Order);
    internal const string ExternalParentMapSql="OPENJSON(@externalParents) WITH(system_id bigint '$.SystemId',parent_id bigint '$.ParentId',first_idx int '$.FirstIndex',row_count int '$.Count')";
    internal static string ExternalParentMatch(string row) =>
        $"ep.system_id={row}.system_id AND {row}.idx>=ep.first_idx AND {row}.idx<ep.first_idx+ep.row_count AND {row}.parent_idx=-1";
    internal static bool ValidExternalParents(ExternalParent[] parents,long[]? sections=null,bool allowGaps=false)
    {
        if(parents.Length==0 || parents.Select(p=>p.ParentId).Distinct().Count()!=parents.Length)return false;
        int index=0;
        foreach(var p in parents)
        {
            if(p.SystemId is <=0 or >int.MaxValue || p.ParentId is <=0 or >int.MaxValue || p.FirstIndex<index || !allowGaps && p.FirstIndex!=index ||
                p.Count<1 || p.Order<0 || (long)p.Order+p.Count-1>int.MaxValue || (long)p.FirstIndex+p.Count>SqlWriteGeneratedIds.MaxCount)return false;
            index=p.FirstIndex+p.Count;
        }
        var domains=parents.GroupBy(p=>p.SystemId).ToArray();
        if(!parents.SequenceEqual(domains.SelectMany(g=>g)))return false;
        if(sections is not null)
        {
            var keys=domains.Select(g=>g.Key).ToHashSet();
            if(!domains.Select(g=>g.Key).SequenceEqual(allowGaps ? sections.Where(keys.Contains) : sections))return false;
        }
        foreach(var domain in domains)
        {
            long end=-1;
            foreach(var p in domain.OrderBy(p=>p.Order))
            {
                if(p.Order<end)return false;
                end=(long)p.Order+p.Count;
            }
        }
        return true;
    }
    internal static void BindExternalParents(SqlCommand command,ExternalParent[] parents) =>
        command.Parameters.Add("@externalParents",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(parents);
    private static string ExternalParentJoin(string join,string alias) =>
        $"{join} {ExternalParentMapSql} ep ON {ExternalParentMatch("r")} {join} dbo.positions {alias} ON {alias}.id=ep.parent_id AND {alias}.system_id=r.system_id AND {alias}.parent_id IS NULL";

    internal static void ValidateBlock(ExcelImportBlock block, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (block.PositionCount == 0) throw new ArgumentException("Пустой блок Excel.");
        var earlierGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var section in block.Sections)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(section.Name) || section.Name.Length > 255 ||
                section.Heading.Length > 255 || section.SourceNumber.Length > 32)
                throw new ArgumentException("Недопустимый раздел Excel.");
            if (section.Parent.Length != 0 && !earlierGroups.Contains(section.Parent))
                throw new ArgumentException($"Не найден исходный родитель раздела Excel «{section.Name}».");
            if (section.Positions.Count == 0) earlierGroups.Add(section.Name);
            foreach (var root in section.Positions)
            {
                ValidatePosition(root, token);
                foreach (var child in root.Children)
                {
                    if (child.Children.Count != 0)
                        throw new ArgumentException($"Вложенное комплектующее в строке Excel {child.SourceRow} не поддерживается.");
                    ValidatePosition(child, token);
                }
            }
        }
    }

    private static void ValidatePosition(ExcelImportPosition p, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Length > 2000 ||
            p.Unit.Length > 32 || p.Number.Length > 32 || p.Note.Length > 10_000 ||
            p.Quantity < 0 || p.Price < 0 || p.PurchasePrice < 0 || p.WorkPrice < 0 ||
            Catalog.Key(p.Name, p.Unit).Length > 600 ||
            p.Extra.ContainsKey("m2") || p.Extra.ContainsKey("m2_sys") || p.Extra.ContainsKey("m2_order"))
            throw new ArgumentException($"Недопустимые данные строки Excel {p.SourceRow}.");
    }

    // Bound the client-side row buffer independently of the provider's 500-row
    // transport batches. The SQL staging table retains all rows until COMMIT.
    internal const int StagingBufferRows = 5000;
    // Bound staged UTF-16 text as well as row count. A single wider row
    // remains valid and is sent alone; this is not a new import size limit.
    internal const int StagingBufferTextChars = 4 * 1024 * 1024;

    internal static int AddSectionRows(DataTable data, long systemId, ExcelImportSection section,
        ref int nextIndex, ref long bufferedTextChars, Action<DataTable> stage, CancellationToken token,
        int firstOrder=0,string? sourceHash=null,bool externalChildren=false)
    {
        var startIndex = nextIndex;
        var index = nextIndex;
        var textChars = bufferedTextChars;
        void Add(int? parent, ExcelImportPosition position)
        {
            token.ThrowIfCancellationRequested();
            AddPosition(data, index, parent, systemId, checked(firstOrder+(index-startIndex)), position,
                ref textChars, stage, token,sourceHash);
            index = checked(index + 1);
        }
        foreach (var root in section.Positions)
        {
            // A child can be in a later buffer than its root: use the global
            // staging index, never the number of rows currently in memory.
            var rootIndex = index;
            if(externalChildren && root.Children.Count!=0)throw new DBConcurrencyException("Не подтверждена структура комплектующих Excel.");
            Add(externalChildren ? -1 : null, root);
            foreach (var child in root.Children) Add(rootIndex, child);
        }
        nextIndex = index;
        bufferedTextChars = textChars;
        return section.Positions.Count;
    }

    internal static void FlushRows(DataTable data, Action<DataTable> stage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (data.Rows.Count == 0) return;
        stage(data);
        data.Clear();
        token.ThrowIfCancellationRequested();
    }

    internal static DataTable NewTable()
    {
        var t = new DataTable();
        foreach (var (name, type) in new (string, Type)[] {
            ("idx",typeof(int)),("parent_idx",typeof(int)),("system_id",typeof(long)),
            ("row_order",typeof(int)),("catalog_key",typeof(string)),("num",typeof(string)),
            ("basis",typeof(string)),("name",typeof(string)),("unit",typeof(string)),
            ("qty",typeof(double)),("price",typeof(double)),("purchase_price",typeof(double)),
            ("work_price",typeof(double)),("note",typeof(string)),("extra_json",typeof(string)),
            ("source_row",typeof(int)) }) t.Columns.Add(name, type);
        return t;
    }

    private static void AddPosition(DataTable table, int idx, int? parent, long sectionId, int order,
        ExcelImportPosition position, ref long textChars, Action<DataTable> stage, CancellationToken token,string? sourceHash)
    {
        var extra = sourceHash is null ? ExcelSourceIdentity.InitialFromCells(position.Extra,position.Name,position.Quantity) :
            ExcelSourceIdentity.Initial(JsonSerializer.Serialize(new Dictionary<string,string>(position.Extra) { ["excel_source_sha256"]=sourceHash }),
                position.Name,position.Quantity);
        var basis = position.Extra.TryGetValue("basis", out var b) ? b[..Math.Min(64,b.Length)] : "";
        var key = Catalog.Key(position.Name, position.Unit);
        var width = (long)key.Length + position.Number.Length + basis.Length + position.Name.Length +
            position.Unit.Length + position.Note.Length + extra.Length;
        if (table.Rows.Count != 0 && textChars + width > StagingBufferTextChars)
        {
            FlushRows(table, stage, token);
            textChars = 0;
        }
        table.Rows.Add(idx, parent is int id ? id : DBNull.Value, sectionId, order,
            key, position.Number, basis, position.Name,
            position.Unit, (double)position.Quantity, (double)position.Price,
            position.PurchasePrice is decimal purchase ? (double)purchase : DBNull.Value,
            position.WorkPrice is decimal work ? (double)work : DBNull.Value,
            position.Note, extra, position.SourceRow);
        textChars += width;
        if (table.Rows.Count == StagingBufferRows || textChars >= StagingBufferTextChars)
        {
            FlushRows(table, stage, token);
            textChars = 0;
        }
    }

    internal static void CreateStaging(SqlConnection conn, SqlTransaction tx)
    {
        if (!ReferenceEquals(tx.Connection, conn))
            throw new InvalidOperationException("Excel import requires an active caller transaction.");
        using var temp = new SqlCommand(
            @"CREATE TABLE #excel_rows (
                idx INT NOT NULL PRIMARY KEY, parent_idx INT NULL, system_id BIGINT NOT NULL,
                row_order INT NOT NULL, catalog_key NVARCHAR(600) COLLATE DATABASE_DEFAULT NOT NULL,
                num NVARCHAR(32) NOT NULL, basis NVARCHAR(64) NOT NULL, name NVARCHAR(MAX) COLLATE DATABASE_DEFAULT NOT NULL,
                unit NVARCHAR(32) COLLATE DATABASE_DEFAULT NOT NULL, qty FLOAT NOT NULL, price FLOAT NOT NULL,
                purchase_price FLOAT NULL, work_price FLOAT NULL, note NVARCHAR(MAX) NOT NULL,
                extra_json NVARCHAR(MAX) NOT NULL, source_row INT NOT NULL);
              CREATE TABLE #excel_ids (idx INT NOT NULL PRIMARY KEY,id BIGINT NOT NULL UNIQUE,catalog_id BIGINT NOT NULL);
              CREATE TABLE #excel_child_ids (idx INT NOT NULL PRIMARY KEY,id BIGINT NOT NULL UNIQUE,catalog_id BIGINT NOT NULL);
              CREATE TABLE #excel_sections (
                id BIGINT NOT NULL PRIMARY KEY,contract_id BIGINT NOT NULL,parent_id BIGINT NULL,
                name NVARCHAR(255) NOT NULL,row_order INT NOT NULL,smr_amount FLOAT NULL,
                heading NVARCHAR(255) NOT NULL,source_num NVARCHAR(32) NOT NULL,
                UNIQUE(contract_id,row_order));
              CREATE TABLE #excel_area_moves (
                id BIGINT NOT NULL PRIMARY KEY,source_system_id BIGINT NOT NULL,source_order INT NOT NULL,
                system_id BIGINT NOT NULL,parent_id BIGINT NOT NULL,extra_json NVARCHAR(MAX) NOT NULL);
              CREATE TABLE #excel_area_summaries (
                id BIGINT NOT NULL PRIMARY KEY,system_id BIGINT NOT NULL,row_order INT NOT NULL,
                name NVARCHAR(MAX) NOT NULL,qty FLOAT NOT NULL,price FLOAT NOT NULL,purchase_price FLOAT NULL,
                note NVARCHAR(MAX) NOT NULL,extra_json NVARCHAR(MAX) NOT NULL);", conn, tx);
        temp.ExecuteNonQuery();
    }

    // One insertion shape for both routes. The only intentional business
    // difference is whether the new sections carry source SMR amounts.
    internal static int AddSections(SqlConnection conn, SqlTransaction tx, DataTable data,
        long contractId, ExcelImportBlock block, ref int order, ref int nextIndex,
        ref long bufferedTextChars, bool importSmr, CancellationToken token,RootTarget[]? targets=null,string? existingSourceHash=null,ExternalParent[]? externalParents=null)
    {
        if(targets is not null && (targets.Length!=block.Sections.Count || existingSourceHash is null || importSmr) ||
            externalParents is not null && (targets is null || !ValidExternalParents(externalParents,targets.Select(t=>t.Id).ToArray(),allowGaps:true)))
            throw new DBConcurrencyException("Не подтверждён состав смешанного добавления Excel.");
        var mapped = new Dictionary<string, long>(StringComparer.Ordinal);
        var externalBySection=externalParents?.ToLookup(p=>p.SystemId);
        var roots = 0;
        void Stage(DataTable rows) => StageRows(conn, tx, rows);
        using var insert = new SqlCommand("""
            INSERT dbo.systems(contract_id,parent_id,name,[order],smr_amount,heading,source_num,stage_sys_src)
            OUTPUT INSERTED.id,@contract,@parent,@name,@order,@smr,@heading,@source
              INTO #excel_sections(id,contract_id,parent_id,name,row_order,smr_amount,heading,source_num)
            VALUES(@contract,@parent,@name,@order,@smr,@heading,@source,NULL);
            SELECT id FROM #excel_sections WHERE contract_id=@contract AND row_order=@order;
            """, conn, tx);
        insert.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        var parent = insert.Parameters.Add("@parent", SqlDbType.BigInt);
        var name = insert.Parameters.Add("@name", SqlDbType.NVarChar, 255);
        var rowOrder = insert.Parameters.Add("@order", SqlDbType.Int);
        var smr = insert.Parameters.Add("@smr", SqlDbType.Float);
        var heading = insert.Parameters.Add("@heading", SqlDbType.NVarChar, 255);
        var source = insert.Parameters.Add("@source", SqlDbType.NVarChar, 32);
        int targetIndex=0;
        foreach (var section in block.Sections)
        {
            token.ThrowIfCancellationRequested();
            var target=targets?[targetIndex++];
            if(target is {Id:>0} existing)
            {
                if(section.Parent.Length!=0)throw new DBConcurrencyException("Не подтверждены новые корневые позиции Excel.");
                if(externalBySection?.Contains(existing.Id)!=true)
                    roots=checked(roots+AddSectionRows(data,existing.Id,section,ref nextIndex,ref bufferedTextChars,Stage,token,existing.Order,existingSourceHash));
                else
                {
                    int offset=0;
                    foreach(var span in externalBySection![existing.Id])
                    {
                        if(span.FirstIndex!=nextIndex || (long)offset+span.Count>section.Positions.Count)throw new DBConcurrencyException("Не подтверждён состав комплектующих Excel.");
                        var family=new ExcelImportSection{Name=section.Name};
                        family.Positions.AddRange(section.Positions.GetRange(offset,span.Count));
                        AddSectionRows(data,existing.Id,family,ref nextIndex,ref bufferedTextChars,Stage,token,span.Order,existingSourceHash,externalChildren:true);
                        offset+=span.Count;
                    }
                    if(offset<section.Positions.Count)
                    {
                        var ordinary=new ExcelImportSection{Name=section.Name};
                        ordinary.Positions.AddRange(section.Positions.Skip(offset));
                        roots=checked(roots+AddSectionRows(data,existing.Id,ordinary,ref nextIndex,ref bufferedTextChars,Stage,token,existing.Order,existingSourceHash));
                    }
                }
                continue;
            }
            if(target is {Id:0} created && created.Order!=order)throw new DBConcurrencyException("Порядок новых разделов Excel изменился.");
            long? parentId = null;
            if (section.Parent.Length != 0)
            {
                if (!mapped.TryGetValue(section.Parent, out var found))
                    throw new DBConcurrencyException("Не найден точный исходный родитель раздела Excel.");
                parentId = found;
            }
            parent.Value = parentId is long id ? id : DBNull.Value;
            name.Value = section.Name;
            rowOrder.Value = order;
            order = checked(order + 1);
            smr.Value = importSmr && section.Smr is decimal amount ? (double)amount : DBNull.Value;
            heading.Value = section.Heading;
            source.Value = section.SourceNumber;
            long systemId;
            using (var result = insert.ExecuteReader())
            {
                if (result.FieldCount != 1 || !result.Read())
                    throw new DBConcurrencyException("Нет точного ID нового раздела Excel.");
                systemId = SqlInteger.ReadInt64(result, 0);
                if (systemId <= 0 || result.Read() || result.NextResult())
                    throw new DBConcurrencyException("Неоднозначный ID нового раздела Excel.");
            }
            if (section.Positions.Count == 0) mapped[section.Name] = systemId;
            roots = checked(roots + AddSectionRows(data, systemId, section, ref nextIndex, ref bufferedTextChars, Stage, token));
        }
        return roots;
    }

    private static void StageRows(SqlConnection conn, SqlTransaction tx, DataTable data)
    {
        if (!ReferenceEquals(tx.Connection, conn))
            throw new InvalidOperationException("Excel import requires an active caller transaction.");
        using var copy = new SqlBulkCopy(conn, SqlBulkCopyOptions.Default, tx);
        copy.DestinationTableName = "#excel_rows";
        copy.BatchSize = 500;
        copy.BulkCopyTimeout = 180;
        foreach (DataColumn col in data.Columns) copy.ColumnMappings.Add(col.ColumnName, col.ColumnName);
        copy.WriteToServer(data);
    }

    // The full-section and ordinary existing-section import use the same staged
    // catalog insert, including optional OUTPUT of the protected newly created keys.
    // These two staging table/column names are fixed by their reviewed writers.
    internal static string StagedCatalogSql(bool existingSection,string? newCatalogSeek)
    {
        var table=existingSection ? "#excel_new" : "#excel_rows";
        var key=existingSection ? "[key]" : "catalog_key";
        return (newCatalogSeek is null ? "" : SqlServerDatabase.NewExcelCatalogWitnessSql) + $"""
            ;WITH source AS (
              SELECT {key} AS catalog_key,MIN(name) AS name,MIN(unit) AS unit
              FROM {table} GROUP BY {key})
            INSERT dbo.catalog_items ([key],name,unit)
            """+" "+(newCatalogSeek is null ? "" : SqlServerDatabase.NewExcelCatalogOutputSql)+"""
            SELECT src.catalog_key,src.name,src.unit FROM source src
            WHERE NOT EXISTS (SELECT 1 FROM dbo.catalog_items ci
            """+" "+(newCatalogSeek ?? "WITH (UPDLOCK,HOLDLOCK) ")+" WHERE ci.[key]=src.catalog_key)";
    }

    internal static void WriteStagedCatalog(SqlConnection conn,SqlTransaction tx,bool existingSection,string? newCatalogSeek)
    {
        using var catalog=new SqlCommand(StagedCatalogSql(existingSection,newCatalogSeek),conn,tx);
        catalog.ExecuteNonQuery();
    }

    internal static void Write(SqlConnection conn, SqlTransaction tx, DataTable data, int totalRows,
        int expectedRoots, CancellationToken token, string? newCatalogSeek = null,bool mixedExisting=false,ExternalParent[]? externalParents=null)
    {
        if (!ReferenceEquals(tx.Connection, conn) || (externalParents is null ? expectedRoots<=0 :
            !mixedExisting || expectedRoots<0 || totalRows<=0 || !ValidExternalParents(externalParents,allowGaps:expectedRoots>0) ||
            (long)externalParents[^1].FirstIndex+externalParents[^1].Count>totalRows || (long)expectedRoots+externalParents.Sum(p=>(long)p.Count)>totalRows ||
            expectedRoots==0 && externalParents.Sum(p=>(long)p.Count)!=totalRows) ||
            expectedRoots > totalRows || data.Rows.Count > totalRows)
            throw new InvalidOperationException("Excel import requires an active caller transaction and exact row counts.");
        // Only transport is chunked. All catalog/root/child DML below still uses
        // the complete staging set in the original caller-owned transaction.
        FlushRows(data, rows => StageRows(conn, tx, rows), token);
        if(mixedExisting)SqlServerExcelExistingUpdate.VerifyNewOrdinaryRoots(conn,tx,protectedCatalog:true,mixedStage:true,externalParents:externalParents);
        if(!mixedExisting || newCatalogSeek is not null)WriteStagedCatalog(conn,tx,existingSection:false,newCatalogSeek);

        // MERGE is used ONLY for INSERT: unlike INSERT..OUTPUT it can reliably output the
        // source idx, allowing children to reference their actual parent identity.
        if(expectedRoots>0)
        using (var insertTop = new SqlCommand(
            @"MERGE dbo.positions AS target
              USING (SELECT r.*,c.id AS catalog_id FROM #excel_rows r
                     JOIN dbo.catalog_items c ON c.[key]=r.catalog_key WHERE r.parent_idx IS NULL) AS src
              ON 1=0
              WHEN NOT MATCHED THEN INSERT
                (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,purchase_price,
                 note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,
                 work_price,cost_note,cost_color,work_sell,work_cost)
              VALUES (src.system_id,NULL,src.catalog_id,src.num,src.basis,src.name,src.unit,src.qty,
                      src.price,src.purchase_price,src.note,src.extra_json,src.source_row,src.row_order,
                      0,N'',NULL,NULL,src.work_price,N'',N'',NULL,NULL)
              OUTPUT src.idx,INSERTED.id,src.catalog_id INTO #excel_ids(idx,id,catalog_id);", conn, tx))
        {
            insertTop.CommandTimeout = 180;
            if (SqlDmlCount.Execute(insertTop) != expectedRoots)
                throw new DBConcurrencyException("Не все основные позиции записаны. Транзакция отменена.");
        }
        token.ThrowIfCancellationRequested();
        if(mixedExisting && expectedRoots==totalRows)return; // no zero-row child DML
        // The global ordinal identifies a new parent through its OUTPUT map or
        // an existing parent through the disjoint external-family source range.
        var childParent=externalParents is null ? "p.id" : "COALESCE(p.id,ext.id)";
        using (var insertChildren = new SqlCommand(
            @"MERGE dbo.positions AS target
              USING (SELECT r.*,"+childParent+@" AS parent_id,c.id AS catalog_id FROM #excel_rows r
                     " + (externalParents is null ? "JOIN #excel_ids p ON p.idx=r.parent_idx" :
                         "LEFT JOIN #excel_ids p ON p.idx=r.parent_idx " + ExternalParentJoin("LEFT JOIN","ext")) + @"
                     JOIN dbo.catalog_items c ON c.[key]=r.catalog_key WHERE r.parent_idx IS NOT NULL AND "+childParent+@" IS NOT NULL) AS src
              ON 1=0
              WHEN NOT MATCHED THEN INSERT
                (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,purchase_price,
                 note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,
                 work_price,cost_note,cost_color,work_sell,work_cost)
              VALUES (src.system_id,src.parent_id,src.catalog_id,src.num,src.basis,src.name,src.unit,src.qty,
                      src.price,src.purchase_price,src.note,src.extra_json,src.source_row,src.row_order,
                      0,N'',NULL,NULL,src.work_price,N'',N'',NULL,NULL)
              OUTPUT src.idx,INSERTED.id,src.catalog_id INTO #excel_child_ids(idx,id,catalog_id);", conn, tx))
        {
            if(externalParents is not null)BindExternalParents(insertChildren,externalParents);
            insertChildren.CommandTimeout = 180;
            if (SqlDmlCount.Execute(insertChildren) != totalRows - expectedRoots)
                throw new DBConcurrencyException("Не все комплектующие записаны. Транзакция отменена.");
        }
        token.ThrowIfCancellationRequested();
    }

    // OUTPUT identifies rows, but it does not certify their state after triggers.
    // Compare the staged payload in SQL without another workbook-sized client image.
    // The catalog key must still resolve to the ID actually used by the insert;
    // a post-trigger lookup alone could bless a replacement catalog identity.
    internal static void Verify(SqlConnection conn, SqlTransaction tx, CancellationToken token,
        bool completeContracts = false,long[]? existingSections=null,long? owner=null,ExternalParent[]? externalParents=null)
    {
        token.ThrowIfCancellationRequested();
        if(existingSections is not null && (completeContracts || owner is not >0) ||
            externalParents is not null && (existingSections is null || !ValidExternalParents(externalParents,existingSections,allowGaps:true)))throw new DBConcurrencyException("Не подтверждены существующие разделы Excel.");
        var childParent=externalParents is null ? "parent.id" : "COALESCE(parent.id,ext.id)";
        using var command = new SqlCommand("""
            IF EXISTS (
                SELECT 1 FROM #excel_sections e LEFT JOIN dbo.systems s ON s.id=e.id
                WHERE s.id IS NULL OR EXISTS (
                     SELECT s.contract_id,s.parent_id,s.[order],s.smr_amount,s.stage_sys_src,
                            CONVERT(varbinary(max),CONVERT(nvarchar(max),s.name)),DATALENGTH(CONVERT(nvarchar(max),s.name)),
                            CONVERT(varbinary(max),CONVERT(nvarchar(max),s.heading)),DATALENGTH(CONVERT(nvarchar(max),s.heading)),
                            CONVERT(varbinary(max),CONVERT(nvarchar(max),s.source_num)),DATALENGTH(CONVERT(nvarchar(max),s.source_num))
                     EXCEPT
                     SELECT e.contract_id,e.parent_id,e.row_order,e.smr_amount,NULL,
                            CONVERT(varbinary(max),e.name),DATALENGTH(e.name),
                            CONVERT(varbinary(max),e.heading),DATALENGTH(e.heading),
                            CONVERT(varbinary(max),e.source_num),DATALENGTH(e.source_num)
                )
            ) THROW 51007,'Excel section differs from source after DML',1;
            IF @complete=1 AND EXISTS (
                SELECT 1 FROM dbo.systems s
                JOIN (SELECT DISTINCT contract_id FROM #excel_sections) imported ON imported.contract_id=s.contract_id
                LEFT JOIN #excel_sections e ON e.id=s.id WHERE e.id IS NULL
            ) THROW 51007,'Unexpected section in newly imported Excel document',1;
            IF EXISTS (
                SELECT 1 FROM #excel_area_moves m
                LEFT JOIN #excel_ids root ON root.id=m.id
                LEFT JOIN #excel_rows r ON r.idx=root.idx
                LEFT JOIN #excel_area_summaries a ON a.id=m.parent_id
                LEFT JOIN #excel_sections src ON src.id=m.source_system_id
                LEFT JOIN #excel_sections dst ON dst.id=m.system_id
                WHERE root.id IS NULL OR r.idx IS NULL OR r.parent_idx IS NOT NULL
                   OR r.system_id<>m.source_system_id OR r.row_order<>m.source_order
                   OR a.id IS NULL OR a.system_id<>m.system_id OR src.id IS NULL OR dst.id IS NULL
                   OR src.contract_id<>dst.contract_id
                   OR EXISTS(SELECT 1 FROM #excel_rows kit WHERE kit.parent_idx=r.idx)
            ) THROW 51007,'Unexpected Excel area source mapping',1;
            IF EXISTS (
                SELECT 1 FROM #excel_area_summaries a
                LEFT JOIN #excel_sections s ON s.id=a.system_id
                LEFT JOIN dbo.positions p ON p.id=a.id
                WHERE s.id IS NULL OR p.id IS NULL OR p.id<=0
                   OR EXISTS(SELECT 1 FROM #excel_ids r WHERE r.id=a.id)
                   OR EXISTS(SELECT 1 FROM #excel_child_ids r WHERE r.id=a.id)
                   OR NOT EXISTS(SELECT 1 FROM #excel_area_moves m WHERE m.parent_id=a.id)
                   OR EXISTS(
                      SELECT p.system_id,p.[order],p.qty,p.price,p.purchase_price,
                             p.parent_id,p.catalog_item_id,p.source_row,p.out_of_kp,p.stage_src,p.area_manual,
                             p.work_price,p.work_sell,p.work_cost,
                             DATALENGTH(p.num),DATALENGTH(p.basis),DATALENGTH(p.formulas),
                             DATALENGTH(p.cost_note),DATALENGTH(p.cost_color),
                             CONVERT(varbinary(max),CONVERT(nvarchar(max),p.name)),DATALENGTH(CONVERT(nvarchar(max),p.name)),
                             CONVERT(varbinary(max),CONVERT(nvarchar(max),p.unit)),DATALENGTH(CONVERT(nvarchar(max),p.unit)),
                             CONVERT(varbinary(max),CONVERT(nvarchar(max),p.note)),DATALENGTH(CONVERT(nvarchar(max),p.note)),
                             CONVERT(varbinary(max),CONVERT(nvarchar(max),p.extra_json)),DATALENGTH(CONVERT(nvarchar(max),p.extra_json))
                      EXCEPT
                      SELECT a.system_id,a.row_order,a.qty,a.price,a.purchase_price,
                             NULL,NULL,NULL,0,NULL,NULL,NULL,NULL,NULL,0,0,0,0,0,
                             CONVERT(varbinary(max),a.name),DATALENGTH(a.name),
                             CONVERT(varbinary(max),N'м2'),DATALENGTH(N'м2'),
                             CONVERT(varbinary(max),a.note),DATALENGTH(a.note),
                             CONVERT(varbinary(max),a.extra_json),DATALENGTH(a.extra_json)
                   )
            ) THROW 51007,'Excel area summary differs from calculated values',1;
            IF (SELECT COUNT_BIG(*) FROM #excel_rows) <>
                 (SELECT COUNT_BIG(*) FROM #excel_ids) + (SELECT COUNT_BIG(*) FROM #excel_child_ids)
                THROW 51007,'Incomplete Excel source identity map',1;
            IF EXISTS (SELECT id FROM #excel_ids INTERSECT SELECT id FROM #excel_child_ids)
                THROW 51007,'Duplicate Excel destination identity',1;
            IF EXISTS (
                SELECT 1 FROM #excel_rows r
                LEFT JOIN #excel_sections sy ON sy.id=r.system_id
            """+"\n"+(existingSections is null ? "" : """
                LEFT JOIN OPENJSON(@existingSections) WITH(id bigint '$') keep ON keep.id=r.system_id
                LEFT JOIN dbo.systems existing ON existing.id=keep.id AND existing.contract_id=@owner
                  AND existing.parent_id IS NULL AND existing.stage_sys_src IS NULL
                """)+"\n"+"""
                LEFT JOIN #excel_ids root ON root.idx=r.idx
                LEFT JOIN #excel_child_ids child ON child.idx=r.idx
                LEFT JOIN #excel_ids parent ON parent.idx=r.parent_idx
            """+"\n"+(externalParents is null ? "" : ExternalParentJoin("LEFT JOIN","ext"))+"\n"+"""
                LEFT JOIN dbo.positions p ON p.id=COALESCE(root.id,child.id)
                LEFT JOIN #excel_area_moves m ON m.id=p.id
                LEFT JOIN dbo.catalog_items c ON c.[key]=r.catalog_key
            """+" WHERE "+(existingSections is null ? "sy.id IS NULL" :
                    "(sy.id IS NULL AND existing.id IS NULL)")+" "+"""
                 OR p.id IS NULL OR p.id<=0 OR c.id IS NULL
                   OR c.id<>COALESCE(root.catalog_id,child.catalog_id)
                   OR (r.parent_idx IS NULL AND (root.id IS NULL OR child.id IS NOT NULL))
                   OR (r.parent_idx IS NOT NULL AND (
            """+" "+childParent+" "+"""
                       IS NULL OR child.id IS NULL OR root.id IS NOT NULL))
                   OR EXISTS (
                     SELECT p.system_id,p.parent_id,p.catalog_item_id,p.[order],p.source_row,
                            p.qty,p.price,p.purchase_price,p.work_price,p.out_of_kp,
                            p.stage_src,p.area_manual,p.work_sell,p.work_cost,
                            DATALENGTH(p.formulas),DATALENGTH(p.cost_note),DATALENGTH(p.cost_color),
                            CONVERT(varbinary(max),CONVERT(nvarchar(max),p.num)),DATALENGTH(CONVERT(nvarchar(max),p.num)),
                            CONVERT(varbinary(max),CONVERT(nvarchar(max),p.basis)),DATALENGTH(CONVERT(nvarchar(max),p.basis)),
                            CONVERT(varbinary(max),CONVERT(nvarchar(max),p.name)),DATALENGTH(CONVERT(nvarchar(max),p.name)),
                            CONVERT(varbinary(max),CONVERT(nvarchar(max),p.unit)),DATALENGTH(CONVERT(nvarchar(max),p.unit)),
                            CONVERT(varbinary(max),CONVERT(nvarchar(max),p.note)),DATALENGTH(CONVERT(nvarchar(max),p.note)),
                            CONVERT(varbinary(max),CONVERT(nvarchar(max),p.extra_json)),DATALENGTH(CONVERT(nvarchar(max),p.extra_json))
                     EXCEPT
                     SELECT COALESCE(m.system_id,r.system_id),COALESCE(m.parent_id,
            """+childParent+"""
                            ),COALESCE(root.catalog_id,child.catalog_id),
                            r.row_order,r.source_row,
                            r.qty,r.price,r.purchase_price,r.work_price,0,
                            NULL,NULL,NULL,NULL,0,0,0,
                            CONVERT(varbinary(max),r.num),DATALENGTH(r.num),
                            CONVERT(varbinary(max),r.basis),DATALENGTH(r.basis),
                            CONVERT(varbinary(max),r.name),DATALENGTH(r.name),
                            CONVERT(varbinary(max),r.unit),DATALENGTH(r.unit),
                            CONVERT(varbinary(max),r.note),DATALENGTH(r.note),
                            CONVERT(varbinary(max),COALESCE(m.extra_json,r.extra_json)),DATALENGTH(COALESCE(m.extra_json,r.extra_json))
                   )
            ) THROW 51007,'Excel inserted row differs from source after DML',1;
            IF EXISTS (
                SELECT 1 FROM dbo.positions p
                JOIN #excel_sections sy ON sy.id=p.system_id
                LEFT JOIN #excel_ids root ON root.id=p.id
                LEFT JOIN #excel_child_ids child ON child.id=p.id
                LEFT JOIN #excel_area_summaries summary ON summary.id=p.id
                WHERE root.id IS NULL AND child.id IS NULL AND summary.id IS NULL
            ) THROW 51007,'Unexpected row in new Excel section',1;
            IF EXISTS (
                SELECT 1 FROM dbo.systems s JOIN #excel_sections parent ON parent.id=s.parent_id
                LEFT JOIN #excel_sections child ON child.id=s.id
                WHERE child.id IS NULL
            ) OR EXISTS (
                SELECT 1 FROM dbo.systems s JOIN #excel_sections source ON source.id=s.stage_sys_src
            ) THROW 51007,'Unexpected external link to an imported Excel section',1;
            -- Check reverse membership too: an extra child could retain a
            -- FOREIGN system_id and would evade a section-local row count.
            IF EXISTS (
                SELECT 1 FROM dbo.positions p
                JOIN (
                    SELECT id FROM #excel_ids UNION ALL SELECT id FROM #excel_child_ids
                    UNION ALL SELECT id FROM #excel_area_summaries
                ) imported ON imported.id=p.parent_id
                LEFT JOIN #excel_child_ids kit ON kit.id=p.id
                LEFT JOIN #excel_rows r ON r.idx=kit.idx
                LEFT JOIN #excel_ids root ON root.idx=r.parent_idx AND root.id=p.parent_id
                LEFT JOIN #excel_area_moves m ON m.id=p.id AND m.parent_id=p.parent_id
                WHERE root.id IS NULL AND m.id IS NULL
            ) OR EXISTS (
                SELECT 1 FROM dbo.positions p
                JOIN (
                    SELECT id FROM #excel_ids UNION ALL SELECT id FROM #excel_child_ids
                    UNION ALL SELECT id FROM #excel_area_summaries
                ) imported ON imported.id=p.stage_src
            ) THROW 51007,'Unexpected external link to an imported Excel position',1;
            """, conn, tx) { CommandTimeout = 180 };
        command.Parameters.Add("@complete", SqlDbType.Bit).Value = completeContracts;
        if(existingSections is not null)
        {
            command.Parameters.Add("@existingSections",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(existingSections);
            command.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner!.Value;
        }
        if(externalParents is not null)BindExternalParents(command,externalParents);
        command.ExecuteNonQuery();
        token.ThrowIfCancellationRequested();
    }
}

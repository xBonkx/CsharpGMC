using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Metadata-only rename; cannot merge, detach a position or migrate a price row.
internal sealed class SqlCatalogRenameCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_catalog_rename";
    internal sealed record Row(long Id, string Key, string Name, string Unit, long Uses, string Links)
    {
        internal bool UnusedWithoutHistory=>Uses==0 && Links==EmptyLinksDigest;
    }
    internal static string DigestLinks(IReadOnlyList<object?[]> positions,IReadOnlyList<object?[]> prices)=>
        SqlActSignatureCommand.Digest(new {positions,prices});
    internal static readonly string EmptyLinksDigest=DigestLinks([],[]);
    internal const string HistoryColumns="id,contract_id,CONVERT(binary(8),price),CONVERT(binary(8),purchase_price),[date],created_at";
    internal sealed record NativeCard(Row Item,IReadOnlyList<object?[]> Positions,IReadOnlyList<object?[]> History);
    internal sealed record Basis(string Nonce, SqlWriteFeedCursor Cursor, Row Item,bool MergeReady=false,bool HistoryMergeReady=false,bool LeafMergeReady=false,
        bool LeafHistoryMergeReady=false,bool DeleteReady=false)
    {
        // ForSelection counted the complete physical position set, not just priced rows.
        // Without any positions the management page's latest-price OUTER APPLY has no donor.
        internal bool ConfirmsUnusedSelection(string nonce,SqlWriteFeedCursor snapshot,SqlServerWorkspaceNavigation.CatalogEntry displayed) =>
            Nonce==nonce && ReferenceEquals(Cursor,snapshot) && !snapshot.IsPartial && Item.Uses==0 &&
            displayed==new SqlServerWorkspaceNavigation.CatalogEntry(Item.Id,Item.Name,Item.Unit,0m,0m,0);
    }
    internal Basis Original { get; }
    internal Row Desired { get; }
    internal string FixtureNonce => Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal const int MaxLinks = 256;
    // History-only merge holds both exact native ranges and one receipt for
    // the complete reviewed set. Its practical 10,000-row operation budget
    // is independent of the smaller fill-work/transport batch and the
    // unchanged position-link witness bound.
    internal const int MaxHistoryRows = 10_000;

    internal static bool Reversible(Row row) => row.Id>0 && row.Uses is >=0 and <=MaxLinks && row.Links.Length==64 &&
        row.Name.Length is >0 and <=2000 && !string.IsNullOrWhiteSpace(row.Name) && row.Name.Trim(' ')==row.Name.Trim() &&
        row.Unit.Length<=32 && (row.Unit.Length==0 || !string.IsNullOrWhiteSpace(row.Unit)) &&
        row.Unit.Trim(' ')==row.Unit.Trim() && row.Key.Length<=600 && row.Key==Catalog.Key(row.Name,row.Unit);

    private static string EditedText(string original,string entered)
    {
        var value=entered.Trim();
        // An unchanged modal field is not a request to clean legacy padding.
        return value==original.Trim(' ') ? original : value;
    }

    private static (string Name,string Unit) EditedFields(Row item,string name,string unit) =>
        (EditedText(item.Name,name),EditedText(item.Unit,unit));

    // The modal returns trimmed strings even when neither text box was edited.
    internal static SqlCatalogRenameCommand? FromEditor(Basis basis,string name,string unit,Guid operation,Guid session)
    {
        var native=EditedFields(basis.Item,name,unit);
        return native==(basis.Item.Name,basis.Item.Unit) ? null : new(basis,native,operation,session);
    }

    internal SqlCatalogRenameCommand(Basis basis, string name, string unit, Guid operation, Guid session)
        : this(basis,EditedFields(basis.Item,name,unit),operation,session) { }

    private SqlCatalogRenameCommand(Basis basis,(string Name,string Unit) native,Guid operation,Guid session)
    {
        Original = basis;
        var old = basis.Item;
        var (name,unit)=native;
        var key = Catalog.Key(name, unit);
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(basis.Nonce) || basis.Cursor.IsPartial ||
            !Reversible(old) ||
            name.Length is 0 or > 2000 || key.Length > 600 || unit.Length > 32 || (old.Name == name && old.Unit == unit))
            throw new SqlWriteDependencyException("Недоступны точные исходные реквизиты номенклатуры.");
        Desired = old with { Name = name, Unit = unit, Key = key };
        SqlWriteTarget Target(string field) => new(SqlWriteEntity.CatalogItem, old.Id, field);
        SqlWriteChange Change(string field, string a, string b) => new(Target(field), SqlWriteValue.From(a), SqlWriteValue.From(b));
        Intent = new(operation,session,Kind,[Change("key",old.Key,key),Change("name",old.Name,name),Change("unit",old.Unit,unit)],
            [new(Target("linked_rows"),SqlWriteValue.From(old.Links))], protocolEpoch:basis.Cursor.ProtocolEpoch);
    }

    private void Owns(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint) throw new ArgumentException("Ожидается исходная команда каталога.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        Owns(intent);
        return new([new(new(SqlWriteEntity.CatalogItem, Original.Item.Id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.CatalogItem, Original.Item.Id, SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            .. intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))]);
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        Owns(intent);
        if (Read(conn,tx,Original.Item.Id,true,default) != Original.Item) throw Changed();
        // Pin both the destination key (even when absent) and the original physical row.
        var hint = SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn, tx);
        using var check = new SqlCommand("SELECT id FROM dbo.catalog_items " + hint + " WHERE [key]=@key;",conn,tx);
        check.Parameters.Add("@key",SqlDbType.NVarChar,600).Value=Desired.Key;
        using var r=check.ExecuteReader();
        if (!IsUnmerged(r,Desired.Id))
            throw new SqlWriteDependencyException("Такое наименование и единица уже есть. Объединение запрещено.");
    }

    internal static bool IsUnmerged(DbDataReader r, long id) =>
        (!r.Read() || (!r.IsDBNull(0) && SqlInteger.ReadInt64(r,0)==id && !r.Read())) && !r.NextResult();

    private static SqlWriteDependencyException Changed() => new("Состав, цены или реквизиты номенклатуры изменились.");

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) => ApplyCore(conn,tx,intent,false);
    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) => ApplyCore(conn,tx,intent,true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool record)
    {
        Owns(intent);
        SqlServerCatalog.RenameUnmerged(conn,tx,Desired.Id,Original.Item.Name,Original.Item.Unit,Desired.Key,Desired.Name,Desired.Unit);
        var receipt = new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        if (record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if (Read(conn,tx,Desired.Id,true,default) != Desired) throw Changed();
        return receipt;
    }

    internal bool Matches(Basis current) => current.Nonce==FixtureNonce &&
        current.Cursor.IsCompletedContinuationOf(Original.Cursor) && current.Item==Desired;

    internal SqlCatalogRenameCommand Inverse(Guid session, SqlWriteExecutionResult result, Basis current)
    {
        SqlWriteReceipt.RequireConfirmed(session,Intent,result);
        if (!Matches(current)) throw Changed();
        return new(current,(Original.Item.Name,Original.Item.Unit),Guid.NewGuid(),session);
    }

    internal Task<(Row? Item,SqlWriteFeedCursor Cursor)> ReadbackAsync(string cs,SqlWriteFeedCursor floor) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
            return (Read(conn,tx,Desired.Id,false,ct),cursor);
        },default);

    internal static Basis? ForSelection(SqlConnection conn,SqlTransaction tx,string nonce,SqlWriteFeedCursor cursor,
        SqlServerWorkspaceNavigation.CatalogEntry entry,CancellationToken ct)
    {
        if(entry.Uses>MaxLinks) return null;
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct);
        if(!kinds.Contains(FixtureKind)) return null;
        try
        {
            _=SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx);
            var row=Read(conn,tx,entry.Id,false,ct);
            if(row is null || !Reversible(row) || row.Name!=entry.Name || row.Unit!=entry.Unit || row.Uses!=entry.Uses)
                return null;
            var mergeReady=false;
            var historyReady=false;
            var leafReady=false;
            var leafHistoryReady=false;
            var unusedCandidate=row.Uses==0 && (kinds.Contains(SqlCatalogUnusedMergeCommand.FixtureKind) ||
                kinds.Contains(SqlCatalogUnusedMergeCommand.HistoryKind));
            var leafCandidate=SqlCatalogLeafMergeCommand.SupportsSide(row.Uses) && kinds.Contains(SqlCatalogLeafMergeCommand.FixtureKind);
            // Optional merge evidence must not hide an ordinary rename;
            // both candidates share one master and (when needed) history shape proof.
            var deleteCandidate=kinds.Contains(SqlCatalogDeleteCommand.FixtureKind) && SqlCatalogLeafMergeCommand.SupportsSide(row.Uses);
            var deleteReady=false;
            var masterReady=false;
            if(unusedCandidate || leafCandidate || deleteCandidate)
                try { masterReady=SqlCatalogUnusedMergeCommand.ReviewedMasterShape(conn,tx); }
                catch(SqlException) when(!ct.IsCancellationRequested) { }
            if(masterReady)
            {
                mergeReady=unusedCandidate && kinds.Contains(SqlCatalogUnusedMergeCommand.FixtureKind) && row.UnusedWithoutHistory;
                if(leafCandidate)
                    try { leafReady=SqlCatalogLeafMergeCommand.ReviewedActRange(conn,tx); }
                    catch(SqlException) when(!ct.IsCancellationRequested) { }
                if(((unusedCandidate||leafReady) && kinds.Contains(SqlCatalogUnusedMergeCommand.HistoryKind)) || deleteCandidate)
                    try
                    {
                        var historyShape=SqlCatalogUnusedMergeCommand.ReviewedHistoryShape(conn,tx);
                        var historyEnabled=kinds.Contains(SqlCatalogUnusedMergeCommand.HistoryKind);
                        historyReady=unusedCandidate && historyShape && historyEnabled;
                        leafHistoryReady=leafReady && historyShape && historyEnabled;
                        deleteReady=deleteCandidate && historyShape && SqlCatalogDeleteCommand.ReviewedSelection(conn,tx,row,actRangeProven:leafReady);
                    }
                    catch(SqlException) when(!ct.IsCancellationRequested) { }
            }
            return new(nonce,cursor,row,mergeReady,historyReady,leafReady,leafHistoryReady,deleteReady);
        }
        // The extra proof is optional: missing metadata rights, a changed index or an unavailable
        // witness table must not turn a successfully readable history into an editable one.
        catch(SqlException) when(!ct.IsCancellationRequested) { return null; }
        catch(SqlWriteDependencyException) { return null; }
    }

    // Ordinary schema32 catalog/history storage (including native FLOAT
    // bits, raw strings and physical identities). No compatibility coercion
    // or business-row repair in administrative preparation.
    internal const string NativeStoragePredicate = """
        NOT EXISTS(SELECT 1 FROM (VALUES
            (N'catalog_items',N'id',N'bigint',8),(N'catalog_items',N'key',N'nvarchar',1200),
            (N'catalog_items',N'name',N'nvarchar',-1),(N'catalog_items',N'unit',N'nvarchar',64),
            (N'price_history',N'id',N'bigint',8),(N'price_history',N'item_id',N'bigint',8),
            (N'price_history',N'contract_id',N'bigint',8),(N'price_history',N'price',N'float',8),
            (N'price_history',N'purchase_price',N'float',8),(N'price_history',N'date',N'nvarchar',64),
            (N'price_history',N'created_at',N'datetime2',8)
        ) w(tbl,col,typ,len) WHERE NOT EXISTS(
            SELECT 1 FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id
            WHERE t.object_id=OBJECT_ID(N'dbo.'+w.tbl,N'U') AND t.is_memory_optimized=0
              AND c.name=w.col AND c.system_type_id=TYPE_ID(w.typ) AND c.user_type_id=c.system_type_id
              AND c.max_length=w.len AND c.is_computed=0 AND (w.typ<>N'float' OR c.precision=53)
        )) AND NOT EXISTS(SELECT 1 FROM (VALUES(N'catalog_items'),(N'price_history')) w(tbl)
            WHERE NOT EXISTS(SELECT 1 FROM sys.indexes i
              JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1 AND k.is_included_column=0
              JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
              WHERE i.object_id=OBJECT_ID(N'dbo.'+w.tbl,N'U') AND i.type IN(1,2) AND i.is_unique=1
                AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND i.ignore_dup_key=0 AND i.allow_row_locks=1
                AND c.name=N'id' AND c.is_nullable=0
                AND NOT EXISTS(SELECT 1 FROM sys.index_columns other WHERE other.object_id=i.object_id
                    AND other.index_id=i.index_id AND other.key_ordinal>1)))
        """;

    internal const string RangeIndexesSql = """
        SELECT w.slot, i.name FROM (VALUES (1,N'dbo.positions',N'catalog_item_id'),(2,N'dbo.price_history',N'item_id')) w(slot,t,c)
        CROSS APPLY (SELECT TOP(1) ix.name FROM sys.indexes ix
          JOIN sys.tables st ON st.object_id=ix.object_id AND st.is_memory_optimized=0
          JOIN sys.index_columns k ON k.object_id=ix.object_id AND k.index_id=ix.index_id AND k.key_ordinal=1 AND k.is_included_column=0
          JOIN sys.columns col ON col.object_id=k.object_id AND col.column_id=k.column_id
          WHERE ix.object_id=OBJECT_ID(w.t,N'U') AND ix.type IN (1,2) AND ix.has_filter=0
            AND ix.is_disabled=0 AND ix.is_hypothetical=0 AND ix.allow_row_locks=1
            AND col.name=w.c AND col.is_computed=0 AND col.max_length=8
            AND col.user_type_id=col.system_type_id AND col.system_type_id=TYPE_ID(N'bigint')
          ORDER BY ix.index_id) i
        WHERE
        """ + " " + NativeStoragePredicate + " ORDER BY w.slot;";

    private static bool ReviewedCatalogKey(SqlConnection conn,SqlTransaction tx)
    {
        try { _=SqlRootPositionInsertCommand.ExcelCatalogKeySeek(conn,tx); return true; }
        catch(SqlWriteDependencyException) { return false; }
    }

    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx) =>
        ReviewedCatalogKey(conn,tx) && SqlCatalogFillWorkRanges.IndexNames(conn,tx,RangeIndexesSql,default).Count==2;

    internal static string PriceHistoryIndexDdl=>SqlCatalogPurchaseIndexes.CreatePriceHistorySql();

    // Only the existing idle, backup-authorized installation/upgrade may
    // add the two missing seeks. An unreviewed catalog stays read-only and
    // does not prevent unrelated capabilities from being installed.
    internal static bool EnsureRequiredRanges(SqlConnection conn,SqlTransaction tx)
    {
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Catalog index preparation requires the administrative transaction.");
        if(!ReviewedCatalogKey(conn,tx)) return false;
        using(var shape=new SqlCommand("SELECT CASE WHEN "+NativeStoragePredicate+" THEN 1 ELSE 0 END;",conn,tx))
            if(!Equals(shape.ExecuteScalar(),1)) return false;
        var names=SqlCatalogFillWorkRanges.IndexNames(conn,tx,RangeIndexesSql,default);
        if(!names.ContainsKey(1))
        {
            using var create=new SqlCommand(SqlCatalogPurchaseIndexes.CreateSql(3),conn,tx){CommandTimeout=120};
            create.ExecuteNonQuery();
        }
        if(!names.ContainsKey(2))
        {
            using var create=new SqlCommand(PriceHistoryIndexDdl,conn,tx){CommandTimeout=120};
            create.ExecuteNonQuery();
        }
        if(!ReviewedShape(conn,tx)) throw new InvalidOperationException("Не подтверждены адресные индексы номенклатуры.");
        return true;
    }

    internal static Row? Read(SqlConnection conn,SqlTransaction tx,long id,bool pin,CancellationToken ct,
        IReadOnlyDictionary<int,string>? rangeProof=null)=>
        ReadNative(conn,tx,id,pin,ct,rangeProof)?.Item;

    // The existing card read also supplies its exact native links to the
    // mixed merge, without repeating the position/history SQL or decoding.
    internal static NativeCard? ReadNative(SqlConnection conn,SqlTransaction tx,long id,bool pin,CancellationToken ct,
        IReadOnlyDictionary<int,string>? rangeProof=null,int historyBudget=MaxHistoryRows)
    {
        if(historyBudget is <0 or >MaxHistoryRows) throw Changed();
        var head=pin ? "WITH(UPDLOCK,HOLDLOCK,FORCESEEK)" : "WITH(FORCESEEK)";
        // An unfiltered leading key covers absent child rows as well. Never substitute a
        // table-wide serializable scan for the physical range proof.
        var indexes=rangeProof??SqlCatalogFillWorkRanges.IndexNames(conn,tx,RangeIndexesSql,ct);
        if(!indexes.TryGetValue(1,out var positionsIndex) || !indexes.TryGetValue(2,out var historyIndex)) return null;
        var positionsSeek=SqlCatalogFillWorkRanges.Seek(positionsIndex,"catalog_item_id",pin);
        var pricesSeek=SqlCatalogFillWorkRanges.Seek(historyIndex,"item_id",pin);
        using var cmd=new SqlCommand($"""
            SELECT [key],name,unit FROM dbo.catalog_items {head} WHERE id=@id AND DATALENGTH(name)<=4000;
            SELECT TOP(257) id,system_id,parent_id,CONVERT(binary(8),qty),CONVERT(binary(8),price),
                CONVERT(binary(8),purchase_price),CONVERT(binary(8),work_price),
                HASHBYTES('SHA2_256',CONVERT(varbinary(max),name)),unit
                FROM dbo.positions {positionsSeek} WHERE catalog_item_id=@id ORDER BY id;
            SELECT TOP({historyBudget+1}) {HistoryColumns}
                FROM dbo.price_history {pricesSeek} WHERE item_id=@id ORDER BY id;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        using var cancel=SqlReadCancellation.Register(cmd,ct);
        using var r=SqlReadCancellation.ExecuteReader(cmd,ct);
        if (!r.Read() || r.IsDBNull(0) || r.IsDBNull(1) || r.IsDBNull(2)) return null;
        var (key,name,unit)=(r.GetString(0),r.GetString(1),r.GetString(2));
        if (r.Read() || !r.NextResult()) return null;
        var positions=Rows(r,ct);
        if (positions is null || !r.NextResult()) return null;
        var prices=Rows(r,ct,historyBudget);
        if (prices is null || r.NextResult()) return null;
        return new(new(id,key,name,unit,positions.Count,DigestLinks(positions,prices)),positions,prices);
    }

    internal static List<object?[]>? Rows(DbDataReader r,CancellationToken ct,int maxRows=MaxLinks)
    {
        var result=new List<object?[]>();
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (result.Count==maxRows) return null;
            result.Add(Enumerable.Range(0,r.FieldCount).Select(i=>r.IsDBNull(i) ? null : r.GetValue(i)).ToArray());
        }
        return result;
    }
}

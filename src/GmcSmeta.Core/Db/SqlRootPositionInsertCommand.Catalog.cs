using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The two prices come from one exact latest positive sale donor, as in the
// catalog page. The source formula is not a formula for the new quantity.
internal sealed record SqlCatalogRootPick(SqlSectionIdentity Owner, long CatalogId, string Key,
    string Name, string Unit, long? DonorId, SqlWriteValue Price, SqlWriteValue PurchasePrice);

internal sealed record SqlCatalogRootInsert(SqlCatalogRootPick Pick, double Quantity);

internal sealed partial class SqlRootPositionInsertCommand
{
    private readonly SqlCatalogRootInsert? catalog;
    internal bool IsCatalogInsert => catalog is not null || firstSectionCatalog is not null;
    internal bool CreatesFirstSection => firstSectionCatalog is not null || original.SystemId == 0 && batch is not null;
    private int FirstSectionCount => firstSectionCatalog?.Count ?? batch!.Length;
    private const int MaxCatalogDonors = 256;

    internal static Task<SqlCatalogRootPick> CaptureCatalogPickAsync(string cs, string nonce, Original section,
        long id, SqlWriteFeedCursor displayed, CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: displayed);
            var expected = section.Identity;
            if (!section.RequiresProtectedIdentity || !Admitted(expected) || expected.ProtocolEpoch != displayed.ProtocolEpoch ||
                !checkpoint.Cursor.IsCompletedContinuationOf(displayed) || !checkpoint.EnabledKinds.Contains(FixtureKind))
                throw new SqlWriteDependencyException("Добавление из справочника требует точный раздел и защищённое подтверждение новой строки.");
            var current = section.SystemId == 0
                ? ReadEmptyContract(conn, tx, expected.ContractId, ct)
                : Read(conn, tx, expected.ContractId, section.SystemId, false, ct);
            if (!SameOriginal(current, section))
                throw new SqlWriteDependencyException("Добавление из справочника требует точный раздел и защищённое подтверждение новой строки.");
            return ReadCatalogPick(conn, tx, expected, id, exclude: null, token: ct);
        }, token);

    internal static Task<IReadOnlyList<SqlCatalogRootPick>> CaptureCatalogFirstSectionPicksAsync(string cs, string nonce,
        Original contract, IReadOnlyList<long> ids, SqlWriteFeedCursor displayed, CancellationToken token = default)
    {
        if (contract.SystemId != 0 || ids is not { Count: > 0 } ||
            ids.Count >= SqlPositionOrderOriginal.MaxPositions || ids.Distinct().Count() != ids.Count)
            throw new SqlWriteDependencyException("Не подтверждены выбранные позиции справочника для первого раздела.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: displayed);
            var expected = contract.Identity;
            if (!contract.RequiresProtectedIdentity || !Admitted(expected) || expected.ProtocolEpoch != displayed.ProtocolEpoch ||
                !checkpoint.Cursor.IsCompletedContinuationOf(displayed) || !checkpoint.EnabledKinds.Contains(FixtureKind))
                throw new SqlWriteDependencyException("Добавление из справочника требует пустой документ и защищённое подтверждение.");
            if (!SameOriginal(ReadEmptyContract(conn, tx, expected.ContractId, ct), contract))
                throw new SqlWriteDependencyException("Документ уже содержит раздел или изменился.");
            var quotedIndex=ReadCatalogDonorIndex(conn,tx,ct);
            return (IReadOnlyList<SqlCatalogRootPick>)ids.Select(id =>
                ReadCatalogPick(conn, tx, expected, id, exclude: null, token: ct, quotedIndex: quotedIndex)).ToArray();
        }, token);
    }

    internal static SqlRootPositionInsertCommand CreateOwnedCatalogRoot(string nonce, Original section,
        SqlCatalogRootPick pick, decimal quantity, Guid operation, Guid session, long? afterId = null)
    {
        if (section.SystemId == 0)
        {
            if (afterId is not null || !Guid.TryParseExact(nonce, "N", out _) || !section.RequiresProtectedIdentity ||
                !Admitted(section.Identity) || pick.Owner != section.Identity || quantity <= 0m || !ValidCatalogPick(pick))
                throw new SqlWriteDependencyException("Не подтверждены выбранная запись справочника или пустой документ.");
            return new(nonce, section, operation, session,
                firstSectionCatalog: new[] { new SqlCatalogRootInsert(pick, (double)quantity) });
        }
        if (!Guid.TryParseExact(nonce, "N", out _) || !section.RequiresProtectedIdentity ||
            !Admitted(section.Identity) || pick.Owner != section.Identity || quantity <= 0m ||
            section.SystemId <= 0 || Members(section).Count >= SqlPositionOrderOriginal.MaxPositions ||
            Members(section).Any(e => e.StageSource is not null) ||
            afterId is long anchor && !Members(section).Any(e => e.Id == anchor && e.ParentId is null && e.Outside == false) ||
            !ValidCatalogPick(pick))
            throw new SqlWriteDependencyException("Не подтверждены выбранная запись справочника или исходный раздел.");
        return new(nonce, section, operation, session, afterId: afterId,
            catalog: new(pick, (double)quantity));
    }

    internal static SqlRootPositionInsertCommand CreateOwnedCatalogFirstSection(string nonce, Original contract,
        IReadOnlyList<(SqlCatalogRootPick Pick, decimal Quantity)> picks, Guid operation, Guid session)
    {
        if (contract.SystemId != 0 || picks is not { Count: > 0 })
            throw new SqlWriteDependencyException("Не подтверждены пустой документ или выбранные позиции справочника.");
        var data = picks.Select(p => new SqlCatalogRootInsert(p.Pick, (double)p.Quantity)).ToArray();
        return new(nonce, contract, operation, session, firstSectionCatalog: data);
    }

    internal static SqlRootPositionInsertCommand CreateOwnedCatalogFirstSection(string nonce, Original contract,
        IReadOnlyList<SqlCatalogRootInsert> picks, Guid operation, Guid session)
    {
        if (contract.SystemId != 0 || picks is not { Count: > 0 })
            throw new SqlWriteDependencyException("Не подтверждены пустой документ или выбранные позиции справочника.");
        return new(nonce, contract, operation, session, firstSectionCatalog: picks.ToArray());
    }

    private static bool ValidCatalogPick(SqlCatalogRootPick pick) =>
        pick.CatalogId > 0 && pick.Key.Length is > 0 and <= 600 &&
        pick.Name.Length <= 2000 && !string.IsNullOrWhiteSpace(pick.Name) && pick.Unit.Length <= 32 &&
        (pick.DonorId is > 0 ? pick.Price.Value is double sale && sale > 0 :
            pick.DonorId is null && pick.Price.MatchesNative(0d) && pick.PurchasePrice.Value is null) &&
        pick.PurchasePrice.Value is null or double and >= 0d;

    private IEnumerable<SqlWriteExpectation> CatalogDependencies()
    {
        IEnumerable<SqlCatalogRootInsert> items=catalog is { } single ? [single] :
            (batch??[]).Select(c=>c.Row).OfType<SqlCatalogCopiedRow>().Select(c=>new SqlCatalogRootInsert(c.Source,(double)c.Quantity));
        foreach(var (p,qty) in items)
        {
            SqlWriteExpectation Source(string field, object? value) =>
                new(new(SqlWriteEntity.CatalogItem, p.CatalogId, field), SqlWriteValue.From(value));
            yield return Source("catalog_insert_key", p.Key);
            yield return Source("catalog_insert_name", p.Name);
            yield return Source("catalog_insert_unit", p.Unit);
            yield return Source("catalog_insert_donor", p.DonorId);
            yield return Source("catalog_insert_price", p.Price.Value);
            yield return Source("catalog_insert_purchase_price", p.PurchasePrice.Value);
            yield return Source("catalog_insert_quantity", qty);
        }
    }

    private IEnumerable<SqlWriteScopeRequest> CatalogScopes() =>
        catalog is { Pick: var p } && reverse is not { Delete: true }
            ? [new(new(SqlWriteEntity.CatalogItem,p.CatalogId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
               new(new(SqlWriteEntity.CatalogItem,p.CatalogId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)]
            : [];

    private void RequireCurrentCatalogPick(SqlConnection conn, SqlTransaction tx, long? exclude)
    {
        if (catalog is { Pick: var expected } &&
            ReadCatalogPick(conn, tx, expected.Owner, expected.CatalogId, exclude) != expected)
            throw new SqlWriteDependencyException("Запись справочника или источник цены изменились. Ничего не добавлено.");
    }

    private static SqlCatalogRootPick ReadCatalogPick(SqlConnection conn, SqlTransaction tx, SqlSectionIdentity owner,
        long id, long? exclude, CancellationToken token = default,string? quotedIndex = null)
    {
        if (id <= 0 || !ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))
            throw new SqlWriteDependencyException("Требуется точный снимок записи справочника.");
        var hold = tx.IsolationLevel == IsolationLevel.ReadCommitted;
        var itemHint = hold ? "WITH (HOLDLOCK,FORCESEEK)" : "";
        using var entry = new SqlCommand($"""
            SELECT TOP(2) c.id,c.[key],c.name,c.unit FROM dbo.catalog_items AS c {itemHint} WHERE c.id=@id;
            """,conn,tx);
        entry.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        string key, name, unit;
        using (var cancellation = SqlReadCancellation.Register(entry,token))
        using (var r = SqlReadCancellation.ExecuteReader(entry,token))
        {
            if (!r.Read() || SqlInteger.ReadInt64(r,0)!=id)
                throw new SqlWriteDependencyException("Запись справочника больше недоступна.");
            string Text(int ordinal, int limit) => !r.IsDBNull(ordinal) && r.GetChars(ordinal,0,null,0,0)<=limit
                ? r.GetString(ordinal) : throw new SqlWriteDependencyException("Значение справочника не помещается в строку.");
            key=Text(1,600); name=Text(2,2000); unit=Text(3,32);
            if (r.Read() || r.NextResult()) throw new SqlWriteDependencyException("Неоднозначная запись справочника.");
        }

        var range=quotedIndex??ReadCatalogDonorIndex(conn,tx,token);
        using var donors = new SqlCommand($"""
            SELECT TOP(@take) p.id,p.price,p.purchase_price FROM dbo.positions AS p
                WITH ({(hold ? "HOLDLOCK,ROWLOCK," : "")}FORCESEEK ([{range}] (catalog_item_id)))
            WHERE p.catalog_item_id=@id{(exclude is null ? "" : " AND p.id<>@exclude")};
            """,conn,tx);
        donors.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        donors.Parameters.Add("@take",SqlDbType.Int).Value=MaxCatalogDonors+1;
        if (exclude is long own) donors.Parameters.Add("@exclude",SqlDbType.BigInt).Value=own;
        long? donor=null;
        var sale=SqlWriteValue.From(0d);
        var purchase=SqlWriteValue.From(null);
        int count=0;
        using (var cancellation = SqlReadCancellation.Register(donors,token))
        using (var r = SqlReadCancellation.ExecuteReader(donors,token))
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count>MaxCatalogDonors)
                    throw new SqlWriteDependencyException("История выбранной записи слишком велика для безопасной вставки.");
                var position=SqlInteger.ReadInt64(r,0);
                if (r.IsDBNull(1) || r.GetDouble(1)<=0d || position<=donor) continue;
                donor=position;
                sale=SqlWriteValue.From(r.GetDouble(1));
                purchase=SqlWriteValue.From(r.IsDBNull(2)?null:r.GetDouble(2));
            }
            if (r.NextResult()) throw new SqlWriteDependencyException("Неоднозначный источник цены.");
        }
        var pick=new SqlCatalogRootPick(owner,id,key,name,unit,donor,sale,purchase);
        if (!ValidCatalogPick(pick)) throw new SqlWriteDependencyException("Исходные значения справочника непригодны для вставки.");
        return pick;
    }

    private static string ReadCatalogDonorIndex(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        // Reuse the reviewed leading native BIGINT catalog range, but no
        // unrelated systems/acts/procurement index is required on this read.
        string? index = null;
        using (var proof = new SqlCommand(SqlCatalogFillWorkRanges.IndexProofSql,conn,tx))
        using (var cancellation = SqlReadCancellation.Register(proof,token))
        using (var r = SqlReadCancellation.ExecuteReader(proof,token))
            while (r.Read()) if (r.GetInt32(0)==3) index=r.GetString(1);
        if (index is not { Length: >0 and <=128 })
            throw new SqlWriteDependencyException("У истории цен нет подходящего индекса. Ничего не добавлено.");
        return index.Replace("]","]]",StringComparison.Ordinal);
    }

    internal static readonly string CatalogPositionMatchesSql = BlankPositionMatchesSql
        .Replace("p.catalog_item_id IS NULL","p.catalog_item_id=@catalog",StringComparison.Ordinal)
        .Replace("p.qty=1 AND p.price=0",
            "CONVERT(binary(8),p.qty)=CONVERT(binary(8),@qty) AND CONVERT(binary(8),p.price)=CONVERT(binary(8),@price)",
            StringComparison.Ordinal)
        .Replace("DATALENGTH(p.name)=0","DATALENGTH(p.name)=DATALENGTH(@name) AND CONVERT(varbinary(max),p.name)=CONVERT(varbinary(max),@name)",
            StringComparison.Ordinal)
        .Replace("p.unit COLLATE Latin1_General_100_BIN2=N'шт' AND DATALENGTH(p.unit)=DATALENGTH(N'шт')",
            "DATALENGTH(p.unit)=DATALENGTH(@unit) AND CONVERT(varbinary(max),p.unit)=CONVERT(varbinary(max),@unit)",
            StringComparison.Ordinal)
        .Replace("p.purchase_price IS NULL",
            "((p.purchase_price IS NULL AND @purchase IS NULL) OR CONVERT(binary(8),p.purchase_price)=CONVERT(binary(8),@purchase))",
            StringComparison.Ordinal);

    internal static void BindCatalogInsert(SqlCommand cmd, SqlCatalogRootInsert data)
    {
        cmd.Parameters.Add("@catalog",SqlDbType.BigInt).Value=data.Pick.CatalogId;
        cmd.Parameters.Add("@name",SqlDbType.NVarChar,2000).Value=data.Pick.Name;
        cmd.Parameters.Add("@unit",SqlDbType.NVarChar,32).Value=data.Pick.Unit;
        cmd.Parameters.Add("@qty",SqlDbType.Float).Value=data.Quantity;
        cmd.Parameters.Add("@price",SqlDbType.Float).Value=data.Pick.Price.Value!;
        cmd.Parameters.Add("@purchase",SqlDbType.Float).Value=data.Pick.PurchasePrice.Value??DBNull.Value;
    }
}

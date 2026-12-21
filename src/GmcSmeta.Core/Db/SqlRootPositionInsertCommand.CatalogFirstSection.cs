using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlRootPositionInsertCommand
{
    private static void ValidateFirstSectionCatalog(IReadOnlyList<SqlCatalogRootInsert> picks,
        SqlSectionIdentity owner,Reverse? reverse)
    {
        if(picks.Count is < 1 or >= SqlPositionOrderOriginal.MaxPositions)
            throw new SqlWriteDependencyException("Выберите допустимое число позиций справочника.");
        var seen=new HashSet<long>();
        foreach(var data in picks)
        {
            if(data.Quantity<=0d || !double.IsFinite(data.Quantity) || data.Pick.Owner!=owner ||
                !ValidCatalogPick(data.Pick) || !seen.Add(data.Pick.CatalogId))
                throw new SqlWriteDependencyException("Не подтверждены выбранные позиции справочника для первого раздела.");
        }
        if(reverse is not null &&
            (reverse.SectionId is not >0 || reverse.PositionIds is not { Count: >0 } positionIds ||
             positionIds.Count!=picks.Count || positionIds.Any(id=>id<=0) ||
             positionIds.Distinct().Count()!=positionIds.Count))
            throw new SqlWriteDependencyException("Не подтверждён собственный первый раздел для истории.");
    }

    private IEnumerable<SqlWriteExpectation> FirstSectionReverseEvidence(Reverse reverse)
    {
        var contract=original.Identity.ContractId;
        yield return new(new(SqlWriteEntity.Contract,contract,"root_history_operation"),
            SqlWriteValue.From(reverse.ConfirmedOperation.ToString("N")));
        yield return new(new(SqlWriteEntity.Contract,contract,"root_history_section"),
            SqlWriteValue.From(reverse.SectionId));
        var positions=reverse.PositionIds??Array.Empty<long>();
        yield return new(new(SqlWriteEntity.Contract,contract,"root_history_position_count"),
            SqlWriteValue.From((long)positions.Count));
        for(var i=0;i<positions.Count;i++)
            yield return new(new(SqlWriteEntity.Contract,contract,
                "root_history_position_"+i.ToString(CultureInfo.InvariantCulture)),
                SqlWriteValue.From(positions[i]));
    }

    private static IEnumerable<SqlWriteExpectation> FirstSectionCatalogDependencies(
        IReadOnlyList<SqlCatalogRootInsert> picks)
    {
        foreach(var data in picks)
        {
            var p=data.Pick;
            SqlWriteExpectation Source(string field, object? value) =>
                new(new(SqlWriteEntity.CatalogItem,p.CatalogId,field),SqlWriteValue.From(value));
            yield return Source("catalog_insert_key",p.Key);
            yield return Source("catalog_insert_name",p.Name);
            yield return Source("catalog_insert_unit",p.Unit);
            yield return Source("catalog_insert_donor",p.DonorId);
            yield return Source("catalog_insert_price",p.Price.Value);
            yield return Source("catalog_insert_purchase_price",p.PurchasePrice.Value);
            yield return Source("catalog_insert_quantity",data.Quantity);
        }
    }

    private static IEnumerable<SqlWriteScopeRequest> FirstSectionCatalogScopes(
        IReadOnlyList<SqlCatalogRootInsert> picks) =>
        picks.SelectMany(data => new[]
        {
            new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,data.Pick.CatalogId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new SqlWriteScopeRequest(new(SqlWriteEntity.CatalogItem,data.Pick.CatalogId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)
        });

    private void RequireCurrentFirstSectionPicks(SqlConnection conn,SqlTransaction tx,IReadOnlyList<long>? excludePositions)
    {
        if(firstSectionCatalog is null) return;
        var quotedIndex=ReadCatalogDonorIndex(conn,tx,default);
        for(var i=0;i<firstSectionCatalog.Count;i++)
        {
            var data=firstSectionCatalog[i];
            var current=ReadCatalogPick(conn,tx,data.Pick.Owner,data.Pick.CatalogId,
                excludePositions?[i],token:default,quotedIndex:quotedIndex);
            if(current!=data.Pick)
                throw new SqlWriteDependencyException("Запись справочника или источник цены изменились. Ничего не добавлено.");
        }
    }

    private SqlWriteReceipt ApplyFirstSectionCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,bool record)
    {
        RequireIntent(intent);
        if(!record)
            throw new InvalidOperationException("Populated insertion requires its protected journal receipt.");
        if(reverse is { Delete:true } removal) return RemoveExactOwnFirstSection(conn,tx,intent,removal,record);
        if(!SameOriginal(ReadEmptyContract(conn,tx,original.Identity.ContractId),original))
            throw new SqlWriteDependencyException("Документ уже содержит раздел или изменился. Обнови смету.");
        if(reverse is { } redo)
        {
            var removed=ReadRemovedFirstSection(conn,tx,redo.ConfirmedIdentity,redo.SectionId,redo.PositionIds,default);
            if(redo.SectionId is not long expectedSection || redo.PositionIds is not { } expectedPositions ||
                removed.SectionId!=expectedSection || !removed.PositionIds.SequenceEqual(expectedPositions))
                throw new SqlWriteDependencyException("Подтверждённая отмена первого раздела не совпала с документом.");
        }
        RequireCurrentFirstSectionPicks(conn,tx,null);
        var applied=SqlServerDatabase.ApplyAddCatalogFirstSection(conn,tx,original.Identity.ContractId,
            original.Identity.ObjectId,original.ContractName,firstSectionCatalog!,intent.OperationId);
        if(applied.Error is not null || applied.Applied is not { } result)
            throw new SqlWriteDependencyException(applied.Error??"Не удалось создать первый раздел и позиции.");
        if(result.SectionId<=0 || result.PositionIds.Count!=firstSectionCatalog!.Count)
            throw new InvalidDataException("Созданный первый раздел не совпал с планом вставки.");
        var ids=new List<long>(1+result.PositionIds.Count){result.SectionId};
        ids.AddRange(result.PositionIds);
        var receipt=ExactReceipt(intent,original.RequiresProtectedIdentity
            ? SqlWriteGeneratedIds.Encode(intent,FixtureNonce,ids) : null);
        if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        var verified=ReadCreatedFirstSection(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(intent),
            requireProtected:original.RequiresProtectedIdentity,emitted:receipt.GeneratedIdentity,
            lockForRemoval:false,default);
        if(verified.SectionId!=result.SectionId || !verified.PositionIds.SequenceEqual(result.PositionIds))
            throw new InvalidDataException("Созданный первый раздел не совпал с собственной квитанцией.");
        RequireCurrentFirstSectionPicks(conn,tx,result.PositionIds);
        return receipt;
    }

    private SqlWriteReceipt RemoveExactOwnFirstSection(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,
        Reverse removal,bool record)
    {
        if(removal.SectionId is not long sectionId || removal.PositionIds is not { } positionIds ||
            positionIds.Count!=firstSectionCatalog!.Count)
            throw new SqlWriteDependencyException("Не подтверждён собственный первый раздел для отмены.");
        var created=ReadCreatedFirstSection(conn,tx,removal.ConfirmedIdentity,
            requireProtected:original.RequiresProtectedIdentity,emitted:null,lockForRemoval:true,default);
        if(created.SectionId!=sectionId || !created.PositionIds.SequenceEqual(positionIds))
            throw new SqlWriteDependencyException("Собственный первый раздел или позиции уже изменены.");
        using(var count=new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.systems WITH (UPDLOCK,HOLDLOCK) WHERE contract_id=@contract",conn,tx))
        {
            count.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            if(SqlInteger.RequireInt64(count.ExecuteScalar())!=1)
                throw new SqlWriteDependencyException("Нельзя отменить создание первого раздела: в документе уже есть другие разделы.");
        }
        using(var linked=new SqlCommand("""
            SELECT TOP(1) 1 FROM dbo.systems WITH (UPDLOCK,HOLDLOCK)
            WHERE (parent_id=@section OR stage_sys_src=@section) AND contract_id=@contract
            UNION ALL
            SELECT TOP(1) 1 FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
            WHERE p.system_id=@section AND p.parent_id IS NOT NULL
            UNION ALL
            SELECT TOP(1) 1 FROM dbo.act_lines a WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.positions p WITH (HOLDLOCK) ON p.id=a.position_id WHERE p.system_id=@section
            UNION ALL
            SELECT TOP(1) 1 FROM dbo.procurement q WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.positions p WITH (HOLDLOCK) ON p.id=q.position_id WHERE p.system_id=@section
            UNION ALL
            SELECT TOP(1) 1 FROM dbo.movements m WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.positions p WITH (HOLDLOCK) ON p.id=m.position_id WHERE p.system_id=@section
            UNION ALL
            SELECT TOP(1) 1 FROM dbo.shipment_lines s WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.positions p WITH (HOLDLOCK) ON p.id=s.position_id WHERE p.system_id=@section;
            """,conn,tx))
        {
            linked.Parameters.Add("@section",SqlDbType.BigInt).Value=sectionId;
            linked.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            if(linked.ExecuteScalar() is not null)
                throw new SqlWriteDependencyException("Нельзя отменить создание первого раздела: появились связанные строки.");
        }
        var marker=SqlActLifecycleCommand.CreationMarker(intent.OperationId);
        var now=DateTime.Now;
        var user=Environment.UserName;
        foreach(var positionId in positionIds)
        {
            using var delete=new SqlCommand("""
                SET NOCOUNT ON;
                DELETE FROM dbo.positions WHERE id=@id AND system_id=@section AND parent_id IS NULL;
                IF @@ROWCOUNT<>1 THROW 51007,'Own first section position removal CAS incomplete',1;
                INSERT INTO dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                  VALUES(@time,@user,N'position',@id,N'delete',@marker,@contract,@object);
                IF @@ROWCOUNT<>1 THROW 51007,'Own first section position removal audit missing',1;
                """,conn,tx);
            delete.Parameters.Add("@id",SqlDbType.BigInt).Value=positionId;
            delete.Parameters.Add("@section",SqlDbType.BigInt).Value=sectionId;
            delete.Parameters.Add("@time",SqlDbType.DateTime2).Value=now;
            delete.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=user;
            delete.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=marker;
            delete.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            delete.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
            delete.ExecuteNonQuery();
        }
        using(var deleteSection=new SqlCommand("""
            SET NOCOUNT ON;
            DELETE FROM dbo.systems WHERE id=@section AND contract_id=@contract
              AND parent_id IS NULL AND [order]=0 AND name=@name;
            IF @@ROWCOUNT<>1 THROW 51007,'Own first section removal CAS incomplete',1;
            INSERT INTO dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
              VALUES(@time,@user,N'system',@section,N'delete',@details,@contract,@object);
            IF @@ROWCOUNT<>1 THROW 51007,'Own first section removal audit missing',1;
            """,conn,tx))
        {
            deleteSection.Parameters.Add("@section",SqlDbType.BigInt).Value=sectionId;
            deleteSection.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            deleteSection.Parameters.Add("@name",SqlDbType.NVarChar,255).Value=SqlServerDatabase.FirstSectionName;
            deleteSection.Parameters.Add("@time",SqlDbType.DateTime2).Value=now;
            deleteSection.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=user;
            deleteSection.Parameters.Add("@details",SqlDbType.NVarChar,-1).Value=
                $"{original.ContractName}: {SqlServerDatabase.FirstSectionName}{marker}";
            deleteSection.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
            deleteSection.ExecuteNonQuery();
        }
        var receipt=ExactReceipt(intent);
        if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        var removed=ReadRemovedFirstSection(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(intent),
            removal.SectionId,removal.PositionIds,default);
        if(removed.SectionId!=sectionId || !removed.PositionIds.SequenceEqual(positionIds))
            throw new InvalidDataException("Удалённый первый раздел не совпал с собственной квитанцией.");
        return receipt;
    }

    private FirstSectionIds ReadCreatedFirstSection(SqlConnection conn,SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity source,bool requireProtected,byte[]? emitted,bool lockForRemoval,
        CancellationToken token)
    {
        var count=firstSectionCatalog!.Count;
        long[]? expected=null;
        if(requireProtected || emitted is not null)
        {
            var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,source,
                SqlWriteGeneratedIds.PayloadBytes(1+count),token);
            if(payload is null)
                throw new SqlWriteDependencyException("Журнал не подтвердил созданный первый раздел.");
            if(emitted is not null && !payload.AsSpan().SequenceEqual(emitted))
                throw new InvalidDataException("Защищённая квитанция первого раздела не совпала с журналом.");
            expected=SqlWriteGeneratedIds.Decode(payload,source,FixtureNonce,1+count);
            if(expected.Any(id=>id<=0 || id>int.MaxValue) || expected.Distinct().Count()!=expected.Length)
                throw new InvalidDataException("Некорректные защищённые ID первого раздела.");
        }
        var marker=SqlActLifecycleCommand.CreationMarker(source.OperationId);
        var expectedDetails=$"{original.ContractName}: {SqlServerDatabase.FirstSectionName}{marker}";
        long sectionId;
        using(var sectionLog=new SqlCommand("""
            SELECT TOP(2) l.entity_id,l.details FROM dbo.change_log l WITH (HOLDLOCK)
            WHERE l.contract_id=@contract AND l.object_id=@object
              AND l.entity=N'system' AND l.action=N'create'
              AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
              AND NOT EXISTS(SELECT 1 FROM dbo.change_log peer WITH (HOLDLOCK)
                  WHERE peer.entity=N'system' AND peer.entity_id=l.entity_id AND peer.id>l.id)
            ORDER BY l.id;
            """,conn,tx))
        {
            sectionLog.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            sectionLog.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
            sectionLog.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=marker;
            using var r=SqlReadCancellation.ExecuteReader(sectionLog,token);
            if(!r.Read() || r.IsDBNull(0) || r.IsDBNull(1))
                throw new SqlWriteDependencyException("Не найдена точная запись создания первого раздела.");
            sectionId=SqlInteger.ReadInt64(r,0);
            if(sectionId<=0 || sectionId>int.MaxValue || r.GetString(1)!=expectedDetails ||
                r.Read() || r.NextResult())
                throw new SqlWriteDependencyException("Неоднозначная запись создания первого раздела.");
        }
        if(expected is not null && expected[0]!=sectionId)
            throw new InvalidDataException("ID первого раздела не совпал с защищённой квитанцией.");
        using(var sectionRow=new SqlCommand($"""
            SELECT TOP(2) sy.id,sy.parent_id,sy.[order],sy.name,sy.smr_amount,sy.heading,sy.source_num,sy.stage_sys_src
            FROM dbo.systems sy {(lockForRemoval ? "WITH (UPDLOCK,HOLDLOCK)" : "WITH (HOLDLOCK)")}
            WHERE sy.id=@section AND sy.contract_id=@contract;
            """,conn,tx))
        {
            sectionRow.Parameters.Add("@section",SqlDbType.BigInt).Value=sectionId;
            sectionRow.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            using var r=SqlReadCancellation.ExecuteReader(sectionRow,token);
            if(!r.Read() || r.IsDBNull(0) || SqlInteger.ReadInt64(r,0)!=sectionId ||
                !r.IsDBNull(1) || r.IsDBNull(2) || SqlInteger.ReadInt32(r,2)!=0 ||
                r.IsDBNull(3) || r.GetString(3)!=SqlServerDatabase.FirstSectionName ||
                !r.IsDBNull(4) || r.IsDBNull(5) || r.GetString(5).Length!=0 ||
                r.IsDBNull(6) || r.GetString(6).Length!=0 || !r.IsDBNull(7) || r.Read() || r.NextResult())
                throw new SqlWriteDependencyException("Первый раздел или его порядок изменились.");
        }
        using(var countCmd=new SqlCommand($"""
            SELECT COUNT_BIG(*) FROM dbo.positions WITH ({(lockForRemoval ? "UPDLOCK," : "")}HOLDLOCK)
            WHERE system_id=@section;
            """,conn,tx))
        {
            countCmd.Parameters.Add("@section",SqlDbType.BigInt).Value=sectionId;
            if(SqlInteger.RequireInt64(SqlReadCancellation.Scalar(countCmd,token))!=count)
                throw new SqlWriteDependencyException("Состав позиций первого раздела изменился.");
        }
        var rows=new List<(long Id,long? ParentId,long? CatalogId,string Name,string Unit,double Qty,
            double Price,double? Purchase,int Order,bool Outside,long? StageSource,string Formulas,string Note,string Extra)>();
        using(var positions=new SqlCommand($"""
            SELECT TOP(@limit) p.id,p.parent_id,p.catalog_item_id,p.name,p.unit,p.qty,p.price,p.purchase_price,
                   p.[order],p.out_of_kp,p.stage_src,p.formulas,p.note,p.extra_json
            FROM dbo.change_log l WITH (HOLDLOCK)
            JOIN dbo.positions p {(lockForRemoval ? "WITH (UPDLOCK,HOLDLOCK)" : "WITH (HOLDLOCK)")} ON p.id=l.entity_id
            WHERE l.contract_id=@contract AND l.object_id=@object
              AND l.entity=N'position' AND l.action=N'create'
              AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
              AND p.system_id=@section
              AND NOT EXISTS(SELECT 1 FROM dbo.change_log peer WITH (HOLDLOCK)
                  WHERE peer.entity=N'position' AND peer.entity_id=p.id AND peer.id>l.id)
            ORDER BY p.[order],p.id;
            """,conn,tx))
        {
            positions.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            positions.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
            positions.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=marker;
            positions.Parameters.Add("@section",SqlDbType.BigInt).Value=sectionId;
            positions.Parameters.Add("@limit",SqlDbType.Int).Value=count+1;
            using var r=SqlReadCancellation.ExecuteReader(positions,token);
            while(r.Read())
            {
                if(rows.Count==count)
                    throw new SqlWriteDependencyException("Лишние позиции в первом разделе.");
                string Text(int ordinal)=>r.IsDBNull(ordinal)?"":r.GetString(ordinal);
                double? NullableDouble(int ordinal)=>r.IsDBNull(ordinal)?null:r.GetDouble(ordinal);
                rows.Add((SqlInteger.ReadInt64(r,0),
                    r.IsDBNull(1)?null:SqlInteger.ReadInt64(r,1),
                    r.IsDBNull(2)?null:SqlInteger.ReadInt64(r,2),
                    Text(3),Text(4),r.GetDouble(5),r.GetDouble(6),NullableDouble(7),
                    SqlInteger.ReadInt32(r,8),!r.IsDBNull(9)&&r.GetBoolean(9),
                    r.IsDBNull(10)?null:SqlInteger.ReadInt64(r,10),
                    Text(11),Text(12),Text(13)));
            }
            if(r.NextResult()) throw new InvalidDataException("Неожиданный результат чтения первого раздела.");
        }
        if(rows.Count!=count)
            throw new SqlWriteDependencyException("Созданные позиции первого раздела не совпали с планом.");
        var ids=new List<long>(count);
        for(var i=0;i<rows.Count;i++)
        {
            var row=rows[i];
            var data=firstSectionCatalog![i];
            var pick=data.Pick;
            SqlWriteValue Purchase(double? value)=>value is double v?SqlWriteValue.From(v):SqlWriteValue.From(null);
            if(row.Order!=i || row.ParentId is not null || row.CatalogId!=pick.CatalogId ||
                row.Name!=pick.Name || row.Unit!=pick.Unit || row.Outside || row.StageSource is not null ||
                row.Formulas.Length!=0 || row.Note.Length!=0 || row.Extra.Length!=0 ||
                !SqlWriteValue.From(row.Qty).Equals(SqlWriteValue.From(data.Quantity)) ||
                !SqlWriteValue.From(row.Price).Equals(pick.Price) ||
                !Purchase(row.Purchase).Equals(pick.PurchasePrice))
                throw new SqlWriteDependencyException("Созданная позиция первого раздела не совпала со справочником.");
            if(expected is not null && row.Id!=expected[i+1])
                throw new InvalidDataException("ID созданной позиции не совпал с защищённой квитанцией.");
            ids.Add(row.Id);
        }
        if(ids.Any(id=>id<=0 || id>int.MaxValue) || ids.Distinct().Count()!=ids.Count)
            throw new InvalidDataException("Некорректные ID созданных позиций первого раздела.");
        return new(sectionId,ids.AsReadOnly());
    }

    private FirstSectionIds ReadRemovedFirstSection(SqlConnection conn,SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity source,long? expectedSection,IReadOnlyList<long>? expectedPositions,
        CancellationToken token)
    {
        var count=firstSectionCatalog!.Count;
        var marker=SqlActLifecycleCommand.CreationMarker(source.OperationId);
        var expectedDetails=$"{original.ContractName}: {SqlServerDatabase.FirstSectionName}{marker}";
        long sectionId;
        using(var sectionLog=new SqlCommand("""
            SELECT TOP(2) l.entity_id,l.details FROM dbo.change_log l WITH (HOLDLOCK)
            WHERE l.contract_id=@contract AND l.object_id=@object
              AND l.entity=N'system' AND l.action=N'delete'
              AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
            ORDER BY l.id;
            """,conn,tx))
        {
            sectionLog.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            sectionLog.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
            sectionLog.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=marker;
            using var r=SqlReadCancellation.ExecuteReader(sectionLog,token);
            if(!r.Read() || r.IsDBNull(0) || r.IsDBNull(1))
                throw new SqlWriteDependencyException("Не найдена точная запись удаления первого раздела.");
            sectionId=SqlInteger.ReadInt64(r,0);
            if(sectionId<=0 || sectionId>int.MaxValue || r.GetString(1)!=expectedDetails ||
                r.Read() || r.NextResult())
                throw new SqlWriteDependencyException("Неоднозначная запись удаления первого раздела.");
        }
        if(expectedSection is long wantedSection && wantedSection!=sectionId)
            throw new SqlWriteDependencyException("Удалённый первый раздел не совпал с подтверждённой отменой.");
        var ids=new List<long>(count);
        using(var positions=new SqlCommand("""
            SELECT TOP(@limit) l.entity_id FROM dbo.change_log l WITH (HOLDLOCK)
            WHERE l.contract_id=@contract AND l.object_id=@object
              AND l.entity=N'position' AND l.action=N'delete'
              AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
            ORDER BY l.id;
            """,conn,tx))
        {
            positions.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            positions.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
            positions.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=marker;
            positions.Parameters.Add("@limit",SqlDbType.Int).Value=count+1;
            using var r=SqlReadCancellation.ExecuteReader(positions,token);
            while(r.Read())
            {
                if(ids.Count==count || r.IsDBNull(0))
                    throw new SqlWriteDependencyException("Лишние записи удаления позиций первого раздела.");
                var id=SqlInteger.ReadInt64(r,0);
                if(id<=0 || id>int.MaxValue || ids.Contains(id))
                    throw new SqlWriteDependencyException("Некорректные записи удаления позиций первого раздела.");
                ids.Add(id);
            }
        }
        if(ids.Count!=count)
            throw new SqlWriteDependencyException("Удалённые позиции первого раздела не совпали с планом.");
        if(expectedPositions is not null &&
            (ids.Count!=expectedPositions.Count || !ids.OrderBy(x=>x).SequenceEqual(expectedPositions.OrderBy(x=>x))))
            throw new SqlWriteDependencyException("Удалённые позиции не совпали с подтверждённой отменой.");
        using(var systems=new SqlCommand(
            "SELECT COUNT_BIG(*) FROM dbo.systems WITH (HOLDLOCK) WHERE contract_id=@contract",conn,tx))
        {
            systems.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
            if(SqlInteger.RequireInt64(SqlReadCancellation.Scalar(systems,token))!=0)
                throw new SqlWriteDependencyException("В документе уже есть другой раздел.");
        }
        foreach(var id in ids)
        {
            using var exists=new SqlCommand("SELECT TOP(1) 1 FROM dbo.positions WITH (HOLDLOCK) WHERE id=@id",conn,tx);
            exists.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            if(SqlReadCancellation.Scalar(exists,token) is not null)
                throw new SqlWriteDependencyException("Удалённая позиция первого раздела всё ещё существует.");
        }
        return new(sectionId,ids.AsReadOnly());
    }

    internal Task<FirstSectionIds> ResolveConfirmedFirstSectionAsync(string cs,Guid owner,
        SqlWriteExecutionResult result,SqlWriteFeedCursor displayed,CancellationToken token=default)
    {
        if(firstSectionCatalog is null) throw new InvalidOperationException("Команда не создаёт первый раздел.");
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            var current=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            if(current.ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("The historical root journal generation changed.");
            return RemovesRoot
                ?ReadRemovedFirstSection(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(Intent),
                    reverse?.SectionId,reverse?.PositionIds,ct)
                :ReadCreatedFirstSection(conn,tx,new SqlWriteGeneratedIds.RequestIdentity(Intent),
                    requireProtected:original.RequiresProtectedIdentity,emitted:receipt.GeneratedIdentity,
                    lockForRemoval:false,ct);
        },token);
    }

    private void VerifyProtectedFirstSectionIds(SqlWriteGeneratedIds.RequestIdentity source,byte[] payload,
        byte[]? emitted,FirstSectionIds created)
    {
        if(emitted is not null && !payload.AsSpan().SequenceEqual(emitted))
            throw new InvalidDataException("Защищённая квитанция первого раздела не совпала с журналом.");
        var decoded=SqlWriteGeneratedIds.Decode(payload,source,FixtureNonce,1+firstSectionCatalog!.Count);
        if(decoded[0]!=created.SectionId || !decoded.Skip(1).SequenceEqual(created.PositionIds))
            throw new InvalidDataException("ID первого раздела или позиций не совпали с защищённой квитанцией.");
    }
}

using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Draft-only extra KS-2 lines: copy-on-write when other (possibly signed)
/// acts share a position, safe orphan cleanup and act-specific row ordering.
/// </summary>
public static partial class SqlServerActs
{
    private sealed record ExtraContext(long LineId,long ContractId,long SystemId,
        int Order,string Name,string Unit,decimal Quantity,decimal Price,
        bool Signed,bool Locked,double NativeQuantity,double? NativePrice);

    private static ExtraContext? LoadExtra(SqlConnection conn,SqlTransaction tx,
        long actId,long positionId)
    {
        using var cmd=new SqlCommand(
            "SELECT al.id,a.contract_id,p.system_id,ISNULL(p.[order],0),p.name,p.unit," +
            "al.qty,al.price,a.signed,CASE WHEN ISNULL(o.archived,0)=1 OR ISNULL(c.stage_rest,0)=1 THEN 1 ELSE 0 END " +
            "FROM dbo.act_lines al WITH (UPDLOCK,HOLDLOCK) " +
            "JOIN dbo.acts a ON a.id=al.act_id " +
            "JOIN dbo.contracts c WITH (HOLDLOCK) ON c.id=a.contract_id " +
            "JOIN dbo.objects o WITH (HOLDLOCK) ON o.id=c.object_id " +
            "JOIN dbo.positions p ON p.id=al.position_id " +
            "JOIN dbo.systems sy ON sy.id=p.system_id AND sy.contract_id=a.contract_id " +
            "WHERE al.act_id=@act AND al.position_id=@position " +
            "AND p.parent_id IS NULL AND p.out_of_kp=1 " +
            "AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0",conn,tx);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=positionId;
        using var r=cmd.ExecuteReader();
        if (!r.Read()) return null;
        decimal D(int i) => r.IsDBNull(i) ? 0m :
            Money.FromDouble(Convert.ToDouble(r.GetValue(i),CultureInfo.InvariantCulture));
        return new ExtraContext(
            SqlInteger.ReadInt64(r, 0),
            SqlInteger.ReadInt64(r, 1),
            SqlInteger.ReadInt64(r, 2),
            SqlInteger.ReadInt32(r, 3),
            r.IsDBNull(4) ? "" : r.GetString(4),r.IsDBNull(5) ? "" : r.GetString(5),
            D(6),D(7),SqlFlag.Read(r, 8),
            SqlFlag.Read(r, 9),r.IsDBNull(6)?0d:Convert.ToDouble(r.GetValue(6),CultureInfo.InvariantCulture),
            r.IsDBNull(7)?null:r.GetDouble(7));
    }

    private static bool SharedExtra(SqlConnection conn,SqlTransaction tx,long actId,long positionId)
    {
        using var cmd=new SqlCommand(
            "SELECT TOP(1) al.id FROM dbo.act_lines al WITH (UPDLOCK,HOLDLOCK) " +
            "WHERE al.position_id=@position AND al.act_id<>@act",conn,tx);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=positionId;
        return cmd.ExecuteScalar() is not null;
    }

    private static void LogExtra(SqlConnection conn,SqlTransaction tx,
        long actId,long contractId,string action,string details)
    {
        using var cmd=new SqlCommand(
            "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) " +
            "VALUES (@time,@user,N'act',@act,@action,@details,@contract)",conn,tx);
        cmd.Parameters.AddWithValue("@time",DateTime.Now);
        cmd.Parameters.AddWithValue("@user",ChangeLog.CurrentUser);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        cmd.Parameters.AddWithValue("@action",action);
        cmd.Parameters.AddWithValue("@details",details);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=contractId;
        if (SqlDmlCount.Execute(cmd)!=1) throw new DBConcurrencyException("Не подтверждён журнал доппозиции.");
    }

    /// <summary>
    /// Delete an unused out-of-KP position ONLY when it has no KS, procurement,
    /// movements, shipment or child-position references. Never cascade user data.
    /// Shared extras keep a quantity equal to remaining act-line quantities.
    /// </summary>
    private static bool CleanupOrphanExtra(SqlConnection conn,SqlTransaction tx,long positionId)
    {
        using var check=new SqlCommand(
            "SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id=@id) " +
            "OR EXISTS(SELECT 1 FROM dbo.procurement WHERE position_id=@id) " +
            "OR EXISTS(SELECT 1 FROM dbo.movements WHERE position_id=@id) " +
            "OR EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE position_id=@id) " +
            "OR EXISTS(SELECT 1 FROM dbo.positions WHERE parent_id=@id) " +
            "THEN 1 ELSE 0 END",conn,tx);
        check.Parameters.Add("@id",SqlDbType.BigInt).Value=positionId;
        var referenced=SqlInteger.RequireInt32(check.ExecuteScalar())!=0;
        if (!referenced)
        {
            using var delete=new SqlCommand(
                "DELETE FROM dbo.positions WHERE id=@id AND out_of_kp=1",conn,tx);
            delete.Parameters.Add("@id",SqlDbType.BigInt).Value=positionId;
            return SqlDmlCount.Execute(delete)==1;
        }
        using var update=new SqlCommand(
            "UPDATE dbo.positions SET qty=ISNULL((" +
            "SELECT ROUND(SUM(al.qty),6) FROM dbo.act_lines al WHERE al.position_id=@id),0) " +
            "WHERE id=@id AND out_of_kp=1",conn,tx);
        update.Parameters.Add("@id",SqlDbType.BigInt).Value=positionId;
        if (SqlDmlCount.Execute(update)!=1) throw new DBConcurrencyException("Доппозиция исчезла.");
        return false;
    }

    /// <summary>
    /// Equivalent to Python update_extra_line: edit the current act only.
    /// A changed shared name/unit clones the position and rebinds this act's
    /// line, protecting every other act (including signed acts).
    /// Returns the current position ID, which may change after clone.
    /// </summary>
    public static long UpdateExtraLine(string connectionString,long actId,long positionId,
        string name,string unit,decimal price,string expectedRevision, long? expectedContractId = null,
        CellWriteBaseline? documentBaseline = null)
    {
        name=(name??"").Trim();
        unit=(unit??"").Trim();
        if (name.Length==0) throw new ArgumentException("Наименование не может быть пустым.");
        if (unit.Length==0 || unit.Length>32) throw new ArgumentException("Некорректная единица измерения.");
        if (price<0m || price>1000000000000m)
            throw new ArgumentOutOfRangeException(nameof(price));
        if (string.IsNullOrWhiteSpace(expectedRevision))
            throw new DBConcurrencyException("Нет подтверждённой ревизии КС.");
        RequirePilotWrite(connectionString);
        using var conn=SqlServerDatabase.Open(connectionString);
        using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
        var rev=SqlServerDatabase.LockRevision(conn,tx);
        if (rev is null) throw new DBConcurrencyException("Отсутствует meta.rev.");
        var conflict = CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) throw new DBConcurrencyException(conflict.Error);
        var targetId=UpdateExtraLineCore(conn,tx,actId,positionId,name,unit,price,expectedContractId);
        SqlServerDatabase.BumpPositionRevision(conn,tx);
        tx.Commit();
        return targetId;
    }

    internal static long UpdateExtraLineCore(SqlConnection conn,SqlTransaction tx,long actId,long positionId,
        string name,string unit,decimal price,long? expectedContractId,Guid? cloneOperation=null,int? expectedShift=null,
        double? inverseLinePrice=null,double? nativeInversePrice=null)
    {
        var row=LoadExtra(conn,tx,actId,positionId)
            ?? throw new InvalidOperationException("Дополнительная строка не принадлежит этому акту.");
        if (row.Signed || row.Locked)
            throw new InvalidOperationException("Подписанный акт или недоступный документ изменять нельзя.");
        if (expectedContractId is long expected && expected != row.ContractId)
            throw new InvalidOperationException("Акт относится к другому договору.");
        if (!ActLinesMatchContract(conn, tx, actId, row.ContractId))
            throw new InvalidOperationException("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.");

        var shared=SharedExtra(conn,tx,actId,positionId);
        var labelsChanged=!string.Equals(name,row.Name,StringComparison.Ordinal) ||
            !string.Equals(unit,row.Unit,StringComparison.Ordinal);
        var targetId=positionId;
        if(inverseLinePrice.HasValue && (shared || !double.IsFinite(inverseLinePrice.Value) || inverseLinePrice is <0d or >1000000000000d))
            throw new SqlWriteDependencyException("Раздельная обратная цена доппозиции не подтверждена.");
        if(nativeInversePrice is double native && (!double.IsFinite(native) || native is <0d or >1000000000000d ||
            shared && labelsChanged && (!cloneOperation.HasValue || row.NativePrice is not double oldNative ||
                BitConverter.DoubleToInt64Bits(native)!=BitConverter.DoubleToInt64Bits(oldNative))))
            throw new SqlWriteDependencyException("Нативная обратная цена доппозиции не подтверждена.");
        if (shared && labelsChanged)
        {
            // Preserve every other field of this position (notes, pricing and
            // report metadata), but assign this KS-2 its own new top-level ID.
            using (var shift=new SqlCommand(
                "UPDATE dbo.positions SET [order]=[order]+1 " +
                "WHERE system_id=@system AND [order]>@order" +
                (cloneOperation.HasValue?" AND parent_id IS NULL":""),conn,tx))
            {
                shift.Parameters.Add("@system",SqlDbType.BigInt).Value=row.SystemId;
                shift.Parameters.Add("@order",SqlDbType.Int).Value=row.Order;
                var shifted=SqlDmlCount.Execute(shift);
                if(expectedShift is int count && shifted!=count)
                    throw new DBConcurrencyException("Состав сдвига порядка изменился.");
            }
            using (var clone=new SqlCommand(
                "DECLARE @created TABLE(id bigint NOT NULL); INSERT dbo.positions (system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price," +
                "purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual," +
                "work_price,cost_note,cost_color,work_sell,work_cost) OUTPUT INSERTED.id INTO @created " +
                "SELECT system_id,NULL,catalog_item_id,N'',basis,@name,@unit,@qty,@price," +
                "purchase_price,note,extra_json,source_row,@order,1,formulas,stage_src,area_manual," +
                "work_price,cost_note,cost_color,work_sell,work_cost FROM dbo.positions " +
                "WHERE id=@old AND out_of_kp=1; SELECT id FROM @created;",conn,tx))
            {
                clone.Parameters.Add("@old",SqlDbType.BigInt).Value=positionId;
                clone.Parameters.Add("@name",SqlDbType.NVarChar,-1).Value=name;
                clone.Parameters.Add("@unit",SqlDbType.NVarChar,32).Value=unit;
                // Scoped clone must preserve the locked act line's native FLOAT, not its display rounding.
                clone.Parameters.Add("@qty",SqlDbType.Float).Value=cloneOperation.HasValue?row.NativeQuantity:(double)row.Quantity;
                clone.Parameters.Add("@price",SqlDbType.Float).Value=nativeInversePrice??(double)price;
                clone.Parameters.Add("@order",SqlDbType.Int).Value=row.Order+1;
                targetId=SqlInteger.RequireInt64(clone.ExecuteScalar());
            }
            using (var relink=new SqlCommand(
                "UPDATE dbo.act_lines SET position_id=@new,price=@price " +
                "WHERE id=@line AND act_id=@act AND position_id=@old",conn,tx))
            {
                relink.Parameters.Add("@new",SqlDbType.BigInt).Value=targetId;
                relink.Parameters.Add("@old",SqlDbType.BigInt).Value=positionId;
                relink.Parameters.Add("@line",SqlDbType.BigInt).Value=row.LineId;
                relink.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
                relink.Parameters.Add("@price",SqlDbType.Float).Value=nativeInversePrice??(double)price;
                if(SqlDmlCount.Execute(relink)!=1)
                    throw new DBConcurrencyException("Позиция акта изменилась.");
            }
            CleanupOrphanExtra(conn,tx,positionId);
            if(cloneOperation is Guid operation)
            {
                using var log=new SqlCommand(
                    "INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id) "+
                    "VALUES (@time,@user,N'position',@id,N'create',@details,@contract)",conn,tx);
                log.Parameters.AddWithValue("@time",DateTime.Now);
                log.Parameters.AddWithValue("@user",ChangeLog.CurrentUser);
                log.Parameters.Add("@id",SqlDbType.BigInt).Value=targetId;
                log.Parameters.Add("@contract",SqlDbType.BigInt).Value=row.ContractId;
                log.Parameters.AddWithValue("@details","Копия доппозиции "+positionId+SqlActLifecycleCommand.CreationMarker(operation));
                if(SqlDmlCount.Execute(log)!=1) throw new DBConcurrencyException("Не подтверждён журнал копии доппозиции.");
            }
        }
        else
        {
            if (!shared)
                using (var position=new SqlCommand(
                    "UPDATE dbo.positions SET name=@name,unit=@unit,price=@price " +
                    "WHERE id=@id AND out_of_kp=1",conn,tx))
                {
                    position.Parameters.Add("@name",SqlDbType.NVarChar,-1).Value=name;
                    position.Parameters.Add("@unit",SqlDbType.NVarChar,32).Value=unit;
                    position.Parameters.Add("@price",SqlDbType.Float).Value=nativeInversePrice??(double)price;
                    position.Parameters.Add("@id",SqlDbType.BigInt).Value=positionId;
                    if(SqlDmlCount.Execute(position)!=1) throw new DBConcurrencyException("Позиция исчезла.");
                }
            // For a shared line price is ALWAYS local to ActLine.
            using var line=new SqlCommand(
                "UPDATE dbo.act_lines SET price=@price WHERE id=@id AND act_id=@act",conn,tx);
            line.Parameters.Add("@price",SqlDbType.Float).Value=inverseLinePrice??nativeInversePrice??(double)price;
            line.Parameters.Add("@id",SqlDbType.BigInt).Value=row.LineId;
            line.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
            if(SqlDmlCount.Execute(line)!=1) throw new DBConcurrencyException("Строка акта исчезла.");
        }
        LogExtra(conn,tx,actId,row.ContractId,"line",
            $"Дополнительная строка КС-2: {name[..Math.Min(name.Length,80)]}, {unit}, " +
            (nativeInversePrice is double auditPrice ? auditPrice.ToString("0.00") : price.ToString("0.00")));
        return targetId;
    }

    // Inverse of a confirmed copy-on-write. Preserve the act_line identity
    // and its own historical price. The adapter verifies the entire native
    // section before DML and after the operation journal.
    internal static void UndoExtraCloneCore(SqlConnection conn,SqlTransaction tx,long contractId,
        long actId,long systemId,long sourceId,long copyId,long lineId,double historicalPrice,
        IEnumerable<(long Id,int Order)> orders)
    {
        var row=RequireExtraCore(conn,tx,actId,copyId,contractId);
        if(sourceId==copyId || row.SystemId!=systemId || row.LineId!=lineId ||
            !double.IsFinite(historicalPrice) || SharedExtra(conn,tx,actId,copyId))
            throw new SqlWriteDependencyException("Копия доппозиции больше не принадлежит только этому акту.");
        using(var relink=new SqlCommand("""
            UPDATE al SET position_id=@source,price=@price
            FROM dbo.act_lines al
            WHERE al.id=@line AND al.act_id=@act AND al.position_id=@copy
              AND EXISTS(SELECT 1 FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK)
                WHERE p.id=@source AND p.system_id=@system AND p.parent_id IS NULL AND p.out_of_kp=1)
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines l WITH (UPDLOCK,HOLDLOCK)
                WHERE l.act_id=@act AND l.position_id=@source);
            """,conn,tx))
        {
            relink.Parameters.Add("@source",SqlDbType.BigInt).Value=sourceId;
            relink.Parameters.Add("@copy",SqlDbType.BigInt).Value=copyId;
            relink.Parameters.Add("@line",SqlDbType.BigInt).Value=lineId;
            relink.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
            relink.Parameters.Add("@system",SqlDbType.BigInt).Value=systemId;
            relink.Parameters.Add("@price",SqlDbType.Float).Value=historicalPrice;
            if(SqlDmlCount.Execute(relink)!=1)
                throw new SqlWriteDependencyException("Исходная привязка доппозиции изменилась.");
        }
        // The existing orphan routine recalculates the shared source and
        // removes the copy only if it has no business references. The
        // terminal global absence proof also covers stage_src references.
        if(CleanupOrphanExtra(conn,tx,sourceId) || !CleanupOrphanExtra(conn,tx,copyId))
            throw new SqlWriteDependencyException("Копия доппозиции получила новые защищённые ссылки.");
        WriteExtraOrder(conn,tx,actId,row,sourceId,orders,$"Отмена копирования доппозиции {copyId} → {sourceId}");
    }

    public static SqlServerDatabase.SaveResult MoveExtraLine(string connectionString,
        long actId,long positionId,int direction,string expectedRevision,
        long? anchorId=null,bool before=false, long? expectedContractId = null,
        CellWriteBaseline? documentBaseline = null)
    {
        RequirePilotWrite(connectionString);
        using var conn=SqlServerDatabase.Open(connectionString);
        using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
        var rev=SqlServerDatabase.LockRevision(conn,tx);
        if(rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.",expectedRevision);
        var conflict = CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) return conflict;
        var row=LoadExtra(conn,tx,actId,positionId);
        if(row is null) return SqlServerDatabase.SaveResult.Fail("Позиция не найдена в акте.",rev);
        if(row.Signed || row.Locked)
            return SqlServerDatabase.SaveResult.Fail("Подписанный акт изменять нельзя.",rev);
        if (expectedContractId is long expected && expected != row.ContractId)
            return SqlServerDatabase.SaveResult.Fail("Акт относится к другому договору.", rev);
        if (!ActLinesMatchContract(conn, tx, actId, row.ContractId))
            return SqlServerDatabase.SaveResult.Fail("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.", rev);

        if(SharedExtra(conn,tx,actId,positionId))
            return SqlServerDatabase.SaveResult.Fail("Позиция используется в других актах; порядок менять нельзя.",rev);
        var roots=new List<KsExtraOrdering.Row>();
        using (var read=new SqlCommand(
            "SELECT p.id,p.out_of_kp,CASE WHEN al.id IS NULL THEN 0 ELSE 1 END " +
            "FROM dbo.positions p LEFT JOIN dbo.act_lines al ON al.position_id=p.id AND al.act_id=@act " +
            "WHERE p.system_id=@system AND p.parent_id IS NULL ORDER BY p.[order],p.id",conn,tx))
        {
            read.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
            read.Parameters.Add("@system",SqlDbType.BigInt).Value=row.SystemId;
            using var r=read.ExecuteReader();
            while(r.Read()) roots.Add(new KsExtraOrdering.Row(
                SqlInteger.ReadInt64(r, 0),
                SqlFlag.Read(r, 1),
                SqlInteger.ReadInt32(r, 2)==1));
        }
        IReadOnlyList<long> ordered;
        try { ordered=KsExtraOrdering.Plan(roots,positionId,direction,anchorId,before); }
        catch(ArgumentException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message,rev); }
        catch(InvalidOperationException ex) { return SqlServerDatabase.SaveResult.Fail(ex.Message,rev); }
        if(roots.Select(r=>r.Id).SequenceEqual(ordered))
            return QuantityDocumentReceipt(conn, tx, row.ContractId, rev, documentBaseline);
        WriteExtraOrder(conn,tx,actId,row,positionId,ordered.Select((id,i)=>(id,i)));
        var updated=SqlServerDatabase.BumpPositionRevision(conn,tx);
        var receipt = QuantityDocumentReceipt(conn, tx, row.ContractId, updated, documentBaseline);
        tx.Commit();
        return receipt;
    }

    internal static void MoveExtraLineCore(SqlConnection conn,SqlTransaction tx,long contractId,
        long actId,long positionId,long systemId,IEnumerable<(long Id,int Order)> changes)
    {
        var row=RequireExtraCore(conn,tx,actId,positionId,contractId);
        if(row.SystemId!=systemId || SharedExtra(conn,tx,actId,positionId))
            throw new SqlWriteDependencyException("Позиция используется в другом акте или разделе.");
        WriteExtraOrder(conn,tx,actId,row,positionId,changes);
    }

    // Same quantity DML, total and positional-SMR calculation as ordinary
    // input. The adapter proved that formulas cannot reference this extra;
    // no second graph scan or rewrite of unrelated formulas is necessary.
    internal static void SetExtraQuantityCore(SqlConnection conn,SqlTransaction tx,long actId,
        long positionId,long contractId,decimal qty,string formula,double? restoredPrivateAggregate=null)
    {
        var row=RequireExtraCore(conn,tx,actId,positionId,contractId);
        if(qty<=Eps)
            throw new SqlWriteDependencyException("Нужен положительный объём доппозиции.");
        UpdateActLineQuantityCore(conn,tx,actId,positionId,qty,formula);
        UpdateExtraQuantityTotalCore(conn,tx,positionId,restoredPrivateAggregate);
        SqlServerDatabase.SyncActWork(conn,tx,new[]{actId});
        LogExtra(conn,tx,actId,contractId,"line",
            $"КС-2: объём доппозиции {positionId}: {row.Quantity:0.######} → {qty:0.######}");
    }

    private static void WriteExtraOrder(SqlConnection conn,SqlTransaction tx,long actId,ExtraContext row,
        long positionId,IEnumerable<(long Id,int Order)> changes,string? auditDetails=null)
    {
        // Use the same exact DML for legacy renumbering and scoped changes.
        foreach(var part in changes.Chunk(128))
        {
            var commands=new List<SqlBatchCommand>(part.Length);
            foreach(var (id,order) in part)
            {
                var update=new SqlBatchCommand(
                    "UPDATE dbo.positions SET [order]=@n WHERE id=@id AND system_id=@sys AND parent_id IS NULL");
                update.Parameters.Add("@n",SqlDbType.Int).Value=order;
                update.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
                update.Parameters.Add("@sys",SqlDbType.BigInt).Value=row.SystemId;
                commands.Add(update);
            }
            if(SqlDmlCount.ExecuteBatch(conn,tx,commands).Any(n=>n!=1))
                throw new DBConcurrencyException("При перемещении пропала позиция.");
        }
        LogExtra(conn,tx,actId,row.ContractId,"line",auditDetails??$"Позиция {positionId}: изменение порядка в КС-2");
    }

    public static SqlServerDatabase.SaveResult DeleteExtraLine(string connectionString,
        long actId,long positionId,string expectedRevision, long? expectedContractId = null,
        CellWriteBaseline? documentBaseline = null)
    {
        RequirePilotWrite(connectionString);
        using var conn=SqlServerDatabase.Open(connectionString);
        using var tx=conn.BeginTransaction(IsolationLevel.Serializable);
        var rev=SqlServerDatabase.LockRevision(conn,tx);
        if(rev is null) return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.",expectedRevision);
        var conflict = CheckQuantityDocument(conn, tx, expectedContractId, expectedRevision, rev, documentBaseline);
        if (conflict is not null) return conflict;
        var row=LoadExtra(conn,tx,actId,positionId);
        if(row is null) return SqlServerDatabase.SaveResult.Fail("Дополнительная строка отсутствует.",rev);
        if(row.Signed || row.Locked)
            return SqlServerDatabase.SaveResult.Fail("Подписанный акт или недоступный документ изменять нельзя.",rev);
        if (expectedContractId is long expected && expected != row.ContractId)
            return SqlServerDatabase.SaveResult.Fail("Акт относится к другому договору.", rev);
        if (!ActLinesMatchContract(conn, tx, actId, row.ContractId))
            return SqlServerDatabase.SaveResult.Fail("В акте есть чужие, дочерние или повторяющиеся позиции. Изменение запрещено.", rev);

        DeleteExtraLineCore(conn,tx,actId,positionId,row);
        var updated=SqlServerDatabase.BumpPositionRevision(conn,tx);
        var receipt = QuantityDocumentReceipt(conn, tx, row.ContractId, updated, documentBaseline);
        tx.Commit();
        return receipt;
    }

    internal static void DeleteExtraLineCore(SqlConnection conn,SqlTransaction tx,long actId,long positionId,
        long contractId,bool syncWork=true)
    {
        var row=RequireExtraCore(conn,tx,actId,positionId,contractId);
        DeleteExtraLineCore(conn,tx,actId,positionId,row,syncWork);
    }

    private static ExtraContext RequireExtraCore(SqlConnection conn,SqlTransaction tx,long actId,long positionId,long contractId)
    {
        var row=LoadExtra(conn,tx,actId,positionId)
            ?? throw new SqlWriteDependencyException("Дополнительная строка отсутствует.");
        if(row.Signed || row.Locked || row.ContractId!=contractId || !ActLinesMatchContract(conn,tx,actId,contractId))
            throw new SqlWriteDependencyException("Дополнительная строка не принадлежит редактируемому акту.");
        return row;
    }

    private static void DeleteActLineCore(SqlConnection conn,SqlTransaction tx,long actId,long positionId,long lineId)
    {
        using var delete=new SqlCommand(
            "DELETE FROM dbo.act_lines WHERE id=@id AND act_id=@act AND position_id=@pid",conn,tx);
        delete.Parameters.Add("@id",SqlDbType.BigInt).Value=lineId;
        delete.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        delete.Parameters.Add("@pid",SqlDbType.BigInt).Value=positionId;
        if(SqlDmlCount.Execute(delete)!=1)throw new DBConcurrencyException("Строка акта была изменена.");
    }

    private static void DeleteExtraLineCore(SqlConnection conn,SqlTransaction tx,long actId,long positionId,
        ExtraContext row,bool syncWork=true)
    {
        DeleteActLineCore(conn,tx,actId,positionId,row.LineId);
        CleanupOrphanExtra(conn,tx,positionId);
        if(syncWork) SqlServerDatabase.SyncActWork(conn,tx,new[]{actId});
        LogExtra(conn,tx,actId,row.ContractId,"line",
            $"КС-2: удалена дополнительная строка «{row.Name[..Math.Min(row.Name.Length,60)]}»");
    }
}

using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Ordinary draft extra lines. The existing domain writers execute
/// inside the scoped transaction. Shared positions, auxiliary references and
/// formula graphs are not admitted until their full structural proof exists.</summary>
internal sealed class SqlActExtraCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_act_extra";
    internal enum Action { Add, Edit, Delete }
    internal sealed record Position(long Id,int Order,string Name,string Unit,double Qty,double Price,
        bool Extra,bool Root,bool Unsafe,string Other);
    internal sealed record Line(long Id,long PositionId,double Qty,string Formula,double Price,double WorkPrice);
    internal sealed record Original(SqlActChargeOriginal Header,long SystemId,string SystemDigest,
        double Smr,double Transport,IReadOnlyList<Position> Positions,IReadOnlyList<Line> Lines)
    {
        internal string Digest => SqlActSignatureCommand.Digest(new
        { Header.Identity,Header.Value,SystemId,SystemDigest,Smr,Transport,Positions,Lines });
    }

    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Original original;
    private readonly Action action;
    private readonly long positionId;
    private readonly string name,unit;
    private readonly double qty,price;
    private readonly double expectedSmr;
    private readonly SqlWriteScopePlan scope;

    private SqlActExtraCommand(string nonce,Original original,Action action,long positionId,
        string name,string unit,decimal qty,decimal price,Guid operation,Guid session)
    {
        if(!Guid.TryParseExact(nonce,"N",out _)) throw new ArgumentException("Exact owned fixture nonce required.");
        FixtureNonce=nonce; this.original=original; this.action=action; this.positionId=positionId;
        this.name=name.Trim(); this.unit=unit.Trim(); this.qty=(double)qty; this.price=(double)price;
        var h=original.Header; var changes=new List<SqlWriteChange>();
        if(action!=Action.Delete && (this.name.Length==0 || this.name.Length>SqlWriteBinaryCodec.MaxTextLength ||
            this.unit.Length is <1 or >32 || price is <0m or >NumberText.MaxNumber ||
            action==Action.Add && (qty<=0.000001m || qty>NumberText.MaxNumber)))
            throw new ArgumentException("Недопустимые реквизиты доппозиции.");
        if(action==Action.Add)
        {
            changes.Add(new(new(SqlWriteEntity.Act,h.ActId,"extra_create"),SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N"))));
        }
        else
        {
            var p=RequirePosition(original,positionId);
            var line=original.Lines.Single(l=>l.PositionId==positionId);
            if(action==Action.Edit)
            {
                changes.Add(new(Pos("name"),SqlWriteValue.From(p.Name),SqlWriteValue.From(this.name)));
                changes.Add(new(Pos("unit"),SqlWriteValue.From(p.Unit),SqlWriteValue.From(this.unit)));
                changes.Add(new(Pos("price"),SqlWriteValue.From(p.Price),SqlWriteValue.From(this.price)));
                changes.Add(new(new(SqlWriteEntity.ActLine,line.Id,"price"),SqlWriteValue.From(line.Price),SqlWriteValue.From(this.price)));
            }
            else
            {
                changes.Add(new(Pos("extra_exists"),SqlWriteValue.From(true),SqlWriteValue.From(false)));
                changes.Add(new(new(SqlWriteEntity.ActLine,line.Id,"extra_exists"),SqlWriteValue.From(true),SqlWriteValue.From(false)));
            }
        }
        expectedSmr= h.Identity.SmrMode=="pos" && action!=Action.Edit
            ? SqlServerDatabase.CalculateActWork(original.Lines.Where(l=>action!=Action.Delete || l.PositionId!=positionId)
                .Select(l=>(l.Qty,l.WorkPrice))) : original.Smr;
        if(h.Identity.SmrMode=="pos" && action!=Action.Edit)
            changes.Add(new(new(SqlWriteEntity.Act,h.ActId,"smr_amount"),SqlWriteValue.From(original.Smr),SqlWriteValue.From(expectedSmr)));
        Intent=new(operation,session,FixtureKind,changes,h.Dependencies()
            .Append(new(new(SqlWriteEntity.Act,h.ActId,"extra_original"),SqlWriteValue.From(original.Digest))),
            protocolEpoch:h.Identity.Epoch);
        scope=new(SqlActChargeCommand.SharedScopeRequests(h)
            .Append(new(new(SqlWriteEntity.Contract,h.Identity.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
            .Append(new(new(SqlWriteEntity.Act,h.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
            .Append(new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive))
            .Concat(Intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
        SqlWriteTarget Pos(string field)=>new(SqlWriteEntity.Position,positionId,field);
    }

    private static Position RequirePosition(Original original,long positionId)
    {
        var p=original.Positions.SingleOrDefault(p=>p.Id==positionId);
        if(p is null || !p.Extra || !p.Root || p.Unsafe || original.Lines.Count(l=>l.PositionId==positionId)!=1)
            throw new SqlWriteDependencyException("Доппозиция имеет общие или защищённые зависимости.");
        return p;
    }

    internal static Original Read(SqlConnection conn,SqlTransaction tx,long contractId,long actId,long systemId,
        CancellationToken token=default)
    {
        var h=SqlActChargeOriginal.Read(conn,tx,contractId,actId,SqlActChargeField.Pnr,token,requireUnstaged:true,allowExtras:true);
        if(h.Identity.SectionJson.Length!=0 || h.Identity.SmrBySystem || h.Identity.ManualTotalCents!=-1)
            throw new SqlWriteDependencyException("Доппозиции с ручным итогом или разбивкой требуют отдельной проверки.");
        using var cmd=new SqlCommand("""
            SELECT sy.* FROM dbo.systems sy WHERE sy.id=@system AND sy.contract_id=@cid;
            SELECT smr_amount,transport_amount FROM dbo.acts WHERE id=@act AND contract_id=@cid AND signed=0;
            SELECT p.*,
                CASE WHEN EXISTS(SELECT 1 FROM dbo.act_lines l WHERE l.position_id=p.id AND l.act_id<>@act)
                    OR EXISTS(SELECT 1 FROM dbo.procurement l WHERE l.position_id=p.id)
                    OR EXISTS(SELECT 1 FROM dbo.movements l WHERE l.position_id=p.id)
                    OR EXISTS(SELECT 1 FROM dbo.shipment_lines l WHERE l.position_id=p.id)
                    OR EXISTS(SELECT 1 FROM dbo.positions q WHERE q.parent_id=p.id OR q.stage_src=p.id)
                    OR p.stage_src IS NOT NULL THEN 1 ELSE 0 END AS unsafe_extra
            FROM dbo.positions p WHERE p.system_id=@system ORDER BY p.id;
            SELECT al.id,al.position_id,al.qty,al.qty_formula,al.price,al.work_price
            FROM dbo.act_lines al WHERE al.act_id=@act ORDER BY al.position_id,al.id;
            """,conn,tx);
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=systemId;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!r.Read()) throw new SqlWriteDependencyException("Раздел не принадлежит договору.");
        string DigestFields(Func<string,bool> include)
        {
            var fields=new List<object?>();
            for(var i=0;i<r.FieldCount;i++)
                if(include(r.GetName(i))) fields.Add(r.IsDBNull(i)?null:r.GetValue(i));
            return SqlActSignatureCommand.Digest(fields);
        }
        var systemDigest=DigestFields(_=>true);
        if(r.Read() || !r.NextResult() || !r.Read()) throw new InvalidDataException("Нет финансового оригинала КС.");
        var smr=r.GetDouble(0); var transport=r.GetDouble(1);
        if(r.Read() || !r.NextResult()) throw new InvalidDataException("Нет состава раздела КС.");
        var positions=new List<Position>();
        int Col(string field)=>r.GetOrdinal(field);
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            if(positions.Count>=10000) throw new SqlWriteDependencyException("Состав раздела превышает проверенный пакет.");
            positions.Add(new(SqlInteger.ReadInt64(r,Col("id")),SqlInteger.ReadInt32(r,Col("order")),
                r.GetString(Col("name")),r.GetString(Col("unit")),r.GetDouble(Col("qty")),r.GetDouble(Col("price")),
                SqlFlag.Read(r,Col("out_of_kp")),r.IsDBNull(Col("parent_id")),r.GetInt32(Col("unsafe_extra"))!=0,
                DigestFields(field=>field is not ("id" or "order" or "name" or "unit" or "qty" or "price" or "unsafe_extra"))));
        }
        if(!r.NextResult()) throw new InvalidDataException("Нет состава строк КС.");
        var lines=new List<Line>();
        while(r.Read())
        {
            token.ThrowIfCancellationRequested();
            if(lines.Count>=10000 || r.IsDBNull(3) || r.GetString(3).Length!=0)
                throw new SqlWriteDependencyException("Доппозиции с формулами объёма требуют отдельной проверки.");
            lines.Add(new(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1),r.GetDouble(2),r.GetString(3),r.GetDouble(4),r.GetDouble(5)));
        }
        if(r.NextResult()) throw new InvalidDataException("Unexpected extra original result.");
        return new(h,systemId,systemDigest,smr,transport,positions.AsReadOnly(),lines.AsReadOnly());
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contractId,long actId,long systemId,
        CancellationToken token=default)=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
        (conn,tx,ct)=>Read(conn,tx,contractId,actId,systemId,ct),token);

    internal static SqlActExtraCommand Add(string nonce,Original original,string name,string unit,decimal qty,decimal price,Guid operation,Guid session)
        =>new(nonce,original,Action.Add,0,name,unit,qty,price,operation,session);
    internal static SqlActExtraCommand Edit(string nonce,Original original,long positionId,string name,string unit,decimal price,Guid operation,Guid session)
        =>new(nonce,original,Action.Edit,positionId,name,unit,0m,price,operation,session);
    internal static SqlActExtraCommand Delete(string nonce,Original original,long positionId,Guid operation,Guid session)
        =>new(nonce,original,Action.Delete,positionId,"","",0m,0m,operation,session);

    private long CreatedId(SqlConnection conn,SqlTransaction tx)
    {
        var h=original.Header;
        using var cmd=new SqlCommand("""
            SELECT TOP(2) p.id FROM dbo.change_log l JOIN dbo.positions p ON p.id=l.entity_id
            JOIN dbo.act_lines al ON al.position_id=p.id AND al.act_id=@act
            WHERE l.entity=N'position' AND l.action=N'create' AND l.contract_id=@cid
              AND p.system_id=@system AND p.out_of_kp=1
              AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
            """,conn,tx);
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=h.Identity.ContractId;
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=h.ActId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=original.SystemId;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
        using var r=cmd.ExecuteReader();
        if(!r.Read()) throw new SqlWriteDependencyException("Нет подтверждённой созданной доппозиции.");
        var id=SqlInteger.ReadInt64(r,0);
        if(id<=0 || r.Read() || r.NextResult()) throw new InvalidDataException("Неоднозначный ID доппозиции.");
        return id;
    }

    internal Task<long> ReadConfirmedCreatedIdAsync(string cs,Guid owner,SqlWriteExecutionResult result)
    {
        if(action!=Action.Add) throw new InvalidOperationException("Это не создание доппозиции.");
        _=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            if(SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct).ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола.");
            return CreatedId(conn,tx);
        },default);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact extra intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var h=original.Header;
        var current=Read(conn,tx,h.Identity.ContractId,h.ActId,original.SystemId);
        if(current.Digest!=original.Digest)
            throw new SqlWriteDependencyException("КС или выбранный раздел изменились после подтверждения.");
        long id=positionId;
        if(action==Action.Add)
        {
            id=SqlServerActs.AddExtraLineCore(conn,tx,h.ActId,original.SystemId,name,unit,(decimal)qty,(decimal)price,
                h.Identity.ContractId,intent.OperationId);
            if(CreatedId(conn,tx)!=id) throw new InvalidDataException("Не подтверждён ID новой доппозиции.");
        }
        else
        {
            _=RequirePosition(current,id);
            if(action==Action.Edit)
            {
                if(SqlServerActs.UpdateExtraLineCore(conn,tx,h.ActId,id,name,unit,(decimal)price,h.Identity.ContractId)!=id)
                    throw new InvalidDataException("Неожиданная замена ID доппозиции.");
            }
            else SqlServerActs.DeleteExtraLineCore(conn,tx,h.ActId,id,h.Identity.ContractId);
        }
        var after=Read(conn,tx,h.Identity.ContractId,h.ActId,original.SystemId);
        if(after.Header.Identity!=h.Identity || !after.Header.Value.Equals(h.Value) ||
            after.SystemDigest!=current.SystemDigest || after.Transport!=current.Transport || after.Smr!=expectedSmr ||
            !after.Positions.Where(p=>p.Id!=id).SequenceEqual(current.Positions.Where(p=>p.Id!=id)) ||
            !after.Lines.Where(l=>l.PositionId!=id).SequenceEqual(current.Lines.Where(l=>l.PositionId!=id)))
            throw new InvalidDataException("Изменены посторонние строки или финансовые реквизиты КС.");
        var saved=after.Positions.SingleOrDefault(p=>p.Id==id);
        var line=after.Lines.SingleOrDefault(l=>l.PositionId==id);
        if(action==Action.Delete)
        {
            if(saved is not null || line is not null) throw new InvalidDataException("Удаление доппозиции не подтверждено.");
        }
        else if(action==Action.Add)
        {
            if(saved is null || line is null || !saved.Extra || !saved.Root || saved.Unsafe ||
                saved.Name!=name || saved.Unit!=unit || saved.Qty!=qty || saved.Price!=price ||
                saved.Order!=current.Positions.Select(p=>p.Order).DefaultIfEmpty(-1).Max()+1 ||
                line.Qty!=qty || line.Price!=price || line.WorkPrice!=0d || line.Formula.Length!=0)
                throw new InvalidDataException("Новая доппозиция не соответствует подтверждению.");
        }
        else if(saved!= (current.Positions.Single(p=>p.Id==id) with {Name=name,Unit=unit,Price=price}) ||
            line!=(current.Lines.Single(l=>l.PositionId==id) with {Price=price}))
            throw new InvalidDataException("Изменение доппозиции не подтверждено.");
        return new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,
            c.Target.Field switch
            {
                "extra_create"=>SqlWriteValue.From(intent.OperationId.ToString("N")),
                "extra_exists"=>SqlWriteValue.From(false),
                "name"=>SqlWriteValue.From(saved!.Name),
                "unit"=>SqlWriteValue.From(saved!.Unit),
                "price"=>SqlWriteValue.From(c.Target.Entity==SqlWriteEntity.ActLine?line!.Price:saved!.Price),
                "smr_amount"=>SqlWriteValue.From(after.Smr),
                _=>throw new InvalidDataException("Unexpected extra receipt target.")
            })));
    }
}

using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Exact generated-ID route using the same operation-marker recovery contract
// as stage creation. Disabled unless its exact owned fixture kind is registered.
internal sealed class SqlOwnedEmptyAgreementCreate : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_empty_agreement_create";
    internal sealed record Original(Guid Epoch,long ObjectId,string Name,string Form)
    {
        internal bool RequiresProtectedIdentity { get; init; }
    }
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    private readonly Original original;
    private readonly SqlServerAgreements.Values desired;

    internal SqlOwnedEmptyAgreementCreate(string nonce,Original original,SqlServerAgreements.Values desired,
        Guid operation,Guid owner)
    {
        if(!Guid.TryParseExact(nonce,"N",out _) || original.ObjectId<=0 ||
            desired.Id!=0 || desired.ObjectId!=original.ObjectId || desired.Print.ObjectId!=original.ObjectId ||
            desired.Print.SitePart.Length!=0)
            throw new SqlWriteDependencyException("Нужен новый договор выбранного объекта.");
        FixtureNonce=nonce; this.original=original; this.desired=SqlServerAgreements.Validate(desired);
        var target=new SqlWriteTarget(SqlWriteEntity.Object,original.ObjectId,"agreement_create");
        Intent=new(operation,owner,FixtureKind,
            [new(target,SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")))],
            new SqlWriteExpectation[] {new(new(SqlWriteEntity.Object,original.ObjectId,"agreement_original"),SqlWriteValue.From(SqlActSignatureCommand.Digest(original))),
             new(new(SqlWriteEntity.Object,original.ObjectId,"agreement_desired"),SqlWriteValue.From(
                SqlActSignatureCommand.Digest(SqlEmptyObjectAgreementCreate.NativeValues(this.desired).Select(v=>v.Value).ToArray())))}
                .Concat(original.RequiresProtectedIdentity
                    ? [new(new(SqlWriteEntity.Object,original.ObjectId,"agreement_protected_identity"),SqlWriteValue.From(true))]
                    : Array.Empty<SqlWriteExpectation>()),
            protocolEpoch:original.Epoch);
    }

    private void RequireExact(SqlWriteIntent intent)
    {
        if(!StringComparer.Ordinal.Equals(intent.RequestFingerprint,Intent.RequestFingerprint))
            throw new ArgumentException("Expected exact owned agreement creation.",nameof(intent));
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        if (!SqlWriteProtocolAdmission.IsFixture32Kind(FixtureKind))
            throw new SqlWriteDependencyException("Адаптер создания договора не зарегистрирован как owned fixture.");
        return SqlEmptyObjectAgreementCreate.Scope(original.ObjectId);
    }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireExact(intent);

    internal static Task<Original> CaptureAsync(string cs,string nonce,long objectId,CancellationToken token=default)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var c=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            if(c.IsPartial) throw new SqlWriteDependencyException("Нужен полный снимок объекта.");
            return Read(conn,tx,objectId,c.ProtocolEpoch,false,ct);
        },token);

    internal static Original? CaptureForCard(SqlConnection conn,SqlTransaction tx,long objectId,
        SqlWriteFeedCursor cursor,CancellationToken token)
    {
        if(cursor.IsPartial || !SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,token).Contains(FixtureKind))
            return null;
        try { return Read(conn,tx,objectId,cursor.ProtocolEpoch,false,token); }
        catch(SqlWriteDependencyException) { return null; }
    }

    private static Original Read(SqlConnection conn,SqlTransaction tx,long objectId,Guid epoch,bool write,
        CancellationToken token=default)
    {
        var requiresProtectedIdentity=SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token);
        using var cmd=new SqlCommand("SELECT o.name,o.form FROM dbo.objects o "+
            (write?"WITH (UPDLOCK,HOLDLOCK) ":"")+
            "WHERE o.id=@id AND o.archived=0 AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE object_id=@id) "+
            "AND NOT EXISTS(SELECT 1 FROM dbo.agreements WHERE object_id=@id)",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=objectId;
        using var registration=SqlReadCancellation.Register(cmd,token);
        using var r=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!r.Read() || r.IsDBNull(0) || r.IsDBNull(1))
            throw new SqlWriteDependencyException("Объект не пуст или недоступен.");
        var result=new Original(epoch,objectId,r.GetString(0),r.GetString(1))
        {
            RequiresProtectedIdentity=requiresProtectedIdentity
        };
        if(r.Read()) throw new DBConcurrencyException("Неоднозначный объект.");
        return result;
    }

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Legal agreement creation requires proof after the journal.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireExact(intent);
        if(Read(conn,tx,original.ObjectId,original.Epoch,true)!=original)
            throw new SqlWriteDependencyException("Исходный объект изменился.");
        var createdId=SqlEmptyObjectAgreementCreate.Apply(conn,tx,original.ObjectId,desired);
        using(var log=new SqlCommand("""
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,object_id)
            VALUES(SYSDATETIME(),@user,N'agreement',@id,N'create',@marker,@object);
            """,conn,tx))
        {
            log.Parameters.Add("@user",SqlDbType.NVarChar,255).Value=ChangeLog.CurrentUser;
            log.Parameters.Add("@id",SqlDbType.BigInt).Value=createdId;
            log.Parameters.Add("@object",SqlDbType.BigInt).Value=original.ObjectId;
            log.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(intent.OperationId);
            if(log.ExecuteNonQuery()!=1) throw new DBConcurrencyException("Не записано подтверждение нового договора.");
        }
        var change=intent.Changes.Single();
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,SqlWriteValue.From(null),SqlWriteValue.From(intent.OperationId.ToString("N")))])
        {
            GeneratedIdentity=original.RequiresProtectedIdentity
                ? SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[createdId])
                : null
        };
        // The journal can also change the business state. Its receipt is still
        // provisional: a failed terminal check rolls back both rows and evidence.
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(ReadCreatedId(conn,tx,original.ObjectId,intent.OperationId)!=createdId)
            throw new InvalidDataException("Неверный ID нового юридического договора.");
        _=SqlEmptyObjectAgreementCreate.VerifyCreated(conn,tx,original.ObjectId,createdId,desired,requireEmptyObject:true);
        return receipt;
    }

    private static long ReadCreatedId(SqlConnection conn,SqlTransaction tx,long objectId,Guid operation)
    {
        using var cmd=new SqlCommand("""
            SELECT TOP(2) l.entity_id FROM dbo.change_log l
            JOIN dbo.agreements a ON a.id=l.entity_id AND a.object_id=@object
            JOIN dbo.objects o ON o.id=a.object_id AND o.archived=0
            WHERE l.object_id=@object AND l.entity=N'agreement' AND l.action=N'create'
              AND DATALENGTH(l.details)=DATALENGTH(@marker)
              AND l.details COLLATE Latin1_General_100_BIN2=@marker
            """,conn,tx);
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(operation);
        using var r=cmd.ExecuteReader();
        if(!r.Read()) throw new SqlWriteDependencyException("Нет квитанции нового юридического договора.");
        var id=SqlInteger.ReadInt64(r,0);
        if(id<=0 || r.Read() || r.NextResult()) throw new InvalidDataException("Неоднозначная квитанция нового договора.");
        return id;
    }

    internal long VerifyProtectedId(byte[]? payload,byte[]? emitted,long markerId)
    {
        if(payload is null || emitted is not null && !emitted.AsSpan().SequenceEqual(payload))
            throw new InvalidDataException("Нет защищённой квитанции нового договора.");
        var proof=SqlWriteGeneratedIds.Decode(payload,Intent,FixtureNonce,expectedCount:1)[0];
        if(proof!=markerId) throw new InvalidDataException("ID нового договора не совпадает с защищённой квитанцией.");
        return proof;
    }

    private long ReadExactCreatedId(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,
        SqlWriteReceipt receipt)
    {
        if(cursor.IsPartial || cursor.ProtocolEpoch!=original.Epoch)
            throw new SqlWriteDependencyException("Изменилось поколение квитанции договора.");
        var id=ReadCreatedId(conn,tx,original.ObjectId,Intent.OperationId);
        if(original.RequiresProtectedIdentity || receipt.GeneratedIdentity is not null)
            id=VerifyProtectedId(SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),default),receipt.GeneratedIdentity,id);
        // Do not return an ID as a current projection if later writes have
        // superseded the confirmed native values.
        _=SqlEmptyObjectAgreementCreate.VerifyCreated(conn,tx,original.ObjectId,id,desired);
        return id;
    }

    internal Task<long> ReadConfirmedIdAsync(string cs,Guid owner,SqlWriteExecutionResult result)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
            ReadExactCreatedId(conn,tx,SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct),receipt),default);
    }

    internal Task<SqlServerWorkspace.AgreementCardSnapshot> ReadConfirmedCardAsync(string cs,Guid owner,
        SqlWriteExecutionResult result,SqlWriteFeedCursor? displayed)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlServerWorkspace.ReadAgreementCardOwnedSchema32Async(cs,FixtureNonce,checked((int)original.ObjectId),
            displayed:displayed,resolveCreatedId:(conn,tx,cursor)=>ReadExactCreatedId(conn,tx,cursor,receipt));
    }
}

using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// First narrow adapter: one blank root in an existing empty root section of
// an ordinary independent draft. No child insertion, implicit section or Undo.
internal sealed class SqlRootPositionInsertCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_root_position_insert";
    internal sealed record Original(SqlSectionIdentity Identity,long SystemId,string Name,string ContractName,
        SqlWriteValue Smr,SqlWriteValue Transport,SqlWriteValue Pnr);
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;

    private SqlRootPositionInsertCommand(string nonce,Original original,Guid operation,Guid session)
    {
        FixtureNonce=nonce; this.original=original;
        var target=new SqlWriteTarget(SqlWriteEntity.System,original.SystemId,"root_position_creation");
        Intent=new(operation,session,FixtureKind,
            [new(target,SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")))],
            original.Identity.Dependencies().Concat([
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"name"),SqlWriteValue.From(original.ContractName)),
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"smr_amount"),original.Smr),
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"transport_amount"),original.Transport),
                new(new(SqlWriteEntity.Contract,original.Identity.ContractId,"pnr_amount"),original.Pnr),
                new(new(SqlWriteEntity.System,original.SystemId,"contract_id"),SqlWriteValue.From(original.Identity.ContractId)),
                new(new(SqlWriteEntity.System,original.SystemId,"parent_id"),SqlWriteValue.From(null)),
                new(new(SqlWriteEntity.System,original.SystemId,"stage_sys_src"),SqlWriteValue.From(null)),
                new(new(SqlWriteEntity.System,original.SystemId,"name"),SqlWriteValue.From(original.Name))
            ]),protocolEpoch:original.Identity.ProtocolEpoch);
        scope=new(original.Identity.IdentityScopes().Concat([
            new(new(SqlWriteEntity.Contract,original.Identity.ContractId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.System,original.SystemId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared)]));
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contract,long system,
        CancellationToken token=default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>Read(conn,tx,contract,system,expectEmpty:true,token:ct),token);

    internal static SqlRootPositionInsertCommand CreateOwnedSchema32(string nonce,Original original,
        Guid operation,Guid session)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(!Guid.TryParseExact(nonce,"N",out _) || !Admitted(original.Identity) || original.SystemId<=0)
            throw new SqlWriteDependencyException("Exact owned blank root insertion required.");
        return new(nonce,original,operation,session);
    }

    private static bool Admitted(SqlSectionIdentity i) => i.Schema32Fixture && !i.Locked && i.Kind=="kp" &&
        i.StageOf is null && i.AgreementId is null && i.BaseContractId is null && i.Form.Length==0;

    private static Original Read(SqlConnection conn,SqlTransaction tx,long contract,long system,bool expectEmpty,
        CancellationToken token=default)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contract,token);
        using var cmd=new SqlCommand(SqlSectionOrderOriginal.OwnedIdentitySql+"\n"+"""
            SELECT sy.name,c.name,c.smr_amount,c.transport_amount,c.pnr_amount
            FROM dbo.systems sy JOIN dbo.contracts c ON c.id=sy.contract_id
            WHERE sy.id=@system AND sy.contract_id=@id AND sy.parent_id IS NULL AND sy.stage_sys_src IS NULL
              AND NOT EXISTS(SELECT 1 FROM dbo.systems sibling WHERE sibling.contract_id=@id AND sibling.id<>sy.id)
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts child WHERE child.stage_of=@id OR child.base_contract_id=@id)
              AND (@empty=0 OR NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.system_id=@system));
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=system;
        cmd.Parameters.Add("@empty",SqlDbType.Bit).Value=expectEmpty;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var owner=SqlSectionIdentity.ReadOwned(reader,contract,token);
        if(!Admitted(owner) || !reader.NextResult() || !reader.Read() || reader.IsDBNull(0))
            throw new SqlWriteDependencyException("The section is no longer an independent empty root.");
        SqlWriteValue Field(int index)=>SqlWriteValue.From(reader.IsDBNull(index)?null:reader.GetValue(index));
        var image=new Original(owner,system,reader.GetString(0),reader.GetString(1),Field(2),Field(3),Field(4));
        if(reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous root section.");
        return image;
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact root insertion intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(Read(conn,tx,original.Identity.ContractId,original.SystemId,expectEmpty:true)!=original)
            throw new SqlWriteDependencyException("The displayed empty section changed.");
        var item=SqlServerDatabase.ApplyAddPosition(conn,tx,original.Identity.ContractId,
            original.SystemId,null,null,false,intent.OperationId);
        if(item.Error is not null) throw new SqlWriteDependencyException(item.Error);
        if(item.SystemId!=original.SystemId || item.Order!=0 || ReadCreatedId(conn,tx)!=item.PositionId)
            throw new InvalidDataException("Inserted root did not match its own native receipt.");
        var change=intent.Changes.Single();
        return new(intent,[new(change.Target,SqlWriteValue.From(null),SqlWriteValue.From(intent.OperationId.ToString("N")))]);
    }

    internal long ReadCreatedId(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        if(Read(conn,tx,original.Identity.ContractId,original.SystemId,expectEmpty:false,token:token)!=original)
            throw new SqlWriteDependencyException("The root owner changed after insertion.");
        using var cmd=new SqlCommand("""
            SELECT TOP(2) p.id FROM dbo.change_log l
            JOIN dbo.positions p ON p.id=l.entity_id AND p.system_id=@system
            WHERE l.contract_id=@contract AND l.object_id=@object AND l.entity=N'position' AND l.action=N'create'
              AND RIGHT(l.details,LEN(@marker)) COLLATE Latin1_General_100_BIN2=@marker
              AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.catalog_item_id IS NULL
              AND p.[order]=0 AND p.out_of_kp=0 AND p.qty=1 AND p.price=0
              AND DATALENGTH(p.name)=0 AND DATALENGTH(p.num)=0 AND DATALENGTH(p.basis)=0
              AND p.unit COLLATE Latin1_General_100_BIN2=N'шт' AND DATALENGTH(p.unit)=DATALENGTH(N'шт')
              AND DATALENGTH(p.note)=0 AND DATALENGTH(p.formulas)=0 AND DATALENGTH(p.extra_json)=0
              AND p.purchase_price IS NULL AND p.work_price IS NULL AND p.work_sell IS NULL
              AND p.work_cost IS NULL AND p.source_row IS NULL AND p.area_manual IS NULL
              AND DATALENGTH(p.cost_note)=0 AND DATALENGTH(p.cost_color)=0
              AND NOT EXISTS(SELECT 1 FROM dbo.positions q WHERE q.system_id=@system AND q.id<>p.id);
            """,conn,tx);
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=original.SystemId;
        cmd.Parameters.Add("@marker",SqlDbType.NVarChar,64).Value=SqlActLifecycleCommand.CreationMarker(Intent.OperationId);
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read()) throw new SqlWriteDependencyException("Missing exact created root ID.");
        var id=SqlInteger.ReadInt64(reader,0);
        if(id<=0 || reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous root insertion ID.");
        return id;
    }
}


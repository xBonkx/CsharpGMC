using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal enum SqlActChargeField { Pnr, Transport, Smr }

/// <summary>First narrow linked KS-2 charge original. Only one ordinary main
/// document per object and legal agreement, one draft act, no special KS-3
/// metadata, manual allocations or overrides. Never a general KS writer.</summary>
internal sealed class SqlActChargeOriginal
{
    internal sealed record Scope(Guid Epoch,long ObjectId,long ContractId,long AgreementId,string AgreementVersion,
        string DocumentNumber,string Form,string ActNumber,DateTime Date,DateTime From,DateTime To,string SmrMode);
    internal Scope Identity { get; }
    internal long ActId { get; }
    internal SqlActChargeField Field { get; }
    internal SqlWriteValue Value { get; }

    private SqlActChargeOriginal(Scope identity,long actId,SqlActChargeField field,SqlWriteValue value)
    { Identity=identity; ActId=actId; Field=field; Value=value; }

    internal static string Column(SqlActChargeField field)=>field switch
    {
        SqlActChargeField.Pnr=>"pnr_amount",
        SqlActChargeField.Transport=>"transport_amount",
        SqlActChargeField.Smr=>"smr_amount",
        _=>throw new ArgumentOutOfRangeException(nameof(field))
    };

    // Only the sum mode is admitted for a manual SMR write here. Other
    // modes need their own system/position dependency and receipt coverage.
    internal static bool SupportsMode(SqlActChargeField field,string mode) =>
        ActCommandPolicy.CanEditCharge(field.ToString(),mode,manualSections:false) &&
        (field!=SqlActChargeField.Smr || mode=="sum");

    internal static SqlWriteValue Prepare(decimal amount)
    {
        if(!ActCommandPolicy.ValidCharges(null,0m,amount))
            throw new ArgumentOutOfRangeException(nameof(amount),"Недопустимая сумма КС.");
        return SqlWriteValue.From((double)amount);
    }

    internal static Task<SqlActChargeOriginal> CaptureOwnedSchema32Async(string cs,string nonce,long contractId,
        long actId,SqlActChargeField field,CancellationToken token=default)
    {
        _=Column(field);
        if(contractId<=0 || actId<=0) throw new ArgumentOutOfRangeException(nameof(actId));
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>Read(conn,tx,contractId,actId,field,ct),token);
    }

    internal static SqlActChargeOriginal Read(SqlConnection conn,SqlTransaction tx,long contractId,long actId,
        SqlActChargeField field,CancellationToken token=default)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        if(actId<=0) throw new ArgumentOutOfRangeException(nameof(actId));
        using var cmd=new SqlCommand("""
            SELECT pm.epoch,c.object_id,c.agreement_id,CONVERT(varchar(16),g.row_version,2),
                   c.number,c.form,a.number,a.[date],a.period_from,a.period_to,
            """ + " a.[" + Column(field) + "],ISNULL(c.smr_mode,N'') " + """
            FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
            JOIN dbo.objects o ON o.id=c.object_id
            JOIN dbo.agreements g ON g.id=c.agreement_id AND g.object_id=c.object_id
            CROSS JOIN dbo.gmc_write_protocol pm
            WHERE a.id=@act AND c.id=@cid AND pm.id=1 AND pm.protocol_version=2
              AND a.signed=0 AND o.archived=0 AND g.archived=0
              AND c.kind=N'main' AND DATALENGTH(c.number)>0 AND c.form=N''
              AND (c.company_id=g.company_id OR (c.company_id IS NULL AND g.company_id IS NULL))
              AND c.stage_of IS NULL AND c.base_contract_id IS NULL AND c.stage_rest=0 AND DATALENGTH(c.annex_number)=0
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.id<>c.id AND
                  (d.agreement_id=c.agreement_id OR d.stage_of=c.id OR d.base_contract_id=c.id
                   OR (d.object_id=c.object_id AND d.kind IN (N'main',N'dop'))))
              AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                  WHERE ml.document_id=c.id AND ml.agreement_id<>c.agreement_id)
              AND NOT EXISTS(SELECT 1 FROM dbo.acts other WHERE other.contract_id=c.id AND other.id<>a.id)
              AND a.[date] IS NOT NULL AND a.period_from IS NOT NULL AND a.period_to IS NOT NULL
              AND a.period_from<=a.period_to AND a.period_to<=a.[date] AND DATALENGTH(a.number)>0
              AND a.discount_override=0 AND a.manual_total_cents=-1
              AND DATALENGTH(a.section_amounts_json)=0 AND a.gross_adjustment_cents=0 AND a.smr_by_system=0
              AND c.discount_percent=0 AND a.discount_percent=0
              AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key] IN
                 (N'ks3_explicit:v1:'+CONVERT(nvarchar(32),g.id),
                  N'ks3_act_order:v1:'+CONVERT(nvarchar(32),g.id),
                  N'ks3_initial_net:v1:'+CONVERT(nvarchar(32),g.id),
                  N'ks3_optional_deductions:v1:'+CONVERT(nvarchar(32),g.id),
                  N'ks3_opening:'+CONVERT(nvarchar(32),c.object_id)+N':'+LTRIM(RTRIM(c.number)),
                  N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id)))
              AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id
                  WHERE al.act_id=a.id AND (p.out_of_kp<>0 OR p.stage_src IS NOT NULL))
              AND NOT (
            """ + SqlServerActs.InvalidActLinesPredicate + ") AND (" +
            SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ");",conn,tx);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=actId;
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contractId;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        SqlActChargeOriginal result;
        using(var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token))
        {
            if(!reader.Read() || reader.IsDBNull(10))
                throw new SqlWriteDependencyException("Act or legal scope is outside the narrow direct charge candidate.");
            var scope=new Scope(reader.GetGuid(0),SqlInteger.ReadInt64(reader,1),contractId,
                SqlInteger.ReadInt64(reader,2),reader.GetString(3),reader.GetString(4),reader.GetString(5),reader.GetString(6),
                reader.GetDateTime(7),reader.GetDateTime(8),reader.GetDateTime(9),reader.GetString(11));
            var amount=reader.GetDouble(10);
            if(!SupportsMode(field,scope.SmrMode) || !double.IsFinite(amount) || amount<0 || amount>1_000_000_000_000d ||
                reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Exact reversible native charge unavailable.");
            result=new(scope,actId,field,SqlWriteValue.From(amount));
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        var s=Identity;
        yield return new(new(SqlWriteEntity.Object,s.ObjectId,"archived"),SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.Agreement,s.AgreementId,"object_id"),SqlWriteValue.From(s.ObjectId));
        yield return new(new(SqlWriteEntity.Agreement,s.AgreementId,"archived"),SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.Agreement,s.AgreementId,"row_version"),SqlWriteValue.From(s.AgreementVersion));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"agreement_id"),SqlWriteValue.From(s.AgreementId));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"object_id"),SqlWriteValue.From(s.ObjectId));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"kind"),SqlWriteValue.From("main"));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"form"),SqlWriteValue.From(s.Form));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"number"),SqlWriteValue.From(s.DocumentNumber));
        yield return new(new(SqlWriteEntity.Contract,s.ContractId,"smr_mode"),SqlWriteValue.From(s.SmrMode));
        yield return new(new(SqlWriteEntity.Act,ActId,"contract_id"),SqlWriteValue.From(s.ContractId));
        yield return new(new(SqlWriteEntity.Act,ActId,"signed"),SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.Act,ActId,"number"),SqlWriteValue.From(s.ActNumber));
        yield return new(new(SqlWriteEntity.Act,ActId,"date"),SqlWriteValue.From(s.Date));
        yield return new(new(SqlWriteEntity.Act,ActId,"period_from"),SqlWriteValue.From(s.From));
        yield return new(new(SqlWriteEntity.Act,ActId,"period_to"),SqlWriteValue.From(s.To));
        yield return new(new(SqlWriteEntity.Act,ActId,"manual_total_cents"),SqlWriteValue.From(-1L));
        yield return new(new(SqlWriteEntity.Act,ActId,"discount_override"),SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.Act,ActId,"section_amounts_json"),SqlWriteValue.From(""));
    }

    internal SqlActChargeOriginal Advance(SqlWriteValue value)=>new(Identity,ActId,Field,value);
}

internal sealed class SqlActChargeCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_act_charge";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    private readonly SqlActChargeOriginal original;
    private readonly SqlWriteScopePlan scope;

    private SqlActChargeCommand(string nonce,SqlActChargeOriginal original,SqlWriteIntent intent)
    {
        FixtureNonce=nonce; this.original=original; Intent=intent;
        var s=original.Identity;
        // Future agreement/KS lifecycle and membership writers must take
        // these same scopes exclusively; direct charge fields are independent.
        scope=new(new SqlWriteScopeRequest[]
        {
            new(new(SqlWriteEntity.Object,s.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object,s.ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,s.AgreementId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,s.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,s.ContractId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,s.ContractId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Act,original.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Act,original.ActId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Act,original.ActId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Act,original.ActId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared)
        }.Concat(intent.Expectations.Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
    }

    internal static SqlActChargeCommand CreateOwnedSchema32(string nonce,SqlActChargeOriginal original,
        Guid operation,Guid session,decimal amount)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(!Guid.TryParseExact(nonce,"N",out _)) throw new InvalidOperationException("Exact owned fixture nonce required.");
        return new(nonce,original,new(operation,session,FixtureKind,
            [new(new(SqlWriteEntity.Act,original.ActId,SqlActChargeOriginal.Column(original.Field)),original.Value,SqlActChargeOriginal.Prepare(amount))],
            original.Dependencies(),protocolEpoch:original.Identity.Epoch));
    }

    internal SqlActChargeCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return new(FixtureNonce,original.Advance(receipt.Changes.Single().After),
            SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact act charge intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current=SqlActChargeOriginal.Read(conn,tx,original.Identity.ContractId,original.ActId,original.Field);
        if(current.Identity!=original.Identity) throw new SqlWriteDependencyException("Act or legal identity changed.");
        var change=intent.Changes.Single();
        if(!change.Expected.Equals(current.Value))
            throw new SqlWriteConflictException(new(change.Target,change.Expected,current.Value,change.Desired,Isolated:false));
        if(change.Expected.Equals(change.Desired)) return new(intent,[new(change.Target,current.Value,current.Value)]);
        var column=SqlActChargeOriginal.Column(original.Field);
        using var cmd=new SqlCommand("SET NOCOUNT ON; DECLARE @actual TABLE(before_amount float,after_amount float); " +
            "UPDATE dbo.acts SET ["+column+"]=@next OUTPUT deleted.["+column+"],inserted.["+column+"] INTO @actual " +
            "WHERE id=@act AND contract_id=@contract AND signed=0 AND CONVERT(binary(8),["+column+"])=CONVERT(binary(8),@old); " + """
            IF @@ROWCOUNT<>1 THROW 51007,'Act charge CAS incomplete',1;
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                VALUES(@time,@user,N'act',@act,N'edit',@details,@contract,@object);
            IF @@ROWCOUNT<>1 THROW 51007,'Act charge audit incomplete',1;
            SELECT before_amount,after_amount FROM @actual;
            """,conn,tx);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=original.ActId;
        cmd.Parameters.Add("@contract",SqlDbType.BigInt).Value=original.Identity.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.Identity.ObjectId;
        cmd.Parameters.Add("@old",SqlDbType.Float).Value=change.Expected.Value!;
        cmd.Parameters.Add("@next",SqlDbType.Float).Value=change.Desired.Value!;
        cmd.Parameters.Add("@time",SqlDbType.DateTime2).Value=DateTime.Now;
        cmd.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=Environment.UserName;
        cmd.Parameters.Add("@details",SqlDbType.NVarChar,-1).Value=$"{column}: {change.Expected.Value} → {change.Desired.Value}; op={intent.OperationId:N}";
        using var reader=cmd.ExecuteReader();
        if(!reader.Read()) throw new InvalidDataException("Missing act charge receipt.");
        var actual=new SqlWriteAppliedChange(change.Target,SqlWriteValue.From(reader.GetDouble(0)),SqlWriteValue.From(reader.GetDouble(1)));
        if(reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous act charge receipt.");
        return new(intent,[actual]);
    }
}

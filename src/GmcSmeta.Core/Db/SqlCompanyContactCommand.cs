using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Directory-only contacts: the company master identity is physical and
// separate from Agreement IDs. Phone/email are not financial/legal fields;
// this command cannot modify any referencing document, VAT or signatory.
internal sealed class SqlCompanyContactCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_company_contact";
    internal sealed record NativeForm(string? Address,string? InnKpp,SqlWriteValue Vat,string? LegalFull,
        string? SignerPost,string? SignerName,SqlWriteValue Order,string? LogoDigest);
    internal sealed record NativeRow(long Id,string Name,string? Phone,string? Email,string OwnerDigest)
    {
        internal NativeForm? Form { get; init; }
        internal string? Value(string field)=>field switch { "phone"=>Phone,"email"=>Email,_=>throw new ArgumentException("Unknown contact.") };
        internal NativeRow Set(string field,string? value)=>field switch {
            "phone"=>this with { Phone=value }, "email"=>this with { Email=value },_=>throw new ArgumentException("Unknown contact.") };
    }
    internal sealed record Basis(string Nonce,SqlWriteFeedCursor Cursor,NativeRow Item);
    internal Basis Original { get; }
    internal string FixtureNonce=>Original.Nonce;
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;

    internal static string? LogoDigest(byte[]? logo)=>logo is null?null:Convert.ToHexString(SHA256.HashData(logo));
    internal static NativeRow WithForm(long id,string name,string? phone,string? email,NativeForm form)
    {
        // Preserve the original scalar order and exact native widths in the
        // existing owner digest, excluding only the two independent contacts.
        var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            foreach(var value in new object?[]{id,name,form.Address,form.InnKpp,form.Vat.Value,form.LegalFull,
                form.SignerPost,form.SignerName,form.Order.Value,form.LogoDigest})
                SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(value));
        });
        return new(id,name,phone,email,digest) { Form=form };
    }
    internal static string FullDigest(NativeRow row)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        foreach(var value in new[]{row.OwnerDigest,row.Phone,row.Email})
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(value));
    });

    internal static NativeRow? CaptureNative(IDataRecord r,byte[]? logo)
    {
        try
        {
            string? Text(int i)=>r.IsDBNull(i)?null:r.GetString(i);
            var id=SqlInteger.ReadInt64(r,0);
            var name=Text(1);
            var phone=Text(4);
            var email=Text(5);
            if(id<=0 || string.IsNullOrWhiteSpace(name) || name.Length>255 || phone?.Length>255 || email?.Length>255)
                return null;
            // The same native form image serves contact CAS, unused
            // organization edit/deletion and authoritative readback.
            var form=new NativeForm(Text(2),Text(3),SqlWriteValue.From(r.IsDBNull(6)?null:r.GetValue(6)),
                Text(7),Text(8),Text(9),SqlWriteValue.From(r.IsDBNull(10)?null:r.GetValue(10)),LogoDigest(logo));
            return WithForm(id,name,phone,email,form);
        }
        catch(Exception ex) when(ex is ArgumentException or InvalidCastException or OverflowException) { return null; }
    }

    // Only the reviewed native contact columns, VAT and the physical company
    // key. Other exact row fields are decoded by the existing snapshot reader.
    internal const string ReviewedShapeSql="""
        SELECT CASE WHEN NOT EXISTS(SELECT 1 FROM (VALUES
            (N'id',N'bigint',8),(N'phone',N'nvarchar',510),(N'email',N'nvarchar',510),(N'vat_rate',N'float',8)
        ) wanted(col,typ,len) WHERE NOT EXISTS(
            SELECT 1 FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id
            WHERE t.object_id=OBJECT_ID(N'dbo.companies',N'U') AND t.is_memory_optimized=0
              AND c.name=wanted.col AND c.system_type_id=TYPE_ID(wanted.typ) AND c.user_type_id=c.system_type_id AND c.is_computed=0
              AND (c.max_length=wanted.len OR wanted.col IN(N'phone',N'email') AND (c.max_length=-1 OR c.max_length>=wanted.len))
              AND (wanted.typ<>N'float' OR c.precision=53)
        )) AND EXISTS(SELECT 1 FROM sys.indexes i
            JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1 AND k.is_included_column=0
            JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
            WHERE i.object_id=OBJECT_ID(N'dbo.companies',N'U') AND i.type IN(1,2) AND i.is_unique=1 AND i.ignore_dup_key=0
              AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND i.allow_row_locks=1
              AND c.name=N'id' AND c.is_nullable=0
              AND NOT EXISTS(SELECT 1 FROM sys.index_columns other WHERE other.object_id=i.object_id AND other.index_id=i.index_id AND other.key_ordinal>1)
        ) THEN 1 ELSE 0 END;
        """;
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)
    {
        using var cmd=new SqlCommand(ReviewedShapeSql,conn,tx);
        return Equals(cmd.ExecuteScalar(),1);
    }

    private SqlCompanyContactCommand(Basis basis,SqlWriteIntent intent)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(basis.Nonce) || basis.Cursor.IsPartial ||
            basis.Item.Id<=0 || basis.Item.OwnerDigest.Length!=64 || intent.Kind!=FixtureKind ||
            intent.ProtocolEpoch!=basis.Cursor.ProtocolEpoch || intent.Changes.Count is <1 or >2 ||
            intent.Changes.Any(c=>c.Target.Entity!=SqlWriteEntity.Company || c.Target.Id!=basis.Item.Id ||
                c.Target.Field is not ("phone" or "email") || c.Desired.Value is not (null or string) ||
                ((string?)c.Desired.Value)?.Length>255 || !c.Expected.MatchesNative(basis.Item.Value(c.Target.Field)) ||
                c.Expected.Equals(c.Desired)) ||
            !intent.Expectations.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Company,basis.Item.Id,"owner_digest"),SqlWriteValue.From(basis.Item.OwnerDigest))))
            throw new SqlWriteDependencyException("Недоступны точные исходные контакты организации.");
        Original=basis;
        Intent=intent;
    }

    internal static SqlCompanyContactCommand? FromEditor(Basis basis,string phone,string email,Guid operation,Guid session)
    {
        var changes=new List<SqlWriteChange>(2);
        foreach(var (field,value) in new[]{("phone",phone),("email",email)})
        {
            var old=basis.Item.Value(field);
            if(value==(old??"")) continue; // An untouched NULL remains NULL.
            changes.Add(new(new(SqlWriteEntity.Company,basis.Item.Id,field),SqlWriteValue.From(old),SqlWriteValue.From(value)));
        }
        if(changes.Count==0) return null;
        return new(basis,new(operation,session,FixtureKind,changes,
            [new(new(SqlWriteEntity.Company,basis.Item.Id,"owner_digest"),SqlWriteValue.From(basis.Item.OwnerDigest))],
            atomicGroupId:operation,protocolEpoch:basis.Cursor.ProtocolEpoch));
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(!ReferenceEquals(intent,Intent)) throw new InvalidOperationException("Требуется исходная команда контактов.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new([new(new(SqlWriteEntity.Company,Original.Item.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            .. intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))]);
    }

    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(!ReviewedShape(conn,tx)) throw new SqlWriteDependencyException("Не подтверждена структура контактов организации.");
    }

    internal static NativeRow? ReadNativeLocked(SqlConnection conn,SqlTransaction tx,long id)
    {
        using var cmd=new SqlCommand("SELECT "+SqlServerWorkspaceNavigation.CompanyNativeColumns+
            ",c.logo FROM dbo.companies c WITH(UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE c.id=@id;",conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
        using var r=cmd.ExecuteReader();
        if(!r.Read()) return null;
        var row=CaptureNative(r,r.IsDBNull(11)?null:(byte[])r.GetValue(11));
        return r.Read() || r.NextResult()?null:row;
    }

    internal void RequireCurrent(NativeRow? current)
    {
        if(current is null || current.Id!=Original.Item.Id || current.OwnerDigest!=Original.Item.OwnerDigest ||
            Intent.Changes.Any(c=>!c.Expected.MatchesNative(current.Value(c.Target.Field))))
            throw new SqlWriteDependencyException("Контакт или реквизиты организации изменились. Обновите список.");
    }

    internal NativeRow ExpectedResult(NativeRow current)
    {
        RequireCurrent(current);
        foreach(var c in Intent.Changes) current=current.Set(c.Target.Field,(string?)c.Desired.Value);
        return current;
    }

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
        throw new InvalidOperationException("Контакты требуют терминальной проверки после журнала.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var current=ReadNativeLocked(conn,tx,Original.Item.Id);
        RequireCurrent(current);
        var expected=ExpectedResult(current!);
        SqlServerWorkspaceReferenceWrites.ApplyCompanyContacts(conn,tx,current!.Id,current.Name,intent.Changes);
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        if(ReadNativeLocked(conn,tx,current.Id)!=expected)
            throw new SqlWriteDependencyException("SQL не подтвердил точные контакты и сохранение остальных реквизитов.");
        return receipt;
    }

    internal bool Matches(Basis current)=>current.Nonce==FixtureNonce &&
        current.Cursor.IsCompletedContinuationOf(Original.Cursor) && current.Item.Id==Original.Item.Id &&
        current.Item.OwnerDigest==Original.Item.OwnerDigest &&
        Intent.Changes.All(c=>c.Desired.MatchesNative(current.Item.Value(c.Target.Field)));

    internal SqlCompanyContactCommand Inverse(Guid session,SqlWriteExecutionResult result,Basis current)
    {
        if(!Matches(current)) throw new SqlWriteDependencyException("Контакт организации изменился после записи.");
        var inverse=SqlWriteUndoStep.FromConfirmed(session,Intent,result).CreateInverse(Guid.NewGuid(),Kind);
        return new(current,inverse);
    }
}

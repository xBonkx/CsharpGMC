using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Financial adjustments use the existing discount and allocation
/// policies and DML. All originals are SQL-native; the preview and limits
/// are rechecked under the same scoped transaction before any update.</summary>
internal sealed class SqlActAdjustmentCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_act_adjustment";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    internal sealed record Native(bool Override,long Cents,double Percent,double ContractRate,
        double Smr,double Transport,bool BySystem,string Json);
    internal sealed record Original(SqlActChargeOriginal.Scope Identity,long ActId,Native Values,string Projection);
    internal sealed record SectionOriginal(Original Basis,SqlServerActs.Schema31Sections Sections,string Digest);
    private readonly Original original;
    private readonly SectionOriginal? sections;
    private readonly DiscountPolicy.ActDiscount? discount;
    private readonly KsSectionEditPolicy.Validated? allocation;
    private readonly SqlWriteScopePlan scope;

    private SqlActAdjustmentCommand(string nonce,Original original,DiscountPolicy.ActDiscount? discount,
        SectionOriginal? sections,KsSectionEditPolicy.Validated? allocation,Guid operation,Guid session)
    {
        if(!Guid.TryParseExact(nonce,"N",out _) || original.Identity.Signed ||
            (discount is null)==(allocation is null)) throw new ArgumentException("Exact adjustment required.");
        FixtureNonce=nonce; this.original=original; this.discount=discount; this.sections=sections; this.allocation=allocation;
        var h=original.Identity; var n=original.Values;
        var desired=discount is not null ? n with { Override=discount.Override,Cents=discount.ManualTotalCents,Percent=(double)discount.Percent } :
            n with { Smr=h.SmrMode=="pos"?n.Smr:(double)allocation!.Smr,
                Transport=(double)allocation!.Transport,BySystem=h.SmrMode=="pos"?n.BySystem:true,Json=allocation.Json };
        Intent=new(operation,session,FixtureKind,Changes(original.ActId,n,desired,discount is not null),
            new SqlWriteExpectation[]
            {
                new(new(SqlWriteEntity.Act,original.ActId,"adjustment_snapshot"),SqlWriteValue.From(
                    SqlActSignatureCommand.Digest(original))),
                new(new(SqlWriteEntity.Contract,h.ContractId,"discount_percent"),SqlWriteValue.From(n.ContractRate))
            }.Concat(sections is null?Array.Empty<SqlWriteExpectation>():new[]{new SqlWriteExpectation(
                new(SqlWriteEntity.Act,original.ActId,"section_limits"),SqlWriteValue.From(sections.Digest))}),
            protocolEpoch:h.Epoch);
        scope=new(SqlActChargeCommand.SharedScopeRequests(h,original.ActId)
            .Append(new(new(SqlWriteEntity.Contract,h.ContractId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive))
            .Append(new(new(SqlWriteEntity.Act,original.ActId,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive)));
    }

    private static SqlWriteChange[] Changes(long act,Native before,Native after,bool rate)
    {
        SqlWriteChange C(string field,object a,object b)=>new(new(SqlWriteEntity.Act,act,field),SqlWriteValue.From(a),SqlWriteValue.From(b));
        return rate?[C("discount_override",before.Override,after.Override),C("manual_total_cents",before.Cents,after.Cents),
            C("discount_percent",before.Percent,after.Percent)]:
            [C("smr_amount",before.Smr,after.Smr),C("transport_amount",before.Transport,after.Transport),
             C("smr_by_system",before.BySystem,after.BySystem),C("section_amounts_json",before.Json,after.Json)];
    }

    private static Native ReadNative(SqlConnection conn,SqlTransaction tx,long contract,long act,CancellationToken token=default)
    {
        using var cmd=new SqlCommand("SELECT a.discount_override,a.manual_total_cents,a.discount_percent,c.discount_percent,"+
            "a.smr_amount,a.transport_amount,a.smr_by_system,a.section_amounts_json FROM dbo.acts a JOIN dbo.contracts c "+
            "ON c.id=a.contract_id WHERE a.id=@act AND c.id=@cid AND a.signed=0",conn,tx);
        cmd.Parameters.Add("@act",SqlDbType.BigInt).Value=act;
        cmd.Parameters.Add("@cid",SqlDbType.BigInt).Value=contract;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        if(!reader.Read() || Enumerable.Range(0,8).Any(reader.IsDBNull))
            throw new SqlWriteDependencyException("Нет точных финансовых реквизитов КС.");
        var n=new Native(reader.GetBoolean(0),SqlInteger.ReadInt64(reader,1),reader.GetDouble(2),reader.GetDouble(3),
            reader.GetDouble(4),reader.GetDouble(5),reader.GetBoolean(6),reader.GetString(7));
        if(reader.Read() || reader.NextResult() || !double.IsFinite(n.Percent) || n.Percent is <0 or >100 ||
            !double.IsFinite(n.ContractRate) || n.ContractRate is <0 or >100 ||
            !double.IsFinite(n.Smr) || n.Smr is <0 or >1e12 || !double.IsFinite(n.Transport) || n.Transport is <0 or >1e12 ||
            n.Cents < -1 || n.Cents>100000000000000L)
            throw new SqlWriteDependencyException("Некорректные финансовые реквизиты КС.");
        return n;
    }

    internal static Original FromProjection(SqlConnection conn,SqlTransaction tx,long contract,long act,
        SqlServerActs.ActInfo info,SqlServerActs.ActDetails details,SqlServerActs.ActSheetData sheet,CancellationToken token=default)
    {
        if(info.Id!=act || info.ContractId!=contract || details.Id!=act || details.ContractId!=contract ||
            details.Signed || details.ContractLocked || !details.SupportsAdjustment)
            throw new SqlWriteDependencyException("Корректировка КС недоступна.");
        var header=SqlActChargeOriginal.Read(conn,tx,contract,act,SqlActChargeField.Pnr,token,
            requireUnstaged:true,adjustmentOnly:true);
        return new(header.Identity,act,ReadNative(conn,tx,contract,act,token),
            SqlActSignatureCommand.ProjectionDigest(info,details,sheet));
    }

    private static Original Read(SqlConnection conn,SqlTransaction tx,long contract,long act,CancellationToken token=default)
    {
        var details=SqlServerActs.ReadDetails(conn,act,token,tx,32);
        var info=SqlServerActs.ActsOfVersion(conn,contract,tx,32,token).SingleOrDefault(a=>a.Id==act)
            ?? throw new SqlWriteDependencyException("Акт не найден.");
        return FromProjection(conn,tx,contract,act,info,details,
            SqlServerActs.ActSheet(conn,act,contract,token,transaction:tx),token);
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs,string nonce,long contract,long act)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>Read(conn,tx,contract,act,ct),default);

    internal static Task<SectionOriginal> CaptureSectionsAsync(string cs,string nonce,long contract,long act,
        SqlWriteFeedCursor? displayed=null)=>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            var basis=Read(conn,tx,contract,act,ct);
            var snapshot=SqlServerActs.ReadSchema31Sections(conn,tx,act,"",scoped:true);
            if(snapshot.ContractId!=contract || snapshot.Signed || snapshot.Locked || !snapshot.Supported)
                throw new SqlWriteDependencyException("Разбивка КС недоступна.");
            return new SectionOriginal(basis,snapshot,SqlActSignatureCommand.Digest(snapshot));
        },default);

    internal static SqlActAdjustmentCommand Discount(string nonce,Original original,string mode,decimal? value,Guid operation,Guid session)=>
        new(nonce,original,DiscountPolicy.Normalize(mode,value,Rate(original.Values.ContractRate)),null,null,operation,session);
    internal static SqlActAdjustmentCommand Sections(string nonce,SectionOriginal original,KsActAllocation.SectionAmounts amounts,
        Guid operation,Guid session)=>
        new(nonce,original.Basis,null,original,SqlServerActs.ValidateSections(original.Sections,amounts),operation,session);

    private static decimal Rate(double value)=>decimal.Parse(value.ToString("R",System.Globalization.CultureInfo.InvariantCulture),
        System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture);
    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact adjustment intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent){RequireIntent(intent);return scope;}
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var h=original.Identity; var act=original.ActId;
        var current=Read(conn,tx,h.ContractId,act);
        if(current!=original) throw new SqlWriteDependencyException("Суммы или реквизиты КС изменились после проверки.");
        var n=current.Values;
        if(discount is not null)
        {
            if(!SqlServerActs.ApplyDiscount(conn,tx,act,h.ContractId,new(n.Override,n.Cents,Rate(n.Percent)),discount))
                throw new SqlWriteDependencyException("Корректировка не подтверждена.");
        }
        else
        {
            var snapshot=SqlServerActs.ReadSchema31Sections(conn,tx,act,"",scoped:true);
            if(snapshot.ContractId!=h.ContractId || !snapshot.Supported || snapshot.Locked || snapshot.Signed ||
                SqlActSignatureCommand.Digest(snapshot)!=sections!.Digest)
                throw new SqlWriteDependencyException("Остатки или разбивка КС изменились.");
            var validated=SqlServerActs.ValidateSections(snapshot,allocation!.Amounts);
            if(validated.Json!=allocation.Json || !SqlServerActs.ApplySections(conn,tx,snapshot,validated))
                throw new SqlWriteDependencyException("Разбивка не подтверждена.");
        }
        var actual=ReadNative(conn,tx,h.ContractId,act);
        var unchanged=discount is not null ?
            actual with { Override=n.Override,Cents=n.Cents,Percent=n.Percent } :
            actual with { Smr=n.Smr,Transport=n.Transport,BySystem=n.BySystem,Json=n.Json };
        if(unchanged!=n)
            throw new InvalidDataException("Изменены посторонние финансовые поля КС.");
        return new(intent,Changes(act,n,actual,discount is not null)
            .Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
    }
}

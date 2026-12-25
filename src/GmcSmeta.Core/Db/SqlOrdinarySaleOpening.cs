using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// A narrow native read-side seal for the FIRST display. No writer admission,
// no canonical contract amount, no pending/inverse projection acquires it.
// The result is a single header on the same SQL batch/Snapshot as the rows.
internal sealed class SqlOrdinarySaleOpening
{
    private readonly SqlTransaction transaction;
    private readonly SqlWriteFeedCursor cursor;
    private readonly int contract;
    private readonly string nonce;
    private readonly bool diagnostic;
    private Header? header;
    private sealed record Header(long ObjectId,string Form,TagRules.RoundRowsDecision Rule,TagRules.FormEvidence TagEvidence);
    private SqlOrdinarySaleOpening(SqlTransaction tx,int contract,SqlWriteFeedCursor cursor,string nonce,bool diagnostic) =>
        (transaction,this.contract,this.cursor,this.nonce,this.diagnostic)=(tx,contract,cursor,nonce,diagnostic);

    // Negative-only shell hint: skip the extra packed header for owners which
    // cannot use the ordinary policy. Every positive still needs the exact
    // native header in THIS Snapshot; never use cached tag or financial terms.
    internal static bool MayProbe(DocRow? document,int contract,bool moneyFromStages=false) =>
        !moneyFromStages && document is {Kind:"kp",Locked:false,IsKpArchived:false,IsStage:false,StageRest:false,
            CompanyId:null,BaseContractId:null,ObjectId:>0} && document.Id==contract && contract>0 &&
        (document.LegalIdentity is null || document.LegalIdentity is {AgreementId:null,CompanyId:null,AnnexNumber:""});

    internal static SqlOrdinarySaleOpening? Begin(SqlTransaction? tx,int contract,string nonce,SqlWriteFeedCursor cursor,
        bool ordinaryHint=false)
    {
        var diagnostic=Environment.GetEnvironmentVariable("GMC_S01_DIAGNOSTIC_CASE_ID")=="ordinary_sale_opening";
        return (ordinaryHint || diagnostic) &&
            tx?.Connection is not null && tx.IsolationLevel==IsolationLevel.Snapshot && contract>0 &&
            !cursor.IsPartial && cursor.ProtocolEpoch!=Guid.Empty && SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)
                ? new(tx,contract,cursor,nonce,diagnostic) : null;
    }

    // An absent property in the unique, exact native KP tag is different
    // from an absent tag (or NULL/empty rules). The wider historical cases
    // remain diagnostic only. The canonical contract rule is unchanged.
    internal static bool RuleAllowed(string form,TagRules.RoundRowsDecision rule,bool diagnostic,TagRules.FormEvidence? tagEvidence=null) =>
        !rule.Effective && (form=="kp" && (rule.Rule==TagRules.RoundRowsRule.Disabled ||
                rule.Rule==TagRules.RoundRowsRule.Absent && tagEvidence is {Present:true,Raw:{Length:>0}}) ||
            diagnostic && form is ("" or "kp") && rule.Rule is (TagRules.RoundRowsRule.Disabled or TagRules.RoundRowsRule.Absent));

    // Existing ordinary graph authority was late because it necessarily read
    // all graph results. This opening admits only a completely flat literal
    // owner: the below absence witnesses have no SQL-per-position reads, no
    // graph copies or writer lock changes. The raw qty/price values come ONLY
    // from the existing three row decoders, not this compact result.
    private const string HeaderSql="""
        SELECT pm.epoch,c.id,c.object_id,c.form,t.[key],
            CASE WHEN DATALENGTH(t.rules)<=32000 THEN t.rules END,
            CASE WHEN DATALENGTH(t.rules)>32000 THEN 1 ELSE 0 END
        FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
        CROSS JOIN dbo.gmc_write_protocol pm
        LEFT JOIN dbo.tags t ON DATALENGTH(c.form)>0 AND DATALENGTH(t.[key])=DATALENGTH(c.form)
            AND t.[key] COLLATE Latin1_General_100_BIN2=c.form COLLATE Latin1_General_100_BIN2
        WHERE c.id=@ordinary_owner AND pm.id=1 AND pm.protocol_version=2
            AND c.kind=N'kp' AND DATALENGTH(c.kind)=DATALENGTH(N'kp') AND c.kind COLLATE Latin1_General_100_BIN2=N'kp'
            AND c.locked=0 AND o.archived=0 AND c.company_id IS NULL AND c.agreement_id IS NULL
            AND c.base_contract_id IS NULL AND c.stage_of IS NULL AND c.stage_rest=0 AND c.stage_sum IS NULL
            AND (c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0)
            AND c.smr_mode COLLATE Latin1_General_100_BIN2=N'sum' AND DATALENGTH(c.smr_mode)=DATALENGTH(N'sum')
            AND c.vat_rate=0 AND c.discount_percent=0
            AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND m.[value] IS NOT NULL)
            AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links l WHERE l.document_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                JOIN dbo.act_lines al ON al.position_id=p.id WHERE s.contract_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.systems s WHERE s.contract_id=c.id AND s.stage_sys_src IS NOT NULL)
            AND NOT EXISTS(SELECT 1 FROM dbo.systems s JOIN dbo.systems foreign_s ON foreign_s.stage_sys_src=s.id WHERE s.contract_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.systems s JOIN dbo.systems foreign_s ON foreign_s.parent_id=s.id
                WHERE s.contract_id=c.id AND foreign_s.contract_id<>c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id WHERE s.contract_id=c.id AND
                (p.parent_id IS NOT NULL OR p.stage_src IS NOT NULL OR p.out_of_kp IS NULL OR p.out_of_kp<>0 OR p.area_manual IS NOT NULL
                OR NOT (p.extra_json IS NULL OR DATALENGTH(p.extra_json)=0 OR
                    (DATALENGTH(p.extra_json)=DATALENGTH(N'{}') AND p.extra_json COLLATE Latin1_General_100_BIN2=N'{}'))
                OR NOT (p.formulas IS NULL OR DATALENGTH(p.formulas)=0 OR
                    (DATALENGTH(p.formulas)=DATALENGTH(N'{}') AND p.formulas COLLATE Latin1_General_100_BIN2=N'{}'))))
            AND NOT EXISTS(SELECT 1 FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                JOIN dbo.positions refp ON refp.stage_src=p.id WHERE s.contract_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                JOIN dbo.positions refp ON refp.parent_id=p.id WHERE s.contract_id=c.id)
            AND NOT EXISTS(SELECT 1 FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id
                JOIN dbo.procurement pr ON pr.position_id=p.id WHERE s.contract_id=c.id);
        """;
    internal string Prefix(string ownerParameter) => ownerParameter is "@id" or "@owner"
        ? HeaderSql.TrimEnd().TrimEnd(';').Replace("@ordinary_owner",ownerParameter,StringComparison.Ordinal)+
            " AND "+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+";\n" : throw new ArgumentException("Exact owned parameter required.");

    internal static TagRules.RoundRowsDecision? ReadRule(string form,string? key,string? json,bool oversized)
    {
        if(oversized || key is null && json is not null || key is not null &&
            (form.Length==0 || !string.Equals(form,key,StringComparison.Ordinal))) return null;
        var enabled=new HashSet<string>(StringComparer.Ordinal);
        var decision=TagRules.ParseRoundRows(json,enabled);
        return decision.Rule==TagRules.RoundRowsRule.Malformed || enabled.Contains("vat_top") ? null : decision;
    }

    internal void ReadHeader(DbDataReader reader,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(reader.Read())
        {
            string? Text(int i)=>reader.IsDBNull(i)?null:reader.GetString(i);
            if(reader.FieldCount==7 && reader.GetGuid(0)==cursor.ProtocolEpoch && SqlInteger.ReadInt64(reader,1)==contract &&
                SqlInteger.ReadInt64(reader,2) is var owner && owner>0)
            {
                var form=Text(3)??"";var key=Text(4);var rules=Text(5);
                if(ReadRule(form,key,rules,SqlFlag.Read(reader,6)) is {} rule)
                    header=new(owner,form,rule,new(key is not null,rules));
            }
            if(reader.Read())header=null;
        }
        if(!reader.NextResult())throw new InvalidDataException("Неполный пакет подтверждения исходной суммы строки.");
        token.ThrowIfCancellationRequested();
    }

    private bool Ready(SqlTransaction tx,int owner,string form,TagRules.RoundRowsDecision? rule) =>
        ReferenceEquals(transaction,tx) && tx.Connection is not null && owner==contract &&
        header is {} h && h.Form==form && rule==h.Rule && RuleAllowed(h.Form,h.Rule,diagnostic,h.TagEvidence);

    internal void Bind(SqlTransaction tx,EstimateDocument data,DocRow? metadata,CancellationToken token)
    { if(metadata is not {Kind:"kp",Locked:false,IsKpArchived:false,IsStage:false,StageRest:false,CompanyId:null,BaseContractId:null} ||
            metadata.Id!=contract || metadata.ObjectId!=header?.ObjectId || data.Locked || data.MoneyFromStages || data.VatTop ||
            !Ready(tx,data.ContractId,data.Form,data.RowRounding) ||
            !diagnostic && header!.Rule.Rule==TagRules.RoundRowsRule.Absent && data.FormRuleEvidence!=header.TagEvidence)return;
        BindRows(data,data.PositionsInOrder,row=>(row.SystemId,row.Id,row.Qty,row.Price,
            row.IsSub || row.IsAreaSummary || row.AreaManual is not null || row.OutOfKp || EstimateStatistics.IsWorkName(row.Name)?null:row.NativeSaleValues),token); }
    internal void Bind(SqlTransaction tx,int owner,CostMaterialsData data,CancellationToken token)
    { if(data.Locked || data.NativeRowRounding is not {} rounding || !Ready(tx,owner,rounding.Form,rounding.Decision))return;
        BindRows(data,data.Positions,row=>(row.SystemId,row.Id,row.Qty,row.Price,
            row.ParentId is not null || row.Work || row.IsAreaSummary || row.NativeProcurementId is not null?null:row.NativeSaleValues),token); }
    internal void Bind(SqlTransaction tx,int owner,CostSummaryData data,CancellationToken token)
    { if(data.Origin?.ContractId!=owner || data.DocumentTotals is not {Kind:"kp"} terms || terms.Id!=owner ||
            !Ready(tx,owner,terms.Form,data.RowRounding))return;
        BindRows(data,data.Rows,row=>(row.SystemId,row.Id,row.Qty,row.UPrice,
            row.Work || row.Kids || row.Fact || !row.ProcurementIdentityKnown || row.NativeProcurementId is not null || EstimateStatistics.IsWorkName(row.Name)?null:row.NativeSaleValues),token); }

    private void BindRows<T>(object image,IReadOnlyList<T> rows,
        Func<T,(long System,long Id,decimal Qty,decimal Price,Totals.NativeClientValues? Raw)> read,CancellationToken token) where T:class
    {
        var owner=new OrdinarySaleOpeningOwner(contract,header!.ObjectId,header.Form,nonce,header.Rule,header.TagEvidence,diagnostic);
        if(PrepareRows(contract,cursor,header.Rule,image,rows,read,token,owner) is {} publication)
            OrdinarySalePublication<T>.RetainOpening(publication);
    }

    internal static OrdinarySalePublication<T>? PrepareRows<T>(int contract,SqlWriteFeedCursor cursor,
        TagRules.RoundRowsDecision rule,object image,IReadOnlyList<T> rows,
        Func<T,(long System,long Id,decimal Qty,decimal Price,Totals.NativeClientValues? Raw)> read,CancellationToken token,
        OrdinarySaleOpeningOwner? owner=null) where T:class
    {
        if(owner is not null && (!owner.Valid || owner.ContractId!=contract || owner.Rule!=rule ||
                owner.RequiresExactAbsentTag && image is EstimateDocument estimate && estimate.FormRuleEvidence!=owner.TagEvidence) ||
            contract<=0 || cursor.IsPartial || cursor.ProtocolEpoch==Guid.Empty || rule.Effective ||
            rule.Rule is not (TagRules.RoundRowsRule.Disabled or TagRules.RoundRowsRule.Absent) ||
            rows.Count is 0 or > EstimateDragPlan.MaxPositions)return null;
        IEnumerable<(T,OrdinarySaleEvidence)> Exact()
        {
            foreach(var row in rows)
            {
                token.ThrowIfCancellationRequested();
                var native=read(row);
                if(native.Raw?.SalePair is not {} pair ||
                    (owner is null ? OrdinarySaleEvidence.Capture(contract,native.System,native.Id,false,pair.Qty,pair.Price) :
                        OrdinarySaleEvidence.Capture(owner,native.System,native.Id,pair.Qty,pair.Price)) is not {} proof ||
                    Money.FromDouble(pair.Qty)!=native.Qty || Money.FromDouble(pair.Price)!=native.Price)continue;
                yield return (row,proof);
            }
        }
        return new(image,cursor,Exact(),owner);
    }
}

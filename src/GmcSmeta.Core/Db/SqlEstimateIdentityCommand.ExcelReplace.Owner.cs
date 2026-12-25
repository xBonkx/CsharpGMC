using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    private static bool LegacyExcelReplacementOwner(SqlSectionIdentity owner) => owner is
        {Kind:"kp",Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,Form:""};

    // Only this operation uses the broader already-owned estimate-cell
    // identity. General section creation/deletion/financial admission remains
    // unchanged. Linked physical stages are not independent replacement roots.
    internal static bool SupportsExcelReplacementOwner(SqlEstimateIdentityOriginal original)
    {
        var owner=original.Owner;
        if(LegacyExcelReplacementOwner(owner))return true;
        if(!original.EstimateCells || owner is not {Schema32Fixture:true,Locked:false,StageOf:null,
            ParentKind:null,ParentBaseId:null,ContractId:>0,ObjectId:>0,CompanyId:null or >0})return false;
        if(owner.Kind=="kp")
            return owner.AgreementId is null && owner.BaseContractId is null && owner.AnnexNumber=="";
        if(owner.Kind is not ("main" or "dop"))return false;
        // The native estimate reader also supports ordinary independent
        // MAIN/DS. A legal DS must retain its actual base and agreement version.
        if(owner.AgreementId is null)return owner.BaseContractId is null;
        return owner.AgreementId>0 && !string.IsNullOrEmpty(owner.AgreementVersion) &&
            !string.IsNullOrWhiteSpace(owner.Number) && (owner.Kind=="main" ? owner.BaseContractId is null :
                owner.BaseContractId is >0 && !string.IsNullOrWhiteSpace(owner.BaseNumber));
    }

    // A broad estimate-cell identity alone is not financial admission.
    // The menu can check the same complete independent native graph without
    // opening another reader; exact cells/terms are captured on confirmation.
    internal static bool SupportsExcelReplacementFinancial(SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal financial) =>
        LegacyExcelReplacementOwner(original.Owner) || SupportsExcelReplacementOwner(original) &&
        financial.HistoricalSale is null && financial.EstimateCells && financial.Identity==original.Owner &&
        financial.FixtureNonce==original.Nonce && financial.Graph.OwnerId==original.Owner.ContractId &&
        !financial.Graph.HasOtherContract &&
        !financial.Graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine);

    private sealed record ExcelReplacementTerms(SqlLinkedFinancialGraph.Snapshot Graph,string PeerDigest)
    {
        internal string Digest=>SqlActSignatureCommand.Digest(new {Terms=SqlLinkedFinancialGraph.Digest(Graph),PeerDigest});
    }

    private readonly ExcelReplacementTerms? excelReplacementTerms;
    private static SqlWriteDependencyException InvalidReplacementTerms() =>
        new("Не подтверждены независимый владелец, финансовые условия или связанные документы замены Excel.");

    private static ExcelReplacementTerms? CaptureExcelReplacementTerms(SqlConnection conn,SqlTransaction tx,
        SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal? financial,IReadOnlyList<long> ids,
        SqlWriteFeedCursor shown,SqlWriteFeedCursor current,CancellationToken token)
    {
        if(LegacyExcelReplacementOwner(original.Owner))return null;
        if(financial is null || !SupportsExcelReplacementFinancial(original,financial) ||
            current.Version!=shown.Version)throw InvalidReplacementTerms();
        // Exact financial operands are from the same displayed canonical
        // snapshot, not from a freshly adopted price in the resized forest.
        var family=ReplacementFamily(original,ids)??throw InvalidReplacementTerms();
        foreach(var id in ids.Concat(family.Select(r=>r.Id)))
        {
            var row=original.Rows[id];
            bool Equal(string field,SqlWriteValue wanted)=>financial.Graph.Cells.TryGetValue(Target(id,field),out var actual) && actual.Equals(wanted);
            if(!Equal("system_id",SqlWriteValue.From(row.System)) || !Equal("parent_id",SqlWriteValue.From(row.Parent)) ||
                !Equal("stage_src",SqlWriteValue.From(row.StageSource)) || !Equal("out_of_kp",SqlWriteValue.From(row.Outside)) ||
                !Equal("name",row.Name) || !Equal("unit",row.Unit) || !Equal("qty",row.Quantity) || !Equal("formulas",row.Formulas))
                throw InvalidReplacementTerms();
        }
        // Keep only native header/section/tag operands, unchanged by Replace.
        // The existing selected-row/family or resize witnesses own position
        // values; an unrelated legal peer is read-only, not a second writer.
        var graph=new SqlLinkedFinancialGraph.Snapshot(financial.Graph.OwnerId,financial.Graph.Cells.Where(p=>
            p.Key.Entity is SqlWriteEntity.Contract or SqlWriteEntity.System or SqlWriteEntity.Tag)
            .ToDictionary(p=>p.Key,p=>p.Value));
        return new(graph,ReadExcelReplacementTerms(conn,tx,original.Owner,graph,token));
    }

    private static string ReadExcelReplacementTerms(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        SqlLinkedFinancialGraph.Snapshot graph,CancellationToken token)
    {
        if(tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))throw InvalidReplacementTerms();
        var hold=tx.IsolationLevel==IsolationLevel.ReadCommitted?" WITH(HOLDLOCK)":"";
        // Require independent document with no acts of its own or incoming
        // act lines. Unlike old ReplaceRows, this path never tries to update
        // another writer's legal/draft/signed act prices or allocation.
        using(var cmd=new SqlCommand($"""
            IF EXISTS(SELECT 1 FROM dbo.contracts c{hold} WHERE c.stage_of=@owner)
                OR EXISTS(SELECT 1 FROM dbo.acts a{hold} WHERE a.contract_id=@owner)
                OR EXISTS(SELECT 1 FROM dbo.systems sy{hold} JOIN dbo.positions p{hold} ON p.system_id=sy.id
                    JOIN dbo.act_lines al{hold} ON al.position_id=p.id WHERE sy.contract_id=@owner)
                THROW 51007, 'Replacement owner has acts or linked stages', 1;
            """+"\n"+SqlLinkedFinancialGraph.SystemLiteralTermsSql,conn,tx))
        {
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner.ContractId;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            if(!SqlLinkedFinancialGraph.DecodeLiteralTermsCurrent(reader,graph,token,includeSystems:true,allowOtherModes:true))
                throw InvalidReplacementTerms();
        }
        // The existing legal financial witness preserves VAT, discount,
        // other amounts, signed peer act rows and legal storage. Its direct
        // transport mask is covered by the exact unmodified terms above.
        return SqlStageTargetCommand.ReadArticleFinancialWitness(conn,tx,owner.ContractId,owner,[],token,preserveDirectTransportPeers:true);
    }

    private void RequireExcelReplacementTerms(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(excelReplacementTerms is {} terms)
        {
            if(ReadExcelReplacementTerms(conn,tx,original.Owner,terms.Graph,token)!=terms.PeerDigest)
                throw InvalidReplacementTerms();
        }
        else if((IsExcelReplacement || resize is not null) && !LegacyExcelReplacementOwner(original.Owner))
            throw InvalidReplacementTerms();
    }

    private IEnumerable<SqlWriteScopeRequest> ExcelReplacementLegalScopes() =>
        excelReplacementTerms is not null && original.Owner.AgreementId is long agreement ?
            [new(new(SqlWriteEntity.Agreement,agreement,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)] : [];
}

using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Preserve an already authoritative ordinary estimate projection only when the
// complete protected journal window contains exact foreign, independent sale
// prices. A notification has a changed target, NOT document/adapter provenance:
// current membership and the exact displayed owner must be proved together in
// the same Snapshot. Never create a native writer seal from this read.
internal static class SqlEstimateForeignPriceFeed
{
    private const int MaxProofPositions=64;

    private static bool IndependentOwner(SqlSectionIdentity owner)=>owner is
        {Schema32Fixture:true,Kind:"kp",Locked:false,StageOf:null,BaseContractId:null,AgreementId:null,
            CompanyId:>0,Form:"" or "kp",AnnexNumber:""};

    internal static bool CanReuse(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal displayed,
        SqlWriteFeedCursor basis,SqlWriteFeedPage page,CancellationToken token)
    {
        if(!displayed.EstimateCells || !IndependentOwner(displayed.Identity) ||
            displayed.SummaryLink is not null || displayed.HistoricalSale is not null ||
            displayed.Graph.OwnerId!=displayed.Identity.ContractId || displayed.Graph.HasOtherContract ||
            displayed.Identity.ProtocolEpoch!=basis.ProtocolEpoch)return false;
        // A projected, own-confirmed graph keeps its exact existing membership,
        // but is not native read provenance. This callback only retains the
        // displayed projection after the actual native identity/membership read.
        return CanReuse(basis,page,id=>displayed.Graph.Cells.ContainsKey(new(SqlWriteEntity.Position,id,"system_id")),
            ids=>ProvesForeignRoots(conn,tx,displayed.Identity,ids,token));
    }

    internal static bool CanReuse(SqlWriteFeedCursor basis,SqlWriteFeedPage page,Func<long,bool> displayedPosition,
        Func<IReadOnlySet<long>,bool> proveForeignRoots)
    {
        var ids=new HashSet<long>();
        if(page.HasSilentJournalEntries || !SqlWriteNotificationFeed.CanReuseUnchangedProjection(basis,page,target=>
        {
            // No structural/metadata/catalog/supplier, linked money or formula
            // targets. Literal price includes an unchanged raw-map witness in
            // the receipt; only its actual scalar delta reaches this feed.
            if(target.Entity!=SqlWriteEntity.Position || target.Field!="price" || displayedPosition(target.Id))return false;
            ids.Add(target.Id);return ids.Count<=MaxProofPositions;
        }))return false;
        return ids.Count>0 && proveForeignRoots(ids);
    }

    internal static string ForeignRootSql(int count)
    {
        if(count is <1 or >MaxProofPositions)throw new ArgumentOutOfRangeException(nameof(count));
        return SqlSectionOrderOriginal.EstimateCellIdentitySql.TrimEnd().TrimEnd(';')+";\n"+
            """
            SELECT p.id,p.extra_json
            FROM (VALUES
            """+string.Join(",",Enumerable.Range(0,count).Select(i=>"(@foreign"+i+")"))+"""
            ) requested(position_id)
            JOIN dbo.positions p ON p.id=requested.position_id
            JOIN dbo.systems sy ON sy.id=p.system_id
            JOIN dbo.contracts c ON c.id=sy.contract_id
            JOIN dbo.objects o ON o.id=c.object_id
            JOIN dbo.contracts displayed ON displayed.id=@id AND displayed.object_id=@object
            WHERE c.id<>displayed.id AND c.object_id<>displayed.object_id
                AND c.kind=N'kp' AND c.company_id>0 AND c.form IN(N'',N'kp') AND c.locked=0 AND o.archived=0
                AND c.stage_of IS NULL AND c.stage_rest=0 AND c.base_contract_id IS NULL
                AND c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0
                AND NOT EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)
                AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WHERE ml.document_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=displayed.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=displayed.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=displayed.id)
                AND sy.stage_sys_src IS NULL AND p.out_of_kp=0 AND p.area_manual IS NULL
                AND (sy.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.systems parent WHERE parent.id=sy.parent_id AND parent.contract_id=c.id))
                AND NOT EXISTS(SELECT 1 FROM dbo.systems linked WHERE linked.stage_sys_src=sy.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.systems linked WHERE linked.parent_id=sy.id AND linked.contract_id<>c.id)
                AND (p.formulas IS NULL OR DATALENGTH(p.formulas)=0 OR
                     (DATALENGTH(p.formulas)=DATALENGTH(N'{}') AND p.formulas COLLATE Latin1_General_100_BIN2=N'{}'))
            """+SqlPlainPositionRead.IndependentRootWithoutProcurement(lockAbsence:false,splitIncoming:true)+" ORDER BY p.id;";
    }

    private static bool ProvesForeignRoots(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity displayed,
        IReadOnlySet<long> ids,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        using var cmd=new SqlCommand(ForeignRootSql(ids.Count),conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=displayed.ContractId;
        cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=displayed.ObjectId;
        int n=0;
        foreach(long id in ids.Order())cmd.Parameters.Add("@foreign"+n++,SqlDbType.BigInt).Value=id;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        try
        {
            // Exactly the same native identity decoder as the live estimate.
            var owner=SqlSectionIdentity.ReadOwned(reader,displayed.ContractId,token);
            if(owner!=displayed || !IndependentOwner(owner) || !reader.NextResult())return false;
            var found=new HashSet<long>();var budget=new SqlFeedProjectionBudget();
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                long id=SqlInteger.ReadInt64(reader,0);
                if(!ids.Contains(id)||!found.Add(id)||!SqlPurchasePriceOriginal.IsPlainManualArea(reader,1,budget))return false;
            }
            return found.SetEquals(ids)&&!reader.NextResult();
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or InvalidDataException or FormatException or ArgumentException or OverflowException)
        {
            return false; // absent/ambiguous native owner; full existing read
        }
    }
}

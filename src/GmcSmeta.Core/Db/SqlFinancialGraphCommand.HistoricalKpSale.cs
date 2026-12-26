using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial record SqlFinancialGraphOriginal
{
    // Private to the single estimate price editor. Not a general financial, paste, group or structural capability.
    internal SqlFinancialGraphCommand.HistoricalKpSale? HistoricalSale { get; init; }
}

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed class HistoricalKpSale
    {
        private sealed record Link(long Child,long Agreement,string AgreementVersion);
        private sealed record Row(long Id,long System,SqlWriteValue Quantity,SqlWriteValue Price,SqlWriteValue Map,long? Plan);
        private readonly Link link;
        private readonly Dictionary<long,Row> rows;
        private readonly NativeRanges ranges;
        private HistoricalKpSale(Link link,Dictionary<long,Row> rows,NativeRanges ranges) =>
            (this.link,this.rows,this.ranges)=(link,rows,ranges);

        // A complete owner proof must not scan peer scalar rows after this transaction owns X on
        // its selected price. The reviewed native leading-range metadata is already shared with
        // catalog writes; require the same index addresses before the write and after its receipt.
        private sealed class NativeRanges(Dictionary<int,string> names)
        {
            private static readonly (string Table,string Key)[] Keys=
            [
                ("positions","id"),("positions","stage_src"),("positions","parent_id"),
                ("act_lines","position_id"),("procurement","position_id"),
                ("shipment_lines","position_id"),("movements","position_id")
            ];
            private static readonly string IndexSql=SqlCatalogFillWorkRanges.BuildLeadingRangeProof(Keys);
            internal static NativeRanges? Read(SqlConnection c,SqlTransaction tx,CancellationToken token)
            {
                var found=SqlCatalogFillWorkRanges.IndexNames(c,tx,IndexSql,token);
                return Enumerable.Range(1,Keys.Length).All(i=>found.TryGetValue(i,out var name) &&
                    name.Length is >0 and <=128)?new(found):null;
            }
            internal bool Same(NativeRanges other)=>names.Count==other.Names.Count &&
                names.All(p=>other.Names.TryGetValue(p.Key,out var value)&&StringComparer.Ordinal.Equals(value,p.Value));
            private Dictionary<int,string> Names=>names;
            internal string Seek(int slot,bool hold=false,bool update=false)
            {
                var sql=SqlCatalogFillWorkRanges.Seek(names[slot],Keys[slot-1].Key,hold);
                return update?One(sql,"WITH (","WITH (UPDLOCK,"):sql;
            }
        }

        // One legacy DOP refers directly to this unlocked KP as its legal base. That edge is NOT
        // a price-copy edge: the native stage-price writer follows stage_of/stage_src only.
        // Never remove the broad exclusion from the original financial or structural identity.
        private static string HeaderSql(bool locked)
        {
            var h=locked?" WITH(HOLDLOCK)":"";
            return $"""
                SELECT d.id,d.agreement_id,{SqlSectionOrderOriginal.AgreementVersionHexSql}
                FROM dbo.contracts c{h} JOIN dbo.contracts d{h} ON d.base_contract_id=c.id
                JOIN dbo.agreements g{h} ON g.id=d.agreement_id AND g.object_id=c.object_id
                WHERE c.id=@id AND c.kind=N'kp' AND c.company_id>0 AND c.company_id=g.company_id
                  AND c.object_id=d.object_id AND c.company_id=d.company_id AND c.locked=0
                  AND c.stage_of IS NULL AND c.stage_rest=0 AND c.base_contract_id IS NULL
                  AND c.agreement_id IS NULL AND c.form IN(N'',N'kp') AND DATALENGTH(c.annex_number)=0
                  AND d.kind=N'dop' AND d.stage_of IS NULL AND d.stage_rest=0 AND d.locked=0 AND g.archived=0
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts other{h} WHERE other.base_contract_id=c.id AND other.id<>d.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts nested{h} WHERE nested.base_contract_id=d.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.contracts stage{h} WHERE stage.stage_of IN(c.id,d.id))
                  AND NOT EXISTS(SELECT 1 FROM dbo.acts a{h} WHERE a.contract_id IN(c.id,d.id))
                  AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml{h}
                      WHERE ml.document_id=d.id AND ml.agreement_id<>g.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.meta m{h}
                      WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),d.id) AND m.[value] IS NOT NULL);
                """;
        }

        // These private replacements preserve the whole reviewed query (including schema/owner,
        // stage, foreign act-line and inherited-link checks), changing just ONE known base edge.
        // If a future edit moves/duplicates the original clause, this optional capability refuses.
        private static string One(string sql,string from,string to)
        {
            int at=sql.IndexOf(from,StringComparison.Ordinal);
            if(at<0 || sql.IndexOf(from,at+from.Length,StringComparison.Ordinal)>=0)throw InvalidRoot();
            return sql[..at]+to+sql[(at+from.Length)..];
        }
        private static string IdentitySql => One(SqlSectionOrderOriginal.EstimateCellIdentitySql,
            "d.base_contract_id=c.id AND c.kind<>N'main'","d.base_contract_id=c.id AND c.kind<>N'main' AND d.id<>@child");

        private static string AddressedIdentitySql(NativeRanges ranges)
        {
            // Keep every original owner, structure, foreign-stage/act and schema predicate.
            // Start the position proofs at NON-NULL stage references and actual act lines,
            // then look up only the referenced native ID. An eligible ordinary selected root
            // has neither link, so these checks cannot wait on a different eligible price root.
            // FORCE ORDER prevents the optimizer from reversing the proof into a PK/owner scan.
            // No HOLDLOCK is added to the global positive reference ranges: the original
            // read-committed structural proof, shared legal scopes and selected native ranges remain.
            var id=ranges.Seek(1);var stage=ranges.Seek(2);
            var sql=One(IdentitySql,"FROM dbo.positions p JOIN dbo.systems sy",$"FROM dbo.positions p {stage} JOIN dbo.systems sy");
            sql=One(sql,"LEFT JOIN dbo.positions src ON src.id=p.stage_src",$"LEFT JOIN dbo.positions src {id} ON src.id=p.stage_src");
            sql=One(sql,"FROM dbo.positions linked JOIN dbo.positions p ON p.id=linked.stage_src",
                $"FROM dbo.positions linked {stage} JOIN dbo.positions p {id} ON p.id=linked.stage_src");
            const string act="JOIN dbo.positions p ON p.id=al.position_id";
            if(sql.Split(act,StringSplitOptions.None).Length!=3)throw InvalidRoot();
            sql=sql.Replace(act,$"JOIN dbo.positions p {id} ON p.id=al.position_id",StringComparison.Ordinal);
            return sql.TrimEnd().TrimEnd(';')+" OPTION(FORCE ORDER);";
        }

        private static Link? ReadLink(SqlConnection c,SqlTransaction tx,long doc,bool locked,CancellationToken token)
        {
            using var cmd=new SqlCommand(HeaderSql(locked),c,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=doc;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var r=SqlReadCancellation.ExecuteReader(cmd,token);
            if(!r.Read())return null;
            var value=new Link(SqlInteger.ReadInt64(r,0),SqlInteger.ReadInt64(r,1),r.GetString(2));
            return !r.Read() && !r.NextResult()?value:null;
        }

        private static SqlSectionIdentity ReadOwner(SqlConnection c,SqlTransaction tx,long doc,Link link,CancellationToken token,
            NativeRanges? ranges=null)
        {
            using var cmd=new SqlCommand(ranges is null?IdentitySql:AddressedIdentitySql(ranges),c,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=doc;cmd.Parameters.Add("@child",SqlDbType.BigInt).Value=link.Child;
            using var cancel=SqlReadCancellation.Register(cmd,token);using var r=SqlReadCancellation.ExecuteReader(cmd,token);
            var identity=SqlSectionIdentity.ReadOwned(r,doc,token);
            if(!IsIndependentCompanyQuantityOwner(identity) || r.NextResult())throw InvalidRoot();
            return identity;
        }

        private static Dictionary<long,Row> ReadRows(SqlConnection c,SqlTransaction tx,SqlSectionIdentity o,
            Link link,long? position,CancellationToken token,NativeRanges? ranges=null,IReadOnlyList<long>? snapshotPositions=null)
        {
            var locked=position.HasValue;
            if(locked!=(ranges is not null) || snapshotPositions is not null &&
                (locked || tx.IsolationLevel!=IsolationLevel.Snapshot || snapshotPositions.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
                    snapshotPositions.Any(id=>id<=0) || snapshotPositions.Distinct().Count()!=snapshotPositions.Count))throw InvalidRoot();
            var h=locked?" WITH(HOLDLOCK)":"";
            var sql=DirectCompanyQuantitySql(locked,exactPosition:locked,snapshotPositionsCount:snapshotPositions?.Count??0);
            // Sale changes neither the plan nor the invoice. Retain the exact (possibly missing)
            // procurement row with NULL fact and preserve its native range in the writer.
            sql=One(sql,"SELECT p.id,p.extra_json","SELECT p.id,p.extra_json,p.system_id,p.qty,p.price,p.formulas,pr.id");
            sql=One(sql,"WHERE c.id=@owner",$"LEFT JOIN dbo.procurement pr{h} ON pr.position_id=p.id\nWHERE c.id=@owner");
            sql=One(sql,$"AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr{h} WHERE pr.position_id=p.id)","AND pr.cost_price IS NULL");
            sql=One(sql,$"linked{h} WHERE linked.base_contract_id=c.id",$"linked{h} WHERE linked.base_contract_id=c.id AND linked.id<>@child");
            if(ranges is not null)
            {
                sql=One(sql,"dbo.positions p WITH(UPDLOCK,HOLDLOCK)",$"dbo.positions p {ranges.Seek(1,hold:true,update:true)}");
                sql=One(sql,$"dbo.positions child{h} WHERE child.parent_id",$"dbo.positions child {ranges.Seek(3,hold:true)} WHERE child.parent_id");
                sql=One(sql,$"dbo.positions child{h} WHERE child.stage_src",$"dbo.positions child {ranges.Seek(2,hold:true)} WHERE child.stage_src");
                sql=One(sql,$"dbo.act_lines al{h}",$"dbo.act_lines al {ranges.Seek(4,hold:true)}");
                sql=One(sql,$"dbo.procurement pr{h}",$"dbo.procurement pr {ranges.Seek(5,hold:true)}");
                sql=One(sql,$"dbo.shipment_lines sl{h}",$"dbo.shipment_lines sl {ranges.Seek(6,hold:true)}");
                sql=One(sql,$"dbo.movements mv{h}",$"dbo.movements mv {ranges.Seek(7,hold:true)}");
            }
            using var cmd=new SqlCommand(sql,c,tx);
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=o.ContractId;cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=o.ObjectId;
            cmd.Parameters.Add("@company",SqlDbType.BigInt).Value=o.CompanyId!.Value;cmd.Parameters.Add("@child",SqlDbType.BigInt).Value=link.Child;
            if(locked)cmd.Parameters.Add("@position",SqlDbType.BigInt).Value=position!.Value;
            if(snapshotPositions is not null)
                for(int i=0;i<snapshotPositions.Count;i++)cmd.Parameters.Add("@root"+i,SqlDbType.BigInt).Value=snapshotPositions[i];
            using var cancel=SqlReadCancellation.Register(cmd,token);using var r=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
            var result=new Dictionary<long,Row>();var budget=new SqlFeedProjectionBudget();
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();
                if(!SqlPurchasePriceOriginal.IsPlainManualArea(r,1,budget))continue;
                budget.Charge(r,5);
                var id=SqlInteger.ReadInt64(r,0);var map=SqlWriteValue.From(r.IsDBNull(5)?null:r.GetString(5));
                if(map.Value is string text && text.Length>4096)continue;
                try {if(SqlFormulaKeyEvidence.Read(map,"price").Value is not null)continue;}
                catch(InvalidDataException){continue;}
                var row=new Row(id,SqlInteger.ReadInt64(r,2),SqlWriteValue.From(r.IsDBNull(3)?null:r.GetDouble(3)),
                    SqlWriteValue.From(r.IsDBNull(4)?null:r.GetDouble(4)),map,r.IsDBNull(6)?null:SqlInteger.ReadInt64(r,6));
                if(!result.TryAdd(id,row) || result.Count>SqlPurchasePriceKeyCommand.MaxOwnedPositions)throw InvalidRoot();
            }
            if(r.NextResult())throw InvalidRoot();return result;
        }

        internal static SqlFinancialGraphOriginal? Capture(SqlConnection c,SqlTransaction tx,long doc,string nonce,Guid epoch,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(c,tx);
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || ReadLink(c,tx,doc,false,token) is not {} link)return null;
            if(NativeRanges.Read(c,tx,token) is not {} ranges)return null;
            var id=ReadOwner(c,tx,doc,link,token);
            if(id.ProtocolEpoch!=epoch)return null;
            var graph=SqlLinkedFinancialGraph.Read(c,tx,doc);if(graph.HasOtherContract)return null;
            var rows=ReadRows(c,tx,id,link,null,token);
            if(rows.Count==0)return null;
            var proof=new HistoricalKpSale(link,rows,ranges);
            return new(nonce,id,graph){HistoricalSale=proof};
        }

        // The exact own-only journal already fenced every untouched graph cell.
        // Reconfirm the same native DOP edge, range metadata, legal owner and
        // only the affected roots; do not capture another complete KP graph.
        internal SqlFinancialGraphOriginal? ConfirmSeries(SqlConnection c,SqlTransaction tx,SqlFinancialGraphOriginal displayed,
            SqlLinkedFinancialGraph.Snapshot terminal,IReadOnlyList<Target> posts,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(c,tx);
            if(!ReferenceEquals(displayed.HistoricalSale,this) || displayed.EstimateCells || displayed.SummaryLink is not null ||
                terminal.HasOtherContract || terminal.OwnerId!=displayed.Identity.ContractId ||
                posts.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || posts.Select(p=>p.Id).Distinct().Count()!=posts.Count ||
                NativeRanges.Read(c,tx,token) is not {} currentRanges || !ranges.Same(currentRanges) ||
                ReadLink(c,tx,displayed.Identity.ContractId,false,token)!=link ||
                ReadOwner(c,tx,displayed.Identity.ContractId,link,token)!=displayed.Identity ||
                !SqlLinkedFinancialGraph.LiteralTermsCurrent(c,tx,displayed.Graph,token))return null;
            var actual=ReadRows(c,tx,displayed.Identity,link,null,token,snapshotPositions:posts.Select(p=>p.Id).ToArray());
            // Every changed native root must match the receipt's exact postimage.
            // Untouched roots retain their former native rows, never inferred ones.
            var read=displayed with {Graph=terminal,HistoricalSale=new(link,actual,currentRanges)};
            if(actual.Count!=posts.Count || posts.Any(p=>!p.Matches(read)))return null;
            var retained=new Dictionary<long,Row>(rows);
            foreach(var (id,row) in actual)retained[id]=row;
            return read with {HistoricalSale=new(link,retained,currentRanges)};
        }

        internal bool CanEdit(SqlFinancialGraphOriginal o,long id)
        {
            if(!ReferenceEquals(o.HistoricalSale,this) || !rows.TryGetValue(id,out var row) || o.Graph.HasOtherContract ||
                o.Graph.OwnerId!=o.Identity.ContractId || !IsIndependentCompanyQuantityOwner(o.Identity))return false;
            var cells=o.Graph.Cells;
            bool Is(SqlWriteEntity e,long i,string f,object? v)=>cells.TryGetValue(new(e,i,f),out var got)&&got.MatchesNative(v);
            return Is(SqlWriteEntity.Position,id,"system_id",row.System) && Is(SqlWriteEntity.System,row.System,"contract_id",o.Identity.ContractId) &&
                Is(SqlWriteEntity.Position,id,"parent_id",null) && Is(SqlWriteEntity.Position,id,"stage_src",null) &&
                Is(SqlWriteEntity.Position,id,"out_of_kp",false) && Is(SqlWriteEntity.Position,id,"qty",row.Quantity.Value) &&
                Is(SqlWriteEntity.Position,id,"formulas",row.Map.Value) && Is(SqlWriteEntity.Position,id,"price",row.Price.Value);
        }

        internal SqlFinancialGraphCommand Prepare(SqlFinancialGraphOriginal o,long id,string input,Guid operation,Guid session)
        {
            if(!CanEdit(o,id) || string.IsNullOrWhiteSpace(input) || input.Length>32 ||
                input.TrimStart().StartsWith('=') || NumberText.FormulaText(input) is not null)throw InvalidRoot();
            var row=rows[id];
            var next=SqlServerDatabase.PrepareScopedPurchasePrice(row.Price,row.Map,input,"price",preserveLiteralFormulaMap:true);
            if(next.Price.Value is not double || !row.Map.Equals(next.Formulas) || next.Price.Equals(row.Price))throw InvalidRoot();
            var target=new Target(this,id);
            return CreateCellsCore(o,"price",new Dictionary<long,string>{{id,input}},operation,session,
                nullActPriceIsZero:true,preserveLiteralFormulaMap:true,historical:target);
        }

        internal sealed class Target
        {
            private readonly HistoricalKpSale proof;
            private readonly long id;
            private readonly Row row;
            internal long Id=>id;
            internal Target(HistoricalKpSale proof,long id) => (this.proof,this.id,row)=(proof,id,proof.rows[id]);
            private Target(HistoricalKpSale proof,long id,Row row)=>(this.proof,this.id,this.row)=(proof,id,row);

            internal void Validate(SqlFinancialGraphOriginal o,SqlLinkedFinancialGraph.Snapshot after,IReadOnlyList<SqlWriteChange> changes)
            {
                var value=changes.SingleOrDefault(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"price"));
                var map=changes.SingleOrDefault(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas"));
                if(!ReferenceEquals(o.HistoricalSale,proof) || changes.Count!=2 || value is null || map is null ||
                    !map.Expected.Equals(row.Map) || !map.Desired.Equals(row.Map) || !value.Expected.Equals(row.Price) ||
                    !SqlLinkedFinancialGraph.IsExactCellChange(o.Graph,after,value))throw InvalidRoot();
            }
            internal Target Advance(SqlLinkedFinancialGraph.Snapshot after)=>
                new(proof,id,row with {Price=after.Cells[new(SqlWriteEntity.Position,id,"price")]});

            internal IEnumerable<SqlWriteExpectation> Dependencies(SqlSectionIdentity owner)
            {
                yield return new(new(SqlWriteEntity.Contract,proof.link.Child,"base_contract_id"),SqlWriteValue.From(owner.ContractId));
                yield return new(new(SqlWriteEntity.Contract,proof.link.Child,"locked"),SqlWriteValue.From(false));
                yield return new(new(SqlWriteEntity.Contract,proof.link.Child,"agreement_id"),SqlWriteValue.From(proof.link.Agreement));
                yield return new(new(SqlWriteEntity.Agreement,proof.link.Agreement,"row_version"),SqlWriteValue.From(proof.link.AgreementVersion));
                yield return new(new(SqlWriteEntity.Position,id,"financial_root_procurement_id"),SqlWriteValue.From(row.Plan));
                yield return new(new(SqlWriteEntity.Position,id,"qty"),row.Quantity);
                yield return new(new(SqlWriteEntity.Position,id,"system_id"),SqlWriteValue.From(row.System));
                yield return new(new(SqlWriteEntity.System,row.System,"contract_id"),SqlWriteValue.From(owner.ContractId));
                if(row.Plan is long p)yield return new(new(SqlWriteEntity.Procurement,p,"cost_price"),SqlWriteValue.From(null));
            }
            internal SqlWriteScopePlan Scope(SqlSectionIdentity owner,IReadOnlySet<SqlWriteTarget> writes)
            {
                var items=new List<(SqlWriteEntity,long)>{(SqlWriteEntity.Contract,proof.link.Child),(SqlWriteEntity.Agreement,proof.link.Agreement),
                    (SqlWriteEntity.System,row.System),(SqlWriteEntity.Position,id)};
                if(row.Plan is long p)items.Add((SqlWriteEntity.Procurement,p));
                return new(owner.IdentityScopes(false).Concat(items.SelectMany(i=>new[]{SqlWriteScopeRole.Identity,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure,SqlWriteScopeRole.State}
                    .Select(k=>new SqlWriteScopeRequest(new(i.Item1,i.Item2,k),SqlWriteLockMode.Shared))))
                    .Concat(owner.Dependencies().Concat(Dependencies(owner)).Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared)))
                    .Concat(writes.Select(t=>SqlPlainPositionRead.FieldScope(t,SqlWriteLockMode.Exclusive))),estimateColorSelection:false,financialSelection:true);
            }
            internal void RequireCurrent(SqlConnection c,SqlTransaction tx,SqlFinancialGraphOriginal o)
            {
                if(NativeRanges.Read(c,tx,default) is not {} current || !proof.ranges.Same(current) ||
                    ReadLink(c,tx,o.Identity.ContractId,true,default)!=proof.link ||
                    ReadOwner(c,tx,o.Identity.ContractId,proof.link,default,proof.ranges)!=o.Identity ||
                    ReadRows(c,tx,o.Identity,proof.link,id,default,proof.ranges).GetValueOrDefault(id)!=row)throw InvalidRoot();
            }
            internal bool Matches(SqlFinancialGraphOriginal current)=>current.HistoricalSale is {} other && other.link==proof.link &&
                proof.ranges.Same(other.ranges) && other.rows.GetValueOrDefault(id)==row && other.CanEdit(current,id);
        }
    }
}
using System.Data;
using Microsoft.Data.SqlClient;
using FamilyRow=GmcSmeta.Core.Db.SqlEstimateIdentityOriginal.Row;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal sealed record CompanyFamilySaleBasis(SqlSectionIdentity Owner,IReadOnlyList<long> Roots,IReadOnlyList<FamilyRow> Children,string Digest)
    {
        internal void RequireCurrent(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,CancellationToken token)
        {
            if(owner!=Owner || ReadCompanyFamilySaleNative(conn,tx,owner,Roots,Children,token)!=Digest)
                throw InvalidSaleExchange();
        }
    }

    // Only the ordinary standalone company graph: all direct child IDs must
    // be represented in the existing financial graph and native identity.
    // The full graph writer changes root price, never a component operand.
    internal static long[]? CompanyFamilySaleChildren(SqlFinancialGraphOriginal original,IReadOnlyList<long> roots)
    {
        if(original.HistoricalSale is not null || !SqlSummaryPriceExchange.OnlyIndependentCompanyOwner(original) || roots.Count is <1 or >SqlSummaryPriceExchange.MaxRows ||
            roots.Any(id=>id<=0) || roots.Distinct().Count()!=roots.Count) return null;
        var cells=original.Graph.Cells;
        var rootSet=roots.ToHashSet();
        var children=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"parent_id"} &&
            p.Value.Value is long parent && rootSet.Contains(parent)).Select(p=>p.Key.Id).Order().ToArray();
        if(children.Length is <1 or >SqlEstimateIdentityCommand.MaxProvenFamilyComponents || children.Any(rootSet.Contains))
            return null;
        var members=children.Concat(roots).ToHashSet();
        bool Match(long id,string field,object? value)=>cells.TryGetValue(new(SqlWriteEntity.Position,id,field),out var actual) && actual.MatchesNative(value);
        long? System(long id)=>cells.GetValueOrDefault(new(SqlWriteEntity.Position,id,"system_id"))?.Value as long?;
        foreach(var id in members)
        {
            if(!Match(id,"stage_src",null) || !Match(id,"out_of_kp",false) || System(id) is not long system ||
                !cells.TryGetValue(new(SqlWriteEntity.System,system,"contract_id"),out var owner) || !owner.MatchesNative(original.Identity.ContractId) ||
                !cells.TryGetValue(new(SqlWriteEntity.Position,id,"formulas"),out var formula) ||
                (rootSet.Contains(id) ? !Match(id,"parent_id",null) :
                    formula.Value is not (null or "" or "{}") ||
                    !cells.TryGetValue(new(SqlWriteEntity.Position,id,"parent_id"),out var parentValue) ||
                    parentValue.Value is not long parent || System(parent)!=system))
                return null;
        }
        // Direct ordinary families only: no extra descendant, stage source
        // or act line may use any family member, including hidden children.
        var childIds=children.ToHashSet();
        if(cells.Any(p=>p.Value.Value is long id &&
            (p.Key is {Entity:SqlWriteEntity.Position,Field:"parent_id"} && childIds.Contains(id) ||
             p.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"} && members.Contains(id) ||
             p.Key is {Entity:SqlWriteEntity.ActLine,Field:"position_id"} && members.Contains(id)))) return null;
        return children;
    }

    internal static CompanyFamilySaleBasis CaptureCompanyFamilySaleBasis(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal original,IReadOnlyList<long> roots,CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        var ids=CompanyFamilySaleChildren(original,roots)??throw InvalidSaleExchange();
        var native=SqlEstimateIdentityOriginal.Capture(conn,tx,original.FixtureNonce,original.Identity,token,estimateCells:original.EstimateCells);
        var members=ids.Concat(roots).ToHashSet();
        var expectedChildren=ids.ToHashSet();
        bool Same(FamilyRow row,string field,SqlWriteValue wanted)=>original.Graph.Cells.TryGetValue(
            new(SqlWriteEntity.Position,row.Id,field),out var actual)&&actual.Equals(wanted);
        if(native.Rows.Values.Any(r=>r.Parent is long parent && members.Contains(parent) && !expectedChildren.Contains(r.Id)))
            throw InvalidSaleExchange();
        foreach(var id in members)
        {
            if(!native.Rows.TryGetValue(id,out var row) || row.StageSource is not null || row.SourceOwner is not null ||
                row.Outside!=false || row.Manual.Value is not null ||
                !IsOrdinaryQuantityExtra(row.Extra.Value as string) ||
                !Same(row,"system_id",SqlWriteValue.From(row.System)) || !Same(row,"parent_id",SqlWriteValue.From(row.Parent)) ||
                !Same(row,"name",row.Name) || !Same(row,"unit",row.Unit) || !Same(row,"qty",row.Quantity) ||
                !Same(row,"formulas",row.Formulas)) throw InvalidSaleExchange();
        }
        var children=ids.Select(id=>native.Rows[id]).ToArray();
        return new(original.Identity,Array.AsReadOnly(roots.Order().ToArray()),Array.AsReadOnly(children),
            ReadCompanyFamilySaleNative(conn,tx,original.Identity,roots,children,token));
    }

    private static string ReadCompanyFamilySaleNative(SqlConnection conn,SqlTransaction tx,SqlSectionIdentity owner,
        IReadOnlyList<long> roots,IReadOnlyList<FamilyRow> children,CancellationToken token)
    {
        if(!IsIndependentCompanyQuantityOwner(owner) || roots.Count is <1 or >SqlSummaryPriceExchange.MaxRows ||
            roots.Distinct().Count()!=roots.Count || children.Count is <1 or >SqlEstimateIdentityCommand.MaxProvenFamilyComponents ||
            children.Any(c=>c.Parent is null || !roots.Contains(c.Parent.Value)) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted)) throw InvalidSaleExchange();
        var snapshot=tx.IsolationLevel==IsolationLevel.Snapshot;
        var budget=new SqlFeedProjectionBudget();
        var byParent=children.ToLookup(c=>c.Parent!.Value);
        // Same native absence proof as independent company sale, bounded by
        // the original batch size. Only this workbook's actual child IDs
        // under the selected roots may be excluded from incoming parent gaps.
        foreach(var batch in roots.Chunk(SqlWriteQueueMode.MaxPendingCommands))
        {
            var known=batch.SelectMany(id=>byParent[id]).Select(c=>c.Id).ToArray();
            using var cmd=CompanyQuantityCommand(conn,tx,owner,null,
                knownChildren:known.Length==0?null:known,snapshotPositions:snapshot?batch:null,
                lockedPositions:snapshot?null:batch,companyFamilyWorkbook:true);
            if(!ReadExactIndependentCompanyRows(cmd,batch,token,budget)) throw InvalidSaleExchange();
        }
        // Reuse the native full child-row digest and indexed incoming ranges.
        // It rejects any procurement, act, movement or issuance for a child.
        return SqlEstimateIdentityCommand.ReadUnlinkedSaleWorkbookChildren(conn,tx,owner,children,token,pin:!snapshot);
    }
}

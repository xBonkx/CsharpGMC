using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One explicitly owned read model within a single existing
/// Snapshot. It never survives or substitutes a different connection,
/// transaction, document owner or schema. Native writer reads do not pass it.</summary>
internal sealed class SqlKsReadModel
{
    private readonly SqlConnection connection;
    private readonly SqlTransaction transaction;
    private readonly long selectedDocument;
    private readonly Dictionary<long,SqlServerActs.ActInfo[]> documents=new();
    private SqlServerKsContractScope.Scope? legal, membership;

    // A single native tags result set can feed both historical rule policies.
    // The KS list keeps its raw last-property JSON rule; TagRules retains its
    // own duplicate/key/NULL treatment. An empty or different source object
    // never certifies the canonical Totals rules.
    internal sealed class OpeningTagRows
    {
        private readonly TagRules canonical=new();
        private bool any, sameObject=true, finished;
        internal void Observe(string? key,string? raw,bool same)
        {
            if(finished)throw new InvalidOperationException("Completed tag rows cannot be extended.");
            any=true; sameObject &= same;
            canonical.CaptureNativeRow(key,raw);
        }
        internal void Finish()=>finished=true;
        internal TagRules? VerifiedRules=>finished && any && sameObject ? canonical:null;
    }

    // One use, strictly within the existing native first-opening Snapshot.
    // No transaction-independent rule cache or writer permission crosses it.
    internal sealed class OpeningTags(SqlConnection connection,SqlTransaction transaction,long document)
    {
        private readonly OpeningTagRows rows=new();
        private bool begun,completed,consumed;
        private bool Owns(SqlConnection conn,SqlTransaction? tx,long contract)=>
            ReferenceEquals(connection,conn) && ReferenceEquals(transaction,tx) &&
            ReferenceEquals(transaction.Connection,connection) && transaction.IsolationLevel==IsolationLevel.Snapshot &&
            document>0 && contract==document;
        internal OpeningTagRows Begin(SqlConnection conn,SqlTransaction? tx,IReadOnlyList<long> contracts,int schema)
        {
            if(begun || schema!=32 || contracts.Count!=1 || !Owns(conn,tx,contracts[0]))
                throw new SqlWriteDependencyException("Native opening tag source owner changed.");
            begun=true; return rows;
        }
        internal void Complete()=>completed=begun;
        internal TagRules? TakeForTotals(SqlConnection conn,SqlTransaction tx,long contract)
        {
            if(!completed || consumed || !Owns(conn,tx,contract))return null;
            consumed=true;
            return rows.VerifiedRules;
        }
    }

    internal SqlKsReadModel(SqlConnection conn,SqlTransaction tx,long contract,
        IReadOnlyList<SqlServerActs.ActInfo> nativeActs)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(contract<=0 || nativeActs.Any(a=>a.ContractId!=contract || a.Id<=0 ||
            a.SourceName!="" || a.ExplicitKs3Group is not null || a.ExplicitKs3Date is not null ||
            a.PreviewKs3Group is not null || a.Ks3OrderGroup is not null || a.Ks3OrderIndex is not null) ||
            nativeActs.Select(a=>a.Id).Distinct().Count()!=nativeActs.Count)
            throw new SqlWriteDependencyException("Нет полного исходного финансового состава КС выбранного договора.");
        connection=conn; transaction=tx; selectedDocument=contract;
        documents.Add(contract,nativeActs.ToArray());
    }

    private void Require(SqlConnection conn,SqlTransaction? tx,long contract,int? schema)
    {
        if(!ReferenceEquals(conn,connection) || !ReferenceEquals(tx,transaction) ||
            !ReferenceEquals(transaction.Connection,connection) || transaction.IsolationLevel!=IsolationLevel.Snapshot ||
            contract!=selectedDocument || schema!=32)
            throw new SqlWriteDependencyException("Изменился исходный снимок финансов КС.");
    }

    internal List<SqlServerActs.ActInfo> ReadActs(SqlConnection conn,SqlTransaction? tx,long contract,int? schema,
        long[] ids,CancellationToken token)
    {
        Require(conn,tx,contract,schema);
        return ReadMissingDocuments(documents,ids,missing=>
            SqlServerActs.ActsOfDocuments(conn,missing,schema,token,tx),token);
    }

    // One canonical material/rounding reader for only the not-yet-observed
    // documents. The callback is the existing SQL batch, not a calculator.
    internal static List<SqlServerActs.ActInfo> ReadMissingDocuments(
        Dictionary<long,SqlServerActs.ActInfo[]> documents,long[] ids,
        Func<long[],IReadOnlyList<SqlServerActs.ActInfo>> read,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(ids.Any(id=>id<=0) || ids.Distinct().Count()!=ids.Length)
            throw new SqlWriteDependencyException("Недостоверный состав документов КС.");
        var missing=ids.Where(id=>!documents.ContainsKey(id)).ToArray();
        if(missing.Length!=0)
        {
            var allowed=missing.ToHashSet();
            var fresh=read(missing);
            if(fresh.Any(a=>!allowed.Contains(a.ContractId) || a.Id<=0) ||
                fresh.Select(a=>a.Id).Distinct().Count()!=fresh.Count)
                throw new SqlWriteDependencyException("Не подтверждён состав финансовых строк связанных КС.");
            var grouped=fresh.ToLookup(a=>a.ContractId);
            token.ThrowIfCancellationRequested();
            foreach(var id in missing)
                documents.Add(id,grouped[id].ToArray());
        }
        token.ThrowIfCancellationRequested();
        // Keep native ActInfo immutable and the list private. Scope.Read
        // attaches source captions and KS-3 overlays to a separate list.
        return ids.SelectMany(id=>documents[id]).ToList();
    }

    internal SqlServerKsContractScope.Scope? FindLegal(SqlConnection conn,SqlTransaction? tx,long contract,int? schema,
        bool requireOverview,bool membershipOnly,CancellationToken token)
    {
        Require(conn,tx,contract,schema);
        token.ThrowIfCancellationRequested();
        // Complete and legally reviewed financial rows also prove membership.
        // Never present a header-only membership projection as money.
        var source=legal ?? (membershipOnly?membership:null);
        return source is null ? null : CopyScope(source,legal is not null);
    }

    internal SqlServerKsContractScope.Scope RememberLegal(SqlServerKsContractScope.Scope scope,
        bool requireOverview,bool membershipOnly)
    {
        if(scope.SelectedDocumentId!=selectedDocument || requireOverview && scope.LegalAgreementId is null)
            throw new SqlWriteDependencyException("Изменился исходный владелец финансов КС.");
        if(requireOverview)
        {
            if(membershipOnly) membership=CopyScope(scope,false);
            else legal=CopyScope(scope,true);
        }
        return scope;
    }

    private static SqlServerKsContractScope.Scope CopyScope(SqlServerKsContractScope.Scope source,bool financial)=>
        source with {
            Documents=Array.AsReadOnly(source.Documents.ToArray()),
            Acts=financial?KsWorkspaceProjection.FreezeActRows(source.Acts):Array.AsReadOnly(source.Acts.ToArray()),
            ExplicitGroups=source.ExplicitGroups with {Groups=source.ExplicitGroups.Groups.Select(g=>
                g with {Members=g.Members.ToArray()}).ToArray()},
            OptionalDeductionsActIds=new HashSet<long>(source.OptionalDeductionsActIds)
        };
}

using System.Collections.ObjectModel;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // Prove the exact forward ticket and its unchanged native graph owner; neither a
    // matching cell label nor an ACK for an inverse/foreign owner is a continuation.
    internal long? AddressedPurchaseTarget(SqlFinancialGraphOriginal basis) =>
        !inverse && ReferenceEquals(basis,original) && addressedPurchase is {} proof &&
        basis.AddressedPurchases?.TryGetValue(proof.Position,out var admitted)==true && ReferenceEquals(admitted,proof) ? proof.Position : null;

    internal SqlWriteAppliedChange? OwnAddressedPurchase(SqlFinancialGraphOriginal basis,SqlWriteReceipt own,Guid session) =>
        !inverse && ReferenceEquals(basis,original) && addressedPurchase is {} proof &&
        basis.AddressedPurchases?.TryGetValue(proof.Position,out var admitted)==true && ReferenceEquals(admitted,proof)
            ? AddressedPurchaseEffect(proof,own,session) : null;

    // History retains the command's original graph pair, not the graph of subsequent
    // disjoint receipts. Only its exact native root may agree with the newer displayed
    // basis. Keep this proof separate from the forward FIFO and its revocable read lease.
    internal SqlWriteAppliedChange? OwnAddressedPurchaseInverse(SqlFinancialGraphOriginal basis,SqlWriteReceipt own,Guid session) =>
        inverse && basis.EstimateCells && basis.SummaryLink is null && basis.Graph.HasOtherContract &&
        basis.Identity==original.Identity && basis.FixtureNonce==original.FixtureNonce && addressedPurchase is {} proof &&
        basis.AddressedPurchases?.TryGetValue(proof.Position,out var admitted)==true &&
        admitted.SameNative(proof) && admitted.MatchesPublishedBasis(basis)
            ? AddressedPurchaseEffect(proof,own,session) : null;

    private SqlWriteAppliedChange? AddressedPurchaseEffect(AddressedPurchase proof,SqlWriteReceipt own,Guid session) =>
        OwnLiteralCompanyScalar(own,session,proof.Position,"purchase_price",allowForwardNull:true) is {} delta &&
        own.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) &&
        SqlLinkedFinancialGraph.IsExactCellChange(original.Graph,expected,new(delta.Target,delta.Before,delta.After)) ? delta : null;

    internal sealed record AddressedPurchaseSeries(SqlFinancialGraphOriginal Original,
        IReadOnlyDictionary<long,SqlWriteAppliedChange> Values,IReadOnlySet<Guid> Operations);

    internal static AddressedPurchaseSeries? ReadOwnAddressedPurchaseSeries(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal basis,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> writes,Guid session,CancellationToken token,bool history=false)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        return AfterOwnAddressedPurchases(basis,floor,page,writes,session,expected=>
            SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,basis.Identity.ContractId,token)==basis.Identity &&
            AddressedPurchase.ConfirmSeries(conn,tx,basis,expected,token),history);
    }

    internal static AddressedPurchaseSeries? AfterOwnAddressedPurchases(SqlFinancialGraphOriginal basis,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> writes,
        Guid session,Func<IReadOnlyDictionary<long,AddressedPurchase>,bool> confirmTerminal,bool history=false)
    {
        if ((history && writes.Count!=1) || !basis.EstimateCells || basis.SummaryLink is not null || basis.AddressedPurchases is not {} prior ||
            !basis.Graph.HasOtherContract || basis.Identity.ProtocolEpoch!=floor.ProtocolEpoch ||
            writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            !page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true)) return null;
        var values=new Dictionary<long,SqlWriteAppliedChange>(writes.Count);
        var expected=new Dictionary<long,AddressedPurchase>(writes.Count);
        foreach (var (adapter,receipt) in writes)
        {
            if (adapter is not SqlFinancialGraphCommand command ||
                (history ? command.OwnAddressedPurchaseInverse(basis,receipt,session) : command.OwnAddressedPurchase(basis,receipt,session))
                    is not {} value || !values.TryAdd(value.Target.Id,value)) return null;
            expected.Add(value.Target.Id,command.addressedPurchase!.Advance(command.expected));
        }
        // Keep the full estimate-cell owner, archive, group and foreign act-line admission.
        // On any mismatch the caller rereads its normal complete projection, never replays DML.
        if (!confirmTerminal(expected)) return null;
        var graph=basis.Graph;
        var proofs=new Dictionary<long,AddressedPurchase>(prior);
        foreach(var (id,value) in values)
        {
            graph=graph.ProjectCell(new(value.Target,value.Before,value.After));
            proofs[id]=expected[id];
        }
        return new(basis with {Graph=graph,AddressedPurchases=new ReadOnlyDictionary<long,AddressedPurchase>(proofs)},
            values,writes.Select(w=>w.Receipt.OperationId).ToHashSet());
    }

    internal sealed partial class AddressedPurchase
    {
        internal bool MatchesPublishedBasis(SqlFinancialGraphOriginal basis)=>Matches(basis);

        internal static bool ConfirmSeries(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal basis,
            IReadOnlyDictionary<long,AddressedPurchase> expected,CancellationToken token)
        {
            // Share the writer's exact native SELECT, including every negative dependency.
            // LiteralTermsSql also returns the linked headers and tags; don't use the ordinary
            // single-owner decoder (and don't silently ignore a missing or additional stage).
            using var cmd=Command(conn,tx,basis.Identity,null,write:false,positions:expected.Keys.ToArray());
            cmd.CommandText+="\n"+SqlLinkedFinancialGraph.LiteralTermsSql;
            cmd.Parameters.Add("@owner",System.Data.SqlDbType.BigInt).Value=basis.Identity.ContractId;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
            var seen=new HashSet<long>();
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                long id=SqlInteger.ReadInt64(reader,0);
                if (!expected.TryGetValue(id,out var post) || !seen.Add(id) ||
                    Decode(reader,basis.Identity,id) is not {} native ||
                    !post.SameNative(new(basis.Identity,basis.FixtureNonce,id,native))) return false;
            }
            if (seen.Count!=expected.Count) return false;
            // Under this complete guarded, own-only window no contract or tag member can
            // disappear without an intervening operation. Check the returned terms too;
            // price-only receipts cannot change a lock, stage, header or raw rules.
            var contracts=new HashSet<long>();
            var tags=new HashSet<long>();
            if (!ReadTerms(SqlWriteEntity.Contract,contracts) || !contracts.Contains(basis.Identity.ContractId) ||
                !ReadTerms(SqlWriteEntity.Tag,tags) || reader.NextResult()) return false;
            return contracts.Count>1 &&
                contracts.SetEquals(basis.Graph.Cells.Keys.Where(k=>k.Entity==SqlWriteEntity.Contract && k.Field=="object_id").Select(k=>k.Id)) &&
                tags.SetEquals(basis.Graph.Cells.Keys.Where(k=>k.Entity==SqlWriteEntity.Tag && k.Field=="key").Select(k=>k.Id)) && contracts.All(id=>
                basis.Graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,id,"material_tag_id"),out var tag) &&
                (tag.Value is null || tag.Value is long tagId && tags.Contains(tagId)));

            bool ReadTerms(SqlWriteEntity entity,HashSet<long> ids)
            {
                if (!reader.NextResult()) return false;
                while(reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    long id=SqlInteger.ReadInt64(reader,0);
                    if (!ids.Add(id)) return false;
                    for(int i=1;i<reader.FieldCount;i++)
                    {
                        if (!basis.Graph.Cells.TryGetValue(new(entity,id,reader.GetName(i)),out var old) ||
                            !reader.IsDBNull(i) && reader.GetFieldType(i)==typeof(string) &&
                                (old.Value is not string text || reader.GetChars(i,0,null,0,0)!=text.Length) ||
                            !old.MatchesNative(reader.IsDBNull(i)?null:reader.GetValue(i))) return false;
                    }
                }
                return true;
            }
        }
    }
}

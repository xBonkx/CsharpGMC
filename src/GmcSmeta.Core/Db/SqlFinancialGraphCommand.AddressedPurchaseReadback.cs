using System.Collections.ObjectModel;
using System.Data.Common;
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

    // The same native root and note baseline must belong to this immutable publication.
    // A note is not a financial graph cell; its exact typed value and owner stay separate.
    internal static bool AddressedNoteNative(SqlFinancialGraphOriginal basis,long id,SqlNoteWriteBaseline native) =>
        basis.EstimateCells && basis.SummaryLink is null && native.IsIndependentCompanyRootNote &&
        native.NoteOwner==basis.Identity && native.ProtocolEpoch==basis.Identity.ProtocolEpoch && native.PositionId==id &&
        native.ContractId==basis.Identity.ContractId && native.ObjectId==basis.Identity.ObjectId &&
        !basis.Graph.Cells.ContainsKey(new(SqlWriteEntity.Position,id,"note")) &&
        basis.AddressedPurchases?.TryGetValue(id,out var proof)==true && proof.MatchesNoteNative(basis,native);

    internal static long? AddressedNoteTarget(SqlFinancialGraphOriginal basis,SqlSchema32NoteCommand note,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline>? notes) => NoteTarget(basis,note,notes,AddressedNoteNative);

    private static long? NoteTarget(SqlFinancialGraphOriginal basis,SqlSchema32NoteCommand note,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline>? notes,Func<SqlFinancialGraphOriginal,long,SqlNoteWriteBaseline,bool> nativeMatches,string field="note") =>
        (field=="note"?note.IsDirectEstimateTextReadback:field=="cost_color"?note.IsDirectEstimateColor:
            field=="cost_note"&&note.IsSingleMaterialNote) && note.Nonce==basis.FixtureNonce && note.Intent.ProtocolEpoch==basis.Identity.ProtocolEpoch &&
        note.Intent.Changes is [var delta] && delta.Target is {Entity:SqlWriteEntity.Position} && delta.Target.Field==field &&
        notes?.TryGetValue(delta.Target.Id,out var native)==true && nativeMatches(basis,delta.Target.Id,native) &&
        delta.Expected.Equals(native.OriginalNote) && !delta.Expected.Equals(delta.Desired) &&
        native.Dependencies(requireInEstimate:true).Append(new SqlWriteExpectation(delta.Target,delta.Expected))
            .ToHashSet().SetEquals(note.Intent.Expectations) ? delta.Target.Id : null;

    internal static SqlWriteAppliedChange? OwnAddressedNote(SqlFinancialGraphOriginal basis,SqlSchema32NoteCommand note,
        SqlWriteReceipt own,Guid session,IReadOnlyDictionary<long,SqlNoteWriteBaseline>? notes) => OwnNote(basis,note,own,session,notes,AddressedNoteNative);

    private static SqlWriteAppliedChange? OwnNote(SqlFinancialGraphOriginal basis,SqlSchema32NoteCommand note,
        SqlWriteReceipt own,Guid session,IReadOnlyDictionary<long,SqlNoteWriteBaseline>? notes,
        Func<SqlFinancialGraphOriginal,long,SqlNoteWriteBaseline,bool> nativeMatches,string field="note") =>
        session!=Guid.Empty && note.Intent.ClientSessionId==session && own.ClientSessionId==session && own.GeneratedIdentity is null &&
        NoteTarget(basis,note,notes,nativeMatches,field) is long id && own.Changes is [var delta] &&
        MatchesRootNoteReadback(note,own,notes![id].WithConfirmedValue(delta.After)) ? delta : null;

    private static bool MatchesRootNoteReadback(SqlSchema32NoteCommand note,SqlWriteReceipt own,SqlNoteWriteBaseline native)=>
        native.Field is ("note" or "cost_color")?note.MatchesEstimateTextReadback(own,native):
        native.Field=="cost_note" && note.MatchesSingleMaterialNoteReadback(own,
            new Dictionary<(long,string),SqlNoteWriteBaseline>{{(native.PositionId,native.Field),native}});

    internal sealed record AddressedPurchaseSeries(SqlFinancialGraphOriginal Original,
        IReadOnlyDictionary<long,SqlWriteAppliedChange> Values,IReadOnlySet<Guid> Operations,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline>? Notes=null);

    internal static AddressedPurchaseSeries? ReadOwnAddressedPurchaseSeries(SqlConnection conn,SqlTransaction tx,
        SqlFinancialGraphOriginal basis,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> writes,Guid session,CancellationToken token,
        bool history=false,IReadOnlyDictionary<long,SqlNoteWriteBaseline>? notes=null)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        return AfterOwnAddressedPurchases(basis,floor,page,writes,session,expected=>
            // The sparse projection also requires the narrower section owner. Its query
            // implies the estimate-cell owner (which additionally permits numbered MAIN).
            // Verify that stricter, current owner once, before the native terminal proof.
            SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,basis.Identity.ContractId,token,renameAndOrder:true)==basis.Identity &&
            AddressedPurchase.ConfirmSeries(conn,tx,basis,expected,token),history,notes,
            ids=>SqlPlainPositionRead.ReadSchema32Notes(conn,tx,ids.Select(id=>(basis.Identity.ContractId,id)).ToArray(),token,
                field:"note",estimateScalarOnly:true));
    }

    // Shape only: the same typed note, exact original and receipt are proved
    // below. Do not treat other text fields or an arbitrary note series as a
    // financial readback capability.
    internal static bool IsSingleAddressedNoteReadback(IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> writes) =>
        writes is [(SqlSchema32NoteCommand {IsDirectEstimateTextReadback:true} note,_)] &&
        note.Intent.Changes[0].Target.Field=="note";

    private static bool UnsignedLinkedNoteBasis(SqlFinancialGraphOriginal basis)
    {
        var graph=basis.Graph;
        bool Is(SqlWriteEntity entity,long id,string field,object? value)=>
            graph.Cells.TryGetValue(new(entity,id,field),out var actual) && actual.MatchesNative(value);
        if(graph.OwnerId!=basis.Identity.ContractId || !Is(SqlWriteEntity.Object,basis.Identity.ObjectId,"archived",false) ||
            graph.Cells.Keys.Any(k=>k.Entity is SqlWriteEntity.Act or SqlWriteEntity.ActLine))return false;
        var contracts=graph.Cells.Keys.Where(k=>k.Entity==SqlWriteEntity.Contract).Select(k=>k.Id).ToHashSet();
        return contracts.Count>1 && contracts.Contains(graph.OwnerId) && contracts.All(id=>
            Is(SqlWriteEntity.Contract,id,"object_id",basis.Identity.ObjectId) &&
            Is(SqlWriteEntity.Contract,id,"kind","kp") && Is(SqlWriteEntity.Contract,id,"locked",false) &&
            Is(SqlWriteEntity.Contract,id,"stage_of",id==graph.OwnerId?null:graph.OwnerId));
    }

    internal static AddressedPurchaseSeries? AfterOwnAddressedPurchases(SqlFinancialGraphOriginal basis,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,IReadOnlyList<(ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)> writes,
        Guid session,Func<IReadOnlyDictionary<long,AddressedPurchase>,bool> confirmTerminal,bool history=false,
        IReadOnlyDictionary<long,SqlNoteWriteBaseline>? notes=null,
        Func<IReadOnlyCollection<long>,IReadOnlyList<SqlNoteWriteBaseline>>? readNotes=null)
    {
        bool noteOnly=IsSingleAddressedNoteReadback(writes);
        if ((history && writes.Count!=1) || !basis.EstimateCells || basis.SummaryLink is not null || basis.AddressedPurchases is not {} prior ||
            !basis.Graph.HasOtherContract || basis.Identity.ProtocolEpoch!=floor.ProtocolEpoch || noteOnly && !UnsignedLinkedNoteBasis(basis) ||
            writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            !page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true)) return null;
        var values=new Dictionary<long,SqlWriteAppliedChange>(writes.Count);
        var expected=new Dictionary<long,AddressedPurchase>(writes.Count);
        var noteWrites=new Dictionary<long,(SqlSchema32NoteCommand Command,SqlWriteReceipt Receipt)>();
        var ids=new HashSet<long>();
        foreach (var (adapter,receipt) in writes)
        {
            if(adapter is SqlFinancialGraphCommand command &&
                (history ? command.OwnAddressedPurchaseInverse(basis,receipt,session) : command.OwnAddressedPurchase(basis,receipt,session)) is {} value &&
                ids.Add(value.Target.Id))
            {
                values.Add(value.Target.Id,value);
                expected.Add(value.Target.Id,command.addressedPurchase!.Advance(command.expected));
            }
            else if ((!history || noteOnly) && adapter is SqlSchema32NoteCommand note && OwnAddressedNote(basis,note,receipt,session,notes) is {} text &&
                ids.Add(text.Target.Id))
                noteWrites.Add(text.Target.Id,(note,receipt));
            else return null;
        }
        // For a singleton note (including own Undo/Redo), reread its existing
        // native root/absence proof AND the complete linked header/tag set.
        // The separate note postimage must agree before the unchanged graph
        // can advance its cursor; mixed history and note-only series stay out.
        if (noteOnly && noteWrites.Count==1)
        {
            var id=noteWrites.Keys.Single();
            expected.Add(id,prior[id]);
        }
        if (values.Count==0 && !noteOnly || noteWrites.Count!=0 && readNotes is null || !confirmTerminal(expected)) return null;
        Dictionary<long,SqlNoteWriteBaseline>? freshNotes=null;
        if(noteWrites.Count!=0)
        {
            freshNotes=new(noteWrites.Count);
            foreach(var native in readNotes!(noteWrites.Keys.ToArray()))
                if(!noteWrites.TryGetValue(native.PositionId,out var ticket) || !freshNotes.TryAdd(native.PositionId,native) ||
                    !AddressedNoteNative(basis,native.PositionId,native) || !ticket.Command.MatchesEstimateTextReadback(ticket.Receipt,native))
                    return null;
            if(freshNotes.Count!=noteWrites.Count) return null;
        }
        // Only after BOTH native readers prove the original, complete guarded window
        // may its worker advance the displayed graph or any note original. No replay.
        IReadOnlyDictionary<long,SqlNoteWriteBaseline>? verifiedNotes=freshNotes is null?null:new ReadOnlyDictionary<long,SqlNoteWriteBaseline>(freshNotes);
        var operations=writes.Select(w=>w.Receipt.OperationId).ToHashSet();
        if(noteOnly)return new(basis,values,operations,verifiedNotes);
        var graph=basis.Graph;
        var proofs=new Dictionary<long,AddressedPurchase>(prior);
        foreach(var (id,value) in values)
        {
            // The singleton forward command's exact edge from this displayed basis
            // was checked by OwnAddressedPurchase and the native root/linked terms.
            // Never reuse an inverse/series graph: it may omit intervening edits.
            graph=!history && writes is [(SqlFinancialGraphCommand single,_)] ? single.expected :
                graph.ProjectCell(new(value.Target,value.Before,value.After));
            proofs[id]=expected[id];
        }
        return new(basis with {Graph=graph,AddressedPurchases=new ReadOnlyDictionary<long,AddressedPurchase>(proofs)},
            values,operations,verifiedNotes);
    }

    internal sealed partial class AddressedPurchase
    {
        internal bool MatchesPublishedBasis(SqlFinancialGraphOriginal basis)=>Matches(basis);

        internal bool MatchesNoteNative(SqlFinancialGraphOriginal basis,SqlNoteWriteBaseline note) =>
            Matches(basis) && Position==note.PositionId && native[Target("system_id")].MatchesNative(note.SystemId) &&
            native[Target("name")].Equals(note.Name) && native[Target("unit")].Equals(note.Unit) &&
            native[Target("catalog_item_id")].Equals(note.CatalogId) &&
            (native[new(SqlWriteEntity.Contract,note.ContractId,"name")].Value as string??"")==note.ContractName &&
            (native[new(SqlWriteEntity.System,note.SystemId,"name")].Value as string??"")==note.SystemName;

        internal static bool ConfirmSeries(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal basis,
            IReadOnlyDictionary<long,AddressedPurchase> expected,CancellationToken token)
        {
            using var cmd=SeriesCommand(conn,tx,basis,expected.Keys.ToArray());
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
            return MatchesSeriesTerms(reader,basis,expected,token) && !reader.NextResult();
        }

        // Both readers start with the same native root/absence and linked
        // header/tag sets. A fixed sale appends its own native evidence.
        internal static SqlCommand SeriesCommand(SqlConnection conn,SqlTransaction tx,SqlFinancialGraphOriginal basis,
            IReadOnlyList<long> positions,bool fixedSaleOperands=false)
        {
            var cmd=Command(conn,tx,basis.Identity,null,write:false,positions:positions,fixedSaleOperands:fixedSaleOperands);
            cmd.CommandText+="\n"+SqlLinkedFinancialGraph.LiteralTermsSql;
            cmd.Parameters.Add("@owner",System.Data.SqlDbType.BigInt).Value=basis.Identity.ContractId;
            return cmd;
        }

        internal static bool MatchesSeriesTerms(DbDataReader reader,SqlFinancialGraphOriginal basis,
            IReadOnlyDictionary<long,AddressedPurchase> expected,CancellationToken token,
            IReadOnlyDictionary<long,AddressedLinkedSale>? fixedSales=null)
        {
            if(reader.FieldCount!=(fixedSales is null?13:16))return false;
            var budget=fixedSales is null?null:new SqlFeedProjectionBudget();
            var seen=new HashSet<long>();
            while(reader.Read())
            {
                token.ThrowIfCancellationRequested();
                long id=SqlInteger.ReadInt64(reader,0);
                if (!expected.TryGetValue(id,out var post) || !seen.Add(id) ||
                    Decode(reader,basis.Identity,id) is not {} native ||
                    !post.SameNative(new(basis.Identity,basis.FixtureNonce,id,native)) ||
                    fixedSales is not null && (!fixedSales.TryGetValue(id,out var sale) ||
                        !sale.MatchesRootOperands(reader,budget!,13))) return false;
            }
            if (seen.Count!=expected.Count) return false;
            // Under this complete guarded, own-only window no contract or tag member can
            // disappear without an intervening operation. Check the returned terms too;
            // price-only receipts cannot change a lock, stage, header or raw rules.
            var contracts=new HashSet<long>();
            var tags=new HashSet<long>();
            if (!ReadTerms(SqlWriteEntity.Contract,contracts) || !contracts.Contains(basis.Identity.ContractId) ||
                !ReadTerms(SqlWriteEntity.Tag,tags)) return false;
            return contracts.Count>1 &&
                basis.Graph.MatchesMemberIds(SqlWriteEntity.Contract,"object_id",contracts) &&
                basis.Graph.MatchesMemberIds(SqlWriteEntity.Tag,"key",tags) && contracts.All(id=>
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

using System.Data;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlAreaBySystemCommand
{
    // A shared SQL login alone cannot authenticate detached history.
    private const string CapturePrincipalSql = """
        SET @areaOwner=CASE WHEN SUSER_SID()=SUSER_SID(ORIGINAL_LOGIN()) THEN
            CASE CONVERT(nvarchar(40),CONNECTIONPROPERTY('auth_scheme'))
                WHEN N'NTLM' THEN '' WHEN N'KERBEROS' THEN '' WHEN N'SQL' THEN 'session:' END
            + CONVERT(varchar(170),SUSER_SID(),2) END;
        """;

    private static bool MayResolve(Inspection observed, Guid session, AreaLocator key) =>
        session!=Guid.Empty && observed.Principal is { Length: >0 } owner &&
        (key.Session==session || !owner.StartsWith("session:",StringComparison.Ordinal));

    // Only a locator: possessing/copying this text does not grant ownership. The
    // resolved journal request must reproduce its fingerprint with the CURRENT native SID.
    internal sealed record AreaLocator(Guid Operation, Guid Session, string Hash, int Bytes,
        string? BeforeHash=null,int? Group=null,long? Section=null,Guid? Prior=null)
    {
        internal static AreaLocator From(SqlWriteIntent intent, int bytes) =>
            new(intent.OperationId,intent.ClientSessionId,intent.RequestFingerprint,bytes);
        public override string ToString()
        {
            var basic=FormattableString.Invariant($"{Operation:N}/{Session:N}/{Hash}/{Bytes}");
            // Four-part markers from the first V2 collapse remain valid.
            return BeforeHash is null ? basic :
                basic+FormattableString.Invariant($"/{BeforeHash}/{Group??-1}/{Section??0}/{Prior??Guid.Empty:N}");
        }

        internal static AreaLocator? Find(Inspection current)
        {
            if (current.Image.Snapshot.Rows("contract").Single()["m2_mode"] is not ("sys" or "all" or "sys_rect" or "all_rect")) return null;
            AreaLocator? found=null;
            foreach (var row in current.Image.Snapshot.Rows("positions"))
            {
                if (row["parent_id"] is not null || row["extra_json"] is not string { Length: >0 and <2048 } raw ||
                    !Area.IsSummary(raw))continue;
                using var json=JsonDocument.Parse(raw);
                if (!json.RootElement.TryGetProperty("m2_source",out var field) || field.ValueKind!=JsonValueKind.String)
                    return null; // No mixing unrelated/legacy group origins.
                var text=field.GetString()!;
                var key=Parse(text);
                if(key is null || found is not null && key!=found)return null;
                found=key;
            }
            return found;
        }

        private static bool HashText(string s)=>s.Length==64 && s.All(char.IsAsciiHexDigitUpper);

        internal static AreaLocator? Parse(string text)
        {
            var parts=text.Split('/');
            if (parts.Length is not (4 or 8) ||
                !Guid.TryParseExact(parts[0],"N",out var operation) || operation==Guid.Empty ||
                !Guid.TryParseExact(parts[1],"N",out var session) || session==Guid.Empty || !HashText(parts[2]) ||
                !int.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out var size) ||
                size is <=0 or >SqlWriteBinaryCodec.MaxPayloadBytes)return null;
            var result=new AreaLocator(operation,session,parts[2],size);
            if(parts.Length==8)
            {
                if(!HashText(parts[4]) || !int.TryParse(parts[5],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var group) ||
                    group< -1 || group>=AreaCollapsePlan.MaxPositions ||
                    !long.TryParse(parts[6],NumberStyles.None,CultureInfo.InvariantCulture,out var section) ||
                    section<0 || !Guid.TryParseExact(parts[7],"N",out var prior))return null;
                result=result with{BeforeHash=parts[4],Group=group<0?null:group,Section=section==0?null:section,
                    Prior=prior==Guid.Empty?null:prior};
            }
            return text==result.ToString()?result:null;
        }
    }

    internal sealed class ReopenedSource
    {
        private readonly string nonce;
        private readonly Original original;
        private readonly ProtectedOriginal protectedOriginal;
        private readonly SqlWriteGeneratedIds.RequestIdentity source;
        private readonly long[] logicalIds;
        private readonly int[] expanded;
        private readonly Guid visitSession;
        private ReopenedSource(string nonce,Original original,ProtectedOriginal proof,SqlWriteGeneratedIds.RequestIdentity source,
            long[] ids,int[] expanded,Guid visitSession) =>
            (this.nonce,this.original,protectedOriginal,this.source,logicalIds,this.expanded,this.visitSession)=
            (nonce,original,proof,source,ids,expanded,visitSession);

        // Membership only. Live financial/edge checks and inverse availability
        // are independent prerequisites for dispatch.
        internal sealed record Removal(long Section,long Summary,IReadOnlyList<long> Children,
            CellWriteBaseline Deleted,SqlWriteGeneratedIds.RequestIdentity Origin,Original Basis);

        internal static Removal? ResolveRemoval(string nonce,Inspection observed,Guid session,long summary,
            Func<SqlWriteGeneratedIds.RequestIdentity,int,byte[]?> readCommitted)
        {
            if(session==Guid.Empty || string.IsNullOrEmpty(observed.Principal) ||
                AreaLocator.Find(observed) is not { BeforeHash:null, Group:null, Section:null, Prior:null } key || key.Session!=session)
                return null;
            var request=new SqlWriteGeneratedIds.RequestIdentity(key.Operation,session,observed.Identity.ProtocolEpoch,key.Hash);
            // Require BOTH journal persistence and reconstruction with the current
            // principal. Explicit Expand alone intentionally accepts peer receipts.
            if(readCommitted(request,key.Bytes) is not {} bytes ||
                RecoverSource(nonce,observed,session,key,bytes) is not {} own ||
                own.original.NewWholeSystemOrder is null || own.expanded.Length!=0 ||
                own.original.Groups.Count!=1 || own.logicalIds.Length!=2 || own.logicalIds[0]!=summary)
                return null;
            var children=own.original.Groups[0].Rows.Select(row=>row.Id).ToArray();
            var ids=children.ToHashSet();
            var before=own.original.Image;
            var snapshot=before.Snapshot;
            var tables=snapshot.TableNames.ToDictionary(t=>t,t=>snapshot.Rows(t).ToList());
            if(tables["positions"].RemoveAll(row=>ids.Contains(SqlInteger.RequireInt64(row["id"])))!=children.Length)
                return null;
            return new(own.logicalIds[1],summary,Array.AsReadOnly(children),
                new(new UndoSnapshot(snapshot.ContractId,tables),before.Context),request,own.original);
        }

        internal bool CanExpand(Guid session,long? summary)
        {
            if (session==Guid.Empty || session!=visitSession) return false;
            if (summary is null) return expanded.Length<original.Groups.Count;
            var index=Array.IndexOf(logicalIds,summary.Value,0,original.Groups.Count);
            return index>=0 && Array.IndexOf(expanded,index)<0;
        }

        internal SqlAreaBySystemCommand Prepare(Guid operation,Guid session,long? summary)
        {
            if (!CanExpand(session,summary) || operation==source.OperationId)
                throw new SqlWriteDependencyException("Выбранная строка не принадлежит подтверждённой свёртке.");
            int? index=summary is long id && original.Groups.Count>1 ?
                Array.IndexOf(logicalIds,id,0,original.Groups.Count) : null;
            // A new explicit action in the NEW session. Its own Undo is tracked
            // normally; the earlier operation is never inserted into local history.
            return new(nonce,original,operation,session,new(source,logicalIds),
                index,previouslyExpanded:expanded,retainedOriginal:protectedOriginal);
        }

        internal void CheckEdges(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            if (!original.NewWholeSystemOrder.HasValue) return;
            if (!Original.SupportsWholeCreation(conn,tx,token))
                throw new SqlWriteDependencyException("Не подтверждена схема собственного раздела м².");
            VerifyWholeEdges(conn,tx,logicalIds,expanded,token);
        }

        internal static ReopenedSource? RequireExact(string nonce,Original original,Inspection observed,
            Guid session,AreaLocator key,byte[] payload,long[] ids,int[] expanded,string beforeHash,
            SqlWriteGeneratedIds.RequestIdentity? committed)
        {
            if(key.Group is int group && (group<0 || group>=original.Groups.Count))return null;
            var proof=ProtectedOriginal.Capture(original,beforeHash,ids.Length);
            // An explicit expansion can use a peer's immutable SQL receipt. Its
            // operation is never replayed. The new intent uses the visiting SID.
            // Detached bytes have no such authority and require the original SID.
            SqlWriteGeneratedIds.RequestIdentity request;
            if (committed is {} journal) request=journal;
            else
            {
                var expected=BuildIntent(original,key.Operation,key.Session,false,key.Group,key.Section,
                    key.BeforeHash??beforeHash,proof.Digest,key.Prior);
                if(expected.RequestFingerprint!=key.Hash)return null;
                request=new(expected);
            }
            var creates=original.NewWholeSystemOrder.HasValue;
            var wire=proof.Decode(payload,request,nonce,ids.Length,creates);
            long[] logical=creates?[..wire.Skip(1),wire[0]]:wire;
            if(!logical.SequenceEqual(ids))return null;
            var marked=original.WithMarker(key.ToString());
            if(!Original.MatchesImage(marked.ProjectExpanded(ids,expanded),observed.Image))return null;
            return new(nonce,marked,proof,request,ids,expanded,session);
        }
    }

    internal static ReopenedSource? ReadReopenedSource(SqlConnection conn,SqlTransaction tx,string nonce,
        Inspection observed,Guid session,CancellationToken token)
    {
        if (tx.IsolationLevel!=IsolationLevel.Snapshot) return null;
        var recovered=ResolveCommittedArea(nonce,observed,session,
            (identity,size)=>SqlWriteGeneratedIds.ReadPayload(conn,tx,identity,size,token));
        recovered?.CheckEdges(conn,tx,token);
        return recovered;
    }

    // Only the exact successful SQL row qualifies. ApplyCore re-reads the
    // same evidence and checks current document, principal and deletion edges.
    internal static ReopenedSource? ResolveCommittedArea(string nonce, Inspection observed, Guid session,
        Func<SqlWriteGeneratedIds.RequestIdentity,int,byte[]?> readCommitted)
    {
        if (session==Guid.Empty || string.IsNullOrEmpty(observed.Principal) ||
            AreaLocator.Find(observed) is not {} key) return null;
        var request=new SqlWriteGeneratedIds.RequestIdentity(key.Operation,key.Session,observed.Identity.ProtocolEpoch,key.Hash);
        var bytes=readCommitted(request,key.Bytes);
        return bytes is null ? null : RecoverSourceCore(nonce,observed,session,key,bytes,request);
    }

    // Rebuild ONLY the fields that the native collapse changed. All other
    // columns come from this same Snapshot; the original fingerprint,
    // the request identity, immutable V2 bytes AND exact postimage must
    // agree. Never reverse-engineer JSON from its normalized collapsed form.
    internal static ReopenedSource? RecoverSource(string nonce, Inspection observed, Guid session,
        AreaLocator key, byte[] payload) =>
        MayResolve(observed,session,key) ? RecoverSourceCore(nonce,observed,session,key,payload,null) : null;

    private static ReopenedSource? RecoverSourceCore(string nonce,Inspection observed,Guid session,
        AreaLocator key,byte[] payload,SqlWriteGeneratedIds.RequestIdentity? committed)
    {
        if (payload.Length!=key.Bytes ||
            payload.Length>SqlWriteBinaryCodec.MaxPayloadBytes) return null;
        using var stream=new MemoryStream(payload,writable:false);
        using var read=new BinaryReader(stream);
        if (read.ReadInt32()!=2) return null;
        var wireSize=read.ReadInt32();
        if (wireSize<=0 || wireSize>stream.Length-stream.Position) return null;
        var envelope=read.ReadBytes(wireSize);
        if (read.ReadInt64()!=observed.Identity.ContractId || read.ReadInt64()!=observed.Identity.ObjectId) return null;
        var beforeHash=SqlWriteBinaryCodec.Text(read,64);
        var mode=SqlWriteBinaryCodec.Text(read,16);
        if (mode is not ("sys" or "all" or "sys_rect" or "all_rect") ||
            !Equals(observed.Image.Snapshot.Rows("contract").Single()["m2_mode"],mode)) return null;
        var existing=SqlWriteBinaryCodec.Scalar(read).Value;
        if (existing is not (null or long)) return null;
        var newOrder=SqlWriteBinaryCodec.Scalar(read).Value;
        if (newOrder is not (null or int) || existing is not null && newOrder is not null ||
            (mode is "all" or "all_rect") != (existing is not null || newOrder is not null)) return null;
        var groups=SqlWriteBinaryCodec.ReadJournalCount(read,1);
        if (groups is <1 or >AreaCollapsePlan.MaxPositions) return null;
        var creates=newOrder is not null;
        var identity=new SqlWriteGeneratedIds.RequestIdentity(key.Operation,key.Session,observed.Identity.ProtocolEpoch,key.Hash);
        var wire=SqlWriteGeneratedIds.Decode(envelope,identity,nonce,groups+(creates?1:0),creates);
        long[] ids=creates?[..wire.Skip(1),wire[0]]:wire;
        var summaries=ids.Take(groups).ToHashSet();
        var rows=observed.Image.Snapshot.Rows("positions").ToDictionary(r=>SqlInteger.RequireInt64(r["id"]));
        var expanded=Enumerable.Range(0,groups).Where(i=>!rows.ContainsKey(ids[i])).ToArray();
        if (expanded.Length==groups) return null;
        var touched=new HashSet<long>();
        for (var i=0;i<groups;i++)
        {
            if (SqlWriteBinaryCodec.Scalar(read).Value is not (null or long)) return null;
            _=SqlWriteBinaryCodec.Text(read); // checked against canonical groups by the round-trip below
            _=SqlWriteBinaryCodec.Text(read);
            var count=SqlWriteBinaryCodec.ReadJournalCount(read,2*sizeof(long)+sizeof(int)+1);
            if (count<=0 || count>AreaCollapsePlan.MaxPositions-touched.Count) return null;
            for(var j=0;j<count;j++)
            {
                var id=read.ReadInt64();
                var home=read.ReadInt64();
                var order=read.ReadInt32();
                var raw=SqlWriteBinaryCodec.Scalar(read).Value;
                if (raw is not (null or string) || summaries.Contains(id) || !touched.Add(id) || !rows.TryGetValue(id,out var row)) return null;
                rows[id]=new(row,StringComparer.Ordinal) { ["parent_id"]=null,["system_id"]=home,["order"]=order,["extra_json"]=raw };
            }
        }
        if (stream.Position!=stream.Length) return null;
        var basis=observed.Image.Snapshot;
        var tables=basis.TableNames.ToDictionary(t=>t,t=>basis.Rows(t).ToList());
        // Exclude only the generated section from the reconstructed before-image.
        // A pre-existing destination, including one with the same title, stays in it.
        if (creates && tables["systems"].RemoveAll(row=>SqlInteger.RequireInt64(row["id"])==ids[^1] &&
            Equals(row["order"],newOrder) && Equals(row["name"],Area.AllSystems))!=1) return null;
        tables["positions"]=rows.Where(p=>!summaries.Contains(p.Key)).OrderBy(p=>p.Key).Select(p=>p.Value).ToList();
        tables["contract"]=[new(basis.Rows("contract").Single(),StringComparer.Ordinal){["m2_mode"]=""}];
        var image=new CellWriteBaseline(new UndoSnapshot(basis.ContractId,tables),observed.Image.Context);
        if (image.DocumentFingerprintV1()!=beforeHash) return null;
        var seed=new Original(observed.Identity,image,()=>creates,observed.Principal);
        var selected=mode switch { "all"=>seed.WholeVariant, "sys_rect"=>seed.RectangularVariant,
            "all_rect"=>seed.WholeRectangularVariant, _=>seed };
        if (selected is null || !Equals(selected.ExistingWholeSystemId,existing) ||
            !Equals(selected.NewWholeSystemOrder,newOrder)) return null;
        return ReopenedSource.RequireExact(nonce,selected,observed,session,key,payload,ids,expanded,beforeHash,committed);
    }
}

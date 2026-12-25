using System.Data;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlAreaBySystemCommand
{
    // A personal Windows SQL principal survives a restart. A SQL login may
    // be shared, so its native SID is valid only WITH the original live session.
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
    internal sealed record AreaLocator(Guid Operation, Guid Session, string Hash, int Bytes)
    {
        internal static AreaLocator From(SqlWriteIntent intent, int bytes) =>
            new(intent.OperationId,intent.ClientSessionId,intent.RequestFingerprint,bytes);
        public override string ToString() => FormattableString.Invariant($"{Operation:N}/{Session:N}/{Hash}/{Bytes}");

        internal static AreaLocator? Find(Inspection current)
        {
            if (current.Image.Snapshot.Rows("contract").Single()["m2_mode"] is not ("sys" or "all" or "sys_rect" or "all_rect")) return null;
            foreach (var row in current.Image.Snapshot.Rows("positions"))
            {
                if (row["parent_id"] is not null || row["extra_json"] is not string { Length: > 0 and < 2048 } raw ||
                    !raw.Contains("\"m2_source\"",StringComparison.Ordinal) || !Area.IsSummary(raw)) continue;
                using var json=JsonDocument.Parse(raw);
                if (!json.RootElement.TryGetProperty("m2_source",out var field) || field.ValueKind!=JsonValueKind.String) continue;
                var text=field.GetString()!;
                var parts=text.Split('/');
                if (parts.Length!=4 || !Guid.TryParseExact(parts[0],"N",out var operation) || operation==Guid.Empty ||
                    !Guid.TryParseExact(parts[1],"N",out var session) || session==Guid.Empty ||
                    parts[2].Length!=64 || parts[2].Any(c=>!char.IsAsciiHexDigitUpper(c)) ||
                    !int.TryParse(parts[3],NumberStyles.None,CultureInfo.InvariantCulture,out var size) ||
                    size is <=0 or > SqlWriteBinaryCodec.MaxPayloadBytes) return null;
                var result=new AreaLocator(operation,session,parts[2],size);
                return text==result.ToString()?result:null;
            }
            return null;
        }
    }

    internal sealed class ReopenedSource
    {
        private readonly SqlAreaBySystemCommand source;
        private readonly long[] logicalIds;
        private readonly int[] expanded;
        private readonly Guid visitSession;
        internal ReopenedSource(SqlAreaBySystemCommand source,long[] ids,int[] expanded,Guid visitSession) =>
            (this.source,logicalIds,this.expanded,this.visitSession)=(source,ids,expanded,visitSession);

        internal bool CanExpand(Guid session,long? summary)
        {
            if (session==Guid.Empty || session!=visitSession) return false;
            if (summary is null) return expanded.Length<source.original.Groups.Count;
            var index=Array.IndexOf(logicalIds,summary.Value,0,source.original.Groups.Count);
            return index>=0 && Array.IndexOf(expanded,index)<0;
        }

        internal SqlAreaBySystemCommand Prepare(Guid operation,Guid session,long? summary)
        {
            if (!CanExpand(session,summary) || operation==source.Intent.OperationId)
                throw new SqlWriteDependencyException("Выбранная строка не принадлежит подтверждённой свёртке.");
            int? index=summary is long id && source.original.Groups.Count>1 ?
                Array.IndexOf(logicalIds,id,0,source.original.Groups.Count) : null;
            // A new explicit action in the NEW session. Its own Undo is tracked
            // normally; the earlier operation is never inserted into local history.
            return new(source.FixtureNonce,source.original,operation,session,new(new(source.Intent),logicalIds),
                index,previouslyExpanded:expanded,retainedOriginal:source.protectedOriginal);
        }

        internal void CheckEdges(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            if (!source.CreatesWhole) return;
            if (!Original.SupportsWholeCreation(conn,tx,token))
                throw new SqlWriteDependencyException("Не подтверждена схема собственного раздела м².");
            source.VerifyWholeEdges(conn,tx,logicalIds,expanded,token);
        }
    }

    internal static ReopenedSource? ReadReopenedSource(SqlConnection conn,SqlTransaction tx,string nonce,
        Inspection observed,Guid session,CancellationToken token)
    {
        if (tx.IsolationLevel!=IsolationLevel.Snapshot || AreaLocator.Find(observed) is not { } key ||
            !MayResolve(observed,session,key)) return null;
        var identity=new SqlWriteGeneratedIds.RequestIdentity(key.Operation,key.Session,observed.Identity.ProtocolEpoch,key.Hash);
        var bytes=SqlWriteGeneratedIds.ReadPayload(conn,tx,identity,key.Bytes,token);
        if (bytes is null) return null;
        var recovered=RecoverSource(nonce,observed,session,key,bytes);
        recovered?.CheckEdges(conn,tx,token);
        return recovered;
    }

    // Rebuild ONLY the fields that the native collapse changed. All other
    // columns come from this same Snapshot; both full fingerprints, the
    // reconstructed request, the immutable V2 bytes AND exact postimage must
    // agree. Never reverse-engineer JSON from its normalized collapsed form.
    internal static ReopenedSource? RecoverSource(string nonce, Inspection observed, Guid session,
        AreaLocator key, byte[] payload)
    {
        if (!MayResolve(observed,session,key) || payload.Length!=key.Bytes ||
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
        if (SqlWriteBinaryCodec.Scalar(read).Value is not (null or long)) return null;
        var newOrder=SqlWriteBinaryCodec.Scalar(read).Value;
        if (newOrder is not (null or int)) return null;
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
        if (creates && tables["systems"].RemoveAll(row=>SqlInteger.RequireInt64(row["id"])==ids[^1])!=1) return null;
        tables["positions"]=rows.Where(p=>!summaries.Contains(p.Key)).OrderBy(p=>p.Key).Select(p=>p.Value).ToList();
        tables["contract"]=[new(basis.Rows("contract").Single(),StringComparer.Ordinal){["m2_mode"]=""}];
        var image=new CellWriteBaseline(new UndoSnapshot(basis.ContractId,tables),observed.Image.Context);
        if (image.DocumentFingerprintV1()!=beforeHash) return null;
        var seed=new Original(observed.Identity,image,()=>creates,observed.Principal);
        var selected=mode switch { "all"=>seed.WholeVariant, "sys_rect"=>seed.RectangularVariant,
            "all_rect"=>seed.WholeRectangularVariant, _=>seed };
        if (selected is null) return null;
        var source=Prepare(nonce,selected,key.Operation,key.Session);
        if (source.Intent.RequestFingerprint!=key.Hash || source.original.SourceMarker!=key.ToString() ||
            !source.ReadOwnIds(payload,identity).SequenceEqual(ids) ||
            !Original.MatchesImage(source.original.ProjectExpanded(ids,expanded),observed.Image)) return null;
        return new(source,ids,expanded,session);
    }
}

using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Full native witness of the new KP only. Do not compare it to source data after
// commit. No business or history JSON is kept in the journal: typed IDs and a digest.
internal static class SqlKpCopyDestinationProof
{
    private const string GraphSql = """
            SELECT c.id AS witness_id,c.* FROM dbo.contracts c WITH (FORCESEEK) WHERE c.id=@target AND c.object_id=@owner;
            SELECT bounded.* FROM (
              SELECT TOP(@systems) s.id AS witness_id,s.* FROM dbo.systems s WITH (FORCESEEK) WHERE s.contract_id=@target
            ) bounded ORDER BY bounded.witness_id;
            SELECT bounded.* FROM (
              SELECT TOP(@positions) p.id AS witness_id,p.* FROM (
                  SELECT TOP(@systems) id FROM dbo.systems WITH (FORCESEEK) WHERE contract_id=@target
              ) sy JOIN dbo.positions p WITH (FORCESEEK) ON p.system_id=sy.id
            ) bounded ORDER BY bounded.witness_id OPTION (FORCE ORDER, LOOP JOIN);
            """;

    internal static string Read(SqlConnection conn, SqlTransaction tx, long owner, SqlKpCopyReceiptMap map) =>
        ReadGraph(conn,tx,owner,map.TargetId,GraphSql,reader=>ReadDigest(reader,map,default));

    // The map and complete destination witness are two independent results in
    // one serializable command. After the journal, read the actual map again,
    // but certify the very same original destination IDs as before the journal.
    internal static SqlKpCopyReceiptMap CaptureWithProof(SqlConnection conn,SqlTransaction tx,long owner,
        long source,long target,SqlKpCopyReceiptMap? beforeJournal=null)
    {
        if(beforeJournal is not null && (beforeJournal.SourceId!=source || beforeJournal.TargetId!=target))
            throw Changed();
        return ReadGraph(conn,tx,owner,target,SqlKpCopyReceiptMap.CaptureSql+"\n"+GraphSql,
            reader=>ReadCaptureWithProof(reader,source,target,beforeJournal));
    }

    internal static SqlKpCopyReceiptMap ReadCaptureWithProof(DbDataReader reader,long source,long target,
        SqlKpCopyReceiptMap? beforeJournal=null)
    {
        var actual=SqlKpCopyReceiptMap.ReadCapture(reader,source,target);
        if(!reader.NextResult()) throw Changed();
        return actual.WithDestinationProof(ReadDigest(reader,beforeJournal??actual,default));
    }

    private static T ReadGraph<T>(SqlConnection conn,SqlTransaction tx,long owner,long target,string sql,
        Func<DbDataReader,T> read)
    {
        if (!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.Serializable)
            throw Changed();
        using var cmd=new SqlCommand(sql,conn,tx) { CommandTimeout=30 };
        cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner;
        cmd.Parameters.Add("@target",SqlDbType.BigInt).Value=target;
        cmd.Parameters.Add("@systems",SqlDbType.Int).Value=SqlKpCopySourceSnapshot.MaxSystems+1;
        cmd.Parameters.Add("@positions",SqlDbType.Int).Value=SqlKpCopySourceSnapshot.MaxPositions+1;
        using var reader=cmd.ExecuteReader(CommandBehavior.SequentialAccess);
        try { return read(reader); }
        catch
        {
            // Reject oversized or incompatible evidence without draining the LOB.
            try { cmd.Cancel(); }
            catch(Exception ex) when(ex is SqlException or InvalidOperationException) { }
            throw;
        }
    }

    internal static string ReadDigest(DbDataReader reader,SqlKpCopyReceiptMap map,CancellationToken token) =>
        ReadNativeGraph(reader, map.TargetId, map.Sections.Select(x=>x.Target).Order().ToArray(),
            map.Positions.Select(x=>x.Target).Order().ToArray(), token);

    internal static string ReadNativeGraph(DbDataReader reader, long contractId, long[] systems, long[] positions,
        CancellationToken token, bool verifyPhysicalCount = false, bool stageSource = false)
    {
        using var sha=SHA256.Create();
        using var stream=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write);
        using var writer=new BinaryWriter(stream);
        writer.Write(1); // destination witness version
        long remaining=SqlKpCopySourceSnapshot.MaxNativeTextBytes;
        ReadTable([contractId]);
        if(!reader.NextResult()) throw Changed();
        ReadTable(systems,"stage_sys_src");
        if(!reader.NextResult()) throw Changed();
        ReadTable(positions,"stage_src");
        if (verifyPhysicalCount && (!reader.NextResult() || reader.FieldCount != 1 || !reader.Read() ||
            SqlInteger.ReadInt64(reader, 0) != positions.Length || reader.Read())) throw Changed();
        if(reader.NextResult()) throw Changed();
        writer.Flush();
        stream.FlushFinalBlock();
        return Convert.ToHexString(sha.Hash!);

        void ReadTable(long[] ids,string? stageLink=null)
        {
            if(reader.FieldCount is <2 or >128 || reader.GetName(0)!="witness_id" || reader.GetFieldType(0)!=typeof(long))
                throw Changed();
            writer.Write(ids.Length);
            writer.Write(reader.FieldCount);
            var linkOrdinal=-1;
            for(var i=0;i<reader.FieldCount;i++)
            {
                var name=reader.GetName(i);
                writer.Write(name);
                writer.Write(reader.GetDataTypeName(i));
                if(stageLink is not null && string.Equals(name,stageLink,StringComparison.Ordinal))
                {
                    if(i==0 || linkOrdinal>=0 || reader.GetFieldType(i)!=typeof(long)) throw Changed();
                    linkOrdinal=i;
                }
            }
            if(stageLink is not null && linkOrdinal<0) throw Changed();
            foreach(var id in ids)
            {
                token.ThrowIfCancellationRequested();
                if(!reader.Read() || reader.IsDBNull(0) || reader.GetInt64(0)!=id) throw Changed();
                writer.Write(id);
                for(var i=1;i<reader.FieldCount;i++)
                {
                    if(i==linkOrdinal && !stageSource)
                    {
                        // A standalone copy must not retain a stage link.
                        // Preserve the digest bytes of the previously accepted native NULL.
                        if(!reader.IsDBNull(i)) throw Changed();
                        SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(null));
                    }
                    else if(reader.GetFieldType(i)==typeof(string))
                    {
                        using var text=reader.IsDBNull(i)?null:reader.GetTextReader(i);
                        using var bounded=text is null?null:new BudgetText(text,CountText);
                        SqlNativeValueWitness.WriteTextEvidence(writer,bounded,token);
                    }
                    else if(reader.GetFieldType(i)==typeof(byte[])) throw Changed();
                    else SqlNativeValueWitness.WriteEvidence(writer,reader,i,token);
                }
            }
            if(reader.Read()) throw Changed();
        }
        void CountText(int chars)
        {
            remaining-=2L*chars;
            if(remaining<0) throw Changed();
        }
    }

    private sealed class BudgetText(TextReader source,Action<int> count) : TextReader
    {
        public override int Read(char[] buffer,int index,int length)
        {
            var n=source.Read(buffer,index,length);
            count(n);
            return n;
        }
    }

    internal static SqlWriteDependencyException Changed() =>
        new("Копия КП изменилась или её полный состав не подтверждён. Ничего не удалено.");
}

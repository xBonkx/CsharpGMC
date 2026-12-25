using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlServerLetters
{
    // The existing owner-range proof already verifies globally unique
    // GUID file PK, the trusted letter_id FK and usable leading ranges.
    // These scalar columns must also be exact before enabling old UI
    // metadata buttons; no schema change is made by the editor.
    internal const string DraftFileMetadataShapeSql="""
        NOT EXISTS(SELECT 1 FROM
          (VALUES(N'title',N'nvarchar',510),(N'included',N'bit',1),(N'position',N'int',4),
                 (N'kind',N'nvarchar',128),(N'relative_path',N'nvarchar',900),
                 (N'pages',N'int',4),(N'sha256',N'char',64)) wanted(col,typ,len)
          WHERE NOT EXISTS(SELECT 1 FROM sys.columns c
            WHERE c.object_id=OBJECT_ID(N'dbo.gmc_letter_files',N'U') AND c.name=wanted.col
              AND c.system_type_id=TYPE_ID(wanted.typ) AND c.user_type_id=c.system_type_id
              AND c.max_length=wanted.len AND c.is_nullable=0 AND c.is_computed=0 AND c.is_identity=0))
        """;

    // The old installed table has no unique position key. Do not silently
    // assume nonstandard uniqueness permits an in-place adjacent exchange.
    // A key containing the globally unique file PK cannot collide on swap.
    internal const string DraftFileOrderShapeSql="""
        NOT EXISTS(SELECT 1 FROM sys.indexes i
          WHERE i.object_id=OBJECT_ID(N'dbo.gmc_letter_files',N'U') AND i.is_unique=1
            AND i.is_disabled=0 AND i.is_hypothetical=0
            AND EXISTS(SELECT 1 FROM sys.index_columns k JOIN sys.columns c
                 ON c.object_id=k.object_id AND c.column_id=k.column_id
                 WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0 AND c.name=N'position')
            AND NOT EXISTS(SELECT 1 FROM sys.index_columns k JOIN sys.columns c
                 ON c.object_id=k.object_id AND c.column_id=k.column_id
                 WHERE k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal>0 AND c.name=N'id'))
        """;

    internal sealed class DraftFileMetadataDelta
    {
        private DraftFileMetadataDelta(Guid letter,IReadOnlyList<SqlWriteChange> changes,bool order)
        {
            LetterId=letter;Changes=changes;IsOrderChange=order;
        }
        internal Guid LetterId {get;}
        internal IReadOnlyList<SqlWriteChange> Changes {get;}
        internal bool IsOrderChange {get;}

        private static bool RetainedFile(LetterAttachment old,LetterAttachment next)=>
            old.Id==next.Id && old.Kind==next.Kind && old.Path==next.Path && old.Pages==next.Pages && old.Sha256==next.Sha256;
        private static SqlWriteChange Change(Guid file,string field,object before,object after)=>
            new(new(SqlWriteEntity.LetterFile,file,field),SqlWriteValue.From(before),SqlWriteValue.From(after));

        internal static DraftFileMetadataDelta? Create(DraftBasis basis,LetterDocument old,LetterDocument next,bool ownInverse)
        {
            if(old.Id!=basis.Key.LetterId || next.Id!=old.Id || old.Files.Count!=next.Files.Count)throw Changed();
            // The common ordinary draft path does not serialize both whole
            // file lists again merely to prove they are unchanged.
            if(old.Files.Zip(next.Files).All(pair=>RetainedFile(pair.First,pair.Second) &&
                pair.First.Title==pair.Second.Title && pair.First.Included==pair.Second.Included))return null;
            if(!basis.FileMetadataReady)throw Changed();

            var originals=old.Files.Select((file,index)=>(file,index)).ToDictionary(x=>x.file.Id);
            var changes=new List<SqlWriteChange>(2);
            foreach(var (file,index) in next.Files.Select((file,index)=>(file,index)))
            {
                if(!originals.TryGetValue(file.Id,out var prior) || !RetainedFile(prior.file,file))throw Changed();
                if(prior.file.Title!=file.Title)
                {
                    if(prior.file.Title is null || file.Title is null || file.Title.Length>255 ||
                        !ownInverse && string.IsNullOrWhiteSpace(file.Title))throw Changed();
                    changes.Add(Change(file.Id,"title",prior.file.Title,file.Title));
                }
                if(prior.file.Included!=file.Included)
                    changes.Add(Change(file.Id,"included",prior.file.Included,file.Included));
                if(prior.index!=index)
                    changes.Add(Change(file.Id,"position",prior.index,index));
                if(changes.Count>2)throw Changed();
            }
            // One existing rename/toggle, or precisely the old adjacent
            // Up/Down gesture. No arbitrary mixed list edits or new IDs.
            bool order=changes.Count==2 && basis.FileOrderReady && changes.All(c=>c.Target.Field=="position") &&
                changes[0].Expected.Value is int first && changes[1].Expected.Value is int second &&
                Math.Abs(first-second)==1 && changes[0].Desired.MatchesNative(second) && changes[1].Desired.MatchesNative(first);
            if(!order && (changes.Count!=1 || changes[0].Target.Field is not ("title" or "included")))throw Changed();
            return new(old.Id,changes.AsReadOnly(),order);
        }

        // The parent DraftCommand already owns the exact locked native
        // before image. Mutate only these known scalar fields, and use the
        // existing whole-root/history/native-child terminal receipt proof.
        internal void Apply(SqlConnection conn,SqlTransaction tx)
        {
            if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted)throw Changed();
            if(IsOrderChange)
            {
                var a=Changes[0];var b=Changes[1];
                using var cmd=new SqlCommand("""
                    UPDATE dbo.gmc_letter_files
                    SET position=CASE WHEN id=@first THEN @firstPosition ELSE @secondPosition END
                    WHERE letter_id=@letter AND ((id=@first AND position=@firstBefore) OR (id=@second AND position=@secondBefore));
                    """,conn,tx);
                cmd.Parameters.Add("@letter",SqlDbType.UniqueIdentifier).Value=LetterId;
                cmd.Parameters.Add("@first",SqlDbType.UniqueIdentifier).Value=a.Target.GuidId!.Value;
                cmd.Parameters.Add("@second",SqlDbType.UniqueIdentifier).Value=b.Target.GuidId!.Value;
                cmd.Parameters.Add("@firstBefore",SqlDbType.Int).Value=a.Expected.Value!;
                cmd.Parameters.Add("@secondBefore",SqlDbType.Int).Value=b.Expected.Value!;
                cmd.Parameters.Add("@firstPosition",SqlDbType.Int).Value=a.Desired.Value!;
                cmd.Parameters.Add("@secondPosition",SqlDbType.Int).Value=b.Desired.Value!;
                if(cmd.ExecuteNonQuery()!=2)throw Changed();
                return;
            }
            var change=Changes.Single();
            bool title=change.Target.Field=="title";
            using var update=new SqlCommand(title?"""
                UPDATE dbo.gmc_letter_files SET title=@value
                WHERE id=@file AND letter_id=@letter AND DATALENGTH(title)=DATALENGTH(@before)
                  AND CONVERT(varbinary(max),title)=CONVERT(varbinary(max),@before);
                """:"""
                UPDATE dbo.gmc_letter_files SET included=@value
                WHERE id=@file AND letter_id=@letter AND included=@before;
                """,conn,tx);
            update.Parameters.Add("@file",SqlDbType.UniqueIdentifier).Value=change.Target.GuidId!.Value;
            update.Parameters.Add("@letter",SqlDbType.UniqueIdentifier).Value=LetterId;
            if(title)
            {
                update.Parameters.Add("@before",SqlDbType.NVarChar,255).Value=change.Expected.Value!;
                update.Parameters.Add("@value",SqlDbType.NVarChar,255).Value=change.Desired.Value!;
            }
            else
            {
                update.Parameters.Add("@before",SqlDbType.Bit).Value=change.Expected.Value!;
                update.Parameters.Add("@value",SqlDbType.Bit).Value=change.Desired.Value!;
            }
            if(update.ExecuteNonQuery()!=1)throw Changed();
        }
    }
}

using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    internal sealed class SqlObjectHeaderCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_object_header";
        internal const string UpdateSql = "UPDATE dbo.objects SET name=@name,customer=@customer,address=@address," +
            "folder=@folder,note=@note,form=@form WHERE id=@id";
        private static readonly string[] Fields = ["name","customer","address","folder","note","form"];
        private static readonly int[] Widths = [255,255,255,500,-1,32];
        internal sealed record TagEvidence(string Key,string? Name,string? Rules,long? Id=null);
        internal sealed record Basis(Guid Epoch,long Id, IReadOnlyList<string?> Values,
            TagEvidence OldTag,TagEvidence NewTag);
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly Basis original;

        private SqlObjectHeaderCommand(string nonce,Basis original,SqlWriteIntent intent)
        {
            if (!Guid.TryParseExact(nonce,"N",out _)) throw new ArgumentException("Expected owned Pilot nonce.");
            FixtureNonce=nonce; this.original=original; Intent=intent;
        }

        internal static Task<Basis> CaptureAsync(string cs,string nonce,long id,string proposedForm,
            CancellationToken token=default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            if (cursor.IsPartial) throw new SqlWriteDependencyException("Нужен полный снимок карточки.");
            var values=Read(conn,tx,id,false);
            var oldTag=ReadTag(conn,tx,values[5]??"",false);
            var newTag=oldTag.Key==proposedForm ? oldTag : ReadTag(conn,tx,proposedForm,false);
            return new Basis(cursor.ProtocolEpoch,id,Array.AsReadOnly(values),oldTag,newTag);
        },token);

        internal static SqlObjectHeaderCommand Create(string nonce,Basis basis,ObjectProperties input,
            Guid operation,Guid owner)
        {
            var v=ValidateObject(input);
            if (basis.Id<=0 || basis.Values.Count!=Fields.Length ||
                basis.OldTag.Key!=(basis.Values[5]??"") || basis.NewTag.Key!=v.Form ||
                !ValidTag(basis.OldTag) || !ValidTag(basis.NewTag))
                throw new SqlWriteDependencyException("Изменился выбранный тип объекта.");
            string?[] desired=[v.Name,v.Customer,v.Address,v.Folder,v.Note,v.Form];
            return new(nonce,basis,new(operation,owner,FixtureKind,Fields.Select((f,i)=>
                new SqlWriteChange(Target(basis.Id,f),SqlWriteValue.From(basis.Values[i]),SqlWriteValue.From(desired[i]))),
                Dependencies(basis),protocolEpoch:basis.Epoch));
        }

        internal SqlObjectHeaderCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
        {
            var inverse=SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind);
            var reversed=original with {OldTag=original.NewTag,NewTag=original.OldTag};
            return new(FixtureNonce,reversed,new(operation,owner,FixtureKind,inverse.Changes,
                Dependencies(reversed),inverse.AtomicGroupId,original.Epoch));
        }

        private static bool ValidTag(TagEvidence tag) =>
            tag.Key.Length==0 ? tag.Id is null && tag.Name is null && tag.Rules is null : tag.Id is >0;

        private static SqlWriteTarget Target(long id,string field)=>new(SqlWriteEntity.Object,id,field);
        private static IEnumerable<SqlWriteExpectation> Dependencies(Basis b)
        {
            yield return new(Target(b.Id,"archived"),SqlWriteValue.From(false));
            yield return new(Target(b.Id,"original_form_evidence"),SqlWriteValue.From(SqlActSignatureCommand.Digest(b.OldTag)));
            yield return new(Target(b.Id,"proposed_form_evidence"),SqlWriteValue.From(SqlActSignatureCommand.Digest(b.NewTag)));
        }

        private void RequireExact(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Expected exact object intent.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            var requests=new List<SqlWriteScopeRequest>
            {
                new(new(SqlWriteEntity.Object,original.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object,original.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)
            };
            var tagIds=new[] {original.OldTag.Id,original.NewTag.Id}.Where(id=>id.HasValue).Distinct();
            foreach(var tagId in tagIds)
                requests.Add(new(new(SqlWriteEntity.Tag,tagId!.Value,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
            if(original.OldTag.Id.HasValue || original.NewTag.Id.HasValue)
                requests.Add(new(new(SqlWriteEntity.Tag,1,SqlWriteScopeRole.CatalogKey,"tags"),SqlWriteLockMode.Shared));
            return new(requests.Concat(intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
        }

        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) => RequireExact(intent);

        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireExact(intent);
            var current=Read(conn,tx,original.Id,true);
            RequireTags(conn,tx);
            var changes=Fields.Select(f=>Intent.Changes.Single(c=>c.Target.Field==f)).ToArray();
            if (changes.Where((c,i)=>!c.Expected.Equals(SqlWriteValue.From(current[i]))).Any())
                throw new SqlWriteDependencyException("Изменились свойства объекта.");
            if (changes.Any(c=>!c.Expected.Equals(c.Desired)))
            {
                using var cmd=new SqlCommand(UpdateSql,conn,tx);
                cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=original.Id;
                for (var i=0;i<Fields.Length;i++)
                    cmd.Parameters.Add("@"+Fields[i],SqlDbType.NVarChar,Widths[i]).Value=changes[i].Desired.Value??DBNull.Value;
                if(cmd.ExecuteNonQuery()!=1) throw new DBConcurrencyException("Карточка объекта исчезла.");
                Log(conn,tx,"object",original.Id,"update","Обновлены свойства объекта",null,original.Id);
                RequireTags(conn,tx);
            }
            var actual=Read(conn,tx,original.Id,true);
            return new(intent,changes.Select((c,i)=>new SqlWriteAppliedChange(c.Target,SqlWriteValue.From(current[i]),SqlWriteValue.From(actual[i]))));
        }

        private void RequireTags(SqlConnection conn,SqlTransaction tx)
        {
            var old=ReadTag(conn,tx,original.OldTag.Key,true);
            var proposed=original.OldTag.Key==original.NewTag.Key ? old : ReadTag(conn,tx,original.NewTag.Key,true);
            if(old!=original.OldTag || proposed!=original.NewTag)
                throw new SqlWriteDependencyException("Изменился выбранный тип объекта.");
        }

        private static string?[] Read(SqlConnection conn,SqlTransaction tx,long id,bool write)
        {
            using var cmd=new SqlCommand("SELECT name,customer,address,folder,note,form FROM dbo.objects" +
                (write?" WITH(UPDLOCK,HOLDLOCK)":"")+" WHERE id=@id AND archived=0",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            using var r=cmd.ExecuteReader();
            if(!r.Read()) throw new SqlWriteDependencyException("Объект не найден или архивирован.");
            var result=Enumerable.Range(0,Fields.Length).Select(i=>r.IsDBNull(i)?null:r.GetString(i)).ToArray();
            if(r.Read()) throw new DBConcurrencyException("Неоднозначная карточка объекта.");
            return result;
        }

        private static TagEvidence ReadTag(SqlConnection conn,SqlTransaction tx,string key,bool write)
        {
            if(key.Length==0) return new("",null,null);
            using var cmd=new SqlCommand("SELECT [key],name,rules,id FROM dbo.tags"+
                (write?" WITH(HOLDLOCK)":"")+" WHERE [key]=@key",conn,tx);
            cmd.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=key;
            using var r=cmd.ExecuteReader();
            if(!r.Read() || !StringComparer.Ordinal.Equals(r.GetString(0),key))
                throw new SqlWriteDependencyException("Тип объекта отсутствует.");
            var result=new TagEvidence(key,r.IsDBNull(1)?null:r.GetString(1),r.IsDBNull(2)?null:r.GetString(2),
                SqlInteger.ReadInt64(r,3));
            if(r.Read()) throw new DBConcurrencyException("Неоднозначный тип объекта.");
            return result;
        }
    }
}

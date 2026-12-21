using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    internal sealed partial class SqlObjectHeaderCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_object_header";
        internal const string UpdateSql = "UPDATE dbo.objects SET name=@name,customer=@customer,address=@address," +
            "folder=@folder,note=@note,form=@form WHERE id=@id";
        private static readonly string[] Fields = ["name","customer","address","folder","note","form"];
        private static readonly int[] Widths = [255,255,255,500,-1,32];
        internal sealed record TagEvidence(string Key,string? Name,string? Rules,long? Id=null);
        internal sealed class TagEvidenceChangedException(Exception? inner=null)
            : InvalidOperationException("Изменился выбранный тип объекта.",inner);

        internal sealed record Basis(Guid Epoch,long Id, IReadOnlyList<string?> Values,
            TagEvidence OldTag,TagEvidence NewTag);
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => Intent.Kind;
        // A null full-header basis denotes the existing name-only action.
        // Its exact original is held by the same immutable intent/receipt.
        private readonly Basis? original;
        private long ObjectId => Intent.Changes[0].Target.Id;
        private Guid Epoch => Intent.ProtocolEpoch!.Value;

        private SqlObjectHeaderCommand(string nonce,Basis? original,SqlWriteIntent intent)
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

        internal sealed record DialogBasis(SqlWriteFeedCursor Cursor,long Id,IReadOnlyList<string?> Values,
            IReadOnlyList<TagEvidence> Tags)
        {
            internal ObjectProperties Display => new(Values[0]??"",Values[1]??"",Values[2]??"",
                Values[3]??"",Values[4]??"",Values[5]??"");
            internal IReadOnlyList<ObjectTag> DisplayTags => Tags.Select(t=>
                new ObjectTag(t.Key,t.Key.Length==0?"— обычный":t.Name??t.Key)).ToArray();

            internal Basis SelectForm(string form)
            {
                if (Cursor.IsPartial || Values.Count!=Fields.Length)
                    throw new SqlWriteDependencyException("Нужен полный исходный снимок карточки.");
                TagEvidence Exact(string key) => Tags.SingleOrDefault(t=>StringComparer.Ordinal.Equals(t.Key,key))
                    ?? throw new SqlWriteDependencyException("Типа объекта не было в исходном снимке.");
                return new(Cursor.ProtocolEpoch,Id,Values,Exact(Values[5]??""),Exact(form));
            }
        }

        internal sealed record RenameBasis(SqlWriteFeedCursor Cursor,long Id,string Name);

        internal static Task<RenameBasis> CaptureRenameAsync(string cs,string nonce,long id,
            SqlWriteFeedCursor displayed,CancellationToken token=default) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed,null,null);
                if (checkpoint.Cursor.IsPartial || !checkpoint.EnabledKinds.Contains(FixtureKind))
                    throw new SqlWriteDependencyException("Переименование объекта не допущено.");
                var name=ReadName(conn,tx,id,ct) ??
                    throw new SqlWriteDependencyException("Объект не найден или архивирован.");
                return new RenameBasis(checkpoint.Cursor,id,name);
            },token);

        internal static SqlObjectHeaderCommand CreateRename(string nonce,RenameBasis basis,string name,
            Guid operation,Guid owner)
        {
            if (basis.Id<=0 || basis.Cursor.IsPartial)
                throw new SqlWriteDependencyException("Нужен полный исходный снимок объекта.");
            var desired=ValidateObject(new ObjectProperties(name)).Name;
            return new(nonce,null,new(operation,owner,FixtureKind,
                [new(Target(basis.Id,"name"),SqlWriteValue.From(basis.Name),SqlWriteValue.From(desired))],
                [new(Target(basis.Id,"archived"),SqlWriteValue.From(false))],
                protocolEpoch:basis.Cursor.ProtocolEpoch));
        }

        // All displayed values and allowed tags are captured before user input.
        // Never recapture the selected tag after the modal returns.
        internal static Task<DialogBasis> CaptureDialogAsync(string cs,string nonce,long id,CancellationToken token=default,
            SqlWriteFeedCursor? displayed=null, bool requireUnambiguousLegalCard=false) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed,null,null);
                if (checkpoint.Cursor.IsPartial || !checkpoint.EnabledKinds.Contains(FixtureKind))
                    throw new SqlWriteDependencyException("Изменение свойств объекта не допущено.");
                // The tree shortcut has no explicit legal selection; preserve the card's scope.
                if (requireUnambiguousLegalCard && (!SqlServerAgreements.Enabled(conn, tx, ct) ||
                    SqlServerAgreements.ReadEnabled(conn, id, tx, ct).Count > 1))
                    throw new SqlWriteDependencyException("Откройте реквизиты объекта и выберите юридический договор.");
                var values=Read(conn,tx,id,false);
                var tags=ReadTagChoices(conn,tx,ct);
                var result=new DialogBasis(checkpoint.Cursor,id,Array.AsReadOnly(values),tags);
                _=result.SelectForm(values[5]??"");
                return result;
            },token);

        // Read authoritative values even if the kind was disabled after ACK.
        // A superseded or discontinuous receipt must never be shown as current.
        internal Task<bool> IsConfirmedCurrentAsync(string cs,SqlWriteFeedCursor originalCursor,
            Guid session,SqlWriteExecutionResult result,CancellationToken token=default)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,Intent,result);
            if (originalCursor.ProtocolEpoch!=Epoch || originalCursor.IsPartial)
                throw new SqlWriteDependencyException("Изменился исходный снимок карточки.");
            return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
                return IsConfirmedCurrent(conn,tx,originalCursor,cursor,receipt,ct);
            },token);
        }

        // The visible card may be read in this same Snapshot. Never attest
        // one snapshot and then publish a second, potentially superseded card.
        internal bool IsConfirmedCurrent(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor originalCursor,
            SqlWriteFeedCursor cursor,Guid session,SqlWriteExecutionResult result,CancellationToken token) =>
            IsConfirmedCurrent(conn,tx,originalCursor,cursor,SqlWriteReceipt.RequireConfirmed(session,Intent,result),token);

        private bool IsConfirmedCurrent(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor originalCursor,
            SqlWriteFeedCursor cursor,SqlWriteReceipt receipt,CancellationToken token)
        {
            if(tx.IsolationLevel!=IsolationLevel.Snapshot || !ReferenceEquals(tx.Connection,conn) ||
                originalCursor.ProtocolEpoch!=Epoch || originalCursor.IsPartial)
                throw new SqlWriteDependencyException("Изменился исходный снимок карточки.");
            if (!cursor.IsCompletedContinuationOf(originalCursor)) return false;
            if(IsEmptyMode) return IsConfirmedEmptyMode(conn,tx,receipt,token);
            if (original is null)
            {
                var name=ReadName(conn,tx,ObjectId,token);
                return name is not null && receipt.Changes.Single().After.Equals(SqlWriteValue.From(name));
            }
            token.ThrowIfCancellationRequested();
            var values=TryRead(conn,tx,ObjectId,false);
            if(values is null) return false; // peer deleted/archived the confirmed object
            if(!Fields.Select((f,i)=>receipt.Changes.Single(c=>c.Target==Target(ObjectId,f))
                .After.Equals(SqlWriteValue.From(values[i]))).All(x=>x)) return false;
            // The same form key is not enough: a peer may replace its
            // catalog entry or edit the rules without touching dbo.objects.
            try { return ReadTag(conn,tx,original.NewTag.Key,false)==original.NewTag; }
            catch(SqlWriteDependencyException) { return false; }
        }

        internal static SqlObjectHeaderCommand Create(string nonce,Basis basis,ObjectProperties input,
            Guid operation,Guid owner,bool preserveUnchangedDisplay=false)
        {
            var v=ValidateObject(input);
            if (basis.Id<=0 || basis.Values.Count!=Fields.Length ||
                basis.OldTag.Key!=(basis.Values[5]??"") || basis.NewTag.Key!=v.Form ||
                !ValidTag(basis.OldTag) || !ValidTag(basis.NewTag))
                throw new SqlWriteDependencyException("Изменился выбранный тип объекта.");
            string?[] desired=[v.Name,v.Customer,v.Address,v.Folder,v.Note,v.Form];
            if (preserveUnchangedDisplay)
            {
                // A text box cannot distinguish SQL NULL from empty. It
                // also normalizes the first four fields when the form closes.
                for (var i=0;i<Fields.Length;i++)
                {
                    var shown=basis.Values[i]??"";
                    if (i<4) shown=shown.Trim();
                    if (StringComparer.Ordinal.Equals(shown,desired[i]))
                        desired[i]=basis.Values[i];
                }
            }
            return new(nonce,basis,new(operation,owner,FixtureKind,Fields.Select((f,i)=>
                new SqlWriteChange(Target(basis.Id,f),SqlWriteValue.From(basis.Values[i]),SqlWriteValue.From(desired[i]))),
                Dependencies(basis),protocolEpoch:basis.Epoch));
        }

        internal SqlObjectHeaderCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
        {
            var inverse=SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,Kind);
            if(original is null) return new(FixtureNonce,null,inverse);
            var reversed=original with {OldTag=original.NewTag,NewTag=original.OldTag};
            return new(FixtureNonce,reversed,new(operation,owner,FixtureKind,inverse.Changes,
                Dependencies(reversed),inverse.AtomicGroupId,original.Epoch));
        }

        internal bool IsRejectedHistoryEvidence(SqlWriteExecutionResult result) =>
            result.State==SqlWriteExecutionState.Rejected && result.HasConsistentEvidence &&
            (result.Conflict?.MatchesIntent(Intent)==true ||
             original is not null && result.Conflict is null && result.SqlErrorNumber is null &&
             result.ErrorType==nameof(TagEvidenceChangedException));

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
            if(IsEmptyMode) return PrepareEmptyModeScope(intent);
            var requests=new List<SqlWriteScopeRequest>
            {
                new(new(SqlWriteEntity.Object,ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object,ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive)
            };
            if(original is { } header)
            {
                var tagIds=new[] {header.OldTag.Id,header.NewTag.Id}.Where(id=>id.HasValue).Distinct();
                foreach(var tagId in tagIds)
                    requests.Add(new(new(SqlWriteEntity.Tag,tagId!.Value,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
                if(header.OldTag.Id.HasValue || header.NewTag.Id.HasValue)
                    requests.Add(new(new(SqlWriteEntity.Tag,1,SqlWriteScopeRole.CatalogKey,"tags"),SqlWriteLockMode.Shared));
            }
            return new(requests.Concat(intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
        }

        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) => RequireExact(intent);

        internal SqlWriteReceipt ApplyAndRecordHeader(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            var receipt=Apply(conn,tx,intent,out var archivedOn,out var postimage);
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            // Reuse the terminal read for all native fields. For name-only Undo this
            // includes any independent peer edits already present when Undo started.
            var after=Read(conn,tx,ObjectId,true,out var afterArchivedOn);
            if(afterArchivedOn!=archivedOn)
                throw new DBConcurrencyException("Изменена дата архива объекта. Запись отменена.");
            if(!postimage.SequenceEqual(after,StringComparer.Ordinal))
                throw new DBConcurrencyException("Реквизиты объекта изменились после записи квитанции. Запись отменена.");
            return receipt;
        }

        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
            Apply(conn,tx,intent,out _,out _);

        private SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,
            out DateTime? archivedOn,out string?[] postimage)
        {
            RequireExact(intent);
            if(IsEmptyMode) throw new InvalidOperationException("Empty folder metadata requires the executor's terminal journal proof.");
            var current=Read(conn,tx,ObjectId,true,out archivedOn);
            if(original is not null) RequireTags(conn,tx);
            var count=original is null ? 1 : Fields.Length;
            var changes=Fields.Take(count).Select(f=>Intent.Changes.Single(c=>c.Target.Field==f)).ToArray();
            for (var i=0;i<count;i++)
            {
                var change=changes[i];
                var before=SqlWriteValue.From(current[i]);
                if (!change.Expected.Equals(before))
                    throw new SqlWriteConflictException(new(change.Target,change.Expected,before,change.Desired,Isolated:false));
            }
            if (changes.Any(c=>!c.Expected.Equals(c.Desired)))
            {
                using var cmd=new SqlCommand(original is null ? "UPDATE dbo.objects SET name=@name WHERE id=@id" : UpdateSql,conn,tx);
                cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=ObjectId;
                for (var i=0;i<count;i++)
                    cmd.Parameters.Add("@"+Fields[i],SqlDbType.NVarChar,Widths[i]).Value=changes[i].Desired.Value??DBNull.Value;
                if(SqlDmlCount.Execute(cmd)!=1) throw new DBConcurrencyException("Карточка объекта исчезла.");
                Log(conn,tx,"object",ObjectId,"update",original is null
                    ? $"«{current[0]}» → «{changes[0].Desired.Value}»" : "Обновлены свойства объекта",null,ObjectId);
                if(original is not null) RequireTags(conn,tx);
            }
            var actual=Read(conn,tx,ObjectId,true,out var actualArchivedOn);
            // The archive bit is already fenced by the read. Its nullable
            // native date is independently owned and must survive the write.
            if(archivedOn!=actualArchivedOn)
                throw new DBConcurrencyException("Изменена дата архива объекта. Запись отменена.");
            // Do not turn a rename into a six-column write or silently accept
            // collateral trigger/audit mutations of the other native fields.
            if(original is null && !current.Skip(1).SequenceEqual(actual.Skip(1),StringComparer.Ordinal))
                throw new DBConcurrencyException("Переименование изменило другие свойства объекта.");
            postimage=actual;
            return new(intent,changes.Select((c,i)=>new SqlWriteAppliedChange(c.Target,SqlWriteValue.From(current[i]),SqlWriteValue.From(actual[i]))));
        }

        private void RequireTags(SqlConnection conn,SqlTransaction tx)
        {
            var header=original ?? throw new InvalidOperationException("Full object header evidence required.");
            TagEvidence old,proposed;
            try
            {
                old=ReadTag(conn,tx,header.OldTag.Key,true);
                proposed=header.OldTag.Key==header.NewTag.Key ? old : ReadTag(conn,tx,header.NewTag.Key,true);
            }
            // ReadTag uses this dependency error only for a proven absent or
            // different exact key. Provider and ambiguous-result errors escape.
            catch(SqlWriteDependencyException ex) { throw new TagEvidenceChangedException(ex); }
            if(old!=header.OldTag || proposed!=header.NewTag)
                throw new TagEvidenceChangedException();
        }

        private static string? ReadName(SqlConnection conn,SqlTransaction tx,long id,CancellationToken token)
        {
            using var cmd=new SqlCommand("SELECT name FROM dbo.objects WHERE id=@id AND archived=0",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
            if(!reader.Read())
            {
                if(reader.NextResult()) throw new InvalidDataException("Unexpected object name result.");
                token.ThrowIfCancellationRequested();
                return null;
            }
            if(reader.IsDBNull(0)) throw new InvalidDataException("Missing native object name.");
            var name=reader.GetString(0);
            if(reader.Read() || reader.NextResult()) throw new DBConcurrencyException("Неоднозначное имя объекта.");
            token.ThrowIfCancellationRequested();
            return name;
        }

        private static string?[] Read(SqlConnection conn,SqlTransaction tx,long id,bool write) =>
            Read(conn,tx,id,write,out _);

        private static string?[] Read(SqlConnection conn,SqlTransaction tx,long id,bool write,out DateTime? archivedOn) =>
            TryRead(conn,tx,id,write,out archivedOn) ?? throw new SqlWriteDependencyException("Объект не найден или архивирован.");

        private static string?[]? TryRead(SqlConnection conn,SqlTransaction tx,long id,bool write) =>
            TryRead(conn,tx,id,write,out _);

        private static string?[]? TryRead(SqlConnection conn,SqlTransaction tx,long id,bool write,out DateTime? archivedOn)
        {
            archivedOn=null;
            using var cmd=new SqlCommand("SELECT name,customer,address,folder,note,form" +
                (write?",archived_on":"")+" FROM dbo.objects" +
                (write?" WITH(UPDLOCK,HOLDLOCK)":"")+" WHERE id=@id AND archived=0",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            using var r=cmd.ExecuteReader();
            if(!r.Read())
            {
                if(r.NextResult()) throw new InvalidDataException("Unexpected object header result.");
                return null;
            }
            var result=Enumerable.Range(0,Fields.Length).Select(i=>r.IsDBNull(i)?null:r.GetString(i)).ToArray();
            archivedOn=write && !r.IsDBNull(Fields.Length) ? r.GetDateTime(Fields.Length) : null;
            if(r.Read() || r.NextResult()) throw new DBConcurrencyException("Неоднозначная карточка объекта.");
            return result;
        }

        internal static IReadOnlyList<TagEvidence> ReadTagChoices(SqlConnection conn,SqlTransaction tx,CancellationToken ct)
        {
            var tags=new List<TagEvidence> {new("",null,null)};
            using var cmd=new SqlCommand("SELECT TOP (257) id,[key],name,rules FROM dbo.tags ORDER BY name,[key]",conn,tx);
            using var cancel=SqlReadCancellation.Register(cmd,ct);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,ct);
            var keys=new HashSet<string>(StringComparer.Ordinal) {""};
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var tag=new TagEvidence(reader.GetString(1),reader.IsDBNull(2)?null:reader.GetString(2),
                    reader.IsDBNull(3)?null:reader.GetString(3),SqlInteger.ReadInt64(reader,0));
                if(tags.Count>=257 || !ValidTag(tag) || !keys.Add(tag.Key))
                    throw new SqlWriteDependencyException("Состав типов объекта не подтверждён.");
                tags.Add(tag);
            }
            if(reader.NextResult()) throw new InvalidDataException("Unexpected object tag result.");
            ct.ThrowIfCancellationRequested();
            return tags.AsReadOnly();
        }

        internal static TagEvidence ReadTag(SqlConnection conn,SqlTransaction tx,string key,bool write, CancellationToken token=default)
        {
            if(key.Length==0) return new("",null,null);
            using var cmd=new SqlCommand("SELECT [key],name,rules,id FROM dbo.tags"+
                (write?" WITH(HOLDLOCK)":"")+" WHERE [key]=@key",conn,tx);
            cmd.Parameters.Add("@key",SqlDbType.NVarChar,32).Value=key;
            using var cancellation=SqlReadCancellation.Register(cmd,token);
            using var r=SqlReadCancellation.ExecuteReader(cmd,token);
            if(!r.Read())
            {
                if(r.NextResult()) throw new InvalidDataException("Unexpected object tag result.");
                throw new SqlWriteDependencyException("Тип объекта отсутствует.");
            }
            var result=new TagEvidence(r.GetString(0),r.IsDBNull(1)?null:r.GetString(1),r.IsDBNull(2)?null:r.GetString(2),
                SqlInteger.ReadInt64(r,3));
            if(r.Read() || r.NextResult()) throw new DBConcurrencyException("Неоднозначный тип объекта.");
            if(!StringComparer.Ordinal.Equals(result.Key,key))
                throw new SqlWriteDependencyException("Тип объекта отсутствует.");
            return result;
        }
    }
}

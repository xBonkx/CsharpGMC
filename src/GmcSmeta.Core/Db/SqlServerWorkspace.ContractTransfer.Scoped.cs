using System.Data;
using System.Globalization;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // One ordinary standalone main; both legal/contract membership ranges are
    // exact singletons or empty. No compatibility fallback or automatic replay.
    internal sealed class SqlContractTransferCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_ordinary_annex_move";
        private static readonly UTF8Encoding StrictText = new(false,true);
        internal sealed record Folder(long Id,string Name,string? Form);
        internal sealed record Annex(TransferDocument Doc,string Name,SqlWriteValue StageNo,SqlWriteValue StageRest);
        internal sealed record Card(SqlServerAgreements.Values Data,SqlWriteValue Created,IReadOnlyList<SqlWriteValue> Native);
        internal sealed record Basis(Folder Source,Folder Target,Annex Annex,Card Card,IReadOnlyList<long> Rows,SqlWriteFeedCursor Cursor);
        private readonly Basis original;
        private readonly SqlServerAgreements.Values clone;
        private long Contract => original.Annex.Doc.Id;
        private long Source => original.Source.Id;
        private long Target => original.Target.Id;
        private long Legal => original.Card.Data.Id;
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;

        private static SqlWriteDependencyException Refused() => new(
            "Перенос доступен для одиночного неподписанного приложения без ДС, актов, этапов, выдач и юридических файлов, в пустую карточку.");

        private static bool Supported(Annex a) => a.Doc is
            { Id:>0,Kind:"main",StageOf:null,BaseContractId:null,LegalId:>0,NativeHeader:{} h } &&
            (a.StageNo.Value is null or 0) && a.StageRest.Value is false && h.Locked.Value is false &&
            h.Company.Value is long and >0 && (h.Form.Value is null or "") && h.AnnexNumber is not null;

        internal SqlContractTransferCommand(string nonce,Basis captured,Guid operation,Guid owner)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || captured.Cursor.IsPartial ||
                captured.Source.Id<=0 || captured.Target.Id<=0 || captured.Source.Id==captured.Target.Id ||
                captured.Source.Form is not (null or "") || captured.Target.Form is not (null or "") ||
                !Supported(captured.Annex) || captured.Annex.Doc.ObjectId!=captured.Source.Id ||
                captured.Card.Data.Id!=captured.Annex.Doc.LegalId || captured.Card.Data.ObjectId!=captured.Source.Id ||
                !captured.Annex.Doc.NativeHeader!.Company.MatchesNative(captured.Card.Data.CompanyId) ||
                captured.Rows.Count>112)
                throw Refused();
            FixtureNonce=nonce;
            original=captured with { Card=captured.Card with { Native=Array.AsReadOnly(captured.Card.Native.ToArray()) },
                Rows=Array.AsReadOnly(captured.Rows.ToArray()) };
            var card=captured.Card.Data;
            clone=SqlServerAgreements.Validate(card with { Id=0,ObjectId=Target,
                Print=card.Print with { ObjectId=Target,ObjectName=captured.Target.Name } });
            RequireClone(original.Card.Native,clone);
            var h=captured.Annex.Doc.NativeHeader!;
            var native=new[]{h.Number,h.Date,h.Company,h.Vat,h.Form,h.Locked,h.LockedBy,h.LockedAt,h.AnnexNumber!,
                captured.Annex.StageNo,captured.Annex.StageRest,captured.Card.Created}.Concat(original.Card.Native)
                .Select(v => Native(v.Value)).ToArray();
            foreach (var value in new[]{captured.Source.Name,captured.Target.Name,captured.Annex.Name})
                _=StrictText.GetByteCount(value);
            var fingerprint=SqlActSignatureCommand.Digest(new { captured.Source,captured.Target,Contract,Legal,
                captured.Annex.Name,captured.Annex.Doc.Order,Native=native,original.Rows });
            Intent=new(operation,owner,FixtureKind,
                [new(new(SqlWriteEntity.Contract,Contract,"object_id"),SqlWriteValue.From(Source),SqlWriteValue.From(Target)),
                 new(new(SqlWriteEntity.Object,Source,"annex_move_member"),SqlWriteValue.From(Contract),SqlWriteValue.From(null)),
                 new(new(SqlWriteEntity.Object,Target,"annex_move_member"),SqlWriteValue.From(null),SqlWriteValue.From(Contract))],
                [new(new(SqlWriteEntity.Contract,Contract,"annex_move_original"),SqlWriteValue.From(fingerprint))],
                protocolEpoch:captured.Cursor.ProtocolEpoch);

            static object? Native(object? value)
            {
                if (value is string text) _=StrictText.GetByteCount(text);
                return value is double d ? (object)BitConverter.DoubleToInt64Bits(d) : value;
            }
        }

        internal static void RequireClone(IReadOnlyList<SqlWriteValue> native,SqlServerAgreements.Values copy)
        {
            if (!native.SequenceEqual(SqlEmptyObjectAgreementCreate.NativeValues(copy)))
                throw new SqlWriteDependencyException("Реквизиты нельзя скопировать без потери точного значения.");
        }

        // Pick target first; show final approval only after this two-sided snapshot.
        internal static Task<Basis> CaptureAsync(string connection,string nonce,DocRow displayed,
            ObjectRow source,ObjectRow target,SqlWriteFeedCursor floor) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
            {
                if (displayed.ObjectId!=source.Id || source.Id==target.Id || source.Archived || target.Archived ||
                    displayed is not { Kind:"main",Locked:false,LegalIdentity:{ ActiveCard:true,AgreementId:long legal } })
                    throw Refused();
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,token,floor);
                if (!cursor.IsCompletedContinuationOf(floor)) throw Refused();
                RequireCapability(conn,tx,token);
                var b=ReadBasis(conn,tx,source.Id,target.Id,displayed.Id,legal,cursor,false,null,token);
                var h=b.Annex.Doc.NativeHeader!;
                if (b.Source.Name!=source.Name || b.Target.Name!=target.Name || b.Annex.Name!=displayed.Name ||
                    b.Card.Data.Number!=displayed.LegalIdentity.Number || b.Card.Data.Date!=displayed.LegalIdentity.Date ||
                    b.Card.Data.CompanyId!=displayed.LegalIdentity.CompanyId ||
                    ((string?)h.AnnexNumber!.Value??"")!=displayed.LegalIdentity.AnnexNumber ||
                    ((string?)h.Number.Value??"")!=displayed.Number || ((string?)h.Date.Value??"")!=displayed.Date ||
                    !h.Company.MatchesNative(displayed.CompanyId) || (b.Annex.Doc.Order??0)!=displayed.Order)
                    throw new DBConcurrencyException("Показанные реквизиты изменились. Откройте перенос заново.");
                return b;
            },default);

        private static void RequireCapability(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            if (!SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,token).Contains(FixtureKind) ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token)) throw Refused();
        }

        private void Exact(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint!=Intent.RequestFingerprint) throw Refused();
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            Exact(intent);
            var scope=new List<SqlWriteScopeRequest>();
            void Need(SqlWriteEntity e,long id,SqlWriteScopeRole r,SqlWriteLockMode m=SqlWriteLockMode.Shared) =>
                scope.Add(new(new(e,id,r),m));
            foreach (var id in new[]{Source,Target})
            {
                Need(SqlWriteEntity.Object,id,SqlWriteScopeRole.State);
                Need(SqlWriteEntity.Object,id,SqlWriteScopeRole.Identity);
                Need(SqlWriteEntity.Object,id,SqlWriteScopeRole.Membership,SqlWriteLockMode.Exclusive);
                scope.Add(SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Object,id,"form"),SqlWriteLockMode.Shared));
            }
            Need(SqlWriteEntity.Agreement,Legal,SqlWriteScopeRole.State);
            Need(SqlWriteEntity.Agreement,Legal,SqlWriteScopeRole.Identity);
            Need(SqlWriteEntity.Agreement,Legal,SqlWriteScopeRole.Membership,SqlWriteLockMode.Exclusive);
            foreach (var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership})
                Need(SqlWriteEntity.Contract,Contract,role,SqlWriteLockMode.Exclusive);
            return new(scope);
        }

        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            Exact(intent);
            RequireCapability(conn,tx,default);
            RequireBasis(ReadBasis(conn,tx,Source,Target,Contract,Legal,original.Cursor,true,null,default),null);
        }

        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
            throw new InvalidOperationException("Annex move requires its post-journal verification.");

        // Common executor must hold the prepared scope, check the operation journal
        // and run Validate before invoking this protected path.
        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            Exact(intent);
            var id=SqlServerAgreements.Save(conn,tx,clone,captureWithTrigger:true);
            if (id<=0 || id==Legal) throw Refused();
            MoveTransferMember(conn,tx,original.Annex.Doc,Source,Target,Legal,id,1);
            var audit=Log(conn,tx,"contract",Contract,"move",$"Из «{original.Source.Name}» в «{original.Target.Name}»",
                Contract,Target,captureExact:true)??throw Refused();
            var generated=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[id]);
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))) { GeneratedIdentity=generated };
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            RequirePostimage(conn,tx,id,true,default);
            using (var proof=new SqlCommand("""
                SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                FROM dbo.change_log WITH (HOLDLOCK,FORCESEEK) WHERE id=@id AND ts=@ts;
                """,conn,tx))
            {
                proof.Parameters.Add("@id",SqlDbType.BigInt).Value=audit.AuditId;
                proof.Parameters.Add("@ts",SqlDbType.DateTime2).Value=audit.Timestamp;
                using var row=proof.ExecuteReader();
                RequireExactWorkspaceAudit(row,audit);
            }
            if (ReadGenerated(conn,tx,generated,default)!=id) throw Refused();
            return receipt;
        }

        private void RequireBasis(Basis actual,long? created)
        {
            var expected=created.HasValue ? original.Annex with { Doc=original.Annex.Doc with
                { ObjectId=Target,Order=1,LegalId=created } } : original.Annex;
            if (actual.Source!=original.Source || actual.Target!=original.Target || actual.Annex!=expected ||
                actual.Card.Created!=original.Card.Created || !actual.Card.Native.SequenceEqual(original.Card.Native) ||
                !actual.Rows.SequenceEqual(original.Rows))
                throw new DBConcurrencyException("Карточки, реквизиты приложения или его связи изменились.");
        }

        private void RequirePostimage(SqlConnection conn,SqlTransaction tx,long created,bool locked,CancellationToken token)
        {
            RequireBasis(ReadBasis(conn,tx,Source,Target,Contract,Legal,original.Cursor,locked,created,token),created);
            RequireClone(ReadCard(conn,tx,Target,created,locked,token).Native,clone);
        }

        private long ReadGenerated(SqlConnection conn,SqlTransaction tx,byte[]? acknowledged,CancellationToken token)
        {
            var raw=SqlWriteGeneratedIds.Read(conn,tx,Intent,1,token)??throw Refused();
            if (acknowledged is not null && !acknowledged.AsSpan().SequenceEqual(raw)) throw Refused();
            var id=SqlWriteGeneratedIds.Decode(raw,Intent,FixtureNonce,1).Single();
            if (id==Legal) throw Refused();
            return id;
        }

        internal sealed record PublishedMove(long LegalId, SqlWriteFeedCursor Cursor,
            Workspace.ScopedObjectNavigation? Source = null, Workspace.ScopedObjectNavigation? Target = null);

        internal async Task<long> ReadConfirmedAsync(string connection,Guid owner,SqlWriteExecutionResult result)
        {
            var published = await ReadConfirmedNavigationAsync(connection, owner, result).ConfigureAwait(false);
            if (published.Source is null || published.Target is null) throw Refused();
            return published.LegalId;
        }

        internal Task<PublishedMove> ReadConfirmedNavigationAsync(string connection,Guid owner,SqlWriteExecutionResult result)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
            return SqlFeedSnapshot.RunOwnedSchema32Async<PublishedMove>(connection,FixtureNonce,(conn,tx,token)=>
            {
                var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,token,original.Cursor);
                if (!cursor.IsCompletedContinuationOf(original.Cursor)) throw Refused();
                var id=ReadGenerated(conn,tx,receipt.GeneratedIdentity,token);
                try
                {
                    RequirePostimage(conn,tx,id,false,token);
                    // Both navigation rows and the exact physical legal ID are
                    // proved in this one already-owned Snapshot.
                    var source = Workspace.ReadScopedObjectNavigation(conn, tx, checked((int)Source), null, cursor,
                        token, NavigationMode.Contracts);
                    var target = Workspace.ReadScopedObjectNavigation(conn, tx, checked((int)Target),
                        checked((int)Contract), cursor, token);
                    return new(id,cursor,source,target);
                }
                catch (Exception ex) when (ex is SqlWriteDependencyException or DBConcurrencyException)
                {
                    // The operation is confirmed independently of whether it
                    // still describes today's rows. Do not replay or publish.
                    return new(id,cursor);
                }
            },default);
        }

        private static Basis ReadBasis(SqlConnection conn,SqlTransaction tx,long source,long target,long doc,
            long legal,SqlWriteFeedCursor cursor,bool locked,long? created,CancellationToken token)
        {
            var endpoints=new Dictionary<long,Folder>();
            foreach (var id in new[]{source,target}.Order())
            {
                endpoints.Add(id,ReadFolder(conn,tx,id,locked,token));
                var sourceSide=id==source;
                long? member=sourceSide==(created is null)?doc:null;
                RequireIds(Range(conn,tx,"contracts","object_id",id,2,locked,token),member);
                RequireIds(Range(conn,tx,"agreements","object_id",id,2,locked,token),sourceSide?legal:created);
            }
            RequireAgreement(conn,tx,legal,created is null ? doc : null,locked,token);
            if (created is long newer) RequireAgreement(conn,tx,newer,doc,locked,token);
            foreach (var (table,key) in new[]{("contracts","stage_of"),("contracts","base_contract_id"),("acts","contract_id"),("agreement_migration_links","document_id")})
                RequireIds(Range(conn,tx,table,key,doc,1,locked,token,true),null);
            var annex=ReadAnnex(conn,tx,doc,locked,token);
            var card=ReadCard(conn,tx,source,legal,locked,token);
            if (!Supported(annex) || annex.Doc.ObjectId!=(created is null?source:target) ||
                annex.Doc.LegalId!=(created??legal) || !annex.Doc.NativeHeader!.Company.MatchesNative(card.Data.CompanyId))
                throw Refused();
            var systems=Range(conn,tx,"systems","contract_id",doc,17,locked,token);
            if (systems.Length>16) throw Refused();
            var rows=new List<long>();
            var remaining=96;
            foreach (var system in systems)
            {
                var positions=Range(conn,tx,"positions","system_id",system,remaining+1,locked,token);
                if (positions.Length>remaining) throw Refused();
                remaining-=positions.Length;
                rows.Add(-system); // Positive position IDs cannot alias system sentinels.
                foreach (var position in positions)
                {
                    RequireIds(Range(conn,tx,"shipment_lines","position_id",position,1,locked,token,true),null);
                    rows.Add(position);
                }
            }
            return new(endpoints[source],endpoints[target],annex,card,rows.AsReadOnly(),cursor);
        }

        private static void RequireIds(long[] actual,long? id)
        {
            if (id is long exact ? actual.Length!=1 || actual[0]!=exact : actual.Length!=0) throw Refused();
        }

        private static string Hint(bool locked) => locked ? " WITH (HOLDLOCK,FORCESEEK) " : " WITH (FORCESEEK) ";

        // Identifiers are private call-site constants; no table-scan fallback.
        private static long[] Range(SqlConnection conn,SqlTransaction tx,string table,string key,long id,
            int take,bool locked,CancellationToken token,bool existsOnly=false)
        {
            using var cmd=new SqlCommand($"SELECT TOP(@n) {(existsOnly?"CAST(1 AS bigint)":"id")}" +
                $" FROM dbo.[{table}]{Hint(locked)}WHERE [{key}]=@id;",conn,tx);
            cmd.Parameters.Add("@n",SqlDbType.Int).Value=take;
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var row=SqlReadCancellation.ExecuteReader(cmd,token);
            var ids=new List<long>();
            while (row.Read())
            {
                token.ThrowIfCancellationRequested();
                var value=SqlInteger.ReadInt64(row,0);
                if (value<=0) throw Refused();
                ids.Add(value);
            }
            if (row.NextResult()) throw Refused();
            return ids.Order().ToArray();
        }

        private static void RequireAgreement(SqlConnection conn,SqlTransaction tx,long id,long? document,
            bool locked,CancellationToken token)
        {
            RequireIds(Range(conn,tx,"contracts","agreement_id",id,2,locked,token),document);
            foreach (var table in new[]{"agreement_files","agreement_migration_links"})
                RequireIds(Range(conn,tx,table,"agreement_id",id,1,locked,token,true),null);
            foreach (var key in new[]{SqlServerKsExplicitGroups.Key(id),SqlServerKsExplicitGroups.OrderKey(id),
                         SqlServerKsExplicitGroups.OptionalDeductionsKey(id)})
            {
                using var cmd=new SqlCommand("SELECT TOP(1) 1 FROM dbo.meta"+Hint(locked)+"WHERE [key]=@key;",conn,tx);
                cmd.Parameters.Add("@key",SqlDbType.NVarChar,512).Value=key;
                using var cancel=SqlReadCancellation.Register(cmd,token);
                if (SqlReadCancellation.Scalar(cmd,token) is not null) throw Refused();
            }
        }

        private static Folder ReadFolder(SqlConnection conn,SqlTransaction tx,long id,bool locked,CancellationToken token)
        {
            using var cmd=new SqlCommand("SELECT name,form FROM dbo.objects"+Hint(locked)+"WHERE id=@id AND archived=0;",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var row=SqlReadCancellation.ExecuteReader(cmd,token);
            if (!row.Read() || row.IsDBNull(0)) throw Refused();
            var folder=new Folder(id,row.GetString(0),row.IsDBNull(1)?null:row.GetString(1));
            if (folder.Form is not (null or "") || row.Read() || row.NextResult()) throw Refused();
            return folder;
        }

        private static Annex ReadAnnex(SqlConnection conn,SqlTransaction tx,long id,bool locked,CancellationToken token)
        {
            using var cmd=new SqlCommand("""
                SELECT id,object_id,kind,stage_of,base_contract_id,[order],agreement_id,name,stage_no,stage_rest,
                  number,[date],company_id,vat_rate,form,locked,locked_by,locked_at,annex_number
                FROM dbo.contracts
                """+Hint(locked)+"WHERE id=@id;",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var row=SqlReadCancellation.ExecuteReader(cmd,token);
            if (!row.Read()) throw Refused();
            long? Id(int i)=>row.IsDBNull(i)?null:SqlInteger.ReadInt64(row,i);
            SqlWriteValue At(int i)=>SqlWriteValue.From(row.IsDBNull(i)?null:row.GetValue(i));
            var doc=new TransferDocument(SqlInteger.ReadInt64(row,0),SqlInteger.ReadInt64(row,1),row.GetString(2),Id(3))
            {
                BaseContractId=Id(4),Order=row.IsDBNull(5)?null:SqlInteger.ReadInt32(row,5),LegalId=Id(6),
                NativeHeader=ReadTransferNativeHeader(row,10,legalAnnex:true)
            };
            var result=new Annex(doc,row.GetString(7),At(8),At(9));
            if (row.Read() || row.NextResult()) throw Refused();
            return result;
        }

        private static Card ReadCard(SqlConnection conn,SqlTransaction tx,long owner,long id,bool locked,CancellationToken token)
        {
            using var cmd=new SqlCommand("""
                SELECT created_at,number,agreement_date,company_id,subject,works_start,works_end,customer_address,
                  contractor_full,contractor_post,contractor_name,customer_full,cust_org,cust_post,cust_name,
                  second_role,second_org,second_post,second_name,work_title
                FROM dbo.agreements
                """+Hint(locked)+"WHERE id=@id AND object_id=@owner AND archived=0;",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            cmd.Parameters.Add("@owner",SqlDbType.BigInt).Value=owner;
            using var cancel=SqlReadCancellation.Register(cmd,token);
            using var row=SqlReadCancellation.ExecuteReader(cmd,token);
            if (!row.Read() || row.FieldCount!=20) throw Refused();
            string Text(int i)=>row.IsDBNull(i)?"":row.GetString(i);
            string Date(int i)=>row.IsDBNull(i)?"":row.GetDateTime(i).ToString("dd.MM.yyyy",CultureInfo.InvariantCulture);
            var print=new SqlServerKsRequisites.Values(owner,"",Text(11),"",Text(12),Text(13),Text(14),
                Text(15),Text(16),Text(17),Text(18),Text(19),Date(5),"");
            var card=new SqlServerAgreements.Values(id,owner,Text(1),Date(2),row.IsDBNull(3)?null:SqlInteger.ReadInt64(row,3),
                Text(4),Date(6),Text(7),Text(8),Text(9),Text(10),print);
            SqlWriteValue At(int i)=>SqlWriteValue.From(row.IsDBNull(i)?null:row.GetValue(i));
            var result=new Card(card,At(0),Array.AsReadOnly(Enumerable.Range(1,19).Select(At).ToArray()));
            if (row.Read() || row.NextResult()) throw Refused();
            return result;
        }
    }
}

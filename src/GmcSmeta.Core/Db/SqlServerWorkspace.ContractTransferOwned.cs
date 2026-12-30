using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    internal sealed record TransferEndpoint(long Id,SqlWriteValue Name,SqlWriteValue Form,SqlWriteValue Site);
    internal sealed record TransferLegalStamp(string Version,DateTime CreatedUtc);
    internal const int MaxOwnedTransferMembers=(SqlWriteScopeLocks.MaxDomainRequests-12)/4;

    internal sealed class TransferOriginal
    {
        internal SqlWriteFeedCursor Cursor { get; }
        internal Guid Epoch => Cursor.ProtocolEpoch;
        internal long ContractId { get; }
        internal TransferEndpoint Source { get; }
        internal TransferEndpoint Destination { get; }
        internal SqlServerAgreements.Values Legal { get; }
        internal long SourceLegalId => Legal.Id;
        internal IReadOnlyList<SqlWriteValue> LegalSourceValues { get; }
        internal TransferLegalStamp LegalSourceStamp { get; }
        internal IReadOnlyList<TransferDocument> Documents { get; }
        internal string Baseline { get; }

        internal TransferOriginal(SqlWriteFeedCursor cursor,long contractId,TransferEndpoint source,
            TransferEndpoint destination,SqlServerAgreements.Values legal,IEnumerable<SqlWriteValue> native,
            IEnumerable<TransferDocument> documents,TransferLegalStamp stamp)
        {
            Cursor=cursor; ContractId=contractId; Source=source; Destination=destination; Legal=legal;
            LegalSourceValues=Array.AsReadOnly(native.ToArray());
            LegalSourceStamp=stamp;
            Documents=Array.AsReadOnly(documents.ToArray());
            ValidateTransferGroup(contractId,Documents);
            if(cursor.IsPartial || source.Id<=0 || destination.Id<=0 || source.Id==destination.Id ||
                legal.Id<=0 || legal.ObjectId!=source.Id || stamp is null ||
                stamp.Version is not {Length:16} || !stamp.Version.All(ch=>ch is >= '0' and <= '9' or >= 'A' and <= 'F') ||
                Documents.Any(d=>d.StageOf is not null || d.NativeHeader?.Locked.Value is not false) ||
                Documents.Any(d=>d.ObjectId!=source.Id || d.LegalId!=legal.Id || d.NativeHeader is null) ||
                Documents[0].BaseContractId!=null || Documents.Skip(1).Any(d=>d.BaseContractId!=contractId))
                throw new SqlWriteDependencyException("Нужны два действующих объекта и полный состав юридического договора.");
            RequireTransferSource(LegalSourceValues,legal);
            if(TransferScope(this).Requests.Count>SqlWriteScopeLocks.MaxDomainRequests)
                throw new SqlWriteDependencyException("Состав договора превышает предел одной операции.");
            Baseline=SqlActSignatureCommand.Digest(new
            {
                cursor.ProtocolEpoch,cursor.JournalTableObjectId,cursor.TrackingStartVersion,
                contractId,source,destination,legal,stamp,
                Native=LegalSourceValues.Select(TransferScalarWitness),
                Documents=Documents.Select(d=>new
                {
                    d.Id,d.Kind,d.ObjectId,d.StageOf,d.BaseContractId,d.Order,d.LegalId,
                    Header=TransferHeaderWitness(d.NativeHeader!)
                })
            });
        }

        internal void RequireSame(TransferOriginal current)
        {
            if(!current.Cursor.IsCompletedContinuationOf(Cursor) || ContractId!=current.ContractId || Source!=current.Source ||
                Destination!=current.Destination || Legal!=current.Legal || LegalSourceStamp!=current.LegalSourceStamp ||
                !LegalSourceValues.SequenceEqual(current.LegalSourceValues) || !Documents.SequenceEqual(current.Documents))
                throw new DBConcurrencyException("Состав, адрес или реквизиты переноса изменились. Откройте перенос заново.");
        }
    }

    private static object TransferScalarWitness(SqlWriteValue? value)=>new
    {
        Present=value is not null,
        Type=value?.Value?.GetType().Name,
        Value=value?.Value
    };

    private static IEnumerable<object> TransferHeaderWitness(TransferNativeHeader header)=>
        new[] {header.Number,header.Date,header.Company,header.Vat,header.Form,header.Locked,
            header.LockedBy,header.LockedAt,header.AnnexNumber}.Select(TransferScalarWitness);

    internal static SqlWriteScopePlan TransferScope(TransferOriginal original)
    {
        static SqlWriteScopeRequest Lock(SqlWriteEntity entity,long id,SqlWriteScopeRole role,
            SqlWriteLockMode mode=SqlWriteLockMode.Exclusive,string? partition=null)=>new(new(entity,id,role,partition),mode);
        var scope=new List<SqlWriteScopeRequest>();
        foreach(var endpoint in new[] {original.Source,original.Destination})
        {
            scope.Add(Lock(SqlWriteEntity.Object,endpoint.Id,SqlWriteScopeRole.State,SqlWriteLockMode.Shared));
            scope.Add(Lock(SqlWriteEntity.Object,endpoint.Id,SqlWriteScopeRole.Identity,SqlWriteLockMode.Shared));
            scope.Add(Lock(SqlWriteEntity.Object,endpoint.Id,SqlWriteScopeRole.Field,SqlWriteLockMode.Shared,"form"));
            scope.Add(Lock(SqlWriteEntity.Object,endpoint.Id,SqlWriteScopeRole.Membership));
        }
        foreach(var role in new[] {SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,
                     SqlWriteScopeRole.Membership,SqlWriteScopeRole.Aggregate})
            scope.Add(Lock(SqlWriteEntity.Agreement,original.SourceLegalId,role));
        foreach(var document in original.Documents)
            foreach(var role in new[] {SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,
                         SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure})
                scope.Add(Lock(SqlWriteEntity.Contract,document.Id,role));
        return new(scope);
    }

    internal static Task<TransferOriginal> CaptureOwnedTransferAsync(string cs,string nonce,long contractId,
        long sourceId,long destinationId,SqlWriteFeedCursor displayed,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(displayed);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            if(!SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct).Contains(SqlOwnedLegalTransfer.FixtureKind))
                throw new SqlWriteDependencyException("Перенос не подключён в этой базе S-01.");
            RequireOwnedLegalTransferShape(conn,tx,ct);
            var members=ReadTransferGroup(conn,tx,contractId,readLegal:true,
                captureNativeHeader:true,lockForWrite:false,token:ct,bounded:true);
            if(members[0].ObjectId!=sourceId)
                throw new SqlWriteDependencyException("Исходный объект изменился.");
            var original=ReadOwnedTransfer(conn,tx,cursor,contractId,sourceId,destinationId,members,ct);
            RequireTransferStageAndShipment(conn,tx,original.Documents.Select(d=>d.Id).ToHashSet(),ct,scoped:true);
            return original;
        },token);
    }

    private static TransferOriginal ReadOwnedTransfer(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,
        long contractId,long sourceId,long destinationId,IReadOnlyList<TransferDocument> group,CancellationToken token=default)
    {
        if(sourceId<=0 || destinationId<=0 || sourceId==destinationId)
            throw new SqlWriteDependencyException("Выберите другой действующий объект.");
        var legalId=group[0].LegalId??throw new SqlWriteDependencyException("Нет исходного юридического договора.");
        var endpoints=ReadTransferEndpoints(conn,tx,sourceId,destinationId,cursor,token);
        var legal=SqlServerAgreements.ReadEnabled(conn,sourceId,tx,token,agreementId:legalId)
            .SingleOrDefault(a=>a.Id==legalId)??throw new SqlWriteDependencyException("Исходный договор недоступен.");
        RequireEmptyLegalTransferDestination(conn,tx,destinationId,movedLegalId:null,token);
        RequireNoSeparateTransferHistory(conn,tx,group,legalId,sourceId,destinationId,token);
        RequireAdditionalOwnedTransferHistory(conn,tx,group,sourceId,destinationId,[legalId],token);
        var (native,stamp)=ReadOwnedTransferNative(conn,tx,legalId,sourceId,token);
        return new(cursor,contractId,endpoints.Source,endpoints.Destination,legal,native,group,stamp);
    }

    private static (TransferEndpoint Source,TransferEndpoint Destination) ReadTransferEndpoints(
        SqlConnection conn,SqlTransaction tx,long source,long destination,SqlWriteFeedCursor original,CancellationToken token)
    {
        using var command=new SqlCommand("SELECT id,name,form,site_full FROM dbo.objects"+TransferRangeHint(tx)+" "+"""
             WHERE id IN (@source,@destination) AND archived=0
             AND EXISTS (SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND epoch=@epoch
                 AND journal_table_object_id=@journal AND journal_tracking_begin_version=@tracking)
             ORDER BY id
            """,conn,tx);
        command.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=original.ProtocolEpoch;
        command.Parameters.Add("@journal",SqlDbType.Int).Value=original.JournalTableObjectId;
        command.Parameters.Add("@tracking",SqlDbType.BigInt).Value=original.TrackingStartVersion;
        command.Parameters.Add("@source",SqlDbType.BigInt).Value=source;
        command.Parameters.Add("@destination",SqlDbType.BigInt).Value=destination;
        using var cancellation=SqlReadCancellation.Register(command,token);
        using var row=SqlReadCancellation.ExecuteReader(command,token);
        SqlWriteValue Native(int i)=>SqlWriteValue.From(row.IsDBNull(i)?null:row.GetValue(i));
        TransferEndpoint Endpoint()
        {
            if(!row.Read()) throw new SqlWriteDependencyException("Объект переноса больше недоступен.");
            return new(SqlInteger.ReadInt64(row,0),Native(1),Native(2),Native(3));
        }
        var first=Endpoint(); var second=Endpoint();
        if(row.Read() || first.Id!=Math.Min(source,destination) || second.Id!=Math.Max(source,destination))
            throw new DBConcurrencyException("Не подтверждены оба объекта переноса.");
        return first.Id==source?(first,second):(second,first);
    }

    private static (IReadOnlyList<SqlWriteValue> Native,TransferLegalStamp Stamp) ReadOwnedTransferNative(SqlConnection conn,SqlTransaction tx,
        long legal,long obj,CancellationToken token)
    {
        using var command=new SqlCommand("SELECT "+SqlEmptyObjectAgreementCreate.NativeColumns+
            ",a.row_version,a.created_utc FROM dbo.agreements a"+TransferRangeHint(tx)+" WHERE a.id=@legal AND a.object_id=@owner AND a.archived=0",conn,tx);
        command.Parameters.Add("@legal",SqlDbType.BigInt).Value=legal;
        command.Parameters.Add("@owner",SqlDbType.BigInt).Value=obj;
        using var cancellation=SqlReadCancellation.Register(command,token);
        using var row=SqlReadCancellation.ExecuteReader(command,token);
        if(!row.Read()) throw new SqlWriteDependencyException("Исходный договор недоступен.");
        var native=SqlEmptyObjectAgreementCreate.ReadNativeValues(row,0);
        if(row.IsDBNull(19) || row.GetValue(19) is not byte[] {Length:8} version || row.IsDBNull(20))
            throw new SqlWriteDependencyException("Не подтверждена версия исходного юридического договора.");
        var stamp=new TransferLegalStamp(Convert.ToHexString(version),row.GetDateTime(20));
        if(row.Read() || row.NextResult()) throw new DBConcurrencyException("Неоднозначный исходный договор.");
        return (native,stamp);
    }

    private static string TransferRangeHint(SqlTransaction tx)=>
        tx.IsolationLevel==IsolationLevel.Snapshot?"":" WITH (HOLDLOCK)";

    private static void RequireEmptyLegalTransferDestination(SqlConnection conn,SqlTransaction tx,long destination,
        long? movedLegalId,CancellationToken token)
    {
        var hint=TransferRangeHint(tx);
        var allowed=movedLegalId is null?"":" AND (agreement_id IS NULL OR agreement_id<>@moved)";
        using var command=new SqlCommand("SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.contracts"+hint+
            " WHERE object_id=@destination"+allowed+") OR EXISTS (SELECT 1 FROM dbo.agreements"+
            hint+" WHERE object_id=@destination"+(movedLegalId is null?"":" AND id<>@moved")+
            ") THEN 1 ELSE 0 END",conn,tx);
        command.Parameters.Add("@destination",SqlDbType.BigInt).Value=destination;
        if(movedLegalId is long moved) command.Parameters.Add("@moved",SqlDbType.BigInt).Value=moved;
        if(SqlInteger.RequireInt64(SqlReadCancellation.Scalar(command,token))!=0)
            throw new SqlWriteDependencyException("Объект назначения должен быть пуст, в том числе без архивных договоров.");
    }

    // These records are keyed to the old legal ID / object (some would be left behind).
    private static void RequireNoSeparateTransferHistory(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<TransferDocument> group,long legalId,long source,long destination,CancellationToken token,bool detached=false)
    {
        var hint=TransferRangeHint(tx);
        var mainNumber=(group[0].NativeHeader?.Number.Value as string??"").Trim();
        using var command=new SqlCommand($$"""
            SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.agreement_files{{hint}} WHERE agreement_id=@legal)
                OR EXISTS (SELECT 1 FROM dbo.agreement_migration_links{{hint}} WHERE agreement_id=@legal)
                OR EXISTS (SELECT 1 FROM dbo.meta{{hint}} WHERE [key] IN (@group,@order,@initial,@deduct,@openSource,@openDestination))
                OR EXISTS (SELECT 1 FROM dbo.contracts c{{hint}} WHERE c.agreement_id=@legal AND
                    (c.locked=1 OR EXISTS (SELECT 1 FROM dbo.acts a{{hint}} WHERE a.contract_id=c.id)
                     OR EXISTS (SELECT 1 FROM dbo.attachments x{{hint}} WHERE x.contract_id=c.id)
                     OR EXISTS (SELECT 1 FROM dbo.agreement_migration_links m{{hint}} WHERE m.document_id=c.id)))
            THEN 1 ELSE 0 END;
            SELECT id FROM dbo.contracts{{hint}} WHERE agreement_id=@legal ORDER BY id;
            """,conn,tx);
        command.Parameters.Add("@legal",SqlDbType.BigInt).Value=legalId;
        foreach(var (key,value) in new (string,string)[] {
            ("@group",SqlServerKsExplicitGroups.Key(legalId)),("@order",SqlServerKsExplicitGroups.OrderKey(legalId)),
            ("@initial",SqlServerKsInitialCosts.Key(legalId)),("@deduct",SqlServerKsExplicitGroups.OptionalDeductionsKey(legalId)),
            ("@openSource",SqlServerKsContractScope.OpeningKey(source,mainNumber)),
            ("@openDestination",SqlServerKsContractScope.OpeningKey(destination,mainNumber))
        }) command.Parameters.Add(key,SqlDbType.NVarChar,512).Value=value;
        using var cancellation=SqlReadCancellation.Register(command,token);
        using var row=SqlReadCancellation.ExecuteReader(command,token);
        if(!row.Read() || SqlInteger.ReadInt64(row,0)!=0 || !row.NextResult())
            throw new SqlWriteDependencyException("У договора уже есть КС, файлы, настройки КС-3 или юридическая история.");
        var i=0;
        var ids=detached?[]:group.Select(d=>d.Id).Order().ToArray();
        while(row.Read())
            if(i>=ids.Length || SqlInteger.ReadInt64(row,0)!=ids[i++])
                throw new SqlWriteDependencyException("Состав юридического договора изменился.");
        if(i!=ids.Length) throw new SqlWriteDependencyException("Состав юридического договора изменился.");
    }

    private static AppliedContractTransfer BuildOwnedTransferPostimage(TransferOriginal original,long generatedId)
    {
        if(generatedId<=0 || generatedId==original.SourceLegalId)
            throw new DBConcurrencyException("Нет нового юридического договора назначения.");
        var clone=SqlEmptyObjectAgreementCreate.NativeValues(SqlServerAgreements.Validate(original.Legal)).ToArray();
        clone[2]=original.LegalSourceValues[2]; // Same native provider width as source.
        return new(original.ContractId,original.Source.Id,original.Destination.Id,original.SourceLegalId,
            generatedId,original.Documents.Select((d,index)=>d with
            {ObjectId=original.Destination.Id,Order=index+1,LegalId=generatedId}).ToArray(),
            new(original.LegalSourceValues,clone));
    }

    private static void VerifyOwnedTransferPostimage(SqlConnection conn,SqlTransaction tx,
        AppliedContractTransfer applied,TransferOriginal original,CancellationToken token=default)
    {
        VerifyTransferPostimage(conn,tx,applied.ContractId,applied.SourceId,applied.TargetId,
            applied.SourceLegalId,applied.TargetLegalId,applied.Documents,applied.LegalProof,scoped:true);
        if(ReadTransferEndpoints(conn,tx,applied.SourceId,applied.TargetId,original.Cursor,token)!=(original.Source,original.Destination))
            throw new DBConcurrencyException("Один из объектов переноса изменился.");
        RequireEmptyLegalTransferDestination(conn,tx,applied.TargetId,applied.TargetLegalId,token);
        RequireNoSeparateTransferHistory(conn,tx,applied.Documents,original.SourceLegalId,
            applied.SourceId,applied.TargetId,token,detached:true);
        RequireNoSeparateTransferHistory(conn,tx,applied.Documents,applied.TargetLegalId!.Value,
            applied.SourceId,applied.TargetId,token);
        RequireTransferStageAndShipment(conn,tx,applied.Documents.Select(d=>d.Id).ToHashSet(),token,scoped:true);
        RequireAdditionalOwnedTransferHistory(conn,tx,applied.Documents,applied.SourceId,applied.TargetId,
            [original.SourceLegalId,applied.TargetLegalId!.Value],token);
        var (_,stamp)=ReadOwnedTransferNative(conn,tx,original.SourceLegalId,applied.SourceId,token);
        if(stamp!=original.LegalSourceStamp)
            throw new DBConcurrencyException("Версия или время создания исходного договора изменились.");
    }

    internal sealed class SqlOwnedLegalTransfer : ISqlWriteAdapter
    {
        internal const string FixtureKind="fixture32_transfer_empty_legal_object";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind=>FixtureKind;
        private readonly TransferOriginal original;

        internal SqlOwnedLegalTransfer(string nonce,TransferOriginal original,Guid operation,Guid owner)
        {
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce))
                throw new ArgumentException("Нужен точный экземпляр S-01.",nameof(nonce));
            FixtureNonce=nonce; this.original=original;
            // Each object and moved document invalidates its displayed projection.
            // A generated SQL identity is stored separately in the protected receipt.
            var group=original.Documents.Select(d=>new SqlWriteChange(
                new(SqlWriteEntity.Contract,d.Id,"transfer_parent"),SqlWriteValue.From(original.Source.Id),
                SqlWriteValue.From(original.Destination.Id)));
            var owners=new[] {
                new SqlWriteChange(new(SqlWriteEntity.Object,original.Source.Id,"transfer_out"),
                    SqlWriteValue.From(original.ContractId),SqlWriteValue.From(null)),
                new SqlWriteChange(new(SqlWriteEntity.Object,original.Destination.Id,"transfer_in"),
                    SqlWriteValue.From(null),SqlWriteValue.From(original.ContractId))
            };
            Intent=new(operation,owner,FixtureKind,group.Concat(owners),
                [new(new(SqlWriteEntity.Agreement,original.SourceLegalId,"transfer_snapshot"),
                    SqlWriteValue.From(original.Baseline))],protocolEpoch:original.Epoch);
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            if(!SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(FixtureKind))
                throw new SqlWriteDependencyException("Перенос не подключён к квитанциям S-01.");
            return TransferScope(original);
        }

        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireExact(intent);
            RequireOwnedLegalTransferShape(conn,tx,default);
        }

        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
            throw new InvalidOperationException("Перенос требует проверки после записи квитанции.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            _=PrepareScope(intent);
            var ids=original.Documents.Select(d=>d.Id).ToArray();
            var audit=new List<WorkspaceAuditEvidence>(ids.Length);
            var applied=ApplyContractTransferInTransaction(conn,tx,original.ContractId,original.Source.Id,
                original.Destination.Id,ids,original,audit);
            var generated=applied.TargetLegalId??throw new DBConcurrencyException("Нет нового юридического договора.");
            var expected=BuildOwnedTransferPostimage(original,generated);
            RequireTransferDocumentPostimage(expected.Documents,applied.Documents);
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[generated])};
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            // Exact durable generated-ID slot is mandatory for this existing
            // typed path: no optional-column dynamic SQL and no guessed target.
            if(DecodeTransferReceipt(Intent,FixtureNonce,original.SourceLegalId,receipt.GeneratedIdentity,
                ReadTransferIdentity(conn,tx,default))!=generated)
                throw new DBConcurrencyException("Не подтверждён ID нового юридического договора.");
            VerifyOwnedTransferPostimage(conn,tx,expected,original);
            if(audit.Count!=ids.Length) throw new DBConcurrencyException("Часть записей переноса не подтверждена.");
            using var log=new SqlCommand("SELECT id,[user],entity,entity_id,action,details,contract_id,object_id "+
                "FROM dbo.change_log WHERE id=@id AND ts=@ts",conn,tx);
            var auditId=log.Parameters.Add("@id",SqlDbType.BigInt);
            var timestamp=log.Parameters.Add("@ts",SqlDbType.DateTime2);
            foreach(var entry in audit)
            {
                auditId.Value=entry.AuditId;
                timestamp.Value=entry.Timestamp;
                using var row=log.ExecuteReader();
                RequireExactWorkspaceAudit(row,entry);
            }
            return receipt;
        }

        internal Task<long> ReadConfirmedTargetLegalIdAsync(string cs,Guid owner,SqlWriteExecutionResult result,
            SqlWriteFeedCursor? displayed=null) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
                ReadConfirmedTargetLegalIdInSnapshot(conn,tx,owner,result,ct,displayed).LegalId,default);

        // Allows the UI to read both owner projections in the same admitted
        // Snapshot as acknowledgement; a superseded projection never invites replay.
        internal (long LegalId, SqlWriteFeedCursor Cursor) ReadConfirmedTargetLegalIdInSnapshot(SqlConnection conn,SqlTransaction tx,Guid owner,
            SqlWriteExecutionResult result,CancellationToken token,SqlWriteFeedCursor? displayed=null)
        {
            var ack=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
            var basis=SqlFeedSnapshot.RequireRecoveryBasis(original.Cursor,displayed);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,token,basis);
            var stored=ReadTransferIdentity(conn,tx,token);
            var generated=DecodeTransferReceipt(Intent,FixtureNonce,original.SourceLegalId,ack.GeneratedIdentity,stored);
            VerifyOwnedTransferPostimage(conn,tx,BuildOwnedTransferPostimage(original,generated),original,token);
            return (generated,cursor);
        }

        private byte[]? ReadTransferIdentity(SqlConnection conn,SqlTransaction tx,CancellationToken token) =>
            SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),token);

        internal static long DecodeTransferReceipt(SqlWriteIntent intent,string nonce,long source,
            byte[]? acknowledged,byte[]? stored)
        {
            if(stored is null || (acknowledged is not null && !acknowledged.AsSpan().SequenceEqual(stored)))
                throw new InvalidDataException("Не подтверждена квитанция переноса.");
            var generated=SqlWriteGeneratedIds.Decode(stored,intent,nonce,1).Single();
            if(generated==source) throw new InvalidDataException("Не подтверждён ID нового договора.");
            return generated;
        }

        private void RequireExact(SqlWriteIntent intent)
        {
            if(!StringComparer.Ordinal.Equals(intent.RequestFingerprint,Intent.RequestFingerprint))
                throw new ArgumentException("Нужен точный запрос подтверждённого переноса.",nameof(intent));
        }
    }
}

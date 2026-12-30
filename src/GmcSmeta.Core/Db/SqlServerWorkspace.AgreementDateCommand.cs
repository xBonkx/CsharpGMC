using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    // Explicit optional kind: no default installer row. The legal date is NOT
    // the date of the MAIN or its DOP; the actual current pair is proven per use.
    internal sealed class SqlAgreementDateCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_agreement_date";
        private const int DateOrdinal = 1; // SqlEmptyObjectAgreementCreate.NativeColumns
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly Basis original;
        private readonly DateTime? desired;
        private Basis? witnessed;
        internal int MainId => checked((int)original.MainId);
        internal int DopId => checked((int)original.DopId);

        internal sealed class Basis
        {
            internal Guid Epoch { get; }
            internal long ObjectId { get; }
            internal long AgreementId { get; }
            internal long MainId { get; }
            internal long DopId { get; }
            internal string Family { get; }
            internal string Version { get; }
            internal DateTime CreatedUtc { get; }
            internal IReadOnlyList<SqlWriteValue> Native { get; }
            internal DateTime? Date => (DateTime?)Native[DateOrdinal].Value;

            internal Basis(Guid epoch,long objectId,long agreementId,long mainId,long dopId,
                string family,string version,DateTime createdUtc,IEnumerable<SqlWriteValue> native)
            {
                ArgumentNullException.ThrowIfNull(native);
                var fields=native.ToArray();
                if(epoch==Guid.Empty || objectId<=0 || agreementId<=0 || mainId<=0 || dopId<=0 || mainId==dopId ||
                    !Hex(family,64) || !Hex(version,16) || fields.Length!=19 ||
                    fields.Any(value=>value is null) || fields[0].Value is not string {Length:>0 and <=200} ||
                    !IsNativeDate(fields[DateOrdinal].Value))
                    throw new SqlWriteDependencyException("Не подтверждена исходная дата и состав юридического договора.");
                Epoch=epoch;ObjectId=objectId;AgreementId=agreementId;MainId=mainId;DopId=dopId;
                Family=family;Version=version;CreatedUtc=createdUtc;Native=Array.AsReadOnly(fields);
            }

            internal bool Same(Basis? other) => other is not null &&
                Epoch==other.Epoch && ObjectId==other.ObjectId && AgreementId==other.AgreementId &&
                MainId==other.MainId && DopId==other.DopId && Family==other.Family &&
                Version==other.Version && CreatedUtc.ToBinary()==other.CreatedUtc.ToBinary() &&
                Native.SequenceEqual(other.Native);

            internal Basis After(DateTime? date,string version)
            {
                if(!IsNativeDate(date) || !Hex(version,16) || version==Version ||
                    Native[DateOrdinal].MatchesNative(date))
                    throw new SqlWriteDependencyException("Не подтверждено изменение нативной даты или версии договора.");
                var next=Native.ToArray();
                next[DateOrdinal]=SqlWriteValue.From(date);
                return new(Epoch,ObjectId,AgreementId,MainId,DopId,Family,version,CreatedUtc,next);
            }

            internal string OwnerDigest => SqlActSignatureCommand.Digest(new
            {
                Epoch,ObjectId,AgreementId,MainId,DopId,Family,Version,
                Created=CreatedUtc.ToBinary(),Native=Native.Select(TransferScalarWitness)
            });
        }

        // Document money/name/note are not a stale displayed CAS. The exact
        // physical empty documents are instead witnessed inside the writer and
        // must be byte-for-byte unchanged after the journal.
        private sealed record Native(Basis Basis,string MainDocument,string DopDocument);

        private static bool Hex(string? value,int size) => value is not null && value.Length==size &&
            value.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
        internal static bool IsNativeDate(object? value) => value is null ||
            value is DateTime {Kind:DateTimeKind.Unspecified} date && date.TimeOfDay==TimeSpan.Zero;

        internal SqlAgreementDateCommand(string nonce,Basis basis,string date,Guid session)
            : this(nonce,basis,SqlServerAgreements.Date(date),session) { }

        private SqlAgreementDateCommand(string nonce,Basis basis,DateTime? date,Guid session)
        {
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !IsNativeDate(date) ||
                basis.Native[DateOrdinal].MatchesNative(date))
                throw new SqlWriteDependencyException("Не подтверждено изменение даты юридического договора.");
            FixtureNonce=nonce;original=basis;desired=date;
            var operation=Guid.NewGuid();
            var target=new SqlWriteTarget(SqlWriteEntity.Agreement,basis.AgreementId,"agreement_date");
            Intent=new(operation,session,FixtureKind,
                [new(target,basis.Native[DateOrdinal],SqlWriteValue.From(date))],
                [new(new(SqlWriteEntity.Agreement,basis.AgreementId,"agreement_date_owner"),
                    SqlWriteValue.From(basis.OwnerDigest))],atomicGroupId:operation,protocolEpoch:basis.Epoch);
        }

        // Receipt-bound current version only; never invert an old legal row
        // merely because its date happens to match again after a peer edit.
        internal bool CanUndo(Guid session,SqlWriteExecutionResult result,Basis? current) =>
            witnessed is not null && witnessed.Same(current) && SqlWriteReceipt.IsConfirmed(session,Intent,result);

        internal SqlAgreementDateCommand Inverse(Guid session,SqlWriteExecutionResult result,Basis? current) =>
            CanUndo(session,result,current) ? new(FixtureNonce,witnessed!,original.Date,session)
                : throw new SqlWriteDependencyException("Нет собственной актуальной записи даты договора для отмены.");

        private void RequireExact(SqlWriteIntent intent)
        {
            if(!StringComparer.Ordinal.Equals(intent.RequestFingerprint,Intent.RequestFingerprint))
                throw new ArgumentException("Нужен точный запрос изменения даты.",nameof(intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            var requests=new List<SqlWriteScopeRequest>
            {
                new(new(SqlWriteEntity.Object,original.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Object,original.ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Agreement,original.AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
            };
            foreach(var doc in new[]{original.MainId,original.DopId})
                foreach(var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Identity,
                    SqlWriteScopeRole.Membership,SqlWriteScopeRole.Structure})
                    requests.Add(new(new(SqlWriteEntity.Contract,doc,role),SqlWriteLockMode.Shared));
            requests.Add(SqlPlainPositionRead.FieldScope(intent.Changes.Single().Target,SqlWriteLockMode.Exclusive));
            return new(requests);
        }

        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) => RequireExact(intent);

        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
            throw new InvalidOperationException("Дата договора требует конечной сверки после квитанции.");

        // Reuse the already reviewed legal transfer shape (native nullable
        // SQL DATE, exact legal columns, trusted owner FK, guarded ranges).
        // The extra indexed empty-document history keys are absence-only.
        private static readonly string EmptyHistoryRanges=SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
            [("smr_costs","contract_id",127,false),("spec_revisions","contract_id",127,false),
             ("price_history","contract_id",127,false)],minimumNvarcharBytes:128);

        internal const string DateFieldAvailabilitySql="""
            SELECT CONVERT(bit,CASE WHEN EXISTS(
              SELECT 1 FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.agreements',N'U')
                AND name COLLATE Latin1_General_100_BIN2=N'agreement_date' AND system_type_id=TYPE_ID(N'date')
                AND user_type_id=system_type_id AND max_length=3 AND is_nullable=1 AND is_computed=0)
              AND NOT EXISTS(SELECT 1 FROM sys.foreign_key_columns fk JOIN sys.columns c
                ON c.object_id=fk.referenced_object_id AND c.column_id=fk.referenced_column_id
                WHERE fk.referenced_object_id=OBJECT_ID(N'dbo.agreements',N'U')
                  AND c.name COLLATE Latin1_General_100_BIN2=N'agreement_date')
            THEN 1 ELSE 0 END);
            """;

        internal static bool ReviewedDateShape(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            if(!ReviewedOwnedLegalTransferShape(conn,tx,token) ||
                !SqlContractHeaderCommand.NumberIndexesPresent(conn,tx,token,linked:true)) return false;
            // Transfer's native shape rejects unknown incoming owners, but its
            // allowed tables must not contain a separate FK to this DATE key.
            using var dateField=new SqlCommand(DateFieldAvailabilitySql,conn,tx) {CommandTimeout=5};
            if(!SqlFlag.Require(SqlReadCancellation.Scalar(dateField,token))) return false;
            using var ranges=new SqlCommand(EmptyHistoryRanges,conn,tx) {CommandTimeout=5};
            return SqlReadCancellation.Scalar(ranges,token) is null;
        }

        private static bool DateKindEnabled(SqlConnection conn,SqlTransaction tx,CancellationToken token)
        {
            using var cmd=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1
                  AND DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind);
                """,conn,tx);
            cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=FixtureKind;
            return SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd,token))==1;
        }

        // Invoke only when preparing the existing legal date editor, not on
        // each object/card/navigation read. The exact archived-owner scan is
        // intentional for a legal metadata transition, never a generic cell gate.
        internal static Basis? CaptureForCard(SqlConnection conn,SqlTransaction tx,
            AgreementCardSnapshot card,SqlWriteFeedCursor cursor,CancellationToken token)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(cursor.IsPartial || card.ScopedCursor is not { } shown || !shown.IsSameCompletedCheckpoint(cursor) ||
                card.RequiresLegalSelection || card.LegalCards.Count!=1 || card.Documents.Count!=2 ||
                card.SelectedLegal is not {Id:>0,ObjectId:>0} legal || !DateKindEnabled(conn,tx,token)) return null;
            var docs=card.Documents.Select(d=>d.Document).ToArray();
            if(docs.Count(d=>d.Kind=="main")!=1 || docs.Count(d=>d.Kind=="dop")!=1) return null;
            var main=docs.Single(d=>d.Kind=="main");var dop=docs.Single(d=>d.Kind=="dop");
            if(main.BaseContractId.HasValue || dop.BaseContractId!=main.Id ||
                docs.Any(d=>d.Locked || d.IsStage || d.StageRest || d.IsKpArchived || d.ObjectId!=legal.ObjectId ||
                    d.LegalIdentity is not {ActiveCard:true} link || link.AgreementId!=legal.Id) ||
                !ReviewedDateShape(conn,tx,token)) return null;
            try
            {
                var native=Read(conn,tx,cursor.ProtocolEpoch,legal.ObjectId,legal.Id,main.Id,dop.Id,token);
                // The selected card was already displayed by the old UI. Do not
                // adopt a changed legal date/number/other native card as its basis.
                RequireTransferSource(native.Basis.Native,legal);
                return native.Basis;
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or DBConcurrencyException) { return null; }
        }

        private static Native Read(SqlConnection conn,SqlTransaction tx,Guid epoch,long owner,long agreement,
            long main,long dop,CancellationToken token)
        {
            if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted) ||
                epoch==Guid.Empty || owner<=0 || agreement<=0 || main<=0 || dop<=0 || main==dop)
                throw new SqlWriteDependencyException("Не подтверждены владелец, договор и его прямое ДС.");
            var write=tx.IsolationLevel==IsolationLevel.ReadCommitted;
            RequirePlainDatePair(conn,tx,owner,agreement,main,dop,token);
            var family=SqlContractHeaderCommand.ReadFamily(conn,tx,owner,agreement,null,write,token)
                ??throw new SqlWriteDependencyException("Состав договора или подписанные КС изменились.");
            var group=ReadTransferGroup(conn,tx,main,readLegal:true,captureNativeHeader:true,
                lockForWrite:write,token:token,bounded:true);
            if(group.Count!=2 || group[0].Id!=main || group[1].Id!=dop || group[0].Kind!="main" ||
                group[1].Kind!="dop" || group[0].BaseContractId is not null || group[1].BaseContractId!=main ||
                group.Any(d=>d.ObjectId!=owner || d.LegalId!=agreement || d.StageOf is not null ||
                    d.NativeHeader?.Locked.Value is not false))
                throw new SqlWriteDependencyException("Нужны одно обычное приложение и его прямое ДС без других связей.");
            var mainDocument=ReadEmptyDateDocument(conn,tx,owner,main,token);
            var dopDocument=ReadEmptyDateDocument(conn,tx,owner,dop,token);
            var (fields,stamp)=ReadOwnedTransferNative(conn,tx,agreement,owner,token);
            var legal=SqlServerAgreements.ReadEnabled(conn,owner,tx,token,agreementId:agreement)
                .SingleOrDefault(a=>a.Id==agreement)??throw new SqlWriteDependencyException("Юридический договор недоступен.");
            RequireTransferSource(fields,legal);
            // The existing KS opening key is based on the MAIN number, so use
            // only a native consistent ordinary family (no historical alias).
            if(fields[0].Value is not string number || string.IsNullOrWhiteSpace(number) ||
                !StringComparer.Ordinal.Equals(number,number.Trim()) ||
                group[0].NativeHeader!.Number.Value is not string mainNumber ||
                !StringComparer.Ordinal.Equals(number,mainNumber))
                throw new SqlWriteDependencyException("Не подтверждено точное совпадение номера договора и приложения.");
            RequireNoSeparateTransferHistory(conn,tx,group,agreement,owner,owner,token);
            SqlServerTrash.RequireNoIncomingOwnedAgreementDateHistory(conn,tx,owner,agreement,main,dop,
                scope=>RequireNoOwnedTransferOrderHistory(conn,tx,scope,token));
            var basis=new Basis(epoch,owner,agreement,main,dop,family,stamp.Version,stamp.CreatedUtc,fields);
            return new(basis,mainDocument,dopDocument);
        }

        // Existing family/transfer guards cover member/act/file/migration/KS
        // relationships. Check the remaining exact native empty/history keys
        // with already-reviewed leading indices, never a table-lock fallback.
        private static void RequirePlainDatePair(SqlConnection conn,SqlTransaction tx,long owner,long agreement,
            long main,long dop,CancellationToken token)
        {
            var hold=TransferRangeHint(tx);
            var range=hold.Length==0?"":",HOLDLOCK";
            using var cmd=new SqlCommand($"""
                SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.objects WITH(FORCESEEK{range}) WHERE id=@object AND archived=0)
                  AND (SELECT COUNT_BIG(*) FROM dbo.agreements WITH(FORCESEEK(IX_s1_subject_agreement_owner(object_id)){range})
                       WHERE object_id=@object)=1
                  AND (SELECT COUNT_BIG(*) FROM dbo.contracts WITH(FORCESEEK{range}) WHERE id IN(@main,@dop) AND object_id=@object
                       AND agreement_id=@agreement AND locked=0 AND stage_of IS NULL AND stage_no IS NULL AND stage_rest=0)=2
                  AND NOT EXISTS(SELECT 1 FROM dbo.smr_costs WITH(FORCESEEK{range}) WHERE contract_id IN(@main,@dop))
                  AND NOT EXISTS(SELECT 1 FROM dbo.spec_revisions WITH(FORCESEEK{range}) WHERE contract_id IN(@main,@dop))
                  AND NOT EXISTS(SELECT 1 FROM dbo.price_history WITH(FORCESEEK{range}) WHERE contract_id IN(@main,@dop))
                  AND NOT EXISTS(SELECT 1 FROM dbo.meta{hold} WHERE [key] IN(@mainArchive,@dopArchive))
                THEN 1 ELSE 0 END);
                """,conn,tx) {CommandTimeout=15};
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=owner;
            cmd.Parameters.Add("@agreement",SqlDbType.BigInt).Value=agreement;
            cmd.Parameters.Add("@main",SqlDbType.BigInt).Value=main;
            cmd.Parameters.Add("@dop",SqlDbType.BigInt).Value=dop;
            cmd.Parameters.Add("@mainArchive",SqlDbType.NVarChar,512).Value=KpArchiveKey(main);
            cmd.Parameters.Add("@dopArchive",SqlDbType.NVarChar,512).Value=KpArchiveKey(dop);
            if(!SqlFlag.Require(SqlReadCancellation.Scalar(cmd,token)))
                throw new SqlWriteDependencyException("Не подтверждены пустые исходные документы без финансовой или архивной истории.");
        }

        // Reuse the full native bounded witness used for own KP copy proof.
        // TOP(1) proves absence, without reading/calculating a populated estimate.
        private static string ReadEmptyDateDocument(SqlConnection conn,SqlTransaction tx,long owner,long document,
            CancellationToken token)
        {
            var hold=tx.IsolationLevel==IsolationLevel.Snapshot?"":",HOLDLOCK";
            using var cmd=new SqlCommand($"""
                SELECT c.id AS witness_id,c.* FROM dbo.contracts c WITH(FORCESEEK{hold})
                  WHERE c.id=@id AND c.object_id=@object;
                SELECT TOP(1) s.id AS witness_id,s.* FROM dbo.systems s WITH(FORCESEEK{hold})
                  WHERE s.contract_id=@id ORDER BY s.id;
                SELECT TOP(1) p.id AS witness_id,p.* FROM dbo.systems s WITH(FORCESEEK{hold})
                  JOIN dbo.positions p WITH(FORCESEEK{hold}) ON p.system_id=s.id
                  WHERE s.contract_id=@id ORDER BY p.id OPTION(FORCE ORDER, LOOP JOIN);
                """,conn,tx) {CommandTimeout=15};
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=document;
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=owner;
            using var registration=SqlReadCancellation.Register(cmd,token);
            using var reader=SqlReadCancellation.ExecuteReader(cmd,token,CommandBehavior.SequentialAccess);
            try{return SqlKpCopyDestinationProof.ReadNativeGraph(reader,document,[],[],token);}
            catch(Exception error)
            {
                // Same bounded reader behavior as the own-copy witness: do
                // not drain a rejected over-budget native text payload.
                try{cmd.Cancel();}catch(Exception ex) when(ex is SqlException or InvalidOperationException) {}
                if(error is SqlWriteDependencyException)
                    throw new SqlWriteDependencyException("Дата разрешена только для двух полностью пустых связанных документов.");
                throw;
            }
        }

        internal const string DateUpdateSql="""
            DECLARE @out TABLE(v binary(8) NOT NULL);
            UPDATE dbo.agreements SET agreement_date=@date
            OUTPUT inserted.row_version INTO @out(v)
            WHERE id=@id AND object_id=@object AND archived=0 AND row_version=CONVERT(binary(8),@version,2)
              AND (agreement_date=@old OR (agreement_date IS NULL AND @old IS NULL));
            SELECT CASE WHEN COUNT(*)=1 THEN MAX(CONVERT(varchar(16),v,2)) END FROM @out;
            """;

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireExact(intent);
            if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
                !DateKindEnabled(conn,tx,default) || !ReviewedDateShape(conn,tx,default))
                throw new SqlWriteDependencyException("Не допущено изменение юридической даты.");
            var before=Read(conn,tx,original.Epoch,original.ObjectId,original.AgreementId,
                original.MainId,original.DopId,default);
            if(!original.Same(before.Basis))
                throw new SqlWriteDependencyException("Изменились версия, дата или состав юридического договора.");
            using var cmd=new SqlCommand(DateUpdateSql,conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=original.AgreementId;
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=original.ObjectId;
            cmd.Parameters.Add("@version",SqlDbType.VarChar,16).Value=original.Version;
            cmd.Parameters.Add("@old",SqlDbType.Date).Value=(object?)original.Date??DBNull.Value;
            cmd.Parameters.Add("@date",SqlDbType.Date).Value=(object?)desired??DBNull.Value;
            if(cmd.ExecuteScalar() is not string version || !Hex(version,16) || version==original.Version)
                throw new DBConcurrencyException("Дата или версия юридического договора изменилась.");
            var expected=original.After(desired,version);
            var audit=LogOwnedAgreementSubject(conn,tx,original.ObjectId);
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            var after=Read(conn,tx,original.Epoch,original.ObjectId,original.AgreementId,
                original.MainId,original.DopId,default);
            if(!expected.Same(after.Basis) || before.MainDocument!=after.MainDocument || before.DopDocument!=after.DopDocument)
                throw new DBConcurrencyException("Не подтверждена новая дата или неизменность документов и остальных реквизитов.");
            using var log=new SqlCommand("SELECT id,[user],entity,entity_id,action,details,contract_id,object_id "+
                "FROM dbo.change_log WHERE id=@id AND ts=@ts",conn,tx);
            log.Parameters.Add("@id",SqlDbType.BigInt).Value=audit.AuditId;
            log.Parameters.Add("@ts",SqlDbType.DateTime2).Value=audit.Timestamp;
            using(var row=log.ExecuteReader()) RequireExactWorkspaceAudit(row,audit);
            witnessed=after.Basis;
            return receipt;
        }

        // Reconciliation can consume the durable receipt, never repeat a date
        // UPDATE. If the witnessed row version is superseded, show fresh data
        // with no own inverse instead of inventing a replacement history step.
        internal bool MatchesPublished(SqlConnection conn,SqlTransaction tx,Guid owner,
            SqlWriteExecutionResult result,CancellationToken token)
        {
            _=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(witnessed is null || !DateKindEnabled(conn,tx,token) || !ReviewedDateShape(conn,tx,token)) return false;
            try
            {
                return witnessed.Same(Read(conn,tx,original.Epoch,original.ObjectId,original.AgreementId,
                    original.MainId,original.DopId,token).Basis);
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or DBConcurrencyException) { return false; }
        }
    }
}

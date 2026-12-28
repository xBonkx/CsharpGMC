using System.Data;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Contract = GmcSmeta.Core.Db.SqlServerWorkspace.NewContractData;
using Kp = GmcSmeta.Core.Db.SqlEmptyKpCreateCommand;
using LegalProof = GmcSmeta.Core.Db.SqlExcelCreateCommand;

namespace GmcSmeta.Core.Db;

/// <summary>First empty DS of an ordinary MAIN, with an existing legal card and no stages or acts.</summary>
internal sealed class SqlEmptyDopCreateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_empty_dop_create";
    internal sealed record Basis(Kp.Basis Folder, LegalProof.LegalBase Main, LegalProof.LegalChoice Card,
        IReadOnlyList<long> LegalMembers);

    private static readonly UTF8Encoding StrictUtf8 = new(false,true);
    private readonly Basis original;
    private readonly Contract desired;
    private readonly int nextOrder;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private DocRow Parent => original.Main.Document;
    private long AgreementId => original.Card.Target.Id;
    private double Vat => (double)original.Card.Company.VatRate;

    internal static bool SupportsParent(DocRow doc) => !doc.Locked && SupportsRetainedParent(doc);

    internal static bool SupportsRetainedParent(DocRow doc) =>
        doc is { Id: >0, ObjectId: >0, Kind:"main", StageOf:null, StageNo:0, StageRest:false,
            BaseContractId:null, CompanyId:>0, LegalIdentity:{ ActiveCard:true, AgreementId:>0 } } &&
        doc.CompanyId == doc.LegalIdentity.CompanyId;

    internal SqlEmptyDopCreateCommand(string nonce, Basis source, Contract input, Guid operation, Guid owner)
    {
        var parent = source.Main.Document;
        var card = source.Card;
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            source.Folder.Cursor.IsPartial || source.Folder.Form is not (null or "") ||
            !SupportsParent(parent) || parent.ObjectId != source.Folder.ObjectId ||
            card.Target.Archived || card.Target.Id != parent.LegalIdentity!.AgreementId ||
            card.Target.ObjectId != parent.ObjectId || card.Target.CompanyId != parent.CompanyId ||
            card.Company.Id != parent.CompanyId || card.NativeVat is not double native || !double.IsFinite(native) ||
            native is <0d or >100d || card.Company.VatRate != Convert.ToDecimal(native) ||
            source.Folder.Members.Count >= Kp.MaxMembers ||
            !source.Folder.Members.Any(m=>m.Id==parent.Id && m.CompanyId==parent.CompanyId) ||
            !source.LegalMembers.Contains(parent.Id) ||
            input.Kind != "dop" || input.BaseContractId != parent.Id || input.AgreementId.HasValue ||
            !string.IsNullOrEmpty(input.AnnexNumber))
            throw new SqlWriteDependencyException("Нужно обычное основное приложение с действующим юридическим договором.");

        AgreementEditPolicy.ValidateNewDsParent(parent.LegalIdentity!.AgreementId,parent.CompanyId,input.CompanyId);
        FixtureNonce = nonce;
        original = source with
        {
            Folder = source.Folder with { Members = Array.AsReadOnly(source.Folder.Members.ToArray()) },
            LegalMembers = Array.AsReadOnly(source.LegalMembers.ToArray())
        };
        desired = SqlServerWorkspace.ValidateContract(input);
        nextOrder = checked((int)((original.Folder.Members.Max(m=>m.Order)??0L)+1));
        foreach(var value in new[]{source.Folder.Name,desired.Name,desired.Number,desired.Date})
            _=StrictUtf8.GetByteCount(value);
        var target=new SqlWriteTarget(SqlWriteEntity.Contract,parent.Id,"empty_dop_create");
        var fingerprint=SqlActSignatureCommand.Digest(new
        {
            Folder=original.Folder.Name, original.Folder.Form, original.Folder.Members,
            Parent=parent.Id, source.Main.Native, Agreement=AgreementId, Card=card.Native, original.LegalMembers,
            Vat=BitConverter.DoubleToInt64Bits(native),
            desired.Name, desired.Number, desired.Date, desired.CompanyId
        });
        Intent=new(operation,owner,FixtureKind,
            [new(target,SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N")))],
            [new(new(SqlWriteEntity.Contract,parent.Id,"empty_dop_original"),SqlWriteValue.From(fingerprint))],
            protocolEpoch:source.Folder.Cursor.ProtocolEpoch);
    }

    internal static Task<Basis> CaptureAsync(string connection,string nonce,DocRow expected,SqlWriteFeedCursor floor) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,token)=>
        {
            if(!SupportsParent(expected))
                throw new SqlWriteDependencyException("Проверьте основное приложение и его юридический договор.");
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,token,floor);
            if(!cursor.IsCompletedContinuationOf(floor) ||
                !SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,token).Contains(FixtureKind) ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token) ||
                !LegalProof.ReviewedLegalShape(conn,tx,token,ds:true))
                throw new SqlWriteDependencyException("Создание ДС не допущено в этой сессии SQL.");
            var folder=Kp.Read(conn,tx,expected.ObjectId,cursor,locked:false,token);
            var main=Workspace.ReadDocumentMetadata(conn,expected.Id,token,tx);
            var native=LegalProof.ReadDsBases(conn,tx,expected.ObjectId,expected.Id,null,token,
                lockExactParent:false,requireUnlocked:true);
            if(main is null || !SupportsParent(main) || main.ObjectId!=folder.ObjectId ||
                !native.TryGetValue(main.Id,out var parentWitness))
                throw new SqlWriteDependencyException("Поддерживается первое ДС к обычному приложению без этапов, актов и блокировки.");
            var agreement=main.LegalIdentity!.AgreementId!.Value;
            var card=LegalProof.ReadLegal(conn,tx,main.ObjectId,agreement,locked:false,token).SingleOrDefault()
                ?? throw new SqlWriteDependencyException("Не подтверждён юридический договор основания.");
            AgreementEditPolicy.ValidateNewDsParent(agreement,main.CompanyId,card.Company.Id);
            var members=LegalProof.ReadLegalMembers(conn,tx,main.ObjectId,agreement,locked:false,null,token);
            return new Basis(folder,new(main,parentWitness),card,members);
        },default);

    private void RequireExact(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint)
            throw new ArgumentException("Expected exact empty DS create intent.",nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        return new([
            new(new(SqlWriteEntity.Object,Parent.ObjectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object,Parent.ObjectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Agreement,AgreementId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,AgreementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Agreement,AgreementId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Contract,Parent.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,Parent.Id,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract,Parent.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive)
        ]);
    }

    private void RequireExactBasis(SqlConnection conn,SqlTransaction tx,long? generated)
    {
        var folder=Kp.Read(conn,tx,Parent.ObjectId,original.Folder.Cursor,locked:true,default);
        var added=generated is long id ? new Kp.Member(id,nextOrder,desired.CompanyId) : null;
        if(!Kp.MatchesMembership(original.Folder,folder,added) ||
            !LegalProof.ReadDsBases(conn,tx,Parent.ObjectId,Parent.Id,generated,default,requireUnlocked:true)
                .TryGetValue(Parent.Id,out var current) || current!=original.Main.Native ||
            !LegalProof.MatchesLegal(original.Card,LegalProof.ReadLegal(conn,tx,Parent.ObjectId,AgreementId,locked:true,default)) ||
            !original.LegalMembers.SequenceEqual(LegalProof.ReadLegalMembers(conn,tx,Parent.ObjectId,AgreementId,locked:true,generated,default)))
            throw new SqlWriteDependencyException("Данные основания, юридического договора или состав его документов изменились.");
    }

    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireExact(intent);
        if(!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default) ||
            !LegalProof.ReviewedLegalShape(conn,tx,default,ds:true))
            throw new SqlWriteDependencyException("Не подтверждена SQL-схема создания ДС.");
        RequireExactBasis(conn,tx,null);
    }

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        throw new InvalidOperationException("Empty DS creation requires protected post-journal verification.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
    {
        RequireExact(intent);
        var folder=original.Folder;
        var created=SqlServerWorkspace.InsertEmptyContract(conn,tx,Parent.ObjectId,desired,
            original.Card.Company.VatRate,folder.Form??"",verifiedOrder:nextOrder);
        if(created.Id>int.MaxValue || created.Order!=nextOrder ||
            SqlServerAgreements.AttachNewDocument(conn,tx,created.Id,validateNewAnnex:true)!=AgreementId)
            throw new DBConcurrencyException("Не подтверждены новое ДС, его порядок или привязка.");
        var audit=SqlServerWorkspace.LogCreatedEmptyContract(conn,tx,created.Id,folder.ObjectId,folder.Name,desired,captureExact:true)
            ?? throw new DBConcurrencyException("Не подтверждена история создания ДС.");
        var change=intent.Changes.Single();
        var generated=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,[created.Id]);
        var receipt=new SqlWriteReceipt(intent,[new(change.Target,change.Expected,change.Desired)]) { GeneratedIdentity=generated };
        SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        SqlServerWorkspace.VerifyCreatedContract(conn,tx,created,folder.ObjectId,desired,Vat,folder.Form??"",AgreementId);
        Kp.RequireEmptyAndAudit(conn,tx,created.Id,audit,"Созданное допсоглашение больше не пустое.");
        RequireExactBasis(conn,tx,created.Id);
        if(SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(intent),SqlWriteGeneratedIds.PayloadBytes(1),default) is not { } stored ||
            !generated.AsSpan().SequenceEqual(stored))
            throw new SqlWriteDependencyException("Не подтверждена квитанция создания ДС.");
        return receipt;
    }

    internal long DecodeConfirmedId(byte[]? stored,byte[]? acknowledged)
    {
        if(stored is null || acknowledged is not null && !acknowledged.AsSpan().SequenceEqual(stored))
            throw new InvalidDataException("Не подтверждён собственный ID нового ДС.");
        var id=SqlWriteGeneratedIds.Decode(stored,Intent,FixtureNonce,1).Single();
        if(id>int.MaxValue || id==Parent.Id || original.Folder.Members.Any(m=>m.Id==id))
            throw new InvalidDataException("Неверный ID нового ДС.");
        return id;
    }

    private bool CanPublish(DocRow? document,long id) =>
        document is { Kind:"dop", StageOf:null, StageNo:0, StageRest:false, Locked:false,
            LegalIdentity:{ ActiveCard:true, AnnexNumber:"" } } &&
        document.Id==id && document.ObjectId==Parent.ObjectId && document.BaseContractId==Parent.Id &&
        document.LegalIdentity.AgreementId==AgreementId && document.LegalIdentity.CompanyId==desired.CompanyId &&
        document.CompanyId==desired.CompanyId && document.Name==desired.Name &&
        document.Number==desired.Number && document.Date==desired.Date;

    internal Task<Kp.PublishedResult> ReadConfirmedAsync(string connection,Guid owner,SqlWriteExecutionResult result)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async<Kp.PublishedResult>(connection,FixtureNonce,(conn,tx,token)=>
        {
            var floor=original.Folder.Cursor;
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,token,floor);
            if(!cursor.IsCompletedContinuationOf(floor))
                throw new SqlWriteDependencyException("Не подтверждён снимок нового ДС.");
            var id=DecodeConfirmedId(SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(1),token),receipt.GeneratedIdentity);
            var parent=Workspace.ReadDocumentMetadata(conn,Parent.Id,token,tx);
            if(parent is null || !SupportsParent(parent) || parent.ObjectId!=Parent.ObjectId ||
                parent.LegalIdentity!.AgreementId!=AgreementId || parent.CompanyId!=Parent.CompanyId ||
                !CanPublish(Workspace.ReadDocumentMetadata(conn,checked((int)id),token,tx),id))
                return new(id,true,cursor);
            var navigation=Workspace.ReadScopedObjectNavigation(conn,tx,Parent.ObjectId,checked((int)id),cursor,token);
            return navigation.Object.Archived || !CanPublish(navigation.Documents.SingleOrDefault(d=>d.Id==id),id)
                ? new(id,true,cursor) : new(id,false,cursor,navigation);
        },default);
    }
}

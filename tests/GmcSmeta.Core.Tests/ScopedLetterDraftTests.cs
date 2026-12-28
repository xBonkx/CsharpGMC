using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedLetterDraftTests
{
    private static string Hash(string v)=>Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(v)));
    private static (LetterDocument Doc,SqlServerLetters.DraftBasis Basis) Basis()
    {
        var d=new LetterDocument{Id=Guid.NewGuid(),ObjectId=9,ContractId=12,AgreementId=3,Revision=2,
            Date="25.12.2026",Number="25.12-01",Subject="Исходная тема",Body="Текст"};
        var raw=JsonSerializer.Serialize(d,LettersRules.Json);
        var key=new SqlServerLetters.CardKey(d.Id,d.Revision,9,12,9,12);
        var header=new SqlServerLetters.ObjectLetterHeader(d.Number,d.Date,d.Subject,d.Recipient,d.Status);
        var time=new DateTime(123456);var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),4,1,7);
        var history=new SqlServerLetters.DraftHistory[]{new(7,1,time,raw.Length*2L,Hash(raw)),
            new(8,2,time,raw.Length*2L,Hash(raw))};
        return (d,new("abcdef0123456789abcdef0123456789",cursor,key,header,raw,time,time,history));
    }

    [Fact]
    public void ExistingDraftUsesTypedLetterIdentityAndExactAppendOnlyRevisionEvenForUndo()
    {
        var (d,basis)=Basis();var session=Guid.NewGuid();
        Assert.Null(SqlServerLetters.DraftCommand.Create(basis,d,Guid.NewGuid(),session));
        d.Subject="Исправлено";
        var command=Assert.IsType<SqlServerLetters.DraftCommand>(SqlServerLetters.DraftCommand.Create(basis,d,Guid.NewGuid(),session));
        Assert.True(command.Intent.NativeLetterDraft);
        Assert.True(command.Intent.HasGuidTargets);
        Assert.All(command.Intent.Expectations,e=>{Assert.Equal(SqlWriteEntity.Letter,e.Target.Entity);Assert.Equal(d.Id,e.Target.GuidId);});
        Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="revision" && c.Expected.MatchesNative(2L) && c.Desired.MatchesNative(3L));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="history_digest" && e.Expected.MatchesNative(basis.HistoryDigest));
        Assert.Contains(command.PrepareScope(command.Intent).Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Letter,d.Id,SqlWriteScopeRole.State));
        // No real process/runtime-generation admission in these in-memory tests.
        Assert.Throws<SqlWriteDependencyException>(command.Intent.RequireDurableTargets);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(command.Intent,basis.Nonce,[9L])};
        Assert.Equal(9L,SqlWriteGeneratedIds.Decode(receipt.GeneratedIdentity!,command.Intent,basis.Nonce,1).Single());
        var raw=JsonSerializer.Serialize(d,LettersRules.Json);
        var next=basis with {Key=basis.Key with {Revision=3},Header=basis.Header with {Subject=d.Subject},Raw=raw,
            History=[..basis.History,new(9,3,basis.Updated,raw.Length*2L,Hash(raw))]};
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var observed=new SqlServerLetters.DraftCommand.Confirmed(command,result,next,9);
        var inverse=command.CreateInverse(session,observed,Guid.NewGuid());
        Assert.Contains(inverse.Intent.Changes,c=>c.Target.Field=="revision" && c.Expected.MatchesNative(3L) && c.Desired.MatchesNative(4L));
        Assert.Contains(inverse.Intent.Changes,c=>c.Target.Field=="payload_digest" && c.Desired.MatchesNative(basis.Digest));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),observed,Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {Basis=next with {History=[next.History[1],next.History[2]]}},Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {HistoryId=8},Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {Basis=next with {Nonce="foreign"}},Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {Basis=next with {Cursor=new(Guid.NewGuid(),4,1,7)}},Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,observed with {Basis=next with {Cursor=new(basis.Cursor.ProtocolEpoch,4,1,99)}},Guid.NewGuid()));
    }

    [Theory]
    [InlineData("date")]
    [InlineData("number")]
    [InlineData("owner")]
    [InlineData("files")]
    [InlineData("release")]
    [InlineData("revision")]
    public void DraftDoesNotAdmitUnprovedNumberFileContextOrLifecycleChange(string drift)
    {
        var (d,b)=Basis();
        if(drift=="date")d.Date="24.12.2026";
        if(drift=="number")d.Number="25.12-02";
        if(drift=="owner")d.ObjectId=88;
        if(drift=="files")d.Files.Add(new(){Title="file",Path="files/a.pdf",Pages=1,Sha256=new string('a',64)});
        if(drift=="release")d.Releases.Add("exports/one.pdf");
        if(drift=="revision")d.Revision++;
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.DraftCommand.Create(b,d,Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void NativeDateAndNumberUseExactPayloadAndSortedYearLocksIncludingOwnInverse()
    {
        var (doc,basis)=Basis();
        basis=basis with {NumberingReady=true};
        var session=Guid.NewGuid();
        doc.Date="01.01.2027";doc.Number="01.01-03";doc.NumberAuto=true;
        var command=Assert.IsType<SqlServerLetters.DraftCommand>(SqlServerLetters.DraftCommand.Create(basis,doc,Guid.NewGuid(),session));
        Assert.Equal(new[]{2026,2027},command.NumberingYears);
        Assert.True(command.RequiresNumberAllocation);
        var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
        Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest" && c.Desired.MatchesNative(Hash(raw)));
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(command.Intent,basis.Nonce,[9L])};
        var post=basis with {Key=basis.Key with {Revision=3},Header=basis.Header with {Date=doc.Date,Number=doc.Number},Raw=raw,
            History=[..basis.History,new(9,3,basis.Updated,raw.Length*2L,Hash(raw))]};
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var confirmed=new SqlServerLetters.DraftCommand.Confirmed(command,result,post,9);
        var undo=command.CreateInverse(session,confirmed,Guid.NewGuid());
        Assert.False(undo.RequiresNumberAllocation);
        Assert.Equal(new[]{2026,2027},undo.NumberingYears);
        Assert.Contains(undo.Intent.Changes,c=>c.Target.Field=="payload_digest" && c.Desired.MatchesNative(basis.Digest));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,confirmed with {Basis=post with {NumberingReady=false}},Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,confirmed with {Basis=post with {Header=post.Header with {Number="foreign"}}},Guid.NewGuid()));

        var undoReceipt=new SqlWriteReceipt(undo.Intent,undo.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(undo.Intent,basis.Nonce,[10L])};
        var restored=post with {Key=post.Key with {Revision=4},Header=basis.Header,Raw=basis.Raw,
            History=[..post.History,new(10,4,basis.Updated,basis.Raw.Length*2L,basis.Digest)]};
        var redo=undo.CreateInverse(session,new(undo,new(SqlWriteExecutionState.ConfirmedApplied,undoReceipt),restored,10),Guid.NewGuid());
        Assert.False(redo.RequiresNumberAllocation);
        Assert.Contains(redo.Intent.Changes,c=>c.Target.Field=="payload_digest" && c.Desired.MatchesNative(Hash(raw)));
    }

    [Fact]
    public void NativeManualNumberAndAutoFlagDoNotAllocateButMissingShapeCannotWrite()
    {
        var (doc,basis)=Basis();
        var session=Guid.NewGuid();
        doc.Date="24.12.2026";doc.Number="manual";doc.NumberAuto=false;
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.DraftCommand.Create(basis,doc,Guid.NewGuid(),session));
        var admitted=basis with {NumberingReady=true};
        var command=Assert.IsType<SqlServerLetters.DraftCommand>(SqlServerLetters.DraftCommand.Create(admitted,doc,Guid.NewGuid(),session));
        Assert.Equal(new[]{2026},command.NumberingYears);
        Assert.False(command.RequiresNumberAllocation);
        var flagOnly=admitted.Document();flagOnly.NumberAuto=false;
        command=Assert.IsType<SqlServerLetters.DraftCommand>(SqlServerLetters.DraftCommand.Create(admitted,flagOnly,Guid.NewGuid(),session));
        Assert.False(command.RequiresNumberAllocation);
        Assert.Null(SqlServerLetters.DraftCommand.Create(admitted,admitted.Document(),Guid.NewGuid(),session));
    }

    [Fact]
    public void NativeNumberingRequiresRealUniqueShapeAndExactSharedAllocatorUnderWriterLock()
    {
        var sql=SqlServerLetters.DraftNumberingShapeSql;
        Assert.Contains("COLLATE Latin1_General_100_BIN2",sql);
        Assert.DoesNotContain("LOWER(",sql);
        Assert.DoesNotContain("REPLACE(",sql);
        Assert.Contains("is_unique=1",sql);
        Assert.Contains("ignore_dup_key=0",sql);
        Assert.Contains("key_ordinal>0)=2",sql);
        Assert.Contains("is_persisted=1",sql);
        Assert.Contains("datepart(year,[letter_date])",sql);
        Assert.Contains("upper(ltrim(rtrim([outgoing_number])))",sql);
        Assert.Contains("[outgoing_number]<>n",sql);
        var draft=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerLetters.Draft.cs");
        Assert.Contains("foreach(var year in NumberingYears)Lock",draft);
        Assert.Contains("nativeYearRange:true,holdNativeRange:true)!=proposed.Number",draft);
        Assert.Contains("RequireDraftNumberAvailable(conn,tx,proposed)",draft);
        Assert.Contains("ownInverse:true",draft);
        var core=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerLetters.DraftNumbering.cs");
        Assert.Contains("basis.SameImage(current)",core);
        Assert.Contains("Allocate(conn,tx,day,basis.Key.LetterId,nativeYearRange:true",core);
        Assert.Contains("UPDLOCK,HOLDLOCK,INDEX(UX_gmc_letters_year_number),FORCESEEK",core);
    }

    [Fact]
    public void ScopedRichLetterBodyUsesOnlyTypedXmlDecoderAndPreservesNativeNoOp()
    {
        var decoder=AppResourceSource.ReadSource("ScopedLetterRichBody.cs");
        Assert.Contains("DtdProcessing=DtdProcessing.Prohibit",decoder);
        Assert.Contains("XmlResolver=null",decoder);
        Assert.Contains("MaxDepth",decoder);
        Assert.Contains("new FlowDocument()",decoder);
        Assert.Contains("new Span()",decoder);
        Assert.Contains("new WpfList()",decoder);
        Assert.DoesNotContain("XamlReader",decoder);
        Assert.DoesNotContain("TextRange.Load",decoder);
        Assert.DoesNotContain("DataFormats.Xaml",decoder);
        var editor=AppResourceSource.ReadSource("LetterEditorWindow.ScopedDraft.cs");
        Assert.Contains("ScopedLetterRichBody.TryDecode(_letter.Body",editor);
        Assert.Contains("ScopedLetterRichBody.TryDecode(current",editor);
        Assert.Contains("if(current!=initial)",editor);
        Assert.DoesNotContain("LettersPdf.ReadBody(",editor);
        Assert.DoesNotContain("OwnBody",editor);
        var pdf=AppResourceSource.ReadSource("LettersPdf.cs");
        Assert.Contains("internal static FlowDocument ReadPlainBody",pdf);
        Assert.Contains("DtdProcessing = DtdProcessing.Prohibit",pdf);
        Assert.Contains("return unreadable",pdf);
    }

    [Fact]
    public async Task LatestDraftHistoryUsesExactRetainedPayloadWithoutConnecting()
    {
        var (doc,basis)=Basis();
        var witness=basis.History.Single(h=>h.Revision==basis.Key.Revision);
        var version=await SqlServerLetters.ReadScopedDraftHistoryVersionAsync("must-not-open-a-connection",basis,witness);
        Assert.Equal(witness.Revision,version.Revision);
        Assert.Equal(witness.SavedUtc,version.SavedUtc);
        Assert.Equal(doc.Subject,version.Snapshot.Subject);
        Assert.Equal(basis.Raw,JsonSerializer.Serialize(version.Snapshot,LettersRules.Json));
    }

    [Fact]
    public async Task ReadOnlyDraftHistoryOwnsExactUnsignedCardAndNeverNeedsWriterForLatest()
    {
        var (doc,basis)=Basis();
        var view=SqlServerLetters.ReadOnlyDraftHistory.Create(basis,basis.Document());
        Assert.True(view.Owns(basis.Document()));
        Assert.Equal(basis.History,view.History);
        var latest=view.History.Single(h=>h.Revision==basis.Key.Revision);
        var version=await view.ReadVersionAsync("must-not-open-a-connection",latest,default);
        Assert.Equal(latest.Revision,version.Revision);
        Assert.Equal(doc.Subject,version.Snapshot.Subject);
        Assert.Equal(basis.Raw,JsonSerializer.Serialize(version.Snapshot,LettersRules.Json));
        await Assert.ThrowsAsync<SqlWriteDependencyException>(()=>
            view.ReadVersionAsync("must-not-open-a-connection",latest with {Id=latest.Id+1},default));

        var foreign=basis.Document();foreign.ContractId=88;
        Assert.False(view.Owns(foreign));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ReadOnlyDraftHistory.Create(basis,foreign));
        var unbound=basis.Document();unbound.ObjectId=null;unbound.ContractId=null;
        Assert.False(view.Owns(unbound));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ReadOnlyDraftHistory.Create(
            basis with {Key=basis.Key with {BoundObject=null,BoundContract=null}},unbound));
        var stale=basis.Document();stale.Revision++;
        Assert.False(view.Owns(stale));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ReadOnlyDraftHistory.Create(basis,stale));
        var sent=basis.Document();sent.Sent=new();
        Assert.False(view.Owns(sent));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ReadOnlyDraftHistory.Create(basis,sent));
        var released=basis.Document();released.Releases.Add("exports/old.pdf");
        Assert.False(view.Owns(released));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ReadOnlyDraftHistory.Create(basis,released));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ReadOnlyDraftHistory.Create(
            basis with {History=Array.Empty<SqlServerLetters.DraftHistory>()},basis.Document()));
    }

    [Fact]
    public void ReadOnlyHistoryCapabilityDoesNotEnableTheDraftWriterOrOtherSnapshotActions()
    {
        var card=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerLetters.Card.cs");
        Assert.Contains("if(SqlRuntimeAdmission.GuidReaderReady && header.Status==\"Черновик\")",card);
        Assert.Contains("var exact=ReadDraftImage(conn,tx,nonce,cursor,key,ct);",card);
        Assert.Contains("if(writable)return (document,cursor,(DraftBasis?)exact,(ReadOnlyDraftHistory?)null);",card);
        Assert.Contains("return (document,cursor,(DraftBasis?)null,(ReadOnlyDraftHistory?)ReadOnlyDraftHistory.Create(exact,document));",card);
        Assert.Contains("return (letter, cursor,(DraftBasis?)null,(ReadOnlyDraftHistory?)null);",card);
        var capability=card[card.IndexOf("internal sealed class ReadOnlyDraftHistory",StringComparison.Ordinal)..
            card.IndexOf("internal static Task<(LetterDocument Letter,",StringComparison.Ordinal)];
        Assert.Contains("private readonly DraftBasis basis;",capability);
        Assert.Contains("ReadScopedDraftHistoryVersionAsync(connection,basis,witness,token)",capability);
        Assert.DoesNotContain("DraftCommand",capability);
        Assert.DoesNotContain("internal DraftBasis",capability);

        var route=AppResourceSource.ReadSource("MainWindow.ObjectLetterHeaders.cs");
        Assert.Contains("bool DetailCurrent()=>!ended && current() && ReferenceEquals(grid.SelectedItem,row);",route);
        Assert.Contains("card.History is {} history?LetterEditorWindow.ViewHistorySnapshot(card.Letter,plain,connection,history,DetailCurrent)",route);
        var scoped=AppResourceSource.ReadSource("LetterEditorWindow.ScopedDraft.cs");
        Assert.Contains("SqlRuntimeAdmission.GuidReaderReady",scoped);
        Assert.Contains("history.Owner() && history.View.Owns(_letter)",scoped);
        Assert.Contains("=>new(null,snapshot,connection,plain,scopedHistory:new(history,owner));",scoped);
        var editor=AppResourceSource.ReadSource("LetterEditorWindow.xaml.cs");
        Assert.Contains("SnapshotOnly => _legacyArchive is null && _scopedDraft is null",editor);
        Assert.Contains("bool history=action==HistoryButton && ScopedHistoryCurrent;",editor);
        Assert.Contains("action.IsEnabled=history;",editor);
        Assert.Contains("SnapshotOnly && !(allowReadOnly && allowHistorySnapshot && ScopedHistoryCurrent)",editor);
        Assert.Equal(3,editor.Split("allowHistorySnapshot:true",StringSplitOptions.None).Length-1);
        Assert.Contains("allowReadOnly:SnapshotOnly,allowHistorySnapshot:true",editor);
        Assert.Contains("bool readOnly=draft is null && history is not null;",scoped);
        Assert.Contains("if(!readOnly)\n            {\n                if(!await TrySaveScopedDraftAsync())return null;",scoped.Replace("\r\n","\n"));
        Assert.Contains("document=await history!.View.ReadCurrentDocumentAsync(_connectionString);",scoped);
        Assert.Contains("&& (_letter.UseScan?ReadOnlyScanMetadataReady:_readOnlyTextPreviewReady)",scoped);
        Assert.Contains("history!.View.ConfirmFile(file)",scoped);
        Assert.Contains("if(_scopedDraft is not null || _scopedHistoryOnly is not null){await OpenScopedFileAsync(f);return;}",editor);
        Assert.Contains("ReferenceEquals(historyOnly,_scopedHistoryOnly) && ScopedHistoryCurrent",editor);
        Assert.Contains("historyOnly!.View.ReadVersionAsync(_connectionString,witnessed[index],token)",editor);
    }

    [Fact]
    public void ReadOnlyCurrentDocumentRequiresSameExactNativeImageWithoutWriter()
    {
        var (doc,basis)=Basis();
        var history=SqlServerLetters.ReadOnlyDraftHistory.Create(basis,basis.Document());
        var exact=history.ConfirmCurrentDocument(SqlServerLetters.ReadOnlyDraftHistory.Create(basis,basis.Document()));
        Assert.Equal(doc.Id,exact.Id);Assert.Equal(doc.Body,exact.Body);Assert.Equal(basis.Key.Revision,exact.Revision);
        var peer=basis with {Updated=basis.Updated.AddTicks(1)};
        Assert.Throws<SqlWriteDependencyException>(()=>history.ConfirmCurrentDocument(SqlServerLetters.ReadOnlyDraftHistory.Create(peer,peer.Document())));
        doc.Body="peer changed body";var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
        peer=basis with {Raw=raw,History=[basis.History[0],basis.History[1] with {Bytes=raw.Length*2L,Digest=Hash(raw)}]};
        Assert.Throws<SqlWriteDependencyException>(()=>history.ConfirmCurrentDocument(SqlServerLetters.ReadOnlyDraftHistory.Create(peer,peer.Document())));
        exact.Body="local copy";
        Assert.Equal(basis.Document().Body,history.ConfirmCurrentDocument(history).Body);
    }

    [Fact]
    public void ReadOnlyDraftAttachmentProofNeverExposesEditableBasisOrAcceptsChangedImage()
    {
        var (doc,basis)=Basis();var file=new LetterAttachment{Id=Guid.NewGuid(),Title="QA",Sha256=new string('a',64),Pages=1};
        file.Path=$"files/{file.Id:N}.pdf";doc.Files.Add(file);
        var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
        basis=basis with {Raw=raw,FileMetadataReady=true,History=[basis.History[0],basis.History[1] with {Bytes=raw.Length*2L,Digest=Hash(raw)}]};
        var history=SqlServerLetters.ReadOnlyDraftHistory.Create(basis,basis.Document());
        Assert.True(history.FileMetadataReady);
        Assert.Equal(file.Id,history.ConfirmFile(file).Id);
        Assert.True(SqlServerLetters.DraftAttachmentMatches(file,history.ConfirmPriorFile(basis,file)));
        Assert.Throws<SqlWriteDependencyException>(()=>history.ConfirmPriorFile(basis with {Updated=basis.Updated.AddTicks(1)},file));
        Assert.Throws<SqlWriteDependencyException>(()=>history.ConfirmPriorFile(basis with {Key=basis.Key with {BoundContract=11}},file));
        Assert.Throws<SqlWriteDependencyException>(()=>history.ConfirmPriorFile(basis with {FileMetadataReady=false},file));
        file.Sha256=new string('b',64);
        Assert.Throws<SqlWriteDependencyException>(()=>history.ConfirmFile(file));
        Assert.DoesNotContain(typeof(SqlServerLetters.ReadOnlyDraftHistory).GetMembers(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic),m=>
            m is System.Reflection.MethodInfo method && method.ReturnType==typeof(SqlServerLetters.DraftBasis));
    }

    [Fact]
    public void HistoricalDraftPayloadRequiresExactNativeRowAndSameBoundOwner()
    {
        var (doc,basis)=Basis();
        doc.Subject="older";doc.Body="older body";
        var olderRaw=JsonSerializer.Serialize(doc,LettersRules.Json);
        var witness=basis.History[0] with {Bytes=olderRaw.Length*2L,Digest=Hash(olderRaw)};
        basis=basis with {History=[witness,basis.History[1]]};
        var version=SqlServerLetters.ConfirmDraftHistoryPayload(basis,witness,olderRaw);
        Assert.Equal(witness.Revision,version.Snapshot.Revision);
        Assert.Equal("older body",version.Snapshot.Body);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ConfirmDraftHistoryPayload(basis,witness with {Id=witness.Id+100},olderRaw));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ConfirmDraftHistoryPayload(basis,witness with {SavedUtc=witness.SavedUtc.AddTicks(1)},olderRaw));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ConfirmDraftHistoryPayload(basis,witness,olderRaw.Replace("older body","OLDER BODY")));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ConfirmDraftHistoryPayload(basis with {History=[witness,witness]},witness,olderRaw));
        doc.ContractId=88;
        var foreign=JsonSerializer.Serialize(doc,LettersRules.Json);
        var foreignWitness=witness with {Bytes=foreign.Length*2L,Digest=Hash(foreign)};
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ConfirmDraftHistoryPayload(
            basis with {History=[foreignWitness,basis.History[1]]},foreignWitness,foreign));
        doc.ContractId=null;doc.ObjectId=null;
        var unbound=JsonSerializer.Serialize(doc,LettersRules.Json);
        var unboundWitness=witness with {Bytes=unbound.Length*2L,Digest=Hash(unbound)};
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.ConfirmDraftHistoryPayload(
            basis with {History=[unboundWitness,basis.History[1]]},unboundWitness,unbound));
    }

    [Fact]
    public void NativeDraftHistoryButtonUsesRetainedMetadataAndAddressedReadOnlyVersion()
    {
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerLetters.Draft.cs");
        Assert.Contains("DraftRootSelectSql",sql);
        Assert.Contains("ReadDraftRoot(reader,basis.Key)",sql);
        Assert.Contains("WHERE id=@history AND letter_id=@id",sql);
        Assert.Contains("root.Raw!=basis.Raw",sql);
        Assert.Contains("ConfirmDraftHistoryPayload(basis,witness,raw)",sql);
        Assert.Contains("Hash(raw)!=witness.Digest",sql);
        var editor=AppResourceSource.ReadSource("LetterEditorWindow.xaml.cs");
        var graph=editor[editor.IndexOf("private async void History_Click",StringComparison.Ordinal)..
            editor.IndexOf("private void Close_Click",StringComparison.Ordinal)];
        Assert.Contains("(basis?.History??historyOnly!.View.History)",graph);
        Assert.Contains(".OrderByDescending(h=>h.Revision).ThenByDescending(h=>h.Id)",graph);
        Assert.Contains("ReadScopedDraftHistoryVersionAsync",graph);
        Assert.Contains("ReferenceEquals(draft.Basis,basis)",graph);
        Assert.Contains("ReferenceEquals(active,request)",graph);
        Assert.Contains("LettersPdf.SnapshotBodyText(d.Body)",graph);
        Assert.DoesNotContain("LettersPdf.BodyText",graph);
        Assert.DoesNotContain("TrySaveAsync()",graph);
        Assert.DoesNotContain("_commitUncertain = false",graph);
        Assert.Contains("action!=HistoryButton",AppResourceSource.ReadSource("LetterEditorWindow.ScopedDraft.cs"));
    }

    private static (LetterDocument Doc,SqlServerLetters.DraftBasis Basis) FileBasis(bool ready=true,bool orderReady=true)
    {
        var (doc,basis)=Basis();
        for(int i=0;i<3;i++)
        {
            var id=Guid.NewGuid();
            doc.Files.Add(new(){Id=id,Title=i==0?"  A  ":$"file {i}",Path=$"files/{id:N}.pdf",
                Pages=i+1,Sha256=new string((char)('a'+i),64),Included=i!=0});
        }
        var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
        return (doc,basis with {Raw=raw,FileMetadataReady=ready,FileOrderReady=orderReady,
            History=basis.History.Select(h=>h with {Bytes=raw.Length*2L,Digest=Hash(raw)}).ToArray()});
    }

    private static SqlServerLetters.DraftCommand.Confirmed ConfirmFileCommand(SqlServerLetters.DraftCommand command,
        SqlServerLetters.DraftBasis before,string raw,long historyId)
    {
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=SqlWriteGeneratedIds.Encode(command.Intent,before.Nonce,[historyId])};
        var decoded=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),command.Intent);
        Assert.Equal(receipt.Changes.ToArray(),decoded.Changes.ToArray());
        var revision=before.Key.Revision+1;
        var post=before with {Key=before.Key with {Revision=revision},Raw=raw,
            History=[..before.History,new(historyId,revision,before.Updated,raw.Length*2L,Hash(raw))]};
        return new(command,new(SqlWriteExecutionState.ConfirmedApplied,receipt),post,historyId);
    }

    private static SqlServerLetters.DraftCommand.Confirmed ConfirmHeaderCommand(SqlServerLetters.DraftCommand command,
        SqlServerLetters.DraftBasis before,string raw,long historyId)
    {
        var confirmed=ConfirmFileCommand(command,before,raw,historyId);
        var doc=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)!;
        return confirmed with {Basis=confirmed.Basis with {Header=before.Header with
            {Subject=doc.Subject,Recipient=doc.Recipient,Date=doc.Date,Number=doc.Number.Trim()}}};
    }

    [Fact]
    public void RepeatedOrdinaryHeaderSavesUndoRedoThroughOnlyContiguousOwnNativeHistory()
    {
        var (_,initial)=Basis();var session=Guid.NewGuid();var current=initial;
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        long historyId=8;
        void Apply(SqlServerLetters.DraftCommand command,string raw,int direction)
        {
            Assert.False(command.RequiresNumberAllocation);
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="revision" &&
                c.Expected.MatchesNative(current.Key.Revision) && c.Desired.MatchesNative(current.Key.Revision+1));
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="history_digest" && e.Expected.MatchesNative(current.HistoryDigest));
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest" &&
                c.Expected.MatchesNative(current.Digest) && c.Desired.MatchesNative(Hash(raw)));
            var confirmed=ConfirmHeaderCommand(command,current,raw,++historyId);
            history.Accept(current,confirmed,direction);
            Assert.Same(confirmed,history.LastAccepted);
            Assert.Equal(current.History,confirmed.Basis.History.Take(current.History.Count));
            Assert.Equal(historyId,confirmed.Basis.History[^1].Id);
            current=confirmed.Basis;
        }
        string Save(Action<LetterDocument> edit)
        {
            var doc=current.Document();edit(doc);var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
            Apply(SqlServerLetters.DraftCommand.Create(current,doc,Guid.NewGuid(),session)!,raw,0);
            return raw;
        }
        void Move(bool undo,string raw)=>Apply(Assert.IsType<SqlServerLetters.DraftCommand>(
            history.CreateInverse(current,undo,Guid.NewGuid())),raw,undo?-1:1);

        string a=Save(d=>d.Subject="A");
        string b=Save(d=>d.Recipient="B \\\"quoted\\\"");
        string c=Save(d=>d.Subject="C длиннее текста");
        string e=Save(d=>d.Subject="D");
        Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        Assert.Null(history.CreateInverse(initial,true,Guid.NewGuid()));
        Assert.Null(history.CreateInverse(current with {History=[..current.History]},true,Guid.NewGuid()));
        // A same-looking peer snapshot or a changed audit must never be
        // substituted for the exact current own confirmed basis.
        Assert.Null(history.CreateInverse(current with {History=[..current.History.Take(current.History.Count-1),
            current.History[^1] with {Digest=Hash("foreign")}]},true,Guid.NewGuid()));
        foreach(string raw in new[]{c,b,a,initial.Raw})Move(true,raw);
        Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        foreach(string raw in new[]{a,b,c,e})Move(false,raw);
        Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        foreach(string raw in new[]{c,b,a,initial.Raw})Move(true,raw);
        Assert.Equal(initial.Raw,current.Raw);
        Assert.Equal(initial.Key.Revision+16,current.Key.Revision);
        Assert.Equal(initial.History.Count+16,current.History.Count);
        Assert.Equal(initial.History,current.History.Take(initial.History.Count));
        Assert.Equal(16,current.History.Skip(initial.History.Count).Select(h=>h.Id).Distinct().Count());
        Assert.False(history.CanUndo);Assert.True(history.CanRedo);
    }

    private static SqlServerLetters.DraftBasis ManualNumberingHistoryBasis()
    {
        var (doc,basis)=FileBasis();doc.NumberAuto=false;
        var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
        return basis with {Raw=raw,NumberingReady=true,
            History=basis.History.Select(h=>h with {Bytes=raw.Length*2L,Digest=Hash(raw)}).ToArray()};
    }

    [Theory]
    [InlineData(true)] // date crosses the native uniqueness year, number unchanged
    [InlineData(false)] // manual number only, date unchanged
    public void HeaderAndSingleManualNumberingLiteralRetainOnlyExactOwnNativeHistory(bool date)
    {
        var initial=ManualNumberingHistoryBasis();var current=initial;var session=Guid.NewGuid();
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);long id=8;
        void Apply(SqlServerLetters.DraftCommand command,string raw,int direction)
        {
            var expected=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)!;
            Assert.False(expected.NumberAuto);Assert.False(command.RequiresNumberAllocation);
            Assert.Equal(new[]{LettersRules.ParseDate(current.Document().Date).Year,LettersRules.ParseDate(expected.Date).Year}.Distinct().Order(),command.NumberingYears);
            Assert.Equal(2,command.Intent.Changes.Count);
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest" && c.Expected.MatchesNative(current.Digest) && c.Desired.MatchesNative(Hash(raw)));
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="history_digest" && e.Expected.MatchesNative(current.HistoryDigest));
            var observed=ConfirmHeaderCommand(command,current,raw,++id);
            history.Accept(current,observed,direction);
            Assert.Same(observed,history.LastAccepted);Assert.Equal(current.History,observed.Basis.History.Take(current.History.Count));
            current=observed.Basis;
            Assert.Equal(expected.Number,current.Header.Number);Assert.Equal(expected.Date,current.Header.Date);
            Assert.Equal(initial.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Title,f.Included)),
                current.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Title,f.Included)));
        }
        string Save(Action<LetterDocument> edit)
        {
            var doc=current.Document();edit(doc);var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
            Apply(SqlServerLetters.DraftCommand.Create(current,doc,Guid.NewGuid(),session)!,raw,0);return raw;
        }
        void Move(bool undo,string raw)=>Apply(Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(current,undo,Guid.NewGuid())),raw,undo?-1:1);
        string a=Save(d=>d.Subject="mixed subject");
        string b=Save(d=>{if(date)d.Date="02.01.2027";else d.Number="manual-02";});
        Assert.Null(history.CreateInverse(current with {History=[..current.History]},true,Guid.NewGuid()));
        Move(true,a);Assert.True(history.CanUndo);Assert.True(history.CanRedo);
        Move(true,initial.Raw);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Move(false,a);Move(false,b);Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        Move(true,a);Move(true,initial.Raw);
        Assert.Equal(initial.Raw,current.Raw);Assert.Equal(initial.Key.Revision+8,current.Key.Revision);
        Assert.Equal(initial.History.Count+8,current.History.Count);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
    }

    [Theory]
    [InlineData(false)] // existing Subject -> Body chain
    [InlineData(true)] // Subject -> manual cross-year Date -> Body
    public void HeaderAndOneBoundedBodyLiteralRetainOnlyExactOwnNativeHistory(bool dateStep)
    {
        var initial=ManualNumberingHistoryBasis();var current=initial;var session=Guid.NewGuid();
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);long id=8;
        void Apply(SqlServerLetters.DraftCommand command,string raw,int direction)
        {
            var expected=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)!;
            Assert.False(command.RequiresNumberAllocation);Assert.False(expected.NumberAuto);
            Assert.Equal(new[]{LettersRules.ParseDate(current.Document().Date).Year,LettersRules.ParseDate(expected.Date).Year}.Distinct().Order(),command.NumberingYears);
            Assert.Equal(2,command.Intent.Changes.Count);
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest" && c.Expected.MatchesNative(current.Digest) && c.Desired.MatchesNative(Hash(raw)));
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="history_digest" && e.Expected.MatchesNative(current.HistoryDigest));
            var observed=ConfirmHeaderCommand(command,current,raw,++id);
            history.Accept(current,observed,direction);
            Assert.Same(observed,history.LastAccepted);Assert.Equal(current.History,observed.Basis.History.Take(current.History.Count));
            current=observed.Basis;
            Assert.Equal(initial.Header.Number,current.Header.Number);Assert.Equal(expected.Date,current.Header.Date);
            Assert.Equal(initial.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Title,f.Included)),
                current.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Title,f.Included)));
        }
        string Save(Action<LetterDocument> edit)
        {
            var doc=current.Document();edit(doc);var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
            Apply(SqlServerLetters.DraftCommand.Create(current,doc,Guid.NewGuid(),session)!,raw,0);return raw;
        }
        void Move(bool undo,string raw)=>Apply(Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(current,undo,Guid.NewGuid())),raw,undo?-1:1);
        string a=Save(d=>d.Subject="body subject");
        string numbered=dateStep?Save(d=>d.Date="02.01.2027"):a;
        string b=Save(d=>d.Body="single literal Body: \"quoted\" \n {literal}");
        Assert.Null(history.CreateInverse(current with {History=[..current.History]},true,Guid.NewGuid()));
        Move(true,numbered);Assert.True(history.CanUndo);Assert.True(history.CanRedo);
        if(dateStep){Move(true,a);Assert.True(history.CanUndo);Assert.True(history.CanRedo);}
        Move(true,initial.Raw);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Move(false,a);if(dateStep)Move(false,numbered);Move(false,b);Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        Move(true,numbered);if(dateStep)Move(true,a);Move(true,initial.Raw);
        int operations=dateStep?12:8;
        Assert.Equal(initial.Raw,current.Raw);Assert.Equal(initial.Key.Revision+operations,current.Key.Revision);
        Assert.Equal(initial.History.Count+operations,current.History.Count);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
    }

    [Theory]
    [InlineData(false)] // actual Subject -> Greeting -> Signer editor sequence
    [InlineData(true)] // same exact history also retains a separate Sender literal
    public void OrdinaryAndCompoundEditorSavesUseCommonExactOwnLiteralHistory(bool sender)
    {
        var initial=ManualNumberingHistoryBasis();var current=initial;var session=Guid.NewGuid();long id=8;
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        void Apply(SqlServerLetters.DraftCommand command,string raw,int direction)
        {
            Assert.False(command.RequiresNumberAllocation);Assert.Equal(2,command.Intent.Changes.Count);
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest"&&c.Expected.MatchesNative(current.Digest)&&c.Desired.MatchesNative(Hash(raw)));
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="history_digest"&&e.Expected.MatchesNative(current.HistoryDigest));
            var observed=ConfirmHeaderCommand(command,current,raw,++id);
            history.Accept(current,observed,direction);Assert.Same(observed,history.LastAccepted);
            Assert.Equal(current.History,observed.Basis.History.Take(current.History.Count));current=observed.Basis;
            Assert.Equal(initial.Header.Number,current.Header.Number);Assert.Equal(initial.Header.Date,current.Header.Date);
            Assert.Equal(initial.Document().Files.Select(f=>(f.Id,f.Title,f.Path,f.Sha256,f.Included)),
                current.Document().Files.Select(f=>(f.Id,f.Title,f.Path,f.Sha256,f.Included)));
        }
        string Save(Action<LetterDocument> edit)
        {var doc=current.Document();edit(doc);var raw=JsonSerializer.Serialize(doc,LettersRules.Json);Apply(SqlServerLetters.DraftCommand.Create(current,doc,Guid.NewGuid(),session)!,raw,0);return raw;}
        void Move(bool undo,string raw)=>Apply(Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(current,undo,Guid.NewGuid())),raw,undo?-1:1);
        var raws=new List<string>{initial.Raw,Save(d=>d.Subject="next topic")};
        if(sender)raws.Add(Save(d=>d.Sender="one sender"));
        raws.Add(Save(d=>d.Greeting="one greeting"));raws.Add(Save(d=>d.Signer="one signer"));
        // Company picker applies two nonadjacent literals in a single Save.
        // Another ordinary multi-field Save must not strand that own step.
        raws.Add(Save(d=>{d.Sender="Longer company string";d.Signer="S";}));
        raws.Add(Save(d=>{d.Subject="Z";d.Recipient="A\nB";d.Body="line 1\nline 2";d.Greeting="";}));
        raws.Add(Save(d=>d.Recipient="another recipient"));
        foreach(var raw in raws.Take(raws.Count-1).Reverse())Move(true,raw);
        Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        foreach(var raw in raws.Skip(1))Move(false,raw);
        Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        foreach(var raw in raws.Take(raws.Count-1).Reverse())Move(true,raw);
        Assert.Equal(initial.Raw,current.Raw);Assert.Equal(initial.Key.Revision+(raws.Count-1)*4,current.Key.Revision);
        Assert.Equal(initial.History.Count+(raws.Count-1)*4,current.History.Count);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
    }

    [Theory]
    [InlineData(false)] // company header pair exceeds the bound only in aggregate
    [InlineData(true)] // escape-expanded Sender exceeds retained literal bound
    public void OversizedOrdinaryHeaderSavesKeepOnlyExistingSingleInverse(bool single)
    {
        var initial=ManualNumberingHistoryBasis();var session=Guid.NewGuid();var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        var doc=initial.Document();doc.Subject="retained subject";
        var first=ConfirmHeaderCommand(SqlServerLetters.DraftCommand.Create(initial,doc,Guid.NewGuid(),session)!,initial,JsonSerializer.Serialize(doc,LettersRules.Json),9);
        history.Accept(initial,first,0);
        var next=first.Basis.Document();next.Sender=new string('\u0001',single?4000:2300);
        if(!single)next.Signer=new string('\u0002',600);
        var second=ConfirmHeaderCommand(SqlServerLetters.DraftCommand.Create(first.Basis,next,Guid.NewGuid(),session)!,first.Basis,JsonSerializer.Serialize(next,LettersRules.Json),10);
        history.Accept(first.Basis,second,0);
        var undo=Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(second.Basis,true,Guid.NewGuid()));
        var restored=ConfirmHeaderCommand(undo,second.Basis,first.Basis.Raw,11);history.Accept(second.Basis,restored,-1);
        Assert.False(history.CanUndo);Assert.True(history.CanRedo);Assert.Null(history.CreateInverse(restored.Basis,true,Guid.NewGuid()));
    }

    [Theory]
    [InlineData("combined")]
    [InlineData("large before serialization")]
    [InlineData("escape-expanded")]
    public void MixedOrOversizedBodySaveKeepsOnlyItsExistingOneExactInverse(string mode)
    {
        var initial=ManualNumberingHistoryBasis();var session=Guid.NewGuid();var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        var first=initial.Document();first.Subject="retained subject";
        var a=ConfirmHeaderCommand(SqlServerLetters.DraftCommand.Create(initial,first,Guid.NewGuid(),session)!,initial,JsonSerializer.Serialize(first,LettersRules.Json),9);
        history.Accept(initial,a,0);
        var next=a.Basis.Document();next.Body=mode=="large before serialization"?new string('x',16*1024):
            mode=="escape-expanded"?new string('\n',8*1024):"changed body";
        if(mode=="combined"){next.Greeting="another field";next.Object="unretained display caption";}
        var command=SqlServerLetters.DraftCommand.Create(a.Basis,next,Guid.NewGuid(),session)!;
        var b=ConfirmHeaderCommand(command,a.Basis,JsonSerializer.Serialize(next,LettersRules.Json),10);
        history.Accept(a.Basis,b,0);
        var inverse=Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(b.Basis,true,Guid.NewGuid()));
        history.Accept(b.Basis,ConfirmHeaderCommand(inverse,b.Basis,a.Basis.Raw,11),-1);
        Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Assert.Null(history.CreateInverse(history.LastAccepted!.Basis,true,Guid.NewGuid()));
    }

    [Theory]
    [InlineData("combined")]
    [InlineData("date and subject")]
    [InlineData("number and recipient")]
    [InlineData("date number and headers")]
    public void ExactMixedManualNumberingAndHeaderSaveRetainsEarlierOwnHistory(string mode)
    {
        var initial=ManualNumberingHistoryBasis();var current=initial;var session=Guid.NewGuid();long id=8;
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        void Apply(SqlServerLetters.DraftCommand command,string raw,int direction)
        {
            var expected=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)!;
            Assert.False(expected.NumberAuto);Assert.False(command.RequiresNumberAllocation);
            Assert.Equal(new[]{LettersRules.ParseDate(current.Document().Date).Year,LettersRules.ParseDate(expected.Date).Year}.Distinct().Order(),command.NumberingYears);
            Assert.Equal(2,command.Intent.Changes.Count);
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest"&&c.Expected.MatchesNative(current.Digest)&&c.Desired.MatchesNative(Hash(raw)));
            Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="history_digest"&&e.Expected.MatchesNative(current.HistoryDigest));
            var confirmed=ConfirmHeaderCommand(command,current,raw,++id);
            history.Accept(current,confirmed,direction);current=confirmed.Basis;
            Assert.Equal(expected.Number,current.Header.Number);Assert.Equal(expected.Date,current.Header.Date);
            Assert.Equal(initial.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Title,f.Included)),
                current.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Title,f.Included)));
            Assert.True(LetterContext.SameContext(initial.Document(),current.Document()));
        }
        string Save(Action<LetterDocument> edit)
        {var d=current.Document();edit(d);var raw=JsonSerializer.Serialize(d,LettersRules.Json);Apply(SqlServerLetters.DraftCommand.Create(current,d,Guid.NewGuid(),session)!,raw,0);return raw;}
        void Move(bool undo,string raw)=>Apply(Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(current,undo,Guid.NewGuid())),raw,undo?-1:1);
        string a=Save(d=>d.Subject="first header");
        string b=Save(d=>
        {
            if(mode!="number and recipient")d.Date="02.01.2027";
            if(mode!="date and subject")d.Number="s01-Mixed-Manual-02";
            if(mode=="date and subject")d.Subject="second literal";
            if(mode=="number and recipient")d.Recipient="second recipient";
            if(mode=="date number and headers"){d.Greeting="new greeting";d.Signer="new signer";}
        });
        // Cannot use an otherwise equal substituted basis or a foreign history.
        Assert.Null(history.CreateInverse(current with {History=[..current.History]},true,Guid.NewGuid()));
        Move(true,a);Assert.True(history.CanUndo);Assert.True(history.CanRedo);
        Move(true,initial.Raw);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Move(false,a);Move(false,b);Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        Move(true,a);Move(true,initial.Raw);
        Assert.Equal(initial.Raw,current.Raw);Assert.Equal(initial.Key.Revision+8,current.Key.Revision);
        Assert.Equal(initial.History.Count+8,current.History.Count);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("included")]
    [InlineData("position")]
    public void ExactManualNumberingAndOneNativeFileEditRetainEarlierOwnHistory(string field)
    {
        var initial=ManualNumberingHistoryBasis();var current=initial;var session=Guid.NewGuid();long id=8;
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        var originals=initial.Document().Files.OrderBy(f=>f.Id).Select(f=>(f.Id,f.Kind,f.Path,f.Sha256,f.Pages)).ToArray();
        void Apply(SqlServerLetters.DraftCommand command,string raw,int direction,bool fileChange)
        {
            var before=current.Document();var expected=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)!;
            Assert.False(command.RequiresNumberAllocation);Assert.False(expected.NumberAuto);
            Assert.Equal(new[]{LettersRules.ParseDate(before.Date).Year,LettersRules.ParseDate(expected.Date).Year}.Distinct().Order(),command.NumberingYears);
            var changes=command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile).ToArray();
            Assert.Equal(fileChange?(field=="position"?2:1):0,changes.Length);
            Assert.All(changes,c=>
            {
                Assert.Equal(field,c.Target.Field);var index=before.Files.FindIndex(f=>f.Id==c.Target.GuidId);var after=expected.Files.FindIndex(f=>f.Id==c.Target.GuidId);
                Assert.True(index>=0&&after>=0);
                object Value(LetterAttachment f,int position)=>field switch {"title"=>f.Title,"included"=>f.Included,_=>position};
                Assert.True(c.Expected.MatchesNative(Value(before.Files[index],index))&&c.Desired.MatchesNative(Value(expected.Files[after],after)));
                Assert.Contains(command.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.LetterFile,c.Target.GuidId!.Value,"letter_id")&&e.Expected.MatchesNative(current.Key.LetterId));
            });
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest"&&c.Expected.MatchesNative(current.Digest)&&c.Desired.MatchesNative(Hash(raw)));
            var confirmed=ConfirmHeaderCommand(command,current,raw,++id);history.Accept(current,confirmed,direction);current=confirmed.Basis;
            Assert.Equal(expected.Number,current.Header.Number);Assert.Equal(expected.Date,current.Header.Date);
            Assert.Equal(originals,current.Document().Files.OrderBy(f=>f.Id).Select(f=>(f.Id,f.Kind,f.Path,f.Sha256,f.Pages)));
            Assert.True(LetterContext.SameContext(initial.Document(),current.Document()));
        }
        string Save(Action<LetterDocument> edit,bool fileChange=false)
        {var d=current.Document();edit(d);var raw=JsonSerializer.Serialize(d,LettersRules.Json);Apply(SqlServerLetters.DraftCommand.Create(current,d,Guid.NewGuid(),session)!,raw,0,fileChange);return raw;}
        void Move(bool undo,string raw,bool fileChange=false)=>Apply(Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(current,undo,Guid.NewGuid())),raw,undo?-1:1,fileChange);
        string a=Save(d=>d.Subject="first header");
        string b=Save(d=>
        {
            d.Date="02.01.2027";d.Number="S01-Mixed-Manual-File-02";
            if(field=="title")d.Files[0].Title="renamed A";
            else if(field=="included")d.Files[1].Included=!d.Files[1].Included;
            else (d.Files[0],d.Files[1])=(d.Files[1],d.Files[0]);
        },true);
        Move(true,a,true);Assert.True(history.CanUndo);Assert.True(history.CanRedo);
        Move(true,initial.Raw);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Move(false,a);Move(false,b,true);Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        Move(true,a,true);Move(true,initial.Raw);
        Assert.Equal(initial.Raw,current.Raw);Assert.Equal(initial.Key.Revision+8,current.Key.Revision);
        Assert.Equal(initial.History.Count+8,current.History.Count);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("date and scan")]
    [InlineData("date and scan and file")]
    [InlineData("date and body")]
    [InlineData("date and caption")]
    [InlineData("date and oversized header")]
    public void MixedOrAllocatedNumberingSaveStillHasOnlyItsOneExactOwnInverse(string mode)
    {
        var initial=ManualNumberingHistoryBasis();var session=Guid.NewGuid();var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        var first=initial.Document();first.Subject="retained subject";
        var a=ConfirmHeaderCommand(SqlServerLetters.DraftCommand.Create(initial,first,Guid.NewGuid(),session)!,initial,JsonSerializer.Serialize(first,LettersRules.Json),9);
        history.Accept(initial,a,0);
        var next=a.Basis.Document();next.Date="02.01.2027";
        if(mode=="auto"){next.NumberAuto=true;next.Number="02.01-01";}
        else if(mode=="date and scan")next.UseScan=!next.UseScan;
        else if(mode=="date and scan and file"){next.UseScan=!next.UseScan;next.Files[1].Included=!next.Files[1].Included;}
        else if(mode=="date and body")next.Body="another body";
        else if(mode=="date and caption")next.Object="unretained display caption";
        else next.Sender=new string('\u0001',4000); // exceeds encoded aggregate retention budget
        var command=SqlServerLetters.DraftCommand.Create(a.Basis,next,Guid.NewGuid(),session)!;
        Assert.Equal(mode=="auto",command.RequiresNumberAllocation);
        var b=ConfirmHeaderCommand(command,a.Basis,JsonSerializer.Serialize(next,LettersRules.Json),10);
        history.Accept(a.Basis,b,0);
        var inverse=Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(b.Basis,true,Guid.NewGuid()));
        Assert.False(inverse.RequiresNumberAllocation);
        history.Accept(b.Basis,ConfirmHeaderCommand(inverse,b.Basis,a.Basis.Raw,11),-1);
        Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Assert.Null(history.CreateInverse(history.LastAccepted!.Basis,true,Guid.NewGuid()));
    }

    [Fact]
    public void HeaderHistoryCannotAdvanceOnForeignUnknownOrMixedPayloadReceipt()
    {
        var (doc,basis)=Basis();var session=Guid.NewGuid();
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        doc.Subject="first";
        var first=SqlServerLetters.DraftCommand.Create(basis,doc,Guid.NewGuid(),session)!;
        var a=ConfirmHeaderCommand(first,basis,JsonSerializer.Serialize(doc,LettersRules.Json),9);
        history.Accept(basis,a,0);
        var next=a.Basis.Document();next.Recipient="second";
        var raw=JsonSerializer.Serialize(next,LettersRules.Json);
        var foreign=SqlServerLetters.DraftCommand.Create(a.Basis,next,Guid.NewGuid(),Guid.NewGuid())!;
        var other=ConfirmHeaderCommand(foreign,a.Basis,raw,10);
        Assert.Throws<InvalidOperationException>(()=>history.Accept(a.Basis,other,0));
        var own=SqlServerLetters.DraftCommand.Create(a.Basis,next,Guid.NewGuid(),session)!;
        var b=ConfirmHeaderCommand(own,a.Basis,raw,10);
        Assert.Throws<InvalidOperationException>(()=>history.Accept(a.Basis,b with
            {Result=new(SqlWriteExecutionState.Unconfirmed,null)},0));
        Assert.Throws<SqlWriteDependencyException>(()=>history.Accept(a.Basis,b with {HistoryId=9},0));
        Assert.Throws<SqlWriteDependencyException>(()=>history.Accept(a.Basis,b,-1));
        Assert.Same(a,history.LastAccepted);
        // A mixed save including the unretained display caption has only
        // the prior one-slot behavior. No arbitrary payload chain is inferred.
        next=a.Basis.Document();next.Subject="mixed header";next.Body="mixed body";next.Object="unretained display caption";
        raw=JsonSerializer.Serialize(next,LettersRules.Json);
        own=SqlServerLetters.DraftCommand.Create(a.Basis,next,Guid.NewGuid(),session)!;
        b=ConfirmHeaderCommand(own,a.Basis,raw,10);
        history.Accept(a.Basis,b,0);
        var inverse=history.CreateInverse(b.Basis,true,Guid.NewGuid())!;
        var restored=ConfirmHeaderCommand(inverse,b.Basis,a.Basis.Raw,11);
        history.Accept(b.Basis,restored,-1);
        Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Assert.Null(history.CreateInverse(restored.Basis,true,Guid.NewGuid()));
        history.Clear();Assert.False(history.CanUndo);Assert.False(history.CanRedo);
        Assert.Null(history.LastAccepted);
    }
    [Fact]
    public void HeaderHistoryRequiresExactRetainedNativeHistoryWitnessAndGeneratedReceipt()
    {
        var (doc,basis)=Basis();var session=Guid.NewGuid();var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        doc.Subject="first";
        var first=SqlServerLetters.DraftCommand.Create(basis,doc,Guid.NewGuid(),session)!;
        var a=ConfirmHeaderCommand(first,basis,JsonSerializer.Serialize(doc,LettersRules.Json),9);
        history.Accept(basis,a,0);
        var next=a.Basis.Document();next.Subject="next";
        var command=SqlServerLetters.DraftCommand.Create(a.Basis,next,Guid.NewGuid(),session)!;
        var b=ConfirmHeaderCommand(command,a.Basis,JsonSerializer.Serialize(next,LettersRules.Json),10);
        var rows=b.Basis.History.ToList();b=b with {Basis=b.Basis with {History=rows}};
        history.Accept(a.Basis,b,0);
        var last=rows[^1];rows[^1]=last with {Id=11};
        Assert.Throws<SqlWriteDependencyException>(()=>history.CreateInverse(b.Basis,true,Guid.NewGuid()));
        rows[^1]=last;
        Assert.NotNull(history.CreateInverse(b.Basis,true,Guid.NewGuid()));

        // The current native readback may prove a journaled action without a
        // generated identity on its response object. Existing one-step own
        // inverse still works; it just cannot extend the compact old chain.
        var oneStep=new SqlServerLetters.DraftCommand.OwnHistory(session);
        oneStep.Accept(basis,a,0);
        var receiptWithoutGenerated=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var without=b with {Result=new(SqlWriteExecutionState.ConfirmedApplied,receiptWithoutGenerated)};
        oneStep.Accept(a.Basis,without,0);
        var inverse=oneStep.CreateInverse(without.Basis,true,Guid.NewGuid())!;
        var restored=ConfirmHeaderCommand(inverse,without.Basis,a.Basis.Raw,11);
        oneStep.Accept(without.Basis,restored,-1);
        Assert.False(oneStep.CanUndo);Assert.True(oneStep.CanRedo);
    }
    [Fact]
    public void OneExistingFileRenameUsesExactGuidOwnerReceiptAndOwnUndoRedo()
    {
        var (doc,basis)=FileBasis();var file=doc.Files[0].Id;var session=Guid.NewGuid();
        doc.Files[0].Title="renamed";
        var command=Assert.IsType<SqlServerLetters.DraftCommand>(SqlServerLetters.DraftCommand.Create(basis,doc,Guid.NewGuid(),session));
        var target=new SqlWriteTarget(SqlWriteEntity.LetterFile,file,"title");
        var change=Assert.Single(command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile));
        Assert.Equal(target,change.Target);
        Assert.True(change.Expected.MatchesNative("  A  "));
        Assert.True(change.Desired.MatchesNative("renamed"));
        Assert.Contains(command.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.LetterFile,file,"letter_id") &&
            e.Expected.MatchesNative(doc.Id));
        Assert.Contains(command.PrepareScope(command.Intent).Requests,r=>r.Key==SqlWriteScopeKey.ForField(target) && r.Mode==SqlWriteLockMode.Exclusive);
        var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
        var first=ConfirmFileCommand(command,basis,raw,9);
        var undo=command.CreateInverse(session,first,Guid.NewGuid());
        var reversed=Assert.Single(undo.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile));
        Assert.Equal(target,reversed.Target);
        Assert.True(reversed.Expected.MatchesNative("renamed") && reversed.Desired.MatchesNative("  A  "));
        Assert.Contains(undo.Intent.Changes,c=>c.Target.Field=="payload_digest" && c.Desired.MatchesNative(basis.Digest));
        var restored=ConfirmFileCommand(undo,first.Basis,basis.Raw,10);
        var redo=undo.CreateInverse(session,restored,Guid.NewGuid());
        Assert.Equal(change,Assert.Single(redo.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile)));
        Assert.Throws<SqlWriteDependencyException>(()=>command.CreateInverse(session,
            first with {Basis=first.Basis with {FileMetadataReady=false}},Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),first,Guid.NewGuid()));
        Assert.Equal(basis.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Kind,f.Pages)),
            restored.Basis.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Kind,f.Pages)));
    }

    [Fact]
    public void ExistingIncludedToggleAndAdjacentOrderHaveOnlyTheirOwnFieldReceipts()
    {
        var (doc,basis)=FileBasis();var session=Guid.NewGuid();
        doc.Files[1].Included=!doc.Files[1].Included;
        var toggle=Assert.IsType<SqlServerLetters.DraftCommand>(SqlServerLetters.DraftCommand.Create(basis,doc,Guid.NewGuid(),session));
        var bit=Assert.Single(toggle.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile));
        Assert.Equal(doc.Files[1].Id,bit.Target.GuidId);Assert.Equal("included",bit.Target.Field);
        Assert.True(bit.Expected.MatchesNative(true) && bit.Desired.MatchesNative(false));
        var toggleAck=ConfirmFileCommand(toggle,basis,JsonSerializer.Serialize(doc,LettersRules.Json),9);
        var toggleUndo=toggle.CreateInverse(session,toggleAck,Guid.NewGuid());
        Assert.True(Assert.Single(toggleUndo.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile)).Desired.MatchesNative(true));

        doc=basis.Document();
        var a=doc.Files[0].Id;var b=doc.Files[1].Id;
        (doc.Files[0],doc.Files[1])=(doc.Files[1],doc.Files[0]);
        var swap=Assert.IsType<SqlServerLetters.DraftCommand>(SqlServerLetters.DraftCommand.Create(basis,doc,Guid.NewGuid(),session));
        var positions=swap.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile).ToArray();
        Assert.Equal(2,positions.Length);
        Assert.Contains(positions,c=>c.Target.GuidId==a && c.Target.Field=="position" && c.Expected.MatchesNative(0) && c.Desired.MatchesNative(1));
        Assert.Contains(positions,c=>c.Target.GuidId==b && c.Target.Field=="position" && c.Expected.MatchesNative(1) && c.Desired.MatchesNative(0));
        Assert.Contains(swap.PrepareScope(swap.Intent).Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Letter,doc.Id,SqlWriteScopeRole.Membership) && r.Mode==SqlWriteLockMode.Exclusive);
        var swapAck=ConfirmFileCommand(swap,basis,JsonSerializer.Serialize(doc,LettersRules.Json),9);
        var swapUndo=swap.CreateInverse(session,swapAck,Guid.NewGuid());
        Assert.Contains(swapUndo.Intent.Changes,c=>c.Target.GuidId==a && c.Target.Field=="position" && c.Desired.MatchesNative(0));
        Assert.Contains(swapUndo.Intent.Changes,c=>c.Target.GuidId==b && c.Target.Field=="position" && c.Desired.MatchesNative(1));
        Assert.Throws<SqlWriteDependencyException>(()=>swap.CreateInverse(session,swapAck with {Basis=swapAck.Basis with {FileOrderReady=false}},Guid.NewGuid()));
    }

    [Fact]
    public void IncludeThenAdjacentOrderRetainBothExactOwnFileReceiptsAndRestore()
    {
        var (_,initial)=FileBasis();var current=initial;var session=Guid.NewGuid();
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);long id=8;
        var immutable=initial.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Kind,f.Pages,f.Title)).OrderBy(f=>f.Id).ToArray();
        void Apply(SqlServerLetters.DraftCommand command,string raw,int direction,int count,string field)
        {
            var changes=command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile).ToArray();
            Assert.Equal(count,changes.Length);Assert.Equal(count+2,command.Intent.Changes.Count);
            Assert.All(changes,c=>
            {
                Assert.Equal(field,c.Target.Field);
                Assert.Contains(command.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.LetterFile,c.Target.GuidId!.Value,"letter_id") &&
                    e.Expected.MatchesNative(current.Key.LetterId));
            });
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest"&&c.Expected.MatchesNative(current.Digest)&&c.Desired.MatchesNative(Hash(raw)));
            var observed=ConfirmFileCommand(command,current,raw,++id);
            history.Accept(current,observed,direction);
            Assert.Same(observed,history.LastAccepted);Assert.Equal(current.History,observed.Basis.History.Take(current.History.Count));
            current=observed.Basis;
            Assert.Equal(immutable,current.Document().Files.Select(f=>(f.Id,f.Path,f.Sha256,f.Kind,f.Pages,f.Title)).OrderBy(f=>f.Id));
        }
        string Save(Action<LetterDocument> edit,int count,string field)
        {
            var doc=current.Document();edit(doc);var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
            Apply(SqlServerLetters.DraftCommand.Create(current,doc,Guid.NewGuid(),session)!,raw,0,count,field);return raw;
        }
        void Move(bool undo,string raw,int count,string field)=>Apply(Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(current,undo,Guid.NewGuid())),raw,undo?-1:1,count,field);
        string a=Save(d=>d.Files[1].Included=!d.Files[1].Included,1,"included");
        string b=Save(d=>(d.Files[0],d.Files[1])=(d.Files[1],d.Files[0]),2,"position");
        Assert.Null(history.CreateInverse(current with {History=[..current.History]},true,Guid.NewGuid()));
        Move(true,a,2,"position");Assert.True(history.CanUndo);Assert.True(history.CanRedo);
        Move(true,initial.Raw,1,"included");Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Move(false,a,1,"included");Move(false,b,2,"position");Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        Move(true,a,2,"position");Move(true,initial.Raw,1,"included");
        Assert.Equal(initial.Raw,current.Raw);Assert.Equal(initial.Key.Revision+8,current.Key.Revision);
        Assert.Equal(initial.History.Count+8,current.History.Count);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
    }

    [Fact]
    public void SubjectDirtyRecipientIncludeAndManualDateUseOneContiguousOwnReceiptHistory()
    {
        var initial=ManualNumberingHistoryBasis();var current=initial;var session=Guid.NewGuid();long id=8;
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        var files=initial.Document().Files.Select(f=>(f.Id,f.Title,f.Path,f.Sha256,f.Kind,f.Pages)).ToArray();
        void Apply(SqlServerLetters.DraftCommand command,string raw,int direction,bool fileChange)
        {
            var expected=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)!;
            Assert.False(command.RequiresNumberAllocation);Assert.False(expected.NumberAuto);
            Assert.Equal(new[]{LettersRules.ParseDate(current.Document().Date).Year,LettersRules.ParseDate(expected.Date).Year}.Distinct().Order(),command.NumberingYears);
            Assert.Equal(fileChange?3:2,command.Intent.Changes.Count);
            if(fileChange)
            {
                var change=Assert.Single(command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile));
                Assert.Equal(new SqlWriteTarget(SqlWriteEntity.LetterFile,files[1].Id,"included"),change.Target);
                Assert.True(change.Expected.MatchesNative(current.Document().Files[1].Included)&&change.Desired.MatchesNative(expected.Files[1].Included));
                Assert.Contains(command.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.LetterFile,files[1].Id,"letter_id")&&e.Expected.MatchesNative(current.Key.LetterId));
            }
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest"&&c.Expected.MatchesNative(current.Digest)&&c.Desired.MatchesNative(Hash(raw)));
            var observed=ConfirmHeaderCommand(command,current,raw,++id);
            history.Accept(current,observed,direction);
            Assert.Same(observed,history.LastAccepted);Assert.Equal(current.History,observed.Basis.History.Take(current.History.Count));
            current=observed.Basis;
            Assert.Equal(initial.Header.Number,current.Header.Number);Assert.Equal(expected.Date,current.Header.Date);
            Assert.Equal(expected.Recipient,current.Header.Recipient);Assert.Equal(expected.Recipient,current.Document().Recipient);
            Assert.Equal(initial.Document().Body,current.Document().Body);
            Assert.Equal(files,current.Document().Files.Select(f=>(f.Id,f.Title,f.Path,f.Sha256,f.Kind,f.Pages)));
        }
        string Save(Action<LetterDocument> edit,bool fileChange=false)
        {
            var doc=current.Document();edit(doc);var raw=JsonSerializer.Serialize(doc,LettersRules.Json);
            Apply(SqlServerLetters.DraftCommand.Create(current,doc,Guid.NewGuid(),session)!,raw,0,fileChange);return raw;
        }
        void Move(bool undo,string raw,bool fileChange=false)=>Apply(Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(current,undo,Guid.NewGuid())),raw,undo?-1:1,fileChange);
        string a=Save(d=>d.Subject="mixed attachment subject");
        // The real attachment button auto-saves the dirty header with this
        // same exact file receipt and must not drop the earlier subject step.
        string b=Save(d=>{d.Recipient="dirty recipient with \"quotes\"";d.Files[1].Included=!d.Files[1].Included;},true);
        string c=Save(d=>d.Date="02.01.2027");
        Assert.Null(history.CreateInverse(current with {History=[..current.History]},true,Guid.NewGuid()));
        Move(true,b);Move(true,a,true);Assert.True(history.CanUndo);Assert.True(history.CanRedo);
        Move(true,initial.Raw);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Move(false,a);Move(false,b,true);Move(false,c);Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        Move(true,b);Move(true,a,true);Move(true,initial.Raw);
        Assert.Equal(initial.Raw,current.Raw);Assert.Equal(initial.Key.Revision+12,current.Key.Revision);
        Assert.Equal(initial.History.Count+12,current.History.Count);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedScanFlagAndOrdinaryFieldsRetainExactOwnHistory(bool file)
    {
        var initial=ManualNumberingHistoryBasis();var current=initial;var session=Guid.NewGuid();long id=8;
        var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        var immutable=initial.Document().Files.Select(f=>(f.Id,f.Title,f.Path,f.Sha256,f.Kind,f.Pages)).ToArray();
        void Apply(SqlServerLetters.DraftCommand command,string raw,int direction,bool fileChange=false)
        {
            var desired=JsonSerializer.Deserialize<LetterDocument>(raw,LettersRules.Json)!;
            Assert.False(command.RequiresNumberAllocation);Assert.Equal(fileChange?3:2,command.Intent.Changes.Count);
            Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="payload_digest"&&c.Expected.MatchesNative(current.Digest)&&c.Desired.MatchesNative(Hash(raw)));
            if(fileChange)
            {
                var change=Assert.Single(command.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile));
                Assert.Equal(new SqlWriteTarget(SqlWriteEntity.LetterFile,immutable[1].Id,"included"),change.Target);
                Assert.True(change.Expected.MatchesNative(current.Document().Files[1].Included)&&change.Desired.MatchesNative(desired.Files[1].Included));
            }
            var confirmed=ConfirmHeaderCommand(command,current,raw,++id);
            history.Accept(current,confirmed,direction);current=confirmed.Basis;
            Assert.Equal(desired.UseScan,current.Document().UseScan);
            Assert.Equal(immutable,current.Document().Files.Select(f=>(f.Id,f.Title,f.Path,f.Sha256,f.Kind,f.Pages)));
            Assert.Empty(current.Document().Releases);Assert.Null(current.Document().Sent);
        }
        string Save(Action<LetterDocument> edit,bool fileChange=false)
        {var doc=current.Document();edit(doc);var raw=JsonSerializer.Serialize(doc,LettersRules.Json);Apply(SqlServerLetters.DraftCommand.Create(current,doc,Guid.NewGuid(),session)!,raw,0,fileChange);return raw;}
        void Move(bool undo,string raw,bool fileChange=false)=>Apply(Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(current,undo,Guid.NewGuid())),raw,undo?-1:1,fileChange);
        var a=Save(d=>d.Subject="first header");
        var b=Save(d=>{d.UseScan=!d.UseScan;d.Greeting="new scan-mode greeting";if(file)d.Files[1].Included=!d.Files[1].Included;},file);
        var c=Save(d=>d.Signer="third header");
        Move(true,b);Move(true,a,file);Move(true,initial.Raw);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Move(false,a);Move(false,b,file);Move(false,c);Assert.True(history.CanUndo);Assert.False(history.CanRedo);
        Move(true,b);Move(true,a,file);Move(true,initial.Raw);
        Assert.Equal(initial.Raw,current.Raw);Assert.Equal(initial.Key.Revision+12,current.Key.Revision);
        Assert.Equal(initial.History.Count+12,current.History.Count);Assert.False(history.CanUndo);Assert.True(history.CanRedo);
    }

    [Theory]
    [InlineData("caption")] // unretained raw member
    [InlineData("large collection")] // unchanged retention bound
    [InlineData("aggregate")] // encoded header and file total exceeds one shared budget
    public void UnprovedOrOversizedAttachmentEditKeepsOnlyExistingOneExactInverse(string mode)
    {
        var (doc,basis)=FileBasis();
        if(mode=="large collection")
        {
            for(int i=3;i<65;i++)
            {
                var file=Guid.NewGuid();doc.Files.Add(new(){Id=file,Title=$"File {i}",Path=$"files/{file:N}.pdf",Pages=1,Sha256=i.ToString("X64")});
            }
            string seed=JsonSerializer.Serialize(doc,LettersRules.Json);
            basis=basis with {Raw=seed,History=basis.History.Select(h=>h with {Bytes=seed.Length*2L,Digest=Hash(seed)}).ToArray()};
        }
        var session=Guid.NewGuid();var history=new SqlServerLetters.DraftCommand.OwnHistory(session);
        doc.Subject="first own header";
        var one=ConfirmHeaderCommand(SqlServerLetters.DraftCommand.Create(basis,doc,Guid.NewGuid(),session)!,basis,JsonSerializer.Serialize(doc,LettersRules.Json),9);
        history.Accept(basis,one,0);
        var next=one.Basis.Document();next.Files[1].Included=!next.Files[1].Included;
        if(mode=="caption")next.Object="unretained display caption";
        if(mode=="aggregate")
        {
            next.Body=new string('\u0001',2600);
            int text=JsonSerializer.Serialize(one.Basis.Document().Body,LettersRules.Json).Length+
                JsonSerializer.Serialize(next.Body,LettersRules.Json).Length;
            int files=JsonSerializer.Serialize(one.Basis.Document().Files,LettersRules.Json).Length+
                JsonSerializer.Serialize(next.Files,LettersRules.Json).Length;
            Assert.True(text<16*1024&&files<16*1024&&text+files>16*1024);
        }
        var raw=JsonSerializer.Serialize(next,LettersRules.Json);
        var two=ConfirmHeaderCommand(SqlServerLetters.DraftCommand.Create(one.Basis,next,Guid.NewGuid(),session)!,one.Basis,raw,10);
        history.Accept(one.Basis,two,0);
        var undo=Assert.IsType<SqlServerLetters.DraftCommand>(history.CreateInverse(two.Basis,true,Guid.NewGuid()));
        var restored=ConfirmHeaderCommand(undo,two.Basis,one.Basis.Raw,11);
        history.Accept(two.Basis,restored,-1);
        Assert.False(history.CanUndo);Assert.True(history.CanRedo);
        Assert.Null(history.CreateInverse(restored.Basis,true,Guid.NewGuid()));
    }

    [Theory]
    [InlineData("new")]
    [InlineData("delete")]
    [InlineData("id")]
    [InlineData("path")]
    [InlineData("hash")]
    [InlineData("kind")]
    [InlineData("pages")]
    [InlineData("mixed")]
    [InlineData("nonadjacent")]
    [InlineData("long title")]
    [InlineData("no metadata proof")]
    [InlineData("no order proof")]
    public void NativeDraftDoesNotAcceptNewFileStorageMembershipOrUnprovedOrder(string mode)
    {
        var (doc,basis)=FileBasis();
        if(mode=="new")doc.Files.Add(new(){Id=Guid.NewGuid(),Title="new",Path="files/new.pdf",Pages=1,Sha256=new string('d',64)});
        if(mode=="delete")doc.Files.RemoveAt(0);
        if(mode=="id")doc.Files[0].Id=Guid.NewGuid();
        if(mode=="path")doc.Files[0].Path="files/replacement.pdf";
        if(mode=="hash")doc.Files[0].Sha256=new string('e',64);
        if(mode=="kind")doc.Files[0].Kind="Скан письма";
        if(mode=="pages")doc.Files[0].Pages++;
        if(mode=="mixed"){doc.Files[0].Title="renamed";doc.Files[0].Included=true;}
        if(mode=="nonadjacent")(doc.Files[0],doc.Files[2])=(doc.Files[2],doc.Files[0]);
        if(mode=="long title")doc.Files[0].Title=new string('x',256);
        if(mode=="no metadata proof"){basis=basis with {FileMetadataReady=false};doc.Files[0].Title="renamed";}
        if(mode=="no order proof"){basis=basis with {FileOrderReady=false};(doc.Files[0],doc.Files[1])=(doc.Files[1],doc.Files[0]);}
        Assert.Throws<SqlWriteDependencyException>(()=>SqlServerLetters.DraftCommand.Create(basis,doc,Guid.NewGuid(),Guid.NewGuid()));
    }

    [Fact]
    public void ExistingFileMetadataUsesOnlyAddressedUpdateAndSharedDraftJournal()
    {
        var source=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerLetters.DraftFileMetadata.cs");
        Assert.Contains("c.is_computed=0",source);
        Assert.Contains("i.is_unique=1",source);
        Assert.Contains("WHERE id=@file AND letter_id=@letter",source);
        Assert.Contains("ExecuteNonQuery()!=1",source);
        Assert.Contains("ExecuteNonQuery()!=2",source);
        Assert.DoesNotContain("DELETE FROM",source);
        Assert.DoesNotContain("INSERT INTO",source);
        Assert.DoesNotContain("File.Open",source);
        var draft=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerLetters.Draft.cs");
        Assert.Contains("fileMetadata?.Apply(conn,tx)",draft);
        Assert.Contains("MatchesPostimage(terminal,historyId)",draft);
        Assert.Contains("CreateLetterDraft(operation",draft);
        var editor=AppResourceSource.ReadSource("LetterEditorWindow.ScopedDraft.cs");
        Assert.Contains("FileAddButton.Visibility=FileOpenButton.Visibility=Visibility.Collapsed",editor);
        Assert.Contains("var proposed=DraftInput(fileEdit)",editor);
        Assert.Contains("return fileEdit is null && await ResolveDraftAsync()",editor);
        Assert.DoesNotContain("_archive.",editor);
    }

    [Fact]
    public void RuntimeTwoOnlyRegistryAndActualSharedDraftDmlAreUsed()
    {
        using var v1=new Microsoft.Data.SqlClient.SqlCommand();using var v2=new Microsoft.Data.SqlClient.SqlCommand();
        _=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(v1,false);
        _=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(v2,true);
        Assert.False(v1.Parameters.Contains("@manifestLetterDraftKind"));
        Assert.Equal(SqlServerLetters.DraftCommand.FixtureKind,v2.Parameters["@manifestLetterDraftKind"].Value);
        Assert.DoesNotContain(SqlServerLetters.DraftCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        var sql=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerLetters.Draft.cs");
        Assert.Contains("WriteLetterAndHistory(conn,tx,document",sql);
        Assert.Contains("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",sql);
        Assert.Contains("terminal.SameImage(ReadDraftImage",sql);
        Assert.Contains("SqlWriteGeneratedIds.Read(conn,tx,intent,1",sql);
        Assert.DoesNotContain("DELETE FROM dbo.gmc_letter",sql);
        Assert.DoesNotContain("INSERT INTO dbo.gmc_letter_files",sql);
        var editor=AppResourceSource.ReadSource("LetterEditorWindow.ScopedDraft.cs");
        Assert.Contains("draft.Order.Reserve()",editor);
        Assert.Contains("SqlWriteExecutor.ReconcileOwnedSchema32",editor);
        Assert.Contains("pending.Command.ReadConfirmedAsync",editor);
        Assert.DoesNotContain("_archive.Sql.Save",editor);
    }
}

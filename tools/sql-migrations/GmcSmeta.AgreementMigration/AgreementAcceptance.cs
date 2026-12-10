using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class AgreementAcceptance
{
    internal static void Run(string connection)
    {
        using var read=SqlServerDatabase.Open(connection);
        string Revision()=>SqlServerDatabase.Revision(read);
        var obj=SqlServerWorkspace.CreateObject(connection,new ObjectProperties("Synthetic agreement acceptance"),Revision());
        var snapshot=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj));
        if(!snapshot.LegalEnabled||snapshot.LegalCards.Count!=0)throw new Exception("Independent empty agreement surface not available.");
        var print=snapshot.Print with { CustomerFull="Synthetic customer",CustomerOrganization="Synthetic customer",WorkTitle="Synthetic works",WorksStart="01.01.2026" };
        var legal=new SqlServerAgreements.Values(0,obj,"TEST-1","01.01.2026",null,"Synthetic legal subject","31.12.2026","Address","Synthetic contractor","Director","Signer",print);
        SqlServerWorkspace.SaveAgreementCard(connection,checked((int)obj),snapshot.Properties,print,Revision(),legal);
        snapshot=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj));
        if(snapshot.SelectedLegal?.Number!="TEST-1"||snapshot.Documents.Count!=0)throw new Exception("An agreement cannot exist independently of annexes.");
        var id=snapshot.SelectedLegal.Id;
        var document=SqlServerWorkspace.CreateEmptyContract(connection,obj,new("main","TEST-1","01.01.2026","Annex",null,null){AgreementId=id},Revision());
        if(SqlServerAgreements.DocumentAgreementId(read,document)!=id)throw new Exception("Annex legal inheritance failed.");
        var ds=SqlServerWorkspace.CreateEmptyContract(connection,obj,new("dop","4","11.08.2026","Supplement",null,document),Revision());
        if(SqlServerAgreements.DocumentAgreementId(read,ds)!=id)throw new Exception("DS legal inheritance failed.");
        var oldRevision=Revision();
        snapshot=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj));
        SqlServerWorkspace.SaveAgreementCard(connection,checked((int)obj),snapshot.Properties,print,oldRevision,snapshot.SelectedLegal! with{Subject="Changed"});
        try
        {
            SqlServerWorkspace.SaveAgreementCard(connection,checked((int)obj),snapshot.Properties,print,oldRevision,snapshot.SelectedLegal!);
            throw new Exception("Stale agreement update was accepted.");
        }
        catch(System.Data.DBConcurrencyException) { }
        snapshot=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj),0);
        SqlServerWorkspace.SaveAgreementCard(connection,checked((int)obj),snapshot.Properties,print,Revision(),legal with{Number="TEST-2"});
        if(SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj)).LegalCards.Count!=2)throw new Exception("Multiple agreements on one construction object failed.");
        var other=SqlServerWorkspace.CreateObject(connection,new ObjectProperties("Other synthetic object"),Revision());
        try
        {
            SqlServerWorkspace.CreateEmptyContract(connection,other,new("main","X","","Wrong object",null,null){AgreementId=id},Revision());
            throw new Exception("Cross-object agreement was accepted.");
        }
        catch(ArgumentException) { }
        var transferSource=SqlServerWorkspace.CreateObject(connection,new ObjectProperties("Synthetic transfer source"),Revision());
        var transferCard=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)transferSource));
        var transferPrint=print with{ObjectId=transferSource};
        SqlServerWorkspace.SaveAgreementCard(connection,checked((int)transferSource),transferCard.Properties,
            transferPrint,Revision(),legal with{ObjectId=transferSource,Number="TRANSFER-1",Print=transferPrint});
        var transferLegal=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)transferSource)).SelectedLegal!;
        var annex=SqlServerWorkspace.CreateEmptyContract(connection,transferSource,
            new("main","TRANSFER-1","01.01.2026","Transfer annex",null,null){AgreementId=transferLegal.Id},Revision());
        var supplement=SqlServerWorkspace.CreateEmptyContract(connection,transferSource,
            new("dop","5","11.08.2026","Transfer supplement",null,annex),Revision());
        var described=SqlServerWorkspace.DescribeContractTransfer(connection,annex);
        if(described.DocumentIds.Count!=2||!described.DocumentIds.Contains(supplement))
            throw new Exception("Transfer group lost supplement.");
        var transferRejected=false;
        try { SqlServerWorkspace.TransferContract(connection,annex,transferSource,obj,described.DocumentIds,described.Revision); }
        catch(InvalidOperationException) { transferRejected=true; }
        if(!transferRejected)throw new Exception("Transfer into existing legal context was accepted.");
        if(Revision()!=described.Revision||SqlServerAgreements.DocumentAgreementId(read,annex)!=transferLegal.Id||
            SqlServerAgreements.DocumentAgreementId(read,supplement)!=transferLegal.Id)
            throw new Exception("Rejected transfer changed revision or legal identity.");
        SqlServerWorkspace.TransferContract(connection,annex,transferSource,other,described.DocumentIds,described.Revision);
        var destination=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)other)).SelectedLegal;
        if(destination is null||destination.Id==transferLegal.Id||destination.Number!=transferLegal.Number||
            SqlServerAgreements.DocumentAgreementId(read,annex)!=destination.Id||
            SqlServerAgreements.DocumentAgreementId(read,supplement)!=destination.Id)
            throw new Exception("Transfer did not preserve legal requisites and group identity.");
        // Independent, nonce-owned empty object with two distinct legal cards.
        var trashObject=SqlServerWorkspace.CreateObject(connection,new ObjectProperties("Synthetic legal trash "+Guid.NewGuid().ToString("N")),Revision());
        var trashCard=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)trashObject));
        var trashPrint=print with{ObjectId=trashObject};
        foreach(var number in new[]{"TRASH-1","TRASH-2"})
        {
            SqlServerWorkspace.SaveAgreementCard(connection,checked((int)trashObject),trashCard.Properties,
                trashPrint,Revision(),legal with{ObjectId=trashObject,Number=number,Print=trashPrint});
        }
        var original=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)trashObject));
        var previousTrash=SqlServerTrash.List(connection).Select(t=>t.Id).ToHashSet();
        var deleteRevision=Revision();
        var deletePreview=SqlServerWorkspace.PrepareObjectDelete(connection,trashObject,deleteRevision);
        if(deletePreview.DocumentIds.Count!=0 || Revision()!=deleteRevision ||
            SqlServerTrash.List(connection).Any(t=>!previousTrash.Contains(t.Id)))
            throw new Exception("Delete preview changed data or unexpectedly found documents.");
        var wrongScopeRejected=false;
        try { SqlServerWorkspace.DeleteObject(connection,trashObject,deleteRevision,new long[]{long.MaxValue}); }
        catch(DBConcurrencyException) { wrongScopeRejected=true; }
        if(!wrongScopeRejected||Revision()!=deleteRevision||
            SqlServerTrash.List(connection).Any(t=>!previousTrash.Contains(t.Id)))
            throw new Exception("Unconfirmed delete scope modified data.");
        SqlServerWorkspace.DeleteObject(connection,trashObject,deleteRevision,deletePreview.DocumentIds);
        var trash=SqlServerTrash.List(connection).Single(t=>!previousTrash.Contains(t.Id)&&t.Title==original.Properties.Name);
        var trashRevision=Revision();
        var forgetRejected=false;
        try { SqlServerTrash.Forget(connection,trash.Id,trashRevision); }
        catch(InvalidOperationException) { forgetRejected=true; }
        if(!forgetRejected||Revision()!=trashRevision||!SqlServerTrash.List(connection).Any(t=>t.Id==trash.Id))
            throw new Exception("Legal trash snapshot was removed or revision changed.");
        var restored=SqlServerTrash.Restore(connection,trash.Id,trashRevision);
        var restoredCard=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)restored.Id));
        if(restored.Kind!="object"||restored.Id==trashObject||restoredCard.Documents.Count!=0||
            restoredCard.LegalCards.Count!=2||SqlServerTrash.List(connection).Any(t=>t.Id==trash.Id))
            throw new Exception("Legal trash restore lost root or cards.");
        foreach(var old in original.LegalCards)
        {
            var actual=restoredCard.LegalCards.Single(c=>c.Number==old.Number);
            if(actual.Id==old.Id||actual!=(old with{Id=actual.Id,ObjectId=restored.Id,Print=old.Print with{ObjectId=restored.Id}}))
                throw new Exception("Legal trash restore changed independent requisites.");
        }
        Console.WriteLine("PASS independent legal cards trash roundtrip and permanent-delete rejection.");
        var beforeDirectorRevision=Revision();
        var directorBefore=SqlServerDirector.DirectorRows(connection,"contracts").Single(r=>r.ObjectId==obj);
        if(directorBefore.LegalScope is not {AgreementCount:1,LinkedDocumentCount:2,UnlinkedDocumentCount:0})
            throw new Exception("Director counted an agreement without contributing documents.");
        if(Revision()!=beforeDirectorRevision)throw new Exception("Director read changed revision.");
        var secondLegal=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj)).LegalCards.Single(c=>c.Id!=id);
        var secondAnnex=SqlServerWorkspace.CreateEmptyContract(connection,obj,
            new("main",secondLegal.Number,secondLegal.Date,"Second legal annex",null,null){AgreementId=secondLegal.Id},Revision());
        var beforeCardRead=Revision();
        var firstCard=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj),id);
        var secondCard=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj),secondLegal.Id);
        var newCard=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj),0);
        if(!firstCard.Documents.Select(d=>(long)d.Document.Id).ToHashSet().SetEquals(new[]{document,ds}) ||
            !secondCard.Documents.Select(d=>(long)d.Document.Id).ToHashSet().SetEquals(new[]{secondAnnex}) ||
            newCard.Documents.Count!=0 || Revision()!=beforeCardRead)
            throw new Exception("Legal card annex list leaked another agreement or modified data.");
        Console.WriteLine("PASS legal card annex scope and new empty card.");
        // Scoped card writes may merge an independent legal card edit, but
        // never overwrite that card or an earlier value of their own card.
        {
            var a=firstCard.SelectedLegal!;
            var b=secondCard.SelectedLegal!;
            SqlServerWorkspace.SaveAgreementCard(connection,checked((int)obj),secondCard.Properties,
                secondCard.Print,secondCard.Revision,b with{Subject="F61 second card"},secondCard);
            SqlServerWorkspace.SaveAgreementCard(connection,checked((int)obj),firstCard.Properties,
                firstCard.Print,firstCard.Revision,a with{Subject="F61 first card"},firstCard);
            var actualA=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj),a.Id);
            var actualB=SqlServerWorkspace.ReadAgreementCard(connection,checked((int)obj),b.Id);
            if(actualA.SelectedLegal?.Subject!="F61 first card"||actualB.SelectedLegal?.Subject!="F61 second card")
                throw new Exception("F61 independent legal card values were not preserved.");
            var revisionAfter=Revision();
            var rejected=false;
            try
            {
                SqlServerWorkspace.SaveAgreementCard(connection,checked((int)obj),firstCard.Properties,
                    firstCard.Print,firstCard.Revision,a,firstCard);
            }
            catch(System.Data.DBConcurrencyException) { rejected=true; }
            if(!rejected||Revision()!=revisionAfter)throw new Exception("F61 stale legal card update accepted.");
        }

        var afterDirectorRevision=Revision();
        var directorAfter=SqlServerDirector.DirectorRows(connection,"contracts").Single(r=>r.ObjectId==obj);
        if(directorAfter.LegalScope is not {AgreementCount:2,LinkedDocumentCount:3,UnlinkedDocumentCount:0}||
            directorAfter.Total!=directorBefore.Total||directorAfter.Closed!=directorBefore.Closed||
            directorAfter.Earned!=directorBefore.Earned||Revision()!=afterDirectorRevision)
            throw new Exception("Director legal annotation changed object totals or lost contributing identity.");
        Console.WriteLine("PASS director scope: independent agreements, empty-card exclusion, preserved object totals and revision.");
        var invalidAnnexRevision=Revision();
        var invalidAnnexRejected=false;
        try
        {
            SqlServerWorkspace.CreateEmptyContract(connection,obj,
                new("main","WRONG","01.01.2026","Wrong legal metadata",null,null){AgreementId=id},invalidAnnexRevision);
        }
        catch(InvalidOperationException) { invalidAnnexRejected=true; }
        if(!invalidAnnexRejected||Revision()!=invalidAnnexRevision)
            throw new Exception("Mismatched new annex metadata was accepted or changed revision.");
        var copied=SqlServerWorkspace.CopyContract(connection,document,
            new("main",secondLegal.Number,secondLegal.Date,"Copy positions across legal cards",secondLegal.CompanyId,null)
            {AgreementId=secondLegal.Id},Revision(),withPositions:false);
        if(SqlServerAgreements.DocumentAgreementId(read,copied)!=secondLegal.Id ||
            SqlServerAgreements.DocumentAgreementId(read,document)!=id)
            throw new Exception("Copy source incorrectly overrode explicit target legal identity.");
        Console.WriteLine("PASS new-annex legal metadata rollback and explicit cross-card copy.");
        Console.WriteLine("PASS agreement CRUD and transfer: before annex, own fields, two agreements, annex/DS inheritance, stale revision, cross-object protection, existing-context rejection and empty-target transfer.");
        // Only the synthetic documents created by this acceptance fixture.
        var annex3=SqlServerWorkspace.CreateEmptyContract(connection,obj,
            new("main","TEST-1","01.01.2026","KS group synthetic annex",null,null){AgreementId=id},Revision());
        var memberDocs=new[]{ds,document,annex3};
        var numbers=new[]{"9","10","11"};
        var memberIds=new List<long>();
        var today=DateTime.Today;
        for(var i=0;i<memberDocs.Length;i++)
        {
            var member=SqlServerActs.Create(connection,memberDocs[i],Revision());
            var edit=SqlServerActs.SaveDraft(connection,member,
                new SqlServerActs.ActDraftEdit(numbers[i],today,today,today,0m,0m,0m,false),
                Revision(),memberDocs[i]);
            if(!edit.Saved)throw new Exception("Synthetic KS-2 edit failed: "+edit.Error);
            memberIds.Add(member);
        }
        var ksBefore=SqlServerKsContractScope.ReadOverview(connection,document);
        var mergeRevision=Revision();
        var merged=SqlServerKsExplicitGroups.Save(connection,document,memberIds,"9",mergeRevision);
        if(!merged.Saved||merged.Revision==mergeRevision)throw new Exception("KS-3 membership was not committed.");
        var reopened=SqlServerKsContractScope.ReadOverview(connection,ds);
        var report=KsGroupReport.Calculate(reopened,"9");
        if(report.Acts.Count!=3||!report.Acts.Select(a=>a.Id).ToHashSet().SetEquals(memberIds)||
            !report.Acts.Select(a=>a.Number).Order().SequenceEqual(numbers.Order())||
            report.PeriodGross!=ksBefore.Acts.Sum(a=>a.Total)||
            reopened.Acts.Sum(a=>a.Total)!=ksBefore.Acts.Sum(a=>a.Total))
            throw new Exception("Persistent KS-3 lost membership, renumbered acts or duplicated money.");
        var stale=SqlServerKsExplicitGroups.Save(connection,document,memberIds,"8",mergeRevision);
        if(stale.Saved||Revision()!=merged.Revision)throw new Exception("Stale group write was accepted.");
        var blocked=SqlServerActs.Delete(connection,memberIds[0],Revision(),ds);
        if(blocked.Saved||Revision()!=merged.Revision)throw new Exception("Grouped KS-2 deletion was accepted.");
        var removed=SqlServerActs.Delete(connection,memberIds[0],Revision(),ds,removeFromDraftGroup:true);
        if(!removed.Saved)throw new Exception("Confirmed grouped KS-2 deletion failed: "+removed.Error);
        var remainingScope=SqlServerKsContractScope.ReadOverview(connection,document);
        var remainingIds=memberIds.Skip(1).ToArray();
        if(remainingScope.Acts.Any(a=>a.Id==memberIds[0])||
            !KsGroupReport.Calculate(remainingScope,"9").Acts.Select(a=>a.Id).ToHashSet().SetEquals(remainingIds))
            throw new Exception("Confirmed deletion changed unrelated membership.");
        var separated=SqlServerKsExplicitGroups.Dissolve(connection,document,remainingIds,"9",Revision());
        var finalScope=SqlServerKsContractScope.ReadOverview(connection,document);
        if(!separated.Saved||finalScope.Acts.Any(a=>a.ExplicitKs3Group is not null)||
            KsWorkspaceProjection.Build(finalScope.Acts).Count!=2)
            throw new Exception("Dissolve failed to restore legacy groups.");
        Console.WriteLine("PASS persistent KS-3: three annex/DS acts, fresh read, original numbers/money, stale revision, guarded confirmed deletion and dissolve.");
    }
}

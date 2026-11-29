using System.Text.Json;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class AuxiliaryLegalSnapshotTests
{
    [Fact]
    public void PtoKeepsSeparateLegalAndEstimateIdsInNewAndCopiedSnapshot()
    {
        var source = new PtoContractContext(22, 10, "ДС-2", "01.01.2026", "ОВ", "dop", "Старый")
        { LegalRequired = true, Agreement = new(101, "Д-1", "02.02.2026", "Заказчик", "Подрядчик") };
        var original = source.NewPackage(10, "Стройка", "Адрес", "Другой");
        var copy = PtoRules.Duplicate(original, "АОСР-2");
        var reopened = JsonSerializer.Deserialize<PtoPackage>(JsonSerializer.Serialize(original, PtoRules.Json), PtoRules.Json)!;
        Assert.Equal(22L, reopened.ContractId);
        Assert.Equal(101L, reopened.AgreementId);
        Assert.Equal(101L, copy.AgreementId);
        Assert.Equal(original.ContractLabel, copy.ContractLabel);
        Assert.Equal("Д-1", copy.ContractNumber);
        Assert.Equal("Стройка", PtoRules.Text(copy, "object"));
        Assert.Null(PtoRules.New(10, "Стройка", "Адрес").AgreementId);
    }

    [Fact]
    public void PtoExistingSourceCannotBeReassignedButDraftTextMayBeEdited()
    {
        var original = PtoRules.New(10, "Стройка", "", 22);
        original.AgreementId = 101;
        var current = JsonSerializer.Deserialize<PtoPackage>(JsonSerializer.Serialize(original, PtoRules.Json), PtoRules.Json)!;
        current.Fields["works"] = "Новый текст";
        PtoRules.RequireSameSource(original, current);
        current.AgreementId = 102;
        Assert.Throws<InvalidOperationException>(() => PtoRules.RequireSameSource(original, current));
        current.AgreementId = 101; current.ContractId = 23;
        Assert.Throws<InvalidOperationException>(() => PtoRules.RequireSameSource(original, current));
        current.ContractId = null;
        Assert.Throws<ArgumentException>(() => PtoRules.ValidateShape(current));
    }

    [Fact]
    public void LetterSnapshotPreservesIndependentAgreementIdentityAndLegacyObjectScope()
    {
        var letter = new LetterDocument { ObjectId = 10, ContractId = 22 };
        LetterContext.ApplyAgreementSnapshot(letter, 101, "Д-1", "", "", "Заказчик", "main", "ОВ", "3", "", true);
        var copy = LettersRules.CopyDraft(letter, new DateTime(2026, 11, 29));
        Assert.Equal(101L, copy.AgreementId);
        Assert.Equal(letter.ContractLabel, copy.ContractLabel);
        Assert.True(LetterContext.Belongs(letter, 10, 22));
        Assert.False(LetterContext.Belongs(letter, 11, 22));
        Assert.True(LetterContext.Belongs(new LetterDocument { ContractId = 22 }, 10, 22));
        var current = JsonSerializer.Deserialize<LetterDocument>(JsonSerializer.Serialize(letter, LettersRules.Json), LettersRules.Json)!;
        current.Subject = "Исправленный текст";
        Assert.False(LetterContext.RequireContextUpdate(letter, current, false));
        var fingerprint = LettersRules.Fingerprint(current);
        current.AgreementId = 102;
        Assert.NotEqual(fingerprint, LettersRules.Fingerprint(current));
        Assert.Throws<InvalidOperationException>(() => LetterContext.RequireContextUpdate(letter, current, false));
    }

    [Fact]
    public void UnboundLetterCanAttachToObjectButCannotSilentlyChooseContract()
    {
        var old = new LetterDocument();
        var current = new LetterDocument { ObjectId = 10 };
        Assert.True(LetterContext.RequireContextUpdate(old, current, false));
        current.ContractId = 22;
        Assert.Throws<InvalidOperationException>(() => LetterContext.RequireContextUpdate(old, current, false));
        Assert.True(LetterContext.RequireContextUpdate(old, current, true));
        current.AgreementId = 101;
        Assert.Throws<InvalidOperationException>(() => LetterContext.RequireContextUpdate(old, current, true));
    }

    private static string Source(string project,string path)
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"src",project,path)))
            root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src",project,path));
    }

    [Fact]
    public void TechnicalDocumentsRemainObjectScopedAndLegalRoutesUseExactSource()
    {
        var access=Source("GmcSmeta.App","PeopleWindow.xaml.cs");
        Assert.Contains("_db.Site(objectId) != site",access);
        Assert.Contains("_db.RegisterExport(objectId, \"list\"",access);
        Assert.DoesNotContain("_db.OrderSite(objectId",access);
        var passports=Source("GmcSmeta.App","PassportsWindow.Operations.cs");
        Assert.Contains("VentPassports.Create(_objectId, _objectName, _objectAddress)",passports);
        var order=Source("GmcSmeta.App","OrderIssueService.cs");
        Assert.Contains("db.OrderSite(request.ObjectId, request.DocumentId) != request.SiteSnapshot",order);
        Assert.Contains("AgreementId = request.SiteSnapshot.AgreementId",order);
        var letter=Source("GmcSmeta.Core","Db/SqlServerLetters.AgreementContext.cs");
        Assert.Contains("a.id=c.agreement_id AND a.object_id=c.object_id",letter);
        Assert.Contains("c.id=@contract AND c.object_id=@object",letter);
        var pto=Source("GmcSmeta.App","PtoWindow.Packages.cs");
        Assert.Contains("archive.Sql.Save(package,sourceRevision);",pto);
        var store=Source("GmcSmeta.Core","Db/SqlServerPto.cs");
        Assert.Contains("SqlServerDatabase.LockRevision(conn,tx)",store);
        Assert.Contains("PtoRules.RequireSameSource(existing,p);",store);
    }

    [Fact]
    public void HistoricalJsonAndLegacyFingerprintsDoNotAcquireInventedAgreement()
    {
        var legacyLetter = new LetterDocument { ObjectId = 10, ContractId = 22 };
        var fingerprint = LettersRules.Fingerprint(legacyLetter);
        legacyLetter.ContractLabel = "Историческая подпись";
        Assert.Equal(fingerprint, LettersRules.Fingerprint(legacyLetter)); // legacy hash contract
        Assert.DoesNotContain("AgreementId", JsonSerializer.Serialize(legacyLetter, LettersRules.Json));
        Assert.DoesNotContain("AgreementId", JsonSerializer.Serialize(PtoRules.New(10, "Стройка", ""), PtoRules.Json));
        var historicalOrder = new OrderSnapshot(1, "Сотрудник", ["order.docx"], "1", Guid.NewGuid());
        var oldJson = JsonSerializer.Serialize(historicalOrder);
        Assert.DoesNotContain("AgreementId", oldJson);
        Assert.Null(JsonSerializer.Deserialize<OrderSnapshot>(oldJson)!.AgreementId);
        var issued = historicalOrder with { DocumentId = 22, AgreementId = 101, AgreementCompanyId = 7, ContractReference = "№ Д-1" };
        var snapshot = JsonSerializer.Deserialize<OrderSnapshot>(JsonSerializer.Serialize(issued))!;
        Assert.Equal(101L, snapshot.AgreementId);
        Assert.Equal(22L, snapshot.DocumentId);
        Assert.Equal("№ Д-1", snapshot.ContractReference);
    }
}

using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlOwnedAgreementSubjectTests
{
    [Fact]
    public void SubjectIntentBindsExactTextAndActualMember()
    {
        var nonce = Guid.NewGuid().ToString("N");
        var operation = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var basis = new SqlOwnedAgreementSubjectCommand.Original(Guid.NewGuid(),13,17,19,"М-1","Исходный ");
        SqlOwnedAgreementSubjectCommand Make(SqlOwnedAgreementSubjectCommand.Original original, string text) =>
            new(nonce,original,text,operation,owner);
        var full = new string('я',1996) + "\r\n😀";
        var exact = Make(basis,full);
        Assert.Equal(2000,full.Length);
        Assert.Equal("Исходный ",Assert.Single(exact.Intent.Changes).Expected.Value);
        Assert.Equal(full,Assert.Single(exact.Intent.Changes).Desired.Value);
        Assert.NotEqual(exact.Intent.RequestFingerprint,Make(basis with { MainId = 20 },full).Intent.RequestFingerprint);
        Assert.NotEqual(exact.Intent.RequestFingerprint,Make(basis with { MainNumber = "М-1 " },full).Intent.RequestFingerprint);
        Assert.NotEqual(exact.Intent.RequestFingerprint,Make(basis with { Subject = "Исходный" },full).Intent.RequestFingerprint);
        Assert.NotEqual(Make(basis,"Редакция").Intent.RequestFingerprint,Make(basis,"Редакция ").Intent.RequestFingerprint);
        Assert.Throws<ArgumentException>(()=>Make(basis,full+" "));
        Assert.Throws<ArgumentException>(()=>Make(basis,basis.Subject));
    }

    [Fact]
    public void SubjectReadbackKeepsTheVisibleFloorAcrossJournalRecovery()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App"))) root = root.Parent;
        Assert.NotNull(root);
        var card = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "AgreementCardView.OwnedLegalCreate.cs"));

        // The launch watermark admits a read that is too old for the actual editor.
        var epoch = Guid.NewGuid();
        var launch = new SqlWriteFeedCursor(epoch, 10, 2, 17);
        var shown = new SqlWriteFeedCursor(epoch, 20, 2, 17);
        var rewound = new SqlWriteFeedCursor(epoch, 15, 2, 17);
        var newer = new SqlWriteFeedCursor(epoch, 25, 2, 17);
        Assert.True(rewound.IsCompletedContinuationOf(launch));
        Assert.False(rewound.IsCompletedContinuationOf(shown));
        Assert.True(newer.IsCompletedContinuationOf(shown));

        var dispatch = card[..card.IndexOf("private async Task ResolveOwnedLegalCreationAsync(", StringComparison.Ordinal)];
        Assert.Contains("snapshot.ScopedCursor is not { IsPartial:false } subjectFloor",dispatch);
        Assert.Contains("subjectFloor.ProtocolEpoch!=subject.Epoch",dispatch);
        Assert.Contains("attempt=new(null,subjectEdit,subjectFloor)",dispatch);
        var confirmed = card[card.IndexOf("SqlWriteReceipt.RequireConfirmed(_legalCreateSession,command.Intent,result)", StringComparison.Ordinal)..];
        var creation = confirmed.IndexOf("if(await LoadCard(null",StringComparison.Ordinal);
        Assert.True(creation>=0);
        var subject = confirmed[..creation];
        Assert.Contains("var floor=pending.SubjectFloor",subject);
        Assert.Contains("fresh.ScopedCursor?.IsCompletedContinuationOf(floor)!=true",subject);
        Assert.Contains("legalId,displayed:floor",subject);
        Assert.DoesNotContain("ExecutePrepared",subject);
        Assert.DoesNotContain("LegalSubjectBox.Text=",subject);
        Assert.Contains("command.ReadConfirmedCardAsync(_connection,_legalCreateSession,result,_scopedLaunchCursor)",confirmed[creation..]);
    }

    [Fact]
    public void NormalCardUsesExactSubjectWriterWithTerminalProof()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core"))) root = root.Parent;
        Assert.NotNull(root);
        var sql = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var app = Path.Combine(root.FullName, "src", "GmcSmeta.App");
        var executor = File.ReadAllText(Path.Combine(sql, "SqlWriteExecutor.cs"));
        Assert.Contains("adapter is SqlOwnedAgreementSubjectCommand", executor);
        var writer = File.ReadAllText(Path.Combine(sql, "SqlOwnedAgreementSubjectCommand.cs"));
        Assert.Contains("SET subject=@desired", writer);
        Assert.Contains("DATALENGTH(subject)=DATALENGTH(@original)", writer);
        Assert.Contains("SqlServerKsContractScope.OpeningKey", writer);
        Assert.Contains("SqlServerKsInitialCosts.Key", writer);
        Assert.Contains("o.site_full", writer);
        Assert.Contains("c.ks_site_part", writer);
        Assert.DoesNotContain("ReadEnabledSchema32Kinds", writer);
        Assert.True(writer.IndexOf("SqlWriteReceiptStore.Record", StringComparison.Ordinal) <
            writer.IndexOf("var terminal", StringComparison.Ordinal));
        var card = File.ReadAllText(Path.Combine(app, "AgreementCardView.OwnedLegalCreate.cs"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(card, "new ContractCellSaveQueue").Cast<object>());
        Assert.Contains("SqlOwnedAgreementSubjectCommand", card);
    }
}

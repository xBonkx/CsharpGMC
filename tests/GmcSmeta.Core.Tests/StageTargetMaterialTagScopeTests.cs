using GmcSmeta.Core.Db;
using Witness = GmcSmeta.Core.Db.SqlStageTargetCommand.TagWitness;

namespace GmcSmeta.Core.Tests;

public sealed class StageTargetMaterialTagScopeTests
{
    [Fact]
    public void RemainderCreationReusesItsSourceWitnessAfterItsProvisionalReceipt()
    {
        var creation = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlStageCreationCommand.cs");
        var receipt = creation.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var verify = creation.IndexOf("beforeMoney, current.RestDigest", StringComparison.Ordinal);
        Assert.True(receipt >= 0 && verify > receipt);
        var terminal = AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerStages.CreatedReadback.cs");
        Assert.Contains("if (rest) SqlStageCreationCommand.AppendRestDigestRead(cmd, createdRest: stageId);", terminal);
        var money = terminal.IndexOf("ReadStageMoneyRow(r)", StringComparison.Ordinal);
        var source = terminal.IndexOf("SqlStageCreationCommand.ReadRestDigestResults(r, default)", StringComparison.Ordinal);
        Assert.True(money >= 0 && source > money);
        Assert.DoesNotContain("ReadRestDigest(conn", terminal);

        using var cmd = new Microsoft.Data.SqlClient.SqlCommand("SELECT 1;");
        SqlStageCreationCommand.AppendRestDigestRead(cmd, createdRest: 42);
        Assert.Contains("(@createdRest IS NULL OR s.id<>@createdRest OR s.stage_rest<>1)", cmd.CommandText);
        Assert.Equal(42L, cmd.Parameters["@createdRest"].Value);
        Assert.Equal(false, cmd.Parameters["@existing"].Value);
        Assert.Equal(System.Data.SqlDbType.BigInt, cmd.Parameters["@createdRest"].SqlDbType);

        using var existing = new Microsoft.Data.SqlClient.SqlCommand();
        SqlStageCreationCommand.AppendRestDigestRead(existing, includeExistingRest: true);
        Assert.Equal(DBNull.Value, existing.Parameters["@createdRest"].Value);
        Assert.Equal(true, existing.Parameters["@existing"].Value);
        Assert.Throws<ArgumentException>(() => SqlStageCreationCommand.AppendRestDigestRead(existing,
            includeExistingRest: true, createdRest: 42));
    }

    [Fact]
    public void RelevantPeersShareCanonicalTagIdentityAndBlankPeerDoesNotLockCatalog()
    {
        var requests = new SqlWriteScopePlan(SqlStageTargetCommand.MaterialTagScopes([
            new(1, "custom", 20, "custom", "{}", false),
            new(2, "", null, null, null, false),
            new(3, "OTHER ", 4, "other", null, false),
            new(4, "CUSTOM", 20, "custom", "{}", false)
        ])).Requests;
        Assert.Equal(new long[] { 4, 20 }.Select(id =>
            new SqlWriteScopeRequest(new(SqlWriteEntity.Tag, id, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared)),
            requests);
        Assert.DoesNotContain(requests, r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Tag, 7, SqlWriteScopeRole.Identity));
    }

    [Fact]
    public void WitnessJoinsFollowMaterialOperandsAndTheyAreRecheckedBeforeAndAfterDml()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlStageTargetCommand.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        Assert.Contains("LEFT JOIN dbo.tags t ON t.[key]=s.form", source);
        Assert.Contains("s.smr_mode COLLATE Latin1_General_100_BIN2=N'percent' AND LEN(s.smr_mode+N'#')=8", source);
        Assert.Contains("var signed = rows.Any(s => !s.Rest && s.Target.Value is not null);", source);
        Assert.Contains("captureLifecycleTags ? lifecycleHasRestDigest || rows.Any(s => s.Rest) : includeFullMaterials ?? !signed", source);
        Assert.Contains("requests.AddRange(MaterialTagScopes(money.MaterialTags))", source);
        Assert.Contains("parts, finance, proportional, money.MaterialTags", source);
        var apply = source[source.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal)..];
        Assert.Contains("current.Digest != original.Digest", apply[..apply.IndexOf("ApplyProportionalStageMoney", StringComparison.Ordinal)]);
        Assert.Contains("!after.MaterialTags.SequenceEqual(current.Money.MaterialTags)", apply);
    }

    [Fact]
    public void RestCreationFencesNativeTagBeforeDmlAndRechecksAfterProvisionalReceipt()
    {
        const string relative = "src/GmcSmeta.Core/Db/";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, relative, file + ".cs"));
        Assert.Contains("adapter is SqlStageCreationCommand { RequiresRestTagProof: true }", Source("SqlWriteExecutor"));
        var creation = Source("SqlStageCreationCommand");
        var apply = creation[creation.IndexOf("private SqlWriteReceipt ApplyCore", StringComparison.Ordinal)..];
        var journal = apply.IndexOf("SqlWriteReceiptStore.Record", StringComparison.Ordinal);
        Assert.Contains("VerifyRestTag(conn, tx, restId);", apply[..journal]);
        Assert.Contains("VerifyRestTag(conn, tx, restId);", apply[journal..]);
        Assert.Contains("afterFinalWrite: record", apply);
        Assert.True(apply.IndexOf("SqlServerStages.VerifyCreatedStage", StringComparison.Ordinal) > journal);
        Assert.Contains("exactNativeText: true, protectNativeKeys: protectRestTag", creation);
        Assert.Contains("[original.FullId, restId], default, exactNativeText: true", creation);
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK)", Source("SqlStageTargetCommand"));
    }

    [Fact]
    public void RemainderTagDecodesNativeUtf16WithoutNormalizingOrReplacingCodePoints()
    {
        const string key = " ДНС𐐷 ";
        Assert.Equal(key, SqlStageTargetCommand.DecodeRestTagText(System.Text.Encoding.Unicode.GetBytes(key)));
        Assert.Equal("", SqlStageTargetCommand.DecodeRestTagText([]));
        Assert.Throws<InvalidDataException>(() => SqlStageTargetCommand.DecodeRestTagText([0, 0xD8]));
        Assert.Throws<InvalidDataException>(() => SqlStageTargetCommand.DecodeRestTagText([0x41]));
        Assert.Throws<InvalidDataException>(() => SqlStageTargetCommand.DecodeRestTagText(new byte[32002]));
    }

    [Theory]
    [InlineData("unknown", null, null, false)]
    [InlineData("invalid", 0L, "invalid", false)]
    [InlineData("oversized", 5L, "oversized", true)]
    public void UnfenceableTagDependencyRejectsBeforeLocks(string form, long? id, string? key, bool oversized)
    {
        Assert.Throws<SqlWriteDependencyException>(() => SqlStageTargetCommand.MaterialTagScopes(
            [new Witness(1, form, id, key, null, oversized)]).ToArray());
    }
}

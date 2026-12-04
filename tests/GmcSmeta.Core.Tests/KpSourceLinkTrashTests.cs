using System.Text.Json;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KpSourceLinkTrashTests
{
    private static JsonDocument Snapshot(string links) => JsonDocument.Parse("""
        {"contracts":[{"id":1,"object_id":7,"kind":"kp","locked":false,"stage_rest":false}],
         "systems":[],"positions":[],"kp_source_links":
        """ + links + "}");

    [Theory]
    [InlineData("main")]
    [InlineData("kp")]
    public void DraftSourceLinkSnapshotIsRestorable(string kind)
    {
        using var snapshot = Snapshot($$"""[{"id":2,"base_contract_id":1,"object_id":7,"kind":"{{kind}}"}]""");
        TrashRestoreSafety.ValidateSnapshot(snapshot.RootElement, "contract");
    }

    [Theory]
    [InlineData("[{\"id\":2,\"base_contract_id\":1,\"object_id\":8,\"kind\":\"main\"}]")]
    [InlineData("[{\"id\":2,\"base_contract_id\":99,\"object_id\":7,\"kind\":\"main\"}]")]
    [InlineData("[{\"id\":2,\"base_contract_id\":1,\"object_id\":7,\"kind\":\"dop\"}]")]
    [InlineData("[{\"id\":1,\"base_contract_id\":1,\"object_id\":7,\"kind\":\"main\"}]")]
    [InlineData("[{\"id\":2,\"base_contract_id\":1,\"object_id\":7,\"kind\":\"main\",\"extra\":true}]")]
    public void WrongOwnerSourceRoleOrFieldsAreRejected(string links)
    {
        using var snapshot = Snapshot(links);
        Assert.ThrowsAny<Exception>(() => TrashRestoreSafety.ValidateSnapshot(snapshot.RootElement, "contract"));
    }

    [Fact]
    public void GenericHistoricalLinksRemainProtected()
    {
        using var snapshot = JsonDocument.Parse("""
            {"contracts":[{"id":1,"object_id":7,"kind":"kp","locked":false}],
             "contract_links":[{"id":2,"base_contract_id":1}]}
            """);
        Assert.Throws<InvalidOperationException>(() => TrashRestoreSafety.ValidateSnapshot(snapshot.RootElement, "contract"));
    }
}

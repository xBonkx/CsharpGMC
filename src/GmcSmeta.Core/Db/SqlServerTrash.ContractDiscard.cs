using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // Only these ordinary estimate auxiliaries have an explicit scoped writer.
    // No opt-out for acts, movements, shipments, attachments or other documents.
    private static readonly (string Key, string Label)[] DiscardableContractSections =
    [
        ("procurement", "данные закупок по позициям"),
        ("smr_costs", "себестоимость СМР"),
        ("spec_revisions", "история редакций спецификации"),
        ("price_links", "ссылки истории цен на КП (сами цены останутся)")
    ];

    private sealed record ContractDiscardDump(Dictionary<string, object?> Dump,
        IReadOnlyList<string> Losses, string? Token);

    private static ContractDiscardDump BuildContractDiscardPreview(SqlConnection conn, SqlTransaction tx,
        long contractId, long objectId)
    {
        SqlServerWorkspace.RequireDeletionScope(conn, tx, contractId, wholeObject: false,
            expectedObjectId: objectId);
        var dump = DumpContracts(conn, tx, new List<long> { contractId });
        // Bind the confirmation to the full original snapshot, not only counts.
        var original = JsonSerializer.Serialize(dump, JsonOptions);
        var losses = new List<string>();
        foreach (var (key, label) in DiscardableContractSections)
        {
            if (dump.TryGetValue(key, out var value) &&
                value is List<Dictionary<string, object?>> rows && rows.Count > 0)
            {
                losses.Add($"{label}: {rows.Count}");
                dump[key] = new List<Dictionary<string, object?>>();
            }
        }
        var snapshot = JsonSerializer.SerializeToElement(dump, JsonOptions);
        // All remaining restoration and external-dependency guards stay intact.
        TrashRestoreSafety.ValidateSnapshot(snapshot, "contract");
        RequireRestorableKpPositionMetadata(snapshot);
        ValidateCurrentKpSourceLinks(conn, tx, snapshot, restoring: false);
        RequireNoExternalDependencies(conn, tx, snapshot);
        var token = losses.Count == 0 ? null :
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(original)));
        return new(dump, losses, token);
    }

    internal static (IReadOnlyList<string> Details, IReadOnlyList<string> Losses, string? Token)
        PreviewContractDiscard(SqlConnection conn, SqlTransaction tx, long contractId, long objectId)
    {
        var preview = BuildContractDiscardPreview(conn, tx, contractId, objectId);
        return (DescribeValidatedRows(preview.Dump), preview.Losses, preview.Token);
    }
}

using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Catalog prices are SQL FLOATs. The common paste row keeps decimals for
// ordinary copies, but this proof-carrying row must not round-trip a native
// price or turn an absent purchase price into an explicit zero.
internal sealed record SqlCatalogCopiedRow(SqlCatalogRootPick Source,decimal Quantity)
    : CopiedRow(Source.Name,Source.Unit,Quantity,0m,null,"","",null)
{
    internal static string KeyOf(CopiedRow row) => row is SqlCatalogCopiedRow catalog
        ? catalog.Source.Key : GmcSmeta.Core.Domain.Catalog.Key(row.Name,row.Unit);
    internal static double PriceOf(CopiedRow row) => row is SqlCatalogCopiedRow catalog
        ? (double)catalog.Source.Price.Value! : (double)row.Price;
    internal static double? PurchaseOf(CopiedRow row) => row is SqlCatalogCopiedRow catalog
        ? (double?)catalog.Source.PurchasePrice.Value : (double?)row.PurchasePrice;
}

internal sealed partial class SqlRootPositionInsertCommand
{
    internal static Task<SqlCatalogRootPick[]> CaptureCatalogBatchPicksAsync(string cs,string nonce,Original section,
        IReadOnlyList<long> ids,SqlWriteFeedCursor shown,CancellationToken token=default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:shown);
            if(!section.RequiresProtectedIdentity || !Admitted(section.Identity) || section.Identity.ProtocolEpoch!=shown.ProtocolEpoch ||
                !checkpoint.Cursor.IsCompletedContinuationOf(shown) || !checkpoint.EnabledKinds.Contains(FixtureKind) ||
                !SameOriginal(Read(conn,tx,section.Identity.ContractId,section.SystemId,false,ct),section) ||
                ids.Count is <1 or >PastedPositions.MaxRows || ids.Distinct().Count()!=ids.Count)
                throw new SqlWriteDependencyException("Изменились раздел или выбранный список справочника.");
            var range=ReadCatalogDonorIndex(conn,tx,ct);
            return ids.Select(id=>ReadCatalogPick(conn,tx,section.Identity,id,null,ct,range)).ToArray();
        },token);

    internal static SqlRootPositionInsertCommand CreateOwnedCatalogBatch(string nonce,Original section,
        IReadOnlyList<(SqlCatalogRootPick Pick,decimal Quantity)> choices,Guid operation,Guid owner,long? afterId)
    {
        if(!Guid.TryParseExact(nonce,"N",out _) || !section.RequiresProtectedIdentity || !Admitted(section.Identity) ||
            section.SystemId<=0 || choices.Count is <2 or >PastedPositions.MaxRows ||
            choices.Count>SqlPositionOrderOriginal.MaxPositions-Members(section).Count ||
            choices.Any(c=>c.Quantity<=0m || c.Pick.Owner!=section.Identity || !ValidCatalogPick(c.Pick)) ||
            choices.Select(c=>c.Pick.CatalogId).Distinct().Count()!=choices.Count)
            throw new SqlWriteDependencyException("Не подтверждён весь пакет позиций справочника.");
        var native=Members(section).OrderBy(entry=>entry.Order).ToArray();
        if(afterId is long anchor && !native.Any(e=>e.Id==anchor && e.ParentId is null && e.Outside==false) ||
            native.Where((e,i)=>e.Order!=i || e.StageSource is not null).Any() ||
            !SqlSectionOrderOriginal.MatchesDisplayedTree(native,native.Select(e=>(e.Id,e.ParentId)),
                SqlPositionOrderOriginal.MaxPositions,minEntries:0))
            throw new SqlWriteDependencyException("Выберите обычную строку или существующий раздел КП.");
        return new(nonce,section with {Members=Array.AsReadOnly(Members(section).ToArray())},operation,owner,afterId:afterId,
            batch:choices.Select(x=>new ClipboardRoot(new SqlCatalogCopiedRow(x.Pick,x.Quantity),x.Pick.CatalogId)).ToArray());
    }

    private void RequireCatalogBatchPicks(SqlConnection conn,SqlTransaction tx,IReadOnlyList<long>? inserted)
    {
        if(batch is null || batch[0].Row is not SqlCatalogCopiedRow) return;
        var range=ReadCatalogDonorIndex(conn,tx,default);
        foreach(var i in Enumerable.Range(0,batch.Length).OrderBy(i=>batch[i].CatalogId))
        {
            if(batch[i].Row is not SqlCatalogCopiedRow copy ||
                ReadCatalogPick(conn,tx,copy.Source.Owner,copy.Source.CatalogId,inserted?[i],default,range)!=copy.Source)
                throw new SqlWriteDependencyException("Позиции справочника или исходные цены изменились. Весь пакет отменён.");
        }
    }
}

using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    // One active owner, one legal ID, exactly its MAIN and direct DOP. Reuse
    // the same strict archive decoder and locking rules as actual transfer.
    // Never pass a fictitious second owner through the transfer entry point.
    internal static void RequireNoIncomingOwnedAgreementDateHistory(SqlConnection conn,SqlTransaction tx,
        long owner,long agreement,long main,long dop,Action<TrashDependencyScope> requireOrderHistory)
    {
        ArgumentNullException.ThrowIfNull(requireOrderHistory);
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted) ||
            owner<=0 || agreement<=0 || main<=0 || dop<=0 || main==dop)
            throw new SqlWriteDependencyException("Не подтверждён состав юридического договора для проверки истории.");
        var snapshot=JsonSerializer.SerializeToElement(new
        {
            objects=new[] {new {id=owner}},
            contracts=new[] {new {id=main},new {id=dop}},
            agreements=new[] {new {id=agreement}}
        });
        // Preserve the established order-history -> archive proof lock order.
        requireOrderHistory(TrashDependencyScope.FromSnapshot(snapshot));
        try{_=RequireNoExternalDependencies(conn,tx,snapshot,typedDependency:true);}
        catch(InvalidDataException error)
        {throw new SqlWriteDependencyException("Не подтверждено отсутствие архивных связей договора: "+error.Message);}
    }
}

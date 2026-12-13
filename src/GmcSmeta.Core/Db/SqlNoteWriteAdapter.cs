using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>First real field adapter. Does not widen scope, substitute a fresh original or start its own queue.</summary>
public sealed class SqlNoteWriteAdapter(SqlNoteWriteBaseline original) : ISqlWriteAdapter
{
    public const string CommandKind = "position_note";
    public string Kind => CommandKind;

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(original);
        original.RequireIntent(intent);
        SqlWriteScopeRequest[] domain = [
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.System, original.SystemId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Field, "note"), SqlWriteLockMode.Exclusive)];
        return new(domain.Concat(intent.Expectations.Select(e => new SqlWriteScopeRequest(
            new(e.Target.Entity, e.Target.Id, SqlWriteScopeRole.Field, e.Target.Field), SqlWriteLockMode.Shared))));
    }

    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        original.RequireIntent(intent);
        var current = SqlNoteWriteBaseline.ReadCurrent(connection, transaction, original.ContractId, original.PositionId);
        if (current.ProtocolEpoch != original.ProtocolEpoch || current.SystemId != original.SystemId ||
            current.ObjectId != original.ObjectId || !current.Name.Equals(original.Name) ||
            !current.Unit.Equals(original.Unit) || !current.CatalogId.Equals(original.CatalogId) || !current.Form.Equals(original.Form))
            throw new SqlWriteDependencyException("Note identity, ownership or protocol changed after the displayed original.");
        if (!current.OriginalNote.Equals(original.OriginalNote))
            throw new SqlWriteConflictException(new(intent.Changes[0].Target, original.OriginalNote,
                current.OriginalNote, intent.Changes[0].Desired, Isolated: true));
    }

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        original.RequireIntent(intent);
        var change = intent.Changes[0];
        var unchanged = change.Expected.Equals(change.Desired);
        var predicate = "id=@id AND ((note COLLATE Latin1_General_100_BIN2=@before COLLATE Latin1_General_100_BIN2 " +
            "AND DATALENGTH(note)=DATALENGTH(@before)) OR (note IS NULL AND @before IS NULL))";
        var sql = unchanged
            ? "SELECT note,note FROM dbo.positions WHERE " + predicate
            : "DECLARE @actual TABLE(before_value nvarchar(max),after_value nvarchar(max)); " +
                "UPDATE dbo.positions SET note=@after OUTPUT deleted.note,inserted.note INTO @actual WHERE " +
                predicate + "; SELECT before_value,after_value FROM @actual";
        using var command = new SqlCommand(sql, connection, transaction);
        command.Parameters.Add("@id", SqlDbType.BigInt).Value = original.PositionId;
        command.Parameters.Add("@before", SqlDbType.NVarChar, -1).Value = change.Expected.Value ?? DBNull.Value;
        command.Parameters.Add("@after", SqlDbType.NVarChar, -1).Value = change.Desired.Value ?? DBNull.Value;
        SqlWriteReceipt receipt;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new SqlWriteDependencyException("Note changed during the guarded operation.");
            receipt = new(intent, [new(change.Target, SqlWriteValue.From(reader.IsDBNull(0) ? null : reader.GetValue(0)),
                SqlWriteValue.From(reader.IsDBNull(1) ? null : reader.GetValue(1)))]);
        }
        if (!unchanged)
        {
            using var log = new SqlCommand("INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                "VALUES(@ts,@user,N'position',@id,N'update',@details,@contract,@object)", connection, transaction);
            log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = original.PositionId;
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.ContractId;
            log.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                $"{original.ContractName} / {original.SystemName} / {original.Name.Value}: note: «{receipt.Changes[0].Before.Value ?? ""}» → «{receipt.Changes[0].After.Value ?? ""}»";
            log.ExecuteNonQuery();
        }
        return receipt;
    }
}

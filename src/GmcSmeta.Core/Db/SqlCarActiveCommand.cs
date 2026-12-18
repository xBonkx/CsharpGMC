namespace GmcSmeta.Core.Db;

/// <summary>
/// Typed S-01 owner for the directory car active toggle (dbo.cars.active).
/// The shared directory-active core owns the displayed originals, DML,
/// provisional journal receipt and post-journal native proof.
/// </summary>
internal sealed class SqlCarActiveCommand : SqlDirectoryActiveCommand
{
    internal const string FixtureKind = "fixture32_car_active";

    private SqlCarActiveCommand(string nonce, SqlWriteIntent intent, SqlWriteFeedCursor? basisCursor)
        : base(nonce, intent, basisCursor, FixtureKind, person: false, SqlWriteEntity.Car) { }

    internal static SqlCarActiveCommand Create(string nonce, SqlDirectoryActiveCommand.Snapshot basis,
        IReadOnlyCollection<long> ids, bool active, Guid operation, Guid session) =>
        new(nonce, CreateIntent(basis, person: false, ids, active, operation, session, FixtureKind), basis.Cursor);

    protected override SqlDirectoryActiveCommand CreateFromIntent(string nonce,
        SqlWriteIntent intent, SqlWriteFeedCursor? basisCursor) =>
        new SqlCarActiveCommand(nonce, intent, basisCursor);
}

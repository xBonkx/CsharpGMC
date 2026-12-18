namespace GmcSmeta.Core.Db;

/// <summary>
/// Typed S-01 owner for the directory person active toggle (dbo.people.active).
/// It reuses the same shared directory-active core as the car toggle and the
/// original legacy UPDATE/SqlDmlCount, without meta.rev/AppLock/own COMMIT.
/// </summary>
internal sealed class SqlPersonActiveCommand : SqlDirectoryActiveCommand
{
    internal const string FixtureKind = "fixture32_person_active";

    private SqlPersonActiveCommand(string nonce, SqlWriteIntent intent, SqlWriteFeedCursor? basisCursor)
        : base(nonce, intent, basisCursor, FixtureKind, person: true, SqlWriteEntity.Person) { }

    internal static SqlPersonActiveCommand Create(string nonce, SqlDirectoryActiveCommand.Snapshot basis,
        IReadOnlyCollection<long> ids, bool active, Guid operation, Guid session) =>
        new(nonce, CreateIntent(basis, person: true, ids, active, operation, session, FixtureKind), basis.Cursor);

    protected override SqlDirectoryActiveCommand CreateFromIntent(string nonce,
        SqlWriteIntent intent, SqlWriteFeedCursor? basisCursor) =>
        new SqlPersonActiveCommand(nonce, intent, basisCursor);
}

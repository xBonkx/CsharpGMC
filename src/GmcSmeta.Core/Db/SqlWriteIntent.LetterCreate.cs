namespace GmcSmeta.Core.Db;

public sealed partial class SqlWriteIntent
{
    // Creation is absence -> first revision, never an update from a fictitious rev 0.
    internal static SqlWriteIntent CreateFirstLetterDraft(Guid operation,Guid session,Guid epoch,Guid letter,
        long objectId,long contract,long agreement,string ownerDigest,string payloadDigest)
    {
        if(epoch==Guid.Empty || !ValidDigest(ownerDigest) || !ValidDigest(payloadDigest))
            throw new ArgumentException("Exact letter creation evidence required.");
        SqlWriteTarget Target(string name)=>new(SqlWriteEntity.Letter,letter,name);
        return new(operation,session,SqlServerLetters.DraftCreateCommand.FixtureKind,
            [new(Target("exists"),SqlWriteValue.From(false),SqlWriteValue.From(true)),
             new(Target("payload_digest"),SqlWriteValue.From(null),SqlWriteValue.From(payloadDigest)),
             new(Target("revision"),SqlWriteValue.From(null),SqlWriteValue.From(1L))],
            [new(new(SqlWriteEntity.Contract,contract,"letter_owner_digest"),SqlWriteValue.From(ownerDigest)),
             new(new(SqlWriteEntity.Object,objectId,"exists"),SqlWriteValue.From(true)),
             new(new(SqlWriteEntity.Agreement,agreement,"exists"),SqlWriteValue.From(true))],
             null,epoch,true);
        static bool ValidDigest(string value)=>value is {Length:64} && value.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
    }
}

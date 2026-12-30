using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public sealed partial class SqlWriteIntent
{
    internal static SqlWriteIntent CreateLetterFileAppend(Guid operation,Guid session,Guid epoch,Guid letter,
        string before,string after,long revision,string history,DateTime created,DateTime updated,
        LetterAttachment file,int position,long bytes,string rootDigest,string fileDigest)
    {
        if(file.Id==Guid.Empty || position<0 || bytes<=0 || rootDigest is not {Length:64} ||
            fileDigest is not {Length:64} || !rootDigest.All(Uri.IsHexDigit) || !fileDigest.All(Uri.IsHexDigit))
            throw new ArgumentException("Exact file publication evidence required.");
        var shared=CreateLetterDraft(operation,session,epoch,letter,before,after,revision,history,created,updated);
        SqlWriteTarget Target(string name)=>new(SqlWriteEntity.LetterFile,file.Id,name);
        return new(operation,session,SqlServerLetters.DraftCommand.FileAppendFixtureKind,
            [..shared.Changes,new(Target("exists"),SqlWriteValue.From(false),SqlWriteValue.From(true)),
             new(Target("payload_digest"),SqlWriteValue.From(null),SqlWriteValue.From(fileDigest)),
             new(Target("position"),SqlWriteValue.From(null),SqlWriteValue.From(position)),
             new(Target("letter_id"),SqlWriteValue.From(null),SqlWriteValue.From(letter))],
            [..shared.Expectations,new(Target("archive_root_digest"),SqlWriteValue.From(rootDigest)),
             new(Target("content_bytes"),SqlWriteValue.From(bytes))],
            null,epoch,true);
    }
}

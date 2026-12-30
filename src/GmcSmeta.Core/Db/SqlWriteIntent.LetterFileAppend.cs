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
        var intent=new SqlWriteIntent(operation,session,SqlServerLetters.DraftCommand.FileAppendFixtureKind,
            [..shared.Changes,new(Target("exists"),SqlWriteValue.From(false),SqlWriteValue.From(true)),
             new(Target("payload_digest"),SqlWriteValue.From(null),SqlWriteValue.From(fileDigest)),
             new(Target("position"),SqlWriteValue.From(null),SqlWriteValue.From(position)),
             new(Target("letter_id"),SqlWriteValue.From(null),SqlWriteValue.From(letter))],
            [..shared.Expectations,new(Target("archive_root_digest"),SqlWriteValue.From(rootDigest)),
             new(Target("content_bytes"),SqlWriteValue.From(bytes))],
            null,epoch,true);
        if(!HasExactLetterFileAppendShape(intent))throw new ArgumentException("Exact bounded file append shape required.");
        return intent;
    }

    internal static bool HasExactLetterFileAppendShape(SqlWriteIntent intent)
    {
        if(intent.Kind!=SqlServerLetters.DraftCommand.FileAppendFixtureKind || !intent.NativeLetterDraft ||
            !intent.HasGuidTargets || intent.ProtocolEpoch is not Guid epoch || epoch==Guid.Empty ||
            intent.AtomicGroupId is not null || intent.Changes.Count!=6 || intent.Expectations.Count!=11)return false;
        var root=intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Letter).ToArray();
        var child=intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.LetterFile).ToArray();
        if(root.Length!=2 || child.Length!=4 || root[0].Target.GuidId is not Guid letter ||
            child[0].Target.GuidId is not Guid file || letter==Guid.Empty || file==Guid.Empty ||
            root.Any(c=>c.Target.GuidId!=letter) || child.Any(c=>c.Target.GuidId!=file) ||
            intent.Expectations.Any(x=>x.Target.Entity switch
            {SqlWriteEntity.Letter=>x.Target.GuidId!=letter,SqlWriteEntity.LetterFile=>x.Target.GuidId!=file,_=>true}))return false;
        SqlWriteChange? Change(SqlWriteChange[] changes,string field)=>changes.SingleOrDefault(x=>x.Target.Field==field);
        SqlWriteValue? Expected(SqlWriteEntity entity,string field)=>intent.Expectations.SingleOrDefault(x=>
            x.Target.Entity==entity&&x.Target.Field==field)?.Expected;
        static bool Digest(object? value)=>value is string {Length:64} digest&&digest.All(Uri.IsHexDigit);
        var payload=Change(root,"payload_digest");var revision=Change(root,"revision");
        var exists=Change(child,"exists");var metadata=Change(child,"payload_digest");
        var position=Change(child,"position");var parent=Change(child,"letter_id");
        return payload is not null&&Digest(payload.Expected.Value)&&Digest(payload.Desired.Value)&&!payload.Expected.Equals(payload.Desired)&&
            revision?.Expected.Value is long rev&&rev is >0 and <long.MaxValue&&revision.Desired.MatchesNative(rev+1)&&
            exists is not null&&exists.Expected.MatchesNative(false)&&exists.Desired.MatchesNative(true)&&
            metadata is not null&&metadata.Expected.MatchesNative(null)&&Digest(metadata.Desired.Value)&&
            position is not null&&position.Expected.MatchesNative(null)&&position.Desired.Value is int p&&p is >=0 and <1000&&
            parent is not null&&parent.Expected.MatchesNative(null)&&parent.Desired.MatchesNative(letter)&&
            Digest(Expected(SqlWriteEntity.Letter,"history_digest")?.Value)&&
            Expected(SqlWriteEntity.Letter,"created_utc")?.Value is DateTime&&Expected(SqlWriteEntity.Letter,"updated_utc")?.Value is DateTime&&
            Digest(Expected(SqlWriteEntity.LetterFile,"archive_root_digest")?.Value)&&
            Expected(SqlWriteEntity.LetterFile,"content_bytes")?.Value is long bytes&&bytes is >0 and <=SqlServerLetters.DraftFileAppendDelta.MaxPdfBytes;
    }
}

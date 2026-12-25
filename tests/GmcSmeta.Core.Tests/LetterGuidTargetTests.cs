using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class LetterGuidTargetTests
{
    private static readonly Guid Id = Guid.Parse("01020304-0506-0708-090a-0b0c0d0e0f10");
    private static readonly Guid OtherId = Guid.Parse("01020304-0506-0708-090a-0b0c0d0e0f11");
    private static readonly Guid Session = Guid.NewGuid(), Epoch = Guid.NewGuid();

    [Fact]
    public void SameNativeGuidInLetterFileAndSendingTablesHasSeparateStableDomains()
    {
        var document = new LetterDocument { Id=Id };
        var file = new LetterAttachment { Id=Id };
        // gmc_letter_sending has no separate ID column: its own native PK
        // is the same letter_id, but it is NOT the letter row.
        var letter = new SqlWriteTarget(SqlWriteEntity.Letter,document.Id,"state");
        var attachment = new SqlWriteTarget(SqlWriteEntity.LetterFile,file.Id,"state");
        var sending = new SqlWriteTarget(SqlWriteEntity.LetterSending,document.Id,"state");
        Assert.All(new[]{letter,attachment,sending},target=>
        {
            Assert.Equal(Id,target.GuidId);
            Assert.Throws<InvalidOperationException>(()=>target.Id);
        });
        Assert.Equal(3,new HashSet<SqlWriteTarget>{letter,attachment,sending}.Count);
        Assert.NotEqual(letter,new SqlWriteTarget(SqlWriteEntity.Letter,OtherId,"state"));
        Assert.Equal(letter,new SqlWriteTarget(SqlWriteEntity.Letter,Id,"STATE"));
        SqlWriteScopeKey Field(SqlWriteTarget target)=>SqlWriteScopeKey.ForField(target);
        Assert.Equal($"GMC.SqlWrite.v2/Letter/{Id:N}/Field/state",Field(letter).Resource);
        Assert.Equal($"GMC.SqlWrite.v2/LetterFile/{Id:N}/Field/state",Field(attachment).Resource);
        Assert.Equal($"GMC.SqlWrite.v2/LetterSending/{Id:N}/Field/state",Field(sending).Resource);
        Assert.Equal(4,new HashSet<SqlWriteScopeKey>{Field(letter),Field(attachment),Field(sending),SqlWriteScopeKey.ForOperation(Id)}.Count);
        Assert.Throws<ArgumentOutOfRangeException>(()=>new SqlWriteTarget(SqlWriteEntity.Letter,17L,"state"));
        Assert.Throws<ArgumentOutOfRangeException>(()=>new SqlWriteTarget(SqlWriteEntity.LetterFile,Guid.Empty,"state"));
        Assert.Throws<ArgumentOutOfRangeException>(()=>new SqlWriteTarget(SqlWriteEntity.Position,Id,"state"));
        Assert.Throws<ArgumentOutOfRangeException>(()=>new SqlWriteScopeKey(SqlWriteEntity.LetterSending,17L,SqlWriteScopeRole.State));
        Assert.Throws<ArgumentOutOfRangeException>(()=>new SqlWriteScopeKey(SqlWriteEntity.Position,Id,SqlWriteScopeRole.State));
        Assert.Throws<ArgumentOutOfRangeException>(()=>new SqlWriteScopeKey(SqlWriteEntity.Letter,Guid.Empty,SqlWriteScopeRole.State));
    }

    [Fact]
    public void NativeTargetEncodingIsExactAndOldInt64WireAndJsonAreUnchanged()
    {
        var old = new SqlWriteTarget(SqlWriteEntity.Position,17L,"state");
        var guid = new SqlWriteTarget(SqlWriteEntity.Letter,Id,"state");
        byte[] Encode(SqlWriteTarget target)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            SqlWriteBinaryCodec.Target(writer,target);
            var bytes = buffer.ToArray();
            Assert.Equal(bytes.Length,SqlWriteBinaryCodec.TargetSize(target));
            using var reader = new BinaryReader(new MemoryStream(bytes));
            Assert.Equal(target,SqlWriteBinaryCodec.Target(reader));
            Assert.Equal(reader.BaseStream.Length,reader.BaseStream.Position);
            return bytes;
        }

        Assert.Equal(Convert.FromHexString("0300000011000000000000000500000073007400610074006500"),Encode(old));
        Assert.Equal(Convert.FromHexString("100000000403020106050807090a0b0c0d0e0f100500000073007400610074006500"),Encode(guid));
        Assert.Equal(17L,old.Id);
        Assert.Null(old.GuidId);
        Assert.Equal("{\"Entity\":3,\"Id\":17,\"Field\":\"state\"}",JsonSerializer.Serialize(old));
        Assert.Equal(old,JsonSerializer.Deserialize<SqlWriteTarget>(JsonSerializer.Serialize(old)));

        var empty=Encode(guid);
        Array.Clear(empty,4,16);
        using var rejected=new BinaryReader(new MemoryStream(empty));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlWriteBinaryCodec.Target(rejected));
    }

    [Fact]
    public void CanonicalMixedIntentReceiptNotificationAndInverseRetainFullTypedIdentityWithoutDurableAdmission()
    {
        SqlWriteTarget[] targets=[
            new(SqlWriteEntity.LetterFile,Id,"state"),new(SqlWriteEntity.Letter,OtherId,"state"),
            new(SqlWriteEntity.LetterSending,Id,"state"),new(SqlWriteEntity.Letter,Id,"state"),
            new(SqlWriteEntity.Position,17L,"state")];
        var operation=Guid.NewGuid();
        var before=SqlWriteValue.From("before");
        var after=SqlWriteValue.From("after");
        var changes=targets.Select(t=>new SqlWriteChange(t,before,after)).ToArray();
        var intent=new SqlWriteIntent(operation,Session,"letter_identity",changes,protocolEpoch:Epoch);
        var reordered=new SqlWriteIntent(operation,Session,intent.Kind,changes.Reverse(),protocolEpoch:Epoch);
        Assert.True(intent.HasGuidTargets);
        Assert.Equal(intent.RequestFingerprint,reordered.RequestFingerprint);
        Assert.Equal(new[]{targets[4],targets[3],targets[1],targets[0],targets[2]},intent.Changes.Select(c=>c.Target));
        var receipt=new SqlWriteReceipt(intent,changes.Reverse().Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var decoded=SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(receipt),intent);
        Assert.Equal(receipt.Changes.ToArray(),decoded.Changes.ToArray());
        var notification=SqlWriteNotificationCodec.Encode(decoded,Epoch);
        var parsed=SqlWriteNotificationCodec.Decode(notification,operation,Session,Epoch,intent.RequestFingerprint,5);
        Assert.Equal(intent.Changes.Select(c=>c.Target),parsed.Targets);
        Assert.Equal(SHA256.HashData(notification),SqlWriteNotificationCodec.Digest(decoded,Epoch,out var length));
        Assert.Equal(notification.Length,length);
        var inverse=SqlWriteUndoStep.FromConfirmed(Session,intent,new(SqlWriteExecutionState.ConfirmedApplied,decoded))
            .CreateInverse(Guid.NewGuid(),intent.Kind);
        Assert.Equal(intent.Changes.Select(c=>c.Target),inverse.Changes.Select(c=>c.Target));
        Assert.All(inverse.Changes,c=>{Assert.Equal(after,c.Expected);Assert.Equal(before,c.Desired);});
        Assert.Throws<SqlWriteDependencyException>(intent.RequireDurableTargets);
        Assert.Throws<SqlWriteDependencyException>(inverse.RequireDurableTargets);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlWriteExecutor.Prepare(intent,new NeverAdmitted()));
        // Guard also applies when the GUID is only a dependency of a long write.
        var guard=new SqlWriteIntent(Guid.NewGuid(),Session,"cell",[changes[4]],
            [new(targets[2],before)],protocolEpoch:Epoch);
        Assert.Throws<SqlWriteDependencyException>(guard.RequireDurableTargets);
        var ordinary=new SqlWriteIntent(Guid.NewGuid(),Session,"cell",[changes[4]],protocolEpoch:Epoch);
        Assert.False(ordinary.HasGuidTargets);
        ordinary.RequireDurableTargets();
    }

    private sealed class NeverAdmitted : ISqlWriteAdapter
    {
        public string Kind => throw new InvalidOperationException("Unsupported targets must stop before adapter admission.");
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)=>throw new InvalidOperationException();
        public void Validate(SqlConnection connection,SqlTransaction transaction,SqlWriteIntent intent)=>throw new InvalidOperationException();
        public SqlWriteReceipt Apply(SqlConnection connection,SqlTransaction transaction,SqlWriteIntent intent)=>throw new InvalidOperationException();
    }
}

using GmcSmeta.Core.Db;
using static GmcSmeta.Core.Db.SqlServerProcurement;

namespace GmcSmeta.Core.Tests;

public sealed class FirstReceiptWriterTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";

    [Theory]
    [InlineData(21)]
    [InlineData(32)]
    public void GeneratedMovementAndAuditAreBoundToRequestOwnerAndNativeAfterImage(long audit)
    {
        SqlWriteIntent Intent() => new(Guid.NewGuid(),Guid.NewGuid(),OwnedFirstReceipt.FixtureKind,
            [new(new(SqlWriteEntity.Position,13,"procurement_first_receipt"),SqlWriteValue.From(null),SqlWriteValue.From(1d))],
            protocolEpoch:Guid.NewGuid());
        var intent=Intent();
        var witness=new OwnedFirstReceipt.Proof(21,audit,new string('A',64));
        var payload=OwnedFirstReceipt.EncodeProof(intent,Nonce,witness);
        Assert.Equal(witness,OwnedFirstReceipt.DecodeProof(payload,new(intent),Nonce));
        Assert.Throws<InvalidDataException>(()=>OwnedFirstReceipt.DecodeProof(payload,new(Intent()),Nonce));
        Assert.Throws<InvalidDataException>(()=>OwnedFirstReceipt.DecodeProof(payload,new(intent),"1234567890abcdefabcdef0123456789"));
        Assert.Throws<InvalidDataException>(()=>OwnedFirstReceipt.DecodeProof(payload[..^1],new(intent),Nonce));
        Assert.Throws<InvalidDataException>(()=>OwnedFirstReceipt.EncodeProof(intent,Nonce,witness with { MovementId=0 }));
    }
}

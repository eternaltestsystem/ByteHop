using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ByteHop.Core.Connection;
using Xunit;

namespace ByteHop.Core.Tests.Connection;

public class PairingCryptoTests
{
    private static (PairingParticipant Participant, System.Security.Cryptography.ECDiffieHellman Key) NewParticipant(string id)
    {
        var key = PairingCrypto.CreateKey();
        return (new PairingParticipant(id, PairingCrypto.PublicKey(key), PairingCrypto.NewNonce()), key);
    }

    [Fact]
    public void Both_sides_compute_the_same_six_digit_code_and_keys()
    {
        var (a, keyA) = NewParticipant("a");
        var (b, keyB) = NewParticipant("b");

        var transcript = PairingCrypto.Transcript(a, b, "OnlyMe");
        var code = PairingCrypto.Code(transcript);

        Assert.Equal(6, code.Length);
        Assert.All(code, c => Assert.True(char.IsAsciiDigit(c)));

        var keysA = PairingCrypto.DeriveKeys(keyA, b.PublicKey, transcript);
        var keysB = PairingCrypto.DeriveKeys(keyB, a.PublicKey, transcript);
        Assert.Equal(keysA.InitiatorToResponder, keysB.InitiatorToResponder);
        Assert.Equal(keysA.ResponderToInitiator, keysB.ResponderToInitiator);
        Assert.NotEqual(keysA.InitiatorToResponder, keysA.ResponderToInitiator);
    }

    [Fact]
    public void The_view_mode_changes_the_code()
    {
        var (a, _) = NewParticipant("a");
        var (b, _) = NewParticipant("b");

        // A device in the middle cannot turn "only me" into "mutual" without the code changing.
        Assert.NotEqual(PairingCrypto.Transcript(a, b, "OnlyMe"), PairingCrypto.Transcript(a, b, "Mutual"));
    }

    [Fact]
    public void A_swapped_key_breaks_the_commitment()
    {
        var (a, _) = NewParticipant("a");
        var (other, _) = NewParticipant("x");
        var commit = PairingCrypto.Commit(a.PublicKey, a.Nonce);

        Assert.True(PairingCrypto.CommitMatches(commit, a.PublicKey, a.Nonce));
        Assert.False(PairingCrypto.CommitMatches(commit, other.PublicKey, a.Nonce));
    }

    [Theory]
    [InlineData("123456", "123456", true)]
    [InlineData("123 456", "123456", true)]
    [InlineData("123-456", "123456", true)]
    [InlineData("123457", "123456", false)]
    [InlineData("12345", "123456", false)]
    [InlineData("", "123456", false)]
    public void Code_comparison_ignores_spacing(string typed, string expected, bool matches) =>
        Assert.Equal(matches, PairingCrypto.CodeMatches(typed, expected));

    [Fact]
    public void Confirmation_depends_on_the_role()
    {
        var (a, keyA) = NewParticipant("a");
        var (b, _) = NewParticipant("b");
        var transcript = PairingCrypto.Transcript(a, b, "Mutual");
        var keys = PairingCrypto.DeriveKeys(keyA, b.PublicKey, transcript);

        var mac = PairingCrypto.Confirmation(keys, "initiator", transcript);
        Assert.True(PairingCrypto.ConfirmationMatches(keys, "initiator", transcript, mac));
        Assert.False(PairingCrypto.ConfirmationMatches(keys, "responder", transcript, mac));
    }

    [Fact]
    public async Task Secure_channel_carries_messages_and_rejects_tampering()
    {
        var key1 = Enumerable.Repeat((byte)1, 32).ToArray();
        var key2 = Enumerable.Repeat((byte)2, 32).ToArray();
        var wire = new MemoryStream();

        var sender = new SecureChannel(new FrameStream(wire), key1, key2);
        await sender.SendAsync("hello"u8.ToArray(), TestContext.Current.CancellationToken);
        await sender.SendAsync("again"u8.ToArray(), TestContext.Current.CancellationToken);

        wire.Position = 0;
        var receiver = new SecureChannel(new FrameStream(wire), key2, key1);
        Assert.Equal("hello"u8.ToArray(), await receiver.ReceiveAsync(TestContext.Current.CancellationToken));
        Assert.Equal("again"u8.ToArray(), await receiver.ReceiveAsync(TestContext.Current.CancellationToken));

        var bytes = wire.ToArray();
        bytes[^1] ^= 0x01; // flip one bit in the last frame
        var tampered = new SecureChannel(new FrameStream(new MemoryStream(bytes)), key2, key1);
        await tampered.ReceiveAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() => tampered.ReceiveAsync(TestContext.Current.CancellationToken));
    }
}

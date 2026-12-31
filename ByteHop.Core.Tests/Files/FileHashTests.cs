using System;
using System.Linq;
using System.Security.Cryptography;
using ByteHop.Core.Files;
using Xunit;

namespace ByteHop.Core.Tests.Files;

/// <summary>Several pieces are under way at once, so they may arrive a little out of order.</summary>
public sealed class FileHashTests
{
    private static readonly byte[] Data = Enumerable.Range(0, 1000).Select(i => (byte)i).ToArray();

    [Fact]
    public void Pieces_a_little_out_of_order_give_the_value_of_the_whole_file()
    {
        using var hash = new FileHash();

        hash.Append(500, Data.AsSpan(500, 250));
        hash.Append(750, Data.AsSpan(750, 250));
        hash.Append(0, Data.AsSpan(0, 500));

        Assert.True(hash.InOrder);
        Assert.Equal(1000, hash.Position);
        Assert.Equal(SHA256.HashData(Data), hash.Finish());
    }

    [Fact]
    public void A_piece_from_before_the_position_leaves_the_order()
    {
        using var hash = new FileHash();

        hash.Append(0, Data.AsSpan(0, 500));
        hash.Append(250, Data.AsSpan(250, 250));

        Assert.False(hash.InOrder);
    }
}

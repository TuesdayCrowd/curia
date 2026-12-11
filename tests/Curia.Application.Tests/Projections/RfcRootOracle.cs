using System.Security.Cryptography;
using System.Text;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// Errata G120 (vacuity question 4): RFC 9162 section 2.1.1's tree head, written from the RFC over leaf hashes the probe computes itself (SHA-256 of 0x00 and the entry's canonical text, written out by hand for the
/// fixtures' simple payloads). It shares no code with <c>MerkleTree</c>, <c>MerkleSubtreeCache</c>, <c>LogLeaf</c> or <c>LogHeadAgreement</c>, so an agreement is two writings of the same rule and not one.
/// </summary>
internal static class RfcRootOracle
{
    internal static byte[] LeafHash(string entryText)
    {
        var text = Encoding.UTF8.GetBytes(entryText);
        var input = new byte[text.Length + 1];
        text.CopyTo(input, 1);
        return SHA256.HashData(input);
    }

    /// <summary>MTH(D[n]): the empty tree is the hash of nothing, one leaf is its hash, otherwise split at the largest power of two below n.</summary>
    internal static byte[] Root(IReadOnlyList<byte[]> leaves, int start, int end)
    {
        var n = end - start;
        if (n == 0) return SHA256.HashData([]);
        if (n == 1) return leaves[start];

        var k = 1;
        while (k * 2 < n) k *= 2;
        var left = Root(leaves, start, start + k);
        var right = Root(leaves, start + k, end);
        var input = new byte[1 + left.Length + right.Length];
        input[0] = 0x01;
        left.CopyTo(input, 1);
        right.CopyTo(input, 1 + left.Length);
        return SHA256.HashData(input);
    }

    internal static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}

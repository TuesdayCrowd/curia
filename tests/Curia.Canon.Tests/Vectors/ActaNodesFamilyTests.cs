using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Curia.Canon.Acta;
using Xunit;

namespace Curia.Canon.Tests.Vectors;

/// <summary>
/// R6.45 and R14.17 for <c>conformance/acta-nodes/</c> (errata G89): the family of the complete perfect subtrees of the Acta's tree, one directory per adversarial size (0 to 9, every 2^k - 1, 2^k and 2^k + 1 for k = 2 to 12, 3 * 2^k + 1,
/// and 25,001). The vectors were computed by an oracle written from the RFC's definitions (they share no code with <see cref="MerkleNodes"/> or <c>curia-testis</c>); this runner derives the set by <see cref="MerkleNodes.All"/>
/// (the auditor's recursion) and by <see cref="MerkleNodes.Append"/> (the writer's counter) and holds both to the vector.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ActaNodesFamilyTests
{
    private static string Root => Path.Combine(VectorLoader.ConformanceRoot, "acta-nodes");

    private static IEnumerable<string> Directories() => Directory.EnumerateDirectories(Root).OrderBy(d => d, StringComparer.Ordinal);

    [Fact]
    public void R6_45_ThisRunnerLoadsEveryActaNodesCaseTheIndexDeclares()
    {
        using var index = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(VectorLoader.ConformanceRoot, "index.json")));
        var declared = index.RootElement.GetProperty("directories").EnumerateArray().Single(e => e.GetProperty("name").GetString() == "acta-nodes").GetProperty("count").GetInt32();
        Assert.Equal(declared, Directories().Count());

        var expectedSizes = new SortedSet<int>(Enumerable.Range(0, 10)) { 25_001 };
        for (var k = 2; k <= 12; k++) { expectedSizes.Add((1 << k) - 1); expectedSizes.Add(1 << k); expectedSizes.Add((1 << k) + 1); expectedSizes.Add((3 << k) + 1); }
        Assert.Equal(expectedSizes.Select(n => "size-" + n), Directories().Select(Path.GetFileName).OrderBy(x => int.Parse(x![5..], System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void R14_17_EverySizesCompleteSubtreeSetIsTheVectorsUnderBothDerivations()
    {
        var checkedNodes = 0L;
        foreach (var dir in Directories())
        {
            var profile = VectorLoader.ReadProfile(Path.Combine(dir, "meta.json"));
            Assert.Equal(VectorProfile.ActaNodes, profile);

            using var input = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "input.json")));
            using var expected = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "expected.json")));
            var e = expected.RootElement;
            ImmutableArray<ImmutableArray<byte>> leaves = [.. input.RootElement.GetProperty("leaves").EnumerateArray().Select(l => MerkleTree.LeafHash(Convert.FromHexString(l.GetString()!)))];
            var n = e.GetProperty("size").GetInt32();
            Assert.Equal(n, leaves.Length);
            Assert.Equal("size-" + n, Path.GetFileName(dir));

            // The auditor's derivation, and the writer's, one leaf at a time and in batches of five.
            var byRecursion = MerkleNodes.All(leaves);
            Assert.Equal(e.GetProperty("count").GetInt64(), byRecursion.Length);
            Assert.Equal(MerkleNodes.Count(n), byRecursion.Length);
            Assert.Equal(e.GetProperty("root").GetString(), Convert.ToHexStringLower(n == 0 ? [.. MerkleTree.EmptyRoot()] : [.. MerkleTree.Root(leaves)]));

            var held = new Dictionary<(int, long), ImmutableArray<byte>>();
            long size = 0;
            while (size < n)
            {
                var take = (int)Math.Min(5, n - size);
                var peaks = MerkleNodes.PeakKeys(size).Select(k => held[k]).ToArray();
                var chunk = leaves.Skip((int)size).Take(take).ToArray();
                for (var j = 0; j < take; j++) held[(0, size + j)] = chunk[j];
                foreach (var node in MerkleNodes.Append(size, peaks, chunk)) held[(node.Level, node.Index)] = node.Hash;
                size += take;
            }

            Assert.Equal(byRecursion.Length, held.Count);
            foreach (var node in byRecursion) Assert.True(held[(node.Level, node.Index)].AsSpan().SequenceEqual(node.Hash.AsSpan()), $"{Path.GetFileName(dir)}: the writer's node ({node.Level}, {node.Index}) is not the auditor's");

            if (e.TryGetProperty("nodes", out var listed))
            {
                var vectorNodes = listed.EnumerateArray().Select(x => (Level: x.GetProperty("level").GetInt32(), Index: x.GetProperty("idx").GetInt64(), Hash: x.GetProperty("hash").GetString()!)).ToArray();
                Assert.Equal(byRecursion.Select(x => (x.Level, x.Index, Convert.ToHexStringLower([.. x.Hash]))), vectorNodes);
            }
            else
            {
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (var node in byRecursion)
                {
                    digest.AppendData([(byte)node.Level]);
                    var idx = new byte[8];
                    System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(idx, node.Index);
                    digest.AppendData(idx);
                    digest.AppendData(node.Hash.AsSpan());
                }

                Assert.Equal(e.GetProperty("set_digest").GetString(), Convert.ToHexStringLower(digest.GetHashAndReset()));
                var peaks = e.GetProperty("peaks").EnumerateArray().Select(x => (Level: x.GetProperty("level").GetInt32(), Index: x.GetProperty("idx").GetInt64(), Hash: x.GetProperty("hash").GetString()!)).ToArray();
                Assert.Equal(MerkleNodes.PeakKeys(n).Select(k => (k.Level, k.Index, Convert.ToHexStringLower([.. byRecursion.First(x => x.Level == k.Level && x.Index == k.Index).Hash]))), peaks);
            }

            checkedNodes += byRecursion.Length;
        }

        Assert.True(checkedNodes > 100_000, "the family held " + checkedNodes + " nodes");
    }
}

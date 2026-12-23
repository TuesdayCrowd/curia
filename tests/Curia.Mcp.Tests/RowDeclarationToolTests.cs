using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using ModelContextProtocol.Protocol;
using Xunit;

namespace Curia.Mcp.Tests;

#pragma warning disable CA2000 // the handler and client are disposed by the run that builds them

/// <summary>
/// Errata G160 (R6.86, R11.179), V9: <c>curia_verify</c> says what <c>curia verify</c> says of a declaration index the key row names. The Forum is the files under <c>RowDeclarationScene/</c>, written once from
/// <c>Curia.Client.Tests</c>' scene of the same shape: the rotation k1 to k2 at 2, the declaration of k2 at 4 (left out of the list), the post under k2 at 5, tree size 7. The sentences are read from the errata.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class RowDeclarationToolTests : IDisposable
{
    private readonly string _heads = Directory.CreateTempSubdirectory("curia-rowscene-mcp-").FullName;

    public void Dispose() => Directory.Delete(_heads, recursive: true);

    private static string SceneDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Curia.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "tests", "Curia.Mcp.Tests", "RowDeclarationScene");
    }

    private static string Text(string file)
    {
        using var reader = new StreamReader(file, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private sealed class SceneFiles(long row) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var file = path switch
            {
                "/v1/jwks" => "jwks.json",
                "/v1/log/head" => "head.json",
                "/v1/log/jwks" => "log-jwks.json",
                _ when path.StartsWith("/v1/posts/", StringComparison.Ordinal) => "post.json",
                _ when path.StartsWith("/v1/log/entries/", StringComparison.Ordinal) => Path.Combine("entries", path["/v1/log/entries/".Length..] + ".json"),
                _ when path.StartsWith("/v1/log/proof/", StringComparison.Ordinal) => Path.Combine("proofs", path["/v1/log/proof/".Length..] + ".json"),
                _ => "none",
            };
            var full = Path.Combine(SceneDirectory(), file);
            if (!File.Exists(full)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

            var body = RowDeclarationToolTests.Text(full);
            if (file == "jwks.json") body = body.Replace("\"curia_compromised_log_index\":4", "\"curia_compromised_log_index\":" + row.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private async Task<string> VerifyAsync(long row)
    {
        var forum = new Uri("http://forum.test");
        using var handler = new SceneFiles(row);
        using var http = new HttpClient(handler, disposeHandler: false) { BaseAddress = forum };
        var tools = new ForumTools(new ForumClient(http, forum), MarkingMode.None, new HeadStore(_heads), null);
        using var post = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(SceneDirectory(), "post.json"), TestContext.Current.CancellationToken));
        var id = post.RootElement.GetProperty("post_id").GetString()!;
        // A first verification retains the head; the second is measured (R6.53).
        await tools.VerifyAsync(id, null, TestContext.Current.CancellationToken);
        var result = await tools.VerifyAsync(id, null, TestContext.Current.CancellationToken);
        return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text)).Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    [Fact]
    public async Task V9_CuriaVerifyAppliesATailDeclarationBeforeThePost()
    {
        var text = await VerifyAsync(4);

        Assert.Contains("declared compromised by the declaration at log index 4, before the post at 5", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task V9_CuriaVerifySaysARowPastTheHead()
    {
        var text = await VerifyAsync(99);

        Assert.Contains(PublishedLifecycleWords.Fill(PublishedLifecycleWords.RowPastHead, ("<i>", "99"), ("<N>", "7")), text, StringComparison.Ordinal);
    }
}

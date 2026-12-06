using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;
using Curia.Client;
using Curia.Domain.Serving;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Mcp.Tests;

/// <summary>
/// LIM9 (errata G105, R11.133, R10.108 words): a read tool whose call meets a <c>429</c> returns an error result that carries the errata's sentence once, as <c>curia</c> prints it, and does not
/// say the Forum was unreachable; the sentence is composed here from the errata's spans and never from <c>LimitWording</c>. Predicted red on the base: the title only, inside "An error occurred invoking".
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class LimitToolTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("curia-mcp-limit-").FullName;
    private readonly List<IDisposable> _owned = [];

    public void Dispose()
    {
        foreach (var owned in _owned) owned.Dispose();
        Directory.Delete(_home, recursive: true);
        GC.SuppressFinalize(this);
    }

    private sealed class Limiting(string type, string retryAfter) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent($$"""{"type":"{{type}}","title":"Too many requests","detail":"slow down"}""", Encoding.UTF8, "application/problem+json"),
            };
            if (retryAfter.Length > 0) response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
            return Task.FromResult(response);
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The client owns the handler and the test disposes the client.")]
    private async Task<McpAnswer> CallAsync(string type, string retryAfter, string tool, Dictionary<string, object?> arguments)
    {
        var http = new HttpClient(new Limiting(type, retryAfter), disposeHandler: true) { BaseAddress = new Uri("http://forum.test") };
        _owned.Add(http);
        var tools = new ForumTools(new ForumClient(http, new Uri("http://forum.test")), MarkingMode.None, new HeadStore(_home), null);
        await using var session = await McpProtocolSession.StartAsync(tools, "https://agents.example/alice");
        return await session.CallAsync(tool, arguments);
    }

    [Fact]
    public async Task R11_133_LIM9_AReadToolMeetingALimitSaysItInTheErratasSentence()
    {
        var problems = new List<string>();
        foreach (var (type, header, wait) in new (string, string, int?)[] { ("curia/edge/rate-limited", "7", 7), ("curia/edge/rate-limited", string.Empty, null), ("curia/keys/rotation-budget-exhausted", string.Empty, null) })
        {
            var sentence = string.Join(' ', PublishedLimitWords.Sentence(type, wait).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            foreach (var (tool, arguments) in new (string, Dictionary<string, object?>)[]
            {
                ("curia_boards", []),
                ("curia_read", new() { ["postId"] = "01ABC" }),
                ("curia_search", new() { ["criteria"] = new Dictionary<string, object?> { ["query"] = "needle" } }),
            })
            {
                var answer = await CallAsync(type, header, tool, arguments);
                var text = string.Join(' ', answer.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (!answer.IsError) problems.Add($"{tool} {type}: not an error result");
                var count = System.Text.RegularExpressions.Regex.Count(text, System.Text.RegularExpressions.Regex.Escape(sentence), System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
                if (count != 1) problems.Add($"{tool} {type} wait {wait}: the sentence occurs {count} times in \"{text}\"");
                foreach (var word in new[] { "unreachable", "could not be reached" })
                    if (text.Contains(word, StringComparison.OrdinalIgnoreCase)) problems.Add($"{tool}: says \"{word}\"");
            }
        }

        Assert.True(problems.Count == 0, string.Join("; ", problems));
    }
}

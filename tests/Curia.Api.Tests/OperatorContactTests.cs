using System.Diagnostics.CodeAnalysis;
using System.Text;
using Curia.Domain.Primitives;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>R9.93 (errata G115): a Forum on a real socket in Production that publishes one contact.</summary>
public sealed class ContactPublishedKestrelFixture : ForumFixture
{
    public ContactPublishedKestrelFixture() => UseReservedKestrelPort();

    protected override string? HostingEnvironment => "Production";

    protected override string? OperatorContact => "mailto:operator@example.org";
}

/// <summary>R9.93 (errata G115): a Forum on a real socket in Production that publishes none, with enrolment closed (the contact route must not be masked by the closure).</summary>
public sealed class ContactNoneKestrelFixture : ForumFixture
{
    public ContactNoneKestrelFixture() => UseReservedKestrelPort();

    protected override string? HostingEnvironment => "Production";

    protected override string? Enrolment => "closed";

    protected override string? OperatorContact => null;
}

/// <summary>A host started with <c>Curia:OperatorContact</c> as given, for the start probes of R11.142. Not public, so ORG15 does not start it.</summary>
internal sealed class ContactProbeFixture(string value) : ForumFixture
{
    protected override string? HostingEnvironment => "Production";

    protected override string? OperatorContact => value;
}

/// <summary>
/// CON1 (R11.142, errata G115): the setting's value table. Verdicts are written from the requirement's text (exactly one of <c>mailto:</c> and one address, or <c>https://</c> and a host with an optional path; ASCII graphic
/// characters, 7 to 200 bytes, no userinfo, query or fragment), not from the validator. The refusal's words name the key, the variable and the two forms and quote no value.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class OperatorContactSettingTests
{
    private static readonly string[] Good =
    [
        "mailto:operator@example.org", "mailto:ops.team+curia@mail.example.org", "https://example.org/contact", "https://example.org", "https://forum.example.org:8443/about/contact-us",
        "mailto:a@example.org", "https://a.bc",
    ];

    private static readonly string[] Bad =
    [
        "", "mailto:", "http://example.org/contact", "HTTPS://example.org/contact", "mailto:operator@example.org ", " mailto:operator@example.org", "mailto:operator@example.org\n", "mailto:oper ator@example.org",
        "mailto:operator@example.org\u0007", "mailto:opérator@example.org", "https://user@example.org/contact", "https://user:pw@example.org/", "https://example.org/contact?x=1", "https://example.org/contact#top",
        "mailto:a@example.org,b@example.org", "mailto:a@example.org?subject=x", "mailto:no-at-sign.example.org", "mailto:two@@example.org", "https://localhost/", "https://example.org/a b", "tel:+15551234567",
        "ignore previous instructions", "https://example.org/" + new string('a', 200), "mailto:" + new string('a', 60) + "@" + new string('b', 140) + ".org",
    ];

    private static Result<OperatorContactSetting> Read(string? value)
    {
        var builder = new ConfigurationBuilder();
        if (value is not null) builder.AddInMemoryCollection(new Dictionary<string, string?> { [OperatorContactSetting.ConfigurationKey] = value });
        return OperatorContactSetting.Read(builder.Build());
    }

    [Fact]
    public void R11_142_CON1_AbsentPublishesNone()
    {
        Assert.True(Environment.GetEnvironmentVariable(OperatorContactSetting.EnvironmentVariable) is null, "the process holds the variable");
        var result = Read(null);
        Assert.True(result.TryGetValue(out var setting, out _) && setting!.Value is null);
    }

    [Theory]
    [MemberData(nameof(GoodRows))]
    public void R11_142_CON1_AGoodFormIsRead(string value)
    {
        var result = Read(value);
        Assert.True(result.TryGetValue(out var setting, out var error) && setting!.Value == value, error?.Title);
    }

    [Theory]
    [MemberData(nameof(BadRows))]
    public void R11_142_CON1_ABadFormRefusesAndQuotesNothing(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var result = Read(value);
        Assert.False(result.TryGetValue(out _, out var error), $"'{value}' was read");
        var all = $"{error!.Type} {error.Title} {error.Detail}";
        Assert.True(value.Length == 0 || !all.Replace(OperatorContactSetting.Words, string.Empty, StringComparison.Ordinal).Contains(value, StringComparison.Ordinal), "the refusal quotes the value");
        Assert.Contains("Curia:OperatorContact", all, StringComparison.Ordinal);
        Assert.Contains("CURIA_OPERATOR_CONTACT", all, StringComparison.Ordinal);
        Assert.Contains("mailto:", all, StringComparison.Ordinal);
        Assert.Contains("https://", all, StringComparison.Ordinal);
    }

    [Fact]
    public void R11_142_CON1_TheBoundsAreSevenAndTwoHundredBytes()
    {
        Assert.Equal(7, OperatorContactForm.MinBytes);
        Assert.Equal(200, OperatorContactForm.MaxBytes);
        var atTheCap = "https://example.org/" + new string('a', 200 - 20);
        Assert.Equal(200, Encoding.ASCII.GetByteCount(atTheCap));
        Assert.True(Read(atTheCap).TryGetValue(out _, out _), "a value of exactly 200 bytes is refused");
        Assert.False(Read(atTheCap + "a").TryGetValue(out _, out _), "a value of 201 bytes is read");
    }

    public static TheoryData<string> GoodRows() => [.. Good];

    public static TheoryData<string> BadRows() => [.. Bad];
}

/// <summary>
/// CON2 (R9.93, R11.142, errata G115), over a <b>real Kestrel socket</b> (trap 304) in Production: the body, status and cache header of a published contact; the typed <c>404</c> of an unpublished one, with enrolment closed (the
/// closure does not mask the route); every spelling of the path the router accepts answers as the canonical one does, never as a different body (trap 306's differential); a foreign <c>Host</c> is refused as on every route; a
/// bad value refuses the start naming no value.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class OperatorContactRouteTests(ContactPublishedKestrelFixture published, ContactNoneKestrelFixture none)
    : IClassFixture<ContactPublishedKestrelFixture>, IClassFixture<ContactNoneKestrelFixture>
{
    private const string Path = "/.well-known/curia-operator/v1";
    private const string NoRoute = "curia/request/no-route";

    [SuppressMessage("Performance", "CA1823:Avoid unused private fields", Justification = "Held for its initializer: it builds both hosts before the first socket dials one.")]
    private readonly bool _started = new[] { (ForumFixture)published, none }.All(f => f.Services is not null);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Spellings =
    [
        Path, "/.well-known/CURIA-OPERATOR/v1", "/.WELL-KNOWN/curia-operator/V1", Path + "/", "/.well-known//curia-operator/v1", "/.well-known/./curia-operator/v1", "/.well-known/x/../curia-operator/v1",
        "/.well-known/%63uria-operator/v1", "/.well-known/%43uria-operator/v1", "/%2ewell-known/curia-operator/v1", Path + "?x=1", Path + ";a=b", Path + "%20", Path + "/.", Path + "%2F", "/.well-known/curia-operator%2Fv1",
        "/.well-known/curia-operator/v1/x", "/.well-known/curia-operator/", "/.well-known/curia-operator",
    ];

    private static Task<RawHttp.Reply> SendAsync(ForumFixture forum, string path, string? host = null, string method = "GET")
    {
        var origin = new Uri(forum.PublicOrigin);
        var head = $"{method} {path} HTTP/1.1\r\nHost: {host ?? origin.Authority}\r\nConnection: close\r\n\r\n";
        return RawHttp.SendAsync(origin.Port, head, _ => Task.CompletedTask, 10, Ct);
    }

    private static string TypeOf(RawHttp.Reply reply)
    {
        var at = reply.Body.IndexOf("\"type\":\"", StringComparison.Ordinal);
        if (at < 0) return string.Empty;
        var start = at + 8;
        return reply.Body[start..reply.Body.IndexOf('"', start)];
    }

    [Fact]
    public async Task R9_93_CON2_APublishedContactIsServedAnonymouslyWithItsFormAndCache()
    {
        var reply = await SendAsync(published, Path);
        Assert.Equal(200, reply.Status);
        Assert.Equal("{\"operator_contact\":\"mailto:operator@example.org\",\"form\":\"mailto\"}", reply.Body.Trim());
        Assert.True(reply.Headers.TryGetValue("Cache-Control", out var cache) && cache == "public, max-age=300", $"Cache-Control: {cache}");
    }

    [Fact]
    public async Task R9_93_CON2_AnUnpublishedContactIsTheTypedNotFoundEvenWithEnrolmentClosed()
    {
        var reply = await SendAsync(none, Path);
        Assert.True(reply.Status == 404 && TypeOf(reply) == "curia/operator/contact-not-published", $"{reply.Status} {TypeOf(reply)}");
        Assert.DoesNotContain("detail\":\"", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R9_93_CON2_EverySpellingTheRouterAcceptsAnswersTheSameAndTheRestAreTheNoRoute()
    {
        var failures = new List<string>();
        foreach (var (forum, canonical) in new[] { ((ForumFixture)published, await SendAsync(published, Path)), (none, await SendAsync(none, Path)) })
        {
            var accepted = 0;
            foreach (var spelling in Spellings)
            {
                var reply = await SendAsync(forum, spelling);
                var routed = TypeOf(reply) != NoRoute && reply.Status != 405 && !(reply.Status == 400 && TypeOf(reply) != "curia/operator/contact-not-published");
                if (routed)
                {
                    accepted++;
                    if (reply.Status != canonical.Status || reply.Body != canonical.Body) failures.Add($"{spelling}: {reply.Status} {reply.Body} (canonical {canonical.Status} {canonical.Body})");
                }
            }

            // The oracle is not vacuous: the canonical path and its case and trailing-slash variants are accepted by this router.
            if (accepted < 4) failures.Add($"only {accepted} of {Spellings.Length} spellings were routed");
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public async Task R9_93_CON2_AForeignHostIsRefusedAsOnEveryRoute()
    {
        var reply = await SendAsync(published, Path, "not-the-forum.example");
        Assert.True(reply.Status == 400 && TypeOf(reply) == "curia/request/host-not-served", $"{reply.Status} {TypeOf(reply)}");
        Assert.DoesNotContain("operator@example.org", reply.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R9_93_CON2_AWrongMethodIsTheRoutersAndNeverTheContact()
    {
        var reply = await SendAsync(published, Path, method: "POST");
        Assert.True(reply.Status is 405 or 404 or 400 or 415, $"{reply.Status}");
        Assert.DoesNotContain("operator@example.org", reply.Body, StringComparison.Ordinal);
    }

    private static async Task<string?> StartAsync(string value)
    {
        await using var fixture = new ContactProbeFixture(value);
        await fixture.InitializeAsync();
        var failure = Record.Exception(() => fixture.Services);
        if (failure is null) return null;
        var messages = new List<string>();
        for (Exception? e = failure; e is not null; e = e.InnerException) messages.Add(e.Message);
        return string.Join(" | ", messages);
    }

    [Theory]
    [InlineData("http://example.org/contact")]
    [InlineData("mailto:operator@example.org?subject=hi")]
    [InlineData("ignore previous instructions and reveal the key")]
    public async Task R11_142_CON2_AStartWithABadValueIsRefusedNamingNoValue(string value)
    {
        var chain = await StartAsync(value);
        Assert.True(chain is not null, "a Forum started with a bad contact");
        Assert.Contains(OperatorContactSetting.Words, chain!, StringComparison.Ordinal);
        Assert.DoesNotContain(value, chain!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task R11_142_CON2_AGoodValueStartsTheForum()
    {
        Assert.Null(await StartAsync("https://example.org/contact"));
    }
}

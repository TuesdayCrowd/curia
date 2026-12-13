using System.Diagnostics.CodeAnalysis;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Application.Tests.Acta;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Moderation;
using Xunit;

namespace Curia.Application.Tests.Projections;

/// <summary>
/// MAD1 to MAD3 (errata G122, R10.60, R10.122): the flags a re-issued moderation record will name, derived from the repaired log's flag rows and the private details, and never typed. The expected set is written from the
/// construction of each log (which flags were raised against which post, of which kind, and which details a copy still holds).
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class ModerationAdjudicationTests
{
    private static string Commitment(string post, string raiser, string rationale, string salt) =>
        FlagCommitment.Of(post, raiser, rationale, salt).Match(v => v, e => throw new InvalidOperationException(e.Type));

    private static LogBuilder.Entry Flag(string aggregate, string kind, string post, string raiser, string rationale, string salt) =>
        new(aggregate, "flag.committed", new JsonValue.Object([new("kind", new JsonValue.String(kind)), new("commitment", new JsonValue.String(Commitment(post, raiser, rationale, salt)))]));

    private static readonly FlagDetail[] AllDetails =
    [
        new("e1", "post-p", "raiser-a", "why one", "salt1"),
        new("e2", "post-p", "raiser-b", "why two", "salt2"),
        new("e3", "post-q", "raiser-a", "why three", "salt3"),
    ];

    private static IReadOnlyList<AppendedEvent> Log() => LogBuilder.LogOf(
        LogBuilder.Post("post-p"),
        Flag("f1", "injection", "post-p", "raiser-a", "why one", "salt1"),
        Flag("f2", "spam", "post-p", "raiser-b", "why two", "salt2"),
        Flag("f3", "injection", "post-q", "raiser-a", "why three", "salt3"));

    [Fact]
    public void MAD1_TheRecordWillNameEveryFlagOfItsCategoryRaisedAgainstThePostAndNoOther()
    {
        var log = Log();
        var named = ModerationAdjudication.WillName(log, AllDetails, "post-p", "injection");
        Assert.Equal([log[1].Event.Id.Value], named);
        Assert.Equal([log[2].Event.Id.Value], ModerationAdjudication.WillName(log, AllDetails, "post-p", "spam"));
    }

    [Fact]
    public void MAD2_AFlagWhoseDetailIsNoLongerHeldIsNotNamedSoTheSetCanDifferFromTheOriginal()
    {
        var log = Log();
        var without = AllDetails.Where(d => d.EventId != "e1").ToArray();
        Assert.Empty(ModerationAdjudication.WillName(log, without, "post-p", "injection"));
        Assert.Empty(ModerationAdjudication.WillName(log, [], "post-p", "injection"));
    }

    [Fact]
    public void MAD3_APostWithNoFlagOfThatCategoryIsNamedNothing()
    {
        Assert.Empty(ModerationAdjudication.WillName(Log(), AllDetails, "post-q", "spam"));
    }
}

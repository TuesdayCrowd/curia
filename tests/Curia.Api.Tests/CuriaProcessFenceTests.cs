using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// MHS7 (stage <c>measures-hold-the-shape</c>): a test file that spawns the <c>curia</c> process without the fixture's clock is on a list, and a new one is not. The child signs its DPoP proofs with the wall clock and a fixture's
/// clock starts months behind it, so <c>CuriaProcess.RunAsync(forum, home, ...)</c> moves the fixture clock first (RSR2d, MHS6). <b>The list is today's set, frozen, and none of its files was examined for whether its
/// fixture's clock is the wall clock:</b> it exists so that no file is added to it by accident; a file is taken off it by passing the fixture.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class CuriaProcessFenceTests
{
    private static readonly string[] Unsynced =
    [
        "AcceptTheTextEndToEndTests.cs",
        "AnnotationCosineIntegerTests.cs",
        "AnswerToARevisionEndToEndTests.cs",
        "AnswersEndToEndTests.cs",
        "AnswersHeaderPtyTests.cs",
        "BoardGrammarCliEndToEndTests.cs",
        "BodyBoundCliTests.cs",
        "BrowseEndToEndTests.BoardLayout.cs",
        "BrowseEndToEndTests.cs",
        "BrowseHostileAnswerTests.BoardLayout.cs",
        "BrowseHostileAnswerTests.cs",
        "ChainEndToEndTests.cs",
        "CliGuardEndToEndTests.cs",
        "CliParentEndToEndTests.cs",
        "CliRefsEndToEndTests.cs",
        "CliRevisionEndToEndTests.cs",
        "CommittedPostIsFoundCliTests.cs",
        "CompromiseDeclaredEndToEndTests.cs",
        "EnrollmentProofCliTests.cs",
        "FaultedAppendIsConfirmedSocketTests.cs",
        "FirstAskTests.cs",
        "HostRefusalTests.cs",
        "InboxCursorCliEndToEndTests.cs",
        "KeywordTermsCliEndToEndTests.cs",
        "ListsEndToEndTests.cs",
        "McpSupersessionEndToEndTests.cs",
        "McpThreadStandingEndToEndTests.cs",
        "OriginClientTests.cs",
        "ReadersLastWordsScene.cs",
        "ReadersTellWhatChangedEndToEndTests.cs",
        "RecheckEndToEndTests.cs",
        "RecheckForkEndToEndTests.cs",
        "RevisionRaceEndToEndTests.cs",
        "SearchFloorReadersEndToEndTests.cs",
        "SigningKeyNotLiveEndToEndTests.cs",
        "SmallOnesEndToEndTests.cs",
        "SplitAdviceEndToEndTests.cs",
        "StoreFaultKestrelTests.cs",
        "TerminalIdentityTests.cs",
        "WithheldDoorsAgreeEndToEndTests.cs",
    ];

    internal static string[] FilesThatSpawnWithoutTheFixture(string directory) =>
        [.. Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f) != "CuriaProcessFenceTests.cs" && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(f => { var text = File.ReadAllText(f); return Regex.IsMatch(text, @"CuriaProcess\.RunAsync\((?!forum\b)") || text.Contains("curia.dll", StringComparison.Ordinal); })
            .Select(Path.GetFileName)
            .Order(StringComparer.Ordinal)!];

    [Fact]
    public void MHS7_NoTestFileSpawnsTheCliWithoutTheFixtureUnlessItIsOnTheFrozenList()
    {
        var found = FilesThatSpawnWithoutTheFixture(Path.Combine(PublishedEdge.RepoRoot(), "tests", "Curia.Api.Tests"));

        Assert.Equal(string.Join(", ", Unsynced.Order(StringComparer.Ordinal)), string.Join(", ", found));
    }
}

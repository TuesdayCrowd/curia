using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>NCP8 to NCP11 (errata G139, R11.107 (rev.)): <c>curia enrol</c> on a profile that records no completed enrolment, under another identifier, kid, signer or Forum, and the help sentence about it.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("console")]
public sealed class EnrolDifferentIdentifierTests : IDisposable
{
    private readonly NeverCompletedKit _kit = new();

    public void Dispose() => _kit.Dispose();

    private static string Hash(string directory) =>
        string.Join('\n', Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(f => Path.GetRelativePath(directory, f) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));

    private string Forum => _kit.Forum.Address.ToString().TrimEnd('/');

    private string Expected(string home, string page)
    {
        Assert.True(new ProfileStore(home).ReadProfile("b").TryGetValue(out var profile, out _));
        var hex = Regex.Match(page, "--agent 'b-([0-9a-f]{8})'", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
        var newName = PublishedEnrolmentWords.NextCommandNewName.Replace("<command>", $"curia enrol --agent 'b-{hex}' --agent-id '{NeverCompletedKit.AgentId}' --forum '{Forum}'", StringComparison.Ordinal);
        return PublishedEnrolmentWords.DifferentIdentifier
            .Replace("<command>", _kit.ExpectedCommand, StringComparison.Ordinal)
            .Replace("<next command>", newName, StringComparison.Ordinal)
            .Replace("<forum>", "\"" + Forum + "\"", StringComparison.Ordinal)
            .Replace("<directory>", "\"" + NeverCompletedKit.ProfileDirectory(home) + "\"", StringComparison.Ordinal)
            .Replace("<agent_id>", "\"" + NeverCompletedKit.AgentId + "\"", StringComparison.Ordinal)
            .Replace("<kid>", "\"" + profile!.Kid + "\"", StringComparison.Ordinal);
    }

    [Fact]
    public async Task NCP8_ADifferentIdentifierKidSignerOrForumIsRefusedWithNothingSentOrChanged()
    {
        var other = new[]
        {
            new[] { "--agent-id", "urn:curia:agent:other" },
            ["--kid", "other-kid"],
            ["--signer", "/bin/true"],
        };

        foreach (var refusal in NeverCompletedKit.Refusals)
        {
            var home = await _kit.LeftoverAsync(refusal);
            var before = Hash(home);
            var requests = _kit.Forum.Requests.Count;

            foreach (var differing in other)
            {
                // The request names the profile's own values except the one that differs.
                var args = new List<string> { "enrol", "--agent", "b" };
                if (differing[0] != "--agent-id") args.AddRange(["--agent-id", NeverCompletedKit.AgentId]);
                if (differing[0] != "--forum" && differing[0] != "--signer") args.AddRange(["--forum", Forum]);
                args.AddRange(differing);

                var (exit, _, stderr) = await NeverCompletedKit.RunAsync(home, [.. args]);

                Assert.True(exit == 2, $"{refusal.Name} {differing[0]}: exit {exit}: {stderr}");
                Assert.Equal("error: " + Expected(home, stderr), stderr.TrimEnd('\n'));
                Assert.DoesNotContain("already enrolled", stderr, StringComparison.Ordinal);
                Assert.DoesNotContain("keys are never overwritten", stderr, StringComparison.Ordinal);
                Assert.Equal(before, Hash(home));
                Assert.Equal(requests, _kit.Forum.Requests.Count);
            }

            // Errata G146 (cause A): a typed Forum that differs is no longer `Different identifier`; it is `Forum differs`, with the recorded and the typed origin and a command for each.
            var (forumExit, _, forumStderr) = await NeverCompletedKit.RunAsync(home, "enrol", "--agent", "b", "--agent-id", NeverCompletedKit.AgentId, "--forum", "http://127.0.0.1:9");
            var typedHex = Regex.Match(forumStderr, "--agent 'b-([0-9a-f]{8})'", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Groups[1].Value;
            var newNameAtTyped = PublishedEnrolmentWords.ForumDiffersNewName.Replace("<typed origin>", "\"http://127.0.0.1:9\"", StringComparison.Ordinal)
                .Replace("<command>", $"curia enrol --agent 'b-{typedHex}' --agent-id '{NeverCompletedKit.AgentId}' --forum 'http://127.0.0.1:9'", StringComparison.Ordinal);
            var expectedDiffers = PublishedEnrolmentWords.ForumDiffers.Replace("<recorded origin>", "\"" + Forum + "\"", StringComparison.Ordinal).Replace("<typed origin>", "\"http://127.0.0.1:9\"", StringComparison.Ordinal)
                .Replace("<command>", _kit.ExpectedCommand, StringComparison.Ordinal).Replace("<new name sentence>", newNameAtTyped, StringComparison.Ordinal);
            Assert.True(forumExit == 2, $"{refusal.Name} --forum: exit {forumExit}: {forumStderr}");
            Assert.Equal("error: " + expectedDiffers, forumStderr.TrimEnd('\n'));
            Assert.Equal(before, Hash(home));
            Assert.Equal(requests, _kit.Forum.Requests.Count);
        }
    }

    [Fact]
    public async Task NCP8_TheSameCommandWithoutTheDifferingFlagContinuesAndSendsTheEnrolment()
    {
        var home = await _kit.LeftoverAsync(NeverCompletedKit.Refusals[0]);
        _kit.Accept();
        var requests = _kit.Forum.Requests.Count;

        var (exit, stdout, _) = await NeverCompletedKit.RunAsync(home, "enrol", "--agent", "b", "--agent-id", NeverCompletedKit.AgentId, "--forum", Forum);

        Assert.Equal(0, exit);
        Assert.Contains("continuing an enrollment", stdout, StringComparison.Ordinal);
        Assert.Contains("GET /v1/enroll/nonce", _kit.Forum.Requests.Skip(requests));
        Assert.Contains("POST /v1/agents", _kit.Forum.Requests.Skip(requests));
        Assert.True(new ProfileStore(home).ReadProfile("b").TryGetValue(out var profile, out _));
        Assert.False(ProfileEnrolment.NeverCompleted(profile!));
    }

    /// <summary>The words of a command out of a page, split as a shell splits single-quoted words.</summary>
    private static List<string> Words(string command) =>
        [.. Regex.Matches(command, "'([^']*)'|(\\S+)", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)];

    private static async Task<(int Exit, string Stdout, string Stderr)> RunWithForumEnvAsync(string home, string? ambient, IEnumerable<string> args)
    {
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "curia.dll"));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment["CURIA_CLIENT_HOME"] = home;
        if (ambient is null) start.Environment.Remove("CURIA_FORUM"); else start.Environment["CURIA_FORUM"] = ambient;

        using var process = System.Diagnostics.Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await stdout, await stderr);
    }

    /// <summary>
    /// NCP15, run what is printed (ruling 2 of Gate B): the command out of the whoami page, split as a shell splits it, is run through the real CLI under an ambient Forum that is another Forum and under none; neither run
    /// is refused as a different identifier. The profile's Forum differs from the default and from the ambient, so a command that left <c>--forum</c> out is refused (exit 2) here.
    /// </summary>
    [Fact]
    public async Task NCP15_TheCommandTheWhoamiPagePrintsRunsUnderAnotherAmbientForumAndUnderNone()
    {
        var home = await _kit.LeftoverAsync(NeverCompletedKit.Refusals[4]);
        _kit.Accept();
        using var other = new ListenerForum();

        var (_, whoami, _) = await NeverCompletedKit.RunAsync(home, "whoami", "--agent", "b");
        var line = whoami.Split('\n').Single(l => l.StartsWith("enrolled  NOT COMPLETED", StringComparison.Ordinal));
        var start = line.IndexOf("run curia enrol", StringComparison.Ordinal) + 4;
        var printed = line[start..line.IndexOf(" to complete it", StringComparison.Ordinal)];
        var words = Words(printed);
        Assert.Equal("curia", words[0]);

        foreach (var ambient in new string?[] { other.Address.ToString().TrimEnd('/'), null })
        {
            var (exit, stdout, stderr) = await RunWithForumEnvAsync(home, ambient, words.Skip(1));
            Assert.True(exit != 2, $"ambient {ambient ?? "unset"}: exit {exit}: {stderr}");
            Assert.DoesNotContain("cannot be applied to it", stderr, StringComparison.Ordinal);
            Assert.Contains("continuing an enrollment", stdout, StringComparison.Ordinal);
            Assert.True(exit == 0, $"ambient {ambient ?? "unset"}: {stdout}{stderr}");
            Assert.True(new ProfileStore(home).ReadProfile("b").TryGetValue(out var profile, out _));
            if (ambient is not null)
            {
                Assert.False(ProfileEnrolment.NeverCompleted(profile!));

                // Back to the leftover for the second run: the profile is rewritten without its enrolment.
                var identity = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(NeverCompletedKit.ProfileDirectory(home), "identity.json"), TestContext.Current.CancellationToken))!.AsObject();
                identity.Remove("enrolled_at");
                await File.WriteAllTextAsync(Path.Combine(NeverCompletedKit.ProfileDirectory(home), "identity.json"), identity.ToJsonString(), TestContext.Current.CancellationToken);
            }
        }

        Assert.Empty(other.Requests);
    }

    [Fact]
    public async Task NCP9_AnEnrolledProfileKeepsTheBasesRefusal()
    {
        var home = _kit.EnrolledHome();

        var (exit, _, stderr) = await NeverCompletedKit.RunAsync(home, "enrol", "--agent", "b", "--agent-id", "urn:curia:agent:other", "--forum", Forum);

        Assert.Equal(2, exit);
        Assert.Equal("error: \"An agent by that name is already enrolled; keys are never overwritten\": \"b\"", stderr.TrimEnd('\n'));
    }

    [Fact]
    public async Task NCP9_AProfileWithAnActAndNoEnrolledAtKeepsTheBasesRefusal()
    {
        var home = _kit.NewHome();
        var store = new ProfileStore(home);
        Assert.True(store.Create("b", NeverCompletedKit.AgentId, "held-kid-1", _kit.Forum.Address).TryGetValue(out var agent, out _));
        using (agent) await File.WriteAllTextAsync(Path.Combine(store.DirectoryFor("b"), "identity.json"),
            $"{{\"agent_id\":\"{NeverCompletedKit.AgentId}\",\"alg\":\"ES256\",\"forum\":\"{_kit.Forum.Address}\",\"kid\":\"held-kid-1\",\"lifecycle_acts\":[{{\"kind\":\"retirement\",\"kid\":\"old-1\",\"log_index\":5,\"in_force\":true}}]}}", TestContext.Current.CancellationToken);

        var (exit, _, stderr) = await NeverCompletedKit.RunAsync(home, "enrol", "--agent", "b", "--agent-id", "urn:curia:agent:other", "--forum", Forum);

        Assert.Equal(2, exit);
        Assert.Equal("error: \"An agent by that name is already enrolled; keys are never overwritten\": \"b\"", stderr.TrimEnd('\n'));
    }

    [Fact]
    public async Task NCP10_TheRefusalThatSaysRemoveIsNotFollowedByAPageThatSaysDoNotEnrolAgain()
    {
        const string Clause = "this profile cannot be enrolled as it is";
        var refusal = NeverCompletedKit.Refusals[0];
        var home = await _kit.LeftoverAsync(refusal);
        _kit.Refuse(refusal);

        var (_, _, enrolStderr) = await NeverCompletedKit.RunAsync(home, "enrol", "--agent", "b", "--agent-id", NeverCompletedKit.AgentId, "--forum", Forum);
        var (_, _, budgetStderr) = await NeverCompletedKit.RunAsync(home, "budget", "--agent", "b");

        Assert.Contains("Otherwise remove ", enrolStderr, StringComparison.Ordinal);
        Assert.Contains(_kit.ExpectedCommand, budgetStderr, StringComparison.Ordinal);
        Assert.DoesNotContain("do not enrol again", budgetStderr, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Clause, enrolStderr, StringComparison.Ordinal);
        Assert.Contains(Clause, budgetStderr, StringComparison.Ordinal);
        Assert.Contains(Clause, PublishedEnrolWords.NotContinuable, StringComparison.Ordinal);
        Assert.Contains(Clause, PublishedEnrolmentWords.Footnote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NCP11_EnrolHelpEndsWithTheErratasHelpSpanAndNeverSaysRemoved()
    {
        var (exit, stdout, _) = await NeverCompletedKit.RunAsync(_kit.NewHome(), "enrol", "--help");

        var flat = Regex.Replace(stdout, "\\s+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5)).Trim();
        const string BasePrefix = "curia enrol (or enroll) --agent <name> [--agent-id <uri>] [--kid <id> | --signer <command>] [--forum <url>] Generates two ES256 key pairs, registers the first, and stores both under $CURIA_CLIENT_HOME (default ~/.curia) at mode 0600. --signer registers the key an external signer holds instead (R11.20). It fetches the Forum's nonce and sends a proof, signed once with that key, that you hold it (R4.46).";

        Assert.Equal(0, exit);
        Assert.Equal(BasePrefix + " " + PublishedEnrolmentWords.Help + " " + PublishedEnrolmentWords.HelpForum + " " + PublishedShapeWords.HelpShape, flat);
        Assert.DoesNotContain("is removed", flat, StringComparison.Ordinal);
    }
}

using System.Diagnostics.CodeAnalysis;
using Curia.Domain.Authorization;
using Curia.Domain.Credentials;
using Curia.Domain.Primitives;
using Curia.Tests.Shared;
using Xunit;

namespace Curia.Domain.Tests.Authorization;

/// <summary>R4.56 (errata G163): what the decision function answers a suspended principal.</summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class SuspendedPolicyTests
{
    private static Result<AuthorizationDecision> Decide(PrincipalTier tier, ResourceKind resource, ActionKind action, CredentialState state) =>
        AccessPolicy.Decide(new AuthorizationRequest(TierFixture.As(tier), state, resource, action, 0, 0, 0));

    /// <summary>SUS9: every modelled pair at every tier is denied with Table 6's reason, the owner-authenticated row included. The control: the same pairs are not all denied to an active principal.</summary>
    [Fact]
    public void R4_56_SUS9_ASuspendedPrincipalIsDeniedEveryResourceAndAction()
    {
        var pairs = ResourceActionModel.ModelledPairs.ToArray();
        Assert.NotEmpty(pairs);
        var wrong = new List<string>();
        var activeAllows = 0;
        foreach (var (resource, action) in pairs)
        foreach (var tier in Enum.GetValues<PrincipalTier>())
        {
            var answer = Decide(tier, resource, action, CredentialState.Suspended);
            if (!answer.TryGetValue(out var decision, out var error))
                wrong.Add($"{resource}/{action} {tier}: failed {error!.Type}");
            else if (decision!.Effect != DecisionEffect.Deny || decision.Reason != "table-6/suspended" || decision.Qualifier != GrantQualifier.None)
                wrong.Add($"{resource}/{action} {tier}: {decision.Effect} {decision.Reason}");

            if (Decide(tier, resource, action, CredentialState.Active).TryGetValue(out var active, out _) && active!.IsAllowed) activeAllows++;
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
        Assert.True(activeAllows > 0, "the control allows nothing, so a denial would prove nothing");
    }

    /// <summary>
    /// R4.55 against Table 6, read from the white paper: a suspended credential neither authenticates nor posts, and the three words of its "Entered by" cell are the three reasons a suspension gives, in
    /// order, by their first word.
    /// </summary>
    [Fact]
    public void R4_55_TheSuspendReasonsAreTable6sEnteredByCell()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "curia-agent-forum-WHITEPAPER.md"))) dir = dir.Parent;
        var row = File.ReadLines(Path.Combine(dir!.FullName, "curia-agent-forum-WHITEPAPER.md")).Single(l => l.StartsWith("| `suspended` |", StringComparison.Ordinal));
        var cells = row.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal("No", cells[2]);
        Assert.Equal("No", cells[3]);
        var enteredBy = cells[1].Split(", ").Select(phrase => phrase.Split(' ')[0]).ToArray();
        var reasons = SuspensionTerms.SuspendReasons.Select(reason => reason.Split('-')[0]).ToArray();
        Assert.True(enteredBy.SequenceEqual(reasons, StringComparer.OrdinalIgnoreCase), $"Table 6: {string.Join(", ", enteredBy)}  reasons: {string.Join(", ", reasons)}");
    }
}

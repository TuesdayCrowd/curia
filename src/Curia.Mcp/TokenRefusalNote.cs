using Curia.Client;
using ModelContextProtocol;

namespace Curia.Mcp;

/// <summary>
/// The one relay every tool that obtains a token calls for a refusal (errata G114, R11.141): after a refusal of a type R11.101 lists (<see cref="RefusedTokenPage.Triggers"/>) it reads the identity's key set once, an
/// anonymous public read that is never repeated, and appends <see cref="RefusedTokenPage"/>'s page after a blank line, the refusal's own title and type staying first. A refusal of any other type is returned as it
/// came and nothing is read. A key set that could not be read states no fact about the key. The result stays an error and the refusal's words are not changed.
/// </summary>
internal static class TokenRefusalNote
{
    /// <summary>The refusal <paramref name="refused"/> carries, followed by the key page where <paramref name="refusal"/> earns it.</summary>
    internal static async Task<McpException> AppendAsync(ForumWriter writer, Refusal refusal, McpException refused, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(refusal);
        ArgumentNullException.ThrowIfNull(refused);

        if (!RefusedTokenPage.Earns(refusal)) return refused;

        // Errata G139 (R10.132, R11.160): a host whose profile records no completed enrolment reads no key set; the page names no command and no path.
        if (writer.Session.NeverCompletedProfile() is { } never)
            return new McpException($"{refused.Message}\n\n{ProfileEnrolment.Footnote(ProfileSurface.Tool, never, null)}");

        var read = await writer.Session.ReadKeySetAsync(cancellationToken).ConfigureAwait(false);
        var page = read.TryGetValue(out var keys, out _)
            ? RefusedTokenPage.Of(keys!.Profile, keys.KeySet)
            : RefusedTokenPage.CouldNotRead();

        if (page is null) return refused;

        // Errata G115 (R10.115): after a page that states the key's standing, the one line on reaching the operator; not after the page that states nothing (the key set could not be read).
        if (read.TryGetValue(out _, out _))
            page = page.TrimEnd('\n') + "\n" + await writer.Session.OperatorContactLineAsync(cancellationToken).ConfigureAwait(false);

        return new McpException($"{refused.Message}\n\n{page.TrimEnd('\n')}");
    }
}

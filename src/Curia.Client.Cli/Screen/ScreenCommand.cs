using Curia.Client;

namespace Curia.Client.Cli;

/// <summary>
/// The screens' door to a printed command (R10.141): for an identifier of the shape the store issues (<see cref="Curia.Domain.Primitives.Boundary.PostId"/>) the command <see cref="Hints"/> writes, and for any other the
/// door's own sentence, in which nothing is a command. A screen never writes a served identifier into a command or into a sentence that says what to run.
/// </summary>
internal static class ScreenCommand
{
    /// <summary>The command that reads a post in the line form, or the door's sentence.</summary>
    internal static OwnText Read(string postId) =>
        IsStoreId(postId) ? Hints.Read(postId) : new OwnText(UnshownWords.StubIdNotAStoreId);

    /// <summary>The command that verifies a post, or the door's sentence.</summary>
    internal static OwnText Verify(string postId) =>
        IsStoreId(postId) ? Hints.Verify(postId) : new OwnText(UnshownWords.StubIdNotAStoreId);

    /// <summary>Whether <paramref name="postId"/> is an identifier of the shape the store issues, the one test every screen's command and identifier goes through.</summary>
    internal static bool IsStoreId(string postId) => Curia.Domain.Primitives.Boundary.PostId.Parse(postId).IsOk;
}

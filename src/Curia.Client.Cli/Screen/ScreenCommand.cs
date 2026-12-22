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

    /// <summary>The identifier as a label: bare for an identifier of the shape the store issues (nothing in 26 characters of a closed alphabet can be anything but an identifier), and the shape sentence of <see cref="ServedValue.PostId"/> for any other, so a label never carries a served identifier of another shape.</summary>
    internal static string Id(string postId) => IsStoreId(postId) ? postId : ServedValue.PostId(postId).Text;

    /// <summary>Whether <paramref name="postId"/> is an identifier of the shape the store issues, the one test every screen's command and identifier goes through.</summary>
    internal static bool IsStoreId(string postId) => Curia.Domain.Primitives.Boundary.PostId.Parse(postId).IsOk;
}

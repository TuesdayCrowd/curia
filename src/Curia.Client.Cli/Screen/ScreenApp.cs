using Curia.Client;

namespace Curia.Client.Cli;

/// <summary>
/// What a key asks of the screen: to quit, to say suspending is not supported, or to run an action that may load from the
/// Forum (<see cref="Run"/>, with <see cref="ShowsLoading"/> when the status row should say a load is in flight first).
/// </summary>
internal readonly record struct KeyMeaning(bool Quit, bool Suspend, Func<CancellationToken, Task<Refusal?>>? Run, bool ShowsLoading);

/// <summary>
/// A screen the session can run (R10.73): the session owns the terminal, the keys, the signals and the loop; the app owns what
/// is drawn, what a key means and the ledger of outcomes it has displayed (R10.74). <see cref="BrowseSession"/> runs
/// today's screen and the board layout through this one seam, so neither has a terminal path of its own.
/// </summary>
internal interface IScreenApp
{
    OutcomeLedger Ledger { get; }

    /// <summary>The frame for a terminal of <paramref name="size"/>, as bytes only the screen's writers make.</summary>
    ScreenBytes Render(ScreenSize size);

    /// <summary>Puts a sentence of this client's on the status row until the next key.</summary>
    void Say(OwnText note);

    KeyMeaning Interpret(ConsoleKeyInfo key, ScreenSize size);
}

/// <summary>Where the board layout's boards and posts come from: today's source, and the list of boards.</summary>
internal interface IBoardSource : IBrowseSource
{
    Task<BoardsResult> LoadBoardsAsync(CancellationToken ct);
}

/// <summary>What loading the boards answered: the rows, or the Forum's refusal.</summary>
internal sealed record BoardsResult
{
    private BoardsResult()
    {
    }

    internal System.Collections.Immutable.ImmutableArray<BoardListRow> Rows { get; private init; } = [];

    internal Refusal? Refusal { get; private init; }

    internal static BoardsResult Loaded(System.Collections.Immutable.ImmutableArray<BoardListRow> rows) => new() { Rows = rows };

    internal static BoardsResult Refused(Refusal refusal) => new() { Refusal = refusal };
}

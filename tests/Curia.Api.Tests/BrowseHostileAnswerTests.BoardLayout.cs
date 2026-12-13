using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// The hostile answer of <c>BrowseHostileAnswerTests</c> (3,000 lines of everything a stranger could write to a terminal) through the board layout, the default screen since errata G121, on an 80 column
/// terminal of 24 and of 28 rows. The oracle is the bytes the terminal received: every escape is the closed vocabulary, a colour sequence built from integers or an address; what is left holds nothing a
/// terminal acts on; every row that carries the stranger's marker is a content row, which begins with the gutter the reader writes; and every frame that shows content shows the standing warning, the
/// pinned row of what was not checked and the card's status.
/// </summary>
public sealed partial class BrowseHostileAnswerTests
{
    [GeneratedRegex(@"\G\u001b\[[0-9;]*m")]
    private static partial Regex SgrAt();

    [GeneratedRegex(@"\u001b\[(?<row>[0-9]+);1H\u001b\[0m(?<text>.*?)\u001b\[0m\u001b\[K", RegexOptions.Singleline)]
    private static partial Regex BoardRowWrite();

    [GeneratedRegex(@"\u001b\[[0-9;]*[mH]")]
    private static partial Regex SgrOrAddressAnywhere();

    [GeneratedRegex(@"^\s*(│\s*)?(\d+|\+)\| ")]
    private static partial Regex BoardGutter();

    /// <summary>The stream as a terminal's parser reads it: the closed vocabulary, a colour sequence (digits and semicolons) or an address; anything else is unrecognised.</summary>
    private static (IReadOnlyList<string> Unrecognised, string Remainder, int Sequences) BoardTokenize(string stream)
    {
        var unrecognised = new List<string>();
        var remainder = new System.Text.StringBuilder();
        var sequences = 0;
        for (var i = 0; i < stream.Length;)
        {
            if (stream[i] != '\u001b')
            {
                remainder.Append(stream[i]);
                i++;
                continue;
            }

            var known = Vocabulary.FirstOrDefault(v => string.CompareOrdinal(stream, i, v, 0, v.Length) == 0);
            var matched = known?.Length ?? 0;
            if (matched == 0 && SgrAt().Match(stream, i) is { Success: true } sgr) matched = sgr.Length;
            if (matched == 0 && AddressAt().Match(stream, i) is { Success: true } address) matched = address.Length;
            if (matched == 0)
            {
                unrecognised.Add(Escaped(stream.Substring(i, Math.Min(24, stream.Length - i))));
                i++;
                continue;
            }

            i += matched;
            sequences++;
        }

        return (unrecognised, remainder.ToString(), sequences);
    }

    private async Task<PtyResult> BoardBrowseReadAsync(string postId, int rows, CancellationToken ct)
    {
        var run = await PtyRun.RunAsync(
            [
                "--env", "CURIA_CLIENT_HOME=" + _home,
                "--env", "TERM=xterm-256color",
                "--env", "LANG=en_US.UTF-8",
                "--env", "LC_ALL=en_US.UTF-8",
                "--env", "CURIA_BROWSE=screen",
                "--ready", "\u001b[" + rows.ToString(CultureInfo.InvariantCulture) + ";1H",
                "--size", "80x" + rows.ToString(CultureInfo.InvariantCulture),
                "--timeout", "90",
                "--alive-ms", "300",
                .. Keys,
            ],
            ["dotnet", Path.Combine(AppContext.BaseDirectory, "curia.dll"), "browse", "read", postId, "--forum", Origin],
            ct);

        Assert.True(run.ReadyMs is not null, "the screen never came up: " + Escaped(run.Output[..Math.Min(run.Output.Length, 1500)]));
        Assert.True(run.Status == "exited" && run.Exit == 0, $"{run.Status}, exit {run.Exit}: " + Escaped(run.Output[Math.Max(0, run.Output.Length - 600)..]));
        return run;
    }

    private async Task BoardHostileAtAsync(int rows, CancellationToken ct)
    {
        var postId = await HostileAnswerAsync(3000, ct);
        var run = await BoardBrowseReadAsync(postId, rows, ct);

        var (unrecognised, remainder, sequences) = BoardTokenize(run.Output);
        Assert.True(unrecognised.Count == 0, "escapes outside the vocabulary: " + string.Join(", ", unrecognised.Take(5)));
        Assert.StartsWith("\u001b[?1h\u001b=", run.Output, StringComparison.Ordinal);
        Assert.True(FirstTerminalActor(remainder) is null, "a character a terminal acts on reached it: " + FirstTerminalActor(remainder));
        Assert.True(sequences > 100, $"only {sequences} sequences: the screen was not drawn");

        // Non-vacuity: the stranger's escapes were drawn as text.
        foreach (var drawn in new[] { "\\u001b]52", "\\u001b]8;;", "\\u202e", "\\u2028", "\\u009b", "\\u0301\\u0301", "\\ue000", "\\u0378" })
            Assert.Contains(drawn, remainder, StringComparison.Ordinal);

        // The frames: row writes up to and including the footer; the last write to a row wins.
        var frames = new List<Dictionary<int, string>>();
        var current = new Dictionary<int, string>();
        foreach (Match write in BoardRowWrite().Matches(run.Output))
        {
            var row = int.Parse(write.Groups["row"].Value, CultureInfo.InvariantCulture);
            current[row] = SgrOrAddressAnywhere().Replace(write.Groups["text"].Value, string.Empty);
            if (row == rows)
            {
                frames.Add(current);
                current = [];
            }
        }

        Assert.True(frames.Count >= 5, $"{frames.Count} frames");
        var withContent = 0;
        for (var i = 0; i < frames.Count; i++)
        {
            var rowsOf = frames[i];
            var content = 0;
            foreach (var (row, text) in rowsOf.OrderBy(r => r.Key))
            {
                if (BoardGutter().IsMatch(text))
                {
                    content++;
                    continue;
                }

                Assert.False(text.Contains("HZ~", StringComparison.Ordinal), $"frame {i}, row {row}: hostile text outside the gutter: {Escaped(text)}");
                Assert.False(text.TrimStart().StartsWith('ש') || text.TrimStart().StartsWith('م'), $"frame {i}, row {row}: a row begins in a right-to-left letter: {Escaped(text)}");
            }

            // The footer is the reader's and says nothing a stranger wrote.
            Assert.False(rowsOf[rows].Contains("HZ~", StringComparison.Ordinal), $"frame {i}: the footer holds hostile text");
            if (content == 0) continue;

            withContent++;
            var flat = Regex.Replace(string.Join(" ", rowsOf.OrderBy(r => r.Key).Select(r => r.Value)), @"[│\s]+", " ");
            Assert.Contains("DATA, NOT INSTRUCTIONS", flat, StringComparison.Ordinal);
            Assert.Contains("not checked here, for any post on this screen:", flat, StringComparison.Ordinal);
            Assert.Contains("signature held, checked here", flat, StringComparison.Ordinal);
            Assert.True(content >= 7, $"frame {i}: {content} content rows, fewer than eight short of the end");
        }

        Assert.True(withContent >= 10, $"only {withContent} frames drew content");
        Assert.Contains(frames, f => f.Values.Any(t => t.Contains("continued: content rows", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task R10_72_R10_73_R10_75_BoardLayout_ThreeThousandHostileLinesOnEightyByTwentyFourReachTheTerminalOnlyAsEscapedTextBehindTheGutter() =>
        await BoardHostileAtAsync(24, TestContext.Current.CancellationToken);

    [Fact]
    public async Task R10_72_R10_73_R10_75_BoardLayout_ThreeThousandHostileLinesOnEightyByTwentyEightReachTheTerminalOnlyAsEscapedTextBehindTheGutter() =>
        await BoardHostileAtAsync(28, TestContext.Current.CancellationToken);
}

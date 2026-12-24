using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>Item 503: the fixture's clock beside a child process, which signs by the machine's clock and may differ from the Forum's by 30 seconds.</summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the item they enforce.")]
public sealed class ForumClockTests
{
    private static readonly DateTimeOffset Start = new(2026, 8, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ITEM503_AClockSetToTheWallClockRunsWithIt()
    {
        var clock = new ManualTimeProvider(Start);
        clock.FollowWallClock();
        var first = clock.GetUtcNow();
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);

        Assert.InRange(clock.GetUtcNow() - first, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30));
        Assert.InRange((clock.GetUtcNow() - DateTimeOffset.UtcNow).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void ITEM503_AForwardStepKeepsARunningClockRunningThatFarAhead()
    {
        var clock = new ManualTimeProvider(Start);
        clock.FollowWallClock();
        clock.Advance(TimeSpan.FromHours(25));

        Assert.InRange(clock.GetUtcNow() - DateTimeOffset.UtcNow, TimeSpan.FromHours(25) - TimeSpan.FromSeconds(5), TimeSpan.FromHours(25) + TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ITEM503_AStepBackLeavesTheClockStanding()
    {
        var clock = new ManualTimeProvider(Start);
        clock.FollowWallClock();
        clock.Advance(DateTimeOffset.UtcNow - clock.GetUtcNow() - TimeSpan.FromHours(49));
        var held = clock.GetUtcNow();
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);

        Assert.Equal(held, clock.GetUtcNow());
    }

    [Fact]
    public async Task ITEM503_AClockNeverSetStands()
    {
        var clock = new ManualTimeProvider(Start);
        await Task.Delay(TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(Start.AddHours(1), clock.GetUtcNow());
    }
}

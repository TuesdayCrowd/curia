using System.Diagnostics.CodeAnalysis;
using Curia.Client.Cli;
using Xunit;

namespace Curia.Client.Tests;

/// <summary>
/// R10.73, register item 292: a session whose terminal hangs up exits 129 whichever the process meets first, SIGHUP's handler or
/// the EIO a redraw to the closed terminal fails with. Under load the write failed first and the exit was 2 (a fault of the screen's)
/// about every time; these probes fix what the mapping answers for each pairing of the two, with no terminal and no timing.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
public sealed class BrowseHangUpExitTests
{
    private const int Eio = 5;

    [Fact]
    public void R10_73_HUP1_AFailedWriteWithTheSignalReadIsTheHangUp() =>
        Assert.True(BrowseSession.IsHangUp(new IOException("the write failed"), signalled: true));

    [Fact]
    public void R10_73_HUP2_AWriteThatFailedWithEioBeforeTheSignalWasReadIsTheHangUp() =>
        Assert.True(BrowseSession.IsHangUp(new IOException("Input/output error", Eio), signalled: false));

    [Fact]
    public void R10_73_HUP3_AWriteThatFailedForAnotherReasonWithNoSignalIsAFaultOfTheScreens() =>
        Assert.False(BrowseSession.IsHangUp(new IOException("disk full", 28), signalled: false));

    [Fact]
    [SuppressMessage("Usage", "CA2201:Do not raise reserved exception types", Justification = "A fault that is not an IOException and carries EIO's number: the type is the point.")]
    public void R10_73_HUP4_AFaultThatIsNotAFailedWriteIsNotTheHangUpWhateverWasSignalled()
    {
        Assert.False(BrowseSession.IsHangUp(new System.Runtime.InteropServices.ExternalException("a defect", Eio), signalled: true));
        Assert.False(BrowseSession.IsHangUp(new System.Runtime.InteropServices.ExternalException("a defect", Eio), signalled: false));
    }

    [Fact]
    public void R10_73_HUP5_TheHangUpExitIs129() => Assert.Equal(129, BrowseSession.HangUpExit);
}

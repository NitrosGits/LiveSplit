using LiveSplit.Hotkeys;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class GlobalHotkeysTests
{
    [Fact]
    public void SplitStartsTheTimerAndIgnoresADoubleTap()
    {
        var session = RunSession.CreateEmpty();
        session.Run.AddSegment("Second");

        GlobalHotkeys.Apply(HotkeyAction.Split, session.HotkeyTimer, null);
        GlobalHotkeys.Apply(HotkeyAction.Split, session.HotkeyTimer, null);

        Assert.Equal(TimerPhase.Running, session.State.CurrentPhase);
        Assert.Equal(0, session.State.CurrentSplitIndex);
    }

    [Fact]
    public void ResetIsLeftToTheCaller()
    {
        var session = RunSession.CreateEmpty();
        session.Timer.Start();
        bool asked = false;

        GlobalHotkeys.Apply(HotkeyAction.Reset, session.HotkeyTimer, () => asked = true);

        Assert.True(asked);
        Assert.Equal(TimerPhase.Running, session.State.CurrentPhase);
    }

    [Fact]
    public void ComparisonHotkeysCycleBothWays()
    {
        var session = RunSession.CreateEmpty();
        string first = session.State.CurrentComparison;

        GlobalHotkeys.Apply(HotkeyAction.NextComparison, session.HotkeyTimer, null);
        Assert.NotEqual(first, session.State.CurrentComparison);
        GlobalHotkeys.Apply(HotkeyAction.PreviousComparison, session.HotkeyTimer, null);
        Assert.Equal(first, session.State.CurrentComparison);
    }
}

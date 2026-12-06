// A loaded splits file and the timer running on it.
using System;
using System.Drawing;
using System.IO;
using LiveSplit.Model.Comparisons;
using LiveSplit.Model.RunFactories;
using LiveSplit.Model.RunSavers;
using LiveSplit.Options;

namespace LiveSplit.Model;

public class RunSession
{
    public LiveSplitState State { get; }
    public TimerModel Timer { get; }
    public IRun Run => State.Run;

    /// <summary>
    /// The timer as global hotkeys drive it: like on Windows, a quick second press is ignored.
    /// </summary>
    public ITimerModel HotkeyTimer { get; }

    private RunSession(IRun run)
    {
        State = new LiveSplitState(run, null, null, new LayoutSettings(), new PortableSettings())
        {
            CurrentComparison = Model.Run.PersonalBestComparisonName,
            CurrentTimingMethod = TimingMethod.RealTime,
        };
        Timer = new TimerModel { CurrentState = State };
        HotkeyTimer = new DoubleTapPrevention(Timer);

        run.FixSplits();
        RegenerateComparisons();
        Timer.OnReset += (s, e) => RegenerateComparisons();
    }

    public static RunSession CreateEmpty()
    {
        var run = new Run(new StandardComparisonGeneratorsFactory()) { GameName = "", CategoryName = "" };
        run.AddSegment("Time");
        return new RunSession(run);
    }

    public static RunSession Load(string path)
    {
        using FileStream stream = File.OpenRead(path);
        var factory = new StandardFormatsRunFactory { Stream = stream, FilePath = path };
        return new RunSession(factory.Create(new StandardComparisonGeneratorsFactory()));
    }

    /// <summary>
    /// Saves as a LiveSplit splits file. An existing file is replaced only once the new
    /// one is fully written, and its previous contents are kept next to it as ".bak".
    /// </summary>
    public void Save(string path)
    {
        string temporary = path + ".tmp";
        using (FileStream stream = File.Create(temporary))
        {
            new XMLRunSaver().Save(Run, stream);
        }

        if (File.Exists(path))
        {
            File.Replace(temporary, path, path + ".bak");
        }
        else
        {
            File.Move(temporary, path);
        }

        Run.FilePath = path;
        Run.HasChanged = false;
    }

    /// <summary>
    /// Whether the current attempt set a best segment or a personal best, which is
    /// when the user should be asked before a reset records those times.
    /// </summary>
    public bool HasNewBestTimes()
    {
        if (State.CurrentPhase == TimerPhase.NotRunning)
        {
            return false;
        }

        TimingMethod method = State.CurrentTimingMethod;
        for (int i = 0; i < Run.Count; i++)
        {
            if (LiveSplitStateHelper.CheckBestSegment(State, i, method))
            {
                return true;
            }
        }

        TimeSpan? final = Run[^1].SplitTime[method];
        TimeSpan? best = Run[^1].PersonalBestSplitTime[method];
        return final != null && (best == null || final < best);
    }

    /// <summary>
    /// What the Windows "Previous Segment" component shows: the time gained or lost on
    /// the last segment, or on the current one once it is already losing time.
    /// </summary>
    public (bool IsLive, TimeSpan? Delta, Color? Color) PreviousSegment()
    {
        if (State.CurrentPhase == TimerPhase.NotRunning)
        {
            return (false, null, null);
        }

        string comparison = State.CurrentComparison;
        TimingMethod method = State.CurrentTimingMethod;
        TimeSpan? live = LiveSplitStateHelper.CheckLiveDelta(State, false, comparison, method);
        if (live != null)
        {
            return (true, live,
                LiveSplitStateHelper.GetSplitColor(State, live, State.CurrentSplitIndex, false, false, comparison, method));
        }

        int previous = State.CurrentSplitIndex - 1;
        if (previous < 0)
        {
            return (false, null, null);
        }

        TimeSpan? delta = LiveSplitStateHelper.GetPreviousSegmentDelta(State, previous, comparison, method);
        return (false, delta,
            LiveSplitStateHelper.GetSplitColor(State, delta, previous, delta == null, true, comparison, method));
    }

    private void RegenerateComparisons()
    {
        foreach (IComparisonGenerator generator in Run.ComparisonGenerators)
        {
            generator.Generate(State.Settings);
        }
    }
}

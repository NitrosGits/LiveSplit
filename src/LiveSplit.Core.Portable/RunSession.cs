// A loaded splits file and the timer running on it.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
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
        if (Path.GetExtension(path).Equals(".lsl", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("That is a layout. Use Open Layout > From File instead.");
        }

        // Read first: the parsers report a file that can't be read as one without segments.
        byte[] data;
        try
        {
            data = File.ReadAllBytes(path);
        }
        catch (IOException ex) when (ex is not (FileNotFoundException or DirectoryNotFoundException))
        {
            throw new IOException("The file could not be read. If it is kept in OneDrive or another cloud folder, "
                + $"make sure it has been downloaded to this computer. ({ex.Message})", ex);
        }

        if (data.Length == 0)
        {
            throw new InvalidDataException("The file is empty.");
        }

        using var stream = new MemoryStream(data);
        var factory = new StandardFormatsRunFactory { Stream = stream, FilePath = path };
        return new RunSession(factory.Create(new StandardComparisonGeneratorsFactory()));
    }

    /// <summary>
    /// Downloads splits. They belong to no file yet, so they count as unsaved.
    /// </summary>
    public static async Task<RunSession> Download(string url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("That is not a web address. It should start with http:// or https://.");
        }

        // Far more than any splits file needs, but not enough to run out of memory.
        using var client = new HttpClient { MaxResponseContentBufferSize = 64 * 1024 * 1024, Timeout = TimeSpan.FromSeconds(30) };
        using var stream = new MemoryStream(await client.GetByteArrayAsync(uri));
        var factory = new StandardFormatsRunFactory { Stream = stream, FilePath = "" };
        IRun run = factory.Create(new StandardComparisonGeneratorsFactory());
        run.HasChanged = true;
        return new RunSession(run);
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

    /// <returns>An editor for a copy of the run.</returns>
    public RunEditor Edit()
    {
        return new RunEditor(Run, State.CurrentTimingMethod);
    }

    /// <summary>
    /// Takes over the edits. Only possible between attempts.
    /// </summary>
    /// <returns>A session for the edited run, or this one if nothing was edited.</returns>
    public RunSession Apply(RunEditor editor)
    {
        if (State.CurrentPhase != TimerPhase.NotRunning)
        {
            throw new InvalidOperationException("Splits can't be replaced during an attempt.");
        }

        if (!editor.Changed)
        {
            return this;
        }

        var next = new RunSession(editor.Run);
        next.State.CurrentTimingMethod = State.CurrentTimingMethod;
        if (editor.Run.Comparisons.Contains(State.CurrentComparison))
        {
            next.State.CurrentComparison = State.CurrentComparison;
        }

        return next;
    }

    private void RegenerateComparisons()
    {
        foreach (IComparisonGenerator generator in Run.ComparisonGenerators)
        {
            generator.Generate(State.Settings);
        }
    }
}

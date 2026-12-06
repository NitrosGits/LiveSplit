// Draws a layout saved by LiveSplit on Windows (.lsl) with the renderer of livesplit-core.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using LiveSplit.Model.RunFactories;
using LiveSplit.Model.RunSavers;
using LiveSplit.Model.Comparisons;

namespace LiveSplit.Model;

/// <summary>
/// The C# timer stays in charge. livesplit-core gets a timer of its own that follows it,
/// only so that the layout has something to show. Use from one thread.
/// </summary>
public sealed class OriginalLayout : IDisposable
{
    private static readonly string[] Supported =
    [
        "BlankSpace", "CurrentComparison", "Delta", "DetailedTimer", "Graph", "PossibleTimeSave", "PreviousSegment",
        "RunPrediction", "Splits", "Subsplits", "SumOfBest", "Text", "Timer", "Title", "TotalPlaytime",
    ];

    // The comparisons livesplit-core works out itself. Any other is handed to it ready made.
    private static readonly string[] CoreComparisons =
    [
        "Personal Best", "Best Segments", "Best Split Times", "Average Segments", "Median Segments",
        "Worst Segments", "Balanced PB", "Latest Run", "None",
    ];

    private IntPtr layout;
    private IntPtr layoutState;
    private IntPtr images;
    private IntPtr renderer;
    private IntPtr timer;
    private RunSession session;

    /// <summary>The size of the window, as saved in the file.</summary>
    public int Width { get; private set; }
    public int Height { get; private set; }

    public string FilePath { get; private set; }

    private XDocument document;

    /// <summary>Components of the layout that cannot be shown.</summary>
    public IReadOnlyList<string> Missing { get; }

    private OriginalLayout(IntPtr layout, XElement root)
    {
        this.layout = layout;
        bool horizontal = (string)root.Element("Mode") == "Horizontal";
        Width = Size(root, horizontal ? "HorizontalWidth" : "VerticalWidth", horizontal ? 800 : 360);
        Height = Size(root, horizontal ? "HorizontalHeight" : "VerticalHeight", horizontal ? 100 : 600);
        Missing = root.Descendants("Component")
            .Select(x => ((string)x.Element("Path") ?? "").Trim())
            .Where(x => x.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .Select(x => x[..^4].Replace("LiveSplit.", ""))
            .Where(x => !Supported.Contains(x))
            .Distinct()
            .ToList();
        layoutState = LayoutState_new();
        images = ImageCache_new();
        renderer = SoftwareRenderer_new();
    }

    private static int Size(XElement root, string name, int fallback)
    {
        return double.TryParse((string)root.Element(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value >= 1
            ? (int)Math.Min(value, 4000) : fallback;
    }

    public static OriginalLayout Load(string path)
    {
        if (new FileInfo(path).Length > 64 * 1024 * 1024)
        {
            throw new InvalidDataException("The file is too large to be a layout.");
        }

        // Reading as text drops the byte order mark Windows writes, which the parser rejects.
        string text = File.ReadAllText(path);
        byte[] data = Encoding.UTF8.GetBytes(text);
        IntPtr parsed = Layout_parse_original_livesplit(data, (nuint)data.Length);
        if (parsed == IntPtr.Zero)
        {
            throw new InvalidDataException("This is not a layout saved by LiveSplit, or none of its components can be shown.");
        }

        try
        {
            XDocument document = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
            return new OriginalLayout(parsed, document.Root) { document = document, FilePath = Path.GetFullPath(path) };
        }
        catch
        {
            Layout_drop(parsed);
            throw;
        }
    }

    /// <summary>
    /// Saves the file as it was read, with only the window size brought up to date, so that
    /// Windows still finds everything in it, including what cannot be shown here. An existing
    /// file is replaced once the new one is written, and kept next to it as ".bak".
    /// </summary>
    public void Save(string path, int width, int height)
    {
        XElement root = document.Root;
        string direction = (string)root.Element("Mode") == "Horizontal" ? "Horizontal" : "Vertical";
        root.SetElementValue(direction + "Width", width);
        root.SetElementValue(direction + "Height", height);

        string temporary = path + ".tmp";
        using (FileStream stream = File.Create(temporary))
        {
            document.Save(stream, SaveOptions.DisableFormatting);
        }

        if (File.Exists(path))
        {
            File.Replace(temporary, path, path + ".bak");
        }
        else
        {
            File.Move(temporary, path);
        }

        Width = width;
        Height = height;
        FilePath = Path.GetFullPath(path);
    }

    public void Follow(RunSession next)
    {
        Unsubscribe();
        session = next;
        Rebuild();
        TimerModel model = session.Timer;
        model.OnStart += Started;
        model.OnSplit += Split;
        model.OnSkipSplit += Skipped;
        model.OnUndoSplit += Undone;
        model.OnPause += Paused;
        model.OnResume += Resumed;
        model.OnUndoAllPauses += PausesUndone;
        model.OnReset += WasReset;
    }

    private void Unsubscribe()
    {
        if (session == null)
        {
            return;
        }

        TimerModel model = session.Timer;
        model.OnStart -= Started;
        model.OnSplit -= Split;
        model.OnSkipSplit -= Skipped;
        model.OnUndoSplit -= Undone;
        model.OnPause -= Paused;
        model.OnResume -= Resumed;
        model.OnUndoAllPauses -= PausesUndone;
        model.OnReset -= WasReset;
        session = null;
    }

    private void Started(object sender, EventArgs e) => Timer_start(timer);
    private void Split(object sender, EventArgs e) { Synchronize(); Timer_split(timer); }
    private void Skipped(object sender, EventArgs e) => Timer_skip_split(timer);
    private void Undone(object sender, EventArgs e) => Timer_undo_split(timer);
    private void Paused(object sender, EventArgs e) => Timer_pause(timer);
    private void Resumed(object sender, EventArgs e) => Timer_resume(timer);
    private void PausesUndone(object sender, EventArgs e) => Timer_undo_all_pauses(timer);

    // Taken anew from the run, which by now holds whatever the reset kept.
    private void WasReset(object sender, TimerPhase e) => Rebuild();

    private void Rebuild()
    {
        IRun run = session.Run;
        var saved = new MemoryStream();
        new XMLRunSaver().Save(run, saved);

        string[] extra = run.Comparisons.Where(x => !CoreComparisons.Contains(x) && !run.CustomComparisons.Contains(x)).ToArray();
        if (extra.Length > 0)
        {
            saved.Position = 0;
            IRun copy = new StandardFormatsRunFactory { Stream = saved, FilePath = "" }.Create(new StandardComparisonGeneratorsFactory());
            foreach (string name in extra)
            {
                copy.CustomComparisons.Add(name);
                for (int i = 0; i < copy.Count; i++)
                {
                    copy[i].Comparisons[name] = run[i].Comparisons[name];
                }
            }

            saved = new MemoryStream();
            new XMLRunSaver().Save(copy, saved);
        }

        byte[] data = saved.ToArray();
        IntPtr result = Run_parse(data, (nuint)data.Length, [0]);
        if (!ParseRunResult_parsed_successfully(result))
        {
            ParseRunResult_drop(result);
            throw new InvalidOperationException("The splits could not be handed to the layout.");
        }

        IntPtr created = Timer_new(ParseRunResult_unwrap(result));
        if (created == IntPtr.Zero)
        {
            throw new InvalidOperationException("The layout cannot show these splits.");
        }

        if (timer != IntPtr.Zero)
        {
            Timer_drop(timer);
        }

        timer = created;
    }

    /// <summary>What may change without an event: the comparison, timing method and game time.</summary>
    private void Synchronize()
    {
        LiveSplitState state = session.State;
        Timer_set_current_comparison(timer, Encoding.UTF8.GetBytes(state.CurrentComparison + "\0"));
        Timer_set_current_timing_method(timer, (byte)state.CurrentTimingMethod);
        if (!state.IsGameTimeInitialized || state.CurrentPhase == TimerPhase.NotRunning)
        {
            return;
        }

        Timer_initialize_game_time(timer);
        if (state.IsGameTimePaused)
        {
            Timer_pause_game_time(timer);
            if (state.CurrentTime.GameTime is { } time)
            {
                WithTimeSpan(time, x => Timer_set_game_time(timer, x));
            }
        }
        else
        {
            Timer_resume_game_time(timer);
            WithTimeSpan(state.LoadingTimes, x => Timer_set_loading_times(timer, x));
        }
    }

    private static void WithTimeSpan(TimeSpan value, Func<IntPtr, int> use)
    {
        IntPtr span = TimeSpan_from_seconds(value.TotalSeconds);
        use(span);
        TimeSpan_drop(span);
    }

    /// <summary>The phase and split of the following timer, for tests.</summary>
    public (TimerPhase Phase, int Split) Following => ((TimerPhase)Timer_current_phase(timer), (int)Timer_current_split_index(timer));

    public void Scroll(bool down)
    {
        if (down)
        {
            Layout_scroll_down(layout);
        }
        else
        {
            Layout_scroll_up(layout);
        }
    }

    /// <summary>
    /// Draws into premultiplied RGBA pixels. Only what changed is redrawn, so hand in the
    /// same buffer each time, and ask for everything when it is a new one.
    /// </summary>
    public void Render(IntPtr pixels, int width, int height, bool everything)
    {
        Synchronize();
        Layout_update_state(layout, layoutState, images, timer, 0);
        SoftwareRenderer_render(renderer, layoutState, images, pixels, (uint)width, (uint)height, (uint)width, everything);
        ImageCache_collect(images);
    }

    public void Dispose()
    {
        if (layout == IntPtr.Zero)
        {
            return;
        }

        Unsubscribe();
        if (timer != IntPtr.Zero)
        {
            Timer_drop(timer);
        }

        SoftwareRenderer_drop(renderer);
        ImageCache_drop(images);
        LayoutState_drop(layoutState);
        Layout_drop(layout);
        layout = timer = renderer = images = layoutState = IntPtr.Zero;
    }

    private const string Library = "livesplit_core";

    [DllImport(Library)] private static extern IntPtr Layout_parse_original_livesplit(byte[] data, nuint length);
    [DllImport(Library)] private static extern void Layout_drop(IntPtr self);
    [DllImport(Library)] private static extern void Layout_scroll_up(IntPtr self);
    [DllImport(Library)] private static extern void Layout_scroll_down(IntPtr self);
    [DllImport(Library)] private static extern void Layout_update_state(IntPtr self, IntPtr state, IntPtr images, IntPtr timer, byte lang);
    [DllImport(Library)] private static extern IntPtr LayoutState_new();
    [DllImport(Library)] private static extern void LayoutState_drop(IntPtr self);
    [DllImport(Library)] private static extern IntPtr ImageCache_new();
    [DllImport(Library)] private static extern void ImageCache_drop(IntPtr self);
    [DllImport(Library)] private static extern nuint ImageCache_collect(IntPtr self);
    [DllImport(Library)] private static extern IntPtr SoftwareRenderer_new();
    [DllImport(Library)] private static extern void SoftwareRenderer_drop(IntPtr self);
    [DllImport(Library)]
    private static extern void SoftwareRenderer_render(IntPtr self, IntPtr state, IntPtr images, IntPtr data,
        uint width, uint height, uint stride, [MarshalAs(UnmanagedType.U1)] bool forceRedraw);
    [DllImport(Library)] private static extern IntPtr Run_parse(byte[] data, nuint length, byte[] loadFilesPath);
    [DllImport(Library)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool ParseRunResult_parsed_successfully(IntPtr self);
    [DllImport(Library)] private static extern IntPtr ParseRunResult_unwrap(IntPtr self);
    [DllImport(Library)] private static extern void ParseRunResult_drop(IntPtr self);
    [DllImport(Library)] private static extern IntPtr Timer_new(IntPtr run);
    [DllImport(Library)] private static extern void Timer_drop(IntPtr self);
    [DllImport(Library)] private static extern int Timer_start(IntPtr self);
    [DllImport(Library)] private static extern int Timer_split(IntPtr self);
    [DllImport(Library)] private static extern int Timer_skip_split(IntPtr self);
    [DllImport(Library)] private static extern int Timer_undo_split(IntPtr self);
    [DllImport(Library)] private static extern int Timer_pause(IntPtr self);
    [DllImport(Library)] private static extern int Timer_resume(IntPtr self);
    [DllImport(Library)] private static extern int Timer_undo_all_pauses(IntPtr self);
    [DllImport(Library)] private static extern byte Timer_current_phase(IntPtr self);
    [DllImport(Library)] private static extern nint Timer_current_split_index(IntPtr self);
    [DllImport(Library)] private static extern int Timer_set_current_comparison(IntPtr self, byte[] comparison);
    [DllImport(Library)] private static extern void Timer_set_current_timing_method(IntPtr self, byte method);
    [DllImport(Library)] private static extern int Timer_initialize_game_time(IntPtr self);
    [DllImport(Library)] private static extern int Timer_set_game_time(IntPtr self, IntPtr time);
    [DllImport(Library)] private static extern int Timer_pause_game_time(IntPtr self);
    [DllImport(Library)] private static extern int Timer_resume_game_time(IntPtr self);
    [DllImport(Library)] private static extern int Timer_set_loading_times(IntPtr self, IntPtr time);
    [DllImport(Library)] private static extern IntPtr TimeSpan_from_seconds(double seconds);
    [DllImport(Library)] private static extern void TimeSpan_drop(IntPtr self);
}

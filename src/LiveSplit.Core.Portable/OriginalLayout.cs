// Draws a layout saved by LiveSplit on Windows (.lsl) with the renderer of livesplit-core.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        "RunPrediction", "Splits", "Subsplits", "SumOfBest", "Text", "Timer", "Title", "TotalPlaytime", "WorldRecord",
        "USB2SNESSplitter", "Video",
    ];

    // What the parser of livesplit-core turns into a component of its own, in the order of the file.
    private static readonly string[] Parsed =
    [
        "BlankSpace", "CurrentComparison", "RunPrediction", "Delta", "DetailedTimer", "Graph", "PBChance",
        "PossibleTimeSave", "PreviousSegment", "Splits", "Subsplits", "SumOfBest", "Text", "Timer", "Title", "TotalPlaytime",
    ];

    // The comparisons livesplit-core works out itself. Any other is handed to it ready made.
    private static readonly string[] CoreComparisons =
    [
        "Personal Best", "Best Segments", "Best Split Times", "Average Segments", "Median Segments",
        "Worst Segments", "Balanced PB", "Latest Run", "None",
    ];

    /// <summary>The language of the texts in layouts, as livesplit-core numbers them.</summary>
    public static byte Language { get; private set; }

    /// <summary>Takes a name like "zh-CN"; a language livesplit-core does not have gives English.</summary>
    public static void UseLanguage(string locale) => Language = Lang_parse_locale(Encoding.UTF8.GetBytes(locale + "\0"));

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

    private string usb2SnesXml;

    /// <summary>What the USB2SNES component of the layout was set up with, if it has one.</summary>
    public Usb2SnesSettings Usb2Snes => usb2SnesXml == null ? null : Usb2SnesSettings.From(XElement.Parse(usb2SnesXml));

    /// <summary>Components of the layout that cannot be shown.</summary>
    public IReadOnlyList<string> Missing { get; private set; }

    private OriginalLayout(IntPtr layout, int width, int height, IReadOnlyList<string> missing)
    {
        this.layout = layout;
        Width = width;
        Height = height;
        Missing = missing;
        layoutState = LayoutState_new();
        images = ImageCache_new();
        renderer = SoftwareRenderer_new();
    }

    private static int Size(XElement root, string name, int fallback)
    {
        return double.TryParse((string)root.Element(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value >= 1
            ? (int)Math.Min(value, 4000) : fallback;
    }

    /// <summary>The extension of the layouts this application writes.</summary>
    public const string OwnExtension = ".ls1l";

    /// <summary>Whether the file is still the one saved by LiveSplit on Windows, as opposed to one converted by editing.</summary>
    public bool IsOriginal => document != null;

    public static OriginalLayout Load(string path)
    {
        if (new FileInfo(path).Length > 64 * 1024 * 1024)
        {
            throw new InvalidDataException("The file is too large to be a layout.");
        }

        if (Path.GetExtension(path).Equals(OwnExtension, StringComparison.OrdinalIgnoreCase))
        {
            return LoadOwn(path);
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
            XElement root = document.Root;
            bool horizontal = (string)root.Element("Mode") == "Horizontal";
            List<string> missing = root.Descendants("Component")
                .Select(x => ((string)x.Element("Path") ?? "").Trim())
                .Where(x => x.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .Select(x => x[..^4].Replace("LiveSplit.", ""))
                .Where(x => !Supported.Contains(x))
                .Distinct()
                .ToList();
            var result = new OriginalLayout(parsed,
                Size(root, horizontal ? "HorizontalWidth" : "VerticalWidth", horizontal ? 800 : 360),
                Size(root, horizontal ? "HorizontalHeight" : "VerticalHeight", horizontal ? 100 : 600), missing)
            { document = document, FilePath = Path.GetFullPath(path) };
            result.usb2SnesXml = root.Descendants("Component")
                .FirstOrDefault(x => ((string)x.Element("Path") ?? "").Trim().Equals("LiveSplit.USB2SNESSplitter.dll", StringComparison.OrdinalIgnoreCase))
                ?.Element("Settings")?.ToString(SaveOptions.DisableFormatting);
            result.PlaceRecords(root, horizontal);
            return result;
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
        if (!IsOriginal || !Path.GetExtension(path).Equals(".lsl", StringComparison.OrdinalIgnoreCase))
        {
            SaveOwn(Path.GetExtension(path).Equals(OwnExtension, StringComparison.OrdinalIgnoreCase) ? path : OwnPath(path), width, height);
            return;
        }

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

    private static OriginalLayout LoadOwn(string path)
    {
        string text = File.ReadAllText(path);
        byte[] data = Encoding.UTF8.GetBytes(text + "\0");
        IntPtr parsed = Layout_parse_json(data);
        if (parsed == IntPtr.Zero)
        {
            throw new InvalidDataException("This is not a layout saved by this application.");
        }

        int width = 360, height = 600;
        try
        {
            JsonNode root = JsonNode.Parse(text);
            width = (int?)root["WindowWidth"] ?? width;
            height = (int?)root["WindowHeight"] ?? height;
        }
        catch (Exception ex) when (ex is JsonException or InvalidCastException or FormatException)
        {
            // The size is only a convenience.
        }

        string usb2Snes = null;
        try
        {
            usb2Snes = (string)JsonNode.Parse(text)["Usb2SnesSettings"];
        }
        catch (Exception ex) when (ex is JsonException or InvalidCastException)
        {
        }

        return new OriginalLayout(parsed, Math.Clamp(width, 1, 4000), Math.Clamp(height, 1, 4000), [])
        {
            FilePath = Path.GetFullPath(path),
            usb2SnesXml = usb2Snes,
        };
    }

    private sealed class RecordRow
    {
        public int Index;
        public bool Centered;
        public int Left = -1, Right = -1, Text = -1;
        public string Shown;
    }

    private readonly List<RecordRow> records = [];

    /// <summary>Whether the layout has a World Record row, which gets its text from <see cref="ShowWorldRecord"/>.</summary>
    public bool HasWorldRecord => records.Count > 0 && !IsEditing;

    /// <summary>
    /// livesplit-core has no World Record component, so a Text component takes its place in the layout.
    /// </summary>
    private void PlaceRecords(XElement root, bool horizontal)
    {
        int known = 0;
        foreach (XElement component in root.Descendants("Component"))
        {
            string name = ((string)component.Element("Path") ?? "").Trim();
            name = name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name[..^4].Replace("LiveSplit.", "") : name;
            if (Parsed.Contains(name))
            {
                known++;
            }
            else if (name == "WorldRecord")
            {
                XElement settings = component.Element("Settings");
                bool centered = !horizontal && !string.Equals((string)settings?.Element("Display2Rows"), "True", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals((string)settings?.Element("CenteredText"), "False", StringComparison.OrdinalIgnoreCase);
                Place(known + records.Count + videos.Count, centered);
            }
            else if (name == "Video")
            {
                XElement settings = component.Element("Settings");
                float.TryParse((string)settings?.Element(horizontal ? "Width" : "Height"), NumberStyles.Float, CultureInfo.InvariantCulture, out float size);
                var video = new VideoRow
                {
                    Path = ((string)settings?.Element("VideoPath") ?? "").Trim(),
                    Offset = ParseOffset((string)settings?.Element("Offset")),
                    Index = known + records.Count + videos.Count,
                };
                PlaceVideo(video, size > 0 ? size : 200);
            }
        }
    }

    /// <summary>A time as typed into the Video component: seconds, or minutes and seconds, or hours, with a minus for before the start.</summary>
    public static TimeSpan ParseOffset(string text)
    {
        text = (text ?? "").Trim().Replace(',', '.');
        bool negative = text.StartsWith('-');
        double seconds = 0;
        foreach (string part in text.TrimStart('-').Split(':'))
        {
            seconds = seconds * 60 + (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0);
        }

        return TimeSpan.FromSeconds(negative ? -seconds : seconds);
    }

    /// <summary>A video that the layout holds a place for, filled in by the application.</summary>
    public sealed class VideoRow
    {
        public string Path { get; init; }
        public TimeSpan Offset { get; init; }
        internal int Index { get; init; }

        /// <summary>Where it is in the picture, in pixels. Empty until <see cref="OriginalLayout.VideoSlots"/> has found it.</summary>
        public (int X, int Y, int Width, int Height) Slot { get; internal set; }
    }

    private readonly List<VideoRow> videos = [];

    /// <summary>The videos of the layout, which livesplit-core knows nothing about.</summary>
    public IReadOnlyList<VideoRow> Videos => IsEditing ? [] : videos;

    /// <summary>Set when the slots may have moved, which is when <see cref="VideoSlots"/> has to be called again.</summary>
    public bool SlotsStale { get; private set; } = true;

    private void PlaceVideo(VideoRow video, float size)
    {
        editor = LayoutEditor_new(layout);
        layout = IntPtr.Zero;
        try
        {
            LayoutEditor_add_component(editor, Builders["Blank Space"]());
            int at = (int)JsonNode.Parse(EditorState())["selected_component"];
            for (; at < video.Index; at++)
            {
                LayoutEditor_move_component_down(editor);
            }

            for (; at > video.Index; at--)
            {
                LayoutEditor_move_component_up(editor);
            }

            LayoutEditor_select(editor, (nuint)video.Index);
            LayoutEditor_set_component_settings_value(editor, 1, SettingValues.UInt((uint)Math.Round(size)));
            videos.Add(video);
        }
        finally
        {
            layout = LayoutEditor_close(editor);
            editor = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Finds where the videos are in a picture of this size, by drawing the places for them in colors
    /// of their own once. Whatever is drawn next has to be drawn in full.
    /// </summary>
    public void VideoSlots(int width, int height)
    {
        SlotsStale = false;
        if (videos.Count == 0 || IsEditing || session == null)
        {
            return;
        }

        SetVideoColors(true);
        IntPtr pixels = Marshal.AllocHGlobal(width * height * 4);
        try
        {
            Render(pixels, width, height, true);
            var bytes = new byte[width * height * 4];
            Marshal.Copy(pixels, bytes, 0, bytes.Length);
            var bounds = videos.Select(_ => (Left: int.MaxValue, Top: int.MaxValue, Right: -1, Bottom: -1)).ToArray();
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4;
                    if (bytes[i] == 255 && bytes[i + 1] == 0 && bytes[i + 2] is { } k && k >= 1 && k <= videos.Count && bytes[i + 3] == 255)
                    {
                        (int l, int t, int r, int b) = bounds[k - 1];
                        bounds[k - 1] = (Math.Min(l, x), Math.Min(t, y), Math.Max(r, x), Math.Max(b, y));
                    }
                }
            }

            for (int v = 0; v < videos.Count; v++)
            {
                (int l, int t, int r, int b) = bounds[v];
                videos[v].Slot = r < 0 ? default : (l, t, r - l + 1, b - t + 1);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pixels);
            SetVideoColors(false);
            forceFull = true;
        }
    }

    private bool forceFull;

    private void SetVideoColors(bool visible)
    {
        editor = LayoutEditor_new(layout);
        layout = IntPtr.Zero;
        try
        {
            for (int v = 0; v < videos.Count; v++)
            {
                LayoutEditor_select(editor, (nuint)videos[v].Index);
                float[] color = visible ? [1, 0, (v + 1) / 255f, 1] : [0, 0, 0, 0];
                LayoutEditor_set_component_settings_value(editor, 0, SettingValues.Gradient("Plain", color, color));
            }
        }
        finally
        {
            layout = LayoutEditor_close(editor);
            editor = IntPtr.Zero;
        }
    }

    private void Place(int position, bool centered)
    {
        editor = LayoutEditor_new(layout);
        layout = IntPtr.Zero;
        try
        {
            LayoutEditor_add_component(editor, Builders["Text"]());
            // A new component goes in after the selected one.
            int at = (int)JsonNode.Parse(EditorState())["selected_component"];
            for (; at < position; at++)
            {
                LayoutEditor_move_component_down(editor);
            }

            for (; at > position; at--)
            {
                LayoutEditor_move_component_up(editor);
            }

            LayoutEditor_select(editor, (nuint)position);
            if (!centered)
            {
                LayoutEditor_set_component_settings_value(editor, 2, SettingValues.Bool(true));
            }

            var row = new RecordRow { Index = position, Centered = centered };
            JsonArray fields = JsonNode.Parse(EditorState())["component_settings"]["fields"].AsArray();
            for (int i = 0; i < fields.Count; i++)
            {
                switch ((string)fields[i]["text"])
                {
                    case "Left": row.Left = i; break;
                    case "Right": row.Right = i; break;
                    case "Text": row.Text = i; break;
                }
            }

            records.Add(row);
        }
        finally
        {
            layout = LayoutEditor_close(editor);
            editor = IntPtr.Zero;
        }
    }

    /// <summary>Sets the text of the World Record rows: one line, or a label and a value where the row is split.</summary>
    public void ShowWorldRecord(string label, string value, string whole)
    {
        if (!HasWorldRecord)
        {
            return;
        }

        foreach (RecordRow row in records)
        {
            string shown = row.Centered ? whole : label + "\n" + value;
            if (shown == row.Shown)
            {
                continue;
            }

            row.Shown = shown;
            editor = LayoutEditor_new(layout);
            layout = IntPtr.Zero;
            try
            {
                LayoutEditor_select(editor, (nuint)row.Index);
                if (row.Centered)
                {
                    LayoutEditor_set_component_settings_value(editor, (nuint)row.Text, SettingValues.String(whole));
                }
                else
                {
                    LayoutEditor_set_component_settings_value(editor, (nuint)row.Left, SettingValues.String(label));
                    LayoutEditor_set_component_settings_value(editor, (nuint)row.Right, SettingValues.String(value));
                }
            }
            finally
            {
                layout = LayoutEditor_close(editor);
                editor = IntPtr.Zero;
            }
        }
    }

    private string SettingsJson() => Marshal.PtrToStringUTF8(Layout_settings_as_json(layout));

    // Replaces the file once the new one is written, keeping the old one as ".bak".
    private static void Replace(string path, Action<Stream> write)
    {
        string temporary = path + ".tmp";
        using (FileStream stream = File.Create(temporary))
        {
            write(stream);
        }

        if (File.Exists(path))
        {
            File.Replace(temporary, path, path + ".bak");
        }
        else
        {
            File.Move(temporary, path);
        }
    }

    /// <summary>Where the edited version of a layout goes: next to the original, with this application's extension.</summary>
    public static string OwnPath(string path) => Path.ChangeExtension(path, OwnExtension);

    private void SaveOwn(string path, int width, int height)
    {
        JsonNode root = JsonNode.Parse(SettingsJson());
        root["WindowWidth"] = width;
        root["WindowHeight"] = height;
        if (usb2SnesXml != null)
        {
            root["Usb2SnesSettings"] = usb2SnesXml;
        }

        Replace(path, stream => stream.Write(Encoding.UTF8.GetBytes(root.ToJsonString())));
        Width = width;
        Height = height;
        FilePath = Path.GetFullPath(path);
    }

    private IntPtr editor;
    private string beforeEditing;

    public bool IsEditing => editor != IntPtr.Zero;

    /// <summary>Starts changing the layout. What the layout looks like changes along with it.</summary>
    public void BeginEdit()
    {
        // The rows are ordinary Text components from here on, and stay as they are.
        records.Clear();
        videos.Clear();
        beforeEditing = SettingsJson();
        editor = LayoutEditor_new(layout);
        if (editor == IntPtr.Zero)
        {
            layout = Layout_parse_json(Encoding.UTF8.GetBytes(beforeEditing + "\0"));
            throw new InvalidOperationException("This layout cannot be edited.");
        }

        layout = IntPtr.Zero;
    }

    /// <summary>What the editor shows: the components and the settings of the selected one and of the layout.</summary>
    public string EditorState() => Marshal.PtrToStringUTF8(LayoutEditor_state_as_json(editor, images, Language));

    public void Select(int index) => LayoutEditor_select(editor, (nuint)index);
    public void Remove() => LayoutEditor_remove_component(editor);
    public void Duplicate() => LayoutEditor_duplicate_component(editor);
    public void MoveUp() => LayoutEditor_move_component_up(editor);
    public void MoveDown() => LayoutEditor_move_component_down(editor);

    /// <summary>The components that can be added.</summary>
    public static IReadOnlyList<string> AddableComponents => Builders.Keys.ToList();

    public void Add(string name) => LayoutEditor_add_component(editor, Builders[name]());

    /// <summary>Takes over the value, which comes from <see cref="SettingValues"/>.</summary>
    public void SetComponentSetting(int index, IntPtr value) => LayoutEditor_set_component_settings_value(editor, (nuint)index, value);
    public void SetGeneralSetting(int index, IntPtr value) => LayoutEditor_set_general_settings_value(editor, (nuint)index, value, images);

    /// <summary>
    /// Ends the editing. Keeping the changes turns the layout into one of this application's
    /// own, saved next to the original, which stays as it was.
    /// </summary>
    /// <returns>Where the layout was saved, or null when the changes were dropped.</returns>
    public string EndEdit(bool keep, int width, int height)
    {
        layout = LayoutEditor_close(editor);
        editor = IntPtr.Zero;
        if (!keep)
        {
            Layout_drop(layout);
            layout = Layout_parse_json(Encoding.UTF8.GetBytes(beforeEditing + "\0"));
            return null;
        }

        string path = FilePath == null ? null : OwnPath(FilePath);
        document = null;
        Missing = [];
        if (path != null)
        {
            SaveOwn(path, width, height);
        }

        return path;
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

    /// <summary>A livesplit-core timer holding a copy of the run.</summary>
    internal static IntPtr NewTimer(IRun run)
    {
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

        return created;
    }

    private void Rebuild()
    {
        SlotsStale = true;
        IntPtr created = NewTimer(session.Run);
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
        if (IsEditing)
        {
            return;
        }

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
        everything |= forceFull;
        forceFull = false;
        Synchronize();
        if (IsEditing)
        {
            LayoutEditor_update_layout_state(editor, layoutState, images, timer, Language);
        }
        else
        {
            Layout_update_state(layout, layoutState, images, timer, Language);
        }

        SoftwareRenderer_render(renderer, layoutState, images, pixels, (uint)width, (uint)height, (uint)width, everything);
        ImageCache_collect(images);
    }

    public void Dispose()
    {
        if (layout == IntPtr.Zero && editor == IntPtr.Zero)
        {
            return;
        }

        Unsubscribe();
        if (editor != IntPtr.Zero)
        {
            layout = LayoutEditor_close(editor);
            editor = IntPtr.Zero;
        }

        if (timer != IntPtr.Zero)
        {
            Timer_drop(timer);
        }

        SoftwareRenderer_drop(renderer);
        ImageCache_drop(images);
        LayoutState_drop(layoutState);
        Layout_drop(layout);
        layout = timer = renderer = images = layoutState = editor = IntPtr.Zero;
    }

    private static readonly Dictionary<string, Func<IntPtr>> Builders = new()
    {
        ["Blank Space"] = () => BlankSpaceComponent_into_generic(BlankSpaceComponent_new()),
        ["Current Comparison"] = () => CurrentComparisonComponent_into_generic(CurrentComparisonComponent_new()),
        ["Current Pace"] = () => CurrentPaceComponent_into_generic(CurrentPaceComponent_new()),
        ["Delta"] = () => DeltaComponent_into_generic(DeltaComponent_new()),
        ["Detailed Timer"] = () => DetailedTimerComponent_into_generic(DetailedTimerComponent_new()),
        ["Graph"] = () => GraphComponent_into_generic(GraphComponent_new()),
        ["PB Chance"] = () => PbChanceComponent_into_generic(PbChanceComponent_new()),
        ["Possible Time Save"] = () => PossibleTimeSaveComponent_into_generic(PossibleTimeSaveComponent_new()),
        ["Previous Segment"] = () => PreviousSegmentComponent_into_generic(PreviousSegmentComponent_new()),
        ["Segment Time"] = () => SegmentTimeComponent_into_generic(SegmentTimeComponent_new()),
        ["Separator"] = () => SeparatorComponent_into_generic(SeparatorComponent_new()),
        ["Splits"] = () => SplitsComponent_into_generic(SplitsComponent_new(Language)),
        ["Sum of Best Segments"] = () => SumOfBestComponent_into_generic(SumOfBestComponent_new()),
        ["Text"] = () => TextComponent_into_generic(TextComponent_new()),
        ["Timer"] = () => TimerComponent_into_generic(TimerComponent_new()),
        ["Title"] = () => TitleComponent_into_generic(TitleComponent_new()),
        ["Total Playtime"] = () => TotalPlaytimeComponent_into_generic(TotalPlaytimeComponent_new()),
    };

    private const string Library = "livesplit_core";

    [DllImport(Library)] private static extern byte Lang_parse_locale(byte[] locale);
    [DllImport(Library)] private static extern IntPtr Layout_parse_json(byte[] json);
    [DllImport(Library)] private static extern IntPtr Layout_settings_as_json(IntPtr self);
    [DllImport(Library)] private static extern IntPtr LayoutEditor_new(IntPtr layout);
    [DllImport(Library)] private static extern IntPtr LayoutEditor_close(IntPtr self);
    [DllImport(Library)] private static extern IntPtr LayoutEditor_state_as_json(IntPtr self, IntPtr images, byte lang);
    [DllImport(Library)] private static extern void LayoutEditor_update_layout_state(IntPtr self, IntPtr state, IntPtr images, IntPtr timer, byte lang);
    [DllImport(Library)] private static extern void LayoutEditor_select(IntPtr self, nuint index);
    [DllImport(Library)] private static extern void LayoutEditor_add_component(IntPtr self, IntPtr component);
    [DllImport(Library)] private static extern void LayoutEditor_remove_component(IntPtr self);
    [DllImport(Library)] private static extern void LayoutEditor_duplicate_component(IntPtr self);
    [DllImport(Library)] private static extern void LayoutEditor_move_component_up(IntPtr self);
    [DllImport(Library)] private static extern void LayoutEditor_move_component_down(IntPtr self);
    [DllImport(Library)] private static extern void LayoutEditor_set_component_settings_value(IntPtr self, nuint index, IntPtr value);
    [DllImport(Library)] private static extern void LayoutEditor_set_general_settings_value(IntPtr self, nuint index, IntPtr value, IntPtr images);
    [DllImport(Library)] private static extern IntPtr BlankSpaceComponent_new();
    [DllImport(Library)] private static extern IntPtr BlankSpaceComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr CurrentComparisonComponent_new();
    [DllImport(Library)] private static extern IntPtr CurrentComparisonComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr CurrentPaceComponent_new();
    [DllImport(Library)] private static extern IntPtr CurrentPaceComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr DeltaComponent_new();
    [DllImport(Library)] private static extern IntPtr DeltaComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr DetailedTimerComponent_new();
    [DllImport(Library)] private static extern IntPtr DetailedTimerComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr GraphComponent_new();
    [DllImport(Library)] private static extern IntPtr GraphComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr PbChanceComponent_new();
    [DllImport(Library)] private static extern IntPtr PbChanceComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr PossibleTimeSaveComponent_new();
    [DllImport(Library)] private static extern IntPtr PossibleTimeSaveComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr PreviousSegmentComponent_new();
    [DllImport(Library)] private static extern IntPtr PreviousSegmentComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr SegmentTimeComponent_new();
    [DllImport(Library)] private static extern IntPtr SegmentTimeComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr SeparatorComponent_new();
    [DllImport(Library)] private static extern IntPtr SeparatorComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr SplitsComponent_new(byte lang);
    [DllImport(Library)] private static extern IntPtr SplitsComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr SumOfBestComponent_new();
    [DllImport(Library)] private static extern IntPtr SumOfBestComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr TextComponent_new();
    [DllImport(Library)] private static extern IntPtr TextComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr TimerComponent_new();
    [DllImport(Library)] private static extern IntPtr TimerComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr TitleComponent_new();
    [DllImport(Library)] private static extern IntPtr TitleComponent_into_generic(IntPtr self);
    [DllImport(Library)] private static extern IntPtr TotalPlaytimeComponent_new();
    [DllImport(Library)] private static extern IntPtr TotalPlaytimeComponent_into_generic(IntPtr self);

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

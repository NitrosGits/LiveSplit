// Plays the videos of the Video components of a layout from Windows, with ffmpeg doing the decoding.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace LiveSplit.Model;

/// <summary>One run of ffmpeg, which hands over the frames of a video from a time on, as fast as the video plays.</summary>
public sealed class VideoPlayer : IDisposable
{
    public const int FramesPerSecond = 30;

    private readonly string ffmpeg;
    private Process process;
    private readonly object gate = new();
    private byte[] frame;
    private bool fresh;
    private long frames;
    private TimeSpan from;
    private int version;

    public VideoPlayer(string ffmpeg) => this.ffmpeg = ffmpeg;

    public bool IsRunning { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>How far into the video the frames received have come.</summary>
    public TimeSpan Position
    {
        get
        {
            lock (gate)
            {
                return from + TimeSpan.FromSeconds((double)frames / FramesPerSecond);
            }
        }
    }

    /// <summary>The first place ffmpeg is found at, or null.</summary>
    public static string Find()
    {
        string set = Environment.GetEnvironmentVariable("LIVESPLIT_FFMPEG");
        if (!string.IsNullOrEmpty(set) && File.Exists(set))
        {
            return set;
        }

        // Programs started from the desktop do not get the PATH of a shell, so the usual places are tried too.
        string[] folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Concat(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin", "/snap/bin", @"C:\ffmpeg\bin", @"C:\Program Files\ffmpeg\bin"]).ToArray();
        string name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        return folders.Where(x => x.Length > 0).Select(x => Path.Combine(x, name)).FirstOrDefault(File.Exists);
    }

    /// <summary>Starts at the time, replacing whatever was playing. The frames fit into the size, with black around them.</summary>
    public void Play(string path, TimeSpan start, int width, int height)
    {
        Stop();
        Width = width;
        Height = height;
        int mine;
        lock (gate)
        {
            mine = ++version;
            from = start;
            frames = 0;
        }

        var info = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string argument in new[]
        {
            "-v", "error", "-nostdin", "-ss", start.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture), "-re", "-i", path, "-an", "-sn",
            "-vf", $"fps={FramesPerSecond},scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2",
            "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1",
        })
        {
            info.ArgumentList.Add(argument);
        }

        Process started = Process.Start(info);
        process = started;
        IsRunning = true;
        started.ErrorDataReceived += (s, e) => { };
        started.BeginErrorReadLine();
        _ = Task.Run(() => Pump(started, mine, width * height * 4));
    }

    private void Pump(Process started, int mine, int size)
    {
        try
        {
            Stream output = started.StandardOutput.BaseStream;
            while (true)
            {
                var buffer = new byte[size];
                output.ReadExactly(buffer);
                lock (gate)
                {
                    if (version != mine)
                    {
                        return;
                    }

                    frame = buffer;
                    fresh = true;
                    frames++;
                }
            }
        }
        catch (Exception ex) when (ex is EndOfStreamException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The video ended, or it was stopped.
        }
        finally
        {
            lock (gate)
            {
                if (version == mine)
                {
                    IsRunning = false;
                }
            }
        }
    }

    /// <summary>The newest frame if there is one that was not taken yet.</summary>
    public byte[] TakeFrame()
    {
        lock (gate)
        {
            if (!fresh)
            {
                return null;
            }

            fresh = false;
            return frame;
        }
    }

    public void ClearFrame()
    {
        lock (gate)
        {
            frame = null;
            fresh = false;
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            version++;
        }

        IsRunning = false;
        Process old = process;
        process = null;
        if (old != null)
        {
            try
            {
                old.Kill();
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }

            old.Dispose();
        }
    }

    public void Dispose() => Stop();
}

/// <summary>
/// Keeps the videos of a layout in step with the timer: they start with it, wait while it is paused and
/// go away when it is reset. Call <see cref="Update"/> often, from the thread that owns the timer.
/// </summary>
public sealed class LayoutVideos : IDisposable
{
    private sealed class Item
    {
        public VideoPlayer Player;
        public string Path;
        public (int, int) Size;
        public bool Waiting;
        public bool Check;
        public DateTime CheckedAt;
        public bool Shown;
        public byte[] Last;
        public bool IsNew;
    }

    private readonly Func<string, string> findFile;
    private readonly string ffmpeg = VideoPlayer.Find();
    private readonly List<Item> items = [];
    private OriginalLayout layout;

    public LayoutVideos(Func<string, string> findFile = null) => this.findFile = findFile ?? (path => path);

    /// <summary>What is wrong, to show to the person. Empty when all is well.</summary>
    public string Status { get; private set; } = "";

    /// <summary>The frame of the video, or null to leave what is drawn there. Taken once.</summary>
    public byte[] TakeFrame(int index) => index < items.Count && items[index].Player?.TakeFrame() is { } frame ? items[index].Last = frame : null;

    /// <summary>Whether something is to be drawn in the slot of the video.</summary>
    public bool IsShown(int index) => index < items.Count && items[index].Shown && items[index].Last != null;

    public byte[] Current(int index) => items[index].Last;

    public (int Width, int Height) FrameSize(int index) => items[index].Size;

    public void Update(OriginalLayout next, RunSession session)
    {
        if (next != layout)
        {
            Clear();
            layout = next;
        }

        IReadOnlyList<OriginalLayout.VideoRow> videos = layout?.Videos ?? [];
        if (videos.Count == 0 || session == null)
        {
            Status = "";
            return;
        }

        while (items.Count < videos.Count)
        {
            items.Add(new Item());
        }

        string problem = "";
        LiveSplitState state = session.State;
        TimeSpan time = state.CurrentTime.RealTime ?? TimeSpan.Zero;
        for (int i = 0; i < videos.Count; i++)
        {
            OriginalLayout.VideoRow video = videos[i];
            Item item = items[i];
            (int X, int Y, int Width, int Height) slot = video.Slot;
            if (slot.Width < 2 || slot.Height < 2 || string.IsNullOrEmpty(video.Path))
            {
                continue;
            }

            if (ffmpeg == null)
            {
                problem = "The video needs ffmpeg to be installed.";
                continue;
            }

            string path = findFile(video.Path);
            if (path == null || !File.Exists(path))
            {
                problem = $"Video not found: {System.IO.Path.GetFileName(video.Path.Replace('\\', '/'))}. Put it next to the layout.";
                continue;
            }

            item.Player ??= new VideoPlayer(ffmpeg);
            TimeSpan target = time + video.Offset;
            switch (state.CurrentPhase)
            {
                case TimerPhase.NotRunning:
                    Stop(item);
                    item.Shown = false;
                    item.Last = null;
                    break;
                case TimerPhase.Paused:
                    Stop(item);
                    break;
                default:
                    if (target < TimeSpan.Zero)
                    {
                        Stop(item);
                        item.Shown = false;
                        break;
                    }

                    item.Shown = true;
                    bool resized = item.Size != (slot.Width, slot.Height);
                    if (resized || item.Path != path || (item.Waiting && !item.Player.IsRunning && state.CurrentPhase == TimerPhase.Running))
                    {
                        Start(item, path, target, slot.Width, slot.Height);
                    }
                    else if (item.Check && DateTime.UtcNow - item.CheckedAt >= TimeSpan.FromSeconds(1))
                    {
                        item.CheckedAt = DateTime.UtcNow;
                        if ((item.Player.Position - target).Duration() > TimeSpan.FromMilliseconds(500))
                        {
                            Start(item, path, target, slot.Width, slot.Height);
                        }
                        else
                        {
                            item.Check = false;
                        }
                    }

                    break;
            }
        }

        Status = problem;
    }

    private static void Start(Item item, string path, TimeSpan target, int width, int height)
    {
        item.Path = path;
        item.Size = (width, height);
        item.Waiting = false;
        item.Check = true;
        item.CheckedAt = DateTime.UtcNow;
        try
        {
            // Seeking takes a moment, so aim a little ahead.
            item.Player.Play(path, target + TimeSpan.FromMilliseconds(250), width, height);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Options.Log.Error(ex);
        }
    }

    private static void Stop(Item item)
    {
        item.Player?.Stop();
        item.Check = false;
        item.Path = null;
    }

    private void Clear()
    {
        foreach (Item item in items)
        {
            item.Player?.Dispose();
        }

        items.Clear();
    }

    public void Dispose() => Clear();
}

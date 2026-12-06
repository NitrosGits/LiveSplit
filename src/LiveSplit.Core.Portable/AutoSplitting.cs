// Runs an auto splitter (a WebAssembly module) with the runtime of livesplit-core.
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace LiveSplit.Model;

/// <summary>
/// The C# timer stays in charge. The auto splitter drives a livesplit-core timer of its own, which
/// follows the C# timer, and whatever the splitter did to it since the last <see cref="Poll"/> is
/// then done to the C# timer too. Use from one thread.
/// </summary>
public sealed class AutoSplitting : IDisposable
{
    private IntPtr runtime = AutoSplittingRuntime_new();
    private IntPtr shared;
    private RunSession session;
    private bool applying;
    private string loaded;

    public bool IsLoaded => loaded != null;
    public string Path => loaded;

    /// <summary>Loads the module at the path, replacing any earlier one. Null on success, else what went wrong.</summary>
    public string Load(string path)
    {
        if (session == null)
        {
            return "There are no splits to follow.";
        }

        Unload();
        IntPtr copy = SharedTimer_share(shared);
        if (!AutoSplittingRuntime_load(runtime, Encoding.UTF8.GetBytes(path + "\0"), copy))
        {
            return "That auto splitter could not be loaded.";
        }

        loaded = path;
        return null;
    }

    public void Unload()
    {
        if (loaded != null)
        {
            AutoSplittingRuntime_unload(runtime);
            loaded = null;
        }
    }

    /// <summary>Follows the splits of a session, like the layout does. Keeps the auto splitter loaded.</summary>
    public void Follow(RunSession next)
    {
        string path = loaded;
        Unload();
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
        if (path != null)
        {
            Load(path);
        }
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

    private void Do(Func<IntPtr, int> action)
    {
        if (!applying)
        {
            Write(action);
        }
    }

    private void Started(object sender, EventArgs e) => Do(Timer_start);
    private void Split(object sender, EventArgs e) => Do(Timer_split);
    private void Skipped(object sender, EventArgs e) => Do(Timer_skip_split);
    private void Undone(object sender, EventArgs e) => Do(Timer_undo_split);
    private void Paused(object sender, EventArgs e) => Do(Timer_pause);
    private void Resumed(object sender, EventArgs e) => Do(Timer_resume);
    private void PausesUndone(object sender, EventArgs e) => Do(Timer_undo_all_pauses);

    private void WasReset(object sender, TimerPhase e)
    {
        if (!applying)
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        IntPtr created = OriginalLayout.NewTimer(session.Run);
        if (shared == IntPtr.Zero)
        {
            shared = Timer_into_shared(created);
        }
        else
        {
            SharedTimer_replace_inner(shared, created);
        }

        LiveSplitState state = session.State;
        Write(timer =>
        {
            Timer_set_current_comparison(timer, Encoding.UTF8.GetBytes(state.CurrentComparison + "\0"));
            Timer_set_current_timing_method(timer, (byte)state.CurrentTimingMethod);
            return 0;
        });
    }

    private void Write(Func<IntPtr, int> action)
    {
        IntPtr locked = SharedTimer_write(shared);
        try
        {
            action(TimerWriteLock_timer(locked));
        }
        finally
        {
            TimerWriteLock_drop(locked);
        }
    }

    /// <summary>Does to the C# timer what the auto splitter did. Call it often.</summary>
    public void Poll()
    {
        if (session == null || loaded == null)
        {
            return;
        }

        TimerPhase phase;
        int index;
        bool initialized, paused, hasGameTime = false;
        double loading, gameTime = 0;
        IntPtr locked = SharedTimer_read(shared);
        try
        {
            IntPtr timer = TimerReadLock_timer(locked);
            phase = (TimerPhase)Timer_current_phase(timer);
            index = (int)Timer_current_split_index(timer);
            initialized = Timer_is_game_time_initialized(timer);
            paused = Timer_is_game_time_paused(timer);
            loading = TimeSpan_total_seconds(Timer_loading_times(timer));
            IntPtr game = Time_game_time(Timer_current_time(timer));
            if (game != IntPtr.Zero)
            {
                hasGameTime = true;
                gameTime = TimeSpan_total_seconds(game);
            }
        }
        finally
        {
            TimerReadLock_drop(locked);
        }

        TimerModel model = session.Timer;
        LiveSplitState state = session.State;
        applying = true;
        try
        {
            if (phase == TimerPhase.NotRunning)
            {
                if (state.CurrentPhase != TimerPhase.NotRunning)
                {
                    model.Reset();
                    Rebuild();
                }

                return;
            }

            if (state.CurrentPhase == TimerPhase.NotRunning)
            {
                model.Start();
            }

            while (state.CurrentPhase is TimerPhase.Running or TimerPhase.Paused && state.CurrentSplitIndex < index)
            {
                model.Split();
            }

            while (state.CurrentPhase != TimerPhase.NotRunning && state.CurrentSplitIndex > index && index >= 0)
            {
                model.UndoSplit();
            }

            if ((phase == TimerPhase.Paused) != (state.CurrentPhase == TimerPhase.Paused)
                && phase is TimerPhase.Paused or TimerPhase.Running
                && state.CurrentPhase is TimerPhase.Paused or TimerPhase.Running)
            {
                model.Pause();
            }

            if (initialized && !state.IsGameTimeInitialized)
            {
                model.InitializeGameTime();
            }

            if (initialized && state.CurrentPhase is TimerPhase.Running)
            {
                if (paused)
                {
                    state.IsGameTimePaused = true;
                    if (hasGameTime)
                    {
                        state.GameTimePauseTime = TimeSpan.FromSeconds(gameTime);
                    }
                }
                else
                {
                    state.IsGameTimePaused = false;
                    state.LoadingTimes = TimeSpan.FromSeconds(loading);
                }
            }
        }
        finally
        {
            applying = false;
        }
    }

    public void Dispose()
    {
        Unload();
        Unsubscribe();
        if (runtime != IntPtr.Zero)
        {
            AutoSplittingRuntime_drop(runtime);
            runtime = IntPtr.Zero;
        }

        if (shared != IntPtr.Zero)
        {
            SharedTimer_drop(shared);
            shared = IntPtr.Zero;
        }
    }

    private const string Library = "livesplit_core";

    [DllImport(Library)] private static extern IntPtr AutoSplittingRuntime_new();
    [DllImport(Library)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool AutoSplittingRuntime_load(IntPtr self, byte[] path, IntPtr sharedTimer);
    [DllImport(Library)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool AutoSplittingRuntime_unload(IntPtr self);
    [DllImport(Library)] private static extern void AutoSplittingRuntime_drop(IntPtr self);
    [DllImport(Library)] private static extern IntPtr Timer_into_shared(IntPtr timer);
    [DllImport(Library)] private static extern IntPtr SharedTimer_share(IntPtr self);
    [DllImport(Library)] private static extern void SharedTimer_drop(IntPtr self);
    [DllImport(Library)] private static extern IntPtr SharedTimer_read(IntPtr self);
    [DllImport(Library)] private static extern IntPtr SharedTimer_write(IntPtr self);
    [DllImport(Library)] private static extern void SharedTimer_replace_inner(IntPtr self, IntPtr timer);
    [DllImport(Library)] private static extern IntPtr TimerReadLock_timer(IntPtr self);
    [DllImport(Library)] private static extern void TimerReadLock_drop(IntPtr self);
    [DllImport(Library)] private static extern IntPtr TimerWriteLock_timer(IntPtr self);
    [DllImport(Library)] private static extern void TimerWriteLock_drop(IntPtr self);
    [DllImport(Library)] private static extern byte Timer_current_phase(IntPtr self);
    [DllImport(Library)] private static extern nint Timer_current_split_index(IntPtr self);
    [DllImport(Library)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool Timer_is_game_time_initialized(IntPtr self);
    [DllImport(Library)] [return: MarshalAs(UnmanagedType.U1)] private static extern bool Timer_is_game_time_paused(IntPtr self);
    [DllImport(Library)] private static extern IntPtr Timer_loading_times(IntPtr self);
    [DllImport(Library)] private static extern IntPtr Timer_current_time(IntPtr self);
    [DllImport(Library)] private static extern IntPtr Time_game_time(IntPtr self);
    [DllImport(Library)] private static extern double TimeSpan_total_seconds(IntPtr self);
    [DllImport(Library)] private static extern int Timer_start(IntPtr self);
    [DllImport(Library)] private static extern int Timer_split(IntPtr self);
    [DllImport(Library)] private static extern int Timer_skip_split(IntPtr self);
    [DllImport(Library)] private static extern int Timer_undo_split(IntPtr self);
    [DllImport(Library)] private static extern int Timer_pause(IntPtr self);
    [DllImport(Library)] private static extern int Timer_resume(IntPtr self);
    [DllImport(Library)] private static extern int Timer_undo_all_pauses(IntPtr self);
    [DllImport(Library)] private static extern void Timer_set_current_comparison(IntPtr self, byte[] comparison);
    [DllImport(Library)] private static extern void Timer_set_current_timing_method(IntPtr self, byte method);
}

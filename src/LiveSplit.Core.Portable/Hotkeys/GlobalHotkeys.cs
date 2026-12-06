using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using LiveSplit.Model;

namespace LiveSplit.Hotkeys;

public enum HotkeyAction
{
    Split,
    Reset,
    UndoSplit,
    SkipSplit,
    PreviousComparison,
    NextComparison,
    Pause,
}

/// <summary>
/// Hotkeys that work while another program has the focus.
/// </summary>
public sealed unsafe partial class GlobalHotkeys : IDisposable
{
    private const string Library = "livesplit_hotkeys";

    // The native callback carries no context, and there is only ever one window to drive.
    private static volatile Action<HotkeyAction> handler;

    private IntPtr hook;

    private GlobalHotkeys(IntPtr hook)
    {
        this.hook = hook;
    }

    /// <param name="pressed">Called on a background thread. It should return quickly.</param>
    /// <exception cref="InvalidOperationException">The system doesn't allow global hotkeys. The message says why.</exception>
    public static GlobalHotkeys Start(HotkeyBindings bindings, Action<HotkeyAction> pressed)
    {
        if (handler != null)
        {
            throw new InvalidOperationException("Global hotkeys are already running.");
        }

        byte* error = stackalloc byte[256];
        IntPtr hook = New(&Pressed, error, 256);
        if (hook == IntPtr.Zero)
        {
            throw new InvalidOperationException(Explain(Text(error)));
        }

        var hotkeys = new GlobalHotkeys(hook);
        handler = pressed;
        foreach ((HotkeyAction action, string key) in bindings.Keys)
        {
            if (!Register(hook, key, (uint)action, error, 256))
            {
                string message = $"Could not register {key}: {Text(error)}";
                hotkeys.Dispose();
                throw new InvalidOperationException(message);
            }
        }

        return hotkeys;
    }

    /// <summary>
    /// Does what a hotkey stands for.
    /// </summary>
    /// <param name="timer">The timer, which should guard against double taps.</param>
    /// <param name="reset">Resetting may have to ask first, so that is left to the caller.</param>
    public static void Apply(HotkeyAction action, ITimerModel timer, Action reset)
    {
        switch (action)
        {
            case HotkeyAction.Split:
                switch (timer.CurrentState.CurrentPhase)
                {
                    case TimerPhase.NotRunning: timer.Start(); break;
                    case TimerPhase.Paused: timer.Pause(); break;
                    default: timer.Split(); break;
                }

                break;
            case HotkeyAction.Reset: reset(); break;
            case HotkeyAction.UndoSplit: timer.UndoSplit(); break;
            case HotkeyAction.SkipSplit: timer.SkipSplit(); break;
            case HotkeyAction.PreviousComparison: timer.SwitchComparisonPrevious(); break;
            case HotkeyAction.NextComparison: timer.SwitchComparisonNext(); break;
            case HotkeyAction.Pause: timer.Pause(); break;
        }
    }

    public void Dispose()
    {
        if (hook != IntPtr.Zero)
        {
            Free(hook);
            hook = IntPtr.Zero;
            handler = null;
        }
    }

    private static string Explain(string error)
    {
        if (error == "permission")
        {
            return "Allow LiveSplit under System Settings > Privacy & Security > Accessibility, then restart it.";
        }

        return OperatingSystem.IsLinux()
            ? $"{error} Global hotkeys need an X11 display, or membership of the \"input\" group."
            : error;
    }

    private static string Text(byte* text)
    {
        return Marshal.PtrToStringUTF8((IntPtr)text);
    }

    private static bool Register(IntPtr hook, string key, uint id, byte* error, nuint length)
    {
        fixed (byte* text = Encoding.UTF8.GetBytes(key + "\0"))
        {
            return RegisterNative(hook, text, id, error, length) != 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Pressed(uint id)
    {
        // Nothing may be thrown back into the native code.
        try
        {
            handler?.Invoke((HotkeyAction)id);
        }
        catch (Exception ex)
        {
            Options.Log.Error(ex);
        }
    }

    [LibraryImport(Library, EntryPoint = "livesplit_hotkeys_new")]
    private static partial IntPtr New(delegate* unmanaged[Cdecl]<uint, void> callback, byte* error, nuint length);

    [LibraryImport(Library, EntryPoint = "livesplit_hotkeys_register")]
    private static partial byte RegisterNative(IntPtr hook, byte* hotkey, uint id, byte* error, nuint length);

    [LibraryImport(Library, EntryPoint = "livesplit_hotkeys_free")]
    private static partial void Free(IntPtr hook);
}

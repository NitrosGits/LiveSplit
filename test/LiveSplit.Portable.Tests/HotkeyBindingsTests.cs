using System;
using System.IO;
using LiveSplit.Hotkeys;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class HotkeyBindingsTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public void ChangesSurviveSavingAndAKeyDoesOnlyOneThing()
    {
        string path = Path.Combine(directory, "hotkeys.txt");
        HotkeyBindings bindings = HotkeyBindings.Load(path);
        Assert.Equal("Numpad1", bindings[HotkeyAction.Split]);

        bindings.Set(HotkeyAction.Split, "Ctrl + KeyJ");
        bindings.Set(HotkeyAction.Pause, "Numpad3");
        bindings.Set(HotkeyAction.SkipSplit, null);
        bindings.Save(path);
        HotkeyBindings loaded = HotkeyBindings.Load(path);

        Assert.Equal(HotkeyAction.Split, loaded.Find("Ctrl + KeyJ"));
        Assert.Equal(HotkeyAction.Pause, loaded.Find("Numpad3"));
        Assert.Null(loaded[HotkeyAction.Reset]);
        Assert.Null(loaded[HotkeyAction.SkipSplit]);
    }
}

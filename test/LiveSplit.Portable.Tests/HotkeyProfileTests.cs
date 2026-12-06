using System;
using System.IO;
using LiveSplit.Hotkeys;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class HotkeyProfileTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "hp" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void ThereIsOnlyTheDefaultAtFirst()
    {
        var profiles = new HotkeyProfiles(folder);

        Assert.Equal(["Default"], profiles.Names);
        Assert.Equal("Default", profiles.Current);
        Assert.False(profiles.Delete("Default"));
        Assert.False(profiles.Switch("Nope"));
    }

    [Fact]
    public void ProfilesKeepTheirOwnKeys()
    {
        var profiles = new HotkeyProfiles(folder);
        HotkeyBindings mine = profiles.Load("Default");
        mine.Set(HotkeyAction.Split, "Ctrl + KeyS");
        profiles.Save("Default", mine);

        Assert.True(profiles.Create("Zed", "Default"));
        Assert.True(profiles.Create("alpha", "Default"));
        HotkeyBindings other = profiles.Load("Zed");
        other.Set(HotkeyAction.Split, "KeyQ");
        profiles.Save("Zed", other);
        Assert.True(profiles.Switch("Zed"));

        Assert.Equal(["Default", "alpha", "Zed"], profiles.Names);
        Assert.Equal("Zed", new HotkeyProfiles(folder).Current);
        Assert.Equal("KeyQ", profiles.Load("Zed")[HotkeyAction.Split]);
        Assert.Equal("Ctrl + KeyS", profiles.Load("Default")[HotkeyAction.Split]);
        Assert.Equal("Ctrl + KeyS", profiles.Load("alpha")[HotkeyAction.Split]);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" x")]
    [InlineData("a/b")]
    [InlineData("default")]
    public void NamesMustBeUsable(string name)
    {
        Assert.False(new HotkeyProfiles(folder).CanCreate(name));
    }

    [Fact]
    public void DeletingTheCurrentOneFallsBackToTheDefault()
    {
        var profiles = new HotkeyProfiles(folder);
        profiles.Create("Gone", "Default");
        profiles.Switch("Gone");

        Assert.True(profiles.Delete("Gone"));

        Assert.Equal("Default", profiles.Current);
    }

    [Fact]
    public void SplitsRememberTheirProfile()
    {
        var profiles = new HotkeyProfiles(folder);
        profiles.Create("Mine", "Default");
        profiles.Remember("/a.lss", "Mine");
        profiles.Remember("/b.lss", "Default");
        profiles.Remember("/a.lss", "Mine");

        Assert.Equal("Mine", profiles.For("/a.lss"));
        Assert.Equal("Default", profiles.For("/b.lss"));
        Assert.Null(profiles.For("/c.lss"));
        profiles.Delete("Mine");
        Assert.Null(profiles.For("/a.lss"));
    }
}

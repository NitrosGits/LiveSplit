using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Runtime.InteropServices;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class LayoutTests
{
    private static string Repository()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "LiveSplit.Portable.slnx")))
        {
            directory = directory.Parent;
        }

        return directory.FullName;
    }

    private static string Fixture(string name) => Path.Combine(Repository(), "lib", "livesplit-core", "tests", "layout_files", name);

    private static bool Draws(OriginalLayout layout)
    {
        byte[] pixels = GC.AllocateArray<byte>(layout.Width * layout.Height * 4, pinned: true);
        layout.Render(Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0), layout.Width, layout.Height, true);
        return pixels.Distinct().Count() > 8;
    }

    [Theory]
    [InlineData("All.lsl")]
    [InlineData("dark.lsl")]
    [InlineData("subsplits.lsl")]
    [InlineData("WithBackgroundImage.lsl")]
    public void LayoutsFromWindowsAreDrawn(string name)
    {
        using OriginalLayout layout = OriginalLayout.Load(Fixture(name));
        layout.Follow(RunSession.CreateEmpty());

        Assert.True(Draws(layout));
    }

    [Fact]
    public void TheLayoutFollowsTheTimer()
    {
        RunSession session = RunSession.CreateEmpty();
        RunEditor editor = session.Edit();
        editor.Insert(1);
        session = session.Apply(editor);
        using OriginalLayout layout = OriginalLayout.Load(Fixture("dark.lsl"));
        layout.Follow(session);

        session.Timer.Start();
        session.Timer.Split();
        Assert.Equal((TimerPhase.Running, 1), layout.Following);
        session.Timer.UndoSplit();
        Assert.Equal((TimerPhase.Running, 0), layout.Following);
        session.Timer.Pause();
        Assert.Equal(TimerPhase.Paused, layout.Following.Phase);
        Assert.True(Draws(layout));
        session.Timer.Reset();
        Assert.Equal(TimerPhase.NotRunning, layout.Following.Phase);
    }

    [Fact]
    public void SavingChangesOnlyTheWindowSize()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".lsl");
        File.Copy(Fixture("dark.lsl"), path);
        string before = File.ReadAllText(path);

        using (OriginalLayout layout = OriginalLayout.Load(path))
        {
            layout.Save(path, 333, 444);
        }

        using OriginalLayout saved = OriginalLayout.Load(path);
        Assert.Equal((333, 444), (saved.Width, saved.Height));
        // The writer spells the name of the encoding in lower case, which means the same.
        Assert.Equal(WithoutSize(before).Replace("UTF-8", "utf-8"), WithoutSize(File.ReadAllText(path)));
        Assert.Equal(before, File.ReadAllText(path + ".bak"));
        File.Delete(path);
        File.Delete(path + ".bak");
    }

    private static string WithoutSize(string xml)
        => System.Text.RegularExpressions.Regex.Replace(xml.ReplaceLineEndings("\n"), @"<(Vertical|Horizontal)(Width|Height)>[^<]*<", "<");

    private static JsonElement Field(string state, string section, string text)
        => JsonDocument.Parse(state).RootElement.GetProperty(section).GetProperty("fields").EnumerateArray()
            .First(x => x.GetProperty("text").GetString() == text).GetProperty("value").Clone();

    [Fact]
    public void EditingConvertsTheLayoutAndLeavesTheOriginal()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "mine.lsl");
        File.Copy(Fixture("dark.lsl"), path);
        byte[] original = File.ReadAllBytes(path);

        using (OriginalLayout layout = OriginalLayout.Load(path))
        {
            layout.Follow(RunSession.CreateEmpty());
            layout.BeginEdit();
            Assert.True(layout.IsEditing);
            string state = layout.EditorState();
            Assert.Contains("Title", JsonDocument.Parse(state).RootElement.GetProperty("components").EnumerateArray().Select(x => x.GetString()));

            layout.Add("Timer");
            layout.Select(0);
            // The title's first setting is its background, a gradient.
            layout.SetComponentSetting(0, SettingValues.Gradient("Vertical", [1, 0, 0, 1], [0, 0, 1, 1]));
            layout.SetGeneralSetting(5, SettingValues.Gradient("Plain", [0, 1, 0, 1], null));
            Assert.True(Draws(layout));

            state = layout.EditorState();
            Assert.Equal("Vertical", Field(state, "component_settings", "Background").GetProperty("Gradient").EnumerateObject().First().Name);
            Assert.Equal("Plain", Field(state, "general_settings", "Background").GetProperty("LayoutBackground").EnumerateObject().First().Name);

            Assert.Equal(Path.Combine(folder, "mine.ls1l"), layout.EndEdit(true, 300, 500));
            Assert.False(layout.IsOriginal);
            Assert.False(layout.IsEditing);
        }

        Assert.Equal(original, File.ReadAllBytes(path));
        using OriginalLayout again = OriginalLayout.Load(Path.Combine(folder, "mine.ls1l"));
        Assert.Equal((300, 500), (again.Width, again.Height));
        again.Follow(RunSession.CreateEmpty());
        again.BeginEdit();
        string saved = again.EditorState();
        Assert.Contains("Timer", JsonDocument.Parse(saved).RootElement.GetProperty("components").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("Vertical", Field(saved, "component_settings", "Background").GetProperty("Gradient").EnumerateObject().First().Name);
        again.EndEdit(false, 1, 1);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void CancelingEditingDropsTheChanges()
    {
        using OriginalLayout layout = OriginalLayout.Load(Fixture("dark.lsl"));
        layout.Follow(RunSession.CreateEmpty());
        layout.BeginEdit();
        string before = layout.EditorState();
        layout.Remove();
        layout.Add("Graph");
        Assert.NotEqual(before, layout.EditorState());

        Assert.Null(layout.EndEdit(false, 1, 1));
        Assert.True(layout.IsOriginal);
        layout.BeginEdit();
        Assert.Equal(before, layout.EditorState());
        layout.EndEdit(false, 1, 1);
        Assert.True(Draws(layout));
    }

    [Fact]
    public void ColorsAreReadAndWritten()
    {
        Assert.Equal("#FF8000FF", SettingValues.FormatColor(SettingValues.ParseColor("#ff8000")));
        Assert.Null(SettingValues.ParseColor("#12345"));
        Assert.Equal(0.5f, SettingValues.ParseColor("#00000080")[3], 2);
    }

    [Fact]
    public void LayoutsFollowTheLanguage()
    {
        try
        {
            OriginalLayout.UseLanguage("zh-CN");
            Assert.NotEqual(0, OriginalLayout.Language);
            using OriginalLayout layout = OriginalLayout.Load(Fixture("dark.lsl"));
            layout.Follow(RunSession.CreateEmpty());
            layout.BeginEdit();
            Assert.DoesNotContain("Previous Segment", layout.EditorState());
            layout.EndEdit(false, 1, 1);
            Assert.True(Draws(layout));
        }
        finally
        {
            OriginalLayout.UseLanguage("en-US");
        }

        Assert.Equal(0, OriginalLayout.Language);
    }

    [Fact]
    public void TheWindowsCatalogIsFoundNextToTheApplication()
    {
        LiveSplit.Localization.UiTextCatalog.Initialize(AppContext.BaseDirectory);
        LiveSplit.Localization.AppLanguage chinese = LiveSplit.Localization.UiTextCatalog.FindLanguage("zh-CN");
        Assert.NotNull(chinese);
        Assert.True(LiveSplit.Localization.UiTextCatalog.TryGetTranslation("Edit Layout...", chinese, out string translated));
        Assert.Equal("编辑布局...", translated);
    }

    [Fact]
    public void AFileThatIsNoLayoutIsRefused()
    {
        string path = Path.GetTempFileName();
        File.WriteAllText(path, "[Desktop Entry]");
        Assert.Throws<InvalidDataException>(() => OriginalLayout.Load(path));
        File.Delete(path);
    }
}

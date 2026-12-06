using System;
using System.IO;
using System.Linq;
using System.Threading;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class RunSessionTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(directory, true);

    private static string Fixture(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "LiveSplit.slnx")))
        {
            root = root.Parent;
        }

        return Path.Combine(root.FullName, "lib", "livesplit-core", "tests", "run_files", name);
    }

    [Theory]
    [InlineData("Celeste - Any% (1.2.1.5).lss")]
    [InlineData("livesplit1.6.lss")]
    public void SavingAndReloadingKeepsTheRun(string name)
    {
        RunSession original = RunSession.Load(Fixture(name));
        string path = Path.Combine(directory, name);
        original.Save(path);
        IRun saved = RunSession.Load(path).Run;
        IRun run = original.Run;
        if (name.StartsWith("Celeste"))
        {
            Assert.Contains(run, x => x.Icon != null);
        }

        Assert.Equal(run.GameName, saved.GameName);
        Assert.Equal(run.CategoryName, saved.CategoryName);
        Assert.Equal(run.AttemptCount, saved.AttemptCount);
        Assert.Equal(run.Offset, saved.Offset);
        Assert.Equal(run.AttemptHistory, saved.AttemptHistory);
        Assert.Equal(run.AutoSplitterSettings.InnerXml, saved.AutoSplitterSettings.InnerXml);
        Assert.Equal(run.GameIcon?.Data, saved.GameIcon?.Data);
        Assert.Equal(run.Select(x => x.Name), saved.Select(x => x.Name));
        Assert.Equal(run.Select(x => x.Icon?.Data), saved.Select(x => x.Icon?.Data));
        Assert.Equal(run.Select(x => x.PersonalBestSplitTime), saved.Select(x => x.PersonalBestSplitTime));
        Assert.Equal(run.Select(x => x.BestSegmentTime), saved.Select(x => x.BestSegmentTime));
        Assert.Equal(run.Select(x => x.SegmentHistory.Count), saved.Select(x => x.SegmentHistory.Count));
    }

    [Fact]
    public void IconsSurviveSaving()
    {
        RunSession session = RunSession.Load(Fixture("Celeste - Any% (1.2.1.5).lss"));
        var icon = System.Drawing.Image.FromStream(new MemoryStream([0x89, 0x50, 0x4E, 0x47, 1, 2, 3]));
        session.Run.GameIcon = icon;
        session.Run[0].Icon = icon;
        string path = Path.Combine(directory, "icons.lss");
        session.Save(path);

        IRun saved = RunSession.Load(path).Run;

        Assert.Equal(icon.Data, saved.GameIcon.Data);
        Assert.Equal(icon.Data, saved[0].Icon.Data);
    }

    [Fact]
    public void ResettingWithoutUpdatingKeepsBestTimes()
    {
        RunSession session = RunSession.Load(Fixture("Celeste - Any% (1.2.1.5).lss"));
        Time[] best = [.. session.Run.Select(x => x.BestSegmentTime)];

        session.Timer.Start();
        Thread.Sleep(15);
        session.Timer.Split();
        Assert.True(session.HasNewBestTimes());
        session.Timer.Reset(false);

        Assert.Equal(best, session.Run.Select(x => x.BestSegmentTime));
    }

    [Fact]
    public void PreviousSegmentFollowsTheWindowsComponent()
    {
        RunSession session = RunSession.Load(Fixture("Celeste - Any% (1.2.1.5).lss"));
        Assert.Null(session.PreviousSegment().Delta);

        session.Timer.Start();
        Assert.Null(session.PreviousSegment().Delta);
        Thread.Sleep(15);
        session.Timer.Split();

        (bool isLive, TimeSpan? delta, var color) = session.PreviousSegment();
        Assert.False(isLive);
        Assert.Equal(session.Run[0].SplitTime.RealTime - session.Run[0].PersonalBestSplitTime.RealTime, delta);
        Assert.Equal(session.State.LayoutSettings.BestSegmentColor, color);
    }

    [Fact]
    public void RecentFilesListsNewestFirstWithoutRepeats()
    {
        var recent = new RecentFiles(Path.Combine(directory, "nested", "recent.txt"));
        string a = Path.Combine(directory, "a.lss");
        string b = Path.Combine(directory, "b.lss");

        recent.Add(a);
        recent.Add(b);
        recent.Add(a);

        Assert.Equal([a, b], recent.Load());
    }

    [Fact]
    public void FinishedRunIsRecorded()
    {
        RunSession session = RunSession.Load(Fixture("Celeste - Any% (1.2.1.5).lss"));
        int attempts = session.Run.AttemptCount;
        int history = session.Run.AttemptHistory.Count;

        TimeSpan? oldBest = session.Run[^1].PersonalBestSplitTime.RealTime;
        Assert.False(session.HasNewBestTimes());

        session.Timer.Start();
        for (int i = 0; i < session.Run.Count; i++)
        {
            Thread.Sleep(15);
            session.Timer.Split();
        }

        Assert.Equal(TimerPhase.Ended, session.State.CurrentPhase);
        Assert.True(session.HasNewBestTimes());
        session.Timer.Reset();
        string path = Path.Combine(directory, "finished.lss");
        session.Save(path);
        session.Save(path);

        IRun saved = RunSession.Load(path).Run;
        Assert.Equal(attempts + 1, saved.AttemptCount);
        Assert.Equal(history + 1, saved.AttemptHistory.Count);
        Assert.True(saved[^1].PersonalBestSplitTime.RealTime < oldBest);
        Assert.True(File.Exists(path + ".bak"));
    }
}

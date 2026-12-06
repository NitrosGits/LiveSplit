using System;
using System.IO;
using System.Linq;
using LiveSplit.Model;
using LiveSplit.Model.Comparisons;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class RunEditorTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(directory, true);

    /// <summary>
    /// Three segments with splits at 10, 30 and 60 seconds, from one recorded attempt.
    /// </summary>
    private static RunSession Session()
    {
        RunSession session = RunSession.CreateEmpty();
        RunEditor editor = session.Edit();
        editor.SetName(0, "A");
        editor.Insert(1);
        editor.SetName(1, "B");
        editor.Insert(2);
        editor.SetName(2, "C");
        Assert.True(editor.TrySetSplitTime(0, "10"));
        Assert.True(editor.TrySetSplitTime(1, "30"));
        Assert.True(editor.TrySetSplitTime(2, "1:00"));
        editor.Run.AttemptHistory.Add(new Attempt(1, new Time(TimeSpan.FromSeconds(60)), null, null, null));
        for (int i = 0; i < 3; i++)
        {
            editor.Run[i].SegmentHistory[1] = new Time(TimeSpan.FromSeconds(10 * (i + 1)));
        }

        return session.Apply(editor);
    }

    private static TimeSpan Seconds(int value) => TimeSpan.FromSeconds(value);

    [Fact]
    public void NothingChangesUntilTheEditsAreApplied()
    {
        RunSession session = Session();
        RunEditor editor = session.Edit();
        editor.SetName(0, "Renamed");
        editor.Remove(2);

        Assert.Equal(["A", "B", "C"], session.Run.Select(x => x.Name));
        Assert.Same(session, session.Apply(session.Edit()));
    }

    [Fact]
    public void GeneratedComparisonsFollowTheEditsAndLeaveTheOriginalAlone()
    {
        RunSession session = Session();
        RunEditor editor = session.Edit();
        Assert.True(editor.TrySetBestSegment(0, "5"));
        RunSession edited = session.Apply(editor);

        Assert.Equal(Seconds(5), edited.Run[0].Comparisons[BestSegmentsComparisonGenerator.ComparisonName].RealTime);
        Assert.Equal(Seconds(10), session.Run[0].Comparisons[BestSegmentsComparisonGenerator.ComparisonName].RealTime);
        Assert.True(edited.Run.HasChanged);
    }

    [Fact]
    public void RemovingASegmentGivesItsTimeToTheNextOne()
    {
        RunEditor editor = Session().Edit();

        Assert.True(editor.Remove(0));

        Assert.Equal(Seconds(30), editor.Run[0].BestSegmentTime.RealTime);
        Assert.Equal(Seconds(30), editor.Run[0].SegmentHistory[1].RealTime);
        Assert.Equal(Seconds(30), editor.Run[0].PersonalBestSplitTime.RealTime);
    }

    [Fact]
    public void MovingASegmentThereAndBackRestoresTheTimes()
    {
        RunEditor editor = Session().Edit();

        editor.SwapWithNext(0);
        Assert.Equal(["B", "A", "C"], editor.Run.Select(x => x.Name));
        Assert.Equal(Seconds(20), editor.Run[0].PersonalBestSplitTime.RealTime);
        Assert.Equal(Seconds(30), editor.Run[1].PersonalBestSplitTime.RealTime);

        editor.SwapWithNext(0);
        Assert.Equal(Seconds(10), editor.Run[0].PersonalBestSplitTime.RealTime);
        Assert.Equal(Seconds(20), editor.Run[1].BestSegmentTime.RealTime);
    }

    [Fact]
    public void ChangingASegmentTimeMovesTheLaterSplits()
    {
        RunEditor editor = Session().Edit();

        Assert.True(editor.TrySetSegmentTime(0, "15"));

        Assert.Equal(Seconds(35), editor.Run[1].PersonalBestSplitTime.RealTime);
        Assert.Equal(Seconds(65), editor.Run[2].PersonalBestSplitTime.RealTime);
    }

    [Fact]
    public void BadInputIsRefusedAndTheOnlySegmentStays()
    {
        RunEditor editor = RunSession.CreateEmpty().Edit();

        Assert.False(editor.TrySetSplitTime(0, "soon"));
        Assert.False(editor.TrySetOffset(""));
        Assert.False(editor.TrySetAttemptCount("many"));
        Assert.False(editor.Remove(0));
        Assert.False(editor.Changed);
    }

    [Fact]
    public void EditsSurviveSavingAndReloading()
    {
        RunSession session = Session();
        RunEditor editor = session.Edit();
        editor.GameName = "Game";
        editor.CategoryName = "Any%";
        Assert.True(editor.TrySetOffset("-1.5"));
        Assert.True(editor.TrySetAttemptCount("7"));
        editor.Insert(1);
        editor.SetName(1, "New");
        string path = Path.Combine(directory, "edited.lss");

        session.Apply(editor).Save(path);
        IRun run = RunSession.Load(path).Run;

        Assert.Equal("Game", run.GameName);
        Assert.Equal("Any%", run.CategoryName);
        Assert.Equal(TimeSpan.FromSeconds(-1.5), run.Offset);
        Assert.Equal(7, run.AttemptCount);
        Assert.Equal(["A", "New", "B", "C"], run.Select(x => x.Name));
        Assert.Equal(Seconds(60), run[3].PersonalBestSplitTime.RealTime);
        Assert.Equal(Seconds(30), run[3].SegmentHistory[1].RealTime);
    }
}

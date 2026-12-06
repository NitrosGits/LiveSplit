using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using LiveSplit.Model;
using LiveSplit.Model.RunSavers;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class ShareTests
{
    private static RunSession Session()
    {
        RunSession session = RunSession.CreateEmpty();
        RunEditor editor = session.Edit();
        editor.GameName = "Game";
        editor.CategoryName = "Any%";
        Assert.True(editor.TrySetSplitTime(0, "1:05"));
        return session.Apply(editor);
    }

    [Fact]
    public void AnEmptySplitsFileIsExplained()
    {
        string path = Path.GetTempFileName();
        Assert.Equal("The file is empty.", Assert.Throws<InvalidDataException>(() => RunSession.Load(path)).Message);
        File.Delete(path);
    }

    [Fact]
    public void ALayoutOpenedAsSplitsIsExplained()
    {
        Assert.Contains("Open Layout", Assert.Throws<InvalidDataException>(() => RunSession.Load("any.lsl")).Message);
    }

    [Fact]
    public void PlaceholdersAreFilledIn()
    {
        Assert.Equal("I got a 1:05 in Game - Any%.", ShareText.Format(Session(), ShareText.FinishedDefault));
    }

    [Fact]
    public void AFinishedAttemptCountsWithoutChangingTheRun()
    {
        RunSession session = Session();
        session.Timer.Start();
        session.Timer.Split();

        Assert.Equal("0:00", ShareText.Format(session, "$pb"));
        Assert.Equal(TimeSpan.FromSeconds(65), session.Run[0].PersonalBestSplitTime.RealTime);
        Assert.Equal(TimerPhase.Ended, session.State.CurrentPhase);
    }

    [Fact]
    public void ExcelExportWritesAWorkbook()
    {
        using var stream = new MemoryStream();
        new ExcelRunSaver().Save(Session().Run, stream);

        using var archive = new ZipArchive(new MemoryStream(stream.ToArray()));
        Assert.Contains(archive.Entries, x => x.FullName.Contains("workbook.xml", StringComparison.OrdinalIgnoreCase));
        Assert.True(archive.Entries.Count(x => x.FullName.Contains("worksheets/", StringComparison.OrdinalIgnoreCase)) >= 1);
    }
}

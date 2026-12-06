using System;
using System.IO;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class VideoTests
{
    [Theory]
    [InlineData("1.00", 1)]
    [InlineData("2:46.00", 166)]
    [InlineData("1:00:00", 3600)]
    [InlineData("-5.5", -5.5)]
    [InlineData("7,5", 7.5)]
    [InlineData("", 0)]
    public void OffsetsAreReadLikeTheComponentDoes(string text, double seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), OriginalLayout.ParseOffset(text));
    }

    [Fact]
    public void ALayoutKeepsAPlaceForTheVideoAndFindsIt()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".lsl");
        File.WriteAllText(path, """
            <?xml version="1.0" encoding="UTF-8"?>
            <Layout><Mode>Vertical</Mode><VerticalWidth>300</VerticalWidth><VerticalHeight>400</VerticalHeight><Components>
              <Component><Path>LiveSplit.Timer.dll</Path><Settings /></Component>
              <Component><Path>LiveSplit.Video.dll</Path><Settings><VideoPath>D:\v\pb.mp4</VideoPath><Offset>2:00.50</Offset><Height>150</Height><Width>150</Width></Settings></Component>
            </Components></Layout>
            """);
        try
        {
            using OriginalLayout layout = OriginalLayout.Load(path);
            layout.Follow(RunSession.CreateEmpty());

            layout.VideoSlots(300, 400);

            Assert.Empty(layout.Missing);
            OriginalLayout.VideoRow video = Assert.Single(layout.Videos);
            Assert.Equal(@"D:\v\pb.mp4", video.Path);
            Assert.Equal(TimeSpan.FromSeconds(120.5), video.Offset);
            Assert.True(video.Slot.Width >= 290 && video.Slot.Height > 50, video.Slot.ToString());
            // It is below the timer, which is drawn at the top.
            Assert.True(video.Slot.Y > 50, video.Slot.ToString());
            Assert.True(video.Slot.Y + video.Slot.Height <= 400);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

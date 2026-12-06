using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class WorldRecordTests
{
    private sealed class Fake : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string url = request.RequestUri.AbsolutePath;
            string body = url switch
            {
                "/api/v1/games" => """{"data":[{"id":"g1","names":{"international":"Other"}},{"id":"g2","names":{"international":"Celeste"}}]}""",
                "/api/v1/games/g2/categories" => """{"data":[{"id":"c0","name":"Any%","type":"per-level"},{"id":"c1","name":"any%","type":"per-game"}]}""",
                "/api/v1/leaderboards/g2/category/c1" => """
                    {"data":{"players":{"data":[{"id":"u1","names":{"international":"Ann"}},{"rel":"guest","name":"Bob"}]},
                    "runs":[{"place":1,"run":{"players":[{"rel":"user","id":"u1"},{"rel":"guest","name":"Bob"}],"times":{"primary_t":65.5}}},
                            {"place":1,"run":{"players":[{"rel":"user","id":"u1"}],"times":{"primary_t":65.5}}}]}}
                    """,
                _ => null,
            };
            return Task.FromResult(body == null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task TheBestTimeOfTheRightCategoryIsFound()
    {
        var records = new WorldRecords(new HttpClient(new Fake()));

        WorldRecord record = await records.Fetch("celeste", "ANY%");

        Assert.Equal(TimeSpan.FromSeconds(65.5), record.Time);
        Assert.Equal("Ann & Bob, Ann", record.Runners);
        Assert.Equal(2, record.Ties);
    }

    [Fact]
    public async Task AnUnknownGameHasNoRecord()
    {
        Assert.Null(await new WorldRecords(new HttpClient(new Fake())).Fetch("Nothing", "Any%"));
    }

    [Theory]
    [InlineData(65.5, "1:05.5")]
    [InlineData(24 * 60 + 44.083, "24:44.083")]
    [InlineData(3661, "1:01:01")]
    [InlineData(59, "0:59")]
    public void TimesShowMillisecondsOnlyWhenThereAre(double seconds, string expected)
    {
        Assert.Equal(expected, WorldRecords.Format(TimeSpan.FromSeconds(seconds)));
    }
}

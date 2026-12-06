using System.Linq;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class SpeedrunComSubmissionTests
{
    private sealed class Fake(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<(string Method, string Url, string Body, string Key)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string body = request.Content == null ? null : await request.Content.ReadAsStringAsync(token);
            string key = request.Headers.TryGetValues("X-API-Key", out IEnumerable<string> keys) ? string.Join(",", keys) : null;
            Seen.Add((request.Method.Method, request.RequestUri.AbsoluteUri, body, key));
            (HttpStatusCode status, string text) = answer(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(text) };
        }
    }

    private const string Games = """{"data":[{"id":"g1","names":{"international":"Other"}},{"id":"g2","names":{"international":"Super Test"}}]}""";
    private const string Game = """
        {"data":{"id":"g2","names":{"international":"Super Test"},"released":2001,
        "ruleset":{"require-video":true,"emulators-allowed":true,"run-times":["realtime","ingame"]},
        "platforms":{"data":[{"id":"p1","name":"SNES"}]},"regions":{"data":[{"id":"r1","name":"USA"}]}}}
        """;
    private const string Categories = """
        {"data":[{"id":"c0","type":"per-level","name":"Any%","players":{"type":"exactly","value":1}},
        {"id":"c1","type":"per-game","name":"Any%","players":{"type":"exactly","value":1}}]}
        """;
    private const string Variables = """
        {"data":[
        {"id":"v1","name":"Glitches","mandatory":true,"user-defined":false,"scope":{"type":"full-game"},"category":null,
         "values":{"values":{"a":{"label":"Glitchless"},"b":{"label":"Glitched"}}}},
        {"id":"v2","name":"Level","mandatory":false,"user-defined":false,"scope":{"type":"single-level"},"category":null,"values":{"values":{}}},
        {"id":"v3","name":"Other category","mandatory":true,"user-defined":false,"scope":{"type":"global"},"category":"c9","values":{"values":{}}},
        {"id":"v4","name":"Version","mandatory":false,"user-defined":true,"scope":{"type":"global"},"category":"c1","values":{"values":{}}}]}
        """;

    private static (HttpStatusCode, string) Site(HttpRequestMessage request, string body)
    {
        string path = request.RequestUri.AbsolutePath;
        return path switch
        {
            "/api/v1/games" => (HttpStatusCode.OK, Games),
            "/api/v1/games/g2" => (HttpStatusCode.OK, Game),
            "/api/v1/games/g2/categories" => (HttpStatusCode.OK, Categories),
            "/api/v1/categories/c1/variables" => (HttpStatusCode.OK, Variables),
            "/api/v1/runs" => (HttpStatusCode.Created, """{"data":{"weblink":"https://www.speedrun.com/run/abc"}}"""),
            _ => (HttpStatusCode.NotFound, "{}"),
        };
    }

    private static async Task<SrcGame> Found(Fake fake)
    {
        return await new SpeedrunComSubmission(new HttpClient(fake)).Find("super test", "any%");
    }

    [Fact]
    public async Task TheGameAndCategoryAreFoundByName()
    {
        SrcGame game = await Found(new Fake(Site));

        Assert.Equal("g2", game.Id);
        Assert.Equal("c1", game.Category.Id);
        Assert.True(game.RequiresVideo);
        Assert.Equal(["realtime", "ingame"], game.TimingMethods);
        Assert.Equal([new SrcChoice("p1", "SNES")], game.Platforms);
        Assert.Equal([new SrcChoice("r1", "USA")], game.Regions);
        // Only the variables of the whole run in this category are left.
        Assert.Equal(["v1", "v4"], game.Variables.Select(x => x.Id));
        Assert.Equal(["Glitchless", "Glitched"], game.Variables[0].Values.Select(x => x.Name));
        Assert.True(game.Variables[1].UserDefined);
    }

    [Fact]
    public async Task AnUnknownGameOrCategoryIsNoCategory()
    {
        var fake = new Fake(Site);
        var submission = new SpeedrunComSubmission(new HttpClient(fake));

        Assert.Null(await submission.Find("Nothing", "Any%"));
        Assert.Null((await submission.Find("Super Test", "100%")).Category);
    }

    private static SrcRun Run(SrcGame game)
    {
        var run = new SrcRun
        {
            PlatformId = "p1",
            RealTime = TimeSpan.FromSeconds(61.5),
            GameTime = TimeSpan.FromSeconds(60),
            RealTimeWithoutLoads = TimeSpan.FromSeconds(59),
            Date = new DateTime(2020, 5, 6),
            Video = "https://youtu.be/x",
            Comment = "hi",
            Emulated = true,
        };
        run.Variables["v1"] = "a";
        return run;
    }

    [Fact]
    public async Task ARunIsCheckedBeforeItIsSent()
    {
        SrcGame game = await Found(new Fake(Site));
        SrcRun run = Run(game);
        Assert.Null(SpeedrunComSubmission.Check(game, run, new DateTime(2021, 1, 1)));

        run.Video = "";
        Assert.Null(SpeedrunComSubmission.Check(game, run, new DateTime(2021, 1, 1)));
        run.Date = new DateTime(2000, 1, 1);
        Assert.Contains("release", SpeedrunComSubmission.Check(game, run, new DateTime(2021, 1, 1)));
        run.Date = new DateTime(2022, 1, 1);
        Assert.Contains("future", SpeedrunComSubmission.Check(game, run, new DateTime(2021, 1, 1)));
        run.Date = new DateTime(2020, 1, 1);
        run.Variables.Remove("v1");
        Assert.Contains("Glitches", SpeedrunComSubmission.Check(game, run, new DateTime(2021, 1, 1)));
        run.Variables["v1"] = "a";
        run.PlatformId = null;
        Assert.Contains("platform", SpeedrunComSubmission.Check(game, run, new DateTime(2021, 1, 1)));
        run.PlatformId = "p1";
        run.RealTime = null;
        Assert.Contains("Real Time", SpeedrunComSubmission.Check(game, run, new DateTime(2021, 1, 1)));
    }

    [Fact]
    public async Task TheRunIsSentWithTheTimesTheGameUses()
    {
        var fake = new Fake(Site);
        SrcGame game = await Found(fake);
        SrcRun run = Run(game);
        run.Variables["v4"] = "1.0";
        run.RegionId = "r1";

        string address = await new SpeedrunComSubmission(new HttpClient(fake)).Submit("secret", game, run);

        Assert.Equal("https://www.speedrun.com/run/abc", address);
        (string method, _, string body, string key) = fake.Seen[^1];
        Assert.Equal("POST", method);
        Assert.Equal("secret", key);
        JsonNode sent = JsonNode.Parse(body)["run"];
        Assert.Equal("c1", (string)sent["category"]);
        Assert.Equal("2020-05-06", (string)sent["date"]);
        Assert.False((bool)sent["verified"]);
        Assert.True((bool)sent["emulated"]);
        Assert.Equal("r1", (string)sent["region"]);
        Assert.Equal(61.5, (double)sent["times"]["realtime"]);
        Assert.Equal(60, (double)sent["times"]["ingame"]);
        // The game does not use the time without loads.
        Assert.Null(sent["times"]["realtime_noloads"]);
        Assert.Equal("pre-defined", (string)sent["variables"]["v1"]["type"]);
        Assert.Equal("a", (string)sent["variables"]["v1"]["value"]);
        Assert.Equal("user-defined", (string)sent["variables"]["v4"]["type"]);
    }

    [Fact]
    public async Task WhatTheSiteSaysIsReported()
    {
        var fake = new Fake((request, body) => request.RequestUri.AbsolutePath == "/api/v1/runs"
            ? (HttpStatusCode.BadRequest, """{"status":400,"message":"bad","errors":["Video is not allowed.","Date is wrong."]}""")
            : Site(request, body));
        SrcGame game = await Found(fake);

        var thrown = await Assert.ThrowsAsync<SpeedrunComException>(() => new SpeedrunComSubmission(new HttpClient(fake)).Submit("k", game, Run(game)));

        Assert.Equal("Video is not allowed.\nDate is wrong.", thrown.Message);
        Assert.False(thrown.NotSignedIn);
        var rejected = new Fake((r, b) => (HttpStatusCode.Unauthorized, """{"message":"Invalid API key"}"""));
        var denied = await Assert.ThrowsAsync<SpeedrunComException>(() => new SpeedrunComSubmission(new HttpClient(rejected)).Submit("k", game, Run(game)));
        Assert.True(denied.NotSignedIn);
    }
}

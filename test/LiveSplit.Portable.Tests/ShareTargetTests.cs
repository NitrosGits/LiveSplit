using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class ShareTargetTests
{
    private sealed record Seen(HttpMethod Method, string Url, string Authorization, string Body);

    private sealed class Script(Func<Uri, string> answer) : HttpMessageHandler
    {
        public readonly List<Seen> Requests = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(token);
            Requests.Add(new Seen(request.Method, request.RequestUri.ToString(), request.Headers.Authorization?.ToString(), body));
            string reply = answer(request.RequestUri);
            return reply == null
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(reply) };
        }
    }

    [Fact]
    public async Task ImgurGetsThePictureWithTheIdentifierOfLiveSplit()
    {
        var script = new Script(_ => """{"data":{"id":"abc123"}}""");

        string address = await new ImgurShare(new HttpClient(script)).Upload([1, 2, 3], "1:00 in Game", "it went well");

        Assert.Equal("https://imgur.com/abc123", address);
        Seen seen = Assert.Single(script.Requests);
        Assert.StartsWith("Client-ID ", seen.Authorization);
        Assert.Contains("1:00 in Game", seen.Body);
        Assert.Contains("splits.png", seen.Body);
    }

    [Fact]
    public async Task BlueskySignsInUploadsAndPostsWithTheTextEscaped()
    {
        var script = new Script(url => url.AbsolutePath switch
        {
            "/xrpc/com.atproto.server.createSession" => """{"did":"did:plc:me","accessJwt":"jwt"}""",
            "/xrpc/com.atproto.repo.uploadBlob" => """{"blob":{"$type":"blob","ref":{"$link":"x"},"size":3}}""",
            _ => """{"uri":"at://did:plc:me/app.bsky.feed.post/3kabc"}""",
        });

        string address = await new BlueskyShare(new HttpClient(script)).Post("me.bsky.social", "pass", "I got \"a\" PB\nnice", [1, 2, 3]);

        Assert.Equal("https://bsky.app/profile/did:plc:me/post/3kabc", address);
        Assert.Equal(
            ["/xrpc/com.atproto.server.createSession", "/xrpc/com.atproto.repo.uploadBlob", "/xrpc/com.atproto.repo.createRecord"],
            script.Requests.Select(x => new Uri(x.Url).AbsolutePath));
        Assert.Null(script.Requests[0].Authorization);
        Assert.Equal("Bearer jwt", script.Requests[2].Authorization);
        JsonNode post = JsonNode.Parse(script.Requests[2].Body);
        Assert.Equal("I got \"a\" PB\nnice", (string)post["record"]["text"]);
        Assert.Equal("did:plc:me", (string)post["repo"]);
        Assert.Equal(3, (int)post["record"]["embed"]["images"][0]["image"]["size"]);
    }

    [Fact]
    public async Task BlueskyRefusesWhatIsTooLongAndWhatIsNotAccepted()
    {
        var bluesky = new BlueskyShare(new HttpClient(new Script(_ => null)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => bluesky.Post("a", "b", new string('x', 301), [1]));
        InvalidOperationException problem = await Assert.ThrowsAsync<InvalidOperationException>(() => bluesky.Post("a", "b", "hi", [1]));
        Assert.Contains("app password", problem.Message);
    }

    [Theory]
    [InlineData("http://livesplit.org/twitch/#access_token=abc123&scope=channel%3Amanage%3Abroadcast&token_type=bearer", "abc123")]
    [InlineData("  abc123 ", "abc123")]
    [InlineData("not a token", null)]
    public void TheTokenIsTakenFromTheAddressTwitchEndsAt(string text, string expected)
    {
        Assert.Equal(expected, TwitchShare.TokenFrom(text));
    }

    [Fact]
    public async Task TwitchChecksTheTokenFindsTheGameExactlyAndSetsTheStream()
    {
        var script = new Script(url => url.AbsolutePath switch
        {
            "/oauth2/validate" => """{"login":"me","user_id":"42"}""",
            "/helix/search/categories" => """{"data":[{"name":"Celeste 64","id":"1"},{"name":"Celeste","id":"2"}]}""",
            _ => "{}",
        });
        var twitch = new TwitchShare(new HttpClient(script));

        (string Login, string Id)? who = await twitch.Check("tok");
        (string Name, string Id)? game = await twitch.FindGame("tok", "Celeste");
        (string Name, string Id)? none = await twitch.FindGame("tok", "Nope");
        await twitch.SetStream("tok", "42", "A \"run\"", game?.Id);

        Assert.Equal(("me", "42"), who);
        Assert.Equal(("Celeste", "2"), game);
        Assert.Null(none);
        Seen patch = script.Requests.Last();
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Contains("broadcaster_id=42", patch.Url);
        Assert.Equal("Bearer tok", patch.Authorization);
        JsonNode body = JsonNode.Parse(patch.Body);
        Assert.Equal("A \"run\"", (string)body["title"]);
        Assert.Equal("2", (string)body["game_id"]);
    }

    [Fact]
    public async Task ATokenTwitchRejectsIsNotUsed()
    {
        var twitch = new TwitchShare(new HttpClient(new Script(_ => null)));

        Assert.Null(await twitch.Check("bad"));
    }
}

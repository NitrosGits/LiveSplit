// The places of the Windows share dialog that take a post or a picture: Imgur, Bluesky and Twitch.
// Passwords and tokens are only ever held in memory, here as arguments.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace LiveSplit.Model;

/// <summary>Uploads a picture anonymously. It is public to anyone with the link.</summary>
public sealed class ImgurShare
{
    // The identifier of LiveSplit on Imgur, from its source.
    private const string ClientId = "63e6ae2de8601ef";
    private readonly HttpClient client;
    private readonly Uri address;

    public ImgurShare(HttpClient client = null, Uri address = null)
    {
        this.client = client ?? new HttpClient();
        this.address = address ?? new Uri("https://api.imgur.com/3/image");
    }

    /// <summary>The address of the page of the picture.</summary>
    public async Task<string> Upload(byte[] png, string title, string description)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(title), "title" },
            { new StringContent(description), "description" },
        };
        var image = new ByteArrayContent(png);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(image, "image", "splits.png");
        using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Client-ID", ClientId);
        using HttpResponseMessage response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        JsonNode answer = JsonNode.Parse(await response.Content.ReadAsStringAsync());
        return "https://imgur.com/" + (string)answer["data"]["id"];
    }

    /// <summary>What the picture is called: the personal best in the game and category.</summary>
    public static string TitleOf(RunSession session)
    {
        TimingMethod method = session.State.CurrentTimingMethod;
        IRun run = session.Run;
        string time = new TimeFormatters.RegularTimeFormatter(TimeFormatters.TimeAccuracy.Seconds).Format(run[^1].PersonalBestSplitTime[method]);
        string name = string.Join(" - ", new[] { run.GameName, run.CategoryName }.Where(x => !string.IsNullOrEmpty(x)));
        return name.Length == 0 ? time : $"{time} in {name}";
    }
}

/// <summary>Posts text with a picture, signing in with a handle and an app password made for the purpose.</summary>
public sealed class BlueskyShare
{
    public const int MaxLength = 300;
    private readonly HttpClient client;
    private readonly Uri server;

    public BlueskyShare(HttpClient client = null, Uri server = null)
    {
        this.client = client ?? new HttpClient();
        this.server = server ?? new Uri("https://bsky.social/");
    }

    /// <returns>The address of the post.</returns>
    public async Task<string> Post(string handle, string appPassword, string text, byte[] png)
    {
        if (text.Length > MaxLength)
        {
            throw new InvalidOperationException($"A post can have {MaxLength} characters, and this one has {text.Length}.");
        }

        JsonNode session = await Send("xrpc/com.atproto.server.createSession", new JsonObject { ["identifier"] = handle, ["password"] = appPassword }, null);
        string did = (string)session["did"], token = (string)session["accessJwt"];

        JsonNode blob = await Send("xrpc/com.atproto.repo.uploadBlob", null, token, png);
        var record = new JsonObject
        {
            ["$type"] = "app.bsky.feed.post",
            ["text"] = text,
            ["createdAt"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            ["embed"] = new JsonObject
            {
                ["$type"] = "app.bsky.embed.images",
                ["images"] = new JsonArray(new JsonObject { ["alt"] = "Image of this user's current splits.", ["image"] = blob["blob"].DeepClone() }),
            },
        };
        JsonNode created = await Send("xrpc/com.atproto.repo.createRecord",
            new JsonObject { ["repo"] = did, ["collection"] = "app.bsky.feed.post", ["record"] = record }, token);
        string id = ((string)created["uri"] ?? "").Split('/').Last();
        return $"https://bsky.app/profile/{did}/post/{id}";
    }

    private async Task<JsonNode> Send(string path, JsonObject json, string token, byte[] image = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(server, path));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (token != null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (image != null)
        {
            request.Content = new ByteArrayContent(image);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        }
        else
        {
            request.Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await client.SendAsync(request);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            throw new InvalidOperationException("Bluesky did not accept the handle and app password.");
        }

        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync());
    }
}

/// <summary>Sets the title and game of the stream of the person who signed in.</summary>
public sealed class TwitchShare
{
    // The identifier of LiveSplit on Twitch, from its source, and the page it sends people on to afterwards.
    private const string ClientId = "lkz3x9qaxaeujde1tvq21r8d7cdr40x";
    private const string RedirectUrl = "http://livesplit.org/twitch/";
    private readonly HttpClient client;
    private readonly Uri api;
    private readonly Uri validate;

    public TwitchShare(HttpClient client = null, Uri api = null, Uri validate = null)
    {
        this.client = client ?? new HttpClient();
        this.api = api ?? new Uri("https://api.twitch.tv/helix/");
        this.validate = validate ?? new Uri("https://id.twitch.tv/oauth2/validate");
    }

    /// <summary>Where to send the person to give LiveSplit the right to change their stream.</summary>
    public static Uri AuthorizeAddress { get; } = new(
        $"https://id.twitch.tv/oauth2/authorize?response_type=token&client_id={ClientId}&redirect_uri={RedirectUrl}&scope=channel:manage:broadcast");

    /// <summary>The token in the address Twitch ends up at, or in the token alone.</summary>
    public static string TokenFrom(string text)
    {
        text = (text ?? "").Trim();
        Match match = Regex.Match(text, @"access_token=(\w+)");
        return match.Success ? match.Groups[1].Value : Regex.IsMatch(text, @"^\w+$") ? text : null;
    }

    /// <returns>The login and the id of the channel the token belongs to, or null when it is not valid.</returns>
    public async Task<(string Login, string Id)?> Check(string token)
    {
        using HttpRequestMessage request = Request(HttpMethod.Get, validate, token);
        using HttpResponseMessage response = await client.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        JsonNode info = JsonNode.Parse(await response.Content.ReadAsStringAsync());
        return ((string)info["login"], (string)info["user_id"]);
    }

    /// <summary>The category whose name is the game, or null when Twitch has none by that name.</summary>
    public async Task<(string Name, string Id)?> FindGame(string token, string name)
    {
        using HttpRequestMessage request = Request(HttpMethod.Get, new Uri(api, "search/categories?query=" + Uri.EscapeDataString(name)), token);
        using HttpResponseMessage response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        JsonNode found = JsonNode.Parse(await response.Content.ReadAsStringAsync());
        foreach (JsonNode game in found["data"]?.AsArray() ?? [])
        {
            if (string.Equals((string)game["name"], name, StringComparison.Ordinal))
            {
                return ((string)game["name"], (string)game["id"]);
            }
        }

        return null;
    }

    public async Task SetStream(string token, string channelId, string title, string gameId)
    {
        var body = new JsonObject { ["title"] = title };
        if (gameId != null)
        {
            body["game_id"] = gameId;
        }

        using HttpRequestMessage request = Request(HttpMethod.Patch, new Uri(api, "channels?broadcaster_id=" + Uri.EscapeDataString(channelId)), token);
        request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }

    private static HttpRequestMessage Request(HttpMethod method, Uri address, string token)
    {
        var request = new HttpRequestMessage(method, address);
        request.Headers.Add("Client-ID", ClientId);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }
}

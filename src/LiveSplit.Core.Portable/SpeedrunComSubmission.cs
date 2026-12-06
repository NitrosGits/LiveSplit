// Submitting a run to speedrun.com, with the REST API (version 1) instead of the library of the Windows version.
// The API key is only ever held in memory, here as an argument.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace LiveSplit.Model;

public sealed record SrcChoice(string Id, string Name);

/// <param name="UserDefined">Whether the value is typed in, not chosen.</param>
public sealed record SrcVariable(string Id, string Name, bool Mandatory, bool UserDefined, IReadOnlyList<SrcChoice> Values);

/// <summary>What speedrun.com knows about a game and a category of it, that a submission needs.</summary>
public sealed class SrcGame
{
    public string Id { get; init; }
    public string Name { get; init; }
    public int? Released { get; init; }
    public bool RequiresVideo { get; init; }
    public bool EmulatorsAllowed { get; init; }
    /// <summary>"realtime", "realtime_noloads" and "ingame".</summary>
    public IReadOnlyList<string> TimingMethods { get; init; } = [];
    public IReadOnlyList<SrcChoice> Platforms { get; init; } = [];
    public IReadOnlyList<SrcChoice> Regions { get; init; } = [];
    public SrcChoice Category { get; init; }
    /// <summary>Whether the category is for a team, which cannot be submitted for.</summary>
    public bool ForSeveralPlayers { get; init; }
    public IReadOnlyList<SrcVariable> Variables { get; init; } = [];
}

/// <summary>What is submitted. Variables map the id of a variable to the id of its value, or the text of a typed one.</summary>
public sealed class SrcRun
{
    public string PlatformId { get; set; }
    public string RegionId { get; set; }
    public bool Emulated { get; set; }
    public TimeSpan? RealTime { get; set; }
    public TimeSpan? RealTimeWithoutLoads { get; set; }
    public TimeSpan? GameTime { get; set; }
    public DateTime Date { get; set; }
    public string Video { get; set; }
    public string Comment { get; set; }
    public Dictionary<string, string> Variables { get; } = [];
}

public sealed class SpeedrunComSubmission
{
    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly HttpClient client;
    private readonly string api;

    public SpeedrunComSubmission(HttpClient client = null, string api = "https://www.speedrun.com/api/v1/")
    {
        this.client = client ?? Shared;
        this.api = api;
        this.client.DefaultRequestHeaders.UserAgent.TryParseAdd("LiveSplit-port");
    }

    /// <summary>The game and category found by name, or null if there is no such game. The category is null if the game has none by that name.</summary>
    public async Task<SrcGame> Find(string game, string category)
    {
        using JsonDocument games = await Get($"games?name={Uri.EscapeDataString(game)}&max=20");
        string id = games.RootElement.GetProperty("data").EnumerateArray()
            .Where(x => string.Equals(x.GetProperty("names").GetProperty("international").GetString(), game, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.GetProperty("id").GetString()).FirstOrDefault();
        if (id == null)
        {
            return null;
        }

        using JsonDocument details = await Get($"games/{id}?embed=platforms,regions");
        JsonElement data = details.RootElement.GetProperty("data");
        JsonElement rules = data.GetProperty("ruleset");
        using JsonDocument categories = await Get($"games/{id}/categories");
        JsonElement found = categories.RootElement.GetProperty("data").EnumerateArray()
            .Where(x => x.GetProperty("type").GetString() == "per-game"
                && string.Equals(x.GetProperty("name").GetString(), category, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Clone()).FirstOrDefault();
        SrcChoice chosen = null;
        bool several = false;
        var variables = new List<SrcVariable>();
        if (found.ValueKind == JsonValueKind.Object)
        {
            chosen = new SrcChoice(found.GetProperty("id").GetString(), found.GetProperty("name").GetString());
            JsonElement players = found.GetProperty("players");
            several = players.GetProperty("type").GetString() == "exactly" && players.GetProperty("value").GetInt32() > 1;
            using JsonDocument all = await Get($"categories/{chosen.Id}/variables");
            foreach (JsonElement variable in all.RootElement.GetProperty("data").EnumerateArray())
            {
                // Only what is for the whole run, in this category or in all of them.
                string scope = variable.GetProperty("scope").GetProperty("type").GetString();
                string only = variable.GetProperty("category").ValueKind == JsonValueKind.String ? variable.GetProperty("category").GetString() : null;
                if (scope is not ("global" or "full-game") || (only != null && only != chosen.Id))
                {
                    continue;
                }

                bool typed = variable.TryGetProperty("user-defined", out JsonElement user) && user.GetBoolean();
                variables.Add(new SrcVariable(variable.GetProperty("id").GetString(), variable.GetProperty("name").GetString(),
                    variable.GetProperty("mandatory").GetBoolean(), typed,
                    typed ? [] : variable.GetProperty("values").GetProperty("values").EnumerateObject()
                        .Select(x => new SrcChoice(x.Name, x.Value.GetProperty("label").GetString())).ToList()));
            }
        }

        return new SrcGame
        {
            Id = id,
            Name = data.GetProperty("names").GetProperty("international").GetString(),
            Released = data.TryGetProperty("released", out JsonElement year) && year.ValueKind == JsonValueKind.Number ? year.GetInt32() : null,
            RequiresVideo = rules.GetProperty("require-video").GetBoolean(),
            EmulatorsAllowed = rules.GetProperty("emulators-allowed").GetBoolean(),
            TimingMethods = rules.GetProperty("run-times").EnumerateArray().Select(x => x.GetString()).ToList(),
            Platforms = Choices(data, "platforms"),
            Regions = Choices(data, "regions"),
            Category = chosen,
            ForSeveralPlayers = several,
            Variables = variables,
        };
    }

    private static List<SrcChoice> Choices(JsonElement game, string name)
    {
        JsonElement list = game.GetProperty(name);
        return list.ValueKind == JsonValueKind.Object && list.TryGetProperty("data", out JsonElement data)
            ? data.EnumerateArray().Select(x => new SrcChoice(x.GetProperty("id").GetString(), x.GetProperty("name").GetString())).ToList()
            : [];
    }

    /// <summary>Why the run cannot be submitted, or null.</summary>
    public static string Check(SrcGame game, SrcRun run, DateTime today)
    {
        if (game.Category == null)
        {
            return "The category could not be found on speedrun.com.";
        }

        if (game.ForSeveralPlayers)
        {
            return "Submitting runs for more than the currently authenticated user is not implemented yet.";
        }

        if (run.PlatformId == null)
        {
            return "You need to specify the platform of the game.";
        }

        if (run.RealTime == null)
        {
            return "You can't submit a run without a Real Time.";
        }

        // A missing video is left to the site, as moderators may submit without.
        if (run.Date.Date > today.Date)
        {
            return "The date of the run can't be in the future.";
        }

        if (game.Released is { } year && run.Date.Year < year)
        {
            return "The date of the run can't be before the release date of the game.";
        }

        foreach (SrcVariable variable in game.Variables.Where(x => x.Mandatory))
        {
            if (string.IsNullOrWhiteSpace(run.Variables.GetValueOrDefault(variable.Id)))
            {
                return $"You need to specify a value for the variable \"{variable.Name}\".";
            }
        }

        return null;
    }

    public static JsonObject Body(SrcGame game, SrcRun run)
    {
        var times = new JsonObject();
        if (game.TimingMethods.Contains("realtime") && run.RealTime is { } real)
        {
            times["realtime"] = real.TotalSeconds;
        }

        if (game.TimingMethods.Contains("realtime_noloads") && run.RealTimeWithoutLoads is { } noLoads)
        {
            times["realtime_noloads"] = noLoads.TotalSeconds;
        }

        if (game.TimingMethods.Contains("ingame") && run.GameTime is { } ingame)
        {
            times["ingame"] = ingame.TotalSeconds;
        }

        var variables = new JsonObject();
        foreach (SrcVariable variable in game.Variables)
        {
            if (run.Variables.GetValueOrDefault(variable.Id) is { Length: > 0 } value)
            {
                variables[variable.Id] = new JsonObject
                {
                    ["type"] = variable.UserDefined ? "user-defined" : "pre-defined",
                    ["value"] = value,
                };
            }
        }

        var body = new JsonObject
        {
            ["category"] = game.Category.Id,
            ["platform"] = run.PlatformId,
            ["verified"] = false,
            ["times"] = times,
            ["date"] = run.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["emulated"] = game.EmulatorsAllowed && run.Emulated,
            ["variables"] = variables,
        };
        if (run.RegionId != null)
        {
            body["region"] = run.RegionId;
        }

        if (!string.IsNullOrWhiteSpace(run.Video))
        {
            body["video"] = run.Video.Trim();
        }

        if (!string.IsNullOrWhiteSpace(run.Comment))
        {
            body["comment"] = run.Comment;
        }

        return new JsonObject { ["run"] = body };
    }

    /// <returns>The address of the run on speedrun.com. Failure of the site is an exception, with what it said.</returns>
    public async Task<string> Submit(string apiKey, SrcGame game, SrcRun run)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, api + "runs")
        {
            Content = new StringContent(Body(game, run).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-API-Key", apiKey);
        using HttpResponseMessage response = await client.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            throw new SpeedrunComException(response.StatusCode, Reason(text) ?? response.ReasonPhrase);
        }

        return (string)JsonNode.Parse(text)["data"]["weblink"];
    }

    private static string Reason(string text)
    {
        try
        {
            JsonNode error = JsonNode.Parse(text);
            string[] details = error["errors"]?.AsArray().Select(x => (string)x).ToArray() ?? [];
            return details.Length > 0 ? string.Join("\n", details) : (string)error["message"];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private async Task<JsonDocument> Get(string path)
    {
        using HttpResponseMessage response = await client.GetAsync(api + path);
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
    }
}

/// <summary>Speedrun.com turned the submission down.</summary>
public sealed class SpeedrunComException(HttpStatusCode status, string message) : Exception(message)
{
    /// <summary>Whether the API key was not accepted.</summary>
    public bool NotSignedIn => status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
}

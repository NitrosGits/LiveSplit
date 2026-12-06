// Looks up the world record of a game and category on speedrun.com, for the World Record row of a layout.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace LiveSplit.Model;

/// <summary>What speedrun.com has as the best time.</summary>
public sealed record WorldRecord(TimeSpan Time, string Runners, int Ties);

public sealed class WorldRecords
{
    private static readonly HttpClient Shared = new() { Timeout = TimeSpan.FromSeconds(20) };
    private const string Api = "https://www.speedrun.com/api/v1/";
    private static readonly TimeSpan Refresh = TimeSpan.FromMinutes(5);

    private readonly HttpClient client;
    private string asked;
    private DateTime askedAt;
    private bool loading;
    private WorldRecord found;

    public WorldRecords(HttpClient client = null)
    {
        this.client = client ?? Shared;
        this.client.DefaultRequestHeaders.UserAgent.TryParseAdd("LiveSplit-port");
    }

    /// <summary>The best time of the category, or null when the game or category is not on speedrun.com.</summary>
    public async Task<WorldRecord> Fetch(string game, string category)
    {
        using JsonDocument games = await Get($"games?name={Uri.EscapeDataString(game)}&max=20");
        JsonElement gameFound = default;
        bool any = false;
        foreach (JsonElement candidate in games.RootElement.GetProperty("data").EnumerateArray())
        {
            if (string.Equals(candidate.GetProperty("names").GetProperty("international").GetString(), game, StringComparison.OrdinalIgnoreCase))
            {
                gameFound = candidate;
                any = true;
                break;
            }
        }

        if (!any)
        {
            return null;
        }

        string gameId = gameFound.GetProperty("id").GetString();
        using JsonDocument categories = await Get($"games/{gameId}/categories");
        string categoryId = categories.RootElement.GetProperty("data").EnumerateArray()
            .Where(x => x.GetProperty("type").GetString() == "per-game"
                && string.Equals(x.GetProperty("name").GetString(), category, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.GetProperty("id").GetString())
            .FirstOrDefault();
        if (categoryId == null)
        {
            return null;
        }

        using JsonDocument board = await Get($"leaderboards/{gameId}/category/{categoryId}?top=1&embed=players");
        JsonElement data = board.RootElement.GetProperty("data");
        var names = new Dictionary<string, string>();
        foreach (JsonElement player in data.GetProperty("players").GetProperty("data").EnumerateArray())
        {
            if (player.TryGetProperty("id", out JsonElement id) && id.GetString() is { } key)
            {
                names[key] = player.GetProperty("names").GetProperty("international").GetString();
            }
        }

        var runs = data.GetProperty("runs").EnumerateArray().Select(x => x.GetProperty("run")).ToList();
        if (runs.Count == 0)
        {
            return null;
        }

        string who = string.Join(", ", runs.Select(run => string.Join(" & ", run.GetProperty("players").EnumerateArray().Select(p =>
            p.GetProperty("rel").GetString() == "guest"
                ? p.GetProperty("name").GetString()
                : names.GetValueOrDefault(p.GetProperty("id").GetString(), "?")))));
        double seconds = runs[0].GetProperty("times").GetProperty("primary_t").GetDouble();
        return new WorldRecord(TimeSpan.FromSeconds(seconds), who, runs.Count);
    }

    private async Task<JsonDocument> Get(string path)
    {
        using HttpResponseMessage response = await client.GetAsync(Api + path);
        response.EnsureSuccessStatusCode();
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
    }

    /// <summary>Like the time of a record: no milliseconds unless the record has some.</summary>
    public static string Format(TimeSpan time)
    {
        var text = new StringBuilder();
        if (time.TotalHours >= 1)
        {
            text.Append(CultureInfo.InvariantCulture, $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}");
        }
        else
        {
            text.Append(CultureInfo.InvariantCulture, $"{time.Minutes}:{time.Seconds:00}");
        }

        if (time.Milliseconds != 0)
        {
            text.Append("." + time.Milliseconds.ToString("000", CultureInfo.InvariantCulture).TrimEnd('0'));
        }

        return text.ToString();
    }

    /// <summary>Call often. Asks again when the game or category changes, and every five minutes.</summary>
    public void Update(OriginalLayout layout, string game, string category, Func<string, string> translate)
    {
        if (layout == null || !layout.HasWorldRecord)
        {
            asked = null;
            return;
        }

        string key = game + "\n" + category;
        if (asked != key || (!loading && DateTime.UtcNow - askedAt >= Refresh))
        {
            if (asked != key)
            {
                found = null;
            }

            asked = key;
            askedAt = DateTime.UtcNow;
            loading = true;
            _ = Ask(key, game, category);
        }

        string label = translate("World Record");
        if (found is { } record)
        {
            string time = Format(record.Time);
            string value = record.Ties > 1 ? $"{time} ({record.Ties}-way tie)" : $"{time} by {record.Runners}";
            layout.ShowWorldRecord(label, value, $"{label}: {value}");
        }
        else if (loading)
        {
            layout.ShowWorldRecord(label, translate("Loading..."), translate("Loading World Record..."));
        }
        else
        {
            layout.ShowWorldRecord(label, "-", translate("Unknown World Record"));
        }
    }

    private async Task Ask(string key, string game, string category)
    {
        WorldRecord result = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(game) && !string.IsNullOrWhiteSpace(category))
            {
                result = await Fetch(game, category);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Options.Log.Error(ex);
        }

        // Dropped when the splits changed meanwhile. Runs on whichever thread, so only fields are set.
        if (asked == key)
        {
            found = result;
            loading = false;
        }
    }
}

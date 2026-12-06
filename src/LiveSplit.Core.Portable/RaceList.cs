// The public race lists behind the "Races" menus of the Windows version.
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using LiveSplit.TimeFormatters;

namespace LiveSplit.Model;

/// <param name="StartedAt">Null while the race still takes entrants.</param>
public sealed record Race(string Name, int Entrants, int Finished, int Inactive, DateTimeOffset? StartedAt, Uri Page)
{
    public string Title(DateTimeOffset now)
    {
        string name = Name.Length > 65 ? Name[..60] + "..." : Name;
        if (StartedAt is not { } start)
        {
            return $"{name} ({Entrants} Entrant{(Entrants == 1 ? "" : "s")})";
        }

        TimeSpan time = now > start ? now - start : TimeSpan.Zero;
        return $"[{new RegularTimeFormatter().Format(time)}] {name} ({Finished}/{Entrants - Inactive} Finished)";
    }
}

public static class RaceList
{
    public static readonly Uri RacetimeSite = new("https://racetime.gg/");

    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 16 << 20 };

    public static async Task<List<Race>> Racetime() => ParseRacetime(await Client.GetStringAsync(new Uri(RacetimeSite, "races/data")));

    public static async Task<List<Race>> SpeedRunsLive() => ParseSpeedRunsLive(await Client.GetStringAsync("https://api.speedrunslive.com/races"));

    public static List<Race> ParseRacetime(string json)
    {
        using var document = JsonDocument.Parse(json);
        var races = new List<Race>();
        foreach (JsonElement race in document.RootElement.GetProperty("races").EnumerateArray())
        {
            string status = Text(race.GetProperty("status"), "value");
            DateTimeOffset? started = null;
            if (status == "in_progress")
            {
                started = race.GetProperty("started_at").GetDateTimeOffset();
            }
            else if (status is not ("open" or "invitational"))
            {
                continue;
            }

            string goal = race.TryGetProperty("goal", out JsonElement x) ? Text(x, "name") : "";
            // The host is fixed here, whatever the list says.
            var page = new Uri(RacetimeSite.AbsoluteUri + Text(race, "name").TrimStart('/'));
            races.Add(new Race($"{Text(race.GetProperty("category"), "name")} - {goal}",
                Number(race, "entrants_count"), Number(race, "entrants_count_finished"), Number(race, "entrants_count_inactive"),
                started, page));
        }

        return races;
    }

    public static List<Race> ParseSpeedRunsLive(string json)
    {
        using var document = JsonDocument.Parse(json);
        var races = new List<Race>();
        foreach (JsonElement race in document.RootElement.GetProperty("races").EnumerateArray())
        {
            int state = Number(race, "state");
            if (state is not (1 or 3))
            {
                continue;
            }

            int finished = 0, forfeited = 0;
            if (race.TryGetProperty("entrants", out JsonElement entrants) && entrants.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty entrant in entrants.EnumerateObject())
                {
                    string status = Text(entrant.Value, "statetext");
                    finished += status == "Finished" ? 1 : 0;
                    forfeited += status == "Forfeit" ? 1 : 0;
                }
            }

            DateTimeOffset? started = state == 3 ? DateTimeOffset.FromUnixTimeSeconds(race.GetProperty("time").GetInt64()) : null;
            var page = new Uri("https://www.speedrunslive.com/race/?id=" + Uri.EscapeDataString(Text(race, "id")));
            races.Add(new Race($"{Text(race.GetProperty("game"), "name")} - {Text(race, "goal")}",
                Number(race, "numentrants"), finished, forfeited, started, page));
        }

        return races;
    }

    private static string Text(JsonElement element, string name)
        => element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : "";

    private static int Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return 0;
        }

        // SpeedRunsLive has sent numbers as text too.
        return value.ValueKind == JsonValueKind.Number ? value.GetInt32()
            : int.TryParse(value.GetString(), out int number) ? number : 0;
    }
}

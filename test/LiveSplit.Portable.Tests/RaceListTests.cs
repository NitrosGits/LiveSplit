using System;
using System.Collections.Generic;
using LiveSplit.Model;
using Xunit;

namespace LiveSplit.Portable.Tests;

public class RaceListTests
{
    [Fact]
    public void RacetimeRacesAreRead()
    {
        List<Race> races = RaceList.ParseRacetime("""
            {"races":[
              {"name":"g/open-1","status":{"value":"open"},"goal":{"name":"Any%"},"category":{"name":"Game"},"entrants_count":1,"started_at":null},
              {"name":"//example.com/x","status":{"value":"in_progress"},"goal":{"name":"100%"},"category":{"name":"Game"},
               "entrants_count":5,"entrants_count_finished":2,"entrants_count_inactive":1,"started_at":"2026-01-01T00:00:00.000Z"},
              {"name":"g/pending","status":{"value":"pending"},"category":{"name":"Game"}}]}
            """);

        Assert.Equal(2, races.Count);
        Assert.Equal("Game - Any% (1 Entrant)", races[0].Title(DateTimeOffset.UtcNow));
        Assert.Equal("https://racetime.gg/g/open-1", races[0].Page.AbsoluteUri);
        Assert.Equal("racetime.gg", races[1].Page.Host);
        Assert.EndsWith("Game - 100% (2/4 Finished)", races[1].Title(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void SpeedRunsLiveRacesAreRead()
    {
        List<Race> races = RaceList.ParseSpeedRunsLive("""
            {"count":"2","races":[
              {"id":"ab","game":{"name":"Game"},"goal":"Any%","time":1700000000,"state":3,"numentrants":2,
               "entrants":{"a":{"statetext":"Finished"},"b":{"statetext":"Ready"}}},
              {"id":"cd","game":{"name":"Game"},"goal":"Any%","time":0,"state":4,"numentrants":2}]}
            """);

        Race race = Assert.Single(races);
        Assert.EndsWith("Game - Any% (1/2 Finished)", race.Title(DateTimeOffset.UtcNow));
        Assert.Equal("https://www.speedrunslive.com/race/?id=ab", race.Page.AbsoluteUri);
    }
}

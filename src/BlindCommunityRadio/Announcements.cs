using System.Net.Http;
using System.Text.Json;

namespace BlindCommunityRadio;

// Slice 3: announcements and schedule, app and website linked
// from one source. Proposed station endpoints, plainly not live
// yet: GET https://blindcommunityradio.org/api/app/v1/announcements
// and .../schedule. Envelope: { items: [...], generated_at }.
// Item: id, title, body, starts_at, ends_at, updated_at, notify;
// schedule items also carry show and host. Times are shown in
// the listener's local time. Stub is the default; live never
// falls back to stub examples.
public sealed class StationItem
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Body { get; init; } = "";
    public string? Show { get; init; }
    public string? Host { get; init; }
    public DateTimeOffset? StartsAt { get; init; }
    public DateTimeOffset? EndsAt { get; init; }
    public DateTimeOffset? UpdatedAt { get; init; }
    public bool Notify { get; init; }

    public string Display
    {
        get
        {
            var when = StartsAt is { } start
                ? start.ToLocalTime().ToString("dddd, MMMM d, h:mm tt") + " your time. "
                : "";
            var who = Host is { Length: > 0 } ? $" with {Host}" : "";
            return $"{when}{Title}{who}";
        }
    }
    public override string ToString() => Display;

    public string Readable =>
        Display + (Body.Length > 0 ? "\n\n" + Body : "") +
        (EndsAt is { } end
            ? $"\n\nEnds {end.ToLocalTime():dddd, MMMM d, h:mm tt} your time."
            : "");
}

public sealed class StationFeedResult
{
    public List<StationItem> Items { get; init; } = new();
    public string? Error { get; init; }
}

public static class StationFeed
{
    public const string BaseAddress = "https://blindcommunityradio.org/api/app/v1/";
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    static StationFeed()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "BlindCommunityRadio-Windows/0.1.11");
    }

    public static async Task<StationFeedResult> FetchAsync(string name)
    {
        try
        {
            var json = await Http.GetStringAsync(BaseAddress + name);
            return new StationFeedResult { Items = Parse(json) };
        }
        catch
        {
            return new StationFeedResult
            {
                Error = name == "announcements"
                    ? "Announcements are not answering yet. Nothing was shown from test examples."
                    : "The schedule service is not answering yet. The standing schedule from the website is below."
            };
        }
    }

    public static List<StationItem> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var items = root.ValueKind == JsonValueKind.Array ? root
            : root.TryGetProperty("items", out var arr) ? arr : default;
        var result = new List<StationItem>();
        if (items.ValueKind != JsonValueKind.Array)
        {
            return result;
        }
        var now = DateTimeOffset.Now;
        foreach (var el in items.EnumerateArray())
        {
            string? Text(string key) =>
                el.TryGetProperty(key, out var v) &&
                v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            DateTimeOffset? When(string key) =>
                DateTimeOffset.TryParse(Text(key), out var t) ? t : null;
            var id = Text("id");
            var title = Text("title") ?? Text("show");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
            {
                continue;
            }
            var item = new StationItem
            {
                Id = id,
                Title = title.Trim(),
                Body = (Text("body") ?? "").Trim(),
                Show = Text("show"),
                Host = Text("host"),
                StartsAt = When("starts_at"),
                EndsAt = When("ends_at"),
                UpdatedAt = When("updated_at"),
                Notify = el.TryGetProperty("notify", out var n) &&
                         n.ValueKind == JsonValueKind.True
            };
            if (item.EndsAt is { } end && end < now)
            {
                continue;
            }
            result.Add(item);
        }
        return result.OrderBy(i => i.StartsAt ?? DateTimeOffset.MaxValue).ToList();
    }
}

// Test examples only, plainly labeled not live. Each example
// announces which it is and what to try in it.
public sealed class StubStationFeed
{
    public int Scenario { get; private set; }
    private int _cycle;

    public string ScenarioName => Scenario switch
    {
        0 => "one new announcement that notifies once",
        1 => "an upcoming show on the schedule that notifies once",
        2 => "nothing new, so nothing is announced again",
        _ => "the service not answering, said plainly once"
    };

    public string TryWords => Scenario switch
    {
        0 => "Arrow through Announcements and read the announcement. It should notify once and never repeat.",
        1 => "Open Schedule and arrow through Upcoming shows. The show time is in your local time.",
        2 => "Wait, or cycle away and back. Nothing new should be announced.",
        _ => "Read the plain not-answering words. No test examples are shown as if live."
    };

    public void Next()
    {
        Scenario = (Scenario + 1) % 4;
        _cycle++;
    }

    public StationFeedResult Announcements() => Scenario switch
    {
        0 => new StationFeedResult
        {
            Items = new List<StationItem>
            {
                new()
                {
                    Id = $"stub-announcement-{_cycle}",
                    Title = "Test example, not live: welcome announcement",
                    Body = "This is a test announcement only. Nothing here came from the station. " +
                           "When the station service answers, real announcements will read like this, " +
                           "and a new one will notify you once, never again.",
                    StartsAt = DateTimeOffset.Now,
                    Notify = true
                }
            }
        },
        3 => new StationFeedResult
        {
            Error = "Test example, not live: announcements are not answering yet. " +
                    "No test examples are shown as if they were live."
        },
        _ => new StationFeedResult()
    };

    public StationFeedResult Schedule() => Scenario switch
    {
        1 => new StationFeedResult
        {
            Items = new List<StationItem>
            {
                new()
                {
                    Id = $"stub-show-{_cycle}",
                    Title = "Test example, not live: All Abilities Gospel",
                    Show = "All Abilities Gospel",
                    Host = "Kenneth Downey, with Nasko",
                    Body = "Test example only. When the schedule service answers, " +
                           "upcoming shows will list here in your local time, " +
                           "and a show can notify you once.",
                    StartsAt = DateTimeOffset.Now.AddHours(1),
                    EndsAt = DateTimeOffset.Now.AddHours(2),
                    Notify = true
                }
            }
        },
        3 => new StationFeedResult
        {
            Error = "Test example, not live: the schedule service is not answering yet. " +
                    "The standing schedule from the website is below."
        },
        _ => new StationFeedResult()
    };
}

using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NAudio.Wave;

namespace BlindCommunityRadio;

public sealed class AppSettings
{
    // Immersive, Balanced, or Mono.
    public string HearingMode { get; set; } = "Immersive";
    // 0 to 20, centre 10. Below centre leans left, above leans right.
    public int BalanceStep { get; set; } = 10;
    public bool WordsShown { get; set; } = true;
    // Live Host Chat: display name only, no account. The accepted
    // guidelines version is remembered, and the guidelines are
    // presented again only if the version rises.
    public string ChatDisplayName { get; set; } = "";
    public int AcceptedGuidelinesVersion { get; set; }
    // Stub-to-live switch: "Stub" (default, test examples only)
    // or "Live" (the real station address). Defaulting to stub
    // keeps the hosts-only test a switch flip, not a rebuild.
    public string ChatSource { get; set; } = "Stub";
    public string ChatBaseAddress { get; set; } =
        "https://blindcommunityradio.org/api/chat/v1/";
    // Stable per-install id, sent on requests made without
    // joining chat so the station can rate-limit by it.
    public string ChatClientId { get; set; } = "";
    // Announcements/schedule source: "Stub" (default) or "Live".
    public string AppSource { get; set; } = "Stub";
    public bool Notifications { get; set; } = true;
    // Feedback/Message studio source: "Stub" (default) or "Live".
    public string FeedbackSource { get; set; } = "Stub";
    // PostTube source: "Stub" (default) or "Live".
    public string PostTubeSource { get; set; } = "Stub";
    // Listening door choice: "Public" (default, real today) or
    // "Network". The Network door is not open yet, so choosing
    // it keeps listening on the public door and says so plainly;
    // no account or credentials are asked for here.
    public string ListeningDoor { get; set; } = "Public";
    // Seen ids, so a new item notifies once and never repeats.
    public List<string> SeenItemIds { get; set; } = new();
}

public static class SettingsStore
{
    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BlindCommunityRadio", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath));
                if (loaded is not null)
                {
                    loaded.BalanceStep = Math.Clamp(loaded.BalanceStep, 0, 20);
                    return loaded;
                }
            }
        }
        catch
        {
            // A damaged settings file falls back to defaults.
        }
        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(settings,
            new JsonSerializerOptions { WriteIndented = true }));
    }
}

// Applies the hearing choices in the playback pipeline.
// Immersive: full stereo, unchanged.
// Balanced: stereo levels lean toward one ear; the balance step
// only ever quiets the other ear, never boosts.
// Mono: everything folded to both ears, the average of the two
// sides, then the same balance quieting.
public sealed class HearingSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly Func<AppSettings> _settings;
    private float[] _buffer = Array.Empty<float>();

    public HearingSampleProvider(ISampleProvider source, Func<AppSettings> settings)
    {
        _source = source;
        _settings = settings;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        var channels = _source.WaveFormat.Channels;
        var framesWanted = count / 2;
        var needed = framesWanted * channels;
        if (_buffer.Length < needed)
        {
            _buffer = new float[needed];
        }

        var read = _source.Read(_buffer, 0, needed);
        var frames = read / channels;
        var settings = _settings();
        var (leftGain, rightGain) = Gains(settings);

        for (var frame = 0; frame < frames; frame++)
        {
            var left = _buffer[frame * channels];
            var right = channels > 1 ? _buffer[frame * channels + 1] : left;
            float outLeft, outRight;
            switch (settings.HearingMode)
            {
                case "Mono":
                    var folded = (left + right) / 2f;
                    outLeft = folded * leftGain;
                    outRight = folded * rightGain;
                    break;
                case "Balanced":
                    outLeft = left * leftGain;
                    outRight = right * rightGain;
                    break;
                default: // Immersive
                    outLeft = left;
                    outRight = right;
                    break;
            }
            buffer[offset + frame * 2] = outLeft;
            buffer[offset + frame * 2 + 1] = outRight;
        }
        return frames * 2;
    }

    private static (float Left, float Right) Gains(AppSettings settings)
    {
        var step = Math.Clamp(settings.BalanceStep, 0, 20);
        if (step == 10)
        {
            return (1f, 1f);
        }
        var amount = Math.Abs(step - 10) / 10f; // 0.1 .. 1
        var quiet = 1f - amount;                 // never boosts
        return step < 10 ? (1f, quiet) : (quiet, 1f);
    }
}

public sealed class Player : IDisposable
{
    private WaveOutEvent? _output;
    private MediaFoundationReader? _reader;

    public bool IsPlaying => _output?.PlaybackState == PlaybackState.Playing;
    public string? CurrentUrl { get; private set; }

    public void Play(string url, Func<AppSettings> settings)
    {
        Stop();
        _reader = new MediaFoundationReader(url);
        var provider = new HearingSampleProvider(_reader.ToSampleProvider(), settings);
        _output = new WaveOutEvent();
        _output.Init(provider);
        _output.Play();
        CurrentUrl = url;
    }

    public void Stop()
    {
        _output?.Stop();
        _output?.Dispose();
        _output = null;
        _reader?.Dispose();
        _reader = null;
        CurrentUrl = null;
    }

    public void Dispose() => Stop();
}

public sealed class Episode
{
    public required string Show { get; init; }
    public required string Title { get; init; }
    public required string AudioUrl { get; init; }
    public string? CaptionsUrl { get; init; }
    public string? TranscriptUrl { get; init; }
    public string? Summary { get; set; }
    public int? Season { get; init; }
    public int? EpisodeNumber { get; init; }
    public string? Duration { get; init; }
    public string? Link { get; init; }
    public string Display => Duration is null
        ? $"{Show}: {Title}"
        : $"{Show}: {Title}, {Duration}";
    public override string ToString() => Display;
}

public static class Station
{
    public const string StreamUrl = "https://listen.blindcommunityradio.org/live";
    public const string TitleUrl = "https://listen.blindcommunityradio.org/title.json";
    private const string BaseUrl = "https://blindcommunityradio.org/";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    static Station()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("BlindCommunityRadio-Windows/0.1.14");
    }

    public static async Task<string?> FetchTitleAsync()
    {
        var json = await Http.GetStringAsync(TitleUrl);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("title", out var title) &&
            title.ValueKind == JsonValueKind.String)
        {
            var value = title.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        return null;
    }

    public static async Task<List<Episode>> FetchEpisodesAsync()
    {
        var episodes = new List<Episode>();
        // Ability Corner comes from the podcast feed, the one source:
        // seasons, summaries, audio, and duration all live there.
        episodes.AddRange(await FetchAbilityCornerFeedAsync());
        episodes.AddRange(await FetchShowPageAsync("All Abilities Gospel", "broadcasts.html"));
        return episodes;
    }

    private static async Task<List<Episode>> FetchAbilityCornerFeedAsync()
    {
        var feed = await Http.GetStringAsync(BaseUrl + "feed.xml");
        var doc = XDocument.Parse(feed);
        XNamespace itunes = "http://www.itunes.com/dtds/podcast-1.0.dtd";
        var result = new List<Episode>();
        foreach (var item in doc.Descendants("item"))
        {
            var title = item.Element("title")?.Value.Trim() ?? "";
            var audio = item.Element("enclosure")?.Attribute("url")?.Value;
            if (title.Length == 0 || string.IsNullOrWhiteSpace(audio))
            {
                continue;
            }
            var link = item.Element("link")?.Value.Trim();
            // Captions and transcript names derive from the episode
            // link fragment, e.g. #episode-1-the-pinkertons gives
            // captions/episode-1-the-pinkertons.vtt and
            // transcript-episode-1-the-pinkertons.html.
            var fragment = link is not null && link.Contains('#')
                ? link[(link.IndexOf('#') + 1)..] : null;
            var summary = item.Element("description")?.Value.Trim();
            result.Add(new Episode
            {
                Show = "Ability Corner",
                Title = title,
                AudioUrl = audio,
                Summary = string.IsNullOrWhiteSpace(summary) ? null : summary,
                Season = int.TryParse(item.Element(itunes + "season")?.Value, out var s) ? s : null,
                EpisodeNumber = int.TryParse(item.Element(itunes + "episode")?.Value, out var e) ? e : null,
                Duration = item.Element(itunes + "duration")?.Value.Trim(),
                Link = link,
                CaptionsUrl = fragment is null ? null
                    : BaseUrl + "captions/" + fragment + ".vtt",
                TranscriptUrl = fragment is null ? null
                    : BaseUrl + "transcript-" + fragment + ".html"
            });
        }
        return result;
    }

    private static async Task<List<Episode>> FetchShowPageAsync(string show, string page)
    {
        var html = await Http.GetStringAsync(BaseUrl + page);
        var titles = Regex.Matches(html, "<audio[^>]*aria-label=\"([^\"]*)\"")
            .Select(m => HtmlDecode(m.Groups[1].Value)).ToList();
        var audios = Regex.Matches(html, "<source[^>]*src=\"([^\"]*)\"")
            .Select(m => m.Groups[1].Value).ToList();
        var captions = Regex.Matches(html, "<track[^>]*src=\"([^\"]*)\"")
            .Select(m => m.Groups[1].Value).ToList();
        var transcripts = Regex.Matches(html, "href=\"(transcript-[^\"]*)\"")
            .Select(m => m.Groups[1].Value).ToList();

        var result = new List<Episode>();
        for (var i = 0; i < titles.Count && i < audios.Count; i++)
        {
            result.Add(new Episode
            {
                Show = show,
                Title = titles[i],
                AudioUrl = Absolute(audios[i]),
                CaptionsUrl = i < captions.Count ? Absolute(captions[i]) : null,
                TranscriptUrl = i < transcripts.Count ? Absolute(transcripts[i]) : null
            });
        }
        return result;
    }

    public static async Task<string> FetchScheduleAsync()
    {
        var standing =
            "The All Abilities Gospel — Monday through Saturday: " +
            "Tuesdays and Thursdays at 8:00 AM Eastern; Mondays, Wednesdays, " +
            "Fridays, and Saturdays at 9:00 AM Eastern.\n\n" +
            "Sundays: no morning show — we rest Sunday mornings so everyone " +
            "can focus on going to their churches.\n\n" +
            "Bristol is building the schedule now. Until it is finished, this " +
            "section carries the station's standing shape exactly as the website " +
            "states it, and no invented times. Between programs, the stream " +
            "carries the station's own words, so it is never just silent.";
        try
        {
            var html = await Http.GetStringAsync(BaseUrl + "broadcasts.html");
            var text = HtmlToText(html);
            var start = text.IndexOf("Regular schedule", StringComparison.OrdinalIgnoreCase);
            if (start >= 0)
            {
                var end = text.IndexOf("Listening with captions", start,
                    StringComparison.OrdinalIgnoreCase);
                var section = (end > start ? text[start..end] : text[start..]).Trim();
                if (section.Length > 40)
                {
                    return section +
                           "\n\nBristol is building the schedule now. Until it is " +
                           "finished, this section carries the station's standing " +
                           "shape exactly as the website states it, and no invented times.";
                }
            }
        }
        catch
        {
            // Fall through to the standing text.
        }
        return standing;
    }

    // Same source as the website. Never blank: try both page
    // addresses, parse the main element, then the whole page
    // without header/nav/footer, and if all fails say so plainly.
    public static async Task<string> FetchListeningUpdatesAsync()
    {
        foreach (var page in new[] { "listening-updates.html", "listening-updates" })
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var html = await Http.GetStringAsync(BaseUrl + page);
                    var text = HtmlToText(html, mainOnly: true);
                    if (text.Length < 200)
                    {
                        text = HtmlToText(html);
                    }
                    if (text.Length >= 200)
                    {
                        return text;
                    }
                }
                catch
                {
                    // Retry once, then the other address.
                }
            }
        }
        return "Listening Updates could not be loaded from the website " +
               "just now. Check your connection, then leave this " +
               "section and come back to try again. Nothing is wrong " +
               "with your place in the app.";
    }

    public static async Task<string> FetchWordsAsync(string url)
    {
        var content = await Http.GetStringAsync(url);
        if (url.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase))
        {
            return VttToText(content);
        }
        return HtmlToText(content, mainOnly: true);
    }

    // Posts to the same endpoint the Connect page forms use.
    // The endpoint address is read from the live Connect page each
    // time, so the app follows the website if it ever moves.
    public static async Task PostFormAsync(string formId,
        Dictionary<string, string> fields)
    {
        var connect = await Http.GetStringAsync(BaseUrl + "connect.html");
        var form = Regex.Match(connect,
            $"<form[^>]*id=\"{Regex.Escape(formId)}\"[^>]*action=\"([^\"]*)\"");
        if (!form.Success)
        {
            throw new InvalidOperationException(
                "The station's form could not be found on the Connect page.");
        }
        fields["website"] = ""; // honeypot, left blank as the page leaves it
        using var content = new FormUrlEncodedContent(fields);
        using var response = await Http.PostAsync(form.Groups[1].Value, content);
        response.EnsureSuccessStatusCode();
    }

    private static string Absolute(string relative) =>
        relative.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? relative
            : BaseUrl + relative.TrimStart('/');

    public static string HtmlToText(string html, bool mainOnly = false)
    {
        var text = html;
        if (mainOnly)
        {
            var main = Regex.Match(text, "<main[^>]*>(.*?)</main>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase);
            if (main.Success)
            {
                text = main.Groups[1].Value;
            }
        }
        text = Regex.Replace(text, "<(script|style|header|nav|footer)[^>]*>.*?</\\1>", "",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "</(p|h1|h2|h3|h4|li|div|section|article)>", "\n",
            RegexOptions.IgnoreCase);
        text = Regex.Replace(text, "<br[^>]*>", "\n", RegexOptions.IgnoreCase);
        text = StripTags(text);
        text = HtmlDecode(text);
        var lines = text.Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0);
        return string.Join("\n\n", lines);
    }

    private static string VttToText(string vtt)
    {
        var lines = vtt.Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0
                        && l != "WEBVTT"
                        && !l.Contains("-->")
                        && !Regex.IsMatch(l, "^\\d+$"));
        return string.Join("\n", lines.Select(HtmlDecode));
    }

    private static string StripTags(string html) =>
        Regex.Replace(html, "<[^>]+>", " ");

    private static string HtmlDecode(string text) =>
        System.Net.WebUtility.HtmlDecode(text);
}

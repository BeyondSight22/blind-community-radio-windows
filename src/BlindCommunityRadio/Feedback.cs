using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using NAudio.Wave;

namespace BlindCommunityRadio;

// Slice 4: Feedback and Message studio. Voice, typing, and AAC
// words carry the same weight; a message is complete with text,
// with a voice recording, or with both. Message studio is always
// open for comments and shoutouts. Proposed station endpoints,
// plainly not live yet: POST multipart
// https://blindcommunityradio.org/api/app/v1/feedback and
// .../message-studio, landing in the station Gmail when live.
// Fields: client_id, client_message_id, name (optional),
// contact (optional), text, audio (WAV file, optional).
// Stub is the default and nothing real is sent; live never
// falls back to stub examples.
public enum StudioKind { Feedback, MessageStudio }

public sealed record StudioSubmission(
    StudioKind Kind, string Name, string Contact, string Text,
    byte[]? AudioWav, double AudioSeconds, string ClientMessageId);

public sealed record StudioResult(bool Sent, bool Duplicate, string? ErrorCode);

public interface IStudioService
{
    Task<StudioResult> SendAsync(StudioSubmission submission, string clientId);
}

// Test examples only, plainly labeled not live. Scenarios cycle:
// success, a plain error, and the service not answering. A retry
// carrying the same client_message_id is received as a duplicate,
// never a second message.
public sealed class StubStudioService : IStudioService
{
    public int Scenario { get; private set; }
    private readonly HashSet<string> _seen = new();

    public string ScenarioName => Scenario switch
    {
        0 => "sending works",
        1 => "sending gets a plain error",
        _ => "the service not answering, said plainly"
    };

    public string TryWords => Scenario switch
    {
        0 => "Type words, record your voice, or both, then send. " +
             "Retry the last send to prove it never doubles.",
        1 => "Send, hear the plain error, and notice your words " +
             "and recording are kept. Cycle to sending works and retry.",
        _ => "Send and hear the plain not-answering words. " +
             "Nothing is shown as if it reached the studio."
    };

    public void Next() => Scenario = (Scenario + 1) % 3;

    public Task<StudioResult> SendAsync(StudioSubmission submission, string clientId)
    {
        if (_seen.Contains(submission.ClientMessageId))
        {
            return Task.FromResult(new StudioResult(true, true, null));
        }
        if (Scenario == 1)
        {
            return Task.FromResult(new StudioResult(false, false, "server_error"));
        }
        if (Scenario == 2)
        {
            return Task.FromResult(new StudioResult(false, false, "not_answering"));
        }
        _seen.Add(submission.ClientMessageId);
        return Task.FromResult(new StudioResult(true, false, null));
    }
}

// The real road, for when the station service answers: one
// multipart POST per message. Any failure is said plainly;
// there is no stub fallback and nothing pretends to have landed.
public sealed class LiveStudioService : IStudioService
{
    public const string BaseAddress = "https://blindcommunityradio.org/api/app/v1/";
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

    static LiveStudioService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "BlindCommunityRadio-Windows/0.1.13");
    }

    public async Task<StudioResult> SendAsync(StudioSubmission submission, string clientId)
    {
        var path = submission.Kind == StudioKind.Feedback
            ? "feedback" : "message-studio";
        try
        {
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(clientId), "client_id");
            content.Add(new StringContent(submission.ClientMessageId),
                "client_message_id");
            content.Add(new StringContent(submission.Name), "name");
            content.Add(new StringContent(submission.Contact), "contact");
            content.Add(new StringContent(submission.Text), "text");
            if (submission.AudioWav is { Length: > 0 } wav)
            {
                var audio = new ByteArrayContent(wav);
                audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                content.Add(audio, "audio", "voice-message.wav");
            }
            using var response = await Http.PostAsync(BaseAddress + path, content);
            if (!response.IsSuccessStatusCode)
            {
                return new StudioResult(false, false,
                    (int)response.StatusCode == 404 ? "not_answering" : "server_error");
            }
            var duplicate = false;
            try
            {
                var json = await response.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                duplicate = doc.RootElement.TryGetProperty("duplicate", out var d) &&
                            d.ValueKind == JsonValueKind.True;
            }
            catch
            {
                // A plain ok with no body still counts as received.
            }
            return new StudioResult(true, duplicate, null);
        }
        catch
        {
            return new StudioResult(false, false, "not_answering");
        }
    }
}

// Microphone recording to a WAV voice note, five minutes at
// most. Recording is first-class: start, stop, play it back,
// delete it, re-record, all from the keyboard. Time left is
// spoken only when asked, never counted out loud.
public sealed class VoiceRecorder : IDisposable
{
    public const int MaxSeconds = 300;
    private WaveInEvent? _input;
    private WaveFileWriter? _writer;
    private string? _tempPath;
    private WaveOutEvent? _output;
    private WaveFileReader? _reader;
    private MemoryStream? _playStream;

    public bool IsRecording => _input is not null;
    public DateTimeOffset StartedAt { get; private set; }
    public double ElapsedSeconds => IsRecording
        ? (DateTimeOffset.Now - StartedAt).TotalSeconds : 0;
    public int SecondsLeft => Math.Max(0,
        MaxSeconds - (int)Math.Ceiling(ElapsedSeconds));

    public void Start()
    {
        StopPlayback();
        if (WaveInEvent.DeviceCount == 0)
        {
            throw new InvalidOperationException(
                "No microphone was found on this computer.");
        }
        _tempPath = Path.Combine(Path.GetTempPath(),
            "bcr-voice-" + Guid.NewGuid().ToString("N") + ".wav");
        _input = new WaveInEvent
        {
            WaveFormat = new WaveFormat(44100, 16, 1)
        };
        _writer = new WaveFileWriter(_tempPath, _input.WaveFormat);
        _input.DataAvailable += (_, e) =>
            _writer?.Write(e.Buffer, 0, e.BytesRecorded);
        StartedAt = DateTimeOffset.Now;
        _input.StartRecording();
    }

    // Stops and returns the WAV bytes and length in seconds.
    public (byte[] Wav, double Seconds) Stop()
    {
        var seconds = ElapsedSeconds;
        _input?.StopRecording();
        _input?.Dispose();
        _input = null;
        _writer?.Dispose();
        _writer = null;
        var wav = _tempPath is not null && File.Exists(_tempPath)
            ? File.ReadAllBytes(_tempPath) : Array.Empty<byte>();
        if (_tempPath is not null)
        {
            try { File.Delete(_tempPath); } catch { /* temp file */ }
            _tempPath = null;
        }
        return (wav, seconds);
    }

    public void Play(byte[] wav)
    {
        StopPlayback();
        _playStream = new MemoryStream(wav);
        _reader = new WaveFileReader(_playStream);
        _output = new WaveOutEvent();
        _output.Init(_reader);
        _output.Play();
    }

    public void StopPlayback()
    {
        _output?.Stop();
        _output?.Dispose();
        _output = null;
        _reader?.Dispose();
        _reader = null;
        _playStream?.Dispose();
        _playStream = null;
    }

    public void Dispose()
    {
        if (IsRecording)
        {
            Stop();
        }
        StopPlayback();
    }
}

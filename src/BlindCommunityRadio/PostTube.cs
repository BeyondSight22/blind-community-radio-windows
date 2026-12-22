using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace BlindCommunityRadio;

// Slice 6: PostTube composer. The team posts through the app to
// the station's own PostTube page — no Facebook, and no sign-in
// or account road in the app yet; publishing waits for the
// station account road. Also posting to YouTube is a per-post
// choice, off by default, never automatic. Proposed station
// endpoint, plainly not live yet: POST multipart
// https://blindcommunityradio.org/api/app/v1/posttube with
// client_id, client_post_id, title (required), description,
// also_youtube (true/false, this post only), media_count, and
// per media item media_<n> (the file), media_<n>_kind
// (photo/audio/video), media_<n>_description. Every photo must
// carry its own description before a post can go out; the
// refusal names the photo. Stub is the default and nothing
// real is sent; live never falls back to stub examples.
public enum PostTubeMediaKind { Photo, Audio, Video }

public sealed class PostTubeMedia
{
    public required string Path { get; init; }
    public required PostTubeMediaKind Kind { get; init; }
    public string Description { get; set; } = "";

    public string FileName => System.IO.Path.GetFileName(Path);
    public string KindWords => Kind switch
    {
        PostTubeMediaKind.Photo => "Photo",
        PostTubeMediaKind.Audio => "Audio",
        _ => "Video"
    };
    public string Display => Description.Trim().Length > 0
        ? $"{KindWords}: {FileName}. Description: {Description.Trim()}"
        : Kind == PostTubeMediaKind.Photo
            ? $"{KindWords}: {FileName}. No description yet; a description is required."
            : $"{KindWords}: {FileName}. No description.";
    public override string ToString() => Display;

    public static PostTubeMediaKind? KindOf(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or
            ".webp" or ".heic" or ".heif" => PostTubeMediaKind.Photo,
            ".mp3" or ".wav" or ".m4a" or ".aac" or ".ogg" or
            ".flac" or ".wma" => PostTubeMediaKind.Audio,
            ".mp4" or ".mov" or ".m4v" or ".webm" or ".avi" or
            ".mkv" or ".wmv" => PostTubeMediaKind.Video,
            _ => null
        };
}

public sealed record PostTubeMediaSnapshot(
    string Path, string FileName, PostTubeMediaKind Kind, string Description);

public sealed record PostTubeSubmission(
    string Title, string Description, bool AlsoYouTube,
    IReadOnlyList<PostTubeMediaSnapshot> Media, string ClientPostId);

public sealed record PostTubeResult(bool Sent, bool Duplicate, string? ErrorCode);

public interface IPostTubeService
{
    Task<PostTubeResult> SendAsync(PostTubeSubmission submission, string clientId);
}

// Test examples only, plainly labeled not live. Scenarios cycle:
// success, a plain error, and the service not answering. A retry
// carrying the same client_post_id is received as a duplicate,
// never a second post.
public sealed class StubPostTubeService : IPostTubeService
{
    public int Scenario { get; private set; }
    private readonly HashSet<string> _seen = new();

    public string ScenarioName => Scenario switch
    {
        0 => "posting works",
        1 => "posting gets a plain error",
        _ => "the service not answering, said plainly"
    };

    public string TryWords => Scenario switch
    {
        0 => "Give the post a title, add photos, audio, or video, " +
             "describe every photo, then post. Retry the last post " +
             "to prove it never doubles. Also posting to YouTube " +
             "starts off for every post.",
        1 => "Post, hear the plain error, and notice your draft is " +
             "kept. Cycle to posting works and retry.",
        _ => "Post and hear the plain not-answering words. " +
             "Nothing is shown as if it reached PostTube."
    };

    public void Next() => Scenario = (Scenario + 1) % 3;

    public Task<PostTubeResult> SendAsync(PostTubeSubmission submission, string clientId)
    {
        if (_seen.Contains(submission.ClientPostId))
        {
            return Task.FromResult(new PostTubeResult(true, true, null));
        }
        if (Scenario == 1)
        {
            return Task.FromResult(new PostTubeResult(false, false, "server_error"));
        }
        if (Scenario == 2)
        {
            return Task.FromResult(new PostTubeResult(false, false, "not_answering"));
        }
        _seen.Add(submission.ClientPostId);
        return Task.FromResult(new PostTubeResult(true, false, null));
    }
}

// The real road, for when the station account road answers: one
// multipart POST per post, media files with their descriptions
// beside them. Any failure is said plainly; there is no stub
// fallback and nothing pretends to have been published.
public sealed class LivePostTubeService : IPostTubeService
{
    public const string Address =
        "https://blindcommunityradio.org/api/app/v1/posttube";
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(5)
    };

    static LivePostTubeService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "BlindCommunityRadio-Windows/0.1.14");
    }

    public async Task<PostTubeResult> SendAsync(PostTubeSubmission submission,
        string clientId)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(clientId), "client_id");
            content.Add(new StringContent(submission.ClientPostId), "client_post_id");
            content.Add(new StringContent(submission.Title), "title");
            content.Add(new StringContent(submission.Description), "description");
            content.Add(new StringContent(
                submission.AlsoYouTube ? "true" : "false"), "also_youtube");
            content.Add(new StringContent(
                submission.Media.Count.ToString()), "media_count");
            var streams = new List<FileStream>();
            try
            {
                for (var i = 0; i < submission.Media.Count; i++)
                {
                    var media = submission.Media[i];
                    var stream = File.OpenRead(media.Path);
                    streams.Add(stream);
                    var file = new StreamContent(stream);
                    file.Headers.ContentType =
                        new MediaTypeHeaderValue(ContentTypeOf(media.Path));
                    content.Add(file, $"media_{i}", media.FileName);
                    content.Add(new StringContent(
                        media.Kind.ToString().ToLowerInvariant()),
                        $"media_{i}_kind");
                    content.Add(new StringContent(media.Description),
                        $"media_{i}_description");
                }
                using var response = await Http.PostAsync(Address, content);
                if (!response.IsSuccessStatusCode)
                {
                    return new PostTubeResult(false, false,
                        (int)response.StatusCode == 404
                            ? "not_answering" : "server_error");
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
                return new PostTubeResult(true, duplicate, null);
            }
            finally
            {
                foreach (var stream in streams)
                {
                    stream.Dispose();
                }
            }
        }
        catch
        {
            return new PostTubeResult(false, false, "not_answering");
        }
    }

    private static string ContentTypeOf(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".webp" => "image/webp",
            ".heic" => "image/heic",
            ".heif" => "image/heif",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".m4a" => "audio/mp4",
            ".aac" => "audio/aac",
            ".ogg" => "audio/ogg",
            ".flac" => "audio/flac",
            ".wma" => "audio/x-ms-wma",
            ".mp4" or ".m4v" => "video/mp4",
            ".mov" => "video/quicktime",
            ".webm" => "video/webm",
            ".avi" => "video/x-msvideo",
            ".mkv" => "video/x-matroska",
            ".wmv" => "video/x-ms-wmv",
            _ => "application/octet-stream"
        };
}

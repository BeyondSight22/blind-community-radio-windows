namespace BlindCommunityRadio;

// Live Host Chat, slices 1-3: state, door, messages, and requests.
//
// The station chat service is not live yet. Everything here runs
// against a LOCAL STUB that returns example responses in the filed
// v1 shape (plain HTTPS/JSON polling, three states, requests on
// their own switch, display-name-only joining after accepting the
// guidelines). Nothing here talks to the studio, no message goes
// anywhere, and every surface that shows this says so plainly.
// v0.1.6 adds the stub-to-live switch: LiveChatService speaks
// the same filed v1 shape over real HTTPS/JSON to the station
// address in Settings. Stub stays the default and is plainly
// labeled test only; live mode never pretends the stub is the
// studio, and until the service answers it says so plainly.

public enum ChatRoomState
{
    Closed,
    Question,
    Chill
}

public sealed record ChatState(
    ChatRoomState State,
    string? HostPrompt,
    bool RequestsOpen,
    int GuidelinesVersion,
    string? ErrorCode)
{
    public string Signature =>
        $"{State}|{HostPrompt}|{RequestsOpen}|{GuidelinesVersion}|{ErrorCode}";

    // Plain words for the state, requests kept separate from chat.
    public string PlainWords => ErrorCode is not null
        ? ChatErrors.PlainWords(ErrorCode)
        : State switch
        {
            ChatRoomState.Question =>
                $"Chat is open. The host asks: {HostPrompt}",
            ChatRoomState.Chill =>
                "Chat is open. Chill and chat time.",
            _ => "Chat is closed."
        };

    public string RequestsWords => RequestsOpen
        ? "Prayer and song requests are open."
        : "Prayer and song requests are closed. Prayer always has its own Prayer Requests section.";
}

public static class ChatErrors
{
    // Every error the stub can return, in plain words.
    public static string PlainWords(string code) => code switch
    {
        "not_answering" =>
            "Live host chat is not answering yet.",
        "unreachable" =>
            "The chat service could not be reached. Nothing was sent. Try again in a little while.",
        "name_taken" =>
            "That display name is already in the room. Choose another name and join again.",
        "session_expired" =>
            "Your chat session ended. Join again with your display name to come back in.",
        "guidelines_changed" =>
            "The chat guidelines have changed. Please read and accept the new version before joining.",
        "room_closed" =>
            "The host has closed the chat. Nothing was sent.",
        "requests_closed" =>
            "Prayer and song requests are closed right now. Nothing was sent. " +
            "Prayer always has the Connect prayer form below, the any-time prayer road.",
        _ =>
            "Something went wrong with the chat. Nothing was sent. Try again in a little while."
    };
}

public sealed record JoinResult(
    bool Joined, string? ErrorCode, string? SessionToken = null);

public sealed record GuidelinesResult(
    int Version, IReadOnlyList<string> Paragraphs, string? ErrorCode);

// One shape, two sources: the local stub (test examples) and
// the live station service. The app picks by the Settings
// chat-source switch; everything above this line is shared.
public interface IChatService
{
    Task<ChatState> GetStateAsync();
    Task<GuidelinesResult> GetGuidelinesAsync();
    Task<JoinResult> JoinAsync(
        string displayName, int guidelinesVersion, string clientId);
    void ResetForJoin(string displayName);
    Task<MessagesResult> GetMessagesAsync(string? sessionToken);
    Task<SendResult> SendAsync(string? sessionToken,
        string displayName, string text, string clientMessageId);
    Task<RequestResult> SubmitRequestAsync(
        RequestKind kind, string text, string? name,
        bool mayBeAired, string clientRequestId,
        string clientId, string? sessionToken);
}

public sealed record ChatMessage(
    string Id, string? ClientMessageId, string Sender, string Text,
    bool IsOwn = false, bool TestOnly = true)
{
    public override string ToString() => IsOwn
        ? TestOnly
            ? $"{Sender} (you, test only, not live): {Text}"
            : $"{Sender} (you): {Text}"
        : $"{Sender}: {Text}";
}

public sealed record MessagesResult(
    IReadOnlyList<ChatMessage> Messages, string? ErrorCode);

public sealed record SendResult(
    bool Sent, bool Duplicate, ChatMessage? Message, string? ErrorCode);

public enum RequestKind { Prayer, Song }

public sealed record RequestResult(
    bool Sent, bool Duplicate, string? ErrorCode);

public sealed class StubChatService : IChatService
{
    // Example responses covering every state and error code.
    // Kenneth cycles through them with the clearly labeled test
    // button to check each one by ear. None of this is live.
    private static readonly (string Name, string TryThis, ChatState State)[] Scenarios =
    {
        ("closed, requests closed",
            "Try joining, and try sending a request. Both should refuse in plain words, and prayer should point to the Connect form below.",
            new(ChatRoomState.Closed, null, false, 1, null)),
        ("closed, requests open",
            "Chat is closed, but try the prayer and song request form. Requests have their own switch, so a request should work here without joining chat.",
            new(ChatRoomState.Closed, null, true, 1, null)),
        ("question, requests open",
            "Join chat to hear the host's question and read messages, and try a prayer or song request.",
            new(ChatRoomState.Question,
                "What song has been on your heart this week?", true, 1, null)),
        ("chill, requests closed",
            "Join chat and read messages, then try a request. Chat is open but requests are closed, so the request should refuse and name the Connect form below.",
            new(ChatRoomState.Chill, null, false, 1, null)),
        ("chill, requests open",
            "Join chat, read and send messages, and try a prayer or song request. Everything example-open here.",
            new(ChatRoomState.Chill, null, true, 1, null)),
        ("error, service unreachable",
            "Try joining, refreshing messages, or sending a request. Each should say the service could not be reached and nothing was sent.",
            new(ChatRoomState.Closed, null, false, 1, "unreachable")),
        ("error, guidelines version risen",
            "Try joining. The draft guidelines should be presented again for acceptance. Requests are open, so a request should still work.",
            new(ChatRoomState.Chill, null, true, 2, "guidelines_changed")),
        ("error, display name taken",
            "Try joining. It should refuse the name in plain words. Requests are open, so a request should still work.",
            new(ChatRoomState.Chill, null, true, 1, "name_taken")),
        ("error, session expired",
            "If you are joined, this should leave chat and say the session ended. Join again to come back. Requests are open, so a request should still work.",
            new(ChatRoomState.Chill, null, true, 1, "session_expired")),
        ("error, room closed while joining",
            "Try joining. Chat should refuse as closed. Requests are open, so try a prayer or song request; it should still work.",
            new(ChatRoomState.Closed, null, true, 1, "room_closed")),
    };

    private int _scenario;

    public string ScenarioName => Scenarios[_scenario].Name;

    public string ScenarioTryThis => Scenarios[_scenario].TryThis;

    public void CycleScenario() =>
        _scenario = (_scenario + 1) % Scenarios.Length;

    // In the live shape this is one HTTPS GET, polled every
    // 5 seconds while the chat place is open.
    public Task<ChatState> GetStateAsync() =>
        Task.FromResult(Scenarios[_scenario].State);

    // Display name only, no account. The stub joins only when the
    // example room is open and carries no join error.
    public Task<GuidelinesResult> GetGuidelinesAsync() =>
        Task.FromResult(new GuidelinesResult(
            ChatGuidelines.DraftVersion, ChatGuidelines.Paragraphs, null));

    public Task<JoinResult> JoinAsync(
        string displayName, int guidelinesVersion, string clientId)
    {
        var state = Scenarios[_scenario].State;
        if (state.ErrorCode is "name_taken" or "session_expired"
            or "unreachable" or "guidelines_changed")
        {
            return Task.FromResult(new JoinResult(false, state.ErrorCode));
        }
        if (state.State == ChatRoomState.Closed)
        {
            return Task.FromResult(new JoinResult(false, "room_closed"));
        }
        return Task.FromResult(new JoinResult(true, null));
    }
    // ---- Slice 2: messages (local stub, not live) ----

    private readonly List<ChatMessage> _messages = new();
    private readonly Dictionary<string, ChatMessage> _byClientId = new();
    private int _messageStep;
    private int _nextId = 1;

    // A fresh opening each join. The stub seeds more than 100
    // example messages so the most-recent-100 rule is exercised;
    // GetMessagesAsync returns only the last 100.
    public void ResetForJoin(string displayName)
    {
        _messages.Clear();
        _byClientId.Clear();
        _messageStep = 0;
        _nextId = 1;
        for (var i = 1; i <= 97; i++)
        {
            Add("Example listener " + i,
                "Test example message " + i + ". Not live.");
        }
        Add("Host (test example)",
            "Welcome in. This is a test example room, not live.");
        Add("Example listener Ruth",
            "Glad to be here for the show. Test example only.");
        Add("Example listener Samuel",
            "That last song blessed me. Test example only.");
        Add("Example listener Grace",
            "Praying along from home. Test example only.");
        Add("Host (test example)",
            "Share when you are ready. Test example only.");
        Add("Example listener Miriam",
            "Thank you, host. Test example only.");
        Add("Example listener Thomas",
            "Listening with family tonight. Test example only.");
        Add("Example listener Esther",
            "Amen. Test example only.");
    }

    private ChatMessage Add(string sender, string text,
        string? clientMessageId = null, bool isOwn = false)
    {
        var message = new ChatMessage(
            "stub-" + _nextId++, clientMessageId, sender, text, isOwn);
        _messages.Add(message);
        if (clientMessageId is not null)
        {
            _byClientId[clientMessageId] = message;
        }
        return message;
    }

    private string? MessageError()
    {
        var state = Scenarios[_scenario].State;
        if (state.ErrorCode is not null)
        {
            return state.ErrorCode;
        }
        return state.State == ChatRoomState.Closed ? "room_closed" : null;
    }

    // In the live shape this is one HTTPS GET polled every
    // 5 seconds. Each stub fetch advances one example step:
    // a message arrives, another arrives, one is removed
    // silently, then the host speaks. Removal is never
    // announced by the app; the message simply is gone.
    public Task<MessagesResult> GetMessagesAsync(string? sessionToken)
    {
        var error = MessageError();
        if (error is not null)
        {
            return Task.FromResult(new MessagesResult(
                Array.Empty<ChatMessage>(), error));
        }
        _messageStep++;
        switch (_messageStep)
        {
            case 2:
                Add("Example listener Ruth",
                    "A new test example message just arrived.");
                break;
            case 3:
                Add("Example listener Samuel",
                    "Another test example message, arriving quietly.");
                break;
            case 4:
                var removed = _messages.FirstOrDefault(
                    m => m.Text.StartsWith("Test example message 50."));
                if (removed is not null)
                {
                    _messages.Remove(removed);
                }
                break;
            case 5:
                Add("Host (test example)",
                    "Thank you for sharing, everyone. Test example only.");
                break;
        }
        var recent = _messages.TakeLast(100).ToList();
        return Task.FromResult(new MessagesResult(recent, null));
    }

    // Send carries a client_message_id so a retry after a
    // dropped connection never doubles the message: the stub
    // (and the live service) returns the first copy and marks
    // the retry a duplicate.
    public Task<SendResult> SendAsync(string? sessionToken,
        string displayName, string text, string clientMessageId)
    {
        if (_byClientId.TryGetValue(clientMessageId, out var existing))
        {
            return Task.FromResult(
                new SendResult(true, true, existing, null));
        }
        var error = MessageError();
        if (error is not null)
        {
            return Task.FromResult(
                new SendResult(false, false, null, error));
        }
        var message = Add(displayName, text, clientMessageId, isOwn: true);
        return Task.FromResult(new SendResult(true, false, message, null));
    }

    // ---- Slice 3: prayer and song requests (local stub) ----
    // Requests travel on their own road, separate from chat:
    // they need only the requests switch open, not a joined
    // chat. Private by default; may-be-aired is the sender's
    // plain yes, never assumed. A client request id dedupes
    // retries so a request never doubles.
    private readonly Dictionary<string, string> _requestsByClientId = new();

    public Task<RequestResult> SubmitRequestAsync(
        RequestKind kind, string text, string? name,
        bool mayBeAired, string clientRequestId,
        string clientId, string? sessionToken)
    {
        // The stub accepts the app client_id on unjoined
        // requests, exactly as the filed shape now does.
        if (_requestsByClientId.ContainsKey(clientRequestId))
        {
            return Task.FromResult(new RequestResult(true, true, null));
        }
        var state = Scenarios[_scenario].State;
        if (state.ErrorCode == "unreachable")
        {
            return Task.FromResult(
                new RequestResult(false, false, "unreachable"));
        }
        if (!state.RequestsOpen)
        {
            return Task.FromResult(
                new RequestResult(false, false, "requests_closed"));
        }
        _requestsByClientId[clientRequestId] =
            $"{kind}|{name}|{mayBeAired}|{text}";
        return Task.FromResult(new RequestResult(true, false, null));
    }
}

public static class ChatGuidelines
{
    // Draft version 1, not published. Final wording is Nasko's
    // call; this text follows the draft Devlin sent on
    // 2026-12-22 and must not be presented as final.
    public const int DraftVersion = 1;

    public static readonly string[] Paragraphs =
    {
        "Draft Live Host Chat Guidelines, version 1. This draft is " +
        "not published yet, and the final wording is Nasko's call.",
        "Respect everyone. Every person in the room matters, " +
        "including the hosts and the other listeners.",
        "Keep it clean and kind. No foul language, no insults, " +
        "and no arguing with other listeners.",
        "Stay with the room. Keep to the show and the host's " +
        "question while chat is open.",
        "Use your own name. Join with a display name that is " +
        "yours; do not pretend to be someone else.",
        "Protect privacy. Do not share your own or anyone " +
        "else's private details, such as addresses or phone numbers.",
        "Prayer and song requests go through the request door, " +
        "not the chat. They are private by default and go on air " +
        "only when the sender says they may.",
        "Ava and the hosts watch over the chat. Messages that " +
        "break these guidelines are removed, with no explanation " +
        "given at the time. These guidelines are the explanation, " +
        "so please read them before joining."
    };
}

// ---- Live station client (filed v1 shape, real HTTPS/JSON) ----
// Endpoints under the Settings base address: state, guidelines,
// join, messages, requests. 10-second timeout. Until the
// station service answers, every call returns not_answering
// and the app says plainly that live host chat is not
// answering yet; it never falls back to stub examples.
public sealed class LiveChatService : IChatService
{
    private readonly Func<string> _baseAddress;
    private static readonly System.Net.Http.HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    static LiveChatService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "BlindCommunityRadio-Windows/0.1.10");
    }

    public LiveChatService(Func<string> baseAddress) =>
        _baseAddress = baseAddress;

    private string Url(string endpoint)
    {
        var baseAddress = _baseAddress().Trim();
        if (!baseAddress.EndsWith('/'))
        {
            baseAddress += "/";
        }
        return baseAddress + endpoint;
    }

    private async Task<System.Text.Json.JsonDocument?> CallAsync(
        System.Net.Http.HttpMethod method, string endpoint,
        object? body = null, string? sessionToken = null)
    {
        using var request = new System.Net.Http.HttpRequestMessage(
            method, Url(endpoint));
        if (sessionToken is not null)
        {
            request.Headers.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Bearer", sessionToken);
        }
        if (body is not null)
        {
            request.Content = new System.Net.Http.StringContent(
                System.Text.Json.JsonSerializer.Serialize(body),
                System.Text.Encoding.UTF8, "application/json");
        }
        using var response = await Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        try
        {
            return System.Text.Json.JsonDocument.Parse(text);
        }
        catch
        {
            return null;
        }
    }

    private static string? Str(System.Text.Json.JsonElement e,
        params string[] names)
    {
        foreach (var name in names)
        {
            if (e.ValueKind == System.Text.Json.JsonValueKind.Object &&
                e.TryGetProperty(name, out var v) &&
                v.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                return v.GetString();
            }
        }
        return null;
    }

    private static bool Bool(System.Text.Json.JsonElement e,
        params string[] names)
    {
        foreach (var name in names)
        {
            if (e.ValueKind == System.Text.Json.JsonValueKind.Object &&
                e.TryGetProperty(name, out var v) &&
                v.ValueKind is System.Text.Json.JsonValueKind.True
                    or System.Text.Json.JsonValueKind.False)
            {
                return v.GetBoolean();
            }
        }
        return false;
    }

    private static int Int(System.Text.Json.JsonElement e, int fallback,
        params string[] names)
    {
        foreach (var name in names)
        {
            if (e.ValueKind == System.Text.Json.JsonValueKind.Object &&
                e.TryGetProperty(name, out var v) &&
                v.ValueKind == System.Text.Json.JsonValueKind.Number &&
                v.TryGetInt32(out var n))
            {
                return n;
            }
        }
        return fallback;
    }

    private static string? ErrorOf(System.Text.Json.JsonDocument? doc) =>
        doc is null ? "not_answering"
        : Str(doc.RootElement, "error", "error_code", "code");

    public async Task<ChatState> GetStateAsync()
    {
        try
        {
            using var doc = await CallAsync(
                System.Net.Http.HttpMethod.Get, "state");
            if (doc is null)
            {
                return new ChatState(ChatRoomState.Closed, null,
                    false, ChatGuidelines.DraftVersion, "not_answering");
            }
            var root = doc.RootElement;
            var error = ErrorOf(doc);
            var state = Str(root, "state", "chat_state") switch
            {
                "question" => ChatRoomState.Question,
                "chill" => ChatRoomState.Chill,
                _ => ChatRoomState.Closed
            };
            return new ChatState(state,
                Str(root, "host_prompt", "prompt", "question"),
                Bool(root, "requests_open", "requestsOpen"),
                Int(root, ChatGuidelines.DraftVersion,
                    "guidelines_version", "guidelinesVersion"),
                error);
        }
        catch
        {
            return new ChatState(ChatRoomState.Closed, null, false,
                ChatGuidelines.DraftVersion, "not_answering");
        }
    }

    public async Task<GuidelinesResult> GetGuidelinesAsync()
    {
        try
        {
            using var doc = await CallAsync(
                System.Net.Http.HttpMethod.Get, "guidelines");
            if (doc is null || ErrorOf(doc) is not null)
            {
                return new GuidelinesResult(ChatGuidelines.DraftVersion,
                    Array.Empty<string>(),
                    ErrorOf(doc) ?? "not_answering");
            }
            var root = doc.RootElement;
            var paragraphs = new List<string>();
            if (root.TryGetProperty("paragraphs", out var list) &&
                list.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind ==
                        System.Text.Json.JsonValueKind.String)
                    {
                        paragraphs.Add(item.GetString() ?? "");
                    }
                }
            }
            else if (Str(root, "text", "guidelines") is { } text)
            {
                paragraphs.AddRange(text.Split(
                    new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries));
            }
            return new GuidelinesResult(
                Int(root, ChatGuidelines.DraftVersion,
                    "version", "guidelines_version"),
                paragraphs, null);
        }
        catch
        {
            return new GuidelinesResult(ChatGuidelines.DraftVersion,
                Array.Empty<string>(), "not_answering");
        }
    }

    public async Task<JoinResult> JoinAsync(
        string displayName, int guidelinesVersion, string clientId)
    {
        try
        {
            using var doc = await CallAsync(
                System.Net.Http.HttpMethod.Post, "join", new
                {
                    display_name = displayName,
                    guidelines_version = guidelinesVersion,
                    client_id = clientId
                });
            if (doc is null)
            {
                return new JoinResult(false, "not_answering");
            }
            if (ErrorOf(doc) is { } error)
            {
                return new JoinResult(false, error);
            }
            return new JoinResult(true, null,
                Str(doc.RootElement, "session_token", "token", "session"));
        }
        catch
        {
            return new JoinResult(false, "not_answering");
        }
    }

    public void ResetForJoin(string displayName)
    {
        // Live room is the station's; nothing local to seed.
    }

    private static ChatMessage ParseMessage(
        System.Text.Json.JsonElement e) => new(
        Str(e, "id", "message_id") ?? Guid.NewGuid().ToString("N"),
        Str(e, "client_message_id"),
        Str(e, "sender", "display_name", "name") ?? "Listener",
        Str(e, "text", "message", "body") ?? "",
        Bool(e, "is_own", "own"),
        TestOnly: false);

    public async Task<MessagesResult> GetMessagesAsync(string? sessionToken)
    {
        try
        {
            using var doc = await CallAsync(
                System.Net.Http.HttpMethod.Get, "messages",
                sessionToken: sessionToken);
            if (doc is null)
            {
                return new MessagesResult(
                    Array.Empty<ChatMessage>(), "not_answering");
            }
            if (ErrorOf(doc) is { } error)
            {
                return new MessagesResult(
                    Array.Empty<ChatMessage>(), error);
            }
            var root = doc.RootElement;
            var list = root.ValueKind ==
                       System.Text.Json.JsonValueKind.Array
                ? root
                : root.TryGetProperty("messages", out var m)
                    ? m : default;
            var messages = new List<ChatMessage>();
            if (list.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    messages.Add(ParseMessage(item));
                }
            }
            return new MessagesResult(
                messages.TakeLast(100).ToList(), null);
        }
        catch
        {
            return new MessagesResult(
                Array.Empty<ChatMessage>(), "not_answering");
        }
    }

    public async Task<SendResult> SendAsync(string? sessionToken,
        string displayName, string text, string clientMessageId)
    {
        try
        {
            using var doc = await CallAsync(
                System.Net.Http.HttpMethod.Post, "messages", new
                {
                    session_token = sessionToken,
                    display_name = displayName,
                    text,
                    client_message_id = clientMessageId
                }, sessionToken);
            if (doc is null)
            {
                return new SendResult(false, false, null, "not_answering");
            }
            if (ErrorOf(doc) is { } error)
            {
                return new SendResult(false, false, null, error);
            }
            ChatMessage? message = null;
            if (doc.RootElement.TryGetProperty("message", out var m) &&
                m.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                message = ParseMessage(m) with { IsOwn = true };
            }
            message ??= new ChatMessage(
                Str(doc.RootElement, "id", "message_id") ?? clientMessageId,
                clientMessageId, displayName, text,
                IsOwn: true, TestOnly: false);
            return new SendResult(true,
                Bool(doc.RootElement, "duplicate"), message, null);
        }
        catch
        {
            return new SendResult(false, false, null, "not_answering");
        }
    }

    // Requests accept a session token when joined, or the app
    // client_id when not; joining chat is never required.
    public async Task<RequestResult> SubmitRequestAsync(
        RequestKind kind, string text, string? name,
        bool mayBeAired, string clientRequestId,
        string clientId, string? sessionToken)
    {
        try
        {
            using var doc = await CallAsync(
                System.Net.Http.HttpMethod.Post, "requests", new
                {
                    kind = kind == RequestKind.Song ? "song" : "prayer",
                    text,
                    name,
                    display_name = name,
                    may_be_aired = mayBeAired,
                    client_request_id = clientRequestId,
                    client_id = clientId,
                    session_token = sessionToken
                }, sessionToken);
            if (doc is null)
            {
                return new RequestResult(false, false, "not_answering");
            }
            if (ErrorOf(doc) is { } error)
            {
                return new RequestResult(false, false, error);
            }
            return new RequestResult(true,
                Bool(doc.RootElement, "duplicate"), null);
        }
        catch
        {
            return new RequestResult(false, false, "not_answering");
        }
    }
}

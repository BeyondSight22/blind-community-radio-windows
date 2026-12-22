namespace BlindCommunityRadio;

// Live Host Chat, slice 1: state and door.
//
// The station chat service is not live yet. Everything here runs
// against a LOCAL STUB that returns example responses in the filed
// v1 shape (plain HTTPS/JSON polling, three states, requests on
// their own switch, display-name-only joining after accepting the
// guidelines). Nothing here talks to the studio, no message goes
// anywhere, and every surface that shows this says so plainly.
// When the station service answers, StubChatService is replaced by
// a real client with the same shape.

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
        : "Prayer and song requests are closed. Prayer always has the Connect door below.";
}

public static class ChatErrors
{
    // Every error the stub can return, in plain words.
    public static string PlainWords(string code) => code switch
    {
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
        _ =>
            "Something went wrong with the chat. Nothing was sent. Try again in a little while."
    };
}

public sealed record JoinResult(bool Joined, string? ErrorCode);

public sealed class StubChatService
{
    // Example responses covering every state and error code.
    // Kenneth cycles through them with the clearly labeled test
    // button to check each one by ear. None of this is live.
    private static readonly (string Name, ChatState State)[] Scenarios =
    {
        ("closed, requests closed",
            new(ChatRoomState.Closed, null, false, 1, null)),
        ("closed, requests open",
            new(ChatRoomState.Closed, null, true, 1, null)),
        ("question, requests open",
            new(ChatRoomState.Question,
                "What song has been on your heart this week?", true, 1, null)),
        ("chill, requests closed",
            new(ChatRoomState.Chill, null, false, 1, null)),
        ("chill, requests open",
            new(ChatRoomState.Chill, null, true, 1, null)),
        ("error, service unreachable",
            new(ChatRoomState.Closed, null, false, 1, "unreachable")),
        ("error, guidelines version risen",
            new(ChatRoomState.Chill, null, true, 2, "guidelines_changed")),
        ("error, display name taken",
            new(ChatRoomState.Chill, null, true, 1, "name_taken")),
        ("error, session expired",
            new(ChatRoomState.Chill, null, true, 1, "session_expired")),
        ("error, room closed while joining",
            new(ChatRoomState.Closed, null, true, 1, "room_closed")),
    };

    private int _scenario;

    public string ScenarioName => Scenarios[_scenario].Name;

    public void CycleScenario() =>
        _scenario = (_scenario + 1) % Scenarios.Length;

    // In the live shape this is one HTTPS GET, polled every
    // 5 seconds while the chat place is open.
    public Task<ChatState> GetStateAsync() =>
        Task.FromResult(Scenarios[_scenario].State);

    // Display name only, no account. The stub joins only when the
    // example room is open and carries no join error.
    public Task<JoinResult> JoinAsync(string displayName)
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

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace BlindCommunityRadio;

public partial class MainWindow : Window
{
    private static readonly string[] Places =
    {
        "Listen", "Shows", "Schedule", "Listening Updates",
        "Live Host Chat", "Birthdays", "Settings"
    };

    private readonly AppSettings _settings = SettingsStore.Load();
    private readonly Player _player = new();
    private readonly DispatcherTimer _titleTimer = new()
    {
        Interval = TimeSpan.FromSeconds(20)
    };
    private string? _lastTitle;
    private List<Episode> _episodes = new();
    private bool _showsLoaded;
    private bool _scheduleLoaded;
    private bool _updatesLoaded;

    // Live Host Chat slices 1-3: local stub, not live. State and
    // messages are polled every 5 seconds while the chat place is
    // open; state changes are announced once, messages append
    // quietly without speaking each line or moving the place.
    private readonly StubChatService _chat = new();
    private readonly DispatcherTimer _chatTimer = new()
    {
        Interval = TimeSpan.FromSeconds(5)
    };
    private ChatState? _chatState;
    private string? _joinedAs;
    private readonly ObservableCollection<ChatMessage> _messages = new();
    private string? _lastMessageError;
    private (string Text, string ClientMessageId)? _lastSend;
    private (RequestKind Kind, string Text, string Name,
        bool MayBeAired, string ClientRequestId)? _lastRequest;

    public MainWindow()
    {
        InitializeComponent();
        PlacesList.ItemsSource = Places;
        PlacesList.SelectedIndex = 0;
        PlacesList.SelectionChanged += (_, _) => ShowPlace(PlacesList.SelectedIndex);
        PlacesList.PreviewKeyDown += List_PreviewKeyDown;
        ShowsList.PreviewKeyDown += List_PreviewKeyDown;
        ShowsList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                PlayEpisodeButton_Click(ShowsList, new RoutedEventArgs());
                e.Handled = true;
            }
        };
        ShowsList.SelectionChanged += (_, _) => ShowEpisodeSummary();
        SettingsList.PreviewKeyDown += SettingsList_PreviewKeyDown;
        GuidelinesList.ItemsSource = ChatGuidelines.Paragraphs;
        GuidelinesList.PreviewKeyDown += List_PreviewKeyDown;
        MessagesList.ItemsSource = _messages;
        MessagesList.PreviewKeyDown += List_PreviewKeyDown;
        MessageBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                SendMessageButton_Click(MessageBox, new RoutedEventArgs());
                e.Handled = true;
            }
        };
        DisplayNameBox.Text = _settings.ChatDisplayName;
        RequestNameBox.Text = _settings.ChatDisplayName;
        _chatTimer.Tick += async (_, _) => await PollChatAsync();
        RefreshSettingsList();
        _titleTimer.Tick += async (_, _) => await CheckTitleAsync();
        Loaded += async (_, _) =>
        {
            // Claim focus after the window is shown, so the screen
            // reader lands on the places list.
            Dispatcher.BeginInvoke(() =>
            {
                FocusSelectedItem(PlacesList);
                Announce("Blind Community Radio. Listen selected. " +
                         "Arrow through the places, Tab moves into the place, " +
                         "Escape comes back to the places.");
            }, DispatcherPriority.Input);
            _titleTimer.Start();
            await CheckTitleAsync();
        };
        Closed += (_, _) =>
        {
            _titleTimer.Stop();
            _chatTimer.Stop();
            _player.Dispose();
        };
        PreviewKeyDown += Window_PreviewKeyDown;
    }

    private void Announce(string message)
    {
        StatusText.Text = message;
        AutomationProperties.SetName(StatusText, message);
        var peer = FrameworkElementAutomationPeer.FromElement(StatusText)
                   ?? FrameworkElementAutomationPeer.CreatePeerForElement(StatusText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void ShowPlace(int index)
    {
        var panels = new UIElement[]
        {
            ListenPanel, ShowsPanel, SchedulePanel, UpdatesPanel,
            ChatPanel, BirthdaysPanel, SettingsPanel
        };
        for (var i = 0; i < panels.Length; i++)
        {
            panels[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }
        if (index != 4)
        {
            _chatTimer.Stop();
        }
        switch (index)
        {
            case 1 when !_showsLoaded:
                _ = LoadShowsAsync();
                break;
            case 2 when !_scheduleLoaded:
                _ = LoadScheduleAsync();
                break;
            case 3 when !_updatesLoaded:
                _ = LoadUpdatesAsync();
                break;
            case 4:
                _ = EnterChatAsync();
                break;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F6)
        {
            // F6 moves between the places list and the open place.
            if (PlacesList.IsKeyboardFocusWithin)
            {
                FocusPlaceContent();
            }
            else
            {
                FocusSelectedItem(PlacesList);
                Announce($"Places. {Places[PlacesList.SelectedIndex]} selected.");
            }
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && PlacesList.SelectedIndex == 4 &&
                 _joinedAs is not null)
        {
            _ = RefreshMessagesAsync(manual: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !PlacesList.IsKeyboardFocusWithin)
        {
            FocusSelectedItem(PlacesList);
            Announce($"Places. {Places[PlacesList.SelectedIndex]} selected.");
            e.Handled = true;
        }
    }

    private void FocusPlaceContent()
    {
        switch (PlacesList.SelectedIndex)
        {
            case 0: PlayStopButton.Focus(); break;
            case 1: FocusSelectedItem(ShowsList); break;
            case 2: ScheduleTextBox.Focus(); break;
            case 3: UpdatesTextBox.Focus(); break;
            case 4: CycleStubButton.Focus(); break;
            case 5: BirthdayNameBox.Focus(); break;
            case 6: FocusSelectedItem(SettingsList); break;
        }
    }

    // Focus follows selection, so the screen reader reads the item
    // the arrows land on.
    private static void FocusSelectedItem(ListBox list)
    {
        if (list.SelectedIndex < 0 && list.Items.Count > 0)
        {
            list.SelectedIndex = 0;
        }
        list.ScrollIntoView(list.SelectedItem);
        list.UpdateLayout();
        if (list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex)
                is ListBoxItem item)
        {
            item.Focus();
        }
        else
        {
            list.Focus();
        }
    }

    // First-letter navigation in lists, plus focus-follows-selection
    // on arrows, Home, and End.
    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not ListBox list)
        {
            return;
        }
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End)
        {
            Dispatcher.BeginInvoke(() => FocusSelectedItem(list),
                DispatcherPriority.Input);
            return;
        }
        if (e.Key >= Key.A && e.Key <= Key.Z &&
            Keyboard.Modifiers == ModifierKeys.None)
        {
            var letter = e.Key.ToString();
            var start = list.SelectedIndex + 1;
            for (var offset = 0; offset < list.Items.Count; offset++)
            {
                var i = (start + offset) % list.Items.Count;
                var text = list.Items[i]?.ToString() ?? "";
                // Match on the title after any "Show: " prefix too.
                var title = text.Contains(": ") ? text[(text.IndexOf(": ") + 2)..] : text;
                if (text.StartsWith(letter, StringComparison.OrdinalIgnoreCase) ||
                    title.StartsWith(letter, StringComparison.OrdinalIgnoreCase))
                {
                    list.SelectedIndex = i;
                    FocusSelectedItem(list);
                    e.Handled = true;
                    return;
                }
            }
            Announce($"Nothing starting with {letter}.");
            e.Handled = true;
        }
    }

    // ---- Listen ----

    private async Task CheckTitleAsync()
    {
        try
        {
            var title = await Station.FetchTitleAsync();
            if (title is not null)
            {
                _lastTitle = title;
            }
            // Empty title means resting words. A failed check keeps
            // the last true title rather than clearing it.
            var shown = _lastTitle is null
                ? "Blind Community Radio — live. Press play to listen. " +
                  "When the station names what is playing, the name will show here."
                : $"Now playing: {_lastTitle}";
            NowPlayingText.Text = shown;
            AutomationProperties.SetName(NowPlayingText, shown);
        }
        catch
        {
            // Keep the last true title on a failed check.
        }
    }

    private void PlayStopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_player.IsPlaying && _player.CurrentUrl == Station.StreamUrl)
        {
            StopPlayback();
            return;
        }
        try
        {
            Announce("Connecting to the station.");
            _player.Play(Station.StreamUrl, () => _settings);
            PlayStopButton.Content = "Stop the station";
            AutomationProperties.SetName(PlayStopButton, "Stop the station");
            Announce(_lastTitle is null
                ? "Playing Blind Community Radio, live."
                : $"Playing. Now playing: {_lastTitle}");
        }
        catch (Exception ex)
        {
            Announce($"The station could not be played. {ex.Message}");
        }
    }

    private void StopPlayback()
    {
        _player.Stop();
        PlayStopButton.Content = "Play the station";
        AutomationProperties.SetName(PlayStopButton, "Play the station");
        Announce("Stopped.");
    }

    private void StopButton_Click(object sender, RoutedEventArgs e) => StopPlayback();

    // ---- Shows ----

    private async Task LoadShowsAsync()
    {
        _showsLoaded = true;
        Announce("Loading shows.");
        try
        {
            _episodes = await Station.FetchEpisodesAsync();
            ShowsList.ItemsSource = _episodes;
            if (_episodes.Count > 0)
            {
                ShowsList.SelectedIndex = 0;
            }
            Announce($"Shows loaded. {_episodes.Count} episodes: Ability Corner " +
                     "and All Abilities Gospel. Enter or Play episode plays one.");
        }
        catch (Exception ex)
        {
            _showsLoaded = false;
            Announce($"Shows could not be loaded. {ex.Message}");
        }
    }

    private Episode? SelectedEpisode =>
        ShowsList.SelectedItem as Episode;

    private void ShowEpisodeSummary()
    {
        if (SelectedEpisode is { } episode)
        {
            EpisodeTextBox.Text = episode.Summary is null
                ? $"{episode.Display}\n\nNo summary for this episode yet. " +
                  "Read the words gives the full written words; " +
                  "Read captions gives the captions."
                : $"{episode.Display}\n\n{episode.Summary}";
        }
    }

    private void PlayEpisodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEpisode is not { } episode)
        {
            Announce("No episode selected.");
            return;
        }
        try
        {
            Announce($"Playing {episode.Display}.");
            _player.Play(episode.AudioUrl, () => _settings);
            PlayStopButton.Content = "Play the station";
            AutomationProperties.SetName(PlayStopButton, "Play the station");
        }
        catch (Exception ex)
        {
            Announce($"That episode could not be played. {ex.Message}");
        }
    }

    private async void ReadWordsButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEpisode is not { } episode)
        {
            Announce("No episode selected.");
            return;
        }
        if (!_settings.WordsShown)
        {
            Announce("Words are turned off in Settings. Turn Words shown on to read them.");
            return;
        }
        if (episode.TranscriptUrl is null)
        {
            Announce("No written words for this episode yet.");
            return;
        }
        Announce($"Loading the words for {episode.Title}.");
        try
        {
            EpisodeTextBox.Text = await Station.FetchWordsAsync(episode.TranscriptUrl);
            EpisodeTextBox.Focus();
            EpisodeTextBox.CaretIndex = 0;
            Announce("The full written words. Arrow through them; Escape returns to the places.");
        }
        catch (Exception ex)
        {
            Announce($"The words could not be loaded. {ex.Message}");
        }
    }

    private async void ReadCaptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEpisode is not { } episode)
        {
            Announce("No episode selected.");
            return;
        }
        if (!_settings.WordsShown)
        {
            Announce("Words are turned off in Settings. Turn Words shown on to read them.");
            return;
        }
        if (episode.CaptionsUrl is null)
        {
            Announce("No captions for this episode yet.");
            return;
        }
        Announce($"Loading captions for {episode.Title}.");
        try
        {
            EpisodeTextBox.Text = await Station.FetchWordsAsync(episode.CaptionsUrl);
            EpisodeTextBox.Focus();
            EpisodeTextBox.CaretIndex = 0;
            Announce("Captions. Arrow through them; Escape returns to the places.");
        }
        catch (Exception ex)
        {
            Announce($"Captions could not be loaded. {ex.Message}");
        }
    }

    // ---- Schedule and Listening Updates ----

    private async Task LoadScheduleAsync()
    {
        _scheduleLoaded = true;
        ScheduleTextBox.Text = "Loading the schedule.";
        ScheduleTextBox.Text = await Station.FetchScheduleAsync();
    }

    private async Task LoadUpdatesAsync()
    {
        _updatesLoaded = true;
        UpdatesTextBox.Text = "Loading Listening Updates.";
        try
        {
            UpdatesTextBox.Text = await Station.FetchListeningUpdatesAsync();
        }
        catch (Exception ex)
        {
            _updatesLoaded = false;
            UpdatesTextBox.Text = $"Listening Updates could not be loaded. {ex.Message}";
        }
    }


    // ---- Live Host Chat (slices 1-3: state, door, messages, requests; local stub) ----

    private async Task EnterChatAsync()
    {
        _chatTimer.Start();
        await PollChatAsync(announce: true);
    }

    private async Task PollChatAsync(bool announce = false)
    {
        var state = await _chat.GetStateAsync();
        var changed = _chatState is null ||
                      _chatState.Signature != state.Signature;
        _chatState = state;
        ChatStateText.Text = $"Not live yet. Test example: {state.PlainWords}";
        AutomationProperties.SetName(ChatStateText,
            $"Chat state, not live yet. {state.PlainWords}");
        RequestsStateText.Text =
            $"Not live yet. Test example: {state.RequestsWords}";
        AutomationProperties.SetName(RequestsStateText,
            $"Requests state, not live yet. {state.RequestsWords}");
        if (changed && (announce || PlacesList.SelectedIndex == 4))
        {
            Announce($"Not live yet. Example: {_chat.ScenarioName}. " +
                     $"{state.PlainWords} {state.RequestsWords} " +
                     $"Try this: {_chat.ScenarioTryThis}");
        }
        if (_joinedAs is not null)
        {
            await RefreshMessagesAsync(manual: false);
        }
    }

    private async void CycleStubButton_Click(object sender, RoutedEventArgs e)
    {
        _chat.CycleScenario();
        await PollChatAsync(announce: true);
    }

    private void ReadGuidelinesButton_Click(object sender, RoutedEventArgs e) =>
        ShowGuidelines();

    private void ShowGuidelines()
    {
        GuidelinesList.Visibility = Visibility.Visible;
        AcceptGuidelinesButton.Visibility =
            _settings.AcceptedGuidelinesVersion >= CurrentGuidelinesVersion
                ? Visibility.Collapsed
                : Visibility.Visible;
        GuidelinesList.SelectedIndex = 0;
        FocusSelectedItem(GuidelinesList);
        Announce("Draft guidelines, not published. Arrow through them " +
                 "paragraph by paragraph.");
    }

    private int CurrentGuidelinesVersion =>
        Math.Max(ChatGuidelines.DraftVersion,
                 _chatState?.GuidelinesVersion ?? ChatGuidelines.DraftVersion);

    private async void AcceptGuidelinesButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.AcceptedGuidelinesVersion = CurrentGuidelinesVersion;
        SettingsStore.Save(_settings);
        AcceptGuidelinesButton.Visibility = Visibility.Collapsed;
        Announce("Accepted.");
        await TryJoinAsync();
    }

    private async void JoinChatButton_Click(object sender, RoutedEventArgs e)
    {
        if (_joinedAs is not null)
        {
            LeaveChat();
            Announce("Left. Test only, not live.");
            return;
        }
        await TryJoinAsync();
    }

    private async Task TryJoinAsync()
    {
        var name = DisplayNameBox.Text.Trim();
        if (name.Length == 0)
        {
            Announce("A display name is needed to join. No account, just a name.");
            DisplayNameBox.Focus();
            return;
        }
        _settings.ChatDisplayName = name;
        SettingsStore.Save(_settings);
        if (RequestNameBox.Text.Trim().Length == 0)
        {
            RequestNameBox.Text = name;
        }
        if (_settings.AcceptedGuidelinesVersion < CurrentGuidelinesVersion)
        {
            Announce("Please read and accept the draft guidelines before joining.");
            ShowGuidelines();
            return;
        }
        var result = await _chat.JoinAsync(name);
        if (!result.Joined)
        {
            Announce(ChatErrors.PlainWords(result.ErrorCode ?? "unknown"));
            return;
        }
        _joinedAs = name;
        UpdateJoinButton();
        _chat.ResetMessages(name);
        _messages.Clear();
        _lastSend = null;
        RetrySendButton.Visibility = Visibility.Collapsed;
        MessagesPanel.Visibility = Visibility.Visible;
        await RefreshMessagesAsync(manual: false);
        Announce($"Joined as {name}. Test only, not live. " +
                 $"{_messages.Count} example messages. " +
                 "Nothing reaches the studio.");
        if (_messages.Count > 0)
        {
            MessagesList.SelectedIndex = _messages.Count - 1;
            FocusSelectedItem(MessagesList);
        }
    }

    private void LeaveChat()
    {
        _joinedAs = null;
        _messages.Clear();
        _lastSend = null;
        _lastMessageError = null;
        MessagesPanel.Visibility = Visibility.Collapsed;
        RetrySendButton.Visibility = Visibility.Collapsed;
        UpdateJoinButton();
    }

    // Quiet append: new messages join the end of the list and
    // removed ones leave silently. Selection and focus stay
    // where the person put them; nothing is spoken per line.
    // Manual refresh (F5 or the button) reports the count.
    private async Task RefreshMessagesAsync(bool manual)
    {
        if (_joinedAs is null)
        {
            return;
        }
        var result = await _chat.GetMessagesAsync();
        if (result.ErrorCode is not null)
        {
            // The state announcement already spoke this once;
            // do not say the same error twice on a poll.
            if (manual || (_lastMessageError != result.ErrorCode &&
                           result.ErrorCode != _chatState?.ErrorCode &&
                           result.ErrorCode != "room_closed"))
            {
                Announce(ChatErrors.PlainWords(result.ErrorCode));
            }
            _lastMessageError = result.ErrorCode;
            if (result.ErrorCode == "session_expired")
            {
                LeaveChat();
            }
            return;
        }
        _lastMessageError = null;
        var known = _messages.Select(m => m.Id).ToHashSet();
        var incoming = result.Messages.Where(m => !known.Contains(m.Id)).ToList();
        var keep = result.Messages.Select(m => m.Id).ToHashSet();
        var selectedId = (MessagesList.SelectedItem as ChatMessage)?.Id;
        var hadFocus = MessagesList.IsKeyboardFocusWithin;
        for (var i = _messages.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(_messages[i].Id) &&
                !_messages[i].IsOwn)
            {
                _messages.RemoveAt(i);
            }
        }
        foreach (var message in incoming)
        {
            _messages.Add(message);
        }
        if (selectedId is not null)
        {
            var at = _messages.ToList().FindIndex(m => m.Id == selectedId);
            if (at >= 0)
            {
                MessagesList.SelectedIndex = at;
            }
            else if (_messages.Count > 0)
            {
                // The selected message was removed silently;
                // land on the nearest one without speaking.
                MessagesList.SelectedIndex =
                    Math.Min(MessagesList.SelectedIndex, _messages.Count - 1);
                if (hadFocus)
                {
                    FocusSelectedItem(MessagesList);
                }
            }
        }
        if (manual)
        {
            Announce(incoming.Count == 0
                ? $"No new messages. {_messages.Count} messages. Test only, not live."
                : $"{incoming.Count} new. {_messages.Count} messages. Test only, not live.");
        }
    }

    private async void RefreshMessagesButton_Click(object sender, RoutedEventArgs e) =>
        await RefreshMessagesAsync(manual: true);

    private async void SendMessageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_joinedAs is null)
        {
            Announce("Join first. Test only, not live.");
            return;
        }
        var text = MessageBox.Text.Trim();
        if (text.Length == 0)
        {
            Announce("Type a message first.");
            MessageBox.Focus();
            return;
        }
        // One client_message_id per draft: a retry of the same
        // draft reuses it, so the message never doubles.
        var clientMessageId =
            _lastSend is { } last && last.Text == text
                ? last.ClientMessageId
                : Guid.NewGuid().ToString("N");
        await SendChatAsync(text, clientMessageId);
    }

    private async void RetrySendButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastSend is not { } last)
        {
            Announce("Nothing to retry. Test only, not live.");
            return;
        }
        await SendChatAsync(last.Text, last.ClientMessageId);
    }

    private async Task SendChatAsync(string text, string clientMessageId)
    {
        var result = await _chat.SendAsync(_joinedAs!, text, clientMessageId);
        if (!result.Sent)
        {
            _lastSend = (text, clientMessageId);
            Announce(ChatErrors.PlainWords(result.ErrorCode ?? "unknown"));
            if (result.ErrorCode == "session_expired")
            {
                LeaveChat();
            }
            return;
        }
        _lastSend = (text, clientMessageId);
        RetrySendButton.Visibility = Visibility.Visible;
        if (result.Duplicate)
        {
            Announce("Retry received. No double message. Test only, not live.");
            return;
        }
        if (result.Message is not null &&
            _messages.All(m => m.Id != result.Message.Id))
        {
            _messages.Add(result.Message);
        }
        MessageBox.Text = "";
        Announce("Sent in this test only. Not live; nothing reached the studio.");
    }


    // Slice 3: prayer and song requests on their own road.
    // No joining needed; only the requests switch matters.
    // Private by default: may-be-aired starts unticked, resets
    // to unticked after each send, and the confirmation echoes
    // the person's own terms. Test only, nothing reaches the
    // studio; the Connect form below is the real prayer road.
    private async void SendRequestButton_Click(object sender, RoutedEventArgs e)
    {
        var text = RequestTextBox.Text.Trim();
        if (text.Length == 0)
        {
            Announce("Type your prayer or song request first. Test only, not live.");
            RequestTextBox.Focus();
            return;
        }
        var kind = RequestKindBox.SelectedIndex == 1
            ? RequestKind.Song : RequestKind.Prayer;
        var name = RequestNameBox.Text.Trim();
        var mayBeAired = RequestMayBeAiredBox.IsChecked == true;
        var clientRequestId =
            _lastRequest is { } last && last.Kind == kind &&
            last.Text == text && last.Name == name &&
            last.MayBeAired == mayBeAired
                ? last.ClientRequestId
                : Guid.NewGuid().ToString("N");
        await SubmitRequestAsync(kind, text, name, mayBeAired, clientRequestId);
    }

    private async void RetryRequestButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastRequest is not { } last)
        {
            Announce("Nothing to retry. Test only, not live.");
            return;
        }
        await SubmitRequestAsync(last.Kind, last.Text, last.Name,
            last.MayBeAired, last.ClientRequestId);
    }

    private async Task SubmitRequestAsync(RequestKind kind, string text,
        string name, bool mayBeAired, string clientRequestId)
    {
        var result = await _chat.SubmitRequestAsync(
            kind, text, name.Length == 0 ? null : name,
            mayBeAired, clientRequestId);
        if (!result.Sent)
        {
            Announce(ChatErrors.PlainWords(result.ErrorCode ?? "unknown"));
            return;
        }
        _lastRequest = (kind, text, name, mayBeAired, clientRequestId);
        RetryRequestButton.Visibility = Visibility.Visible;
        if (result.Duplicate)
        {
            Announce("Retry received. No double request. Test only, not live.");
            return;
        }
        RequestTextBox.Text = "";
        RequestMayBeAiredBox.IsChecked = false;
        var kindWords = kind == RequestKind.Song
            ? "Song request" : "Prayer request";
        var airWords = mayBeAired
            ? "You said the hosts may share it on air."
            : "Private: the hosts may not share it on air.";
        Announce($"{kindWords} received in this test only. {airWords} " +
                 "Not live; nothing reached the studio.");
    }

    private void UpdateJoinButton()
    {
        var label = _joinedAs is null
            ? "Join chat (test only, not live)"
            : $"Leave chat, joined as {_joinedAs} (test only, not live)";
        JoinChatButton.Content = label;
        AutomationProperties.SetName(JoinChatButton, label);
    }

    // ---- Forms ----

    private async void SendBirthdayButton_Click(object sender, RoutedEventArgs e)
    {
        var name = BirthdayNameBox.Text.Trim();
        var birthday = BirthdayDateBox.Text.Trim();
        if (name.Length == 0 || birthday.Length == 0)
        {
            Announce("A name to announce and a birthday are both needed.");
            (name.Length == 0 ? BirthdayNameBox : BirthdayDateBox).Focus();
            return;
        }
        Announce("Sending the birthday to the studio.");
        try
        {
            await Station.PostFormAsync("birthday-form", new Dictionary<string, string>
            {
                ["form"] = "birthday",
                ["name"] = name,
                ["birthday"] = birthday,
                ["message"] = BirthdayMessageBox.Text.Trim()
            });
            Announce($"Birthday sent for {name}. Thank you.");
            BirthdayNameBox.Text = "";
            BirthdayDateBox.Text = "";
            BirthdayMessageBox.Text = "";
        }
        catch (Exception ex)
        {
            Announce($"The birthday could not be sent. {ex.Message}");
        }
    }

    private async void SendPrayerButton_Click(object sender, RoutedEventArgs e)
    {
        var details = PrayerDetailsBox.Text.Trim();
        if (details.Length == 0 && PrayerUnspokenBox.IsChecked != true)
        {
            Announce("Details are needed, or tick Unspoken to share only that you have a request.");
            PrayerDetailsBox.Focus();
            return;
        }
        Announce("Sending to the studio.");
        try
        {
            var fields = new Dictionary<string, string>
            {
                ["form"] = "prayer",
                ["name"] = PrayerNameBox.Text.Trim(),
                ["email"] = PrayerEmailBox.Text.Trim(),
                ["type"] = PrayerTypeBox.SelectedIndex == 1 ? "praise" : "prayer",
                ["details"] = details
            };
            if (PrayerUnspokenBox.IsChecked == true)
            {
                fields["unspoken"] = "on";
            }
            if (PrayerPrivateBox.IsChecked == true)
            {
                fields["keep-private"] = "on";
            }
            await Station.PostFormAsync("prayer-form", fields);
            Announce("Sent to the studio. " +
                     (PrayerPrivateBox.IsChecked == true
                         ? "It will be kept private and not shared on air."
                         : "Thank you."));
            PrayerDetailsBox.Text = "";
        }
        catch (Exception ex)
        {
            Announce($"It could not be sent. {ex.Message}");
        }
    }

    // ---- Settings ----

    private string[] SettingLines() => new[]
    {
        $"Hearing mode: {_settings.HearingMode}",
        $"Balance step: {_settings.BalanceStep} of 20" +
            (_settings.HearingMode == "Immersive" ? " (rests under Immersive)" : ""),
        $"Words shown: {(_settings.WordsShown ? "On" : "Off")}"
    };

    private void RefreshSettingsList()
    {
        var index = SettingsList.SelectedIndex;
        SettingsList.ItemsSource = SettingLines();
        SettingsList.SelectedIndex = Math.Max(0, index);
    }

    private void SettingsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End)
        {
            Dispatcher.BeginInvoke(() => FocusSelectedItem(SettingsList),
                DispatcherPriority.Input);
            return;
        }
        if (e.Key is not (Key.Left or Key.Right))
        {
            return;
        }
        var direction = e.Key == Key.Right ? 1 : -1;
        switch (SettingsList.SelectedIndex)
        {
            case 0:
                var modes = new[] { "Immersive", "Balanced", "Mono" };
                var at = Array.IndexOf(modes, _settings.HearingMode);
                _settings.HearingMode = modes[(at + direction + modes.Length) % modes.Length];
                Announce(_settings.HearingMode);
                break;
            case 1:
                _settings.BalanceStep = Math.Clamp(_settings.BalanceStep + direction, 0, 20);
                Announce($"{_settings.BalanceStep}" +
                         (_settings.BalanceStep == 10 ? ", centre" : ""));
                break;
            case 2:
                _settings.WordsShown = !_settings.WordsShown;
                Announce(_settings.WordsShown ? "On" : "Off");
                break;
        }
        SettingsStore.Save(_settings);
        RefreshSettingsList();
        FocusSelectedItem(SettingsList);
        e.Handled = true;
    }
}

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
    private static readonly string[] Sections =
    {
        "Listen", "Radio and Podcasts", "Announcements", "Schedule", "Listening Updates",
        "Prayer Requests", "Feedback", "Message studio", "PostTube", "Birthdays", "Settings"
    };
    private bool _inChat;
    // Slice 5 placement: Radio and Podcasts -> Shows -> program
    // -> Live Host Chat inside the program. _navLevel names where
    // the RadioNavList menu currently stands so Back and Escape
    // return one level, and _abilityReturn remembers whether
    // Ability Corner was entered from Podcasts or from Shows.
    private string _navLevel = "top";
    private string _abilityReturn = "Podcasts";
    private string _radioCategory = "Radio";
    private int? _season;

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
    // Slice 3 announcements/schedule: stub default, live plainly
    // not answering until the station service does. Poll quietly;
    // a new notify item announces once, seen ids never repeat.
    private readonly StubStationFeed _feedStub = new();
    private bool AppLiveMode => _settings.AppSource == "Live";
    private readonly DispatcherTimer _announcementsTimer = new()
    { Interval = TimeSpan.FromMinutes(5) };
    private readonly DispatcherTimer _scheduleTimer = new()
    { Interval = TimeSpan.FromHours(1) };
    private bool _feedErrorSaid;
    private string _standingSchedule = "";

    // Slice 4 feedback and Message studio: stub default, live
    // plainly not answering until the station service does.
    private readonly StubStudioService _studioStub = new();
    private readonly LiveStudioService _studioLive = new();
    private bool StudioLiveMode => _settings.FeedbackSource == "Live";
    private IStudioService _studio => StudioLiveMode ? _studioLive : _studioStub;
    private readonly VoiceRecorder _recorder = new();
    private readonly DispatcherTimer _recordTimer = new()
    { Interval = TimeSpan.FromSeconds(1) };
    private StudioForm? _recordingForm;

    // One form's controls and draft: words, voice note, and the
    // last submission snapshot a retry resends unchanged.
    private sealed class StudioForm
    {
        public required StudioKind Kind;
        public required string Title;
        public required TextBlock Intro;
        public required Button CycleButton;
        public required TextBox NameBox;
        public required TextBox ContactBox;
        public required TextBlock TextLabel;
        public required TextBox TextBox;
        public required TextBlock RecordingStatus;
        public required Button RecordButton;
        public required Button SendButton;
        public required Button RetryButton;
        public byte[]? Wav;
        public double Seconds;
        public StudioSubmission? Last;
    }

    // Slice 6 PostTube: stub default, publishing waits for the
    // station account road; live says plainly when it does not
    // answer and never falls back to examples.
    private readonly StubPostTubeService _postTubeStub = new();
    private readonly LivePostTubeService _postTubeLive = new();
    private bool PostTubeLiveMode => _settings.PostTubeSource == "Live";
    private IPostTubeService _postTube =>
        PostTubeLiveMode ? _postTubeLive : _postTubeStub;
    private readonly ObservableCollection<PostTubeMedia> _postTubeMedia = new();
    private PostTubeMedia? _postTubeEditing;
    private PostTubeSubmission? _postTubeLast;
    private bool _postTubeSending;

    // Slice 7, the two doors. Exact indicator words from the
    // record. The public door is real today; the Network door
    // waits on the account road, so choosing it keeps listening
    // public and says so. Stub examples cycle public, waiting,
    // Network, each labeled test only; the Network example
    // changes nothing real and asks for no credentials. The
    // indicator announces once when it changes and is readable
    // on request; it never repeats itself.
    private const string PublicDoorWords =
        "You are listening through the public door.";
    private const string WaitingDoorWords =
        "The Network door is not open yet. " +
        "You are listening through the public door.";
    private const string NetworkDoorWords =
        "You are listening through the Network door.";
    private const string PremiereDoorWords =
        "This premiere plays on both doors.";
    // 0 = follow the saved choice, 1 = waiting example,
    // 2 = Network example (test only).
    private int _doorExample;

    private string DoorWords => _doorExample switch
    {
        1 => WaitingDoorWords,
        2 => NetworkDoorWords,
        _ => _settings.ListeningDoor == "Network"
            ? WaitingDoorWords : PublicDoorWords
    };

    private void RefreshDoorIndicator()
    {
        var words = DoorWords +
            (_doorExample == 2 ? " Test example only, not live." : "");
        DoorText.Text = words;
        AutomationProperties.SetName(DoorText, words);
    }

    private void SetListeningDoor(string door)
    {
        _settings.ListeningDoor = door;
        _doorExample = 0;
        SettingsStore.Save(_settings);
        RefreshDoorIndicator();
        RefreshSettingsList();
        Announce(DoorWords);
    }

    private void WhichDoorButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshDoorIndicator();
        Announce(DoorWords +
            (_doorExample == 2 ? " Test example only, not live." : ""));
    }

    private void PublicDoorButton_Click(object sender, RoutedEventArgs e) =>
        SetListeningDoor("Public");

    private void NetworkDoorButton_Click(object sender, RoutedEventArgs e) =>
        SetListeningDoor("Network");

    private void CycleDoorButton_Click(object sender, RoutedEventArgs e)
    {
        _doorExample = (_doorExample + 1) % 3;
        RefreshDoorIndicator();
        Announce(_doorExample switch
        {
            1 => "Test example only, not live: the Network door " +
                 "waiting. " + WaitingDoorWords +
                 " Press Which door am I on to hear it again, " +
                 "or cycle to the Network example.",
            2 => "Test example only, not live: the Network door " +
                 "open. " + NetworkDoorWords +
                 " Nothing real changed and no sign-in was asked " +
                 "for. Cycle again to return to your saved door.",
            _ => "Test example only, not live: back to your saved " +
                 "door. " + DoorWords
        });
    }

    private StudioForm _feedback = null!;
    private StudioForm _messageStudio = null!;
    private StudioForm CurrentStudioForm =>
        SectionsList.SelectedIndex == 7 ? _messageStudio : _feedback;

    // Live Host Chat slices 1-3: local stub, not live. State and
    // messages are polled every 5 seconds while the chat section is
    // open; state changes are announced once, messages append
    // quietly without speaking each line or moving their spot.
    private readonly StubChatService _stub = new();
    private readonly LiveChatService _live;
    private bool LiveMode => _settings.ChatSource == "Live";
    private IChatService _chat => LiveMode ? _live : _stub;
    private string? _sessionToken;
    private IReadOnlyList<string> _guidelineParagraphs =
        ChatGuidelines.Paragraphs;
    private int _guidelinesVersion = ChatGuidelines.DraftVersion;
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
        _live = new LiveChatService(() => _settings.ChatBaseAddress);
        if (_settings.ChatClientId.Length == 0)
        {
            _settings.ChatClientId = Guid.NewGuid().ToString("N");
            SettingsStore.Save(_settings);
        }
        InitializeComponent();
        SectionsList.ItemsSource = Sections;
        SectionsList.SelectedIndex = 0;
        SectionsList.SelectionChanged += (_, _) => ShowSection(SectionsList.SelectedIndex);
        SectionsList.PreviewKeyDown += List_PreviewKeyDown;
        RadioNavList.ItemsSource = new[] { "Radio", "Podcasts", "Shows" };
        RadioNavList.SelectedIndex = 0;
        RadioNavList.PreviewKeyDown += List_PreviewKeyDown;
        RadioNavList.PreviewKeyDown += RadioNav_PreviewKeyDown;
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
        AnnouncementsList.PreviewKeyDown += List_PreviewKeyDown;
        AnnouncementsList.SelectionChanged += (_, _) =>
            AnnouncementTextBox.Text =
                (AnnouncementsList.SelectedItem as StationItem)?.Readable ?? "";
        UpcomingList.PreviewKeyDown += List_PreviewKeyDown;
        UpcomingList.SelectionChanged += (_, _) =>
        {
            if (UpcomingList.SelectedItem is StationItem item)
            {
                ScheduleTextBox.Text = item.Readable + "\n\n" + _standingSchedule;
            }
        };
        PostTubeMediaList.ItemsSource = _postTubeMedia;
        PostTubeMediaList.PreviewKeyDown += List_PreviewKeyDown;
        PostTubeMediaList.SelectionChanged += PostTubeMediaList_SelectionChanged;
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
        _feedback = new StudioForm
        {
            Kind = StudioKind.Feedback, Title = "Feedback",
            Intro = FeedbackIntro, CycleButton = FeedbackCycleButton,
            NameBox = FeedbackNameBox, ContactBox = FeedbackContactBox,
            TextLabel = FeedbackTextLabel, TextBox = FeedbackTextBox,
            RecordingStatus = FeedbackRecordingStatus,
            RecordButton = FeedbackRecordButton,
            SendButton = FeedbackSendButton, RetryButton = FeedbackRetryButton
        };
        _messageStudio = new StudioForm
        {
            Kind = StudioKind.MessageStudio, Title = "Message studio",
            Intro = MessageStudioIntro, CycleButton = MessageStudioCycleButton,
            NameBox = MessageStudioNameBox, ContactBox = MessageStudioContactBox,
            TextLabel = MessageStudioTextLabel, TextBox = MessageStudioTextBox,
            RecordingStatus = MessageStudioRecordingStatus,
            RecordButton = MessageStudioRecordButton,
            SendButton = MessageStudioSendButton, RetryButton = MessageStudioRetryButton
        };
        _recordTimer.Tick += (_, _) =>
        {
            if (_recorder.IsRecording && _recorder.SecondsLeft <= 0)
            {
                StopRecording(maxReached: true);
            }
        };
        DisplayNameBox.Text = _settings.ChatDisplayName;
        RequestNameBox.Text = _settings.ChatDisplayName;
        ChatBaseAddressBox.Text = _settings.ChatBaseAddress;
        ChatBaseAddressBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                SaveChatBaseAddress();
                e.Handled = true;
            }
        };
        ChatBaseAddressBox.LostFocus += (_, _) => SaveChatBaseAddress(quiet: true);
        ApplyChatModeLabels();
        ApplyStudioModeLabels();
        ApplyPostTubeModeLabels();
        RefreshDoorIndicator();
        _chatTimer.Tick += async (_, _) => await PollChatAsync();
        _announcementsTimer.Tick += async (_, _) => await LoadAnnouncementsAsync();
        _scheduleTimer.Tick += async (_, _) => await LoadUpcomingAsync();
        RefreshSettingsList();
        _titleTimer.Tick += async (_, _) => await CheckTitleAsync();
        Loaded += async (_, _) =>
        {
            // Claim focus after the window is shown, so the screen
            // reader lands on the sections menu.
            Dispatcher.BeginInvoke(() =>
            {
                FocusSelectedItem(SectionsList);
                Announce("Blind Community Radio. Listen selected. " +
                         "Arrow through the sections, Tab moves into the place, " +
                         "Escape comes back to the sections.");
            }, DispatcherPriority.Input);
            _titleTimer.Start();
            _announcementsTimer.Start();
            _scheduleTimer.Start();
            ApplyFeedModeLabels();
            _ = LoadAnnouncementsAsync();
            _ = LoadUpcomingAsync();
            _ = LoadUpdatesAsync();
            await CheckTitleAsync();
        };
        Closed += (_, _) =>
        {
            _titleTimer.Stop();
            _chatTimer.Stop();
            _announcementsTimer.Stop();
            _scheduleTimer.Stop();
            _recordTimer.Stop();
            _recorder.Dispose();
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

    private void ShowSection(int index)
    {
        var panels = new UIElement[]
        {
            ListenPanel, RadioPanel, AnnouncementsPanel, SchedulePanel, UpdatesPanel,
            PrayerPanel, FeedbackPanel, MessageStudioPanel, PostTubePanel,
            BirthdaysPanel, SettingsPanel
        };
        for (var i = 0; i < panels.Length; i++)
        {
            panels[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }
        ChatPanel.Visibility = index == 1 && _inChat
            ? Visibility.Visible : Visibility.Collapsed;
        if (index == 1 && _inChat)
        {
            RadioPanel.Visibility = Visibility.Collapsed;
        }
        if (!(index == 1 && _inChat))
        {
            _chatTimer.Stop();
        }
        switch (index)
        {
            case 1 when !_showsLoaded:
                _ = LoadShowsAsync();
                break;
            case 2:
                _ = LoadAnnouncementsAsync(announceExample: true);
                break;
            case 3:
                _ = LoadScheduleAsync();
                _ = LoadUpcomingAsync(announceExample: true);
                break;
            case 4 when !_updatesLoaded:
                _ = LoadUpdatesAsync();
                break;
            case 6:
            case 7:
                AnnounceStudioExample();
                break;
            case 8:
                AnnouncePostTubeExample();
                break;
            case 1 when _inChat:
                _ = EnterChatAsync();
                break;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F6)
        {
            // F6 moves between the sections menu and the open place.
            if (SectionsList.IsKeyboardFocusWithin)
            {
                FocusSectionContent();
            }
            else
            {
                FocusSelectedItem(SectionsList);
                Announce($"Sections. {Sections[SectionsList.SelectedIndex]} selected.");
            }
            e.Handled = true;
        }
        else if (e.Key is Key.F2 or Key.F3 or Key.F4 &&
                 SectionsList.SelectedIndex is 6 or 7 &&
                 !SectionsList.IsKeyboardFocusWithin)
        {
            if (e.Key == Key.F2) ToggleRecording(CurrentStudioForm);
            else if (e.Key == Key.F3) PlayRecording(CurrentStudioForm);
            else SayTimeLeft(CurrentStudioForm);
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && SectionsList.SelectedIndex == 1 && _inChat &&
                 _joinedAs is not null)
        {
            _ = RefreshMessagesAsync(manual: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _inChat &&
                 SectionsList.SelectedIndex == 1 &&
                 !SectionsList.IsKeyboardFocusWithin)
        {
            BackToGospelProgram();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape &&
                 SectionsList.SelectedIndex == 1 &&
                 !SectionsList.IsKeyboardFocusWithin &&
                 _navLevel != "top" &&
                 (RadioNavList.IsKeyboardFocusWithin ||
                  ShowsList.IsKeyboardFocusWithin))
        {
            BackOneNavLevel();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !SectionsList.IsKeyboardFocusWithin)
        {
            FocusSelectedItem(SectionsList);
            Announce($"Sections. {Sections[SectionsList.SelectedIndex]} selected.");
            e.Handled = true;
        }
    }

    private void FocusSectionContent()
    {
        switch (SectionsList.SelectedIndex)
        {
            case 0: PlayStopButton.Focus(); break;
            case 1:
                if (_inChat)
                {
                    (LiveMode ? (UIElement)ReadGuidelinesButton
                              : CycleStubButton).Focus();
                }
                else
                {
                    FocusSelectedItem(RadioNavList);
                }
                break;
            case 2:
                if (AnnouncementsList.Items.Count > 0) FocusSelectedItem(AnnouncementsList);
                else (AppLiveMode ? (UIElement)AnnouncementTextBox : CycleFeedButton).Focus();
                break;
            case 3:
                if (UpcomingList.Items.Count > 0) FocusSelectedItem(UpcomingList);
                else ScheduleTextBox.Focus();
                break;
            case 4: UpdatesTextBox.Focus(); break;
            case 5: RequestTextBox.Focus(); break;
            case 6: FeedbackTextBox.Focus(); break;
            case 7: MessageStudioTextBox.Focus(); break;
            case 8: PostTubeTitleBox.Focus(); break;
            case 9: BirthdayNameBox.Focus(); break;
            case 10: FocusSelectedItem(SettingsList); break;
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

    // ---- Radio and Podcasts navigation ----
    private void PopulateEpisodes()
    {
        var show = _radioCategory == "Podcasts"
            ? "Ability Corner" : "All Abilities Gospel";
        var list = _episodes.Where(e => e.Show == show &&
            (show != "Ability Corner" || _season is null || e.Season == _season))
            .ToList();
        ShowsList.ItemsSource = list;
        if (list.Count > 0)
        {
            ShowsList.SelectedIndex = 0;
        }
        ShowEpisodeSummary();
    }

    private void SetRadioNav(string level, string[] items, int selected)
    {
        _navLevel = level;
        RadioNavList.ItemsSource = items;
        RadioNavList.SelectedIndex = selected;
        FocusSelectedItem(RadioNavList);
    }

    private void ShowTopNav(int selected, string announce)
    {
        SetRadioNav("top", new[] { "Radio", "Podcasts", "Shows" }, selected);
        Announce(announce);
    }

    private void ShowPodcasts()
    {
        SetRadioNav("podcasts",
            new[] { "Ability Corner", "Back to Radio and Podcasts" }, 0);
        Announce("Radio and Podcasts, Podcasts. Ability Corner. " +
                 "Enter opens its seasons.");
    }

    private void ShowShows(int selected = 0)
    {
        SetRadioNav("shows",
            new[] { "All Abilities Gospel", "Ability Corner",
                    "Premieres", "Back to Radio and Podcasts" }, selected);
        Announce("Radio and Podcasts, Shows. Programs: " +
                 "All Abilities Gospel, Ability Corner, and " +
                 "Premieres. Enter opens a program. Live Host " +
                 "Chat lives inside All Abilities Gospel, the " +
                 "live program; it is closed until the host " +
                 "opens it.");
    }

    // Premieres play on both doors; continued listening after
    // a premiere is on the Network door. Red Horse Ranch,
    // January 1, 2027, is the named case.
    private void ShowPremieres(int selected = 0)
    {
        SetRadioNav("premieres",
            new[] { "Red Horse Ranch, premiering January 1, 2027. " +
                    PremiereDoorWords,
                    "Back to Shows" }, selected);
        EpisodeTextBox.Text =
            "Red Horse Ranch. First episode premiering " +
            "January 1, 2027. " + PremiereDoorWords +
            " After the premiere, continued listening is on " +
            "the Network door. " + DoorWords;
        Announce("Radio and Podcasts, Shows, Premieres. " +
                 "Red Horse Ranch, premiering January 1, 2027. " +
                 PremiereDoorWords +
                 " Enter reads the premiere words. Escape " +
                 "returns to Shows.");
    }

    // The chat item names its state plainly where it stands,
    // inside the program: closed until the host opens it, open
    // only when the host has opened it, not answering in live
    // mode when the station service does not answer.
    private string ChatNavItem =>
        _chatState is null
            ? "Live Host Chat, closed until the host opens it"
            : _chatState.ErrorCode == "not_answering"
                ? "Live Host Chat, not answering yet"
                : _chatState.State == ChatRoomState.Closed
                    ? "Live Host Chat, closed until the host opens it"
                    : "Live Host Chat, open";

    private void ShowGospelProgram(int selected = 0, string? announce = null)
    {
        SetRadioNav("gospel",
            new[] { "Broadcasts", ChatNavItem, "Back to Shows" }, selected);
        Announce(announce ??
            "Radio and Podcasts, Shows, All Abilities Gospel. " +
            "Broadcasts, and Live Host Chat inside this program. " +
            (_chatState is not null &&
             _chatState.State != ChatRoomState.Closed &&
             _chatState.ErrorCode is null
                ? "Chat is open; the host has opened it."
                : "Chat is closed until the host opens it."));
    }

    private void BackOneNavLevel()
    {
        // From an episode list, Escape first returns to the menu
        // that opened it: the Gospel program, or the seasons.
        if (ShowsList.IsKeyboardFocusWithin && _navLevel == "gospel")
        {
            ShowGospelProgram(0);
            return;
        }
        if (ShowsList.IsKeyboardFocusWithin && _navLevel == "seasons")
        {
            ShowSeasons();
            return;
        }
        switch (_navLevel)
        {
            case "gospel":
                ShowShows(0);
                break;
            case "premieres":
                ShowShows(2);
                break;
            case "shows":
                ShowTopNav(2, "Radio and Podcasts.");
                break;
            case "podcasts":
                ShowTopNav(1, "Radio and Podcasts.");
                break;
            case "seasons":
                if (_abilityReturn == "Shows") ShowShows(1);
                else ShowPodcasts();
                break;
            default:
                ShowTopNav(0, "Radio and Podcasts.");
                break;
        }
    }

    private void RadioNav_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }
        e.Handled = true;
        var item = RadioNavList.SelectedItem?.ToString() ?? "";
        if (item.StartsWith("Live Host Chat"))
        {
            _inChat = true;
            ShowSection(1);
            Announce("Radio and Podcasts, Shows, All Abilities " +
                     "Gospel, Live Host Chat, inside this program.");
            (LiveMode ? (UIElement)ReadGuidelinesButton
                      : CycleStubButton).Focus();
            return;
        }
        if (item == "Shows")
        {
            ShowShows();
            return;
        }
        if (item == "All Abilities Gospel")
        {
            ShowGospelProgram();
            return;
        }
        if (item == "Broadcasts")
        {
            _radioCategory = "Radio";
            _season = null;
            if (!_showsLoaded)
            {
                _ = LoadShowsAsync();
            }
            else
            {
                PopulateEpisodes();
            }
            var broadcastCount =
                (ShowsList.ItemsSource as System.Collections.ICollection)?.Count ?? 0;
            Announce($"Radio and Podcasts, Shows, All Abilities Gospel, " +
                     $"Broadcasts. {broadcastCount} broadcasts. Arrow " +
                     "through them; Enter plays or stops. Escape " +
                     "returns to the program.");
            FocusSelectedItem(ShowsList);
            return;
        }
        if (item == "Premieres")
        {
            ShowPremieres();
            return;
        }
        if (item.StartsWith("Red Horse Ranch"))
        {
            EpisodeTextBox.Text =
                "Red Horse Ranch. First episode premiering " +
                "January 1, 2027. " + PremiereDoorWords +
                " After the premiere, continued listening is " +
                "on the Network door, for people who like it. " +
                DoorWords;
            Announce("Red Horse Ranch, premiering January 1, " +
                     "2027. " + PremiereDoorWords +
                     " After the premiere, continued listening " +
                     "is on the Network door. The words are in " +
                     "the text box below; Tab to it and arrow " +
                     "to read. Escape returns to Shows.");
            return;
        }
        if (item == "Back to Shows")
        {
            ShowShows(_navLevel == "premieres" ? 2 : 0);
            return;
        }
        if (item == "Podcasts")
        {
            ShowPodcasts();
            return;
        }
        if (item == "Back to Podcasts")
        {
            ShowPodcasts();
            return;
        }
        if (item == "Back to Radio and Podcasts")
        {
            ShowTopNav(_navLevel == "shows" ? 2 : 1,
                       "Radio and Podcasts.");
            return;
        }
        if (item == "Ability Corner")
        {
            _abilityReturn = _navLevel == "shows" ? "Shows" : "Podcasts";
            _radioCategory = "Podcasts";
            if (!_showsLoaded)
            {
                _ = LoadThenShowSeasonsAsync();
            }
            else
            {
                ShowSeasons();
            }
            return;
        }
        if (item.StartsWith("Season ") &&
            int.TryParse(item["Season ".Length..], out var season))
        {
            _season = season;
            _radioCategory = "Podcasts";
            PopulateEpisodes();
            var seasonCount = (ShowsList.ItemsSource as System.Collections.ICollection)?.Count ?? 0;
            Announce($"Ability Corner, Season {season}. {seasonCount} episodes. " +
                     "Arrow through them; Enter plays or stops. " +
                     "The summary is in the text box below.");
            FocusSelectedItem(ShowsList);
            return;
        }
        if (item == "Back to Ability Corner seasons")
        {
            ShowSeasons();
            return;
        }
        // Radio: Gospel broadcasts, as before.
        _radioCategory = "Radio";
        _season = null;
        if (!_showsLoaded)
        {
            _ = LoadShowsAsync();
        }
        else
        {
            PopulateEpisodes();
        }
        var count = (ShowsList.ItemsSource as System.Collections.ICollection)?.Count ?? 0;
        Announce($"Radio. All Abilities Gospel. {count} broadcasts. Arrow through them; Enter plays or stops.");
        FocusSelectedItem(ShowsList);
    }

    private async Task LoadThenShowSeasonsAsync()
    {
        await LoadShowsAsync();
        ShowSeasons();
    }

    private void ShowSeasons()
    {
        var seasons = _episodes
            .Where(e => e.Show == "Ability Corner" && e.Season is not null)
            .Select(e => e.Season!.Value).Distinct().OrderBy(s => s).ToList();
        var items = seasons.Select(s => $"Season {s}").ToList();
        items.Add(_abilityReturn == "Shows"
            ? "Back to Shows" : "Back to Podcasts");
        _navLevel = "seasons";
        RadioNavList.ItemsSource = items;
        RadioNavList.SelectedIndex = 0;
        FocusSelectedItem(RadioNavList);
        var breadcrumb = _abilityReturn == "Shows"
            ? "Radio and Podcasts, Shows, Ability Corner. "
            : "Ability Corner. ";
        Announce(seasons.Count == 0
            ? breadcrumb + "Loading seasons from the podcast feed."
            : breadcrumb + "Choose a season: " +
              string.Join(", ", seasons.Select(s => $"Season {s}")) +
              ". Enter opens that season's episodes.");
    }

    // Leaving chat returns to the program it lives inside, with
    // the chat item selected and its state named plainly.
    private void BackToGospelProgram()
    {
        _inChat = false;
        _chatTimer.Stop();
        ShowSection(1);
        ShowGospelProgram(selected: 1,
            announce: "Radio and Podcasts, Shows, All Abilities " +
                      "Gospel. " +
                      (_chatState is not null &&
                       _chatState.State != ChatRoomState.Closed &&
                       _chatState.ErrorCode is null
                          ? "Live Host Chat is open; the host has opened it."
                          : _chatState?.ErrorCode == "not_answering"
                              ? "Live Host Chat is not answering yet."
                              : "Live Host Chat is closed until the host opens it."));
    }

    private void BackToRadioButton_Click(object sender, RoutedEventArgs e) =>
        BackToGospelProgram();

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
            PlayEpisodeButton.Content = "Play episode";
            AutomationProperties.SetName(PlayEpisodeButton, "Play episode");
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
        PlayEpisodeButton.Content = "Play episode";
        AutomationProperties.SetName(PlayEpisodeButton, "Play episode");
        Announce("Stopped.");
    }

    // ---- Shows ----

    private async Task LoadShowsAsync()
    {
        _showsLoaded = true;
        Announce("Loading Radio and Podcasts.");
        try
        {
            _episodes = await Station.FetchEpisodesAsync();
            PopulateEpisodes();
            Announce($"Radio and Podcasts loaded. {_episodes.Count} episodes. " +
                     "Radio holds All Abilities Gospel broadcasts. " +
                     "Podcasts holds Ability Corner. Shows holds the " +
                     "programs, and Live Host Chat lives inside All " +
                     "Abilities Gospel there, closed until the host " +
                     "opens it. Enter on a menu item opens it.");
        }
        catch (Exception ex)
        {
            _showsLoaded = false;
            Announce($"Radio and Podcasts could not be loaded. {ex.Message}");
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
                : $"{episode.Display}\n\nSummary: {episode.Summary}";
        }
    }

    private void PlayEpisodeButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedEpisode is not { } episode)
        {
            Announce("No episode selected.");
            return;
        }
        if (_player.IsPlaying && _player.CurrentUrl == episode.AudioUrl)
        {
            StopPlayback();
            return;
        }
        try
        {
            Announce($"Playing {episode.Display}.");
            _player.Play(episode.AudioUrl, () => _settings);
            PlayStopButton.Content = "Play the station";
            AutomationProperties.SetName(PlayStopButton, "Play the station");
            PlayEpisodeButton.Content = "Stop episode";
            AutomationProperties.SetName(PlayEpisodeButton, "Stop episode");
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
            Announce("The full written words. Arrow through them; Escape returns to the sections.");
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
            Announce("Captions. Arrow through them; Escape returns to the sections.");
        }
        catch (Exception ex)
        {
            Announce($"Captions could not be loaded. {ex.Message}");
        }
    }

    // ---- Schedule and Listening Updates ----


    // ---- Announcements and schedule (slice 3) ----

    private void ApplyFeedModeLabels()
    {
        var live = AppLiveMode;
        CycleFeedButton.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        CycleFeedButton2.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        AnnouncementsIntro.Text = live
            ? "Announcements from the station. Arrow through them; the full words are below. A new announcement notifies once and never repeats. Updating is quiet."
            : "Test examples only, not live. Arrow through the announcements; the full words are below. A new announcement notifies once and never repeats. Updating is quiet.";
        ScheduleIntro.Text = live
            ? "Upcoming shows first, in your local time, then the standing schedule exactly as the website states it."
            : "Upcoming shows first, in your local time, then the standing schedule exactly as the website states it. Test examples only, not live, until the station service answers.";
    }

    private async void CycleFeedButton_Click(object sender, RoutedEventArgs e)
    {
        _feedStub.Next();
        _feedErrorSaid = false;
        Announce($"Not live yet. Example: {_feedStub.ScenarioName}. {_feedStub.TryWords}");
        await LoadAnnouncementsAsync();
        await LoadUpcomingAsync();
    }

    private void NotifyNewItems(List<StationItem> items, string kind)
    {
        var fresh = items.Where(i => i.Notify &&
            !_settings.SeenItemIds.Contains(i.Id)).ToList();
        foreach (var item in items)
        {
            if (!_settings.SeenItemIds.Contains(item.Id))
            {
                _settings.SeenItemIds.Add(item.Id);
            }
        }
        if (_settings.SeenItemIds.Count > 500)
        {
            _settings.SeenItemIds = _settings.SeenItemIds.TakeLast(500).ToList();
        }
        SettingsStore.Save(_settings);
        if (fresh.Count > 0 && _settings.Notifications)
        {
            Announce(fresh.Count == 1
                ? $"New {kind}: {fresh[0].Display}"
                : $"{fresh.Count} new {kind}s. First: {fresh[0].Display}");
        }
    }

    private static void FillList(ListBox list, List<StationItem> items)
    {
        var selectedId = (list.SelectedItem as StationItem)?.Id;
        list.ItemsSource = items;
        var at = items.FindIndex(i => i.Id == selectedId);
        list.SelectedIndex = at >= 0 ? at : (items.Count > 0 ? 0 : -1);
    }

    private async Task LoadAnnouncementsAsync(bool announceExample = false)
    {
        var result = AppLiveMode
            ? await StationFeed.FetchAsync("announcements")
            : _feedStub.Announcements();
        if (result.Error is not null)
        {
            FillList(AnnouncementsList, new List<StationItem>());
            AnnouncementTextBox.Text = result.Error;
            if (!_feedErrorSaid)
            {
                _feedErrorSaid = true;
                Announce(result.Error);
            }
            return;
        }
        _feedErrorSaid = false;
        FillList(AnnouncementsList, result.Items);
        if (result.Items.Count == 0)
        {
            AnnouncementTextBox.Text = AppLiveMode
                ? "No announcements right now."
                : $"Not live yet. Example: {_feedStub.ScenarioName}. {_feedStub.TryWords}";
        }
        NotifyNewItems(result.Items, "announcement");
        if (announceExample && !AppLiveMode)
        {
            Announce($"Announcements. Not live yet. Example: {_feedStub.ScenarioName}. {_feedStub.TryWords}");
        }
    }

    private async Task LoadUpcomingAsync(bool announceExample = false)
    {
        var result = AppLiveMode
            ? await StationFeed.FetchAsync("schedule")
            : _feedStub.Schedule();
        if (result.Error is not null)
        {
            FillList(UpcomingList, new List<StationItem>());
            if (_standingSchedule.Length > 0)
            {
                ScheduleTextBox.Text = result.Error + "\n\n" + _standingSchedule;
            }
            if (!_feedErrorSaid)
            {
                _feedErrorSaid = true;
                Announce(result.Error);
            }
            return;
        }
        FillList(UpcomingList, result.Items);
        NotifyNewItems(result.Items, "show");
        if (announceExample && !AppLiveMode)
        {
            Announce($"Schedule. Not live yet. Example: {_feedStub.ScenarioName}. {_feedStub.TryWords}");
        }
    }

    private async Task LoadScheduleAsync()
    {
        if (_scheduleLoaded)
        {
            return;
        }
        _scheduleLoaded = true;
        if (_standingSchedule.Length == 0)
        {
            ScheduleTextBox.Text = "Loading the schedule.";
        }
        _standingSchedule = await Station.FetchScheduleAsync();
        if (UpcomingList.SelectedItem is not StationItem)
        {
            ScheduleTextBox.Text = _standingSchedule;
        }
    }

    private async Task LoadUpdatesAsync()
    {
        if (_updatesLoaded)
        {
            return;
        }
        _updatesLoaded = true;
        if (string.IsNullOrWhiteSpace(UpdatesTextBox.Text))
        {
            UpdatesTextBox.Text = "Loading Listening Updates from the website.";
        }
        var text = await Station.FetchListeningUpdatesAsync();
        UpdatesTextBox.Text = text;
        if (text.StartsWith("Listening Updates could not", StringComparison.Ordinal))
        {
            _updatesLoaded = false;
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
        _guidelinesVersion = Math.Max(_guidelinesVersion,
            state.GuidelinesVersion);
        if (LiveMode)
        {
            var notAnswering = state.ErrorCode == "not_answering";
            ChatStateText.Text = notAnswering
                ? "Live host chat is not answering yet."
                : state.PlainWords;
            AutomationProperties.SetName(ChatStateText,
                $"Chat state. {ChatStateText.Text}");
            RequestsStateText.Text = notAnswering
                ? "Prayer always has its own Prayer Requests section."
                : state.RequestsWords;
            AutomationProperties.SetName(RequestsStateText,
                $"Requests state. {RequestsStateText.Text}");
            if (changed && (announce || (SectionsList.SelectedIndex == 1 && _inChat)))
            {
                Announce(notAnswering
                    ? "Live host chat is not answering yet. " +
                      "Prayer always has its own Prayer Requests section."
                    : $"{state.PlainWords} {state.RequestsWords}");
            }
        }
        else
        {
            ChatStateText.Text = $"Not live yet. Test example: {state.PlainWords}";
            AutomationProperties.SetName(ChatStateText,
                $"Chat state, not live yet. {state.PlainWords}");
            RequestsStateText.Text =
                $"Not live yet. Test example: {state.RequestsWords}";
            AutomationProperties.SetName(RequestsStateText,
                $"Requests state, not live yet. {state.RequestsWords}");
            if (changed && (announce || (SectionsList.SelectedIndex == 1 && _inChat)))
            {
                Announce($"Not live yet. Example: {_stub.ScenarioName}. " +
                         $"{state.PlainWords} {state.RequestsWords} " +
                         $"Try this: {_stub.ScenarioTryThis}");
            }
        }
        if (_joinedAs is not null)
        {
            await RefreshMessagesAsync(manual: false);
        }
    }

    private async void CycleStubButton_Click(object sender, RoutedEventArgs e)
    {
        _stub.CycleScenario();
        await PollChatAsync(announce: true);
    }

    private async void ReadGuidelinesButton_Click(object sender, RoutedEventArgs e)
    {
        if (LiveMode)
        {
            var result = await _chat.GetGuidelinesAsync();
            if (result.ErrorCode is not null || result.Paragraphs.Count == 0)
            {
                Announce(ErrorWords(result.ErrorCode ?? "not_answering"));
                return;
            }
            _guidelineParagraphs = result.Paragraphs;
            _guidelinesVersion = result.Version;
            GuidelinesList.ItemsSource = _guidelineParagraphs;
        }
        ShowGuidelines();
    }

    private void ShowGuidelines()
    {
        GuidelinesList.ItemsSource = _guidelineParagraphs;
        GuidelinesList.Visibility = Visibility.Visible;
        AcceptGuidelinesButton.Visibility =
            _settings.AcceptedGuidelinesVersion >= CurrentGuidelinesVersion
                ? Visibility.Collapsed
                : Visibility.Visible;
        GuidelinesList.SelectedIndex = 0;
        FocusSelectedItem(GuidelinesList);
        Announce(LiveMode
            ? "Chat guidelines. Arrow through them paragraph by paragraph."
            : "Draft guidelines, not published. Arrow through them " +
              "paragraph by paragraph.");
    }

    private int CurrentGuidelinesVersion =>
        Math.Max(_guidelinesVersion,
                 _chatState?.GuidelinesVersion ?? _guidelinesVersion);

    private static string ErrorWords(string code) =>
        code == "not_answering"
            ? "Live host chat is not answering yet. Nothing was sent."
            : ChatErrors.PlainWords(code);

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
            Announce(LiveMode ? "Left." : "Left. Test only, not live.");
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
            Announce(LiveMode
                ? "Please read and accept the guidelines before joining."
                : "Please read and accept the draft guidelines before joining.");
            ShowGuidelines();
            return;
        }
        var result = await _chat.JoinAsync(name,
            CurrentGuidelinesVersion, _settings.ChatClientId);
        if (!result.Joined)
        {
            Announce(ErrorWords(result.ErrorCode ?? "unknown"));
            return;
        }
        _joinedAs = name;
        _sessionToken = result.SessionToken;
        UpdateJoinButton();
        _chat.ResetForJoin(name);
        _messages.Clear();
        _lastSend = null;
        RetrySendButton.Visibility = Visibility.Collapsed;
        MessagesPanel.Visibility = Visibility.Visible;
        await RefreshMessagesAsync(manual: false);
        Announce(LiveMode
            ? $"Joined as {name}. {_messages.Count} messages."
            : $"Joined as {name}. Test only, not live. " +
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
        _sessionToken = null;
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
        var result = await _chat.GetMessagesAsync(_sessionToken);
        if (result.ErrorCode is not null)
        {
            // The state announcement already spoke this once;
            // do not say the same error twice on a poll.
            if (manual || (_lastMessageError != result.ErrorCode &&
                           result.ErrorCode != _chatState?.ErrorCode &&
                           result.ErrorCode != "room_closed"))
            {
                Announce(ErrorWords(result.ErrorCode));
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
            var tail = LiveMode ? "" : " Test only, not live.";
            Announce(incoming.Count == 0
                ? $"No new messages. {_messages.Count} messages.{tail}"
                : $"{incoming.Count} new. {_messages.Count} messages.{tail}");
        }
    }

    private async void RefreshMessagesButton_Click(object sender, RoutedEventArgs e) =>
        await RefreshMessagesAsync(manual: true);

    private async void SendMessageButton_Click(object sender, RoutedEventArgs e)
    {
        if (_joinedAs is null)
        {
            Announce(LiveMode ? "Join first." : "Join first. Test only, not live.");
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
            Announce(LiveMode ? "Nothing to retry."
                              : "Nothing to retry. Test only, not live.");
            return;
        }
        await SendChatAsync(last.Text, last.ClientMessageId);
    }

    private async Task SendChatAsync(string text, string clientMessageId)
    {
        var result = await _chat.SendAsync(_sessionToken, _joinedAs!, text, clientMessageId);
        if (!result.Sent)
        {
            _lastSend = (text, clientMessageId);
            Announce(ErrorWords(result.ErrorCode ?? "unknown"));
            if (result.ErrorCode == "session_expired")
            {
                LeaveChat();
            }
            return;
        }
        _lastSend = (text, clientMessageId);
        RetrySendButton.Visibility =
            LiveMode ? Visibility.Collapsed : Visibility.Visible;
        if (result.Duplicate)
        {
            Announce(LiveMode
                ? "Retry received. No double message."
                : "Retry received. No double message. Test only, not live.");
            return;
        }
        if (result.Message is not null &&
            _messages.All(m => m.Id != result.Message.Id))
        {
            _messages.Add(result.Message);
        }
        MessageBox.Text = "";
        Announce(LiveMode
            ? "Sent."
            : "Sent in this test only. Not live; nothing reached the studio.");
    }


    // Slice 3: prayer and song requests on their own road.
    // No joining needed; only the requests switch matters.
    // Private by default: may-be-aired starts unticked, resets
    // to unticked after each send, and the confirmation echoes
    // the person's own terms. Test only, nothing reaches the
    // studio; the Connect form in Prayer Requests is the real road.
    private async void SendRequestButton_Click(object sender, RoutedEventArgs e)
    {
        var text = RequestTextBox.Text.Trim();
        if (text.Length == 0)
        {
            Announce(LiveMode
                ? "Type your prayer or song request first."
                : "Type your prayer or song request first. Test only, not live.");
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
            Announce(LiveMode ? "Nothing to retry."
                              : "Nothing to retry. Test only, not live.");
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
            mayBeAired, clientRequestId,
            _settings.ChatClientId, _sessionToken);
        if (!result.Sent)
        {
            Announce(ErrorWords(result.ErrorCode ?? "unknown"));
            return;
        }
        _lastRequest = (kind, text, name, mayBeAired, clientRequestId);
        RetryRequestButton.Visibility =
            LiveMode ? Visibility.Collapsed : Visibility.Visible;
        if (result.Duplicate)
        {
            Announce(LiveMode
                ? "Retry received. No double request."
                : "Retry received. No double request. Test only, not live.");
            return;
        }
        RequestTextBox.Text = "";
        RequestMayBeAiredBox.IsChecked = false;
        var kindWords = kind == RequestKind.Song
            ? "Song request" : "Prayer request";
        var airWords = mayBeAired
            ? "You said the hosts may share it on air."
            : "Private: the hosts may not share it on air.";
        Announce(LiveMode
            ? $"{kindWords} received. {airWords}"
            : $"{kindWords} received in this test only. {airWords} " +
              "Not live; nothing reached the studio.");
    }

    private void UpdateJoinButton()
    {
        var tail = LiveMode ? "" : " (test only, not live)";
        var label = _joinedAs is null
            ? $"Join chat{tail}"
            : $"Leave chat, joined as {_joinedAs}{tail}";
        JoinChatButton.Content = label;
        AutomationProperties.SetName(JoinChatButton, label);
    }

    // Labels follow the chat-source switch: stub says test only
    // everywhere; live drops the test words and never borrows
    // the stub's examples. The test button exists only in stub.
    private void ApplyChatModeLabels()
    {
        var live = LiveMode;
        CycleStubButton.Visibility =
            live ? Visibility.Collapsed : Visibility.Visible;
        RetrySendButton.Visibility = Visibility.Collapsed;
        RetryRequestButton.Visibility = Visibility.Collapsed;
        ChatIntroText.Text = live
            ? "Live host chat, inside All Abilities Gospel, from the " +
              "station address in Settings. " +
              "The chat is the host's to open during a live show, for " +
              "a question to the listeners or a chill-and-chat time. " +
              "Some shows carry no chat. Prayer and song requests " +
              "have their own switch, separate from chat, private by " +
              "default and aired only when the sender says they may. " +
              "Prayer always has its own Prayer Requests section. If the " +
              "station service is not answering, this screen says so " +
              "plainly and nothing is sent."
            : "Live host chat, inside All Abilities Gospel, is not " +
              "live yet. The studio side is " +
              "still being built, so this screen runs on test " +
              "examples only, plainly labeled, and nothing you do " +
              "here reaches the studio, and messages here are test " +
              "examples only. The chat is the host's to open during " +
              "a live show, for a question to the listeners or a " +
              "chill-and-chat time. Some shows carry no chat. Prayer " +
              "and song requests have their own switch, separate " +
              "from chat, private by default and aired only when " +
              "the sender says they may. Prayer always has its " +
              "own Prayer Requests section. The prayer and song " +
              "request form is in that section, test example only; " +
              "the Connect prayer form there is the real any-time prayer " +
              "road to the studio. Settings can point this screen " +
              "at the live station address when the service answers.";
        ReadGuidelinesButton.Content =
            live ? "Read the guidelines" : "Read the draft guidelines";
        AutomationProperties.SetName(ReadGuidelinesButton,
            (string)ReadGuidelinesButton.Content);
        AcceptGuidelinesButton.Content =
            live ? "Accept the guidelines" : "Accept the draft guidelines";
        AutomationProperties.SetName(AcceptGuidelinesButton,
            (string)AcceptGuidelinesButton.Content);
        AutomationProperties.SetName(GuidelinesList, live
            ? "Guidelines, paragraph by paragraph"
            : "Draft guidelines, paragraph by paragraph");
        MessagesHeading.Text =
            live ? "Messages" : "Messages (test examples, not live)";
        AutomationProperties.SetName(MessagesList, live
            ? "Chat messages"
            : "Chat messages, test examples, not live");
        RefreshMessagesButton.Content = live
            ? "Refresh messages (F5)"
            : "Refresh messages (F5, test only, not live)";
        AutomationProperties.SetName(RefreshMessagesButton,
            live ? "Refresh messages, F5"
                 : "Refresh messages, F5, test only, not live");
        MessageLabel.Text = live
            ? "Your message"
            : "Your message (test only, not live; nothing reaches the studio)";
        AutomationProperties.SetName(MessageBox, live
            ? "Your message" : "Your message, test only, not live");
        SendMessageButton.Content =
            live ? "Send message" : "Send message (test only, not live)";
        AutomationProperties.SetName(SendMessageButton, live
            ? "Send message" : "Send message, test only, not live");
        RequestHeading.Text = live
            ? "Prayer and song requests"
            : "Prayer and song requests (test only, not live)";
        RequestIntro.Text = live
            ? "Requests have their own switch, separate from chat, " +
              "so they can be open while chat is closed, and " +
              "joining chat is not required. A request is private " +
              "by default and goes on air only if you say it may."
            : "Test example only: nothing sent here reaches the " +
              "studio. Requests have their own switch, separate " +
              "from chat, so they can be open while chat is closed. " +
              "A request is private by default and goes on air " +
              "only if you say it may.";
        RequestTextLabel.Text = live
            ? "Your prayer or song request"
            : "Your prayer or song request (test only, not live)";
        AutomationProperties.SetName(RequestTextBox, live
            ? "Your prayer or song request"
            : "Your prayer or song request, test only, not live");
        SendRequestButton.Content = live
            ? "Send request" : "Send request (test only, not live)";
        AutomationProperties.SetName(SendRequestButton, live
            ? "Send prayer or song request"
            : "Send prayer or song request, test only, not live");
        UpdateJoinButton();
    }

    private void SaveChatBaseAddress(bool quiet = false)
    {
        var value = ChatBaseAddressBox.Text.Trim();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            if (!quiet)
            {
                Announce("That address does not look right. " +
                         "It should start with https://");
            }
            ChatBaseAddressBox.Text = _settings.ChatBaseAddress;
            return;
        }
        if (!value.EndsWith('/'))
        {
            value += "/";
        }
        _settings.ChatBaseAddress = value;
        ChatBaseAddressBox.Text = value;
        SettingsStore.Save(_settings);
        _chatState = null;
        if (!quiet)
        {
            Announce("Saved.");
        }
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

    // ---- Feedback and Message studio (slice 4) ----
    // Voice, typing, and AAC words carry the same weight; text,
    // a recording, or both together are complete. Message studio
    // is always open. Stub examples are plainly labeled and
    // nothing real is sent; live says plainly when the station
    // service does not answer and never falls back to examples.

    private StudioForm FormOf(object sender) =>
        sender is FrameworkElement el &&
        el.Name.StartsWith("MessageStudio", StringComparison.Ordinal)
            ? _messageStudio : _feedback;

    private void AnnounceStudioExample()
    {
        var form = CurrentStudioForm;
        if (StudioLiveMode)
        {
            Announce(form.Kind == StudioKind.Feedback
                ? "Feedback. Type it, record your voice with F2, or use " +
                  "your AAC device's words; each carries the same weight."
                : "Message studio, always open for comments and shoutouts. " +
                  "Type it, record your voice with F2, or use your AAC " +
                  "device's words; each carries the same weight.");
        }
        else
        {
            Announce($"{form.Title}. Not live yet. Example: " +
                     $"{_studioStub.ScenarioName}. {_studioStub.TryWords}");
        }
    }

    private void CycleStudioButton_Click(object sender, RoutedEventArgs e)
    {
        _studioStub.Next();
        Announce($"Not live yet. Example: {_studioStub.ScenarioName}. " +
                 _studioStub.TryWords);
    }

    private void ApplyStudioModeLabels()
    {
        foreach (var form in new[] { _feedback, _messageStudio })
        {
            var live = StudioLiveMode;
            form.CycleButton.Visibility =
                live ? Visibility.Collapsed : Visibility.Visible;
            form.RetryButton.Visibility = Visibility.Collapsed;
            var opening = form.Kind == StudioKind.Feedback
                ? "Tell the station what you would like."
                : "Message studio is always open: comments and shoutouts " +
                  "for the studio, any time.";
            form.Intro.Text = opening +
                " Type it, record your voice, or use your AAC device's " +
                "words; each carries the same weight, and words, voice, " +
                "or both together are complete." +
                (live
                    ? " When the station service answers, this lands in " +
                      "the station Gmail; until then it says plainly " +
                      "that it is not answering, and nothing is sent."
                    : " Test examples only, not live; nothing here " +
                      "reaches the studio yet.") +
                " F2 records or stops, F3 plays the recording, F4 says " +
                "how much recording time is left.";
            var label = form.Kind == StudioKind.Feedback
                ? "Your feedback in words" : "Your comment or shoutout in words";
            form.TextLabel.Text = live ? label : label + " (test only, not live)";
            AutomationProperties.SetName(form.TextBox, form.TextLabel.Text);
            form.SendButton.Content = live ? "Send" : "Send (test only, not live)";
            AutomationProperties.SetName(form.SendButton, live
                ? $"Send {form.Title}" : $"Send {form.Title}, test only, not live");
        }
    }

    private void RecordButton_Click(object sender, RoutedEventArgs e) =>
        ToggleRecording(FormOf(sender));

    private void ToggleRecording(StudioForm form)
    {
        if (_recorder.IsRecording)
        {
            if (_recordingForm == form)
            {
                StopRecording();
            }
            else
            {
                Announce("A recording is already running in the other " +
                         "section. Stop it there first with F2.");
            }
            return;
        }
        try
        {
            _player.Stop();
            _recorder.Start();
            _recordingForm = form;
            _recordTimer.Start();
            form.RecordButton.Content = "Stop recording (F2)";
            AutomationProperties.SetName(form.RecordButton, "Stop recording, F2");
            form.RecordingStatus.Text =
                "Recording. Up to 5 minutes. F2 stops, F4 says time left.";
            AutomationProperties.SetName(form.RecordingStatus,
                "Voice recording status. Recording.");
            Announce("Recording. Speak now. F2 stops. " +
                     "F4 says how much time is left.");
        }
        catch (Exception ex)
        {
            Announce($"Recording could not start. {ex.Message} " +
                     "Typing or AAC words carry the same weight.");
        }
    }

    private void StopRecording(bool maxReached = false)
    {
        if (_recordingForm is not { } form)
        {
            return;
        }
        var (wav, seconds) = _recorder.Stop();
        _recordTimer.Stop();
        _recordingForm = null;
        form.RecordButton.Content = "Record your voice (F2)";
        AutomationProperties.SetName(form.RecordButton, "Record your voice, F2");
        if (wav.Length == 0 || seconds < 0.5)
        {
            form.Wav = null;
            form.Seconds = 0;
            form.RecordingStatus.Text =
                "No voice recording yet. Recording can be up to 5 minutes.";
            Announce("That recording was too short and was not kept. " +
                     "F2 records again.");
            return;
        }
        form.Wav = wav;
        form.Seconds = seconds;
        var length = LengthWords(seconds);
        form.RecordingStatus.Text =
            $"Voice recording ready, {length}. F3 plays it. " +
            "Delete removes it; F2 records over it.";
        AutomationProperties.SetName(form.RecordingStatus,
            $"Voice recording status. Recording ready, {length}.");
        Announce((maxReached ? "Five minutes reached, recording stopped. " : "") +
                 $"Recording kept, {length}. F3 plays it. " +
                 "Send when ready; words can go with it or not.");
    }

    private static string LengthWords(double seconds)
    {
        var total = (int)Math.Round(seconds);
        return total < 60
            ? $"{total} second{(total == 1 ? "" : "s")}"
            : $"{total / 60} minute{(total / 60 == 1 ? "" : "s")} " +
              $"{total % 60} second{(total % 60 == 1 ? "" : "s")}";
    }

    private void PlayRecordingButton_Click(object sender, RoutedEventArgs e) =>
        PlayRecording(FormOf(sender));

    private void PlayRecording(StudioForm form)
    {
        if (_recorder.IsRecording)
        {
            Announce("Still recording. F2 stops first.");
            return;
        }
        if (form.Wav is not { Length: > 0 } wav)
        {
            Announce("No recording yet. F2 records your voice.");
            return;
        }
        try
        {
            _player.Stop();
            _recorder.Play(wav);
            Announce($"Playing your recording, {LengthWords(form.Seconds)}.");
        }
        catch (Exception ex)
        {
            Announce($"The recording could not be played. {ex.Message}");
        }
    }

    private void DeleteRecordingButton_Click(object sender, RoutedEventArgs e)
    {
        var form = FormOf(sender);
        if (_recorder.IsRecording && _recordingForm == form)
        {
            Announce("Still recording. F2 stops first.");
            return;
        }
        if (form.Wav is null)
        {
            Announce("No recording to delete.");
            return;
        }
        _recorder.StopPlayback();
        form.Wav = null;
        form.Seconds = 0;
        form.RecordingStatus.Text =
            "No voice recording yet. Recording can be up to 5 minutes.";
        AutomationProperties.SetName(form.RecordingStatus,
            "Voice recording status. No recording.");
        Announce("Recording deleted. F2 records a new one.");
    }

    private void TimeLeftButton_Click(object sender, RoutedEventArgs e) =>
        SayTimeLeft(FormOf(sender));

    private void SayTimeLeft(StudioForm form)
    {
        if (_recorder.IsRecording && _recordingForm == form)
        {
            Announce($"{LengthWords(_recorder.SecondsLeft)} of recording " +
                     "time left.");
        }
        else if (form.Wav is not null)
        {
            Announce($"Your recording is {LengthWords(form.Seconds)}. " +
                     "A new recording can be up to 5 minutes.");
        }
        else
        {
            Announce("Not recording. A recording can be up to 5 minutes. " +
                     "F2 starts.");
        }
    }

    private async void SendStudioButton_Click(object sender, RoutedEventArgs e)
    {
        var form = FormOf(sender);
        if (_recorder.IsRecording)
        {
            Announce("Still recording. F2 stops first, then send.");
            return;
        }
        var text = form.TextBox.Text.Trim();
        if (text.Length == 0 && form.Wav is null)
        {
            Announce("Type words, record your voice with F2, or both. " +
                     "Each carries the same weight.");
            form.TextBox.Focus();
            return;
        }
        var name = form.NameBox.Text.Trim();
        var contact = form.ContactBox.Text.Trim();
        // One client_message_id per draft: resending the same
        // draft reuses it, so a retry never doubles.
        var id = form.Last is { } last && last.Text == text &&
                 last.Name == name && last.Contact == contact &&
                 ReferenceEquals(last.AudioWav, form.Wav)
            ? last.ClientMessageId
            : Guid.NewGuid().ToString("N");
        var submission = new StudioSubmission(form.Kind, name, contact,
            text, form.Wav, form.Seconds, id);
        await SubmitStudioAsync(form, submission);
    }

    private async void RetryStudioButton_Click(object sender, RoutedEventArgs e)
    {
        var form = FormOf(sender);
        if (form.Last is not { } last)
        {
            Announce(StudioLiveMode ? "Nothing to retry."
                                    : "Nothing to retry. Test only, not live.");
            return;
        }
        await SubmitStudioAsync(form, last);
    }

    private async Task SubmitStudioAsync(StudioForm form,
        StudioSubmission submission)
    {
        Announce(StudioLiveMode ? "Sending." : "Sending in this test only.");
        var result = await _studio.SendAsync(submission, _settings.ChatClientId);
        form.Last = submission;
        if (!result.Sent)
        {
            form.RetryButton.Visibility = Visibility.Visible;
            form.RetryButton.Content = StudioLiveMode
                ? "Retry last send" : "Test only, not live: retry last send";
            AutomationProperties.SetName(form.RetryButton, StudioLiveMode
                ? $"Retry last {form.Title} send"
                : $"Test only, not live, retry last {form.Title} send");
            Announce(result.ErrorCode == "not_answering"
                ? $"{form.Title} is not answering yet. Nothing was sent. " +
                  "Your words and recording are kept; retry when ready."
                : $"{form.Title} could not be sent just now. Nothing was " +
                  "sent. Your words and recording are kept; retry when ready.");
            return;
        }
        form.RetryButton.Visibility =
            StudioLiveMode ? Visibility.Collapsed : Visibility.Visible;
        if (result.Duplicate)
        {
            Announce(StudioLiveMode
                ? "Retry received. No double message."
                : "Retry received. No double message. Test only, not live.");
            return;
        }
        var what = submission.AudioWav is not null && submission.Text.Length > 0
            ? "Your words and voice"
            : submission.AudioWav is not null ? "Your voice" : "Your words";
        form.TextBox.Text = "";
        form.Wav = null;
        form.Seconds = 0;
        form.RecordingStatus.Text =
            "No voice recording yet. Recording can be up to 5 minutes.";
        Announce(StudioLiveMode
            ? $"{what} sent to the studio. Thank you."
            : $"{what} received in this test only. Not live; " +
              "nothing reached the studio.");
    }

    // ---- PostTube (slice 6) ----
    // The station's own PostTube page, no Facebook, no sign-in
    // in the app; publishing waits for the station account road.
    // A title is required and every photo must carry its own
    // description, the refusal naming the photo. Also posting
    // to YouTube is per post, off by default, never automatic,
    // and resets after each post. Stub examples are plainly
    // labeled and nothing real is sent; live says plainly when
    // the station service does not answer.

    private void AnnouncePostTubeExample()
    {
        if (PostTubeLiveMode)
        {
            Announce("PostTube. Post to the station's own PostTube " +
                     "page. A title is required, and every photo " +
                     "needs its own description. Also posting to " +
                     "YouTube starts off for this post.");
        }
        else
        {
            Announce($"PostTube. Not live yet. Example: " +
                     $"{_postTubeStub.ScenarioName}. {_postTubeStub.TryWords}");
        }
    }

    private void CyclePostTubeButton_Click(object sender, RoutedEventArgs e)
    {
        _postTubeStub.Next();
        Announce($"Not live yet. Example: {_postTubeStub.ScenarioName}. " +
                 _postTubeStub.TryWords);
    }

    private void ApplyPostTubeModeLabels()
    {
        var live = PostTubeLiveMode;
        PostTubeCycleButton.Visibility =
            live ? Visibility.Collapsed : Visibility.Visible;
        PostTubeRetryButton.Visibility = Visibility.Collapsed;
        PostTubeIntro.Text =
            "Post to the station's own PostTube page. No Facebook. " +
            "There is no sign-in here; publishing waits for the " +
            "station account road." +
            (live
                ? " When the station service answers, the post goes " +
                  "out from here; until then it says plainly that " +
                  "it is not answering, and nothing is published."
                : " Test examples only, not live; nothing here is " +
                  "published yet.") +
            " A title is required, and every photo needs its own " +
            "description before the post can go out. Also posting " +
            "to YouTube is a choice for each post and starts off " +
            "every time; it is never automatic.";
        PostTubeTitleLabel.Text = live
            ? "Post title (required)"
            : "Post title (required, test only, not live)";
        AutomationProperties.SetName(PostTubeTitleBox, live
            ? "Post title, required"
            : "Post title, required, test only, not live");
        PostTubeSendButton.Content = live ? "Post" : "Post (test only, not live)";
        AutomationProperties.SetName(PostTubeSendButton, live
            ? "Post to PostTube" : "Post to PostTube, test only, not live");
    }

    private void AddPostTubeMediaButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Add photos, audio, or video to this PostTube post",
            Multiselect = true,
            Filter =
                "Photos, audio, and video|*.jpg;*.jpeg;*.png;*.gif;*.bmp;" +
                "*.webp;*.heic;*.heif;*.mp3;*.wav;*.m4a;*.aac;*.ogg;" +
                "*.flac;*.wma;*.mp4;*.mov;*.m4v;*.webm;*.avi;*.mkv;*.wmv|" +
                "Photos|*.jpg;*.jpeg;*.png;*.gif;*.bmp;*.webp;*.heic;*.heif|" +
                "Audio|*.mp3;*.wav;*.m4a;*.aac;*.ogg;*.flac;*.wma|" +
                "Video|*.mp4;*.mov;*.m4v;*.webm;*.avi;*.mkv;*.wmv|" +
                "All files|*.*"
        };
        if (dialog.ShowDialog(this) != true)
        {
            Announce("No media added.");
            return;
        }
        SavePostTubeDescription(quiet: true);
        var added = new List<PostTubeMedia>();
        var refused = new List<string>();
        foreach (var path in dialog.FileNames)
        {
            if (PostTubeMedia.KindOf(path) is not { } kind ||
                _postTubeMedia.Any(m => string.Equals(m.Path, path,
                    StringComparison.OrdinalIgnoreCase)))
            {
                refused.Add(System.IO.Path.GetFileName(path));
                continue;
            }
            var media = new PostTubeMedia { Path = path, Kind = kind };
            _postTubeMedia.Add(media);
            added.Add(media);
        }
        RefreshPostTubeMediaStatus();
        if (added.Count > 0)
        {
            PostTubeMediaList.SelectedItem = added[0];
            FocusSelectedItem(PostTubeMediaList);
        }
        var photosNeeding = added.Count(m =>
            m.Kind == PostTubeMediaKind.Photo);
        Announce(
            (added.Count == 0
                ? "No media added. "
                : $"Added {added.Count} " +
                  $"{(added.Count == 1 ? "file" : "files")}: " +
                  string.Join(", ", added.Select(m => m.Display)) + ". ") +
            (photosNeeding > 0
                ? "Every photo needs its own description: arrow to " +
                  "a photo, Tab to its description box, and write " +
                  "what the photo shows. "
                : "") +
            (refused.Count > 0
                ? "Not added, unsupported or already in the post: " +
                  string.Join(", ", refused) + "."
                : ""));
    }

    private void PostTubeMediaList_SelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        // Keep the words typed for the media just left, then load
        // the newly selected media's description for editing.
        if (_postTubeEditing is not null &&
            !ReferenceEquals(_postTubeEditing, PostTubeMediaList.SelectedItem))
        {
            _postTubeEditing.Description = PostTubeMediaDescriptionBox.Text;
            RefreshPostTubeMediaList();
        }
        _postTubeEditing = PostTubeMediaList.SelectedItem as PostTubeMedia;
        PostTubeMediaDescriptionBox.Text = _postTubeEditing?.Description ?? "";
        PostTubeMediaDescriptionLabel.Text = _postTubeEditing is null
            ? "Description for the selected media (required for every photo)"
            : $"Description for {_postTubeEditing.FileName}" +
              (_postTubeEditing.Kind == PostTubeMediaKind.Photo
                  ? " (required)" : " (optional)");
        AutomationProperties.SetName(PostTubeMediaDescriptionBox,
            PostTubeMediaDescriptionLabel.Text);
    }

    private void SavePostTubeDescriptionButton_Click(object sender,
        RoutedEventArgs e) => SavePostTubeDescription();

    private void SavePostTubeDescription(bool quiet = false)
    {
        if (_postTubeEditing is null)
        {
            if (!quiet)
            {
                Announce("No media selected. Add media first, then " +
                         "arrow to it in the list.");
            }
            return;
        }
        _postTubeEditing.Description = PostTubeMediaDescriptionBox.Text;
        RefreshPostTubeMediaList();
        if (!quiet)
        {
            Announce(_postTubeEditing.Description.Trim().Length > 0
                ? $"Description saved for {_postTubeEditing.FileName}."
                : _postTubeEditing.Kind == PostTubeMediaKind.Photo
                    ? $"{_postTubeEditing.FileName} still needs a " +
                      "description; every photo must have one " +
                      "before the post can go out."
                    : $"No description for {_postTubeEditing.FileName}. " +
                      "That is fine for audio and video.");
        }
    }

    private void RemovePostTubeMediaButton_Click(object sender,
        RoutedEventArgs e)
    {
        if (PostTubeMediaList.SelectedItem is not PostTubeMedia media)
        {
            Announce("No media selected to remove.");
            return;
        }
        var index = PostTubeMediaList.SelectedIndex;
        _postTubeMedia.Remove(media);
        _postTubeEditing = null;
        PostTubeMediaDescriptionBox.Text = "";
        RefreshPostTubeMediaStatus();
        if (_postTubeMedia.Count > 0)
        {
            PostTubeMediaList.SelectedIndex =
                Math.Min(index, _postTubeMedia.Count - 1);
            FocusSelectedItem(PostTubeMediaList);
        }
        else
        {
            PostTubeAddMediaButton.Focus();
        }
        Announce($"Removed {media.KindWords.ToLowerInvariant()} " +
                 $"{media.FileName} from this post. " +
                 $"{_postTubeMedia.Count} " +
                 $"{(_postTubeMedia.Count == 1 ? "file" : "files")} left.");
    }

    private void RefreshPostTubeMediaStatus()
    {
        PostTubeMediaStatus.Text = _postTubeMedia.Count == 0
            ? "No media added yet."
            : $"{_postTubeMedia.Count} " +
              $"{(_postTubeMedia.Count == 1 ? "file" : "files")} in " +
              "this post: " +
              string.Join("; ", _postTubeMedia.Select(m => m.Display));
        AutomationProperties.SetName(PostTubeMediaStatus,
            "Media added to this post. " + PostTubeMediaStatus.Text);
    }

    private void RefreshPostTubeMediaList()
    {
        var selected = PostTubeMediaList.SelectedItem;
        PostTubeMediaList.Items.Refresh();
        PostTubeMediaList.SelectedItem = selected;
        RefreshPostTubeMediaStatus();
    }

    private async void SendPostTubeButton_Click(object sender,
        RoutedEventArgs e)
    {
        if (_postTubeSending)
        {
            Announce("Already posting. Wait for the answer.");
            return;
        }
        SavePostTubeDescription(quiet: true);
        var title = PostTubeTitleBox.Text.Trim();
        if (title.Length == 0)
        {
            Announce("Not posted. A title is required. " +
                     "Give the post a title first.");
            PostTubeTitleBox.Focus();
            return;
        }
        var undescribed = _postTubeMedia.FirstOrDefault(m =>
            m.Kind == PostTubeMediaKind.Photo &&
            m.Description.Trim().Length == 0);
        if (undescribed is not null)
        {
            PostTubeMediaList.SelectedItem = undescribed;
            Announce($"Not posted. The photo {undescribed.FileName} " +
                     "needs a description. Every photo must carry " +
                     "its own description, so nobody is left out. " +
                     "Write what this photo shows, then post again.");
            PostTubeMediaDescriptionBox.Focus();
            return;
        }
        var media = _postTubeMedia.Select(m => new PostTubeMediaSnapshot(
            m.Path, m.FileName, m.Kind, m.Description.Trim())).ToList();
        var alsoYouTube = PostTubeYouTubeBox.IsChecked == true;
        var description = PostTubeDescriptionBox.Text.Trim();
        // One client_post_id per draft: resending the same draft
        // reuses it, so a retry never doubles.
        var id = _postTubeLast is { } last && last.Title == title &&
                 last.Description == description &&
                 last.AlsoYouTube == alsoYouTube &&
                 last.Media.SequenceEqual(media)
            ? last.ClientPostId
            : Guid.NewGuid().ToString("N");
        var submission = new PostTubeSubmission(title, description,
            alsoYouTube, media, id);
        await SubmitPostTubeAsync(submission);
    }

    private async void RetryPostTubeButton_Click(object sender,
        RoutedEventArgs e)
    {
        if (_postTubeSending)
        {
            Announce("Already posting. Wait for the answer.");
            return;
        }
        if (_postTubeLast is not { } last)
        {
            Announce(PostTubeLiveMode ? "Nothing to retry."
                                      : "Nothing to retry. Test only, not live.");
            return;
        }
        await SubmitPostTubeAsync(last);
    }

    private async Task SubmitPostTubeAsync(PostTubeSubmission submission)
    {
        _postTubeSending = true;
        PostTubeSendButton.IsEnabled = false;
        try
        {
            Announce(PostTubeLiveMode ? "Posting." : "Posting in this test only.");
            var result = await _postTube.SendAsync(submission,
                _settings.ChatClientId);
            _postTubeLast = submission;
            if (!result.Sent)
            {
                PostTubeRetryButton.Visibility = Visibility.Visible;
                PostTubeRetryButton.Content = PostTubeLiveMode
                    ? "Retry last post" : "Test only, not live: retry last post";
                AutomationProperties.SetName(PostTubeRetryButton,
                    PostTubeLiveMode
                        ? "Retry last PostTube post"
                        : "Test only, not live, retry last PostTube post");
                Announce(result.ErrorCode == "not_answering"
                    ? "PostTube is not answering yet. Nothing was " +
                      "published. Your draft is kept; retry when ready."
                    : "The post could not go out just now. Nothing " +
                      "was published. Your draft is kept; retry when ready.");
                return;
            }
            PostTubeRetryButton.Visibility =
                PostTubeLiveMode ? Visibility.Collapsed : Visibility.Visible;
            if (result.Duplicate)
            {
                Announce(PostTubeLiveMode
                    ? "Retry received. No double post."
                    : "Retry received. No double post. Test only, not live.");
                return;
            }
            var mediaWords = submission.Media.Count == 0
                ? "with no media"
                : $"with {submission.Media.Count} " +
                  $"{(submission.Media.Count == 1 ? "file" : "files")}";
            var youTubeWords = submission.AlsoYouTube
                ? " Also to YouTube, as chosen for this post only."
                : " PostTube only; YouTube was left off.";
            PostTubeTitleBox.Text = "";
            PostTubeDescriptionBox.Text = "";
            PostTubeYouTubeBox.IsChecked = false;
            _postTubeMedia.Clear();
            _postTubeEditing = null;
            PostTubeMediaDescriptionBox.Text = "";
            RefreshPostTubeMediaStatus();
            Announce(PostTubeLiveMode
                ? $"Posted to the station's PostTube page: " +
                  $"{submission.Title}, {mediaWords}.{youTubeWords} Thank you."
                : $"Received in this test only: {submission.Title}, " +
                  $"{mediaWords}.{youTubeWords} Not live; nothing " +
                  "was published. The YouTube choice is off again " +
                  "for the next post.");
        }
        finally
        {
            _postTubeSending = false;
            PostTubeSendButton.IsEnabled = true;
        }
    }

    // ---- Settings ----

    private string[] SettingLines() => new[]
    {
        $"Hearing mode: {_settings.HearingMode}",
        $"Balance step: {_settings.BalanceStep} of 20. " +
            "Below 10 leans left, 10 is centre, above 10 leans right. " +
            "It only quiets the other ear, never boosts.",
        $"Words shown: {(_settings.WordsShown ? "On" : "Off")}",
        $"Chat source: {(LiveMode ? "Live station" : "Stub")}",
        $"Announcements and schedule source: {(AppLiveMode ? "Live station" : "Stub")}",
        $"Notifications: {(_settings.Notifications ? "On" : "Off")}",
        $"Feedback and Message studio source: {(StudioLiveMode ? "Live station" : "Stub")}",
        $"PostTube source: {(PostTubeLiveMode ? "Live station" : "Stub")}",
        $"Listening door: {(_settings.ListeningDoor == "Network" ? "Network, not open yet" : "Public")}. " +
            DoorWords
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
            case 3:
                _settings.ChatSource = LiveMode ? "Stub" : "Live";
                LeaveChat();
                _chatState = null;
                _lastSend = null;
                _lastRequest = null;
                _guidelineParagraphs = ChatGuidelines.Paragraphs;
                _guidelinesVersion = ChatGuidelines.DraftVersion;
                GuidelinesList.Visibility = Visibility.Collapsed;
                AcceptGuidelinesButton.Visibility = Visibility.Collapsed;
                ApplyChatModeLabels();
                Announce(LiveMode ? "Live station" : "Stub");
                break;
            case 4:
                _settings.AppSource = AppLiveMode ? "Stub" : "Live";
                _feedErrorSaid = false;
                ApplyFeedModeLabels();
                Announce(AppLiveMode ? "Live station" : "Stub");
                _ = LoadAnnouncementsAsync();
                _ = LoadUpcomingAsync();
                break;
            case 5:
                _settings.Notifications = !_settings.Notifications;
                Announce(_settings.Notifications ? "On" : "Off");
                break;
            case 6:
                _settings.FeedbackSource = StudioLiveMode ? "Stub" : "Live";
                ApplyStudioModeLabels();
                Announce(StudioLiveMode ? "Live station" : "Stub");
                break;
            case 7:
                _settings.PostTubeSource = PostTubeLiveMode ? "Stub" : "Live";
                ApplyPostTubeModeLabels();
                Announce(PostTubeLiveMode ? "Live station" : "Stub");
                break;
            case 8:
                _settings.ListeningDoor =
                    _settings.ListeningDoor == "Network"
                        ? "Public" : "Network";
                _doorExample = 0;
                RefreshDoorIndicator();
                Announce(DoorWords);
                break;
        }
        SettingsStore.Save(_settings);
        RefreshSettingsList();
        FocusSelectedItem(SettingsList);
        e.Handled = true;
    }
}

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
                Announce("Live Host Chat. The chat is closed — it is not here yet. " +
                         "Tab to read how it will work, and to send a prayer request.");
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
            case 4: PrayerNameBox.Focus(); break;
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
                Announce($"Hearing mode: {_settings.HearingMode}. " + _settings.HearingMode switch
                {
                    "Balanced" => "Stereo that leans toward one ear; levels only.",
                    "Mono" => "Everything folded to both ears, so nothing is missed.",
                    _ => "Full stereo, unchanged."
                });
                break;
            case 1:
                _settings.BalanceStep = Math.Clamp(_settings.BalanceStep + direction, 0, 20);
                Announce($"Balance step: {_settings.BalanceStep} of 20" +
                         (_settings.BalanceStep == 10 ? ", centre." :
                          _settings.BalanceStep < 10 ? ", leaning left." : ", leaning right.") +
                         (_settings.HearingMode == "Immersive"
                             ? " It rests under Immersive and is live under Balanced and Mono."
                             : ""));
                break;
            case 2:
                _settings.WordsShown = !_settings.WordsShown;
                Announce($"Words shown: {(_settings.WordsShown ? "On" : "Off")}.");
                break;
        }
        SettingsStore.Save(_settings);
        RefreshSettingsList();
        FocusSelectedItem(SettingsList);
        e.Handled = true;
    }
}

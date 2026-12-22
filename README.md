# Blind Community Radio — Windows app

A true native Windows app for Blind Community Radio — not the
website in a shell. Built under Nasko's ruling of December 21,
2026: Kenneth builds the first version with Leonardo, Devlin keeps
the record, and Kenneth's NVDA pass settles the shapes before any
wider word. No account, no sign-in; listening asks for nothing.

Version 0.1.14 — slice 7, the two doors, the last of the
seven: the app shows the listener which door they are on.
Exact indicator words: "You are listening through the public
door." While the Network door waits: "The Network door is not
open yet. You are listening through the public door." When it
answers: "You are listening through the Network door."
Premiere listings read "This premiere plays on both doors."
The indicator stands on Listen and in Settings (Listening
door: Public, or Network, not open yet; Left/Right changes
it), announces once when it changes, and is readable on
request with the Which door am I on button; it never repeats
itself. Choosing Network keeps listening on the real public
stream and asks for no account or credentials, because the
Network door waits on the account road. A test-only button on
Listen cycles stub examples — waiting, then Network open,
then back to the saved door — each labeled not live, changing
nothing real. Premieres stand under Radio and Podcasts, then
Shows: Red Horse Ranch, first episode premiering January 1,
2027, plays on both doors, with continued listening on the
Network door after the premiere. Slice 6 stands, PostTube: a PostTube section with an
accessible composer for the station's own PostTube page — no
Facebook, and no sign-in or account road in the app yet;
publishing waits for the station account road. A title is
required; a post description; also posting to YouTube is a
per-post choice, off by default, never automatic, and resets
after each post. Media files (photos, audio, video) are added
through a file picker, several at once, listed with their
descriptions editable in place and removable; every photo
must carry its own description before a post can go out, and
the refusal names the photo and lands on its description box.
Proposed endpoint, plainly not live, POST multipart
https://blindcommunityradio.org/api/app/v1/posttube
(client_id, client_post_id, title, description, also_youtube,
media_count, and per item media_<n> file, media_<n>_kind,
media_<n>_description); stub default sends nothing real,
scenarios posting works / plain error / not answering, retry
reuses client_post_id so it never doubles, drafts kept on
failure, confirmation in stub plainly says nothing was
published. Settings PostTube source Stub (default) or Live
station; live is a real multipart client and with no answer
says so plainly, never falling back to examples. Slice 5
stands, chat placement: Live Host Chat no
longer stands loose under Radio and Podcasts. The road is
Radio and Podcasts, then Shows, then the All Abilities Gospel
program, then Live Host Chat inside that program, its item
naming its state plainly (closed until the host opens it,
open only when the host has opened it). Shows holds the
programs, All Abilities Gospel and Ability Corner; Gospel
broadcasts stay reachable both under Radio and inside the
Gospel program, and Ability Corner seasons both under
Podcasts and under Shows. Back and Escape return one level:
chat to the Gospel program, program to Shows, Shows to Radio
and Podcasts. Placement and labels only; the chat shape and
stub-to-live switch are unchanged, and Prayer Requests keeps
its own top section. Slice 4 stands: Feedback and Message studio: two new
sections, voice, typing, and AAC words carrying the same weight,
text or a voice recording (or both) complete, Message studio
always open for comments and shoutouts. Recording is first-class
(NAudio microphone to WAV, 5 minutes at most): F2 record/stop,
F3 play back, delete and re-record, F4 speaks time left only
when asked. Proposed endpoints, plainly not live, POST multipart
https://blindcommunityradio.org/api/app/v1/feedback and
.../message-studio (client_id, client_message_id, optional name
and contact, text, audio WAV), landing in the station Gmail
when live; stub default sends nothing real, scenarios success /
plain error / not answering, retry reuses client_message_id so
it never doubles, drafts kept on failure. Settings Feedback and
Message studio source Stub (default) or Live station; live with
no answer says so plainly and never falls back to examples.
Slice 3 stands: announcements and schedule: an
Announcements section and upcoming shows on Schedule, stub
examples plainly labeled not live, proposed endpoints
https://blindcommunityradio.org/api/app/v1/announcements and
.../schedule (envelope items + generated_at; id, title, body,
starts_at, ends_at, updated_at, notify; schedule show/host;
times in the listener's local time). Announcements poll every
5 minutes, schedule on open and hourly, updating quietly; seen
ids are kept locally so a new item notifies once (assertive
in-app announcement; no Windows toast without package identity)
and never repeats; Notifications setting on/off. Settings
Announcements and schedule source Stub (default) or Live
station; live with no answer says so plainly once and never
falls back to stub examples. Standing website schedule stays
below upcoming shows. Slice 2 stands: Ability Corner
comes from the podcast feed (feed.xml), the one source for
seasons, episode summaries, audio, and duration. Podcasts,
then Ability Corner, then choose a season (derived from the
feed, never hard-coded), then that season's episodes. Every
episode's feed description is shown labeled Summary in the
readable text box. Captions and transcript names derive from
the episode link. Gospel under Radio is unchanged. Slice 1
shape stands: sections, Prayer Requests its own section, one
play/stop toggle, balance step in words, Listening Updates
never blank, installer Start Menu and Desktop shortcuts.

## The sections

- **Listen** — the station, one press deep, with the door
  indicator and Which door am I on. Plays
  https://listen.blindcommunityradio.org/live (the server falls
  back to the rotation, then the offline loop, behind that one
  address). Now-playing is checked from
  https://listen.blindcommunityradio.org/title.json about every
  20 seconds; an empty title shows resting words, and a failed
  check keeps the last true title.
- **Radio and Podcasts** — Radio: All Abilities Gospel
  broadcasts from the Broadcasts page. Podcasts: Ability
  Corner, then a season chosen from the seasons present in
  the podcast feed (feed.xml), then that season's episodes,
  each with audio, duration, captions, full written words,
  and its feed description shown labeled Summary. Shows: the
  programs, All Abilities Gospel (its Broadcasts, and Live
  Host Chat inside the program), Ability Corner (its
  seasons), and Premieres (Red Horse Ranch, January 1, 2027,
  on both doors). Old-time radio joins here episode by episode as
  the words are transcribed; none is listed yet.
- **Announcements** — station announcements, readable list
  with full words below, new ones notified once.
- **Schedule** — upcoming shows in local time, then the
  station's standing shape exactly as the website states it,
  fetched from the Broadcasts page, with a plain note that
  Bristol is building the schedule. No invented times.
- **Listening Updates** — the Various Abilities Listening Updates
  page as a native readable screen, fetched from the website.
- **Live Host Chat** (inside All Abilities Gospel, under Shows) — slices 1–3, state, door, messages, and
  requests, plus the stub-to-live switch (v0.1.6). Settings
  carries one Chat source setting, Stub (the default) or Live
  station, and an editable live base address (default
  https://blindcommunityradio.org/api/chat/v1/, endpoints
  state, guidelines, join, messages, requests). Live mode is a
  real HTTPS/JSON client in the filed v1 shape with a 10-second
  timeout: state polled every 5 seconds, guidelines fetched and
  accepted before joining, display-name join, messages with
  client_message_id dedupe, and requests carrying a session
  token when joined or the app's stable client_id when not, so
  joining chat is never required to send a request. The station
  service does not answer yet, so live mode says plainly "Live
  host chat is not answering yet" and never falls back to stub
  examples; the test button and examples exist only in stub
  mode, and labels follow the switch. In stub mode the screen
  runs on plainly labeled test examples and nothing reaches the
  studio: chat state (closed, question with the host's prompt, or
  chill) polled every 5 seconds in the filed v1 shape, requests
  open or closed shown separately from chat, draft guidelines
  version 1 (not published; final wording is Nasko's call) as a
  paragraph list with an accept step before first join, the
  accepted version remembered and re-presented only if it rises,
  and joining with a display name only, no account. A clearly
  labeled test button cycles example states and error codes for
  Kenneth's NVDA check. Messages (slice 2) run on the same stub:
  the most recent 100 example messages on joining, quiet append
  on the 5-second poll without speaking each line or moving the
  person's place, F5 or a button to refresh with a quiet count,
  removed messages taken out silently, and sending with a
  client_message_id so a retry never doubles — a clearly labeled
  test button retries the last send to prove it. Sent messages
  are labeled test only and never pretend to reach the studio.
  Requests (slice 3) run on their own road against the same
  stub: a prayer/song form usable whenever the requests switch
  is open, even while chat is closed and without joining;
  private by default, with a plain ask before may-be-aired is
  set yes, and confirmation echoed in the person's own terms.
  When requests are closed the refusal names the Prayer Requests section as the any-time prayer road. The test button announces
  which example is showing and what to try in it. No fake
  room. In the Prayer Requests section, clearly distinguished,
  the station's real Connect prayer form sits after the test form,
  posting to the same endpoint the Connect page uses.
- **Feedback** — tell the station what you would like, by voice,
  typing, or AAC words, same weight.
- **Message studio** — always open, comments and shoutouts for
  the studio, by voice, typing, or AAC words, same weight.
- **PostTube** — composer for the station's own PostTube page:
  title required, description, per-post also-YouTube choice off
  by default, media picker for photos/audio/video, every photo
  described before posting. Stub examples until the station
  account road answers.
- **Birthdays** — native form posting to the same endpoint the
  Connect page birthday form uses (name to announce, birthday,
  optional message). The endpoint address is read from the live
  Connect page each time, so the app follows the website.
- **Settings** — hearing mode (Immersive full stereo, Balanced
  levels leaning to one ear, Mono everything folded to both ears
  as the average of the two sides), balance step 0–20 with centre
  at 10 (only quiets the other ear, never boosts; live under
  Balanced and Mono, rests under Immersive), and words shown
  on/off where words exist, the Chat source stub-to-live
  switch (Stub default, or Live station; announced by value
  only), and the live chat base address. Saved in
  `%LocalAppData%\BlindCommunityRadio\settings.json` and applied
  in the playback pipeline for both the stream and episodes.

## Keyboard

- Arrow through the places list; first-letter navigation works in
  the places and shows lists.
- Tab moves into the open place. F6 moves between the places list
  and the open place. Escape comes back to the places.
- Listen: Enter on Play the station / Stop the station.
- Shows: Enter on an episode plays it; Tab to Play episode, Stop,
  Read the words, Read captions. Words and captions land in a
  read-only text box arrows can read.
- Settings: Up/Down choose a setting, Left/Right change it; each
  change saves and applies right away and is announced.
- Announcements go through an assertive live region. Focus
  follows selection in lists and is claimed after the window is
  shown. Built on UI Automation, so it answers to NVDA, JAWS, and
  Narrator.

## Honest limits

- The station chat service is not answering yet. Stub mode
  (the default) runs slices 1–3 on local test examples and says
  so everywhere; live mode points at the station address and
  says plainly when it does not answer. The hosts-only test is
  the Settings switch flip, not a rebuild. Real prayer
  requests use the existing Connect form endpoint meanwhile;
  real song requests wait for the station service.
- Live words/captions for the stream are not here yet; the app
  says so plainly. Recorded shows carry captions and words.
- A Windows computer has no vibration motor, so the felt channel
  is named, not faked; it belongs to the phone apps.
- Hearing choices are applied by this app's own playback
  pipeline. Devlin's note stands: no other surface sounds them
  yet.
- The app and installer are unsigned, so Windows SmartScreen may
  warn on first run.
- Built and packaged on Linux. Kenneth's NVDA pass is the
  witness of record. Packaging is multi-file, not single-file:
  the single huge file stayed silent on Kenneth's laptop.
- No update checker yet, and no public download. Delivery is
  Kenneth and Nasko's call.

## Build

Requires the .NET 8 SDK.

```
dotnet build src/BlindCommunityRadio/BlindCommunityRadio.csproj -c Release
dotnet publish src/BlindCommunityRadio/BlindCommunityRadio.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false
```

On Linux add `-p:EnableWindowsTargeting=true`.

The installer (`installer/BlindCommunityRadioSetup/`) embeds the
app zip as `payload.zip` and installs per-user to
`%LocalAppData%\Programs\Blind Community Radio` — no
administrator prompt — with Start Menu and Desktop shortcuts and
an uninstall entry. It is a three-step wizard that reads cleanly
with NVDA: Welcome (where it installs, no administrator
password, and the honest SmartScreen note — the app is unsigned,
so choose More info, then Run anyway), Installing (progress
announced in steps), and Finish (Launch now, focused, or Close).
The uninstaller stops a running copy, removes shortcuts, the
uninstall entry, and the install folder, and closes itself with
no pause. Each release publishes `SHA256SUMS.txt` beside the
downloads, with the version named in every file. Put the app zip
at `installer/BlindCommunityRadioSetup/payload.zip` before
publishing the installer the same way.

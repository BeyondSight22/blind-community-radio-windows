# Blind Community Radio — Windows app

A true native Windows app for Blind Community Radio — not the
website in a shell. Built under Nasko's ruling of December 21,
2026: Kenneth builds the first version with Leonardo, Devlin keeps
the record, and Kenneth's NVDA pass settles the shapes before any
wider word. No account, no sign-in; listening asks for nothing.

Version 0.1.0 — first version for Kenneth's pass.

## The places

- **Listen** — the station, one press deep. Plays
  https://listen.blindcommunityradio.org/live (the server falls
  back to the rotation, then the offline loop, behind that one
  address). Now-playing is checked from
  https://listen.blindcommunityradio.org/title.json about every
  20 seconds; an empty title shows resting words, and a failed
  check keeps the last true title.
- **Shows** — Ability Corner episodes and All Abilities Gospel
  broadcasts, read from the station's show pages, each with audio,
  captions, and full written words. A summary appears on an
  episode only when one exists in the podcast feed
  (feed.xml) — currently only a hand-written summary counts;
  short feed descriptions are not shown as summaries. Old-time
  radio joins here episode by episode as the words are
  transcribed; none is listed yet.
- **Schedule** — the station's standing shape exactly as the
  website states it, fetched from the Broadcasts page, with a
  plain note that Bristol is building the schedule. No invented
  times.
- **Listening Updates** — the Various Abilities Listening Updates
  page as a native readable screen, fetched from the website.
- **Live Host Chat** — designed, not built yet. The screen says
  plainly the chat is closed and not here yet: the host opens it
  during a live show for a question or a chill-and-chat time,
  some shows carry no chat, prayer and song requests will go
  through that door to the studio private by default and aired
  only by permission, and Ava will watch over it against
  published guidelines (writing those is part of the chat build).
  No fake chat. Until it lands, the screen carries the station's
  existing prayer request form, posting to the same endpoint the
  Connect page uses.
- **Birthdays** — native form posting to the same endpoint the
  Connect page birthday form uses (name to announce, birthday,
  optional message). The endpoint address is read from the live
  Connect page each time, so the app follows the website.
- **Settings** — hearing mode (Immersive full stereo, Balanced
  levels leaning to one ear, Mono everything folded to both ears
  as the average of the two sides), balance step 0–20 with centre
  at 10 (only quiets the other ear, never boosts; live under
  Balanced and Mono, rests under Immersive), and words shown
  on/off where words exist. Saved in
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

- Live host chat is not built; the screen says so. Song requests
  wait for that door. Prayer requests use the existing Connect
  form endpoint meanwhile.
- Live words/captions for the stream are not here yet; the app
  says so plainly. Recorded shows carry captions and words.
- A Windows computer has no vibration motor, so the felt channel
  is named, not faked; it belongs to the phone apps.
- Hearing choices are applied by this app's own playback
  pipeline. Devlin's note stands: no other surface sounds them
  yet.
- The app and installer are unsigned, so Windows SmartScreen may
  warn on first run.
- Built and packaged on Linux; it has not run on Windows yet.
  Kenneth's NVDA pass is the witness of record.
- No update checker yet, and no public download. Delivery is
  Kenneth and Nasko's call.

## Build

Requires the .NET 8 SDK.

```
dotnet build src/BlindCommunityRadio/BlindCommunityRadio.csproj -c Release
dotnet publish src/BlindCommunityRadio/BlindCommunityRadio.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

On Linux add `-p:EnableWindowsTargeting=true`.

The installer (`installer/BlindCommunityRadioSetup/`) embeds the
app zip as `payload.zip` and installs per-user to
`%LocalAppData%\Programs\Blind Community Radio` with Start Menu
and Desktop shortcuts and an uninstall entry, the same pattern as
the Access Launcher installer. Put the app zip at
`installer/BlindCommunityRadioSetup/payload.zip` before publishing
the installer the same way.

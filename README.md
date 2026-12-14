# MetroTunes

A YouTube Music client for Windows 10 Mobile, styled after the MixRadio app.
It runs entirely on the phone: no PC or bridge server is needed.

Built for the Lumia 950 (ARM, Windows 10 Mobile build 15063 or later).

## Features

- **Google TV-style sign-in.** The phone shows a code; you enter it at
  google.com/device on another device. Your password never touches the phone.
- **Streaming** of YouTube Music audio (AAC/M4A), with background playback and
  lock-screen / volume-overlay controls.
- **MixRadio look and feel:** the same hub (play, mixes, my music, search),
  tile sizes, fonts, colours, now-playing layout, page transitions (turnstile
  and slide) and tile press effect.
- **Mixes** from the YouTube Music home page and charts.
- **Search** for songs, albums, artists and playlists, with suggestions.
- **Artist and album pages**, and artist radio from any song.
- **My music** (when signed in): liked songs, artists and albums from them, and
  your playlists. Like / dislike from the player.
- **Shuffle and repeat.**
- **Blur background** option for the hub, artist and now-playing pages.
- **Live tile** with the art, title and artist of the song playing.

## How it works

| Part | Source |
|---|---|
| Catalog, search, radio, charts | YouTube Music web API (InnerTube, `WEB_REMIX` client), anonymous |
| Audio streams | InnerTube `player` with clients that return plain URLs (VISIONOS, then ANDROID_VR, then IOS), itag 140 |
| Sign-in | Google OAuth 2.0 device flow |
| Library, likes | YouTube Data API v3 |

## Layout

- `Core/`: HTTP and JSON helpers, models, Google sign-in and Data API
  (`Google.cs`), InnerTube catalog (`Music.cs`, `MusicParser.cs`) and stream
  resolving (`Streams.cs`).
- `Services/`: the player (`Player.cs`), page transitions (`Nav.cs`) and the
  live tile (`LiveTile.cs`).
- `Pages/`: hub, now playing, artist, album/playlist and sign-in pages.
- `tests/`: Python checks for the parser and the stream picker against saved
  YouTube Music replies.
- `tools/import-mixradio-assets.ps1`: builds the logos and icons from your own
  copy of the MixRadio XAP.

## Setup

### 1. Logos and icons

The MixRadio artwork is not in this repository. Build it from your own copy of
the MixRadio XAP:

```powershell
.\tools\import-mixradio-assets.ps1 -Xap "path\to\MixRadio.xap"
```

Without the XAP, restore the neutral placeholders instead:

```powershell
.\tools\import-mixradio-assets.ps1 -Placeholder
```

### 2. Build

Needs Visual Studio 2022 with the UWP workload and ARM build tools, and a
signing key `MetroTunes_TemporaryKey.pfx` (not committed) whose subject
matches the manifest publisher.

```powershell
& "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\amd64\MSBuild.exe" MetroTunes.csproj /restore /p:Configuration=Release /p:Platform=ARM /p:UapAppxPackageBuildMode=SideloadOnly
```

The package lands in `AppPackages\MetroTunes_<version>_ARM_Test\`.

### 3. Install

On the phone: Settings > Update & security > For developers > Developer mode,
and turn on Device Portal. Connect the phone by USB, then install the `.appx`
with its `Dependencies\arm\*.appx` through Device Portal
(`http://127.0.0.1:10080`, Apps > Install app), or with `WinAppDeployCmd`.

### 4. Google sign-in (one time)

1. In [Google Cloud Console](https://console.cloud.google.com), create a
   project and enable **YouTube Data API v3**.
2. Set up the OAuth consent screen (External) and add your Google account as a
   test user.
3. Create an OAuth client ID of type **TVs and Limited Input devices**.
4. In the app, open my music > sign in, enter the client ID and secret, then
   enter the code shown at google.com/device.

Tokens are kept in the phone's credential vault.

## Tests

```powershell
py -3.12 tests\fixtures.py       # fetch fresh YouTube Music replies into tests\fixtures
py -3.12 tests\check_paths.py    # parser paths against the fixtures
py -3.12 tests\check_streams.py  # stream format picking and URL expiry
```

## Troubleshooting

Errors are written to `errors.log` in the app's LocalState folder, which you can
download through Device Portal (File explorer > LocalAppData > MetroTunes).

## Disclaimer

Not affiliated with Google, YouTube, Nokia or MixRadio. For personal use.

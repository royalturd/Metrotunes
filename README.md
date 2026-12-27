# MetroTunes

YouTube Music for Windows 10 Mobile, made to look and feel like the MixRadio app.
Runs on the phone by itself, with no PC needed. Built for the Lumia 950 (ARM, build 15063+).

[![Latest release](https://img.shields.io/github/v/release/royalturd/Metrotunes?style=flat-square&labelColor=1c1c1c&color=ff2e80&label=release)](https://github.com/royalturd/Metrotunes/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/royalturd/Metrotunes/total?style=flat-square&labelColor=1c1c1c&color=ff2e80)](https://github.com/royalturd/Metrotunes/releases)
![Windows 10 Mobile, ARM](https://img.shields.io/badge/platform-Windows%2010%20Mobile%20%C2%B7%20ARM-ff2e80?style=flat-square&labelColor=1c1c1c)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-ff2e80?style=flat-square&labelColor=1c1c1c)](LICENSE)

<a href="https://metrostore.github.io/"><img src="docs/metrostore-badge.png" width="208" alt="Available on MetroStore"></a>

## Features

- Sign in with a code at google.com/device, the way a TV does
- Stream songs, with background playback and lock-screen controls
- Mixes, charts, search, artist and album pages, artist radio
- My music: liked songs, artists, albums and playlists
- Like / dislike, shuffle, repeat
- MixRadio layout, transitions and tile press
- Blur background option
- Live tile showing the song playing
- Top bar with the play time on every page, tap it to open now playing
- Lyrics on now playing, on/off from the menu
- Zune HD style screensaver, with a timeout setting
- Album art on the lock screen
- Audio settings: high or low quality on Wi-Fi and on mobile data
- Pin a song's mix to Start

## Mockups

Mockups of the screens as they are in the app (MixRadio's layout, scaled for Windows 10 Mobile). The songs, artists and covers in them are made up.

| Now playing | Home while playing |
| --- | --- |
| ![Now playing](docs/mockups/now-playing.png) | ![Home while playing](docs/mockups/home-playing.png) |

| Top bar with play time | Home top bar |
| --- | --- |
| ![Top bar](docs/mockups/top-bar.png) | ![Home top bar](docs/mockups/home-top-bar.png) |

| Bottom bar and menus | Lyrics and audio settings |
| --- | --- |
| ![Bottom bar](docs/mockups/bottom-bar.png) | ![Lyrics and audio settings](docs/mockups/lyrics-audio-settings.png) |

| Screensaver | Screensaver timeout |
| --- | --- |
| ![Screensaver](docs/mockups/screensaver.png) | ![Screensaver timeout](docs/mockups/screensaver-timeout.png) |

| Update checker | Your year in music |
| --- | --- |
| ![Update checker](docs/mockups/update-checker.png) | ![Your year in music](docs/mockups/year-in-music.png) |

| About page | Error log |
| --- | --- |
| ![About page](docs/mockups/about-page.png) | ![Error log](docs/mockups/error-log.png) |

## Build and install

1. Build with Visual Studio 2022 (UWP workload, ARM tools). It needs a signing key
   `MetroTunes_TemporaryKey.pfx`, which is not in the repo:
   ```powershell
   & "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\amd64\MSBuild.exe" MetroTunes.csproj /restore /p:Configuration=Release /p:Platform=ARM /p:UapAppxPackageBuildMode=SideloadOnly
   ```
2. Turn on Developer mode and Device Portal on the phone, plug it in by USB, and install
   the `.appx` from `AppPackages\` with its `Dependencies\arm` files at `http://127.0.0.1:10080`.

## Sign-in (optional)

The app works without signing in: search, mixes, charts, artist and album pages and streaming
all need no account. Signing in adds your liked songs, playlists and like / dislike.

The app ships without a Google client, so to sign in you bring your own. In Google Cloud
Console, enable **YouTube Data API v3** and create an OAuth client of type
**TVs and Limited Input devices**. Then in the app open my music, tap sign in, enter the
client ID and secret, scan the QR code with another device and enter the code shown.
The ID and secret stay on the phone.

> **Google's "unverified app" warning.** Google has not verified the client you make, so while signing in you will see a page saying **Google hasn't verified this app**. That is expected: it is your own client. Check that it shows the name you gave it, then choose **Advanced** (or **Continue**) to go on. Never go on for a client you didn't make yourself.

## To do

- [ ] Artist bio on the artist "about" page
- [x] Music only in liked songs: leave out normal videos, with a switch in settings
- [ ] Offline mixes / downloads
- [x] Lyrics
- [ ] Create-mix tile (pick artists to build a mix)
- [x] Audio settings page
- [ ] Settings page (blur, live tile on/off, account)

## License

Copyright (C) 2026 royalturd. MetroTunes is free software under the [GNU General Public License v3.0](LICENSE):
you may use, change and share it, and if you publish a changed version you publish its source under the same license.
It comes with no warranty.

MixRadio's icons and pictures (in `Assets/mr` and the player) belong to their owners and are not covered by this license.

Not affiliated with Google, YouTube, Nokia or MixRadio.

# MetroTunes

YouTube Music for Windows 10 Mobile, made to look and feel like the MixRadio app.
Runs on the phone by itself, with no PC needed. Built for the Lumia 950 (ARM, build 15063+).

## Features

- Sign in with a code at google.com/device, the way a TV does
- Stream songs, with background playback and lock-screen controls
- Mixes, charts, search, artist and album pages, artist radio
- My music: liked songs, artists, albums and playlists
- Like / dislike, shuffle, repeat
- MixRadio layout, transitions and tile press
- Blur background option
- Live tile showing the song playing

## Build and install

1. Get the logos from your own MixRadio XAP (or use `-Placeholder`):
   ```powershell
   .\tools\import-mixradio-assets.ps1 -Xap "path\to\MixRadio.xap"
   ```
2. Build with Visual Studio 2022 (UWP workload, ARM tools). It needs a signing key
   `MetroTunes_TemporaryKey.pfx`, which is not in the repo:
   ```powershell
   & "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\amd64\MSBuild.exe" MetroTunes.csproj /restore /p:Configuration=Release /p:Platform=ARM /p:UapAppxPackageBuildMode=SideloadOnly
   ```
3. Turn on Developer mode and Device Portal on the phone, plug it in by USB, and install
   the `.appx` from `AppPackages\` with its `Dependencies\arm` files at `http://127.0.0.1:10080`.

## Sign-in setup (one time)

In Google Cloud Console, enable **YouTube Data API v3** and create an OAuth client of type
**TVs and Limited Input devices**. In the app, open my music, sign in, enter the client ID and
secret, and enter the code shown at google.com/device.

## To do

- [ ] Test everything on the phone (sign-in, playback, live tile, transitions)
- [ ] Screenshots for this README
- [ ] Artist bio on the artist "about" page
- [ ] Offline mixes / downloads
- [ ] Lyrics
- [ ] Create-mix tile (pick artists to build a mix)
- [ ] Settings page (blur, live tile on/off, account)

Not affiliated with Google, YouTube, Nokia or MixRadio. For personal use.

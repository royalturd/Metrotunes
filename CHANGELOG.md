# Changelog

## 1.4.1 (2026-12-30)

### Added
- **Sign in without your own Google client**: tap sign in, scan the QR code and enter the code. Google shows an
  "unverified app" warning, and allows 100 people until it has verified MetroTunes.
- **Use your own client**: still possible, with a link on the sign-in page.

## 1.4.0 (2026-12-30)

### Added
- **Your year in music**: minutes, most played artists and songs. It is counted on the phone and never leaves it,
  starting with what you play from this version on. A switch in settings turns it off.
- **Update check**: a note on home when a new version is on GitHub. The app can save its files to Downloads; you
  install them yourself. A switch turns it off.
- **About page** with the version, updates and the error log.
- **Error log page**: read the log and share it. Links, sign-in details and file paths are taken out first, and
  nothing is sent by itself.
- **Song and artist name in the top bar**: they take turns while a song plays.

### Fixed
- Covers made from YouTube video pictures are centred and have no black bars.
- The see-through gap above the buttons at the bottom of the screen is gone.

### Other
- MetroTunes is now free software under the GPL-3.0 license.

## 1.3.0 "Unity" (2026-12-25)

Released together with the first release for Windows Phone 8.1.

### Added
- **Synced lyrics**: the line being sung is big and bold. They can also show on the screensaver.
- **Only music in liked songs**: normal videos you liked on YouTube are left out. On by default, with a switch
  in settings.
- **Sign in with a QR code**: scan it with another device instead of typing the address.
- **One settings page** for audio, player, local music and sign-in.
- **Welcome screen** the first time the app opens.

### Changed
- The publisher is now royalturd, with a new certificate. Uninstall earlier versions first.
- Mixes show right away: the last ones appear at once and refresh in the background.
- The app uses less memory, for phones with 1 GB.
- Error messages are clearer, and a short note shows when a song gets skipped.

### Fixed
- Songs that YouTube or the phone's player refused now play.
- Songs no longer stop a while after they start when YouTube cuts off the link.
- A liked song whose upload was withdrawn plays from its new upload.
- Losing the connection stops the music instead of skipping through the whole queue.
- The recently played list is correct again.

## 1.2.0 (2026-12-21)

### Added
- **Sleep timer** in the now-playing menu: 15, 30 or 45 minutes, 1 hour, or the end of this song.
  Now playing counts down ("sleep in 23:41", tap to change); the music fades out over the last
  10 seconds, then pauses. It keeps running with the screen off.
- **Gapless playback** (audio settings, on by default): the next song opens 30 seconds early, so
  there is no silence between songs.
- **Crossfade** (audio settings, off to 12 seconds): the end of a song blends into the next, and
  next and previous fade quickly instead of cutting. Albums and folders played in order stay gapless.
- **Local music** section on home: songs, artists, albums and a folder browser for the music on
  the phone and the SD card, with shuffle all, open file (play a file from anywhere) and rescan.
- New files show up on their own: the phone is rescanned every 45 seconds while the app is open
  and whenever it comes back to the front.
- **Automatic metadata**: phone songs are matched on YouTube Music in the background. A match
  fills in only what the file is missing (title, artist, album, album art) and brings lyrics and
  "refresh mix" to phone songs. Matches are saved, so they work offline. Press and hold a song to
  undo the match or match it again.
- Tags are read from the files themselves (ID3v1/v2, with embedded or cover.jpg art); artist lists
  such as "A/B" show as "A, B".
- On a phone whose filesystem is open to apps (interop unlock with full filesystem access), the
  whole of public storage and the SD card are scanned, not only the Music folder.
## 1.1.0 (2026-12-17)

### Added
- **Audio info** page, from the now-playing menu: the signal path from the YouTube stream
  through the Windows decoder and mixer to the output device, drawn in with Metro motion, plus
  stream, output, connection and resampling details read from the phone. Values read directly
  are marked VERIFIED.
- **Metro motion** throughout the app, all on the compositor for a steady 60 fps:
  - lists and grids feather in, row by row;
  - opening now playing from home or the top bar plays a continuum: the tapped tile drops away
    and the art, title and toggles rise into place;
  - next and previous slide the art and title across;
  - home tiles flip like live tiles to show the song name;
  - tiles and buttons ease back out after a press;
  - bottom sheets slide back down when closed.
- **Scrub songs**: drag along the now-playing progress bar to jump to any point.

### Changed
- New app logo: a smiley wearing headphones on the pink tile, on every tile size and the splash
  screen (replaces the placeholder logos).

### Fixed
- Next, previous and scrubbing no longer throw an error when a song is still opening.
- Playback failures (no stream, a song the player rejects) are written to errors.log, so they can
  be diagnosed.

## 1.0.0 (2026-12-15)

First full release. The whole interface was reworked to match the MixRadio app more closely.

### Added
- **Top bar** on every page except home and now playing: home button, page title, and the
  song's play time in big type. Tap the time to open now playing. Home shows it too, only while
  a song plays.
- **Lyrics** on now playing, from YouTube Music. They scroll along with the song, and the
  "…" menu turns them on and off.
- **Audio settings** page: high or low quality streams, set separately for Wi-Fi and for
  mobile data.
- **Zune HD style screensaver**: scrolling song, artist and album text and slivers of album
  art on a black screen. It runs full screen, with the phone's buttons hidden.
- **Screensaver timeout** setting: 15 seconds to 5 minutes, chosen from the now-playing menu.
- **Album art on the lock screen**, as on the Zune.
- **Pin to start**: a Start tile that plays a song's mix.
- **Refresh mix**: a new mix from the song playing now.
- Home menu: account, help and sign out.
- Sign in by scanning a QR code with another device.
- Signing in is optional. The app ships without a Google client: to sign in, enter your own
  OAuth client on the sign-in page.

### Changed
- Now playing uses MixRadio's round player buttons, side toggles, thumbs up and down, and
  queue rows.
- Home: recent songs show album art only. The big tile shows the play time while a song plays.
- Bottom bars follow MixRadio: home has account and help buttons; now playing has a small
  menu-only bar.
- The artist page shows the artist's name in the top bar instead of a big title.
- "more from this artist" also works when a song has no artist link, by searching for the
  artist's name.

## 0.1.2 (2026-12-14)

### Added
- MixRadio page transitions and tile press effect.

## 0.1.1 (2026-12-14)

### Added
- Blur background option.
- Live tile showing the song playing.

## 0.1.0 (2026-12-14)

First version: YouTube Music on Windows 10 Mobile with a MixRadio-style interface.

- Sign in with a code at google.com/device.
- Stream songs, with background playback and lock-screen controls.
- Mixes, charts, search, artist and album pages, artist radio.
- My music: liked songs, artists, albums and playlists.
- Like / dislike, shuffle, repeat.

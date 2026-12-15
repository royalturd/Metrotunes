# Changelog

## 1.0.1 (2026-12-15)

### Added
- Scrub songs: drag along the now-playing progress bar to jump to any point.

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

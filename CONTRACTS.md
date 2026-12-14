# MetroTunes contracts

Phone-only YouTube Music client for Windows 10 Mobile (Lumia 950, ARM, build 15063+).
C# 7.3, UWP, .NET Native. Namespace `MetroTunes` (pages, App) and `MetroTunes.Core` /
`MetroTunes.Services`. ARM only.

Rules for all code:
- Target API: Windows SDK 10.0.16299 but must run on 15063. Do not use APIs newer than
  15063 (1703) without `ApiInformation` checks. No `Windows.UI.Xaml.Controls.NavigationView`
  (16299). Use `Pivot`, `ListView`, `GridView`, `AppBar`/`CommandBar`.
- JSON: `Windows.Data.Json` only (no Newtonsoft). Use the `J` helpers in `Core/Http.cs`
  (`At`, `Str`, `Arr`, `Obj`, `Runs`).
- HTTP: `Windows.Web.Http` via `Core.Http.Client` / `Http.SendAsync`.
- No secrets in source. The Google OAuth client id and secret are typed in by the user
  on the sign-in page and stored in `ApplicationData.Current.LocalSettings`; tokens go in
  `Windows.Security.Credentials.PasswordVault`.
- No reflection-heavy code (.NET Native).

## Files and owners

| File | Owner |
|---|---|
| `Core/Models.cs`, `Core/Http.cs`, csproj, manifest | lead (do not edit; ask) |
| `Core/Google.cs` | agent A |
| `Core/Music.cs`, `Core/MusicParser.cs`, `Core/Streams.cs`, `tests/` | agent B |
| `App.xaml(.cs)`, `Pages/*`, `Services/Player.cs` | agent C |

## Core.Google (static class, Core/Google.cs)

Google OAuth 2.0 device flow ("TVs and Limited Input devices" client), scope
`https://www.googleapis.com/auth/youtube`. Endpoints:
`https://oauth2.googleapis.com/device/code`, `https://oauth2.googleapis.com/token`,
`https://oauth2.googleapis.com/revoke`. Library through YouTube Data API v3
(`https://www.googleapis.com/youtube/v3/...`).

```csharp
public static string ClientId { get; set; }        // LocalSettings "g_client_id"
public static string ClientSecret { get; set; }    // LocalSettings "g_client_secret"
public static bool IsConfigured { get; }           // both non-empty
public static bool SignedIn { get; }               // refresh token present in vault
public static Task<DeviceCode> StartSignInAsync();
public static Task FinishSignInAsync(DeviceCode dc, CancellationToken ct); // polls; throws on expiry/deny
public static Task SignOutAsync();                 // revoke + clear vault
public static Task<string> AccessTokenAsync();     // refreshes when < 5 min left
public static Task<List<Track>> LikedSongsAsync(int max = 200);   // videos?myRating=like
public static Task<List<Item>> MyPlaylistsAsync();                // playlists?mine=true (Kind=Playlist)
public static Task<Collection> PlaylistAsync(string playlistId, int max = 200); // playlistItems
public static Task RateAsync(string videoId, string rating);      // "like" | "dislike" | "none"
```

## Core.Music (static class, Core/Music.cs + Core/MusicParser.cs)

Anonymous YouTube Music InnerTube, `https://music.youtube.com/youtubei/v1/<endpoint>?prettyPrint=false`,
client `WEB_REMIX`. Parsing lives in `MusicParser` (pure functions over `JsonObject`), so it can be
reviewed against saved replies.

```csharp
public static Task<List<Shelf>> HomeAsync();                         // browse FEmusic_home
public static Task<List<Item>> SearchAsync(string q, SearchFilter f);
public static Task<List<string>> SuggestAsync(string q);             // music/get_search_suggestions
public static Task<Collection> AlbumAsync(string browseId);
public static Task<Collection> PlaylistAsync(string playlistId);     // browse "VL"+id
public static Task<ArtistInfo> ArtistAsync(string browseId);
public static Task<List<Track>> RadioAsync(string videoId);          // next, playlistId "RDAMVM"+id
public static Task<List<Shelf>> ChartsAsync();                       // optional: browse FEmusic_charts
```

## Core.Streams (static class, Core/Streams.cs)

```csharp
/// Returns a direct HTTPS URL to an AAC/M4A audio stream (itag 140 preferred, else best
/// audio/mp4). Tries a list of InnerTube player clients that need no JavaScript
/// deciphering. Caches per videoId until the URL's "expire" param minus 5 min.
public static Task<Uri> ResolveAsync(string videoId);
```

## Services.Player (singleton, Services/Player.cs)

Wraps `Windows.Media.Playback.MediaPlayer` + `MediaPlaybackList`. Sources created lazily
with `Windows.Media.Core.MediaBinder` (15063) whose `Binding` event calls
`Streams.ResolveAsync` then `args.SetUri(uri)`. Each item gets
`MediaItemDisplayProperties` (Music: title, artist, album, thumbnail) so the lock screen /
volume overlay shows metadata. `CommandManager` enabled for hardware/SMTC buttons.

```csharp
public static Player Instance { get; }
public IReadOnlyList<Track> Queue { get; }
public int Index { get; }
public Track Current { get; }
public bool IsPlaying { get; }
public event EventHandler Changed;        // raised on UI thread? No: callers marshal.
public void Play(IList<Track> tracks, int start);
public void PlayRadio(Track seed);        // RadioAsync then Play
public void Toggle(); public void Next(); public void Previous();
public TimeSpan Position { get; } public TimeSpan Length { get; } public void Seek(TimeSpan t);
```

## Pages

- `MainPage`: Pivot "home" (HomeAsync shelves), "search" (box + suggestions + filter
  + results), "library" (liked songs, my playlists; sign-in prompt when signed out).
  Bottom mini player bar (art, title, play/pause, next) that opens NowPlayingPage.
- `SignInPage`: client id/secret entry (first time), then big user code + URL
  `google.com/device`, polls, navigates back on success; sign-out button when signed in.
- `CollectionPage`: album/playlist (param: `Item`); header, play all, shuffle, track list.
- `ArtistPage`: param `Item`; top songs, shelves, "start radio".
- `NowPlayingPage`: art, title/artist, seek slider, prev/play/next, like/dislike
  (Google.RateAsync, only when signed in), queue list.

Navigation parameters are passed as an `Item` (pages read `Kind` and `Id`).

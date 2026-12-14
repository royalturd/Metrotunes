"""Fetch live YouTube Music (WEB_REMIX) replies into tests/fixtures/*.json.

Stdlib only. Mirrors the requests made by Core/Music.cs so the parser paths in
Core/MusicParser.cs can be checked against real data with check_paths.py.

Only browse / search / next / get_search_suggestions are called. The player
endpoint is never called and no media is downloaded.

Usage:  py -3.12 -I tests/fixtures.py
"""
import json
import os
import sys
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "fixtures")
BASE = "https://music.youtube.com/youtubei/v1/"
UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/137.0.0.0 Safari/537.36")

# Same filter params as Music.cs (ytmusicapi get_search_params, no scope, spelling on).
SONGS = "EgWKAQIIAWoMEA4QChADEAQQCRAF"
ALBUMS = "EgWKAQIYAWoMEA4QChADEAQQCRAF"
PLAYLISTS = "Eg-KAQwIABAAGAAgACgBMABqChAEEAMQCRAFEAo%3D"

visitor = None


def post(endpoint, body, query=""):
    global visitor
    client = {"clientName": "WEB_REMIX", "clientVersion": "1.20260707.12.00", "hl": "en", "gl": "US"}
    if visitor:
        client["visitorData"] = visitor
    payload = {"context": {"client": client}}
    payload.update(body)
    headers = {
        "Content-Type": "application/json",
        "Accept": "application/json",
        "Origin": "https://music.youtube.com",
        "Referer": "https://music.youtube.com/",
        "User-Agent": UA,
    }
    if visitor:
        headers["X-Goog-Visitor-Id"] = visitor
    url = BASE + endpoint + "?prettyPrint=false" + query
    req = urllib.request.Request(url, json.dumps(payload).encode(), headers, method="POST")
    with urllib.request.urlopen(req, timeout=30) as r:
        data = json.loads(r.read().decode("utf-8"))
    v = data.get("responseContext", {}).get("visitorData")
    if v and not visitor:
        visitor = v
    return data


def save(name, data):
    with open(os.path.join(OUT, name + ".json"), "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=1)
    print("saved", name)


def walk(o):
    if isinstance(o, dict):
        yield o
        for v in o.values():
            yield from walk(v)
    elif isinstance(o, list):
        for v in o:
            yield from walk(v)


def first_browse(data, page_type):
    for o in walk(data):
        be = o.get("browseEndpoint") if isinstance(o, dict) else None
        if isinstance(be, dict):
            pt = (be.get("browseEndpointContextSupportedConfigs", {})
                    .get("browseEndpointContextMusicConfig", {}).get("pageType"))
            if pt == page_type and be.get("browseId"):
                return be["browseId"]
    return None


def first_video(data):
    for o in walk(data):
        pid = o.get("playlistItemData")
        if isinstance(pid, dict) and pid.get("videoId"):
            return pid["videoId"]
    return None


def main():
    os.makedirs(OUT, exist_ok=True)
    home = post("browse", {"browseId": "FEmusic_home"})
    save("home", home)
    tok = None
    try:
        tok = home["contents"]["singleColumnBrowseResultsRenderer"]["tabs"][0]["tabRenderer"][
            "content"]["sectionListRenderer"]["continuations"][0]["nextContinuationData"]["continuation"]
    except (KeyError, IndexError, TypeError):
        pass
    if tok:
        save("home_cont", post("browse", {}, "&ctoken=%s&continuation=%s&type=next" % (tok, tok)))

    s_all = post("search", {"query": "daft punk"})
    save("search_all", s_all)
    s_songs = post("search", {"query": "daft punk", "params": SONGS})
    save("search_songs", s_songs)
    s_albums = post("search", {"query": "daft punk", "params": ALBUMS})
    save("search_albums", s_albums)
    s_pl = post("search", {"query": "daft punk", "params": PLAYLISTS})
    save("search_playlists", s_pl)

    album_id = first_browse(s_albums, "MUSIC_PAGE_TYPE_ALBUM") or first_browse(s_all, "MUSIC_PAGE_TYPE_ALBUM")
    artist_id = first_browse(s_all, "MUSIC_PAGE_TYPE_ARTIST")
    pl_id = first_browse(s_pl, "MUSIC_PAGE_TYPE_PLAYLIST")
    vid = first_video(s_songs)
    print("album", album_id, "artist", artist_id, "playlist", pl_id, "video", vid)

    if album_id:
        save("album", post("browse", {"browseId": album_id}))
    if artist_id:
        save("artist", post("browse", {"browseId": artist_id}))
    if pl_id:
        if not pl_id.startswith("VL"):
            pl_id = "VL" + pl_id
        save("playlist", post("browse", {"browseId": pl_id}))
    # A long playlist (> 100 tracks) to exercise track continuations.
    tried = 0
    for o in walk(s_all):
        be = o.get("browseEndpoint")
        if tried >= 5 or not isinstance(be, dict) or not str(be.get("browseId", "")).startswith("VLRDCLAK"):
            continue
        tried += 1
        pl = post("browse", {"browseId": be["browseId"]})
        tok = None
        for x in walk(pl):
            t = x.get("continuationCommand")
            if isinstance(t, dict) and t.get("token"):
                tok = t["token"]
                break
        if tok:
            save("playlist_big", pl)
            save("playlist_big_cont", post("browse", {"continuation": tok}))
            break
    if vid:
        save("next", post("next", {"videoId": vid, "playlistId": "RDAMVM" + vid,
                                   "isAudioOnly": True, "enablePersistentPlaylistPanel": True,
                                   "tunerSettingValue": "AUTOMIX_SETTING_NORMAL"}))
    save("suggest", post("music/get_search_suggestions", {"input": "daft pu"}))
    save("charts", post("browse", {"browseId": "FEmusic_charts", "formData": {"selectedValues": ["US"]}}))
    save("ids", {"album": album_id, "artist": artist_id, "playlist": pl_id, "video": vid})
    return 0


if __name__ == "__main__":
    sys.exit(main())

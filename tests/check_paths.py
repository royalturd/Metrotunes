"""Walk tests/fixtures/*.json with the same paths and rules as Core/MusicParser.cs.

This is a line-by-line Python mirror of MusicParser (stdlib only), so the C# paths can be
checked against real WEB_REMIX replies without building the app. Keep the two in sync.

Usage:  py -3.12 -I tests/check_paths.py      (exit code 1 if any fixture parses empty)
"""
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
FIX = os.path.join(HERE, "fixtures")
THUMB_SUFFIX = "=w544-h544-l90-rj"
TYPE_WORDS = {"Song", "Video", "Album", "Single", "EP", "Playlist", "Artist", "Episode", "Podcast", "Profile", "Station"}


# ---------------------------------------------------------------- J helpers (Core/Http.cs)

def at(v, *path):
    for p in path:
        if v is None:
            return None
        if isinstance(p, str):
            if not isinstance(v, dict) or p not in v:
                return None
            v = v[p]
        else:
            if not isinstance(v, list):
                return None
            i = p + len(v) if p < 0 else p
            if i < 0 or i >= len(v):
                return None
            v = v[i]
    return v


def s(v, *path):
    x = at(v, *path)
    if isinstance(x, str):
        return x
    if isinstance(x, (int, float)) and not isinstance(x, bool):
        return str(x)
    return None


def arr(v, *path):
    x = at(v, *path)
    return x if isinstance(x, list) else []


def obj(v, *path):
    x = at(v, *path)
    return x if isinstance(x, dict) else None


def runs(v, *path):
    rs = arr(v, *path, "runs")
    if not rs:
        return s(v, *path, "simpleText") or s(v, *path)
    return "".join(s(r, "text") or "" for r in rs)


def objects(a):
    return [x for x in a if isinstance(x, dict)]


# ---------------------------------------------------------------- MusicParser mirror

def is_video_id(i):
    return isinstance(i, str) and len(i) == 11 and all(c.isascii() and (c.isalnum() or c in "_-") for c in i)


def parse_duration(t):
    if not t:
        return 0
    parts = t.strip().split(":")
    if len(parts) < 2 or len(parts) > 3:
        return 0
    total = 0
    for p in parts:
        if len(p) == 0 or len(p) > 3 or not all("0" <= c <= "9" for c in p):
            return 0
        total = total * 60 + int(p)
    return total


def normalize_thumb(url):
    if not url:
        return None
    if url.startswith("//"):
        url = "https:" + url
    if "googleusercontent.com" not in url.lower() and "ggpht.com" not in url.lower():
        return url
    if "?" in url:
        return url
    slash, eq = url.rfind("/"), url.rfind("=")
    if eq < slash:
        return url + THUMB_SUFFIX
    if eq + 2 < len(url) and url[eq + 1] in "wsh" and url[eq + 2].isdigit():
        return url[:eq] + THUMB_SUFFIX
    return url


def best_thumb(thumbs):
    best, area = None, -1
    for v in thumbs or []:
        u = s(v, "url")
        if not u:
            continue
        a = (at(v, "width") or 0) * (at(v, "height") or 0)
        if a >= area:
            area, best = a, u
    return normalize_thumb(best)


def page_type(be):
    return s(be, "browseEndpointContextSupportedConfigs", "browseEndpointContextMusicConfig", "pageType")


def kind_from_browse(be):
    i = s(be, "browseId")
    if not i:
        return None
    pt = page_type(be)
    if pt in ("MUSIC_PAGE_TYPE_ALBUM", "MUSIC_PAGE_TYPE_AUDIOBOOK"):
        return "Album", i
    if pt in ("MUSIC_PAGE_TYPE_ARTIST", "MUSIC_PAGE_TYPE_LIBRARY_ARTIST", "MUSIC_PAGE_TYPE_USER_CHANNEL"):
        return "Artist", i
    if pt == "MUSIC_PAGE_TYPE_PLAYLIST":
        return "Playlist", i[2:] if i.startswith("VL") else i
    if pt is not None:
        return None
    if i.startswith("MPRE"):
        return "Album", i
    if i.startswith("UC"):
        return "Artist", i
    if i.startswith("VL"):
        return "Playlist", i[2:]
    return None


def is_sep(t):
    return t in ("", "•", "&", ",", "·", "|")


def read_meta(rs, t, artists, allow_plain):
    for i, r in enumerate(rs or []):
        text = s(r, "text")
        if text is None:
            continue
        x = text.strip()
        be = at(r, "navigationEndpoint", "browseEndpoint")
        if be is not None:
            bid = s(be, "browseId")
            pt = page_type(be) or ""
            if pt == "MUSIC_PAGE_TYPE_ALBUM" or (bid or "").startswith("MPRE"):
                if t.get("Album") is None:
                    t["Album"], t["AlbumId"] = x, bid
            elif (bid or "").startswith("UC"):  # artist or user channel
                if x:
                    artists.append(x)
                if t.get("ArtistId") is None:
                    t["ArtistId"] = bid
            continue
        if is_sep(x):
            continue
        d = parse_duration(x)
        if d > 0:
            t.setdefault("Duration", d)
            continue
        if len(x) == 4 and x.isdigit():
            continue
        if x[0].isdigit() and x.find(" ") > 0:
            continue
        if i == 0 and len(rs) > 1 and x in TYPE_WORDS:
            continue
        if allow_plain:
            artists.append(x)


def first_non_empty(*xs):
    for x in xs:
        if x:
            return x
    return None


def join(xs):
    return ", ".join(xs) if xs else None


def flex_text(flex, i):
    return obj(flex, i, "musicResponsiveListItemFlexColumnRenderer", "text")


def parse_track(r):
    if r is None:
        return None
    flex = arr(r, "flexColumns")
    first = flex_text(flex, 0)
    vid = (s(r, "playlistItemData", "videoId")
           or s(first, "runs", 0, "navigationEndpoint", "watchEndpoint", "videoId")
           or s(r, "overlay", "musicItemThumbnailOverlayRenderer", "content", "musicPlayButtonRenderer",
                "playNavigationEndpoint", "watchEndpoint", "videoId"))
    if not is_video_id(vid):
        return None
    title = runs(first)
    if not title:
        return None
    t = {"VideoId": vid, "Title": title}
    artists = []
    for i in range(1, len(flex)):
        read_meta(arr(flex_text(flex, i), "runs"), t, artists, i == 1)
    t["Artist"] = join(artists)
    d = parse_duration(runs(r, "fixedColumns", 0, "musicResponsiveListItemFixedColumnRenderer", "text"))
    if d > 0:
        t["Duration"] = d
    t["ThumbUrl"] = best_thumb(arr(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
    return t


def song_item(t, sub):
    st = sub
    if t.get("Artist"):
        st = t["Artist"] + (" • " + t["Album"] if t.get("Album") else "")
    return {"Kind": "Song", "Id": t["VideoId"], "Title": t["Title"], "Subtitle": st, "ThumbUrl": t.get("ThumbUrl"), "Track": t}


def parse_list_item(r):
    if r is None:
        return None
    flex = arr(r, "flexColumns")
    title = runs(flex_text(flex, 0))
    if not title:
        return None
    sub = runs(flex_text(flex, 1))
    be = at(r, "navigationEndpoint", "browseEndpoint")
    if be is not None:
        k = kind_from_browse(be)
        if not k:
            return None
        return {"Kind": k[0], "Id": k[1], "Title": title, "Subtitle": sub,
                "ThumbUrl": best_thumb(arr(r, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"))}
    if at(flex_text(flex, 0), "runs", 0, "navigationEndpoint", "browseEndpoint") is not None:
        return None
    t = parse_track(r)
    return song_item(t, sub) if t else None


def parse_two_row(r):
    if r is None:
        return None
    title = runs(r, "title")
    if not title:
        return None
    sub = runs(r, "subtitle")
    thumb = best_thumb(arr(r, "thumbnailRenderer", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
    ne = at(r, "navigationEndpoint")
    be = at(ne, "browseEndpoint")
    if be is not None:
        k = kind_from_browse(be)
        return {"Kind": k[0], "Id": k[1], "Title": title, "Subtitle": sub, "ThumbUrl": thumb} if k else None
    vid = s(ne, "watchEndpoint", "videoId")
    if is_video_id(vid):
        t = {"VideoId": vid, "Title": title, "ThumbUrl": thumb}
        a = []
        read_meta(arr(r, "subtitle", "runs"), t, a, True)
        t["Artist"] = join(a)
        return song_item(t, sub)
    pl = s(ne, "watchPlaylistEndpoint", "playlistId")
    if pl:
        return {"Kind": "Playlist", "Id": pl, "Title": title, "Subtitle": sub, "ThumbUrl": thumb}
    return None


def parse_card(c):
    if c is None:
        return None
    title = runs(c, "title")
    if not title:
        return None
    sub = runs(c, "subtitle")
    thumb = best_thumb(arr(c, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
    tap = at(c, "onTap") or at(c, "title", "runs", 0, "navigationEndpoint")
    be = at(tap, "browseEndpoint") or at(c, "title", "runs", 0, "navigationEndpoint", "browseEndpoint")
    if be is not None:
        k = kind_from_browse(be)
        return {"Kind": k[0], "Id": k[1], "Title": title, "Subtitle": sub, "ThumbUrl": thumb} if k else None
    vid = s(tap, "watchEndpoint", "videoId")
    if not is_video_id(vid):
        return None
    t = {"VideoId": vid, "Title": title, "ThumbUrl": thumb}
    a = []
    read_meta(arr(c, "subtitle", "runs"), t, a, True)
    t["Artist"] = join(a)
    return song_item(t, sub)


def parse_carousel(c):
    shelf = {"Title": first_non_empty(runs(c, "header", "musicCarouselShelfBasicHeaderRenderer", "title"),
                                      runs(c, "header", "musicImmersiveCarouselShelfBasicHeaderRenderer", "title"),
                                      runs(c, "header", "musicCarouselShelfBasicHeaderRenderer", "strapline")), "Items": []}
    for o in objects(arr(c, "contents")):
        it = parse_two_row(obj(o, "musicTwoRowItemRenderer")) or parse_list_item(obj(o, "musicResponsiveListItemRenderer"))
        if it:
            shelf["Items"].append(it)
    return shelf


def parse_sections(sections):
    out = []
    for sct in objects(sections):
        shelf = None
        car = obj(sct, "musicCarouselShelfRenderer") or obj(sct, "musicImmersiveCarouselShelfRenderer")
        if car is not None:
            shelf = parse_carousel(car)
        elif obj(sct, "musicShelfRenderer") is not None:
            ms = obj(sct, "musicShelfRenderer")
            shelf = {"Title": runs(ms, "title"), "Items": [it for it in (parse_list_item(obj(o, "musicResponsiveListItemRenderer")) for o in objects(arr(ms, "contents"))) if it]}
        elif obj(sct, "gridRenderer") is not None:
            g = obj(sct, "gridRenderer")
            shelf = {"Title": runs(g, "header", "gridHeaderRenderer", "title"), "Items": []}
            for o in objects(arr(g, "items")):
                it = parse_two_row(obj(o, "musicTwoRowItemRenderer")) or parse_list_item(obj(o, "musicResponsiveListItemRenderer"))
                if it:
                    shelf["Items"].append(it)
        if shelf and shelf["Items"]:
            shelf["Title"] = shelf["Title"] or ""
            out.append(shelf)
    return out


def parse_home(reply):
    sl = at(reply, "contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer")
    return parse_sections(arr(sl, "contents")), s(sl, "continuations", 0, "nextContinuationData", "continuation")


def parse_home_cont(reply):
    sl = at(reply, "continuationContents", "sectionListContinuation")
    return parse_sections(arr(sl, "contents")), s(sl, "continuations", 0, "nextContinuationData", "continuation")


def parse_search(reply):
    items, seen = [], set()

    def add(it):
        if it and it.get("Id") and (it["Kind"], it["Id"]) not in seen:
            seen.add((it["Kind"], it["Id"]))
            items.append(it)

    sections = arr(reply, "contents", "tabbedSearchResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents")
    if not sections:
        sections = arr(reply, "contents", "sectionListRenderer", "contents")
    for sct in objects(sections):
        card = obj(sct, "musicCardShelfRenderer")
        if card is not None:
            top = parse_card(card)
            add(top)
            for o in objects(arr(card, "contents")):
                it = parse_list_item(obj(o, "musicResponsiveListItemRenderer"))
                if it and it.get("Track") and not it["Track"].get("Artist") and top and top["Kind"] == "Artist":
                    it["Track"]["Artist"], it["Track"]["ArtistId"] = top["Title"], top["Id"]
                    it["Subtitle"] = song_item(it["Track"], it["Subtitle"])["Subtitle"]
                add(it)
            continue
        shelf = obj(sct, "musicShelfRenderer")
        if shelf is not None:
            for o in objects(arr(shelf, "contents")):
                add(parse_list_item(obj(o, "musicResponsiveListItemRenderer")))
            continue
        sect = obj(sct, "itemSectionRenderer")
        if sect is not None:
            for o in objects(arr(sect, "contents")):
                add(parse_list_item(obj(o, "musicResponsiveListItemRenderer")))
    return items


def parse_suggestions(reply):
    out = []
    for sec in objects(arr(reply, "contents")):
        for c in objects(arr(sec, "searchSuggestionsSectionRenderer", "contents")):
            sr = obj(c, "searchSuggestionRenderer") or obj(c, "historySuggestionRenderer")
            if sr is None:
                continue
            q = s(sr, "navigationEndpoint", "searchEndpoint", "query") or runs(sr, "suggestion")
            if q and q not in out:
                out.append(q)
    return out


def cont_token(item):
    c = obj(item, "continuationItemRenderer")
    if c is None:
        return None
    tok = s(c, "continuationEndpoint", "continuationCommand", "token")
    if tok:
        return tok
    for cmd in objects(arr(c, "continuationEndpoint", "commandExecutorCommand", "commands")):
        tok = s(cmd, "continuationCommand", "token")
        if tok:
            return tok
    return None


def add_tracks(contents, tracks):
    tok = None
    for o in objects(contents):
        t = parse_track(obj(o, "musicResponsiveListItemRenderer"))
        if t:
            tracks.append(t)
            continue
        tok = cont_token(o) or tok
    return tok


def fill_from_header(tracks, artist, artist_id, album, album_id, thumb):
    for t in tracks:
        if not t.get("Artist") and artist:
            t["Artist"] = artist
            t["ArtistId"] = t.get("ArtistId") or artist_id
        if t.get("Album") is None and album:
            t["Album"], t["AlbumId"] = album, album_id
        if t.get("ThumbUrl") is None:
            t["ThumbUrl"] = thumb


def parse_collection(reply, cid):
    col = {"Id": cid, "Title": None, "Subtitle": None, "ThumbUrl": None, "Tracks": []}
    two = at(reply, "contents", "twoColumnBrowseResultsRenderer")
    tab0 = (arr(two, "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents") if two is not None else
            arr(reply, "contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents"))
    header = (obj(tab0, 0, "musicResponsiveHeaderRenderer") or obj(reply, "header", "musicResponsiveHeaderRenderer")
              or obj(reply, "header", "musicDetailHeaderRenderer")
              or obj(reply, "header", "musicEditablePlaylistDetailHeaderRenderer", "header", "musicResponsiveHeaderRenderer")
              or obj(reply, "header", "musicEditablePlaylistDetailHeaderRenderer", "header", "musicDetailHeaderRenderer"))
    ht, ha = {}, []
    if header is not None:
        col["Title"] = runs(header, "title")
        col["ThumbUrl"] = (best_thumb(arr(header, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
                           or best_thumb(arr(header, "thumbnail", "croppedSquareThumbnailRenderer", "thumbnail", "thumbnails")))
        read_meta(arr(header, "straplineTextOne", "runs"), ht, ha, True)
        owner = first_non_empty(join(ha), s(header, "facepile", "avatarStackViewModel", "text", "content"))
        if not ha:
            read_meta(arr(header, "subtitle", "runs"), ht, ha, False)
        sub_runs = arr(header, "subtitle", "runs")
        sub = runs(header, "subtitle")
        if owner and sub and sub_runs and owner not in sub:
            first = s(sub_runs, 0, "text") or ""
            sub = first + " • " + owner + sub[len(first):]
        col["Subtitle"] = first_non_empty(sub, owner)
    shelf = None
    for sct in objects(arr(two, "secondaryContents", "sectionListRenderer", "contents")):
        shelf = obj(sct, "musicShelfRenderer") or obj(sct, "musicPlaylistShelfRenderer")
        if shelf:
            break
    if shelf is None:
        for sct in objects(tab0):
            shelf = obj(sct, "musicShelfRenderer") or obj(sct, "musicPlaylistShelfRenderer")
            if shelf:
                break
    tok = add_tracks(arr(shelf, "contents"), col["Tracks"]) if shelf else None
    is_album = cid.startswith("MPRE") or cid.startswith("OLAK")
    fill_from_header(col["Tracks"], join(ha), ht.get("ArtistId"), col["Title"] if is_album else None,
                     cid if is_album else None, col["ThumbUrl"])
    return col, tok


def parse_track_cont(reply):
    tracks, tok = [], None
    for a in objects(arr(reply, "onResponseReceivedActions")):
        tok = add_tracks(arr(a, "appendContinuationItemsAction", "continuationItems"), tracks) or tok
    tok = add_tracks(arr(reply, "continuationContents", "musicPlaylistShelfContinuation", "contents"), tracks) or tok
    tok = add_tracks(arr(reply, "continuationContents", "musicShelfContinuation", "contents"), tracks) or tok
    return tracks, tok


def parse_artist(reply, aid):
    info = {"Id": aid, "Name": None, "ThumbUrl": None, "TopSongs": [], "Shelves": []}
    h = (obj(reply, "header", "musicImmersiveHeaderRenderer") or obj(reply, "header", "musicVisualHeaderRenderer")
         or obj(reply, "header", "musicResponsiveHeaderRenderer") or obj(reply, "header", "musicHeaderRenderer"))
    if h:
        info["Name"] = runs(h, "title")
        info["ThumbUrl"] = (best_thumb(arr(h, "thumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails"))
                            or best_thumb(arr(h, "foregroundThumbnail", "musicThumbnailRenderer", "thumbnail", "thumbnails")))
    got_top, rest = False, []
    for sct in objects(arr(reply, "contents", "singleColumnBrowseResultsRenderer", "tabs", 0, "tabRenderer", "content", "sectionListRenderer", "contents")):
        ms = obj(sct, "musicShelfRenderer")
        if ms is not None and not got_top:
            got_top = True
            add_tracks(arr(ms, "contents"), info["TopSongs"])
            continue
        rest.append(sct)
    fill_from_header(info["TopSongs"], info["Name"], aid, None, None, info["ThumbUrl"])
    info["Shelves"] = parse_sections(rest)
    return info


def parse_panel_video(r):
    if r is None:
        return None
    vid = s(r, "videoId") or s(r, "navigationEndpoint", "watchEndpoint", "videoId")
    if not is_video_id(vid):
        return None
    t = {"VideoId": vid, "Title": runs(r, "title")}
    if not t["Title"]:
        return None
    a = []
    read_meta(arr(r, "longBylineText", "runs"), t, a, True)
    t["Artist"] = first_non_empty(join(a), runs(r, "shortBylineText"))
    d = parse_duration(runs(r, "lengthText"))
    if d > 0:
        t["Duration"] = d
    t["ThumbUrl"] = best_thumb(arr(r, "thumbnail", "thumbnails"))
    return t


def parse_watch(reply):
    items = arr(reply, "contents", "singleColumnMusicWatchNextResultsRenderer", "tabbedRenderer",
                "watchNextTabbedResultsRenderer", "tabs", 0, "tabRenderer", "content", "musicQueueRenderer",
                "content", "playlistPanelRenderer", "contents")
    if not items:
        items = arr(reply, "continuationContents", "playlistPanelContinuation", "contents")
    out, seen = [], set()
    for o in objects(items):
        r = obj(o, "playlistPanelVideoRenderer") or obj(o, "playlistPanelVideoWrapperRenderer", "primaryRenderer", "playlistPanelVideoRenderer")
        t = parse_panel_video(r)
        if t and t["VideoId"] not in seen:
            seen.add(t["VideoId"])
            out.append(t)
    return out


# ---------------------------------------------------------------- report

def fmt_track(t):
    return "%s | %s | %s | %s | %ss | %s" % (t["VideoId"], t.get("Title"), t.get("Artist"), t.get("Album"),
                                             t.get("Duration", 0), (t.get("ThumbUrl") or "-")[-30:])


def fmt_item(i):
    return "%-8s %s | %s | %s | %s" % (i["Kind"], i["Id"], i["Title"], i.get("Subtitle"), (i.get("ThumbUrl") or "-")[-30:])


def load(name):
    p = os.path.join(FIX, name + ".json")
    if not os.path.exists(p):
        return None
    with open(p, encoding="utf-8") as f:
        return json.load(f)


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    failures = []
    ids = load("ids") or {}

    def check(name, ok):
        print("  =>", "OK" if ok else "EMPTY")
        if not ok:
            failures.append(name)

    def tracks_ok(ts):
        return bool(ts) and all(t.get("Artist") and t.get("Title") and t.get("ThumbUrl") for t in ts)

    for name in ("home", "home_cont"):
        d = load(name)
        if d is None:
            continue
        shelves, tok = parse_home(d) if name == "home" else parse_home_cont(d)
        print("[%s] shelves=%d next_token=%s" % (name, len(shelves), bool(tok)))
        for sh in shelves:
            print("   shelf %r items=%d  e.g. %s" % (sh["Title"], len(sh["Items"]), fmt_item(sh["Items"][0])))
        check(name, bool(shelves) and all(sh["Items"] for sh in shelves))

    for name in ("search_all", "search_songs", "search_albums", "search_playlists"):
        d = load(name)
        if d is None:
            continue
        items = parse_search(d)
        kinds = {}
        for i in items:
            kinds[i["Kind"]] = kinds.get(i["Kind"], 0) + 1
        print("[%s] items=%d kinds=%s" % (name, len(items), kinds))
        for i in items[:6]:
            print("   ", fmt_item(i))
        songs = [i["Track"] for i in items if i["Kind"] == "Song"]
        if songs:
            print("    songs without artist:", sum(1 for t in songs if not t.get("Artist")),
                  " without duration:", sum(1 for t in songs if not t.get("Duration")))
        want = {"search_songs": "Song", "search_albums": "Album", "search_playlists": "Playlist"}.get(name)
        check(name, bool(items) and (want is None or kinds.get(want, 0) > 0))

    d = load("suggest")
    if d is not None:
        sug = parse_suggestions(d)
        print("[suggest] %d: %s" % (len(sug), sug))
        check("suggest", bool(sug))

    for name in ("album", "playlist", "playlist_big"):
        d = load(name)
        if d is None:
            continue
        if name == "album":
            cid = ids.get("album") or "MPRE_fixture"
        else:
            url = s(d, "microformat", "microformatDataRenderer", "urlCanonical") or ""
            cid = url.split("list=")[-1] if "list=" in url else "PL_fixture"
        col, tok = parse_collection(d, cid)
        print("[%s] id=%s title=%r subtitle=%r thumb=%s tracks=%d continuation=%s"
              % (name, cid, col["Title"], col["Subtitle"], (col["ThumbUrl"] or "-")[-30:], len(col["Tracks"]), bool(tok)))
        for t in col["Tracks"][:3]:
            print("   ", fmt_track(t))
        print("    without artist/thumb/duration: %d/%d/%d" % (
            sum(1 for t in col["Tracks"] if not t.get("Artist")), sum(1 for t in col["Tracks"] if not t.get("ThumbUrl")),
            sum(1 for t in col["Tracks"] if not t.get("Duration"))))
        check(name, bool(col["Title"]) and tracks_ok(col["Tracks"]))

    d = load("playlist_big_cont")
    if d is not None:
        ts, tok = parse_track_cont(d)
        print("[playlist_big_cont] tracks=%d next=%s" % (len(ts), bool(tok)))
        for t in ts[:2]:
            print("   ", fmt_track(t))
        check("playlist_big_cont", bool(ts))

    d = load("artist")
    if d is not None:
        a = parse_artist(d, ids.get("artist") or "UC_fixture")
        print("[artist] name=%r thumb=%s top=%d shelves=%d" % (a["Name"], (a["ThumbUrl"] or "-")[-30:], len(a["TopSongs"]), len(a["Shelves"])))
        for t in a["TopSongs"][:3]:
            print("   ", fmt_track(t))
        for sh in a["Shelves"]:
            print("   shelf %r items=%d e.g. %s" % (sh["Title"], len(sh["Items"]), fmt_item(sh["Items"][0])))
        check("artist", bool(a["Name"]) and tracks_ok(a["TopSongs"]) and bool(a["Shelves"]))

    d = load("next")
    if d is not None:
        ts = parse_watch(d)
        print("[next] radio tracks=%d" % len(ts))
        for t in ts[:4]:
            print("   ", fmt_track(t))
        print("    without artist/duration/thumb: %d/%d/%d" % (
            sum(1 for t in ts if not t.get("Artist")), sum(1 for t in ts if not t.get("Duration")),
            sum(1 for t in ts if not t.get("ThumbUrl"))))
        check("next", tracks_ok(ts))

    d = load("charts")
    if d is not None:
        shelves, _ = parse_home(d)
        print("[charts] shelves=%d" % len(shelves))
        for sh in shelves:
            print("   shelf %r items=%d e.g. %s" % (sh["Title"], len(sh["Items"]), fmt_item(sh["Items"][0])))
        check("charts", bool(shelves))

    print()
    print("FAILED:" if failures else "ALL OK", ", ".join(failures))
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())

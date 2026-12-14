"""Offline checks for the pure parts of Core/Streams.cs (PickAudio, ParseExpire).

Python mirror of the C# logic, run against a hand-written adaptiveFormats sample.
No network. Usage:  py -3.12 -I tests/check_streams.py
"""
import datetime
import sys

EXPIRE = 1800000000
SAMPLE = {
    "playabilityStatus": {"status": "OK"},
    "streamingData": {"adaptiveFormats": [
        {"itag": 251, "mimeType": "audio/webm; codecs=\"opus\"", "bitrate": 160000,
         "url": "https://rr1.googlevideo.com/videoplayback?itag=251&expire=%d" % EXPIRE},
        {"itag": 141, "mimeType": "audio/mp4; codecs=\"mp4a.40.2\"", "bitrate": 260000,
         "signatureCipher": "s=AAA&sp=sig&url=https%3A%2F%2Frr1.googlevideo.com%2Fvideoplayback%3Fitag%3D141"},
        {"itag": 139, "mimeType": "audio/mp4; codecs=\"mp4a.40.5\"", "bitrate": 50000,
         "url": "https://rr1.googlevideo.com/videoplayback?itag=139&expire=%d" % EXPIRE},
        {"itag": 140, "mimeType": "audio/mp4; codecs=\"mp4a.40.2\"", "bitrate": 130000,
         "url": "https://rr1.googlevideo.com/videoplayback?ip=1.2.3.4&expire=%d&itag=140&mime=audio%%2Fmp4" % EXPIRE},
        {"itag": 137, "mimeType": "video/mp4; codecs=\"avc1.640028\"", "bitrate": 4000000,
         "url": "https://rr1.googlevideo.com/videoplayback?itag=137&expire=%d" % EXPIRE},
    ]},
}


def str_of(v, k):
    x = v.get(k) if isinstance(v, dict) else None
    if isinstance(x, str):
        return x
    if isinstance(x, (int, float)) and not isinstance(x, bool):
        return str(int(x)) if float(x).is_integer() else str(x)
    return None


def pick_audio(formats):
    """Mirror of Streams.PickAudio: itag 140, else highest-bitrate audio/mp4; plain url only."""
    best, best_rate = None, -1
    for f in formats:
        url = str_of(f, "url")
        if not url:
            continue                      # signatureCipher / cipher
        if str_of(f, "itag") == "140":
            return url
        mime = str_of(f, "mimeType")
        if mime is None or not mime.lower().startswith("audio/mp4"):
            continue
        rate = f.get("bitrate") if isinstance(f.get("bitrate"), (int, float)) else 0
        if rate > best_rate:
            best_rate, best = rate, url
    return best


def parse_expire(url):
    """Mirror of Streams.ParseExpire: UTC datetime from expire=<unix seconds>, else None."""
    q = url.find("?")
    if q < 0:
        return None
    for part in url[q + 1:].split("&"):
        if not part.startswith("expire="):
            continue
        v = part[7:]
        if v.isdigit() and int(v) > 0:
            return datetime.datetime.fromtimestamp(int(v), datetime.timezone.utc)
        return None
    return None


def main():
    fails = []

    def check(name, cond):
        print(("OK   " if cond else "FAIL ") + name)
        if not cond:
            fails.append(name)

    fm = SAMPLE["streamingData"]["adaptiveFormats"]
    u = pick_audio(fm)
    check("itag 140 preferred", u is not None and "itag=140" in u)

    no140 = [f for f in fm if f.get("itag") != 140]
    u2 = pick_audio(no140)
    check("fallback: best plain audio/mp4 (139, not ciphered 141, not webm)", u2 is not None and "itag=139" in u2)

    check("cipher-only + webm + video -> None",
          pick_audio([f for f in fm if f.get("itag") in (141, 251, 137)]) is None)
    check("empty list -> None", pick_audio([]) is None)

    e = parse_expire(u)
    check("expire parsed", e is not None and int(e.timestamp()) == EXPIRE)
    check("cache until expire - 5 min",
          e is not None and int((e - datetime.timedelta(minutes=5)).timestamp()) == EXPIRE - 300)
    check("no expire -> None", parse_expire("https://x/videoplayback?itag=140") is None)
    check("no query -> None", parse_expire("https://x/videoplayback") is None)
    check("bad expire -> None", parse_expire("https://x/v?expire=abc") is None)
    check("xexpire= not matched", parse_expire("https://x/v?xexpire=5") is None)

    print()
    print("FAILED: " + ", ".join(fails) if fails else "ALL OK")
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())

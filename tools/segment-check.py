#!/usr/bin/env python3
"""
Checks learned skip segments (design §16 idea 4) on a running server, as JellyMold sends them, and the refusal of those
that cannot be right (0.13.0): a learned intro over three minutes, and a learned intro or credits on a file chaptered by
the clock (tools/make-test-media.sh makes "Clock Show", a chapter every two minutes, for that).

    JELLYFIN_TOKEN=… tools/segment-check.py --server http://localhost:8097 [--write]
    JELLYFIN_USER=… JELLYFIN_PASSWORD=… tools/segment-check.py                 signs in, and out again, itself

Without --write it sends only segments that must be refused, so nothing is kept and Jellyfin's segments are untouched:
safe on a server with a real library. With --write (the Docker test server, whose library is test media) it also keeps
a good one, sees Jellyfin take it, and deletes it again. Needs an admin's token. Tokens come from the environment, never
arguments, and are never printed. Never touches The X-Files. Standard library only.
"""
import argparse
import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

parser = argparse.ArgumentParser()
parser.add_argument("--server", default=os.environ.get("JELLYFIN_URL", "http://localhost:8096"))
parser.add_argument("--write", action="store_true", help="also keep a good segment, and delete it again")
args = parser.parse_args()
SERVER = args.server.rstrip("/")
CLIENT = 'MediaBrowser Client="JellyMold Companion Check", Device="Claude", DeviceId="jmc-segment-check", Version="0.0.1"'
TICKS = 10_000_000

failures = []


def call(method, path, body=None, query=None, token=None):
    url = SERVER + path + ("?" + urllib.parse.urlencode(query) if query else "")
    header = CLIENT + (f', Token="{token}"' if token else "")
    data = json.dumps(body).encode() if body is not None else None
    request = urllib.request.Request(url, data=data, method=method,
                                     headers={"Authorization": header, "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            text = response.read()
            return response.status, json.loads(text) if text else None
    except urllib.error.HTTPError as e:
        text = e.read()
        try:
            return e.code, json.loads(text) if text else None
        except ValueError:
            return e.code, None


def check(what, ok, detail=""):
    print(("  ok   " if ok else "  FAIL ") + what + (f" — {detail}" if detail and not ok else ""))
    if not ok:
        failures.append(what)


signed_in = False
token = os.environ.get("JELLYFIN_TOKEN")
if not token:
    user, password = os.environ.get("JELLYFIN_USER"), os.environ.get("JELLYFIN_PASSWORD")
    if not user or not password:
        sys.exit("Set JELLYFIN_TOKEN, or JELLYFIN_USER and JELLYFIN_PASSWORD.")
    status, answer = call("POST", "/Users/AuthenticateByName", {"Username": user, "Pw": password})
    if status != 200:
        sys.exit(f"Could not sign in ({status}).")
    token, signed_in = answer["AccessToken"], True

try:
    me = call("GET", "/Users/Me", token=token)[1]
    me_id = me["Id"].replace("-", "")
    _, info = call("GET", "/JellyMold/v1/Info", token=token)
    print(f"{SERVER}, as {me['Name']}: plugin {info['PluginVersion']} on Jellyfin {info['Server']['Version']}")
    check("/Info lists segments", "segments" in info["Features"])

    def items(kind, **extra):
        query = {"IncludeItemTypes": kind, "Recursive": "true", "Limit": "200", "Fields": "Chapters,Path", **extra}
        found = call("GET", f"/Users/{me_id}/Items", query=query, token=token)[1]["Items"]
        return [i for i in found if "x-files" not in (i.get("Name", "") + i.get("SeriesName", "")).lower()]

    def ours(item_id):
        return call("GET", f"/JellyMold/v1/Items/{item_id}/Segments", token=token)[1]["Items"]

    def jellyfins(item_id):
        status, got = call("GET", f"/MediaSegments/{item_id}", token=token)
        return got.get("Items", []) if status == 200 and got else []

    def post(*segments):
        return call("POST", "/JellyMold/v1/Segments", {"Segments": list(segments)}, token=token)

    def learned(item, kind, start, end):
        return {"ItemId": item["Id"], "Kind": kind, "StartSeconds": start, "EndSeconds": end, "Source": "learned"}

    # A long intro, on anything long enough to hold one.
    videos = items("Episode,Movie")
    long_one = next((i for i in videos if (i.get("RunTimeTicks") or 0) >= 300 * TICKS), None)
    if long_one is None:
        sys.exit("Nothing here runs five minutes or more.")
    before = ours(long_one["Id"])
    status, got = post(learned(long_one, "Intro", 10, 250))
    refused = (got or {}).get("Refused") or []
    check(f"a 4-minute learned intro on {long_one['Name']!r} is refused", status == 200 and got["Saved"] == 0
          and [r["Reason"] for r in refused] == ["tooLong"], f"{status} {got}")
    check("and nothing was kept", ours(long_one["Id"]) == before)

    # A file chaptered by the clock.
    # By folder: Jellyfin's metadata lookup renames the test shows after real ones.
    clock = sorted([i for i in items("Episode") if "/Clock Show/" in (i.get("Path") or "")], key=lambda i: i["Path"])
    if clock:
        episode = clock[0]
        marks = [c["StartPositionTicks"] / TICKS for c in episode.get("Chapters") or []]
        print(f"  {episode['Path'].rsplit('/', 1)[-1]}: chapters at {marks}")
        sent = [learned(episode, "Intro", 120, 150), learned(episode, "Outro", 480, 600)]
        status, got = post(*sent, *([learned(episode, "Recap", 0, 20)] if args.write else []))
        reasons = sorted((r["Kind"], r["Reason"]) for r in (got or {}).get("Refused") or [])
        check("a learned intro and credits on it are refused", status == 200
              and ("Intro", "chapterGrid") in reasons and ("Outro", "chapterGrid") in reasons, f"{status} {got}")
        if args.write:
            check("its learned recap is kept", got.get("Saved") == 1 and [s["Kind"] for s in ours(episode["Id"])] == ["Recap"],
                  f"{got} {ours(episode['Id'])}")
            call("DELETE", f"/JellyMold/v1/Items/{episode['Id']}/Segments", token=token)
    else:
        print("  (no Clock Show here: the chapter-grid refusal is not checked; run tools/make-test-media.sh)")

    if args.write:
        show = sorted([i for i in items("Episode") if "/Test Show/" in (i.get("Path") or "")], key=lambda i: i["Path"])
        if not show:
            sys.exit("--write needs the Docker test server's Test Show.")
        episode = show[0]
        status, got = post(learned(episode, "Intro", 5, 35), learned(long_one, "Intro", 10, 250))
        check("a good one is kept beside a refused one", status == 200 and got["Saved"] == 1 and len(got["Refused"]) == 1
              and got["Published"] == 1, f"{status} {got}")
        check("Companion holds it", [(s["Kind"], s["StartSeconds"], s["EndSeconds"]) for s in ours(episode["Id"])] == [("Intro", 5, 35)])
        seen = []
        for _ in range(10):
            seen = [s for s in jellyfins(episode["Id"]) if s.get("Type") == "Intro"]
            if seen:
                break
            time.sleep(1)
        check("and Jellyfin has it", len(seen) == 1 and seen[0]["StartTicks"] == 5 * TICKS, f"{seen}")
        status, got = call("DELETE", f"/JellyMold/v1/Items/{episode['Id']}/Segments", token=token)
        check("deleted", status == 200 and got["Deleted"] == 1, f"{status} {got}")
        check("from Jellyfin too", not [s for s in jellyfins(episode["Id"]) if s.get("Type") == "Intro"])

        # The rule judges only what an app learned: a long intro a chapter is named for is kept.
        status, got = post({**learned(long_one, "Intro", 10, 250), "Source": "chapter"})
        check("a chapter-named long intro is kept", status == 200 and got["Saved"] == 1 and not got["Refused"], f"{status} {got}")
        call("DELETE", f"/JellyMold/v1/Items/{long_one['Id']}/Segments", query={"Kind": "Intro"}, token=token)
finally:
    if signed_in:
        call("POST", "/Sessions/Logout", token=token)

print("All good." if not failures else f"{len(failures)} failed.")
sys.exit(1 if failures else 0)

#!/usr/bin/env python3
"""
Checks the reviews endpoints (design §16 idea 17) on a running server, as JellyMold would use them: rating a film, an
episode, a season and a series, a season by title (found by its series and number, or kept), a stale rating from an offline device, the change feed, deleting, the export, and the refusals.
With a second, ordinary person's token, also that one person cannot read another's reviews and an admin can.

    JELLYFIN_TOKEN=… [JELLYFIN_VIEWER_TOKEN=…] tools/review-check.py --server http://localhost:8097
    JELLYFIN_USER=… JELLYFIN_PASSWORD=… tools/review-check.py                   signs in, and out again, itself

Tokens and passwords come from the environment, never arguments, and are never printed. Leaves every review it made
deleted (their markers stay, as any deletion's does). Never rates The X-Files. Standard library only.
"""
import argparse
import datetime
import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request
import uuid

parser = argparse.ArgumentParser()
parser.add_argument("--server", default=os.environ.get("JELLYFIN_URL", "http://localhost:8096"))
args = parser.parse_args()
SERVER = args.server.rstrip("/")
CLIENT = 'MediaBrowser Client="JellyMold Companion Check", Device="Claude", DeviceId="jmc-review-check", Version="0.0.1"'

failures = []


def call(method, path, body=None, query=None, token=None, raw=False):
    url = SERVER + path + ("?" + urllib.parse.urlencode(query) if query else "")
    header = CLIENT + (f', Token="{token}"' if token else "")
    data = json.dumps(body).encode() if body is not None else None
    request = urllib.request.Request(url, data=data, method=method,
                                     headers={"Authorization": header, "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            text = response.read()
            return response.status, (text.decode() if raw else (json.loads(text) if text else None))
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


def when(minutes=0):
    return (datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(minutes=minutes)).strftime("%Y-%m-%dT%H:%M:%S.%fZ")


signed_in = False
admin = os.environ.get("JELLYFIN_TOKEN")
if not admin:
    user, password = os.environ.get("JELLYFIN_USER"), os.environ.get("JELLYFIN_PASSWORD")
    if not user or not password:
        sys.exit("Set JELLYFIN_TOKEN, or JELLYFIN_USER and JELLYFIN_PASSWORD.")
    status, answer = call("POST", "/Users/AuthenticateByName", {"Username": user, "Pw": password})
    if status != 200:
        sys.exit(f"Could not sign in ({status}).")
    admin, signed_in = answer["AccessToken"], True
viewer = os.environ.get("JELLYFIN_VIEWER_TOKEN")

try:
    me = call("GET", "/Users/Me", token=admin)[1]
    me_id = me["Id"].replace("-", "")
    print(f"{SERVER}, as {me['Name']}")

    _, info = call("GET", "/JellyMold/v1/Info", token=admin)
    print(f"  Plugin {info['PluginVersion']} on Jellyfin {info['Server']['Version']}; You.Trakt = {info['You'].get('Trakt')}")
    check("/Info lists reviews", "reviews" in info["Features"])
    check("/Info lists seasonReviews", "seasonReviews" in info["Features"])
    check("/Info says how long a review's words may be", info.get("Reviews") == {"TextCharacters": 700}, f"{info.get('Reviews')}")
    trakt = info["You"].get("Trakt")
    check("/Info says whether Trakt is here", isinstance(trakt, dict) and isinstance(trakt.get("Installed"), bool))

    def pick(kind, **extra):
        query = {"IncludeItemTypes": kind, "Recursive": "true", "Limit": "40", "SortBy": "SortName", **extra}
        items = call("GET", f"/Users/{me_id}/Items", query=query, token=admin)[1]["Items"]
        items = [i for i in items if "x-files" not in (i.get("Name", "") + i.get("SeriesName", "")).lower()]
        if not items:
            sys.exit(f"No {kind} here to rate.")
        return items[0]

    film, episode, series, season = pick("Movie"), pick("Episode"), pick("Series"), pick("Season")
    print(f"  Rating {film['Name']!r}, {episode.get('SeriesName')!r} {episode['Name']!r}, {series['Name']!r}")

    def review(item_id, token=admin, user=None):
        return call("GET", f"/JellyMold/v1/Items/{item_id}/Review", query={"UserId": user} if user else None, token=token)

    def rate(item_id, body, token=admin):
        return call("PUT", f"/JellyMold/v1/Items/{item_id}/Review", body, token=token)

    def delete(item_id, token=admin, at=None):
        return call("DELETE", f"/JellyMold/v1/Items/{item_id}/Review", query={"RatedAt": at} if at else None, token=token)

    status, start = call("GET", "/JellyMold/v1/Reviews", token=admin)
    check("GET /Reviews answers", status == 200, str(status))
    while start.get("More"):
        start = call("GET", "/JellyMold/v1/Reviews", query={"Since": start["Next"]}, token=admin)[1]
    token = start["Next"]
    counts = lambda s: (s["Films"]["Watched"], s["Episodes"]["Watched"], s["Series"]["Started"], s["Series"]["Finished"])
    before = counts(call("GET", "/JellyMold/v1/Summary", token=admin)[1])

    status, got = rate(film["Id"], {"Rating": 7, "Text": "  Rated by the check. ★★★½  ", "RatedAt": when(0)})
    check("PUT a film's review", status == 200 and got["Rating"] == 7 and got["Text"] == "Rated by the check. ★★★½"
          and got["Item"]["Type"] == "Movie" and got["Item"]["Name"] == film["Name"] and not got.get("Deleted"), f"{status} {got}")
    status, got = review(film["Id"])
    check("GET it back", status == 200 and got["Rating"] == 7, f"{status} {got}")
    status, got = rate(film["Id"], {"Rating": 3, "Text": "From an offline phone", "RatedAt": when(-10)})
    check("an older rating leaves the newer", status == 200 and got["Rating"] == 7, f"{status} {got}")

    status, got = rate(episode["Id"], {"Rating": 8})
    check("PUT an episode's, with its show and numbers", status == 200 and got["Item"]["Type"] == "Episode"
          and got["Item"].get("SeriesName") == episode.get("SeriesName")
          and got["Item"].get("EpisodeNumber") == episode.get("IndexNumber"), f"{status} {got}")
    status, got = rate(series["Id"], {"Rating": 9, "Text": None})
    check("PUT a series'", status == 200 and got["Item"]["Type"] == "Series" and got["Item"]["Name"] == series["Name"], f"{status} {got}")

    # A season (0.13.0): by its id, then by title as another server would send it.
    status, got = rate(season["Id"], {"Rating": 6, "Text": "A season, rated by the check."})
    item = got.get("Item", {}) if isinstance(got, dict) else {}
    check("PUT a season's, with its show and number", status == 200 and item.get("Type") == "Season"
          and item.get("SeasonNumber") == season.get("IndexNumber") and item.get("SeriesName") == season.get("SeriesName")
          and (item.get("SeriesId") or "").replace("-", "") == (season.get("SeriesId") or "").replace("-", "")
          and item.get("EpisodeNumber") is None, f"{status} {got}")
    show = call("GET", f"/Users/{me_id}/Items/{season['SeriesId']}", token=admin)[1]
    show_ids = {k: v for k, v in (show.get("ProviderIds") or {}).items() if k in ("Tvdb", "Tmdb", "Imdb") and v}
    by_title = {"Type": "Season", "Name": season["Name"], "SeriesName": season.get("SeriesName"),
                "SeriesId": uuid.uuid4().hex, "SeasonNumber": season.get("IndexNumber"), "SeriesProviderIds": show_ids,
                "ProviderIds": {}}
    if show_ids and season.get("IndexNumber") is not None:
        status, got = call("POST", "/JellyMold/v1/Reviews", {"Reviews": [
            {"Item": by_title, "Rating": 8, "Text": "By title.", "RatedAt": when(1)}]}, token=admin)
        result = got["Results"][0] if status == 200 else {}
        check("POST a season by title: found by its series and number", result.get("Result") == "Saved"
              and (result.get("Review") or {}).get("ItemId") == season["Id"]
              and result["Review"]["Item"].get("Origin") == "Library", f"{status} {got}")
    else:
        print(f"  (skipped matching by title: {show.get('Name')!r} has no provider ids)")
    nowhere = {"Type": "Season", "Name": "Specials", "SeriesName": "A Show Nowhere Else", "SeasonNumber": 0,
               "SeriesProviderIds": {"Tvdb": "990000417"}, "ProviderIds": {}}
    status, got = call("POST", "/JellyMold/v1/Reviews", {"Reviews": [{"Item": nowhere, "Rating": 5, "RatedAt": when(0)}]}, token=admin)
    kept = (got["Results"][0].get("Review") or {}) if status == 200 else {}
    check("POST a season not here: kept as a title from elsewhere", status == 200 and got["Results"][0]["Result"] == "Saved"
          and kept["Item"]["Type"] == "Season" and kept["Item"]["SeasonNumber"] == 0
          and kept["Item"]["Origin"] == "OtherServer" and not kept["Item"]["InLibrary"], f"{status} {got}")
    status, got = call("POST", "/JellyMold/v1/Reviews", {"Reviews": [{"Item": nowhere, "Deleted": True, "RatedAt": when(1)}]}, token=admin)
    check("and deleted by title", status == 200 and got["Results"][0]["Result"] == "Deleted", f"{status} {got}")
    after = counts(call("GET", "/JellyMold/v1/Summary", token=admin)[1])
    check("rating counts as watching nothing", after == before, f"{before} then {after}")

    for what, item_id, body, expected in [
        ("11 is refused", film["Id"], {"Rating": 11}, 400),
        ("no rating is refused", film["Id"], {"Text": "Words alone"}, 400),
        ("701 characters are refused", film["Id"], {"Rating": 6, "Text": "a" * 701}, 400),
        ("a day ahead is refused", film["Id"], {"Rating": 6, "RatedAt": when(24 * 60)}, 400),
        ("an unknown item is 404", uuid.uuid4().hex, {"Rating": 6}, 404),
    ]:
        status, got = rate(item_id, body)
        check(what, status == expected, f"{status} {got}")
    status, got = rate(film["Id"], {"Rating": 7, "Text": "👍🏽" * 700, "RatedAt": when(0)})
    check("700 emoji fit", status == 200 and got["Text"] == "👍🏽" * 700, f"{status}")
    status, got = rate(film["Id"], {"Rating": 7, "Text": "Two lines,\r\nkept as one.", "RatedAt": when(0)})
    check("line breaks become a space", status == 200 and got["Text"] == "Two lines, kept as one.", f"{status} {got}")

    status, feed = call("GET", "/JellyMold/v1/Reviews", query={"Since": token}, token=admin)
    ids = {r["ItemId"] for r in feed["Changed"]}
    check("the feed has all four", {film["Id"], episode["Id"], series["Id"], season["Id"]} <= ids, f"{ids}")
    check("the feed calls the season a Season", any(r["ItemId"] == season["Id"] and r["Item"]["Type"] == "Season"
                                                    for r in feed["Changed"]))
    token = feed["Next"]

    status, got = delete(film["Id"], at=when(0))
    check("DELETE leaves a marker", status == 200 and got.get("Deleted") and got.get("Rating") is None and got.get("Text") is None, f"{status} {got}")
    check("GET after it is 404", review(film["Id"])[0] == 404)
    status, feed = call("GET", "/JellyMold/v1/Reviews", query={"Since": token}, token=admin)
    check("the feed tells of it", [r["ItemId"] for r in feed["Changed"] if r.get("Deleted")] == [film["Id"]], f"{feed}")
    check("deleting again is harmless", delete(film["Id"])[0] == 200)
    check("deleting what was never rated is 404", delete(uuid.uuid4().hex)[0] == 404)
    status, got = call("GET", "/JellyMold/v1/Reviews", query={"Since": "not-a-token"}, token=admin)
    check("a strange token starts again", status == 200 and got["Resync"], f"{status}")

    status, export = call("GET", "/JellyMold/v1/Export", query={"Format": "json"}, token=admin)
    # The export file writes ids with dashes, as its history always has.
    exported = {r["ItemId"].replace("-", "") for r in export["People"][0].get("Reviews", [])} if status == 200 else set()
    check("the JSON export carries them", {episode["Id"], series["Id"]} <= exported and film["Id"] not in exported, f"{status}")
    status, csv = call("GET", "/JellyMold/v1/Export", query={"Format": "csv"}, token=admin, raw=True)
    lines = csv.splitlines() if status == 200 else []
    check("the CSV export carries them", lines and ",rated_at,stars,review" in lines[0]
          and any(",Review,,Series," in line and ",4.5," in line for line in lines), f"{status}")

    if viewer:
        viewer_me = call("GET", "/Users/Me", token=viewer)[1]
        viewer_id = viewer_me["Id"].replace("-", "")
        status, got = rate(episode["Id"], {"Rating": 2, "Text": "The viewer's own"}, token=viewer)
        check("an ordinary person rates for themselves", status == 200 and got["Rating"] == 2, f"{status} {got}")
        check("their review is not the admin's", review(episode["Id"])[1]["Rating"] == 8)
        check("they cannot read the admin's", review(episode["Id"], token=viewer, user=me_id)[0] == 403)
        status, got = review(episode["Id"], user=viewer_id)
        check("an admin can read theirs", status == 200 and got["Rating"] == 2, f"{status} {got}")
        status, got = call("GET", "/JellyMold/v1/Reviews", query={"UserId": viewer_id}, token=admin)
        check("and their feed", status == 200 and episode["Id"] in {r["ItemId"] for r in got["Changed"]}, f"{status}")
        viewer_info = call("GET", "/JellyMold/v1/Info", token=viewer)[1]
        print(f"  The viewer's You.Trakt = {viewer_info['You'].get('Trakt')}")
        check("delete theirs", delete(episode["Id"], token=viewer)[0] == 200)

    for item in (episode, series):
        delete(item["Id"])
    delete(season["Id"], at=when(2))  # rated by title a minute ahead, above
    check("left nothing rated", all(review(i["Id"])[0] == 404 for i in (film, episode, series, season)))
finally:
    if signed_in:
        call("POST", "/Sessions/Logout", token=admin)

print("All good." if not failures else f"{len(failures)} failed.")
sys.exit(1 if failures else 0)

#!/usr/bin/env python3
"""
Checks a person's reviews and history from other servers (design §7a) on a running server, as JellyMold would send
them: ratings of a title this server has never had and of one it has, the same title described again, an older rating,
a deletion; viewings from another server of a film it has never had and of an episode it has, a tick with no date,
sending again, taking back; and the refusals. With a second, ordinary person's token, also that they send their own
and an admin can read it.

    JELLYFIN_TOKEN=… [JELLYFIN_VIEWER_TOKEN=…] tools/elsewhere-check.py --server http://localhost:8097
    JELLYFIN_USER=… JELLYFIN_PASSWORD=… tools/elsewhere-check.py                   signs in, and out again, itself

Tokens and passwords come from the environment, never arguments, and are never printed. Leaves every review it made
deleted and every viewing it sent taken back: both stay as markers, as any deletion does, and count for nothing. The
made-up film it rates and watches stays in the record as a title from elsewhere. Never touches The X-Files.
Standard library only.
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
CLIENT = 'MediaBrowser Client="JellyMold Companion Check", Device="Claude", DeviceId="jmc-elsewhere-check", Version="0.0.1"'
CHECK_SERVER = "c4ec4ec4ec4ec4ec4ec4ec4ec4ec4ec4"  # the made-up other server the check says it watched on
NOWHERE = {"Type": "Movie", "Name": "Nowhere Near (Companion check)", "ProductionYear": 2001,
           "ProviderIds": {"Tmdb": "990000417"}, "RuntimeSeconds": 5400}

MONTH = 30 * 24 * 60  # minutes
failures = []


def call(method, path, body=None, query=None, token=None):
    url = SERVER + path + ("?" + urllib.parse.urlencode(query) if query else "")
    header = CLIENT + (f', Token="{token}"' if token else "")
    data = json.dumps(body).encode() if body is not None else None
    request = urllib.request.Request(url, data=data, method=method,
                                     headers={"Authorization": header, "Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(request, timeout=120) as response:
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


def when(minutes=0):
    return (datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(minutes=minutes)).strftime("%Y-%m-%dT%H:%M:%S.%fZ")


def changes_since(token, who):
    changed, removed = [], []
    while True:
        status, feed = call("GET", "/JellyMold/v1/Changes", query={"Since": token}, token=who)
        changed += feed["Changed"]
        removed += feed["Removed"]
        token = feed["Next"]
        if not feed["More"]:
            return changed, removed, token


def head_token(who):
    _, feed = call("GET", "/JellyMold/v1/Changes", query={"Limit": "1"}, token=who)
    while feed["More"]:
        _, feed = call("GET", "/JellyMold/v1/Changes", query={"Since": feed["Next"], "Limit": "500"}, token=who)
    return feed["Next"]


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
    this_server = call("GET", "/System/Info", token=admin)[1]["Id"].replace("-", "")
    print(f"{SERVER}, as {me['Name']}")

    _, info = call("GET", "/JellyMold/v1/Info", token=admin)
    print(f"  Plugin {info['PluginVersion']} on Jellyfin {info['Server']['Version']}")
    check("/Info lists reviewsByTitle and otherServerHistory",
          {"reviewsByTitle", "otherServerHistory"} <= set(info["Features"]), f"{info['Features']}")

    def pick(kind, required=True):
        query = {"IncludeItemTypes": kind, "Recursive": "true", "Limit": "60", "SortBy": "SortName",
                 "Fields": "ProviderIds"}
        items = call("GET", f"/Users/{me_id}/Items", query=query, token=admin)[1]["Items"]
        items = [i for i in items if "x-files" not in (i.get("Name", "") + i.get("SeriesName", "")).lower()
                 and (i.get("ProviderIds") or {}).keys() & {"Tmdb", "Imdb", "Tvdb"}]
        if not items:
            if required:
                sys.exit(f"No {kind} with provider ids here.")
            return None
        return items[0]

    film = pick("Movie", required=False)
    episode = None
    for show in call("GET", f"/Users/{me_id}/Items", token=admin,
                     query={"IncludeItemTypes": "Series", "Recursive": "true", "Limit": "40", "SortBy": "SortName",
                            "Fields": "ProviderIds"})[1]["Items"]:
        if "x-files" in show["Name"].lower() or not (show.get("ProviderIds") or {}).keys() & {"Tmdb", "Imdb", "Tvdb"}:
            continue
        eps = call("GET", f"/Shows/{show['Id']}/Episodes", query={"UserId": me_id, "Limit": "1"}, token=admin)[1]["Items"]
        if eps and eps[0].get("IndexNumber") is not None and eps[0].get("ParentIndexNumber") is not None:
            episode, series = eps[0], show
            break
    if episode is None:
        sys.exit("No series with provider ids and numbered episodes here.")
    if film is None:
        print("  No film with provider ids that this person can see: the library film's checks are skipped")
    print(f"  Using {film['Name'] if film else 'no film'!r}, and {series['Name']!r} S{episode['ParentIndexNumber']}E{episode['IndexNumber']}")

    def as_elsewhere(item, **extra):
        """What another server's ItemRef says of a title this server has: its own id, the same provider ids."""
        return {"Id": uuid.uuid4().hex, "Type": item["Type"], "Name": item["Name"],
                "ProductionYear": item.get("ProductionYear"), "ProviderIds": item.get("ProviderIds") or {}, **extra}

    # — Reviews of titles from anywhere —

    def rate(*reviews, token=admin):
        status, answer = call("POST", "/JellyMold/v1/Reviews", {"Reviews": list(reviews)}, token=token)
        return status, (answer or {}).get("Results", answer)

    review_token = call("GET", "/JellyMold/v1/Reviews", token=admin)[1]
    while review_token.get("More"):
        review_token = call("GET", "/JellyMold/v1/Reviews", query={"Since": review_token["Next"]}, token=admin)[1]
    review_token = review_token["Next"]

    # The library's copy: a film where this person can see one with provider ids, else the episode.
    here = film or dict(episode, ProviderIds=episode.get("ProviderIds") or {})
    here_item = as_elsewhere(film) if film else as_elsewhere(
        episode, SeriesName=series["Name"], SeasonNumber=episode["ParentIndexNumber"], EpisodeNumber=episode["IndexNumber"],
        SeriesProviderIds=series.get("ProviderIds") or {}, ProviderIds={})
    status, results = rate({"Item": NOWHERE, "Rating": 7, "Text": "Seen somewhere else.", "RatedAt": when(0)},
                           {"Item": here_item, "Rating": 8, "RatedAt": when(0)},
                           {"Item": {"Type": "Audio", "Name": "A Song", "Artists": ["Someone"]}, "Rating": 6},
                           {"Item": NOWHERE, "Rating": 11})
    check("POST /Reviews answers each in order", status == 200 and [r["Result"] for r in results] == ["Saved", "Saved", "Rejected", "Rejected"],
          f"{status} {results}")
    nowhere_id = results[0]["Review"]["ItemId"] if status == 200 else None
    if status == 200:
        check("a title never here is kept from elsewhere", results[0]["Review"]["Item"]["Origin"] == "OtherServer"
              and not results[0]["Review"]["Item"]["InLibrary"], f"{results[0]}")
        check("a title in the library is kept under its copy", results[1]["Review"]["ItemId"] == here["Id"]
              and results[1]["Review"]["Item"]["InLibrary"], f"{results[1]}")
        check("a song is not rateable, 11 is a bad rating",
              [r["Reason"] for r in results[2:]] == ["notRateable", "badRating"], f"{results[2:]}")
    status, got = call("GET", f"/JellyMold/v1/Items/{here['Id']}/Review", token=admin)
    check("GET finds it under the library's copy", status == 200 and got["Rating"] == 8, f"{status} {got}")

    imdb_only = dict(NOWHERE, ProviderIds={"Tmdb": "990000417", "Imdb": "tt99000417"})
    status, results = rate({"Item": imdb_only, "Rating": 9, "RatedAt": when(0)},
                           {"Item": NOWHERE, "Rating": 2, "RatedAt": when(-30)})
    check("the same title described again is the same review, an older one loses",
          status == 200 and results[0]["Result"] == "Saved" and results[0]["Review"]["ItemId"] == nowhere_id
          and results[1]["Result"] == "Older" and results[1]["Review"]["Rating"] == 9, f"{status} {results}")
    status, results = rate({"Item": {**imdb_only, "ProviderIds": {"Imdb": "tt99000417"}}, "Rating": 9, "RatedAt": when(0)})
    check("a key it shares is enough", status == 200 and results[0]["Review"]["ItemId"] == nowhere_id, f"{results}")

    _, feed = call("GET", "/JellyMold/v1/Reviews", query={"Since": review_token}, token=admin)
    check("the review feed has both", {nowhere_id, here["Id"]} <= {r["ItemId"] for r in feed["Changed"]})

    status, results = rate({"Item": NOWHERE, "Deleted": True, "RatedAt": when(0)},
                           {"Item": here_item, "Deleted": True, "RatedAt": when(0)},
                           {"Item": {**NOWHERE, "ProviderIds": {"Tmdb": "990000999"}}, "Deleted": True})
    check("deleting by title", status == 200 and [r["Result"] for r in results] == ["Deleted", "Deleted", "Unchanged"]
          and results[0]["Review"]["Deleted"], f"{status} {results}")
    check("GET after it is 404", call("GET", f"/JellyMold/v1/Items/{here['Id']}/Review", token=admin)[0] == 404)
    check("201 at once are refused", rate(*[{"Item": NOWHERE, "Rating": 5}] * 201)[0] == 400)

    # — History from other servers —

    def send(entries=(), removed=(), server=CHECK_SERVER, token=admin):
        body = {"Server": {"Id": server, "Name": "Companion check"}, "Entries": list(entries), "Removed": list(removed)}
        return call("POST", "/JellyMold/v1/History/OtherServers", body, token=token)

    token = head_token(admin)
    run = uuid.uuid4().hex[:8]
    entries = [
        {"Id": f"{run}-film", "Item": NOWHERE, "Kind": "Played", "Status": "Completed", "StartedAt": when(-120),
         "LastActivityAt": when(-30), "CompletedAt": when(-30), "FurthestSeconds": 5400, "ActualSeconds": 5300,
         "CreditedSeconds": 5400},
        # A month ago, so it cannot be taken for a play of the same episode here (live-check.py plays one).
        {"Id": f"{run}-episode", "Kind": "Played", "Status": "InProgress", "StartedAt": when(-MONTH - 20),
         "LastActivityAt": when(-MONTH - 5), "FurthestSeconds": 600, "ActualSeconds": 600, "CreditedSeconds": 600,
         "Item": as_elsewhere(episode, SeriesName=series["Name"], SeasonNumber=episode["ParentIndexNumber"],
                              EpisodeNumber=episode["IndexNumber"], SeriesProviderIds=series.get("ProviderIds") or {},
                              ProviderIds={})},
        {"Id": f"{run}-tick", "Item": {**NOWHERE, "Name": "Nowhere Further (Companion check)", "ProviderIds": {"Tmdb": "990000418"}},
         "Kind": "Marked", "Status": "Completed", "StartedAt": "0001-01-01T00:00:00Z", "LastActivityAt": "0001-01-01T00:00:00Z",
         "CompletedAt": "0001-01-01T00:00:00Z", "Estimated": True},
        {"Id": f"{run}-bad", "Item": NOWHERE, "Kind": "Watched", "Status": "Completed"},
    ]
    status, answer = send(entries)
    results = (answer or {}).get("Results", [])
    check("POST /History/OtherServers answers each in order",
          status == 200 and [r["Result"] for r in results] == ["Added", "Added", "Added", "Rejected"]
          and results[3]["Reason"] == "badKind", f"{status} {answer}")
    status, answer = send(entries[:3])
    check("sending them again changes nothing", status == 200 and all(r["Result"] == "Unchanged" for r in answer["Results"]), f"{answer}")
    finished = dict(entries[1], Status="Completed", LastActivityAt=when(-MONTH), CompletedAt=when(-MONTH), FurthestSeconds=2400,
                    ActualSeconds=2400, CreditedSeconds=2400)
    status, answer = send([finished])
    check("a change updates it", status == 200 and answer["Results"][0]["Result"] == "Updated", f"{answer}")

    changed, removed, token = changes_since(token, admin)
    mine = {e["Server"]["EntryId"]: e for e in changed if e.get("Server")}
    check("the change feed has them, with where they were watched",
          {f"{run}-film", f"{run}-episode", f"{run}-tick"} <= set(mine)
          and all(e["Source"] == "other-server" and e["Server"]["Id"] == CHECK_SERVER and e["Server"]["Name"] == "Companion check"
                  for e in mine.values()), f"{list(mine)}")
    if f"{run}-episode" in mine:
        check("an episode this library has is watched under its copy",
              mine[f"{run}-episode"]["Item"]["Id"] == episode["Id"] and mine[f"{run}-episode"]["Status"] == "Completed",
              f"{mine[f'{run}-episode']['Item']}")
    if f"{run}-tick" in mine:
        tick = mine[f"{run}-tick"]
        check("a tick with no date says so", tick.get("Undated") is True and tick["StartedAt"].startswith("0001-01-01"), f"{tick}")
    if f"{run}-film" in mine:
        check("a film never here is from elsewhere", mine[f"{run}-film"]["Item"]["Origin"] == "OtherServer")

    _, films = call("GET", "/JellyMold/v1/Films", query={"Order": "recent", "Limit": "500"}, token=admin)
    check("it counts in the person's films here", any(f["Item"]["Name"] == NOWHERE["Name"] for f in films["Items"]))

    status, got = send([dict(entries[0], Id="here")], server=this_server)
    check("this server's own id is refused", status == 400, f"{status} {got}")
    status, got = send([dict(entries[0], LastActivityAt=when(24 * 60), CompletedAt=when(24 * 60))])
    check("a day ahead is refused", status == 200 and got["Results"][0]["Reason"] == "inTheFuture", f"{got}")

    if viewer:
        viewer_id = call("GET", "/Users/Me", token=viewer)[1]["Id"].replace("-", "")
        status, answer = send([dict(entries[0], Id=f"{run}-viewer")], token=viewer)
        check("an ordinary person sends their own", status == 200 and answer["Results"][0]["Result"] == "Added", f"{status} {answer}")
        status, feed = call("GET", "/JellyMold/v1/Changes", query={"UserId": viewer_id}, token=admin)
        seen = [e for e in feed["Changed"] if (e.get("Server") or {}).get("EntryId") == f"{run}-viewer"] if status == 200 else []
        while status == 200 and not seen and feed["More"]:
            status, feed = call("GET", "/JellyMold/v1/Changes", query={"UserId": viewer_id, "Since": feed["Next"]}, token=admin)
            seen = [e for e in feed["Changed"] if (e.get("Server") or {}).get("EntryId") == f"{run}-viewer"]
        check("and an admin can read it", bool(seen))
        status, answer = rate({"Item": NOWHERE, "Rating": 4, "RatedAt": when(0)}, token=viewer)
        check("their rating of it is theirs", status == 200 and answer[0]["Result"] == "Saved", f"{answer}")
        rate({"Item": NOWHERE, "Deleted": True, "RatedAt": when(0)}, token=viewer)
        send(removed=[f"{run}-viewer"], token=viewer)

    status, answer = send(removed=[f"{run}-film", f"{run}-episode", f"{run}-tick", f"{run}-never"])
    check("taking them back", status == 200 and answer["Removed"] == 3, f"{status} {answer}")
    changed, removed, token = changes_since(token, admin)
    check("the change feed drops them", {mine[k]["Id"] for k in mine} <= set(removed), f"{removed}")
    _, films = call("GET", "/JellyMold/v1/Films", query={"Order": "recent", "Limit": "500"}, token=admin)
    check("and they count for nothing", not any(f["Item"]["Name"] == NOWHERE["Name"] for f in films["Items"]))
finally:
    if signed_in:
        call("POST", "/Sessions/Logout", token=admin)

print("All good." if not failures else f"{len(failures)} failed.")
sys.exit(1 if failures else 0)

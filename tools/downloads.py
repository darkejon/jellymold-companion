#!/usr/bin/env python3
"""
How many times each release has been downloaded: by Jellyfin build from GitHub's own counts, and by Jellyfin version
over the last 90 days from the downloads Worker's (services/downloads, design §13a).

    tools/downloads.py                                          GitHub's counts
    op run --env-file=.env.op -- tools/downloads.py             and the Worker's

A Jellyfin server installs and updates the plugin by downloading its zip, and updates plugins by itself unless an admin
turns that off. So a release's count, a couple of weeks after it came out, is a rough count of the servers running it.
Rough: a reinstall or a download by hand counts too, and an install that is never updated, or removed, is not seen.

GitHub's counts are kept for good but include our own check after publishing (one download of each zip). The Worker's
leave that check out and say which Jellyfin version downloaded, but Analytics Engine keeps only 90 days. Neither holds
anything about who downloaded: the Worker keeps a release, a build, a Jellyfin version and nothing else.

The Worker's counts need CLOUDFLARE_ACCOUNT_ID and CLOUDFLARE_ANALYTICS_TOKEN (a token allowed Account Analytics: Read)
in the environment, from 1Password through .env.op. The token goes to curl on its standard input, never as an argument.
"""
import json
import os
import subprocess

REPOSITORY = "darkejon/jellymold-companion"
DATASET = "jellymold_companion_downloads"


def releases():
    result = subprocess.run(["gh", "api", f"repos/{REPOSITORY}/releases?per_page=100"], capture_output=True, text=True, check=True)
    return json.loads(result.stdout)


def build(name):
    """'jellymold-companion_10.0.3.0.zip' → '10.10'; the .md5 files beside the zips are not installs."""
    if not name.endswith(".zip"):
        return None
    version = name.rsplit("_", 1)[-1]
    return "10.10" if version.startswith("10.") else "12" if version.startswith("12.") else None


def release_key(release):
    """'0.9.0' → (0, 9, 0), for sorting newest first; anything odd sorts last."""
    try:
        return tuple(int(p) for p in release.lstrip("v").split("."))
    except ValueError:
        return ()


def github():
    rows = []
    for release in releases():
        counts = {"10.10": 0, "12": 0}
        for asset in release["assets"]:
            if (kind := build(asset["name"])) is not None:
                counts[kind] += asset["download_count"]
        rows.append((release["tag_name"], (release["published_at"] or "")[:10], counts["10.10"], counts["12"]))

    if not rows:
        print("No releases yet.")
        return

    print("GitHub, since each release came out")
    print(f"{'Release':<10}{'Published':<13}{'Jellyfin 10.10':>15}{'Jellyfin 12':>13}{'Both':>7}")
    for tag, published, old, new in rows:
        print(f"{tag:<10}{published:<13}{old:>15}{new:>13}{old + new:>7}")
    print("Each count includes our own MD5 check after publishing: one download of each zip.")


def sql(account, token, query):
    """One query to Analytics Engine's SQL API, through curl: Python.org's Python here has no root certificates."""
    config = (f'url = "https://api.cloudflare.com/client/v4/accounts/{account}/analytics_engine/sql"\n'
              f'header = "Authorization: Bearer {token}"\n')
    result = subprocess.run(["curl", "-sS", "--fail-with-body", "--config", "-", "--data-binary", query],
                            input=config, capture_output=True, text=True)
    if result.returncode != 0:
        raise SystemExit(f"Analytics Engine refused the query: {result.stdout.strip() or result.stderr.strip()}")
    return json.loads(result.stdout)["data"]


def worker():
    account, token = os.environ.get("CLOUDFLARE_ACCOUNT_ID"), os.environ.get("CLOUDFLARE_ANALYTICS_TOKEN")
    if not account or not token:
        print("\nThe Worker's counts need CLOUDFLARE_ACCOUNT_ID and CLOUDFLARE_ANALYTICS_TOKEN: "
              "op run --env-file=.env.op -- tools/downloads.py")
        return

    def counts(days):
        rows = sql(account, token, f"""
            SELECT blob1 AS release, index1 AS build, blob2 AS jellyfin, SUM(_sample_interval) AS downloads
            FROM {DATASET}
            WHERE blob3 = 'server' AND timestamp > NOW() - INTERVAL '{days}' DAY
            GROUP BY release, build, jellyfin
            FORMAT JSON""")
        return {(r["release"], r["build"], r["jellyfin"]): int(float(r["downloads"])) for r in rows}

    quarter, week = counts(90), counts(7)
    print("\nThe downloads Worker, our own checks left out")
    if not quarter:
        print("Nothing in the last 90 days.")
        return

    print(f"{'Release':<10}{'Build':<8}{'Downloaded by':<16}{'7 days':>8}{'90 days':>9}")
    for key in sorted(quarter, key=lambda k: (release_key(k[0]), k[1], k[2]), reverse=True):
        release, build_, jellyfin = key
        named = f"Jellyfin {jellyfin}" if jellyfin[:1].isdigit() else {"browser": "a browser"}.get(jellyfin, "something else")
        print(f"{'v' + release:<10}{build_:<8}{named:<16}{week.get(key, 0):>8}{quarter[key]:>9}")


def main():
    github()
    worker()


if __name__ == "__main__":
    main()

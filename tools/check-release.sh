#!/usr/bin/env bash
# Checks a published release the way a server meets it: reads the published manifest, downloads each of the release's
# two zips from the address it gives, and compares each MD5 with the manifest's. Run it after publishing, before
# telling anyone.
#
#   tools/check-release.sh           the release in Directory.Build.props
#   tools/check-release.sh 0.9.0
#
# Each download names itself as this check (X-JellyMold-Check), so the downloads Worker counts it apart from servers'
# (design §13a). GitHub's own count still includes it: one download of each zip. GitHub caches the manifest for a few
# minutes after a push. MANIFEST=<url> checks another manifest instead, such as a file:// one while testing.
set -euo pipefail
cd "$(dirname "$0")/.."

RELEASE="${1:-$(sed -n 's:.*<ReleaseVersion>\(.*\)</ReleaseVersion>.*:\1:p' Directory.Build.props)}"
MANIFEST="${MANIFEST:-https://raw.githubusercontent.com/darkejon/jellymold-companion/main/manifest.json}"

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

curl -fsS "$MANIFEST" -o "$work/manifest.json"
python3 -I - "$work/manifest.json" "$RELEASE" > "$work/versions" <<'PY'
import json, sys
path, release = sys.argv[1:3]
versions = {v["version"]: v for v in json.load(open(path))[0]["versions"]}
missing = [f"{major}.{release}" for major in ("10", "12") if f"{major}.{release}" not in versions]
if missing:
    sys.exit(f"The published manifest has no {' or '.join(missing)} yet: push it, or wait a few minutes for GitHub's cache.")
for major in ("10", "12"):
    v = versions[f"{major}.{release}"]
    print(v["version"], v["sourceUrl"], v["checksum"])
PY

failed=0
while read -r version url checksum; do
  if ! curl -fsSL -A "JellyMold Companion release check" -H "X-JellyMold-Check: release" "$url" -o "$work/$version.zip"; then
    echo "$version  could not be downloaded from $url" >&2
    failed=1
    continue
  fi
  got="$(md5 -q "$work/$version.zip")"
  if [ "$got" = "$checksum" ]; then
    echo "$version  MD5 matches  $url"
  else
    echo "$version  MD5 is $got, the manifest says $checksum  $url" >&2
    failed=1
  fi
done < "$work/versions"
exit "$failed"

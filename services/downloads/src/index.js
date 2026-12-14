// Counts downloads of JellyMold Companion's release zips, then sends each download on to GitHub (design §13a).
//
// The plugin repository's manifest points each version's zip here rather than straight at its GitHub release. A
// Jellyfin server downloads a zip once, when the plugin is installed and at each update, so the count is a count of
// installs and updates, and nothing new leaves anybody's server: it is the download they make anyway.
//
// Each download is one data point in Workers Analytics Engine, holding only:
//
//   index1   the build: "10.10" or "12"
//   blob1    the release: "0.9.0"
//   blob2    the Jellyfin version the server names in its request ("10.10.7"), "browser" for a person downloading it
//            by hand, or "other"
//   blob3    "server"; "check" for our own check after publishing (tools/check-release.sh); or, since 14 December
//            2026, "ours" for a download from one of our own servers (src/ours.js) — home and the demo server
//   double1  1
//
// Nothing else: no address (ours.js compares it with our own and drops it), no country, no server id, no user agent. The Worker keeps no logs (wrangler.jsonc), and
// Analytics Engine keeps a data point for three months.

import { inAnyRange } from "./ours.js";

const GITHUB = "https://github.com/darkejon/jellymold-companion/releases/download";

// /releases/download/v0.9.0/jellymold-companion_12.0.9.0.zip, the same path as on GitHub.
const ZIP = /^\/releases\/download\/v(\d{1,4}\.\d{1,4}\.\d{1,4})\/jellymold-companion_(10|12)\.(\d{1,4}\.\d{1,4}\.\d{1,4})\.zip$/;

// What Jellyfin sends: "Jellyfin-Server/10.10.7".
const JELLYFIN = /^Jellyfin-Server\/(\d{1,4}\.\d{1,4}\.\d{1,4})/;

/** Who is downloading, in as few words as tell us anything. */
export function downloader(userAgent) {
  const jellyfin = JELLYFIN.exec(userAgent ?? "");
  if (jellyfin) {
    return jellyfin[1];
  }
  return /^Mozilla\//.test(userAgent ?? "") ? "browser" : "other";
}

/**
 * What to do with a request: where it goes, and the data point it leaves, if any. Only a zip of ours is sent on, so
 * this can never send anybody anywhere else.
 */
export function answer(request, ownerAddresses = "") {
  const url = new URL(request.url);
  const zip = ZIP.exec(url.pathname);
  if (!zip || zip[1] !== zip[3]) {
    return { status: 404 };
  }

  if (request.method !== "GET" && request.method !== "HEAD") {
    return { status: 405 };
  }

  const [, release, major] = zip;
  const location = `${GITHUB}/v${release}/jellymold-companion_${major}.${release}.zip`;

  // A HEAD request is a link checker, or packaging checking this Worker is up: sent on, not counted.
  if (request.method === "HEAD") {
    return { status: 302, location };
  }

  const check = request.headers.get("X-JellyMold-Check") === "release";
  const ours = inAnyRange(request.headers.get("CF-Connecting-IP") ?? "", ownerAddresses);
  return {
    status: 302,
    location,
    point: {
      indexes: [major === "10" ? "10.10" : "12"],
      blobs: [release, downloader(request.headers.get("User-Agent")), check ? "check" : ours ? "ours" : "server"],
      doubles: [1],
    },
  };
}

export default {
  fetch(request, env) {
    const { status, location, point } = answer(request, env.OWNER_ADDRESSES);

    if (point) {
      try {
        env.DOWNLOADS.writeDataPoint(point);
      } catch {
        // A download that could not be counted still goes ahead.
      }
    }

    if (location) {
      return new Response(null, { status, headers: { Location: location, "Cache-Control": "no-store" } });
    }
    return new Response(status === 404 ? "Not found\n" : "Method not allowed\n", {
      status,
      headers: { "Content-Type": "text/plain; charset=utf-8", ...(status === 405 ? { Allow: "GET, HEAD" } : {}) },
    });
  },
};

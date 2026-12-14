// node --test, from services/downloads. No dependencies.
import assert from "node:assert/strict";
import test from "node:test";
import worker, { answer, downloader } from "../src/index.js";

const BASE = "https://downloads.example";
const ZIP_12 = `${BASE}/releases/download/v0.9.0/jellymold-companion_12.0.9.0.zip`;
const ZIP_10 = `${BASE}/releases/download/v0.9.0/jellymold-companion_10.0.9.0.zip`;
const GITHUB = "https://github.com/darkejon/jellymold-companion/releases/download";

function get(url, headers = {}) {
  return new Request(url, { headers: { "User-Agent": "Jellyfin-Server/10.10.7", ...headers } });
}

function env() {
  const points = [];
  return { points, DOWNLOADS: { writeDataPoint: (point) => points.push(point) } };
}

test("a server's download goes on to the same zip on GitHub, and is counted", async () => {
  const counted = env();
  const response = await worker.fetch(get(ZIP_10), counted);

  assert.equal(response.status, 302);
  assert.equal(response.headers.get("Location"), `${GITHUB}/v0.9.0/jellymold-companion_10.0.9.0.zip`);
  assert.equal(response.headers.get("Cache-Control"), "no-store");
  assert.deepEqual(counted.points, [{ indexes: ["10.10"], blobs: ["0.9.0", "10.10.7", "server"], doubles: [1] }]);
});

test("the 12 build is counted as 12, with the server's version", async () => {
  const counted = env();
  await worker.fetch(get(ZIP_12, { "User-Agent": "Jellyfin-Server/12.1.0" }), counted);

  assert.deepEqual(counted.points[0].indexes, ["12"]);
  assert.deepEqual(counted.points[0].blobs, ["0.9.0", "12.1.0", "server"]);
});

test("a data point holds nothing about who downloaded it", async () => {
  const counted = env();
  const request = get(ZIP_12, {
    "User-Agent": "Jellyfin-Server/12.1.0 (Linux; some-hostname)",
    "CF-Connecting-IP": "203.0.113.7",
    traceparent: "00-1ece635b3dc286a031d1f94cec865e62-725e2a0f3e3f65c2-00",
  });
  await worker.fetch(request, counted);

  const written = JSON.stringify(counted.points);
  assert.ok(!written.includes("203.0.113.7"));
  assert.ok(!written.includes("hostname"));
  assert.ok(!written.includes("1ece635b"));
  assert.deepEqual(counted.points[0].blobs, ["0.9.0", "12.1.0", "server"]);
});

test("a download from one of our own servers is counted as ours", async () => {
  const counted = { ...env(), OWNER_ADDRESSES: "203.0.113.7, 2001:db8:1:2::/64" };
  await worker.fetch(get(ZIP_12, { "CF-Connecting-IP": "203.0.113.7" }), counted);
  await worker.fetch(get(ZIP_12, { "CF-Connecting-IP": "2001:db8:1:2::99" }), counted);
  await worker.fetch(get(ZIP_12, { "CF-Connecting-IP": "198.51.100.1" }), counted);

  assert.deepEqual(counted.points.map((point) => point.blobs[2]), ["ours", "ours", "server"]);
});

test("our own check after publishing is counted apart", async () => {
  const counted = env();
  await worker.fetch(get(ZIP_12, { "User-Agent": "curl/8.7.1", "X-JellyMold-Check": "release" }), counted);

  assert.deepEqual(counted.points[0].blobs, ["0.9.0", "other", "check"]);
});

test("who is downloading: a Jellyfin version, a browser, or other", () => {
  assert.equal(downloader("Jellyfin-Server/10.10.7"), "10.10.7");
  assert.equal(downloader("Jellyfin-Server/12.1.0"), "12.1.0");
  assert.equal(downloader("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15"), "browser");
  assert.equal(downloader("curl/8.7.1"), "other");
  assert.equal(downloader(null), "other");
  assert.equal(downloader("Jellyfin-Server/a very long made-up version"), "other");
});

test("a HEAD request is sent on but not counted", async () => {
  const counted = env();
  const response = await worker.fetch(new Request(ZIP_12, { method: "HEAD" }), counted);

  assert.equal(response.status, 302);
  assert.equal(response.headers.get("Location"), `${GITHUB}/v0.9.0/jellymold-companion_12.0.9.0.zip`);
  assert.deepEqual(counted.points, []);
});

test("anything but one of our zips is not found, and sends nobody anywhere", async () => {
  for (const path of [
    "/",
    "/releases/download/v0.9.0/jellymold-companion_12.0.9.0.zip.md5",
    "/releases/download/v0.9.0/jellymold-companion_12.0.8.0.zip", // the release and the file disagree
    "/releases/download/v0.9.0/jellymold-companion_11.0.9.0.zip",
    "/releases/download/v0.9.0/other-plugin_12.0.9.0.zip",
    "/releases/download/v0.9.0/../../../../evil/jellymold-companion_12.0.9.0.zip",
    "/releases/download/v0.9.0/jellymold-companion_12.0.9.0.zip/https://evil.example",
  ]) {
    const counted = env();
    const response = await worker.fetch(get(BASE + path), counted);
    assert.equal(response.status, 404, path);
    assert.equal(response.headers.get("Location"), null, path);
    assert.deepEqual(counted.points, [], path);
  }
});

test("a query string changes nothing", async () => {
  const counted = env();
  const response = await worker.fetch(get(`${ZIP_12}?next=https://evil.example`), counted);

  assert.equal(response.headers.get("Location"), `${GITHUB}/v0.9.0/jellymold-companion_12.0.9.0.zip`);
});

test("other methods are refused", async () => {
  const counted = env();
  const response = await worker.fetch(new Request(ZIP_12, { method: "POST", body: "x" }), counted);

  assert.equal(response.status, 405);
  assert.deepEqual(counted.points, []);
});

test("a download goes ahead even if it cannot be counted", async () => {
  const broken = { DOWNLOADS: { writeDataPoint: () => { throw new Error("Analytics Engine is down"); } } };
  const response = await worker.fetch(get(ZIP_12), broken);

  assert.equal(response.status, 302);
});

test("answer() alone: the plan for a request, without the Worker", () => {
  assert.deepEqual(answer(get(ZIP_12)).point.blobs, ["0.9.0", "10.10.7", "server"]);
  assert.equal(answer(get(`${BASE}/nothing`)).status, 404);
});

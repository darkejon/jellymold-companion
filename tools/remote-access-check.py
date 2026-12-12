#!/usr/bin/env python3
"""
Checks GET /JellyMold/v1/RemoteAccess (design §19 decision 33) on a running server: that it needs a sign-in, its shape,
that an ordinary person gets what an admin gets, and that what it says agrees with Jellyfin's own network settings (an
admin's /System/Configuration/network) and with the address Jellyfin gives for itself.

    JELLYFIN_TOKEN=… [JELLYFIN_VIEWER_TOKEN=…] tools/remote-access-check.py --server http://localhost:8097 [--write] [--toggle-remote]
    JELLYFIN_USER=… JELLYFIN_PASSWORD=… tools/remote-access-check.py                 signs in, and out again, itself

Without --write it only reads. --write also changes settings that affect nobody, sees each reported, and puts every
network setting back exactly as it was: published addresses for clients outside the LAN and for the Tailscale range
(never for the LAN, whose clients might keep one), a block list of a documentation network (203.0.113.0/24), and LAN
networks that are the LAN Jellyfin already had plus the Tailscale range. --toggle-remote also turns remote connections
off and on again, which refuses anyone outside the LAN for those seconds: for the Docker test server. Needs an admin's
token. Tokens come from the environment, never arguments, and are never printed. Standard library only.
"""
import argparse
import ipaddress
import json
import os
import sys
import urllib.error
import urllib.parse
import urllib.request

parser = argparse.ArgumentParser()
parser.add_argument("--server", default=os.environ.get("JELLYFIN_URL", "http://localhost:8096"))
parser.add_argument("--write", action="store_true", help="change harmless network settings, see them reported, put them back")
parser.add_argument("--toggle-remote", action="store_true", help="also turn remote connections off and on again")
args = parser.parse_args()
SERVER = args.server.rstrip("/")
CLIENT = 'MediaBrowser Client="JellyMold Companion Check", Device="Claude", DeviceId="jmc-remote-access-check", Version="0.0.1"'
PRIVATE = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16"]

failures = []


def call(method, path, body=None, token=None):
    header = CLIENT + (f', Token="{token}"' if token else "")
    data = json.dumps(body).encode() if body is not None else None
    request = urllib.request.Request(SERVER + path, data=data, method=method,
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


def cidr(text):
    """A network as Companion writes one: an address alone is itself, host bits are dropped."""
    return str(ipaddress.ip_network(text.strip(), strict=False))


def expected_lan(config):
    named = []
    for entry in config.get("LocalNetworkSubnets") or []:
        if entry.strip().startswith("!"):
            continue
        try:
            named.append(cidr(entry))
        except ValueError:
            pass
    if named:
        return list(dict.fromkeys(named))
    return (PRIVATE if config.get("EnableIPv4", True) else []) + (["fec0::/10", "fc00::/7"] if config.get("EnableIPv6") else [])


def expected_filter(config):
    entries = config.get("RemoteIPFilter") or []
    readable = []
    for entry in entries:
        try:
            readable.append(cidr(entry))
        except ValueError:
            pass
    if not entries or not entries[0].strip() or not readable:
        return None
    return "block" if config.get("IsRemoteIPFilterBlacklist") else "allow"


def compare(answer, config, why):
    check(f"remote connections are as Jellyfin has them{why}", answer["RemoteAccessEnabled"] == config["EnableRemoteAccess"],
          f"{answer['RemoteAccessEnabled']} against {config['EnableRemoteAccess']}")
    check(f"the LAN networks are Jellyfin's{why}", answer["LanNetworks"] == expected_lan(config),
          f"{answer['LanNetworks']} against {expected_lan(config)}")
    check(f"the address filter is Jellyfin's{why}", answer.get("RemoteAddressFilter") == expected_filter(config),
          f"{answer.get('RemoteAddressFilter')} against {expected_filter(config)}")
    check(f"the base URL is Jellyfin's{why}", (answer.get("BaseUrl") or "") == (config.get("BaseUrl") or ""),
          f"{answer.get('BaseUrl')!r} against {config.get('BaseUrl')!r}")


def read(token):
    status, answer = call("GET", "/JellyMold/v1/RemoteAccess", token=token)
    if status != 200 or not isinstance(answer, dict):
        sys.exit(f"GET /RemoteAccess answered {status}: {answer}")
    return answer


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

original = None
try:
    me = call("GET", "/Users/Me", token=token)[1]
    _, info = call("GET", "/JellyMold/v1/Info", token=token)
    print(f"{SERVER}, as {me['Name']}: plugin {info['PluginVersion']} on Jellyfin {info['Server']['Version']}")
    check("/Info lists remoteAccess", "remoteAccess" in info["Features"])
    check("it needs a sign-in", call("GET", "/JellyMold/v1/RemoteAccess")[0] == 401)

    answer = read(token)
    print("  " + json.dumps(answer, indent=2).replace("\n", "\n  "))
    check("its shape", isinstance(answer.get("RemoteAccessEnabled"), bool) and isinstance(answer.get("InContainer"), bool)
          and isinstance(answer.get("LanNetworks"), list) and isinstance(answer.get("PublishedAddresses"), list)
          and isinstance(answer.get("LocalNetworks"), list)
          and all(set(n) == {"Network", "Address", "Interface"} for n in answer["LocalNetworks"])
          and all(set(p) == {"For", "Address"} for p in answer["PublishedAddresses"])
          and answer.get("RemoteAddressFilter") in (None, "allow", "block")
          and (answer.get("Tailscale") is None or (isinstance(answer["Tailscale"].get("Address"), str)
                                                   and isinstance(answer["Tailscale"].get("Userspace"), bool))))
    check("each local network holds its address", all(
        ipaddress.ip_address(n["Address"]) in ipaddress.ip_network(n["Network"]) for n in answer["LocalNetworks"]))
    check("no local network is loopback, link-local or Tailscale's", not any(
        ipaddress.ip_address(n["Address"]).is_loopback or ipaddress.ip_address(n["Address"]).is_link_local
        or ipaddress.ip_address(n["Address"]) in ipaddress.ip_network("100.64.0.0/10") for n in answer["LocalNetworks"]))

    public = call("GET", "/System/Info/Public")[1]
    host = urllib.parse.urlsplit(public.get("LocalAddress") or "").hostname or ""
    try:
        own = ipaddress.ip_address(host)
    except ValueError:
        own = None
    if own is not None and not own.is_loopback:
        check(f"Jellyfin's own address, {host}, is among them", host in [n["Address"] for n in answer["LocalNetworks"]])
    else:
        print(f"  (Jellyfin gives its own address as {public.get('LocalAddress')} to this caller: not compared)")

    status, config = call("GET", "/System/Configuration/network", token=token)
    if status != 200:
        sys.exit(f"Jellyfin's network settings need an admin's token ({status}).")
    compare(answer, config, "")
    # One published address for all, with none in the settings or other ones there, was given at startup
    # (JELLYFIN_PublishedServerUrl, --published-server-url), which Jellyfin uses in place of the settings' own.
    startup = [p["For"] for p in answer["PublishedAddresses"]] == ["all"] and not any(
        e.split("=")[0].lower() == "all" for e in config.get("PublishedServerUriBySubnet") or [])
    if startup:
        print(f"  (published at startup, for all: {answer['PublishedAddresses'][0]['Address']})")
    elif not config.get("PublishedServerUriBySubnet"):
        check("no published address, as Jellyfin has none", answer["PublishedAddresses"] == [])

    viewer = os.environ.get("JELLYFIN_VIEWER_TOKEN")
    if viewer:
        check("an ordinary person gets what an admin gets", read(viewer) == read(token))

    if args.write:
        original = config
        lan = expected_lan(config)
        trial = dict(config)
        trial["PublishedServerUriBySubnet"] = ["external=https://companion-check.invalid/", "100.64.0.0/10=http://companion-check-tailnet:8096"]
        trial["RemoteIPFilter"] = ["203.0.113.0/24"]
        trial["IsRemoteIPFilterBlacklist"] = True
        trial["LocalNetworkSubnets"] = lan + ["100.64.0.0/10"]
        status, _ = call("POST", "/System/Configuration/network", trial, token=token)
        check("Jellyfin takes the trial settings", status in (200, 204), str(status))
        after = read(token)
        compare(after, trial, ", changed")
        check("the published addresses, changed", after["PublishedAddresses"] == (answer["PublishedAddresses"] if startup else [
            {"For": "external", "Address": "https://companion-check.invalid"},
            {"For": "100.64.0.0/10", "Address": "http://companion-check-tailnet:8096"}]), json.dumps(after["PublishedAddresses"]))

        if args.toggle_remote:
            trial["EnableRemoteAccess"] = not config["EnableRemoteAccess"]
            status, _ = call("POST", "/System/Configuration/network", trial, token=token)
            check("remote connections, switched", status in (200, 204) and read(token)["RemoteAccessEnabled"] == trial["EnableRemoteAccess"])

        status, _ = call("POST", "/System/Configuration/network", original, token=token)
        restored = call("GET", "/System/Configuration/network", token=token)[1]
        check("every network setting is back as it was", status in (200, 204) and restored == original)
        original = None
        compare(read(token), restored, ", put back")
        check("and so are the published addresses", read(token)["PublishedAddresses"] == answer["PublishedAddresses"])
finally:
    if original is not None:
        call("POST", "/System/Configuration/network", original, token=token)
        print("  (network settings put back after a failure)")
    if signed_in:
        call("POST", "/Sessions/Logout", token=token)

print("All good." if not failures else f"{len(failures)} failed: {failures}")
sys.exit(1 if failures else 0)

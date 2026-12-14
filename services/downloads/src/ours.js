// Whether a download came from one of our own servers — the home network (JRDisk, the Mac mini's test Jellyfin)
// or the demo server — so the counts can leave it out. A JavaScript copy of ours.ts in the Virtue Apps download
// Workers (FrameGrab, hostlocal, Pasty), addresses only: Jellyfin servers send no cookies.
//
// OWNER_ADDRESSES is a secret: IPs and CIDR ranges, comma-separated. The request's address is compared here and
// dropped; it is never written anywhere. It is set on all four Workers at once, from the home network, by
// `npm run owner-addresses` in Pasty's downloads folder (Virtue Apps/Projects/Pasty/downloads); run it again when the
// home connection's address changes.

/** Whether `address` falls in any of the comma-separated addresses and CIDR ranges. */
export function inAnyRange(address, ranges) {
  const ip = parse(address);
  if (!ip || !ranges) {
    return false;
  }
  return ranges.split(",").some((entry) => {
    const [base, length] = entry.trim().split("/");
    const range = parse(base ?? "");
    if (!range || range.size !== ip.size) {
      return false;
    }
    const prefix = length === undefined ? range.size : Number(length);
    if (!Number.isInteger(prefix) || prefix < 0 || prefix > range.size) {
      return false;
    }
    const shift = BigInt(range.size - prefix);
    return ip.bits >> shift === range.bits >> shift;
  });
}

/** An IPv4 or IPv6 address as a number and its width in bits. */
function parse(text) {
  if (!text) {
    return null;
  }
  if (text.includes(".") && !text.includes(":")) {
    const parts = text.split(".").map(Number);
    if (parts.length !== 4 || parts.some((part) => !Number.isInteger(part) || part < 0 || part > 255)) {
      return null;
    }
    return { bits: parts.reduce((sum, part) => (sum << 8n) + BigInt(part), 0n), size: 32 };
  }
  const halves = text.toLowerCase().split("::");
  if (halves.length > 2) {
    return null;
  }
  const head = halves[0] ? halves[0].split(":") : [];
  const tail = halves.length === 2 && halves[1] ? halves[1].split(":") : [];
  const missing = 8 - head.length - tail.length;
  if ((halves.length === 2 && missing < 1) || (halves.length === 1 && missing !== 0)) {
    return null;
  }
  const groups = [...head, ...Array(halves.length === 2 ? missing : 0).fill("0"), ...tail];
  if (groups.some((group) => !/^[0-9a-f]{1,4}$/.test(group))) {
    return null;
  }
  return { bits: groups.reduce((sum, group) => (sum << 16n) + BigInt(parseInt(group, 16)), 0n), size: 128 };
}

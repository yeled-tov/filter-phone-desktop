// Small pure helpers shared by the offscreen document, the background script and the unit tests.

/** Can the FilterPhone server fetch this picture itself? Only plain web addresses with a public name. */
export function publicPicture(url) {
  if (!/^https?:\/\//i.test(url) || url.length > 4000) {
    return false;
  }
  let u;
  try {
    u = new URL(url);
  } catch {
    return false;
  }
  if (u.username || u.password || !publicHost(u.hostname)) {
    return false;
  }
  return !/\.svgz?$/i.test(u.pathname); // vector drawings are read here (they are text, not photos)
}

/** A name on the public internet: not localhost, not an IP address, not a name inside the home or office network. */
export function publicHost(host) {
  const h = String(host || "").toLowerCase().replace(/\.$/, "");
  if (!h.includes(".") || h.startsWith("[") || /^[\d.]+$/.test(h)) {
    return false;
  }
  return !/\.(local|localhost|internal|lan|home|corp|test|invalid|example|arpa)$/.test(h);
}

/** Reads a stream of JSON lines: feed(text) calls onLine for every complete line. */
export class JsonLines {
  constructor(onLine) {
    this.onLine = onLine;
    this.rest = "";
  }

  feed(text) {
    const parts = (this.rest + text).split("\n");
    this.rest = parts.pop();
    for (const line of parts) {
      if (line.trim()) {
        this.onLine(JSON.parse(line));
      }
    }
  }
}

/** A short key for an address (two 53-bit hashes): what is kept on disk is not the address itself. */
export function urlKey(url) {
  const hash = (seed) => {
    let a = 0xdeadbeef ^ seed;
    let b = 0x41c6ce57 ^ seed;
    for (let i = 0; i < url.length; i++) {
      const c = url.charCodeAt(i);
      a = Math.imul(a ^ c, 2654435761);
      b = Math.imul(b ^ c, 1597334677);
    }
    a = Math.imul(a ^ (a >>> 16), 2246822507) ^ Math.imul(b ^ (b >>> 13), 3266489909);
    b = Math.imul(b ^ (b >>> 16), 2246822507) ^ Math.imul(a ^ (a >>> 13), 3266489909);
    return (4294967296 * (2097151 & b) + (a >>> 0)).toString(36);
  };
  return hash(1) + hash(7);
}

/** A vector drawing is clean unless a photo is placed inside it. */
export function svgHasPhoto(text) {
  return /<(image|feImage|foreignObject)\b/i.test(text);
}

/**
 * Stops asking a server that does not answer: after a few failures in a row nothing is sent for a while (longer
 * each time), then one request tries again. Meanwhile this computer checks the pictures itself.
 */
export class Breaker {
  constructor({ failures = 3, base = 5_000, max = 60_000, now = () => performance.now() } = {}) {
    Object.assign(this, { limit: failures, base, max, now, failed: 0, opened: 0, until: 0 });
  }

  get closed() {
    return this.now() >= this.until;
  }

  ok() {
    this.failed = 0;
    this.opened = 0;
    this.until = 0;
  }

  fail() {
    this.failed++;
    if (this.failed >= this.limit || this.opened > 0) {
      this.until = this.now() + Math.min(this.max, this.base * 2 ** this.opened);
      this.opened++;
      this.failed = 0;
    }
  }
}

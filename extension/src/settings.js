// The settings of this computer. Two sources with the same fields: what FilterPhone Desktop wrote as Chrome
// policy (chrome.storage.managed; Chrome re-reads it every few minutes) and what the server answered to the
// extension itself (seconds after a change in the dashboard). The newer one counts.

export const DEFAULTS = Object.freeze({
  paused: false,
  level: 1,
  images: "filter", // filter | hide (no pictures at all)
  video: "filter", // filter | allow | block
  web: "", // browsing level: "" open | essential | clean | shopping
  shorts: "allow", // YouTube Shorts: allow | block
  googleImages: "allow", // picture search: allow | block
  youtube: "allow", // allow | filtered (approved channels only) | block
});

const CHOICES = {
  images: ["filter", "hide"],
  video: ["filter", "allow", "block"],
  web: ["", "essential", "clean", "shopping"],
  shorts: ["allow", "block"],
  googleImages: ["allow", "block"],
  youtube: ["allow", "filtered", "block"],
};

export const LIVE_FRESH_MS = 20 * 60_000; // an answer older than this no longer overrides the policy

function clean(source) {
  const out = {};
  if (typeof source?.paused === "boolean") {
    out.paused = source.paused;
  }
  if (Number.isInteger(source?.level) && source.level >= 0 && source.level <= 3) {
    out.level = source.level;
  }
  for (const [key, allowed] of Object.entries(CHOICES)) {
    if (allowed.includes(source?.[key])) {
      out[key] = source[key];
    }
  }
  return out;
}

/** What is enforced now. [live] is { at, config } — the server's last answer — or null. */
export function effective(managed, live, now = Date.now()) {
  const out = { ...DEFAULTS, ...clean(managed) };
  if (live?.config && now - live.at < LIVE_FRESH_MS) {
    Object.assign(out, clean(live.config));
    if (out.paused && live.config.pausedUntil && live.config.pausedUntil * 1000 <= now) {
      out.paused = false; // the pause ended by itself
    }
  }
  return out;
}

/** Where the extension asks: { server, token }, or null when the computer was not set up for it. */
export function serverOf(managed) {
  const { server, token } = managed ?? {};
  return typeof server === "string" && /^https?:\/\/[^/]+$/.test(server) && typeof token === "string" && token ? { server, token } : null;
}

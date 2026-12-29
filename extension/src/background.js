// The background of the extension: keeps the settings of this computer fresh (Chrome policy from FilterPhone
// Desktop, and the server's answer — a change in the dashboard is here within seconds), keeps the picture desk
// (offscreen.js) running, and decides whether a site is open at this computer's browsing level.

import { publicHost } from "./shared.js";
import { effective, serverOf } from "./settings.js";

const OFFSCREEN = "offscreen.html";
const SITE_OPEN_MS = 6 * 3_600_000;
const SITE_BLOCKED_MS = 60_000;
const YOUTUBE = "fp-youtube";
const YOUTUBE_SITES = ["*://*.youtube.com/*", "*://*.youtube-nocookie.com/*"];
const YOUTUBE_FRESH_MS = 10 * 60_000;
// Tests only: settings in place of the Chrome policy, which a test browser cannot be given.
const TEST_POLICY = null;

// ------------------------------------------------------------------ settings

const policy = async () => TEST_POLICY ?? (await chrome.storage.managed.get(null).catch(() => ({})));

/** The settings in force; written to storage.local when they change (every page listens there). */
async function update(live) {
  const managed = await policy();
  const stored = await chrome.storage.local.get(["live", "config"]);
  const config = effective(managed, live ?? stored.live);
  const changed = JSON.stringify(config) !== JSON.stringify(stored.config);
  if (live || changed) {
    // The picture desk first: the pages ask again the moment they see the new settings, and must be answered by them.
    await chrome.runtime.sendMessage({ type: "fp:settings", settings: await deskSettings(live ?? stored.live) }).catch(() => {});
    await chrome.storage.local.set({ ...(live ? { live } : {}), ...(changed ? { config } : {}) });
  }
  youtube(config).catch(() => {});
  return config;
}

/** For the picture desk: the level, and where to ask. */
async function deskSettings(live) {
  const managed = await policy();
  const { level } = effective(managed, live);
  return { level, server: serverOf(managed), rev: live?.config?.rev ?? "" };
}

async function call(path, body) {
  const at = serverOf(await policy());
  if (!at) {
    return null;
  }
  const response = await fetch(at.server + path, {
    method: body ? "POST" : "GET",
    headers: { authorization: `Bearer ${at.token}`, ...(body ? { "content-type": "application/json" } : {}) },
    body: body ? JSON.stringify(body) : undefined,
    credentials: "omit",
    cache: "no-store",
    signal: AbortSignal.timeout(body ? 45_000 : 8_000),
  });
  if (!response.ok) {
    throw new Error(`HTTP ${response.status}`);
  }
  return response.json();
}

let refreshing = null;
function refresh() {
  refreshing ??= call("/v1/pc/config")
    .then((config) => update(config ? { at: Date.now(), config } : undefined), () => update())
    .finally(() => (refreshing = null));
  return refreshing;
}

// ------------------------------------------------------------------ the picture desk

let creating = null;
async function ensureDesk() {
  if (await chrome.offscreen.hasDocument()) {
    return;
  }
  creating ??= chrome.offscreen
    .createDocument({ url: OFFSCREEN, reasons: ["WORKERS"], justification: "Checks the pictures of the page for FilterPhone." })
    .finally(() => (creating = null));
  await creating;
}

/** Until the desk listens (it may still be loading right after it was created). */
async function deskReady() {
  await ensureDesk();
  for (let i = 0; i < 100; i++) {
    const pong = await chrome.runtime.sendMessage({ type: "fp:ping" }).catch(() => null);
    if (pong?.ready) {
      return true;
    }
    await new Promise((r) => setTimeout(r, 50));
  }
  return false;
}

// ------------------------------------------------------------------ YouTube with approved channels only

let turn = Promise.resolve();
/** The filter inside YouTube's pages is there only on computers that use it; returns { channels } or null. */
function youtube(config) {
  const next = turn.then(async () => {
    const on = !config.paused && config.youtube === "filtered";
    const there = (await chrome.scripting.getRegisteredContentScripts({ ids: [YOUTUBE] })).length > 0;
    if (on && !there) {
      await chrome.scripting.registerContentScripts([{
        id: YOUTUBE, matches: YOUTUBE_SITES, js: ["youtube.js"], world: "MAIN", runAt: "document_start", allFrames: true,
        matchOriginAsFallback: true,
      }]);
    } else if (!on && there) {
      await chrome.scripting.unregisterContentScripts({ ids: [YOUTUBE] });
    }
    return on ? channels() : null;
  });
  turn = next.catch(() => {});
  return next;
}

/** The approved channels: kept on this computer, asked again every ten minutes and when the settings change. */
async function channels() {
  const { youtube: kept, live } = await chrome.storage.local.get(["youtube", "live"]);
  const rev = live?.config?.rev ?? "";
  if (kept && kept.settings === rev && Date.now() - kept.at < YOUTUBE_FRESH_MS) {
    return kept;
  }
  const answer = await call(`/v1/pc/youtube?rev=${encodeURIComponent(kept?.rev ?? "")}`).catch(() => null);
  if (!answer?.rev) {
    return kept ?? null; // no connection: the channels known so far
  }
  const list = { channels: answer.channels ?? kept?.channels ?? [], rev: answer.rev, settings: rev, at: Date.now() };
  await chrome.storage.local.set({ youtube: list });
  return list;
}

// ------------------------------------------------------------------ browsing levels

/** { state: open | checking | blocked | offline, reason?, can_request? } for a site at this computer's level. */
async function site(host) {
  const { live, config } = await chrome.storage.local.get(["live", "config"]);
  if (config?.youtube === "filtered" && /(^|\.)youtube(-nocookie)?\.com$/.test(host)) {
    return { state: "open" }; // approved channels only: chosen on its own, whatever the browsing level is
  }
  const rev = `${config?.web}:${live?.config?.rev ?? ""}`;
  const key = `site:${host}`;
  const { [key]: saved } = await chrome.storage.session.get(key);
  if (saved && saved.rev === rev && Date.now() < saved.until) {
    return saved.answer;
  }
  let answer;
  try {
    answer = await call("/v1/pc/site", { host });
  } catch {
    return { state: "offline" };
  }
  if (answer?.state === "open" || answer?.state === "blocked") {
    const until = Date.now() + (answer.state === "open" ? SITE_OPEN_MS : SITE_BLOCKED_MS);
    await chrome.storage.session.set({ [key]: { rev, until, answer } });
  }
  return answer ?? { state: "open" };
}

function blockedPage(params) {
  return `${chrome.runtime.getURL("blocked.html")}#${new URLSearchParams(params)}`;
}

// ------------------------------------------------------------------ messages

const HANDLERS = {
  "fp:wake": () => deskReady(),
  "fp:settings?": async () => deskSettings((await chrome.storage.local.get("live")).live),
  "fp:refresh": () => refresh(),
  "fp:site": ({ host }) => (publicHost(host) ? site(host) : { state: "open" }),
  "fp:block": async ({ why, url, reason, ask, channel, name }, sender) => {
    if (sender.tab && sender.frameId === 0) {
      const more = channel ? { channel, name: name ?? "" } : {};
      await chrome.tabs.update(sender.tab.id, { url: blockedPage({ why, url: url ?? "", reason: reason ?? "", ask: ask ? "1" : "", ...more }) });
    }
  },
  "fp:youtube": async () => {
    const list = await youtube(effective(await policy(), (await chrome.storage.local.get("live")).live));
    return list && { channels: list.channels };
  },
  "fp:channels": () => chrome.tabs.create({ url: chrome.runtime.getURL("channels.html") }).then(() => true),
  "fp:channel-request": async ({ channel, name, note }) =>
    (await call("/v1/pc/youtube/request", { channel_id: channel ?? "", name: name ?? "", note }).catch(() => null)) ?? { result: "offline" },
  "fp:request": async ({ host, note }) => {
    const answer = await call("/v1/pc/site/request", { host, note }).catch(() => ({ result: "offline" }));
    await chrome.storage.session.remove(`site:${host}`);
    return answer ?? { result: "offline" };
  },
  "fp:status": async () => {
    const at = serverOf(await policy());
    const { config, live } = await chrome.storage.local.get(["config", "live"]);
    const desk = await chrome.runtime.sendMessage({ type: "fp:stats" }).catch(() => null);
    return { version: chrome.runtime.getManifest().version, config, managed: Boolean(at), liveAt: live?.at ?? 0, desk };
  },
};

chrome.runtime.onMessage.addListener((message, sender, reply) => {
  const handler = HANDLERS[message?.type];
  if (!handler || sender.id !== chrome.runtime.id) {
    return false;
  }
  Promise.resolve(handler(message, sender)).then((r) => reply(r ?? null), () => reply(null));
  return true;
});

chrome.storage.onChanged.addListener((_changes, area) => {
  if (area === "managed") {
    update().then(() => refresh());
  }
});
chrome.alarms.onAlarm.addListener(() => {
  ensureDesk().catch(() => {});
  refresh();
});
chrome.alarms.get("fp").then((a) => a ?? chrome.alarms.create("fp", { periodInMinutes: 1 }));

/**
 * Pages that were already open when the extension was installed or updated are filtered too, without a reload; only
 * YouTube, when it is open for approved channels alone, has to load again.
 */
chrome.runtime.onInstalled.addListener(async () => {
  if ((await update()).youtube === "filtered") {
    for (const tab of await chrome.tabs.query({ url: YOUTUBE_SITES })) {
      chrome.tabs.reload(tab.id).catch(() => {});
    }
  }
  const [{ js, css }] = chrome.runtime.getManifest().content_scripts;
  for (const tab of await chrome.tabs.query({ url: ["http://*/*", "https://*/*"] })) {
    const target = { tabId: tab.id, allFrames: true };
    chrome.scripting.insertCSS({ target, files: css }).catch(() => {});
    chrome.scripting.executeScript({ target, files: js, injectImmediately: true }).catch(() => {});
  }
});
chrome.runtime.onStartup.addListener(() => {}); // so the background, and with it the desk, starts with Chrome

ensureDesk().catch(() => {});
refresh();
globalThis.fpRefresh = refresh; // for the tests

// Runs on YouTube's pages and embedded players, next to the page itself: brings the approved channels to youtube.js
// (which filters YouTube's data inside the page), makes sure it is there before anything is shown, opens the block
// page for a channel that is not approved, and offers the list of approved channels.

(() => {
  const fp = globalThis.__filterPhone;
  if (!fp || fp.youtube) {
    return;
  }
  fp.youtube = true;
  const TOP = window === window.top;
  const html = () => document.documentElement;
  const send = (message) => chrome.runtime.sendMessage(message).catch(() => null);
  const say = (name, detail) => window.dispatchEvent(new CustomEvent(name, { detail: detail && JSON.stringify(detail) }));
  const AGAIN = "fp-yt-again";

  let here = false; // is youtube.js in this page
  window.addEventListener("fp-yt-here", () => (here = true));
  const inside = () => {
    here = false;
    say("fp-yt-ask");
    return here;
  };

  const hold = (on) => html()?.toggleAttribute("data-fp-yt-hold", on);
  const block = (why, more = {}) => send({ type: "fp:block", why, url: location.href, ...more });
  const modeOf = (config) => (config.paused ? "allow" : (config.youtube ?? "allow"));

  function reloadOnce() {
    let last = 0;
    try {
      last = Number(sessionStorage.getItem(AGAIN));
      sessionStorage.setItem(AGAIN, String(Date.now()));
    } catch {
      // no storage in this frame: below, as if it had been reloaded
      last = Date.now();
    }
    if (Date.now() - last > 15_000) {
      location.reload();
    } else if (TOP) {
      block("offline");
    }
  }

  let mode = "";
  async function apply(config, list) {
    const before = mode;
    mode = modeOf(config);
    html()?.toggleAttribute("data-fp-yt", mode === "filtered");
    if (mode === "block") {
      hold(true);
      if (TOP) {
        window.stop();
        block("youtube-off");
      }
      return;
    }
    if (mode !== "filtered") {
      if (inside()) {
        say("fp-yt-list", { open: true });
      }
      hold(false);
      return;
    }
    if (before === "allow") {
      hold(true); // what is on the page now was not filtered
      location.reload();
      return;
    }
    if (!inside()) {
      hold(true); // the page was opened before the filter was there: once more, with it
      if (await send({ type: "fp:youtube" })) {
        reloadOnce();
      } else if (TOP) {
        block("offline");
      }
      return;
    }
    const channels = list?.channels ?? (await send({ type: "fp:youtube" }))?.channels;
    if (mode !== "filtered") {
      return;
    }
    if (!channels) {
      hold(true);
      if (TOP) {
        block("offline");
      }
      return;
    }
    say("fp-yt-list", { ids: channels.map((c) => c.id), audio: channels.filter((c) => c.audio).map((c) => c.id) });
    hold(false);
    corner(channels);
  }

  window.addEventListener("fp-yt-closed", (event) => {
    if (TOP && mode === "filtered") {
      const { channel, name, url } = JSON.parse(event.detail);
      block("youtube", { url, channel, name });
    }
  });

  // ---------------------------------------------------------------- the button, and the card of an empty page

  const STYLE = `
    :host { all: initial; }
    * { box-sizing: border-box; font-family: "Segoe UI", Arial, sans-serif; }
    button, a { border: 0; border-radius: 999px; padding: 9px 16px; font-size: 14px; font-weight: 600; line-height: 1.3; cursor: pointer; text-decoration: none; }
    :is(button, a):focus-visible { outline: 3px solid #9cc3f7; outline-offset: 2px; }
    .corner { position: fixed; inset: auto auto 16px 16px; z-index: 2100; direction: rtl; background: #123b5d; color: #fff;
      box-shadow: 0 6px 18px rgb(18 59 93 / 28%); }
    .corner:hover, .main:hover { background: #0b78bd; }
    section { position: fixed; inset: 128px 0 auto; margin: 0 auto; width: min(620px, calc(100vw - 48px)); max-height: calc(100vh - 220px);
      overflow: auto; z-index: 1900; direction: rtl; text-align: center; background: #fff; color: #14212c; border-radius: 22px; padding: 26px;
      box-shadow: 0 10px 34px rgb(18 59 93 / 16%); }
    section[hidden] { display: none; }
    h2 { margin: 0 0 6px; font-size: 20px; line-height: 1.35; color: #123b5d; }
    p { margin: 0 0 16px; font-size: 15px; line-height: 1.6; color: #4a5a68; }
    nav { display: flex; flex-wrap: wrap; gap: 8px; justify-content: center; margin-bottom: 18px; }
    a { background: #e1effa; color: #0b4a78; }
    a:hover { background: #cbe4f7; }
    .main { background: #123b5d; color: #fff; }`;

  const make = (tag, text, className) => Object.assign(document.createElement(tag), { textContent: text ?? "", className: className ?? "" });
  let channelsNow = [];
  let card = null;
  let found = null; // { page, kept }: what the search or the first page was left with

  function corner(channels) {
    channelsNow = channels;
    if (!TOP || card || location.pathname.startsWith("/embed/")) {
      return;
    }
    if (!document.body) {
      document.addEventListener("DOMContentLoaded", () => corner(channelsNow), { once: true });
      return;
    }
    const host = document.createElement("div");
    host.id = "fp-yt";
    const root = host.attachShadow({ mode: "closed" });
    const button = make("button", "הערוצים המאושרים", "corner");
    button.type = "button";
    button.onclick = () => send({ type: "fp:channels" });
    card = make("section");
    card.hidden = true;
    root.append(make("style", STYLE), button, card);
    document.body.append(host);
    draw();
  }

  /** Channels whose name has a word of the search; on the first page a few of them, others every day. */
  function suggestions() {
    if (location.pathname === "/results") {
      const words = (new URLSearchParams(location.search).get("search_query") ?? "").toLowerCase().split(/\s+/).filter((w) => w.length > 2);
      const hits = (c) => words.filter((w) => c.name.toLowerCase().includes(w)).length;
      return channelsNow.map((c) => [hits(c), c]).filter(([n]) => n > 0).sort((a, b) => b[0] - a[0]).slice(0, 12).map(([, c]) => c);
    }
    const from = (Math.floor(Date.now() / 86_400_000) * 12) % Math.max(1, channelsNow.length);
    return [...channelsNow, ...channelsNow].slice(from, from + Math.min(12, channelsNow.length));
  }

  function draw() {
    const here = mode === "filtered" && found?.page === location.pathname && found.kept === 0;
    if (!card || (card.hidden = !here)) {
      return;
    }
    const search = found.page === "/results";
    const links = suggestions();
    const nav = make("nav");
    nav.append(...links.map((c) => Object.assign(make("a", c.name), { href: `/channel/${c.id}`, dir: "auto" })));
    const all = make("button", "לכל הערוצים המאושרים", "main");
    all.type = "button";
    all.onclick = () => send({ type: "fp:channels" });
    card.replaceChildren(
      make("h2", search ? "אין לחיפוש הזה תוצאות מערוצים מאושרים" : "יוטיוב מסונן"),
      make("p", !search ? "פתוחים כאן רק הערוצים המאושרים. אפשר לחפש, או להיכנס ישר לערוץ:" : links.length ? "אולי אחד מהערוצים המאושרים האלה:" : "אפשר לנסות מילים אחרות, או לבחור ערוץ מהרשימה."),
      ...(links.length ? [nav] : []), all,
    );
  }

  window.addEventListener("fp-yt-count", (event) => {
    const { page, kept, more } = JSON.parse(event.detail);
    found = { page, kept: more && found?.page === page ? found.kept + kept : kept };
    draw();
  });
  window.addEventListener("yt-navigate-finish", draw, true);

  const read = () => chrome.storage.local.get(["config", "youtube"]).then(({ config, youtube }) => config && apply(config, youtube));
  read();
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === "local" && (changes.youtube || (changes.config && modeOf(changes.config.newValue ?? {}) !== mode))) {
      read();
    }
  });
})();

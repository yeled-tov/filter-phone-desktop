// Runs inside YouTube's own page (and its embedded players), before YouTube does, on computers where YouTube is open
// for approved channels only. YouTube gets its data in two ways: written in the page, and asked with fetch /
// XMLHttpRequest from /youtubei/v1/. Both pass here first. Until the approved channels are known nothing is handed
// over: YouTube then asks by itself, and that answer waits. The rules are in ytrules.js; ytgate.js (the extension's
// own world) brings the channels and opens the block page.

import { filterAnswer, pathKey, videoOf, withoutMore } from "./ytrules.js";

const API = /^\/youtubei\/v1\/([\w/]+)/;
const UNRELATED = /^(log_event|att\/|feedback|like\/|subscription\/|notification\/modify)/;
const TOP = window === window.top;
const { fetch: realFetch, Response: RealResponse, CustomEvent: RealEvent } = window;
const parse = JSON.parse.bind(JSON);
const write = JSON.stringify.bind(JSON);

let rules = null; // { open } or { ok, audio }; null: not known yet
let known;
const ready = new Promise((resolve) => (known = resolve));
const closed = new Map(); // video or path of a channel -> { channel, name }
const heard = new Map(); // video -> is it a channel without picture

const tell = (name, detail) => window.dispatchEvent(new RealEvent(name, { detail: detail && write(detail) }));

window.addEventListener("fp-yt-ask", () => tell("fp-yt-here"));
window.addEventListener("fp-yt-list", (event) => {
  const { open, ids, audio } = parse(event.detail);
  const [approved, quiet] = [new Set(ids), new Set(audio)];
  rules = open ? { open: true } : { ok: (id) => approved.has(id), audio: (id) => quiet.has(id) };
  known();
});

// ------------------------------------------------------------------ what is on the page now

let shown = "";
function look() {
  const video = videoOf(location.href);
  if (video && heard.has(video)) {
    // A channel that is allowed for listening only: the picture stays covered also when the player is minimized.
    document.documentElement?.toggleAttribute("data-fp-yt-listen", heard.get(video));
  }
  const stop = closed.get(video) ?? closed.get(pathKey(location.pathname));
  if (TOP && stop && shown !== location.href) {
    shown = location.href;
    tell("fp-yt-closed", { ...stop, url: location.href });
  }
}
window.addEventListener("pageshow", (event) => {
  if (event.persisted) {
    shown = ""; // "back" from the block page
    look();
  }
});
for (const name of ["yt-navigate-finish", "yt-page-data-updated", "popstate"]) {
  window.addEventListener(name, () => queueMicrotask(look), true);
}

const seen = {
  closed({ video, paths, channel, name }) {
    for (const key of video ? [video] : (paths ?? [])) {
      closed.set(key, { channel, name });
    }
    queueMicrotask(look);
  },
  open({ video, channel }) {
    closed.delete(video);
    heard.set(video, rules.audio(channel));
    queueMicrotask(look);
  },
  counted(kind, kept, more, data) {
    empty = kept > 0 ? 0 : more ? empty + 1 : 1;
    if (empty > 5) {
      withoutMore(data);
    }
    tell("fp-yt-count", { page: kind === "search" ? "/results" : "/", kept, more });
  },
};
let empty = 0; // answers in a row in which nothing is approved

const pass = (kind, data, asked) => (rules.open ? data : filterAnswer(kind, data, rules.ok, asked, seen));

/** The text of an answer, filtered. What cannot be read is not handed over. */
function passText(kind, text, asked) {
  if (rules.open || !text.trim()) {
    return text;
  }
  const guard = /^\)\]\}'[^\n]*\n?/.exec(text)?.[0] ?? "";
  try {
    return guard + write(pass(kind, parse(text.slice(guard.length)), asked));
  } catch {
    return kind === "player" ? write(pass("player", { streamingData: {} })) : "{}";
  }
}

// ------------------------------------------------------------------ the data written in the page

const pageKind = () => (pathKey(location.pathname) || location.pathname === "/" ? "browse" : location.pathname === "/results" ? "search" : "page");
for (const [name, kind] of [["ytInitialData", pageKind], ["ytInitialPlayerResponse", () => "player"], ["ytInitialReelWatchSequenceResponse", () => "reel"]]) {
  let raw;
  let done = false;
  Object.defineProperty(window, name, {
    configurable: false,
    enumerable: true,
    get() {
      if (raw === undefined || raw === null || !rules) {
        return raw === null ? null : undefined; // YouTube asks its server by itself when there is nothing here
      }
      if (!done) {
        done = true;
        raw = typeof raw === "string" ? passText(kind(), raw) : pass(kind(), raw);
      }
      return raw;
    },
    set(value) {
      raw = value;
      done = false;
    },
  });
}

// ------------------------------------------------------------------ what the page asks for

function endpoint(url) {
  try {
    const u = new URL(url, document.baseURI);
    const kind = /(^|\.)(youtube|youtube-nocookie|googleapis)\.com$/.test(u.hostname) ? API.exec(u.pathname)?.[1] : null;
    return kind && !UNRELATED.test(kind) ? kind : "";
  } catch {
    return "";
  }
}

/** What the page sent with the question (sometimes compressed), or null. */
async function sent(request) {
  try {
    const body = await request.arrayBuffer();
    const head = new Uint8Array(body, 0, Math.min(2, body.byteLength));
    const zipped = head[0] === 0x1f && head[1] === 0x8b;
    const text = zipped ? await new RealResponse(new Blob([body]).stream().pipeThrough(new DecompressionStream("gzip"))).text() : new TextDecoder().decode(body);
    return parse(text);
  } catch {
    return null;
  }
}

const readable = (body) => typeof body === "string" || body instanceof Blob || body instanceof ArrayBuffer || ArrayBuffer.isView(body);

window.fetch = function fetch(input, init) {
  const kind = rules?.open ? "" : endpoint(input instanceof Request ? input.url : input);
  if (!kind) {
    return realFetch.apply(this, arguments);
  }
  return (async () => {
    // Whose page it is about, and whether it is the next part of a list.
    let asked = null;
    if (kind === "browse" || kind === "search") {
      asked = readable(init?.body) ? sent(new RealResponse(init.body)) : input instanceof Request && !input.bodyUsed ? sent(input.clone()) : null;
    }
    const answer = await realFetch.call(window, input, init);
    const [text, question] = await Promise.all([answer.text(), asked, ready]);
    const { status, statusText, headers } = answer;
    const empty = status === 204 || status === 205 || status === 304;
    const out = new RealResponse(empty ? null : passText(kind, text, question), { status, statusText, headers });
    Object.defineProperty(out, "url", { value: answer.url });
    return out;
  })();
};

const { open } = XMLHttpRequest.prototype;
const texts = new WeakMap();
const own = (name) => Object.getOwnPropertyDescriptor(XMLHttpRequest.prototype, name).get;
const [realText, realResponse] = [own("responseText"), own("response")];
XMLHttpRequest.prototype.open = function (method, url) {
  const kind = endpoint(url);
  if (kind) {
    const filtered = () => {
      if (rules?.open) {
        return null;
      }
      if (this.readyState !== 4 || !rules) {
        return "";
      }
      if (!texts.has(this)) {
        const type = this.responseType;
        const text = type === "" || type === "text" ? realText.call(this) : type === "json" ? write(realResponse.call(this)) : "{}";
        texts.set(this, passText(kind, text ?? "", null));
      }
      return texts.get(this);
    };
    Object.defineProperties(this, {
      responseText: { configurable: true, get: () => filtered() ?? realText.call(this) },
      response: { configurable: true, get: () => {
        const text = filtered();
        return text === null ? realResponse.call(this) : this.responseType === "json" ? (text ? parse(text) : null) : text;
      } },
    });
    texts.delete(this);
  }
  return open.apply(this, arguments);
};
